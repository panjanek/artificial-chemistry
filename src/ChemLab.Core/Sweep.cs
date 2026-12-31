using System.Globalization;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>A recipe with some changes.</summary>
/// <param name="Changes">Entries like "physics.temperature=1.2".</param>
/// <param name="WithoutRule">Index of a rule to leave out.</param>
/// <param name="Unseeded">Take the starting molecules apart into free atoms.</param>
public sealed record Variant(string Label, IReadOnlyList<string> Changes, int? WithoutRule = null, bool Unseeded = false)
{
    public Recipe Build(string recipeText, int seed)
    {
        var recipe = Recipe.Parse(recipeText, Changes.Append($"seed={seed}"));
        if (WithoutRule is { } rule) recipe.Rules.RemoveAt(rule);
        return Unseeded ? GrowthTest.Soup(recipe, keepEnvironment: true) : recipe;
    }
}

/// <param name="Replicator">A molecule that passed the growth test, or empty.</param>
/// <param name="Tracks">What became of each molecule that the sweep was asked to track.</param>
/// <param name="Error">Why the run failed; null if it did not.</param>
public sealed record SweepRun(int VariantNumber, Variant Variant, int Seed, string Folder, Summary? Summary, string Replicator, IReadOnlyList<Track> Tracks, string? Error)
{
    public Copying Copied => Summary?.Copied.FirstOrDefault() ?? new Copying("", 0, 0);
}

/// <summary>The number of molecules of one kind over a run.</summary>
/// <param name="Molecule">A name as in species.csv, or a pattern: '*' stands for any atoms and '?' for one.</param>
public sealed record Track(string Molecule, IReadOnlyList<(long step, int count)> Counts)
{
    long LastStep => Counts[^1].step;
    IEnumerable<int> SecondHalf => Counts.Where(c => c.step * 2 >= LastStep).Select(c => c.count);

    /// <summary>Average, lowest and highest number in the second half of the run, when it has had time to settle.</summary>
    public double Mean => SecondHalf.Average();
    public int Lowest => SecondHalf.Min();
    public int Highest => SecondHalf.Max();
    /// <summary>When the first one was seen; null if never.</summary>
    public long? First => Counts.Where(c => c.count > 0).Select(c => (long?)c.step).FirstOrDefault();
    /// <summary>
    /// Seen in the last tenth of the run. The last moment alone would not do: a strand that is just being copied has
    /// another structure, so a few living strands can all be invisible for a moment.
    /// </summary>
    public bool Alive => Counts.Any(c => c.step * 10 >= LastStep * 9 && c.count > 0);
    /// <summary>When the last one was seen, if they died out.</summary>
    public long? Gone => Alive ? null : Counts.Where(c => c.count > 0).Select(c => (long?)c.step).LastOrDefault();

    public static Regex Pattern(string molecule) =>
        new("^" + Regex.Escape(molecule).Replace(@"\*", "[A-Za-z-]*").Replace(@"\?", "(-?[A-Z][a-z]*)") + "$");
}

/// <summary>Runs many variants of one recipe at the same time, each with several random seeds, and compares them.</summary>
public static class Sweep
{
    /// <summary>
    /// All combinations of the given variations: "path=1,2,5", "path=0.8..1.4:4" (four values, evenly spaced) or
    /// "path=0.001..1:4log" (each larger than the last by the same factor). Entries joined by ';' change together:
    /// "path=1,2;other=5,6" gives two variants, not four.
    /// </summary>
    public static List<Variant> Grid(IEnumerable<string> variations)
    {
        var grid = new List<Variant> { new("unchanged", []) };
        foreach (string v in variations)
        {
            var entries = Split(v, ';').Select(ReadVariation).ToList();
            if (entries.Select(e => e.values.Count).Distinct().Count() > 1)
                throw new RecipeException($"entries joined by ';' change together, so they need equally many values, not {string.Join(" and ", entries.Select(e => e.values.Count))}: '{v}'");
            grid = grid.SelectMany(g => Enumerable.Range(0, entries[0].values.Count).Select(k => new Variant(
                string.Join(' ', entries.Select(e => $"{e.name}={e.values[k]}").Prepend(g.Changes.Count == 0 ? "" : g.Label)).TrimStart(),
                [.. g.Changes, .. entries.Select(e => $"{e.path}={e.values[k]}")]))).ToList();
        }
        return grid;
    }

    /// <summary>One variant with several changes, written as "no meal: rules.13=G1+B1 -> G1+B10; molecules.1.count=5".</summary>
    public static Variant Named(string text)
    {
        int colon = text.IndexOf(':');
        var changes = colon < 0 ? [] : Split(text[(colon + 1)..], ';');
        if (colon < 1 || text.IndexOf('=') < colon || changes.Any(c => c.IndexOf('=') < 1)) throw new RecipeException($"expected 'name: path=value; path=value', got '{text}'");
        return new Variant(text[..colon].Trim(), changes);
    }

    static (string path, string name, List<string> values) ReadVariation(string text)
    {
        var parts = text.Split('=', 2);
        if (parts.Length != 2 || parts[1].Trim() == "") throw new RecipeException($"expected path=value,value,... or path=from..to:count, got '{text}'");
        // "physics.temperature" is clear without its first part, but "rules.3" is not.
        var path = parts[0].Split('.');
        string name = path.Length == 1 || !path[1].Any(char.IsLetter) ? parts[0] : string.Join('.', path[1..]);
        return (parts[0], name, Values(parts[1]));
    }

    /// <summary>The recipe without each of its rules in turn, and without its starting molecules.</summary>
    public static List<Variant> Controls(Recipe recipe)
    {
        var controls = recipe.Rules.Select((rule, i) => new Variant($"without rule {i + 1}: {rule}", [], WithoutRule: i)).Where(v => !RuleSet.IsOff(recipe.Rules[v.WithoutRule!.Value])).ToList();
        if (recipe.Molecules.Any(m => m.Count > 0)) controls.Add(new Variant("without starting molecules", [], Unseeded: true));
        return controls;
    }

    static List<string> Values(string text)
    {
        var range = Regex.Match(text, @"^([^,\[\]]+?)\.\.([^,\[\]]+?):(\d+)(log)?$");
        if (range.Success)
        {
            bool log = range.Groups[4].Success;
            double Number(int g) => double.TryParse(range.Groups[g].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ? x : throw new RecipeException($"'{range.Groups[g].Value}' is not a number");
            double from = Number(1), to = Number(2);
            int count = int.Parse(range.Groups[3].Value);
            if (count is < 2 or > 1000) throw new RecipeException("a range needs between 2 and 1000 values");
            if (log && (from <= 0 || to <= 0)) throw new RecipeException("a range with 'log' needs numbers above 0");
            return Enumerable.Range(0, count).Select(i => i / (count - 1.0)).Select(t => log ? from * Math.Pow(to / from, t) : from + (to - from) * t)
                .Select(x => x.ToString("G4", CultureInfo.InvariantCulture)).Select(x => double.Parse(x, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)).ToList();
        }
        var values = Split(text, ',');
        if (values.Contains("")) throw new RecipeException($"cannot read the values '{text}'");
        return values;
    }

    /// <summary>Cuts a text at each separator, except inside brackets and quotes.</summary>
    internal static List<string> Split(string text, char separator)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        bool quoted = false;
        for (int i = 0; i <= text.Length; i++)
        {
            bool end = i == text.Length;
            char c = end ? separator : text[i];
            if (c == '"') quoted = !quoted;
            else if (quoted && !end) continue;
            else if (c is '[' or '{') depth++;
            else if (c is ']' or '}') depth--;
            else if (end || (c == separator && depth == 0)) { parts.Add(text[start..i].Trim()); start = i + 1; }
        }
        return parts;
    }

    /// <summary>Reports mistakes in any variant before time is spent or earlier results are replaced.</summary>
    public static void Check(string recipeText, IEnumerable<Variant> variants)
    {
        foreach (var v in variants)
        {
            try { _ = new RuleSet(v.Build(recipeText, 1)); }
            catch (RecipeException e) { throw new RecipeException($"{v.Label}: {e.Message}"); }
        }
    }

    /// <summary>Runs every variant with the seeds 1, 2, ... and keeps each run in its own folder below the given one.</summary>
    /// <param name="testGrowth">Run the growth test on molecules that were copied from parent to child.</param>
    /// <param name="track">Molecules to count throughout each run; see <see cref="Track"/>.</param>
    /// <param name="atEnd">Shown the final state of each run; called from several threads.</param>
    public static List<SweepRun> Run(string recipeText, IReadOnlyList<Variant> variants, int seeds, string folder, bool replace, int parallel, bool testGrowth = true,
        Action<SweepRun>? progress = null, Action<int, int, Engine>? atEnd = null, IReadOnlyList<string>? track = null)
    {
        Check(recipeText, variants);
        var patterns = (track ?? []).Select(Track.Pattern).ToArray();
        var runs = new SweepRun[variants.Count * seeds];
        var gate = new Lock();
        // One seed of every variant first, so that a sweep that is stopped early still says something about all of them.
        Parallel.For(0, runs.Length, new ParallelOptions { MaxDegreeOfParallelism = parallel }, k =>
        {
            var (variant, seed) = (k % variants.Count, 1 + k / variants.Count);
            var recipe = variants[variant].Build(recipeText, seed);
            var run = new SweepRun(variant + 1, variants[variant], seed, $"v{variant + 1:00}-s{seed}", null, "", [], null);
            var counts = patterns.Select(_ => new List<(long, int)>()).ToArray();
            void Count(Progress p)
            {
                for (int t = 0; t < counts.Length; t++) counts[t].Add((p.Step, p.Analysis.Species.Where(s => patterns[t].IsMatch(s.Key)).Sum(s => s.Value.count)));
            }
            try
            {
                var target = RunFolder.Create(Path.Combine(folder, run.Folder), recipe, replace);
                var summary = target.Start(recipe, 1, Count, visits: atEnd is null ? null : new Visits([recipe.Steps], e => atEnd(variant, seed, e)));
                run = run with { Summary = summary, Tracks = [.. counts.Select((c, t) => new Track(track![t], c))] };
                if (testGrowth && summary.Copied.Any(c => c.Generations >= 2)) run = run with { Replicator = FindReplicator(target, recipe) };
            }
            catch (Exception e) { run = run with { Error = e is RecipeException ? e.Message : $"{e.GetType().Name}: {e.Message}" }; } // the other runs are still worth having
            lock (gate)
            {
                runs[variant * seeds + seed - 1] = run;
                progress?.Invoke(run);
            }
        });
        return [.. runs];
    }

    /// <summary>
    /// The most often copied molecule of a finished run that passes the growth test, or an empty text. Up to three trials,
    /// since a few strands can get stuck by bad luck, while a molecule that cannot copy itself does not pass by luck.
    /// </summary>
    static string FindReplicator(RunFolder folder, Recipe recipe)
    {
        using var end = folder.LoadSnapshot(recipe, 1);
        var analysis = new MoleculeAnalysis(end);
        foreach (var c in end.Family.Copied.Where(c => c.Generations >= 2).Take(2))
        {
            if (folder.FindSpecimen(recipe, end, analysis, c.Species) is not { } specimen) continue;
            for (int k = 0; k < 3; k++)
                if (GrowthTest.Judge(specimen, [GrowthTest.Try(recipe, specimen, recipe.Seed + 1000 * k, 2 * recipe.Steps)]).CopiesItself) return specimen.Name;
        }
        return "";
    }

    // ---------------------------------------------------------------- tables

    /// <summary>What the variants are compared by.</summary>
    public static readonly (string name, Func<SweepRun, double> value)[] Measures =
    [
        ("molecules", r => r.Summary!.Molecules), ("largest", r => r.Summary!.Largest), ("meanSize", r => r.Summary!.MeanSize), ("rings", r => r.Summary!.Rings),
        ("loops", r => r.Summary!.Loops), ("kinds", r => r.Summary!.SpeciesCount), ("freeAtoms", r => r.Summary!.FreeAtoms), ("reactions", r => r.Summary!.Reactions),
        ("copies", r => r.Copied.Copies), ("generations", r => r.Copied.Generations), ("heredity", r => r.Summary!.Heredity.Bits),
        ("cells", r => r.Summary!.Cells), ("divisions", r => r.Summary!.Divisions), ("completeDivisions", r => r.Summary!.CompleteDivisions),
        ("traitPercent", r => 100 * r.Summary!.Selection?.Last ?? 0), ("betweenCells", r => 100 * r.Summary!.Selection?.Between ?? 0), ("insideCells", r => 100 * r.Summary!.Selection?.Inside ?? 0),
    ];

    /// <summary>One line per run.</summary>
    public static string RunTable(IEnumerable<SweepRun> runs)
    {
        var tracked = Tracked(runs);
        return Lines(runs.Select(r => new[] { r.VariantNumber.ToString(), r.Variant.Label, r.Seed.ToString(), r.Folder }
            .Concat(Measures.Select(m => r.Summary is null ? "" : Text(m.value(r))))
            .Concat([r.Summary?.MostCommon.FirstOrDefault()?.Species ?? "", r.Summary?.MostCommon.FirstOrDefault()?.Count.ToString() ?? "", r.Copied.Species, r.Replicator, r.Error ?? ""])
            .Concat(tracked.SelectMany((_, k) => r.Tracks.Count == 0 ? ["", "", "", "", ""]
                : new[] { Text(r.Tracks[k].Mean), r.Tracks[k].Lowest.ToString(), r.Tracks[k].Highest.ToString(), r.Tracks[k].First?.ToString() ?? "", r.Tracks[k].Gone?.ToString() ?? "" })))
            .Prepend(["variant", "label", "seed", "folder", .. Measures.Select(m => m.name), "commonest", "commonestCount", "copied", "replicator", "error",
                .. tracked.SelectMany(t => new[] { t, t + "Min", t + "Max", t + "First", t + "Gone" })]));
    }

    /// <summary>The tracked molecules over time: one line per run and moment, one column per molecule.</summary>
    public static string TrackTable(IEnumerable<SweepRun> runs) => Lines(
        runs.Where(r => r.Tracks.Count > 0).SelectMany(r => r.Tracks[0].Counts.Select((c, i) =>
            new[] { r.VariantNumber.ToString(), r.Seed.ToString(), c.step.ToString() }.Concat(r.Tracks.Select(t => t.Counts[i].count.ToString()))))
            .Prepend(["variant", "seed", "step", .. Tracked(runs)]));

    static string[] Tracked(IEnumerable<SweepRun> runs) => [.. runs.Select(r => r.Tracks).FirstOrDefault(t => t.Count > 0, []).Select(t => t.Molecule)];

    /// <summary>One line per variant: average, lowest and highest value over the seeds, and whether it differs from the first variant.</summary>
    public static string VariantTable(IEnumerable<SweepRun> runs)
    {
        var groups = runs.GroupBy(r => r.VariantNumber).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var tracked = Tracked(runs);
        var measures = Measures.Concat(tracked.Select((t, k) => (name: t, value: (Func<SweepRun, double>)(r => r.Tracks[k].Mean)))).ToList();
        return Lines(groups.Select(g =>
        {
            var good = g.Where(r => r.Summary is not null).ToList();
            var cells = new List<string> { g[0].VariantNumber.ToString(), g[0].Variant.Label, good.Count.ToString() };
            foreach (var (_, value) in measures)
            {
                if (good.Count == 0) { cells.AddRange(["", "", "", ""]); continue; }
                cells.AddRange([Text(good.Average(value)), Text(good.Min(value)), Text(good.Max(value)), Differs(g, groups[0], value) ? "yes" : ""]);
            }
            return cells.Append(good.Count(r => r.Replicator != "").ToString()).Append(string.Join(" ", good.Select(r => r.Replicator).Where(r => r != "").Distinct()))
                .Concat(tracked.Select((_, k) => good.Count(r => r.Tracks[k].Alive).ToString()));
        }).Prepend(["variant", "label", "runs", .. measures.SelectMany(m => new[] { m.name, m.name + "Min", m.name + "Max", m.name + "Differs" }), "runsWithReplicator", "replicators",
            .. tracked.Select(t => "runsWith" + t)]));
    }

    /// <summary>
    /// True if all values of one group lie above all values of the other. See <see cref="ChanceOfDifference"/> for how much
    /// that means. With fewer than three seeds it says nothing and is false.
    /// </summary>
    public static bool Differs(IEnumerable<SweepRun> group, IEnumerable<SweepRun> reference, Func<SweepRun, double> value)
    {
        var a = group.Where(r => r.Summary is not null).Select(value).ToList();
        var b = reference.Where(r => r.Summary is not null).Select(value).ToList();
        return a.Count >= 3 && b.Count >= 3 && (a.Min() > b.Max() || a.Max() < b.Min());
    }

    /// <summary>
    /// Among how many comparisons of two variants without any real difference <see cref="Differs"/> is true once by chance:
    /// 10 with three seeds, 35 with four, 126 with five.
    /// </summary>
    public static double ChanceOfDifference(int seeds) => Enumerable.Range(1, seeds).Aggregate(1.0, (ways, k) => ways * (seeds + k) / k) / 2;

    static string Text(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    static string Lines(IEnumerable<IEnumerable<string>> rows) => string.Concat(rows.Select(r => string.Join(",", r.Select(Cell)) + "\n"));
    static string Cell(string text) => text.AsSpan().ContainsAny(",\"\n") ? $"\"{text.Replace("\"", "\"\"").Replace("\n", " ")}\"" : text;
}
