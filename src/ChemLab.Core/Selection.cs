using System.Globalization;
using System.Text.RegularExpressions;

namespace ChemLab;

/// <summary>
/// What became of a trait, an element that some of the molecules inside cells contain and others do not. The change of their share is
/// split exactly into two parts (this is the Price equation). Between cells: cells with a larger share left more or fewer molecules
/// than the others, in themselves and their daughters. Inside cells: the share changed within the cells and between mother and daughter.
/// </summary>
/// <param name="Trait">The element.</param>
/// <param name="First">Share of the molecules in cells that contain it, when the first ones were seen.</param>
/// <param name="Last">The same when the last ones were seen.</param>
/// <param name="Between">Sum of the changes that came from differences between cells.</param>
/// <param name="Inside">Sum of the changes inside cells. Together, both are the whole change.</param>
public sealed record Selection(string Trait, double First, double Last, double Between, double Inside)
{
    /// <summary>One moment; the last two are sums since the beginning.</summary>
    public sealed record Moment(long Step, int With, int Without, double Between, double Inside)
    {
        public double Share => (double)With / (With + Without);
    }

    public static Selection? Of(IReadOnlyList<Moment> moments, string trait) =>
        moments.Count == 0 ? null : new(trait, Math.Round(moments[0].Share, 4), Math.Round(moments[^1].Share, 4), Math.Round(moments[^1].Between, 4), Math.Round(moments[^1].Inside, 4));

    /// <summary>Compares each recorded moment with the one before it, and ends when no cell with molecules is left.</summary>
    public static List<Moment> Follow(IEnumerable<Cell> cells, string trait)
    {
        var carries = new Regex(trait + "(?![a-z])");
        var moments = new List<Moment>();
        var mother = new Dictionary<int, int>();
        Dictionary<int, (int with, int without)> before = [];
        double between = 0, inside = 0;
        foreach (var now in cells.GroupBy(c => c.Step).OrderBy(g => g.Key))
        {
            foreach (var c in now) mother[c.Id] = c.Mother;
            var counts = now.ToDictionary(c => c.Id, c => Count(c.Contents, carries));
            int with = counts.Values.Sum(c => c.with), without = counts.Values.Sum(c => c.without);
            if (before.Count > 0)
            {
                // What each earlier cell has become: itself and all that split off from it since.
                var after = before.Keys.ToDictionary(id => id, _ => (with: 0, without: 0));
                foreach (var (id, c) in counts)
                {
                    int origin = id;
                    while (origin != 0 && !before.ContainsKey(origin)) origin = mother.GetValueOrDefault(origin);
                    if (origin != 0) after[origin] = (after[origin].with + c.with, after[origin].without + c.without);
                }
                double all = before.Values.Sum(c => c.with + c.without), left = after.Values.Sum(c => c.with + c.without);
                if (all == 0 || left == 0) break;
                foreach (var (id, c) in before)
                {
                    int size = c.with + c.without, later = after[id].with + after[id].without;
                    if (size == 0) continue; // nothing in it that could have been copied
                    double share = (double)c.with / size;
                    between += (later / left - size / all) * share;
                    if (later > 0) inside += later / left * ((double)after[id].with / later - share);
                }
            }
            if (with + without == 0) { if (moments.Count > 0) break; else continue; }
            moments.Add(new Moment(now.Key, with, without, between, inside));
            before = counts;
        }
        return moments;
    }

    static (int with, int without) Count(string contents, Regex carries)
    {
        int with = 0, without = 0;
        foreach (var part in contents.Split(' ', StringSplitOptions.RemoveEmptyEntries).Chunk(2).Where(p => p.Length == 2))
        {
            // Of a name such as "net1:B2S1E2F1#755e", only the middle tells the elements.
            string name = part[0][(part[0].IndexOf(':') + 1)..];
            int count = int.Parse(part[1].AsSpan(1), CultureInfo.InvariantCulture);
            if (carries.IsMatch(name.Split('#')[0])) with += count; else without += count;
        }
        return (with, without);
    }

    internal const string Header = "step,with,without,share,between,inside";
    internal static string Table(IEnumerable<Moment> moments) => string.Concat(moments.Select(m => string.Create(CultureInfo.InvariantCulture,
        $"{m.Step},{m.With},{m.Without},{m.Share:0.####},{m.Between:0.####},{m.Inside:0.####}")).Prepend(Header).Select(l => l + "\n"));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"molecules with {Trait} in cells: {100 * First:0}% at first, {100 * Last:0}% at last; selection between cells {100 * Between:+0;-0;0}, inside cells {100 * Inside:+0;-0;0} points");
}
