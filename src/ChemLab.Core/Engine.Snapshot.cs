using System.IO.Compression;
using System.Text;

namespace ChemLab;

/// <summary>
/// Snapshots hold everything the future of a run depends on, including the sort order and the reference positions of the
/// neighbour lists. A run continued from a snapshot is therefore identical to one that was never interrupted.
/// </summary>
public sealed unsafe partial class Engine
{
    static ReadOnlySpan<byte> SnapshotHeader => "CHEMLAB2"u8;
    static ReadOnlySpan<byte> OldSnapshotHeader => "CHEMLAB1"u8; // without the family record

    public void Save(Stream stream)
    {
        stream.Write(SnapshotHeader);
        using var packed = new DeflateStream(stream, CompressionLevel.Fastest, leaveOpen: true);
        using var w = new BinaryWriter(packed, Encoding.UTF8);
        w.Write(AtomCount);
        w.Write(string.Join(",", Rules.Elements));
        w.Write(Step);
        w.Write(ReactionCount);
        w.Write(Fired.Length);
        foreach (long f in Fired) w.Write(f);
        foreach (var a in StoredArrays()) w.Write(a.Span);
        for (int i = 0; i < AtomCount; i++) w.Write((byte)ElementOf(i));
        for (int i = 0; i < AtomCount; i++) w.Write((byte)StateOf(i));
        for (int i = 0; i < AtomCount; i++)
        {
            w.Write((byte)BondCount(i));
            for (int k = 0; k < BondCount(i); k++) w.Write(Bond(i, k));
        }
        Family.Save(w);
    }

    public static Engine Load(Recipe recipe, Stream stream, int threads = 0)
    {
        var header = new byte[SnapshotHeader.Length];
        bool complete = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length;
        bool old = OldSnapshotHeader.SequenceEqual(header);
        if (!complete || !(old || SnapshotHeader.SequenceEqual(header)))
            throw new RecipeException("this is not a chemlab snapshot");
        using var unpacked = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
        using var r = new BinaryReader(unpacked, Encoding.UTF8);
        var e = new Engine(recipe, threads, r.ReadInt32());
        string elements = r.ReadString();
        if (elements != string.Join(",", e.Rules.Elements))
        {
            e.Dispose();
            throw new RecipeException($"the snapshot was made with the elements {elements}, the recipe has {string.Join(",", e.Rules.Elements)}");
        }
        e.Step = r.ReadInt64();
        e.ReactionCount = r.ReadInt64();
        var fired = new long[r.ReadInt32()];
        for (int i = 0; i < fired.Length; i++) fired[i] = r.ReadInt64();
        if (fired.Length == e.Fired.Length) e.Fired = fired; // otherwise the rules were changed: count afresh
        foreach (var a in e.StoredArrays()) r.BaseStream.ReadExactly(a.Span);
        for (int i = 0; i < e.AtomCount; i++) e.atoms.Element[i] = r.ReadByte();
        for (int i = 0; i < e.AtomCount; i++) e.atoms.Species[i] = e.atoms.Element[i] * e.Rules.StateCount + r.ReadByte() % e.Rules.StateCount;
        for (int i = 0; i < e.AtomCount; i++)
        {
            e.atoms.BondCount[i] = r.ReadByte();
            for (int k = 0; k < e.atoms.BondCount[i]; k++) e.atoms.Bonds[i * MaxBonds + k] = r.ReadInt32();
            e.RefreshTag(i);
        }
        e.Family = old ? new Family(e) : Family.Load(e, r);
        e.RebuildFromReference();
        return e;
    }

    /// <summary>The arrays that are written as they are. In 2D all z values are zero and take almost no space once compressed.</summary>
    Raw[] StoredArrays() =>
    [
        new(atoms.Position, 4 * AtomCount), new(refX, AtomCount), new(refY, AtomCount), new(refZ, AtomCount),
        new(atoms.Vx, AtomCount), new(atoms.Vy, AtomCount), new(atoms.Vz, AtomCount), new(atoms.Id, AtomCount),
    ];

    readonly struct Raw(void* start, int count)
    {
        readonly nint start = (nint)start;
        public Span<byte> Span => new((void*)start, count * 4);
    }
}
