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
/// <item><c>snapshots/</c> complete states, always including the last one</item>
/// </list>
/// Everything except summary.json depends only on the recipe, so two runs of the same recipe give identical files.
/// </summary>
public sealed class RunFolder
{
    const string MetricsHeader = "step,time,freeAtoms,bonds,molecules,largest,meanSize,loops,rings,species,reactions,temperature";
    const string SpeciesHeader = "step,species,atoms,count";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Path { get; }
    string File(string name) => System.IO.Path.Combine(Path, name);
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
            foreach (var f in new[] { "summary.json", "metrics.csv", "species.csv" }) System.IO.File.Delete(folder.File(f));
            if (Directory.Exists(folder.SnapshotFolder))
                foreach (var f in Directory.EnumerateFiles(folder.SnapshotFolder, "step_*.snap")) System.IO.File.Delete(f);
        }
        Directory.CreateDirectory(folder.SnapshotFolder);
        System.IO.File.WriteAllText(folder.File("recipe.json"), recipe.ToJson());
        return folder;
    }

    public static (RunFolder folder, Recipe recipe) Open(string path, IEnumerable<string>? overrides = null)
    {
        var folder = new RunFolder(path);
        return (folder, Recipe.Load(folder.File("recipe.json"), overrides));
    }

    /// <summary>Loads the state after the given step, or the latest one.</summary>
    public Engine LoadSnapshot(Recipe recipe, int threads = 0, long? step = null)
    {
        var file = step is { } s ? SnapshotPath(s) : (Directory.Exists(SnapshotFolder) ? Directory.EnumerateFiles(SnapshotFolder, "step_*.snap") : []).Max(StringComparer.Ordinal);
        if (file is null || !System.IO.File.Exists(file)) throw new RecipeException($"no snapshot found in {SnapshotFolder}");
        using var stream = System.IO.File.OpenRead(file);
        return Engine.Load(recipe, stream, threads);
    }

    string SnapshotPath(long step) => System.IO.Path.Combine(SnapshotFolder, $"step_{step:000000000000}.snap");

    public Summary Start(Recipe recipe, int threads = 0, Action<Progress>? progress = null)
    {
        using var engine = new Engine(recipe, threads);
        System.IO.File.WriteAllText(File("metrics.csv"), MetricsHeader + "\n");
        System.IO.File.WriteAllText(File("species.csv"), SpeciesHeader + "\n");
        return Execute(engine, recipe.Steps, atStart: true, progress);
    }

    /// <summary>Continues from the latest snapshot for the given number of steps. Later results in the files are dropped.</summary>
    public Summary Resume(Recipe recipe, long moreSteps, int threads = 0, Action<Progress>? progress = null)
    {
        using var engine = LoadSnapshot(recipe, threads);
        recipe.Steps = engine.Step + moreSteps;
        System.IO.File.WriteAllText(File("recipe.json"), recipe.ToJson());
        foreach (var name in new[] { "metrics.csv", "species.csv" })
        {
            var lines = System.IO.File.ReadAllLines(File(name));
            var kept = lines.Take(1).Concat(lines.Skip(1).Where(l => long.TryParse(l.Split(',')[0], out long s) && s <= engine.Step));
            System.IO.File.WriteAllText(File(name), string.Concat(kept.Select(l => l + "\n")));
        }
        return Execute(engine, recipe.Steps, atStart: false, progress);
    }

    Summary Execute(Engine engine, long lastStep, bool atStart, Action<Progress>? progress)
    {
        var output = engine.Recipe.Output;
        MoleculeAnalysis? analysis = null;
        long firstStep = engine.Step;
        var clock = Stopwatch.StartNew();
        double computing = 0;
        using (var metrics = new StreamWriter(File("metrics.csv"), append: true) { NewLine = "\n" })
        using (var species = new StreamWriter(File("species.csv"), append: true) { NewLine = "\n" })
        {
            void Measure()
            {
                analysis = new MoleculeAnalysis(engine);
                double temperature = engine.Temperature();
                metrics.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{engine.Step},{engine.Step * (double)engine.Recipe.Physics.Dt:0.##},{analysis.FreeAtoms},{analysis.Bonds},{analysis.Molecules},{analysis.Largest},{analysis.MeanSize:0.##},{analysis.Loops},{analysis.Rings},{analysis.Species.Count},{engine.ReactionCount},{temperature:0.###}"));
                foreach (var (name, count, atoms) in analysis.MostCommon(output.SpeciesLimit)) species.WriteLine($"{engine.Step},{name},{atoms},{count}");
                metrics.Flush(); // so that a running simulation can be watched
                species.Flush();
                if (!double.IsFinite(temperature) || temperature > 20 * Math.Max(0.1, engine.Recipe.Physics.Temperature))
                    throw new RecipeException($"the simulation became unstable at step {engine.Step} (temperature {temperature:0.#}); use a smaller physics.dt or weaker forces");
                progress?.Invoke(new Progress(engine.Step, lastStep, clock.Elapsed, analysis, engine));
            }

            if (atStart) Measure();
            while (engine.Step < lastStep)
            {
                long next = Math.Min(lastStep, (engine.Step / output.MetricsEvery + 1) * output.MetricsEvery);
                if (output.SnapshotEvery > 0) next = Math.Min(next, (engine.Step / output.SnapshotEvery + 1) * output.SnapshotEvery);
                double before = clock.Elapsed.TotalSeconds;
                engine.Run(next - engine.Step);
                computing += clock.Elapsed.TotalSeconds - before;
                if (next % output.MetricsEvery == 0 || next == lastStep) Measure();
                if (next == lastStep || (output.SnapshotEvery > 0 && next % output.SnapshotEvery == 0)) SaveSnapshot(engine);
            }
            if (firstStep == lastStep) SaveSnapshot(engine);
        }
        var summary = Summarise(engine, analysis ?? new MoleculeAnalysis(engine), clock.Elapsed.TotalSeconds, computing / Math.Max(1, engine.Step - firstStep));
        System.IO.File.WriteAllText(File("summary.json"), JsonSerializer.Serialize(summary, Json));
        return summary;
    }

    void SaveSnapshot(Engine engine)
    {
        string path = SnapshotPath(engine.Step), unfinished = path + ".tmp";
        using (var stream = System.IO.File.Create(unfinished)) engine.Save(stream);
        System.IO.File.Move(unfinished, path, overwrite: true);
    }

    Summary Summarise(Engine engine, MoleculeAnalysis a, double seconds, double secondsPerStep)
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
        string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        return new Summary(recipe.Name, version, recipe.Seed, recipe.Space.Dim, engine.AtomCount, engine.Step, engine.ReactionCount,
            Math.Round(temperature, 3), a.FreeAtoms, a.Molecules, a.Largest, Math.Round(a.MeanSize, 2), a.Loops, a.Rings, a.Species.Count,
            a.MostCommon(10).Select(s => new SpeciesUse(s.name, s.atoms, s.count)).ToList(), rules, warnings,
            engine.ThreadCount, Math.Round(seconds, 2), Math.Round(secondsPerStep * 1e6, 1));
    }
}

public sealed record Progress(long Step, long LastStep, TimeSpan Elapsed, MoleculeAnalysis Analysis, Engine Engine);
public sealed record SpeciesUse(string Species, int Atoms, int Count);
public sealed record RuleUse(string Rule, long Fired);

public sealed record Summary(string Name, string Version, int Seed, int Dim, int Atoms, long Steps, long Reactions,
    double Temperature, int FreeAtoms, int Molecules, int Largest, double MeanSize, int Loops, int Rings, int SpeciesCount,
    List<SpeciesUse> MostCommon, List<RuleUse> Rules, List<string> Warnings,
    int Threads, double Seconds, double MicrosecondsPerStep);
