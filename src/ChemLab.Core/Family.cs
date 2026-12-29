using System.Runtime.InteropServices;

namespace ChemLab;

/// <summary>How a molecule came into being.</summary>
public enum Origin
{
    /// <summary>It was there when the record begins.</summary>
    Start,
    /// <summary>Free atoms came together without a parent.</summary>
    Assembled,
    /// <summary>It was built on another molecule from new atoms and has the same structure.</summary>
    Copy,
    /// <summary>It was built on another molecule from new atoms, but has a different structure.</summary>
    Variant,
    /// <summary>It is a broken-off part of another molecule.</summary>
    Fragment,
}

/// <summary>A birth or an end, one line of family.csv. Ids count up from 1; a parent of 0 means none.</summary>
/// <param name="Generation">Number of exact copies in a row that lead to this molecule.</param>
public sealed record FamilyEvent(long Step, string Event, int Id, int Parent, int Generation, string Species);

/// <summary>How often a species was copied exactly, and the longest line of such copies.</summary>
public sealed record Copying(string Species, long Copies, int Generations);

/// <summary>
/// Records who descends from whom, without knowing anything about the rules.
/// <para>
/// Every molecule is an individual that owns its atoms. Those it had when it came into being are its core; atoms that join
/// later are guests. When a molecule falls apart, each individual lives on in the piece with most of its core. A piece that
/// is left without an owner is a new individual, and the previous owner of its atoms is its parent. A strand that builds a
/// copy of itself from free atoms and lets go of it thus becomes a parent. Two molecules that merely stick together for a
/// while keep their identities and do not.
/// </para>
/// </summary>
public sealed class Family
{
    const int LongestName = 64; // atoms; larger molecules are only described by their size

    sealed class Individual
    {
        public int Id, Parent, Generation, Core, Atoms;
        public Origin Origin;
        public bool Listed;
        public string Name = "";
    }

    readonly Engine engine;
    readonly int[] owner;             // by atom id; 0 = free atom
    readonly bool[] core;             // by atom id
    readonly Dictionary<int, Individual> alive = [];
    readonly Dictionary<string, (long copies, int generations)> copied = [];
    int lastId;

    readonly int[] visited;           // by current atom index
    int visit;
    readonly List<List<int>> pieces = [];
    readonly List<FamilyEvent> events = [];

    internal Family(Engine engine, bool start = true)
    {
        this.engine = engine;
        owner = new int[engine.AtomCount];
        core = new bool[engine.AtomCount];
        visited = new int[engine.AtomCount];
        if (!start) return;
        visit++;
        for (int i = 0; i < engine.AtomCount; i++)
        {
            if (visited[i] == visit || engine.BondCount(i) == 0) continue;
            var members = Piece(i);
            Settle(members, NewIndividual(Origin.Start, 0, 0, NameOf(members)));
        }
    }

    /// <summary>Species that were copied exactly, the most often copied first.</summary>
    public IEnumerable<Copying> Copied => copied.Select(c => new Copying(c.Key, c.Value.copies, c.Value.generations))
        .OrderByDescending(c => c.Copies).ThenBy(c => c.Species, StringComparer.Ordinal);

    /// <summary>The individual that owns this atom (current index), or 0.</summary>
    internal int OwnerOf(int atom) => owner[engine.Id(atom)];

    /// <summary>
    /// The events since the last call. Copies and variants are listed when they are born, other molecules when they first
    /// become parents, since most of them never matter.
    /// </summary>
    public List<FamilyEvent> TakeEvents()
    {
        var taken = events.ToList();
        events.Clear();
        return taken;
    }

    // ---------------------------------------------------------------- following the reactions

    /// <summary>Two atoms were bonded. Call this before <see cref="Separated"/> if a reaction does both.</summary>
    internal void Joined(int i, int j)
    {
        int a = engine.Id(i), b = engine.Id(j);
        if (owner[a] == 0 && owner[b] == 0)
        {
            var first = NewIndividual(Origin.Assembled, 0, 0, "");
            Own(a, first, true);
            Own(b, first, true);
        }
        else if (owner[a] == 0) Own(a, alive[owner[b]], false);
        else if (owner[b] == 0) Own(b, alive[owner[a]], false);
    }

    /// <summary>Bonds were broken; these atoms had them. All bonds must already be up to date.</summary>
    internal void Separated(ReadOnlySpan<int> atoms)
    {
        visit++;
        pieces.Clear();
        foreach (int i in atoms) if (visited[i] != visit) pieces.Add(Piece(i));
        if (pieces.Count < 2) return; // still connected in another way

        // Where does each individual live on? Its core decides, then the number of its atoms.
        var homes = new Dictionary<int, (int piece, int core, int atoms)>();
        var present = new Dictionary<int, (int core, int atoms)>();
        for (int p = 0; p < pieces.Count; p++)
        {
            if (pieces[p].Count == 1) { Release(engine.Id(pieces[p][0])); continue; }
            Count(pieces[p], present);
            foreach (var (id, (cores, count)) in present)
                if (!homes.TryGetValue(id, out var h) || (cores, count).CompareTo((h.core, h.atoms)) > 0) homes[id] = (p, cores, count);
        }
        // Names are needed only if there is a birth.
        var names = new string?[pieces.Count];
        for (int p = 0; p < pieces.Count; p++)
        {
            var piece = pieces[p];
            if (piece.Count == 1) continue;
            Count(piece, present);
            var lodgers = present.Where(o => homes[o.Key].piece == p).ToList();
            if (lodgers.Count == present.Count) continue;
            if (lodgers.Count > 0)
            {
                // Atoms whose owner lives elsewhere become guests of the largest individual that stays here.
                var host = alive[lodgers.MaxBy(o => (o.Value.atoms, -o.Key)).Key];
                foreach (int i in piece)
                    if (homes[owner[engine.Id(i)]].piece != p) Own(engine.Id(i), host, false);
                continue;
            }
            var (parentId, (cores, count)) = present.MaxBy(o => (o.Value.atoms, -o.Key));
            var parent = alive[parentId];
            string name = names[p] ??= NameOf(piece), parentName = names[homes[parentId].piece] ??= NameOf(pieces[homes[parentId].piece]);
            bool copy = name == parentName || name == parent.Name;
            var origin = 2 * cores > count ? Origin.Fragment : copy ? Origin.Copy : Origin.Variant;
            var child = NewIndividual(origin, parentId, origin == Origin.Copy ? parent.Generation + 1 : 0, name);
            Settle(piece, child);
            if (origin == Origin.Fragment) continue;
            if (parent.Name == "") parent.Name = parentName;
            List(parent);
            List(child);
            if (origin != Origin.Copy) continue;
            var (copies, generations) = copied.GetValueOrDefault(name);
            copied[name] = (copies + 1, Math.Max(generations, child.Generation));
        }
        // Individuals that have lost their whole core start anew with what they have.
        foreach (var (id, home) in homes)
            if (alive.TryGetValue(id, out var x) && x.Core == 0)
                foreach (int i in pieces[home.piece])
                    if (owner[engine.Id(i)] == id) { core[engine.Id(i)] = true; x.Core++; }
    }

    void Count(List<int> piece, Dictionary<int, (int core, int atoms)> present)
    {
        present.Clear();
        foreach (int i in piece)
        {
            int a = engine.Id(i);
            ref var n = ref CollectionsMarshal.GetValueRefOrAddDefault(present, owner[a], out _);
            n = (n.core + (core[a] ? 1 : 0), n.atoms + 1);
        }
    }

    Individual NewIndividual(Origin origin, int parent, int generation, string name)
    {
        var x = new Individual { Id = ++lastId, Origin = origin, Parent = parent, Generation = generation, Name = name };
        alive.Add(x.Id, x);
        return x;
    }

    void Settle(List<int> piece, Individual x)
    {
        foreach (int i in piece) Own(engine.Id(i), x, true);
    }

    void Own(int atom, Individual x, bool asCore)
    {
        Release(atom);
        (owner[atom], core[atom]) = (x.Id, asCore);
        x.Atoms++;
        if (asCore) x.Core++;
    }

    void Release(int atom)
    {
        if (owner[atom] == 0) return;
        var x = alive[owner[atom]];
        if (core[atom]) x.Core--;
        (owner[atom], core[atom]) = (0, false);
        if (--x.Atoms > 0) return;
        alive.Remove(x.Id);
        if (x.Listed) events.Add(new FamilyEvent(engine.Step, "end", x.Id, x.Parent, x.Generation, x.Name));
    }

    void List(Individual x)
    {
        if (x.Listed) return;
        x.Listed = true;
        events.Add(new FamilyEvent(engine.Step, x.Origin.ToString().ToLowerInvariant(), x.Id, x.Parent, x.Generation, x.Name));
    }

    /// <summary>The molecule that contains the atom, as current atom indices.</summary>
    List<int> Piece(int start)
    {
        var members = new List<int> { start };
        visited[start] = visit;
        for (int m = 0; m < members.Count; m++)
            for (int k = 0; k < engine.BondCount(members[m]); k++)
            {
                int j = engine.Bond(members[m], k);
                if (visited[j] == visit) continue;
                visited[j] = visit;
                members.Add(j);
            }
        return members;
    }

    string NameOf(List<int> members) => members.Count <= LongestName ? MoleculeAnalysis.Name(engine, members) : $"{members.Count} atoms";

    // ---------------------------------------------------------------- snapshots

    /// <summary>Events that were not taken yet are not saved.</summary>
    internal void Save(BinaryWriter w)
    {
        w.Write(lastId);
        w.Write(MemoryMarshal.AsBytes(owner.AsSpan()));
        w.Write(MemoryMarshal.AsBytes(core.AsSpan()));
        w.Write(alive.Count);
        foreach (var x in alive.Values.OrderBy(x => x.Id))
        {
            foreach (int v in new[] { x.Id, x.Parent, x.Generation }) w.Write(v);
            w.Write((byte)x.Origin);
            w.Write(x.Listed);
            w.Write(x.Name);
        }
        w.Write(copied.Count);
        foreach (var (name, (copies, generations)) in copied.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            w.Write(name);
            w.Write(copies);
            w.Write(generations);
        }
    }

    internal static Family Load(Engine engine, BinaryReader r)
    {
        var f = new Family(engine, start: false) { lastId = r.ReadInt32() };
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(f.owner.AsSpan()));
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(f.core.AsSpan()));
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            var x = new Individual { Id = r.ReadInt32(), Parent = r.ReadInt32(), Generation = r.ReadInt32(), Origin = (Origin)r.ReadByte(), Listed = r.ReadBoolean(), Name = r.ReadString() };
            f.alive.Add(x.Id, x);
        }
        for (int a = 0; a < f.owner.Length; a++)
            if (f.owner[a] != 0) { var x = f.alive[f.owner[a]]; x.Atoms++; if (f.core[a]) x.Core++; }
        for (int n = r.ReadInt32(); n > 0; n--) f.copied.Add(r.ReadString(), (r.ReadInt64(), r.ReadInt32()));
        return f;
    }
}
