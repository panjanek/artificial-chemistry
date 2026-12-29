using System.Globalization;

namespace ChemLab;

/// <summary>What random rules are made of.</summary>
/// <param name="Elements">Names of the elements that rules can name.</param>
/// <param name="States">Atoms have states below this number.</param>
/// <param name="Rules">Number of rules in a new rule set.</param>
/// <param name="MostRules">Changes never make a rule set longer than this.</param>
public sealed record RuleSpace(IReadOnlyList<string> Elements, int States, int Rules, int MostRules)
{
    static readonly double[] Probabilities = [1, 0.1, 0.01, 0.001];

    /// <summary>A rule for one atom (no relation) or two, in a form that is easy to change.</summary>
    internal sealed record Gene(Relation? Relation, string A, int FromA, int ToA, string B, int FromB, int ToB, bool Bond, double Probability)
    {
        public bool DoesSomething => FromA != ToA || (Relation is { } r && (FromB != ToB || Bond != (r == ChemLab.Relation.Bonded)));

        public override string ToString()
        {
            string p = Probability == 1 ? "" : " @" + Probability.ToString(CultureInfo.InvariantCulture);
            if (Relation is not { } r) return $"{A}{FromA} -> {A}{ToA}{p}";
            string op = r switch { ChemLab.Relation.Apart => " + ", ChemLab.Relation.Bonded => "-", ChemLab.Relation.SharedNeighbour => " ^ ", _ => " ~ " };
            return $"{A}{FromA}{op}{B}{FromB} -> {A}{ToA}{(Bond ? "-" : " + ")}{B}{ToB}{p}";
        }
    }

    /// <summary>Null if the rule has more to it than a <see cref="Gene"/> can hold.</summary>
    internal static Gene? Read(Rule rule)
    {
        if (rule.Atoms.Length > 2 || rule.Conditions.Count > 0 || rule.Far != 0 || rule.Atoms.Any(a => a.Before is not { Length: 1 })) return null;
        var (a, b) = (rule.Atoms[0], rule.Atoms[^1]);
        return rule.Atoms.Length == 1 ? new Gene(null, a.Name, a.Before![0], a.After ?? a.Before[0], "", 0, 0, false, rule.Probability)
            : new Gene(rule.Before[0], a.Name, a.Before![0], a.After ?? a.Before[0], b.Name, b.Before![0], b.After ?? b.Before[0], rule.BondsAfter != 0, rule.Probability);
    }

    int State(ref Sequence random) => (int)(random.Next() * States);
    static Relation SomeRelation(ref Sequence random) => random.Next() switch { < 0.45f => Relation.Apart, < 0.8f => Relation.Bonded, < 0.9f => Relation.SharedNeighbour, _ => Relation.Near };
    static double SomeProbability(ref Sequence random) => random.Next() < 0.7f ? 1 : Probabilities[1 + (int)(random.Next() * 3)];

    /// <summary>Makes each atom either a certain element or a small letter that stands for any.</summary>
    Gene Rename(Gene gene, ref Sequence random)
    {
        string a = random.Next() < 0.5f ? "x" : Elements[(int)(random.Next() * Elements.Count)];
        string b = random.Next() < 0.5f ? (a == "x" && random.Next() < 0.5f ? "y" : "x") : Elements[(int)(random.Next() * Elements.Count)];
        return gene with { A = a, B = gene.Relation is null ? "" : b };
    }

    Gene SomeGene(ref Sequence random)
    {
        while (true)
        {
            var gene = random.Next() < 0.1f
                ? new Gene(null, "", State(ref random), State(ref random), "", 0, 0, false, SomeProbability(ref random))
                : new Gene(SomeRelation(ref random), "", State(ref random), State(ref random), "", State(ref random), State(ref random), random.Next() < 0.6f, SomeProbability(ref random));
            if (gene.DoesSomething) return Rename(gene, ref random);
        }
    }

    /// <summary>A rule set made at random.</summary>
    internal List<string> New(ref Sequence random)
    {
        var rules = new List<string>();
        while (rules.Count < Rules)
            if (SomeGene(ref random).ToString() is var rule && !rules.Contains(rule)) rules.Add(rule);
        return rules;
    }

    /// <summary>The rules with one to three random changes. Rules that are more than a <see cref="Gene"/> can only be removed or copied.</summary>
    /// <param name="other">Another rule set, from which a rule can be taken over.</param>
    internal List<string> Change(IReadOnlyList<string> rules, IReadOnlyList<string> other, ref Sequence random)
    {
        var result = rules.ToList();
        for (int changes = 1 + (int)(random.Next() * 3); changes > 0; changes--)
        {
            float what = random.Next();
            int at = (int)(random.Next() * result.Count);
            bool room = result.Count < MostRules;
            if (result.Count == 0 || (what < 0.12f && room)) result.Add(SomeGene(ref random).ToString());
            else if (what < 0.2f && room && other.Count > 0) result.Add(other[(int)(random.Next() * other.Count)]);
            else if (what < 0.32f && result.Count > 1) result.RemoveAt(at);
            else if (Parse(result[at]) is { } gene)
            {
                Gene changed;
                do changed = Alter(gene, ref random); while (!changed.DoesSomething || changed == gene);
                // Sometimes the old rule stays as well, so that the new one adds something instead of replacing it.
                if (what > 0.9f && room) result.Add(changed.ToString()); else result[at] = changed.ToString();
            }
        }
        return [.. result.Distinct()];
    }

    Gene? Parse(string rule) => RuleSet.IsOff(rule) ? null
        : Read(new RuleSet(new Recipe { Elements = Elements.ToDictionary(e => e, _ => new ElementSettings()), Rules = [rule] }).Rules[0]);

    Gene Alter(Gene g, ref Sequence random)
    {
        float what = random.Next();
        bool second = g.Relation is not null && random.Next() < 0.5f;
        if (what < 0.25f) return second ? g with { FromB = State(ref random) } : g with { FromA = State(ref random) };
        if (what < 0.5f) return second ? g with { ToB = State(ref random) } : g with { ToA = State(ref random) };
        if (what < 0.65f) return Rename(g, ref random);
        if (what < 0.8f || g.Relation is null) return g with { Probability = SomeProbability(ref random) };
        return what < 0.9f ? g with { Relation = SomeRelation(ref random) } : g with { Bond = !g.Bond };
    }
}
