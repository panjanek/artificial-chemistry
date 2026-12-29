using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>The supplied recipes must keep producing the behaviour described in research/REPORT.md.</summary>
[Parallelizable(ParallelScope.All)]
public class ChemistryTests
{
    static MoleculeAnalysis Run(string recipe, long steps, params string[] changes)
    {
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, recipe + ".json"), changes), 1);
        e.Run(steps);
        return new MoleculeAnalysis(e);
    }

    [Test]
    public void CatalystsGrowChainsWithoutLoops()
    {
        var a = Run("01-catalytic-chain", 150_000);
        Assert.That(a.Molecules, Is.EqualTo(6), "one chain per catalyst");
        Assert.That(a.FreeAtoms, Is.LessThan(300));
        Assert.That(a.Loops, Is.LessThanOrEqualTo(6), "at most the triangle at each growing end");
    }

    [Test]
    public void OneElementFormsLongChainsAndRings()
    {
        var a = Run("02-living-polymer", 100_000);
        Assert.That(a.FreeAtoms, Is.LessThan(15));
        Assert.That(a.Rings, Is.InRange(15, 70));
        Assert.That(a.Largest, Is.GreaterThan(100));
    }

    [Test]
    public void JunctionsFormOneLargeNetwork()
    {
        var a = Run("03-branching-gel", 150_000);
        Assert.That(a.Largest, Is.GreaterThan(600));
        Assert.That(a.Loops, Is.GreaterThan(100));
    }

    [Test]
    public void ReplicatorCopiesItselfAccurately([Values(1, 2)] int seed)
    {
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "07-replicator-proofreading.json"), [$"seed={seed}"]), 1);
        e.Run(150_000);
        var a = new MoleculeAnalysis(e);
        Assert.That(a.Species.GetValueOrDefault("EABF").count, Is.GreaterThan(200), "from one strand");
        // Strands still attached to a half-built copy have atoms in other states. Finished ones rest in E8 and x1.
        var finished = Enumerable.Range(0, e.AtomCount).Where(i => e.BondCount(i) > 0).GroupBy(i => a.MoleculeOf[i])
            .Where(m => m.All(i => e.StateOf(i) == (e.Rules.Elements[e.ElementOf(i)] == "E" ? 8 : 1))).ToList();
        int wrong = finished.Count(m => string.Concat(m.Select(i => e.Rules.Elements[e.ElementOf(i)]).Order()) != "ABEF");
        Assert.That(wrong, Is.LessThanOrEqualTo(finished.Count / 50), "miscopied strands");
    }

    [Test]
    public void MembranesThatGrowByInsertionStayClosed([Values(1, 2)] int seed)
    {
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "10b-cell-insertion.json"), [$"seed={seed}"]), 1);
        e.Run(100_000);
        var membrane = Enumerable.Range(0, e.AtomCount).Where(i => e.Rules.Elements[e.ElementOf(i)] == "M" && e.BondCount(i) > 0).ToList();
        Assert.That(membrane, Has.Count.GreaterThan(250), "from 200");
        Assert.That(membrane.Select(e.BondCount), Is.All.EqualTo(2), "no loose ends and no branches");
        var a = new MoleculeAnalysis(e);
        Assert.That(membrane.GroupBy(i => a.MoleculeOf[i]).Count(), Is.EqualTo(4));
    }

    [Test]
    public void ReplicatorAlsoWorksIn3D()
    {
        var a = Run("06-replicator-local", 50_000, "space.dim=3", "space.size=[20, 20, 20]");
        Assert.That(a.Species.GetValueOrDefault("EABF").count, Is.GreaterThan(200));
    }
}
