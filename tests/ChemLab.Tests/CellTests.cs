using System.Numerics;
using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>Closed compartments, cells over time, and the rules by which they divide.</summary>
[Parallelizable(ParallelScope.All)]
public class CellTests
{
    /// <summary>A picture made of atoms: corners, their elements and states, and bonds between them.</summary>
    sealed class Drawing
    {
        readonly List<Vector3> at = [];
        readonly List<(int element, int state)> atoms = [];
        readonly List<(int, int)> bonds = [];

        public int Atom(int element, int state, float x, float y)
        {
            at.Add(new(x, y, 0));
            atoms.Add((element, state));
            return at.Count - 1;
        }

        public Drawing Bond(int i, int j)
        {
            bonds.Add((i, j));
            return this;
        }

        public Drawing Cut(int i, int j)
        {
            Assert.That(bonds.Remove((i, j)));
            return this;
        }

        /// <summary>A ring of the first element with sides of length 1. Its atoms are numbered in order.</summary>
        public Drawing Ring(int size, float x = 0, float y = 0)
        {
            int first = at.Count;
            float radius = 0.5f / MathF.Sin(MathF.PI / size);
            for (int k = 0; k < size; k++) Atom(0, 1, x + radius * MathF.Cos(MathF.Tau * k / size), y + radius * MathF.Sin(MathF.Tau * k / size));
            for (int k = 0; k < size; k++) Bond(first + k, first + (k + 1) % size);
            return this;
        }

        public Drawing Pair(int elementA, int elementB, float x, float y) => Bond(Atom(elementA, 1, x - 0.5f, y), Atom(elementB, 1, x + 0.5f, y));

        /// <summary>Puts two atoms into state 2.</summary>
        public Drawing Touching(int i, int j)
        {
            foreach (int k in new[] { i, j }) atoms[k] = (atoms[k].element, 2);
            return this;
        }

        public Engine Place(Recipe recipe)
        {
            var centre = at.Aggregate(Vector3.Zero, (a, p) => a + p) / at.Count;
            return new Engine(recipe, 1, [new Specimen("", "", [.. atoms.Select(a => a.element)], [.. atoms.Select(a => a.state)], [.. at.Select(p => p - centre)], [.. bonds])]);
        }

        public (List<Compartment> compartments, CellRecord cells) Look(int seed = 1, int box = 40)
        {
            using var e = Place(Recipe.Parse($$"""{ "seed": {{seed}}, "space": { "size": [{{box}}, {{box}}] }, "elements": { "M": { "maxBonds": 4, "state": 1 }, "A": { } } }"""));
            var analysis = new MoleculeAnalysis(e);
            var cells = new CellRecord();
            cells.Update(e, analysis);
            return (Compartments.Find(e, analysis), cells);
        }
    }

    static double AreaOf(int sides) => sides / (4 * Math.Tan(Math.PI / sides));

    [Test]
    public void AClosedRingIsACell([Range(1, 12)] int seed)
    {
        // The box is only a little wider than the ring, which therefore crosses its edges for most seeds.
        var (found, cells) = new Drawing().Ring(24).Pair(1, 1, 0, 1).Pair(1, 1, 0, -1).Look(seed, box: 12);
        var c = found.Single();
        Assert.That((c.Wall.Length, c.In, c.Molecules), Is.EqualTo((24, -1, 2)));
        Assert.That(c.Area, Is.EqualTo(AreaOf(24)).Within(0.01));
        Assert.That(cells.Cells.Single(), Is.EqualTo(new Cell(0, 1, 0, 0, 24, Math.Round(AreaOf(24), 1), 2, "AA x2", "0")));
    }

    [Test]
    public void ATornRingIsNoCell() => Assert.That(new Drawing().Ring(24).Cut(5, 6).Pair(1, 1, 0, 0).Look().compartments, Is.Empty);

    [Test]
    public void MoleculesOutsideAreNotCounted() => Assert.That(new Drawing().Ring(24).Pair(1, 1, 7, 0).Look().compartments.Single().Molecules, Is.Zero);

    [Test]
    public void SmallLoopsAreNoCells() => Assert.That(new Drawing().Ring(Compartments.SmallestWall - 1).Look().compartments, Is.Empty);

    /// <summary>The chain gets the first numbers, or the last ones, because the way around the wall starts at the first atom.</summary>
    [Test]
    public void AChainThatHangsOnTheWallIsNoPartOfIt([Values] bool first, [Values(1, 5)] int length)
    {
        var drawing = new Drawing();
        float X(int k) => 0.5f / MathF.Sin(MathF.PI / 24) - 1 - k; // from the wall inwards
        if (first) for (int k = 0; k < length; k++) drawing.Atom(1, 1, X(k), 0);
        drawing.Ring(24);
        if (!first) for (int k = 0; k < length; k++) drawing.Atom(1, 1, X(k), 0);
        int chain = first ? 0 : 24, ring = first ? length : 0;
        for (int k = 1; k < length; k++) drawing.Bond(chain + k - 1, chain + k);
        var cell = drawing.Bond(chain, ring).Look().compartments.Single();
        Assert.That((cell.Wall.Length, cell.Outline.Length), Is.EqualTo((24, 24)));
        Assert.That(cell.Area, Is.EqualTo(AreaOf(24)).Within(0.01));
    }

    [Test]
    public void APinchedRingIsOneCellWithTwoCompartments()
    {
        var (found, cells) = Pinched(left: true, right: false, atRest: true).Look();
        Assert.That(found.Select(c => (c.Wall.Length, c.Molecules)), Is.EquivalentTo(new[] { (18, 1), (14, 0) }));
        Assert.That(cells.Cells.Single().Wall, Is.EqualTo(32));
        Assert.That(cells.Cells.Single().Area, Is.EqualTo(AreaOf(18) + AreaOf(14)).Within(0.5));
    }

    [Test]
    public void AWallThatLiesAcrossItselfStillClosesOffBothSides()
    {
        // A figure of eight with bonds of length 1, and a strand in either half. No atom is where its two parts cross.
        const int size = 60, fine = 6000;
        var line = Enumerable.Range(0, fine + 1).Select(k => new Vector2(2 * MathF.Sin(MathF.Tau * k / fine), MathF.Sin(2 * MathF.Tau * k / fine))).ToArray();
        float whole = line.Zip(line.Skip(1), Vector2.Distance).Sum(), scale = size / whole, passed = 0;
        var drawing = new Drawing();
        for (int k = 0, at = 0; k < fine; k++, passed += Vector2.Distance(line[k - 1], line[k]))
            if (passed * scale >= at + 0.5f && at < size) (_, at) = (drawing.Atom(0, 1, line[k].X * scale, line[k].Y * scale), at + 1);
        for (int k = 0; k < size; k++) drawing.Bond(k, (k + 1) % size);
        var found = drawing.Pair(1, 1, -8, 0).Pair(1, 1, 8, 0).Look(box: 60);
        Assert.That(found.compartments.Select(c => (c.Wall.Length, c.Molecules)), Is.EqualTo(new[] { (30, 1), (30, 1) }));
        Assert.That(found.compartments.Sum(c => c.Area), Is.EqualTo(16 * scale * scale / 3).Within(2));
        Assert.That(found.cells.Cells, Has.Count.EqualTo(1), "it is one wall");
    }

    [Test]
    public void AnOpenChainThatLiesAcrossItselfIsNoCell()
    {
        var drawing = new Drawing();
        for (int k = 0; k < 40; k++) drawing.Atom(0, 1, 6 * MathF.Cos(MathF.Tau * k / 34) + 0.03f * k, 6 * MathF.Sin(MathF.Tau * k / 34) + 0.05f * k);
        for (int k = 0; k < 39; k++) drawing.Bond(k, k + 1);
        Assert.That(drawing.Look().compartments, Is.Empty);
    }

    /// <summary>A lobe that has become too small to be a cell of its own still belongs to its cell, and connects its other parts.</summary>
    [Test]
    public void ASmallLobeIsPartOfItsCell()
    {
        var (found, cells) = Pinched(left: false, right: false, atRest: true, sides: (18, 8)).Look();
        Assert.That(found.Select(c => c.Wall.Length), Is.EquivalentTo(new[] { 18, 8 }));
        Assert.That(cells.Cells.Single().Wall, Is.EqualTo(26));
    }

    [Test]
    public void CellsCanLieInCells()
    {
        var (found, cells) = new Drawing().Ring(50).Ring(16, 2).Pair(1, 1, 2, 0).Pair(1, 1, -4, 0).Look();
        Assert.That(found, Has.Count.EqualTo(2));
        var outer = cells.Cells.Single(c => c.Wall == 50);
        var inner = cells.Cells.Single(c => c.Wall == 16);
        Assert.That((outer.In, inner.In), Is.EqualTo((0, outer.Id)));
        Assert.That((outer.Molecules, inner.Molecules), Is.EqualTo((1, 1)), "each counts what lies directly in it");
    }

    /// <summary>
    /// Two neighbours stick together for a while. In between they look like a single pinched cell, but it is not a division when
    /// they come apart. The record can be interrupted at any moment.
    /// </summary>
    [Test]
    public void NeighboursThatStickTogetherAreStillTwoCells([Values] bool interrupted)
    {
        var d = new Drawing().Ring(24).Ring(20, 8.1f);
        using var e = d.Touching(0, 34).Place(Recipe.Parse("""
            { "space": { "size": [40, 40] }, "elements": { "M": { "maxBonds": 4 } }, "rules": [ "M2+M2 -> M3-M3", "M3-M3 -> M4+M4 @0.05" ] }
            """));
        var history = new List<Cell>();
        var cells = new CellRecord();
        bool joined = false;
        for (int k = 0; k < 400 && e.Fired[1] == 0; k++)
        {
            history.AddRange(cells.Update(e, new MoleculeAnalysis(e)));
            joined |= new MoleculeAnalysis(e).Molecules == 1;
            Assert.That(cells.Cells.Select(c => (c.Id, c.Mother, c.Wall)), Is.EquivalentTo(new[] { (1, 0, 24), (2, 0, 20) }));
            if (interrupted) cells = CellRecord.Continue(history, e);
            e.Run(5);
        }
        cells.Update(e, new MoleculeAnalysis(e));
        Assert.That((joined, e.Fired[1], cells.Divisions, cells.Cells.Count), Is.EqualTo((true, 1, 0, 2)));
    }

    [Test]
    public void ASmallRingThatSticksToACellIsNoCell()
    {
        using var e = new Drawing().Ring(24).Ring(6, 0.5f / MathF.Sin(MathF.PI / 24) + 2).Touching(0, 27).Place(Recipe.Parse("""
            { "space": { "size": [40, 40] }, "elements": { "M": { "maxBonds": 4 } }, "rules": [ "M2+M2 -> M3-M3" ] }
            """));
        var cells = new CellRecord();
        cells.Update(e, new MoleculeAnalysis(e));
        for (int k = 0; k < 400 && e.Fired[0] == 0; k++) e.Run(5);
        var analysis = new MoleculeAnalysis(e);
        cells.Update(e, analysis);
        Assert.That((analysis.Molecules, Compartments.Find(e, analysis).Count), Is.EqualTo((1, 2)));
        Assert.That((cells.Cells.Single().Id, cells.Cells.Single().Wall), Is.EqualTo((1, 24)));
    }

    /// <summary>Three cells in a triangle stick together and enclose a gap with a molecule in it. The gap is not a cell.</summary>
    [Test]
    public void TheGapBetweenCellsIsNoCell()
    {
        const int size = 48;
        float radius = 0.5f / MathF.Sin(MathF.PI / size), side = 2 * radius + 1;
        // Seen from the middle of the first one, the other two lie at 0 and 60 degrees, so that all three touch at an atom.
        var d = new Drawing().Ring(size).Ring(size, side).Ring(size, side / 2, side * MathF.Sqrt(3) / 2);
        d.Touching(0, size + 24).Touching(8, 2 * size + 32).Touching(size + 16, 2 * size + 40).Pair(1, 1, side / 2, side * MathF.Sqrt(3) / 6);
        using var e = d.Place(Recipe.Parse("""
            { "space": { "size": [60, 60] }, "elements": { "M": { "maxBonds": 4 }, "A": { } }, "rules": [ "M2+M2 -> M3-M3" ] }
            """));
        var cells = new CellRecord();
        for (int k = 0; k < 400 && e.Fired[0] < 3; k++)
        {
            cells.Update(e, new MoleculeAnalysis(e));
            e.Run(5);
        }
        var analysis = new MoleculeAnalysis(e);
        cells.Update(e, analysis);
        Assert.That(Compartments.Find(e, analysis).Select(c => c.Molecules), Is.EquivalentTo(new[] { 0, 0, 0, 1 }));
        Assert.That(cells.Cells.Select(c => (c.Id, c.Mother, c.Wall, c.Molecules)), Is.EquivalentTo(new[] { (1, 0, size, 0), (2, 0, size, 0), (3, 0, size, 0) }));
    }

    /// <summary>
    /// Two rounded parts, joined at the narrow place between them by two bonds side by side, as the rules of recipe 15 make them.
    /// The parts have different sizes, so that it is clear which one is the mother. At rest, no atom is in a joint's state.
    /// </summary>
    static Drawing Pinched(bool left, bool right, bool atRest = false, (int left, int right)? sides = null)
    {
        var d = new Drawing();
        int[] Part(int size, int direction, int joint)
        {
            float apothem = 0.5f / MathF.Tan(MathF.PI / size), radius = 0.5f / MathF.Sin(MathF.PI / size);
            var atoms = Enumerable.Range(0, size).Select(k =>
            {
                float angle = MathF.Tau * (k + 0.5f) / size; // the first and the last one are at the joint
                return d.Atom(0, !atRest && (k == 0 || k == size - 1) ? joint : 1, direction * (0.5f + apothem - radius * MathF.Cos(angle)), radius * MathF.Sin(angle));
            }).ToArray();
            for (int k = 0; k < size; k++) d.Bond(atoms[k], atoms[(k + 1) % size]);
            return atoms;
        }
        var (a, b) = (Part(sides?.left ?? 18, -1, 25), Part(sides?.right ?? 14, 1, 24));
        d.Bond(a[0], b[0]).Bond(a[^1], b[^1]);
        int s = atRest ? 1 : 2; // the recipe's S, or A in a recipe that has nothing else
        if (left) d.Pair(1, s, -2.5f, 0);
        if (right) d.Pair(s, 1, 2.5f, 0);
        return d;
    }

    [TestCase(true, true, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, false, false)]
    public void ACellDividesOnlyWithAGenomeOnBothSides(bool left, bool right, bool divides)
    {
        // The rules of recipe 15 without those that open the joint again. S is what they look for.
        var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "15-dividing-cells.json"),
            ["molecules=[]", "rules.29=off", "rules.30=off", .. "MBSEF".Select(e => $"elements.{e}.count=0")]);
        using var e = Pinched(left, right).Place(recipe);
        var cells = new CellRecord();
        for (int k = 0; k < 60 && cells.Divisions == 0; k++)
        {
            cells.Update(e, new MoleculeAnalysis(e));
            e.Run(500);
        }
        Assert.That((cells.Divisions, cells.Complete), Is.EqualTo(divides ? (1, 1) : (0, 0)));
        if (!divides) return;
        Assert.That(cells.Cells.Select(c => (c.Id, c.Mother, c.Wall, c.Molecules)), Is.EquivalentTo(new[] { (1, 0, 18, 1), (2, 1, 14, 1) }), "the larger part keeps the number");
        var walls = Enumerable.Range(0, e.AtomCount).Where(i => e.ElementOf(i) == 0).ToList();
        Assert.That(walls.Select(e.BondCount), Is.All.EqualTo(2), "both walls are closed and have no joints left");
    }

    [Test]
    public void ADivisionShinesAndTheDaughterLooksLikeHerMotherAtFirst()
    {
        var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "15-dividing-cells.json"),
            ["molecules=[]", "rules.29=off", "rules.30=off", .. "MBSEF".Select(e => $"elements.{e}.count=0")]);
        var record = new List<Cell>();
        long divided;
        using (var e = Pinched(true, true).Place(recipe))
        {
            var cells = new CellRecord();
            for (int after = 0; after < 3; after += cells.Divisions)
            {
                record.AddRange(cells.Update(e, new MoleculeAnalysis(e)));
                if (e.Step > 40_000) Assert.Fail("it has not divided");
                e.Run(500);
            }
            divided = record.First(c => c.Mother > 0).Step;
        }
        const int Each = 10;
        var samples = Motion.Samples([.. Enumerable.Range(0, 200).Select(k => Math.Max(0, divided - 800) + (double)k * Each)]);
        IEnumerable<Engine> Run()
        {
            using var e = Pinched(true, true).Place(recipe);
            foreach (var (step, _) in samples)
            {
                e.Run(step - e.Step);
                yield return e;
            }
        }
        var look = new Look { Fill = [("M", "family")], Outline = [("M", "family")], Smoothness = 0, Record = record, Divisions = 1 };
        var scenes = new Motion(look, recipe).Scenes(Run(), samples).ToList();
        int birth = scenes.FindIndex(s => s.Areas.Select(a => a.cell).Distinct().Count() == 2);
        Assert.That(birth, Is.GreaterThan(10).And.LessThan(100));
        Assert.That(scenes[birth + 9].Halos, Has.Length.EqualTo(2), "mother and daughter");
        var lit = Enumerable.Range(0, scenes.Count).Where(k => scenes[k].Halos.Length > 0).ToList();
        Assert.That(lit[0] - birth, Is.InRange(0, 2), "not before there are two cells, otherwise it would be around both halves and then jump");
        foreach (var (before, after) in scenes.Zip(scenes.Skip(1)))
            foreach (var halo in after.Halos)
                Assert.That(before.Halos.Where(h => Vector3.Distance(h.at, halo.at) < 1).Select(h => h.color.Length()).DefaultIfEmpty(0).Max(), Is.EqualTo(halo.color.Length()).Within(0.3f), "the light does not change suddenly");
        Assert.That(lit[^1] - birth, Is.InRange(30, 75), "for one to two and a half seconds");
        Assert.That(lit, Has.Count.EqualTo(lit[^1] - lit[0] + 1));
        Vector3 Color(int scene, int cell) => scenes[scene].Areas.First(a => a.cell == cell).color;
        Assert.That(Vector3.Distance(Color(birth, 1), Color(birth, 2)), Is.LessThan(0.01f));
        var history = new CellHistory(record);
        foreach (int cell in new[] { 1, 2 }) Assert.That(Vector3.Distance(Color(scenes.Count - 1, cell), history.ColorOf(cell)!.Value), Is.LessThan(0.01f));
        Assert.That(Vector3.Distance(Color(scenes.Count - 1, 1), Color(scenes.Count - 1, 2)), Is.GreaterThan(0.1f));
        Assert.That(new Motion(look with { Divisions = 0 }, recipe).Scenes(Run(), samples).All(s => s.Halos.Length == 0), "only if wanted");
    }

    [Test]
    public void ColoursShowWhoDescendsFromWhom()
    {
        Cell At(long step, int id, int mother) => new(step, id, mother, 0, 50, 1, 3, "EE x3", id.ToString());
        // Cell 4 comes from 1, 5 from 4, and 6 from 2. Number 7 is a mistake of a moment.
        (int id, int mother)[] all = [(1, 0), (2, 0), (3, 0), (4, 1), (5, 4), (6, 2)];
        var history = new CellHistory([.. new long[] { 0, 100, 200, 300, 400, 500 }.SelectMany(s => all.Select(c => At(s, c.id, c.mother))), At(100, 7, 3)]);
        float Apart(int a, int b) => Vector3.Distance(Flat(a), Flat(b));
        Vector3 Flat(int cell) => history.ColorOf(cell)!.Value is var c ? c / c.Length() : default; // the hue, whatever the brightness
        float related = new[] { Apart(1, 4), Apart(4, 5), Apart(2, 6) }.Max(), others = (from a in all from b in all where Founder(a.id) != Founder(b.id) select Apart(a.id, b.id)).Min();
        int Founder(int cell) => history.MotherOf(cell) is > 0 and var mother ? Founder(mother) : cell;
        Assert.That(others, Is.GreaterThan(related));
        Assert.That(history.IsCell(7), Is.False);
        Assert.That(history.ColorOf(7), Is.EqualTo(history.ColorOf(3)));
        Assert.That(history.CanBeNew(4, 0) && history.CanBeNew(4, 90) && !history.CanBeNew(4, 250), "it was there before step 250, so it is not new then");
        // A large family of a single cell has as many different colours as it has cells.
        var large = new CellHistory([.. Enumerable.Range(0, 5).SelectMany(s => Enumerable.Range(1, 30).Select(k => At(s, k, k / 2)))]);
        var colours = Enumerable.Range(1, 30).Select(k => large.ColorOf(k)!.Value).ToArray();
        Assert.That(colours.SelectMany((a, i) => colours.Skip(i + 1).Select(b => Vector3.Distance(a, b))).Min(), Is.GreaterThan(0.03f));
    }

    [Test]
    public void TwoAtomsOfOneCornerDoNotJoin()
    {
        // A wall folded so sharply that its atoms 0 and 3 touch, with an S next to both.
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "15-dividing-cells.json"), ["molecules=[]", .. "MBSEF".Select(x => $"elements.{x}.count=0")]), 1,
            [new Specimen("", "", [0, 0, 0, 0, 2], [1, 1, 1, 1, 1], [new(0, 0, 0), new(0, 1, 0), new(1, 1, 0), new(1, 0, 0), new(0.5f, -0.87f, 0)], [(0, 1), (1, 2), (2, 3)])]);
        e.Run(5);
        Assert.That(e.Fired[16], Is.Zero);
    }

    [Test]
    public void AGenomeGrowsItsCellAndLetsItDivide()
    {
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "15-dividing-cells.json"), ["seed=3"]));
        var cells = new CellRecord();
        for (int k = 0; k < 75 && cells.Divisions == 0; k++)
        {
            cells.Update(e, new MoleculeAnalysis(e));
            e.Run(2000);
        }
        Assert.That((cells.Divisions, cells.Complete), Is.EqualTo((1, 1)));
        Assert.That(cells.Cells.Sum(c => c.Wall), Is.GreaterThan(600), "from 60");
        Assert.That(cells.Cells.Select(c => c.Contents), Is.All.Contains("EBSF"));
    }

    [TestCase("E8-B1-S1-F1", true, true)]
    [TestCase("E8-B1-F1", true, false)]
    [TestCase("E8-S1-F1", false, true)]
    [TestCase(null, false, false)]
    public void EachPartOfTheGenomeHasItsJob(string? genome, bool grows, bool makesThreads)
    {
        var recipe = Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "24-genome-cells.json"), [genome is null ? "molecules.0.inside=[]" : $"molecules.0.inside.0.structure={genome}"]);
        using var e = new Engine(recipe, 1);
        int wall = recipe.Elements.Keys.ToList().IndexOf("M"), block = recipe.Elements.Keys.ToList().IndexOf("Z");
        int Bonded(int element) => Enumerable.Range(0, e.AtomCount).Count(i => e.ElementOf(i) == element && e.BondCount(i) > 0);
        Assert.That(Bonded(wall), Is.EqualTo(50));
        int threads = 0;
        while (e.Step < 24000)
        {
            e.Run(2000);
            threads = Math.Max(threads, Bonded(block));
        }
        Assert.That(Bonded(wall), grows ? Is.GreaterThan(55) : Is.EqualTo(50));
        Assert.That(threads, makesThreads ? Is.GreaterThan(5) : Is.Zero);
    }

    [Test]
    public void TheCellOfTheColonyDividesAndStaysRound()
    {
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "28-colony.json"),
            ["space.size=[80,60]", "seed=1", "elements.M.count=1200", "elements.B.count=580", "elements.S.count=580", "elements.E.count=580", "elements.F.count=580", "elements.W.count=840", "elements.Z.count=1070",
             "molecules=[{\"ring\":\"M1\",\"size\":50,\"at\":[40,30],\"inside\":[{\"structure\":\"E8-B1-S1-F1\",\"count\":10}]},{\"structure\":\"W1\",\"count\":400,\"outside\":true}]"]));
        var cells = new CellRecord();
        cells.Update(e, new MoleculeAnalysis(e));
        while (e.Step < 80_000 && cells.Divisions == 0)
        {
            e.Run(2000);
            cells.Update(e, new MoleculeAnalysis(e));
        }
        Assert.That(cells.Divisions, Is.EqualTo(1));
        Assert.That(cells.Cells.Count(c => c.Molecules > 0), Is.EqualTo(2), "both have a genome");
    }

    [Test]
    public void TheNucleusStaysInItsCell()
    {
        using var e = new Engine(Recipe.Load(Path.Combine(RecipeTests.RecipeFolder, "16-nucleus.json")));
        e.Run(40_000);
        var cells = new CellRecord();
        cells.Update(e, new MoleculeAnalysis(e));
        var outer = cells.Cells.Single(c => c.In == 0);
        var nuclei = cells.Cells.Where(c => c.In == outer.Id).ToList();
        Assert.That(nuclei, Is.Not.Empty);
        Assert.That(outer.Wall, Is.GreaterThan(150), "from 90");
        Assert.That(nuclei.Sum(c => c.Wall), Is.GreaterThan(100), "from 60");
        Assert.That(outer.Molecules, Is.Zero, "all strands are in a nucleus");
        Assert.That(nuclei.Sum(c => c.Molecules), Is.GreaterThan(0));
    }

    [Test]
    public void MoleculesCanBePlacedInRingsInRings()
    {
        var recipe = Recipe.Parse("""
            { "space": { "size": [60, 60] }, "elements": { "M": { "count": 50 }, "K": { }, "A": { } },
              "molecules": [ { "ring": "M1", "size": 80, "count": 2, "inside": [ "A1-A2", { "ring": "K1", "size": 20, "count": 2, "inside": [ { "structure": "A1-A1", "count": 3 } ] } ] } ] }
            """);
        using var e = new Engine(recipe, 1);
        var cells = new CellRecord();
        cells.Update(e, new MoleculeAnalysis(e));
        var outer = cells.Cells.Where(c => c.In == 0).ToList();
        Assert.That(outer.Select(c => (c.Wall, c.Molecules)), Is.EqualTo(new[] { (80, 1), (80, 1) }));
        foreach (var o in outer) Assert.That(cells.Cells.Where(c => c.In == o.Id).Select(c => (c.Wall, c.Contents)), Is.EqualTo(new[] { (20, "AA x3"), (20, "AA x3") }));
    }

    [Test]
    public void RingsAndShellsCanHaveAPlace()
    {
        Vector3[] Middles(string text)
        {
            using var e = new Engine(Recipe.Parse(text), 1);
            var all = Enumerable.Range(0, e.AtomCount).OrderBy(e.Id).Where(i => e.BondCount(i) > 0).Select(e.Position).ToArray();
            return [.. all.Chunk(40).Select(c => c.Aggregate((p, q) => p + q) / c.Length)];
        }
        var rings = Middles("""{ "space": { "size": [60, 40] }, "elements": { "M": { } }, "molecules": [ { "ring": "M1", "size": 40, "at": [20, 12] }, { "ring": "M1", "size": 40, "at": [40, 25] } ] }""");
        Assert.That((rings[0] - new Vector3(20, 12, 0)).Length(), Is.LessThan(0.5));
        Assert.That((rings[1] - new Vector3(40, 25, 0)).Length(), Is.LessThan(0.5));
        using var shell = new Engine(Recipe.Parse("""{ "space": { "dim": 3, "size": [50, 40, 40] }, "elements": { "H": { }, "T": { } }, "molecules": [ { "shell": "H0-T0-T0", "size": 1000, "at": [18, 20, 22] } ] }"""), 1);
        var middle = Enumerable.Range(0, shell.AtomCount).Select(shell.Position).Aggregate((p, q) => p + q) / shell.AtomCount;
        Assert.That((middle - new Vector3(18, 20, 22)).Length(), Is.LessThan(1));
        foreach (string wrong in new[] { """{ "ring": "M1", "size": 40, "at": [20, 12, 3] }""", """{ "ring": "M1", "size": 40, "count": 2, "at": [20, 12] }""", """{ "structure": "M1-M1", "at": [20, 12] }""" })
            Assert.That(() => Recipe.Parse($$"""{ "space": { "size": [60, 40] }, "elements": { "M": { } }, "molecules": [ {{wrong}} ] }"""), Throws.TypeOf<RecipeException>().With.Message.Contains("'at'"));
    }

    [TestCase(2)]
    [TestCase(3)]
    public void MoleculesCanStartOutsideOnly(int dim)
    {
        string Text(bool outside) => $$"""
            { "space": { "dim": {{dim}}, "size": [{{(dim == 2 ? "40, 30" : "34, 34, 34")}}] }, "elements": { "M": { }, "T": { }, "W": { } },
              "molecules": [ {{(dim == 2 ? """{ "ring": "M1", "size": 40, "count": 2 }""" : """{ "shell": "M0-T0-T0", "size": 1500 }""")}},
                             { "structure": "W1-W1", "count": 300, "outside": {{(outside ? "true" : "false")}} } ] }
            """;
        int Inside(bool outside)
        {
            using var e = new Engine(Recipe.Parse(Text(outside)), 1);
            var all = Enumerable.Range(0, e.AtomCount).OrderBy(e.Id).GroupBy(e.ElementOf).ToDictionary(g => g.Key, g => g.Select(e.Position).ToArray());
            var wall = all[0].Chunk(dim == 2 ? 40 : all[0].Length).Select(ring => (centre: ring.Aggregate((p, q) => p + q) / ring.Length, ring)).Select(r => (r.centre, radius: r.ring.Max(p => (p - r.centre).Length())));
            return wall.Sum(r => all[2].Count(p => (p - r.centre).Length() < r.radius));
        }
        Assert.That(Inside(true), Is.Zero);
        Assert.That(Inside(false), Is.GreaterThan(20));
        Assert.That(() => Recipe.Parse("""{ "elements": { "A": { } }, "molecules": [ { "ring": "A1", "size": 20, "outside": true } ] }"""), Throws.TypeOf<RecipeException>());
    }

    [Test]
    public void AShellIsAClosedDoubleLayerThatKeepsStrandsInside()
    {
        var recipe = Recipe.Parse("""
            { "space": { "dim": 3, "size": [28, 28, 28] }, "physics": { "stiffness": 10, "freeRepulsion": 0.1 },
              "elements": { "H": { }, "T": { }, "A": { "count": 100 } }, "attraction": [ { "between": ["T", "T"], "strength": 0.91, "range": 1.6 } ],
              "molecules": [ { "shell": "H0-T0-T0", "size": 1800, "inside": [ { "structure": "A1-A1-A1-A1", "count": 3 } ] } ] }
            """);
        using var e = new Engine(recipe, 1);
        Assert.That(e.AtomCount, Is.EqualTo(3 * 1800 + 12 + 100));
        for (int part = 0; part < 2; part++)
        {
            var middle = new Vector3(14, 14, 14);
            Vector3 From(int i) { var d = e.Position(i) - middle; return new(d.X - 28 * MathF.Round(d.X / 28), d.Y - 28 * MathF.Round(d.Y / 28), d.Z - 28 * MathF.Round(d.Z / 28)); }
            var wall = Enumerable.Range(0, e.AtomCount).Where(i => e.ElementOf(i) == 1).ToList();
            for (int k = 0; k < 3; k++) middle += wall.Aggregate(Vector3.Zero, (sum, i) => sum + From(i)) / wall.Count;
            float radius = wall.Average(i => From(i).Length());
            var heads = Enumerable.Range(0, e.AtomCount).Where(i => e.ElementOf(i) == 0).Select(i => From(i).Length()).ToList();
            Assert.That(heads.Count(r => r > radius), Is.InRange(1000, 1400), "heads on the outside");
            Assert.That(heads.Count(r => r < radius), Is.InRange(400, 800), "and on the inside");
            foreach (int i in Enumerable.Range(0, e.AtomCount).Where(i => e.ElementOf(i) == 2 && e.BondCount(i) > 0)) Assert.That(From(i).Length(), Is.LessThan(radius));
            var directions = wall.Select(i => Vector3.Normalize(From(i))).ToArray();
            for (int k = 0; k < 200; k++)
            {
                float z = 1 - (2 * k + 1f) / 200, r = MathF.Sqrt(1 - z * z);
                var (sin, cos) = MathF.SinCos(k * 2.399963f);
                Assert.That(radius * MathF.Acos(Math.Min(1, directions.Max(d => Vector3.Dot(d, new(cos * r, sin * r, z))))), Is.LessThan(1.5), "a hole in the wall");
            }
            e.Run(3000);
        }
    }

    /// <summary>A recipe whose shells consist of H-T-T, but without any.</summary>
    static Recipe BubbleRecipe() => Recipe.Parse("""
        { "space": { "dim": 3, "size": [50, 50, 50] }, "elements": { "H": { "count": 0 }, "T": { "count": 0 }, "A": { "count": 0 } }, "molecules": [ { "shell": "H1-T1-T1", "size": 100, "count": 0 } ] }
        """);

    /// <summary>Balls with a wall of two layers and one strand in the middle of each. The atoms always have the same numbers.</summary>
    static Engine Balls(Recipe recipe, params (float x, float radius, Func<Vector3, bool> open)[] balls)
    {
        var at = new List<Vector3>();
        var elements = new List<int>();
        var bonds = new List<(int, int)>();
        void Pair(int element, Vector3 a, Vector3 b)
        {
            bonds.Add((at.Count, at.Count + 1));
            at.AddRange([a, b]);
            elements.AddRange([element, element]);
        }
        foreach (var (x, radius, open) in balls)
        {
            int size = (int)(11 * radius * radius);
            for (int k = 0; k < size; k++)
            {
                float z = 1 - (2 * k + 1f) / size, r = MathF.Sqrt(1 - z * z);
                var (sin, cos) = MathF.SinCos(k * 2.399963f);
                var d = new Vector3(cos * r, sin * r, z);
                if (open(d)) d = -d; // to the other side, so that all atoms keep their numbers
                Pair(1, new Vector3(x, 0, 0) + (radius - 0.5f) * d, new Vector3(x, 0, 0) + (radius + 0.5f) * d);
            }
            Pair(2, new(x - 0.5f, 0, 0), new(x + 0.5f, 0, 0));
        }
        var centre = at.Aggregate(Vector3.Zero, (a, p) => a + p) / at.Count;
        return new Engine(recipe, 1, [new Specimen("", "", [.. elements], [.. elements.Select(_ => 1)], [.. at.Select(p => p - centre)], [.. bonds])]);
    }

    static bool Closed(Vector3 _) => false;

    [Test]
    public void OnlyClosedBubblesAreCells()
    {
        using var closed = Balls(BubbleRecipe(), (0, 8, Closed));
        var bubble = Compartments.Find(closed, new MoleculeAnalysis(closed)).Single();
        Assert.That(bubble.Contents, Is.EqualTo(new Dictionary<string, int> { ["AA"] = 1 }));
        Assert.That(bubble.Wall, Has.Length.EqualTo(2 * 11 * 64));
        Assert.That(bubble.Area, Is.EqualTo(4 / 3.0 * Math.PI * Math.Pow(8 - 0.5 - 1.5, 3)).Within(15).Percent, "the volume that is not covered by the wall");
        using var cup = Balls(BubbleRecipe(), (0, 8, d => d.Z > 0.8f));
        Assert.That(Compartments.Find(cup, new MoleculeAnalysis(cup)), Is.Empty);
        using var nested = Balls(BubbleRecipe(), (0, 12, Closed), (1, 5, Closed));
        var both = Compartments.Find(nested, new MoleculeAnalysis(nested));
        Assert.That(both.Select(b => (b.Wall.Length, b.In)), Is.EquivalentTo(new[] { (2 * 11 * 144, -1), (2 * 11 * 25, both.FindIndex(b => b.Wall.Length == 2 * 11 * 144)) }));
    }

    [Test]
    public void ABubbleThatDividesHasADaughterAlsoIfTheyShareAWall([Values] bool interrupted)
    {
        var recipe = BubbleRecipe();
        var record = new CellRecord();
        var history = new List<Cell>();
        void Look(float distance)
        {
            bool joined = distance < 11; // then both are open where they meet
            using var e = Balls(recipe, (0, 8, d => joined && d.X > 0.8f), (distance, 6, d => joined && d.X < -0.6f));
            history = [.. history.Select(c => c with { Step = c.Step - 1 }), .. record.Update(e, new MoleculeAnalysis(e))]; // every engine here is at step 0
            if (interrupted && !joined) record = CellRecord.Continue(history, e); // the history says nothing about a cell that has joined another
        }
        void Two(string message)
        {
            var cells = record.Cells.OrderBy(c => c.Id).ToArray();
            Assert.That(cells.Select(c => (c.Id, c.Mother, c.Contents)), Is.EqualTo(new[] { (1, 0, "AA x1"), (2, 1, "AA x1") }), message);
            Assert.That(cells[0].Wall, Is.EqualTo(11 * 64).Within(5).Percent, message);
            Assert.That(cells.Sum(c => c.Wall), Is.EqualTo(11 * (64 + 36)), message);
            Assert.That((record.Divisions, record.Complete), Is.EqualTo((1, 1)), message);
        }
        Look(10);
        Assert.That(record.Cells.Select(c => (c.Id, c.Mother, c.Wall, c.Contents)), Is.EqualTo(new[] { (1, 0, 11 * (64 + 36), "AA x2") }));
        Look(12);
        Two("the walls hang together, but there are two closed insides");
        Look(20);
        Two("apart");
        Look(10);
        Assert.That(record.Cells.Select(c => c.Id), Is.EqualTo(new[] { 1 }));
        Look(20);
        Two("the same two as before");
    }

    [TestCase("""{ "dim": 2, "size": [40, 40] }""", 1000, "\"A1-A1\"", "three dimensions")]
    [TestCase("""{ "dim": 3, "size": [40, 40, 40] }""", 20, "\"A1-A1\"", "at least 100")]
    [TestCase("""{ "dim": 3, "size": [15, 40, 40] }""", 1000, "\"A1-A1\"", "needs a box")]
    [TestCase("""{ "dim": 3, "size": [40, 40, 40] }""", 1000, """{ "structure": "A1-A1", "count": 50 }""", "do not fit")]
    [TestCase("""{ "dim": 3, "size": [40, 40, 40] }""", 1000, """{ "ring": "A1", "size": 5 }""", "only chains")]
    public void ShellsThatCannotBeBuiltAreReported(string space, int size, string inside, string message) => Assert.That(Assert.Throws<RecipeException>(() =>
    {
        using var e = new Engine(Recipe.Parse($$"""{ "space": {{space}}, "elements": { "A": { }, "T": { } }, "molecules": [ { "shell": "A1-T1-T1", "size": {{size}}, "inside": [ {{inside}} ] } ] }"""), 1);
    })!.Message, Does.Contain(message));

    [Test]
    public void ManyMoleculesInAShellLieSideBySide()
    {
        using var e = new Engine(Recipe.Parse("""{ "space": { "dim": 3, "size": [40, 40, 40] }, "elements": { "A": { }, "T": { } }, "molecules": [ { "shell": "A1-T1-T1", "size": 2000, "inside": [ { "structure": "A2-A2-A2", "count": 40 } ] } ] }"""), 1);
        var inside = Enumerable.Range(0, e.AtomCount).Where(i => e.StateOf(i) == 2).ToArray();
        Assert.That(inside, Has.Length.EqualTo(120));
        Assert.That(from i in inside from j in inside where i < j && Vector3.Distance(e.Position(i), e.Position(j)) < 0.9f select (i, j), Is.Empty);
        Assert.That(Compartments.Find(e, new MoleculeAnalysis(e)).Single().Contents.Values, Is.EqualTo(new[] { 40 }));
    }

    [Test]
    public void OnlyRingsHaveAnInside() => Assert.That(Assert.Throws<RecipeException>(() => Recipe.Parse("""
        { "elements": { "A": { } }, "molecules": [ { "ring": "A1", "size": 40, "inside": [ { "structure": "A1-A1", "inside": [ "A1-A1" ] } ] } ] }
        """))!.Message, Does.Contain("only a ring"));

    [Test]
    public void ABubbleThatOpensForAMomentStillCounts()
    {
        Cell At(int step, int id, int molecules = 3) => new(step, id, 0, 0, 900, 100, molecules, "", "1");
        // Cell 1 is always there. Cell 2 is not closed at two of the steps, 3 is empty, and 4 is gone for a long time.
        var record = Enumerable.Range(0, 20).SelectMany(k => new[] { At(k * 100, 1), At(k * 100, 3, 0) }
            .Concat(k is 6 or 7 || k > 15 ? [] : [At(k * 100, 2)]).Concat(k is 2 or 18 ? [At(k * 100, 4)] : [])).ToList();
        Assert.That(new long[] { 0, 200, 300, 650, 1550, 1600, 1800, 1900 }.Select(s => Bubbles.Alive(record, s)), Is.EqualTo(new[] { 2, 3, 2, 2, 2, 1, 2, 1 }));
    }
}
