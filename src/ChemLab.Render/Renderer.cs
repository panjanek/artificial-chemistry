using System.Numerics;

namespace ChemLab;

/// <summary>How a scene is looked at.</summary>
public sealed record View
{
    public int Width { get; init; } = 1080;
    public int Height { get; init; } = 1080;
    /// <summary>The point in the middle of the picture; the middle of the box when absent.</summary>
    public Vector3? Centre { get; init; }
    /// <summary>1 shows the whole box.</summary>
    public float Zoom { get; init; } = 1;
    /// <summary>Camera angles in degrees; 3D only.</summary>
    public float Yaw { get; init; } = 25;
    public float Pitch { get; init; } = 20;
    /// <summary>Drawing size of unused atoms; 0 hides them.</summary>
    public float UnusedSize { get; init; } = 0.6f;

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
    const int Fine = 2, BandRows = 48;            // fine pixels per picture pixel along each axis; rows per band in fine pixels
    const float StickRadius = 0.17f, BallScale = 0.9f, ShadeReach = 0.8f, MaxShadePixels = 48;
    static readonly Vector3 Light = Vector3.Normalize(new(-0.5f, 0.62f, 0.75f)), Halfway = Vector3.Normalize(Light + Vector3.UnitZ);
    static readonly Vector3 Backdrop = new(0.0045f, 0.0065f, 0.014f), FrameColor = new(0.05f, 0.07f, 0.11f);
    static readonly byte[] Gamma = Enumerable.Range(0, 4097).Select(i => (byte)Math.Round(255 * Math.Pow(i / 4096.0, 1 / 2.2))).ToArray();

    /// <summary>A ball or, if it has a length, a stick from (X, Y, Z) to (X, Y, Z) + (Dx, Dy, Dz). X, Y and radii in fine pixels, Z in atom diameters towards the viewer.</summary>
    struct Shape
    {
        public float X, Y, Z, Dx, Dy, Dz, R, Thickness;
        public Vector3 Color;
        public bool IsStick;
    }

    sealed class BandBuffer
    {
        public float[] Depth = [], Nx = [], Ny = [];
        public int[] Shape = [];
    }

    readonly ThreadLocal<BandBuffer> buffers = new(() => new());
    readonly List<Shape> shapes = [];

    public Image Draw(Scene scene, View view)
    {
        int width = view.Width * Fine, height = view.Height * Fine;
        var image = new Image(view.Width, view.Height);
        float scale = Project(scene, view, width, height);
        var list = shapes.ToArray();
        int margin = (int)Math.Min(MaxShadePixels, ShadeReach * scale) + 1;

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
        Parallel.For(0, bands, b => DrawBand(image, list, perBand[b], b * BandRows, Math.Min(height, (b + 1) * BandRows), width, height, margin, scale, reach));
        return image;
    }

    /// <summary>Fills the list of shapes and returns the size of an atom diameter in fine pixels at the centre.</summary>
    float Project(Scene scene, View view, int width, int height)
    {
        shapes.Clear();
        var box = scene.Box;
        var centre = view.Centre ?? box / 2;
        float scale, distance = 0, middle = height / 2f;
        var turn = Matrix4x4.Identity;
        if (scene.Is3D)
        {
            distance = 1.6f * box.Length();
            (scale, float shift) = FitBox(box, view.Pitch, distance, width, height);
            if (view.Centre is null) middle += shift * scale;
            scale *= view.Zoom;
            turn = Matrix4x4.CreateRotationY(float.DegreesToRadians(view.Yaw)) * Matrix4x4.CreateRotationX(float.DegreesToRadians(view.Pitch));
            AddBoxFrame();
        }
        else scale = Math.Min(width / box.X, height / box.Y) * view.Zoom;

        for (int i = 0; i < scene.Position.Length; i++)
        {
            float shrink = scene.Unused[i] ? view.UnusedSize : 1;
            if (shrink <= 0) continue;
            float r = scene.Radius[i] * BallScale * shrink;
            var color = scene.Color[i] * (scene.Unused[i] ? 0.35f : 1);
            foreach (var at in Copies(scene.Offset(centre, scene.Position[i]), r)) Add(at, default, r, color);
        }
        foreach (var (atom, toPartner) in scene.Bonds)
        {
            var place = scene.Offset(centre, scene.Position[atom]);
            if (scene.Is3D && scene.Offset(default, place + toPartner) != place + toPartner) continue; // the partner is drawn at the opposite side of the box
            foreach (var at in Copies(place, StickRadius)) Add(at, toPartner / 2, StickRadius, Vector3.Lerp(scene.Color[atom], Colors.Neutral, 0.25f));
        }
        return scale;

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

        void Add(Vector3 at, Vector3 along, float r, Vector3 color)
        {
            var a = Vector3.Transform(at, turn);
            var b = Vector3.Transform(at + along, turn);
            float nearA = 1, nearB = 1;
            if (distance > 0)
            {
                if (a.Z > distance * 0.9f || b.Z > distance * 0.9f) return; // behind the camera
                (nearA, nearB) = (distance / (distance - a.Z), distance / (distance - b.Z));
            }
            float x = width / 2f + a.X * scale * nearA, y = middle - a.Y * scale * nearA;
            var shape = new Shape { X = x, Y = y, Z = a.Z, R = r * scale * nearA, Thickness = r, Color = color, IsStick = along != default };
            if (shape.IsStick) (shape.Dx, shape.Dy, shape.Dz) = (width / 2f + b.X * scale * nearB - x, middle - b.Y * scale * nearB - y, b.Z - a.Z);
            float right = Math.Max(x, x + shape.Dx) + shape.R, left = Math.Min(x, x + shape.Dx) - shape.R;
            if (right >= 0 && left <= width) shapes.Add(shape);
        }

        void AddBoxFrame()
        {
            for (int corner = 0; corner < 8; corner++)
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((corner >> axis & 1) != 0) continue;
                    var from = new Vector3((corner & 1) - 0.5f, (corner >> 1 & 1) - 0.5f, (corner >> 2 & 1) - 0.5f) * box;
                    var along = new Vector3(axis == 0 ? box.X : 0, axis == 1 ? box.Y : 0, axis == 2 ? box.Z : 0);
                    const int parts = 16; // short pieces follow the perspective better
                    for (int k = 0; k < parts; k++) Add(from + along * k / parts, along / parts, 0.0012f * box.Length(), FrameColor);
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

    void DrawBand(Image image, Shape[] list, List<int> mine, int firstRow, int endRow, int width, int height, int margin, float scale, float reach)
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
        for (int row = firstRow; row < endRow; row++)
        {
            for (int x = 0; x < width; x++) line[x / Fine] += Shade(x, row);
            if (row % Fine != Fine - 1) continue;
            int o = row / Fine * image.Width * 3;
            foreach (ref var c in line.AsSpan())
            {
                c /= Fine * Fine;
                image.Pixels[o++] = Gamma[(int)(Math.Clamp(c.X, 0, 1) * 4096)];
                image.Pixels[o++] = Gamma[(int)(Math.Clamp(c.Y, 0, 1) * 4096)];
                image.Pixels[o++] = Gamma[(int)(Math.Clamp(c.Z, 0, 1) * 4096)];
                c = default;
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
            int p = (y - top) * width + x;
            float z = depth[p];
            if (z == float.NegativeInfinity) return behind;
            float a = nx[p], b = ny[p], c = MathF.Sqrt(Math.Max(0, 1 - a * a - b * b));
            float open = 1 - Occlusion(x, y, p, z);
            float direct = Math.Max(0, a * Light.X + b * Light.Y + c * Light.Z), shine = Math.Max(0, a * Halfway.X + b * Halfway.Y + c * Halfway.Z);
            shine *= shine; shine *= shine; shine *= shine; shine *= shine; shine *= shine; // power 32
            float edge = 0.45f + 0.55f * Math.Min(1, c * 2);
            var color = list[shape[p]].Color * ((0.22f + 0.95f * direct) * open * edge) + new Vector3(0.10f * shine * open * list[shape[p]].Color.Length());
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
