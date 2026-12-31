using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>Repeatability, snapshots and the run folder.</summary>
[Parallelizable(ParallelScope.All)]
public class RunTests
{
    string root = "";

    [OneTimeSetUp]
    public void CreateFolder() => root = Directory.CreateTempSubdirectory("chemlab-tests-").FullName;

    [OneTimeTearDown]
    public void DeleteFolder() => Directory.Delete(root, recursive: true);

    [Test]
    public void TheLogListsEveryReaction()
    {
        using var e = new Engine(Recipe.Parse(Everything(2).ToJson(), ["environment.mutation=0"]), 1);
        var log = e.Log = [];
        long before = e.ReactionCount;
        var fired = e.Fired.ToArray();
        var states = Enumerable.Range(0, e.AtomCount).ToDictionary(e.Id, e.StateOf);
        var bonds = Bonds();
        e.Run(80); // before the first flood; mutation is switched off
        Assert.That(log, Has.Count.EqualTo(e.ReactionCount - before).And.Count.GreaterThan(20));
        Assert.That(log.GroupBy(r => r.Rule).Select(g => (g.Key, (long)g.Count())), Is.EquivalentTo(e.Fired.Select((f, i) => (i, f - fired[i])).Where(f => f.Item2 > 0)));
        foreach (var r in log)
        {
            foreach (var (id, _, was, becomes) in r.Atoms)
            {
                Assert.That(states[id], Is.EqualTo(was));
                states[id] = becomes;
            }
            (int, int) Pair((int i, int j) p) => (Math.Min(r.Atoms[p.i].id, r.Atoms[p.j].id), Math.Max(r.Atoms[p.i].id, r.Atoms[p.j].id));
            foreach (var p in r.Before) Assert.That(bonds.Remove(Pair(p)));
            foreach (var p in r.After) Assert.That(bonds.Add(Pair(p)));
        }
        Assert.That(states, Is.EquivalentTo(Enumerable.Range(0, e.AtomCount).ToDictionary(e.Id, e.StateOf)));
        Assert.That(bonds, Is.EquivalentTo(Bonds()));

        HashSet<(int, int)> Bonds() => [.. Enumerable.Range(0, e.AtomCount).SelectMany(i => Enumerable.Range(0, e.BondCount(i)).Select(k => (e.Id(i), e.Id(e.Bond(i, k))))).Where(b => b.Item1 < b.Item2)];
    }

    /// <summary>Uses every feature at once: attraction, soft atoms, stiffness, friction, all kinds of rules, floods and mutation.</summary>
    internal static Recipe Everything(int dim, int seed = 5) => Recipe.Parse($$"""
        {
          "name": "everything", "seed": {{seed}}, "steps": 3000,
          "space": { "dim": {{dim}}, "size": [{{(dim == 2 ? "60, 50" : "15, 14, 16")}}] },
          "physics": { "stiffness": 10, "freeRepulsion": 0.2 },
          "elements": { "A": { "count": 400, "maxBonds": 3 }, "B": { "count": 400, "friction": 5 }, "C": { "count": 300 } },
          "attraction": [ { "between": ["C", "C"], "strength": 0.8, "range": 0.5 } ],
          "molecules": [ { "structure": "A1-B1-C1", "count": 20 }, { "ring": "C2", "size": 12, "inside": ["A1-B1"], "count": 2 } ],
          "rules": [ "x0 + y0 -> x1-y1 @0.05", "x1-y1 -> x0+y0 @0.01", "x1 + y0 -> x2-y1 @0.1", "x1 ^ y1 -> x3-y3 @0.1", "x3 ~ y2 -> x1+y1 @0.1", "x3 -> x1 @0.01",
                     "a:x1-b:y1 + c:A0 -> a:x1-c:A1-b:y1 @0.02", "x1-y1 + z0 -> x0 + y1-z1 @0.02" ],
          "environment": { "mutation": 0.00001, "flood": { "every": 700, "fraction": 0.3 } },
          "output": { "metricsEvery": 500, "snapshotEvery": 1000 }
        }
        """);

    static byte[] State(Engine e)
    {
        using var s = new MemoryStream();
        e.Save(s);
        return s.ToArray();
    }

    static byte[] StateAfter(Recipe recipe, long steps, int threads)
    {
        using var e = new Engine(recipe, threads);
        e.Run(steps);
        return State(e);
    }

    [Test]
    public void ThreadCountDoesNotChangeTheResult([Values(2, 3)] int dim)
    {
        var one = StateAfter(Everything(dim), 1500, 1);
        foreach (int threads in new[] { 2, 5, Environment.ProcessorCount }) Assert.That(StateAfter(Everything(dim), 1500, threads), Is.EqualTo(one), $"{threads} threads");
    }

    [Test]
    public void SeedDecidesTheResult()
    {
        Assert.That(StateAfter(Everything(2), 200, 1), Is.EqualTo(StateAfter(Everything(2), 200, 1)));
        Assert.That(StateAfter(Everything(2, seed: 6), 200, 1), Is.Not.EqualTo(StateAfter(Everything(2), 200, 1)));
    }

    [Test]
    public void ContinuingFromASnapshotEqualsAnUninterruptedRun([Values(2, 3)] int dim)
    {
        using var e = new Engine(Everything(dim), 1);
        foreach (int steps in new[] { 1, 333, 666 }) // includes moments between two renewals of the neighbour lists
        {
            e.Run(steps);
            var snapshot = State(e);
            using var copy = Engine.Load(Everything(dim), new MemoryStream(snapshot), 3);
            Assert.That(State(copy), Is.EqualTo(snapshot), "saved again");
            copy.Run(450);
            using var original = Engine.Load(Everything(dim), new MemoryStream(snapshot), 1);
            e.Run(450);
            original.Run(450);
            Assert.That(State(copy), Is.EqualTo(State(e)), $"after step {e.Step}");
            Assert.That(State(original), Is.EqualTo(State(e)));
        }
    }

    [Test]
    public void SnapshotsOfLargeSystemsSurviveAChangeOfSkinAndThreads()
    {
        var recipe = Recipe.Parse("""{ "space": { "size": [150, 150] }, "physics": { "skin": 1.5 }, "elements": { "A": { "count": 9000 } }, "rules": [ "A0 + A0 -> A0-A0 @0.01" ] }""");
        using var e = new Engine(recipe, 4);
        e.Run(203);
        recipe.Physics.Skin = 0.3f;
        using var copy = Engine.Load(recipe, new MemoryStream(State(e)), 2);
        var (expected, actual) = (e.ComputeForces(), copy.ComputeForces());
        var byId = Enumerable.Range(0, copy.AtomCount).ToDictionary(copy.Id, i => actual[i]);
        for (int i = 0; i < e.AtomCount; i++) Assert.That((byId[e.Id(i)] - expected[i]).Length(), Is.LessThan(0.02));
    }

    [Test]
    public void DamagedSnapshotsAreRefused()
    {
        Assert.Throws<RecipeException>(() => Engine.Load(Everything(2), new MemoryStream("not a snapshot"u8.ToArray())));
        var other = Everything(2);
        other.Elements["D"] = new ElementSettings();
        Assert.Throws<RecipeException>(() => Engine.Load(other, new MemoryStream(StateAfter(Everything(2), 1, 1))));
    }

    static readonly string[] RepeatableFiles = ["recipe.json", "metrics.csv", "species.csv", "family.csv", "cells.csv", "snapshots/step_000000001000.snap", "snapshots/step_000000002000.snap", "snapshots/step_000000003000.snap"];

    static void AssertSameFiles(string a, string b, IEnumerable<string> files)
    {
        foreach (var f in files) Assert.That(File.ReadAllBytes(Path.Combine(b, f)), Is.EqualTo(File.ReadAllBytes(Path.Combine(a, f))), f);
    }

    [Test]
    public void RunsAreRepeatableAndResumable()
    {
        string a = Path.Combine(root, "a"), b = Path.Combine(root, "b"), c = Path.Combine(root, "c");
        var summary = RunFolder.Create(a, Everything(2), false).Start(Everything(2), 1);
        Assert.That(summary.Steps, Is.EqualTo(3000));
        Assert.That(summary.Reactions, Is.GreaterThan(100));
        Assert.That(File.ReadAllLines(Path.Combine(a, "metrics.csv")), Has.Length.EqualTo(1 + 7));
        RunFolder.Create(b, Everything(2), false).Start(Everything(2), 4);
        AssertSameFiles(a, b, RepeatableFiles);

        var shorter = Everything(2);
        shorter.Steps = 1000;
        RunFolder.Create(c, shorter, false).Start(shorter);
        var (folder, recipe) = RunFolder.Open(c);
        folder.Resume(recipe, 2000);
        AssertSameFiles(a, c, RepeatableFiles);
    }

    [Test]
    public void ExistingFilesAreProtected()
    {
        string run = Path.Combine(root, "protected"), other = Path.Combine(root, "other");
        var recipe = Recipe.Parse("""{ "steps": 10, "elements": { "A": { "count": 50 } } }""");
        RunFolder.Create(run, recipe, false).Start(recipe);
        File.WriteAllText(Path.Combine(run, "notes.txt"), "mine");
        Assert.Throws<RecipeException>(() => RunFolder.Create(run, recipe, false));
        RunFolder.Create(run, recipe, true).Start(recipe);
        Assert.That(File.ReadAllText(Path.Combine(run, "notes.txt")), Is.EqualTo("mine"));

        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "thesis.txt"), "important");
        Assert.Throws<RecipeException>(() => RunFolder.Create(other, recipe, true), "not a chemlab folder");
    }

    [Test]
    public void SummaryWarnsAboutUnusedRulesAndStandstill()
    {
        var recipe = Recipe.Parse("""
            { "steps": 4000, "space": { "size": [30, 30] }, "elements": { "A": { "count": 200 }, "B": { "count": 0 } }, "output": { "metricsEvery": 200 },
              "rules": [ "A0 -> A1 @0.2", "B0 + A0 -> B1-A1" ] }
            """);
        var warnings = RunFolder.Create(Path.Combine(root, "warnings"), recipe, false).Start(recipe).Warnings;
        Assert.That(warnings, Has.Some.Contains("B0 + A0").And.Some.Contains("standstill"));
    }
}
