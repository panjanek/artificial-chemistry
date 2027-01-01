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
        ["from", "to", "seconds", "every", "color", "colors", "bonded", "vivid", "paint", "outline", "fill", "stretch", "snap", "reactions", "snapshots", "count", "counter", "highlight", "focus", "faint", "loose", "layer", "unused", "glow", "smooth", "follow", "zoom", "turn", "pitch", "cut", "open", "text", "no-label", "no-box", "fixed-box", "no-edge", "divisions", "threads", "quiet"];
    static readonly string[] Whole = ["title", "subtitle", "size", "fps", "quality", "fade", "crossfade", "joined", "clean", "pieces", "out"];
    /// <summary>What does not change the pictures, only the words on them.</summary>
    static readonly string[] WordOptions = ["text", "reactions", "count", "counter", "no-label", "quiet", "threads", "quality", "out", "clean"];
    /// <summary>These pictures are compressed once more, so little may be lost before.</summary>
    const int CleanQuality = 14;

    /// <summary>One video after the other, with music.</summary>
    public static void Join(Options o)
    {
        o.Allow("out", "crossfade", "fade", "music", "quality", "threads");
        var clock = Stopwatch.StartNew();
        string path = o.Text("out") ?? throw new RecipeException("'join' needs --out <file>");
        double seconds = VideoWriter.Join([.. o.Targets("videos")], path, o.Number("crossfade", 1), o.Number("fade", 0), music: o.Text("music"), quality: (int)o.Whole("quality", 20), threads: (int)o.Whole("threads", 0));
        Console.WriteLine($"{path}: {seconds:0.#} s, {new FileInfo(path).Length / 1e6:0.0} MB, made in {clock.Elapsed.TotalSeconds:0} s");
    }

    public static void Video(Options o)
    {
        o.Allow([.. ShotOptions, .. Whole.Where(w => w != "crossfade")]);
        string run = o.Target("a run folder");
        Make(o, o.Text("out") ?? Path.Combine(run, "video.mp4"), [(Path.GetFileName(Path.GetFullPath(run).TrimEnd(Path.DirectorySeparatorChar)), run, o)]);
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

        var shots = new List<(string, string, Options)>();
        int only = (int)o.Whole("shot", 0), number = 0;
        foreach (var shot in list.EnumerateArray())
        {
            if (++number != only && only != 0) continue;
            var arguments = new List<string>();
            foreach (var p in shot.EnumerateObject())
                if (ShotOptions.Contains(p.Name)) Append(arguments, p.Name, p.Value);
                else if (p.Name is not ("run" or "recipe" or "set" or "seed" or "steps" or "description")) throw new RecipeException($"{path}, shot {number}: unknown entry '{p.Name}'");
            foreach (string name in (string[])["quiet", "threads"]) if (o.Has(name)) arguments.AddRange(name == "quiet" ? ["--quiet"] : ["--threads", o.Text(name)!]);
            shots.Add(($"{Path.GetFileNameWithoutExtension(path)}-{number}", RunOf(shot, Path.GetDirectoryName(Path.GetFullPath(path))!, number, o), new Options(["video", .. arguments])));
        }
        if (shots.Count == 0) throw new RecipeException($"{path} has no shot {only}");
        Make(options, options.Text("out") ?? Path.ChangeExtension(path, ".mp4"), shots);
    }

    static void Append(List<string> arguments, string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) foreach (var one in value.EnumerateArray()) Append(arguments, name, one);
        else if (value.ValueKind == JsonValueKind.True) arguments.AddRange(Options.Flags.Contains(name) ? ["--" + name] : ["--" + name, "all"]);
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

    static void Make(Options o, string path, IReadOnlyList<(string name, string run, Options options)> list)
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
        foreach (var (_, run, options) in list)
        {
            shots.Add(new Shot(run, options, fps, size));
            size ??= (shots[0].Width, shots[0].Height);
        }
        var (width, height) = size!.Value;
        int cross = shots.Count > 1 ? (int)(o.Number("crossfade", 1) * fps) : 0, fade = (int)(o.Number("fade", 0) * fps);
        if (shots.Any(s => s.Steps.Count <= 2 * cross)) throw new RecipeException("every shot must be longer than two cross-fades");
        int total = shots.Sum(s => s.Steps.Count) - cross * (shots.Count - 1);

        var words = new Words(width, height, fps);
        if (o.Text("title") is { } title) words.Title(title, o.Text("subtitle") ?? "");
        int joined = (int)(o.Number("joined", 0) * fps); // at both ends there will be a cross-fade as well
        for (int s = 0, start = 0; s < shots.Count; start += shots[s++].Steps.Count - cross) words.Add(shots[s], start, s > 0 ? cross : joined, s < shots.Count - 1 ? cross : joined);

        var clock = Stopwatch.StartNew();
        int quality = (int)o.Whole("quality", 20);
        int pieces = (int)o.Whole("pieces", 1);
        if (pieces is < 1 or > 64 || pieces > 1 && !o.Has("clean")) throw new RecipeException("--pieces needs a number from 1 to 64, and --clean");
        if (o.Text("clean") is not { } clean) Draw(path, shots, quality, words.ToString(), cross, fade);
        else
        {
            // Pictures that have been made before are used again as long as only the words on them have changed.
            Directory.CreateDirectory(clean);
            var parts = new List<string>();
            foreach (var (shot, (name, _, _)) in shots.Zip(list))
            {
                string part = Path.Combine(clean, name + ".mp4"), note = part + ".txt";
                string made = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{width}x{height} {fps.ToString(CultureInfo.InvariantCulture)}\n{shot.Pictures()}")));
                if (!File.Exists(part) || !File.Exists(note) || File.ReadAllText(note) != made)
                {
                    File.Delete(note);
                    if (pieces == 1) Draw(part, [shot], Math.Min(quality, CleanQuality), null, 0, 0);
                    else InPieces(part, shot);
                    File.WriteAllText(note, made);
                }
                parts.Add(part);
            }
            VideoWriter.Join(parts, path, cross / fps, fade / fps, words.ToString(), quality: quality, threads: (int)o.Whole("threads", 0));
        }
        Console.WriteLine($"{path}: {total / fps:0.#} s, {width} x {height}, {new FileInfo(path).Length / 1e6:0.0} MB, made in {clock.Elapsed.TotalSeconds:0} s");

        // One shot at several places at the same time.
        void InPieces(string to, Shot shot)
        {
            int count = shot.Steps.Count, number = Math.Min(pieces, Math.Max(1, count / 30));
            string[] files = [.. Enumerable.Range(1, number).Select(p => $"{to}.{p}.mp4")];
            int At(int p) => (int)((long)count * p / number);
            Joint[] joints = [.. Enumerable.Range(1, number - 1).Select(p => new Joint(At(p), (int)Math.Min(fps / 2, At(p) - At(p - 1))))];
            // Pieces wait for each other, so each of them needs a thread of its own.
            Task.WaitAll([.. Enumerable.Range(0, number).Select(p => Task.Factory.StartNew(() =>
            {
                try
                {
                    using var video = new VideoWriter(files[p], width, height, fps, Math.Min(quality, CleanQuality));
                    shot.Draw(video.Add, At(p), At(p + 1), joints.ElementAtOrDefault(p - 1), joints.ElementAtOrDefault(p));
                    video.Finish();
                }
                catch
                {
                    if (p > 0) joints[p - 1].Cancel();
                    throw;
                }
            }, TaskCreationOptions.LongRunning))]);
            VideoWriter.Append(files, to);
            foreach (string file in files) File.Delete(file);
        }

        void Draw(string to, IReadOnlyList<Shot> shots, int quality, string? subtitles, int cross, int fade)
        {
            double told = 0;
            int number = 0, total = shots.Sum(s => s.Steps.Count) - cross * (shots.Count - 1);
            using var video = new VideoWriter(to, width, height, fps, quality, subtitles);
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
                if (bright < 1) for (int i = 0; i < image.Pixels.Length; i++) image.Pixels[i] = (byte)(image.Pixels[i] * bright);
                video.Add(image);
                number++;
                if (o.Has("quiet") || clock.Elapsed.TotalSeconds - told < 10) return;
                told = clock.Elapsed.TotalSeconds;
                Console.WriteLine($"{100.0 * number / total,4:0}%");
            }
        }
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
        readonly Func<double, double> zoom, turn, pitch, cut, focus, faint, layer, glow;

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
                Bonded = Pairs("bonded", "").ToDictionary(),
                Vivid = o.Number("vivid", 1),
                Loose = o.Text("loose")?.Split(',', StringSplitOptions.TrimEntries) ?? [],
                Paint = Pairs("paint", "|own|family"),
                Outline = Pairs("outline", "|own|family"),
                Fill = Pairs("fill", "|own|family|mix"),
                Record = o.Text("fill") is not null ? folder.ReadCells() : [],
                Divisions = o.Number("divisions", 0),
                Stretch = o.Number("stretch", 0),
                Snap = o.Number("snap", 0),
                PicturesPerSecond = fps,
                Highlight = o.Text("highlight")?.Split(',', StringSplitOptions.TrimEntries) ?? ["2+"],
                Open = o.Text("open")?.Split(',', StringSplitOptions.TrimEntries) ?? [],
                Smoothness = o.Number("smooth", 0.2) * fps,
            };
            foreach (var (element, _) in look.Elements.Concat(look.Bonded)) if (!recipe.Elements.ContainsKey(element)) throw new RecipeException($"--colors: unknown element '{element}'");
            if (look.Vivid is not (>= 0 and <= 10)) throw new RecipeException("--vivid must be between 0 and 10");
            if (look.Divisions is not (>= 0 and <= 1)) throw new RecipeException("--divisions must be between 0 and 1");
            foreach (string name in (string[])["divisions", "no-edge"]) if (o.Has(name) && look.Fill.Count == 0) throw new RecipeException($"--{name} is about cells, and needs --fill");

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

            if (o.Has("snapshots"))
            {
                // The nearest snapshot before each moment, so that nothing is calculated again.
                var kept = snapshots.Where(s => s >= first && s <= last).ToArray();
                if (kept.Length < 2) throw new RecipeException("--snapshots needs several snapshots during the shot");
                Steps = [.. Steps.Select(s => Array.BinarySearch(kept, (long)s) is var i && i >= 0 ? i : Math.Max(0, ~i - 1)).Select(i => (double)kept[i])];
            }

            zoom = Timeline.Ratio("zoom", o.Text("zoom") ?? "1");
            pitch = Timeline.Linear("pitch", o.Text("pitch") ?? "20");
            cut = Timeline.Linear("cut", o.Text("cut") ?? "0", 0);
            focus = Timeline.Linear("focus", o.Text("focus") ?? "0", 0);
            faint = Timeline.Linear("faint", o.Text("faint") ?? "0.13", 0);
            layer = Timeline.Linear("layer", o.Text("layer") ?? "0", 0);
            glow = Timeline.Linear("glow", o.Text("glow") ?? "0.5", 0);
            string turning = o.Text("turn") ?? "90";
            var angle = Timeline.Linear("turn", turning);
            turn = turning.Contains(':') ? angle : s => angle(0) * s * fps / Steps.Count; // one number is the whole turn
        }

        /// <summary>Everything that decides what the pictures of this shot look like, without the words on them.</summary>
        public string Pictures() => string.Join('\n', [Path.GetFullPath(folder.Path), recipe.ToJson(), string.Join(' ', Steps), .. Options.Except(WordOptions).Order()]);

        List<(string, string)> Pairs(string option, string orWord) => [.. (Options.Text(option) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Regex.Match(p, $"^([A-Z][a-z]*)=(#[0-9a-fA-F]{{6}}{orWord})$") is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : throw new RecipeException($"--{option} needs elements and colours, such as A=#38bdf8,B=#a3e635"))];

        /// <summary>As the element looks in molecules, for texts about it.</summary>
        string HexOf(string element) => look.Bonded.GetValueOrDefault(element) ?? look.Elements.GetValueOrDefault(element, recipe.Elements[element].Color);
        Vector3 ColorOf(string element) => Colors.Vivid(Colors.FromHex(HexOf(element)), (float)look.Vivid);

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

        /// <summary>What happens to the followed molecule: the picture, the atoms before and after, and the remark in the recipe.</summary>
        public List<(int picture, string formula, string note)> Reactions(Func<Vector3, string> colour)
        {
            var found = new List<(int, string, string)>();
            if (Options.Text("reactions") is not { } when) return found;
            var (begin, finish) = when == "all" ? (0, double.MaxValue) : Seconds(when) ?? throw new RecipeException("--reactions needs seconds, such as 0-36, or 'all'");
            if (follow is null) throw new RecipeException("--reactions needs --follow <atom>: it shows what happens to that molecule");
            int every = recipe.Reactions.Every, picture = 0;
            long first = (long)Steps[0], last = (long)Steps[^1];
            var log = new List<Reaction>();
            var names = recipe.Elements.Keys.ToArray();
            HashSet<int> before = [];
            foreach (var engine in folder.Replay(recipe, Enumerable.Range(0, (int)((last - first) / every) + 1).Select(k => first + (long)k * every), 1))
            {
                engine.Log = log;
                while (picture < Steps.Count - 1 && Steps[picture] < engine.Step) picture++;
                var now = int.TryParse(TargetAt(picture / fps), out int atom) ? MembersOf(engine, atom) : [];
                foreach (var r in log.Where(r => r.Atoms.Any(a => before.Contains(a.id) || now.Contains(a.id)))) found.Add((picture, Formula(r, engine.Rules.Rules[r.Rule]), engine.Rules.Rules[r.Rule].Note));
                log.Clear();
                before = now;
            }
            return [.. found.Where(f => f.Item1 >= begin * fps && f.Item1 <= finish * fps)];

            string Formula(Reaction r, Rule rule)
            {
                // In the order in which the rule names them.
                var order = Orders(r.Atoms.Length).First(o => Fits(o) || o.SequenceEqual(Enumerable.Range(0, o.Length).Reverse()));
                string Atom(int k, bool after)
                {
                    var a = r.Atoms[order[k]];
                    return $@"{{\1c&H{colour(ColorOf(names[a.element]))}&}}{names[a.element]}<{(after ? a.after : a.before)}>";
                }
                string Side((int, int)[] bonds, bool after)
                {
                    bool Bonded(int i, int j) => bonds.Any(b => b == (order[i], order[j]) || b == (order[j], order[i]));
                    // Bonded atoms next to each other, although a new one may have come between the others.
                    int n = order.Length;
                    var line = Orders(n).MaxBy(o => Enumerable.Range(0, n - 1).Count(k => Bonded(o[k], o[k + 1])) * 10 - Enumerable.Range(0, n).Count(k => o[k] != k))!;
                    return string.Concat(line.Select((k, i) => (i == 0 ? "" : Bonded(line[i - 1], k) ? "<->" : "<+>") + Atom(k, after)));
                }
                return Side(r.Before, false) + "<=>" + Side(r.After, true);

                bool Fits(int[] o) => Enumerable.Range(0, o.Length).All(k => (rule.Atoms[k].Before?.Contains(r.Atoms[o[k]].before) ?? true) && (char.IsLower(rule.Atoms[k].Name[0]) || rule.Atoms[k].Name == names[r.Atoms[o[k]].element]))
                    && Enumerable.Range(0, o.Length - 1).All(k => rule.Before[k] == Relation.Bonded == r.Before.Any(b => b == (o[k], o[k + 1]) || b == (o[k + 1], o[k])));
            }
            static int[][] Orders(int n) => n switch { 1 => [[0]], 2 => [[0, 1], [1, 0]], _ => [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]] };
        }

        static (double from, double to)? Seconds(string text) => Regex.Match(text, @"^\s*([\d.]+)-([\d.]+)\s*$") is { Success: true } m
            && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out double a) && double.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out double b) && a < b ? (a, b) : null;

        /// <summary>How many molecules contain an element (and with "E!B" not a certain other one), or how many closed cells have molecules inside, during the shot.</summary>
        /// <param name="option">"count" or "counter".</param>
        public List<(string name, Vector3 colour, List<(int picture, int count)> counts)> Counts(string option)
        {
            string list = Options.Text(option) ?? "";
            int first = 0, end = Steps.Count - 1;
            if (list.IndexOf(' ') is > 0 and var space && Seconds(list[..space]) is var (begin, finish))
                (first, end, list) = ((int)(begin * fps), Math.Min(end, (int)(finish * fps)), list[(space + 1)..]);
            if (first >= end) throw new RecipeException($"--{option}: the shot ends before that");
            var lines = list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => Regex.Match(p, @"^([A-Z][a-z]*|cells)(?:!([A-Z][a-z]*))?=([^#]+?)\s*(#[0-9a-fA-F]{6})?$") is { Success: true } m
                    ? (what: m.Groups[1].Value, without: m.Groups[2].Value, name: m.Groups[3].Value, colour: m.Groups[4].Value) : throw new RecipeException($"--{option} needs elements and words, such as G=predators,B=prey, or cells=cells")).ToList();
            if (lines.SelectMany(l => new[] { l.what, l.without }).FirstOrDefault(e => e is not ("cells" or "") && !recipe.Elements.ContainsKey(e)) is { } unknown) throw new RecipeException($"--{option}: unknown element '{unknown}'");
            var result = new List<(string name, Vector3 colour, List<(int, int)> counts)>();
            foreach (var (what, _, name, colour) in lines)
                result.Add((name, Colors.FromHex(colour != "" ? colour : look.Outline.FirstOrDefault(o => o.element == what && o.color != "own").color ?? (what == "cells" ? "#e8eef4" : HexOf(what))), []));
            if (lines.Count == 0) return result;
            const int Most = 160; // moments at which they are counted
            int apart = Math.Max(1, (end - first) / Most), k = 0;
            var pictures = Enumerable.Range(0, (end - first) / apart + 1).Select(p => first + p * apart).ToList();
            if (pictures[^1] != end) pictures.Add(end);
            var moments = pictures.Select(p => (picture: p, step: (long)Math.Round(Steps[p]))).ToList();
            // In a time lapse with many snapshots, nothing has to be calculated again.
            var kept = folder.SnapshotSteps().Where(s => s >= Steps[first] && s <= Steps[end]).Select(s => (picture: Steps.FindIndex(x => x >= s), step: s)).DistinctBy(m => m.picture).ToList();
            if (kept.Count >= Most / 4) moments = [.. moments.Take(1).Where(m => m.picture < kept[0].picture), .. kept, .. moments.TakeLast(1).Where(m => m.picture > kept[^1].picture)];
            var elements = recipe.Elements.Keys.ToList();
            if (recipe.Space.Dim == 3 && lines.All(l => l.what == "cells") && folder.ReadCells() is { Count: > 0 } record)
            {
                // Bubbles are recorded often enough, so that nothing has to be calculated again.
                foreach (int picture in pictures)
                    foreach (var (_, _, counts) in result) counts.Add((picture, Bubbles.Alive(record, (long)Math.Round(Steps[picture]))));
                return result;
            }
            foreach (var engine in folder.Replay(recipe, moments.Select(m => m.step), (int)Options.Whole("threads", 0)))
            {
                var analysis = new MoleculeAnalysis(engine);
                for (int l = 0; l < lines.Count; l++)
                {
                    int element = elements.IndexOf(lines[l].what), without = elements.IndexOf(lines[l].without);
                    int count = element < 0 ? Compartments.Find(engine, analysis).Where(c => c.Molecules > 0).Select(c => analysis.MoleculeOf[c.Wall[0]]).Distinct().Count()
                        : Enumerable.Range(0, engine.AtomCount).Where(i => engine.ElementOf(i) == element && engine.BondCount(i) > 0).Select(i => analysis.MoleculeOf[i])
                            .Except(Enumerable.Range(0, engine.AtomCount).Where(i => engine.ElementOf(i) == without).Select(i => analysis.MoleculeOf[i])).Count();
                    result[l].counts.Add((moments[k].picture, count));
                }
                k++;
            }
            return result;
        }

        static HashSet<int> MembersOf(Engine engine, int id)
        {
            int start = 0;
            while (engine.Id(start) != id) start++;
            var list = new List<int> { start };
            var seen = new HashSet<int>(list);
            for (int k = 0; k < list.Count; k++)
                for (int b = 0; b < engine.BondCount(list[k]); b++)
                    if (seen.Add(engine.Bond(list[k], b))) list.Add(engine.Bond(list[k], b));
            return [.. list.Select(engine.Id)];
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
        /// <param name="from">
        /// The first picture to show; <paramref name="to"/> is the first one that is not shown any more. What a picture looks like depends a little
        /// on the ones before it, so the smoothing starts some seconds earlier.
        /// </param>
        /// <param name="start">The joints with the pieces before and after this one. The pictures shortly before this piece begins are for the piece before it.</param>
        /// <param name="finish"></param>
        public void Draw(Action<Image> show, int from = 0, int to = int.MaxValue, Joint? start = null, Joint? finish = null)
        {
            const double WarmUp = 2, Beyond = 1.5; // seconds
            to = Math.Min(to, Steps.Count);
            int begin = Math.Max(0, from - (int)Math.Ceiling(WarmUp * fps)), end = (int)Math.Min(Steps.Count, to + Math.Ceiling(Math.Max(Beyond * fps, 3 * look.Smoothness)) + 1);
            var steps = Steps.GetRange(begin, end - begin);
            bool still = Options.Has("snapshots");
            var samples = still ? [.. steps.Select((s, k) => ((long)s, (double)k))] : Motion.Samples(steps);
            if (begin > 0 && look.Fill.Count > 0) samples = [.. Motion.Before((long)Steps[0], (long)Math.Round(steps[0]), folder.SnapshotSteps()), .. samples];
            using var scenes = new BlockingCollection<Scene>(6);
            using var stop = new CancellationTokenSource();
            bool deviated = false;
            var simulation = Task.Run(() =>
            {
                try
                {
                    var engines = folder.Replay(recipe, samples.Select(s => s.step), (int)Options.Whole("threads", 0), still ? null : () => deviated = true);
                    foreach (var scene in new Motion(look, recipe) { First = begin, Start = start, End = finish }.Scenes(engines, samples)) scenes.Add(scene, stop.Token);
                }
                catch (OperationCanceledException) { }
                finally { scenes.CompleteAdding(); }
            });
            var renderer = new Renderer();
            Vector3? centre = null;
            var speed = Vector3.Zero;
            int k = begin;
            try
            {
                foreach (var scene in scenes.GetConsumingEnumerable())
                {
                    if (centre is null) for (int earlier = 0; earlier < begin; earlier++) MoveCamera(scene, earlier / fps);
                    double t = k / fps;
                    MoveCamera(scene, t);
                    if (k >= to) break;
                    int now = k++;
                    if (now < from - (start?.Length ?? 0)) continue;
                    var image = renderer.Draw(scene, new View
                    {
                        Width = Width, Height = Height, Centre = centre, Zoom = (float)zoom(t), Yaw = 25 + (float)turn(t), Pitch = (float)pitch(t), Cut = (float)Math.Min(1, cut(t)),
                        Focus = (float)focus(t), Faint = (float)faint(t), Layer = (float)layer(t), Glow = (float)glow(t), UnusedSize = (float)Options.Number("unused", 0.6), Frame = !Options.Has("no-box"), FixedBox = Options.Has("fixed-box"), NoEdge = Options.Has("no-edge"),
                        Marked = int.TryParse(TargetAt(t), out int marked) ? marked : null,
                    });
                    if (now < from) start!.Show(now, image);
                    else
                    {
                        finish?.Blend(now, image);
                        show(image);
                    }
                }
            }
            finally
            {
                stop.Cancel();
                ((IAsyncResult)simulation).AsyncWaitHandle.WaitOne(); // it must not outlive the things it uses
            }
            simulation.GetAwaiter().GetResult();
            if (deviated) Console.WriteLine("warning: the repeated simulation is not identical to the saved run, for example because the program or the recipe has changed since");

            void MoveCamera(Scene scene, double t)
            {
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
            }
        }

    }

    /// <summary>Titles, captions and step numbers, as subtitles in the ASS format that ffmpeg draws into the pictures.</summary>
    sealed class Words(int width, int height, double fps)
    {
        /// <summary>Seconds after which the title has disappeared.</summary>
        public const double TitleEnd = 4.5;
        /// <summary>From the lower right corner to the boxes and numbers there. The captions begin on the left, and end before them.</summary>
        const double Side = 40, Under = 36;
        readonly StringBuilder lines = new();

        public void Title(string title, string subtitle)
        {
            Line("Box", 0, TitleEnd + 0.4, $@"{{\fad(0,1200)\an7\pos(0,0)\bord0\1c&H000000&\1a&H4D&\p1}}m 0 0 l {width} 0 {width} {height} 0 {height}"); // dark behind the title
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
            // During a cross-fade, the corner belongs to one shot at a time: first to the old one, then to the new one.
            int first = crossBefore / 2, last = shot.Steps.Count - (crossAfter + 1) / 2;
            List<(string, Vector3, List<(int picture, int count)>)> Visible(string option) =>
                [.. shot.Counts(option).Select(l => (l.name, l.colour, counts: l.counts.Where(c => c.picture >= first && c.picture <= last).ToList())).Where(l => l.counts.Count > 1)];
            Box(shot.Reactions(Hex), from, first / fps, last / fps);
            Curves(Visible("count"), from, last / fps);
            Counter(Visible("counter"), from, last / fps);
            if (shot.Options.Has("no-label")) return;
            const int Each = 3; // pictures per number: faster ones cannot be read
            for (int k = first; k < last; k += Each)
                Line("Step", from + k / fps, from + Math.Min(k + Each, last) / fps, string.Create(CultureInfo.InvariantCulture, $"step {shot.Steps[k]:#,0}"));
        }

        static string Hex(Vector3 colour) { var (r, g, b) = Colors.ToBytes(colour); return $"{b:X2}{g:X2}{r:X2}"; }

        /// <summary>Lengths for a picture with 1080 rows.</summary>
        string S(double at1080) => (at1080 * height / 1080).ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>A dark panel with round corners, as a drawing.</summary>
        string Panel(double wide, double high)
        {
            const double Edge = 18;
            return $"m {S(Edge)} 0 l {S(wide - Edge)} 0 b {S(wide)} 0 {S(wide)} 0 {S(wide)} {S(Edge)} l {S(wide)} {S(high - Edge)} b {S(wide)} {S(high)} {S(wide)} {S(high)} {S(wide - Edge)} {S(high)} l {S(Edge)} {S(high)} b 0 {S(high)} 0 {S(high)} 0 {S(high - Edge)} l 0 {S(Edge)} b 0 0 0 0 {S(Edge)} 0";
        }

        /// <summary>Numbers that change, in the lower right corner.</summary>
        void Counter(List<(string name, Vector3 colour, List<(int picture, int count)> counts)> lines, double from, double end)
        {
            for (int l = 0; l < lines.Count; l++)
            {
                var (name, colour, counts) = lines[l];
                double y = 1080 - Under - 48 * (lines.Count - 1 - l);
                foreach (var (a, b, count, first, last) in Texts(counts, end))
                    Line("Box", from + a, from + b, $@"{{\fad({(first ? 500 : 0)},{(last ? 500 : 0)})\an3\pos({S(1080.0 * width / height - Side)},{S(y)})\1c&H{Hex(colour)}&\fs{Size(44)}}}{count}{{\1c&HF4EEE8&\fs{Size(34)}}}\h\h{name}", 3);
            }
        }

        /// <summary>As long as a number stays the same, so does its text.</summary>
        IEnumerable<(double from, double to, int count, bool first, bool last)> Texts(List<(int picture, int count)> counts, double end)
        {
            if (counts[^1].picture / fps < end - 0.5) end = counts[^1].picture / fps;
            for (int k = 0, until; k < counts.Count; k = until)
            {
                until = k + 1;
                while (until < counts.Count && counts[until].count == counts[k].count) until++;
                bool last = until >= counts.Count - 1; // the last one would only be there for a moment
                yield return (counts[k].picture / fps, last ? end : counts[until].picture / fps, counts[k].count, k == 0, last);
                if (last) break;
            }
        }

        /// <summary>
        /// A flat panel in the lower right corner with numbers that change, and a line for each that grows from left to right during the shot.
        /// Numbers of very different size get a chart each, next to each other, because the small one would be a flat line in a common one.
        /// </summary>
        void Curves(List<(string name, Vector3 colour, List<(int picture, int count)> counts)> lines, double from, double end)
        {
            if (lines.Count == 0) return;
            int first = lines[0].counts[0].picture;
            if (lines[0].counts[^1].picture / fps < end - 0.5) end = lines[0].counts[^1].picture / fps;
            double begin = from + first / fps, stay = from + end; // while it is visible
            const double Wide = 392, Inside = 18, Row = 34, Chart = 50, Gap = 24, Digit = 16.5, Letter = 11.8;
            int[] most = [.. lines.Select(l => Math.Max(1, l.counts.Max(c => c.count)))];
            double Digits(int l) => Digit * most[l].ToString(CultureInfo.InvariantCulture).Length;
            double span = Wide - 2 * Inside, share = (span - Gap * (lines.Count - 1)) / lines.Count;
            bool beside = Enumerable.Range(0, lines.Count).All(l => Digits(l) + 8 + Letter * lines[l].name.Length <= share), apart = beside && most.Max() > 4 * most.Min();
            double left = 1080.0 * width / height - Side - Wide, high = 8 + (beside ? 1 : lines.Count) * Row + 6 + Chart + 14, top = 1080 - Under - high, floor = top + high - 14, last = Math.Max(1, lines[0].counts[^1].picture - first);
            const string Fade = @"\fad(500,500)";
            Line("Box", begin, stay, $@"{{{Fade}\an7\pos({S(left)},{S(top)})\bord0\1c&H1E140C&\1a&H20&\p1}}{Panel(Wide, high)}", 2);
            for (int l = 0; l < lines.Count; l++)
            {
                var (name, colour, counts) = lines[l];
                string tint = $@"\1c&H{Hex(colour)}&";
                double x = left + Inside + (beside ? l * (share + Gap) : 0), y = top + 6 + (beside ? 0 : l * Row), right = x + Digits(l);
                Line("Box", begin, stay, $@"{{{Fade}\an7\pos({S(right + 8)},{S(y + 5)})\fs{Size(24)}}}{name}", 3);
                foreach (var (a, b, count, starts, stops) in Texts(counts, end))
                    Line("Box", from + a, from + b, $@"{{\fad({(starts ? 500 : 0)},{(stops ? 500 : 0)})\an9\pos({S(right)},{S(y)}){tint}\fs{Size(30)}}}{count}", 3);
                double start = apart ? x : left + Inside, length = apart ? share : span, scale = 1.05 * (apart ? most[l] : most.Max());
                if (apart || l == 0) Line("Box", begin, stay, $@"{{{Fade}\an7\pos({S(start)},{S(floor)})\bord0\1c&HB8A494&\1a&H80&\p1}}m 0 0 l {S(length)} 0 {S(length)} {S(1.5)} 0 {S(1.5)}", 3);
                var place = counts.Select(c => (x: start + length * (c.picture - first) / last, y: floor - 3 - Chart * c.count / scale)).ToArray();
                for (int k = 0; k + 1 < counts.Count; k++)
                {
                    double a = from + counts[k].picture / fps, b = from + (k + 2 < counts.Count ? counts[k + 1].picture / fps : end);
                    string ends = $@"\fad({(k == 0 ? 500 : 0)},{(k + 2 < counts.Count ? 0 : 500)})";
                    Line("Box", a, b, $@"{{{ends}\an5\move({S(place[k].x)},{S(place[k].y)},{S(place[k + 1].x)},{S(place[k + 1].y)}){tint}\bord0\p1}}m {S(-5)} 0 b {S(-5)} {S(-6.6)} {S(5)} {S(-6.6)} {S(5)} 0 b {S(5)} {S(6.6)} {S(-5)} {S(6.6)} {S(-5)} 0", 5);
                }
                // The whole line as a thin area, of which a growing part is visible.
                const double Half = 1.4;
                string P((double x, double y) p, double up) => $"{S(p.x)} {S(p.y - up)}";
                string shape = "m " + P(place[0], Half) + " l " + string.Join(' ', place.Skip(1).Select(p => P(p, Half))) + " " + string.Join(' ', place.Reverse().Select(p => P(p, -Half)));
                string Shown(double x) => $@"\clip({(int)Math.Round((left) * height / 1080)},0,{(int)Math.Round(x * height / 1080)},{height})";
                Line("Box", begin, stay, $@"{{{Fade}\an7\pos(0,0){tint}\bord0{Shown(start)}\t(0,{(int)(1000 * last / fps)},{Shown(start + length)})\p1}}{shape}", 4);
            }
        }

        /// <summary>The latest reactions, the newest one at the bottom.</summary>
        void Box(List<(int picture, string formula, string note)> reactions, double from, double begin, double end)
        {
            if (reactions.Count == 0) return;
            const int Rows = 4, Row = 44, Top = 32, Edge = 14, Formula = 21, Note = 15;
            double Wide = Math.Clamp(2 * Edge + 7.4 * reactions.Max(r => r.note.Length), 280, 340);
            double left = 1080.0 * width / height - Side - Wide, high = Top + Rows * Row + 6, top = 1080 - Under - high;
            string corner = Panel(Wide, high);
            // Several at once appear one after the other, so that each can be seen.
            const double Apart = 0.5;
            var shown = new List<(double at, string formula, string note, int times)>();
            foreach (var (picture, formula, note) in reactions)
            {
                double at = Math.Max(begin, picture / fps);
                if (shown.Count > 0 && shown[^1].at + Apart > at) at = shown[^1].at + Apart;
                if (at - picture / fps < 2) shown.Add((at, formula, note, 1));
            }
            const double Quiet = 6; // seconds after which the box disappears, until something happens again
            for (int k = 0; k < shown.Count;)
            {
                int first = k++;
                while (k < shown.Count && shown[k].at - shown[k - 1].at <= Quiet) k++;
                double a = from + shown[first].at, b = from + Math.Min(end, shown[k - 1].at + Quiet);
                if (a >= b) break;
                Line("Box", a, b, $@"{{\fad(400,600)\an7\pos({S(left)},{S(top)})\bord0\1c&H1E140C&\1a&H20&\p1}}{corner}", 2);
                Line("Box", a, b, $@"{{\fad(400,600)\an7\pos({S(left + Edge)},{S(top + 8)})\fs{Size(Note)}\1c&HB8A494&}}What the molecule in the middle does", 3);
            }
            for (int k = 0; k < shown.Count; k++)
                for (int row = 0; row < Rows && k + row < shown.Count; row++)
                {
                    double a = shown[k + row].at, b = k + row + 1 < shown.Count ? shown[k + row + 1].at : end;
                    if (a >= end) break;
                    if (Enumerable.Range(k + 1, row).Any(j => shown[j].at - shown[j - 1].at > Quiet)) break; // it has gone with the box
                    bool leaves = b - a > Quiet;
                    if (leaves) b = a + Quiet;
                    double y = top + Top + (Rows - 1 - row) * Row, before = row == 0 ? y : y + Row;
                    string place = $@"\an7\move({S(left + Edge)},{S(before)},{S(left + Edge)},{S(y)},0,220)", faint = $@"\alpha&H{new[] { "00", "58", "88", "B0" }[row]}&", appear = row == 0 || leaves ? $@"\fad({(row == 0 ? 250 : 0)},{(leaves ? 600 : 0)})" : "";
                    string text = shown[k].formula.Replace("<->", $@"{{\1c&HF4EEE8&}}\h–\h").Replace("<+>", $@"{{\1c&HB8A494&}}\h+\h").Replace("<=>", $@"{{\1c&HB8A494&}}\h\h→\h\h");
                    text = Regex.Replace(text, @"([A-Z][a-z]*)<(\d+)>", $@"$1{{\fs{Size(14)}}}$2{{\fs{Size(Formula)}}}");
                    Line("Box", from + a, from + b, $@"{{{place}{faint}{appear}\fs{Size(Formula)}}}{text}", 3);
                    if (shown[k].note != "") Line("Box", from + a, from + b, $@"{{\an7\move({S(left + Edge)},{S(before + 21)},{S(left + Edge)},{S(y + 21)},0,220){faint}{appear}\fs{Size(Note)}\1c&HE0D4C8&}}{shown[k].note}", 3);
                }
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
            string Style(string name, string font, int size, int bold, string colour, int place, int left, int right, int edge) =>
                $"Style: {name},{font},{Size(size)},{colour},{colour},&H30100A06,&H30100A06,{bold},0,0,0,100,100,0,0,1,{Size(5)},0,{place},{Size(left)},{Size(right)},{Size(edge)},1";
            return $"""
                [Script Info]
                ScriptType: v4.00+
                PlayResX: {width}
                PlayResY: {height}
                WrapStyle: 0
                [V4+ Styles]
                Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
                {Style("Title", "Segoe UI Semibold", 92, 0, "&H00F4EEE8", 5, 110, 110, 0)}
                {Style("Caption", "Segoe UI Semibold", 42, 0, "&H00F4EEE8", 1, 60, 480, 44)}
                {Style("Box", "Segoe UI Semibold", 38, 0, "&H00F4EEE8", 7, 0, 0, 0).Replace($",1,{Size(5)},0,", ",1,0,0,")}
                {Style("Step", "Segoe UI", 26, 0, "&H50D8C8B8", 9, 40, 40, 30)}
                [Events]
                Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text

                """ + lines;
        }
    }
}
