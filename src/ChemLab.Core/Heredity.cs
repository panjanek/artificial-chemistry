namespace ChemLab;

/// <summary>What a run shows about reproduction, taken from its record of births alone, without knowing the rules.</summary>
/// <param name="Births">Molecules that were built on a parent from new atoms.</param>
/// <param name="Copies">Those that have the same structure as their parent.</param>
/// <param name="Bits">
/// How much the structure of the parent says about that of the child. 0 if all children look the same, or if they look
/// different but not like their parents; 1 if two kinds occur equally often and each has only children of its own kind.
/// </param>
/// <param name="Best">The kind with the most atoms in its copies, copied over at least two generations; empty if there is none.</param>
/// <param name="Kinds">Kinds that were copied at least three times and over at least two generations.</param>
public sealed record Heredity(int Births, int Copies, double Bits, string Best, int BestAtoms, int BestCopies, double BestFidelity, int Generations, int Kinds)
{
    /// <summary>With fewer births, the number of bits would be mostly chance, so it is 0.</summary>
    const int EnoughBirths = 30;
    public static readonly Heredity None = new(0, 0, 0, "", 0, 0, 0, 0, 0);
    /// <summary>The share of births that were exact copies.</summary>
    public double Fidelity => Births == 0 ? 0 : (double)Copies / Births;

    public static Heredity Of(IReadOnlyList<FamilyEvent> events)
    {
        var species = new Dictionary<int, string>();
        var births = new List<(string parent, string child)>();
        var kinds = new Dictionary<string, (int copies, int generations)>();
        foreach (var e in events)
        {
            if (e.Event == "end") continue;
            species[e.Id] = e.Species;
            if (e.Event is not ("copy" or "variant") || !species.TryGetValue(e.Parent, out string? parent)) continue;
            births.Add((e.Event == "copy" ? e.Species : parent, e.Species));
            if (e.Event != "copy") continue;
            var (n, g) = kinds.GetValueOrDefault(e.Species);
            kinds[e.Species] = (n + 1, Math.Max(g, e.Generation));
        }
        if (births.Count == 0) return None;
        var best = kinds.Where(k => k.Value.generations >= 2).OrderByDescending(k => k.Value.copies * AtomsIn(k.Key)).ThenBy(k => k.Key, StringComparer.Ordinal).FirstOrDefault();
        int ofBest = best.Key is null ? 0 : births.Count(b => b.parent == best.Key);
        return new Heredity(births.Count, kinds.Values.Sum(k => k.copies), births.Count < EnoughBirths ? 0 : Information(births), best.Key ?? "", best.Key is null ? 0 : AtomsIn(best.Key),
            best.Value.copies, ofBest == 0 ? 0 : (double)best.Value.copies / ofBest, best.Value.generations, kinds.Values.Count(k => k.copies >= 3 && k.generations >= 2));
    }

    /// <summary>Number of atoms in a molecule with this name; see <see cref="MoleculeAnalysis"/>.</summary>
    public static int AtomsIn(string name)
    {
        if (char.IsDigit(name[0])) return int.Parse(name.Split(' ')[0]); // "70 atoms"
        string body = name[(name.IndexOf(':') + 1)..].Split('#')[0];
        return name.Contains('#') ? body.Split(body.Where(char.IsLetter).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries).Sum(int.Parse) : body.Count(char.IsUpper);
    }

    /// <summary>
    /// Mutual information between two texts in bits. Few pairs of many kinds always seem to be related, so the average
    /// for the same texts paired at random is taken off.
    /// </summary>
    internal static double Information(IReadOnlyList<(string a, string b)> pairs)
    {
        const int Shuffles = 10;
        int n = pairs.Count;
        static int[] Numbered(IEnumerable<string> texts)
        {
            var known = new Dictionary<string, int>();
            return [.. texts.Select(t => { known.TryAdd(t, known.Count); return known[t]; })];
        }
        int[] a = Numbered(pairs.Select(p => p.a)), b = Numbered(pairs.Select(p => p.b));
        if (a.Max() == 0 || b.Max() == 0) return 0;
        double Entropy<T>(IEnumerable<T> items) where T : notnull => -items.CountBy(x => x).Sum(g => (double)g.Value / n * Math.Log2((double)g.Value / n));
        double alone = Entropy(a) + Entropy(b), measured = alone - Entropy(a.Zip(b)), byChance = 0;
        var random = new Sequence(Noise.Key(n, 0, 11));
        for (int s = 0; s < Shuffles; s++)
        {
            for (int i = n - 1; i > 0; i--) { int j = (int)(random.Next() * (i + 1)); (b[i], b[j]) = (b[j], b[i]); }
            byChance += (alone - Entropy(a.Zip(b))) / Shuffles;
        }
        return Math.Max(0, measured - byChance);
    }
}
