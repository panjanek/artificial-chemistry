using System.Numerics;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>
/// Finds closed bubbles in 3D. Their walls are held together by attraction and not by bonds, so geometry has to decide: the last atoms
/// of the chains from which a recipe builds its shells are the core of a wall, and those that touch each other are one wall. The
/// molecules to which they belong are drawn into a grid. Space that cannot be reached from the largest free region without crossing a
/// wall is the inside of a bubble. Two bubbles may share a wall, as in a foam. Each piece of it then belongs to the nearer one.
/// </summary>
public static class Bubbles
{
    /// <summary>
    /// Atoms of a wall that are this close touch each other. The cores of two walls that lie on each other are about 2 apart. A wall
    /// fills all points of the grid that are as close as the second value to one of its atoms, so that small openings, up to about two
    /// atoms wide, count as closed. Hardly anything gets through them, and they close and open all the time.
    /// </summary>
    const float Touch = 1.15f, Cover = 1.5f;
    /// <summary>Fewer atoms, or an inside with fewer points, are a drop and no bubble.</summary>
    const int SmallestWall = 200, SmallestInside = 20;

    /// <summary>In the order of the lowest atom number in each wall. Empty if the recipe has no shell.</summary>
    public static List<Compartment> Find(Engine engine, MoleculeAnalysis analysis) => Find(engine, analysis, out _);

    /// <param name="bubbleOf">For each atom of a molecule: the bubble to whose wall it belongs, in which it is, or on which it lies; otherwise -1.</param>
    public static List<Compartment> Find(Engine engine, MoleculeAnalysis analysis, out int[] bubbleOf)
    {
        int n = engine.AtomCount;
        var found = new List<Compartment>();
        bubbleOf = new int[n];
        Array.Fill(bubbleOf, -1);
        var names = engine.Recipe.Elements.Keys.ToList();
        var core = engine.Recipe.Molecules.Where(m => m.Shell is not null).Select(m => names.IndexOf(Regex.Match(m.Shell!, @"([A-Z][a-z]*)\d*$").Groups[1].Value)).ToHashSet();
        if (core.Count == 0) return found;

        int[] atoms = [.. Enumerable.Range(0, n).Where(i => core.Contains(engine.ElementOf(i)) && engine.BondCount(i) > 0)];
        var at = Array.ConvertAll(atoms, engine.Position);
        var box = new Vector3(engine.BoxSize[0], engine.BoxSize[1], engine.BoxSize[2]);
        int[][] walls = [.. Touching(at, box).Where(w => w.Count >= SmallestWall).OrderBy(w => w.Min(k => engine.Id(atoms[k]))).Select(w => w.ToArray())];
        if (walls.Length == 0) return found;

        var grid = new Grid(box);
        var wallOfMolecule = new Dictionary<int, int>();
        for (int w = 0; w < walls.Length; w++) foreach (int k in walls[w]) wallOfMolecule.TryAdd(analysis.MoleculeOf[atoms[k]], w);
        for (int i = 0; i < n; i++) if (engine.BondCount(i) > 0 && wallOfMolecule.TryGetValue(analysis.MoleculeOf[i], out int w)) grid.Fill(engine.Position(i), w);
        var regions = grid.Regions();
        // The point of each atom in the grid. A molecule is one thing: its first atom decides for all.
        int[] members = [.. walls.SelectMany(w => w)], pointOf = new int[atoms.Length];
        foreach (var molecule in members.GroupBy(k => analysis.MoleculeOf[atoms[k]])) foreach (int k in molecule) pointOf[k] = grid.IndexOf(at[molecule.Min()]);
        // A region belongs to the wall that covers most of its surface.
        var surface = grid.Surfaces(walls.Length, regions.Count);
        int outside = regions.IndexOf(regions.Max());
        var ownerOf = Enumerable.Range(0, regions.Count).Select(r => r == outside || regions[r] < SmallestInside ? -1 : Enumerable.Range(0, walls.Length).MaxBy(w => surface[w, r])).ToArray();

        // A bubble is an inside with a wall. A pocket in a thick part of a wall is none, and what it took belongs to its neighbours.
        int[] nearest, sizes;
        while (true)
        {
            nearest = grid.Nearest(ownerOf);
            sizes = new int[regions.Count];
            foreach (int k in members) if (nearest[pointOf[k]] is >= 0 and var r) sizes[r]++;
            int[] pockets = [.. Enumerable.Range(0, regions.Count).Where(r => ownerOf[r] >= 0 && sizes[r] < SmallestWall)];
            if (pockets.Length == 0) break;
            ownerOf[pockets.MinBy(r => sizes[r])] = -1;
        }
        var placeOf = new int[regions.Count];
        Array.Fill(placeOf, -1);
        foreach (var group in members.Where(k => nearest[pointOf[k]] >= 0).GroupBy(k => nearest[pointOf[k]]).OrderBy(g => g.Min(k => engine.Id(atoms[k]))))
        {
            placeOf[group.Key] = found.Count;
            int[] wall = [.. group.Select(k => atoms[k])];
            found.Add(new Compartment(wall, [], regions[group.Key] * grid.PointVolume, wall.Min(engine.Id)));
        }
        int BubbleAround(int region) => region >= 0 ? placeOf[region] : -1;
        for (int region = 0; region < regions.Count; region++)
            if (placeOf[region] >= 0) found[placeOf[region]].In = BubbleAround(Enumerable.Range(0, regions.Count).Where(r => ownerOf[r] != ownerOf[region]).MaxBy(r => surface[ownerOf[region], r]));

        // All other molecules: a place inside is a place in a region that belongs to a bubble.
        var bubbleOfMolecule = new Dictionary<int, int>();
        for (int b = 0; b < found.Count; b++) foreach (int i in found[b].Wall) bubbleOfMolecule.TryAdd(analysis.MoleculeOf[i], b);
        var drops = atoms.Select(i => analysis.MoleculeOf[i]).ToHashSet();
        foreach (var molecule in Enumerable.Range(0, n).Where(i => engine.BondCount(i) > 0 && !drops.Contains(analysis.MoleculeOf[i])).GroupBy(i => analysis.MoleculeOf[i]))
        {
            var places = molecule.Select(i => grid.RegionAt(engine.Position(i))).Where(r => r >= 0).ToArray();
            int inside = places.Length == 0 ? -1 : BubbleAround(places.GroupBy(r => r).MaxBy(g => g.Count())!.Key);
            if (inside >= 0)
            {
                string name = analysis.NameOf(molecule.First());
                found[inside].Contents[name] = found[inside].Contents.GetValueOrDefault(name) + 1;
            }
            else if (molecule.Select(i => grid.WallNear(engine.Position(i))).Where(k => k >= 0 && nearest[k] >= 0).GroupBy(k => nearest[k]).MaxBy(g => g.Count()) is { } near) inside = placeOf[near.Key];
            bubbleOfMolecule[molecule.Key] = inside;
        }
        for (int i = 0; i < n; i++) if (engine.BondCount(i) > 0) bubbleOf[i] = bubbleOfMolecule.GetValueOrDefault(analysis.MoleculeOf[i], -1);
        return found;
    }

    /// <summary>
    /// How many cells with molecules inside there are at a step, according to the record of a run. The wall of a bubble can open for a
    /// moment. A cell that is there again after at most five entries of the record was never gone.
    /// </summary>
    public static int Alive(IReadOnlyList<Cell> record, long step)
    {
        var steps = record.Select(c => c.Step).Distinct().Order().ToList();
        int now = steps.FindLastIndex(s => s <= step);
        if (now < 0) return 0;
        var placeOf = Enumerable.Range(0, steps.Count).ToDictionary(k => steps[k]);
        return record.Where(c => c.Molecules > 0).GroupBy(c => c.Id).Count(cell =>
        {
            var at = cell.Select(c => placeOf[c.Step]).ToList();
            int before = at.Where(k => k <= now).DefaultIfEmpty(int.MinValue / 2).Max(), after = at.Where(k => k >= now).DefaultIfEmpty(int.MaxValue / 2).Min();
            return after - before <= 6;
        });
    }

    /// <summary>Groups of points that are connected by short distances.</summary>
    static IEnumerable<List<int>> Touching(Vector3[] at, Vector3 box)
    {
        var (x, y, z) = (Math.Max(1, (int)(box.X / Touch)), Math.Max(1, (int)(box.Y / Touch)), Math.Max(1, (int)(box.Z / Touch)));
        int first = 0;
        var (head, next, group) = (new int[x * y * z], new int[at.Length], new int[at.Length]);
        Array.Fill(head, -1);
        (int x, int y, int z) Cell(Vector3 p) => (Math.Clamp((int)(p.X / box.X * x), 0, x - 1), Math.Clamp((int)(p.Y / box.Y * y), 0, y - 1), Math.Clamp((int)(p.Z / box.Z * z), 0, z - 1));
        for (int i = 0; i < at.Length; i++)
        {
            var c = Cell(at[i]);
            int k = (c.x * y + c.y) * z + c.z;
            (next[i], head[k], group[i]) = (head[k], i, i);
        }
        int Root(int i)
        {
            while (group[i] != i) i = group[i] = group[group[i]];
            return i;
        }
        for (; first < at.Length; first++)
        {
            var c = Cell(at[first]);
            for (int a = -1; a <= 1; a++)
                for (int b = -1; b <= 1; b++)
                    for (int d = -1; d <= 1; d++)
                        for (int j = head[((c.x + a + x) % x * y + (c.y + b + y) % y) * z + (c.z + d + z) % z]; j >= 0; j = next[j])
                            if (j < first && Offset(at[first], at[j], box).LengthSquared() < Touch * Touch) group[Root(first)] = Root(j);
        }
        return Enumerable.Range(0, at.Length).GroupBy(Root).Select(g => g.ToList());
    }

    static Vector3 Offset(Vector3 a, Vector3 b, Vector3 box)
    {
        var d = b - a;
        return new(d.X - box.X * MathF.Round(d.X / box.X), d.Y - box.Y * MathF.Round(d.Y / box.Y), d.Z - box.Z * MathF.Round(d.Z / box.Z));
    }

    /// <summary>Points about one atom diameter apart. Each is either in a wall or in a region of free space.</summary>
    sealed class Grid(Vector3 box)
    {
        readonly int nx = Math.Max(1, (int)box.X), ny = Math.Max(1, (int)box.Y), nz = Math.Max(1, (int)box.Z);
        readonly Vector3 step = new(box.X / Math.Max(1, (int)box.X), box.Y / Math.Max(1, (int)box.Y), box.Z / Math.Max(1, (int)box.Z));
        /// <summary>For each point the wall there + 1, or 0, and the region of free space or -1.</summary>
        readonly int[] wallAt = new int[Math.Max(1, (int)box.X) * Math.Max(1, (int)box.Y) * Math.Max(1, (int)box.Z)];
        int[] regionAt = [];

        public double PointVolume => step.X * step.Y * step.Z;

        static int Wrap(int k, int size) => (k % size + size) % size;
        int Index(int x, int y, int z) => (Wrap(x, nx) * ny + Wrap(y, ny)) * nz + Wrap(z, nz);
        (int x, int y, int z) PointAt(Vector3 p) => ((int)MathF.Floor(p.X / step.X), (int)MathF.Floor(p.Y / step.Y), (int)MathF.Floor(p.Z / step.Z));

        public int IndexOf(Vector3 p) => Index(PointAt(p).x, PointAt(p).y, PointAt(p).z);

        IEnumerable<int> Near(Vector3 p, float distance)
        {
            var c = PointAt(p);
            int reach = (int)MathF.Ceiling(distance);
            for (int x = c.x - reach; x <= c.x + reach; x++)
                for (int y = c.y - reach; y <= c.y + reach; y++)
                    for (int z = c.z - reach; z <= c.z + reach; z++)
                        if (((new Vector3(x, y, z) + new Vector3(0.5f)) * step - p).LengthSquared() <= distance * distance) yield return Index(x, y, z);
        }

        public void Fill(Vector3 p, int wall)
        {
            var c = PointAt(p);
            const int Reach = 2;
            for (int x = c.x - Reach; x <= c.x + Reach; x++)
                for (int y = c.y - Reach; y <= c.y + Reach; y++)
                    for (int z = c.z - Reach; z <= c.z + Reach; z++)
                        if (((new Vector3(x, y, z) + new Vector3(0.5f)) * step - p).LengthSquared() <= Cover * Cover) wallAt[Index(x, y, z)] = wall + 1;
        }

        /// <summary>Finds the regions of free space.</summary>
        /// <returns>The number of points in each.</returns>
        public List<int> Regions()
        {
            var sizes = new List<int>();
            regionAt = Array.ConvertAll(wallAt, w => w > 0 ? -1 : -2);
            var queue = new Queue<int>();
            for (int start = 0; start < regionAt.Length; start++)
            {
                if (regionAt[start] != -2) continue;
                int size = 0;
                regionAt[start] = sizes.Count;
                queue.Enqueue(start);
                while (queue.TryDequeue(out int k))
                {
                    size++;
                    foreach (int j in Around(k))
                        if (regionAt[j] == -2)
                        {
                            regionAt[j] = sizes.Count;
                            queue.Enqueue(j);
                        }
                }
                sizes.Add(size);
            }
            return sizes;
        }

        IEnumerable<int> Around(int k)
        {
            int z = k % nz, y = k / nz % ny, x = k / nz / ny;
            yield return Index(x - 1, y, z);
            yield return Index(x + 1, y, z);
            yield return Index(x, y - 1, z);
            yield return Index(x, y + 1, z);
            yield return Index(x, y, z - 1);
            yield return Index(x, y, z + 1);
        }

        /// <summary>How many faces each wall has in common with each region.</summary>
        public int[,] Surfaces(int walls, int regions)
        {
            var faces = new int[walls, regions];
            for (int k = 0; k < wallAt.Length; k++)
                if (wallAt[k] > 0) foreach (int j in Around(k)) if (regionAt[j] >= 0) faces[wallAt[k] - 1, regionAt[j]]++;
            return faces;
        }

        /// <summary>For each point of a wall the nearest region that has this wall, measured along the wall, or -1.</summary>
        /// <param name="wallOf">For each region its wall, or -1.</param>
        public int[] Nearest(int[] wallOf)
        {
            var nearest = new int[wallAt.Length];
            Array.Fill(nearest, -1);
            var queue = new Queue<int>();
            for (int k = 0; k < wallAt.Length; k++)
                if (wallAt[k] > 0)
                    foreach (int j in Around(k))
                        if (nearest[k] < 0 && regionAt[j] >= 0 && wallOf[regionAt[j]] == wallAt[k] - 1)
                        {
                            nearest[k] = regionAt[j];
                            queue.Enqueue(k);
                        }
            while (queue.TryDequeue(out int k))
                foreach (int j in Around(k))
                    if (nearest[j] < 0 && wallAt[j] == wallAt[k])
                    {
                        nearest[j] = nearest[k];
                        queue.Enqueue(j);
                    }
            return nearest;
        }

        public int RegionAt(Vector3 p) => regionAt[IndexOf(p)];

        /// <summary>The point of a wall within three atom diameters, or -1.</summary>
        public int WallNear(Vector3 p)
        {
            for (float distance = 1.5f; distance <= 3; distance += 0.5f) foreach (int k in Near(p, distance)) if (wallAt[k] > 0) return k;
            return -1;
        }
    }
}
