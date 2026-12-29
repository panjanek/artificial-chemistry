using System.Globalization;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>What a rule requires of two of its atoms before it can fire.</summary>
public enum Relation
{
    /// <summary>'+' touching, but not bonded to each other.</summary>
    Apart,
    /// <summary>'-' bonded to each other.</summary>
    Bonded,
    /// <summary>'^' not bonded, but both bonded to the same atom.</summary>
    SharedNeighbour,
    /// <summary>'~' not bonded, but connected through at most three bonds.</summary>
    Near,
}

/// <summary>One atom of a rule: an element, or a small letter for any element, with its state before and after.</summary>
public readonly record struct RuleAtom(string Name, int Before, int After);

/// <summary>One line of the recipe's rule list, with one, two or three atoms in the order of its left side.</summary>
/// <param name="Before">Relations between the first and second and between the second and third atom.</param>
/// <param name="BondsAfter">Which pairs are bonded afterwards: <see cref="RuleSet.FirstPair"/> and so on.</param>
public sealed record Rule(string Text, RuleAtom[] Atoms, Relation[] Before, byte BondsAfter, double Probability)
{
    /// <summary>True if the rule gives this element a bond that was not there before.</summary>
    public bool AddsBondTo(string element)
    {
        int added = BondsAfter;
        for (int i = 0; i < Before.Length; i++) if (Before[i] == Relation.Bonded) added &= ~(1 << i);
        bool Has(int pair, int i, int j) => (added & pair) != 0 && (Atoms[i].Name == element || Atoms[j].Name == element);
        return Has(RuleSet.FirstPair, 0, 1) || Has(RuleSet.SecondPair, 1, 2) || Has(RuleSet.OuterPair, 0, 2);
    }
}

/// <summary>A rule for one or two atoms with its type variables filled in, ready for table lookup.</summary>
public struct RuleEntry
{
    /// <summary>Fires when a random 32-bit number is below this.</summary>
    public ulong Threshold;
    public int NewA, NewB, Source;
    public bool BondAfter;
}

/// <summary>The same for three atoms; B is the one in the middle of the rule's left side.</summary>
public record struct TripleEntry(ulong Threshold, int Source, int NewA, int NewB, int NewC, byte BondsAfter)
{
    /// <summary>The reaction stays the same if the middle atom swaps roles with the first (1) or the third (2).</summary>
    public byte Symmetric { get; init; }
}

/// <summary>
/// The recipe's rules compiled into tables. A "species" is an element in a particular state: element * StateCount + state.
/// <code>
/// A0 + B0 -> A1-B1 @0.1     touching -> bonded, with a probability per reaction round
/// A1-B1   -> A0 + B0        bonded -> not bonded
/// A1 ^ A2 -> A2-A3          both bonded to the same atom
/// x3 ~ y6 -> x2-y3          connected through at most three bonds; x, y = any element (same letter = same element)
/// A5      -> A0 @0.01       one atom changes by itself
/// A1-B1 + C0 -> A0 + B1-C1  three atoms: the middle one touches or is bonded to both others
/// a:M1-b:M1 + c:M0 -> a:M1-c:M1-b:M1   names tell which atom is which when the order changes
/// </code>
/// Of three atoms, exactly those pairs are bonded that are joined by '-': on the left as a condition, on the right as the result.
/// </summary>
public sealed class RuleSet
{
    public const int MaxState = 255;
    public const byte FirstPair = 1, SecondPair = 2, OuterPair = 4;
    internal const byte ApartBit = 1, BondedBit = 2, SharedBit = 4, NearBit = 8, SingleBit = 16, MiddleBit = 32, OuterBit = 64;

    public string[] Elements { get; }
    public int StateCount { get; }
    public int SpeciesCount { get; }
    public IReadOnlyList<Rule> Rules { get; }
    public bool HasTriples { get; }

    /// <summary>Entries for (relation, a, b) lie between PairStart[k] and PairStart[k + 1], k = (relation * S + a) * S + b.</summary>
    internal readonly int[] PairStart, SingleStart;
    internal readonly RuleEntry[] PairEntries, SingleEntries;
    /// <summary>Which relations have a rule for a species pair, and what a species can take part in.</summary>
    internal readonly byte[] PairMask, SpeciesMask;
    /// <summary>For (middle, outer) species: whether some three-atom rule wants them apart or bonded. Empty without such rules.</summary>
    internal readonly byte[] TripleMask = [];
    internal readonly TripleEntry[] TripleEntries;
    readonly Dictionary<long, (int start, int end)> tripleRange = [];

    static readonly Regex AtomText = new(@"^(?:([a-z]):)?([A-Z][a-z]*|[a-z])(\d{1,3})$");
    static readonly Regex Operator = new(@"\s*([-+^~])\s*");
    const string NameThem = "as in 'a:M1-b:M1 + c:M0 -> a:M1-c:M1-b:M1'";

    public RuleSet(Recipe recipe)
    {
        Elements = [.. recipe.Elements.Keys];
        var errors = new List<string>();
        var rules = new List<Rule>();
        for (int i = 0; i < recipe.Rules.Count; i++)
        {
            try { rules.Add(ParseRule(recipe.Rules[i])); }
            catch (RecipeException e) { errors.Add($"rule {i + 1} '{recipe.Rules[i]}': {e.Message}"); }
        }
        if (errors.Count > 0) throw new RecipeException(string.Join("\n", errors));
        Rules = rules;
        HasTriples = rules.Any(r => r.Atoms.Length == 3);

        int top = recipe.Elements.Values.Select(e => e.State).DefaultIfEmpty(0).Max();
        foreach (var a in rules.SelectMany(r => r.Atoms)) top = Math.Max(top, Math.Max(a.Before, a.After));
        foreach (var part in recipe.Molecules.SelectMany(m => m.Atoms(recipe))) top = Math.Max(top, part.Max(a => a.state));
        StateCount = top + 1;
        int s = SpeciesCount = Elements.Length * StateCount;

        var pairs = new List<RuleEntry>?[4 * s * s];
        var singles = new List<RuleEntry>?[s];
        var triples = new SortedDictionary<long, List<TripleEntry>>();
        for (int i = 0; i < rules.Count; i++) Expand(rules[i], i, pairs, singles, triples);
        (PairStart, PairEntries) = Flatten(pairs);
        (SingleStart, SingleEntries) = Flatten(singles);
        TripleEntries = triples.Values.SelectMany(t => t).ToArray();
        int next = 0;
        foreach (var (key, list) in triples) tripleRange[key] = (next, next += list.Count);

        PairMask = new byte[s * s];
        SpeciesMask = new byte[s];
        for (int rel = 0; rel < 4; rel++)
            for (int a = 0; a < s; a++)
                for (int b = 0; b < s; b++)
                    if (pairs[(rel * s + a) * s + b] is not null) { PairMask[a * s + b] |= (byte)(1 << rel); SpeciesMask[a] |= (byte)(1 << rel); }
        for (int a = 0; a < s; a++) if (singles[a] is not null) SpeciesMask[a] |= SingleBit;
        if (HasTriples) TripleMask = new byte[s * s];
        foreach (var (middle, first, second, _) in Triples())
        {
            SpeciesMask[middle] |= MiddleBit;
            foreach (var (bonded, outer) in new[] { first, second })
            {
                SpeciesMask[outer] |= OuterBit;
                TripleMask[middle * s + outer] |= bonded ? BondedBit : ApartBit;
            }
        }
    }

    public string SpeciesName(int species) => Elements[species / StateCount] + species % StateCount;

    // ---------------------------------------------------------------- reading

    Rule ParseRule(string text)
    {
        double probability = 1;
        var at = text.Split('@');
        if (at.Length > 2) throw new RecipeException("more than one '@'");
        if (at.Length == 2 && (!double.TryParse(at[1], NumberStyles.Float, CultureInfo.InvariantCulture, out probability) || !(probability > 0 && probability <= 1)))
            throw new RecipeException("the probability after '@' must be above 0 and at most 1");
        var sides = at[0].Split("->");
        if (sides.Length != 2) throw new RecipeException("expected 'left -> right'");
        var (left, before) = ParseSide(sides[0].Trim(), "A0 + B0");
        var (right, after) = ParseSide(sides[1].Trim(), "A1-B1");
        int n = left.Length;
        if (right.Length != n) throw new RecipeException($"a rule for {Atoms(n)} on the left needs {Atoms(n)} on the right");
        if (after.Any(r => r is not (Relation.Apart or Relation.Bonded))) throw new RecipeException("the right side must use '+' (apart) or '-' (bonded)");
        if (n == 3 && before.Any(r => r is not (Relation.Apart or Relation.Bonded))) throw new RecipeException("a rule for three atoms can only use '+' and '-'");

        var place = Match(left, right); // position on the left of each atom on the right
        var atoms = new RuleAtom[n];
        for (int k = 0; k < n; k++) atoms[place[k]] = new RuleAtom(right[k].name, left[place[k]].state, right[k].state);
        int bonds = 0;
        for (int k = 0; k < after.Length; k++) if (after[k] == Relation.Bonded) bonds |= Pair(place[k], place[k + 1]);
        return new Rule(text, atoms, before, (byte)bonds, probability);

        static string Atoms(int count) => count switch { 1 => "one atom", 2 => "two atoms", _ => "three atoms" };
        static int Pair(int i, int j) => (i + j) switch { 1 => FirstPair, 3 => SecondPair, _ => OuterPair };
    }

    ((string label, string name, int state)[], Relation[]) ParseSide(string text, string example)
    {
        var parts = Operator.Split(text);
        if (parts.Length > 5) throw new RecipeException("a rule can have at most three atoms");
        var atoms = parts.Where((_, i) => i % 2 == 0).Select(p =>
        {
            var m = AtomText.Match(p);
            if (!m.Success) throw new RecipeException($"cannot read '{text}'; expected something like '{example}'");
            string name = m.Groups[2].Value;
            if (char.IsUpper(name[0]) && !Elements.Contains(name)) throw new RecipeException($"unknown element '{name}'");
            int state = int.Parse(m.Groups[3].Value);
            return (m.Groups[1].Value, name, state <= MaxState ? state : throw new RecipeException($"states go up to {MaxState}"));
        }).ToArray();
        return (atoms, parts.Where((_, i) => i % 2 == 1).Select(p => p switch { "+" => Relation.Apart, "-" => Relation.Bonded, "^" => Relation.SharedNeighbour, _ => Relation.Near }).ToArray());
    }

    /// <summary>Finds each atom of the right side on the left: by its name if it has one, otherwise by its position or, among three different elements, by its element.</summary>
    static int[] Match((string label, string name, int state)[] left, (string label, string name, int state)[] right)
    {
        int n = left.Length;
        static bool Same(IEnumerable<string> a, IEnumerable<string> b) => a.Order().SequenceEqual(b.Order());
        var (labels, names) = (left.Select(a => a.label).ToArray(), left.Select(a => a.name).ToArray());
        int[] place;
        if (left.Concat(right).Any(a => a.label != ""))
        {
            if (labels.Contains("") || labels.Distinct().Count() < n || !Same(labels, right.Select(a => a.label)))
                throw new RecipeException($"either no atom has a name, or each has its own, with the same names on both sides, {NameThem}");
            place = right.Select(r => Array.IndexOf(labels, r.label)).ToArray();
        }
        else if (n < 3 || names.SequenceEqual(right.Select(a => a.name))) place = [.. Enumerable.Range(0, n)];
        else if (names.Distinct().Count() == n && Same(names, right.Select(a => a.name))) place = right.Select(r => Array.IndexOf(names, r.name)).ToArray();
        else throw new RecipeException($"cannot tell which atom is which; atoms keep their element, and if their order changes, name them, {NameThem}");
        for (int k = 0; k < n; k++)
            if (names[place[k]] != right[k].name) throw new RecipeException($"'{names[place[k]]}' turns into '{right[k].name}'; atoms keep their element and their order");
        return place;
    }

    // ---------------------------------------------------------------- compiling

    void Expand(Rule rule, int source, List<RuleEntry>?[] pairs, List<RuleEntry>?[] singles, SortedDictionary<long, List<TripleEntry>> triples)
    {
        int s = SpeciesCount;
        ulong threshold = (ulong)Math.Round(rule.Probability * 4294967296.0);
        var entry = new RuleEntry { Threshold = threshold, Source = source, BondAfter = (rule.BondsAfter & FirstPair) != 0 };
        foreach (var elements in Choices(rule.Atoms))
        {
            var before = rule.Atoms.Select((a, i) => elements[i] * StateCount + a.Before).ToArray();
            var after = rule.Atoms.Select((a, i) => elements[i] * StateCount + a.After).ToArray();
            if (before.Length == 1) (singles[before[0]] ??= []).Add(entry with { NewA = after[0] });
            else if (before.Length == 2)
            {
                AddPair(before[0], before[1], after[0], after[1]);
                if (before[0] != before[1]) AddPair(before[1], before[0], after[1], after[0]);
            }
            else
            {
                var (first, second) = ((rule.Before[0] == Relation.Bonded, before[0]), (rule.Before[1] == Relation.Bonded, before[2]));
                int bonds = rule.BondsAfter, turned = bonds & OuterPair | (bonds & FirstPair) << 1 | (bonds & SecondPair) >> 1;
                AddTriple(before[1], first, second, new TripleEntry(threshold, source, after[0], after[1], after[2], (byte)bonds));
                if (first != second) AddTriple(before[1], second, first, new TripleEntry(threshold, source, after[2], after[1], after[0], (byte)turned));
            }
        }

        void AddPair(int a, int b, int na, int nb)
        {
            var list = pairs[((int)rule.Before[0] * s + a) * s + b] ??= [];
            if (list.Any(e => e.Source == source && e.NewA == na && e.NewB == nb)) return; // "x9-y9" meets A,B and B,A
            list.Add(entry with { NewA = na, NewB = nb });
        }
        void AddTriple(int middle, (bool bonded, int species) first, (bool bonded, int species) second, TripleEntry e)
        {
            bool Joined(byte pair) => (e.BondsAfter & pair) != 0;
            bool withFirst = first.species == middle && e.NewA == e.NewB && !second.bonded && Joined(SecondPair) == Joined(OuterPair);
            bool withSecond = second.species == middle && e.NewC == e.NewB && !first.bonded && Joined(FirstPair) == Joined(OuterPair);
            e = e with { Symmetric = (byte)((withFirst ? 1 : 0) | (withSecond ? 2 : 0)) };
            long key = TripleKey(middle, first, second);
            if (!triples.TryGetValue(key, out var list)) triples[key] = list = [];
            if (!list.Contains(e)) list.Add(e);
        }
    }

    /// <summary>All ways to replace the small letters by elements.</summary>
    IEnumerable<int[]> Choices(RuleAtom[] atoms)
    {
        var letters = atoms.Select(a => a.Name).Where(a => char.IsLower(a[0])).Distinct().ToList();
        var chosen = new int[letters.Count];
        while (true)
        {
            yield return atoms.Select(a => letters.IndexOf(a.Name) is var l and >= 0 ? chosen[l] : Array.IndexOf(Elements, a.Name)).ToArray();
            int i = letters.Count - 1;
            while (i >= 0 && ++chosen[i] == Elements.Length) chosen[i--] = 0;
            if (i < 0) yield break;
        }
    }

    long TripleKey(int middle, (bool bonded, int species) first, (bool bonded, int species) second)
    {
        long n = 2L * SpeciesCount;
        return (middle * n + 2L * first.species + (first.bonded ? 1 : 0)) * n + 2L * second.species + (second.bonded ? 1 : 0);
    }

    /// <summary>The three-atom reactions open to these species, as a range of <see cref="TripleEntries"/> written for this order of the outer atoms.</summary>
    internal (int start, int end) FindTriples(int middle, (bool bonded, int species) first, (bool bonded, int species) second) => tripleRange.GetValueOrDefault(TripleKey(middle, first, second));

    /// <summary>All three-atom reactions. Those with two different outer atoms appear in both orders.</summary>
    internal IEnumerable<(int middle, (bool bonded, int species) first, (bool bonded, int species) second, TripleEntry entry)> Triples()
    {
        long n = 2L * SpeciesCount;
        static (bool, int) Outer(long code) => (code % 2 == 1, (int)(code / 2));
        foreach (var (key, (start, end)) in tripleRange)
            for (int q = start; q < end; q++) yield return ((int)(key / n / n), Outer(key / n % n), Outer(key % n), TripleEntries[q]);
    }

    static (int[], RuleEntry[]) Flatten(List<RuleEntry>?[] lists)
    {
        var start = new int[lists.Length + 1];
        for (int i = 0; i < lists.Length; i++) start[i + 1] = start[i] + (lists[i]?.Count ?? 0);
        return (start, lists.Where(l => l is not null).SelectMany(l => l!).ToArray());
    }
}
