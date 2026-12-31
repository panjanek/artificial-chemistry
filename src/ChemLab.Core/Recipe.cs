using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>A mistake in a recipe, described so that the author can fix it.</summary>
public sealed class RecipeException(string message) : Exception(message);

/// <summary>
/// Everything that defines a run. Units: atom diameter = 1, atom mass = 1; energies share the unit of temperature.
/// </summary>
public sealed class Recipe
{
    public string Name { get; set; } = "run";
    public string? Description { get; set; }
    public int Seed { get; set; } = 1;
    public long Steps { get; set; } = 100_000;
    public SpaceSettings Space { get; set; } = new();
    public PhysicsSettings Physics { get; set; } = new();
    public Dictionary<string, ElementSettings> Elements { get; set; } = [];
    public List<AttractionSettings> Attraction { get; set; } = [];
    public List<MoleculeSettings> Molecules { get; set; } = [];
    public ReactionSettings Reactions { get; set; } = new();
    public List<string> Rules { get; set; } = [];
    public EnvironmentSettings Environment { get; set; } = new();
    public OutputSettings Output { get; set; } = new();

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static Recipe Load(string path, IEnumerable<string>? overrides = null)
    {
        if (!File.Exists(path)) throw new RecipeException($"recipe not found: {path}");
        return Parse(File.ReadAllText(path), overrides);
    }

    /// <param name="overrides">Entries like "physics.temperature=1.2" or "elements.A.count=500". "rules.+=..." adds to a list.</param>
    public static Recipe Parse(string text, IEnumerable<string>? overrides = null)
    {
        try
        {
            var root = JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                       ?? throw new RecipeException("the recipe is empty");
            foreach (var o in overrides ?? []) Override(root, o);
            var recipe = root.Deserialize<Recipe>(Json)!;
            recipe.Validate();
            return recipe;
        }
        catch (JsonException e) { throw new RecipeException($"invalid recipe: {e.Message}"); }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>An independent copy that can be changed.</summary>
    public Recipe Copy() => JsonSerializer.Deserialize<Recipe>(ToJson(), Json)!;

    static void Override(JsonNode root, string assignment)
    {
        var parts = assignment.Split('=', 2);
        if (parts.Length != 2) throw new RecipeException($"expected path=value, got '{assignment}'");
        JsonNode? value;
        try { value = JsonNode.Parse(parts[1]); } catch (JsonException) { value = parts[1]; }
        var path = parts[0].Split('.');
        var node = root;
        try
        {
            foreach (var key in path[..^1]) node = node is JsonArray a ? a[int.Parse(key)]! : node[key] ??= new JsonObject();
            if (node is JsonArray list && path[^1] == "+") list.Add(value);
            else if (node is JsonArray array) array[int.Parse(path[^1])] = value;
            else node[path[^1]] = value;
        }
        catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            throw new RecipeException($"cannot set '{parts[0]}': no such entry in the recipe");
        }
    }

    public void Validate()
    {
        var errors = new List<string>();
        void Require(bool ok, string message) { if (!ok) errors.Add(message); }

        Require(Steps >= 0, "steps must not be negative");
        Require(Space.Dim is 2 or 3, "space.dim must be 2 or 3");
        Require(Space.Size.Length == Space.Dim, $"space.size needs {Space.Dim} numbers for a {Space.Dim}D space");
        Require(Space.Size.All(s => s is > 0 and < 100_000), "space.size must be between 0 and 100000");

        var p = Physics;
        Require(p.Dt is > 0 and <= 0.1f, "physics.dt must be above 0 and at most 0.1");
        Require(p.Temperature is >= 0 and < 1000, "physics.temperature must be between 0 and 1000");
        Require(p.Friction is > 0 and < 1000, "physics.friction must be above 0 and below 1000");
        Require(Elements.Values.All(e => e.Friction is null or (> 0 and < 1000)), "the friction of an element must be above 0 and below 1000");
        Require(p.Repulsion >= 0 && p.BondStrength >= 0 && p.Stiffness >= 0 && p.FreeRepulsion >= 0 && p.FreeAttraction >= 0, "physics strengths must not be negative");
        Require(Elements.Values.All(e => e.Stiffness is null or >= 0), "the stiffness of an element must not be negative");
        Require(p.BondLength is > 0 and <= 5, "physics.bondLength must be above 0 and at most 5");
        Require(Elements.Values.Select(e => e.Tension).Append(p.Tension).All(t => t is null or (>= 0.5f and <= 1.5f)), "a tension must be between 0.5 and 1.5");
        Require(p.Skin is null or (>= 0.1f and <= 3), "physics.skin must be between 0.1 and 3");
        float stiffest = Math.Max(p.Repulsion, Math.Max(p.BondStrength, Elements.Values.Select(e => e.Stiffness ?? 0).Append(p.Stiffness).Max()));
        Require(p.Dt * MathF.Sqrt(2 * stiffest) < 1.2f, $"physics.dt = {p.Dt} is too large for a strength of {stiffest}; use at most {1.1f / MathF.Sqrt(2 * stiffest):0.####}");

        Require(Elements.Count is > 0 and <= 64, "define between 1 and 64 elements");
        foreach (var (name, e) in Elements)
        {
            Require(Regex.IsMatch(name, "^[A-Z][a-z]*$"), $"element name '{name}' must be a capital letter, optionally followed by small letters");
            Require(e.Count >= 0, $"elements.{name}.count must not be negative");
            Require(e.State is >= 0 and <= RuleSet.MaxState, $"elements.{name}.state must be between 0 and {RuleSet.MaxState}");
            Require(e.MaxBonds is >= 0 and <= Engine.MaxBonds, $"elements.{name}.maxBonds must be between 0 and {Engine.MaxBonds}");
        }
        foreach (var a in Attraction)
        {
            Require(a.Between.Length == 2 && a.Between.All(Elements.ContainsKey), $"attraction.between must name two known elements, got [{string.Join(", ", a.Between)}]");
            Require(a.Strength is > -1000 and < 1000 && a.Range is > 0 and <= 10, "attraction needs a strength between -1000 and 1000 and a range above 0 and at most 10");
        }
        void CheckMolecule(MoleculeSettings m)
        {
            Require(m.Count >= 0, "molecules.count must not be negative");
            Require(new object?[] { m.Structure, m.Ring, m.Shell, m.Random }.Count(x => x is not null) == 1, "each molecule needs either 'structure', 'ring', 'shell' or 'random'");
            if (m.Random is { } length) Require(length >= 2, "molecules.random is the length of the chains and must be at least 2");
            if (m.Ring is not null) Require(m.Size >= 3, "a ring needs a size of at least 3");
            else if (m.Shell is not null)
            {
                Require(Space.Dim == 3, "a shell needs three dimensions; in two, use a ring");
                Require(m.Size >= 100, "a shell needs a size of at least 100 molecules");
                Require(m.Inside.All(i => i.Structure is not null), "only chains can be placed inside a shell");
            }
            else Require(m.Inside.Length == 0, "only a ring or a shell can have something 'inside'");
            Require(!m.Outside || m.Structure is not null, "only a 'structure' can be placed 'outside'");
            Require(m.Inside.All(i => !i.Outside), "a molecule cannot be 'inside' and 'outside'");
            Require(m.Inside.All(i => i.Random is null), "random chains cannot be placed inside a ring");
            Require(m.Inside.All(i => i.Shell is null), "a shell cannot be placed inside something else");
            Require(m.Inside.All(i => i.At is null), "what is 'inside' has no place of its own, so 'at' cannot be used there");
            if (m.At is not null) Require((m.Ring is not null || m.Shell is not null) && m.Count == 1 && m.At.Length == Space.Dim, $"'at' needs the {Space.Dim} coordinates of the middle of a single ring or shell");
            foreach (var inner in m.Inside) CheckMolecule(inner);
        }
        foreach (var m in Molecules) CheckMolecule(m);
        Require(Molecules.Sum(m => (long)(m.Random ?? 0) * m.Count) <= Elements.Values.Sum(e => (long)e.Count), "there are not enough free atoms for that many random chains");
        Require(Reactions.Radius is > 0 and <= 5, "reactions.radius must be above 0 and at most 5");
        Require(Reactions.Every >= 1, "reactions.every must be at least 1");
        Require(Environment.Mutation is >= 0 and <= 1, "environment.mutation is a probability between 0 and 1");
        if (Environment.Flood is { } f) Require(f.Every >= 1 && f.Fraction is > 0 and <= 1, "environment.flood needs 'every' of at least 1 and a fraction above 0 and at most 1");
        Require(Output.MetricsEvery >= 1, "output.metricsEvery must be at least 1");
        Require(Output.SnapshotEvery >= 0, "output.snapshotEvery must not be negative");
        Require(Output.Pictures is >= 0 and <= 100, "output.pictures must be between 0 and 100");
        Require(Output.SpeciesLimit >= 1, "output.speciesLimit must be at least 1");
        Require(Output.Trait is null || Elements.ContainsKey(Output.Trait), $"output.trait must name one of the elements, not '{Output.Trait}'");
        if (errors.Count > 0) throw new RecipeException(string.Join("\n", errors));

        _ = new RuleSet(this);          // reports rule mistakes
        foreach (var m in Molecules) _ = m.Atoms(this);
    }

}

public sealed class SpaceSettings
{
    public int Dim { get; set; } = 2;
    /// <summary>Edge lengths of the periodic box.</summary>
    public float[] Size { get; set; } = [60, 60];
}

public sealed class PhysicsSettings
{
    public float Dt { get; set; } = 0.02f;
    public float Temperature { get; set; } = 1;
    public float Friction { get; set; } = 1;
    /// <summary>Spring constant of the soft repulsion between atoms closer than one diameter.</summary>
    public float Repulsion { get; set; } = 100;
    public float BondStrength { get; set; } = 200;
    public float BondLength { get; set; } = 1;
    /// <summary>How strongly an atom with exactly two bonds keeps them in a straight line.</summary>
    public float Stiffness { get; set; }
    /// <summary>
    /// The distance to which stiffness pushes the neighbours of an atom apart, as a share of what they can reach. At 1 the push fades
    /// near a straight line, so chains still bend easily. A little above 1 it remains, and keeps long chains straight and rings round.
    /// </summary>
    public float Tension { get; set; } = 1;
    /// <summary>Factor on the repulsion of unbonded atoms in state 0. Below 1 they can slip through chains and membranes.</summary>
    public float FreeRepulsion { get; set; } = 1;
    /// <summary>Factor on the attraction of the same atoms. At 0, only atoms that have reacted attract others.</summary>
    public float FreeAttraction { get; set; } = 1;
    /// <summary>Extra reach of the neighbour lists. Affects speed only; chosen automatically when absent.</summary>
    public float? Skin { get; set; }
}

public sealed class ElementSettings
{
    /// <summary>Free atoms at the start, in addition to those in 'molecules'.</summary>
    public int Count { get; set; }
    /// <summary>State of free atoms at the start and after a flood.</summary>
    public int State { get; set; }
    public int MaxBonds { get; set; } = Engine.MaxBonds;
    /// <summary>Instead of physics.stiffness and physics.tension, where an atom of this element is the middle one.</summary>
    public float? Stiffness { get; set; }
    public float? Tension { get; set; }
    /// <summary>Instead of physics.friction, for atoms of this element that have reacted. Loose ones, unbonded and in state 0, keep the general value.</summary>
    public float? Friction { get; set; }
    public string Color { get; set; } = "#cccccc";
    /// <summary>Drawing size only; it does not change the physics.</summary>
    public float DrawSize { get; set; } = 1;
}

public sealed class AttractionSettings
{
    public string[] Between { get; set; } = [];
    /// <summary>Below 0, the atoms keep each other at a distance instead.</summary>
    public float Strength { get; set; }
    /// <summary>How far the force reaches beyond contact.</summary>
    public float Range { get; set; } = 1;
}

public sealed class MoleculeSettings
{
    /// <summary>A chain such as "E8-A1-B1-F1".</summary>
    public string? Structure { get; set; }
    /// <summary>A closed ring made of 'size' copies of this atom, such as "M1".</summary>
    public string? Ring { get; set; }
    /// <summary>
    /// In 3D: a closed double layer made of 'size' chains such as "H0-T0-T0", with the first atom of each chain on the surface
    /// and the last one in the middle of the wall.
    /// </summary>
    public string? Shell { get; set; }
    public int Size { get; set; }
    /// <summary>
    /// Length of chains made of randomly chosen free atoms in random states, every one of them different. They use up free
    /// atoms instead of adding new ones.
    /// </summary>
    public int? Random { get; set; }
    /// <summary>Molecules placed inside the ring or shell: chains such as "E8-A1-F1", or objects like this one, so that rings can lie in rings.</summary>
    [JsonConverter(typeof(InsideConverter))]
    public MoleculeSettings[] Inside { get; set; } = [];
    public int Count { get; set; } = 1;
    /// <summary>A ring or shell: its middle. Without it, all of them are spread evenly over the space.</summary>
    public float[]? At { get; set; }
    /// <summary>Chains only: they start anywhere but in the rings and shells.</summary>
    public bool Outside { get; set; }

    /// <summary>What lies inside, with every molecule repeated as often as its count says.</summary>
    internal IEnumerable<MoleculeSettings> Contents => Inside.SelectMany(m => Enumerable.Repeat(m, m.Count));

    /// <summary>The atoms of the ring, chain, or every chain of the shell, followed by those of everything inside. None for random chains, which bring no atoms of their own.</summary>
    internal (int element, int state)[][] Atoms(Recipe recipe)
    {
        var names = recipe.Elements.Keys.ToList();
        (int, int)[] Chain(string text) => text.Split('-').Select(a =>
        {
            var m = Regex.Match(a.Trim(), @"^([A-Z][a-z]*)(\d{1,3})$");
            int e = m.Success ? names.IndexOf(m.Groups[1].Value) : -1;
            if (e < 0) throw new RecipeException($"molecule '{text}': '{a}' is not a known element followed by a state");
            int s = int.Parse(m.Groups[2].Value);
            if (s > RuleSet.MaxState) throw new RecipeException($"molecule '{text}': states go up to {RuleSet.MaxState}");
            return (e, s);
        }).ToArray();
        var parts = new List<(int, int)[]>();
        if (Random is not null) return [];
        if (Ring is not null)
        {
            var atom = Chain(Ring);
            if (atom.Length != 1) throw new RecipeException($"ring '{Ring}' must name a single atom such as M1");
            parts.Add(Enumerable.Repeat(atom[0], Size).ToArray());
            foreach (var m in Contents) parts.AddRange(m.Atoms(recipe));
        }
        else if (Shell is not null)
        {
            parts.AddRange(Enumerable.Repeat(Chain(Shell), Size));
            foreach (var m in Contents) parts.AddRange(m.Atoms(recipe));
        }
        else parts.Add(Chain(Structure!));
        return parts.ToArray();
    }
}

/// <summary>Writes a single chain as plain text, and everything else as an object.</summary>
sealed class InsideConverter : JsonConverter<MoleculeSettings[]>
{
    public override MoleculeSettings[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("'inside' must be a list");
        var list = new List<MoleculeSettings>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            list.Add(reader.TokenType == JsonTokenType.String ? new MoleculeSettings { Structure = reader.GetString() } : JsonSerializer.Deserialize<MoleculeSettings>(ref reader, options)!);
        return [.. list];
    }

    public override void Write(Utf8JsonWriter writer, MoleculeSettings[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var m in value)
            if (m is { Structure: { } chain, Count: 1, Inside: [] }) writer.WriteStringValue(chain); else JsonSerializer.Serialize(writer, m, options);
        writer.WriteEndArray();
    }
}

public sealed class ReactionSettings
{
    /// <summary>Unbonded atoms closer than this can react.</summary>
    public float Radius { get; set; } = 1.3f;
    /// <summary>Steps between reaction rounds. Rule probabilities apply per round.</summary>
    public int Every { get; set; } = 5;
}

public sealed class EnvironmentSettings
{
    /// <summary>Chance per atom and step that its state changes at random.</summary>
    public double Mutation { get; set; }
    public FloodSettings? Flood { get; set; }
}

/// <summary>Periodically dissolves everything in one side of the box, alternating sides, and returns it as free atoms.</summary>
public sealed class FloodSettings
{
    public long Every { get; set; }
    public float Fraction { get; set; } = 0.5f;
}

public sealed class OutputSettings
{
    public long MetricsEvery { get; set; } = 2000;
    /// <summary>Steps between snapshots; 0 saves only the final state.</summary>
    public long SnapshotEvery { get; set; }
    /// <summary>Number of pictures on the overview sheet of the run; 0 for no sheet.</summary>
    public int Pictures { get; set; } = 12;
    /// <summary>How many of the most common molecules to list each time.</summary>
    public int SpeciesLimit { get; set; } = 20;
    /// <summary>An element that some molecules in cells contain and others do not. The run then reports how selection acts on it, see <see cref="Selection"/>.</summary>
    public string? Trait { get; set; }
}
