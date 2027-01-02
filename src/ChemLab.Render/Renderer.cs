using System.Numerics;

namespace ChemLab;

/// <summary>How a scene is looked at.</summary>
public sealed record View
{
    public int Width { get; init; } = 1080;
    public int Height { get; init; } = 1080;
    /// <summary>The point in the middle of the picture; the middle of the box when absent.</summary>
    public Vector3? Centre { get; init; }
    /// <summary>3D only: the edge of the box stays where it is if the camera looks at another point. Otherwise it moves along, so that the point is always in the middle of the box.</summary>
    public bool FixedBox { get; init; }
    /// <summary>Only for scenes with cells: each of them is drawn once, in one piece and where it has moved to, also beyond the edges of the box. Otherwise, what leaves the box comes back at the opposite side.</summary>
    public bool NoEdge { get; init; }
    /// <summary>1 shows the whole box.</summary>
    public float Zoom { get; init; } = 1;
    /// <summary>Camera angles in degrees; 3D only.</summary>
    public float Yaw { get; init; } = 25;
    public float Pitch { get; init; } = 20;
    /// <summary>Drawing size of unused atoms; 0 hides them.</summary>
    public float UnusedSize { get; init; } = 0.6f;

    // Only for scenes with smooth motion:
    /// <summary>Molecules further than this from the centre become part of the background; 0 for no limit.</summary>
    public float Focus { get; init; }
    /// <summary>Brightness of the background atoms.</summary>
    public float Faint { get; init; } = 0.13f;
    /// <summary>How much light spreads around bright things.</summary>
    public float Glow { get; init; } = 0.5f;
    /// <summary>3D only: 1 removes everything nearer than the middle, to look into hollow things; 0 removes nothing.</summary>
    public float Cut { get; init; }
    /// <summary>3D only: background atoms are drawn only within this distance of the middle, measured along the line of sight, like a slice. 0 for all of them.</summary>
    public float Layer { get; init; }
    /// <summary>If there are lines around molecules: the permanent number of an atom whose molecule gets the brightest one.</summary>
    public int? Marked { get; init; }
    /// <summary>3D only: draw the edges of the box.</summary>
    public bool Frame { get; init; } = true;

    /// <summary>A picture size with the shape of the box, or 4:3 for a 3D box. Even numbers, as video formats need.</summary>
    public static (int width, int height) FitSize(Vector3 box, int longSide)
    {
        float aspect = box.Z > 0 ? 4f / 3 : box.X / box.Y;
        int Even(float v) => Math.Max(2, (int)MathF.Round(v / 2) * 2);
        return aspect >= 1 ? (Even(longSide), Even(longSide / aspect)) : (Even(longSide * aspect), Even(longSide));
    }
}

/// <summary>
/// Draws atoms as shaded balls and bonds as sticks, without a graphics card. The picture is divided into horizontal bands that
/// are drawn in parallel. For each band, the nearest surface under every pixel is found first (its depth, direction and colour)
/// and lit afterwards. Pixels are computed at twice the final resolution and averaged.
/// </summary>
public sealed class Renderer
{
    const int Fine = 2;                           // fine pixels per picture pixel along each axis
    const float StickRadius = 0.17f, BallScale = 0.9f, ShadeReach = 0.8f;

    /// <summary>How much larger than 1920 x 1080 the picture is. What has a size in pixels grows with it, so that a large picture shows the same as a small one.</summary>
    float large = 1;
    int BandRows => 48 * (int)MathF.Ceiling(large); // in fine pixels
    float MaxShadePixels => 48 * large;
    static readonly Vector3 Light = Vector3.Normalize(new(-0.5f, 0.62f, 0.75f)), Halfway = Vector3.Normalize(Light + Vector3.UnitZ);
    static readonly Vector3 Backdrop = new(0.0045f, 0.0065f, 0.014f), FrameColor = new(0.05f, 0.07f, 0.11f);
    /// <summary>Of bonds that form, and of bonds that break.</summary>
    internal static readonly Vector3 HotColor = new(1f, 0.85f, 0.55f), BreakingColor = new(1f, 0.16f, 0.07f);
    static readonly byte[] Gamma = Enumerable.Range(0, 4097).Select(i => (byte)Math.Round(255 * Math.Pow(i / 4096.0, 1 / 2.2))).ToArray();

    /// <summary>A ball or, if it has a length, a stick from (X, Y, Z) to (X, Y, Z) + (Dx, Dy, Dz). X, Y and radii in fine pixels, Z in atom diameters towards the viewer.</summary>
    struct Shape
    {
        public float X, Y, Z, Dx, Dy, Dz, R, Thickness, Opacity;
        public Vector3 Color;
        /// <summary>Flat things are not lit: the area around a molecule, drawn behind it.</summary>
        public bool IsStick, IsFlat;
    }

    sealed class BandBuffer
    {
        public float[] Depth = [], Nx = [], Ny = [];
        public int[] Shape = [];
    }

    /// <summary>A soft spot that adds light: a background atom, or the flash of a new bond. X, Y and R in picture pixels.</summary>
    readonly record struct Spot(float X, float Y, float Z, float R, Vector3 Light, bool IsFlash, bool IsRing = false);

    readonly ThreadLocal<BandBuffer> buffers = new(() => new());
    readonly List<Shape> shapes = [];
    readonly List<Spot> spots = [];
    Vector3[] light = [], inside = [];

    public Image Draw(Scene scene, View view)
    {
        int width = view.Width * Fine, height = view.Height * Fine;
        large = Math.Max(1, Math.Min(view.Width / 1920f, view.Height / 1080f));
        var image = new Image(view.Width, view.Height);
        float scale = Project(scene, view, width, height);
        var list = shapes.ToArray();
        bool film = scene.Solid is not null;
        if (film && light.Length != view.Width * view.Height) light = new Vector3[view.Width * view.Height];
        int margin = (int)Math.Min(MaxShadePixels, ShadeReach * scale) + 1;

        inside = scene.Areas.Length == 0 ? [] : FillAreas(scene, view, scale / Fine);

        // Each band lists the shapes that touch it, including the rows around it that are needed for shading.
        int bands = (height + BandRows - 1) / BandRows;
        var perBand = new List<int>[bands];
        for (int b = 0; b < bands; b++) perBand[b] = [];
        for (int i = 0; i < list.Length; i++)
        {
            ref var s = ref list[i];
            float top = Math.Min(s.Y, s.Y + s.Dy) - s.R - margin, bottom = Math.Max(s.Y, s.Y + s.Dy) + s.R + margin;
            for (int b = Math.Max(0, (int)MathF.Floor(top / BandRows)); b <= Math.Min(bands - 1, (int)MathF.Floor(bottom / BandRows)); b++) perBand[b].Add(i);
        }
        float reach = scene.Is3D ? Vector3.Distance(Vector3.Zero, scene.Box) / 2 : 0;
        Parallel.For(0, bands, b => DrawBand(image, film ? light : null, list, perBand[b], b * BandRows, Math.Min(height, (b + 1) * BandRows), width, height, margin, scale, reach));
        if (film) Develop(image, view.Glow);
        return image;
    }

    /// <summary>The soft light inside of cells, a little brighter along the wall, for each pixel of the picture.</summary>
    static Vector3[] FillAreas(Scene scene, View view, float scale)
    {
        const int Lines = 2, Block = 6; // lines per pixel; pixels per block of the blurred copy
        int w = view.Width, h = view.Height, bw = (w + Block - 1) / Block + 1, bh = (h + Block - 1) / Block + 1;
        var full = new Vector3[w * h];
        var centre = view.Centre ?? scene.Box / 2;
        int copies = view.NoEdge ? 0 : 1;
        foreach (var (line, cell, color) in scene.Areas)
        {
            var start = (view.NoEdge ? MiddleOf(line) is var m && scene.MiddleOfCell(cell) is { } middle ? middle + scene.Offset(middle, m) - m - centre : scene.Offset(centre, m) - m : scene.Offset(centre, line[0]) - line[0]);
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (var p in line) (low, high) = (Vector2.Min(low, new(p.X, p.Y)), Vector2.Max(high, new(p.X, p.Y)));
            for (int nx = -copies; nx <= copies; nx++)
                for (int ny = -copies; ny <= copies; ny++)
                {
                    var move = start + new Vector3(nx * scene.Box.X, ny * scene.Box.Y, 0);
                    if ((low.X + move.X) * scale > w / 2f || (high.X + move.X) * scale < -w / 2f || (low.Y + move.Y) * scale > h / 2f || (high.Y + move.Y) * scale < -h / 2f) continue;
                    int from = Math.Max(0, (int)(h / 2f - (high.Y + move.Y) * scale)), to = Math.Min(h - 1, (int)(h / 2f - (low.Y + move.Y) * scale) + 1);
                    Parallel.For(from, to + 1, y =>
                    {
                        var crossings = new List<float>();
                        for (int k = 0; k < Lines; k++)
                        {
                            float at = (h / 2f - (y + (k + 0.5f) / Lines)) / scale - move.Y;
                            crossings.Clear();
                            for (int i = 0, j = line.Length - 1; i < line.Length; j = i++)
                                if (line[i].Y > at != line[j].Y > at) crossings.Add(((line[j].X - line[i].X) * (at - line[i].Y) / (line[j].Y - line[i].Y) + line[i].X + move.X) * scale + w / 2f);
                            crossings.Sort();
                            for (int c = 0; c + 1 < crossings.Count; c += 2)
                                for (int x = Math.Max(0, (int)crossings[c]); x < Math.Min(w, crossings[c + 1]); x++)
                                {
                                    float share = Math.Clamp(Math.Min(x + 1, crossings[c + 1]) - Math.Max(x, crossings[c]), 0, 1) / (Lines - k); // the last line completes the mean
                                    full[y * w + x] = Vector3.Lerp(full[y * w + x], color, share);
                                }
                        }
                    });
                }
        }
        var coarse = new Vector3[bw * bh];
        Parallel.For(0, bh, by =>
        {
            for (int y = by * Block; y < Math.Min(h, (by + 1) * Block); y++)
                for (int x = 0; x < w; x++) coarse[by * bw + x / Block] += full[y * w + x] / (Block * Block);
        });
        coarse = Blur(coarse, bw, bh, Math.Max(1, (int)(1.6f * scale / Block)));
        Parallel.For(0, h, y =>
        {
            float v = Math.Max(0, (y + 0.5f) / Block - 0.5f);
            for (int x = 0; x < w; x++)
            {
                ref var c = ref full[y * w + x];
                if (c == default) continue;
                float u = Math.Max(0, (x + 0.5f) / Block - 0.5f);
                int at = (int)v * bw + (int)u;
                var soft = Vector3.Lerp(Vector3.Lerp(coarse[at], coarse[at + 1], u - (int)u), Vector3.Lerp(coarse[at + bw], coarse[at + bw + 1], u - (int)u), v - (int)v);
                c = 0.05f * c + 0.16f * Vector3.Max(Vector3.Zero, c - soft);
            }
        });
        return full;

        static Vector3 MiddleOf(Vector3[] line) => line.Aggregate(Vector3.Zero, (a, b) => a + b) / line.Length;
    }

    /// <summary>Fills the list of shapes and returns the size of an atom diameter in fine pixels at the centre.</summary>
    float Project(Scene scene, View view, int width, int height)
    {
        shapes.Clear();
        spots.Clear();
        var box = scene.Box;
        var centre = view.Centre ?? box / 2;
        var moved = scene.Is3D && view.FixedBox ? box / 2 - centre : Vector3.Zero;
        Vector3 From(Vector3 place) => scene.Offset(centre + moved, place) + moved;
        float scale, distance = 0, middle = height / 2f;
        var turn = Matrix4x4.Identity;
        if (scene.Is3D)
        {
            distance = 1.6f * box.Length();
            (scale, float shift) = FitBox(box, view.Pitch, distance, width, height);
            if (view.Centre is null) middle += shift * scale;
            scale *= view.Zoom;
            turn = Matrix4x4.CreateRotationY(float.DegreesToRadians(view.Yaw)) * Matrix4x4.CreateRotationX(float.DegreesToRadians(view.Pitch));
            // In a close-up, an edge that passes near the camera would only be in the way.
            float visible = scene.Solid is null ? 1 : Math.Clamp((2.4f - view.Zoom) / 0.8f, 0, 1);
            if (view.Frame && visible > 0) AddBoxFrame(visible);
        }
        else scale = Math.Min(width / box.X, height / box.Y) * view.Zoom;
        if (scene.Solid is not null)
        {
            ProjectFilm(view.NoEdge && scene.Crossing is { } crossing ? [.. scene.Solid.Zip(crossing.presence, (s, p) => s * p * p * (3 - 2 * p))] : scene.Solid);
            return scale;
        }

        for (int i = 0; i < scene.Position.Length; i++)
        {
            float shrink = scene.Unused[i] ? view.UnusedSize : 1;
            if (shrink <= 0) continue;
            float r = scene.Radius[i] * BallScale * shrink;
            var color = scene.Color[i] * (scene.Unused[i] ? 0.35f : 1);
            foreach (var at in Copies(From(scene.Position[i]), r)) Add(at, default, r, color);
        }
        foreach (var (atom, toPartner) in scene.Bonds)
        {
            var place = From(scene.Position[atom]);
            if (scene.Is3D && scene.Offset(default, place + toPartner) != place + toPartner) continue; // the partner is drawn at the opposite side of the box
            foreach (var at in Copies(place, StickRadius)) Add(at, toPartner / 2, StickRadius, Vector3.Lerp(scene.Color[atom], Colors.Neutral, 0.25f));
        }
        return scale;

        void ProjectFilm(float[] solid)
        {
            float fog = scene.Is3D ? box.Length() / 2 : 0;
            // Without an edge, each molecule is there once, but loose atoms go on as far as the picture reaches.
            float beyond = view.NoEdge && !scene.Is3D ? Math.Max(0, Math.Max(width / (2 * scale) - box.X / 2, height / (2 * scale) - box.Y / 2)) : 0;
            IEnumerable<Vector3> Images(Vector3 at, float r) => view.NoEdge ? [at] : Copies(at, r);
            for (int i = 0; i < scene.Position.Length; i++)
            {
                var (at, size) = Place(i);
                bool isCopy = false;
                foreach (var copy in Copies(at, 1 + beyond))
                {
                    float sharp = Sharpness(i, copy), clear = solid[i] * sharp;
                    bool isHidden = view.NoEdge && isCopy;
                    isCopy = true;
                    if (clear > 0.02f && !isHidden) Add(Shrink(i, copy, sharp), default, scene.Radius[i] * BallScale * Swell(solid[i], sharp) * size, scene.Clear[i], Opacity(solid[i], sharp) * Math.Min(1, 2 * size), scene.Whole[i], 0, CutOf(i));
                    if (clear < 0.98f && view.Faint > 0 && view.UnusedSize > 0 && !scene.Hidden[i]) AddSpot(copy, scene.Radius[i] * BallScale * view.UnusedSize, scene.Color[i] * (view.Faint * (1 - clear) * size), false);
                }
            }
            for (int k = 0; k < scene.Bonds.Length; k++)
            {
                var (atom, toPartner) = scene.Bonds[k];
                var (growth, thickness, heat) = scene.Growth[k];
                growth *= growth * (3 - 2 * growth);
                var (at, size) = Place(atom);
                foreach (var copy in Images(at, 1))
                {
                    float sharp = Sharpness(atom, copy), clear = Math.Max(solid[atom], 0.12f);
                    if (clear * sharp <= 0.02f) continue;
                    float length = size * growth / 2, r = StickRadius * (0.5f + 0.5f * growth) * thickness * size;
                    if (scene.Is3D) (length, r) = (length * sharp, r * Swell(clear, sharp));
                    Add(Shrink(atom, copy, sharp), toPartner * length, r, Vector3.Lerp(Vector3.Lerp(scene.Clear[atom], Colors.Neutral, 0.25f), heat < 0 ? BreakingColor : HotColor, Math.Min(1, Math.Abs(heat))), Opacity(clear, sharp) * Math.Min(1, 2 * size), scene.Whole[atom], 0, CutOf(atom));
                }
            }
            foreach (var (atom, at, strength, color) in scene.Flashes)
                foreach (var copy in Images(Where(atom, at), 2)) if (Sharpness(-1, copy) > 0.3f) AddSpot(copy, 1.1f, color * (0.28f * strength * Presence(atom)), true);

            foreach (var (atom, at, size, strength, color) in scene.Rings)
                foreach (var copy in Images(Where(atom, at), 3)) if (Sharpness(-1, copy) > 0.3f) AddSpot(copy, size, color * (0.6f * strength * Emphasis(atom) * Presence(atom)), true, true);
            if (scene.Outline.Length > 0) AddOutlines(solid);
            foreach (var (at, radius, color) in scene.Halos)
                foreach (var copy in Images(OfCell(at), 2 * radius)) AddHalo(copy, radius, color);

            Vector3 OfCell(Vector3 middle) => view.NoEdge ? middle - centre : From(middle);
            float Presence(int atom) => view.NoEdge && scene.Crossing is { } crossing && crossing.presence[atom] is var p ? p * p * (3 - 2 * p) : 1;
            Vector3 Aside(int atom) => view.NoEdge && scene.Crossing is { } crossing ? crossing.aside[atom] : default;
            Vector3 Where(int atom, Vector3 at) => Aside(atom) + (scene.CellMiddle?[atom] is { } middle && (scene.Is3D || view.NoEdge) ? OfCell(middle) + scene.Offset(middle, at)
                : view.NoEdge && scene.LooseMiddle?[atom] is { } loose ? OfCell(loose) + at - scene.Middle[atom] : From(at));

            // A bubble is cut through its own middle, wherever that is.
            float CutOf(int atom) => view.Cut > 0 && scene.Is3D && scene.CellMiddle?[atom] is { } middle ? Vector3.Transform(OfCell(middle) + Aside(atom), turn).Z : 0;

            // In 3D, molecules and whole bubbles are kept in one piece and fade where they leave the box to come back on the other side.
            (Vector3 at, float size) Place(int i)
            {
                if (view.NoEdge && (scene.CellMiddle?[i] ?? scene.LooseMiddle?[i]) is not null) return (Where(i, scene.Position[i]), 1);
                if (!scene.Is3D) return (view.NoEdge ? From(scene.Middle[i]) + scene.Position[i] - scene.Middle[i] : From(scene.Position[i]), 1);
                var whole = scene.CellMiddle?[i] ?? scene.Middle[i];
                var middle = From(whole);
                var share = Vector3.Abs(middle - moved) * 2 / box;
                float size = Math.Clamp((1 - Math.Max(share.X, Math.Max(share.Y, share.Z))) / 0.08f, 0, 1);
                return (middle + size * (scene.CellMiddle?[i] is null ? scene.Position[i] - whole : scene.Offset(whole, scene.Position[i])), size);
            }

            // Behind the cell, so that only its surroundings are lit.
            void AddHalo(Vector3 at, float radius, Vector3 color)
            {
                const float Reach = 2f, Strength = 0.32f;
                var a = Vector3.Transform(at, turn);
                if (distance > 0 && a.Z > distance * 0.9f) return;
                float near = distance > 0 ? distance / (distance - a.Z) : 1, x = (width / 2f + a.X * scale * near) / Fine, y = (middle - a.Y * scale * near) / Fine, r = Reach * radius * scale * near / Fine;
                if (x > -r && x < width / Fine + r && y > -r && y < height / Fine + r) spots.Add(new(x, y, scene.Is3D ? a.Z - radius : float.MinValue, r, color * Strength, true));
            }

            // Something half visible still hides what is behind it. Therefore, things in 3D appear and disappear mainly by their size.
            float Swell(float solid, float sharp) => scene.Is3D ? MathF.Sqrt(solid) * sharp : 0.6f + 0.4f * solid * sharp;
            float Opacity(float solid, float sharp) => scene.Is3D ? 0.4f + 0.6f * solid : solid * sharp;
            Vector3 Shrink(int atom, Vector3 at, float sharp) => scene.Is3D && sharp < 1 ? Vector3.Lerp(From(scene.Middle[atom]), at, sharp) : at;

            // A whole molecule is either in focus or not.
            float Sharpness(int atom, Vector3 at)
            {
                if (view.Focus == 0) return 1;
                if (atom >= 0) at = scene.Is3D ? From(scene.Middle[atom]) : at - scene.Offset(scene.Middle[atom], scene.Position[atom]);
                float x = Math.Clamp(3 - 2 * at.Length() / view.Focus, 0, 1); // fades between 1 and 1.5 times the limit
                return x * x * (3 - 2 * x);
            }

            float Emphasis(int atom) => view.Marked is not { } m || scene.Middle[m] == scene.Middle[atom] ? 1 : 0.35f;

            // The area around a molecule is the same molecule with thicker atoms and bonds, and its edge is another one, thicker still, behind it.
            void AddOutlines(float[] solid)
            {
                const float Gap = 0.3f;
                float line = Math.Max(0.07f, 2.2f * large * Fine / scale);
                // In 2D, each molecule lies a little above the next one, so that the line between two that touch is complete. In 3D, they are at different depths anyway.
                var level = new Dictionary<Vector3, float>();
                if (!scene.Is3D)
                {
                    if (view.Marked is { } marked) level[scene.Middle[marked]] = 5;
                    for (int i = 0; i < solid.Length; i++) if (scene.Outline[i] != default) level.TryAdd(scene.Middle[i], 5 + 0.002f * (i + 1));
                }
                float Behind(int atom, int layer) => scene.Is3D ? 0.6f + 0.05f * (1 - layer) : level[scene.Middle[atom]] + 0.001f * (1 - layer);
                for (int layer = 0; layer < 2; layer++)
                {
                    float more = Gap + (layer == 0 ? line : 0);
                    for (int i = 0; i < solid.Length; i++)
                    {
                        if (scene.Outline[i] == default || solid[i] < 0.05f) continue;
                        var (at, size) = Place(i);
                        foreach (var copy in Images(at, 1.5f))
                            if (Sharpness(i, copy) is > 0.05f and var sharp) Add(Shrink(i, copy, sharp), default, (scene.Radius[i] * BallScale + more) * size * sharp, Tone(i, layer), 1, scene.Whole[i], Behind(i, layer));
                    }
                    for (int k = 0; k < scene.Bonds.Length; k++)
                    {
                        var (atom, toPartner) = scene.Bonds[k];
                        var (length, thickness, _) = scene.Growth[k];
                        if (scene.Outline[atom] == default || solid[atom] < 0.05f || length < 0.05f) continue;
                        var (at, size) = Place(atom);
                        foreach (var copy in Images(at, 1.5f))
                            if (Sharpness(atom, copy) is > 0.05f and var sharp)
                                Add(Shrink(atom, copy, sharp), toPartner * (0.53f * length * size * sharp), // a little more than half-way, so that no gap is left in the middle
                                    ((scene.Radius[atom] * BallScale + Gap) * length * thickness + more - Gap) * size * sharp, Tone(atom, layer), 1, scene.Whole[atom], Behind(atom, layer));
                    }
                }
                Vector3 Tone(int atom, int layer) => Backdrop + scene.Outline[atom] * (solid[atom] * (layer == 0 ? 0.9f * Emphasis(atom) : 0.02f + 0.05f * Emphasis(atom)));
            }

            void AddSpot(Vector3 at, float r, Vector3 color, bool isFlash, bool isRing = false)
            {
                var a = Vector3.Transform(at, turn);
                if (distance > 0 && (a.Z > distance * 0.9f || view.Cut > 0 && a.Z > CutAt())) return;
                float near = distance > 0 ? distance / (distance - a.Z) : 1, x = (width / 2f + a.X * scale * near) / Fine, y = (middle - a.Y * scale * near) / Fine;
                if (view.Layer > 0 && fog > 0 && !isFlash)
                {
                    float share = Math.Clamp(2 - 2 * MathF.Abs(a.Z) / view.Layer, 0, 1);
                    if (share == 0) return;
                    color *= share * share * (3 - 2 * share);
                }
                else if (fog > 0 && !isFlash) color *= MathF.Exp(-MathF.Abs(a.Z) / (0.35f * fog)); // so that the many layers of a deep box do not add up
                r *= scale * near / Fine;
                if (x > -r && x < width / Fine + r && y > -r && y < height / Fine + r) spots.Add(new(x, y, isFlash ? scene.Is3D ? a.Z + 1 : float.MaxValue : scene.Is3D ? a.Z : float.MinValue, r, color, isFlash, isRing));
            }
        }

        float CutAt() => Math.Max(box.X, Math.Max(box.Y, box.Z)) * 0.6f * (1 - view.Cut);

        // Near the edge of a flat box an atom is also visible on the opposite side.
        IEnumerable<Vector3> Copies(Vector3 at, float r)
        {
            yield return at;
            if (scene.Is3D) yield break;
            float sideX = Math.Abs(at.X) + r > box.X / 2 ? -MathF.CopySign(box.X, at.X) : 0, sideY = Math.Abs(at.Y) + r > box.Y / 2 ? -MathF.CopySign(box.Y, at.Y) : 0;
            if (sideX != 0) yield return at + new Vector3(sideX, 0, 0);
            if (sideY != 0) yield return at + new Vector3(0, sideY, 0);
            if (sideX != 0 && sideY != 0) yield return at + new Vector3(sideX, sideY, 0);
        }

        void Add(Vector3 at, Vector3 along, float r, Vector3 color, float opacity = 1, bool whole = false, float behind = 0, float cutFrom = 0)
        {
            var a = Vector3.Transform(at, turn);
            var b = Vector3.Transform(at + along, turn);
            if (view.Cut > 0 && scene.Is3D && !whole) r *= Math.Clamp((cutFrom + CutAt() - a.Z) / 0.7f, 0, 1);
            if (r <= 0 || opacity <= 0) return;
            float nearA = 1, nearB = 1;
            if (distance > 0)
            {
                if (a.Z > distance * 0.9f || b.Z > distance * 0.9f) return; // behind the camera
                (nearA, nearB) = (distance / (distance - a.Z), distance / (distance - b.Z));
            }
            float x = width / 2f + a.X * scale * nearA, y = middle - a.Y * scale * nearA;
            var shape = new Shape { X = x, Y = y, Z = a.Z, R = r * scale * nearA, Thickness = r, Color = color, Opacity = opacity, IsStick = along != default, IsFlat = behind > 0 };
            if (shape.IsFlat) (shape.Z, shape.Thickness) = (a.Z - behind, 0);
            if (shape.IsStick) (shape.Dx, shape.Dy, shape.Dz) = (width / 2f + b.X * scale * nearB - x, middle - b.Y * scale * nearB - y, b.Z - a.Z);
            float right = Math.Max(x, x + shape.Dx) + shape.R, left = Math.Min(x, x + shape.Dx) - shape.R;
            if (right >= 0 && left <= width) shapes.Add(shape);
        }

        void AddBoxFrame(float visible)
        {
            for (int corner = 0; corner < 8; corner++)
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((corner >> axis & 1) != 0) continue;
                    var from = new Vector3((corner & 1) - 0.5f, (corner >> 1 & 1) - 0.5f, (corner >> 2 & 1) - 0.5f) * box;
                    var along = new Vector3(axis == 0 ? box.X : 0, axis == 1 ? box.Y : 0, axis == 2 ? box.Z : 0);
                    const int parts = 16; // short pieces follow the perspective better
                    for (int k = 0; k < parts; k++) Add(moved + from + along * k / parts, along / parts, 0.0012f * box.Length(), FrameColor, visible);
                }
        }
    }

    /// <summary>The largest scale at which the box fits into the picture whichever way it is turned, and how far to move it down.</summary>
    static (float scale, float shift) FitBox(Vector3 box, float pitch, float distance, int width, int height)
    {
        float side = 0, low = 0, high = 0;
        for (int yaw = 0; yaw < 360; yaw += 5)
        {
            var turn = Matrix4x4.CreateRotationY(float.DegreesToRadians(yaw)) * Matrix4x4.CreateRotationX(float.DegreesToRadians(pitch));
            for (int corner = 0; corner < 8; corner++)
            {
                var p = Vector3.Transform(new Vector3((corner & 1) - 0.5f, (corner >> 1 & 1) - 0.5f, (corner >> 2 & 1) - 0.5f) * box, turn);
                p *= distance / (distance - p.Z);
                side = Math.Max(side, Math.Abs(p.X));
                (low, high) = (Math.Min(low, p.Y), Math.Max(high, p.Y));
            }
        }
        return (0.95f * Math.Min(width / (2 * side), height / (high - low)), (high + low) / 2);
    }

    /// <summary>Turns light into colours: bright things shine a little, and fine noise keeps the dark background free of visible steps.</summary>
    void Develop(Image image, float glow)
    {
        int Block = (int)MathF.Round(6 * large);
        int w = image.Width, h = image.Height, bw = (w + Block - 1) / Block + 1, bh = (h + Block - 1) / Block + 1;
        var shine = new Vector3[bw * bh];
        if (glow > 0)
        {
            Parallel.For(0, bh, by =>
            {
                for (int y = by * Block; y < Math.Min(h, (by + 1) * Block); y++)
                    for (int x = 0; x < w; x++) shine[by * bw + x / Block] += Vector3.Max(Vector3.Zero, light[y * w + x] - new Vector3(0.06f)) / (Block * Block);
            });
            shine = Blur(shine, bw, bh, 3);
            var wide = Blur(shine, bw, bh, 9);
            for (int i = 0; i < shine.Length; i++) shine[i] = (0.6f * shine[i] + 0.4f * wide[i]) * glow;
        }
        Parallel.For(0, h, y =>
        {
            float v = Math.Max(0, (y + 0.5f) / Block - 0.5f);
            int o = y * w * 3, by = (int)v;
            for (int x = 0; x < w; x++)
            {
                var c = light[y * w + x];
                if (glow > 0)
                {
                    float u = Math.Max(0, (x + 0.5f) / Block - 0.5f);
                    int at = by * bw + (int)u;
                    c += Vector3.Lerp(Vector3.Lerp(shine[at], shine[at + 1], u - (int)u), Vector3.Lerp(shine[at + bw], shine[at + bw + 1], u - (int)u), v - by);
                }
                uint noise = (uint)(x * 374761393 + y * 668265263);
                noise = (noise ^ noise >> 13) * 1274126177;
                float dither = (noise >> 16) / 65536f;
                image.Pixels[o++] = Level(c.X);
                image.Pixels[o++] = Level(c.Y);
                image.Pixels[o++] = Level(c.Z);

                byte Level(float value) => (byte)Math.Min(255, FineGamma[(int)(Math.Clamp(value, 0, 1) * (FineGamma.Length - 1))] + dither);
            }
        });
    }
    static readonly float[] FineGamma = [.. Enumerable.Range(0, 65536).Select(i => 255 * MathF.Pow(i / 65535f, 1 / 2.2f))];

    /// <summary>Three passes of a moving average in each direction, which is close to a Gaussian.</summary>
    static Vector3[] Blur(Vector3[] from, int w, int h, int radius)
    {
        var a = (Vector3[])from.Clone();
        var b = new Vector3[a.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            Parallel.For(0, h, y => Line(a, b, y * w, 1, w));
            Parallel.For(0, w, x => Line(b, a, x, w, h));
        }
        return a;

        void Line(Vector3[] source, Vector3[] result, int start, int stride, int length)
        {
            var sum = Vector3.Zero;
            for (int i = 0; i < Math.Min(radius, length); i++) sum += source[start + i * stride];
            for (int i = 0; i < length; i++)
            {
                if (i + radius < length) sum += source[start + (i + radius) * stride];
                if (i - radius > 0) sum -= source[start + (i - radius - 1) * stride];
                result[start + i * stride] = sum / (2 * radius + 1);
            }
        }
    }

    void DrawBand(Image image, Vector3[]? film, Shape[] list, List<int> mine, int firstRow, int endRow, int width, int height, int margin, float scale, float reach)
    {
        int top = Math.Max(0, firstRow - margin), rows = Math.Min(height, endRow + margin) - top;
        var buffer = buffers.Value!;
        if (buffer.Depth.Length < rows * width)
        {
            buffer.Depth = new float[rows * width];
            buffer.Nx = new float[rows * width];
            buffer.Ny = new float[rows * width];
            buffer.Shape = new int[rows * width];
        }
        var (depth, nx, ny, shape) = (buffer.Depth, buffer.Nx, buffer.Ny, buffer.Shape);
        Array.Fill(depth, float.NegativeInfinity, 0, rows * width);
        foreach (int i in mine)
            if (list[i].IsStick) Stick(in list[i], i); else Ball(in list[i], i);

        var line = new Vector3[image.Width];
        var mySpots = film is null ? [] : spots.Where(s => s.Y + s.R >= firstRow / Fine && s.Y - s.R <= endRow / Fine).ToArray();
        for (int row = firstRow; row < endRow; row++)
        {
            for (int x = 0; x < width; x++) line[x / Fine] += Shade(x, row);
            if (row % Fine != Fine - 1) continue;
            int o = row / Fine * image.Width * 3;
            if (film is not null)
            {
                for (int x = 0; x < line.Length; x++) line[x] /= Fine * Fine;
                AddSpots(row / Fine);
                line.CopyTo(film, row / Fine * image.Width);
                Array.Clear(line);
                continue;
            }
            foreach (ref var c in line.AsSpan())
            {
                c /= Fine * Fine;
                image.Pixels[o++] = Gamma[(int)(Math.Clamp(c.X, 0, 1) * 4096)];
                image.Pixels[o++] = Gamma[(int)(Math.Clamp(c.Y, 0, 1) * 4096)];
                image.Pixels[o++] = Gamma[(int)(Math.Clamp(c.Z, 0, 1) * 4096)];
                c = default;
            }
        }

        void AddSpots(int y)
        {
            foreach (var spot in mySpots)
            {
                float dy = (y + 0.5f - spot.Y) / spot.R;
                if (Math.Abs(dy) >= 1) continue;
                float half = MathF.Sqrt(1 - dy * dy) * spot.R;
                for (int x = Math.Max(0, (int)(spot.X - half)); x <= Math.Min(line.Length - 1, (int)(spot.X + half)); x++)
                {
                    float dx = (x + 0.5f - spot.X) / spot.R, square = dx * dx + dy * dy;
                    if (square >= 1) continue;
                    int p = (y * Fine - top) * width + x * Fine, free = 0; // how much of it nothing solid covers
                    for (int k = 0; k < Fine * Fine; k++) if (depth[p + k / Fine * width + k % Fine] <= spot.Z) free++;
                    if (spot.IsRing)
                    {
                        float off = (MathF.Sqrt(square) - 0.8f) / 0.07f;
                        line[x] += spot.Light * (MathF.Exp(-off * off) * free / (Fine * Fine));
                        continue;
                    }
                    if (spot.IsFlash) { line[x] += spot.Light * ((1 - square) * (1 - square) * (1 - square) * free / (Fine * Fine)); continue; }
                    float edge = Math.Min(1, (1 - MathF.Sqrt(square)) * spot.R * 0.8f / large);
                    line[x] += spot.Light * (edge * (0.4f + 0.6f * MathF.Sqrt(1 - square)) * free / (Fine * Fine));
                }
            }
        }

        void Ball(in Shape s, int index)
        {
            float inverse = 1 / s.R;
            int y0 = Math.Max(top, (int)MathF.Ceiling(s.Y - s.R)), y1 = Math.Min(top + rows - 1, (int)MathF.Floor(s.Y + s.R));
            for (int y = y0; y <= y1; y++)
            {
                float v = (y - s.Y) * inverse, half = MathF.Sqrt(Math.Max(0, 1 - v * v)) * s.R;
                int x0 = Math.Max(0, (int)MathF.Ceiling(s.X - half)), x1 = Math.Min(width - 1, (int)MathF.Floor(s.X + half));
                int p = (y - top) * width + x0;
                for (int x = x0; x <= x1; x++, p++)
                {
                    float u = (x - s.X) * inverse, z = s.Z + s.Thickness * MathF.Sqrt(Math.Max(0, 1 - u * u - v * v));
                    if (z <= depth[p]) continue;
                    (depth[p], nx[p], ny[p], shape[p]) = (z, u, -v, index);
                }
            }
        }

        void Stick(in Shape s, int index)
        {
            float length = MathF.Sqrt(s.Dx * s.Dx + s.Dy * s.Dy);
            if (length < 0.01f) return; // pointing at the viewer, so it is hidden behind its atom
            float ux = s.Dx / length, uy = s.Dy / length;
            int y0 = Math.Max(top, (int)MathF.Ceiling(Math.Min(s.Y, s.Y + s.Dy) - s.R)), y1 = Math.Min(top + rows - 1, (int)MathF.Floor(Math.Max(s.Y, s.Y + s.Dy) + s.R));
            int x0 = Math.Max(0, (int)MathF.Ceiling(Math.Min(s.X, s.X + s.Dx) - s.R)), x1 = Math.Min(width - 1, (int)MathF.Floor(Math.Max(s.X, s.X + s.Dx) + s.R));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x - s.X, py = y - s.Y, along = (px * ux + py * uy) / length, side = (py * ux - px * uy) / s.R;
                    if (along < 0 || along > 1 || side < -1 || side > 1) continue;
                    float z = s.Z + along * s.Dz + s.Thickness * MathF.Sqrt(1 - side * side);
                    int p = (y - top) * width + x;
                    if (z <= depth[p]) continue;
                    (depth[p], nx[p], ny[p], shape[p]) = (z, -side * uy, -side * ux, index);
                }
        }

        Vector3 Shade(int x, int y)
        {
            float cx = (x - width / 2f) / width, cy = (y - height / 2f) / height;
            var behind = Backdrop * (1.35f - 1.6f * (cx * cx + cy * cy));
            if (inside.Length > 0) behind += inside[y / Fine * image.Width + x / Fine];
            int p = (y - top) * width + x;
            float z = depth[p];
            if (z == float.NegativeInfinity) return behind;
            if (list[shape[p]].IsFlat) return reach == 0 ? list[shape[p]].Color : Vector3.Lerp(list[shape[p]].Color, behind, 0.85f * Math.Clamp((reach * 0.75f - z) / (reach * 1.7f), 0, 1));
            float a = nx[p], b = ny[p], c = MathF.Sqrt(Math.Max(0, 1 - a * a - b * b));
            float open = 1 - Occlusion(x, y, p, z);
            float direct = Math.Max(0, a * Light.X + b * Light.Y + c * Light.Z), shine = Math.Max(0, a * Halfway.X + b * Halfway.Y + c * Halfway.Z);
            shine *= shine; shine *= shine; shine *= shine; shine *= shine; shine *= shine; // power 32
            float edge = 0.45f + 0.55f * Math.Min(1, c * 2);
            var color = list[shape[p]].Color * ((0.22f + 0.95f * direct) * open * edge) + new Vector3(0.10f * shine * open * list[shape[p]].Color.Length());
            if (list[shape[p]].Opacity < 1) color = Vector3.Lerp(behind, color, list[shape[p]].Opacity);
            if (reach == 0) return color;
            float far = Math.Clamp((reach * 0.75f - z) / (reach * 1.7f), 0, 1);
            return Vector3.Lerp(color, behind, 0.85f * far);
        }

        // How much of the surroundings is covered by nearer surfaces: darkens gaps and shows what lies behind what.
        float Occlusion(int x, int y, int p, float z)
        {
            float covered = 0, step = Math.Min(MaxShadePixels, ShadeReach * scale) / 2;
            // Neighbouring fine pixels look in different directions; averaging them hides the pattern.
            int first = (x & 1) + 2 * (y & 1);
            for (int k = 0; k < 8; k++)
            {
                var (dx, dy) = Directions[k * 4 + first];
                float r = step * (1 + (k & 1));
                int sx = x + (int)(dx * r), sy = y + (int)(dy * r);
                if (sx < 0 || sx >= width || sy < top || sy >= top + rows) continue;
                float higher = depth[(sy - top) * width + sx] - z - 0.1f;
                if (higher > 0) covered += Math.Min(1, higher * 1.8f) * (higher < 3 ? 1 : 3 / higher);
            }
            return covered * (0.75f / 8);
        }
    }

    static readonly (float x, float y)[] Directions = Enumerable.Range(0, 32).Select(i => (MathF.Cos(MathF.Tau * i / 32), MathF.Sin(MathF.Tau * i / 32))).ToArray();
}
