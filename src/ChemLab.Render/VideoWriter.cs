using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ChemLab;

/// <summary>Sends pictures to ffmpeg, which turns them into an MP4 file that plays practically everywhere (H.264).</summary>
public sealed class VideoWriter : IDisposable
{
    readonly Process ffmpeg;
    readonly Task<string> messages;
    readonly string path, unfinished;
    readonly int width, height;
    readonly string? textFolder;
    bool finished;

    /// <param name="quality">Constant rate factor: 18 is nearly lossless; every 6 more halve the file size.</param>
    /// <param name="subtitles">Text to draw into the pictures, in the ASS format.</param>
    public VideoWriter(string path, int width, int height, double framesPerSecond, int quality = 22, string? subtitles = null)
    {
        path = Path.GetFullPath(path);
        if ((width | height) % 2 != 0) throw new RecipeException("a video needs an even width and height");
        if (!Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path)))) throw new RecipeException($"the folder for {path} does not exist");
        (this.path, this.width, this.height, unfinished) = (path, width, height, path + ".tmp");
        string rate = framesPerSecond.ToString(CultureInfo.InvariantCulture);
        string text = "";
        if (subtitles is not null)
        {
            // A file name with a drive letter would need several layers of escaping in a filter, so ffmpeg runs in the folder of the file.
            textFolder = Directory.CreateTempSubdirectory("chemlab-text-").FullName;
            File.WriteAllText(Path.Combine(textFolder, "text.ass"), subtitles);
            text = "ass=text.ass,";
        }
        string[] arguments =
        [
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{width}x{height}", "-r", rate, "-i", "-",
            // Players assume the BT.709 colour standard for HD video, so convert to it and say so.
            "-vf", text + "scale=out_color_matrix=bt709:out_range=tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
            .. Compressed(quality), unfinished,
        ];
        try
        {
            ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", arguments) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = textFolder ?? "" })!;
        }
        catch (Win32Exception)
        {
            throw new RecipeException("ffmpeg was not found; install it and make sure it is on the PATH, or use 'chemlab render' to get single pictures");
        }
        messages = ffmpeg.StandardError.ReadToEndAsync();
    }

    static string[] Compressed(int quality) => ["-c:v", "libx264", "-preset", "medium", "-crf", quality.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-f", "mp4"];

    /// <summary>
    /// Puts videos of the same size one after the other. Each fades into the next one, text is drawn on top,
    /// and music that is too short starts again, with a crossfade. Returns the length in seconds.
    /// </summary>
    /// <param name="fade">Seconds from black at the start, and to black at the end.</param>
    /// <param name="threads">0 lets ffmpeg decide.</param>
    public static double Join(IReadOnlyList<string> videos, string to, double crossfade, double fade = 0, string? subtitles = null, string? music = null, int quality = 20, int threads = 0)
    {
        if (videos.Count == 0) throw new RecipeException("there are no videos to join");
        to = Path.GetFullPath(to);
        if (videos.Any(v => Path.GetFullPath(v) == to)) throw new RecipeException($"{to} is one of the videos to join");
        string folder = Directory.CreateTempSubdirectory("chemlab-text-").FullName, unfinished = to + ".tmp";
        static string N(double x) => x.ToString("0.######", CultureInfo.InvariantCulture);
        try
        {
            var lengths = new List<double>();
            string? first = null;
            foreach (string video in videos)
            {
                var facts = Call("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,r_frame_rate,nb_frames", "-of", "csv=p=0", Path.GetFullPath(video)], folder).Trim().Split(',');
                string kind = string.Join(' ', facts[..3]);
                if ((first ??= kind) != kind) throw new RecipeException($"{video} is {kind}, but {videos[0]} is {first}");
                var rate = facts[2].Split('/');
                lengths.Add(double.Parse(facts[3], CultureInfo.InvariantCulture) * double.Parse(rate[1], CultureInfo.InvariantCulture) / double.Parse(rate[0], CultureInfo.InvariantCulture));
            }
            if (videos.Count > 1 && lengths.Min() <= 2 * crossfade) throw new RecipeException("every video must be longer than two cross-fades");

            var filters = new List<string>();
            string picture = "0:v";
            double total = lengths[0];
            for (int k = 1; k < videos.Count; k++)
            {
                filters.Add(crossfade > 0 ? $"[{picture}][{k}:v]xfade=duration={N(crossfade)}:offset={N(total - crossfade)}[x{k}]" : $"[{picture}][{k}:v]concat=n=2:v=1:a=0[x{k}]");
                total += lengths[k] - crossfade;
                picture = $"x{k}";
            }
            string last = fade > 0 ? $"fade=in:st=0:d={N(fade)},fade=out:st={N(total - fade)}:d={N(fade)}" : "null";
            if (subtitles is not null)
            {
                File.WriteAllText(Path.Combine(folder, "text.ass"), subtitles);
                last += ",ass=text.ass";
            }
            filters.Add($"[{picture}]{last}[picture]");

            string[] sound = [];
            if (music is not null)
            {
                const double End = 6;
                double length = double.Parse(Call("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", Path.GetFullPath(music)], folder), CultureInfo.InvariantCulture);
                double again = Math.Min(8, length / 4); // songs often end softly, so the next round begins early
                int times = 1;
                while (times * length - (times - 1) * again < total) times++;
                filters.Add($"[{videos.Count}:a]asplit={times}{string.Concat(Enumerable.Range(0, times).Select(k => $"[m{k}]"))}");
                string heard = "m0";
                for (int k = 1; k < times; k++)
                {
                    filters.Add($"[{heard}][m{k}]acrossfade=d={N(again)}:c1=qsin:c2=nofade[n{k}]");
                    heard = $"n{k}";
                }
                filters.Add($"[{heard}]atrim=0:{N(total)},afade=out:st={N(Math.Max(0, total - End))}:d={N(End)}[sound]");
                sound = ["-map", "[sound]", "-c:a", "aac", "-b:a", "256k"];
            }

            string count = threads.ToString(CultureInfo.InvariantCulture);
            Call("ffmpeg", ["-hide_banner", "-loglevel", "error", "-y", .. videos.SelectMany(v => new[] { "-threads", count, "-i", Path.GetFullPath(v) }), .. music is null ? [] : new[] { "-i", Path.GetFullPath(music) },
                "-filter_complex_threads", count, "-filter_complex", string.Join(';', filters), "-map", "[picture]", .. sound,
                "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-threads", count, .. Compressed(quality), unfinished], folder);
            File.Move(unfinished, to, overwrite: true);
            return total;
        }
        finally
        {
            File.Delete(unfinished);
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Puts the pieces of one video together again without changing their pictures.</summary>
    public static void Append(IReadOnlyList<string> pieces, string to)
    {
        to = Path.GetFullPath(to);
        string folder = Directory.CreateTempSubdirectory("chemlab-text-").FullName, unfinished = to + ".tmp";
        try
        {
            File.WriteAllLines(Path.Combine(folder, "list.txt"), pieces.Select(p => $"file '{Path.GetFullPath(p).Replace('\\', '/').Replace("'", "'\\''")}'"));
            Call("ffmpeg", ["-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", "list.txt", "-c", "copy", "-movflags", "+faststart", "-f", "mp4", unfinished], folder);
            File.Move(unfinished, to, overwrite: true);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    static string Call(string program, string[] arguments, string folder)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, WorkingDirectory = folder })!;
            var message = process.StandardError.ReadToEndAsync();
            string answer = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? answer : throw new RecipeException($"{program} failed: {message.Result.Trim()}");
        }
        catch (Win32Exception)
        {
            throw new RecipeException($"{program} was not found; install ffmpeg and make sure it is on the PATH");
        }
    }

    public void Add(Image picture)
    {
        if (picture.Width != width || picture.Height != height) throw new ArgumentException("all pictures of a video need the same size");
        try { ffmpeg.StandardInput.BaseStream.Write(picture.Pixels); }
        catch (IOException) { throw Failure(); }
    }

    /// <summary>Completes the file. Without this call nothing is left behind.</summary>
    public void Finish()
    {
        ffmpeg.StandardInput.Close();
        ffmpeg.WaitForExit();
        if (ffmpeg.ExitCode != 0) throw Failure();
        File.Move(unfinished, path, overwrite: true);
        finished = true;
    }

    RecipeException Failure()
    {
        ffmpeg.WaitForExit(5000);
        return new RecipeException("ffmpeg failed: " + messages.Result.Trim());
    }

    public void Dispose()
    {
        if (!finished)
        {
            if (!ffmpeg.HasExited) ffmpeg.Kill();
            ffmpeg.WaitForExit();
            File.Delete(unfinished);
        }
        ffmpeg.Dispose();
        if (textFolder is not null) Directory.Delete(textFolder, recursive: true);
    }
}
