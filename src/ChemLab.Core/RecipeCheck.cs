namespace ChemLab;

/// <summary>Explains a recipe without running it, and points out what is probably a mistake.</summary>
public sealed class RecipeCheck
{
    public List<string> Facts { get; } = [];
    public List<string> Warnings { get; } = [];

    public RecipeCheck(Recipe recipe)
    {
        var rules = new RuleSet(recipe);
        int free = recipe.Elements.Values.Sum(e => e.Count);
        int inMolecules = recipe.Molecules.Sum(m => m.Count * m.Atoms(recipe).Sum(p => p.Length));
        int atoms = free + inMolecules;
        double volume = recipe.Space.Size.Aggregate(1.0, (v, s) => v * s);
        double filled = atoms * (recipe.Space.Dim == 3 ? Math.PI / 6 : Math.PI / 4) / volume;
        Facts.Add($"{recipe.Space.Dim}D box of {string.Join(" x ", recipe.Space.Size)}, {atoms} atoms ({free} free, {inMolecules} in starting molecules), {filled:P0} of the space filled");
        Facts.Add($"{rules.Elements.Length} elements x {rules.StateCount} states; {rules.Rules.Count} rules expand to {Distinct(rules)} concrete reactions");
        Facts.Add($"{recipe.Steps} steps = {recipe.Steps * (double)recipe.Physics.Dt:0} time units, a reaction round every {recipe.Reactions.Every} steps");
        // free atoms that hardly push each other away do not get in each other's way either
        double crowded = atoms == 0 ? 0 : filled * (inMolecules + free * Math.Min(1.0, recipe.Physics.FreeRepulsion)) / atoms;
        if (crowded > (recipe.Space.Dim == 3 ? 0.55 : 0.8)) Warnings.Add("the box is so full that atoms move much more slowly");
        if (atoms == 0) Warnings.Add("the recipe has no atoms");
        CheckReachable(recipe, rules);
        foreach (var (name, e) in recipe.Elements)
            if (rules.Rules.Any(r => r.AddsBondTo(name)) && e.MaxBonds == 0)
                Warnings.Add($"{name} has maxBonds 0 but some rules bond it");
    }

    static int Distinct(RuleSet rules)
    {
        int s = rules.SpeciesCount, count = rules.SingleEntries.Length;
        for (int rel = 0; rel < 4; rel++)
            for (int a = 0; a < s; a++)
                for (int b = a; b < s; b++) { int k = (rel * s + a) * s + b; count += rules.PairStart[k + 1] - rules.PairStart[k]; }
        // Three-atom reactions with different outer atoms are listed in both orders.
        return count + rules.Triples().Count(t => (t.first.bonded, t.first.species).CompareTo((t.second.bonded, t.second.species)) <= 0);
    }

    /// <summary>Follows the rules from the starting atoms. Ignores bonds and distances, so it may call too much reachable, never too little.</summary>
    void CheckReachable(Recipe recipe, RuleSet rules)
    {
        int s = rules.SpeciesCount;
        var present = new bool[s];
        int element = 0;
        foreach (var e in recipe.Elements.Values) present[element++ * rules.StateCount + e.State] = e.Count > 0 || recipe.Environment.Flood is not null;
        foreach (var a in recipe.Molecules.Where(m => m.Count > 0).SelectMany(m => m.Atoms(recipe)).SelectMany(p => p)) present[a.element * rules.StateCount + a.state] = true;
        if (recipe.Molecules.Any(m => m.Random is not null && m.Count > 0))
            for (int a = 0; a < s; a++) present[a] |= recipe.Elements.Values.ElementAt(a / rules.StateCount).Count > 0;
        if (recipe.Environment.Mutation > 0)
            for (int a = 0; a < s; a++) present[a] |= Enumerable.Range(a / rules.StateCount * rules.StateCount, rules.StateCount).Any(b => present[b]);

        var possible = new bool[rules.Rules.Count];
        for (bool changed = true; changed;)
        {
            changed = false;
            void Reach(int species) { if (!present[species]) { present[species] = true; changed = true; } }
            foreach (var (middle, first, second, entry) in rules.Triples())
            {
                if (!present[middle] || !present[first.species] || !present[second.species]) continue;
                possible[entry.Source] = true;
                Reach(entry.NewA);
                Reach(entry.NewB);
                Reach(entry.NewC);
            }
            for (int a = 0; a < s; a++)
            {
                if (!present[a]) continue;
                for (int q = rules.SingleStart[a]; q < rules.SingleStart[a + 1]; q++) { possible[rules.SingleEntries[q].Source] = true; Reach(rules.SingleEntries[q].NewA); }
                for (int rel = 0; rel < 4; rel++)
                    for (int b = 0; b < s; b++)
                    {
                        if (!present[b]) continue;
                        int k = (rel * s + a) * s + b;
                        for (int q = rules.PairStart[k]; q < rules.PairStart[k + 1]; q++)
                        {
                            var entry = rules.PairEntries[q];
                            possible[entry.Source] = true;
                            Reach(entry.NewA);
                            Reach(entry.NewB);
                        }
                    }
            }
        }
        for (int i = 0; i < possible.Length; i++)
            if (!possible[i]) Warnings.Add($"rule {rules.Rules[i].Number} '{rules.Rules[i].Text}' can never fire: its left side never occurs");
        var final = Enumerable.Range(0, s).Where(a => present[a] && rules.SpeciesMask[a] == 0).Select(rules.SpeciesName).ToList();
        if (final.Count > 0 && rules.Rules.Count > 0) Facts.Add("end states without any rule: " + string.Join(", ", final));
    }
}
