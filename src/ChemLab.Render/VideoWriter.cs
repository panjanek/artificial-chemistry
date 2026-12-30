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
            "-c:v", "libx264", "-preset", "medium", "-crf", quality.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p", "-movflags", "+faststart",
            "-f", "mp4", unfinished,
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
