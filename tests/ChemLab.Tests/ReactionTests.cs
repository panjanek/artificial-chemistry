using NUnit.Framework;

namespace ChemLab.Tests;

[Parallelizable(ParallelScope.All)]
public class ReactionTests
{
    static Recipe Parse(string json) => Recipe.Parse(json);

    static int Count(Engine e, string species) => Enumerable.Range(0, e.AtomCount).Count(i => e.Rules.Elements[e.ElementOf(i)] + e.StateOf(i) == species);

    /// <summary>Bonds are listed by both partners, never twice, and never exceed the limit.</summary>
    static void CheckBonds(Engine e)
    {
        for (int i = 0; i < e.AtomCount; i++)
        {
            var partners = Enumerable.Range(0, e.BondCount(i)).Select(k => e.Bond(i, k)).ToList();
            Assert.That(partners, Is.Unique);
            Assert.That(partners, Has.No.Member(i));
            Assert.That(partners.Count, Is.LessThanOrEqualTo(e.Recipe.Elements.Values.ElementAt(e.ElementOf(i)).MaxBonds));
            foreach (int j in partners) Assert.That(Enumerable.Range(0, e.BondCount(j)).Select(k => e.Bond(j, k)), Has.Member(i));
        }
    }

    [Test]
    public void SingleAtomRulesFireAtTheirRate()
    {
        using var e = new Engine(Parse("""{ "elements": { "A": { "count": 4000 } }, "space": { "size": [150, 150] }, "rules": [ "A0 -> A1 @0.01" ] }"""));
        e.Run(500); // 100 rounds
        Assert.That(Count(e, "A0"), Is.EqualTo(4000 * Math.Pow(0.99, 100)).Within(5 * Math.Sqrt(4000 * 0.366 * 0.634)));
        Assert.That(e.ReactionCount, Is.EqualTo(Count(e, "A1")));
    }

    [Test]
    public void BondedRulesFireAtTheirRate()
    {
        using var e = new Engine(Parse("""
            { "elements": { "A": { "count": 0 }, "B": { "count": 0 } }, "space": { "size": [120, 120] },
              "molecules": [ { "structure": "A1-B1", "count": 2000 } ], "rules": [ "A1-B1 -> A2+B2 @0.01" ] }
            """));
        e.Run(500);
        double expected = 2000 * Math.Pow(0.99, 100);
        Assert.That(Count(e, "A1"), Is.EqualTo(expected).Within(5 * Math.Sqrt(expected * 0.634)));
        Assert.That(new MoleculeAnalysis(e).Bonds, Is.EqualTo(Count(e, "A1")));
    }

    [Test]
    public void CompetingRulesShareEqually()
    {
        using var e = new Engine(Parse("""
            { "elements": { "A": { "count": 0 }, "B": { "count": 0 } }, "space": { "size": [120, 120] },
              "molecules": [ { "structure": "A1-B1", "count": 2000 } ], "rules": [ "A1-B1 -> A2-B2", "A1-B1 -> A3-B3" ] }
            """));
        e.Run(5);
        Assert.That(e.Fired.Sum(), Is.EqualTo(2000));
        Assert.That(e.Fired[0], Is.EqualTo(1000).Within(5 * Math.Sqrt(500)));
    }

    [TestCase("A", "B")]
    [TestCase("A", "A")]
    public void ThreeAtomRulesFireAtTheirRate(string left, string right)
    {
        using var e = new Engine(Parse($$"""
            { "elements": { "A": { }, "B": { }, "C": { } }, "space": { "size": [140, 140] },
              "molecules": [ { "structure": "{{left}}1-C1-{{right}}1", "count": 2000 } ], "rules": [ "{{left}}1-C1-{{right}}1 -> {{left}}2-C2-{{right}}2 @0.01" ] }
            """));
        e.Run(500);
        double expected = 2000 * Math.Pow(0.99, 100);
        Assert.That(Count(e, "C1"), Is.EqualTo(expected).Within(5 * Math.Sqrt(expected * 0.634)));
        Assert.That(Count(e, "C2"), Is.EqualTo(e.ReactionCount));
        Assert.That(new MoleculeAnalysis(e).Species.Single().Value.count, Is.EqualTo(2000));
    }

    [Test]
    public void PairsAndTriplesCompeteEqually()
    {
        using var e = new Engine(Parse("""
            { "elements": { "A": { }, "B": { }, "C": { } }, "space": { "size": [140, 140] },
              "molecules": [ { "structure": "A1-B1-C1", "count": 2000 } ], "rules": [ "A1-B1-C1 -> A2-B2-C2", "A1-B1 -> A3-B3" ] }
            """));
        e.Run(5);
        Assert.That(e.Fired.Sum(), Is.EqualTo(2000), "no atom reacts twice and none is left out");
        Assert.That(e.Fired[0], Is.EqualTo(1000).Within(5 * Math.Sqrt(500)));
        Assert.That((Count(e, "A2"), Count(e, "C2"), Count(e, "A3"), Count(e, "C1")), Is.EqualTo(((int)e.Fired[0], (int)e.Fired[0], (int)e.Fired[1], (int)e.Fired[1])));
    }

    [Test]
    public void ThreeAtomsInContactHaveOneChance()
    {
        // Each of the three could be the middle one, but the outcome is the same.
        var triangle = new Specimen("", "", [0, 0, 0], [0, 0, 0], [new(0, 0, 0), new(1, 0, 0), new(0.5f, 0.87f, 0)], []);
        using var e = new Engine(Parse("""{ "elements": { "A": { } }, "space": { "size": [3000, 3000] }, "rules": [ "A0+A0+A0 -> A1+A1+A1 @0.1" ] }"""), 0, Enumerable.Repeat(triangle, 4000).ToList());
        e.Run(5);
        Assert.That(e.ReactionCount, Is.EqualTo(400).Within(5 * Math.Sqrt(360)));
    }

    [Test]
    public void AtomsCanBeInsertedIntoARing()
    {
        using var e = new Engine(Parse("""
            { "elements": { "A": { "count": 300 } }, "space": { "size": [40, 40] }, "molecules": [ { "ring": "A1", "size": 20, "count": 2 } ],
              "rules": [ "a:A1-b:A1 + c:A0 -> a:A1-c:A1-b:A1 @0.1" ] }
            """));
        for (int k = 0; k < 20; k++)
        {
            e.Run(500);
            CheckBonds(e);
            var a = new MoleculeAnalysis(e);
            Assert.That((a.Rings, a.Molecules, a.Loops), Is.EqualTo((2, 2, 2)), "the rings never open");
            Assert.That(a.Bonds, Is.EqualTo(40 + e.ReactionCount));
        }
        Assert.That(e.ReactionCount, Is.GreaterThan(100));
    }

    [Test]
    public void ABondCanMoveWithoutAFreePlace()
    {
        // B can hold only one bond, so the old one must go first.
        using var e = new Engine(Parse("""
            { "elements": { "A": { "maxBonds": 1 }, "B": { "maxBonds": 1 }, "C": { "count": 300, "maxBonds": 1 } }, "space": { "size": [30, 30] },
              "molecules": [ { "structure": "A1-B1", "count": 100 } ], "rules": [ "A1-B1 + C0 -> A0 + B1-C1", "A1 + B1 + C0 -> A1-B1-C1" ] }
            """));
        e.Run(3000);
        CheckBonds(e);
        Assert.That(new MoleculeAnalysis(e).Bonds, Is.EqualTo(100));
        Assert.That(e.Fired[0], Is.GreaterThan(80));
        Assert.That(e.Fired[1], Is.Zero, "B has room for one bond only");
    }

    /// <summary>A pentamer held straight has pairs of atoms two, three and four bonds apart.</summary>
    [TestCase("A1 ^ C1 -> A2+C2", true)]
    [TestCase("A1 ^ D1 -> A2+D2", false)]
    [TestCase("A1 ~ C1 -> A2+C2", true)]
    [TestCase("A1 ~ D1 -> A2+D2", true)]
    [TestCase("A1 ~ F1 -> A2+F2", false)]
    [TestCase("A1 ^ B1 -> A2+B2", false)]
    [TestCase("A1 ~ B1 -> A2+B2", false)]
    [TestCase("A1 + B1 -> A2+B2", false)]
    [TestCase("A1 + C1 -> A2+C2", true)]
    [TestCase("A1 - B1 -> A2-B2", true)]
    [TestCase("A1 - C1 -> A2-C2", false)]
    [TestCase("A1-B1-C1 -> A2-B2-C2", true)]
    [TestCase("A1-C1-B1 -> A2-C2-B2", false)]
    [TestCase("A1-B1 + F1 -> A2-B2-F2", true)]
    [TestCase("A1 + C1-D1 -> A2-C2+D2", true)]
    [TestCase("A1 + C1-B1 -> A2+C2-B2", false)] // A and B are bonded, which the rule does not say
    [TestCase("A1 + C1 + F1 -> A2+C2+F2", true)]
    [TestCase("B1-C1-D1 -> B2+C2+D2", true)]
    [TestCase("a:A1 + b:D1 -> a:A2+b:D2 where a !~ b", false)]
    [TestCase("a:A1 + b:F1 -> a:A2+b:F2 where a !~ b", true)]
    [TestCase("a:A1 + b:C1 + c:F1 -> a:A2+b:C2+c:F2 where a !~ c", true)]
    [TestCase("a:A1 + b:F1 + c:D1 -> a:A2+b:F2+c:D2 where a !~ c", false)]
    [TestCase("a:A1 + b:C1 + c:F1 -> a:A2+b:C2+c:F2 where b !~ a", false)]
    public void RelationsMeanWhatTheySay(string rule, bool fires)
    {
        // One molecule in an empty box, with a radius that reaches all its atoms.
        using var e = new Engine(Parse($$"""
            { "elements": { "A": { }, "B": { }, "C": { }, "D": { }, "F": { } }, "space": { "size": [30, 30] }, "reactions": { "radius": 5 },
              "molecules": [ { "structure": "A1-B1-C1-D1-F1" } ], "rules": [ "{{rule}}" ] }
            """));
        e.Run(2000);
        Assert.That(e.ReactionCount, Is.EqualTo(fires ? 1 : 0));
    }

    /// <summary>Usually only the middle atom has to touch the other two.</summary>
    [TestCase("", 2, true)]
    [TestCase(" where a + c", 2, false)]
    [TestCase(" where a + c", 1, true)]
    [TestCase(" where c + a", 1, true)]
    [TestCase(" where a + c > 1.7", 2, true)]
    [TestCase(" where a + c > 1.7", 1, false)]
    [TestCase(" where c + a > 2.3", 2, false)]
    public void TheOuterAtomsTouchIfTheRuleSaysSo(string condition, float x, bool fires)
    {
        var group = new Specimen("", "", [0, 1, 2], [1, 1, 1], [new(0, 0, 0), new(1, 0, 0), x == 2 ? new(2, 0, 0) : new(0.5f, 0.87f, 0)], [(0, 1)]);
        using var e = new Engine(Parse($$"""
            { "elements": { "A": { }, "B": { }, "C": { } }, "space": { "size": [30, 30] }, "rules": [ "a:A1-b:B1 + c:C1 -> a:A2-b:B2 + c:C2{{condition}}" ] }
            """), 1, [group]);
        e.Run(5);
        Assert.That(e.ReactionCount, Is.EqualTo(fires ? 1 : 0));
    }

    /// <summary>A stretched chain loses its middle atom only if the rule allows for the distance between the outer ones.</summary>
    [TestCase("", false)]
    [TestCase(" where a + c < 1.5", false)]
    [TestCase(" where a + c < 2.3", true)]
    [TestCase(" where c + a < 2.3", true)]
    public void ARuleCanPullTheOuterAtomsTogether(string condition, bool fires)
    {
        var chain = new Specimen("", "", [0, 0, 0], [1, 1, 1], [new(0, 0, 0), new(1, 0, 0), new(2, 0, 0)], [(0, 1), (1, 2)]);
        using var e = new Engine(Parse($$"""
            { "elements": { "A": { } }, "space": { "size": [30, 30] }, "rules": [ "a:A1-b:A1-c:A1 -> a:A2-c:A2 + b:A0{{condition}}" ] }
            """), 1, [chain]);
        e.Run(5);
        Assert.That(e.ReactionCount, Is.EqualTo(fires ? 1 : 0));
        if (!fires) return;
        e.Run(500);
        int i = Enumerable.Range(0, 3).First(k => e.StateOf(k) == 2);
        Assert.That(e.BondCount(i), Is.EqualTo(1));
        Assert.That(e.Offset(i, e.Bond(i, 0)).Length(), Is.InRange(0.7, 1.3));
    }

    [Test]
    public void ReactionsConserveAtomsAndRespectBondLimits([Values(2, 3)] int dim)
    {
        using var e = new Engine(Parse($$"""
            { "space": { "dim": {{dim}}, "size": [{{(dim == 2 ? "40, 40" : "13, 13, 13")}}] },
              "elements": { "A": { "count": 300, "maxBonds": 1 }, "B": { "count": 300, "maxBonds": 3 }, "C": { "count": 300 } },
              "rules": [ "x0 + y0 -> x0-y0", "x0-y0 -> x0+y0 @0.01", "x0 -> x1 @0.01", "x1 -> x0 @0.02" ] }
            """));
        for (int round = 0; round < 10; round++)
        {
            e.Run(200);
            CheckBonds(e);
            for (int k = 0; k < 3; k++) Assert.That(Enumerable.Range(0, e.AtomCount).Count(i => e.ElementOf(i) == k), Is.EqualTo(300));
            Assert.That(Enumerable.Range(0, e.AtomCount).Select(e.Id), Is.Unique);
        }
        Assert.That(e.ReactionCount, Is.GreaterThan(1000));
    }

    [Test]
    public void FloodDissolvesOneSideAndRestoresFreeAtoms()
    {
        using var e = new Engine(Parse("""
            { "elements": { "A": { "count": 0, "state": 0 } }, "space": { "size": [40, 40] },
              "molecules": [ { "structure": "A1-A1-A1", "count": 100 } ], "environment": { "flood": { "every": 500, "fraction": 0.5 } } }
            """));
        e.Run(499);
        Assert.That(Count(e, "A0"), Is.Zero);
        e.Run(1);
        Assert.That(Count(e, "A0"), Is.InRange(90, 210));
        CheckBonds(e);
        for (int i = 0; i < e.AtomCount; i++)
            if (e.StateOf(i) == 0) Assert.That(e.BondCount(i), Is.Zero);
        e.Run(500);
        Assert.That(Count(e, "A0"), Is.GreaterThan(240), "the second flood hits the other side");
    }

    [Test]
    public void MutationChangesStatesAtItsRate()
    {
        using var e = new Engine(Parse("""{ "elements": { "A": { "count": 5000 } }, "space": { "size": [150, 150] }, "environment": { "mutation": 0.0001 }, "rules": [ "A9 -> A9 @1e-9" ] }"""));
        e.Run(1000);
        double changed = 5000 * (1 - Math.Exp(-0.1)) * 0.9; // one in ten draws the old state again
        Assert.That(5000 - Count(e, "A0"), Is.EqualTo(changed).Within(5 * Math.Sqrt(changed)));
    }

    [Test]
    public void MoleculesAreNamedByStructure()
    {
        static string Name(string molecule)
        {
            using var e = new Engine(Parse($$"""{ "elements": { "A": { }, "B": { }, "C": { }, "D": { } }, "space": { "size": [60, 60] }, "molecules": [ {{molecule}} ] }"""));
            return new MoleculeAnalysis(e).Species.Keys.Single();
        }
        Assert.That(Name("""{ "structure": "C1-B1-A1" }"""), Is.EqualTo("ABC"));
        Assert.That(Name("""{ "structure": "A7-B3-C0" }"""), Is.EqualTo("ABC"));
        Assert.That(Name("""{ "ring": "A1", "size": 5 }"""), Is.EqualTo("ring:AAAAA"));
        Assert.That(Name("""{ "ring": "A1", "size": 60 }"""), Does.StartWith("ring:A60#"));
        string longChain = string.Join("-", Enumerable.Repeat("A1", 30).Concat(Enumerable.Repeat("B1", 30)));
        Assert.That(Name($$"""{ "structure": "{{longChain}}" }"""), Does.StartWith("chain:A30B30#"));
        Assert.That(Name($$"""{ "structure": "{{longChain}}" }"""), Is.EqualTo(Name($$"""{ "structure": "{{string.Join("-", longChain.Split('-').Reverse())}}" }""")));
    }

    [Test]
    public void BranchedMoleculesWithEqualFormulaButDifferentShapeGetDifferentNames()
    {
        using var e = new Engine(Parse("""
            { "elements": { "A": { "count": 900, "maxBonds": 3 } }, "space": { "size": [60, 60] }, "rules": [ "A0 + A0 -> A0-A0 @0.02" ] }
            """));
        e.Run(3000);
        var a = new MoleculeAnalysis(e);
        var isomers = a.Species.Keys.Where(k => k.Contains('#')).GroupBy(k => k.Split('#')[0]).Where(g => g.Count() > 1);
        Assert.That(isomers, Is.Not.Empty);
        Assert.That(a.Species.Sum(s => s.Value.count * s.Value.atoms) + a.FreeAtoms, Is.EqualTo(900));
        Assert.That(a.Species.Sum(s => s.Value.count), Is.EqualTo(a.Molecules));
        Assert.That(a.Loops, Is.EqualTo(a.Bonds - (900 - a.FreeAtoms) + a.Molecules));
    }
}
