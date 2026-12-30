using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChemLab;

/// <summary>Videos with smooth motion: one shot of a run, or a film of several shots that are described in a file.</summary>
static class Film
{
    static readonly string[] ShotOptions =
        ["from", "to", "seconds", "every", "color", "colors", "paint", "highlight", "focus", "faint", "unused", "glow", "smooth", "follow", "zoom", "turn", "pitch", "cut", "open", "text", "no-label", "no-box", "threads", "quiet"];
    static readonly string[] Whole = ["title", "subtitle", "size", "fps", "quality", "fade", "crossfade", "out"];

    public static void Video(Options o)
    {
        o.Allow([.. ShotOptions, .. Whole.Where(w => w != "crossfade")]);
        string run = o.Target("a run folder");
        Make(o, o.Text("out") ?? Path.Combine(run, "video.mp4"), [(run, o)]);
    }

    /// <summary>The file lists shots. Each has the options of 'video' and either a run folder or a recipe, which is run first if necessary.</summary>
    public static void FromFile(Options o)
    {
        o.Allow([.. Whole, "shot", "threads", "quiet"]);
        string path = o.Target("a film file");
        JsonElement film;
        try { film = JsonDocument.Parse(File.ReadAllText(path), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement; }
        catch (JsonException e) { throw new RecipeException($"{path} is not valid: {e.Message}"); }
        var general = new List<string>();
        foreach (var p in film.EnumerateObject())
            if (Whole.Contains(p.Name)) Append(general, p.Name, p.Value);
            else if (p.Name is not ("shots" or "description")) throw new RecipeException($"{path}: unknown entry '{p.Name}'");
        foreach (string name in (string[])[.. Whole, "quiet", "threads"]) // the command line has the last word
            if (o.Has(name)) general.AddRange(o.Text(name) is { Length: > 0 } text ? ["--" + name, text] : ["--" + name]);
        var options = new Options(["film", .. general]);
        if (!film.TryGetProperty("shots", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0) throw new RecipeException($"{path} needs a list of 'shots'");

        var shots = new List<(string, Options)>();
        int only = (int)o.Whole("shot", 0), number = 0;
        foreach (var shot in list.EnumerateArray())
        {
            if (++number != only && only != 0) continue;
            var arguments = new List<string>();
            foreach (var p in shot.EnumerateObject())
                if (ShotOptions.Contains(p.Name)) Append(arguments, p.Name, p.Value);
                else if (p.Name is not ("run" or "recipe" or "set" or "seed" or "steps" or "description")) throw new RecipeException($"{path}, shot {number}: unknown entry '{p.Name}'");
            foreach (string name in (string[])["quiet", "threads"]) if (o.Has(name)) arguments.AddRange(name == "quiet" ? ["--quiet"] : ["--threads", o.Text(name)!]);
            shots.Add((RunOf(shot, Path.GetDirectoryName(Path.GetFullPath(path))!, number, o), new Options(["video", .. arguments])));
        }
        if (shots.Count == 0) throw new RecipeException($"{path} has no shot {only}");
        Make(options, options.Text("out") ?? Path.ChangeExtension(path, ".mp4"), shots);
    }

    static void Append(List<string> arguments, string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) foreach (var one in value.EnumerateArray()) Append(arguments, name, one);
        else if (value.ValueKind == JsonValueKind.True) arguments.Add("--" + name);
        else if (value.ValueKind != JsonValueKind.False) arguments.AddRange(["--" + name, value.ToString()]);
    }

    /// <summary>The run folder of a shot. Runs of recipes are kept, and used again as long as their settings stay the same.</summary>
    static string RunOf(JsonElement shot, string home, int number, Options o)
    {
        if (shot.TryGetProperty("run", out var run)) return Path.Combine(home, run.GetString()!);
        if (!shot.TryGetProperty("recipe", out var file)) throw new RecipeException($"shot {number} needs a 'recipe' or a 'run'");
        var changes = new List<string>();
        if (shot.TryGetProperty("set", out var set)) changes.AddRange(set.EnumerateArray().Select(s => s.GetString()!));
        foreach (string name in (string[])["seed", "steps"]) if (shot.TryGetProperty(name, out var v)) changes.Add($"{name}={v}");
        var recipe = Recipe.Load(Path.Combine(home, file.GetString()!), changes);
        if (recipe.Output.SnapshotEvery == 0) recipe.Output.SnapshotEvery = Math.Max(1, recipe.Steps / 20); // so that late moments are found quickly
        string text = recipe.ToJson(), code = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();
        string path = Path.Combine("runs", "films", $"{recipe.Name}-{code}");
        if (File.Exists(Path.Combine(path, "summary.json"))) return path;
        if (!o.Has("quiet")) Console.WriteLine($"shot {number}: running {recipe.Name}, seed {recipe.Seed}, {recipe.Steps} steps");
        RunFolder.Create(path, recipe, replace: true).Start(recipe, (int)o.Whole("threads", 0));
        return path;
    }

    static void Make(Options o, string path, IReadOnlyList<(string run, Options options)> list)
    {
        double fps = o.Number("fps", 30);
        if (fps <= 0) throw new RecipeException("--fps must be above 0");
        (int, int)? size = null;
        if (o.Text("size") is { } text)
        {
            var parts = text.Split('x');
            if (parts.Length != 2 || !int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h) || w is < 16 or > 8192 || h is < 16 or > 8192) throw new RecipeException("--size needs width and height, such as 1920x1080");
            size = (w, h);
        }
        var shots = new List<Shot>();
        foreach (var (run, options) in list)
        {
            shots.Add(new Shot(run, options, fps, size));
            size ??= (shots[0].Width, shots[0].Height);
        }
        var (width, height) = size!.Value;
        int cross = shots.Count > 1 ? (int)(o.Number("crossfade", 1) * fps) : 0, fade = (int)(o.Number("fade", 0) * fps);
        if (shots.Any(s => s.Steps.Count <= 2 * cross)) throw new RecipeException("every shot must be longer than two cross-fades");
        int total = shots.Sum(s => s.Steps.Count) - cross * (shots.Count - 1), number = 0;

        var words = new Words(width, height, fps);
        bool titled = o.Text("title") is not null;
        if (titled) words.Title(o.Text("title")!, o.Text("subtitle") ?? "");
        for (int s = 0, start = 0; s < shots.Count; start += shots[s++].Steps.Count - cross) words.Add(shots[s], start, s > 0 ? cross : 0, s < shots.Count - 1 ? cross : 0);

        var clock = Stopwatch.StartNew();
        double told = 0;
        using (var video = new VideoWriter(path, width, height, fps, (int)o.Whole("quality", 20), words.ToString()))
        {
            var tail = new Queue<Image>(); // the end of the previous shot, which the next one is mixed with
            foreach (var shot in shots)
            {
                int k = 0, count = shot.Steps.Count;
                bool last = shot == shots[^1];
                shot.Draw(image =>
                {
                    if (tail.Count > 0 && k < cross) Mix(image, tail.Dequeue(), (k + 1f) / (cross + 1));
                    if (!last && k >= count - cross) tail.Enqueue(image);
                    else Write(image);
                    k++;
                });
            }
            video.Finish();

            void Write(Image image)
            {
                float bright = fade == 0 ? 1 : Math.Clamp(Math.Min(number + 1, total - number) / (float)fade, 0, 1);
                if (titled) bright *= 0.3f + 0.7f * (float)Math.Clamp((number / fps - Words.TitleEnd + 0.8) / 1.2, 0, 1); // dark behind the title
                if (bright < 1) for (int i = 0; i < image.Pixels.Length; i++) image.Pixels[i] = (byte)(image.Pixels[i] * bright);
                video.Add(image);
                number++;
                if (o.Has("quiet") || clock.Elapsed.TotalSeconds - told < 10) return;
                told = clock.Elapsed.TotalSeconds;
                Console.WriteLine($"{100.0 * number / total,4:0}%");
            }
        }
        Console.WriteLine($"{path}: {number / fps:0.#} s, {width} x {height}, {new FileInfo(path).Length / 1e6:0.0} MB, made in {clock.Elapsed.TotalSeconds:0} s");
    }

    static void Mix(Image image, Image other, float share)
    {
        for (int i = 0; i < image.Pixels.Length; i++) image.Pixels[i] = (byte)(other.Pixels[i] + (image.Pixels[i] - other.Pixels[i]) * share + 0.5f);
    }

    /// <summary>One continuous piece of a video.</summary>
    sealed class Shot
    {
        public int Width { get; }
        public int Height { get; }
        /// <summary>The step that each picture shows.</summary>
        public List<double> Steps { get; }
        public Options Options { get; }

        readonly RunFolder folder;
        readonly Recipe recipe;
        readonly Look look;
        readonly double fps;
        readonly Timeline<string>? follow;
        readonly Func<double, double> zoom, turn, pitch, cut, focus, faint, glow;

        public Shot(string run, Options o, double fps, (int width, int height)? size)
        {
            (Options, this.fps) = (o, fps);
            (folder, recipe) = RunFolder.Open(run);
            var snapshots = folder.SnapshotSteps();
            if (snapshots.Count == 0) throw new RecipeException($"{folder.Path} has no finished run");
            long first = o.Whole("from", 0), last = o.Whole("to", snapshots[^1]);
            if (first >= last) throw new RecipeException("--from must be before --to and before the end of the run");
            var box = recipe.Space.Size;
            (Width, Height) = size ?? View.FitSize(new Vector3(box[0], box[1], recipe.Space.Dim == 3 ? box[2] : 0), 1080);
            if (!Enum.TryParse<ColorBy>(o.Text("color") ?? "element", ignoreCase: true, out var colorBy) || !Enum.IsDefined(colorBy)) throw new RecipeException($"--color can be {string.Join(", ", Enum.GetNames<ColorBy>()).ToLowerInvariant()}");
            look = new Look
            {
                ColorBy = colorBy,
                Elements = Pairs("colors", "").ToDictionary(),
                Paint = Pairs("paint", "|own"),
                Highlight = o.Text("highlight")?.Split(',', StringSplitOptions.TrimEntries) ?? ["2+"],
                Open = o.Text("open")?.Split(',', StringSplitOptions.TrimEntries) ?? [],
                Smoothness = o.Number("smooth", 0.2) * fps,
            };
            foreach (var (element, _) in look.Elements) if (!recipe.Elements.ContainsKey(element)) throw new RecipeException($"--colors: unknown element '{element}'");

            double seconds = o.Number("seconds", 30);
            if (seconds is not (> 0 and <= 36000)) throw new RecipeException("--seconds must be above 0");
            int count = Math.Max(2, (int)Math.Round(fps * seconds));
            if (o.Text("follow") is { } targets) follow = Timeline<string>.Parse("follow", targets, t => FindTarget(t, first, last));
            if (o.Text("every") is { } text)
            {
                var pace = Timeline.Pace("every", text);
                var each = Enumerable.Range(0, count).Select(k => pace(k / fps)).ToList();
                var events = each.Any(p => p.slow != p.fast) ? Events(first, Math.Min(last, first + (long)each.Sum(p => Math.Max(p.slow, p.fast)))) : [];
                Steps = Timeline.Steps(pace, first, last, count, fps, events);
                if (Steps.Count < 2) throw new RecipeException("the run is too short for this video");
            }
            else Steps = [.. Enumerable.Range(0, count).Select(k => first + (last - first) * (double)k / (count - 1))];

            zoom = Timeline.Ratio("zoom", o.Text("zoom") ?? "1");
            pitch = Timeline.Linear("pitch", o.Text("pitch") ?? "20");
            cut = Timeline.Linear("cut", o.Text("cut") ?? "0", 0);
            focus = Timeline.Linear("focus", o.Text("focus") ?? "0", 0);
            faint = Timeline.Linear("faint", o.Text("faint") ?? "0.13", 0);
            glow = Timeline.Linear("glow", o.Text("glow") ?? "0.5", 0);
            string turning = o.Text("turn") ?? "90";
            var angle = Timeline.Linear("turn", turning);
            turn = turning.Contains(':') ? angle : s => angle(0) * s * fps / Steps.Count; // one number is the whole turn
        }

        List<(string, string)> Pairs(string option, string orWord) => [.. (Options.Text(option) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Regex.Match(p, $"^([A-Z][a-z]*)=(#[0-9a-fA-F]{{6}}{orWord})$") is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : throw new RecipeException($"--{option} needs elements and colours, such as A=#38bdf8,B=#a3e635"))];

        /// <summary>
        /// An atom number, 'box' for the middle of the box, a point such as 12/8 or 12/8/5, a name such as EABF or E*F for the first
        /// molecule of that kind from the beginning of the shot, or 'largest' for the molecule that is largest at the end of the run.
        /// </summary>
        string FindTarget(string target, long first, long last)
        {
            if (target == "box" || Regex.IsMatch(target, @"^[\d.]+(/[\d.]+){1,2}$")) return target;
            using var end = folder.LoadSnapshot(recipe, 1);
            if (int.TryParse(target, out int id) && id >= 0 && id < end.AtomCount) return target;
            if (Regex.IsMatch(target, @"^[A-Z][A-Za-z*?-]*$"))
            {
                var name = Track.Pattern(target);
                int every = recipe.Reactions.Every;
                foreach (var engine in folder.Replay(recipe, Enumerable.Range(0, (int)Math.Min(int.MaxValue - 1, (last - first) / every) + 1).Select(k => first + (long)k * every), 1))
                {
                    var molecules = new MoleculeAnalysis(engine);
                    var found = Enumerable.Range(0, engine.AtomCount).Where(i => engine.BondCount(i) > 0 && name.IsMatch(molecules.NameOf(i))).Select(engine.Id).ToArray();
                    if (found.Length > 0) return found.Min().ToString(CultureInfo.InvariantCulture);
                }
                throw new RecipeException($"--follow: there is no {target} in this part of the run");
            }
            if (target != "largest") throw new RecipeException($"--follow needs an atom number below {end.AtomCount}, a molecule such as EABF, 'largest', 'box', or a point such as 12/8");
            var analysis = new MoleculeAnalysis(end);
            return Enumerable.Range(0, end.AtomCount).GroupBy(i => analysis.MoleculeOf[i]).MaxBy(m => m.Count())!.Min(end.Id).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Steps at which a followed molecule gains or loses a bond.</summary>
        List<long> Events(long first, long last)
        {
            var atoms = Enumerable.Range(0, 1 + (int)Options.Number("seconds", 30)).Select(s => TargetAt(s)).Where(t => int.TryParse(t, out _)).Select(t => int.Parse(t!)).Distinct().ToArray();
            if (atoms.Length == 0) throw new RecipeException("--every with two speeds needs --follow <atom>: it is slow while something happens to that molecule");
            var events = new List<long>();
            var before = new long[atoms.Length];
            int every = recipe.Reactions.Every;
            var steps = Enumerable.Range(0, (int)((last - first) / every) + 1).Select(k => first + (long)k * every);
            foreach (var engine in folder.Replay(recipe, steps, 1))
                for (int a = 0; a < atoms.Length; a++)
                {
                    long now = BondsOf(engine, atoms[a]);
                    if (now != before[a] && engine.Step > first) events.Add(engine.Step);
                    before[a] = now;
                }
            return events;
        }

        static long BondsOf(Engine engine, int id)
        {
            int start = 0;
            while (engine.Id(start) != id) start++;
            var members = new List<int> { start };
            var seen = new HashSet<int>(members);
            long code = 0;
            for (int k = 0; k < members.Count; k++)
                for (int b = 0; b < engine.BondCount(members[k]); b++)
                {
                    int partner = engine.Bond(members[k], b);
                    code += HashCode.Combine(Math.Min(engine.Id(members[k]), engine.Id(partner)) * 7919L + Math.Max(engine.Id(members[k]), engine.Id(partner))) * 31L + 1;
                    if (seen.Add(partner)) members.Add(partner);
                }
            return code;
        }

        string? TargetAt(double seconds) => follow?.At(seconds) is var (before, after, progress) ? progress > 0 ? after : before : null;

        static Vector3 Find(Scene scene, string target)
        {
            if (int.TryParse(target, out int atom)) return scene.MiddleOf(atom);
            if (target == "box") return scene.Box / 2;
            var p = target.Split('/').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return new(p[0], p[1], p.Length > 2 ? p[2] : 0);
        }

        /// <summary>Simulates, smooths and draws at the same time, a few pictures apart.</summary>
        public void Draw(Action<Image> show)
        {
            var samples = Motion.Samples(Steps);
            using var scenes = new BlockingCollection<Scene>(6);
            using var stop = new CancellationTokenSource();
            bool deviated = false;
            var simulation = Task.Run(() =>
            {
                try
                {
                    var engines = folder.Replay(recipe, samples.Select(s => s.step), (int)Options.Whole("threads", 0), () => deviated = true);
                    foreach (var scene in new Motion(look, recipe).Scenes(engines, samples)) scenes.Add(scene, stop.Token);
                }
                catch (OperationCanceledException) { }
                finally { scenes.CompleteAdding(); }
            });
            var renderer = new Renderer();
            Vector3? centre = null;
            var speed = Vector3.Zero;
            int k = 0;
            try
            {
                foreach (var scene in scenes.GetConsumingEnumerable())
                {
                    double t = k++ / fps;
                    if (follow?.At(t) is var (before, after, progress))
                    {
                        var target = Find(scene, before);
                        if (progress > 0) target += progress * scene.Offset(target, Find(scene, after));
                        if (centre is not { } c) centre = target;
                        else // like a camera on a spring that does not swing
                        {
                            const float Stiffness = 2.2f;
                            float dt = (float)(1 / fps);
                            speed += dt * (Stiffness * Stiffness * scene.Offset(c, target) - 2 * Stiffness * speed);
                            centre = c + dt * speed;
                        }
                    }
                    show(renderer.Draw(scene, new View
                    {
                        Width = Width, Height = Height, Centre = centre, Zoom = (float)zoom(t), Yaw = 25 + (float)turn(t), Pitch = (float)pitch(t), Cut = (float)Math.Min(1, cut(t)),
                        Focus = (float)focus(t), Faint = (float)faint(t), Glow = (float)glow(t), UnusedSize = (float)Options.Number("unused", 0.6), Frame = !Options.Has("no-box"),
                    }));
                }
            }
            finally
            {
                stop.Cancel();
                ((IAsyncResult)simulation).AsyncWaitHandle.WaitOne(); // it must not outlive the things it uses
            }
            simulation.GetAwaiter().GetResult();
            if (deviated) Console.WriteLine("warning: the repeated simulation is not identical to the saved run, for example because the program or the recipe has changed since");
        }

    }

    /// <summary>Titles, captions and step numbers, as subtitles in the ASS format that ffmpeg draws into the pictures.</summary>
    sealed class Words(int width, int height, double fps)
    {
        /// <summary>Seconds after which the title has disappeared.</summary>
        public const double TitleEnd = 4.5;
        readonly StringBuilder lines = new();

        public void Title(string title, string subtitle)
        {
            Line("Title", 0.3, TitleEnd, @"{\fad(700,900)}" + Colored(title) + (subtitle == "" ? "" : @"\N{\fnSegoe UI\fs" + Size(42) + "}" + Colored(subtitle)));
        }

        /// <param name="start">Number of the shot's first picture in the whole film.</param>
        public void Add(Shot shot, int start, int crossBefore, int crossAfter)
        {
            double from = start / fps, end = shot.Steps.Count / fps;
            var captions = new List<(double from, double to, string words)>();
            foreach (string text in shot.Options.All("text"))
            {
                var m = Regex.Match(text, @"^\s*(@?)([\d.]+)\s*([-+])\s*([\d.]+)\s+(.+)$");
                if (!m.Success || (m.Groups[1].Value == "@") != (m.Groups[3].Value == "+"))
                    throw new RecipeException($"--text needs seconds and words, such as \"2-7 A strand of four atoms\", or a step and seconds, such as \"@12000+5 The first copy\"; got '{text}'");
                double a = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), b = double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                if (m.Groups[1].Value == "@")
                {
                    int picture = shot.Steps.FindIndex(s => s >= a);
                    if (picture < 0) throw new RecipeException($"--text: step {a} is not in this shot, which ends at step {shot.Steps[^1]:0}");
                    (a, b) = (picture / fps, picture / fps + b);
                }
                captions.Add((a, b, m.Groups[5].Value));
            }
            captions.Sort();
            for (int k = 0; k < captions.Count; k++) // one at a time
            {
                double until = Math.Min(captions[k].to, k + 1 < captions.Count ? captions[k + 1].from : end);
                if (until <= captions[k].from) continue;
                // A wide dark halo first, so that the words can be read on top of any picture.
                string plain = Regex.Replace(captions[k].words, @"\[(#\w{6}|/)\]", "");
                Line("Caption", from + captions[k].from, from + until, $@"{{\fad(500,400)\1a&HFF&\bord{Size(26)}\blur{Size(22)}}}" + Colored(plain));
                Line("Caption", from + captions[k].from, from + until, @"{\fad(500,400)\blur2}" + Colored(captions[k].words), layer: 1);
            }
            if (shot.Options.Has("no-label")) return;
            const int Each = 3; // pictures per number: faster ones cannot be read
            for (int k = crossBefore / 2; k < shot.Steps.Count - crossAfter / 2; k += Each)
                Line("Step", from + k / fps, from + Math.Min(k + Each, shot.Steps.Count - crossAfter / 2) / fps, string.Create(CultureInfo.InvariantCulture, $"step {shot.Steps[k]:#,0}"));
        }

        /// <summary>[#a3e635]words[/] are drawn in that colour.</summary>
        static string Colored(string text) => Regex.Replace(text.Replace("{", "(").Replace("}", ")"), @"\[#(\w\w)(\w\w)(\w\w)\]", @"{\c&H$3$2$1&}").Replace("[/]", @"{\c&HF4EEE8&}");

        string Size(int at1080) => (at1080 * height / 1080).ToString(CultureInfo.InvariantCulture);

        void Line(string style, double from, double to, string text, int layer = 0)
        {
            static string Time(double s) => string.Create(CultureInfo.InvariantCulture, $"{(int)(s / 3600)}:{(int)(s / 60) % 60:00}:{s % 60:00.00}");
            lines.AppendLine($"Dialogue: {layer},{Time(from)},{Time(to)},{style},,0,0,0,,{text}");
        }

        public override string ToString()
        {
            string Style(string name, string font, int size, int bold, string colour, int place, int side, int bottom) =>
                $"Style: {name},{font},{Size(size)},{colour},{colour},&H30100A06,&H30100A06,{bold},0,0,0,100,100,0,0,1,{Size(5)},0,{place},{Size(side)},{Size(side)},{Size(bottom)},1";
            return $"""
                [Script Info]
                ScriptType: v4.00+
                PlayResX: {width}
                PlayResY: {height}
                WrapStyle: 0
                [V4+ Styles]
                Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
                {Style("Title", "Segoe UI Semibold", 92, 0, "&H00F4EEE8", 5, 110, 0)}
                {Style("Caption", "Segoe UI Semibold", 46, 0, "&H00F4EEE8", 2, 160, 70)}
                {Style("Step", "Segoe UI", 26, 0, "&H50D8C8B8", 3, 70, 60)}
                [Events]
                Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text

                """ + lines;
        }
    }
}
