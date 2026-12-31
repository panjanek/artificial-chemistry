using System.Numerics;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>What a video shows clearly, and in which colours.</summary>
public sealed record Look
{
    public ColorBy ColorBy { get; init; }
    /// <summary>Colours of elements that differ from the recipe.</summary>
    public IReadOnlyDictionary<string, string> Elements { get; init; } = new Dictionary<string, string>();
    /// <summary>Colours that elements have only in molecules, instead of the usual ones.</summary>
    public IReadOnlyDictionary<string, string> Bonded { get; init; } = new Dictionary<string, string>();
    /// <summary>How much stronger the colours of clearly visible atoms are; 1 leaves them as they are. Loose atoms in the background keep their colours.</summary>
    public double Vivid { get; init; } = 1;
    /// <summary>Molecules that contain the element get one colour as a whole; the first entry that fits counts. The colour "own" is a different one for each molecule.</summary>
    public IReadOnlyList<(string element, string color)> Paint { get; init; } = [];
    /// <summary>Molecules that contain the element get a line around them in this colour; the first entry that fits counts, and "own" is as for <see cref="Paint"/>.</summary>
    public IReadOnlyList<(string element, string color)> Outline { get; init; } = [];
    /// <summary>
    /// The inside of closed cells whose wall contains the element is filled softly with this colour; "own" as before. Cells without any
    /// molecule inside are then grey instead of having a colour of their own. In 3D, the walls of bubbles get the colour instead.
    /// The colour "mix" is that of the lines around the molecules inside, each by its share: it shows what a cell contains.
    /// </summary>
    public IReadOnlyList<(string element, string color)> Fill { get; init; } = [];
    /// <summary>For the colour "own": the numbers of the cells at the beginning, by an atom of the wall. A cell then has the same colour in every shot of a run.</summary>
    public IReadOnlyDictionary<int, int> Cells { get; init; } = new Dictionary<int, int>();
    /// <summary>In 3D: the record of the whole run, for the same purpose.</summary>
    public IReadOnlyList<Cell> Bubbles { get; init; } = [];
    /// <summary>How much longer than usual a new bond is drawn at first, if it catches a free atom. It then pulls the atom in. This changes the picture only, not the simulation.</summary>
    public double Stretch { get; init; }
    /// <summary>
    /// How far apart the two parts are drawn after a bond between them breaks. They then drift back to where they are. A freed atom
    /// stays bright for a moment. This changes the picture only, not the simulation.
    /// </summary>
    public double Snap { get; init; }
    /// <summary>Pictures per second, for things that take a certain time.</summary>
    public double PicturesPerSecond { get; init; } = 30;
    /// <summary>"4+" for molecules with at least 4 atoms, names and patterns such as EABF or E*F, or free atoms in a certain state such as E20. Everything else is background.</summary>
    public IReadOnlyList<string> Highlight { get; init; } = ["2+"];
    /// <summary>Elements whose loose atoms are drawn in the background; empty for all.</summary>
    public IReadOnlyList<string> Loose { get; init; } = [];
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
    static readonly Vector3 FormedColor = new(1f, 0.85f, 0.55f), BrokenColor = new(1f, 0.25f, 0.12f), EmptyColor = Colors.FromHex("#5b6b80");

    /// <summary>Positions at one step, by permanent atom number. Paths go on beyond the edges of the box.</summary>
    sealed record Moment(double Picture, float Share, Vector3[] At);
    /// <summary>What was bonded and how it looked at the step of one picture.</summary>
    /// <param name="Turns">
    /// For each bond, by how many boxes the paths of its atoms are apart. When atoms were far from each other shortly before, this is
    /// the only way to know on which side of the box they will meet.
    /// </param>
    sealed record Topology(long Step, string Caption, (int a, int b)[] Bonds, Vector3[] Turns, float[] Solid, Vector3[] Color, Vector3[] Clear, Vector3[] Outline, (int[] wall, Vector3 color)[] Areas, Skins? Skins);
    /// <summary>For each atom the bubble to which it belongs, or -1, and the colour that it has as a part of a wall, if any.</summary>
    sealed record Skins(long Step, int Bubbles, int[] BubbleOf, bool[] IsWall, Vector3?[] Color);

    /// <summary>A bond that breaks, and the atoms on both sides if nothing else connects them.</summary>
    sealed class Parting(int a, int b, int picture, float strength, float clear, int[] sideA, int[] sideB)
    {
        public readonly int A = a, B = b, Picture = picture;
        /// <summary>Weaker in a time lapse, and if the bond was in the background.</summary>
        public readonly float Strength = strength, Clear = clear;
        /// <summary>The atoms that are drawn further away; empty for a side that is too large, or if the two are still connected.</summary>
        public readonly int[] SideA = sideA, SideB = sideB;
        /// <summary>From B to A when the bond broke, and how far each side can go.</summary>
        public Vector3 Direction;
        public (float a, float b)? Room;
        /// <summary>When the same bond formed again.</summary>
        public int Again = int.MaxValue;
    }

    readonly List<Moment> moments = [];
    readonly SortedDictionary<int, Topology> pictures = [];
    readonly List<(int a, int b, int picture, float strength, bool formed)> flashes = [];
    /// <summary>Free atoms that get their first bond, or several at once.</summary>
    readonly List<(int atom, int[] partners, int picture, float strength)> arrivals = [];
    readonly List<(int a, int b, int picture, float strength)> meetings = [];
    readonly Dictionary<(int atom, int picture), (float angle, float hold)> rooms = [];
    readonly List<Parting> partings = [];
    readonly HashSet<(int element, int state)> free = [.. look.Highlight.Select(h => Regex.Match(h, @"^([A-Z][a-z]*)(\d+)$")).Where(m => m.Success)
        .Select(m => (recipe.Elements.Keys.ToList().IndexOf(m.Groups[1].Value), int.Parse(m.Groups[2].Value)))];
    readonly (Regex? name, int atoms)[] highlight = [.. look.Highlight.Where(h => !Regex.IsMatch(h, @"^[A-Z][a-z]*\d+$")).Select(h => Regex.Match(h, @"^(\d+)\+$") is { Success: true } m ? ((Regex?)null, int.Parse(m.Groups[1].Value)) : (Track.Pattern(h), 0))];
    readonly Vector3[] palette = [.. recipe.Elements.Select(e => Colors.FromHex(look.Elements.GetValueOrDefault(e.Key, e.Value.Color)))];
    readonly Vector3?[] bondedPalette = [.. recipe.Elements.Select(e => look.Bonded.TryGetValue(e.Key, out var c) ? Colors.FromHex(c) : (Vector3?)null)];
    readonly (int element, Vector3? color)[] paint = Resolve(look.Paint, recipe), outline = Resolve(look.Outline, recipe), fill = Resolve(look.Fill, recipe);
    /// <summary>For each atom, the number of its molecule, which decides about its own colour.</summary>
    int[] numberOf = [];
    int lastNumber;
    readonly float bondLength = recipe.Physics.BondLength;
    Vector3 box;
    bool is3D;
    float[] radius = [];
    bool[] whole = [], hidden = [];
    Vector3[] shown = [], before = [];

    static (int, Vector3?)[] Resolve(IReadOnlyList<(string element, string color)> list, Recipe recipe) =>
        [.. list.Select(p => (recipe.Elements.Keys.ToList().IndexOf(p.element) is >= 0 and var i ? i : throw new RecipeException($"unknown element '{p.element}'"), p.color is "own" or "mix" ? (Vector3?)null : Colors.FromHex(p.color)))];
    readonly HashSet<string> mixed = [.. look.Fill.Where(f => f.color == "mix").Select(f => f.element)];
    readonly (Regex contains, Vector3 color)[] lines = [.. look.Outline.Where(o => o.color.StartsWith('#')).Select(o => (new Regex(Regex.Escape(o.element) + "(?![a-z])"), Colors.FromHex(o.color)))];

    /// <summary>The colours of the lines around the molecules in a cell, by their shares.</summary>
    Vector3 Mix(Compartment cell)
    {
        var (sum, count) = (Vector3.Zero, 0);
        foreach (var (name, number) in cell.Contents)
            if (Array.FindIndex(lines, l => l.contains.IsMatch(name)) is >= 0 and var i) (sum, count) = (sum + number * lines[i].color, count + number);
        return count == 0 ? EmptyColor : sum / count;
    }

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
        double reach = Math.Max(3 * look.Smoothness, look.Stretch > 0 || look.Snap > 0 ? Lead * look.PicturesPerSecond : 0); // how far to look ahead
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
            foreach (string name in look.Open.Concat(look.Loose)) if (!names.Contains(name)) throw new RecipeException($"unknown element '{name}'");
            whole = new bool[n];
            for (int i = 0; i < n; i++) whole[engine.Id(i)] = look.Open.Count > 0 && !look.Open.Contains(names[engine.ElementOf(i)]);
            hidden = new bool[n];
            for (int i = 0; i < n; i++) hidden[engine.Id(i)] = look.Loose.Count > 0 && !look.Loose.Contains(names[engine.ElementOf(i)]);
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
        if (pictures.TryGetValue((int)picture - 1, out var same) && same.Step == engine.Step) // the same moment once more
        {
            pictures[(int)picture] = same;
            return;
        }

        var analysis = new MoleculeAnalysis(engine);
        int[] size = new int[n], painted = new int[n], outlined = new int[n], filled = new int[n], firstId = new int[n];
        Array.Fill(painted, int.MaxValue);
        Array.Fill(outlined, int.MaxValue);
        Array.Fill(filled, int.MaxValue);
        Array.Fill(firstId, int.MaxValue);
        for (int i = 0; i < n; i++)
        {
            int m = analysis.MoleculeOf[i];
            size[m]++;
            firstId[m] = Math.Min(firstId[m], engine.Id(i));
            for (int p = 0; p < paint.Length; p++) if (paint[p].element == engine.ElementOf(i)) painted[m] = Math.Min(painted[m], p);
            for (int p = 0; p < outline.Length; p++) if (outline[p].element == engine.ElementOf(i)) outlined[m] = Math.Min(outlined[m], p);
            for (int p = 0; p < fill.Length; p++) if (fill[p].element == engine.ElementOf(i)) filled[m] = Math.Min(filled[m], p);
        }
        var cells = fill.Length == 0 || is3D ? [] : Compartments.Find(engine, analysis);
        if (is3D && fill.Length > 0 && (skins is null || Math.Abs(engine.Step - skins.Step) >= SkinSteps)) skins = FindSkins(engine, analysis, filled);
        int[] number = paint.Concat(outline).Concat(fill).Any(p => p.color is null) ? Number(engine, analysis, firstId, [.. cells.Select(c => analysis.MoleculeOf[c.Wall[0]])]) : firstId;

        var alive = cells.Where(c => c.Molecules > 0 || cells.Any(inner => inner.In >= 0 && cells[inner.In] == c)).Select(c => analysis.MoleculeOf[c.Wall[0]]).ToHashSet();
        Vector3 Own(int molecule) => filled[molecule] < int.MaxValue && !alive.Contains(molecule) ? EmptyColor : Colors.Distinct(number[molecule] < 0 ? firstId[molecule] : number[molecule]);

        var solid = new float[n];
        var color = new Vector3[n];
        var clear = new Vector3[n];
        var around = new Vector3[n];
        var bonds = new List<(int, int)>();
        for (int i = 0; i < n; i++)
        {
            int id = engine.Id(i), molecule = analysis.MoleculeOf[i];
            bool bonded = engine.BondCount(i) > 0;
            if (bonded && highlight.Any(h => h.name is null ? size[molecule] >= h.atoms : h.name.IsMatch(analysis.NameOf(i))) || !bonded && free.Contains((engine.ElementOf(i), engine.StateOf(i)))) solid[id] = 1;
            var own = look.ColorBy switch
            {
                ColorBy.State => Colors.Distinct(engine.StateOf(i)),
                ColorBy.Molecule when bonded => Colors.Distinct(firstId[molecule]),
                ColorBy.Species when bonded => Colors.Distinct(Colors.Hash(analysis.NameOf(i))),
                ColorBy.Molecule or ColorBy.Species => Colors.Neutral,
                _ => palette[engine.ElementOf(i)],
            };
            color[id] = clear[id] = bonded && painted[molecule] < int.MaxValue ? Vector3.Lerp(own, paint[painted[molecule]].color ?? Own(molecule), 0.8f) : own;
            if (bonded && look.ColorBy == ColorBy.Element && painted[molecule] == int.MaxValue && bondedPalette[engine.ElementOf(i)] is { } special) clear[id] = special;
            var skin = skins?.Color[id];
            if (skin is { } s) (color[id], clear[id]) = (Vector3.Lerp(color[id], s, SkinShare), Vector3.Lerp(clear[id], s, SkinShare));
            if (skin != EmptyColor) clear[id] = Colors.Vivid(clear[id], (float)look.Vivid); // the grey of an empty bubble stays grey
            if (bonded && outlined[molecule] < int.MaxValue) around[id] = outline[outlined[molecule]].color ?? Own(molecule);
            for (int k = 0; k < engine.BondCount(i); k++)
                if (engine.Id(engine.Bond(i, k)) is var partner && partner > id) bonds.Add((id, partner));
        }
        int now = (int)picture;
        if (pictures.TryGetValue(now - 1, out var previous))
        {
            // In a time lapse, flashes would be all over the place.
            float strength = Math.Clamp(MathF.Sqrt(6f / Math.Max(1, engine.Step - previous.Step)), 0, 1);
            foreach (var (a, b) in bonds.Except(previous.Bonds)) flashes.Add((a, b, now, strength, true));
            // Pulling atoms in and apart takes longer than they stay there in a time lapse, so that is only done at a slow pace.
            float drama = strength * Math.Clamp((SlowPace - (engine.Step - previous.Step)) / 25f, 0, 1);
            if (look.Stretch > 0 && drama > 0)
            {
                var had = previous.Bonds.SelectMany(b => new[] { b.a, b.b }).ToHashSet();
                foreach (var caught in bonds.Except(previous.Bonds).Where(b => had.Contains(b.Item1) != had.Contains(b.Item2)).GroupBy(b => had.Contains(b.Item1) ? b.Item2 : b.Item1, b => had.Contains(b.Item1) ? b.Item1 : b.Item2))
                    arrivals.Add((caught.Key, [.. caught], now, drama));
                // Two loose atoms that join only light up before they meet.
                foreach (var (a, b) in bonds.Except(previous.Bonds)) if (!had.Contains(a) && !had.Contains(b)) meetings.Add((a, b, now, drama));
            }
            var broken = previous.Bonds.Except(bonds).ToArray();
            foreach (var (a, b) in broken) flashes.Add((a, b, now, strength * 0.6f, false));
            if (look.Snap > 0 && drama > 0) Part(engine, analysis, bonds, broken, previous.Solid, now, drama);
        }
        var areas = cells.Where(c => filled[analysis.MoleculeOf[c.Wall[0]]] < int.MaxValue).OrderByDescending(c => c.Area)
            .Select(c => (c.Wall.Select(engine.Id).ToArray(), fill[filled[analysis.MoleculeOf[c.Wall[0]]]].color ?? (mixed.Contains(recipe.Elements.Keys.ElementAt(fill[filled[analysis.MoleculeOf[c.Wall[0]]]].element)) ? Mix(c) : Own(analysis.MoleculeOf[c.Wall[0]])))).ToArray();
        pictures[now] = new(engine.Step, Scene.MakeCaption(engine, analysis), [.. bonds], [.. bonds.Select(b => at[b.Item2] - at[b.Item1] - Offset(at[b.Item1], at[b.Item2]))], solid, color, clear, around, areas, skins);
    }

    /// <summary>Bubbles change slowly, so they are not looked for in every picture. A new middle takes a while to become the middle, so that nothing jumps when a cell divides.</summary>
    const int SkinSteps = 100, ChangeSteps = 1250;
    /// <summary>To which bubble each atom of a wall belongs according to its colour, and when this was last true.</summary>
    (int number, Vector3 color, long step)?[] worn = [];
    readonly HashSet<int> known = [];
    /// <summary>Instead of the number of a bubble.</summary>
    const int Open = -1, Empty = -2, Fixed = -3;
    const float SkinShare = 0.75f, SkinPace = 0.05f;
    Skins? skins;
    Vector3?[] bubbleMiddle = [];

    /// <summary>
    /// A wall may open for a moment, or two of them may join for a moment. So an atom keeps its colour until something else has been true for a
    /// while. Only a bubble that is new gets its colour at once. Walls that stay open and bubbles that stay empty are grey.
    /// </summary>
    Skins FindSkins(Engine engine, MoleculeAnalysis analysis, int[] filled)
    {
        int n = engine.AtomCount;
        var found = Bubbles.Find(engine, analysis, out int[] bubbleOf);
        // The numbers come from the record of the run: a bubble has the number that it has at the next recorded moment or, if it has divided by then, the one it had before.
        long next = look.Bubbles.Where(c => c.Step >= engine.Step).Select(c => c.Step).DefaultIfEmpty(long.MaxValue).Min(), last = look.Bubbles.Where(c => c.Step <= engine.Step).Select(c => c.Step).DefaultIfEmpty(-1).Max();
        var bubbleOfId = new int[n];
        var isWall = new bool[n];
        for (int i = 0; i < n; i++) bubbleOfId[engine.Id(i)] = bubbleOf[i];
        var walls = found.SelectMany(b => b.Wall).Select(a => analysis.MoleculeOf[a]).ToHashSet();
        for (int i = 0; i < n; i++) isWall[engine.Id(i)] = walls.Contains(analysis.MoleculeOf[i]);
        int[] NumbersAt(long step, int b) => [.. look.Bubbles.Where(c => c.Step == step && bubbleOfId[int.Parse(c.Atoms)] == b).Select(c => c.Id).Order()];
        if (worn.Length == 0) worn = new (int, Vector3, long)?[n];
        var kind = new (int number, Vector3 color)?[found.Count];
        for (int b = 0; b < found.Count; b++)
        {
            var element = engine.ElementOf(found[b].Wall[0]);
            var entry = fill.Where(f => f.element == element).ToArray();
            if (entry.Length == 0) continue;
            int[] later = NumbersAt(next, b), numbers = later.Length == 1 ? later : [.. NumbersAt(last, b), .. later];
            if (entry[0].color is { } always) kind[b] = (Fixed, always);
            else if (found[b].Molecules == 0) kind[b] = (Empty, EmptyColor);
            else
            {
                // A bubble that was open at the recorded moment has no number there, but its wall still has one.
                int number = numbers.Length > 0 ? numbers[0] : found[b].Wall.Select(a => worn[engine.Id(a)]?.number ?? Open).Where(w => w > 0).GroupBy(w => w).MaxBy(g => g.Count())?.Key ?? b + 1;
                kind[b] = (number, Colors.Distinct(number));
            }
        }
        var color = new Vector3?[n];
        for (int i = 0; i < n; i++)
        {
            int id = engine.Id(i);
            if (engine.BondCount(i) == 0 || filled[analysis.MoleculeOf[i]] == int.MaxValue) worn[id] = null;
            else if ((isWall[id] ? kind[bubbleOfId[id]] : (Open, EmptyColor)) is var (number, own))
            {
                if (worn[id] is not { } w || w.number == number || w.number < 0 || number > 0 && !known.Contains(number) || engine.Step - w.step > ChangeSteps) worn[id] = (number, own, engine.Step);
                color[id] = worn[id]!.Value.color;
            }
        }
        known.UnionWith(kind.Where(k => k is not null).Select(k => k!.Value.number));
        return new(engine.Step, found.Count, bubbleOfId, isWall, color);
    }

    /// <summary>The middle of each bubble, for each of its atoms, as it is drawn.</summary>
    Vector3?[]? BubbleMiddles(Skins? skins, Vector3[] at)
    {
        if (skins is null) return null;
        if (bubbleMiddle.Length == 0) bubbleMiddle = new Vector3?[at.Length];
        int count = skins.Bubbles;
        var (first, sum, size) = (new Vector3?[count], new Vector3[count], new int[count]);
        for (int i = 0; i < at.Length; i++)
        {
            if (!skins.IsWall[i] || skins.BubbleOf[i] is not (>= 0 and var b)) continue;
            var from = first[b] ??= at[i];
            sum[b] += Offset(from, at[i]);
            size[b]++;
        }
        for (int i = 0; i < at.Length; i++)
            bubbleMiddle[i] = skins.BubbleOf[i] is >= 0 and var b && first[b] is { } from ? from + sum[b] / size[b] is var middle && bubbleMiddle[i] is { } before ? before + SkinPace * Offset(before, middle) : middle : null;
        return (Vector3?[])bubbleMiddle.Clone();
    }

    /// <summary>
    /// Numbers for the molecules that they keep while they gain and lose atoms. When one divides, the part with more of its atoms
    /// keeps the number, and the other one gets a new one. If cells are filled, only they get new numbers, as in cells.csv.
    /// </summary>
    int[] Number(Engine engine, MoleculeAnalysis analysis, int[] firstId, HashSet<int> cells)
    {
        int n = engine.AtomCount;
        var number = new int[n];
        Array.Fill(number, -1);
        var before = numberOf;
        if (before.Length == 0)
        {
            before = new int[n];
            Array.Fill(before, -1);
            foreach (var (atom, cell) in look.Cells) before[atom] = cell;
            lastNumber = look.Cells.Count > 0 ? look.Cells.Values.Max() : n;
        }
        numberOf = new int[n];
        var votes = Enumerable.Range(0, n).Where(i => engine.BondCount(i) > 0 && before[engine.Id(i)] >= 0).GroupBy(i => (molecule: analysis.MoleculeOf[i], number: before[engine.Id(i)]))
            .Select(g => (g.Key.molecule, g.Key.number, count: g.Count())).OrderByDescending(v => v.count).ThenBy(v => firstId[v.molecule]);
        var taken = new HashSet<int>();
        foreach (var v in votes) if (number[v.molecule] < 0 && taken.Add(v.number)) number[v.molecule] = v.number;
        for (int i = 0; i < n; i++)
        {
            int m = analysis.MoleculeOf[i];
            bool bonded = engine.BondCount(i) > 0;
            if (bonded && number[m] < 0 && (fill.Length == 0 || cells.Contains(m))) number[m] = look.Cells.Count == 0 && taken.Add(firstId[m]) ? firstId[m] : ++lastNumber;
            numberOf[engine.Id(i)] = bonded ? number[m] : -1;
        }
        return number;
    }

    /// <summary>Notes which bonds break. Parts of more than <see cref="LargestPart"/> atoms, such as the wall of a cell, stay where they are.</summary>
    void Part(Engine engine, MoleculeAnalysis analysis, List<(int a, int b)> bonds, (int a, int b)[] broken, float[] clear, int now, float strength)
    {
        var present = bonds.ToHashSet();
        foreach (var p in partings) if (p.Again == int.MaxValue && present.Contains((p.A, p.B))) p.Again = now;
        if (broken.Length == 0) return;
        var index = new int[engine.AtomCount];
        for (int i = 0; i < index.Length; i++) index[engine.Id(i)] = i;
        foreach (var (a, b) in broken)
        {
            int inA = analysis.MoleculeOf[index[a]], inB = analysis.MoleculeOf[index[b]];
            int[] Side(int molecule) => inA != inB && Enumerable.Range(0, index.Length).Where(i => analysis.MoleculeOf[i] == molecule).Take(LargestPart + 1).ToArray() is { Length: <= LargestPart } side ? [.. side.Select(engine.Id)] : [];
            partings.Add(new(a, b, now, strength, Math.Max(clear[a], clear[b]), Side(inA), Side(inB)));
        }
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
        foreach (var old in arrivals.Where(a => a.picture < picture - 3 * look.PicturesPerSecond)) rooms.Remove((old.atom, old.picture));
        arrivals.RemoveAll(a => a.picture < picture - 3 * look.PicturesPerSecond);
        meetings.RemoveAll(m => m.picture <= picture);
        partings.RemoveAll(p => p.Picture < picture - 3 * look.PicturesPerSecond);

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
        var clear = new Vector3[n];
        var around = new Vector3[n];
        var bonds = new Dictionary<(int a, int b), (float weight, Vector3 turns)>();
        sum = 0;
        foreach (var (p, m) in pictures)
        {
            float w = Weight(p - picture);
            if (w == 0) continue;
            sum += w;
            for (int i = 0; i < n; i++) (solid[i], color[i], clear[i], around[i]) = (solid[i] + w * m.Solid[i], color[i] + w * m.Color[i], clear[i] + w * m.Clear[i], around[i] + w * m.Outline[i]);
            for (int k = 0; k < m.Bonds.Length; k++) bonds[m.Bonds[k]] = (bonds.GetValueOrDefault(m.Bonds[k]).weight + w, m.Turns[k]);
        }
        for (int i = 0; i < n; i++)
        {
            // In a time lapse, many atoms belong to a molecule for a part of the time only. A line around those would be confusing.
            float share = Math.Clamp((solid[i] / sum - 0.3f) / 0.5f, 0, 1);
            (solid[i], color[i], clear[i], around[i]) = (solid[i] / sum, color[i] / sum, clear[i] / sum, around[i] / sum * (share * share * (3 - 2 * share)));
        }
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
        var (drawn, catches) = Catch(picture, solid, sticks);
        var breaks = Separate(picture, solid, ref drawn);
        var (place, middle) = Gather(here, drawn);
        var glow = flashes.Where(f => f.picture <= picture + 6).Select(f =>
        {
            float age = picture - f.picture, strength = f.strength * (age < 0 ? MathF.Exp(-age * age / 6) : MathF.Exp(-age / 9)) * Math.Max(solid[f.a], solid[f.b]);
            return (at: place[f.a] + Offset(place[f.a], place[f.b]) / 2, strength, f.formed ? FormedColor : BrokenColor);
        }).Where(f => f.strength > 0.01f).ToArray();
        var rings = catches.Where(c => c.Value.since is >= 0 and < RingTime).Select(c =>
        {
            float share = c.Value.since / RingTime;
            return (atom: c.Key.a, at: place[c.Key.a] + Offset(place[c.Key.a], place[c.Key.b]) / 2, size: 0.6f + 1.3f * MathF.Sqrt(share), strength: c.Value.strength * (1 - share) * (1 - share), color: Renderer.HotColor);
        }).Concat(breaks.Where(b => b.Value.since is >= 0 and < RingTime && b.Value.strength > 0.01f).Select(b =>
        {
            float share = b.Value.since / RingTime;
            return (atom: b.Key.a, at: place[b.Key.a] + Offset(place[b.Key.a], place[b.Key.b]) / 2, size: 0.5f + 1.7f * MathF.Sqrt(share), strength: 2.8f * b.Value.strength * (1 - share) * (1 - share), color: Renderer.BreakingColor);
        })).ToArray();
        // The bond that is about to break shines red.
        glow = [.. glow, .. breaks.Where(b => b.Value.since < 0.25f && b.Value.strength > 0.01f).Select(b => (place[b.Key.a] + Offset(place[b.Key.a], place[b.Key.b]) / 2, 1.8f * b.Value.strength * (b.Value.since < 0 ? MathF.Pow(1 + b.Value.since / Tear, 2) : 1 - b.Value.since / 0.25f), Renderer.BreakingColor))];
        var ends = new List<(int, Vector3)>(2 * sticks.Length);
        var growing = new List<(float, float, float)>(2 * sticks.Length);
        foreach (var (a, b, growth, turns) in sticks)
        {
            if (breaks.ContainsKey((a, b))) continue;
            var d = drawn[b] - drawn[a] - turns;
            bool caught = catches.TryGetValue((a, b), out var c);
            float longest = (1.5f + (caught ? (float)look.Stretch : 0)) * bondLength;
            if (d.Length() > longest) d *= longest / d.Length(); // a new partner may still be on its way
            ends.AddRange([(a, d), (b, -d)]);
            var state = caught ? (Math.Clamp(1 + c.since / 0.2f, 0, 1), 1 - 0.55f * c.pull, c.strength * (c.since < 0 ? 1 : MathF.Exp(-c.since / 0.45f))) : (growth, 1f, 0f);
            growing.AddRange([state, state]);
        }
        foreach (var ((a, b), (since, strength)) in breaks)
        {
            // First the bond gets hot and thin. When it breaks, what is left of it draws back into the two atoms.
            float rise = Math.Clamp(1 + since / Tear, 0, 1), left = since < 0 ? 1 : 1 - since / 0.4f;
            if (left <= 0 || strength < 0.02f) continue;
            var d = Offset(drawn[a], drawn[b]);
            float longest = (1.5f + (float)look.Snap) * bondLength;
            if (since >= 0) longest = 1.3f * bondLength;
            if (d.Length() > longest) d *= longest / d.Length();
            ends.AddRange([(a, d), (b, -d)]);
            var state = (since < 0 ? 1 : 0.85f * left, 1 - 0.3f * strength * rise * rise, -strength * MathF.Sqrt(rise));
            growing.AddRange([state, state]);
        }
        var areas = here.Areas.Select(a =>
        {
            var line = new Vector3[a.wall.Length];
            for (int i = 0; i < line.Length; i++) line[i] = i == 0 ? place[a.wall[0]] : line[i - 1] + Offset(place[a.wall[i - 1]], place[a.wall[i]]);
            return (line, a.color);
        }).ToArray();
        return new Scene(here.Step, is3D, box, here.Caption, place, middle, radius, color, solid, whole, [.. ends], [.. growing], glow) { Hidden = hidden, Clear = clear, Outline = around, Rings = rings, Areas = areas, Bubble = BubbleMiddles(here.Skins, place) };
    }

    /// <summary>Seconds in which an atom lights up before it is caught, and in which the ring around a new bond spreads.</summary>
    const float Lead = 0.9f, RingTime = 0.7f;
    /// <summary>Steps between two pictures from which on bonds are not drawn longer than they are.</summary>
    const float SlowPace = 45;

    /// <summary>
    /// Draws free atoms that are about to be caught brighter and a little further away. When the bond forms, it is long and thin
    /// and pulls the atom in like a spring.
    /// </summary>
    /// <returns>Where the atoms are drawn and, for each such bond, the seconds since it formed and how much it is still stretched.</returns>
    (Vector3[] drawn, Dictionary<(int a, int b), (float since, float pull, float strength)> catches) Catch(int picture, float[] solid, (int a, int b, float growth, Vector3 turns)[] sticks)
    {
        var catches = new Dictionary<(int, int), (float, float, float)>();
        foreach (var (a, b, at, strength) in meetings)
        {
            float rise = Math.Clamp(1 + (float)((picture - at) / look.PicturesPerSecond) / Lead, 0, 1) * strength;
            (solid[a], solid[b]) = (Math.Max(solid[a], rise), Math.Max(solid[b], rise));
        }
        if (arrivals.Count == 0) return (shown, catches);
        var drawn = (Vector3[])shown.Clone();
        var near = new Near(shown, solid, box, is3D, 2.4f + (float)look.Stretch);
        var turnsOf = sticks.ToDictionary(s => (s.a, s.b), s => s.turns);
        foreach (var (atom, partners, at, strength) in arrivals)
        {
            float since = (float)((picture - at) / look.PicturesPerSecond);
            if (since < -Lead) continue;
            Vector3 From(int partner) => turnsOf.TryGetValue(atom < partner ? (atom, partner) : (partner, atom), out var turns) ? (atom < partner ? 1 : -1) * (shown[Math.Min(atom, partner)] - shown[Math.Max(atom, partner)] + turns) : Offset(shown[partner], shown[atom]);
            var d = From(partners[0]);
            if (partners.Length > 1)
            {
                // It comes between two atoms, so it is kept beside the line that connects them.
                var between = From(partners[1]);
                var line = d - between;
                d = (d + between) / 2;
                if (line.Length() > 1e-3f) d -= line * Vector3.Dot(d, line) / line.LengthSquared();
                if (d.Length() < 0.05f) d = 0.05f * Vector3.Normalize(Vector3.Cross(line, AxisFor(line)));
            }
            float rise = Math.Clamp(1 + since / Lead, 0, 1), distance = d.Length();
            rise = rise * rise * (3 - 2 * rise);
            // Held for a moment, then a spring that swings only a little.
            float pull = since < 0.1f ? rise : MathF.Exp(-6 * (since - 0.1f)) * MathF.Cos(7.5f * (since - 0.1f));
            pull *= strength;
            if (since < 0) solid[atom] = Math.Max(solid[atom], rise * Math.Min(1, 2 * strength) * solid[partners[0]]);
            if (distance > 1e-3f)
            {
                if (!rooms.TryGetValue((atom, at), out var room)) rooms[(atom, at)] = room = RoomFor(atom, partners[0], d, at, near);
                float hold = pull * Math.Max(0, bondLength + room.hold - distance);
                drawn[atom] += Vector3.Transform(d / distance * (distance + hold), Matrix4x4.CreateFromAxisAngle(AxisFor(d), room.angle * Math.Clamp(pull, 0, 1))) - d;
                // Others may still come too close on the way.
                for (int round = 0; round < 3; round++)
                    foreach (int i in near.To(shown[atom]))
                        if (i != atom && solid[i] > 0.5f && !partners.Contains(i) && Offset(drawn[i], drawn[atom]) is var gap && gap.Length() is > 1e-3f and < Distance and var close)
                            drawn[atom] += gap * ((Distance - close) / close * strength * (since < 0 ? rise : 1));
            }
            foreach (int partner in partners) catches[atom < partner ? (atom, partner) : (partner, atom)] = (since, Math.Clamp(pull, 0, 1), strength);
        }
        return (drawn, catches);
    }

    /// <summary>Seconds in which a bond glows before it breaks, and in which the parts are drawn back to where they are.</summary>
    const float Tear = 0.6f, Return = 0.7f;
    const int LargestPart = 14;

    /// <summary>
    /// Draws the two parts further from each other when a bond breaks, the smaller one more than the larger one, and keeps freed
    /// atoms bright for a moment.
    /// </summary>
    /// <returns>For each bond that is about to break or has broken lately, the seconds since then.</returns>
    Dictionary<(int a, int b), (float since, float strength)> Separate(int picture, float[] solid, ref Vector3[] drawn)
    {
        var breaks = new Dictionary<(int, int), (float, float)>();
        if (partings.Count == 0) return breaks;
        var clear = (float[])solid.Clone();
        var moved = (Vector3[])drawn.Clone();
        foreach (var p in partings)
        {
            float since = (float)((picture - p.Picture) / look.PicturesPerSecond);
            if (since < -Tear || picture >= p.Again) continue;
            breaks[(p.A, p.B)] = (since, p.Strength * p.Clear);
            foreach (var side in new[] { p.SideA, p.SideB })
                if (side.Length == 1 && since >= 0) solid[side[0]] = Math.Max(solid[side[0]], p.Strength * p.Clear * (1 - Smooth((since - 0.5f) / 1.1f)));
            if (p.SideA.Length + p.SideB.Length == 0) continue;

            if (p.Room is not { } room)
            {
                var d = Offset(drawn[p.B], drawn[p.A]);
                if (d.Length() < 1e-3f) continue;
                p.Direction = d / d.Length();
                room = RoomFor(p, drawn, clear);
                if (since >= 0) p.Room = room;
            }
            // A little before it breaks, all the way at once, and then slowly back.
            float push = since < 0 ? 0.35f * Smooth(1 + since / Tear) : since < 0.12f ? 0.35f + 0.65f * Smooth(since / 0.12f) : MathF.Exp(-(since - 0.12f) / Return);
            var shift = p.Direction * (push * p.Strength * p.Clear);
            foreach (int i in p.SideA) moved[i] += shift * room.a;
            foreach (int i in p.SideB) moved[i] -= shift * room.b;
        }
        drawn = moved;
        return breaks;

        static float Smooth(float x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }
    }

    /// <summary>How far each part can be moved before it covers another highlighted atom. The smaller part goes further.</summary>
    (float a, float b) RoomFor(Parting p, Vector3[] at, float[] clear)
    {
        var parts = p.SideA.Concat(p.SideB).ToHashSet();
        var others = Enumerable.Range(0, at.Length).Where(i => clear[i] > 0.5f && !parts.Contains(i)).ToArray();
        float Free(int[] side, Vector3 direction)
        {
            float room = 0;
            while (side.Length > 0 && room < look.Snap && side.All(i => others.All(o => Offset(at[i] + direction * (room + 0.1f), at[o]).Length() is var gap && (gap > 0.9f || gap >= Offset(at[i], at[o]).Length())))) room += 0.1f;
            return room;
        }
        float snap = (float)look.Snap, a = Free(p.SideA, p.Direction), b = Free(p.SideB, -p.Direction);
        float wanted = p.SideA.Length == 0 ? 0 : p.SideB.Length == 0 ? snap : snap * p.SideB.Length / (p.SideA.Length + p.SideB.Length);
        a = Math.Min(a, Math.Max(wanted, snap - b)); // what one side has no room for, the other one takes over
        return (a, Math.Min(b, snap - a));
    }

    /// <summary>How far an atom can be held back from its partner without covering other highlighted atoms, and by which angle it is then turned aside.</summary>
    (float angle, float hold) RoomFor(int atom, int partner, Vector3 d, int picture, Near near)
    {
        var at = moments.LastOrDefault(m => m.Picture <= picture)?.At;
        if (at is null || !pictures.TryGetValue(picture, out var then)) return (0, 0);
        var axis = AxisFor(d);
        var others = near.To(shown[partner]).Where(i => then.Solid[i] > 0 && i != atom && i != partner && Offset(at[partner], at[i]).Length() < 2.2f + look.Stretch).ToArray();
        var best = (angle: 0f, hold: 0f);
        foreach (float angle in new[] { 0, 0.3f, -0.3f, 0.6f, -0.6f })
        {
            var direction = Vector3.Transform(Vector3.Normalize(d), Matrix4x4.CreateFromAxisAngle(axis, angle));
            // The way must be free, not only its end.
            float hold = 0;
            while (hold < look.Stretch && others.All(i => Offset(at[partner] + direction * (bondLength + hold + 0.1f), at[i]).Length() > 0.95f)) hold += 0.1f;
            if (hold > best.hold + 0.3f) best = (angle, Math.Min(hold, (float)look.Stretch));
        }
        return best;
    }

    /// <summary>Finds the visible atoms around a point without looking at all of them.</summary>
    sealed class Near
    {
        readonly Dictionary<(int, int, int), List<int>> cells = [];
        readonly Vector3 box;
        readonly int nx, ny, nz;

        /// <param name="reach">Everything within this distance is found, and some atoms further away.</param>
        public Near(Vector3[] at, float[] solid, Vector3 box, bool is3D, float reach)
        {
            this.box = box;
            (nx, ny, nz) = ((int)Math.Max(1, box.X / reach), (int)Math.Max(1, box.Y / reach), is3D ? (int)Math.Max(1, box.Z / reach) : 1);
            for (int i = 0; i < at.Length; i++)
            {
                if (solid[i] <= 0) continue;
                var cell = CellOf(at[i]);
                if (!cells.TryGetValue(cell, out var mine)) cells[cell] = mine = [];
                mine.Add(i);
            }
        }

        static int Wrap(int v, int size) => (v % size + size) % size;
        (int, int, int) CellOf(Vector3 p) => (Wrap((int)MathF.Floor(p.X / box.X * nx), nx), Wrap((int)MathF.Floor(p.Y / box.Y * ny), ny), nz == 1 ? 0 : Wrap((int)MathF.Floor(p.Z / box.Z * nz), nz));

        public IEnumerable<int> To(Vector3 p)
        {
            var (x, y, z) = CellOf(p);
            // Few cells along an axis: each of them once.
            foreach (int cx in Around(x, nx)) foreach (int cy in Around(y, ny)) foreach (int cz in Around(z, nz))
                if (cells.TryGetValue((cx, cy, cz), out var mine)) foreach (int i in mine) yield return i;
        }
        static IEnumerable<int> Around(int c, int size) => size < 3 ? Enumerable.Range(0, size) : [Wrap(c - 1, size), c, Wrap(c + 1, size)];
    }

    Vector3 AxisFor(Vector3 d) => is3D && Vector3.Cross(d, Vector3.UnitX) is var c && c.Length() > 0.1f * d.Length() ? Vector3.Normalize(c) : Vector3.UnitZ;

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
    static (Vector3[] place, Vector3[] middle) Gather(Topology now, Vector3[] drawn)
    {
        int n = drawn.Length;
        var place = (Vector3[])drawn.Clone();
        var middle = (Vector3[])drawn.Clone();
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
                    place[j] = place[i] + drawn[j] - drawn[i] - turns;
                    members.Add(j);
                }
            }
            foreach (int i in members) middle[i] = total / members.Count;
        }
        return (place, middle);
    }
}
