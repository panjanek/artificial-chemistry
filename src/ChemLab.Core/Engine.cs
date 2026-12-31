using System.Numerics;
using System.Runtime.InteropServices;

namespace ChemLab;

/// <summary>
/// Moves the atoms and lets them react.
/// <para>
/// Each step computes the forces on every atom, moves it with a Langevin thermostat, and every few steps runs a round of
/// reactions. Atoms are kept sorted by grid cell, so neighbours are close in memory. Within a parallel job an atom only
/// writes its own data; together with the order-independent random numbers this makes a run identical for any thread count.
/// </para>
/// <para>
/// Positions are 32-bit integers that span the box exactly once. Integer overflow then does the periodic wrap-around, and
/// the difference of two positions is always the shortest one.
/// </para>
/// <para>
/// Each position is stored next to a tag with the element and the "soft" flag (see <see cref="PhysicsSettings.FreeRepulsion"/>),
/// so that one load fetches everything the force calculation needs to know about a neighbour.
/// </para>
/// </summary>
/// <param name="Rule">Index in <see cref="RuleSet.Rules"/>.</param>
/// <param name="Atoms">The permanent numbers of the atoms with their states before and after, in the order of the engine's tables, not of the rule.</param>
/// <param name="Before">Pairs of the atoms, by their place in the list, that were bonded before; the same for after.</param>
public sealed record Reaction(long Step, int Rule, (int id, int element, int before, int after)[] Atoms, (int, int)[] Before, (int, int)[] After);

public sealed unsafe partial class Engine : IDisposable
{
    public const int MaxBonds = 8;
    const int ChunkSize = 256; // a multiple of the vector width
    const int SettleSteps = 300, SettleStepsAfterFlood = 60;

    /// <summary>One value per atom, in the current sort order.</summary>
    struct AtomArrays
    {
        public int* Position; // x, y, z, tag
        public int* Species, Element, Id, BondCount, Bonds;
        public float* Vx, Vy, Vz;
    }

    AtomArrays atoms, spare;
    readonly int* refX, refY, refZ;          // positions when the neighbour lists were built
    readonly float* force;                   // x, y, z, unused
    readonly List<IDisposable> memory = [];
    readonly Workers workers;
    readonly int chunkCount;
    readonly float[] boxSize = [1, 1, 1];
    readonly float scaleX, scaleY, scaleZ;   // length of one integer position unit
    readonly bool is3D;
    readonly int[] startSpecies, maxBonds;

    public Recipe Recipe { get; }
    public RuleSet Rules { get; }
    public int AtomCount { get; }
    public int Dimensions => is3D ? 3 : 2;
    public int ThreadCount => workers.ThreadCount;
    public long Step { get; private set; }
    public long ReactionCount { get; private set; }
    /// <summary>How often each rule has fired.</summary>
    public long[] Fired { get; private set; }
    /// <summary>If set, every reaction is added to this list.</summary>
    public List<Reaction>? Log { get; set; }
    public IReadOnlyList<float> BoxSize => boxSize;
    /// <summary>Who descends from whom.</summary>
    public Family Family { get; private set; } = null!;

    /// <param name="extra">Molecules from another run with the same elements, placed in addition to those of the recipe.</param>
    public Engine(Recipe recipe, int threads = 0, IReadOnlyList<Specimen>? extra = null) : this(recipe, threads, CountAtoms(recipe) + (extra?.Sum(s => s.Elements.Length) ?? 0))
    {
        Place(extra ?? []);
        Rebuild();
        Settle(SettleSteps);
        var random = new Sequence(Noise.Key(recipe.Seed, 0, 2));
        float speed = MathF.Sqrt(12 * recipe.Physics.Temperature);
        for (int id = 0; id < AtomCount; id++) // atoms are sorted by now; draw by id so that the sort order does not matter
        {
            var v = new Vector3(random.Next() - 0.5f, random.Next() - 0.5f, random.Next() - 0.5f) * speed;
            int i = IndexOf(id);
            atoms.Vx[i] = v.X;
            atoms.Vy[i] = v.Y;
            atoms.Vz[i] = is3D ? v.Z : 0;
        }
        indexOfId = null;
        Family = new Family(this);
    }

    Engine(Recipe recipe, int threads, int atomCount)
    {
        Recipe = recipe;
        Rules = new RuleSet(recipe);
        AtomCount = atomCount;
        if (AtomCount == 0) throw new RecipeException("the recipe has no atoms");
        is3D = recipe.Space.Dim == 3;
        for (int d = 0; d < recipe.Space.Dim; d++) boxSize[d] = recipe.Space.Size[d];
        const float whole = 4294967296f;
        (scaleX, scaleY, scaleZ) = (boxSize[0] / whole, boxSize[1] / whole, is3D ? boxSize[2] / whole : 0);
        startSpecies = recipe.Elements.Values.Select((e, i) => i * Rules.StateCount + e.State).ToArray();
        maxBonds = recipe.Elements.Values.Select(e => e.MaxBonds).ToArray();
        Fired = new long[Rules.Rules.Count];
        chunkCount = (AtomCount + ChunkSize - 1) / ChunkSize;

        atoms = AllocateAtoms();
        spare = AllocateAtoms();
        refX = Allocate<int>(AtomCount);
        refY = Allocate<int>(AtomCount);
        refZ = Allocate<int>(AtomCount);
        force = Allocate<float>(4 * AtomCount);
        InitForces();
        InitNeighbours();
        InitReactions();
        workers = new Workers(threads > 0 ? threads : SuggestThreads(AtomCount));
    }

    /// <summary>
    /// A good number of threads for a single run, measured with 'chemlab bench'. Using every core is slower than leaving a few
    /// free: a step is as slow as its slowest thread. For several runs at the same time, one thread each is best.
    /// </summary>
    public static int SuggestThreads(int atomCount) => atomCount < 600 ? 1 : Math.Clamp(3 + atomCount / 1000, 1, Math.Max(1, Environment.ProcessorCount * 3 / 4));

    static int CountAtoms(Recipe recipe) =>
        checked(recipe.Elements.Values.Sum(e => e.Count) + recipe.Molecules.Sum(m => m.Count * m.Atoms(recipe).Sum(part => part.Length)));

    T* Allocate<T>(int length) where T : unmanaged
    {
        var buffer = new Buffer<T>(length);
        memory.Add(buffer);
        return buffer.Pointer;
    }

    AtomArrays AllocateAtoms() => new()
    {
        Position = Allocate<int>(4 * AtomCount),
        Vx = Allocate<float>(AtomCount), Vy = Allocate<float>(AtomCount), Vz = Allocate<float>(AtomCount),
        Species = Allocate<int>(AtomCount), Element = Allocate<int>(AtomCount), Id = Allocate<int>(AtomCount),
        BondCount = Allocate<int>(AtomCount), Bonds = Allocate<int>(AtomCount * MaxBonds),
    };

    public void Run(long steps)
    {
        for (long i = 0; i < steps; i++) Advance();
    }

    public void Advance()
    {
        Step++;
        Move(MoveMode.Dynamics);
        if (Step % Recipe.Reactions.Every == 0 && Rules.Rules.Count > 0) React();
        if (Recipe.Environment.Mutation > 0) Mutate();
        if (Recipe.Environment.Flood is { } flood && Step % flood.Every == 0) Flood(flood);
    }

    // ---------------------------------------------------------------- reading the state

    /// <summary>Atoms are addressed by position in the current sort order; <see cref="Id"/> stays the same for the whole run.</summary>
    public int Id(int atom) => atoms.Id[atom];
    public int ElementOf(int atom) => atoms.Element[atom];
    public int StateOf(int atom) => atoms.Species[atom] % Rules.StateCount;
    public int BondCount(int atom) => atoms.BondCount[atom];
    public int Bond(int atom, int k) => atoms.Bonds[atom * MaxBonds + k];
    public Vector3 Position(int atom) => new((uint)atoms.Position[4 * atom] * scaleX, (uint)atoms.Position[4 * atom + 1] * scaleY, (uint)atoms.Position[4 * atom + 2] * scaleZ);

    /// <summary>Measured from the kinetic energy; should match the recipe's temperature.</summary>
    public double Temperature()
    {
        double e = 0;
        for (int i = 0; i < AtomCount; i++) e += (double)atoms.Vx[i] * atoms.Vx[i] + (double)atoms.Vy[i] * atoms.Vy[i] + (double)atoms.Vz[i] * atoms.Vz[i];
        return e / ((double)Dimensions * AtomCount);
    }

    /// <summary>The shortest vector from one atom to another across the periodic box.</summary>
    public Vector3 Offset(int from, int to)
    {
        int* a = atoms.Position + 4 * from, b = atoms.Position + 4 * to;
        return new((b[0] - a[0]) * scaleX, (b[1] - a[1]) * scaleY, (b[2] - a[2]) * scaleZ);
    }

    int[]? indexOfId;
    int IndexOf(int id)
    {
        if (indexOfId is null)
        {
            indexOfId = new int[AtomCount];
            for (int i = 0; i < AtomCount; i++) indexOfId[atoms.Id[i]] = i;
        }
        return indexOfId[id];
    }

    // ---------------------------------------------------------------- initial placement

    int ToGrid(float position, int axis) => (int)(uint)(ulong)((double)(position / boxSize[axis] - MathF.Floor(position / boxSize[axis])) * 4294967296.0);

    void Place(IReadOnlyList<Specimen> extra)
    {
        var random = new Sequence(Noise.Key(Recipe.Seed, 0, 1));
        int n = 0;
        void Put(Vector3 at, int element, int state)
        {
            atoms.Position[4 * n] = ToGrid(at.X, 0);
            atoms.Position[4 * n + 1] = ToGrid(at.Y, 1);
            atoms.Position[4 * n + 2] = is3D ? ToGrid(at.Z, 2) : 0;
            atoms.Element[n] = element;
            atoms.Species[n] = element * Rules.StateCount + state;
            atoms.Id[n] = n;
            n++;
        }
        void Chain((int element, int state)[] chain, Vector3 start, Vector3 direction)
        {
            for (int k = 0; k < chain.Length; k++)
            {
                Put(start + direction * k, chain[k].element, chain[k].state);
                if (k > 0) Link(n - 2, n - 1);
            }
        }
        float Radius(int size) => size * Recipe.Physics.BondLength / MathF.Tau;
        void Ring(MoleculeSettings molecule, Vector3 centre)
        {
            var ring = molecule.Atoms(Recipe)[0];
            int first = n;
            for (int k = 0; k < ring.Length; k++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * k / ring.Length);
                Put(centre + new Vector3(cos, sin, 0) * Radius(ring.Length), ring[k].element, ring[k].state);
                if (k > 0) Link(n - 2, n - 1);
            }
            Link(n - 1, first);
            // The contents are stacked in rows. A chain takes one of them, and a ring as many as it needs.
            int Rows(MoleculeSettings m) => m.Ring is null ? 1 : (int)MathF.Ceiling((2 * Radius(m.Size) + 1) / 1.5f);
            int all = molecule.Contents.Sum(Rows), above = 0;
            foreach (var m in molecule.Contents)
            {
                var atoms = m.Atoms(Recipe)[0];
                float height = 1.5f * (above + (Rows(m) + 1) / 2f - (all + 1) / 2f);
                if (m.Ring is null) Chain(atoms, centre + new Vector3(-atoms.Length / 2f, height, 0), Vector3.UnitX);
                else Ring(m, centre + new Vector3(0, height, 0));
                above += Rows(m);
            }
        }
        void Shell(MoleculeSettings molecule, Vector3 centre)
        {
            float spacing = Recipe.Physics.BondLength;
            var chain = molecule.Atoms(Recipe)[0];
            // Both layers get the same area per chain, 1.2 square units, measured half-way along the chains.
            float half = chain.Length * spacing / 2, radius = MathF.Sqrt(Math.Max(0, 1.2f * molecule.Size / (8 * MathF.PI) - half * half)), hollow = radius - 2 * half;
            var contents = molecule.Contents.Select(m => m.Atoms(Recipe)[0]).ToArray();
            if (radius - half < 1) throw new RecipeException($"a shell of {molecule.Size} chains is too small to be hollow");
            if (2 * (radius + 2 * half) > Math.Min(boxSize[0], Math.Min(boxSize[1], boxSize[2]))) throw new RecipeException($"a shell of {molecule.Size} chains needs a box of at least {2 * (radius + 2 * half):0}");
            int outside = (int)MathF.Round(molecule.Size * (radius + half) * (radius + half) / (2 * (radius * radius + half * half)));
            Layer(outside, 1);
            Layer(molecule.Size - outside, -1);
            // The contents lie in one column, or if that is too high, side by side in all directions, from the middle outwards.
            float longest = contents.Select(c => (c.Length - 1) * spacing).DefaultIfEmpty(0).Max();
            bool Fits(Vector3 middle, float length) => (middle with { X = MathF.Abs(middle.X) + length / 2 }).Length() <= hollow;
            Vector3[] places = [.. contents.Select((_, k) => new Vector3(0, 1.5f * (k - (contents.Length - 1) / 2f), 0))];
            if (!contents.Zip(places).All(c => Fits(c.Second, (c.First.Length - 1) * spacing)))
            {
                int reach = (int)(hollow / 1.5f);
                var steps = Enumerable.Range(-reach, 2 * reach + 1).ToArray();
                places = [.. from x in steps from y in steps from z in steps let at = new Vector3(x * (longest + 1.5f), y * 1.5f, z * 1.5f) where Fits(at, longest) orderby at.LengthSquared() select at];
                if (places.Length < contents.Length) throw new RecipeException($"{contents.Length} molecules do not fit into a shell of {molecule.Size} chains");
            }
            for (int k = 0; k < contents.Length; k++) Chain(contents[k], centre + places[k] - (contents[k].Length - 1) * spacing / 2 * Vector3.UnitX, Vector3.UnitX);

            // Points on a spiral from pole to pole are spread evenly over a sphere.
            void Layer(int count, int side)
            {
                for (int k = 0; k < count; k++)
                {
                    float z = 1 - (2 * k + 1f) / count, across = MathF.Sqrt(1 - z * z);
                    var (sin, cos) = MathF.SinCos(k * MathF.PI * (3 - MathF.Sqrt(5)));
                    var direction = new Vector3(cos * across, sin * across, z);
                    Chain(chain, centre + direction * (radius + side * (chain.Length - 0.5f) * spacing), -side * direction * spacing);
                }
            }
        }
        Vector3 Anywhere() => new(random.Next() * boxSize[0], random.Next() * boxSize[1], is3D ? random.Next() * boxSize[2] : 0);

        int rings = Recipe.Molecules.Where(m => m.Ring is not null || m.Shell is not null).Sum(m => m.Count), ringsPlaced = 0, perRow = (int)Math.Ceiling(Math.Sqrt(rings));
        Vector3 RingPlace(MoleculeSettings m, int k) => m.At is { } at ? new(at[0], at[1], is3D ? at[2] : 0) : new(boxSize[0] * (k % perRow + 0.5f) / perRow, boxSize[1] * (k / perRow + 0.5f) / perRow, is3D ? boxSize[2] / 2 : 0);
        var closed = Recipe.Molecules.Where(m => m.Ring is not null || m.Shell is not null).SelectMany(m => Enumerable.Repeat(m, m.Count))
            .Select((m, k) => (centre: RingPlace(m, k), radius: m.Ring is not null ? Radius(m.Size) : MathF.Sqrt(1.2f * m.Size / (8 * MathF.PI)) + m.Atoms(Recipe)[0].Length * Recipe.Physics.BondLength)).ToArray();
        Vector3 Outside(int length)
        {
            for (int attempt = 0; attempt < 10000; attempt++)
            {
                var at = Anywhere();
                if (closed.All(c => Wrapped(at - c.centre).Length() > c.radius + length)) return at;
            }
            throw new RecipeException("there is no room outside the rings");
        }
        Vector3 Wrapped(Vector3 d) => new(d.X - boxSize[0] * MathF.Round(d.X / boxSize[0]), d.Y - boxSize[1] * MathF.Round(d.Y / boxSize[1]), is3D ? d.Z - boxSize[2] * MathF.Round(d.Z / boxSize[2]) : 0);
        foreach (var molecule in Recipe.Molecules.Where(m => m.Random is null))
        {
            var parts = molecule.Atoms(Recipe);
            for (int c = 0; c < molecule.Count; c++)
            {
                if (molecule.Structure is not null) { Chain(parts[0], molecule.Outside ? Outside(parts[0].Length) : Anywhere(), random.Direction(Dimensions)); continue; }
                var place = RingPlace(molecule, ringsPlaced);
                if (molecule.Ring is not null) Ring(molecule, place); else Shell(molecule, place);
                ringsPlaced++;
            }
        }
        foreach (var specimen in extra)
        {
            int first = n;
            var centre = Anywhere();
            // A random turn: in 3D around a random axis, which is close enough to uniform.
            var turn = Matrix4x4.CreateFromAxisAngle(is3D ? Vector3.Normalize(random.Direction(3)) : Vector3.UnitZ, random.Next() * MathF.Tau);
            for (int k = 0; k < specimen.Elements.Length; k++)
            {
                int state = specimen.States[k];
                if (state >= Rules.StateCount) throw new RecipeException($"{specimen.Form} has states that do not exist in this recipe");
                Put(centre + Vector3.Transform(specimen.Positions[k], turn), specimen.Elements[k], state);
            }
            foreach (var (i, j) in specimen.Bonds) Link(first + i, first + j);
        }
        int element = 0;
        foreach (var e in Recipe.Elements.Values)
        {
            for (int c = 0; c < e.Count; c++) Put(Anywhere(), element, e.State);
            element++;
        }
        // Random chains take free atoms out of the soup, each of them at most once.
        int free = Recipe.Elements.Values.Sum(e => e.Count);
        var unused = Enumerable.Range(n - free, free).ToArray();
        foreach (var molecule in Recipe.Molecules.Where(m => m.Random is not null))
            for (int c = 0; c < molecule.Count; c++)
            {
                Vector3 start = Anywhere(), direction = random.Direction(Dimensions);
                for (int k = 0, previous = -1; k < molecule.Random; k++)
                {
                    int pick = (int)(random.Next() * free), i = unused[pick];
                    unused[pick] = unused[--free];
                    n = i;
                    Put(start + direction * k, atoms.Element[i], (int)(random.Next() * Rules.StateCount));
                    if (previous >= 0) Link(previous, i);
                    previous = i;
                }
            }
        for (int i = 0; i < AtomCount; i++)
        {
            if (atoms.BondCount[i] > maxBonds[atoms.Element[i]]) throw new RecipeException($"a starting molecule gives {Rules.Elements[atoms.Element[i]]} more bonds than its maxBonds");
            RefreshTag(i);
        }
    }

    // ---------------------------------------------------------------- environment

    void Mutate()
    {
        ulong key = Noise.Key(Recipe.Seed, Step, 5);
        double expected = Recipe.Environment.Mutation * AtomCount;
        int hits = (int)expected;
        if ((Noise.Mix(key) >> 11) * (1.0 / (1UL << 53)) < expected - hits) hits++;
        for (uint h = 0; h < hits; h++)
        {
            ulong r = Noise.Pair(key, h, 1);
            int i = (int)((r >> 32) * (ulong)AtomCount >> 32);
            atoms.Species[i] = atoms.Element[i] * Rules.StateCount + (int)((r & 0xffffffff) * (ulong)Rules.StateCount >> 32);
            RefreshTag(i);
        }
    }

    void Flood(FloodSettings flood)
    {
        bool farSide = Step / flood.Every % 2 == 0;
        ulong key = Noise.Key(Recipe.Seed, Step, 6);
        double width = Math.Min(flood.Fraction, 1) * 4294967295.0;
        var separated = new List<int>();
        for (int i = 0; i < AtomCount; i++)
        {
            int* p = atoms.Position + 4 * i;
            uint x = farSide ? ~(uint)p[0] : (uint)p[0];
            if (x > width) continue;
            if (atoms.BondCount[i] > 0) separated.Add(i);
            while (atoms.BondCount[i] > 0)
            {
                separated.Add(atoms.Bonds[i * MaxBonds]);
                Unlink(i, atoms.Bonds[i * MaxBonds]);
            }
            atoms.Species[i] = startSpecies[atoms.Element[i]];
            RefreshTag(i);
            ulong a = Noise.Pair(key, (uint)atoms.Id[i], 1), b = Noise.Pair(key, (uint)atoms.Id[i], 2);
            x = (uint)((a >> 32) * (1.0 / 4294967296.0) * width);
            p[0] = (int)(farSide ? ~x : x);
            p[1] = (int)a;
            if (is3D) p[2] = (int)b;
        }
        Family.Separated(CollectionsMarshal.AsSpan(separated));
        Rebuild();
        Settle(SettleStepsAfterFlood);
    }

    public void Dispose()
    {
        workers.Dispose();
        foreach (var m in memory) m.Dispose();
        DisposeNeighbours();
        memory.Clear();
    }
}
