using System.Numerics;
using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>Family record, growth test and sweep.</summary>
[Parallelizable(ParallelScope.All)]
public class ExploreTests
{
    string root = "";

    [OneTimeSetUp]
    public void CreateFolder() => root = Directory.CreateTempSubdirectory("chemlab-tests-").FullName;

    [OneTimeTearDown]
    public void DeleteFolder() => Directory.Delete(root, recursive: true);

    static Recipe Supplied(string name, params string[] changes) => Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, name + ".json"), changes);

    // ---------------------------------------------------------------- family

    [Test]
    public void CopiesOfAStrandFormOneFamily()
    {
        using var e = new Engine(Supplied("07-replicator-proofreading"), 1);
        e.Run(60_000);
        var events = e.Family.TakeEvents();
        Assert.That(events[0], Is.EqualTo(new FamilyEvent(events[0].Step, "start", 1, 0, 0, "EABF")));
        var copies = events.Where(x => x.Event == "copy").ToList();
        Assert.That(copies, Has.Count.GreaterThan(50));
        Assert.That(copies.Select(c => c.Species).Distinct(), Is.EqualTo(new[] { "EABF" }));
        var generation = new Dictionary<int, int> { [1] = 0 };
        foreach (var c in copies)
        {
            Assert.That(c.Generation, Is.EqualTo(generation[c.Parent] + 1));
            generation.Add(c.Id, c.Generation);
        }
        var copied = e.Family.Copied.Single();
        Assert.That((copied.Copies, copied.Generations), Is.EqualTo(((long)copies.Count, generation.Values.Max())));
        // Nothing decays here, so every member of the family is still alive, alone or attached to its copy.
        Assert.That(Enumerable.Range(0, e.AtomCount).Select(e.Family.OwnerOf).Where(o => o > 0).Distinct(), Is.EquivalentTo(generation.Keys));
    }

    [Test]
    public void AssemblyAndDecayAreNotReproduction()
    {
        // Pairs form and fall apart, without anything being built on something else.
        using var e = new Engine(Recipe.Parse("""
            { "elements": { "A": { "count": 300 }, "B": { "count": 300 } }, "space": { "size": [40, 40] }, "rules": [ "A0+B0 -> A1-B1 @0.1", "A1-B1 -> A0+B0 @0.02" ] }
            """), 1);
        e.Run(10_000);
        Assert.That(e.Fired[1], Is.GreaterThan(500));
        Assert.That(e.Family.TakeEvents(), Is.Empty);
        Assert.That(e.Family.Copied, Is.Empty);
    }

    [Test]
    public void StickingTogetherForAWhileIsNotReproduction()
    {
        using var e = new Engine(Recipe.Parse("""
            { "elements": { "A": { }, "B": { } }, "space": { "size": [30, 30] }, "molecules": [ { "structure": "A0-B0-B0-A0", "count": 100 } ],
              "rules": [ "A0+A0 -> A1-A1 @0.1", "A1-A1 -> A0+A0 @0.02" ] }
            """), 1);
        e.Run(20_000);
        Assert.That(e.Fired[1], Is.GreaterThan(200));
        Assert.That(e.Family.TakeEvents(), Is.Empty);
        // Every strand still owns exactly its own four atoms.
        Assert.That(Enumerable.Range(0, e.AtomCount).GroupBy(e.Family.OwnerOf).Select(g => g.Count()), Is.All.EqualTo(4));
    }

    [Test]
    public void AMoleculeThatBreaksInTwoLeavesAFragment()
    {
        using var e = new Engine(Recipe.Parse("""
            { "elements": { "A": { }, "B": { }, "C": { "count": 60 } }, "space": { "size": [12, 12] }, "molecules": [ { "structure": "A1-A1-A1-B1-B1", "count": 1 } ],
              "rules": [ "A1-B1 -> A2+B2", "B2+C0 -> B3-C1", "C1+C0 -> C2-C3", "B3-C2 -> B4+C4" ] }
            """), 1);
        e.Run(4_000);
        var events = e.Family.TakeEvents();
        // The two B are the fragment. C-C is then built on it, which makes it a parent worth listing.
        Assert.That(events.Select(x => (x.Event, x.Id, x.Parent, x.Species)), Is.EqualTo(new[] { ("fragment", 2, 1, "BB"), ("variant", 3, 2, "CC") }));
    }

    /// <summary>Exactly the bonded atoms have an owner, and each owner is found in one molecule only.</summary>
    [Test]
    public void OwnershipStaysConsistent([Values(2, 3)] int dim)
    {
        using var e = new Engine(RunTests.Everything(dim), 1);
        for (int k = 0; k < 40; k++)
        {
            e.Run(100);
            var a = new MoleculeAnalysis(e);
            var homes = new Dictionary<int, int>();
            for (int i = 0; i < e.AtomCount; i++)
            {
                int owner = e.Family.OwnerOf(i);
                Assert.That(owner > 0, Is.EqualTo(e.BondCount(i) > 0));
                if (owner == 0) continue;
                homes.TryAdd(owner, a.MoleculeOf[i]);
                Assert.That(homes[owner], Is.EqualTo(a.MoleculeOf[i]));
            }
            Assert.That(homes.Values.Distinct().Count(), Is.EqualTo(a.Molecules));
        }
        Assert.That(e.Family.TakeEvents(), Has.Count.GreaterThan(20));
    }

    [Test]
    public void SnapshotsOfTheFirstVersionCanBeLoaded()
    {
        using var e = new Engine(RunTests.Everything(2), 1);
        e.Run(500);
        using var stream = new MemoryStream();
        e.Save(stream);
        var old = stream.ToArray();
        Assert.That((char)old[7], Is.EqualTo('2'));
        old[7] = (byte)'1';
        using var copy = Engine.Load(RunTests.Everything(2), new MemoryStream(old), 1);
        for (int i = 0; i < copy.AtomCount; i++) Assert.That(copy.Family.OwnerOf(i) > 0, Is.EqualTo(copy.BondCount(i) > 0));
        copy.Run(100);
        e.Run(100);
        Assert.That(copy.ReactionCount, Is.EqualTo(e.ReactionCount));
    }

    [Test]
    public void FamilyTreeShowsLifetimes()
    {
        FamilyEvent[] events = [new(0, "start", 1, 0, 0, "AB"), new(500, "copy", 2, 1, 1, "AB"), new(750, "end", 1, 0, 0, "AB")];
        var picture = FamilyTree.Draw(events, 1000);
        // One row per molecule: how far do the lines reach?
        var rows = Enumerable.Range(60, picture.Height - 100).Select(y => Enumerable.Range(0, picture.Width).Where(x => picture.Pixels[(y * picture.Width + x) * 3] is not 16).ToList())
            .Where(r => r.Count > 10).Select(r => (from: r[0] / 100, to: r[^1] / 100)).Distinct().ToList();
        Assert.That(rows, Is.EqualTo(new[] { (0, 11), (7, 15) }));
        Assert.That(FamilyTree.Draw([], 1000).Width, Is.GreaterThan(0));
    }

    // ---------------------------------------------------------------- growth

    static GrowthResult Test(Recipe recipe, string molecule, long runSteps, long testSteps)
    {
        using var e = new Engine(recipe, 1);
        e.Run(runSteps);
        var specimen = Specimen.MostCommon(e, new MoleculeAnalysis(e), molecule)!;
        return GrowthTest.Run(recipe, [specimen], 3, testSteps, 4, 3)[0];
    }

    [Test]
    public void AReplicatorCopiesItself()
    {
        var recipe = Supplied("07-replicator-proofreading");
        using var e = new Engine(recipe, 1);
        e.Run(60_000);
        Assert.That(GrowthTest.Candidates(e, new MoleculeAnalysis(e), 4)[0], Is.EqualTo("EABF"), "found without naming it");
        var r = Test(recipe, "EABF", 60_000, 100_000);
        Assert.That((r.Verdict, r.CopiesItself, r.Form), Is.EqualTo(("copies itself", true, "E8-A1-B1-F1")));
        Assert.That(r.Trials.Select(t => t.Control), Is.All.Zero);
        Assert.That(r.Trials.Select(t => t.Generations), Is.All.GreaterThanOrEqualTo(3));
    }

    [Test]
    public void AHalfBuiltCopyIsRecognisedAsAStage()
    {
        // Strands that have copied only their first atom.
        var r = Test(Supplied("07-replicator-proofreading"), "EEABF", 40_000, 60_000);
        Assert.That((r.Verdict, r.CopiesItself), Is.EqualTo(("is a stage in the copying of EABF", false)));
    }

    [Test]
    public void WhatFormsAnywayDoesNotCopyItself()
    {
        var r = Test(Recipe.Parse("""{ "elements": { "A": { "count": 300 } }, "space": { "size": [40, 40] }, "rules": [ "A0+A0 -> A1-A1 @0.001" ] }"""), "AA", 5000, 50_000);
        Assert.That((r.Verdict, r.CopiesItself), Is.EqualTo(("forms by itself", false)));
    }

    [Test]
    public void AnInertMoleculeDoesNotMultiply()
    {
        var r = Test(Recipe.Parse("""{ "elements": { "A": { "count": 300 } }, "space": { "size": [40, 40] }, "molecules": [ { "structure": "A1-A1-A1", "count": 5 } ] }"""), "AAA", 10, 5000);
        Assert.That((r.Verdict, r.CopiesItself), Is.EqualTo(("does not multiply", false)));
        Assert.That(r.Trials.Select(t => (t.Placed, t.Seeded)), Is.All.EqualTo((4, 4)));
    }

    /// <summary>GG needs a bite of BB for each copy of itself. A single G can bite, but does nothing with it.</summary>
    static readonly Recipe Eaters = Recipe.Parse("""
        { "elements": { "G": { "count": 200 }, "B": { } }, "space": { "size": [30, 30] }, "molecules": [ { "structure": "G1-G1", "count": 5 }, { "structure": "B1-B1", "count": 100 } ],
          "rules": [ "G1+B1 -> G2+B4", "B4-B* -> B0+B0", "G2-G1 -> G3-G4", "G3+G0 -> G5-G6", "G6+G0 -> G7-G1", "G5-G7 -> G8+G1", "G8-G4 -> G1-G1" ] }
        """);

    [Test]
    public void AMoleculeThatLivesOnOthersIsTestedTogetherWithThem()
    {
        using var e = new Engine(Eaters, 1);
        var analysis = new MoleculeAnalysis(e);
        Specimen Find(string name) => Specimen.MostCommon(e, analysis, name)!;
        List<GrowthResult> Run(List<Companion>? company, List<Companion>? copied) => GrowthTest.Run(Eaters, [Find("GG"), Find("BB")], 3, 20_000, 4, 6, company, copied);
        List<Companion> both = [new(Find("GG"), 5), new(Find("BB"), 100)];

        Assert.That(Run(null, null).Select(r => (r.Verdict, r.Company)), Is.All.EqualTo(("does not multiply", "")));
        var found = Run(null, both);
        // 100 BB are all matter of that kind, so only half of them are placed.
        Assert.That((found[0].Verdict, found[0].CopiesItself, found[0].Company), Is.EqualTo(("copies itself, but only together with BB", true, "BB x50")));
        Assert.That(found[1].Verdict, Is.EqualTo("does not multiply, alone or together with GG"));
        Assert.That(Run(null, [both[1]]).Select(r => r.Verdict), Is.All.EqualTo("does not multiply"), "GG was not copied in the run, so there is no reason for another attempt");

        var asked = Run([both[1] with { Count = 40 }], null);
        Assert.That((asked[0].Verdict, asked[0].Company), Is.EqualTo(("copies itself, together with BB", "BB x40")));
        Assert.That(Assert.Throws<RecipeException>(() => Run([both[1] with { Count = 101 }], null))!.Message, Does.Contain("enough B"));
    }

    [Test]
    public void CompanionsAreInTheSoupWithoutTheMoleculeAsWell()
    {
        // BB makes GG, so GG appears in both.
        var recipe = Recipe.Parse("""
            { "elements": { "G": { "count": 200 }, "B": { } }, "space": { "size": [30, 30] }, "molecules": [ { "structure": "G1-G1", "count": 5 }, { "structure": "B1-B1", "count": 20 } ],
              "rules": [ "G0+B1 -> G2+B1 @0.01", "G2+G0 -> G1-G1" ] }
            """);
        using var e = new Engine(recipe, 1);
        var analysis = new MoleculeAnalysis(e);
        var result = GrowthTest.Run(recipe, [Specimen.MostCommon(e, analysis, "GG")!], 3, 20_000, 4, 3, null, [new(Specimen.MostCommon(e, analysis, "BB")!, 20), new(Specimen.MostCommon(e, analysis, "GG")!, 5)]);
        Assert.That((result[0].Verdict, result[0].CopiesItself), Is.EqualTo(("forms by itself where BB is present", false)));
    }

    [Test]
    public void TheSoupHasTheSameMatter()
    {
        var recipe = RunTests.Everything(2);
        var soup = GrowthTest.Soup(recipe);
        Assert.That(soup.Elements.Values.Select(x => x.Count), Is.EqualTo(new[] { 400 + 20 + 2, 400 + 20 + 2, 300 + 20 + 24 }));
        Assert.That((soup.Molecules.Sum(m => m.Count), soup.Environment.Flood, recipe.Molecules.Sum(m => m.Count)), Is.EqualTo((0, (FloodSettings?)null, 22)));
    }

    [Test]
    public void SpecimensKeepTheirShape([Values(2, 3)] int dim)
    {
        var recipe = RunTests.Everything(dim);
        using var e = new Engine(recipe, 1);
        e.Run(300);
        var a = new MoleculeAnalysis(e);
        var members = Enumerable.Range(0, e.AtomCount).Where(i => e.BondCount(i) > 0).GroupBy(i => a.MoleculeOf[i]).First(m => m.Count() is > 4 and < 20).ToList();
        var specimen = Specimen.Take(e, members);
        using var other = new Engine(GrowthTest.Soup(recipe), 1, [specimen]);
        var b = new MoleculeAnalysis(other);
        Assert.That((b.Molecules, b.Species.Single().Key), Is.EqualTo((1, a.NameOf(members[0]))));
        Assert.That(b.Bonds, Is.EqualTo(specimen.Bonds.Length));
        foreach (var (i, j) in specimen.Bonds) // starting positions are relaxed, so lengths change a little
            Assert.That((specimen.Positions[i] - specimen.Positions[j]).Length(), Is.InRange(0.5, 1.6));
        Assert.That(specimen.Positions.Aggregate(Vector3.Zero, (s, p) => s + p).Length(), Is.LessThan(0.001));
    }

    // ---------------------------------------------------------------- sweep

    static string[] Labels(params string[] variations) => [.. Sweep.Grid(variations).Select(v => v.Label)];

    [Test]
    public void VariationsAreCombined()
    {
        Assert.That(Labels(), Is.EqualTo(new[] { "unchanged" }));
        Assert.That(Labels("physics.temperature=0.8..1.4:3"), Is.EqualTo(new[] { "temperature=0.8", "temperature=1.1", "temperature=1.4" }));
        Assert.That(Labels("environment.mutation=0.0001..0.01:3log"), Is.EqualTo(new[] { "mutation=0.0001", "mutation=0.001", "mutation=0.01" }));
        Assert.That(Labels("space.size=[20, 30],[40,40]"), Is.EqualTo(new[] { "size=[20, 30]", "size=[40,40]" }));
        Assert.That(Labels("elements.A.count=1,2", "rules.0=A0 -> A1,A0 -> A2"), Is.EqualTo(new[] { "A.count=1 rules.0=A0 -> A1", "A.count=1 rules.0=A0 -> A2", "A.count=2 rules.0=A0 -> A1", "A.count=2 rules.0=A0 -> A2" }));
        Assert.That(Sweep.Grid(["physics.temperature=1,2", "steps=5"])[1].Changes, Is.EqualTo(new[] { "physics.temperature=2", "steps=5" }));
        Assert.That(Labels("rules.0=A{1,2} -> A0,off"), Is.EqualTo(new[] { "rules.0=A{1,2} -> A0", "rules.0=off" }));
    }

    [Test]
    public void EntriesCanChangeTogether()
    {
        var grid = Sweep.Grid(["elements.A.count=1..3:3; elements.B.count=9,8,7", "rules.+=off,A0 -> A1"]);
        Assert.That(grid.Select(v => v.Label), Is.EqualTo(new[]
        {
            "A.count=1 B.count=9 rules.+=off", "A.count=1 B.count=9 rules.+=A0 -> A1", "A.count=2 B.count=8 rules.+=off",
            "A.count=2 B.count=8 rules.+=A0 -> A1", "A.count=3 B.count=7 rules.+=off", "A.count=3 B.count=7 rules.+=A0 -> A1",
        }));
        Assert.That(grid[3].Changes, Is.EqualTo(new[] { "elements.A.count=2", "elements.B.count=8", "rules.+=A0 -> A1" }));
    }

    [Test]
    public void VariantsCanBeWrittenByHand()
    {
        var v = Sweep.Named("no meal: rules.1=a:A1-b:A1 + c:B0 -> a:A1-c:B1-b:A1; elements.A.count=5");
        Assert.That((v.Label, v.Changes), Is.EqualTo(("no meal", new[] { "rules.1=a:A1-b:A1 + c:B0 -> a:A1-c:B1-b:A1", "elements.A.count=5" })));
        foreach (string wrong in new[] { "steps=5", "no change", "x: steps", ": steps=5", "x: steps=5;" })
            Assert.That(Assert.Throws<RecipeException>(() => Sweep.Named(wrong))!.Message, Does.Contain("path=value"), wrong);
        // Switching a rule off is the same as leaving it out.
        string[] rows = [.. new[] { Sweep.Named("off: rules.1=off"), new Variant("out", [], WithoutRule: 1) }.Select(x => new RuleSet(x.Build(Pairs, 1)).Rules.Single().Text)];
        Assert.That(rows, Is.All.EqualTo("A0+A0 -> A1-A1 @0.1"));
    }

    [TestCase("physics.temperature", "path=value")]
    [TestCase("physics.temperature=", "path=value")]
    [TestCase("physics.temperature=1,,2", "cannot read")]
    [TestCase("physics.temperature=1..x:3", "not a number")]
    [TestCase("physics.temperature=1..2:1", "between 2 and")]
    [TestCase("physics.temperature=0..2:3log", "above 0")]
    [TestCase("physics.temperature=1,2;steps=1,2,3", "equally many values, not 2 and 3")]
    [TestCase("physics.temperature=1,2;", "path=value")]
    public void VariationMistakesAreReported(string variation, string expected) =>
        Assert.That(Assert.Throws<RecipeException>(() => Sweep.Grid([variation]))!.Message, Does.Contain(expected));

    const string Pairs = """
        { "name": "pairs", "steps": 2000, "elements": { "A": { "count": 200 }, "B": { "count": 100 } }, "space": { "size": [30, 30] },
          "molecules": [ { "structure": "B1-B1", "count": 3 } ], "rules": [ "A0+A0 -> A1-A1 @0.1", "B1 -> B2 @0.001" ] }
        """;

    [Test]
    public void ControlsShowWhatEachRuleDoes()
    {
        string folder = Path.Combine(root, "controls");
        var variants = Sweep.Grid([]).Concat(Sweep.Controls(Recipe.Parse(Pairs))).ToList();
        Assert.That(variants.Select(v => v.Label), Is.EqualTo(new[] { "unchanged", "without rule 1: A0+A0 -> A1-A1 @0.1", "without rule 2: B1 -> B2 @0.001", "without starting molecules" }));
        var seen = new System.Collections.Concurrent.ConcurrentBag<(int, int, long)>();
        var runs = Sweep.Run(Pairs, variants, 3, folder, false, 4, atEnd: (v, s, e) => seen.Add((v, s, e.Step)));
        Assert.That(runs.Select(r => (r.VariantNumber, r.Seed)), Is.EqualTo(Enumerable.Range(1, 4).SelectMany(v => Enumerable.Range(1, 3).Select(s => (v, s)))));
        Assert.That(seen.Select(s => s.Item3), Is.EqualTo(Enumerable.Repeat(2000L, 12)));
        Assert.That(runs.Where(r => r.VariantNumber == 2).Select(r => r.Summary!.Molecules), Is.All.EqualTo(3));
        Assert.That(runs.Where(r => r.VariantNumber == 4).Select(r => r.Summary!.MostCommon.Count(m => m.Species == "BB")), Is.All.Zero);

        var groups = runs.GroupBy(r => r.VariantNumber).ToList();
        Func<SweepRun, double> molecules = r => r.Summary!.Molecules;
        Assert.That(Sweep.Differs(groups[1], groups[0], molecules), Is.True);
        Assert.That(Sweep.Differs(groups[0], groups[0], molecules), Is.False);
        Assert.That(new[] { 3, 4, 5 }.Select(Sweep.ChanceOfDifference), Is.EqualTo(new[] { 10, 35, 126 }));
        Assert.That(Sweep.Differs(groups[1].Take(2), groups[0].Take(2), molecules), Is.False, "two runs prove nothing");

        // Each run is an ordinary run folder, and does not depend on how many run at the same time.
        string single = Path.Combine(root, "single");
        var recipe = Recipe.Parse(Pairs, ["seed=2"]);
        RunFolder.Create(single, recipe, false).Start(recipe, 1);
        Assert.That(File.ReadAllText(Path.Combine(folder, "v01-s2", "metrics.csv")), Is.EqualTo(File.ReadAllText(Path.Combine(single, "metrics.csv"))));

        var table = Sweep.RunTable(runs).TrimEnd().Split('\n');
        Assert.That(table, Has.Length.EqualTo(13));
        Assert.That(table[1], Does.StartWith("1,unchanged,1,v01-s1,"));
        Assert.That(Sweep.VariantTable(runs).TrimEnd().Split('\n'), Has.Length.EqualTo(5));
    }

    [TestCase("EBF", "EBF", true)]
    [TestCase("EBF", "EBBF", false)]
    [TestCase("E*F", "EF", true)]
    [TestCase("E*F", "EABF", true)]
    [TestCase("E*F", "net1:B2E2F1#a7f6", false)]
    [TestCase("E?F", "EBF", true)]
    [TestCase("E?F", "EBBF", false)]
    [TestCase("Na-?-*Cl", "Na-B-Fe-Cl", true)]
    [TestCase("ring:A*", "ring:AAB", true)]
    [TestCase("net1:B2E2F1#a7f6", "net1:B2E2F1#a7f6", true)]
    public void PatternsMatchNames(string pattern, string name, bool fits) => Assert.That(Track.Pattern(pattern).IsMatch(name), Is.EqualTo(fits));

    [Test]
    public void TracksTellWhatBecameOfAMolecule()
    {
        static Track Of(params int[] counts) => new("X", counts.Select((c, k) => (100L * k, c)).ToList());
        var dying = Of(0, 0, 8, 9, 4, 1, 0, 0, 0, 0, 0);
        Assert.That((dying.First, dying.Alive, dying.Gone, dying.Lowest, dying.Highest), Is.EqualTo(((long?)200, false, (long?)500, 0, 1)));
        Assert.That(dying.Mean, Is.EqualTo(1.0 / 6));
        Assert.That((Of(0, 0, 0).First, Of(0, 0, 0).Gone, Of(0, 0, 0).Alive), Is.EqualTo(((long?)null, (long?)null, false)));
        Assert.That(Of(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0).Alive, Is.True, "hidden for a moment, but not gone");
    }

    [Test]
    public void SweepsTrackMolecules()
    {
        string folder = Path.Combine(root, "tracks");
        var runs = Sweep.Run(Pairs, Sweep.Grid(["rules.0=A0+A0 -> A1-A1 @0.1,off", "output.metricsEvery=500"]), 2, folder, false, 4, track: ["AA", "?B", "QQ"]);
        Assert.That(runs[0].Tracks.Select(t => t.Counts.Select(c => c.step)), Is.All.EqualTo(new long[] { 0, 500, 1000, 1500, 2000 }));
        Assert.That(runs[0].Tracks[0].Counts[^1].count, Is.EqualTo(runs[0].Summary!.MostCommon.Single(m => m.Species == "AA").Count));
        Assert.That(runs[0].Tracks[1].Mean, Is.EqualTo(3));
        Assert.That(runs[0].Tracks[2].First, Is.Null);
        Assert.That(runs[2].Tracks[0].Highest, Is.Zero, "without the rule for pairs");

        var table = Sweep.TrackTable(runs).TrimEnd().Split('\n');
        Assert.That((table.Length, table[0], table[1]), Is.EqualTo((1 + 4 * 5, "variant,seed,step,AA,?B,QQ", "1,1,0,0,3,0")));
        foreach (string text in new[] { Sweep.RunTable(runs), Sweep.VariantTable(runs) })
            Assert.That(text.TrimEnd().Split('\n').Select(l => l.Split(',').Length).Distinct().Count(), Is.EqualTo(1), "every line has all columns");
        Assert.That(Sweep.VariantTable(runs).Split('\n')[0], Does.EndWith("runsWithAA,runsWith?B,runsWithQQ"));
    }

    [Test]
    public void AFailedRunDoesNotStopTheSweep()
    {
        var runs = Sweep.Run(Pairs, Sweep.Grid(["elements.A.count=10,2000000000"]), 1, Path.Combine(root, "failed"), false, 2, track: ["AA"]);
        Assert.That(runs[0].Error, Is.Null);
        Assert.That(runs[1].Error, Is.Not.Null.And.Not.Empty);
        Assert.That(Sweep.RunTable(runs) + Sweep.VariantTable(runs), Does.Contain(runs[1].Variant.Label));
        var columns = Sweep.RunTable(runs).TrimEnd().Split('\n').Select(l => System.Text.RegularExpressions.Regex.Replace(l, "\"[^\"]*\"", "").Split(',').Length).ToList();
        Assert.That(columns, Is.All.EqualTo(columns[0]), "a failed run leaves its cells empty");
        Assert.Throws<RecipeException>(() => Sweep.Run(Pairs, Sweep.Grid(["physics.temprature=1"]), 1, Path.Combine(root, "wrong"), false, 1), "mistakes are found before anything runs");
        Assert.That(Directory.Exists(Path.Combine(root, "wrong")), Is.False);
        Assert.That(Assert.Throws<RecipeException>(() => Sweep.Check(Pairs, Sweep.Grid(["rules.0=A0 -> A1,A0 -> Q1"])))!.Message, Does.StartWith("rules.0=A0 -> Q1:"));
    }

    [Test]
    public void ASweepFindsTheReplicator()
    {
        string recipe = Supplied("07-replicator-proofreading", "steps=40000").ToJson();
        var runs = Sweep.Run(recipe, [new Variant("unchanged", []), new Variant("without rule 1", [], WithoutRule: 0)], 1, Path.Combine(root, "replicator"), false, 2);
        Assert.That(runs.Select(r => r.Replicator), Is.EqualTo(new[] { "EABF", "" }));
    }

    [Test]
    public void AReplicatorThatIsBusyAtTheEndIsFoundAtItsBirth()
    {
        var recipe = Supplied("07-replicator-proofreading", "output.pictures=0", "steps=100000");
        string path = Path.Combine(root, "busy");
        var folder = RunFolder.Create(path, recipe, false);
        folder.Start(recipe, 1);
        long birth = folder.ReadFamily().First(e => e.Event == "copy").Step;
        // Find a moment after the first birth at which no finished strand exists.
        foreach (var engine in folder.Replay(recipe, [.. Enumerable.Range(1, 200).Select(k => birth + 5 * k)], 1))
        {
            var analysis = new MoleculeAnalysis(engine);
            if (analysis.Species.ContainsKey("EABF")) continue;
            Assert.That(folder.FindSpecimen(recipe, engine, analysis, "EABF")?.Name, Is.EqualTo("EABF"));
            Assert.That(folder.FindSpecimen(recipe, engine, analysis, "EAAAF"), Is.Null);
            return;
        }
        Assert.Fail("there was always a finished strand");
    }

    [Test]
    public void DeletingARunSparesOtherFiles()
    {
        var recipe = Recipe.Parse(Pairs, ["steps=10"]);
        string a = Path.Combine(root, "delete-a"), b = Path.Combine(root, "delete-b"), c = Path.Combine(root, "delete-c");
        foreach (string f in new[] { a, b }) RunFolder.Create(f, recipe, false).Start(recipe, 1);
        File.WriteAllText(Path.Combine(b, "notes.txt"), "mine");
        Directory.CreateDirectory(c);
        File.WriteAllText(Path.Combine(c, "summary.json"), "not from chemlab");
        foreach (string f in new[] { a, b, c }) RunFolder.Delete(f);
        Assert.That(Directory.Exists(a), Is.False);
        Assert.That(Directory.EnumerateFileSystemEntries(b).Select(Path.GetFileName), Is.EqualTo(new[] { "notes.txt" }));
        Assert.That(File.Exists(Path.Combine(c, "summary.json")), Is.True, "without a recipe.json it is no run");
    }
}
