using System.Numerics;

namespace ChemLab;

/// <summary>
/// The cells of a run as they were recorded: which number each of them has, who descends from whom, and a colour for each of them that shows it.
/// </summary>
public sealed class CellHistory
{
    /// <summary>A cell that is not in the record at least this often was only a wall that closed for a moment.</summary>
    const int Lasting = 3;
    /// <summary>After this many entries of the record, a wall may no longer contain the atom by which it was marked.</summary>
    const int Ahead = 3;

    readonly long[] steps;
    readonly (int atom, int cell)[][] marks;
    readonly Dictionary<int, int> motherOf = [];
    readonly Dictionary<int, long> firstStep = [];
    readonly Dictionary<int, Vector3> colorOf = [];
    readonly HashSet<int> cells = [];

    /// <param name="firstHue">The hue of the first founder, in degrees. Those of its family go from there to both sides.</param>
    public CellHistory(IReadOnlyList<Cell> record, float firstHue = 50)
    {
        var moments = record.GroupBy(c => c.Step).OrderBy(g => g.Key).ToArray();
        steps = [.. moments.Select(m => m.Key)];
        marks = [.. moments.Select(m => m.SelectMany(c => c.Atoms.Split(' ').Select(a => (int.Parse(a), c.Id))).ToArray())];
        foreach (var cell in record.GroupBy(c => c.Id).OrderBy(g => g.Key))
        {
            motherOf[cell.Key] = cell.First().Mother;
            firstStep[cell.Key] = cell.Min(c => c.Step);
            if (cell.Any(c => c.Molecules > 0) && (cell.Count() >= Lasting || cell.Min(c => c.Step) >= steps[^Math.Min(Lasting, steps.Length)])) cells.Add(cell.Key);
            Last = Math.Max(Last, cell.Key);
        }
        Colour(firstHue);
    }

    /// <summary>The highest number of a cell, or 0.</summary>
    public int Last { get; }
    public bool IsEmpty => steps.Length == 0;

    /// <summary>0 if it did not come from another cell.</summary>
    public int MotherOf(int cell) => motherOf.GetValueOrDefault(cell);

    /// <summary>Whether this was a cell with something inside, and for longer than a moment.</summary>
    public bool IsCell(int cell) => cells.Contains(cell);

    /// <summary>Whether a cell that is seen for the first time at this step can be new. Its division is recorded at the next opportunity. If it was there before, its wall was only open.</summary>
    public bool CanBeNew(int cell, long step) => firstStep.TryGetValue(cell, out long first) && Array.BinarySearch(steps, first) is var k && step <= (k + 1 < steps.Length ? steps[k + 1] : long.MaxValue);

    /// <summary>Close to the colour of its mother and of its daughters; those of other families are further away.</summary>
    public Vector3? ColorOf(int cell) => colorOf.TryGetValue(cell, out var c) ? c : null;

    /// <summary>
    /// The number of a wall at any step: the one that it has at the next recorded moment or, if it has divided by then, the one that it
    /// had before. 0 if the record does not say.
    /// </summary>
    /// <param name="contains">Whether the wall contains an atom, by its permanent number.</param>
    public int NumberOf(long step, Func<int, bool> contains)
    {
        int next = After(step), last = next < steps.Length && steps[next] == step ? next : next - 1;
        int[] later = At(next, contains);
        return later.Length == 1 ? later[0] : At(last, contains).Concat(later).FirstOrDefault();
    }

    /// <summary>The number that a new wall gets in the record a little later, if it does not have one at the next recorded moment; or 0.</summary>
    public int NextNumberOf(long step, Func<int, bool> contains) =>
        Enumerable.Range(After(step), Ahead).Select(k => At(k, contains)).FirstOrDefault(c => c.Length == 1)?[0] ?? 0;

    int After(long step) => Array.BinarySearch(steps, step) is var i && i >= 0 ? i : ~i;
    int[] At(int k, Func<int, bool> contains) => k < 0 || k >= marks.Length ? [] : [.. marks[k].Where(m => contains(m.atom)).Select(m => m.cell).Distinct().Order()];

    /// <summary>
    /// All cells in one row, so that each family is together. To each side of a founder go some of its daughters, each followed by her own
    /// descendants, and small families first. So a daughter is not far from her mother. The place in this row decides about the hue.
    /// </summary>
    void Colour(float firstHue)
    {
        const float Widest = 32, Arc = 250, Gap = 1.5f;
        var daughters = cells.Where(c => cells.Contains(MotherOf(c))).ToLookup(MotherOf);
        int[] founders = [.. cells.Where(c => !cells.Contains(MotherOf(c))).Order()];
        if (founders.Length == 0) return;
        var size = new Dictionary<int, int>();
        int SizeOf(int cell) => size.TryGetValue(cell, out int s) ? s : size[cell] = 1 + daughters[cell].Sum(SizeOf);
        IEnumerable<int> Outward(int cell) => [cell, .. daughters[cell].OrderBy(SizeOf).ThenBy(d => d).SelectMany(Outward)];
        IEnumerable<int> Row(int founder)
        {
            var sides = (left: new List<int>(), right: new List<int>());
            foreach (int d in daughters[founder].OrderByDescending(SizeOf).ThenBy(d => d)) (sides.left.Sum(SizeOf) < sides.right.Sum(SizeOf) ? sides.left : sides.right).Insert(0, d);
            return [.. sides.left.SelectMany(Outward).Reverse(), founder, .. sides.right.SelectMany(Outward)];
        }
        // Founders with neighbouring numbers are often neighbours in space, so they get very different hues.
        int n = founders.Length, stride = Enumerable.Range(1, n).OrderBy(s => Math.Abs(s - 0.382f * n)).First(s => BigInteger.GreatestCommonDivisor(s, n) == 1);
        var rows = Enumerable.Range(0, n).Select(k => Row(founders[(int)((long)k * stride % n)]).ToArray()).ToArray();
        float total = rows.Sum(r => r.Length) + (n > 1 ? n * Gap : 0), step = new[] { Widest, 360 / total, Arc / rows.Max(r => r.Length) }.Min();
        float at = firstHue - step * Array.IndexOf(rows[0], founders[0]);
        int place = 0;
        foreach (var row in rows)
        {
            foreach (int cell in row)
            {
                colorOf[cell] = Colors.FromHue(at, place++ % 2 == 0 ? 0.76f : 0.66f);
                at += step;
            }
            at += step * Gap;
        }
        // Those that were only there for a moment look like their mothers.
        foreach (int cell in motherOf.Keys.Where(c => !cells.Contains(c)).Order()) if (colorOf.TryGetValue(MotherOf(cell), out var c)) colorOf[cell] = c;
    }
}
