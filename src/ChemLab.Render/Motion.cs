using System.Numerics;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>What a video shows clearly, and in which colours.</summary>
public sealed record Look
{
    public ColorBy ColorBy { get; init; }
    /// <summary>Colours of elements that differ from the recipe.</summary>
    public IReadOnlyDictionary<string, string> Elements { get; init; } = new Dictionary<string, string>();
    /// <summary>Molecules that contain the element get one colour as a whole; the first entry that fits counts. The colour "own" is a different one for each molecule.</summary>
    public IReadOnlyList<(string element, string color)> Paint { get; init; } = [];
    /// <summary>"4+" for molecules with at least 4 atoms, or names and patterns such as EABF or E*F. Everything else is background.</summary>
    public IReadOnlyList<string> Highlight { get; init; } = ["2+"];
    /// <summary>Elements that a cut removes; empty for all. A cut can open a wall and leave what is inside.</summary>
    public IReadOnlyList<string> Open { get; init; } = [];
    /// <summary>Movements are averaged over about twice this many pictures.</summary>
    public double Smoothness { get; init; } = 6;
}

/// <summary>
/// Turns a simulation into calm pictures. Atoms tremble because heat pushes them about and because bonds vibrate, much faster
/// than a video can show. Here, the path of each atom is averaged over a short time around each picture. Averaging alone would
/// shrink molecules that turn quickly, so bonded atoms are then moved back to their proper distance, starting from where they
/// were drawn before. Bonds grow and shrink within a few pictures instead of appearing at once, and flash when they form.
/// Which bonds exist, and when, is exactly what the simulation says.
/// </summary>
public sealed class Motion(Look look, Recipe recipe)
{
    const int Relaxations = 8;
    const float Distance = 0.92f, Pull = 0.15f;
    static readonly Vector3 FormedColor = new(1f, 0.85f, 0.55f), BrokenColor = new(1f, 0.25f, 0.12f);

    /// <summary>Positions at one step, by permanent atom number. Paths go on beyond the edges of the box.</summary>
    sealed record Moment(double Picture, float Share, Vector3[] At);
    /// <summary>What was bonded and how it looked at the step of one picture.</summary>
    /// <param name="Turns">
    /// For each bond, by how many boxes the paths of its atoms are apart. When atoms were far from each other shortly before, this is
    /// the only way to know on which side of the box they will meet.
    /// </param>
    sealed record Topology(long Step, string Caption, (int a, int b)[] Bonds, Vector3[] Turns, float[] Solid, Vector3[] Color);

    readonly List<Moment> moments = [];
    readonly SortedDictionary<int, Topology> pictures = [];
    readonly List<(int a, int b, int picture, float strength, bool formed)> flashes = [];
    readonly (Regex? name, int atoms)[] highlight = [.. look.Highlight.Select(h => Regex.Match(h, @"^(\d+)\+$") is { Success: true } m ? ((Regex?)null, int.Parse(m.Groups[1].Value)) : (Track.Pattern(h), 0))];
    readonly Vector3[] palette = [.. recipe.Elements.Select(e => Colors.FromHex(look.Elements.GetValueOrDefault(e.Key, e.Value.Color)))];
    readonly (int element, Vector3? color)[] paint = [.. look.Paint.Select(p => (recipe.Elements.Keys.ToList().IndexOf(p.element) is >= 0 and var i ? i : throw new RecipeException($"unknown element '{p.element}'"), p.color == "own" ? (Vector3?)null : Colors.FromHex(p.color)))];
    readonly float bondLength = recipe.Physics.BondLength;
    Vector3 box;
    bool is3D;
    float[] radius = [];
    bool[] whole = [];
    Vector3[] shown = [], before = [];

    /// <summary>Additional steps between the pictures, so that averages are not a matter of luck.</summary>
    /// <returns>Steps in order; <c>picture</c> is a whole number for those that are shown.</returns>
    public static List<(long step, double picture)> Samples(IReadOnlyList<double> steps)
    {
        var samples = new List<(long, double)>();
        for (int p = 0; p < steps.Count; p++)
        {
            double gap = p + 1 < steps.Count ? steps[p + 1] - steps[p] : 0;
            int parts = Math.Clamp((int)Math.Round(gap / 5), 1, 4);
            for (int k = 0; k < parts; k++) samples.Add(((long)Math.Round(steps[p] + gap * k / parts), p + (double)k / parts));
        }
        return samples;
    }

    /// <param name="engines">The simulation at each of the samples.</param>
    public IEnumerable<Scene> Scenes(IEnumerable<Engine> engines, IReadOnlyList<(long step, double picture)> samples)
    {
        double reach = 3 * look.Smoothness;
        int next = 0, count = (int)samples[^1].picture + 1, k = 0;
        foreach (var engine in engines)
        {
            double picture = samples[k].picture, following = k + 1 < samples.Count ? samples[k + 1].picture : picture + 1;
            Read(engine, picture, (float)(following - picture));
            k++;
            for (; next < count && next + reach <= picture; next++) yield return Compose(next);
        }
        for (; next < count; next++) yield return Compose(next);
    }

    void Read(Engine engine, double picture, float share)
    {
        int n = engine.AtomCount;
        if (moments.Count == 0)
        {
            is3D = engine.Dimensions == 3;
            box = new(engine.BoxSize[0], engine.BoxSize[1], is3D ? engine.BoxSize[2] : 0);
            radius = new float[n];
            var elements = recipe.Elements.Values.ToArray();
            for (int i = 0; i < n; i++) radius[engine.Id(i)] = elements[engine.ElementOf(i)].DrawSize / 2;
            var names = recipe.Elements.Keys.ToList();
            foreach (string name in look.Open) if (!names.Contains(name)) throw new RecipeException($"unknown element '{name}'");
            whole = new bool[n];
            for (int i = 0; i < n; i++) whole[engine.Id(i)] = look.Open.Count > 0 && !look.Open.Contains(names[engine.ElementOf(i)]);
        }
        var last = moments.Count > 0 ? moments[^1].At : null;
        var at = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            int id = engine.Id(i);
            at[id] = last is null ? engine.Position(i) : last[id] + Offset(last[id], engine.Position(i));
        }
        moments.Add(new(picture, share, at));
        if (picture != Math.Floor(picture)) return;

        var analysis = new MoleculeAnalysis(engine);
        int[] size = new int[n], painted = new int[n], firstId = new int[n];
        Array.Fill(painted, int.MaxValue);
        Array.Fill(firstId, int.MaxValue);
        for (int i = 0; i < n; i++)
        {
            int m = analysis.MoleculeOf[i];
            size[m]++;
            firstId[m] = Math.Min(firstId[m], engine.Id(i));
            for (int p = 0; p < paint.Length; p++) if (paint[p].element == engine.ElementOf(i)) painted[m] = Math.Min(painted[m], p);
        }

        var solid = new float[n];
        var color = new Vector3[n];
        var bonds = new List<(int, int)>();
        for (int i = 0; i < n; i++)
        {
            int id = engine.Id(i), molecule = analysis.MoleculeOf[i];
            bool bonded = engine.BondCount(i) > 0;
            if (bonded && highlight.Any(h => h.name is null ? size[molecule] >= h.atoms : h.name.IsMatch(analysis.NameOf(i)))) solid[id] = 1;
            var own = look.ColorBy switch
            {
                ColorBy.State => Colors.Distinct(engine.StateOf(i)),
                ColorBy.Molecule when bonded => Colors.Distinct(firstId[molecule]),
                ColorBy.Species when bonded => Colors.Distinct(Colors.Hash(analysis.NameOf(i))),
                ColorBy.Molecule or ColorBy.Species => Colors.Neutral,
                _ => palette[engine.ElementOf(i)],
            };
            color[id] = bonded && painted[molecule] < int.MaxValue ? Vector3.Lerp(own, paint[painted[molecule]].color ?? Colors.Distinct(firstId[molecule]), 0.8f) : own;
            for (int k = 0; k < engine.BondCount(i); k++)
                if (engine.Id(engine.Bond(i, k)) is var partner && partner > id) bonds.Add((id, partner));
        }
        int now = (int)picture;
        if (pictures.TryGetValue(now - 1, out var previous))
        {
            // In a time lapse, flashes would be all over the place.
            float strength = Math.Clamp(MathF.Sqrt(6f / Math.Max(1, engine.Step - previous.Step)), 0, 1);
            foreach (var (a, b) in bonds.Except(previous.Bonds)) flashes.Add((a, b, now, strength, true));
            foreach (var (a, b) in previous.Bonds.Except(bonds)) flashes.Add((a, b, now, strength * 0.6f, false));
        }
        pictures[now] = new(engine.Step, Scene.MakeCaption(engine, analysis), [.. bonds], [.. bonds.Select(b => at[b.Item2] - at[b.Item1] - Offset(at[b.Item1], at[b.Item2]))], solid, color);
    }

    Vector3 Offset(Vector3 from, Vector3 to)
    {
        var d = to - from;
        return new(d.X - box.X * MathF.Round(d.X / box.X), d.Y - box.Y * MathF.Round(d.Y / box.Y), is3D ? d.Z - box.Z * MathF.Round(d.Z / box.Z) : 0);
    }

    Scene Compose(int picture)
    {
        double width = look.Smoothness, reach = 3 * width;
        float Weight(double distance) => width == 0 ? (distance == 0 ? 1 : 0) : Math.Abs(distance) > reach ? 0 : (float)Math.Exp(-distance * distance / (2 * width * width));
        moments.RemoveAll(m => m.Picture < picture - reach);
        pictures.Remove(picture - (int)Math.Ceiling(reach) - 2);
        flashes.RemoveAll(f => f.picture < picture - 45);

        int n = radius.Length;
        var target = new Vector3[n];
        float sum = 0;
        var origin = moments[0].At; // sums of differences lose less precision
        foreach (var m in moments)
        {
            float w = Weight(m.Picture - picture) * m.Share;
            if (w == 0) continue;
            sum += w;
            for (int i = 0; i < n; i++) target[i] += w * (m.At[i] - origin[i]);
        }
        for (int i = 0; i < n; i++) target[i] = origin[i] + target[i] / sum;

        var solid = new float[n];
        var color = new Vector3[n];
        var bonds = new Dictionary<(int a, int b), (float weight, Vector3 turns)>();
        sum = 0;
        foreach (var (p, m) in pictures)
        {
            float w = Weight(p - picture);
            if (w == 0) continue;
            sum += w;
            for (int i = 0; i < n; i++) (solid[i], color[i]) = (solid[i] + w * m.Solid[i], color[i] + w * m.Color[i]);
            for (int k = 0; k < m.Bonds.Length; k++) bonds[m.Bonds[k]] = (bonds.GetValueOrDefault(m.Bonds[k]).weight + w, m.Turns[k]);
        }
        for (int i = 0; i < n; i++) (solid[i], color[i]) = (solid[i] / sum, color[i] / sum);
        var sticks = bonds.Select(b => (b.Key.a, b.Key.b, growth: Math.Min(1, b.Value.weight / sum), b.Value.turns)).Where(b => b.growth > 0.02f).OrderBy(b => (b.a, b.b)).ToArray();

        if (shown.Length == 0) shown = (Vector3[])target.Clone();
        else
            for (int i = 0; i < n; i++)
            {
                shown[i] += target[i] - before[i];
                shown[i] += Pull * (target[i] - shown[i]);
            }
        before = target;
        Relax(sticks, solid);

        var here = pictures[picture];
        var (place, middle) = Gather(here, n);
        var glow = flashes.Where(f => f.picture <= picture + 6).Select(f =>
        {
            float age = picture - f.picture, strength = f.strength * (age < 0 ? MathF.Exp(-age * age / 6) : MathF.Exp(-age / 9)) * Math.Max(solid[f.a], solid[f.b]);
            return (at: place[f.a] + Offset(place[f.a], place[f.b]) / 2, strength, f.formed ? FormedColor : BrokenColor);
        }).Where(f => f.strength > 0.01f).ToArray();
        var ends = new List<(int, Vector3)>(2 * sticks.Length);
        var growing = new List<float>(2 * sticks.Length);
        foreach (var (a, b, growth, turns) in sticks)
        {
            var d = shown[b] - shown[a] - turns;
            if (d.Length() > 1.5f * bondLength) d *= 1.5f * bondLength / d.Length(); // a new partner may still be on its way
            ends.AddRange([(a, d), (b, -d)]);
            growing.AddRange([growth, growth]);
        }
        return new Scene(here.Step, is3D, box, here.Caption, place, middle, radius, color, solid, whole, [.. ends], [.. growing], glow);
    }

    /// <summary>Brings bonded atoms to the length of a bond and keeps the highlighted ones from overlapping.</summary>
    void Relax((int a, int b, float growth, Vector3 turns)[] sticks, float[] solid)
    {
        var bonded = sticks.Select(s => (s.a, s.b)).ToHashSet();
        var near = new List<(int a, int b)>();
        var cells = new Dictionary<(int, int, int), List<int>>();
        int nx = Math.Max(3, (int)(box.X / 1.3f)), ny = Math.Max(3, (int)(box.Y / 1.3f)), nz = is3D ? Math.Max(3, (int)(box.Z / 1.3f)) : 1;
        static int Wrap(int v, int size) => (v % size + size) % size;
        for (int i = 0; i < solid.Length; i++)
        {
            if (solid[i] < 0.5f) continue;
            var p = shown[i];
            int x = (int)MathF.Floor(p.X / box.X * nx), y = (int)MathF.Floor(p.Y / box.Y * ny), z = is3D ? (int)MathF.Floor(p.Z / box.Z * nz) : 0;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = is3D ? -1 : 0; dz <= (is3D ? 1 : 0); dz++)
                        if (cells.TryGetValue((Wrap(x + dx, nx), Wrap(y + dy, ny), Wrap(z + dz, nz)), out var others))
                            foreach (int j in others)
                                if (Offset(p, shown[j]).LengthSquared() < 1.44f && !bonded.Contains((j, i))) near.Add((j, i));
            var cell = (Wrap(x, nx), Wrap(y, ny), Wrap(z, nz));
            if (!cells.TryGetValue(cell, out var mine)) cells[cell] = mine = [];
            mine.Add(i);
        }
        for (int round = 0; round < Relaxations; round++)
        {
            foreach (var (a, b, growth, turns) in sticks) Correct(a, b, shown[b] - shown[a] - turns, bondLength, 0.5f * growth, false);
            foreach (var (a, b) in near) Correct(a, b, Offset(shown[a], shown[b]), Distance, 0.25f, true);
        }

        void Correct(int a, int b, Vector3 d, float distance, float share, bool onlyIfCloser)
        {
            float length = d.Length();
            if (length < 1e-4f || onlyIfCloser && length >= distance) return;
            d *= share * (length - distance) / length;
            shown[a] += d;
            shown[b] -= d;
        }
    }

    /// <summary>Places every molecule in one piece, although it may cross an edge of the box, and finds its middle.</summary>
    (Vector3[] place, Vector3[] middle) Gather(Topology now, int n)
    {
        var place = (Vector3[])shown.Clone();
        var middle = (Vector3[])shown.Clone();
        var partners = new List<(int atom, Vector3 turns)>?[n];
        for (int k = 0; k < now.Bonds.Length; k++)
        {
            var (a, b) = now.Bonds[k];
            (partners[a] ??= []).Add((b, now.Turns[k]));
            (partners[b] ??= []).Add((a, -now.Turns[k]));
        }
        var seen = new bool[n];
        for (int first = 0; first < n; first++)
        {
            if (seen[first] || partners[first] is null) continue;
            var members = new List<int> { first };
            seen[first] = true;
            var total = Vector3.Zero;
            for (int k = 0; k < members.Count; k++)
            {
                int i = members[k];
                total += place[i];
                foreach (var (j, turns) in partners[i]!)
                {
                    if (seen[j]) continue;
                    seen[j] = true;
                    place[j] = place[i] + shown[j] - shown[i] - turns;
                    members.Add(j);
                }
            }
            foreach (int i in members) middle[i] = total / members.Count;
        }
        return (place, middle);
    }
}
