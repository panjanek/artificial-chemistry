using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>Heredity, random rules and the search for chemistries.</summary>
[Parallelizable(ParallelScope.All)]
public class SearchTests
{
    // ---------------------------------------------------------------- heredity

    /// <summary>Founders 1, 2, ... of the given kinds, each with children of the kinds that follow its colon.</summary>
    static List<FamilyEvent> Births(params (string parent, string[] children)[] families)
    {
        var events = new List<FamilyEvent>();
        int id = 0;
        foreach (var (parent, _) in families) events.Add(new(0, "start", ++id, 0, 0, parent));
        for (int f = 0; f < families.Length; f++)
        {
            int mother = f + 1, generation = 0;
            foreach (string child in families[f].children)
            {
                bool copy = child == families[f].parent;
                events.Add(new(10, copy ? "copy" : "variant", ++id, mother, copy ? ++generation : 0, child));
                if (copy) mother = id;
            }
        }
        return events;
    }

    static string[] Many(int count, params string[] kinds) => [.. Enumerable.Range(0, count).Select(i => kinds[i % kinds.Length])];

    [Test]
    public void OneFaithfulKindHasNoHeredity()
    {
        var h = Heredity.Of(Births(("EABF", Many(40, "EABF"))));
        Assert.That((h.Births, h.Copies, h.Fidelity, h.Bits), Is.EqualTo((40, 40, 1.0, 0.0)));
        Assert.That((h.Best, h.BestAtoms, h.BestCopies, h.BestFidelity, h.Generations, h.Kinds), Is.EqualTo(("EABF", 4, 40, 1.0, 40, 1)));
    }

    [Test]
    public void KindsThatBreedTrueHaveOneBitPerDoubling([Values(2, 4, 8)] int kinds)
    {
        var h = Heredity.Of(Births([.. Enumerable.Range(0, kinds).Select(k => ("E" + (char)('A' + k), Many(100, "E" + (char)('A' + k))))]));
        Assert.That(h.Bits, Is.EqualTo(Math.Log2(kinds)).Within(0.05));
        Assert.That(h.Kinds, Is.EqualTo(kinds));
    }

    [Test]
    public void ChildrenThatDoNotResembleTheirParentsShowNone()
    {
        var h = Heredity.Of(Births(("AA", Many(100, "AA", "AAA", "AAAA")), ("AAA", Many(100, "AAA", "AAAA", "AA")), ("AAAA", Many(100, "AAAA", "AA", "AAA"))));
        Assert.That(h.Bits, Is.LessThan(0.05));
        Assert.That(h.Fidelity, Is.EqualTo(1 / 3.0).Within(0.02));
        // Every child is new. Without a correction that would look like perfect heredity.
        Assert.That(Heredity.Information([.. Enumerable.Range(0, 200).Select(i => ($"parent {i}", $"child {i}"))]), Is.LessThan(0.01));
    }

    [Test]
    public void AFewBirthsProveNothing()
    {
        Assert.That(Heredity.Of(Births(("EA", Many(3, "EA")), ("EB", Many(3, "EB")))).Bits, Is.Zero);
        Assert.That(Heredity.Of([]), Is.EqualTo(Heredity.None));
        Assert.That(Heredity.Of(Births(("EA", ["EA"]))).Best, Is.Empty, "one generation is not enough");
    }

    [TestCase("EABF", 4), TestCase("ring:AAB", 3), TestCase("Na-Cl-Na", 3), TestCase("tree:A4B1#5e0c", 5), TestCase("net2:Na5B4#91ab", 9), TestCase("chain:A107B1#0123", 108), TestCase("70 atoms", 70)]
    public void NamesTellTheNumberOfAtoms(string name, int atoms) => Assert.That(Heredity.AtomsIn(name), Is.EqualTo(atoms));

    // ---------------------------------------------------------------- random rules

    static readonly RuleSpace Space = new(["A", "B", "Cl"], 5, 9, 12);
    static Recipe With(IEnumerable<string> rules) => new() { Elements = Space.Elements.ToDictionary(e => e, _ => new ElementSettings { Count = 10 }), Rules = [.. rules] };

    [Test]
    public void RandomRulesAreValidAndCanBeReadBack()
    {
        var relations = new HashSet<Relation?>();
        for (uint k = 0; k < 200; k++)
        {
            var random = new Sequence(Noise.Key(1, k, 20));
            var rules = Space.New(ref random);
            Assert.That(rules, Has.Count.EqualTo(9).And.Unique);
            var read = new RuleSet(With(rules)); // throws if a rule is wrong
            Assert.That(read.StateCount, Is.LessThanOrEqualTo(5));
            Assert.That(read.Rules.Select(r => RuleSpace.Read(r)!.ToString()), Is.EqualTo(rules));
            foreach (var r in read.Rules) relations.Add(RuleSpace.Read(r)!.Relation);
        }
        Assert.That(relations, Is.EquivalentTo(new Relation?[] { null, Relation.Apart, Relation.Bonded, Relation.SharedNeighbour, Relation.Near }));
    }

    [Test]
    public void ChangedRulesStayValidAndSimilar()
    {
        var random = new Sequence(5);
        var rules = Space.New(ref random);
        var other = Space.New(ref random);
        int lengths = 0;
        for (int k = 0; k < 500; k++)
        {
            var changed = Space.Change(rules, other, ref random);
            _ = new RuleSet(With(changed));
            Assert.That(changed, Has.Count.InRange(1, 12).And.Unique);
            Assert.That(changed.Intersect(rules).Count(), Is.GreaterThanOrEqualTo(rules.Count - 3));
            if (changed.Count != rules.Count) lengths++;
            rules = changed;
        }
        Assert.That(lengths, Is.GreaterThan(50));
    }

    [Test]
    public void RulesThatAreTooComplicatedToChangeAreKeptOrRemoved()
    {
        string[] complicated = ["a:A1-b:A1 + c:B0 -> a:A1-c:B1-b:A1", "A{1-3}-B* -> A0+B0", "x1+y0 -> x1-y1 where x != y", "off"];
        var random = new Sequence(6);
        int removed = 0;
        for (int k = 0; k < 200; k++)
        {
            var changed = Space.Change(complicated, [], ref random);
            _ = new RuleSet(With(changed));
            removed += complicated.Except(changed).Count();
        }
        Assert.That(removed, Is.InRange(20, 200));
    }

    // ---------------------------------------------------------------- search

    static Recipe Soup(int steps) => Recipe.Parse($$"""
        { "steps": {{steps}}, "space": { "size": [20, 20] }, "physics": { "freeRepulsion": 0.1 }, "environment": { "mutation": 0.00005, "flood": { "every": 1000 } },
          "elements": { "A": { "count": 85 }, "B": { "count": 85 } } }
        """);

    [Test]
    public void TheNumberOfThreadsDoesNotChangeASearch([Values] bool guided)
    {
        List<string> Run(int parallel)
        {
            var rows = new List<string>();
            var search = new Search(Soup(4000), new RuleSpace(["A", "B"], 4, 8, 12), seed: 3);
            search.Run(144, guided, parallel, c => rows.Add(Search.Row(c)));
            Assert.That(search.Best, Is.Not.Empty);
            return [.. rows, .. search.Best.Select(Search.Row)];
        }
        var one = Run(1);
        Assert.That(Run(4), Is.EqualTo(one));
        Assert.That(one.Take(144).Select(r => int.Parse(r.Split(',')[0])), Is.EqualTo(Enumerable.Range(1, 144)));
        Assert.That(one.Skip(48).Take(96).Count(r => r.Split(',')[1] != "0"), guided ? Is.InRange(70, 96) : Is.Zero, "most later rule sets have a parent");
    }

    [Test]
    public void ASearchStartsWithTheRulesOfTheRecipeAndProvesWhatItFinds()
    {
        var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "07-replicator-proofreading.json"), ["steps=40000", "molecules.0.count=10", "molecules.+={\"structure\":\"E8-C1-D1-F1\",\"count\":10}"]);
        var found = new List<Chemistry>();
        new Search(recipe, new RuleSpace([.. recipe.Elements.Keys], 10, 9, 12), 1).Run(1, true, 1, found.Add);
        var c = found.Single();
        Assert.That(c.Rules, Is.EqualTo(recipe.Rules));
        Assert.That((c.Proof, c.Found.Kinds, c.Molecule!.Name), Is.EqualTo((Proof.CopiesItself, 2, c.Found.Best)));
        Assert.That(c.Found.Bits, Is.GreaterThan(0.5), "two kinds of strands breed true");
    }

    [Test]
    public void AStateThatSpreadsIsNotAMoleculeThatCopiesItself()
    {
        var recipe = Recipe.Parse("""{ "elements": { "A": { "count": 300 } }, "space": { "size": [40, 40] }, "rules": [ "A1+A0 -> A1+A1", "A1+A1 -> A1-A1 @0.01", "A1-A1 -> A1+A1 @0.001" ] }""");
        using var e = new Engine(Recipe.Parse("""{ "elements": { "A": { } }, "molecules": [ { "structure": "A1-A1", "count": 1 } ] }"""), 1);
        var result = GrowthTest.Run(recipe, [Specimen.MostCommon(e, new MoleculeAnalysis(e), "AA")!], 3, 20_000, 4, 3)[0];
        Assert.That((result.Verdict, result.CopiesItself), Is.EqualTo(("comes from a state that spreads: its loose atoms do the same", false)));
        Assert.That(result.Trials.Select(t => (t.Control, t.NeedsSeed, t.NeedsWhole)), Is.All.EqualTo((0, true, false)));
    }

    [Test]
    public void RandomChainsAreMadeOfFreeAtoms([Values(2, 3)] int dim)
    {
        var recipe = Recipe.Parse($$"""
            { "space": { "dim": {{dim}}, "size": {{(dim == 2 ? "[30, 30]" : "[12, 12, 12]")}} }, "rules": [ "A5+B0 -> A0-B0" ], "molecules": [ { "random": 3, "count": 40 }, { "structure": "A1-A1", "count": 2 } ],
              "elements": { "A": { "count": 100 }, "B": { "count": 200, "state": 2 } } }
            """);
        using var e = new Engine(recipe, 1);
        var a = new MoleculeAnalysis(e);
        Assert.That((e.AtomCount, a.Molecules, a.Largest, a.FreeAtoms, a.Species["AA"].count), Is.EqualTo((304, 42, 3, 180, 2)));
        Assert.That(Enumerable.Range(0, 304).Count(i => e.ElementOf(i) == 0), Is.EqualTo(104));
        var states = Enumerable.Range(0, 304).Where(i => e.BondCount(i) > 0).GroupBy(e.StateOf).ToDictionary(g => g.Key, g => g.Count());
        Assert.That(states.Keys, Is.EquivalentTo(Enumerable.Range(0, 6)), "all states that the rules know");
        Assert.That(a.Species.Keys.Count(s => s.Length == 3), Is.GreaterThan(4));
        for (int i = 0; i < 304; i++) if (e.BondCount(i) == 0) Assert.That(e.StateOf(i), Is.EqualTo(e.ElementOf(i) == 0 ? 0 : 2));

        using var again = new Engine(recipe, 1);
        Assert.That(new MoleculeAnalysis(again).Species, Is.EqualTo(a.Species));
        var soup = GrowthTest.Soup(recipe);
        Assert.That((soup.Elements["A"].Count, soup.Molecules.Sum(m => m.Count)), Is.EqualTo((104, 0)));
        Assert.That(new RecipeCheck(recipe).Warnings, Is.Empty, "A5 can only come from a random chain");
    }

    [Test]
    public void TheFoundReplicatorNeedsWholeMolecules()
    {
        var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "18-found-replicator.json"));
        var seeded = recipe.Copy();
        seeded.Molecules.Add(new MoleculeSettings { Structure = "C5-C7-C8", Count = 1 });
        using var one = new Engine(seeded, 1);
        var result = GrowthTest.Run(recipe, [Specimen.MostCommon(one, new MoleculeAnalysis(one), "CCC")!], 3, 40_000, 4, 3)[0];
        Assert.That(result.CopiesItself, result.Verdict);
        Assert.That(result.Trials.Count(t => t.NeedsWhole), Is.GreaterThanOrEqualTo(2));
    }

    /// <summary>The limit of that find: one letter is inherited, and a single atom in the right state can start it.</summary>
    [TestCase("C4", true), TestCase("C5-C4", true), TestCase("C5", false), TestCase("C7", false)]
    public void ASingleAtomCanFoundTheFoundReplicator(string founder, bool starts)
    {
        var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "18-found-replicator.json"), ["steps=30000", "environment.mutation=0"]);
        recipe.Molecules.Add(new MoleculeSettings { Structure = founder, Count = 4 });
        using var e = new Engine(recipe, 1);
        e.Run(recipe.Steps);
        var species = new MoleculeAnalysis(e).Species;
        Assert.That(species.GetValueOrDefault("CCC").count, starts ? Is.GreaterThan(20) : Is.Zero);
        Assert.That(species.Keys.Where(s => s.Length > 1), Is.All.Matches<string>(s => s.All(ch => ch == 'C')), "the kind of atom is inherited");
    }

    /// <summary>The other find is a molecule in the strict sense: a bonded pair starts it, and its atoms do not in any state.</summary>
    [Test]
    public void TheFoundPairNeedsItsBond()
    {
        int Grown(string founder)
        {
            var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "19-found-pair.json"), ["steps=30000", $"molecules.0.structure={founder}"]);
            using var e = new Engine(recipe, 1);
            e.Run(recipe.Steps);
            return e.Family.Copied.Where(c => c.Generations >= 2).Sum(c => (int)c.Copies);
        }
        Assert.That(Grown("A4-A5"), Is.GreaterThan(30));
        Assert.That(Enumerable.Range(1, 8).Select(s => Grown($"A{s}")), Is.All.Zero);
    }

    [Test]
    public void TheGrowthTestHasNoAccidents() => Assert.That(GrowthTest.Soup(Soup(10)).Environment.Mutation, Is.Zero);
}
