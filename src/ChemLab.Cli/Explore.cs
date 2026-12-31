using System.Diagnostics;
using System.Globalization;
using ChemLab;

/// <summary>The commands that compare runs and look for molecules that copy themselves.</summary>
static class Explore
{
    static int Cores => Math.Max(1, Environment.ProcessorCount * 3 / 4);

    // ---------------------------------------------------------------- family

    public static void Family(Options o)
    {
        o.Allow();
        var (folder, _) = RunFolder.Open(o.Target("a run folder"));
        var events = folder.ReadFamily();
        long lastStep = folder.SnapshotSteps().LastOrDefault();
        var births = events.Where(e => e.Event != "end").ToDictionary(e => e.Id);
        if (births.Count == 0)
        {
            Console.WriteLine("no molecule was built on another one, so there is no family tree");
            return;
        }
        var born = births.Values.Where(e => e.Event is "copy" or "variant").ToList();
        Console.WriteLine($"{born.Count} molecules were built on a parent: {born.Count(e => e.Event == "copy")} exact copies, {born.Count(e => e.Event == "variant")} variants");
        foreach (var s in born.Where(e => e.Event == "copy").GroupBy(e => e.Species).OrderByDescending(s => s.Count()).Take(8))
            Console.WriteLine($"  {s.Key}: {s.Count()} copies, up to {s.Max(e => e.Generation)} generations in a row, first at step {s.Min(e => e.Step):#,0}");
        var changes = born.Where(e => e.Event == "variant" && births.ContainsKey(e.Parent)).GroupBy(e => $"{births[e.Parent].Species} -> {e.Species}").OrderByDescending(g => g.Count()).ToList();
        if (changes.Count > 0) Console.WriteLine("  most frequent changes: " + string.Join(", ", changes.Take(6).Select(g => $"{g.Key} ({g.Count()})")));

        // Which founders have living descendants?
        var founder = new Dictionary<int, int>();
        foreach (var e in births.Values.OrderBy(e => e.Id)) founder[e.Id] = founder.GetValueOrDefault(e.Parent, e.Id);
        var ended = events.Where(e => e.Event == "end").Select(e => e.Id).ToHashSet();
        var lines = births.Keys.Where(id => !ended.Contains(id)).GroupBy(id => founder[id]).OrderByDescending(g => g.Count()).ToList();
        Console.WriteLine($"  {founder.Values.Distinct().Count()} families, {lines.Count} of them still exist. Largest: "
            + string.Join(", ", lines.Take(5).Select(g => $"{births[g.Key].Species} #{g.Key} with {g.Count()} members")));
        FamilyTree.Draw(events, lastStep).SavePng(folder.File("family.png"));
        Console.WriteLine($"  tree saved in {folder.File("family.png")}");
    }

    // ---------------------------------------------------------------- growth

    public static void Growth(Options o)
    {
        o.Allow("molecule", "with", "at", "candidates", "copies", "seeds", "steps", "parallel");
        var (folder, recipe) = RunFolder.Open(o.Target("a run folder"));
        var snapshots = folder.SnapshotSteps();
        if (snapshots.Count == 0) throw new RecipeException($"{folder.Path} has no finished run");
        long at = o.Whole("at", snapshots[^1]);
        var specimens = new List<Specimen>();
        var company = new List<Companion>();
        var copied = new List<Companion>();
        foreach (var engine in folder.Replay(recipe, [at]))
        {
            var analysis = new MoleculeAnalysis(engine);
            var names = o.All("molecule").ToList();
            if (names.Count == 0) names = GrowthTest.Candidates(engine, analysis, Positive("candidates", 4));
            if (names.Count == 0) throw new RecipeException($"at step {at} there is no molecule that occurs at least three times");
            foreach (string name in names) specimens.Add(Find(name));
            foreach (string other in o.All("with"))
            {
                var parts = other.Split(" x");
                int count = parts.Length == 1 ? Math.Max(1, analysis.Species.GetValueOrDefault(parts[0]).count)
                    : parts.Length == 2 && int.TryParse(parts[1], out int n) && n > 0 ? n : throw new RecipeException($"--with needs a molecule such as EBF or 'EBF x50', got '{other}'");
                company.Add(new Companion(Find(parts[0]), count));
            }
            if (company.Count == 0) copied = GrowthTest.Copied(engine, analysis);

            Specimen Find(string name) => folder.FindSpecimen(recipe, engine, analysis, name) ?? throw new RecipeException($"there is no molecule {name} at step {at}; choose another moment with --at");
        }
        var clock = Stopwatch.StartNew();
        var results = GrowthTest.Run(recipe, specimens, Positive("seeds", 3), Math.Max(1, o.Whole("steps", 2 * recipe.Steps)), Positive("copies", 4), Positive("parallel", Cores), company, copied);
        foreach (var r in results)
        {
            Console.WriteLine($"{r.Molecule}: {r.Verdict}");
            if (r.Form.Length <= 100) Console.WriteLine($"  tested as {r.Form}" + (r.Company == "" ? "" : $", with {r.Company} from the start"));
            foreach (var t in r.Trials.Where(t => t.Placed > 0))
                Console.WriteLine($"  seed {t.Seed}: {t.Placed} became {(t.Multiplied ? "" : "at most ")}{t.Seeded} in {t.Steps:#,0} steps"
                    + (t.Multiplied ? $", {t.Control} without them, {t.Loose} from their loose atoms" : "") + (t.Generations > 0 ? $"; {t.Generations} generations of copies" : ""));
        }
        folder.SaveJson("growth.json", results);
        Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s, saved in {folder.File("growth.json")}");

        int Positive(string name, int otherwise) => (int)Math.Max(1, o.Whole(name, otherwise));
    }

    // ---------------------------------------------------------------- sweep

    public static void SweepRecipe(Options o)
    {
        o.Allow("vary", "variant", "controls", "seeds", "steps", "set", "out", "force", "parallel", "no-growth", "quiet", "track");
        string path = o.Target("a recipe file");
        var changes = o.All("set").ToList();
        if (o.Text("steps") is not null) changes.Add("steps=" + o.Whole("steps", 0));
        var recipe = Recipe.Load(path, changes);
        var variants = Sweep.Grid(o.All("vary"));
        if ((o.Has("controls") || o.Has("variant")) && variants[0].Changes.Count > 0) variants.Insert(0, new Variant("unchanged", []));
        variants.AddRange(o.All("variant").Select(Sweep.Named));
        if (o.Has("controls")) variants.AddRange(Sweep.Controls(recipe));
        var track = o.All("track").SelectMany(t => t.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct().ToList();
        int seeds = (int)Math.Max(1, o.Whole("seeds", 4)), parallel = (int)Math.Max(1, o.Whole("parallel", Cores));
        string folder = o.Text("out") ?? Path.Combine("runs", recipe.Name + "-sweep");
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() && !o.Has("force"))
            throw new RecipeException($"{folder} already contains files; use --force to replace the sweep, or choose another folder with --out");
        Sweep.Check(recipe.ToJson(), variants);
        ClearSweep(folder);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "recipe.json"), recipe.ToJson());

        int total = variants.Count * seeds, done = 0;
        Console.WriteLine($"{variants.Count} variant{(variants.Count == 1 ? "" : "s")} x {seeds} seed{(seeds == 1 ? "" : "s")} = {total} runs, {Math.Min(parallel, total)} at a time");
        var clock = Stopwatch.StartNew();
        double reported = 0;
        var pictures = new Scene?[variants.Count];
        var runs = Sweep.Run(recipe.ToJson(), variants, seeds, folder, replace: true, parallel, !o.Has("no-growth"), run =>
        {
            done++;
            if (run.Error is not null) Console.WriteLine($"  {run.Folder} failed: {run.Error}");
            if (o.Has("quiet") || clock.Elapsed.TotalSeconds - reported < 5) return;
            reported = clock.Elapsed.TotalSeconds;
            Console.WriteLine($"{100.0 * done / total,4:0}%  {done} of {total} runs, {reported:0} s");
        }, (variant, seed, engine) => { if (seed == 1) pictures[variant] = new Scene(engine); }, track);

        File.WriteAllText(Path.Combine(folder, "runs.csv"), Sweep.RunTable(runs));
        File.WriteAllText(Path.Combine(folder, "variants.csv"), Sweep.VariantTable(runs));
        if (track.Count > 0) File.WriteAllText(Path.Combine(folder, "tracks.csv"), Sweep.TrackTable(runs));
        var sheet = new Sheet(variants.Count);
        for (int v = 0; v < variants.Count; v++) if (pictures[v] is { } scene) sheet.Add(scene, new View(), $"{v + 1} {variants[v].Label}");
        if (pictures.Any(p => p is not null)) sheet.Compose().SavePng(Path.Combine(folder, "sheet.png"));
        Compare(runs, seeds);
        CompareTracks(runs, track);
        Console.WriteLine($"{clock.Elapsed.TotalSeconds:0} s, saved in {folder}");
    }

    // ---------------------------------------------------------------- search

    public static void SearchRules(Options o)
    {
        o.Allow("count", "seed", "random", "states", "rules", "most-rules", "steps", "set", "out", "force", "parallel", "quiet");
        var changes = o.All("set").ToList();
        if (o.Text("steps") is not null) changes.Add("steps=" + o.Whole("steps", 0));
        var recipe = Recipe.Load(o.Target("a recipe file"), changes);
        int Positive(string name, int otherwise) => (int)Math.Max(1, o.Whole(name, otherwise));
        int count = Positive("count", 2000), rules = Positive("rules", 10), states = Positive("states", 6), seed = Positive("seed", 1);
        if (states is < 2 or > RuleSet.MaxState + 1) throw new RecipeException($"--states must be between 2 and {RuleSet.MaxState + 1}");
        var space = new RuleSpace([.. recipe.Elements.Keys], states, rules, Math.Max(rules, Positive("most-rules", Math.Max(16, recipe.Rules.Count))));
        if (recipe.Environment.Mutation == 0 && recipe.Molecules.All(m => m.Count == 0)) Console.WriteLine("warning: without molecules at the start (such as random chains) and without environment.mutation, most soups will stay as they are");
        string folder = o.Text("out") ?? Path.Combine("runs", recipe.Name + "-search");
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            if (!o.Has("force")) throw new RecipeException($"{folder} already contains files; use --force to replace the search, or choose another folder with --out");
            if (!File.Exists(Path.Combine(folder, "search.csv"))) throw new RecipeException($"{folder} does not look like a chemlab search, so it was not replaced");
            foreach (string f in Directory.EnumerateFiles(folder, "best-*.json")) File.Delete(f);
        }
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "recipe.json"), recipe.ToJson());

        var search = new Search(recipe, space, seed);
        var clock = Stopwatch.StartNew();
        double reported = 0;
        using (var table = new StreamWriter(Path.Combine(folder, "search.csv")) { NewLine = "\n" })
        {
            table.WriteLine(Search.Header);
            search.Run(count, !o.Has("random"), Positive("parallel", Cores), c =>
            {
                table.WriteLine(Search.Row(c));
                if (o.Has("quiet") || clock.Elapsed.TotalSeconds - reported < 5) return;
                reported = clock.Elapsed.TotalSeconds;
                table.Flush();
                Console.WriteLine($"{100.0 * c.Number / count,4:0}%  {c.Number} rule sets, {reported:0} s, {search.Best.Count(b => b.Proof == Proof.CopiesItself)} niches with a molecule that copies itself");
            });
        }
        var best = search.Best.Where(c => c.Found.BestCopies > 0).OrderByDescending(c => c.Niche).ToList();
        var rows = new List<string[]> { new[] { "", "molecule", "copies itself", "copies", "exact", "generations", "kinds", "heredity" } };
        for (int i = 0; i < best.Count; i++)
        {
            var (c, f) = (best[i], best[i].Found);
            var result = recipe.Copy();
            (result.Name, result.Rules) = ($"best-{i + 1:00}", [.. c.Rules]);
            result.Description = $"Rule set {c.Number} of a search with seed {seed}. {f.Best} was copied {f.BestCopies} times.";
            File.WriteAllText(Path.Combine(folder, result.Name + ".json"), result.ToJson());
            rows.Add([result.Name, Shorten(f.Best, 24), c.Proof switch { Proof.CopiesItself => "yes", Proof.AtomsSpread => "its atoms do", _ => "not proven" }, f.BestCopies.ToString(), (100 * f.BestFidelity).ToString("0") + "%", f.Generations.ToString(), f.Kinds.ToString(), f.Bits.ToString("0.00", CultureInfo.InvariantCulture) + " bits"]);
        }
        if (best.Count == 0) Console.WriteLine("nothing was copied over two generations in any soup"); else Align(rows, right: c => c > 2);
        Console.WriteLine($"{count} rule sets, {clock.Elapsed.TotalSeconds:0} s, saved in {folder}");
    }

    // ---------------------------------------------------------------- tables

    static void Compare(List<SweepRun> runs, int seeds)
    {
        string[] shown = ["molecules", "largest", "freeAtoms", "reactions", "copies", "generations"];
        if (runs.Any(r => r.Summary?.Heredity.Bits >= 0.1)) shown = [.. shown, "heredity"];
        if (runs.Any(r => r.Summary is { } s && (s.Cells > 0 || s.Divisions > 0))) shown = [.. shown, "cells", "divisions", "completeDivisions"];
        if (runs.Any(r => r.Summary?.Selection is not null)) shown = [.. shown, "traitPercent", "betweenCells", "insideCells"];
        var measures = shown.Select(name => Sweep.Measures.First(m => m.name == name)).ToList();
        var groups = runs.GroupBy(r => r.VariantNumber).Select(g => g.ToList()).ToList();
        var rows = new List<string[]> { new[] { "" }.Concat(shown).Append("commonest").Append("replicator").ToArray() };
        foreach (var g in groups)
        {
            var good = g.Where(r => r.Summary is not null).ToList();
            var cells = new List<string> { Shorten($"{g[0].VariantNumber} {g[0].Variant.Label}", 52) };
            foreach (var (_, value) in measures)
                cells.Add(good.Count == 0 ? "-" : good.Average(value).ToString(good.Average(value) < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + (Sweep.Differs(g, groups[0], value) ? "*" : " "));
            var commonest = good.Select(r => r.Summary!.MostCommon.FirstOrDefault()).Where(m => m is not null).GroupBy(m => m!.Species).MaxBy(m => m.Count());
            cells.Add(commonest is null ? "-" : Shorten($"{commonest.Key} x{commonest.Average(m => m!.Count):0}", 24));
            var replicators = good.Where(r => r.Replicator != "").GroupBy(r => r.Replicator).OrderByDescending(r => r.Count()).ToList();
            cells.Add(replicators.Count == 0 ? "" : string.Join(", ", replicators.Take(3).Select(r => $"{r.Key} {r.Count()}/{good.Count}")));
            rows.Add([.. cells]);
        }
        Align(rows, right: c => c > 0 && c <= shown.Length);
        if (groups.Count > 1 && seeds >= 3) Console.WriteLine($"Averages over the seeds. * = all values lie above or below all values of variant 1. By chance, that happens once in {Sweep.ChanceOfDifference(seeds):0} comparisons.");
    }

    static void CompareTracks(List<SweepRun> runs, List<string> track)
    {
        if (track.Count == 0) return;
        var rows = new List<string[]> { new[] { "" }.Concat(track).ToArray() };
        foreach (var g in runs.GroupBy(r => r.VariantNumber))
        {
            var good = g.Where(r => r.Summary is not null).ToList();
            rows.Add([Shorten($"{g.Key} {g.First().Variant.Label}", 52), .. track.Select((_, k) =>
            {
                if (good.Count == 0) return "-";
                var tracks = good.Select(r => r.Tracks[k]).ToList();
                if (tracks.All(t => t.First is null)) return "never seen";
                var gone = tracks.Where(t => t.Gone is not null).Select(t => t.Gone!.Value).ToList();
                string Number(double x) => x.ToString(x < 10 ? "0.#" : "#,0", CultureInfo.InvariantCulture);
                return $"{Number(tracks.Average(t => t.Mean))} ({tracks.Min(t => t.Lowest)}-{tracks.Max(t => t.Highest)}), alive {tracks.Count(t => t.Alive)}/{good.Count}"
                    + (gone.Count == 0 ? "" : $", last seen {Number(gone.Min())}" + (gone.Count == 1 ? "" : $" to {Number(gone.Max())}"));
            })]);
        }
        Console.WriteLine("\nTracked molecules: average (lowest-highest) in the second half of the runs. Alive = seen in the last tenth; otherwise the step is given.");
        Align(rows, right: _ => false);
    }

    static void Align(List<string[]> rows, Func<int, bool> right)
    {
        var widths = Enumerable.Range(0, rows[0].Length).Select(c => rows.Max(r => r[c].Length)).ToArray();
        foreach (var r in rows) Console.WriteLine(string.Join("  ", r.Select((cell, c) => right(c) ? cell.PadLeft(widths[c]) : cell.PadRight(widths[c]))).TrimEnd());
    }

    static string Shorten(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";

    /// <summary>Deletes the results of an earlier sweep, but nothing that chemlab did not write.</summary>
    static void ClearSweep(string folder)
    {
        if (!Directory.Exists(folder)) return;
        if (Directory.EnumerateFileSystemEntries(folder).Any() && !File.Exists(Path.Combine(folder, "runs.csv")) && !File.Exists(Path.Combine(folder, "recipe.json")))
            throw new RecipeException($"{folder} does not look like a chemlab sweep, so it was not replaced");
        foreach (string f in new[] { "recipe.json", "runs.csv", "variants.csv", "tracks.csv", "sheet.png" }) File.Delete(Path.Combine(folder, f));
        foreach (string run in Directory.EnumerateDirectories(folder, "v*-s*")) RunFolder.Delete(run);
    }
}
