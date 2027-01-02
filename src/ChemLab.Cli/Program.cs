using System.Diagnostics;
using System.Globalization;
using ChemLab;

const string Help = """
    chemlab - artificial chemistry simulator

      chemlab run <recipe.json> [options]     simulate and save the results in a folder
      chemlab resume <run folder> [options]   continue a run from its latest snapshot
      chemlab sweep <recipe.json> [options]   run many variants of a recipe and compare them
      chemlab search <recipe.json> [options]  look for rules that make molecules copy themselves
      chemlab growth <run folder> [options]   test which molecules of a run copy themselves
      chemlab family <run folder>             show and draw who descends from whom
      chemlab sheet <run folder> [options]    redraw the overview: several moments on one picture
      chemlab render <run folder> [options]   save single pictures (PNG) in <run folder>/frames
      chemlab video <run folder> [options]    make a video (MP4); needs ffmpeg
      chemlab film <film.json> [options]      make a video of several shots, described in a file
      chemlab join <video> <video> ... --out <file>  put videos together, with music if wanted
      chemlab check <recipe.json>             explain a recipe and report likely mistakes
      chemlab bench [options]                 measure the speed of this machine

    Options
      --out <folder>       where to save the run (default: runs/<name>-s<seed>)       run
      --force              replace an earlier run in that folder                       run
      --seed <n>           same as --set seed=<n>                                      run
      --steps <n>          run: total steps; resume: additional steps; 1e6 works too   run, resume
      --set <path>=<value> change a recipe entry, e.g. --set elements.A.count=500      run, resume, check, bench
      --threads <n>        default: by system size; use 1 when starting several runs   all except check, bench
      --quiet              only print the final result                                 all except check, bench
      --atoms <n,n,...>    system sizes (default: 1500,10000,50000,200000)             bench
      --threads <n,n,...>  thread counts (default: 1, 4 and most)                   bench
      --seconds <s>        time per measurement (default: 1)                           bench

    Options for sweep; also --set, --steps, --force, --quiet and --out as above
      --vary <path>=<list> values such as physics.temperature=0.8,1,1.2 or 0.8..1.4:4 (four values)
                           or 0.001..1:4log; several --vary options are combined with each other,
                           but entries in one option, joined by ';', change together: a=1,2;b=5,6
      --variant "<name>: <path>=<value>; <path>=<value>"
                           add one variant with several changes; for a rule, the value 'off' removes it
      --track <list>       count these molecules throughout, e.g. EBF,EGF or E*F (* any atoms, ? one)
      --controls           add the recipe without each of its rules and without its starting molecules
      --seeds <n>          runs per variant (default: 4)
      --parallel <n>       runs at the same time (default: three quarters of the processor's threads)
      --no-growth          do not test copied molecules for growth

    Options for search; also --set, --steps, --force, --quiet, --out and --parallel as above
      --count <n>          rule sets to try (default: 2000)
      --seed <n>           another number gives another search (default: 1)
      --random             make every rule set at random; default: change the best ones so far,
                           starting from the rules in the recipe or, if it has none, from random ones
      --states <n>         new rules use the states 0 to n-1 (default: 6)
      --rules <n>          rules in a random rule set (default: 10)
      --most-rules <n>     changes never make a rule set longer than this (default: 16)

    Options for growth
      --molecule <name>    test this one, as named in species.csv; default: the most copied and most common
      --candidates <n>     how many to choose (default: 4)
      --with <name>        place this molecule in the soup as well, as many as in the run, or e.g. "EBF x50";
                           default: none, but a copied molecule that does not multiply alone
                           is tested again together with the other copied ones
      --at <step>          take the molecules from this moment (default: the end)
      --copies <n>         molecules placed in a fresh soup (default: 4)
      --seeds <n>          trials per molecule (default: 3)
      --steps <n>          give up after this many (default: twice as many as in the recipe)
      --parallel <n>       trials at the same time

    Options for pictures: sheet, render and video
      --from <n>, --to <n> show only this part of the run (default: all of it)
      --frames <n>         sheet, render: number of pictures (default: 12)
      --every <n>          steps between pictures; for videos, see below
      --color <what>       element (default), state, molecule or species
      --follow <what>      keep 'largest' or the molecule with atom <n> in the middle
      --zoom <x>           enlarge x times
      --turn <degrees>     3D: turn the box by this angle (default: video 90, otherwise 0)
      --unused <x>         size of unbonded, unchanged atoms: 0 hides them (default: 0.6)
      --size <w>x<h>       render, video: in pixels (default: 1080 for the longer side)
      --no-label           render, video: leave out the step number

    Options for video. Those marked with * can change during the video: "0:4, 10:4, 20:1" stands for
    4 until second 10, and then gradually less until it is 1 at second 20.
      --seconds <s>        length (default: 30)
      --every <n> *        steps between pictures: 2 to 5 shows how atoms connect, 40 how molecules move.
                           It is meant for 30 pictures per second; with another --fps, the speed stays the same.
                           "3..20" with --follow: 3 while the followed molecule changes, otherwise up to 20
      --smooth <s>         movements are averaged over about twice this time, which removes the
                           trembling; 0 shows it (default: 0.2)
      --highlight <list>   show these molecules clearly and the rest faintly: names or patterns such as
                           EABF,E*F, or 2+ for all with two atoms or more (default: 2+); also free atoms
                           in one state, such as E20
      --faint <x> *        how visible the rest is (default: 0.13)
      --loose <elements>   show only these free atoms in the background, e.g. H,T
      --layer <x> *        3D: free atoms only in a slice of this thickness through the middle; 0: all (default)
      --focus <x> *        only things within this distance of the middle are clear; 0: all (default)
      --follow <what> *    also a molecule such as EABF or E*F (the first one), 'box', or a point: 12/8
      --zoom <x> *, --turn <degrees> *, --pitch <degrees> *
      --cut <x> *          3D: cut away the front, 1 up to the middle (default: 0)
      --open <elements>    the cut removes only these, e.g. H,T
      --colors <list>      e.g. A=#38bdf8,B=#a3e635
      --paint <list>       like --colors, for elements in highlighted molecules; M=own gives every
                           molecule a colour of its own
      --bonded <list>      another colour for an element, but only in molecules, e.g. M=#5b8def
      --vivid <x>          stronger colours for everything that is drawn clearly, e.g. 2 (default: 1, no change)
      --outline <list>     a line around each molecule that contains the element, e.g. G=#f43f5e,B=#a3e635;
                           M=own as for --paint. Atoms keep their own colours
      --stretch <x>        draw a bond that catches a free atom longer by up to x at first, and let it pull
                           the atom in, so that it can be seen. The simulation stays the same (default: 0)
      --snap <x>           draw a bond that breaks in red, and let its two sides jump up to x apart for a
                           moment. The simulation stays the same (default: 0)
      --fill <list>        fill closed cells whose wall contains the element, as for --outline. With M=own,
                           every cell gets a colour of its own, and those without molecules inside are grey.
                           In 3D, the walls of bubbles get these colours, and --cut opens each in its middle.
                           M=family (also for --outline): daughters get a colour close to that of their mother
                           M=mix: the colours that --outline gives the molecules inside, each by its share
      --divisions <x>      with --fill: mother and daughter shine for a moment when a cell divides, e.g. 1
      --no-edge            with --fill: every cell is drawn once and in one piece, also where it has grown
                           beyond the edge of the box. Otherwise, the rest of it is at the opposite side
      --reactions <when>   a box with the latest reactions of the followed molecule, from second 0-36, or all
                           the time: all. The words below each one are the remark behind its rule in the
                           recipe: "A0 + B0 -> A1-B1 // they join"
      --count <list>       numbers and a curve: molecules that contain an element, or closed cells with
                           molecules inside, e.g. G=predators,B=prey or cells=cells;
                           "40-68 G=predators" from second 40 to 68
      --counter <list>     the same numbers without a panel and without a curve
      --glow <x> *         light around highlighted molecules (default: 0.5)
      --title <text>, --subtitle <text>
      --text "2-7 <text>"  a caption from second 2 to 7, or "@1200+5 <text>": for 5 seconds from step 1200;
                           can be repeated; [#a3e635]words[/] are coloured
      --no-box             3D: no lines along the edges of the box
      --fixed-box          3D: with --follow, the edge of the box stays where it is and only the camera moves
      --snapshots          show only moments of which there is a snapshot, so that nothing is calculated again
      --fade <s>           from and to black (default: 0)
      --fps <n>            pictures per second (default: 30)
      --quality <n>        lower is better and larger (default: 20)
      --clean <folder>     keep a video of each shot without words in this folder. As long as only words change,
                           they are drawn onto these pictures, and nothing is rendered again. Several shots can
                           be made at the same time by several calls with --shot. Empty it after a new build
      --out <file>         default: <run folder>/video.mp4

    Options for film: --size, --fps, --quality, --out, --title, --subtitle, --fade, --clean, --threads, --quiet and
      --shot <n>           only this shot, for trying things out
      --pieces <n>         with --clean: draw each shot at this many places at the same time (default: 1). Each of them
                           needs as much memory as the whole shot
      --crossfade <s>      between shots (default: 1)
      --joined <s>         for a film that becomes a part of a longer video: how long the cross-fades at its ends
                           will be. Numbers and boxes in the corners then make room for those of the next film

    Options for join: --out <file>, --crossfade, --fade, --quality, --threads and
      --music <file>       this music, again from its beginning if it is too short; it fades out at the end
    """;

try
{
    var options = new Options(args);
    switch (options.Command)
    {
        case "run": Run(options); return 0;
        case "resume": Resume(options); return 0;
        case "sheet": Pictures.Overview(options); return 0;
        case "render": Pictures.Render(options); return 0;
        case "video": Film.Video(options); return 0;
        case "film": Film.FromFile(options); return 0;
        case "join": Film.Join(options); return 0;
        case "sweep": Explore.SweepRecipe(options); return 0;
        case "search": Explore.SearchRules(options); return 0;
        case "growth": Explore.Growth(options); return 0;
        case "family": Explore.Family(options); return 0;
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
    var (visits, saveSheet) = Pictures.SheetFor(folder, recipe, 0, recipe.Steps);
    var summary = folder.Start(recipe, (int)o.Whole("threads", 0), o.Has("quiet") ? null : Reporter(), visits);
    saveSheet();
    Print(folder, summary);
}

static void Resume(Options o)
{
    o.Allow("steps", "set", "threads", "quiet");
    long steps = o.Whole("steps", 0);
    if (steps <= 0) throw new RecipeException("resume needs --steps <additional steps>");
    var (folder, recipe) = RunFolder.Open(o.Target("a run folder"), o.All("set"));
    Action saveSheet = () => { };
    var summary = folder.Resume(recipe, steps, (int)o.Whole("threads", 0), o.Has("quiet") ? null : Reporter(), (first, last) =>
    {
        (var visits, saveSheet) = Pictures.SheetFor(folder, recipe, first, last);
        return visits;
    });
    saveSheet();
    Print(folder, summary);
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
    if (s.Copied.Where(c => c.Generations >= 2).Take(4).ToList() is { Count: > 0 } copied)
        Console.WriteLine("  copied from parent to child: " + string.Join(", ", copied.Select(c => $"{c.Species} {c.Copies} times over {c.Generations} generations")));
    if (s.Heredity is { Bits: >= 0.1 } h) Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  heredity: {h.Bits:0.00} bits; {100 * h.Fidelity:0}% of {h.Births} births were exact copies"));
    if (s.Cells > 0 || s.Divisions > 0) Console.WriteLine($"  {s.Cells} closed cells, {s.Divisions} divisions, {s.CompleteDivisions} of them with molecules on both sides");
    if (s.Selection is { } selection) Console.WriteLine($"  {selection}");
    foreach (var w in s.Warnings) Console.WriteLine("  warning: " + w);
    Console.WriteLine($"  saved in {folder.Path}");
}

/// <summary>Command line: a command, at most one target, and --options.</summary>
sealed class Options
{
    /// <summary>Options without a value.</summary>
    public static readonly HashSet<string> Flags = ["force", "quiet", "no-label", "no-box", "fixed-box", "no-edge", "snapshots", "controls", "no-growth", "random"];
    readonly List<(string name, string value)> options = [];
    readonly List<string> targets = [];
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
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) options.Add((name, args[++i]));
                else throw new RecipeException($"--{name} needs a value");
            }
            else if (targets.Count == 0 || Command == "join") targets.Add(args[i]);
            else throw new RecipeException($"unexpected argument '{args[i]}'");
        }
    }

    public string Target(string what) => Targets(what)[0];
    public IReadOnlyList<string> Targets(string what) => targets.Count > 0 ? targets : throw new RecipeException($"'{Command}' needs {what}");
    public void Allow(params string[] names)
    {
        foreach (var (name, _) in options) if (!names.Contains(name)) throw new RecipeException($"'{Command}' has no option --{name}");
    }
    public bool Has(string name) => options.Any(o => o.name == name);
    public IEnumerable<string> All(string name) => options.Where(o => o.name == name).Select(o => o.value);
    public string? Text(string name) => All(name).LastOrDefault();
    /// <summary>All options but these, as text.</summary>
    public IEnumerable<string> Except(params string[] names) => options.Where(o => !names.Contains(o.name)).Select(o => $"{o.name}={o.value}");
    public double Number(string name, double otherwise) => Text(name) is not { } t ? otherwise
        : double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 ? v : throw new RecipeException($"--{name} needs a number, got '{t}'");
    public long Whole(string name, long otherwise) => Number(name, otherwise) is var v && v == Math.Floor(v) && v < 1e15 ? (long)v : throw new RecipeException($"--{name} needs a whole number");
    public int[] List(string name, params int[] otherwise) => Text(name) is not { } t ? otherwise
        : t.Split(',').Select(p => int.TryParse(p, out int v) && v > 0 ? v : throw new RecipeException($"--{name} needs whole numbers separated by commas")).ToArray();
}
