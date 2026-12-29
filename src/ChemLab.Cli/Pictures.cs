using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using ChemLab;

/// <summary>The commands that turn a run into pictures or a video.</summary>
static class Pictures
{
    static readonly string[] Common = ["from", "to", "every", "color", "follow", "zoom", "turn", "unused", "threads", "quiet"];

    /// <summary>For 'run' and 'resume': collects the overview sheet while the simulation passes by.</summary>
    public static (Visits? visits, Action save) SheetFor(RunFolder folder, Recipe recipe, long first, long last)
    {
        if (recipe.Output.Pictures == 0) return (null, () => { });
        var sheet = new Sheet(recipe.Output.Pictures);
        return (new Visits(Visits.Spread(first, last, recipe.Output.Pictures), e => sheet.Add(new Scene(e), new View())), () => sheet.Compose().SavePng(folder.File("sheet.png")));
    }

    public static void Overview(Options o)
    {
        o.Allow([.. Common, "frames"]);
        var shots = new Shots(o);
        var steps = shots.Steps((int)o.Whole("frames", 12));
        var sheet = new Sheet(steps.Count);
        shots.Take(steps, defaultTurn: 0, steady: false, sheet.Add);
        sheet.Compose().SavePng(shots.Folder.File("sheet.png"));
        Console.WriteLine($"{steps.Count} picture{(steps.Count == 1 ? "" : "s")} on {shots.Folder.File("sheet.png")}");
    }

    public static void Render(Options o)
    {
        o.Allow([.. Common, "frames", "size", "no-label"]);
        var shots = new Shots(o);
        var steps = shots.Steps(o.Text("frames") is null && o.Text("every") is not null ? int.MaxValue : (int)o.Whole("frames", 12));
        string target = shots.Folder.ClearFrames();
        Directory.CreateDirectory(target);
        shots.Take(steps, defaultTurn: 0, steady: false, (scene, view) => shots.Draw(scene, view).SavePng(Path.Combine(target, $"step_{scene.Step:000000000000}.png")));
        Console.WriteLine($"{steps.Count} picture{(steps.Count == 1 ? "" : "s")} saved in {target}");
    }

    public static void Video(Options o)
    {
        o.Allow([.. Common, "seconds", "fps", "quality", "out", "size", "no-label"]);
        var shots = new Shots(o);
        double fps = o.Number("fps", 30), seconds = o.Number("seconds", 30);
        if (fps <= 0 || seconds <= 0) throw new RecipeException("--fps and --seconds must be above 0");
        var steps = shots.Steps(Math.Max(2, (int)Math.Round(fps * seconds)));
        string path = o.Text("out") ?? shots.Folder.File("video.mp4");
        using (var video = new VideoWriter(path, shots.Width, shots.Height, fps, (int)o.Whole("quality", 22)))
        {
            shots.Take(steps, defaultTurn: 90, steady: true, (scene, view) => video.Add(shots.Draw(scene, view)));
            video.Finish();
        }
        Console.WriteLine($"{path}: {steps.Count / fps:0.#} s, {shots.Width} x {shots.Height}, {new FileInfo(path).Length / 1e6:0.0} MB, one frame every {(steps.Count > 1 ? (steps[^1] - steps[0]) / (steps.Count - 1.0) : 0):0.#} steps");
    }

    /// <summary>What these commands have in common: which run, which part of it, and how to look at it.</summary>
    sealed class Shots
    {
        public RunFolder Folder { get; }
        public long First { get; }
        public long Last { get; }
        public int Width { get; }
        public int Height { get; }
        readonly Recipe recipe;
        readonly Options options;
        readonly Renderer renderer = new();
        readonly ColorBy colorBy;
        readonly int? follow;

        public Shots(Options o)
        {
            options = o;
            (Folder, recipe) = RunFolder.Open(o.Target("a run folder"));
            var snapshots = Folder.SnapshotSteps();
            if (snapshots.Count == 0) throw new RecipeException($"{Folder.Path} has no finished run");
            (First, Last) = (o.Whole("from", 0), o.Whole("to", snapshots[^1]));
            if (First > Last) throw new RecipeException("--from must not be after --to");
            var size = recipe.Space.Size;
            (Width, Height) = View.FitSize(new Vector3(size[0], size[1], recipe.Space.Dim == 3 ? size[2] : 0), 1080);
            if (o.Text("size") is { } text)
            {
                var parts = text.Split('x');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h) || w is < 16 or > 8192 || h is < 16 or > 8192) throw new RecipeException("--size needs width and height, such as 1920x1080");
                (Width, Height) = (w, h);
            }
            if (!Enum.TryParse(o.Text("color") ?? "element", ignoreCase: true, out colorBy) || !Enum.IsDefined(colorBy)) throw new RecipeException($"--color can be {string.Join(", ", Enum.GetNames<ColorBy>()).ToLowerInvariant()}");
            if (o.Text("follow") is { } target) follow = FindTarget(target);
        }

        /// <summary>Which steps to show: evenly spread over the chosen part of the run, or at a fixed distance until its end or until there are enough.</summary>
        public List<long> Steps(int count)
        {
            if (count < 1) throw new RecipeException("at least one picture is needed");
            if (options.Text("every") is null) return Visits.Spread(First, Last, count);
            long every = options.Whole("every", 1);
            if (every < 1) throw new RecipeException("--every must be at least 1");
            return Enumerable.Range(0, (int)Math.Min(count, (Last - First) / every + 1)).Select(i => First + i * every).ToList();
        }

        /// <summary>"largest" means the molecule that is largest at the end; its lowest atom number identifies it throughout.</summary>
        int FindTarget(string target)
        {
            using var end = Folder.LoadSnapshot(recipe, 1);
            if (int.TryParse(target, out int id) && id >= 0 && id < end.AtomCount) return id;
            if (target != "largest") throw new RecipeException($"--follow needs 'largest' or an atom number below {end.AtomCount}");
            var analysis = new MoleculeAnalysis(end);
            return Enumerable.Range(0, end.AtomCount).GroupBy(i => analysis.MoleculeOf[i]).MaxBy(m => m.Count())!.Min(end.Id);
        }

        public Image Draw(Scene scene, View view)
        {
            var image = renderer.Draw(scene, view);
            int scale = Math.Clamp(Height / 360, 1, 6);
            if (!options.Has("no-label")) image.Label(scene.Caption, 5 * scale, Height - 13 * scale, scale);
            return image;
        }

        /// <summary>Simulates and draws at the same time: the simulation runs ahead by a few frames.</summary>
        /// <param name="steady">Let the camera follow its target smoothly instead of exactly.</param>
        public void Take(IReadOnlyList<long> steps, float defaultTurn, bool steady, Action<Scene, View> show)
        {
            float turn = (float)options.Number("turn", defaultTurn);
            var view = new View { Width = Width, Height = Height, Zoom = (float)options.Number("zoom", 1), UnusedSize = (float)options.Number("unused", 0.6) };
            if (view.Zoom <= 0) throw new RecipeException("--zoom must be above 0");
            using var scenes = new BlockingCollection<Scene>(4);
            using var stop = new CancellationTokenSource();
            bool deviated = false;
            var simulation = Task.Run(() =>
            {
                try
                {
                    foreach (var engine in Folder.Replay(recipe, steps, (int)options.Whole("threads", 0), () => deviated = true)) scenes.Add(new Scene(engine, colorBy, follow), stop.Token);
                }
                catch (OperationCanceledException) { }
                finally { scenes.CompleteAdding(); }
            });
            var clock = Stopwatch.StartNew();
            Vector3? centre = null;
            int done = 0;
            try
            {
                foreach (var scene in scenes.GetConsumingEnumerable())
                {
                    if (scene.Target is { } target) centre = steady && centre is { } c ? c + 0.15f * scene.Offset(c, target) : target; // follow smoothly
                    show(scene, view with { Centre = centre, Yaw = view.Yaw + turn * done / Math.Max(1, steps.Count - 1) });
                    done++;
                    if (options.Has("quiet") || clock.Elapsed.TotalSeconds < 5) continue;
                    clock.Restart();
                    Console.WriteLine($"{100.0 * done / steps.Count,4:0}%  step {scene.Step}");
                }
            }
            finally
            {
                stop.Cancel();
                ((IAsyncResult)simulation).AsyncWaitHandle.WaitOne(); // it must not outlive the things it uses
            }
            simulation.GetAwaiter().GetResult();
            if (deviated) Console.WriteLine("warning: the repeated simulation is not identical to the saved run, for example because the program or the recipe has changed since; the pictures between snapshots show a different course of events");
        }
    }
}
