using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ChemLab;

/// <summary>Vector operations for which .NET has no portable form that is also fast. Processors without AVX2 get the same results, slower.</summary>
internal static unsafe class Simd
{
    static readonly int* PackTable = BuildPackTable();

    /// <summary>Moves the lanes selected by the bit mask to the front. The remaining lanes are undefined.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> Pack(Vector256<int> v, uint mask) => Permute(v, Vector256.Load(PackTable + mask * 8));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> Permute(Vector256<int> v, Vector256<int> lanes) => Avx2.IsSupported ? Avx2.PermuteVar8x32(v, lanes) : Vector256.Shuffle(v, lanes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Gather(float* source, Vector256<int> index) => Avx2.IsSupported
        ? Avx2.GatherVector256(source, index, 4)
        : Vector256.Create(source[index[0]], source[index[1]], source[index[2]], source[index[3]], source[index[4]], source[index[5]], source[index[6]], source[index[7]]);

    /// <summary>
    /// Turns the rows (x y z w) of atoms 0|4, 1|5, 2|6, 3|7 into the columns x, y, z, w of atoms 0 to 7. Applied twice it changes nothing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose(ref Vector256<int> a, ref Vector256<int> b, ref Vector256<int> c, ref Vector256<int> d)
    {
        var (ab, cd) = (Low(a, b), Low(c, d));
        var (abHigh, cdHigh) = (High(a, b), High(c, d));
        a = Low(ab.AsInt64(), cd.AsInt64()).AsInt32();
        b = High(ab.AsInt64(), cd.AsInt64()).AsInt32();
        c = Low(abHigh.AsInt64(), cdHigh.AsInt64()).AsInt32();
        d = High(abHigh.AsInt64(), cdHigh.AsInt64()).AsInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<int> Low(Vector256<int> a, Vector256<int> b) => Avx2.IsSupported ? Avx2.UnpackLow(a, b)
        : Vector256.Create(a[0], b[0], a[1], b[1], a[4], b[4], a[5], b[5]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<int> High(Vector256<int> a, Vector256<int> b) => Avx2.IsSupported ? Avx2.UnpackHigh(a, b)
        : Vector256.Create(a[2], b[2], a[3], b[3], a[6], b[6], a[7], b[7]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<long> Low(Vector256<long> a, Vector256<long> b) => Avx2.IsSupported ? Avx2.UnpackLow(a, b) : Vector256.Create(a[0], b[0], a[2], b[2]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<long> High(Vector256<long> a, Vector256<long> b) => Avx2.IsSupported ? Avx2.UnpackHigh(a, b) : Vector256.Create(a[1], b[1], a[3], b[3]);

    static int* BuildPackTable()
    {
        var table = new Buffer<int>(256 * 8);
        GC.SuppressFinalize(table); // lives as long as the program
        for (int mask = 0; mask < 256; mask++)
            for (int bit = 0, at = 0; bit < 8; bit++)
                if ((mask >> bit & 1) != 0) table.Pointer[mask * 8 + at++] = bit;
        return table.Pointer;
    }
}
