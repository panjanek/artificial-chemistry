using System.IO.Compression;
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
    /// The colour "family", also for lines, is like "own", but close to that of the cell from which it came (see <see cref="Record"/>).
    /// </summary>
    public IReadOnlyList<(string element, string color)> Fill { get; init; } = [];
    /// <summary>The cells of the whole run as they were recorded. Each of them then has the same number, and so the same colour, in every shot of this run.</summary>
    public IReadOnlyList<Cell> Record { get; init; } = [];
    /// <summary>How brightly the two cells shine for a moment when one divides, if there is something inside both; 0 for not at all. Needs the record.</summary>
    public double Divisions { get; init; }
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
/// The joint between two pieces of a shot that are drawn at the same time. Atoms that are packed tightly can be kept from overlapping in several
/// ways, and both pieces may have found different ones. So in the last pictures before the joint, the atoms of the first piece move to where they
/// are in the second one, which has calculated these pictures as well. Without edges of the box, a loose molecule can also be drawn at another side of it,
/// because the second piece does not know everything that was before. So it draws these pictures as well, and the first piece fades into them.
/// </summary>
public sealed class Joint(int picture, int length)
{
    /// <summary>How many pictures before the joint are made by both pieces.</summary>
    public int Length => length;
    readonly TaskCompletionSource<byte[]>[] images = [.. Enumerable.Range(0, length).Select(_ => new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously))];

    /// <summary>The second piece has drawn a picture before the joint. It is kept until the first piece gets there, so it is packed.</summary>
    public void Show(int k, Image image)
    {
        using var packed = new MemoryStream();
        using (var packer = new ZLibStream(packed, CompressionLevel.Fastest)) packer.Write(image.Pixels);
        images[k - picture + length].TrySetResult(packed.ToArray());
    }

    /// <summary>Shortly before the joint, the pictures of the first piece fade into those of the second one.</summary>
    public void Blend(int k, Image image)
    {
        if (!Holds(k)) return;
        byte[] packed = images[k - picture + length].Task.GetAwaiter().GetResult(), other = new byte[image.Pixels.Length];
        images[k - picture + length] = new(); // free the memory
        using (var unpacker = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress)) unpacker.ReadExactly(other);
        float share = Share(k);
        for (int i = 0; i < other.Length; i++) image.Pixels[i] = (byte)(image.Pixels[i] + (other[i] - image.Pixels[i]) * share + 0.5f);
    }

    readonly TaskCompletionSource<(int[] atoms, Vector3[] at)>[] places = [.. Enumerable.Range(0, length).Select(_ => new TaskCompletionSource<(int[], Vector3[])>(TaskCreationOptions.RunContinuationsAsynchronously))];

    internal bool Holds(int k) => k >= picture - length && k < picture;

    internal float Share(int k) => (k - picture + length + 1f) / (length + 1) is var x ? x * x * (3 - 2 * x) : 0;

    internal void Give(int k, float[] solid, Vector3[] shown)
    {
        int[] atoms = [.. Enumerable.Range(0, solid.Length).Where(i => solid[i] > 0)];
        places[k - picture + length].TrySetResult((atoms, [.. atoms.Select(i => shown[i])]));
    }

    /// <summary>Waits until the second piece has got there.</summary>
    internal (int[] atoms, Vector3[] at) Take(int k)
    {
        var result = places[k - picture + length].Task.GetAwaiter().GetResult();
        places[k - picture + length] = new(); // free the memory
        return result;
    }

    /// <summary>The second piece will not get there, so the first one must not wait for it.</summary>
    public void Cancel()
    {
        foreach (var place in places) place.TrySetCanceled();
        foreach (var image in images) image.TrySetCanceled();
    }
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
    sealed record Topology(long Step, string Caption, (int a, int b)[] Bonds, Vector3[] Turns, float[] Solid, Vector3[] Color, Vector3[] Clear, Vector3[] Outline, (int[] wall, int cell, Vector3 color)[] Areas, Homes? Homes);
    /// <summary>For each atom the number of the cell with which it is drawn, or 0, and whether it belongs to a wall.</summary>
    sealed record Homes(int[] Of, bool[] IsWall);
    /// <summary>In 3D: for each atom the number of the cell whose colour it has as a part of a wall, or else the colour itself, if any.</summary>
    sealed record Skins(long Step, Homes Homes, int[] Number, Vector3?[] Color);
    /// <summary>What a moment says about molecules and cells. <see cref="Number"/> is that of each molecule, and <see cref="Alive"/> the walls with something inside.</summary>
    sealed record Census(MoleculeAnalysis Analysis, int[] Size, int[] Painted, int[] Outlined, int[] Filled, int[] FirstId, List<Compartment> Cells, int[] Number, HashSet<int> Alive);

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
    /// <summary>Everything that takes a certain time was chosen for 30 pictures per second. This is how many of those pictures pass from one picture to the next.</summary>
    readonly double tick = 30 / look.PicturesPerSecond;
    /// <summary>The share for one picture, if something comes closer to its aim by this share in 1/30 second.</summary>
    float Share(float share) => tick == 1 ? share : 1 - (float)Math.Pow(1 - share, tick);
    Vector3 box;
    bool is3D;
    float[] radius = [];
    bool[] whole = [], hidden = [];
    Vector3[] shown = [], before = [];

    /// <summary>The number of the first picture, if this is only a piece of a shot.</summary>
    public int First { get; init; }
    /// <summary>The joints with the pieces before and after this one.</summary>
    public Joint? Start { get; init; }
    public Joint? End { get; init; }

    static (int, Vector3?)[] Resolve(IReadOnlyList<(string element, string color)> list, Recipe recipe) =>
        [.. list.Select(p => (recipe.Elements.Keys.ToList().IndexOf(p.element) is >= 0 and var i ? i : throw new RecipeException($"unknown element '{p.element}'"), p.color is "own" or "mix" or "family" ? (Vector3?)null : Colors.FromHex(p.color)))];
    readonly CellHistory history = new(look.Record, recipe.Space.Dim == 3 ? 255 : 50); // blue next to red threads, otherwise orange
    readonly bool families = look.Paint.Concat(look.Outline).Concat(look.Fill).Any(p => p.color == "family");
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
            if (picture < 0) // before the first picture
            {
                Follow(engine);
                k++;
                continue;
            }
            Read(engine, picture, (float)(following - picture));
            k++;
            for (; next < count && next + reach <= picture; next++) yield return Compose(next);
        }
        for (; next < count; next++) yield return Compose(next);
    }

    /// <summary>
    /// Samples before the first picture, for a video that begins in the middle of a shot. Where a cell is drawn depends on where it has been since
    /// the beginning of the shot, and the colour of a wall in 3D on what it was part of shortly before.
    /// </summary>
    /// <param name="saved">Steps that can be looked at without calculating anything.</param>
    public static List<(long step, double picture)> Before(long first, long step, IEnumerable<long> saved)
    {
        long close = Math.Max(first, step - ChangeSteps - 3 * SkinSteps);
        var steps = new List<long> { first };
        foreach (long s in saved.Order()) if (s < close && s >= steps[^1] + 1000) steps.Add(s); // cells do not get far in this time
        for (long s = close; s < step; s += SkinSteps) steps.Add(s);
        return [.. steps.Distinct().Where(s => s < step).Select(s => (s, -1.0))];
    }

    void Follow(Engine engine)
    {
        Begin(engine);
        if (fill.Length == 0) return;
        var homes = Inspect(engine, LongAgo, out var census);
        if (homes is null) return;
        var at = new Vector3[engine.AtomCount];
        for (int i = 0; i < at.Length; i++) at[engine.Id(i)] = engine.Position(i);
        MoveMiddles(homes, at);
    }

    void Begin(Engine engine)
    {
        if (radius.Length > 0) return;
        int n = engine.AtomCount;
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

    /// <summary>Finds molecules and cells, and gives them their numbers.</summary>
    /// <returns>With which cell each atom is drawn; null if cells do not matter.</returns>
    Homes? Inspect(Engine engine, int picture, out Census census)
    {
        int n = engine.AtomCount;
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
        // Always at the same steps, wherever a piece of a shot begins.
        if (is3D && fill.Length > 0 && (skins is null || engine.Step / SkinSteps != skins.Step / SkinSteps)) skins = FindSkins(engine, analysis, filled, picture);
        int[] number = paint.Concat(outline).Concat(fill).Any(p => p.color is null) || cells.Count > 0 ? Number(engine, analysis, firstId, [.. cells.Select(c => analysis.MoleculeOf[c.Wall[0]])]) : firstId;
        var alive = cells.Where(c => c.Molecules > 0 || cells.Any(inner => inner.In >= 0 && cells[inner.In] == c)).Select(c => analysis.MoleculeOf[c.Wall[0]]).ToHashSet();
        census = new(analysis, size, painted, outlined, filled, firstId, cells, number, alive);
        if (is3D || fill.Length == 0) return skins?.Homes;

        int CellOf(int molecule) => number[molecule] + (history.IsEmpty ? 1 : 0); // without a record, the first number is 0
        bool isFirst = met.Count == 0;
        foreach (int molecule in cells.Select(c => analysis.MoleculeOf[c.Wall[0]]).Distinct()) Meet(CellOf(molecule), engine.Step, alive.Contains(molecule), isFirst ? LongAgo : picture);
        // What is in a cell belongs to it, also if it is in another cell inside. So it is drawn with the outermost one.
        var homeOf = new Dictionary<int, int>();
        foreach (var c in cells)
        {
            var outer = c;
            for (int k = 0; outer.In >= 0 && k < cells.Count; k++) outer = cells[outer.In];
            int home = CellOf(analysis.MoleculeOf[outer.Wall[0]]);
            homeOf[analysis.MoleculeOf[c.Wall[0]]] = home;
            foreach (int atom in c.Members) homeOf[analysis.MoleculeOf[atom]] = home;
        }
        int[] now = new int[n];
        var isWall = new bool[n];
        for (int i = 0; i < n; i++)
            if (engine.BondCount(i) > 0) (now[engine.Id(i)], isWall[engine.Id(i)]) = (homeOf.GetValueOrDefault(analysis.MoleculeOf[i]), filled[analysis.MoleculeOf[i]] < int.MaxValue);
        return new(Settle(engine, now), isWall);
    }

    /// <summary>With which cell each atom is drawn, and since when this is so.</summary>
    int[] home = [];
    long[] homeSince = [];

    /// <summary>
    /// A wall may open for a moment, or two cells may seem to be one. What belongs to a cell stays with it as long as the cell cannot be found.
    /// Otherwise, whatever is beyond the edge of the box would jump to the other side.
    /// </summary>
    /// <param name="now">For each atom, the cell to which it belongs at this moment, or 0.</param>
    int[] Settle(Engine engine, int[] now)
    {
        int n = now.Length;
        if (home.Length == 0) (home, homeSince) = (new int[n], new long[n]);
        home = (int[])home.Clone();
        var present = now.ToHashSet();
        for (int i = 0; i < n; i++)
        {
            int id = engine.Id(i), cell = now[id];
            if (engine.BondCount(i) == 0) home[id] = 0;
            else if (cell == home[id] || home[id] == 0 || present.Contains(home[id]) || cell > 0 && engine.Step - homeSince[id] > ChangeSteps) (home[id], homeSince[id]) = (cell, engine.Step);
        }
        return home;
    }

    /// <summary>The middle of each cell, by its number. It goes on beyond the edges of the box.</summary>
    readonly Dictionary<int, Vector3> middleOf = [];

    /// <summary>Moves the middles to where the walls are. A cell that is new begins at the side of its mother.</summary>
    void MoveMiddles(Homes homes, Vector3[] at)
    {
        int most = homes.Of.Max();
        if (most == 0) return;
        var (from, sum, count) = (new Vector3[most + 1], new Vector3[most + 1], new int[most + 1]);
        for (int i = 0; i < at.Length; i++)
        {
            int cell = homes.Of[i];
            if (cell == 0 || !homes.IsWall[i]) continue;
            if (count[cell]++ == 0) from[cell] = middleOf.TryGetValue(cell, out var m) ? m : middleOf.TryGetValue(history.MotherOf(cell), out m) ? m + Offset(m, at[i]) : at[i];
            sum[cell] += Offset(from[cell], at[i]);
        }
        for (int cell = 1; cell <= most; cell++)
        {
            if (count[cell] == 0) continue;
            var middle = from[cell] + sum[cell] / count[cell];
            middleOf[cell] = middleOf.ContainsKey(cell) || middleOf.ContainsKey(history.MotherOf(cell)) ? middle : box / 2 + Offset(box / 2, middle);
        }
    }

    /// <summary>Instead of the number of a picture: before the first one.</summary>
    const int LongAgo = int.MinValue / 2;
    readonly HashSet<int> met = [];
    readonly List<(int cell, int mother, int picture)> births = [];

    /// <summary>Notes when a cell is there for the first time.</summary>
    void Meet(int cell, long step, bool alive, int picture)
    {
        if (met.Add(cell) && alive && history.IsCell(cell) && history.CanBeNew(cell, step) && history.MotherOf(cell) is > 0 and var mother) births.Add((cell, mother, picture));
    }

    /// <summary>The colour that is different for each cell or molecule. In a family, a daughter at first looks like her mother.</summary>
    Vector3 OwnColor(int number, int picture)
    {
        const float Blend = 1.6f; // seconds
        if (!families) return Colors.Distinct(number);
        var own = Family(number);
        int birth = births.FindIndex(b => b.cell == number);
        return birth < 0 ? own : Vector3.Lerp(Family(births[birth].mother), own, Smooth((float)((picture - births[birth].picture) / look.PicturesPerSecond / Blend)));

        // A cell that the record does not know looks like the one that it came from.
        Vector3 Family(int cell) => history.ColorOf(cell) ?? (kinOf.TryGetValue(cell, out int kin) ? Family(kin) : Colors.Distinct(cell));
    }
    readonly Dictionary<int, int> kinOf = [];

    /// <summary>Seconds in which the light of a division gets brighter, and in which it fades. It begins when there are two cells. Before, it would be around both halves, and then jump.</summary>
    const float Rise = 0.3f, Fade = 0.55f;

    /// <summary>How brightly a cell shines because of a division, from 0 to 1.</summary>
    float Shine(int cell, int picture)
    {
        float most = 0;
        foreach (var (daughter, mother, at) in births)
            if (daughter == cell || mother == cell)
            {
                float age = (float)((picture - at) / look.PicturesPerSecond);
                most = Math.Max(most, age < Rise ? Smooth(age / Rise) : MathF.Exp(-(age - Rise) * (age - Rise) / (2 * Fade * Fade)));
            }
        return most < 0.01f ? 0 : most * (float)Math.Min(1, look.Divisions);
    }

    static float Smooth(float x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    void Read(Engine engine, double picture, float share)
    {
        int n = engine.AtomCount;
        Begin(engine);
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

        int now = (int)picture;
        var homes = Inspect(engine, now, out var census);
        var (analysis, size, painted, outlined, filled, firstId, cells, number, alive) = census;
        var ownColor = new Dictionary<int, Vector3>();
        Vector3 ColorOf(int cell) => ownColor.TryGetValue(cell, out var c) ? c : ownColor[cell] = OwnColor(cell, now);
        Vector3 Own(int molecule) => filled[molecule] < int.MaxValue && !alive.Contains(molecule) ? EmptyColor : ColorOf(number[molecule] < 0 ? firstId[molecule] : number[molecule]);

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
            var skin = skins?.Number[id] > 0 ? ColorOf(skins.Number[id]) : skins?.Color[id];
            if (skin is { } s) (color[id], clear[id]) = (Vector3.Lerp(color[id], s, SkinShare), Vector3.Lerp(clear[id], s, SkinShare));
            if (skin != EmptyColor) clear[id] = Colors.Vivid(clear[id], (float)look.Vivid); // the grey of an empty bubble stays grey
            if (bonded && outlined[molecule] < int.MaxValue) around[id] = outline[outlined[molecule]].color ?? Own(molecule);
            for (int k = 0; k < engine.BondCount(i); k++)
                if (engine.Id(engine.Bond(i, k)) is var partner && partner > id) bonds.Add((id, partner));
        }
        if (pictures.TryGetValue(now - 1, out var previous))
        {
            // In a time lapse, flashes would be all over the place.
            float pace = (float)((engine.Step - previous.Step) / tick), strength = Math.Clamp(MathF.Sqrt(6f / Math.Max(1, pace)), 0, 1);
            foreach (var (a, b) in bonds.Except(previous.Bonds)) flashes.Add((a, b, now, strength, true));
            // Pulling atoms in and apart takes longer than they stay there in a time lapse, so that is only done at a slow pace.
            float drama = strength * Math.Clamp((SlowPace - pace) / 25f, 0, 1);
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
            .Select(c => (c.Wall.Select(engine.Id).ToArray(), homes!.Of[engine.Id(c.Wall[0])], fill[filled[analysis.MoleculeOf[c.Wall[0]]]].color ?? (mixed.Contains(recipe.Elements.Keys.ElementAt(fill[filled[analysis.MoleculeOf[c.Wall[0]]]].element)) ? Mix(c) : Own(analysis.MoleculeOf[c.Wall[0]])))).ToArray();
        pictures[now] = new(engine.Step, Scene.MakeCaption(engine, analysis), [.. bonds], [.. bonds.Select(b => at[b.Item2] - at[b.Item1] - Offset(at[b.Item1], at[b.Item2]))], solid, color, clear, around, areas, homes);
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
    Vector3?[] cellMiddle = [];

    /// <summary>
    /// A wall may open for a moment, or two of them may join for a moment. So an atom keeps its colour until something else has been true for a
    /// while. Only a bubble that is new gets its colour at once. Walls that stay open and bubbles that stay empty are grey.
    /// </summary>
    Skins FindSkins(Engine engine, MoleculeAnalysis analysis, int[] filled, int picture)
    {
        int n = engine.AtomCount;
        var found = Bubbles.Find(engine, analysis, out int[] bubbleOf);
        var bubbleOfId = new int[n];
        var isWall = new bool[n];
        for (int i = 0; i < n; i++) bubbleOfId[engine.Id(i)] = bubbleOf[i];
        var walls = found.SelectMany(b => b.Wall).Select(a => analysis.MoleculeOf[a]).ToHashSet();
        for (int i = 0; i < n; i++) isWall[engine.Id(i)] = walls.Contains(analysis.MoleculeOf[i]);
        int[] memory = [.. found.Select(b => b.Wall.Select(a => home.Length == 0 ? 0 : home[engine.Id(a)]).Where(c => c > 0).GroupBy(c => c).MaxBy(g => g.Count())?.Key ?? 0)];
        int[] numberOf = Recognize(engine.Step, [.. found.Select(b => b.Wall.Length)], memory, (b, atom) => bubbleOfId[atom] == b);
        bool isFirst = met.Count == 0;
        for (int b = 0; b < found.Count; b++) Meet(numberOf[b], engine.Step, found[b].Molecules > 0, isFirst ? LongAgo : picture);
        if (worn.Length == 0) worn = new (int, Vector3, long)?[n];
        var kind = new (int number, Vector3 color)?[found.Count];
        for (int b = 0; b < found.Count; b++)
        {
            var element = engine.ElementOf(found[b].Wall[0]);
            var entry = fill.Where(f => f.element == element).ToArray();
            if (entry.Length == 0) continue;
            if (entry[0].color is { } always) kind[b] = (Fixed, always);
            else if (found[b].Molecules == 0) kind[b] = (Empty, EmptyColor);
            else kind[b] = (numberOf[b], default);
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
        var now = new int[n];
        var isShell = new bool[n];
        for (int i = 0; i < n; i++) (now[engine.Id(i)], isShell[engine.Id(i)]) = (bubbleOf[i] < 0 ? 0 : numberOf[bubbleOf[i]], filled[analysis.MoleculeOf[i]] < int.MaxValue);
        return new(engine.Step, new(Settle(engine, now), isShell), [.. worn.Select(w => w?.number ?? 0)], color);
    }

    /// <summary>
    /// Finds out which cell each wall is. It is the one that it was before, unless this cell has divided, so that several walls could be it, or
    /// the record of the run says that it is a new one. The record can also be mistaken, if two cells seem to be one at that moment. Then it has
    /// the number of another wall.
    /// </summary>
    /// <param name="memory">For each wall, the cell from which most of its atoms come, or 0.</param>
    /// <param name="contains">Whether a wall contains an atom, by its permanent number.</param>
    int[] Recognize(long step, int[] size, int[] memory, Func<int, int, bool> contains)
    {
        var number = new int[size.Length];
        var taken = new HashSet<int>();
        int[] largestFirst = [.. Enumerable.Range(0, size.Length).OrderByDescending(w => size[w])];
        int[] recorded = [.. Enumerable.Range(0, size.Length).Select(w => history.NumberOf(step, atom => contains(w, atom)))];
        Give(w => memory[w] <= history.Last && memory.Count(m => m == memory[w]) == 1 && (recorded[w] == 0 || memory.Contains(recorded[w])) ? memory[w] : 0);
        Give(w => recorded[w]);
        Give(w => memory[w]);
        Give(w => history.NextNumberOf(step, atom => contains(w, atom)));
        lastNumber = Math.Max(lastNumber, history.Last);
        Give(w =>
        {
            while (taken.Contains(++lastNumber)) { }
            if (memory[w] > 0) kinOf[lastNumber] = memory[w];
            return lastNumber;
        });
        return number;

        void Give(Func<int, int> find)
        {
            foreach (int w in largestFirst) if (number[w] == 0 && find(w) is > 0 and var cell && taken.Add(cell)) number[w] = cell;
        }
    }

    /// <summary>The middle of each cell, for each of its atoms, as it is drawn.</summary>
    Vector3?[]? CellMiddles(Homes? homes, Vector3[] at)
    {
        if (homes is null) return null;
        MoveMiddles(homes, at);
        if (cellMiddle.Length == 0) cellMiddle = new Vector3?[at.Length];
        for (int i = 0; i < at.Length; i++)
        {
            if (homes.Of[i] is not (> 0 and var cell) || !middleOf.TryGetValue(cell, out var middle)) { cellMiddle[i] = null; continue; }
            // Gradually, unless the new cell is drawn at the other side of the box.
            if (cellMiddle[i] is { } before && (Offset(before, middle) - (middle - before)).Length() < 1) middle = before + Share(SkinPace) * (middle - before);
            cellMiddle[i] = middle;
        }
        return (Vector3?[])cellMiddle.Clone();
    }

    /// <summary>For each visible atom, where the middle of its molecule was drawn in the last picture.</summary>
    Vector3?[] lastMiddle = [];

    /// <summary>
    /// Where visible molecules outside of cells are, if the box has no edge: each goes on from where it was. So what comes out of a cell that
    /// has grown beyond the edge of the box stays near it. New ones are where the nearest atom of a cell is. In 3D, it takes a while until it is
    /// known in which cell a new molecule is, and then it must already be at the right place.
    /// </summary>
    Vector3?[]? LooseMiddles(Homes? homes, Vector3?[]? cellMiddles, Vector3[] place, Vector3[] middle, float[] solid)
    {
        if (homes is null || cellMiddles is null || middleOf.Count == 0) return null;
        int n = middle.Length;
        if (lastMiddle.Length == 0) lastMiddle = new Vector3?[n];
        var (now, loose) = (new Vector3?[n], new Vector3?[n]);
        var places = new Dictionary<Vector3, Vector3>();
        bool IsLoose(int i) => cellMiddles[i] is null && solid[i] > 0.01f;
        var looseOnes = Enumerable.Range(0, n).Where(IsLoose).Select(i => middle[i]).ToHashSet();
        for (int i = 0; i < n; i++)
            if (cellMiddles[i] is { } cell)
            {
                now[i] = cell + Offset(cell, middle[i]);
                // What is new in a wall is where the rest of its molecule is.
                if (looseOnes.Contains(middle[i])) places.TryAdd(middle[i], now[i]!.Value);
            }
        for (int i = 0; i < n; i++)
            if (IsLoose(i) && lastMiddle[i] is { } last) places.TryAdd(middle[i], last + Offset(last, middle[i]));
        foreach (var own in looseOnes)
        {
            if (places.ContainsKey(own)) continue;
            var (nearest, distance) = (-1, float.MaxValue);
            for (int i = 0; i < n; i++)
                if (cellMiddles[i] is not null && homes.IsWall[i] && Offset(own, place[i]).LengthSquared() is var d && d < distance) (nearest, distance) = (i, d);
            places[own] = nearest < 0 ? box / 2 + Offset(box / 2, own) : cellMiddles[nearest]!.Value is var cell ? cell + Offset(cell, place[nearest]) + Offset(place[nearest], own) : default;
        }
        for (int i = 0; i < n; i++) if (IsLoose(i)) now[i] = loose[i] = places[middle[i]];
        lastMiddle = now;
        return loose;
    }

    /// <summary>For each visible atom, where it was in the last picture if the box has no edge, how far from there it is still drawn, and how visible it is.</summary>
    Vector3?[] lastPlace = [];
    Vector3[] aside = [];
    float[] presence = [];

    /// <summary>
    /// Each cell is drawn once, so what leaves one of them and joins another one may have to get to the other side of the box. It does not jump, but fades
    /// where it was and comes back where it is now.
    /// </summary>
    (Vector3[] aside, float[] presence)? Cross(Homes? homes, Vector3?[]? cellMiddles, Vector3?[]? loose, Vector3[] place, Vector3[] middle)
    {
        const float CrossTime = 0.3f; // seconds for fading, and again for coming back
        if (homes is null || cellMiddles is null || loose is null) return null;
        int n = place.Length;
        if (lastPlace.Length == 0) (lastPlace, aside, presence) = (new Vector3?[n], new Vector3[n], [.. Enumerable.Repeat(1f, n)]);
        float pace = 1 / (CrossTime * (float)look.PicturesPerSecond);
        var planned = new Vector3?[n];
        for (int i = 0; i < n; i++) planned[i] = cellMiddles[i] is { } cell ? cell + Offset(cell, place[i]) : loose[i] is { } own ? own + place[i] - middle[i] : null;
        var now = NextToWalls(homes, cellMiddles, planned, place, middle);
        var all = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            if (now[i] is not { } at || lastPlace[i] is not { } last) (aside[i], presence[i]) = (default, 1);
            else
            {
                var jump = at - last - Offset(last, at);
                if (jump.Length() > 1) aside[i] -= jump;
                if (aside[i].Length() < 1) (aside[i], presence[i]) = (default, Math.Min(1, presence[i] + pace));
                else if ((presence[i] -= pace) <= 0) (aside[i], presence[i]) = (default, 0);
            }
            all[i] = aside[i] + (now[i] - planned[i] ?? default);
        }
        lastPlace = now;
        return (all, (float[])presence.Clone());
    }

    /// <summary>
    /// A thread can reach from one cell into the next one, and these two may be drawn at different sides. So each part of it is drawn with the wall that it
    /// touches, otherwise it would hang in empty space. Small molecules outside of cells change sides only when they get to another wall.
    /// </summary>
    Vector3?[] NextToWalls(Homes homes, Vector3?[] cellMiddles, Vector3?[] planned, Vector3[] place, Vector3[] middle)
    {
        const float Reach = 8, Touch = 2.5f, Nearer = 2;
        const int Long = 8; // atoms
        int n = place.Length;
        var walls = new float[n];
        var size = new Dictionary<Vector3, int>();
        for (int i = 0; i < n; i++)
            if (homes.IsWall[i] && cellMiddles[i] is not null) walls[i] = 1;
            else if (planned[i] is not null) size[middle[i]] = size.GetValueOrDefault(middle[i]) + 1;
        var near = new Near(place, walls, box, is3D, Reach);
        var now = (Vector3?[])planned.Clone();
        for (int i = 0; i < n; i++)
        {
            if (planned[i] is not { } own || walls[i] > 0 || cellMiddles[i] is not null && size[middle[i]] < Long) continue;
            var keep = lastPlace[i] is { } last ? last + Offset(last, own) : own;
            var (best, nearest, kept) = (own, float.MaxValue, float.MaxValue);
            foreach (int wall in near.To(place[i]))
            {
                var way = Offset(place[wall], place[i]);
                float distance = way.Length();
                if (distance > Reach || distance >= nearest && distance >= kept) continue;
                var at = planned[wall]!.Value + way;
                if (distance < nearest) (best, nearest) = (at, distance);
                if (distance < kept && (at - keep).LengthSquared() < 1) kept = distance;
            }
            bool isLong = size[middle[i]] >= Long;
            if (nearest == float.MaxValue) now[i] = cellMiddles[i] is null ? keep : own;
            else now[i] = nearest < (isLong ? Reach : Touch) && Math.Min(kept, Reach) > nearest + Nearer ? best : keep;
        }
        return now;
    }

    /// <summary>
    /// Numbers for the molecules that they keep while they gain and lose atoms. When one divides, the part with more of its atoms
    /// keeps the number, and the other one gets a new one. If cells are filled, only they get new numbers. With a record, these are the recorded ones.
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
            lastNumber = Math.Max(lastNumber, history.IsEmpty ? n : history.Last);
        }
        numberOf = new int[n];
        var votes = Enumerable.Range(0, n).Where(i => engine.BondCount(i) > 0 && before[engine.Id(i)] >= 0).GroupBy(i => (molecule: analysis.MoleculeOf[i], number: before[engine.Id(i)]))
            .Select(g => (g.Key.molecule, g.Key.number, count: g.Count())).OrderByDescending(v => v.count).ThenBy(v => firstId[v.molecule]).ToArray();
        var taken = new HashSet<int>();
        if (!history.IsEmpty && cells.Count > 0)
        {
            var moleculeOfId = new int[n];
            var size = new int[n];
            for (int i = 0; i < n; i++) size[moleculeOfId[engine.Id(i)] = analysis.MoleculeOf[i]]++;
            var memory = votes.GroupBy(v => v.molecule).ToDictionary(g => g.Key, g => g.First().number);
            int[] walls = [.. cells], found = Recognize(engine.Step, [.. walls.Select(m => size[m])], [.. walls.Select(m => memory.GetValueOrDefault(m))], (w, atom) => moleculeOfId[atom] == walls[w]);
            for (int w = 0; w < walls.Length; w++) taken.Add(number[walls[w]] = found[w]);
        }
        foreach (var v in votes) if (number[v.molecule] < 0 && taken.Add(v.number)) number[v.molecule] = v.number;
        for (int i = 0; i < n; i++)
        {
            int m = analysis.MoleculeOf[i];
            bool bonded = engine.BondCount(i) > 0;
            if (bonded && number[m] < 0 && (fill.Length == 0 || cells.Contains(m))) number[m] = taken.Add(firstId[m]) ? firstId[m] : ++lastNumber;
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
        flashes.RemoveAll(f => f.picture < picture - 45 / tick);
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

        float pull = Share(Pull);
        if (shown.Length == 0) shown = (Vector3[])target.Clone();
        else
            for (int i = 0; i < n; i++)
            {
                shown[i] += target[i] - before[i];
                shown[i] += pull * (target[i] - shown[i]);
            }
        before = target;
        Relax(sticks, solid);
        if (Start?.Holds(First + picture) == true) Start.Give(First + picture, solid, shown);
        if (End?.Holds(First + picture) == true)
        {
            var (atoms, at) = End.Take(First + picture);
            float share = End.Share(First + picture);
            for (int k = 0; k < atoms.Length; k++) shown[atoms[k]] += share * Offset(shown[atoms[k]], at[k]);
        }

        var here = pictures[picture];
        var (drawn, catches) = Catch(picture, solid, sticks);
        var breaks = Separate(picture, solid, ref drawn);
        var (place, middle) = Gather(here, drawn);
        var middles = CellMiddles(here.Homes, place);
        var loose = LooseMiddles(here.Homes, middles, place, middle, solid);
        // The light of a bond is where the picture shows it. Without edges of the box, an atom that a cell has just lost may already be at the other side, invisible.
        (int atom, Vector3 at) Between(int a, int b)
        {
            bool Stays(int i) => (middles?[i] ?? loose?[i]) is not null;
            if (Stays(a) == Stays(b) ? solid[b] > solid[a] + 0.5f : Stays(b)) (a, b) = (b, a);
            return (a, place[a] + Offset(place[a], place[b]) / 2);
        }
        var glow = flashes.Where(f => f.picture <= picture + 6 / tick).Select(f =>
        {
            float age = (float)((picture - f.picture) * tick), strength = f.strength * (age < 0 ? MathF.Exp(-age * age / 6) : MathF.Exp(-age / 9)) * Math.Max(solid[f.a], solid[f.b]);
            var (atom, at) = Between(f.a, f.b);
            return (atom, at, strength, f.formed ? FormedColor : BrokenColor);
        }).Where(f => f.strength > 0.01f).ToArray();
        var rings = catches.Where(c => c.Value.since is >= 0 and < RingTime).Select(c =>
        {
            float share = c.Value.since / RingTime;
            var (atom, at) = Between(c.Key.a, c.Key.b);
            return (atom, at, size: 0.6f + 1.3f * MathF.Sqrt(share), strength: c.Value.strength * (1 - share) * (1 - share), color: Renderer.HotColor);
        }).Concat(breaks.Where(b => b.Value.since is >= 0 and < RingTime && b.Value.strength > 0.01f).Select(b =>
        {
            float share = b.Value.since / RingTime;
            var (atom, at) = Between(b.Key.a, b.Key.b);
            return (atom, at, size: 0.5f + 1.7f * MathF.Sqrt(share), strength: 2.8f * b.Value.strength * (1 - share) * (1 - share), color: Renderer.BreakingColor);
        })).ToArray();
        // The bond that is about to break shines red.
        glow = [.. glow, .. breaks.Where(b => b.Value.since < 0.25f && b.Value.strength > 0.01f).Select(b =>
        {
            var (atom, at) = Between(b.Key.a, b.Key.b);
            return (atom, at, 1.8f * b.Value.strength * (b.Value.since < 0 ? MathF.Pow(1 + b.Value.since / Tear, 2) : 1 - b.Value.since / 0.25f), Renderer.BreakingColor);
        })];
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
            return (line, a.cell, a.color);
        }).ToArray();
        var halos = look.Divisions > 0 && here.Homes is { } homes ? Shining(homes, picture, place, clear, around, areas) : [];
        return new Scene(here.Step, is3D, box, here.Caption, place, middle, radius, color, solid, whole, [.. ends], [.. growing], glow) { Hidden = hidden, Clear = clear, Outline = around, Rings = rings, Areas = areas, CellMiddle = middles, LooseMiddle = loose, Crossing = Cross(here.Homes, middles, loose, place, middle), MiddleByCell = here.Homes is null ? null : new Dictionary<int, Vector3>(middleOf), Halos = halos };
    }

    /// <summary>Makes the walls of cells brighter that have just divided.</summary>
    /// <returns>The light around them: its middle, the radius of the cell, and the colour.</returns>
    (Vector3 at, float radius, Vector3 color)[] Shining(Homes homes, int picture, Vector3[] place, Vector3[] clear, Vector3[] around, (Vector3[] line, int cell, Vector3 color)[] areas)
    {
        var halos = new List<(Vector3, float, Vector3)>();
        foreach (int cell in births.Where(b => Math.Abs(picture - (double)b.picture) < 3 * look.PicturesPerSecond).SelectMany(b => new[] { b.cell, b.mother }).Distinct())
        {
            float shine = Shine(cell, picture), square = 0;
            if (shine == 0 || !middleOf.TryGetValue(cell, out var middle)) continue;
            var (sum, count) = (Vector3.Zero, 0);
            for (int i = 0; i < place.Length; i++)
            {
                if (homes.Of[i] != cell || !homes.IsWall[i]) continue;
                sum += clear[i];
                square += Offset(middle, place[i]).LengthSquared();
                count++;
                clear[i] = Brighter(clear[i], shine);
                around[i] = Brighter(around[i], shine);
            }
            if (count == 0) continue;
            var color = sum / count;
            for (int k = 0; k < areas.Length; k++)
                if (areas[k].cell == cell) (color, areas[k].color) = (areas[k].color, Brighter(areas[k].color, 1.5f * shine));
            halos.Add((middle, MathF.Sqrt(square / count), Vector3.Lerp(color, new(Math.Max(color.X, Math.Max(color.Y, color.Z))), 0.3f) * shine));
        }
        return [.. halos];

        static Vector3 Brighter(Vector3 color, float shine) => Vector3.Lerp(color, new(Math.Max(color.X, Math.Max(color.Y, color.Z))), 0.25f * Math.Min(1, shine)) * (1 + 0.75f * shine);
    }

    /// <summary>Seconds in which an atom lights up before it is caught, and in which the ring around a new bond spreads.</summary>
    const float Lead = 0.9f, RingTime = 0.7f;
    /// <summary>Steps in 1/30 second from which on bonds are not drawn longer than they are.</summary>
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
        int rounds = Math.Max(1, (int)Math.Round(Relaxations * tick)); // the balance with the pull towards the average must not change
        for (int round = 0; round < rounds; round++)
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
