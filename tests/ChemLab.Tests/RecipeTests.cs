using NUnit.Framework;

namespace ChemLab.Tests;

public class RecipeTests
{
    internal static string RecipeFolder
    {
        get
        {
            var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "ChemLab.slnx"))) d = d.Parent;
            return Path.Combine(d!.FullName, "recipes");
        }
    }

    static Recipe WithRules(params string[] rules) => Recipe.Parse($$"""
        { "elements": { "A": { "count": 5 }, "B": { "count": 5 }, "Na": { "count": 5 } }, "rules": [ {{string.Join(",", rules.Select(r => $"\"{r}\""))}} ] }
        """);

    static string Message(Action action) => Assert.Throws<RecipeException>(action)!.Message;

    [Test]
    public void AllSuppliedRecipesAreValid()
    {
        var files = Directory.GetFiles(RecipeFolder, "*.json");
        Assert.That(files, Is.Not.Empty);
        foreach (var f in files) Assert.That(new RecipeCheck(Recipe.Load(f)).Warnings, Is.Empty, f);
    }

    [TestCase(1, 1)]
    [TestCase(0.1, 0, Description = "free atoms that hardly push each other away do not get in each other's way")]
    public void ChecksHowFullTheSpaceIs(double freeRepulsion, int warnings)
    {
        var recipe = Recipe.Parse($$"""{ "space": { "size": [20, 20] }, "physics": { "freeRepulsion": {{freeRepulsion.ToString(System.Globalization.CultureInfo.InvariantCulture)}} }, "elements": { "A": { "count": 430 } } }""");
        Assert.That(new RecipeCheck(recipe).Warnings.Count(w => w.Contains("so full")), Is.EqualTo(warnings));
    }

    [Test]
    public void CommentsAndTrailingCommasAreAllowed()
    {
        var r = Recipe.Parse("""{ "seed": 7, // lucky""" + "\n" + """ "elements": { "A": { "count": 3, }, }, }""");
        Assert.That((r.Seed, r.Elements["A"].Count), Is.EqualTo((7, 3)));
    }

    [Test]
    public void EffectiveRecipeReadsBackUnchanged()
    {
        foreach (var f in Directory.GetFiles(RecipeFolder, "*.json"))
        {
            string once = Recipe.Load(f).ToJson();
            Assert.That(Recipe.Parse(once).ToJson(), Is.EqualTo(once));
        }
    }

    [TestCase("""{ "elements": { "A": { "count": 5 } }, "stepz": 5 }""", "stepz")]
    [TestCase("""{ "elements": { "A": { "cuont": 5 } } }""", "cuont")]
    [TestCase("""{ "elements": { "A": { "count": 5 } }, "steps": }""", "invalid recipe")]
    [TestCase("""{ "elements": { "a": { "count": 5 } } }""", "capital letter")]
    [TestCase("""{ "elements": { "A": { "count": 5 } }, "space": { "dim": 3 } }""", "needs 3 numbers")]
    [TestCase("""{ "elements": { "A": { "count": 5 } }, "physics": { "dt": 0.09 } }""", "too large")]
    [TestCase("""{ "elements": { "A": { "count": 5 } }, "attraction": [ { "between": ["A", "Q"], "strength": 1 } ] }""", "known elements")]
    [TestCase("""{ "elements": { "A": { "count": 5 } }, "molecules": [ { "structure": "A1-Q2" } ] }""", "'Q2'")]
    public void MistakesAreReportedClearly(string json, string expected) => Assert.That(Message(() => Recipe.Parse(json)), Does.Contain(expected));

    [TestCase("A0 + Q0 -> A1-Q1", "unknown element 'Q'")]
    [TestCase("A0 + B0 -> B1-A1", "keep their element")]
    [TestCase("A0 + B0", "left -> right")]
    [TestCase("A0 + B0 -> A1 ^ B1", "right side")]
    [TestCase("A0 + B0 -> A1-B1 @2", "probability")]
    [TestCase("A0 -> A300", "states go up to")]
    [TestCase("A + B0 -> A1-B1", "cannot read 'A + B0'")]
    [TestCase("A0 -> A1-B1", "one atom on the right")]
    [TestCase("A0 + B0 + Na0 -> A1-B1", "three atoms on the right")]
    [TestCase("A0 + B0 + A0 + B0 -> A1-B1-A1-B1", "at most three atoms")]
    [TestCase("A0 ^ B0 + A0 -> A1-B1-A1", "only use '+' and '-'")]
    [TestCase("A1-A1 + B0 -> A1-B1-A1", "which atom is which")]
    [TestCase("A1-B1 + Na0 -> A1-B1-B1", "which atom is which")]
    [TestCase("a:A1-A1 + B0 -> a:A1-B1-A1", "each has its own")]
    [TestCase("a:A1-b:A1 + c:B0 -> a:A1-c:B1-a:A1", "same names on both sides")]
    [TestCase("a:A1-b:A1 + c:B0 -> a:A1-b:B1-c:A1", "keep their element")]
    [TestCase("A{} -> A0", "cannot read the states")]
    [TestCase("A{5-1} -> A0", "cannot read the states")]
    [TestCase("A{1-2-3} -> A0", "cannot read the states")]
    [TestCase("A{1-300} -> A0", "states go up to")]
    [TestCase("A1 -> A{1,2}", "single state")]
    [TestCase("A* + B* -> A*+B*", "changes nothing")]
    [TestCase("x1-y1 -> x0+y0 where x likes y", "cannot read the condition 'x likes y'")]
    [TestCase("x1-y1 -> x0+y0 where x in A Q", "unknown element 'Q'")]
    [TestCase("A1 + B1 -> A1-B1 where a !~ b", "needs the names of two atoms")]
    [TestCase("a:A1-b:B1 -> a:A1+b:B1 where a !~ b", "can never be true")]
    [TestCase("a:A1 + b:B1 -> a:A1-b:B1 where a + b", "the first and the third atom")]
    [TestCase("a:A1-b:B1 + c:A1 -> a:A2-b:B2 + c:A2 where a + c < 2", "a middle atom that is bonded to both")]
    [TestCase("a:A1-b:B1-c:A1 -> a:A2-b:B2-c:A2 where a !~ c < 2", "only '+' can have a distance")]
    [TestCase("a:A1-b:B1-c:A1 -> a:A2-b:B2-c:A2 where a + c < 9", "must be above 0 and at most 5")]
    [TestCase("a:A1-b:B1-c:A1 -> a:A2-b:B2-c:A2 where a + c > 0", "must be above 0 and at most 5")]
    [TestCase("a:A1-b:B1-c:A1 -> a:A2-c:A2 + b:B2 where a + c > 1", "not possible for two atoms that get a bond")]
    [TestCase("x1-y1 -> x0+y0 where z in A", "'z' has a condition")]
    [TestCase("x1-x2 -> x0+x0 where x in A and x != A", "no element meets")]
    [TestCase("x1-y1 -> x0+y0 where x in A where y in B", "more than one 'where'")]
    [TestCase("A{0-200}-B{0-200}-Na{0-200} -> A0+B0+Na0", "more than the")]
    public void RuleMistakesNameTheRule(string rule, string expected) =>
        Assert.That(Message(() => WithRules("A0 + B0 -> A1-B1", rule)), Does.Contain("rule 2").And.Contain(expected));

    [Test]
    public void OverridesReachNestedValues()
    {
        string json = """{ "elements": { "A": { "count": 5 } }, "attraction": [ { "between": ["A", "A"], "strength": 1 } ] }""";
        var r = Recipe.Parse(json, ["elements.A.count=9", "physics.temperature=0.5", "attraction.0.range=2", "name=test"]);
        Assert.That((r.Elements["A"].Count, r.Physics.Temperature, r.Attraction[0].Range, r.Name), Is.EqualTo((9, 0.5f, 2f, "test")));
        Assert.That(Message(() => Recipe.Parse(json, ["attraction.4.range=2"])), Does.Contain("attraction.4.range"));
        Assert.That(Message(() => Recipe.Parse(json, ["physics.temprature=2"])), Does.Contain("temprature"));
        var rules = WithRules("A0 -> A1").ToJson();
        Assert.That(Recipe.Parse(rules, ["rules.+=A1 -> A2", "rules.0=off"]).Rules, Is.EqualTo(new[] { "off", "A1 -> A2" }));
    }

    static List<string> Reactions(RuleSet set, Relation relation)
    {
        var found = new List<string>();
        for (int a = 0; a < set.SpeciesCount; a++)
            for (int b = 0; b < set.SpeciesCount; b++)
            {
                int k = ((int)relation * set.SpeciesCount + a) * set.SpeciesCount + b;
                foreach (var e in set.PairEntries[set.PairStart[k]..set.PairStart[k + 1]])
                    found.Add($"{set.SpeciesName(a)} {set.SpeciesName(b)} {set.SpeciesName(e.NewA)} {set.SpeciesName(e.NewB)}");
            }
        return found;
    }

    [Test]
    public void PairRulesWorkInBothOrders() =>
        Assert.That(Reactions(new RuleSet(WithRules("A0 + B1 -> A2-B3")), Relation.Apart), Is.EquivalentTo(new[] { "A0 B1 A2 B3", "B1 A0 B3 A2" }));

    [Test]
    public void DifferentVariablesMatchAllElements() =>
        Assert.That(Reactions(new RuleSet(WithRules("x1-y2 -> x0+y0")), Relation.Bonded), Has.Count.EqualTo(2 * 3 * 3));

    [Test]
    public void SameVariableMeansSameElement() =>
        Assert.That(Reactions(new RuleSet(WithRules("x1 ~ x2 -> x3-x3")), Relation.Near), Is.EquivalentTo(new[]
        { "A1 A2 A3 A3", "A2 A1 A3 A3", "B1 B2 B3 B3", "B2 B1 B3 B3", "Na1 Na2 Na3 Na3", "Na2 Na1 Na3 Na3" }));

    [Test]
    public void SymmetricRulesAreNotCountedTwice()
    {
        // Otherwise "x9-y9" would get two chances per round for A-B and only one for A-A.
        var all = Reactions(new RuleSet(WithRules("x9-y9 -> x8+y8 @0.5")), Relation.Bonded);
        Assert.That(all, Is.Unique);
        Assert.That(all, Has.Count.EqualTo(9));
    }

    // ---------------------------------------------------------------- state sets and conditions

    [Test]
    public void OneRuleWithStateSetsReplacesMany()
    {
        // This one puts the states 0 to 4 into the table.
        const string top = "A4 -> A0";
        var expected = Reactions(new RuleSet(WithRules([top, .. Enumerable.Range(0, 5).Select(k => $"x3-y{k} -> x3+y1")])), Relation.Bonded);
        Assert.That(expected, Has.Count.GreaterThan(50));
        foreach (string rule in new[] { "x3-y* -> x3+y1", "x3-y{0-4} -> x3+y1", "x3 - y{0, 2-3, 1,4} -> x*+y1" })
            Assert.That(Reactions(new RuleSet(WithRules(top, rule)), Relation.Bonded), Is.EquivalentTo(expected), rule);
    }

    [Test]
    public void AStarOnTheRightKeepsTheState() =>
        Assert.That(Reactions(new RuleSet(WithRules("A{1,2} + B3 -> A*-B*")), Relation.Apart), Is.EquivalentTo(new[] { "A1 B3 A1 B3", "A2 B3 A2 B3", "B3 A1 B3 A1", "B3 A2 B3 A2" }));

    [Test]
    public void StateSetsSkipAtomsThatWouldNotChange()
    {
        var set = new RuleSet(WithRules("A* -> A0 @0.5", "B2 -> B2"));
        Assert.That(set.SingleEntries.Select(e => (e.Source, set.SpeciesName(e.NewA))), Is.EquivalentTo(new[] { (0, "A0"), (0, "A0"), (1, "B2") }), "from A1 and A2, but not from A0; a rule that names its states is taken literally");
    }

    [Test]
    public void StateSetsWorkInThreeAtomRules() =>
        Assert.That(Triples("A{1-2}-B1 + Na0 -> A*+B2-Na3"), Has.Count.EqualTo(4).And.Member("A2-B1+Na0 A2 B2 Na3 bc"));

    [Test]
    public void ConditionsLimitTheElements()
    {
        static List<string> Pairs(string rule) => Reactions(new RuleSet(WithRules(rule)), Relation.Apart);
        Assert.That(Pairs("x1 + y0 -> x2-y3 @0.5 where x y in A B and x != y"), Is.EquivalentTo(new[] { "A1 B0 A2 B3", "B1 A0 B2 A3", "B0 A1 B3 A2", "A0 B1 A3 B2" }));
        Assert.That(Pairs("x1 + y0 -> x2-y3 where x, y in A, B and x != y"), Is.EquivalentTo(Pairs("x1 + y0 -> x2-y3 where x y in A B and x != y")), "with commas as well");
        Assert.That(Pairs("x1 + B0 -> x2-B3 where x != A and x != Na"), Is.EquivalentTo(Pairs("B1 + B0 -> B2-B3")));
        Assert.That(Triples("x1-y1-z1 -> x0+y0+z0 where x z in A and y in B Na"), Is.EquivalentTo(Triples("A1-B1-A1 -> A0+B0+A0", "A1-Na1-A1 -> A0+Na0+A0")));
    }

    [Test]
    public void RulesCanBeSwitchedOff()
    {
        var recipe = WithRules("A0 + B0 -> A1-B1", "off", "A7 -> A0");
        Assert.That(new RuleSet(recipe).Rules.Select(r => r.Number), Is.EqualTo(new[] { 1, 3 }));
        Assert.That(new RecipeCheck(recipe).Warnings.Single(), Does.StartWith("rule 3 'A7 -> A0'"), "the others keep their numbers");
        Assert.That(Message(() => WithRules("off", "A0 -> B0")), Does.Contain("rule 2"));
    }

    static List<string> Triples(params string[] rules)
    {
        var set = new RuleSet(WithRules(rules));
        string Bonds(byte bonds) => string.Concat(new[] { (RuleSet.FirstPair, "ab"), (RuleSet.SecondPair, "bc"), (RuleSet.OuterPair, "ac") }.Where(p => (bonds & p.Item1) != 0).Select(p => p.Item2));
        return set.Triples().Select(t => $"{set.SpeciesName(t.first.species)}{(t.first.bonded ? "-" : "+")}{set.SpeciesName(t.middle)}{(t.second.bonded ? "-" : "+")}{set.SpeciesName(t.second.species)} "
            + $"{set.SpeciesName(t.entry.NewA)} {set.SpeciesName(t.entry.NewB)} {set.SpeciesName(t.entry.NewC)} {Bonds(t.entry.BondsAfter)}").ToList();
    }

    [Test]
    public void ThreeAtomRulesWorkFromBothEnds() =>
        Assert.That(Triples("A1-B1 + Na0 -> A0 + B2-Na3"), Is.EquivalentTo(new[] { "A1-B1+Na0 A0 B2 Na3 bc", "Na0+B1-A1 Na3 B2 A0 ab" }));

    [Test]
    public void SymmetricThreeAtomRulesAreNotCountedTwice()
    {
        Assert.That(Triples("A0 + B0 + A0 -> A1-B1-A1"), Is.EqualTo(new[] { "A0+B0+A0 A1 B1 A1 abbc" }));
        Assert.That(Triples("x1-y2-z1 -> x1+y0+z1"), Is.Unique.And.Count.EqualTo(27));
        // As with "A0 + A0 -> A1-A2", the probability is that of the group, no matter which of two equal atoms gets which part.
        Assert.That(Triples("A0 + B0 + A0 -> A1-B1+A0"), Is.EqualTo(new[] { "A0+B0+A0 A1 B1 A0 ab" }));
    }

    [Test]
    public void AtomsMayChangeTheirOrderInThreeAtomRules()
    {
        Assert.That(Triples("A1-B1 + Na0 -> A1-Na2-B3"), Has.Member("A1-B1+Na0 A1 B3 Na2 bcac"), "different elements need no names");
        Assert.That(Triples("a:A1-b:A1 + c:A0 -> a:A1-c:A2-b:A3"), Is.EquivalentTo(new[] { "A1-A1+A0 A1 A3 A2 bcac", "A0+A1-A1 A2 A3 A1 abac" }));
    }

    [Test]
    public void CheckUnderstandsThreeAtomRules()
    {
        var check = new RecipeCheck(WithRules("A0 + B0 + Na0 -> A1-B1-Na1", "A1-B1-Na1 -> A2+B2+Na2", "A3-B1-Na1 -> A2+B2+Na2"));
        Assert.That(check.Warnings, Has.Count.EqualTo(1));
        Assert.That(check.Warnings[0], Does.Contain("rule 3"));
        Assert.That(check.Facts, Has.Some.Contains("expand to 3 concrete"));
    }

    [Test]
    public void CheckFindsRulesThatCannotFire()
    {
        var check = new RecipeCheck(WithRules("A0 + B0 -> A1-B1", "A2 + B0 -> A3-B3", "B1 -> B4"));
        Assert.That(check.Warnings, Has.Count.EqualTo(1));
        Assert.That(check.Warnings[0], Does.Contain("rule 2"));
    }
}
