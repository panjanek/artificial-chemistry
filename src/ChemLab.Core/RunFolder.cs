using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ChemLab;

/// <summary>
/// Runs a recipe and keeps all results in one folder:
/// <list type="bullet">
/// <item><c>recipe.json</c> the exact settings, after command line overrides</item>
/// <item><c>summary.json</c> final numbers and warnings</item>
/// <item><c>metrics.csv</c> overall numbers over time</item>
/// <item><c>species.csv</c> the most common molecules over time</item>
/// <item><c>family.csv</c> births and ends of copied molecules, with their parents</item>
/// <item><c>cells.csv</c> closed compartments over time, if there are any</item>
/// <item><c>selection.csv</c> how selection acts on a trait between and inside cells, if the recipe names one</item>
/// <item><c>snapshots/</c> complete states, always including the last one</item>
/// <item><c>sheet.png</c>, <c>frames/</c>, <c>video.mp4</c> pictures, drawn by ChemLab.Render</item>
/// </list>
/// Everything except summary.json depends only on the recipe, so two runs of the same recipe give identical files.
/// </summary>
public sealed class RunFolder
{
    const string MetricsHeader = "step,time,freeAtoms,bonds,molecules,largest,meanSize,loops,rings,species,reactions,temperature";
    const string SpeciesHeader = "step,species,atoms,count";
    const string FamilyHeader = "step,event,id,parent,generation,species";
    const string CellHeader = "step,cell,mother,in,wall,area,molecules,contents,atoms";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Path { get; }
    public string File(string name) => System.IO.Path.Combine(Path, name);
    string SnapshotFolder => File("snapshots");
    RunFolder(string path) => Path = path;

    /// <param name="replace">Discard an earlier run in the same folder. Files that chemlab did not write are left alone.</param>
    public static RunFolder Create(string path, Recipe recipe, bool replace)
    {
        var folder = new RunFolder(path);
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
        {
            if (!replace) throw new RecipeException($"{path} already contains files; use --force to replace the run, or choose another folder with --out");
            if (!System.IO.File.Exists(folder.File("recipe.json"))) throw new RecipeException($"{path} does not look like a chemlab run, so it was not replaced");
            folder.Clear();
        }
        Directory.CreateDirectory(folder.SnapshotFolder);
        System.IO.File.WriteAllText(folder.File("recipe.json"), recipe.ToJson());
        return folder;
    }

    /// <summary>Deletes the results, but no files that chemlab did not write.</summary>
    void Clear()
    {
        foreach (var f in new[] { "summary.json", "metrics.csv", "species.csv", "family.csv", "family.png", "cells.csv", "selection.csv", "cells.png", "growth.json", "sheet.png", "video.mp4" }) System.IO.File.Delete(File(f));
        if (Directory.Exists(SnapshotFolder))
            foreach (var f in Directory.EnumerateFiles(SnapshotFolder, "step_*.snap")) System.IO.File.Delete(f);
        ClearFrames();
    }

    /// <summary>Deletes a run. Its folder stays if it contains other files, and nothing happens if it is not a run.</summary>
    public static void Delete(string path)
    {
        var folder = new RunFolder(path);
        if (!System.IO.File.Exists(folder.File("recipe.json"))) return;
        folder.Clear();
        System.IO.File.Delete(folder.File("recipe.json"));
        foreach (string d in new[] { folder.SnapshotFolder, folder.File("frames"), path })
            if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
    }

    public void SaveJson(string name, object content) => System.IO.File.WriteAllText(File(name), JsonSerializer.Serialize(content, Json));

    /// <summary>
    /// A molecule of this kind, preferably from the given moment. If there is none, because all of them are busy copying
    /// themselves, for example, one of the last copies is taken at its birth.
    /// </summary>
    public Specimen? FindSpecimen(Recipe recipe, Engine engine, MoleculeAnalysis analysis, string name)
    {
        if (Specimen.MostCommon(engine, analysis, name) is { } present) return present;
        var births = ReadFamily().Where(e => e.Event == "copy" && e.Species == name && e.Step <= engine.Step).Select(e => e.Step).Distinct().TakeLast(3).ToList();
        foreach (var earlier in Replay(recipe, births, 1))
            if (Specimen.MostCommon(earlier, new MoleculeAnalysis(earlier), name) is { } born) return born;
        return null;
    }

    /// <summary>The births and ends recorded so far.</summary>
    public List<FamilyEvent> ReadFamily()
    {
        if (!System.IO.File.Exists(File("family.csv"))) throw new RecipeException($"{Path} has no family.csv; it was made by an older version, so run it again");
        return System.IO.File.ReadLines(File("family.csv")).Skip(1).Select(l => l.Split(','))
            .Select(c => new FamilyEvent(long.Parse(c[0]), c[1], int.Parse(c[2]), int.Parse(c[3]), int.Parse(c[4]), c[5])).ToList();
    }

    /// <summary>The compartments at all moments at which they were recorded; empty if there never were any.</summary>
    public List<Cell> ReadCells() => !System.IO.File.Exists(File("cells.csv")) ? [] : System.IO.File.ReadLines(File("cells.csv")).Skip(1).Select(l => l.Split(','))
        .Select(c => new Cell(long.Parse(c[0]), int.Parse(c[1]), int.Parse(c[2]), int.Parse(c[3]), int.Parse(c[4]), double.Parse(c[5], CultureInfo.InvariantCulture), int.Parse(c[6]), c[7], c[8])).ToList();

    public static (RunFolder folder, Recipe recipe) Open(string path, IEnumerable<string>? overrides = null)
    {
        var folder = new RunFolder(path);
        if (!System.IO.File.Exists(folder.File("recipe.json"))) throw new RecipeException($"there is no chemlab run in {path}");
        return (folder, Recipe.Load(folder.File("recipe.json"), overrides));
    }

    /// <summary>Empties the folder for single pictures and returns its path. Other files in it are left alone.</summary>
    public string ClearFrames()
    {
        if (Directory.Exists(File("frames")))
            foreach (var f in Directory.EnumerateFiles(File("frames"), "step_*.png")) System.IO.File.Delete(f);
        return File("frames");
    }

    /// <summary>Loads the state after the given step, or the latest one.</summary>
    public Engine LoadSnapshot(Recipe recipe, int threads = 0, long? step = null)
    {
        var steps = SnapshotSteps();
        if (steps.Count == 0 || (step is { } s && !steps.Contains(s))) throw new RecipeException($"no snapshot found in {SnapshotFolder}");
        using var stream = System.IO.File.OpenRead(SnapshotPath(step ?? steps[^1]));
        return Engine.Load(recipe, stream, threads);
    }

    /// <summary>The steps for which a snapshot exists, in ascending order.</summary>
    public List<long> SnapshotSteps() => !Directory.Exists(SnapshotFolder) ? [] : Directory.EnumerateFiles(SnapshotFolder, "step_*.snap")
        .Select(f => long.TryParse(System.IO.Path.GetFileNameWithoutExtension(f)["step_".Length..], out long s) ? s : -1).Where(s => s >= 0).Order().ToList();

    /// <summary>
    /// Shows the states of a finished run after each of the given steps (in ascending order). They are not stored but computed
    /// again, from the start or from the snapshots, which is exact because a run depends only on its recipe.
    /// </summary>
    /// <param name="deviation">Called if a snapshot shows that the repeated run is not the same as the original one.</param>
    public IEnumerable<Engine> Replay(Recipe recipe, IEnumerable<long> steps, int threads = 0, Action? deviation = null)
    {
        var snapshots = SnapshotSteps();
        Engine? engine = null;
        try
        {
            foreach (long step in steps)
            {
                long before = engine?.Step ?? -1, snapshot = snapshots.LastOrDefault(s => s <= step, -1);
                if (snapshot > before)
                {
                    long? expected = null;
                    if (engine is not null && snapshot == step && deviation is not null) // no detour, so take the chance to compare
                    {
                        engine.Run(step - engine.Step);
                        expected = engine.ReactionCount;
                    }
                    engine?.Dispose();
                    engine = null;
                    engine = LoadSnapshot(recipe, threads, snapshot);
                    if (expected is { } count && count != engine.ReactionCount) deviation?.Invoke();
                }
                engine ??= new Engine(recipe, threads);
                engine.Run(step - engine.Step);
                yield return engine;
            }
        }
        finally { engine?.Dispose(); }
    }

    string SnapshotPath(long step) => System.IO.Path.Combine(SnapshotFolder, $"step_{step:000000000000}.snap");

    public Summary Start(Recipe recipe, int threads = 0, Action<Progress>? progress = null, Visits? visits = null)
    {
        using var engine = new Engine(recipe, threads);
        System.IO.File.WriteAllText(File("metrics.csv"), MetricsHeader + "\n");
        System.IO.File.WriteAllText(File("species.csv"), SpeciesHeader + "\n");
        System.IO.File.WriteAllText(File("family.csv"), FamilyHeader + "\n");
        return Execute(engine, recipe.Steps, new CellRecord(), atStart: true, progress, visits);
    }

    /// <summary>Continues from the latest snapshot for the given number of steps. Later results in the files are dropped.</summary>
    /// <param name="visits">Given the first and last step, says when to stop for a visit.</param>
    public Summary Resume(Recipe recipe, long moreSteps, int threads = 0, Action<Progress>? progress = null, Func<long, long, Visits?>? visits = null)
    {
        using var engine = LoadSnapshot(recipe, threads);
        recipe.Steps = engine.Step + moreSteps;
        System.IO.File.WriteAllText(File("recipe.json"), recipe.ToJson());
        if (!System.IO.File.Exists(File("family.csv"))) System.IO.File.WriteAllText(File("family.csv"), FamilyHeader + "\n"); // run by an older version
        foreach (var name in new[] { "metrics.csv", "species.csv", "family.csv", "cells.csv" })
        {
            if (!System.IO.File.Exists(File(name))) continue; // there were no cells
            var lines = System.IO.File.ReadAllLines(File(name));
            var kept = lines.Take(1).Concat(lines.Skip(1).Where(l => long.TryParse(l.Split(',')[0], out long s) && s <= engine.Step));
            System.IO.File.WriteAllText(File(name), string.Concat(kept.Select(l => l + "\n")));
        }
        return Execute(engine, recipe.Steps, CellRecord.Continue(ReadCells(), engine), atStart: false, progress, visits?.Invoke(engine.Step, recipe.Steps));
    }

    Summary Execute(Engine engine, long lastStep, CellRecord cells, bool atStart, Action<Progress>? progress, Visits? visits)
    {
        var output = engine.Recipe.Output;
        MoleculeAnalysis? analysis = null;
        long firstStep = engine.Step;
        var clock = Stopwatch.StartNew();
        double computing = 0;
        using (var metrics = new StreamWriter(File("metrics.csv"), append: true) { NewLine = "\n" })
        using (var species = new StreamWriter(File("species.csv"), append: true) { NewLine = "\n" })
        using (var family = new StreamWriter(File("family.csv"), append: true) { NewLine = "\n" })
        {
            void WriteFamily()
            {
                foreach (var f in engine.Family.TakeEvents()) family.WriteLine($"{f.Step},{f.Event},{f.Id},{f.Parent},{f.Generation},{f.Species}");
                family.Flush();
            }
            void WriteCells(MoleculeAnalysis analysis)
            {
                if (cells.Cells.Count > 0 && cells.Cells[0].Step == engine.Step) return;
                if (cells.Update(engine, analysis) is not { Count: > 0 } now) return;
                bool first = !System.IO.File.Exists(File("cells.csv"));
                System.IO.File.AppendAllText(File("cells.csv"), string.Concat((first ? [CellHeader] : Array.Empty<string>())
                    .Concat(now.Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Step},{c.Id},{c.Mother},{c.In},{c.Wall},{c.Area},{c.Molecules},{c.Contents},{c.Atoms}"))).Select(l => l + "\n")));
            }
            void Measure()
            {
                analysis = new MoleculeAnalysis(engine);
                double temperature = engine.Temperature();
                metrics.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{engine.Step},{engine.Step * (double)engine.Recipe.Physics.Dt:0.##},{analysis.FreeAtoms},{analysis.Bonds},{analysis.Molecules},{analysis.Largest},{analysis.MeanSize:0.##},{analysis.Loops},{analysis.Rings},{analysis.Species.Count},{engine.ReactionCount},{temperature:0.###}"));
                foreach (var (name, count, atoms) in analysis.MostCommon(output.SpeciesLimit)) species.WriteLine($"{engine.Step},{name},{atoms},{count}");
                metrics.Flush(); // so that a running simulation can be watched
                species.Flush();
                WriteFamily();
                WriteCells(analysis);
                if (!double.IsFinite(temperature) || temperature > 20 * Math.Max(0.1, engine.Recipe.Physics.Temperature))
                    throw new RecipeException($"the simulation became unstable at step {engine.Step} (temperature {temperature:0.#}); use a smaller physics.dt or weaker forces");
                progress?.Invoke(new Progress(engine.Step, lastStep, clock.Elapsed, analysis, engine));
            }

            if (atStart) Measure();
            if (visits?.Steps.Contains(engine.Step) == true) visits.Visit(engine);
            while (engine.Step < lastStep)
            {
                long next = Math.Min(lastStep, (engine.Step / output.MetricsEvery + 1) * output.MetricsEvery);
                if (output.SnapshotEvery > 0) next = Math.Min(next, (engine.Step / output.SnapshotEvery + 1) * output.SnapshotEvery);
                if (visits is not null) next = visits.Steps.Where(s => s > engine.Step && s < next).DefaultIfEmpty(next).Min();
                double before = clock.Elapsed.TotalSeconds;
                engine.Run(next - engine.Step);
                computing += clock.Elapsed.TotalSeconds - before;
                if (next % output.MetricsEvery == 0 || next == lastStep) Measure();
                if (next == lastStep || (output.SnapshotEvery > 0 && next % output.SnapshotEvery == 0))
                {
                    WriteFamily(); // a snapshot does not contain the events up to its own step
                    WriteCells(new MoleculeAnalysis(engine)); // so that the record can be continued from here
                    SaveSnapshot(engine);
                }
                if (visits?.Steps.Contains(next) == true) visits.Visit(engine);
            }
            if (firstStep == lastStep) SaveSnapshot(engine);
        }
        var summary = Summarise(engine, analysis ?? new MoleculeAnalysis(engine), cells, clock.Elapsed.TotalSeconds, computing / Math.Max(1, engine.Step - firstStep));
        SaveJson("summary.json", summary);
        return summary;
    }

    void SaveSnapshot(Engine engine)
    {
        string path = SnapshotPath(engine.Step), unfinished = path + ".tmp";
        using (var stream = System.IO.File.Create(unfinished)) engine.Save(stream);
        System.IO.File.Move(unfinished, path, overwrite: true);
    }

    Summary Summarise(Engine engine, MoleculeAnalysis a, CellRecord cells, double seconds, double secondsPerStep)
    {
        var recipe = engine.Recipe;
        double temperature = engine.Temperature();
        var warnings = new List<string>();
        var rules = engine.Rules.Rules.Select((r, i) => new RuleUse(r.Text, engine.Fired[i])).ToList();
        var unused = rules.Where(r => r.Fired == 0).Select(r => r.Rule).ToList();
        if (unused.Count > 0) warnings.Add($"{unused.Count} of {rules.Count} rules never fired: {string.Join("; ", unused)}");
        if (engine.AtomCount >= 200 && Math.Abs(temperature - recipe.Physics.Temperature) > 0.15 * recipe.Physics.Temperature + 0.02)
            warnings.Add($"the temperature is {temperature:0.##} instead of {recipe.Physics.Temperature:0.##}");
        if (engine.ReactionCount > 0)
        {
            var history = System.IO.File.ReadLines(File("metrics.csv")).Skip(1).Select(l => l.Split(',')).Select(c => (step: long.Parse(c[0]), reactions: long.Parse(c[10]))).ToList();
            long stopped = history.First(h => h.reactions == engine.ReactionCount).step;
            if (stopped <= engine.Step * 0.8) warnings.Add($"no reactions since step {stopped}: the chemistry has come to a standstill");
        }
        Selection? selection = null;
        if (recipe.Output.Trait is { } trait)
        {
            var moments = Selection.Follow(ReadCells(), trait);
            System.IO.File.WriteAllText(File("selection.csv"), Selection.Table(moments));
            selection = Selection.Of(moments, trait);
        }
        string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        return new Summary(recipe.Name, version, recipe.Seed, recipe.Space.Dim, engine.AtomCount, engine.Step, engine.ReactionCount,
            Math.Round(temperature, 3), a.FreeAtoms, a.Molecules, a.Largest, Math.Round(a.MeanSize, 2), a.Loops, a.Rings, a.Species.Count,
            cells.Cells.Count, cells.Divisions, cells.Complete, selection, a.MostCommon(10).Select(s => new SpeciesUse(s.name, s.atoms, s.count)).ToList(), engine.Family.Copied.Take(10).ToList(), Heredity.Of(ReadFamily()), rules, warnings,
            engine.ThreadCount, Math.Round(seconds, 2), Math.Round(secondsPerStep * 1e6, 1));
    }
}

/// <summary>Moments of a run at which somebody else, such as the picture sheet, wants to look at it.</summary>
public sealed record Visits(IReadOnlyList<long> Steps, Action<Engine> Visit)
{
    /// <summary>The given number of steps from first to last, evenly spaced.</summary>
    public static List<long> Spread(long first, long last, int count) =>
        count <= 1 || first >= last ? [last] : Enumerable.Range(0, count).Select(i => first + (long)Math.Round((last - first) * (i / (count - 1.0)))).Distinct().ToList();
}

public sealed record Progress(long Step, long LastStep, TimeSpan Elapsed, MoleculeAnalysis Analysis, Engine Engine);
public sealed record SpeciesUse(string Species, int Atoms, int Count);
public sealed record RuleUse(string Rule, long Fired);

public sealed record Summary(string Name, string Version, int Seed, int Dim, int Atoms, long Steps, long Reactions,
    double Temperature, int FreeAtoms, int Molecules, int Largest, double MeanSize, int Loops, int Rings, int SpeciesCount,
    int Cells, int Divisions, int CompleteDivisions, Selection? Selection,
    List<SpeciesUse> MostCommon, List<Copying> Copied, Heredity Heredity, List<RuleUse> Rules, List<string> Warnings,
    int Threads, double Seconds, double MicrosecondsPerStep);
