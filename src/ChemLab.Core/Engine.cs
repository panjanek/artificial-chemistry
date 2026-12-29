using System.Numerics;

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
    public IReadOnlyList<float> BoxSize => boxSize;

    public Engine(Recipe recipe, int threads = 0) : this(recipe, threads, CountAtoms(recipe))
    {
        Place();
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

    void Place()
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
        Vector3 Anywhere() => new(random.Next() * boxSize[0], random.Next() * boxSize[1], is3D ? random.Next() * boxSize[2] : 0);

        int rings = Recipe.Molecules.Where(m => m.Ring is not null).Sum(m => m.Count), ringsPlaced = 0, perRow = (int)Math.Ceiling(Math.Sqrt(rings));
        foreach (var molecule in Recipe.Molecules)
        {
            var parts = molecule.Atoms(Recipe);
            for (int c = 0; c < molecule.Count; c++)
            {
                if (molecule.Ring is null) { Chain(parts[0], Anywhere(), random.Direction(Dimensions)); continue; }
                var ring = parts[0];
                var centre = new Vector3(boxSize[0] * (ringsPlaced % perRow + 0.5f) / perRow, boxSize[1] * (ringsPlaced / perRow + 0.5f) / perRow, is3D ? boxSize[2] / 2 : 0);
                float radius = ring.Length * Recipe.Physics.BondLength / MathF.Tau;
                int first = n;
                for (int k = 0; k < ring.Length; k++)
                {
                    var (sin, cos) = MathF.SinCos(MathF.Tau * k / ring.Length);
                    Put(centre + new Vector3(cos, sin, 0) * radius, ring[k].element, ring[k].state);
                    if (k > 0) Link(n - 2, n - 1);
                }
                Link(n - 1, first);
                for (int k = 1; k < parts.Length; k++) Chain(parts[k], centre + new Vector3(-parts[k].Length / 2f, 1.5f * (k - parts.Length / 2f), 0), Vector3.UnitX);
                ringsPlaced++;
            }
        }
        int element = 0;
        foreach (var e in Recipe.Elements.Values)
        {
            for (int c = 0; c < e.Count; c++) Put(Anywhere(), element, e.State);
            element++;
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
        for (int i = 0; i < AtomCount; i++)
        {
            int* p = atoms.Position + 4 * i;
            uint x = farSide ? ~(uint)p[0] : (uint)p[0];
            if (x > width) continue;
            while (atoms.BondCount[i] > 0) Unlink(i, atoms.Bonds[i * MaxBonds]);
            atoms.Species[i] = startSpecies[atoms.Element[i]];
            RefreshTag(i);
            ulong a = Noise.Pair(key, (uint)atoms.Id[i], 1), b = Noise.Pair(key, (uint)atoms.Id[i], 2);
            x = (uint)((a >> 32) * (1.0 / 4294967296.0) * width);
            p[0] = (int)(farSide ? ~x : x);
            p[1] = (int)a;
            if (is3D) p[2] = (int)b;
        }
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
