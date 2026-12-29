namespace ChemLab;

/// <summary>Several labelled pictures side by side: the whole run at a glance.</summary>
public sealed class Sheet
{
    const int Gap = 8, LongSide = 1920;
    readonly Renderer renderer = new();
    readonly List<(Image picture, string caption)> cells = [];
    readonly int columns;

    public Sheet(int pictures) => columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(pictures * 4 / 3.0)), 1, Math.Max(1, pictures));

    public void Add(Scene scene, View view) => Add(scene, view, scene.Caption);

    public void Add(Scene scene, View view, string caption)
    {
        var (width, height) = View.FitSize(scene.Box, (LongSide - Gap * (columns + 1)) / columns);
        cells.Add((renderer.Draw(scene, view with { Width = width, Height = height }), caption));
    }

    public Image Compose()
    {
        if (cells.Count == 0) throw new InvalidOperationException("the sheet is empty");
        var (width, height) = (cells[0].picture.Width, cells[0].picture.Height);
        int across = Math.Min(columns, cells.Count), rows = (cells.Count + across - 1) / across;
        var sheet = new Image(across * (width + Gap) + Gap, rows * (height + Gap) + Gap);
        sheet.Fill(44, 52, 66);
        int scale = Math.Clamp(width / 210, 1, 3), room = (width - 16) / Font.Advance;
        for (int i = 0; i < cells.Count; i++) if (cells[i].caption.Length > room) cells[i] = (cells[i].picture, cells[i].caption[..room]);
        while (scale > 1 && cells.Max(c => Font.Width(c.caption)) * scale > width - 16) scale--;
        for (int i = 0; i < cells.Count; i++)
        {
            var (picture, caption) = cells[i];
            picture.Label(caption, 4 * scale, height - (Font.Height + 3) * scale, scale);
            sheet.Insert(picture, Gap + i % across * (width + Gap), Gap + i / across * (height + Gap));
        }
        return sheet;
    }
}
