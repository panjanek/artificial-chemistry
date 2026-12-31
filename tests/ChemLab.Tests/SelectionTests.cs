using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>The split of a trait's success into selection between cells and inside cells.</summary>
public class SelectionTests
{
    static Cell At(long step, int id, string contents, int mother = 0) => new(step, id, mother, 0, 20, 30, 0, contents, "0");

    static List<Selection.Moment> Follow(params Cell[] cells) => Selection.Follow(cells, "B");

    [Test]
    public void ACellThatLeavesMoreCountsAsSelectionBetweenCells()
    {
        // Both kinds stay pure. Cell 1 grows from 4 to 9 strands, and cell 2 shrinks from 4 to 1.
        var last = Follow(At(0, 1, "EBF x4"), At(0, 2, "EF x4"), At(10, 1, "EBF x9"), At(10, 2, "EF x1"))[^1];
        Assert.That(last.Share, Is.EqualTo(0.9).Within(1e-9));
        Assert.That((last.Between, last.Inside), Is.EqualTo((0.4, 0.0)).Within(1e-9));
    }

    [Test]
    public void AShiftInACellCountsAsSelectionInside()
    {
        // Both cells keep their size, and the short strands spread in each.
        var last = Follow(At(0, 1, "EBF x5 EF x5"), At(0, 2, "EBF x5 EF x5"), At(10, 1, "EF x8 EBF x2"), At(10, 2, "EF x6 EBF x4"))[^1];
        Assert.That((last.Between, last.Inside), Is.EqualTo((0.0, -0.2)).Within(1e-9));
    }

    [Test]
    public void DaughtersCountForTheirMother()
    {
        // Cell 1 divides twice between two looks, so that cell 4 is a granddaughter whose mother was never seen before. Cell 2 dies.
        var last = Follow(At(0, 1, "EBF x4"), At(0, 2, "EF x4"), At(10, 1, "EBF x4"), At(10, 3, "EBF x2", mother: 1), At(10, 4, "EBF x2", mother: 3))[^1];
        Assert.That(last.Share, Is.EqualTo(1));
        Assert.That((last.Between, last.Inside), Is.EqualTo((0.5, 0.0)).Within(1e-9));
    }

    [Test]
    public void BothPartsTogetherAreTheWholeChange()
    {
        var random = new Random(5);
        var cells = new List<Cell>();
        for (int step = 0; step <= 200; step += 10)
            for (int id = 1; id <= 3 + step / 20; id++)
                cells.Add(At(step, id, $"net1:B2S1E2F1#755e x{random.Next(1, 9)} tree:S2E2F1#d8ae x{random.Next(1, 9)}", mother: id <= 3 ? 0 : id - 3));
        var moments = Selection.Follow(cells, "B");
        Assert.That(moments, Has.Count.EqualTo(21));
        foreach (var m in moments) Assert.That(m.Share - moments[0].Share, Is.EqualTo(m.Between + m.Inside).Within(1e-9));
        Assert.That(moments.Max(m => Math.Abs(m.Between)), Is.GreaterThan(0.01));
    }

    [Test]
    public void OnlyTheElementItselfCounts()
    {
        Assert.That(Follow(At(0, 1, "EBaF x3 ring:AAB x1 net1:Ba2E1#00bb x1"))[0], Is.EqualTo(new Selection.Moment(0, 1, 4, 0, 0)));
        Assert.That(Selection.Follow([At(0, 1, "E-Ba-F x3 tree:B2#1a x1")], "Ba")[0].With, Is.EqualTo(3));
    }

    [Test]
    public void EmptyCellsAndTheEndOfAllCellsDoNoHarm()
    {
        var moments = Follow(At(0, 1, ""), At(10, 1, "EBF x2"), At(10, 2, ""), At(20, 1, ""), At(20, 2, ""), At(30, 3, "EF x5"));
        Assert.That(moments.Select(m => m.Step), Is.EqualTo(new[] { 10 }));
        Assert.That(Selection.Of(Follow(), "B"), Is.Null);
    }

    [Test]
    public void ARunReportsTheTraitOfItsRecipe()
    {
        string folder = Path.Combine(Path.GetTempPath(), "chemlab-selection-" + Guid.NewGuid().ToString("N"));
        const string text = """
            { "steps": 200, "space": { "dim": 2, "size": [60, 30] }, "elements": { "M": { "count": 0 }, "A": { "count": 0 }, "B": { "count": 0 } },
              "molecules": [ { "ring": "M1", "size": 40, "inside": [ { "structure": "A1-B1-A1", "count": 1 }, { "structure": "A1-A1", "count": 3 } ] } ],
              "rules": [ "A2 + A2 -> A2 + A2" ], "output": { "metricsEvery": 100, "pictures": 0, "trait": "B" } }
            """;
        try
        {
            var recipe = Recipe.Parse(text);
            var target = RunFolder.Create(folder, recipe, replace: true);
            Assert.That(target.Start(recipe, 1).Selection, Is.EqualTo(new Selection("B", 0.25, 0.25, 0, 0)));
            Assert.That(File.ReadAllLines(target.File("selection.csv")), Is.EqualTo(new[] { "step,with,without,share,between,inside", "0,1,3,0.25,0,0", "100,1,3,0.25,0,0", "200,1,3,0.25,0,0" }));
            // Continued runs count from the beginning.
            target.Resume(recipe, 100, 1);
            Assert.That(File.ReadAllLines(target.File("selection.csv")), Has.Length.EqualTo(5));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        Assert.That(() => Recipe.Parse(text.Replace("\"trait\": \"B\"", "\"trait\": \"C\"")).Validate(), Throws.InstanceOf<RecipeException>().With.Message.Contains("trait"));
    }
}
