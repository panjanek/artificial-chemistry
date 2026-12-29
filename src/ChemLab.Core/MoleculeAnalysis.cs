namespace ChemLab;

/// <summary>
/// Finds the molecules (groups of bonded atoms) and names them by structure, so that equal molecules can be counted.
/// Names use elements only, not states:
/// <list type="bullet">
/// <item><c>EABF</c> an unbranched chain, spelled in the alphabetically first reading direction</item>
/// <item><c>ring:AAB</c> a ring, starting where the spelling comes first alphabetically</item>
/// <item><c>tree:A4B1#5e0c</c>, <c>net2:A5B4#91ab</c> branched molecules without / with 2 loops: composition plus a structural code</item>
/// <item><c>chain:A107B1#03fd</c>, <c>ring:A90#7b21</c> chains and rings too long to spell out</item>
/// </list>
/// The structural code tells most isomers apart, but two very regular networks can share one.
/// </summary>
public sealed class MoleculeAnalysis
{
    public const int LongestSpelling = 48;

    /// <summary>Molecule number of each atom, by position in the engine's current order.</summary>
    public int[] MoleculeOf { get; }
    /// <summary>Molecules with at least two atoms.</summary>
    public int Molecules { get; private set; }
    public int FreeAtoms { get; private set; }
    public int Bonds { get; private set; }
    public int Largest { get; private set; }
    /// <summary>Size of the molecule that a randomly chosen bonded atom belongs to, on average.</summary>
    public double MeanSize { get; private set; }
    /// <summary>Independent closed loops in all molecules together.</summary>
    public int Loops { get; private set; }
    /// <summary>Molecules that are a single ring without branches.</summary>
    public int Rings { get; private set; }
    /// <summary>Count and size of each distinct molecule.</summary>
    public Dictionary<string, (int count, int atoms)> Species { get; } = [];

    readonly List<string> names = [];

    /// <summary>Name of the molecule that contains the atom; empty for a free atom.</summary>
    public string NameOf(int atom) => names[MoleculeOf[atom]];

    public MoleculeAnalysis(Engine engine)
    {
        int n = engine.AtomCount;
        MoleculeOf = new int[n];
        Array.Fill(MoleculeOf, -1);
        var members = new List<int>();
        long squares = 0;
        int molecules = 0;
        for (int first = 0; first < n; first++)
        {
            if (MoleculeOf[first] >= 0) continue;
            int id = molecules++;
            MoleculeOf[first] = id;
            if (engine.BondCount(first) == 0)
            {
                FreeAtoms++;
                names.Add("");
                continue;
            }
            members.Clear();
            members.Add(first);
            for (int m = 0; m < members.Count; m++)
            {
                int i = members[m];
                for (int k = 0; k < engine.BondCount(i); k++)
                {
                    int j = engine.Bond(i, k);
                    if (MoleculeOf[j] < 0) { MoleculeOf[j] = id; members.Add(j); }
                }
            }
            var (bonds, mostBonds) = CountBonds(engine, members);
            int size = members.Count, loops = bonds - size + 1;
            Molecules++;
            Bonds += bonds;
            Loops += loops;
            Largest = Math.Max(Largest, size);
            squares += (long)size * size;
            if (loops == 1 && mostBonds == 2) Rings++;
            string name = Name(engine, members);
            names.Add(name);
            Species[name] = (Species.GetValueOrDefault(name).count + 1, size);
        }
        if (n > FreeAtoms) MeanSize = (double)squares / (n - FreeAtoms);
    }

    public IEnumerable<(string name, int count, int atoms)> MostCommon(int limit) => Species
        .OrderByDescending(s => s.Value.count).ThenByDescending(s => s.Value.atoms).ThenBy(s => s.Key, StringComparer.Ordinal)
        .Take(limit).Select(s => (s.Key, s.Value.count, s.Value.atoms));

    static (int all, int most) CountBonds(Engine engine, List<int> members)
    {
        int ends = 0, most = 0;
        foreach (int i in members) (ends, most) = (ends + engine.BondCount(i), Math.Max(most, engine.BondCount(i)));
        return (ends / 2, most);
    }

    /// <summary>The name of the molecule made of exactly these atoms (current indices).</summary>
    /// <param name="withStates">Distinguish atoms by their state as well, as in E8-A1-B1-F1.</param>
    public static string Name(Engine engine, List<int> members, bool withStates = false)
    {
        int LabelOf(int atom) => withStates ? engine.ElementOf(atom) * engine.Rules.StateCount + engine.StateOf(atom) : engine.ElementOf(atom);
        string Text(int label) => withStates ? engine.Rules.SpeciesName(label) : engine.Rules.Elements[label];
        string separator = !withStates && engine.Rules.Elements.All(e => e.Length == 1) ? "" : "-";
        string Spell(IEnumerable<int> labels) => string.Join(separator, labels.Select(Text));

        var (bonds, mostBonds) = CountBonds(engine, members);
        int loops = bonds - members.Count + 1;
        bool line = mostBonds <= 2, ring = line && loops == 1;
        if (line && members.Count <= LongestSpelling)
        {
            var sequence = Walk(engine, ring ? members[0] : members.First(i => engine.BondCount(i) == 1), members.Count).Select(LabelOf).ToList();
            return ring ? "ring:" + SmallestRotation(sequence, Spell) : Smallest(Spell(sequence), Spell(Enumerable.Reverse(sequence)));
        }
        string kind = ring ? "ring" : line ? "chain" : loops == 0 ? "tree" : "net" + loops;
        var composition = members.GroupBy(LabelOf).OrderBy(g => g.Key).Select(g => withStates ? $"{Text(g.Key)}x{g.Count()} " : Text(g.Key) + g.Count());
        return $"{kind}:{string.Concat(composition).TrimEnd()}#{StructureCode(engine, members, LabelOf):x4}";
    }

    /// <summary>The atoms of a chain or ring in the order in which they are bonded.</summary>
    static List<int> Walk(Engine engine, int start, int length)
    {
        var atoms = new List<int>(length);
        for (int current = start, previous = -1; atoms.Count < length;)
        {
            atoms.Add(current);
            int next = -1;
            for (int k = 0; k < engine.BondCount(current); k++)
                if (engine.Bond(current, k) != previous) { next = engine.Bond(current, k); break; }
            (previous, current) = (current, next);
        }
        return atoms;
    }

    static string Smallest(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a : b;

    static string SmallestRotation(List<int> ring, Func<IEnumerable<int>, string> spell)
    {
        string? best = null;
        for (int shift = 0; shift < ring.Count; shift++)
        {
            var turned = Enumerable.Range(0, ring.Count).Select(k => ring[(k + shift) % ring.Count]).ToList();
            string s = Smallest(spell(turned), spell(Enumerable.Reverse(turned)));
            best = best is null ? s : Smallest(best, s);
        }
        return best!;
    }

    /// <summary>Repeatedly mixes each atom's label with those of its neighbours (Weisfeiler-Leman), then combines all labels.</summary>
    static ushort StructureCode(Engine engine, List<int> members, Func<int, int> labelOf)
    {
        var label = members.ToDictionary(i => i, i => Noise.Mix((ulong)labelOf(i) + 1));
        for (int round = 0; round < Math.Min(8, members.Count); round++)
        {
            var next = new Dictionary<int, ulong>(label.Count);
            foreach (int i in members)
            {
                ulong around = 0;
                for (int k = 0; k < engine.BondCount(i); k++) around += Noise.Mix(label[engine.Bond(i, k)] + 0x9E3779B97F4A7C15);
                next[i] = Noise.Mix(label[i] * 31 + around);
            }
            label = next;
        }
        ulong all = 0;
        foreach (var l in label.Values) all += Noise.Mix(l ^ 0x5bd1e995);
        return (ushort)(Noise.Mix(all) >> 48);
    }
}
