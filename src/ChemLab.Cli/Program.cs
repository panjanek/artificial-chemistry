using System.Diagnostics;
using System.Globalization;
using ChemLab;

const string Help = """
    chemlab - artificial chemistry simulator

      chemlab run <recipe.json> [options]     simulate and save the results in a folder
      chemlab resume <run folder> [options]   continue a run from its latest snapshot
      chemlab check <recipe.json>             explain a recipe and report likely mistakes
      chemlab bench [options]                 measure the speed of this machine

    Options
      --out <folder>       where to save the run (default: runs/<name>-s<seed>)       run
      --force              replace an earlier run in that folder                       run
      --seed <n>           same as --set seed=<n>                                      run
      --steps <n>          run: total steps; resume: additional steps; 1e6 works too   run, resume
      --set <path>=<value> change a recipe entry, e.g. --set elements.A.count=500      run, resume, check, bench
      --threads <n>        default: by system size; use 1 when starting several runs   run, resume
      --quiet              only print the final summary                                run, resume
      --atoms <n,n,...>    system sizes (default: 1500,10000,50000,200000)             bench
      --threads <n,n,...>  thread counts (default: 1, 4 and most)                   bench
      --seconds <s>        time per measurement (default: 1)                           bench
    """;

try
{
    var options = new Options(args);
    switch (options.Command)
    {
        case "run": Run(options); return 0;
        case "resume": Resume(options); return 0;
        case "check": return Check(options);
        case "bench": Bench.Run(options); return 0;
        case "" or "help" or "--help" or "-h": Console.WriteLine(Help); return 0;
        default: throw new RecipeException($"unknown command '{options.Command}'; try: chemlab help");
    }
}
catch (Exception e) when (e is RecipeException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("error: " + e.Message);
    return 1;
}

static void Run(Options o)
{
    o.Allow("out", "force", "seed", "steps", "set", "threads", "quiet");
    var changes = o.All("set").ToList();
    if (o.Text("seed") is { } seed) changes.Add("seed=" + seed);
    if (o.Text("steps") is not null) changes.Add("steps=" + o.Whole("steps", 0));
    var recipe = Recipe.Load(o.Target("a recipe file"), changes);
    foreach (var w in new RecipeCheck(recipe).Warnings) Console.WriteLine("warning: " + w);
    var folder = RunFolder.Create(o.Text("out") ?? Path.Combine("runs", $"{recipe.Name}-s{recipe.Seed}"), recipe, o.Has("force"));
    Print(folder, folder.Start(recipe, (int)o.Whole("threads", 0), o.Has("quiet") ? null : Reporter()));
}

static void Resume(Options o)
{
    o.Allow("steps", "set", "threads", "quiet");
    long steps = o.Whole("steps", 0);
    if (steps <= 0) throw new RecipeException("resume needs --steps <additional steps>");
    var (folder, recipe) = RunFolder.Open(o.Target("a run folder"), o.All("set"));
    Print(folder, folder.Resume(recipe, steps, (int)o.Whole("threads", 0), o.Has("quiet") ? null : Reporter()));
}

static int Check(Options o)
{
    o.Allow("set");
    var recipe = Recipe.Load(o.Target("a recipe file"), o.All("set"));
    var check = new RecipeCheck(recipe);
    using (new Engine(recipe)) { } // setting the stage finds the remaining mistakes, such as a box that is too small
    foreach (var f in check.Facts) Console.WriteLine(f);
    foreach (var w in check.Warnings) Console.WriteLine("warning: " + w);
    if (check.Warnings.Count == 0) Console.WriteLine("no problems found");
    return 0;
}

static Action<Progress> Reporter()
{
    var last = Stopwatch.StartNew();
    return p =>
    {
        if (last.Elapsed.TotalSeconds < 5 || p.Step == p.LastStep) return;
        last.Restart();
        Console.WriteLine($"{100.0 * p.Step / p.LastStep,4:0}%  step {p.Step}  molecules {p.Analysis.Molecules}  largest {p.Analysis.Largest}  free atoms {p.Analysis.FreeAtoms}");
    };
}

static void Print(RunFolder folder, Summary s)
{
    Console.WriteLine($"{s.Name}: {s.Dim}D, {s.Atoms} atoms, {s.Steps} steps, {s.Seconds:0.0} s, {s.MicrosecondsPerStep:0.0} us/step on {s.Threads} thread{(s.Threads == 1 ? "" : "s")}");
    Console.WriteLine($"  {s.Reactions} reactions, {s.Molecules} molecules, largest {s.Largest}, {s.Rings} rings, {s.SpeciesCount} kinds, {s.FreeAtoms} free atoms, temperature {s.Temperature:0.00}");
    if (s.MostCommon.Count > 0) Console.WriteLine("  " + string.Join("  ", s.MostCommon.Take(6).Select(m => $"{m.Species} x{m.Count}")));
    foreach (var w in s.Warnings) Console.WriteLine("  warning: " + w);
    Console.WriteLine($"  saved in {folder.Path}");
}

/// <summary>Command line: a command, at most one target, and --options.</summary>
sealed class Options
{
    static readonly HashSet<string> Flags = ["force", "quiet"];
    readonly List<(string name, string value)> options = [];
    readonly string? target;
    public string Command { get; }

    public Options(string[] args)
    {
        Command = args.Length > 0 ? args[0] : "";
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                string name = args[i][2..];
                if (Flags.Contains(name)) options.Add((name, ""));
                else if (i + 1 < args.Length) options.Add((name, args[++i]));
                else throw new RecipeException($"--{name} needs a value");
            }
            else if (target is null) target = args[i];
            else throw new RecipeException($"unexpected argument '{args[i]}'");
        }
    }

    public string Target(string what) => target ?? throw new RecipeException($"'{Command}' needs {what}");
    public void Allow(params string[] names)
    {
        foreach (var (name, _) in options) if (!names.Contains(name)) throw new RecipeException($"'{Command}' has no option --{name}");
    }
    public bool Has(string name) => options.Any(o => o.name == name);
    public IEnumerable<string> All(string name) => options.Where(o => o.name == name).Select(o => o.value);
    public string? Text(string name) => All(name).LastOrDefault();
    public double Number(string name, double otherwise) => Text(name) is not { } t ? otherwise
        : double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 ? v : throw new RecipeException($"--{name} needs a number, got '{t}'");
    public long Whole(string name, long otherwise) => Number(name, otherwise) is var v && v == Math.Floor(v) && v < 1e15 ? (long)v : throw new RecipeException($"--{name} needs a whole number");
    public int[] List(string name, params int[] otherwise) => Text(name) is not { } t ? otherwise
        : t.Split(',').Select(p => int.TryParse(p, out int v) && v > 0 ? v : throw new RecipeException($"--{name} needs whole numbers separated by commas")).ToArray();
}
