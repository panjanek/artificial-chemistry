using System.Diagnostics;
using ChemLab;

/// <summary>Speed of three typical kinds of system, in microseconds per step and nanoseconds per atom and step.</summary>
static class Bench
{
    static string[] changes = [];

    public static void Run(Options o)
    {
        o.Allow("atoms", "threads", "seconds", "set");
        changes = o.All("set").ToArray();
        var sizes = o.List("atoms", 1500, 10_000, 50_000, 200_000);
        var threads = o.List("threads", 1, 4, Engine.SuggestThreads(int.MaxValue / 2));
        double seconds = o.Number("seconds", 1);
        Console.WriteLine($"{Environment.ProcessorCount} logical processors; microseconds per step (nanoseconds per atom)");
        Console.WriteLine($"{"",-14}{"atoms",8}{"neighbours",12}{"rebuild",9}" + string.Concat(threads.Select(t => $"{t + (t == 1 ? " thread" : " threads"),20}")));
        foreach (var (name, make) in new (string, Func<int, Recipe>)[] { ("replicators 2D", n => Soup(n, 2)), ("replicators 3D", n => Soup(n, 3)), ("polymer 2D", Polymer), ("lipids 3D", Lipids) })
            foreach (int n in sizes)
            {
                var recipe = make(n);
                string row = "";
                double neighbours = 0, every = 0;
                foreach (int t in threads)
                {
                    using var engine = new Engine(recipe, t);
                    var clock = Stopwatch.StartNew();
                    while (clock.Elapsed.TotalSeconds < seconds * 0.4) engine.Run(20); // warm up
                    long first = engine.Step, rebuilds = engine.RebuildCount;
                    clock.Restart();
                    while (clock.Elapsed.TotalSeconds < seconds) engine.Run(20);
                    double us = clock.Elapsed.TotalMicroseconds / (engine.Step - first);
                    row += $"{$"{us:0.0} ({us * 1000 / engine.AtomCount:0.0})",20}";
                    neighbours = engine.NeighboursPerAtom;
                    every = (engine.Step - first) / (double)Math.Max(1, engine.RebuildCount - rebuilds);
                }
                Console.WriteLine($"{name,-14}{n,8}{neighbours,12:0.0}{every,9:0.0}{row}");
            }
    }

    static float Side(int atoms, double density, int dim) => (float)Math.Pow(atoms / density, 1.0 / dim);

    static Recipe Build(int dim, float side, string body) => Recipe.Parse($$"""
        { "space": { "dim": {{dim}}, "size": [{{string.Join(",", Enumerable.Repeat(side, dim))}}] }, {{body}} }
        """, changes);

    /// <summary>Free atoms and growing numbers of short strands.</summary>
    static Recipe Soup(int n, int dim)
    {
        int seeds = Math.Max(1, n / 60), each = (n - 4 * seeds) / 4;
        return Build(dim, Side(n, dim == 2 ? 0.42 : 0.19, dim), $$"""
            "physics": { "freeRepulsion": 0.1 },
            "elements": { "A": { "count": {{each}} }, "B": { "count": {{each}} }, "E": { "count": {{each}} }, "F": { "count": {{n - 4 * seeds - 3 * each}} } },
            "molecules": [ { "structure": "E8-A1-B1-F1", "count": {{seeds}} } ],
            "rules": [ "E8+E0 -> E4-E3", "x4-y1 -> x2-y5", "x5+x0 -> x7-x6", "x7-x6 -> x5+x0 @0.01", "x3~y6 -> x2-y3", "x7-y3 -> x4-y3", "F4-F3 -> F8+F8", "x2-y8 -> x9-y1", "x9-y9 -> x8+y8" ]
            """);
    }

    static Recipe Polymer(int n) => Build(2, Side(n, 0.25, 2), $$"""
        "physics": { "stiffness": 10 }, "elements": { "A": { "count": 0 } },
        "molecules": [ { "structure": "{{string.Join("-", Enumerable.Repeat("A1", 10))}}", "count": {{n / 10}} } ],
        "rules": [ "A1 + A1 -> A1-A1 @1e-9" ]
        """);

    static Recipe Lipids(int n) => Build(3, Side(n, 0.13, 3), $$"""
        "physics": { "stiffness": 10 }, "elements": { "H": { "count": 0 }, "T": { "count": 0 } },
        "molecules": [ { "structure": "H0-T0-T0", "count": {{n / 3}} } ],
        "attraction": [ { "between": ["T", "T"], "strength": 0.91, "range": 1.6 } ]
        """);
}
