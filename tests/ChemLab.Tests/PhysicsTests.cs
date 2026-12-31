using System.Numerics;
using NUnit.Framework;

namespace ChemLab.Tests;

[Parallelizable(ParallelScope.All)]
public class PhysicsTests
{
    static Recipe Mixture(int dim, bool attract, bool soft, int seed = 1) => Recipe.Parse($$"""
        {
          "seed": {{seed}},
          "space": { "dim": {{dim}}, "size": [{{(dim == 2 ? "22, 17" : "9, 11, 8")}}] },
          "physics": { "stiffness": 10, "tension": {{(soft ? 1.05 : 1)}}, "freeRepulsion": {{(soft ? 0.1 : 1)}}, "freeAttraction": {{(soft ? 0.3 : 1)}} },
          "elements": { "A": { "count": 40 }, "B": { "count": 37 }, "C": { "count": 50, "state": 1{{(soft ? """, "stiffness": 40, "tension": 0.95""" : "")}} } },
          "attraction": [ {{(attract ? """{ "between": ["A", "B"], "strength": 1.5, "range": 1.2 }, { "between": ["B", "B"], "strength": 0.7, "range": 0.4 }, { "between": ["A", "C"], "strength": -0.9, "range": 0.8 }""" : "")}} ],
          "molecules": [ { "structure": "A1-B1-C1-A1-A1", "count": 8 }, { "ring": "B2", "size": 6, "count": 2 } ],
          "rules": [ "A0 + B0 -> A1-B1 @0.01" ]
        }
        """);

    /// <summary>A plain double-precision reference that looks at every pair of atoms.</summary>
    static Vector3[] SlowForces(Engine e)
    {
        var p = e.Recipe.Physics;
        var force = new (double x, double y, double z)[e.AtomCount];
        void Push(int i, int j, Func<double, double> law)
        {
            // The periodic wrap-around is done here in the ordinary way, without the engine's integer trick.
            Vector3 a = e.Position(i), b = e.Position(j);
            double Wrap(double d, int axis) => e.BoxSize[axis] == 1 ? 0 : d - e.BoxSize[axis] * Math.Round(d / e.BoxSize[axis]);
            double x = Wrap((double)a.X - b.X, 0), y = Wrap((double)a.Y - b.Y, 1), z = Wrap((double)a.Z - b.Z, 2);
            double r = Math.Sqrt(x * x + y * y + z * z), f = law(r) / r;
            force[i] = (force[i].x + f * x, force[i].y + f * y, force[i].z + f * z);
            force[j] = (force[j].x - f * x, force[j].y - f * y, force[j].z - f * z);
        }
        bool Free(int i) => e.BondCount(i) == 0 && e.StateOf(i) == 0;
        for (int i = 0; i < e.AtomCount; i++)
        {
            for (int j = 0; j < i; j++)
            {
                string a = e.Rules.Elements[e.ElementOf(i)], b = e.Rules.Elements[e.ElementOf(j)];
                bool free = Free(i) || Free(j);
                Push(i, j, r => r < 1 ? p.Repulsion * (free ? p.FreeRepulsion : 1) * (1 - r) : 0);
                foreach (var w in e.Recipe.Attraction)
                    if ((w.Between[0], w.Between[1]) == (a, b) || (w.Between[1], w.Between[0]) == (a, b))
                        Push(i, j, r => r > 1 && r < 1 + w.Range ? -w.Strength * (free ? p.FreeAttraction : 1) * Math.PI / (2 * w.Range) * Math.Sin(Math.PI * (r - 1) / w.Range) : 0);
            }
            for (int k = 0; k < e.BondCount(i); k++)
                if (e.Bond(i, k) < i) Push(i, e.Bond(i, k), r => p.BondStrength * (p.BondLength - r));
            var middle = e.Recipe.Elements[e.Rules.Elements[e.ElementOf(i)]];
            if (e.BondCount(i) == 2) Push(e.Bond(i, 0), e.Bond(i, 1), r => (middle.Stiffness ?? p.Stiffness) * (2 * p.BondLength * (middle.Tension ?? p.Tension) - r));
        }
        return force.Select(f => new Vector3((float)f.x, (float)f.y, (float)f.z)).ToArray();
    }

    [Test]
    public void ForcesMatchTheSlowReference([Values(2, 3)] int dim, [Values] bool attract, [Values] bool soft)
    {
        using var e = new Engine(Mixture(dim, attract, soft));
        for (int round = 0; round < 5; round++)
        {
            e.Run(40);
            var expected = SlowForces(e);
            var actual = e.ComputeForces();
            for (int i = 0; i < e.AtomCount; i++) Assert.That((actual[i] - expected[i]).Length(), Is.LessThan(0.02), $"atom {i}: {actual[i]} instead of {expected[i]}");
        }
        Assert.That(e.RebuildCount, Is.GreaterThan(5), "the neighbour lists should have been renewed during the test");
    }

    [Test]
    public void TensionKeepsChainsStraight()
    {
        double Straightness(double tension)
        {
            using var e = new Engine(Recipe.Parse($$"""
                { "space": { "size": [60, 60] }, "physics": { "stiffness": 100, "tension": {{tension.ToString(System.Globalization.CultureInfo.InvariantCulture)}} },
                  "elements": { "A": { } }, "molecules": [ { "structure": "A1-A1-A1-A1-A1-A1-A1-A1-A1-A1", "count": 20 } ] }
                """));
            e.Run(2000);
            double sum = 0;
            int count = 0;
            for (int round = 0; round < 20; round++, e.Run(100))
                for (int i = 0; i < e.AtomCount; i++)
                {
                    if (e.BondCount(i) != 2) continue;
                    sum -= Vector3.Dot(Vector3.Normalize(e.Offset(i, e.Bond(i, 0))), Vector3.Normalize(e.Offset(i, e.Bond(i, 1))));
                    count++;
                }
            return sum / count;
        }
        Assert.That(1 - Straightness(1.1), Is.LessThan(0.7 * (1 - Straightness(1))), "it bends clearly less");
    }

    [Test]
    public void ForcesCancelOut([Values(2, 3)] int dim)
    {
        using var e = new Engine(Mixture(dim, true, true));
        e.Run(100);
        var total = e.ComputeForces().Aggregate(Vector3.Zero, (a, b) => a + b);
        Assert.That(total.Length(), Is.LessThan(0.02));
    }

    [Test]
    public void TemperatureIsKept([Values(2, 3)] int dim, [Values(0.5, 1.0)] double temperature)
    {
        var recipe = Mixture(dim, true, false);
        recipe.Physics.Temperature = (float)temperature;
        using var e = new Engine(recipe);
        e.Run(2000);
        double sum = 0;
        for (int i = 0; i < 1000; i++) { e.Run(10); sum += e.Temperature(); }
        Assert.That(sum / 1000, Is.EqualTo(temperature).Within(5).Percent);
    }

    /// <summary>Free atoms must spread as theory says: mean squared displacement = 2 d D t with D = temperature / friction.</summary>
    [Test]
    public void DiffusionMatchesTheory([Values(2, 3)] int dim, [Values(1, 4)] int friction)
    {
        // Elements can have their own friction, but it only counts for atoms that are not loose.
        var recipe = Recipe.Parse($$"""
            { "space": { "dim": {{dim}}, "size": [{{string.Join(",", Enumerable.Repeat(40, dim))}}] }, "physics": { "repulsion": 0, "friction": {{friction}} },
              "elements": { "A": { "count": 4000, "friction": 50 }, "B": { "count": 4000, "state": 1 }, "C": { "count": 4000, "state": 1, "friction": {{3 * friction}} } } }
            """);
        using var e = new Engine(recipe);
        e.Run(1000);
        var last = new Vector3[e.AtomCount];
        var moved = new Vector3[e.AtomCount];
        for (int i = 0; i < e.AtomCount; i++) last[e.Id(i)] = e.Position(i);
        const int rounds = 100, steps = 20;
        for (int k = 0; k < rounds; k++)
        {
            e.Run(steps);
            for (int i = 0; i < e.AtomCount; i++)
            {
                var d = e.Position(i) - last[e.Id(i)];
                last[e.Id(i)] = e.Position(i);
                moved[e.Id(i)] += d - 40 * new Vector3(MathF.Round(d.X / 40), MathF.Round(d.Y / 40), dim == 3 ? MathF.Round(d.Z / 40) : 0);
            }
        }
        var elementOf = Enumerable.Range(0, e.AtomCount).ToDictionary(e.Id, e.ElementOf);
        double t = rounds * steps * recipe.Physics.Dt;
        foreach (var (element, g) in new[] { (0, (double)friction), (1, friction), (2, 3 * friction) })
        {
            double expected = 2 * dim / g * (t - (1 - Math.Exp(-g * t)) / g);
            Assert.That(moved.Where((_, id) => elementOf[id] == element).Average(m => (double)m.LengthSquared()), Is.EqualTo(expected).Within(6).Percent);
            for (int d = 0; d < dim; d++) Assert.That(moved.Where((_, id) => elementOf[id] == element).Average(m => (double)m[d]), Is.EqualTo(0).Within(5 * Math.Sqrt(expected / dim / 4000)), "drift");
        }
    }

    [Test]
    public void NeighbourListsMissNothing([Values(2, 3)] int dim, [Values(1, 3)] int boxes)
    {
        // Small boxes are the hard case: the search range then covers the whole box.
        var recipe = Recipe.Parse($$"""
            { "space": { "dim": {{dim}}, "size": [{{string.Join(",", Enumerable.Repeat(4.5 * boxes, dim))}}] }, "physics": { "skin": 0.6 },
              "elements": { "A": { "count": {{(dim == 2 ? 14 : 40) * boxes * boxes}} }, "B": { "count": 9 } },
              "attraction": [ { "between": ["A", "A"], "strength": 0.5, "range": 0.6 } ] }
            """);
        using var e = new Engine(recipe);
        for (int round = 0; round < 20; round++)
        {
            e.Run(25);
            var expected = SlowForces(e);
            var actual = e.ComputeForces();
            for (int i = 0; i < e.AtomCount; i++) Assert.That((actual[i] - expected[i]).Length(), Is.LessThan(0.02));
        }
    }

    [Test]
    public void TooSmallBoxIsRefused() => Assert.Throws<RecipeException>(() => new Engine(Recipe.Parse(
        """{ "space": { "size": [2.2, 20] }, "elements": { "A": { "count": 4 } } }""")).Dispose());
}
