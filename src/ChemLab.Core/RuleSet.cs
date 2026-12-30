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
/// <param name="Before">The states it may have; null for any.</param>
/// <param name="After">Null if it keeps its state.</param>
public readonly record struct RuleAtom(string Name, int[]? Before, int? After);

/// <summary>A condition after 'where': the element that a small letter stands for must be, or must not be, one of these. They may include other letters.</summary>
public sealed record Condition(string Letter, bool Is, string[] OneOf);

/// <summary>One line of the recipe's rule list, with one, two or three atoms in the order of its left side.</summary>
/// <param name="Number">Its place in the recipe's list, starting with 1.</param>
/// <param name="Before">Relations between the first and second and between the second and third atom.</param>
/// <param name="BondsAfter">Which pairs are bonded afterwards: <see cref="RuleSet.FirstPair"/> and so on.</param>
/// <param name="Far">Which pairs must not be connected through three bonds or fewer.</param>
/// <param name="AllTouch">Whether the first and the third atom must touch, too.</param>
public sealed record Rule(int Number, string Text, RuleAtom[] Atoms, Relation[] Before, byte BondsAfter, double Probability, List<Condition> Conditions, byte Far, bool AllTouch)
{
    /// <summary>What stands after "//": a remark for people, also shown in videos.</summary>
    public string Note { get; init; } = "";
    /// <summary>How near the first and the third atom must be to "touch"; 0 for the usual distance.</summary>
    public float Reach { get; init; }
    /// <summary>How far apart the first and the third atom must be at least.</summary>
    public float Gap { get; init; }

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
    public bool BondAfter, Far;
}

/// <summary>The same for three atoms; B is the one in the middle of the rule's left side.</summary>
public record struct TripleEntry(ulong Threshold, int Source, int NewA, int NewB, int NewC, byte BondsAfter)
{
    /// <summary>The reaction stays the same if the middle atom swaps roles with the first (1) or the third (2).</summary>
    public byte Symmetric { get; init; }
    /// <summary>Pairs that must not be connected through three bonds or fewer.</summary>
    public byte Far { get; init; }
    /// <summary>The first and the third atom must touch: for a new bond between them, or because the rule says so.</summary>
    public bool AllTouch { get; init; }
    /// <summary>The square of the distance that counts as touching for them; 0 for the usual one.</summary>
    public float ReachSquared { get; init; }
    /// <summary>The square of the distance that they must have at least.</summary>
    public float GapSquared { get; init; }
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
/// x9-y* -> x9+y9            '*' = any state; on the right: the state stays as it is
/// x9-y{1-5,7} -> x9+y9      any of these states
/// x5+y0 -> x7-y6 @0.001 where x y in A B C and x != y   conditions on the elements behind the small letters
/// a:M1 + b:S1 + c:M1 -> a:M2-c:M2 + b:S1 where a !~ c   the opposite of '~': a and c are not connected through three bonds or fewer
/// a:M2-b:M2 + c:S1 -> a:M3-b:M3 + c:S1 where a + c       a and c touch, too; otherwise only the middle atom has to touch both others
/// a:Z1-b:Z1-c:Z1 -> a:Z1-c:Z1 + b:Z0 where a + c &lt; 1.9   a and c may be further apart than usual, so the new bond pulls them together
/// a:Z2-b:Z3 + c:Z0 -> a:Z2-b:Z2-c:Z3 where a + c &gt; 2    a and c are at least this far apart: a chain that grows straight on
/// A1-B1   -> A0 + B0 // falls apart     a remark after two slashes
/// off                       no rule; keeps its place in the list, so that others keep their numbers
/// </code>
/// All rules that fit the same atoms compete. Of three atoms, exactly those pairs are bonded that are joined by '-': on the left as a condition, on the right as the result.
/// </summary>
public sealed class RuleSet
{
    public const int MaxState = 255;
    /// <summary>Instead of a rule: none.</summary>
    public const string Off = "off";
    const int MostReactions = 3_000_000;
    public const byte FirstPair = 1, SecondPair = 2, OuterPair = 4;
    internal const byte ApartBit = 1, BondedBit = 2, SharedBit = 4, NearBit = 8, SingleBit = 16, MiddleBit = 32, OuterBit = 64;

    public string[] Elements { get; }
    public int StateCount { get; }
    public int SpeciesCount { get; }
    /// <summary>All rules that are not switched off.</summary>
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

    static readonly Regex AtomText = new(@"^(?:([a-z]):)?([A-Z][a-z]*|[a-z])(\d{1,3}|\*|\{[^{}]*\})$");
    static readonly Regex Operator = new(@"\s*([-+^~])\s*(?![^{}]*\})"); // not inside {1-5}
    static readonly Regex OneOf = new(@"^([a-z](?:[\s,]+[a-z])*)\s+in\s+([A-Z][a-z]*(?:[\s,]+[A-Z][a-z]*)*)$");
    static readonly Regex Unequal = new(@"^([a-z])\s*!=\s*([a-z]|[A-Z][a-z]*)$");
    static readonly Regex Distance = new(@"^([a-z])\s*(!~|\+)\s*([a-z])(?:\s*([<>])\s*(\d+(?:\.\d+)?))?$");
    const string NameThem = "as in 'a:M1-b:M1 + c:M0 -> a:M1-c:M1-b:M1'";

    public RuleSet(Recipe recipe)
    {
        Elements = [.. recipe.Elements.Keys];
        var errors = new List<string>();
        var rules = new List<Rule>();
        void Attempt(int number, Action action)
        {
            try { action(); }
            catch (RecipeException e) { errors.Add($"rule {number} '{recipe.Rules[number - 1]}': {e.Message}"); }
        }
        void ThrowIfWrong() { if (errors.Count > 0) throw new RecipeException(string.Join("\n", errors)); }
        for (int i = 1; i <= recipe.Rules.Count; i++)
            if (!IsOff(recipe.Rules[i - 1])) Attempt(i, () => rules.Add(ParseRule(i, recipe.Rules[i - 1].Split("//")[0].TrimEnd()) with { Note = string.Concat(recipe.Rules[i - 1].Split("//").Skip(1)).Trim() }));
        ThrowIfWrong();
        Rules = rules;
        HasTriples = rules.Any(r => r.Atoms.Length == 3);

        int top = recipe.Elements.Values.Select(e => e.State).DefaultIfEmpty(0).Max();
        foreach (var a in rules.SelectMany(r => r.Atoms)) top = Math.Max(top, Math.Max(a.Before?.Max() ?? 0, a.After ?? 0));
        foreach (var part in recipe.Molecules.SelectMany(m => m.Atoms(recipe))) top = Math.Max(top, part.Max(a => a.state));
        StateCount = top + 1;
        int s = SpeciesCount = Elements.Length * StateCount;

        var pairs = new List<RuleEntry>?[4 * s * s];
        var singles = new List<RuleEntry>?[s];
        var triples = new SortedDictionary<long, List<TripleEntry>>();
        for (int i = 0; i < rules.Count; i++) Attempt(rules[i].Number, () => Expand(rules[i], i, pairs, singles, triples));
        ThrowIfWrong();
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

    public static bool IsOff(string rule) => rule.Trim() == Off;

    Rule ParseRule(int number, string text)
    {
        double probability = 1;
        var where = Regex.Split(text, @"\bwhere\b");
        if (where.Length > 2) throw new RecipeException("more than one 'where'");
        var at = where[0].Split('@');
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
        for (int k = 0; k < n; k++)
        {
            if (right[k].states is { Length: > 1 }) throw new RecipeException("an atom on the right needs a single state, or '*' to keep the one it has");
            atoms[place[k]] = new RuleAtom(right[k].name, left[place[k]].states, right[k].states?[0]);
        }
        int bonds = 0;
        for (int k = 0; k < after.Length; k++) if (after[k] == Relation.Bonded) bonds |= Pair(place[k], place[k + 1]);
        int far = 0;
        bool touch = (bonds & OuterPair) != 0;
        float reach = 0, gap = 0;
        var conditions = new List<Condition>();
        foreach (string condition in where.Length == 1 ? [] : Regex.Split(where[1], @"\band\b").Select(c => c.Trim()))
        {
            if (Distance.Match(condition) is not { Success: true } m) { conditions.AddRange(ParseCondition(condition, atoms)); continue; }
            var (i, j) = (Array.FindIndex(left, a => a.label == m.Groups[1].Value), Array.FindIndex(left, a => a.label == m.Groups[3].Value));
            if (i < 0 || j < 0 || i == j) throw new RecipeException($"'{condition}' needs the names of two atoms, as in 'a:M1 + b:M1 -> a:M1-b:M1 where a !~ b'");
            if (m.Groups[2].Value == "+")
            {
                if (Math.Abs(i - j) != 2) throw new RecipeException($"'{condition}' is for the first and the third atom of a rule; the left side says it for the others");
                float distance = m.Groups[5].Success ? float.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
                if (m.Groups[5].Success && distance is not (> 0 and <= 5)) throw new RecipeException($"the distance in '{condition}' must be above 0 and at most 5");
                if (m.Groups[4].Value == ">")
                {
                    if ((bonds & OuterPair) != 0) throw new RecipeException($"'{condition}' is not possible for two atoms that get a bond");
                    gap = distance;
                    continue;
                }
                touch = true;
                if (distance > 0 && before.Contains(Relation.Apart)) throw new RecipeException($"'{condition}' needs a middle atom that is bonded to both others and holds them near each other");
                reach = distance;
                continue;
            }
            if (m.Groups[4].Success) throw new RecipeException($"'{condition}': only '+' can have a distance, as in 'a + c < 1.9'");
            if (Math.Abs(i - j) == 1 && before[Math.Min(i, j)] != Relation.Apart) throw new RecipeException($"'{condition}' can never be true, because the left side connects them");
            far |= Pair(i, j);
        }
        return new Rule(number, text, atoms, before, (byte)bonds, probability, conditions, (byte)far, touch) { Reach = reach, Gap = gap };

        static string Atoms(int count) => count switch { 1 => "one atom", 2 => "two atoms", _ => "three atoms" };
        static int Pair(int i, int j) => (i + j) switch { 1 => FirstPair, 3 => SecondPair, _ => OuterPair };
    }

    IEnumerable<Condition> ParseCondition(string text, RuleAtom[] atoms)
    {
        static string[] Words(string list) => list.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var condition = OneOf.Match(text) is { Success: true } m ? Words(m.Groups[1].Value).Select(letter => new Condition(letter, true, Words(m.Groups[2].Value))).ToList()
            : Unequal.Match(text) is { Success: true } u ? [new Condition(u.Groups[1].Value, false, [u.Groups[2].Value])]
            : throw new RecipeException($"cannot read the condition '{text}'; expected 'x in A B', 'x != y', 'a !~ b', 'a + c' or 'a + c < 1.9', joined by 'and'");
        foreach (string name in condition.SelectMany(c => c.OneOf.Append(c.Letter)))
            if (char.IsUpper(name[0]) ? !Elements.Contains(name) : atoms.All(a => a.Name != name))
                throw new RecipeException(char.IsUpper(name[0]) ? $"unknown element '{name}'" : $"'{name}' has a condition but does not stand for an element in this rule");
        return condition;
    }

    /// <summary>"3" is one state, "{1-5,7}" several. Null stands for "*", any state.</summary>
    static int[]? ParseStates(string text)
    {
        if (text == "*") return null;
        var states = new SortedSet<int>();
        foreach (string part in text.Trim('{', '}').Split(','))
        {
            var ends = part.Split('-');
            var numbers = ends.Select(e => int.TryParse(e, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int n) ? n : -1).ToArray();
            if (ends.Length > 2 || numbers.Contains(-1) || numbers[0] > numbers[^1]) throw new RecipeException($"cannot read the states '{text}'; expected something like '{{1-5,7}}'");
            if (numbers[^1] > MaxState) throw new RecipeException($"states go up to {MaxState}");
            for (int n = numbers[0]; n <= numbers[^1]; n++) states.Add(n);
        }
        return [.. states];
    }

    ((string label, string name, int[]? states)[], Relation[]) ParseSide(string text, string example)
    {
        var parts = Operator.Split(text);
        if (parts.Length > 5) throw new RecipeException("a rule can have at most three atoms");
        var atoms = parts.Where((_, i) => i % 2 == 0).Select(p =>
        {
            var m = AtomText.Match(p);
            if (!m.Success) throw new RecipeException($"cannot read '{text}'; expected something like '{example}'");
            string name = m.Groups[2].Value;
            if (char.IsUpper(name[0]) && !Elements.Contains(name)) throw new RecipeException($"unknown element '{name}'");
            return (m.Groups[1].Value, name, ParseStates(m.Groups[3].Value));
        }).ToArray();
        return (atoms, parts.Where((_, i) => i % 2 == 1).Select(p => p switch { "+" => Relation.Apart, "-" => Relation.Bonded, "^" => Relation.SharedNeighbour, _ => Relation.Near }).ToArray());
    }

    /// <summary>Finds each atom of the right side on the left: by its name if it has one, otherwise by its position or, among three different elements, by its element.</summary>
    static int[] Match((string label, string name, int[]? states)[] left, (string label, string name, int[]? states)[] right)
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
        var entry = new RuleEntry { Threshold = threshold, Source = source, BondAfter = (rule.BondsAfter & FirstPair) != 0, Far = (rule.Far & FirstPair) != 0 };
        bool sets = rule.Atoms.Any(a => a.Before is not { Length: 1 }), fits = false, changes = false;
        int bondsBefore = rule.Before.Select((r, i) => r == Relation.Bonded ? 1 << i : 0).Sum();
        double combinations = rule.Atoms.Aggregate(1.0, (n, a) => n * (a.Before?.Length ?? StateCount) * (char.IsLower(a.Name[0]) ? Elements.Length : 1));
        if (combinations > MostReactions) throw new RecipeException($"stands for {combinations:0} reactions, more than the {MostReactions} allowed; use fewer letters or states");
        foreach (var (before, after) in Choices(rule))
        {
            fits = true;
            // "A* -> A0" says nothing about atoms that are in state 0 already.
            if (sets && bondsBefore == rule.BondsAfter && before.SequenceEqual(after)) continue;
            changes = true;
            if (before.Length == 1) (singles[before[0]] ??= []).Add(entry with { NewA = after[0] });
            else if (before.Length == 2)
            {
                AddPair(before[0], before[1], after[0], after[1]);
                if (before[0] != before[1]) AddPair(before[1], before[0], after[1], after[0]);
            }
            else
            {
                var (first, second) = ((rule.Before[0] == Relation.Bonded, before[0]), (rule.Before[1] == Relation.Bonded, before[2]));
                static byte Turned(int pairs) => (byte)(pairs & OuterPair | (pairs & FirstPair) << 1 | (pairs & SecondPair) >> 1);
                AddTriple(before[1], first, second, new TripleEntry(threshold, source, after[0], after[1], after[2], rule.BondsAfter) { Far = rule.Far, AllTouch = rule.AllTouch, ReachSquared = rule.Reach * rule.Reach, GapSquared = rule.Gap * rule.Gap });
                if (first != second) AddTriple(before[1], second, first, new TripleEntry(threshold, source, after[2], after[1], after[0], Turned(rule.BondsAfter)) { Far = Turned(rule.Far), AllTouch = rule.AllTouch, ReachSquared = rule.Reach * rule.Reach, GapSquared = rule.Gap * rule.Gap });
            }
        }

        if (!fits) throw new RecipeException("no element meets the conditions");
        if (!changes) throw new RecipeException("the rule changes nothing");

        void AddPair(int a, int b, int na, int nb)
        {
            var list = pairs[((int)rule.Before[0] * s + a) * s + b] ??= [];
            if (list.Any(e => e.Source == source && e.NewA == na && e.NewB == nb)) return; // "x9-y9" meets A,B and B,A
            list.Add(entry with { NewA = na, NewB = nb });
        }
        void AddTriple(int middle, (bool bonded, int species) first, (bool bonded, int species) second, TripleEntry e)
        {
            bool Joined(byte pair) => (e.BondsAfter & pair) != 0;
            bool IsFar(byte pair) => (e.Far & pair) != 0;
            bool withFirst = first.species == middle && e.NewA == e.NewB && !second.bonded && Joined(SecondPair) == Joined(OuterPair) && IsFar(SecondPair) == IsFar(OuterPair);
            bool withSecond = second.species == middle && e.NewC == e.NewB && !first.bonded && Joined(FirstPair) == Joined(OuterPair) && IsFar(FirstPair) == IsFar(OuterPair);
            e = e with { Symmetric = e.GapSquared > 0 ? (byte)0 : (byte)((withFirst ? 1 : 0) | (withSecond ? 2 : 0)) };
            long key = TripleKey(middle, first, second);
            if (!triples.TryGetValue(key, out var list)) triples[key] = list = [];
            if (!list.Contains(e)) list.Add(e);
        }
    }

    /// <summary>All ways to replace the small letters by elements and the state sets by states, as species before and after.</summary>
    IEnumerable<(int[] before, int[] after)> Choices(Rule rule)
    {
        var atoms = rule.Atoms;
        var letters = atoms.Select(a => a.Name).Where(a => char.IsLower(a[0])).Distinct().ToList();
        var states = atoms.Select(a => a.Before ?? [.. Enumerable.Range(0, StateCount)]).ToArray();
        foreach (var chosen in Combinations([.. letters.Select(_ => Elements.Length)]))
        {
            int Element(string name) => letters.IndexOf(name) is var l and >= 0 ? chosen[l] : Array.IndexOf(Elements, name);
            if (!rule.Conditions.All(c => c.OneOf.Select(Element).Contains(Element(c.Letter)) == c.Is)) continue;
            foreach (var picked in Combinations([.. states.Select(s => s.Length)]))
            {
                var before = atoms.Select((a, i) => Element(a.Name) * StateCount + states[i][picked[i]]).ToArray();
                yield return (before, atoms.Select((a, i) => a.After is { } state ? Element(a.Name) * StateCount + state : before[i]).ToArray());
            }
        }
    }

    /// <summary>Counts through all positions, the last one fastest. The array is reused.</summary>
    static IEnumerable<int[]> Combinations(int[] sizes)
    {
        var position = new int[sizes.Length];
        while (true)
        {
            yield return position;
            int i = sizes.Length - 1;
            while (i >= 0 && ++position[i] == sizes[i]) position[i--] = 0;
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
