using System.Globalization;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>What a rule requires of its two atoms before it can fire.</summary>
public enum Relation
{
    /// <summary>'+' not bonded to each other.</summary>
    Apart,
    /// <summary>'-' bonded to each other.</summary>
    Bonded,
    /// <summary>'^' not bonded, but both bonded to the same atom.</summary>
    SharedNeighbour,
    /// <summary>'~' not bonded, but connected through at most three bonds.</summary>
    Near,
}

/// <summary>One line of the recipe's rule list.</summary>
public sealed record Rule(string Text, Relation Relation, string A, int StateA, string? B, int StateB, int NewA, int NewB, bool BondAfter, double Probability);

/// <summary>A rule with its type variables filled in, ready for table lookup.</summary>
public struct RuleEntry
{
    /// <summary>Fires when a random 32-bit number is below this.</summary>
    public ulong Threshold;
    public int NewA, NewB, Source;
    public bool BondAfter;
}

/// <summary>
/// The recipe's rules compiled into tables. A "species" is an element in a particular state: element * StateCount + state.
/// <code>
/// A0 + B0 -> A1-B1 @0.1     not bonded -> bonded, with a probability per reaction round
/// A1-B1   -> A0 + B0        bonded -> not bonded
/// A1 ^ A2 -> A2-A3          both bonded to the same atom
/// x3 ~ y6 -> x2-y3          connected through at most three bonds; x, y = any element (same letter = same element)
/// A5      -> A0 @0.01       one atom changes by itself
/// </code>
/// </summary>
public sealed class RuleSet
{
    public const int MaxState = 255;
    internal const byte ApartBit = 1, BondedBit = 2, SharedBit = 4, NearBit = 8, SingleBit = 16;

    public string[] Elements { get; }
    public int StateCount { get; }
    public int SpeciesCount { get; }
    public IReadOnlyList<Rule> Rules { get; }

    /// <summary>Entries for (relation, a, b) lie between PairStart[k] and PairStart[k + 1], k = (relation * S + a) * S + b.</summary>
    internal readonly int[] PairStart, SingleStart;
    internal readonly RuleEntry[] PairEntries, SingleEntries;
    /// <summary>Which relations have a rule for a species pair, and for a species with any partner.</summary>
    internal readonly byte[] PairMask, SpeciesMask;

    static readonly Regex PairSide = new(@"^([A-Z][a-z]*|[a-z])(\d{1,3})\s*([-+^~])\s*([A-Z][a-z]*|[a-z])(\d{1,3})$");
    static readonly Regex SingleSide = new(@"^([A-Z][a-z]*|[a-z])(\d{1,3})$");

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

        int top = recipe.Elements.Values.Select(e => e.State).DefaultIfEmpty(0).Max();
        foreach (var r in rules) top = Math.Max(top, Math.Max(Math.Max(r.StateA, r.StateB), Math.Max(r.NewA, r.NewB)));
        foreach (var part in recipe.Molecules.SelectMany(m => m.Atoms(recipe))) top = Math.Max(top, part.Max(a => a.state));
        StateCount = top + 1;
        int s = SpeciesCount = Elements.Length * StateCount;

        var pairs = new List<RuleEntry>?[4 * s * s];
        var singles = new List<RuleEntry>?[s];
        for (int i = 0; i < rules.Count; i++) Expand(rules[i], i, pairs, singles);
        (PairStart, PairEntries) = Flatten(pairs);
        (SingleStart, SingleEntries) = Flatten(singles);

        PairMask = new byte[s * s];
        SpeciesMask = new byte[s];
        for (int rel = 0; rel < 4; rel++)
            for (int a = 0; a < s; a++)
                for (int b = 0; b < s; b++)
                    if (pairs[(rel * s + a) * s + b] is not null) { PairMask[a * s + b] |= (byte)(1 << rel); SpeciesMask[a] |= (byte)(1 << rel); }
        for (int a = 0; a < s; a++) if (singles[a] is not null) SpeciesMask[a] |= SingleBit;
    }

    public string SpeciesName(int species) => Elements[species / StateCount] + species % StateCount;

    Rule ParseRule(string text)
    {
        double probability = 1;
        var at = text.Split('@');
        if (at.Length > 2) throw new RecipeException("more than one '@'");
        if (at.Length == 2 && (!double.TryParse(at[1], NumberStyles.Float, CultureInfo.InvariantCulture, out probability) || !(probability > 0 && probability <= 1)))
            throw new RecipeException("the probability after '@' must be above 0 and at most 1");
        var sides = at[0].Split("->");
        if (sides.Length != 2) throw new RecipeException("expected 'left -> right'");
        string left = sides[0].Trim(), right = sides[1].Trim();

        if (SingleSide.Match(left) is { Success: true } one)
        {
            var after = SingleSide.Match(right);
            if (!after.Success) throw new RecipeException("a rule for one atom needs one atom on the right");
            Same(one, after, 1, 1);
            return new Rule(text, Relation.Apart, one.Groups[1].Value, State(one, 2), null, 0, State(after, 2), 0, false, probability);
        }
        var l = PairSide.Match(left);
        var r = PairSide.Match(right);
        if (!l.Success) throw new RecipeException($"cannot read '{left}'; expected something like 'A0 + B0'");
        if (!r.Success) throw new RecipeException($"cannot read '{right}'; expected something like 'A1-B1'");
        if (r.Groups[3].Value is not ("+" or "-")) throw new RecipeException("the right side must use '+' (apart) or '-' (bonded)");
        Same(l, r, 1, 1);
        Same(l, r, 4, 4);
        var relation = l.Groups[3].Value switch { "+" => Relation.Apart, "-" => Relation.Bonded, "^" => Relation.SharedNeighbour, _ => Relation.Near };
        return new Rule(text, relation, l.Groups[1].Value, State(l, 2), l.Groups[4].Value, State(l, 5), State(r, 2), State(r, 5), r.Groups[3].Value == "-", probability);

        void Same(Match before, Match after, int g, int h)
        {
            string e = before.Groups[g].Value, f = after.Groups[h].Value;
            if (e != f) throw new RecipeException($"'{e}' turns into '{f}'; atoms keep their element and their order");
            if (char.IsUpper(e[0]) && !Elements.Contains(e)) throw new RecipeException($"unknown element '{e}'");
        }
        static int State(Match m, int g) => int.Parse(m.Groups[g].Value) is var v && v <= MaxState ? v : throw new RecipeException($"states go up to {MaxState}");
    }

    void Expand(Rule rule, int source, List<RuleEntry>?[] pairs, List<RuleEntry>?[] singles)
    {
        int s = SpeciesCount;
        var entry = new RuleEntry { Threshold = (ulong)Math.Round(rule.Probability * 4294967296.0), Source = source, BondAfter = rule.BondAfter };
        foreach (int ea in Choices(rule.A))
        {
            if (rule.B is null)
            {
                entry.NewA = ea * StateCount + rule.NewA;
                (singles[ea * StateCount + rule.StateA] ??= []).Add(entry);
                continue;
            }
            foreach (int eb in rule.B == rule.A ? [ea] : Choices(rule.B))
            {
                int a = ea * StateCount + rule.StateA, b = eb * StateCount + rule.StateB, na = ea * StateCount + rule.NewA, nb = eb * StateCount + rule.NewB;
                Add(a, b, na, nb);
                if (a != b) Add(b, a, nb, na);
            }
        }

        IEnumerable<int> Choices(string name) => char.IsUpper(name[0]) ? [Array.IndexOf(Elements, name)] : Enumerable.Range(0, Elements.Length);
        void Add(int a, int b, int na, int nb)
        {
            var list = pairs[((int)rule.Relation * s + a) * s + b] ??= [];
            if (list.Any(e => e.Source == source && e.NewA == na && e.NewB == nb)) return; // "x9-y9" meets A,B and B,A
            list.Add(entry with { NewA = na, NewB = nb });
        }
    }

    static (int[], RuleEntry[]) Flatten(List<RuleEntry>?[] lists)
    {
        var start = new int[lists.Length + 1];
        for (int i = 0; i < lists.Length; i++) start[i + 1] = start[i] + (lists[i]?.Count ?? 0);
        return (start, lists.Where(l => l is not null).SelectMany(l => l!).ToArray());
    }
}
