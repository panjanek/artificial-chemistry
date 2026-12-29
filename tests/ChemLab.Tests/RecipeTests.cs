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

    [Test]
    public void CheckFindsRulesThatCannotFire()
    {
        var check = new RecipeCheck(WithRules("A0 + B0 -> A1-B1", "A2 + B0 -> A3-B3", "B1 -> B4"));
        Assert.That(check.Warnings, Has.Count.EqualTo(1));
        Assert.That(check.Warnings[0], Does.Contain("rule 2"));
    }
}
