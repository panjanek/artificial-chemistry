using System.Numerics;
using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>Videos are calmer than the simulation, but show the same bonds at the same time.</summary>
[Parallelizable(ParallelScope.All)]
public class FilmTests
{
    static Recipe Make(string elements, string molecules = "", string rules = "", int size = 20, int dim = 2) => Recipe.Parse($$"""
        {
          "name": "film", "steps": 100000,
          "space": { "dim": {{dim}}, "size": [{{string.Join(",", Enumerable.Repeat(size, dim))}}] },
          "elements": { {{elements}} }, "molecules": [ {{molecules}} ], "rules": [ {{rules}} ]
        }
        """);

    static Recipe Pairs() => Make("""
        "A": { "count": 40, "color": "#ff0000" }, "B": { "count": 40, "color": "#0000ff" }
        """, rules: "\"A0 + B0 -> A1-B1 @0.2\", \"A1-B1 -> A0 + B0 @0.002\"");

    /// <summary>The scenes at the given steps, and what the simulation itself looked like at these steps.</summary>
    static (List<Scene> scenes, List<(Vector3[] at, HashSet<(int, int)> bonds)> truth) Film(Recipe recipe, IReadOnlyList<double> steps, Look look)
    {
        var samples = Motion.Samples(steps);
        var truth = new List<(Vector3[], HashSet<(int, int)>)>();
        IEnumerable<Engine> Run()
        {
            using var e = new Engine(recipe, 1);
            foreach (var (step, picture) in samples)
            {
                e.Run(step - e.Step);
                if (picture == Math.Floor(picture))
                {
                    var at = new Vector3[e.AtomCount];
                    var bonds = new HashSet<(int, int)>();
                    for (int i = 0; i < e.AtomCount; i++)
                    {
                        at[e.Id(i)] = e.Position(i);
                        for (int k = 0; k < e.BondCount(i); k++) if (e.Id(e.Bond(i, k)) > e.Id(i)) bonds.Add((e.Id(i), e.Id(e.Bond(i, k))));
                    }
                    truth.Add((at, bonds));
                }
                yield return e;
            }
        }
        return (new Motion(look, recipe).Scenes(Run(), samples).ToList(), truth);
    }

    static List<double> Every(double steps, int count) => [.. Enumerable.Range(0, count).Select(k => k * steps)];

    // ---------------------------------------------------------------- timelines

    [Test]
    public void TimelinesChangeGradually()
    {
        var zoom = Timeline.Ratio("zoom", "2:4, 6:1");
        Assert.That(new double[] { 0, 2, 4, 6, 99 }.Select(zoom), Is.EqualTo(new double[] { 4, 4, 2, 1, 1 }).Within(1e-6), "half-way between 4 and 1 is 2");
        Assert.That(Timeline.Ratio("zoom", "3")(50), Is.EqualTo(3));
        var turn = Timeline.Linear("turn", "0:-90, 10:90");
        Assert.That(new double[] { 0, 5, 10 }.Select(turn), Is.EqualTo(new double[] { -90, 0, 90 }).Within(1e-6));
        Assert.That(Timeline.Pace("every", "3..20")(7), Is.EqualTo((3, 20)));
    }

    [Test]
    public void MistakesInTimelinesAreReported([Values("", "x", "0:4, 0:5", "5:1, 2:1", "0:1, 3", "0", "-1")] string text) =>
        Assert.That(() => Timeline.Ratio("zoom", text), Throws.TypeOf<RecipeException>().With.Message.Contains("--zoom"));

    [Test]
    public void AVideoIsSlowOnlyAroundEvents()
    {
        var steps = Timeline.Steps(Timeline.Pace("every", "2..50"), 100, 1_000_000, 900, 30, [5000, 5010]);
        var speed = steps.Zip(steps.Skip(1), (a, b) => (at: a, by: b - a)).ToList();
        Assert.That(steps[0], Is.EqualTo(100));
        double[] slow = [.. speed.Where(s => s.at is > 4980 and < 5030).Select(s => s.by)], fast = [.. speed.Where(s => s.at is < 4000 or > 6000).Select(s => s.by)];
        Assert.That(slow, Is.All.EqualTo(2).Within(1e-6));
        Assert.That(slow, Has.Length.GreaterThan(20));
        Assert.That(fast, Is.All.EqualTo(50).Within(1e-6));
        Assert.That(fast, Has.Length.GreaterThan(100));
        Assert.That(speed.Zip(speed.Skip(1), (a, b) => b.by / a.by), Is.All.InRange(0.85, 1.15), "no sudden change");
        Assert.That(Timeline.Steps(Timeline.Pace("every", "10"), 0, 95, 900, 30, []), Is.EqualTo(Enumerable.Range(0, 10).Select(k => 10.0 * k)), "the end of the run is the end of the video");
    }

    [Test]
    public void MorePicturesPerSecondDoNotMakeAVideoFaster()
    {
        var usual = Timeline.Steps(Timeline.Pace("every", "0:4, 2:4, 5:50"), 100, 1_000_000, 240, 30, []);
        var smooth = Timeline.Steps(Timeline.Pace("every", "0:4, 2:4, 5:50"), 100, 1_000_000, 480, 60, []);
        Assert.That(smooth[120] - 100, Is.EqualTo(240).Within(1e-6));
        foreach (int k in (int[])[60, 100, 150, 239]) Assert.That(smooth[2 * k] / usual[k], Is.EqualTo(1).Within(0.01));
    }

    [Test]
    public void MorePicturesPerSecondShowTheSameMotion([Values(0.8, 5, 60)] double every, [Values(120, 300)] int atoms)
    {
        // The simulation stays the same. The additional pictures come from steps, or averages, that lie between the usual ones.
        var recipe = Make($$"""
            "A": { "count": {{atoms}}, "color": "#ff0000" }
            """, rules: "\"A0 + A0 -> A1-A1 @0.02\", \"A1-A1 -> A0 + A0 @0.01\"");
        const int Count = 90;
        Look At(int fps) => new() { Smoothness = 0.2 * fps, PicturesPerSecond = fps, Stretch = 1, Snap = 1 };
        var usual = Film(recipe, Every(every, Count), At(30)).scenes;
        var smooth = Film(recipe, Every(every / 2, 2 * Count), At(60)).scenes;
        var box = new Vector3(recipe.Space.Size[0], recipe.Space.Size[1], 1);
        float Apart(Vector3 a, Vector3 b) => (a - b) is var d ? new Vector3(d.X - box.X * MathF.Round(d.X / box.X), d.Y - box.Y * MathF.Round(d.Y / box.Y), d.Z).Length() : 0;
        var same = new List<float>();
        var between = new List<float>();
        double glow = 0, glowSmooth = 0;
        for (int k = 20; k < Count - 20; k++)
        {
            glow += usual[k].Flashes.Sum(f => f.strength);
            glowSmooth += smooth[2 * k].Flashes.Sum(f => f.strength);
            for (int i = 0; i < usual[k].Position.Length; i++)
            {
                same.Add(Apart(usual[k].Position[i], smooth[2 * k].Position[i]));
                float step = Apart(smooth[2 * k].Position[i], smooth[2 * k + 2].Position[i]);
                between.Add(Math.Max(Apart(smooth[2 * k].Position[i], smooth[2 * k + 1].Position[i]), Apart(smooth[2 * k + 1].Position[i], smooth[2 * k + 2].Position[i])) - step);
            }
        }
        float Most(List<float> list) => list.Order().ElementAt(list.Count * 99 / 100);
        TestContext.Out.WriteLine($"{atoms} atoms, {every} steps: apart {same.Average():0.0000}, 99% below {Most(same):0.000}; detour {Most(between):0.0000}; light {glow:0} and {glowSmooth:0}");
        Assert.That(glowSmooth / glow, Is.EqualTo(1).Within(0.1), "flashes are as bright and as long");
        Assert.That(Most(between), Is.LessThan(0.02), "a picture in between is on the way from one to the next");
        // In a time lapse, the average of a fast atom depends on which of its many positions are looked at.
        if (every < 20) Assert.That(same.Average(), Is.LessThan(0.03));
    }

    [Test]
    public void TheJointBetweenTwoPiecesOfAShotCannotBeSeen([Values(2, 3)] int dim)
    {
        // In a tightly packed wall, a few atoms have another place in the second piece than in the first one. Here this is so for all of them,
        // because the second piece averages over a shorter time.
        var recipe = Make($$"""
            "A": { "count": {{(dim == 2 ? 230 : 700)}}, "color": "#ff0000" }
            """, rules: "\"A0 + A0 -> A1-A1 @1\"", size: dim == 2 ? 14 : 8, dim: dim);
        const int Count = 120, At = 80, Begin = 30, Length = 15;
        var steps = Every(4, Count);
        List<Scene> Piece(int from, int to, Joint? start, Joint? end, double smooth = 8)
        {
            var samples = Motion.Samples(steps.GetRange(from, to - from));
            IEnumerable<Engine> Run()
            {
                using var e = new Engine(recipe, 1);
                foreach (var (step, _) in samples)
                {
                    e.Run(step - e.Step);
                    yield return e;
                }
            }
            return [.. new Motion(new Look { Smoothness = smooth }, recipe) { First = from, Start = start, End = end }.Scenes(Run(), samples)];
        }
        var box = new Vector3(recipe.Space.Size[0], recipe.Space.Size[1], dim == 3 ? recipe.Space.Size[2] : 1);
        double Movement(Scene a, Scene b) => a.Position.Zip(b.Position, (x, y) => (x - y) is var d ? new Vector3(d.X - box.X * MathF.Round(d.X / box.X), d.Y - box.Y * MathF.Round(d.Y / box.Y), d.Z - box.Z * MathF.Round(d.Z / box.Z)).Length() : 0).Average();

        var joint = new Joint(At, Length);
        var second = Piece(Begin, Count, joint, null, smooth: 2);
        var first = Piece(0, At + 25, null, joint);
        var alone = Piece(0, At + 25, null, null);
        double usual = Enumerable.Range(At, 20).Average(k => Movement(second[k - Begin], second[k - Begin + 1])), jump = Movement(first[At - 1], second[At - Begin]), without = Movement(alone[At - 1], second[At - Begin]);
        double most = Enumerable.Range(At - Length - 1, Length).Max(k => Movement(first[k], first[k + 1]));
        TestContext.Out.WriteLine($"{dim}D: usual movement {usual:0.0000}, at the joint {jump:0.0000}, without it {without:0.0000}, largest before it {most:0.0000}");
        Assert.That(without, Is.GreaterThan(1.5 * usual), "otherwise this test shows nothing");
        Assert.That(jump, Is.LessThan(1.3 * usual));
        Assert.That(most, Is.LessThan(1.3 * usual), "the atoms get there gradually");
        Assert.That(Movement(first[At - Length - 1], alone[At - Length - 1]), Is.Zero, "earlier pictures stay the same");
    }

    [Test]
    public void WhatTheNextPieceDrawsAtAnotherPlaceFadesBeforeTheJoint()
    {
        // The second piece does not know where the loose pairs came from, so it draws some of them at the other side of the two cells.
        var recipe = Make("""
            "M": { "count": 0, "color": "#ffffff" }, "N": { "count": 0, "color": "#ffffff" }, "A": { "count": 0, "color": "#ff0000" }
            """, molecules: """{ "ring": "M1", "size": 24, "at": [2, 20] }, { "ring": "N1", "size": 24, "at": [20, 20] }, { "structure": "A1-A1", "count": 40 }""", size: 40);
        const int Count = 660, At = 600, Begin = 540, Length = 15;
        var steps = Every(5, Count);
        List<Scene> Piece(int from, int to, Joint? start, Joint? end)
        {
            var samples = Motion.Samples(steps.GetRange(from, to - from));
            IEnumerable<Engine> Run()
            {
                using var e = new Engine(recipe, 1);
                foreach (var (step, _) in samples)
                {
                    e.Run(step - e.Step);
                    yield return e;
                }
            }
            return [.. new Motion(new Look { Fill = [("M", "own"), ("N", "own")], Smoothness = 2 }, recipe) { First = from, Start = start, End = end }.Scenes(Run(), samples)];
        }
        Image Picture(Scene s) => new Renderer().Draw(s, new View { Width = 300, Height = 300, Glow = 0, NoEdge = true });
        // How much the part of the picture changes that changes most.
        double Change(Image a, Image b)
        {
            var sum = new double[225];
            for (int y = 0; y < 300; y++)
                for (int x = 0; x < 300; x++) sum[y / 20 * 15 + x / 20] += Math.Abs(a[x, y].r - b[x, y].r) / 400.0;
            return sum.Max();
        }

        var joint = new Joint(At, Length);
        var second = Piece(Begin, Count, joint, null);
        var first = Piece(0, At + 25, null, joint);
        for (int k = At - Length; k < At; k++) joint.Show(k, Picture(second[k - Begin]));
        Image[] alone = [.. Enumerable.Range(At - Length - 1, Length + 1).Select(k => Picture(first[k]))], blended = [.. Enumerable.Range(At - Length - 1, Length + 1).Select(k => Picture(first[k]))];
        for (int k = 0; k <= Length; k++) joint.Blend(At - Length - 1 + k, blended[k]);
        var next = Picture(second[At - Begin]);
        double usual = Enumerable.Range(0, Length).Max(k => Change(alone[k], alone[k + 1])), without = Change(alone[^1], next), with = Change(blended[^1], next), most = Enumerable.Range(0, Length).Max(k => Change(blended[k], blended[k + 1]));
        int elsewhere = Enumerable.Range(0, first[At].Position.Length).Count(a => Drawn(first[At], a) is { } x && Drawn(second[At - Begin], a) is { } y && Vector3.Distance(x, y) > 8);
        TestContext.Out.WriteLine($"{elsewhere} atoms elsewhere; usual change {usual:0.0}, at the joint {with:0.0}, without fading {without:0.0}, largest before it {most:0.0}");
        Assert.That(without, Is.GreaterThan(1.5 * usual), "otherwise this test shows nothing");
        Assert.That(with, Is.LessThan(usual));
        Assert.That(most, Is.LessThan(1.2 * usual), "it fades gradually");
        Assert.That(blended[0].Pixels, Is.EqualTo(alone[0].Pixels), "earlier pictures stay the same");
    }

    [Test]
    public void APieceThatFailsDoesNotKeepTheOneBeforeWaiting()
    {
        var joint = new Joint(20, 5);
        var steps = Every(2, 25);
        joint.Cancel();
        var motion = new Motion(new Look { Smoothness = 2 }, Pairs()) { End = joint };
        IEnumerable<Engine> Run()
        {
            using var e = new Engine(Pairs(), 1);
            foreach (var (step, _) in Motion.Samples(steps))
            {
                e.Run(step - e.Step);
                yield return e;
            }
        }
        Assert.That(() => motion.Scenes(Run(), Motion.Samples(steps)).Count(), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(() => joint.Blend(17, new Image(4, 4)), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void SamplesContainEveryPicture([Values(0.5, 3, 40)] double every)
    {
        var steps = Every(every, 10);
        var samples = Motion.Samples(steps);
        Assert.That(samples.Where(s => s.picture == Math.Floor(s.picture)).Select(s => s.step), Is.EqualTo(steps.Select(s => (long)Math.Round(s))));
        Assert.That(samples.Zip(samples.Skip(1)).All(p => p.First.step <= p.Second.step && p.First.picture < p.Second.picture));
        Assert.That(samples, Has.Count.EqualTo(every == 40 ? 9 * 4 + 1 : 10));
    }

    // ---------------------------------------------------------------- motion

    [Test]
    public void WithoutSmoothingAtomsAreWhereTheSimulationHasThem()
    {
        var recipe = Make("""
            "A": { "count": 30 }
            """);
        var (scenes, truth) = Film(recipe, Every(10, 20), new Look { Smoothness = 0 });
        Assert.That(scenes, Has.Count.EqualTo(20));
        for (int k = 0; k < 20; k++)
            for (int i = 0; i < 30; i++) Assert.That(scenes[k].Offset(truth[k].at[i], scenes[k].Position[i]).Length(), Is.LessThan(1e-3));
    }

    [Test]
    public void SmoothMotionHasNoTrembling()
    {
        var (scenes, truth) = Film(Pairs(), Every(10, 90), new Look { Smoothness = 6 });
        // The change of velocity from picture to picture is what the eye sees as trembling.
        double Trembling(Func<int, int, Vector3> at) => Enumerable.Range(1, 88).Average(k => Enumerable.Range(0, 80).Average(i =>
            (scenes[0].Offset(at(k, i), at(k + 1, i)) - scenes[0].Offset(at(k - 1, i), at(k, i))).Length()));
        double raw = Trembling((k, i) => truth[k].at[i]), smooth = Trembling((k, i) => scenes[k].Position[i]);
        Assert.That(smooth, Is.LessThan(raw / 5), $"raw {raw:0.000}, smooth {smooth:0.000}");
        // Everything still happens in the same place.
        double distance = Enumerable.Range(20, 50).Average(k => Enumerable.Range(0, 80).Average(i => scenes[k].Offset(truth[k].at[i], scenes[k].Position[i]).Length()));
        Assert.That(distance, Is.LessThan(1.2));
    }

    [Test]
    public void VideosShowTheBondsOfTheSimulation()
    {
        var (scenes, truth) = Film(Pairs(), Every(10, 90), new Look { Smoothness = 3 });
        int complete = 0;
        for (int k = 0; k < scenes.Count; k++)
        {
            var scene = scenes[k];
            var drawn = Enumerable.Range(0, scene.Bonds.Length / 2).ToDictionary(b => (scene.Bonds[2 * b].atom, scene.Bonds[2 * b + 1].atom), b => scene.Growth[2 * b].length);
            foreach (var (bond, growth) in drawn)
            {
                bool Exists(int picture) => picture < 0 || picture >= truth.Count || truth[picture].bonds.Contains(bond);
                if (Enumerable.Range(k - 9, 19).All(Exists)) Assert.That(growth, Is.EqualTo(1).Within(1e-3), "a lasting bond is drawn completely");
                else Assert.That(growth, Is.LessThan(1));
                if (growth < 0.999f) continue;
                complete++;
                Assert.That(scene.Offset(scene.Position[bond.Item1], scene.Position[bond.Item2]).Length(), Is.InRange(0.8, 1.25));
            }
            foreach (var bond in truth[k].bonds) Assert.That(drawn.GetValueOrDefault(bond), Is.GreaterThan(0.1), "every bond is visible");
        }
        Assert.That(complete, Is.GreaterThan(100));
        Assert.That(scenes.Sum(s => s.Flashes.Length), Is.GreaterThan(0));
    }

    [Test]
    public void ANewBondIsLongAtFirstAndPullsTheAtomIn()
    {
        var recipe = Make("""
            "A": { "count": 40 }, "B": { "count": 0 }
            """, molecules: """{ "structure": "B1-B1", "count": 8 }""", rules: "\"B1 + A0 -> B2-A1 @0.2\"");
        var look = new Look { Smoothness = 6, Stretch = 1.3 };
        var (scenes, truth) = Film(recipe, Every(4, 240), look);
        int seen = 0, stretched = 0;
        foreach (var bond in truth[^1].bonds.Except(truth[0].bonds))
        {
            int formed = truth.FindIndex(t => t.bonds.Contains(bond));
            if (formed is < 30 or > 190) continue;
            seen++;
            double Length(int k) => scenes[k].Offset(scenes[k].Position[bond.Item1], scenes[k].Position[bond.Item2]).Length();
            (float length, float thickness, float heat) Drawn(int k) => scenes[k].Growth[Array.FindIndex(scenes[k].Bonds, b => b.atom == bond.Item1 && (scenes[k].Offset(scenes[k].Position[bond.Item1], scenes[k].Position[bond.Item2]) - b.toPartner).Length() < 0.01f)];
            Assert.That(Length(formed), Is.InRange(0.8, 2.8));
            if (Length(formed) > 1.9) stretched++;
            Assert.That(Length(formed + 40), Is.InRange(0.8, 1.25), "as long as any other bond a little later");
            Assert.That(Drawn(formed).thickness, Is.LessThan(0.6));
            Assert.That(Drawn(formed + 40).thickness, Is.EqualTo(1).Within(0.05));
            Assert.That(Drawn(formed).heat, Is.GreaterThan(Drawn(formed + 40).heat + 0.3));
            int free = truth[0].at.Length - 1 - bond.Item2 < 40 ? bond.Item2 : bond.Item1;
            Assert.That(scenes[formed - 3].Solid![free], Is.GreaterThan(0.8), "it lights up before");
            Assert.That(scenes[formed].Rings, Is.Not.Empty);
        }
        Assert.That(seen, Is.GreaterThan(3));
        Assert.That(stretched, Is.GreaterThan(0.6 * seen), "most new bonds are long at first; the others have no room for it");
        // It is only drawn differently: without it, everything but the caught atoms is in the same place.
        var plain = Film(recipe, Every(4, 240), look with { Stretch = 0 }).scenes;
        Assert.That(plain[200].Step, Is.EqualTo(scenes[200].Step));
        Assert.That(plain[200].Bonds.Select(b => b.atom), Is.EqualTo(scenes[200].Bonds.Select(b => b.atom)));
        Assert.That(plain.All(s => s.Rings.Length == 0));
    }

    [Test]
    public void ABreakingBondTurnsRedAndItsSidesJumpApart()
    {
        var recipe = Make("""
            "A": { "count": 40 }, "B": { "count": 0 }
            """, molecules: """{ "structure": "B1-B1-B1", "count": 30 }""", rules: "\"B1-B1 -> B1+B0 @0.005\"", size: 30);
        var look = new Look { Smoothness = 6, Snap = 1.4 };
        var (scenes, truth) = Film(recipe, Every(4, 300), look);
        var plain = Film(recipe, Every(4, 300), look with { Snap = 0 }).scenes;
        int seen = 0, apart = 0;
        foreach (var bond in truth[0].bonds.Except(truth[^1].bonds))
        {
            int broken = truth.FindIndex(t => !t.bonds.Contains(bond));
            if (broken is < 30 or > 200) continue;
            // Others that broke at nearly the same time move the same atoms.
            if (truth[0].bonds.Count(b => b != bond && (b.Item1 == bond.Item1 || b.Item2 == bond.Item1 || b.Item1 == bond.Item2 || b.Item2 == bond.Item2) && truth.FindIndex(t => !t.bonds.Contains(b)) is var other && Math.Abs(other - broken) < 100) > 0) continue;
            seen++;
            Vector3 Gap(List<Scene> film, int k) => film[k].Offset(film[k].Position[bond.Item1], film[k].Position[bond.Item2]);
            float Heat(int k) => scenes[k].Bonds.Select((b, i) => (b, i)).Where(x => x.b.atom == bond.Item1 && (Vector3.Normalize(Gap(scenes, k)) - Vector3.Normalize(x.b.toPartner)).Length() < 0.05f).Select(x => scenes[k].Growth[x.i].heat).DefaultIfEmpty(0).Min();
            Assert.That(Heat(broken - 25), Is.Zero, "nothing to see yet");
            Assert.That(Heat(broken - 2), Is.LessThan(-0.8), "it is red just before it breaks");
            if (Gap(scenes, broken + 5).Length() > Gap(plain, broken + 5).Length() + 0.8) apart++;
            Assert.That(scenes[broken + 5].Rings.Any(r => r.color == Renderer.BreakingColor));
            int freed = truth[broken].bonds.Any(b => b.Item1 == bond.Item1 || b.Item2 == bond.Item1) ? bond.Item2 : bond.Item1;
            Assert.That(scenes[broken + 15].Solid![freed], Is.GreaterThan(0.95), "a freed atom stays bright for a moment");
            Assert.That(plain[broken + 15].Solid![freed], Is.LessThan(0.1));
            Assert.That(scenes[broken + 60].Solid![freed], Is.LessThan(0.1));
            Assert.That((Gap(scenes, broken + 95) - Gap(plain, broken + 95)).Length(), Is.LessThan(0.2), "in the end, it is where it would be anyway");
        }
        Assert.That(seen, Is.GreaterThan(3));
        Assert.That(apart, Is.GreaterThan(0.6 * seen), "most jump apart; the others have no room for it");
        Assert.That(plain.All(s => s.Rings.Length == 0));
    }

    [Test]
    public void ALineGoesAroundEachMoleculeOfAKind([Values(2, 3)] int dim)
    {
        var recipe = Make("""
            "A": { "count": 0, "color": "#ffffff" }, "B": { "count": 0, "color": "#ffffff" }
            """, molecules: """{ "structure": "A1-A1", "count": 1 }, { "structure": "B1-B1", "count": 1 }""", dim: dim);
        var scene = Film(recipe, [0, 1], new Look { Outline = [("B", "#ff0000")] }).scenes[0];
        int Red(int atom)
        {
            var picture = new Renderer().Draw(scene, new View { Width = 300, Height = 300, Centre = scene.Position[atom], Zoom = 2, Glow = 0, Frame = false });
            return Enumerable.Range(0, 300 * 300).Count(p => Math.Abs(p % 300 - 150) < 50 && Math.Abs(p / 300 - 150) < 50 && picture[p % 300, p / 300] is var (r, g, b) && r > 100 && r > 2 * g && r > 2 * b);
        }
        Assert.That(Red(0), Is.Zero);
        Assert.That(Red(2), Is.GreaterThan(100));
        Assert.That(() => new Motion(new Look { Outline = [("X", "own")] }, recipe), Throws.TypeOf<RecipeException>());
    }

    [Test]
    public void TheLineAroundAMoleculeIsCompleteAlthoughOthersTouchIt()
    {
        var recipe = Make("""
            "A": { "count": 0, "color": "#ffffff" }
            """, molecules: """{ "structure": "A1-A1-A1", "count": 18 }""", size: 11);
        var scene = Film(recipe, [0, 1], new Look { Outline = [("A", "#ff0000")] }).scenes[0];
        // The followed molecule, atoms 0 to 2, lies above all others.
        const float Scale = 100, Line = 0.785f; // pixels per atom; distance of the line from the middle of an atom
        var others = Enumerable.Range(3, scene.Position.Length - 3).ToArray();
        int seen = 0, touched = 0;
        for (int atom = 0; atom < 3; atom++)
        {
            var picture = new Renderer().Draw(scene, new View { Width = 220, Height = 220, Centre = scene.Position[atom], Zoom = 5, Glow = 0, Marked = 0 });
            for (int k = 0; k < 60; k++)
            {
                var at = scene.Position[atom] + Line * new Vector3(MathF.Cos(k * MathF.Tau / 60), MathF.Sin(k * MathF.Tau / 60), 0);
                bool Beside(int i, int j)
                {
                    Vector3 bond = scene.Offset(scene.Position[i], scene.Position[j]), way = scene.Offset(scene.Position[i], at);
                    return (way - bond * Math.Clamp(Vector3.Dot(way, bond) / bond.LengthSquared(), 0, 1)).Length() < Line - 0.01f;
                }
                if (Beside(0, 1) || Beside(1, 2) || others.Any(i => scene.Offset(scene.Position[i], at).Length() < 0.5f)) continue; // inside, or below an atom
                var d = at - scene.Position[atom];
                var (r, g, b) = picture[110 + (int)MathF.Floor(d.X * Scale), 110 - (int)MathF.Ceiling(d.Y * Scale)];
                Assert.That(r > 150 && r > 3 * g, $"atom {atom}, direction {6 * k}: {r} {g} {b}");
                seen++;
                if (others.Any(i => scene.Offset(scene.Position[i], at).Length() < 0.7f)) touched++;
            }
        }
        Assert.That(seen, Is.GreaterThan(20));
        Assert.That(touched, Is.GreaterThan(5), "the area around another molecule is at the same place");
    }

    [Test]
    public void AWallThatOpensKeepsItsColourForAWhileAndThenTurnsGrey()
    {
        // Without attraction between the tails, the wall falls apart into its molecules.
        var recipe = Recipe.Parse("""
            { "space": { "dim": 3, "size": [30, 30, 30] }, "elements": { "H": { "color": "#0000ff" }, "T": { "color": "#0000ff" }, "A": { "color": "#ff0000" } },
              "molecules": [ { "shell": "H1-T1-T1", "size": 1800, "inside": [ { "structure": "A1-A1-A1", "count": 4 } ] } ] }
            """);
        double[] steps = [0, 100, 1100, 3000];
        var scenes = Film(recipe, steps, new Look { Fill = [("T", "own")], Smoothness = 0, Record = [new Cell(0, 5, 0, 0, 1800, 1, 4, "AAA x4", "0")] }).scenes;
        using var e = new Engine(recipe, 1);
        var wall = Enumerable.Range(0, e.AtomCount).Where(i => e.ElementOf(i) != 2 && e.BondCount(i) > 0).Select(e.Id).ToArray();
        int With(int scene, Vector3 colour) => wall.Count(id => Vector3.Distance(scenes[scene].Color[id], Vector3.Lerp(Colors.FromHex("#0000ff"), colour, 0.75f)) < 0.01f);
        Vector3 own = Colors.Distinct(5), grey = Colors.FromHex("#5b6b80");
        Assert.That(With(0, own), Is.EqualTo(wall.Length));
        Assert.That(With(3, grey), Is.EqualTo(wall.Length));
        TestContext.Out.WriteLine(string.Join(", ", Enumerable.Range(0, 4).Select(s => $"{steps[s]}: own {With(s, own)}, grey {With(s, grey)}")));
        Assert.That(With(2, own), Is.EqualTo(wall.Length), "opened less than 1250 steps ago");
    }

    [Test]
    public void ABubbleKeepsItsColourWhenTheRecordIsUnclear()
    {
        var recipe = Recipe.Parse("""
            { "space": { "dim": 3, "size": [60, 30, 30] }, "elements": { "H": { "color": "#0000ff" }, "T": { "color": "#0000ff" }, "A": { "color": "#ff0000" } },
              "attraction": [ { "between": ["T", "T"], "strength": 0.91, "range": 1.6 } ],
              "molecules": [ { "shell": "H1-T1-T1", "size": 1800, "inside": [ { "structure": "A1-A1-A1", "count": 4 } ] }, { "shell": "H1-T1-T1", "size": 1800, "inside": [ { "structure": "A1-A1-A1", "count": 4 } ] } ] }
            """);
        using var e = new Engine(recipe, 1);
        var found = Bubbles.Find(e, new MoleculeAnalysis(e));
        int[][] walls = [.. found.Select(b => b.Wall.Select(e.Id).ToArray())];
        Cell At(long step, int id, int bubble) => new(step, id, 0, 0, 1800, 1, 4, "AAA x4", $"{walls[bubble][0]}");
        // The second one seems to join the first for a moment, and is missing in the next record. Then a new one takes its place.
        var look = new Look { Fill = [("T", "own")], Smoothness = 0, Record = [At(0, 5, 0), At(0, 7, 1), At(100, 5, 1), At(200, 5, 0), At(300, 5, 0), At(300, 9, 1)] };
        var scenes = Film(recipe, [0, 100, 200, 300], look).scenes;
        int[] first = [5, 5, 5, 5], second = [7, 7, 7, 9];
        for (int s = 0; s < 4; s++)
            foreach (var (wall, number) in new[] { (walls[0], first[s]), (walls[1], second[s]) })
                Assert.That(wall.Count(id => Vector3.Distance(scenes[s].Color[id], Vector3.Lerp(Colors.FromHex("#0000ff"), Colors.Distinct(number), 0.75f)) < 0.01f), Is.EqualTo(wall.Length), $"step {100 * s}, cell {number}");
    }

    [Test]
    public void EachBubbleHasItsColourAndIsCutInItsOwnMiddle()
    {
        var recipe = Recipe.Parse("""
            { "space": { "dim": 3, "size": [60, 30, 30] }, "elements": { "H": { "color": "#0000ff" }, "T": { "color": "#0000ff" }, "A": { "color": "#ff0000" } },
              "attraction": [ { "between": ["T", "T"], "strength": 0.91, "range": 1.6 } ],
              "molecules": [ { "shell": "H1-T1-T1", "size": 1800, "inside": [ { "structure": "A1-A1-A1", "count": 4 } ] }, { "shell": "H1-T1-T1", "size": 1800 } ] }
            """);
        var look = new Look { Fill = [("T", "own")], Open = ["H", "T"], Smoothness = 0 };
        var scene = Film(recipe, [0, 1], look with { Record = [new Cell(0, 5, 0, 0, 1800, 1, 4, "AAA x4", "0")] }).scenes[0];
        using var e = new Engine(recipe, 1);
        var found = Bubbles.Find(e, new MoleculeAnalysis(e), out int[] bubbleOf);
        Assert.That(found.Select(b => b.Molecules), Is.EqualTo(new[] { 4, 0 }));
        for (int i = 0; i < e.AtomCount; i++)
        {
            Assert.That(bubbleOf[i], Is.InRange(0, 1));
            if (e.ElementOf(i) == 2) continue;
            var expected = Vector3.Lerp(Colors.FromHex("#0000ff"), bubbleOf[i] == 0 ? Colors.Distinct(bubbleOf[Enumerable.Range(0, e.AtomCount).First(k => e.Id(k) == 0)] == 0 ? 5 : 1) : Colors.FromHex("#5b6b80"), 0.75f);
            Assert.That(Vector3.Distance(scene.Color[e.Id(i)], expected), Is.LessThan(0.01f));
        }
        // Stronger colours are not for the empty one, because then it would not be grey any more.
        var vivid = Film(recipe, [0, 1], look with { Vivid = 2 }).scenes[0];
        for (int b = 0; b < 2; b++) Assert.That(found[b].Wall.All(a => vivid.Clear[e.Id(a)] == scene.Clear[e.Id(a)]), Is.EqualTo(found[b].Molecules == 0));
        // The two are behind each other. Cut open, the strands in the first one can be seen, even if the middle of the picture is in front of it or behind it.
        var middle = scene.CellMiddle![e.Id(found[0].Wall[0])]!.Value;
        int Red(float yaw, float cut, Vector3 centre)
        {
            var picture = new Renderer().Draw(scene, new View { Width = 300, Height = 300, Centre = centre, Zoom = 2, Yaw = yaw, Pitch = 0, Glow = 0, Faint = 0, Frame = false, Cut = cut });
            return Enumerable.Range(0, 300 * 300).Count(k => picture[k % 300, k / 300] is var (r, g, b) && r > 60 && r > 2 * b && r > 2 * g);
        }
        foreach (float shift in new[] { -12f, 0, 12 })
        {
            var centre = middle + new Vector3(shift, 0, 0);
            Assert.That(Red(90, 0, centre) + Red(-90, 0, centre), Is.LessThan(20), "closed");
            Assert.That(Math.Max(Red(90, 1, centre), Red(-90, 1, centre)), Is.GreaterThan(100), "open"); // from one of the sides, the other bubble is in front of it
        }
    }

    [Test]
    public void TheEdgeOfTheBoxCanStayWhereItIs()
    {
        var recipe = Recipe.Parse("""
            { "space": { "dim": 3, "size": [60, 30, 30] }, "elements": { "H": { "color": "#0000ff" }, "T": { "color": "#0000ff" } },
              "attraction": [ { "between": ["T", "T"], "strength": 0.91, "range": 1.6 } ], "molecules": [ { "shell": "H1-T1-T1", "size": 1800, "at": [45, 15, 15] } ] }
            """);
        var scene = Film(recipe, [0, 1], new Look { Fill = [("T", "own")], Open = ["H", "T"], Smoothness = 0 }).scenes[0];
        int Seen(bool isFixed)
        {
            var view = new View { Width = 300, Height = 100, Centre = new(15, 15, 15), Zoom = 0.6f, Yaw = 0, Pitch = 0, Glow = 0, Faint = 0, Frame = false, FixedBox = isFixed };
            var picture = new Renderer().Draw(scene, view);
            return Enumerable.Range(0, 300 * 100).Count(k => picture[k % 300, k / 300] is var (_, g, _) && g > 60);
        }
        Assert.That(Seen(false), Is.Zero, "the bubble is half a box away, on the edge that has moved with the camera");
        Assert.That(Seen(true), Is.GreaterThan(200), "the camera has moved, but the edge has not");
    }

    [Test]
    public void ACellAtTheEdgeStaysInOnePieceAlthoughItsWallOpens()
    {
        // Without attraction between the tails, the wall opens soon, and is not found any more. Its middle is next to an edge of the box.
        var recipe = Recipe.Parse("""
            { "space": { "dim": 3, "size": [60, 60, 60] }, "elements": { "H": { "color": "#0000ff" }, "T": { "color": "#0000ff" }, "A": { "color": "#ff0000" } },
              "molecules": [ { "shell": "H1-T1-T1", "size": 1800, "at": [30, 30, 1], "inside": [ { "structure": "A1-A1-A1", "count": 4 } ] } ] }
            """);
        var scenes = Film(recipe, [0, 100, 200, 300, 400], new Look { Fill = [("T", "own")], Smoothness = 0 }).scenes;
        var inCell = scenes.Select(s => Enumerable.Range(0, s.Position.Length).Where(a => s.CellMiddle![a] is not null).ToHashSet()).ToArray();
        Vector3 Drawn(Scene scene, int atom) => scene.CellMiddle![atom]!.Value is var middle ? middle + scene.Offset(middle, scene.Position[atom]) : default;
        Assert.That(inCell[0].Min(a => Drawn(scenes[0], a).Z), Is.LessThan(-3), "it goes on beyond the edge");
        Assert.That(inCell[1], Has.Count.GreaterThan(0.8 * inCell[0].Count), "a few molecules have left it");
        for (int k = 1; k < scenes.Count; k++)
        {
            if (k > 1) Assert.That(inCell[k], Is.EquivalentTo(inCell[1]), "no others leave it while it cannot be found");
            Assert.That(inCell[k].Max(a => Vector3.Distance(Drawn(scenes[k - 1], a), Drawn(scenes[k], a))), Is.LessThan(25), $"at step {scenes[k].Step}, nothing jumps to the other side, which is 60 away");
        }
    }

    [Test]
    public void WithoutAnEdgeEachCellIsDrawnOnceAndInOnePiece()
    {
        var recipe = Make("""
            "M": { "count": 0, "color": "#000000" }, "A": { "count": 300, "color": "#ff0000" }
            """, molecules: """{ "ring": "M1", "size": 24, "at": [0.5, 15] }""", size: 30);
        var scene = Film(recipe, [0, 1], new Look { Fill = [("M", "#00ff00")], Smoothness = 0 }).scenes[0];
        (int left, int right, int loose) Seen(bool noEdge)
        {
            // 5 pixels per unit: the box is between 225 and 375.
            var picture = new Renderer().Draw(scene, new View { Width = 600, Height = 300, Zoom = 0.5f, Glow = 0, Faint = 1, NoEdge = noEdge });
            int Count(int from, int to, Func<(byte r, byte g, byte b), bool> what) => Enumerable.Range(from, to - from).Sum(x => Enumerable.Range(0, 300).Count(y => what(picture[x, y])));
            return (Count(0, 300, c => c.g > c.r + 20 && c.g > c.b + 10), Count(300, 600, c => c.g > c.r + 20 && c.g > c.b + 10), Count(0, 200, c => c.r > c.g + 60));
        }
        var (open, closed) = (Seen(true), Seen(false));
        Assert.That(open.right, Is.Zero, "nothing of it at the opposite side");
        Assert.That(open.left, Is.InRange(700, 1200), "a circle with a radius of about 4");
        Assert.That(closed.right, Is.GreaterThan(1.5 * open.left), "with an edge, it is repeated at the sides of the next boxes");
        Assert.That(open.loose, Is.GreaterThan(500), "loose atoms go on beyond the edge");
        Assert.That(closed.loose, Is.Zero);
    }

    [Test]
    public void WhatHasToGetToTheOtherSideOfTheBoxFadesInsteadOfJumping()
    {
        // The pairs between the two cells are drawn next to the right one, until they join the left one, which is drawn at the left side.
        var recipe = Make("""
            "M": { "count": 0, "color": "#ffffff" }, "N": { "count": 0, "color": "#ffffff" }, "A": { "count": 0, "color": "#ff0000" }
            """, molecules: """{ "ring": "M1", "size": 24, "at": [2, 20] }, { "ring": "N1", "size": 24, "at": [20, 20] }, { "structure": "A1-A1", "count": 80 }""",
            rules: "\"A1 + M1 -> A2-M1 @1\"", size: 40);
        var scenes = Film(recipe, [.. Enumerable.Range(0, 600).Select(k => 5.0 * k)], new Look { Fill = [("M", "own"), ("N", "own")], Smoothness = 2 }).scenes;
        int crossed = 0;
        for (int k = 1; k < scenes.Count; k++)
            for (int a = 0; a < scenes[k].Position.Length; a++)
            {
                if (Drawn(scenes[k - 1], a) is not { } before || Drawn(scenes[k], a) is not { } after) continue;
                float presence = scenes[k].Crossing!.Value.presence[a];
                Assert.That(presence, Is.EqualTo(scenes[k - 1].Crossing!.Value.presence[a]).Within(0.15f), "it fades slowly");
                if (Vector3.Distance(before, after) < 8) continue;
                Assert.That(presence, Is.Zero, $"atom {a} jumps from {before} to {after}, so it must not be visible");
                if (k + 12 >= scenes.Count) continue;
                crossed++;
                Assert.That(scenes[k + 12].Crossing!.Value.presence[a], Is.EqualTo(1), $"atom {a} comes back after picture {k}");
            }
        Assert.That(crossed, Is.GreaterThan(1));
    }

    [Test]
    public void TheLightOfABondStaysAtTheCellThatLosesAnAtom()
    {
        // Half of the cell is beyond the edge. A freed atom is loose again, so it is at the other side of the box, where nothing of the cell is.
        // The pairs have the lower numbers, so they come first in each bond.
        var recipe = Make("""
            "M": { "count": 0, "color": "#ffffff" }, "A": { "count": 0, "color": "#ff0000" }
            """, molecules: """{ "structure": "A0-A0", "count": 75 }, { "ring": "M1", "size": 24, "at": [0.5, 15] }""", rules: "\"A0-A0 -> A0 + A0 @1\", " + "\"A0 + M1 -> A1-M2 @0.3\", \"A1-M2 -> A0 + M1 @0.01\"", size: 30);
        var scenes = Film(recipe, Every(5, 200), new Look { Fill = [("M", "own")], Smoothness = 2 }).scenes;
        int broken = 0;
        foreach (var s in scenes.Skip(40)) // the pairs are gone
        {
            Vector3[] wall = [.. Enumerable.Range(150, 24).Select(a => Drawn(s, a)!.Value)];
            foreach (var (atom, at, _, color) in s.Flashes.Where(f => f.strength > 0.02f))
            {
                if (color.Y < 0.5f) broken++; // red
                var seen = s.CellMiddle![atom] is { } cell ? cell + s.Offset(cell, at) : s.LooseMiddle![atom] is { } own ? own + at - s.Middle[atom] : at;
                Assert.That(wall.Min(w => Vector3.Distance(w, seen)), Is.LessThan(4), $"at step {s.Step}, the light is at {seen}");
            }
        }
        Assert.That(broken, Is.GreaterThan(20));
    }

    /// <summary>Where an atom is drawn if the box has no edge.</summary>
    static Vector3? Drawn(Scene s, int a) => (s.CellMiddle![a] is { } cell ? cell + s.Offset(cell, s.Position[a]) : s.LooseMiddle![a] is { } own ? own + s.Position[a] - s.Middle[a] : (Vector3?)null) + s.Crossing!.Value.aside[a];

    [Test]
    public void AThreadBetweenTwoCellsIsDrawnNextToBoth()
    {
        // The left cell is also the next one to the right of the right cell, beyond the edge. A long molecule lies above the gap between them.
        var recipe = Make("""
            "M": { "count": 0, "color": "#ffffff" }, "N": { "count": 0, "color": "#ffffff" }, "A": { "count": 0, "color": "#ff0000" }
            """, molecules: """{ "ring": "M1", "size": 24, "at": [2, 15] }, { "ring": "N1", "size": 24, "at": [19, 15] }, { "ring": "A1", "size": 24, "at": [25.5, 22] }""", size: 30);
        var scenes = Film(recipe, [.. Enumerable.Range(0, 30).Select(k => 5.0 * k)], new Look { Fill = [("M", "own"), ("N", "own")], Smoothness = 2 }).scenes;
        foreach (var s in scenes)
        {
            int[] wall = [.. Enumerable.Range(0, 48)], thread = [.. Enumerable.Range(48, 24)];
            foreach (int a in thread)
            {
                if (s.Crossing!.Value.presence[a] < 1 || wall.Min(w => s.Offset(s.Position[w], s.Position[a]).Length()) is not (< 6 and var near)) continue;
                Assert.That(wall.Min(w => Vector3.Distance(Drawn(s, w)!.Value, Drawn(s, a)!.Value)), Is.LessThan(near + 2.1f), $"at step {s.Step}, atom {a} is next to a wall, so it is drawn there");
            }
            Assert.That(thread.Count(a => Drawn(s, a)!.Value.X < 6), Is.InRange(4, 20), "a part of it is next to the left cell, and the rest next to the right one");
        }
    }

    [Test]
    public void APieceOfAShotKnowsWhatWasBefore()
    {
        long[] saved = [0, 1000, 2000, 3000, 4000, 5000, 6000];
        var steps = Motion.Before(1500, 5230, saved).Select(s => s.step).ToArray();
        Assert.That(steps[..2], Is.EqualTo(new long[] { 1500, 3000 }), "where the shot begins, and then what is saved, but not more often than needed");
        Assert.That(steps, Is.Ordered.And.Unique);
        Assert.That(steps[^1], Is.InRange(5100, 5229));
        Assert.That(steps.Zip(steps.Skip(1)).Where(s => s.First > 4000).All(s => s.Second - s.First <= 100), "closely before it begins");
        Assert.That(Motion.Before(1500, 1500, saved), Is.Empty);
    }

    static Recipe TwoRings(int strands) => Make("""
        "M": { "count": 0, "color": "#ffffff" }, "E": { "count": 0, "color": "#ffffff" }
        """, molecules: $$"""{ "ring": "M1", "size": 24, "inside": [ { "structure": "E1-E1", "count": {{strands}} } ] }, { "ring": "M1", "size": 24 }""", size: 30);

    [Test]
    public void OnlyTheInsideOfClosedCellsIsFilled()
    {
        var scene = Film(TwoRings(1), [0, 1], new Look { Fill = [("M", "#00ff00")] }).scenes[0];
        Assert.That(scene.Areas, Has.Length.EqualTo(2));
        // Everywhere in the box, also for the part of a cell that is beyond an edge.
        var picture = new Renderer().Draw(scene, new View { Width = 300, Height = 300, Glow = 0, Faint = 0 });
        for (int x = 5; x < 300; x += 10)
            for (int y = 5; y < 300; y += 10)
            {
                var at = new Vector3(x / 10f, 30 - y / 10f, 0);
                if (scene.Position.Any(p => scene.Offset(p, at).Length() < 0.9f)) continue;
                bool inside = scene.Areas.Any(a => scene.Offset(a.line.Aggregate((p, q) => p + q) / a.line.Length, at).Length() < 24 / MathF.Tau);
                var (r, g, b) = picture[x, y];
                Assert.That(g > r + 20 && g > b + 10, Is.EqualTo(inside), $"at {at}: {r} {g} {b}");
            }
    }

    [Test]
    public void CellsHaveAColourOfTheirOwnAndEmptyOnesAreGrey()
    {
        var look = new Look { Fill = [("M", "own")], Outline = [("M", "own")] };
        bool IsGrey(Vector3 c) => Math.Max(c.X, Math.Max(c.Y, c.Z)) < 3 * Math.Min(c.X, Math.Min(c.Y, c.Z));
        Assert.That(Film(TwoRings(1), [0, 1], look).scenes[0].Areas.Count(a => IsGrey(a.color)), Is.EqualTo(1));
        Assert.That(Film(TwoRings(0), [0, 1], look).scenes[0].Areas.Count(a => IsGrey(a.color)), Is.EqualTo(2));
        // A number given from outside decides about the colour.
        var scene = Film(TwoRings(1), [0, 1], look with { Record = [new Cell(0, 7, 0, 0, 24, 1, 1, "EE x1", "0")] }).scenes[0];
        Assert.That(scene.Areas.Select(a => a.color), Has.Member(Colors.Distinct(7)));
        Assert.That(scene.Outline[0], Is.EqualTo(Colors.Distinct(7)));
    }

    [Test]
    public void ACellCanShowWhatItContains()
    {
        var recipe = Make("""
            "M": { "count": 0 }, "A": { "count": 0 }, "B": { "count": 0 }
            """, molecules: """{ "ring": "M1", "size": 24, "inside": [ { "structure": "A1-A1", "count": 1 }, { "structure": "B1-B1", "count": 3 } ] }, { "ring": "M1", "size": 24 }""", size: 30);
        var areas = Film(recipe, [0, 1], new Look { Fill = [("M", "mix")], Outline = [("A", "#ff0000"), ("B", "#0000ff")] }).scenes[0].Areas;
        var expected = (Colors.FromHex("#ff0000") + 3 * Colors.FromHex("#0000ff")) / 4;
        Assert.That(areas, Has.Length.EqualTo(2));
        Assert.That(areas.Count(a => (a.color - expected).Length() < 1e-4), Is.EqualTo(1), "one part of A and three of B");
        Assert.That(areas.Count(a => a.color.Y > 0.02), Is.EqualTo(1), "nothing inside: grey");
    }

    [Test]
    public void ATimeLapseHasNoTimeToPullAtomsIn()
    {
        var recipe = Make("""
            "A": { "count": 40 }, "B": { "count": 0 }
            """, molecules: """{ "structure": "B1-B1", "count": 8 }""", rules: "\"B1 + A0 -> B2-A1 @0.02\"");
        var look = new Look { Stretch = 1.3, Snap = 1.3 };
        Assert.That(Film(recipe, Every(4, 100), look).scenes.Any(s => s.Rings.Length > 0));
        var (scenes, truth) = Film(recipe, Every(60, 60), look);
        Assert.That(truth[^1].bonds, Has.Count.GreaterThan(truth[0].bonds.Count));
        Assert.That(scenes.All(s => s.Rings.Length == 0));
    }

    [Test]
    public void AMoleculeKeepsItsColourWhenItsFirstAtomLeaves()
    {
        // The chain loses the atom with the lowest number, which would otherwise decide about the colour.
        var recipe = Make("""
            "A": { "count": 0 }, "B": { "count": 0 }
            """, molecules: """{ "structure": "A1-B1-B1-B1", "count": 1 }""", rules: "\"A1-B1 -> A0 + B1 @0.05\"");
        var (scenes, truth) = Film(recipe, Every(5, 200), new Look { Outline = [("B", "own")], Smoothness = 1 });
        Assert.That(truth[0].bonds, Has.Count.EqualTo(3));
        Assert.That(truth[^10].bonds, Has.Count.EqualTo(2));
        Assert.That((scenes[^10].Outline[3] - scenes[0].Outline[3]).Length(), Is.LessThan(1e-4));
        Assert.That(scenes[^10].Outline[0], Is.EqualTo(default(Vector3)));
    }

    [Test]
    public void MoleculesStayTogetherInATimeLapse()
    {
        // The ring takes in atoms that were anywhere in the box a moment ago. Pulled the shorter way at that time, some would end up around the box.
        var recipe = Make("""
            "M": { "count": 160 }
            """, molecules: """{ "ring": "M1", "size": 12 }""", rules: "\"a:M1-b:M1 + c:M0 -> a:M1-c:M1-b:M1 @0.01\"", size: 24);
        var (scenes, truth) = Film(recipe, Every(200, 60), new Look { Smoothness = 6 });
        Assert.That(truth[^1].bonds, Has.Count.GreaterThan(40), "it grows");
        foreach (var scene in scenes)
        {
            var old = Enumerable.Range(0, scene.Bonds.Length / 2).Where(b => scene.Growth[2 * b].length > 0.999f).ToList();
            var long_ = old.Where(b => scene.Offset(scene.Position[scene.Bonds[2 * b].atom], scene.Position[scene.Bonds[2 * b + 1].atom]).Length() > 1.4f).ToList();
            Assert.That(long_, Has.Count.LessThanOrEqualTo(old.Count / 10), $"step {scene.Step}: stretched bonds");
        }
    }

    [Test]
    public void OnlyChosenMoleculesAreShownClearly()
    {
        var recipe = Make("""
            "A": { "count": 5, "color": "#ff0000" }, "B": { "count": 5, "color": "#00ff00" }
            """, molecules: """{ "structure": "A1-B1", "count": 2 }, { "structure": "A1-A1-A1", "count": 1 }""");
        bool[] Clear(params string[] highlight) => [.. Film(recipe, [0, 1], new Look { Highlight = highlight }).scenes[0].Solid!.Select(s => s > 0.5f)];
        bool[] Atoms(params int[] numbers) => [.. Enumerable.Range(0, Clear().Length).Select(numbers.Contains)];
        Assert.That(Clear("2+"), Is.EqualTo(Atoms(0, 1, 2, 3, 4, 5, 6)));
        Assert.That(Clear("3+"), Is.EqualTo(Atoms(4, 5, 6)));
        Assert.That(Clear("*B*"), Is.EqualTo(Atoms(0, 1, 2, 3)));
        Assert.That(Clear("*B*", "AAA"), Is.EqualTo(Atoms(0, 1, 2, 3, 4, 5, 6)));

        var plain = Film(recipe, [0, 1], new Look()).scenes[0].Color;
        Assert.That(plain[0], Is.EqualTo(plain[4]).And.Not.EqualTo(plain[1]), "colours of elements");
        var painted = Film(recipe, [0, 1], new Look { Paint = [("B", "own")], Elements = new Dictionary<string, string> { ["A"] = "#0000ff" } }).scenes[0].Color;
        Assert.That(painted[0], Is.Not.EqualTo(painted[2]), "each molecule with a B has its own colour");
        Assert.That(painted[4], Is.EqualTo(new Vector3(0, 0, 1)), "the others have the new colour of their element");
        Assert.That(() => new Motion(new Look { Paint = [("X", "own")] }, recipe), Throws.TypeOf<RecipeException>());
    }

    [Test]
    public void StrongerColoursAreForMoleculesOnly()
    {
        var recipe = Make("""
            "A": { "count": 2, "color": "#38bdf8" }, "B": { "count": 2, "color": "#ffffff" }
            """, molecules: """{ "structure": "A1-B1", "count": 1 }""");
        var scene = Film(recipe, [0, 1], new Look { Vivid = 2 }).scenes[0];
        static float Purity(Vector3 c) => 1 - Math.Min(c.X, Math.Min(c.Y, c.Z)) / Math.Max(c.X, Math.Max(c.Y, c.Z));
        void Same(Vector3 colour, string hex, string message = "") => Assert.That((colour - Colors.FromHex(hex)).Length(), Is.LessThan(1e-4), message);
        Same(scene.Color[0], "#38bdf8", "what loose atoms are drawn with");
        Assert.That(Purity(scene.Clear[0]), Is.GreaterThan(Purity(scene.Color[0])));
        Same(scene.Clear[1], "#ffffff", "white stays white");
        Same(Film(recipe, [0, 1], new Look()).scenes[0].Clear[0], "#38bdf8");

        scene = Film(recipe, [0, 1], new Look { Bonded = new Dictionary<string, string> { ["A"] = "#ff0000" } }).scenes[0];
        Same(scene.Color[0], "#38bdf8");
        Same(scene.Clear[0], "#ff0000");
        for (int k = 0; k <= 10; k++) // the hue stays
        {
            var c = Colors.Vivid(new(0.5f, 0.3f, 0.1f), 1 + 0.3f * k);
            Assert.That((c.Y - c.Z) / (c.X - c.Z), Is.EqualTo(0.5).Within(1e-3));
            Assert.That(Math.Min(c.X, Math.Min(c.Y, c.Z)), Is.GreaterThanOrEqualTo(0));
        }
    }

    [Test]
    public void LooseAtomsThatMeetLightUpBefore()
    {
        var recipe = Make("""
            "A": { "count": 40, "color": "#ff0000" }
            """, rules: "\"A0 + A0 -> A1-A1 @0.02\"");
        var (scenes, truth) = Film(recipe, Every(5, 60), new Look { Smoothness = 0.5, Stretch = 1 });
        int found = 0;
        for (int k = 20; k < 50; k++)
            foreach (var (a, b) in truth[k].bonds.Except(truth[k - 1].bonds))
            {
                found++;
                Assert.That(scenes[k - 8].Solid![a], Is.InRange(0.1, 0.95), "it is already visible");
                Assert.That(scenes[k + 5].Solid![b], Is.GreaterThan(0.95));
            }
        Assert.That(found, Is.Positive);
    }

    // ---------------------------------------------------------------- pictures

    [Test]
    public void TheBackgroundCanBeASliceOfSomeElements()
    {
        var recipe = Make("""
            "A": { "count": 1, "color": "#ffffff" }, "B": { "count": 1, "color": "#ffffff" }
            """, dim: 3);
        int Seen(int atom, float before, Look look, float layer)
        {
            var scene = Film(recipe, [0, 1], look).scenes[0];
            var view = new View { Width = 300, Height = 300, Centre = scene.Position[atom] - before * Vector3.UnitZ, Zoom = 2, Yaw = 0, Pitch = 0, Glow = 0, Frame = false, Faint = 0.3f, Layer = layer };
            return Brightness(new Renderer().Draw(scene, view), new(150, 150)) - Brightness(new Renderer().Draw(scene, view with { Faint = 0 }), new(150, 150));
        }
        Assert.That(Seen(0, 0, new Look(), 0), Is.GreaterThan(60));
        Assert.That(Seen(0, 0, new Look(), 4), Is.GreaterThan(60), "in the slice");
        Assert.That(Seen(0, 5, new Look(), 4), Is.LessThan(5), "before the slice");
        Assert.That(Seen(0, 5, new Look(), 0), Is.GreaterThan(30), "no slice");
        Assert.That(Seen(0, 0, new Look { Loose = ["B"] }, 0), Is.LessThan(5));
        Assert.That(Seen(1, 0, new Look { Loose = ["B"] }, 0), Is.GreaterThan(60));
    }

    static int Brightness(Image image, Vector2 at)
    {
        int best = 0;
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                var (r, g, b) = image[Math.Clamp((int)at.X + dx, 0, image.Width - 1), Math.Clamp((int)at.Y + dy, 0, image.Height - 1)];
                best = Math.Max(best, r + g + b);
            }
        return best;
    }

    [Test]
    public void TheBackgroundIsFaintAndMoleculesAreBright([Values(2, 3)] int dim)
    {
        var recipe = Make("""
            "A": { "count": 6, "color": "#ffffff" }
            """, molecules: """{ "structure": "A1-A1", "count": 1 }""", dim: dim);
        var scene = Film(recipe, [0, 1], new Look()).scenes[0];
        foreach (int atom in new[] { 0, 3 }) // one of the pair, and a free one
        {
            var middle = new Vector2(150, 150);
            var view = new View { Width = 300, Height = 300, Centre = scene.Position[atom], Zoom = 2, Glow = 0 };
            int bright = Brightness(new Renderer().Draw(scene, view), middle), dark = Brightness(new Renderer().Draw(scene, view with { Faint = 0 }), middle);
            if (atom == 0) Assert.That(bright, Is.GreaterThan(500));
            else Assert.That(bright, Is.InRange(dark + 60, 420));
        }
    }

    [Test]
    public void ThingsOutOfFocusBecomeBackground()
    {
        var recipe = Make("""
            "A": { "count": 0, "color": "#ffffff" }
            """, molecules: """{ "structure": "A1-A1-A1", "count": 4 }""");
        var scene = Film(recipe, [0, 1], new Look()).scenes[0];
        int far = Enumerable.Range(1, 3).Select(m => 3 * m).MaxBy(i => scene.Offset(scene.Position[0], scene.Position[i]).Length());
        var offset = scene.Offset(scene.Position[0], scene.Position[far]);
        Assume.That(offset.Length(), Is.GreaterThan(7));
        int At(float focus) => Brightness(new Renderer().Draw(scene, new View { Width = 400, Height = 400, Centre = scene.Position[0], Glow = 0, Focus = focus }), new(200 + 20 * offset.X, 200 - 20 * offset.Y));
        Assert.That(At(0), Is.GreaterThan(500));
        Assert.That(At(3), Is.LessThan(420));
    }

    [Test]
    public void ACutOpensTheWallButNotWhatIsBehindIt()
    {
        var recipe = Make("""
            "A": { "count": 0, "color": "#ffffff" }, "B": { "count": 0, "color": "#ffffff" }
            """, molecules: """{ "structure": "A1-A1", "count": 1 }, { "structure": "B1-B1", "count": 1 }""", dim: 3);
        var look = new Look { Open = ["A"] };
        var scene = Film(recipe, [0, 1], look).scenes[0];
        foreach (var (first, cutAway) in new[] { (0, true), (2, false) })
        {
            // The camera looks along the z axis, and the molecule lies 4 units before the middle.
            var middle = scene.Position[first] - 4 * Vector3.UnitZ;
            int Seen(float cut) => Brightness(new Renderer().Draw(scene, new View { Width = 300, Height = 300, Centre = middle, Zoom = 1.5f, Yaw = 0, Pitch = 0, Glow = 0, Frame = false, Cut = cut }), new(150, 150));
            Assert.That(Seen(0), Is.GreaterThan(200), "without a cut");
            Assert.That(Seen(1), cutAway ? Is.LessThan(120) : Is.GreaterThan(200), "cut to the middle");
        }
        Assert.That(() => new Motion(new Look { Open = ["X"] }, recipe).Scenes([new Engine(recipe, 1)], [(0, 0)]).ToList(), Throws.TypeOf<RecipeException>().With.Message.Contains("'X'"));
    }

    [Test]
    public void TextIsDrawnIntoTheVideo()
    {
        string path = Path.Combine(Path.GetTempPath(), $"chemlab-{Guid.NewGuid():N}.mp4");
        try
        {
            long[] sizes = [.. new[] { null, "hello" }.Select(text =>
            {
                string? ass = text is null ? null : $"""
                    [Script Info]
                    PlayResX: 320
                    PlayResY: 240
                    [V4+ Styles]
                    Format: Name, Fontname, Fontsize, PrimaryColour, Alignment
                    Style: S,Arial,60,&H00FFFFFF,5
                    [Events]
                    Format: Layer, Start, End, Style, Text
                    Dialogue: 0,0:00:00.00,0:00:09.00,S,{text}
                    """;
                using (var video = new VideoWriter(path, 320, 240, 10, subtitles: ass))
                {
                    for (int k = 0; k < 5; k++) video.Add(new Image(320, 240));
                    video.Finish();
                }
                return new FileInfo(path).Length;
            })];
            Assert.That(sizes[1], Is.GreaterThan(sizes[0] + 200), "black pictures with words need more space than black pictures");
            Assert.That(Directory.GetDirectories(Path.GetTempPath(), "chemlab-text-*").Where(d => Directory.GetCreationTimeUtc(d) > DateTime.UtcNow.AddSeconds(-1)), Is.Empty);
        }
        finally { File.Delete(path); }
    }

    static string Ask(string program, string arguments)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, UseShellExecute = false })!;
        string answer = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return answer.Trim();
    }

    [Test]
    public void ALargerPictureShowsTheSame([Values(1, 12)] float zoom)
    {
        var recipe = Make("""
            "A": { "count": 900, "color": "#ff8000" }, "B": { "count": 900, "color": "#4060ff" }
            """, rules: "\"A0 + B0 -> A1-B1 @0.002\"", size: 60);
        var scene = Film(recipe, Every(4, 40), new Look { Outline = [("A", "#40ff80")] }).scenes[30];
        var view = new View { Width = 1920, Height = 1080, Zoom = zoom, Faint = 0.5f };
        var small = new Renderer().Draw(scene, view);
        var large = new Renderer().Draw(scene, view with { Width = 3840, Height = 2160 });
        // Blocks of 8 x 8 pixels: lines, glow and shadows count, but not how sharp an edge is.
        double light = 0, apart = 0;
        for (int by = 0; by < 135; by++)
            for (int bx = 0; bx < 240; bx++)
            {
                double a = 0, b = 0;
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) { var (r, g, l) = small[bx * 8 + x, by * 8 + y]; a += r + g + l; }
                for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) { var (r, g, l) = large[bx * 16 + x, by * 16 + y]; b += r + g + l; }
                (a, b) = (a / 64 / 3, b / 256 / 3);
                light += a;
                apart += Math.Abs(a - b);
            }
        TestContext.Out.WriteLine($"zoom {zoom}: brightness {light / 32400:0.00}, apart {apart / 32400:0.000}");
        Assert.That(apart / light, Is.LessThan(0.01));
    }

    [Test]
    public void PiecesAreAppendedPictureByPicture()
    {
        string folder = Directory.CreateTempSubdirectory("chemlab-it's-").FullName;
        try
        {
            string[] parts = [.. Enumerable.Range(0, 3).Select(p =>
            {
                string part = Path.Combine(folder, $"{p}.mp4");
                using var video = new VideoWriter(part, 64, 48, 30, 4);
                for (int k = 0; k < 20; k++)
                {
                    var image = new Image(64, 48);
                    Array.Fill(image.Pixels, (byte)(20 + 3 * (20 * p + k)));
                    video.Add(image);
                }
                video.Finish();
                return part;
            })];
            string to = Path.Combine(folder, "all.mp4");
            VideoWriter.Append(parts, to);
            Ask("ffmpeg", $"-v error -i \"{to}\" -pix_fmt gray -f rawvideo \"{to}.raw\"");
            byte[] pixels = File.ReadAllBytes(to + ".raw");
            Assert.That(pixels, Has.Length.EqualTo(60 * 64 * 48));
            for (int k = 0; k < 60; k++) Assert.That((int)pixels[k * 64 * 48 + 64 * 24 + 32], Is.EqualTo(20 + 3 * k).Within(2), $"picture {k}");
            Assert.That(double.Parse(Ask("ffprobe", $"-v error -show_entries format=duration -of csv=p=0 \"{to}\""), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(2).Within(0.03));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public void VideosAreJoinedWithCrossfadesAndMusic()
    {
        string folder = Directory.CreateTempSubdirectory("chemlab-join-").FullName;
        try
        {
            string[] parts = [.. new[] { (30, 200), (40, 0), (50, 120) }.Select(((int pictures, int grey) p) =>
            {
                string part = Path.Combine(folder, $"{p.pictures}.mp4");
                using var video = new VideoWriter(part, 64, 48, 10, 10);
                var image = new Image(64, 48);
                Array.Fill(image.Pixels, (byte)p.grey);
                for (int k = 0; k < p.pictures; k++) video.Add(image);
                video.Finish();
                return part;
            })];
            string music = Path.Combine(folder, "music.wav"), to = Path.Combine(folder, "all.mp4");
            Ask("ffmpeg", $"-v error -f lavfi -i sine=frequency=440:duration=9 \"{music}\"");

            double length = VideoWriter.Join(parts, to, crossfade: 1, music: music);
            Assert.That(length, Is.EqualTo(10).Within(1e-9), "3 + 4 + 5 seconds, of which two are shared");
            Assert.That(Ask("ffprobe", $"-v error -count_frames -select_streams v -show_entries stream=nb_read_frames -of csv=p=0 \"{to}\""), Is.EqualTo("100"));
            Assert.That(double.Parse(Ask("ffprobe", $"-v error -select_streams a -show_entries stream=duration -of csv=p=0 \"{to}\""), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(10).Within(0.1), "the music starts again and ends with the pictures");

            Ask("ffmpeg", $"-v error -i \"{to}\" -pix_fmt gray -f rawvideo \"{to}.raw\"");
            byte[] pixels = File.ReadAllBytes(to + ".raw");
            int[] grey = [.. Enumerable.Range(0, 100).Select(k => (int)pixels[k * 64 * 48 + 64 * 24 + 32])];
            Assert.That(grey[..20], Is.All.EqualTo(200).Within(4));
            Assert.That(grey[25], Is.InRange(70, 130), "half way from the first to the second");
            Assert.That(grey[31..49], Is.All.LessThan(4));
            Assert.That(grey[61..], Is.All.EqualTo(120).Within(4));

            Assert.That(() => VideoWriter.Join(parts, parts[0], 1), Throws.TypeOf<RecipeException>(), "nothing is overwritten that is still needed");
            Assert.That(() => VideoWriter.Join(parts, to, 2), Throws.TypeOf<RecipeException>());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
