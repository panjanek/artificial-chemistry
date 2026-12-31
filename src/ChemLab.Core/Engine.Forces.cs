using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace ChemLab;

/// <summary>
/// Forces and motion, eight values at a time.
/// <list type="bullet">
/// <item>repulsion: a soft spring between atoms closer than one diameter</item>
/// <item>attraction: a smooth well that starts at contact and ends at 1 + range (after Cooke, Kremer and Deserno, 2005)</item>
/// <item>bonds: springs; stiffness: a spring that pushes the two neighbours of an atom with two bonds apart</item>
/// <item>friction and random kicks that keep the temperature (Langevin dynamics)</item>
/// </list>
/// </summary>
public sealed unsafe partial class Engine
{
    enum MoveMode { Dynamics, Settle, ForcesOnly }

    interface ISwitch { static abstract bool On { get; } }
    readonly struct Yes : ISwitch { public static bool On => true; }
    readonly struct No : ISwitch { public static bool On => false; }

    const int SoftFlag = int.MinValue, ElementBits = 63; // parts of the tag

    int tableStride;                                   // row length of the element tables: at least one vector
    float* attractionStrength, attractionInverseRange; // [element a * tableStride + element b]
    float[] chunkReach = [];                           // furthest any atom of the chunk is from its reference position, squared
    (float strength, float rest)[] stiffnessOf = [];   // of the atom in the middle, by element
    bool anyStiff;
    MoveMode mode;
    uint noiseKeyA, noiseKeyB;
    float keepVelocity, kick;
    float* keepOf, kickOf; // the same for each element, for atoms that are not loose
    bool ownFriction;
    delegate*<Engine, int, int, void> pairKernel;
    Action<int> moveJob = null!;

    void InitForces()
    {
        int kinds = Rules.Elements.Length;
        tableStride = Math.Max(8, kinds);
        attractionStrength = Allocate<float>(kinds * tableStride);
        attractionInverseRange = Allocate<float>(kinds * tableStride);
        foreach (var a in Recipe.Attraction)
        {
            int i = Array.IndexOf(Rules.Elements, a.Between[0]), j = Array.IndexOf(Rules.Elements, a.Between[1]);
            attractionStrength[i * tableStride + j] = attractionStrength[j * tableStride + i] = a.Strength;
            attractionInverseRange[i * tableStride + j] = attractionInverseRange[j * tableStride + i] = 1 / a.Range;
        }
        chunkReach = new float[chunkCount];
        (keepVelocity, kick) = Drag(Recipe.Physics.Friction);
        keepOf = Allocate<float>(tableStride);
        kickOf = Allocate<float>(tableStride);
        ownFriction = Recipe.Elements.Values.Any(e => e.Friction is not null);
        foreach (var (k, e) in Recipe.Elements.Values.Index()) (keepOf[k], kickOf[k]) = Drag(e.Friction ?? Recipe.Physics.Friction);
        moveJob = MoveChunk;
        stiffnessOf = [.. Recipe.Elements.Values.Select(e => (e.Stiffness ?? Recipe.Physics.Stiffness, 2 * Recipe.Physics.BondLength * (e.Tension ?? Recipe.Physics.Tension)))];
        anyStiff = stiffnessOf.Any(s => s.strength > 0);

        // One specialised copy of the kernel per combination, so that unused features cost nothing.
        bool attract = Recipe.Attraction.Any(a => a.Strength != 0), soft = Recipe.Physics.FreeRepulsion != 1 || attract && Recipe.Physics.FreeAttraction != 1;
        pairKernel = (is3D, attract, soft) switch
        {
            (false, false, false) => &PairForces<No, No, No>,
            (false, false, true) => &PairForces<No, No, Yes>,
            (false, true, false) => &PairForces<No, Yes, No>,
            (false, true, true) => &PairForces<No, Yes, Yes>,
            (true, false, false) => &PairForces<Yes, No, No>,
            (true, false, true) => &PairForces<Yes, No, Yes>,
            (true, true, false) => &PairForces<Yes, Yes, No>,
            (true, true, true) => &PairForces<Yes, Yes, Yes>,
        };
    }

    void Move(MoveMode how)
    {
        mode = how;
        ulong key = Noise.Key(Recipe.Seed, Step, 3);
        (noiseKeyA, noiseKeyB) = ((uint)key, (uint)(key >> 32));
        workers.Run(chunkCount, moveJob);
        if (how == MoveMode.ForcesOnly) return;
        int* old = atoms.Position;
        atoms.Position = spare.Position;
        spare.Position = old;
        float reach = 0;
        foreach (float r in chunkReach) reach = Math.Max(reach, r);
        if (reach > skin * skin / 4) Rebuild();
    }

    /// <summary>Lets overlapping atoms slide apart without heating the system.</summary>
    void Settle(int steps)
    {
        for (int i = 0; i < steps; i++) Move(MoveMode.Settle);
    }

    void MoveChunk(int chunk)
    {
        var (from, to) = Range(chunk);
        pairKernel(this, from, to);
        if (Recipe.Physics.BondStrength > 0 || anyStiff) BondForces(from, to);
        if (mode == MoveMode.ForcesOnly) return;
        chunkReach[chunk] = is3D ? Integrate<Yes>(from, to) : Integrate<No>(from, to);
    }

    /// <summary>Values from one row of an element table.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector256<float> Lookup(float* row, Vector256<int> element) => tableStride == 8
        ? Simd.Permute(Vector256.Load((int*)row), element).AsSingle()
        : Simd.Gather(row, element);

    static void PairForces<T3D, TAttract, TSoft>(Engine e, int from, int to) where T3D : ISwitch where TAttract : ISwitch where TSoft : ISwitch
    {
        int* p = e.atoms.Position;
        int* list = e.lists[from / ChunkSize].Pointer;
        var one = Vector256<float>.One;
        var zero = Vector256<float>.Zero;
        var (sx, sy, sz) = (Vector256.Create(e.scaleX), Vector256.Create(e.scaleY), Vector256.Create(e.scaleZ));
        var repulsion = Vector256.Create(e.Recipe.Physics.Repulsion);
        var softRepulsion = Vector256.Create(e.Recipe.Physics.Repulsion * e.Recipe.Physics.FreeRepulsion);
        var softAttraction = Vector256.Create(e.Recipe.Physics.FreeAttraction);

        for (int i = from; i < to; i++)
        {
            var (xi, yi, zi) = (Vector256.Create(p[4 * i]), Vector256.Create(p[4 * i + 1]), Vector256.Create(p[4 * i + 2]));
            var tagI = Vector256.Create(p[4 * i + 3]);
            var (sumX, sumY, sumZ) = (zero, zero, zero);
            float* strengthRow = e.attractionStrength + e.atoms.Element[i] * e.tableStride, inverseRangeRow = e.attractionInverseRange + e.atoms.Element[i] * e.tableStride;
            int* k = list + e.listStart[i], end = k + e.listCount[i];
            for (; k < end; k += 8)
            {
                LoadNeighbours(p, k, out var x, out var y, out var z, out var tag);
                var dx = Vector256.ConvertToSingle(xi - x) * sx;
                var dy = Vector256.ConvertToSingle(yi - y) * sy;
                var dz = zero;
                var r2 = dx * dx + dy * dy;
                if (T3D.On)
                {
                    dz = Vector256.ConvertToSingle(zi - z) * sz;
                    r2 += dz * dz;
                }
                var real = Vector256.GreaterThan(r2, zero); // false for the padding
                var r = Vector256.Sqrt(r2);
                var inverse = one / r;
                var strength = repulsion;
                if (TSoft.On) strength = Vector256.ConditionalSelect(((tag | tagI) >> 31).AsSingle(), softRepulsion, repulsion);
                // The force is divided by the distance, so that it scales the offset vector.
                var push = strength * (inverse - one) & Vector256.LessThan(r2, one) & real;
                if (TAttract.On)
                {
                    // u runs from 0 at contact to 1 at the end of the well; the force is strength * pi / (2 range) * sin(pi u).
                    var element = tag & Vector256.Create(ElementBits);
                    var inverseRange = e.Lookup(inverseRangeRow, element);
                    var u = (r - one) * inverseRange;
                    var q = u * (one - u);
                    var sine = q * (Vector256.Create(MathF.PI) + q * (Vector256.Create(MathF.PI) + q * Vector256.Create(1.1681469f)));
                    var pull = Vector256.Create(MathF.PI / 2) * e.Lookup(strengthRow, element) * inverseRange * sine * inverse;
                    if (TSoft.On) pull *= Vector256.ConditionalSelect(((tag | tagI) >> 31).AsSingle(), softAttraction, one);
                    push -= pull & Vector256.GreaterThan(q, zero) & real;
                }
                sumX += dx * push;
                sumY += dy * push;
                if (T3D.On) sumZ += dz * push;
            }
            Vector128.Create(Vector256.Sum(sumX), Vector256.Sum(sumY), T3D.On ? Vector256.Sum(sumZ) : 0, 0).Store(e.force + 4 * i);
        }
    }

    /// <summary>Positions and tags of eight atoms.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void LoadNeighbours(int* p, int* index, out Vector256<int> x, out Vector256<int> y, out Vector256<int> z, out Vector256<int> tag)
    {
        x = Vector256.Create(Vector128.Load(p + 4L * index[0]), Vector128.Load(p + 4L * index[4]));
        y = Vector256.Create(Vector128.Load(p + 4L * index[1]), Vector128.Load(p + 4L * index[5]));
        z = Vector256.Create(Vector128.Load(p + 4L * index[2]), Vector128.Load(p + 4L * index[6]));
        tag = Vector256.Create(Vector128.Load(p + 4L * index[3]), Vector128.Load(p + 4L * index[7]));
        Simd.Transpose(ref x, ref y, ref z, ref tag);
    }

    void BondForces(int from, int to)
    {
        float bond = Recipe.Physics.BondStrength, length = Recipe.Physics.BondLength;
        int* p = atoms.Position;
        var scale = Vector128.Create(scaleX, scaleY, scaleZ, 0);
        for (int i = from; i < to; i++)
        {
            int count = atoms.BondCount[i];
            if (count == 0) continue;
            int* bonds = atoms.Bonds + i * MaxBonds;
            var at = Vector128.Load(p + 4 * i);
            var sum = Vector128.Load(force + 4 * i);
            for (int k = 0; k < count; k++)
            {
                int j = bonds[k];
                sum += Spring(at, Vector128.Load(p + 4 * j), scale, bond, length);
                if (anyStiff && atoms.BondCount[j] == 2 && stiffnessOf[atoms.Element[j]] is (> 0, _) and var (stiffness, straight))
                {
                    int* next = atoms.Bonds + j * MaxBonds;
                    sum += Spring(at, Vector128.Load(p + 4 * (next[0] == i ? next[1] : next[0])), scale, stiffness, straight);
                }
            }
            sum.Store(force + 4 * i);
        }
    }

    /// <summary>The pull on the first atom only; the other atom computes its own half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Spring(Vector128<int> at, Vector128<int> other, Vector128<float> scale, float strength, float rest)
    {
        var d = Vector128.ConvertToSingle(at - other) * scale;
        float r = MathF.Sqrt(Vector128.Dot(d, d)) + 1e-6f;
        return d * (strength * (rest - r) / r);
    }

    /// <summary>What friction leaves of a velocity in one step, and the size of the random kicks that keep the temperature.</summary>
    (float Keep, float Kick) Drag(float friction)
    {
        float keep = MathF.Exp(-friction * Recipe.Physics.Dt);
        return (keep, MathF.Sqrt(12 * Recipe.Physics.Temperature * (1 - keep * keep)) / 65536); // a uniform random number has a variance of 1/12
    }

    /// <returns>The largest squared distance of an atom from its reference position.</returns>
    float Integrate<T3D>(int from, int to) where T3D : ISwitch
    {
        var a = atoms;
        bool settle = mode == MoveMode.Settle;
        var (dt, usualKeep, usualKick) = (Vector256.Create(Recipe.Physics.Dt), Vector256.Create(keepVelocity), Vector256.Create(kick));
        var half = Vector256.Create(32767.5f);
        var (sx, sy, sz) = (Vector256.Create(scaleX), Vector256.Create(scaleY), Vector256.Create(scaleZ));
        var (tx, ty, tz) = (Vector256.Create(1 / scaleX), Vector256.Create(1 / scaleY), Vector256.Create(is3D ? 1 / scaleZ : 0));
        var (keyA, keyB) = (Vector256.Create(noiseKeyA), Vector256.Create(noiseKeyB));
        var furthest = Vector256<float>.Zero;
        for (int i = from; i < to; i += 8)
        {
            LoadColumns(a.Position + 4 * i, out var x, out var y, out var z, out var tag);
            LoadColumns((int*)force + 4 * i, out var fx, out var fy, out var fz, out _);
            Vector256<float> mx, my, mz = Vector256<float>.Zero;
            if (settle)
            {
                mx = Slide(fx);
                my = Slide(fy);
                if (T3D.On) mz = Slide(fz);
            }
            else
            {
                var (keep, amount) = (usualKeep, usualKick);
                if (ownFriction)
                {
                    var element = tag & Vector256.Create(ElementBits);
                    var loose = (tag >> 31).AsSingle();
                    keep = Vector256.ConditionalSelect(loose, keep, Lookup(keepOf, element));
                    amount = Vector256.ConditionalSelect(loose, amount, Lookup(kickOf, element));
                }
                var id = Vector256.Load((uint*)a.Id + i);
                var h = Scramble(id ^ keyA, keyB);
                var vx = keep * Vector256.Load(a.Vx + i) + dt * fx.AsSingle() + amount * (Vector256.ConvertToSingle((h & Vector256.Create(0xffffu)).AsInt32()) - half);
                var vy = keep * Vector256.Load(a.Vy + i) + dt * fy.AsSingle() + amount * (Vector256.ConvertToSingle((h >>> 16).AsInt32()) - half);
                vx.Store(a.Vx + i);
                vy.Store(a.Vy + i);
                (mx, my) = (vx * dt, vy * dt);
                if (T3D.On)
                {
                    h = Scramble(id ^ keyB, keyA);
                    var vz = keep * Vector256.Load(a.Vz + i) + dt * fz.AsSingle() + amount * (Vector256.ConvertToSingle((h >>> 16).AsInt32()) - half);
                    vz.Store(a.Vz + i);
                    mz = vz * dt;
                }
            }
            x += Vector256.ConvertToInt32Native(mx * tx);
            y += Vector256.ConvertToInt32Native(my * ty);
            var dx = Vector256.ConvertToSingle(x - Vector256.Load(refX + i)) * sx;
            var dy = Vector256.ConvertToSingle(y - Vector256.Load(refY + i)) * sy;
            var moved = dx * dx + dy * dy;
            if (T3D.On)
            {
                z += Vector256.ConvertToInt32Native(mz * tz);
                var dz = Vector256.ConvertToSingle(z - Vector256.Load(refZ + i)) * sz;
                moved += dz * dz;
            }
            StoreColumns(spare.Position + 4 * i, x, y, z, tag);
            if (to - i < 8) moved &= Vector256.LessThan(Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7), Vector256.Create(to - i)).AsSingle();
            furthest = Vector256.Max(furthest, moved);
        }
        float result = 0;
        for (int k = 0; k < 8; k++) result = Math.Max(result, furthest[k]);
        return result;

        static Vector256<float> Slide(Vector256<int> f) => Vector256.Min(Vector256.Max(f.AsSingle() * Vector256.Create(0.002f), Vector256.Create(-0.1f)), Vector256.Create(0.1f));
    }

    /// <summary>Reads eight rows of four values into four vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void LoadColumns(int* rows, out Vector256<int> a, out Vector256<int> b, out Vector256<int> c, out Vector256<int> d)
    {
        a = Vector256.Create(Vector128.Load(rows), Vector128.Load(rows + 16));
        b = Vector256.Create(Vector128.Load(rows + 4), Vector128.Load(rows + 20));
        c = Vector256.Create(Vector128.Load(rows + 8), Vector128.Load(rows + 24));
        d = Vector256.Create(Vector128.Load(rows + 12), Vector128.Load(rows + 28));
        Simd.Transpose(ref a, ref b, ref c, ref d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void StoreColumns(int* rows, Vector256<int> a, Vector256<int> b, Vector256<int> c, Vector256<int> d)
    {
        Simd.Transpose(ref a, ref b, ref c, ref d);
        a.GetLower().Store(rows);
        b.GetLower().Store(rows + 4);
        c.GetLower().Store(rows + 8);
        d.GetLower().Store(rows + 12);
        a.GetUpper().Store(rows + 16);
        b.GetUpper().Store(rows + 20);
        c.GetUpper().Store(rows + 24);
        d.GetUpper().Store(rows + 28);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<uint> Scramble(Vector256<uint> h, Vector256<uint> key)
    {
        h *= Vector256.Create(0x9E3779B1u);
        h ^= h >>> 15;
        h = (h ^ key) * Vector256.Create(0x85EBCA6Bu);
        h ^= h >>> 13;
        h *= Vector256.Create(0xC2B2AE35u);
        return h ^ h >>> 16;
    }

    /// <summary>For tests: the total force on every atom.</summary>
    internal System.Numerics.Vector3[] ComputeForces()
    {
        Move(MoveMode.ForcesOnly);
        var result = new System.Numerics.Vector3[AtomCount];
        for (int i = 0; i < AtomCount; i++) result[i] = new(force[4 * i], force[4 * i + 1], force[4 * i + 2]);
        return result;
    }
}
