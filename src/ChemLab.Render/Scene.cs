using System.Globalization;
using System.Numerics;

namespace ChemLab;

public enum ColorBy
{
    /// <summary>The colours of the recipe.</summary>
    Element,
    /// <summary>One colour per state, whatever the element.</summary>
    State,
    /// <summary>A different colour for every molecule.</summary>
    Molecule,
    /// <summary>The same colour for all molecules with the same structure.</summary>
    Species,
}

/// <summary>A copy of everything needed to draw one moment, so that the simulation can go on while it is being drawn.</summary>
public sealed class Scene
{
    public long Step { get; }
    public bool Is3D { get; }
    public Vector3 Box { get; }
    public string Caption { get; }
    /// <summary>The followed point, if any: the centre of the molecule that contains a certain atom.</summary>
    public Vector3? Target { get; }

    internal readonly Vector3[] Position;
    internal readonly float[] Radius;
    /// <summary>Linear light, not the usual gamma-corrected values.</summary>
    internal readonly Vector3[] Color;
    /// <summary>Unbonded atoms in the state in which their element starts, that is, unused material.</summary>
    internal readonly bool[] Unused;
    /// <summary>For every bond and direction: the atom, and the vector to its partner.</summary>
    internal readonly (int atom, Vector3 toPartner)[] Bonds;

    // Only for videos with smooth motion, see Motion:
    /// <summary>1 for atoms that are shown clearly, 0 for the faint background, between them while that changes. Null for simple pictures.</summary>
    internal readonly float[]? Solid;
    /// <summary>Atoms that stay when the scene is cut open.</summary>
    internal readonly bool[] Whole = [];
    /// <summary>For each atom, the middle of its molecule.</summary>
    internal readonly Vector3[] Middle = [];
    /// <summary>For each entry of <see cref="Bonds"/>: how much of its length there is (less than 1 while it forms or breaks), its thickness, and how much it glows: above 0 because it is new, below 0 because it breaks.</summary>
    internal readonly (float length, float thickness, float heat)[] Growth = [];
    internal readonly (int atom, Vector3 at, float strength, Vector3 color)[] Flashes = [];
    /// <summary>Atoms that are never drawn as loose ones in the background.</summary>
    internal bool[] Hidden { get; init; } = [];
    /// <summary>For each atom, its colour where it is shown clearly; <see cref="Color"/> is the one it has in the background.</summary>
    internal Vector3[] Clear { get; init; } = [];
    /// <summary>For each atom, the colour of the line around its molecule; black for none.</summary>
    internal Vector3[] Outline { get; init; } = [];
    /// <summary>
    /// For each atom of a cell or in it, the middle of this cell, which may have moved beyond the edges of the box. In 3D, a cell is cut open there.
    /// It makes it possible to draw each cell in one piece. Null if cells do not matter.
    /// </summary>
    internal Vector3?[]? CellMiddle { get; init; }
    internal IReadOnlyDictionary<int, Vector3>? MiddleByCell { get; init; }
    /// <summary>For each atom of a visible molecule outside of cells, the middle of this molecule, where it has moved to. It may also be beyond the edges of the box.</summary>
    internal Vector3?[]? LooseMiddle { get; init; }
    /// <summary>
    /// If the box has no edge: how far from their places atoms are still drawn that have to get to the other side of the box, and how visible each atom is
    /// meanwhile, from 0 to 1. They fade and come back instead of jumping.
    /// </summary>
    internal (Vector3[] aside, float[] presence)? Crossing { get; init; }
    internal Vector3? MiddleOfCell(int cell) => MiddleByCell is { } all && all.TryGetValue(cell, out var middle) ? middle : null;
    /// <summary>The insides of closed cells, the largest first, and the numbers of the cells.</summary>
    internal (Vector3[] line, int cell, Vector3 color)[] Areas { get; init; } = [];
    /// <summary>Light around cells that have just divided: the middle and the radius of the cell.</summary>
    internal (Vector3 at, float radius, Vector3 color)[] Halos { get; init; } = [];
    /// <summary>Spreading rings around bonds that form or break.</summary>
    internal (int atom, Vector3 at, float size, float strength, Vector3 color)[] Rings { get; init; } = [];

    /// <summary>The middle of the molecule that contains the atom with this permanent number.</summary>
    public Vector3 MiddleOf(int atom) => Middle[atom];

    internal Scene(long step, bool is3D, Vector3 box, string caption, Vector3[] position, Vector3[] middle, float[] radius, Vector3[] color,
        float[] solid, bool[] whole, (int, Vector3)[] bonds, (float, float, float)[] growth, (int, Vector3, float, Vector3)[] flashes)
    {
        (Step, Is3D, Box, Caption) = (step, is3D, box, caption);
        (Position, Middle, Radius, Color, Solid, Whole, Bonds, Growth, Flashes) = (position, middle, radius, color, solid, whole, bonds, growth, flashes);
        Unused = new bool[position.Length];
    }

    /// <param name="follow">Permanent number (<see cref="Engine.Id"/>) of an atom to follow.</param>
    public Scene(Engine engine, ColorBy colorBy = ColorBy.Element, int? follow = null)
    {
        int n = engine.AtomCount;
        var analysis = new MoleculeAnalysis(engine);
        var elements = engine.Recipe.Elements.Values.ToArray();
        (Step, Is3D, Box) = (engine.Step, engine.Dimensions == 3, new(engine.BoxSize[0], engine.BoxSize[1], engine.Dimensions == 3 ? engine.BoxSize[2] : 0));
        Caption = MakeCaption(engine, analysis);
        Position = new Vector3[n];
        Radius = new float[n];
        Color = new Vector3[n];
        Unused = new bool[n];
        var bonds = new List<(int, Vector3)>(2 * analysis.Bonds);
        var palette = elements.Select(e => Colors.FromHex(e.Color)).ToArray();
        var firstId = new int[n]; // lowest atom number in each molecule: a name that lasts while the molecule changes
        Array.Fill(firstId, int.MaxValue);
        for (int i = 0; i < n; i++) firstId[analysis.MoleculeOf[i]] = Math.Min(firstId[analysis.MoleculeOf[i]], engine.Id(i));

        for (int i = 0; i < n; i++)
        {
            var element = elements[engine.ElementOf(i)];
            Position[i] = engine.Position(i);
            Radius[i] = element.DrawSize / 2;
            bool bonded = engine.BondCount(i) > 0;
            Unused[i] = !bonded && engine.StateOf(i) == element.State;
            Color[i] = colorBy switch
            {
                ColorBy.State => Colors.Distinct(engine.StateOf(i)),
                ColorBy.Molecule when bonded => Colors.Distinct(firstId[analysis.MoleculeOf[i]]),
                ColorBy.Species when bonded => Colors.Distinct(Colors.Hash(analysis.NameOf(i))),
                ColorBy.Molecule or ColorBy.Species => Colors.Neutral,
                _ => palette[engine.ElementOf(i)],
            };
        }
        for (int i = 0; i < n; i++)
            for (int k = 0; k < engine.BondCount(i); k++) bonds.Add((i, Offset(Position[i], Position[engine.Bond(i, k)])));
        Bonds = [.. bonds];
        if (follow is { } id) Target = MoleculeCentre(engine, id);
    }

    /// <summary>The shortest vector from one point to another across the periodic box.</summary>
    public Vector3 Offset(Vector3 from, Vector3 to)
    {
        var d = to - from;
        return new(d.X - Box.X * MathF.Round(d.X / Box.X), d.Y - Box.Y * MathF.Round(d.Y / Box.Y), Is3D ? d.Z - Box.Z * MathF.Round(d.Z / Box.Z) : 0);
    }

    Vector3 MoleculeCentre(Engine engine, int id)
    {
        int first = Enumerable.Range(0, engine.AtomCount).First(i => engine.Id(i) == id);
        var place = new Dictionary<int, Vector3> { [first] = Position[first] }; // may leave the box: molecules can cross its edges
        var queue = new Queue<int>([first]);
        while (queue.TryDequeue(out int i))
            for (int k = 0; k < engine.BondCount(i); k++)
            {
                int j = engine.Bond(i, k);
                if (place.TryAdd(j, place[i] + Offset(Position[i], Position[j]))) queue.Enqueue(j);
            }
        return place.Values.Aggregate(Vector3.Zero, (a, b) => a + b) / place.Count;
    }

    internal static string MakeCaption(Engine engine, MoleculeAnalysis analysis)
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"step {engine.Step:#,0}");
        var top = analysis.MostCommon(1).FirstOrDefault();
        if (analysis.Molecules == 0) return text;
        if (top.count > 1 && top.name.Length <= 16 && !top.name.Contains('#')) return $"{text}  {top.name} x{top.count}";
        return $"{text}  {analysis.Molecules} molecule{(analysis.Molecules == 1 ? "" : "s")}, max {analysis.Largest}";
    }
}

public static class Colors
{
    public static readonly Vector3 Neutral = FromHex("#94a3b8");

    public static Vector3 FromHex(string hex)
    {
        int v = Convert.ToInt32(hex.TrimStart('#'), 16);
        return new(ToLinear(v >> 16), ToLinear(v >> 8 & 255), ToLinear(v & 255));
    }

    public static (byte, byte, byte) ToBytes(Vector3 light)
    {
        static byte Channel(float v) => (byte)Math.Round(255 * Math.Pow(Math.Clamp(v, 0, 1), 1 / 2.2));
        return (Channel(light.X), Channel(light.Y), Channel(light.Z));
    }

    static float ToLinear(int value) => MathF.Pow(value / 255f, 2.2f);

    /// <summary>The same hue with stronger colour: further from grey, and a little brighter. White and grey stay what they are.</summary>
    public static Vector3 Vivid(Vector3 light, float strength)
    {
        if (strength == 1) return light;
        float most = Math.Max(light.X, Math.Max(light.Y, light.Z)), least = Math.Min(light.X, Math.Min(light.Y, light.Z));
        if (most <= 0) return light;
        float purity = (most - least) / most, wanted = 1 - MathF.Pow(1 - purity, strength); // 0 for grey, 1 for a pure colour
        if (purity < 1e-4f) return light;
        float bright = most * (1 + 0.25f * (strength - 1) * purity);
        return Vector3.Max(Vector3.Zero, new Vector3(bright) - (new Vector3(most) - light) * (wanted / purity * bright / most));
    }

    public static int Hash(string text)
    {
        uint h = 2166136261;
        foreach (char c in text) h = (h ^ c) * 16777619;
        return (int)(h >> 1);
    }

    /// <summary>A colour of this hue in degrees that looks as bright as the others, as far as a screen can show it (OKLCH).</summary>
    public static Vector3 FromHue(float degrees, float brightness, float strength = 0.16f)
    {
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(degrees));
        for (; ; strength -= 0.005f)
        {
            float a = strength * cos, b = strength * sin;
            float l = MathF.Pow(brightness + 0.3963377774f * a + 0.2158037573f * b, 3), m = MathF.Pow(brightness - 0.1055613458f * a - 0.0638541728f * b, 3), s = MathF.Pow(brightness - 0.0894841775f * a - 1.2914855480f * b, 3);
            var light = new Vector3(4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s, -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s, -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
            if (strength <= 0 || Vector3.Min(light, Vector3.One - light) is { X: >= 0, Y: >= 0, Z: >= 0 }) return Vector3.Clamp(light, Vector3.Zero, Vector3.One);
        }
    }

    /// <summary>Neighbouring numbers get clearly different hues.</summary>
    public static Vector3 Distinct(int number)
    {
        double hue = number * 0.6180339887 % 1, light = 0.62 + 0.13 * ((number * 0.7548776662 % 1) - 0.5);
        double chroma = (1 - Math.Abs(2 * light - 1)) * 0.75;
        float Channel(double shift)
        {
            double k = (hue * 12 + shift) % 12;
            return ToLinear((int)(255 * (light - chroma / 2 * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)))));
        }
        return new(Channel(0), Channel(8), Channel(4));
    }
}
