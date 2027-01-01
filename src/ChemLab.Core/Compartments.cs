using System.Numerics;

namespace ChemLab;

/// <summary>A region closed off by a loop of bonds or, in 3D, by the wall of a bubble (see <see cref="Bubbles"/>).</summary>
/// <param name="Wall">The atoms around it (current indices), each once. A chain that only hangs on the wall is not a part of it. In 3D, the core of the wall in no order.</param>
/// <param name="Outline">Their places in order. They may lie outside the box, so that the outline is in one piece. Empty in 3D.</param>
/// <param name="Area">In 3D, the volume.</param>
/// <param name="Atom">The number (id) of an atom in its wall that stands for this compartment and no other one.</param>
public sealed record Compartment(int[] Wall, Vector2[] Outline, double Area, int Atom)
{
    /// <summary>Position in the list of the smallest compartment around this one, or -1.</summary>
    public int In { get; internal set; } = -1;
    /// <summary>The molecules in it, but not in a smaller compartment inside: name and number. Those with compartments of their own are left out.</summary>
    public Dictionary<string, int> Contents { get; } = [];
    public int Molecules => Contents.Values.Sum();
    /// <summary>In 2D: an atom of each of these molecules (current index).</summary>
    internal List<int> Members { get; } = [];
}

/// <summary>
/// Finds closed compartments in 2D by geometry alone, without knowing which atoms are meant to be a membrane. The bonds of a
/// molecule divide the plane into regions. Walking along the bonds and always turning left as sharply as possible goes once
/// around each of them. A torn membrane encloses nothing, and one that is pinched in the middle encloses two regions. Where
/// two parts of a membrane lie across each other, the place where they cross is a corner as well.
/// </summary>
public static class Compartments
{
    /// <summary>A molecule counts if at least one of its loops has as many atoms. Those in a half-copied strand are smaller.</summary>
    public const int SmallestWall = 12;
    /// <summary>Of a molecule that counts, all loops with as many atoms do. Otherwise a pinched cell would seem to fall apart when a part of it gets small. Loops of four are the joints between walls.</summary>
    const int SmallestPart = 5;

    /// <summary>In an order that depends only on the state of the run. In 3D, where a loop closes nothing off, these are bubbles.</summary>
    public static List<Compartment> Find(Engine engine, MoleculeAnalysis analysis)
    {
        var loops = new List<(int[] wall, Vector2[] outline, double area)>();
        var found = new List<Compartment>();
        if (engine.Dimensions == 3) return Bubbles.Find(engine, analysis);
        if (analysis.Loops == 0 || analysis.Largest < SmallestWall) return found;
        int n = engine.AtomCount;
        var byId = Enumerable.Range(0, n).OrderBy(engine.Id).ToArray();
        // Atoms at the end of a chain lie on no loop, so most molecules are sorted out quickly.
        var size = new int[n];
        foreach (int molecule in analysis.MoleculeOf) size[molecule]++;

        // For every atom its bonds in the order of their directions, to find out which one comes next on the left.
        var around = new int[n][];
        for (int i = 0; i < n; i++)
            around[i] = size[analysis.MoleculeOf[i]] < SmallestWall ? [] : [.. Enumerable.Range(0, engine.BondCount(i)).Select(k => engine.Bond(i, k)).OrderBy(j => Angle(engine.Offset(i, j)))];
        var crossings = AddCrossings(engine, byId, ref around);
        Vector2 Way(int from, int to) => from < n && to < n ? Flat(engine.Offset(from, to)) : Shortest(PlaceOf(to) - PlaceOf(from), engine);
        Vector2 PlaceOf(int corner) => corner < n ? Flat(engine.Position(corner)) : crossings[corner - n];
        var passed = new HashSet<(int from, int to)>();
        var path = new List<int>();
        var outline = new List<Vector2>();
        foreach (int start in byId)
            foreach (int second in around[start].OrderBy(k => k < n ? engine.Id(k) : (long)int.MaxValue + k))
            {
                if (passed.Contains((start, second))) continue;
                path.Clear();
                outline.Clear();
                var at = Flat(engine.Position(start));
                double twiceArea = 0;
                for (int from = start, to = second; passed.Add((from, to));)
                {
                    path.Add(from);
                    outline.Add(at);
                    var next = at + Way(from, to);
                    twiceArea += (double)(at.X - outline[0].X) * (next.Y - outline[0].Y) - (double)(next.X - outline[0].X) * (at.Y - outline[0].Y);
                    at = next;
                    var bonds = around[to];
                    (from, to) = (to, bonds[(Array.IndexOf(bonds, from) + bonds.Length - 1) % bonds.Length]);
                }
                // The way around the outside of a molecule has a negative area, and one that crosses the whole box does not close.
                if (twiceArea <= 0 || Vector2.Distance(at, outline[0]) > 0.1f) continue;
                var loop = WithoutDeadEnds(path);
                int[] wall = [.. loop.Select(k => path[k]).Where(k => k < n).Distinct()];
                if (wall.Length >= SmallestPart) loops.Add((wall, [.. loop.Select(k => outline[k])], twiceArea / 2));
            }
        var count = loops.Where(l => l.wall.Length >= SmallestWall).Select(l => analysis.MoleculeOf[l.wall[0]]).ToHashSet();
        var taken = new HashSet<int>();
        foreach (var (wall, line, area) in loops.Where(l => count.Contains(analysis.MoleculeOf[l.wall[0]])))
            if (wall.Select(engine.Id).Order().Where(taken.Add).Take(1).ToArray() is [int own]) found.Add(new Compartment(wall, line, area, own));
        if (found.Count == 0) return found;

        var box = new Vector2(engine.BoxSize[0], engine.BoxSize[1]);
        var bounds = found.Select(c => (low: c.Outline.Aggregate(Vector2.Min), high: c.Outline.Aggregate(Vector2.Max))).ToArray();
        int Innermost(int atom)
        {
            int best = -1;
            var p = Flat(engine.Position(atom));
            for (int c = 0; c < found.Count; c++)
                if (analysis.MoleculeOf[found[c].Wall[0]] != analysis.MoleculeOf[atom] && (best < 0 || found[c].Area < found[best].Area) && Encloses(found[c].Outline, bounds[c], p, box)) best = c;
            return best;
        }
        foreach (var c in found) c.In = Innermost(c.Wall[0]);
        var done = found.Select(c => analysis.MoleculeOf[c.Wall[0]]).ToHashSet();
        foreach (int i in byId)
        {
            if (engine.BondCount(i) == 0 || !done.Add(analysis.MoleculeOf[i]) || Innermost(i) is not (>= 0 and var c)) continue;
            string name = analysis.NameOf(i);
            found[c].Contents[name] = found[c].Contents.GetValueOrDefault(name) + 1;
            found[c].Members.Add(i);
        }
        return found;
    }

    /// <summary>
    /// Makes a corner of every place where two bonds of the same molecule cross, and returns these places. Without them, the
    /// walk along a membrane would get from the inside to the outside there. Only bonds that belong to a loop count: a chain
    /// that lies across itself closes nothing off.
    /// </summary>
    static List<Vector2> AddCrossings(Engine engine, int[] byId, ref int[][] around)
    {
        var places = new List<Vector2>();
        int n = around.Length;
        var degree = around.Select(a => a.Length).ToArray();
        var ends = new Stack<int>(Enumerable.Range(0, n).Where(i => degree[i] == 1));
        while (ends.TryPop(out int i))
        {
            degree[i] = 0;
            foreach (int j in around[i]) if (degree[j] > 0 && --degree[j] == 1) ends.Push(j);
        }
        var bonds = new List<(int a, int b, Vector2 at, Vector2 way)>();
        foreach (int i in byId)
            if (degree[i] > 1)
                foreach (int j in around[i].Where(j => degree[j] > 1 && engine.Id(j) > engine.Id(i)).OrderBy(engine.Id))
                    bonds.Add((i, j, Flat(engine.Position(i)), Flat(engine.Offset(i, j))));
        if (bonds.Count < 2) return places;

        // Bonds that cross have their middles no further apart than the longest bond is long.
        float reach = bonds.Max(b => b.way.Length());
        (int x, int y) tiles = (Math.Max(1, (int)(engine.BoxSize[0] / reach)), Math.Max(1, (int)(engine.BoxSize[1] / reach)));
        (int x, int y) TileOf((int a, int b, Vector2 at, Vector2 way) bond)
        {
            var middle = bond.at + bond.way / 2;
            return (Wrap((int)MathF.Floor(middle.X / engine.BoxSize[0] * tiles.x), tiles.x), Wrap((int)MathF.Floor(middle.Y / engine.BoxSize[1] * tiles.y), tiles.y));
        }
        static int Wrap(int k, int count) => (k % count + count) % count;
        var inTile = new Dictionary<(int, int), List<int>>();
        var on = new Dictionary<int, List<(float along, int corner)>>();
        for (int k = 0; k < bonds.Count; k++)
        {
            var bond = bonds[k];
            var (x, y) = TileOf(bond);
            var near = new SortedSet<int>();
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (inTile.TryGetValue((Wrap(x + dx, tiles.x), Wrap(y + dy, tiles.y)), out var there)) near.UnionWith(there);
            foreach (int other in near)
            {
                var second = bonds[other];
                if (second.a == bond.a || second.a == bond.b || second.b == bond.a || second.b == bond.b) continue;
                var between = Shortest(second.at - bond.at, engine);
                float turn = Cross(bond.way, second.way);
                if (turn == 0) continue;
                float along = Cross(between, second.way) / turn, alongSecond = Cross(between, bond.way) / turn;
                if (along is <= 0 or >= 1 || alongSecond is <= 0 or >= 1) continue;
                int corner = n + places.Count;
                places.Add(bond.at + along * bond.way);
                foreach (var (b, t) in new[] { (k, along), (other, alongSecond) }) (on.TryGetValue(b, out var list) ? list : on[b] = []).Add((t, corner));
            }
            (inTile.TryGetValue((x, y), out var tile) ? tile : inTile[(x, y)] = []).Add(k);
        }
        if (places.Count == 0) return places;
        var corners = Enumerable.Range(0, places.Count).Select(_ => new List<(int to, float angle)>()).ToArray();
        around = [.. around.Select(a => a.ToArray()), .. corners.Select(_ => Array.Empty<int>())];
        foreach (var (k, list) in on.OrderBy(p => p.Key))
        {
            var (a, b, _, way) = bonds[k];
            int[] path = [a, .. list.OrderBy(c => c.along).Select(c => c.corner), b];
            around[a][Array.IndexOf(around[a], b)] = path[1];
            around[b][Array.IndexOf(around[b], a)] = path[^2];
            float there = MathF.Atan2(way.Y, way.X), back = MathF.Atan2(-way.Y, -way.X);
            for (int c = 1; c < path.Length - 1; c++) corners[path[c] - n].AddRange([(path[c - 1], back), (path[c + 1], there)]);
        }
        for (int c = 0; c < corners.Length; c++) around[n + c] = [.. corners[c].OrderBy(e => e.angle).Select(e => e.to)];
        return places;
    }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    static Vector2 Shortest(Vector2 way, Engine engine) => new(way.X - engine.BoxSize[0] * MathF.Round(way.X / engine.BoxSize[0]), way.Y - engine.BoxSize[1] * MathF.Round(way.Y / engine.BoxSize[1]));

    /// <summary>The places in a closed path that remain if it does not walk along chains to their end and back.</summary>
    static List<int> WithoutDeadEnds(List<int> path)
    {
        var kept = new List<int>();
        for (int k = 0; k < path.Count; k++)
            if (kept.Count > 1 && path[kept[^2]] == path[k]) kept.RemoveAt(kept.Count - 1);
            else kept.Add(k);
        // The path may also have started on such a chain.
        int first = 0, last = kept.Count - 1;
        while (last - first > 1)
            if (path[kept[last - 1]] == path[kept[first]]) last -= 2;
            else if (path[kept[last]] == path[kept[first + 1]]) (first, last) = (first + 1, last - 1);
            else break;
        return kept[first..(last + 1)];
    }

    static Vector2 Flat(Vector3 v) => new(v.X, v.Y);
    static double Angle(Vector3 v) => Math.Atan2(v.Y, v.X);

    static bool Encloses(Vector2[] outline, (Vector2 low, Vector2 high) bounds, Vector2 point, Vector2 box)
    {
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            {
                var p = point + new Vector2(x, y) * box;
                if (p.X < bounds.low.X || p.Y < bounds.low.Y || p.X > bounds.high.X || p.Y > bounds.high.Y) continue;
                bool inside = false;
                for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++)
                    if (outline[i].Y > p.Y != outline[j].Y > p.Y && p.X < (outline[j].X - outline[i].X) * (p.Y - outline[i].Y) / (outline[j].Y - outline[i].Y) + outline[i].X) inside = !inside;
                if (inside) return true;
            }
        return false;
    }
}

/// <summary>
/// A cell at one moment, one line of cells.csv. If its wall is pinched or has inner walls, it encloses several compartments,
/// but it is one cell until these come apart. The walls of two cells can also stick together. They are still two cells, although
/// this looks exactly like one that is pinched: only the past tells the difference. A gap that they enclose is no cell.
/// </summary>
/// <param name="Id">Stays the same while the cell exists. When it divides, the part with more of its wall keeps it.</param>
/// <param name="Mother">The cell from which it split off; 0 if it formed in another way.</param>
/// <param name="In">The cell around it, or 0.</param>
/// <param name="Wall">Number of atoms around its compartments; in 3D, number of molecules in its wall.</param>
/// <param name="Area">In 3D, the volume inside.</param>
/// <param name="Molecules">Molecules in it, but not in a cell inside it.</param>
/// <param name="Contents">Which ones, such as "EBSF x4 EBF x1".</param>
/// <param name="Atoms">For each compartment, the number of an atom in its wall.</param>
public sealed record Cell(long Step, int Id, int Mother, int In, int Wall, double Area, int Molecules, string Contents, string Atoms);

/// <summary>Follows cells over time. Two are the same, or mother and daughter, if the later one has wall atoms of the earlier one.</summary>
public sealed class CellRecord
{
    readonly Dictionary<int, (int cell, int next)> wallOf = []; // atom id -> the cell to whose wall it belonged, and the next atom, going around with the cell on the left
    readonly Dictionary<int, int> bubbleOf = [];                // in 3D: atom id -> the cell to whose wall it belongs
    readonly Dictionary<int, int> motherOf = [];                // of every cell so far
    int lastId;

    /// <summary>The cells at the last recorded moment.</summary>
    public IReadOnlyList<Cell> Cells { get; private set; } = [];
    /// <summary>How often a cell has split off from another one.</summary>
    public int Divisions { get; private set; }
    /// <summary>Divisions after which there were molecules on both sides, possibly in a cell further inside.</summary>
    public int Complete { get; private set; }

    /// <summary>Records the present moment.</summary>
    public IReadOnlyList<Cell> Update(Engine engine, MoleculeAnalysis analysis)
    {
        var all = Compartments.Find(engine, analysis);
        if (engine.Dimensions == 3) return UpdateBubbles(engine, analysis, all);
        var found = Group([.. all.Where(c => !IsGap(c, engine))], engine, analysis);
        var ids = new int[found.Count];
        foreach (var family in Enumerable.Range(0, found.Count).Where(c => found[c].origin > 0).GroupBy(c => found[c].origin))
            ids[family.MaxBy(c => WallOf(found[c].parts).Count(a => wallOf.GetValueOrDefault(engine.Id(a)).cell == family.Key))] = family.Key;
        for (int c = 0; c < found.Count; c++) if (ids[c] == 0) ids[c] = ++lastId;
        var cellOf = found.SelectMany((c, k) => c.parts.Select(p => (p.Atom, id: ids[k]))).ToDictionary(p => p.Atom, p => p.id);
        int Around(Compartment c) => c.In < 0 ? 0 : cellOf.TryGetValue(all[c.In].Atom, out int id) ? id : Around(all[c.In]);
        Add([.. found.Select((c, k) => new Cell(engine.Step, ids[k], motherOf.GetValueOrDefault(ids[k], c.origin), Around(c.parts[0]),
            WallOf(c.parts).Count(), Math.Round(c.parts.Sum(p => p.Area), 1), c.parts.Sum(p => p.Molecules),
            string.Join(' ', c.parts.SelectMany(p => p.Contents).GroupBy(m => m.Key).Select(m => (name: m.Key, count: m.Sum(p => p.Value)))
                .OrderByDescending(m => m.count).ThenBy(m => m.name, StringComparer.Ordinal).Take(10).Select(m => $"{m.name} x{m.count}")),
            string.Join(' ', c.parts.Select(p => p.Atom))))]);
        Remember(engine, all, cellOf);
        return Cells;
    }

    /// <summary>
    /// A bubble is the cell from which most of its wall comes. If two join, only the larger one is still there. The atoms remember where
    /// they came from, so that both are there again, and none is new, when a wall between them closes.
    /// </summary>
    IReadOnlyList<Cell> UpdateBubbles(Engine engine, MoleculeAnalysis analysis, List<Compartment> found)
    {
        var bonded = Enumerable.Range(0, engine.AtomCount).Where(i => engine.BondCount(i) > 0).Select(engine.Id).ToHashSet();
        foreach (int atom in bubbleOf.Keys.Where(a => !bonded.Contains(a)).ToArray()) bubbleOf.Remove(atom);
        var origin = found.Select(b => b.Wall.Select(a => bubbleOf.GetValueOrDefault(engine.Id(a))).Where(c => c > 0).GroupBy(c => c)
            .Select(g => (cell: g.Key, count: g.Count())).OrderByDescending(v => v.count).ThenBy(v => v.cell).FirstOrDefault()).ToArray();
        var ids = new int[found.Count];
        foreach (var family in Enumerable.Range(0, found.Count).Where(b => origin[b].count > 0).GroupBy(b => origin[b].cell)) ids[family.MaxBy(b => origin[b].count)] = family.Key;
        for (int b = 0; b < found.Count; b++)
        {
            if (ids[b] == 0) ids[b] = ++lastId;
            foreach (int a in found[b].Wall)
                if (bubbleOf.GetValueOrDefault(engine.Id(a)) is var before && (before == 0 || before == origin[b].cell)) bubbleOf[engine.Id(a)] = ids[b];
        }
        Add([.. found.Select((c, b) => new Cell(engine.Step, ids[b], motherOf.GetValueOrDefault(ids[b], origin[b].cell), c.In < 0 ? 0 : ids[c.In], c.Wall.Select(a => analysis.MoleculeOf[a]).Distinct().Count(),
            Math.Round(c.Area, 1), c.Molecules, string.Join(' ', c.Contents.OrderByDescending(m => m.Value).ThenBy(m => m.Key, StringComparer.Ordinal).Take(10).Select(m => $"{m.Key} x{m.Value}")),
            c.Atom.ToString(System.Globalization.CultureInfo.InvariantCulture)))]);
        return Cells;
    }

    static IEnumerable<int> WallOf(IEnumerable<Compartment> cell) => cell.SelectMany(c => c.Wall).Distinct();

    /// <summary>Around a gap between cells, or in the bend of a single one, the walls run the other way than they did around the inside of the cells.</summary>
    bool IsGap(Compartment c, Engine engine)
    {
        int same = 0, opposite = 0;
        for (int k = 0; k < c.Wall.Length; k++)
        {
            int a = engine.Id(c.Wall[k]), b = engine.Id(c.Wall[(k + 1) % c.Wall.Length]);
            if (wallOf.TryGetValue(a, out var afterA) && afterA.next == b) same++;
            if (wallOf.TryGetValue(b, out var afterB) && afterB.next == a) opposite++;
        }
        return opposite > same;
    }

    /// <summary>
    /// Compartments are one cell if most atoms of their walls come from the same earlier cell, the origin (0 if they are all new),
    /// and if they are connected directly, and not only through the wall of another cell.
    /// </summary>
    List<(int origin, List<Compartment> parts)> Group(List<Compartment> all, Engine engine, MoleculeAnalysis analysis)
    {
        int Origin(Compartment c) => c.Wall.Select(a => wallOf.GetValueOrDefault(engine.Id(a)).cell).Where(id => id > 0).GroupBy(id => id)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
        var cells = new List<(int, List<Compartment>)>();
        foreach (var molecule in all.GroupBy(c => analysis.MoleculeOf[c.Wall[0]]))
        {
            var byOrigin = molecule.GroupBy(Origin).ToList();
            foreach (var same in byOrigin)
            {
                var foreign = byOrigin.Where(g => g.Key != same.Key).SelectMany(WallOf).ToHashSet();
                var group = new Dictionary<int, int>(); // atom -> the first one from which it can be reached
                foreach (int start in WallOf(same))
                {
                    if (!group.TryAdd(start, start)) continue;
                    var queue = new Queue<int>([start]);
                    while (queue.TryDequeue(out int i))
                        for (int b = 0; b < engine.BondCount(i); b++)
                            if (engine.Bond(i, b) is var j && !foreign.Contains(j) && group.TryAdd(j, start)) queue.Enqueue(j);
                }
                // The remains of a cell that has shrunk away can stick to another one, but they are no cell.
                cells.AddRange(same.GroupBy(p => group[p.Wall[0]]).Where(g => g.Any(p => p.Wall.Length >= Compartments.SmallestWall)).Select(g => (same.Key, g.ToList())));
            }
        }
        return cells;
    }

    void Add(IReadOnlyList<Cell> cells)
    {
        bool HasMolecules(Cell c) => c.Molecules > 0 || cells.Any(inner => inner.In == c.Id && HasMolecules(inner));
        foreach (var c in cells)
        {
            if (!motherOf.TryAdd(c.Id, c.Mother) || c.Mother == 0) continue;
            Divisions++;
            if (HasMolecules(c) && cells.FirstOrDefault(m => m.Id == c.Mother) is { } mother && HasMolecules(mother)) Complete++;
        }
        Cells = cells;
    }

    void Remember(Engine engine, List<Compartment> all, Dictionary<int, int> cellOf)
    {
        wallOf.Clear();
        foreach (var c in all)
            if (cellOf.TryGetValue(c.Atom, out int cell))
                for (int k = 0; k < c.Wall.Length; k++) wallOf[engine.Id(c.Wall[k])] = (cell, engine.Id(c.Wall[(k + 1) % c.Wall.Length]));
    }

    /// <summary>Takes up an interrupted record. A cell that had joined another one by then gets a new number if it comes back.</summary>
    /// <param name="history">All lines so far. The last ones must describe the present state of the engine.</param>
    public static CellRecord Continue(IReadOnlyList<Cell> history, Engine engine)
    {
        var record = new CellRecord { lastId = history.Select(c => c.Id).DefaultIfEmpty(0).Max() };
        foreach (var moment in history.GroupBy(c => c.Step)) record.Add([.. moment]);
        if (record.Cells.Count == 0 || record.Cells[0].Step != engine.Step) record.Cells = [];
        else if (engine.Dimensions == 3)
        {
            var ids = record.Cells.ToDictionary(c => int.Parse(c.Atoms), c => c.Id);
            foreach (var b in Compartments.Find(engine, new MoleculeAnalysis(engine))) if (ids.TryGetValue(b.Atom, out int id)) foreach (int a in b.Wall) record.bubbleOf[engine.Id(a)] = id;
        }
        else
            record.Remember(engine, Compartments.Find(engine, new MoleculeAnalysis(engine)),
                record.Cells.SelectMany(c => c.Atoms.Split(' ').Select(a => (atom: int.Parse(a), c.Id))).ToDictionary(p => p.atom, p => p.Id));
        return record;
    }
}
