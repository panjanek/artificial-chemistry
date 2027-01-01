using System.Globalization;

namespace ChemLab;

/// <summary>
/// A value that changes during a video: "4" stays the same, "0:4, 20:4, 30:1" is 4 for 20 seconds and then changes gradually
/// to 1 within the next ten.
/// </summary>
public sealed class Timeline<T>
{
    readonly (double at, T value)[] keys;

    Timeline((double, T)[] keys) => this.keys = keys;

    /// <param name="option">For error messages.</param>
    /// <param name="read">Turns the text after the colon into a value; may throw a <see cref="FormatException"/>.</param>
    public static Timeline<T> Parse(string option, string text, Func<string, T> read)
    {
        try
        {
            var keys = text.Split(',', StringSplitOptions.TrimEntries).Select(part => part.Split(':') switch
            {
                [var value] when !text.Contains(',') => (0, read(value)),
                [var at, var value] => (double.Parse(at, NumberStyles.Float, CultureInfo.InvariantCulture), read(value.Trim())),
                _ => throw new FormatException(),
            }).ToArray();
            if (keys.Zip(keys.Skip(1)).Any(k => k.Second.Item1 <= k.First.Item1)) throw new FormatException();
            return new(keys);
        }
        catch (FormatException)
        {
            throw new RecipeException($"--{option} cannot be '{text}'; it needs a value such as 4, or seconds and values such as 0:4, 20:4, 30:1");
        }
    }

    /// <summary>The entries before and after this time, and how far the change between them has come, from 0 to 1.</summary>
    public (T before, T after, float progress) At(double seconds)
    {
        int next = Array.FindIndex(keys, k => k.at > seconds);
        if (next < 0) return (keys[^1].value, keys[^1].value, 0);
        if (next == 0) return (keys[0].value, keys[0].value, 0);
        double x = (seconds - keys[next - 1].at) / (keys[next].at - keys[next - 1].at);
        return (keys[next - 1].value, keys[next].value, (float)(x * x * (3 - 2 * x)));
    }
}

public static class Timeline
{
    static double Number(string text, double least) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) is var v && v >= least ? v : throw new FormatException();

    /// <summary>For values above 0 whose ratio matters, such as a magnification: half-way between 1 and 4 is 2.</summary>
    public static Func<double, double> Ratio(string option, string text)
    {
        var line = Timeline<double>.Parse(option, text, t => Number(t, 1e-6));
        return s => line.At(s) is var (a, b, x) ? a * Math.Pow(b / a, x) : 0;
    }

    public static Func<double, double> Linear(string option, string text, double least = double.MinValue)
    {
        var line = Timeline<double>.Parse(option, text, t => Number(t, least));
        return s => line.At(s) is var (a, b, x) ? a + (b - a) * x : 0;
    }

    /// <summary>Steps per picture. "3..20" means 3 while something happens to the followed molecule and 20 while nothing does.</summary>
    public static Func<double, (double slow, double fast)> Pace(string option, string text)
    {
        var line = Timeline<(double slow, double fast)>.Parse(option, text, t => t.Split("..") switch
        {
            [var one] => (Number(one, 0.01), Number(one, 0.01)),
            [var slow, var fast] => (Number(slow, 0.01), Number(fast, 0.01)),
            _ => throw new FormatException(),
        });
        return s => line.At(s) is var (a, b, x) ? (a.slow * Math.Pow(b.slow / a.slow, x), a.fast * Math.Pow(b.fast / a.fast, x)) : default;
    }

    /// <summary>The step that each picture shows. Ends when there are enough pictures or the run is over. A pace is given for 30 pictures per second.</summary>
    /// <param name="events">Steps at which something happens that deserves slow motion, in order.</param>
    public static List<double> Steps(Func<double, (double slow, double fast)> pace, long first, long last, int count, double framesPerSecond, IReadOnlyList<long> events)
    {
        var steps = new List<double>();
        double share = 30 / framesPerSecond;
        int next = 0;
        for (double step = first; steps.Count < count && step <= last;)
        {
            steps.Add(step);
            var (slow, fast) = pace(steps.Count / framesPerSecond);
            (slow, fast) = (slow * share, fast * share);
            while (next < events.Count && events[next] < step) next++;
            double distance = Math.Min(next < events.Count ? events[next] - step : double.MaxValue, next > 0 ? step - events[next - 1] : double.MaxValue);
            // Slow from 0.6 seconds before until 0.6 seconds after the event. A speed that is proportional to the distance
            // changes by the same share from picture to picture; it takes one second to go from slow to fast.
            double change = Math.Log(Math.Max(1, fast / slow)) / framesPerSecond;
            step += Math.Clamp(slow + change * (distance - 0.6 * slow * framesPerSecond), Math.Min(slow, fast), fast);
        }
        return steps;
    }
}
