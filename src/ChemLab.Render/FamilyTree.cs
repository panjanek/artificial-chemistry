using System.Globalization;

namespace ChemLab;

/// <summary>
/// Draws who descends from whom. Time runs from left to right, every molecule is a horizontal line from its birth to its
/// end, and a vertical line connects it to its parent. Colours stand for species, and the most frequent ones differ most.
/// </summary>
public static class FamilyTree
{
    const int Width = 1600, Left = 12, Right = 20, Top = 60, Bottom = 40;

    sealed class Node(FamilyEvent birth)
    {
        public readonly FamilyEvent Birth = birth;
        public long End = -1;
        public readonly List<Node> Children = [];
        public int Row;
    }

    /// <param name="events">In the order of family.csv.</param>
    public static Image Draw(IReadOnlyList<FamilyEvent> events, long lastStep)
    {
        var nodes = new Dictionary<int, Node>();
        var founders = new List<Node>();
        foreach (var e in events)
        {
            if (e.Event == "end") { if (nodes.TryGetValue(e.Id, out var ended)) ended.End = e.Step; continue; }
            var node = nodes[e.Id] = new Node(e);
            if (nodes.TryGetValue(e.Parent, out var parent)) parent.Children.Add(node); else founders.Add(node);
        }

        // Later children are placed closer to their parent. That way no line crosses another.
        var order = new List<Node>();
        var stack = new Stack<Node>(Enumerable.Reverse(founders));
        while (stack.TryPop(out var node))
        {
            node.Row = order.Count;
            order.Add(node);
            foreach (var child in node.Children) stack.Push(child);
        }

        var species = order.GroupBy(n => n.Birth.Species).OrderByDescending(s => s.Count()).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => (name: s.Key, count: s.Count())).ToList();
        var color = species.Select((s, rank) => (s.name, rank)).ToDictionary(s => s.name, s => Colors.ToBytes(Colors.Distinct(s.rank + 1)));

        int height = Math.Clamp(order.Count * 6, 200, 1800);
        double pitch = height / (double)Math.Max(1, order.Count);
        var image = new Image(Width, Top + height + Bottom);
        image.Fill(16, 20, 30);
        int X(long step) => Left + (int)((Width - Left - Right) * (step / (double)Math.Max(1, lastStep)));
        int Y(Node node) => Top + (int)((node.Row + 0.5) * pitch);
        int thickness = pitch >= 5 ? 2 : 1;
        foreach (var node in order)
        {
            var (r, g, b) = color[node.Birth.Species];
            foreach (var child in node.Children) image.FillRectangle(X(child.Birth.Step), Y(node), 1, Y(child) - Y(node), (byte)(r / 2 + 20), (byte)(g / 2 + 20), (byte)(b / 2 + 20));
        }
        foreach (var node in order)
        {
            int x = node.Birth.Event == "start" ? X(0) : X(node.Birth.Step), end = X(node.End < 0 ? lastStep : node.End);
            var (r, g, b) = color[node.Birth.Species];
            image.FillRectangle(x, Y(node), Math.Max(2, end - x), thickness, r, g, b);
        }

        // Legend with the most frequent species, and the time axis.
        int at = Left;
        foreach (var (name, count) in species)
        {
            string text = $"{name} x{count}";
            if (at + 20 + Font.Width(text) * 2 > Width - Right) break;
            var (r, g, b) = color[name];
            image.FillRectangle(at, 20, 12, 12, r, g, b);
            image.Label(text, at + 20, 18, 2);
            at += 20 + Font.Width(text) * 2 + 30;
        }
        for (int k = 0; k <= 4; k++)
        {
            string text = (lastStep * k / 4).ToString("#,0", CultureInfo.InvariantCulture);
            int x = X(lastStep * k / 4);
            image.FillRectangle(x, Top + height + 4, 1, 8, 120, 130, 150);
            image.Label(text, Math.Clamp(x - Font.Width(text), 4, Width - 2 * Font.Width(text) - 8), Top + height + 18, 2);
        }
        return image;
    }
}
