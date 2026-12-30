using System.Numerics;
using System.Runtime.Intrinsics;

namespace ChemLab;

/// <summary>
/// Neighbour search. Atoms are sorted into grid cells and each atom gets a list of all atoms within its interaction range
/// plus a margin (the "skin"). The lists stay valid until some atom has moved half the skin.
/// </summary>
public sealed unsafe partial class Engine
{
    const float DefaultSkin = 1, SmallestSkin = 0.2f; // the optimum is broad, see 'chemlab bench --set physics.skin=...'
    const int BlockSize = 4 * ChunkSize;
    const int CellsPerRangeX = 3; // cells are finer along x: rows are contiguous in memory, so this narrows the search for free

    float skin;
    float* listRangeSquared;      // [element a * tableStride + element b]
    float longestListRange;
    bool uniformRange;            // the same for all pairs of elements
    int cellsX, cellsY, cellsZ, reachX;
    int[] cellStart = [];
    int* cellOf, order, newIndexOf, byBand;
    int bandCount, blockCount;    // see SortByCell
    int[] bandStart = [], blockBandStart = [];
    bool sortByReference;
    int* listStart, listCount;    // per atom, into the chunk's list
    Buffer<int>[] lists = [];
    Action<int> cellJob = null!, scatterJob = null!, bandJob = null!, permuteJob = null!, listJob = null!;

    public long RebuildCount { get; private set; }
    /// <summary>Average number of listed neighbours per atom.</summary>
    public double NeighboursPerAtom { get { double sum = 0; for (int i = 0; i < AtomCount; i++) sum += listCount[i]; return sum / AtomCount; } }

    void InitNeighbours()
    {
        int kinds = Rules.Elements.Length;
        listRangeSquared = Allocate<float>(kinds * tableStride);
        float longest = 0, smallestSide = boxSize.Take(Dimensions).Min();
        foreach (var (a, b) in Pairs()) longest = Math.Max(longest, InteractionRange(a, b));
        skin = Recipe.Physics.Skin ?? Math.Clamp(smallestSide / 2 - longest, SmallestSkin, DefaultSkin);
        longestListRange = longest + skin;
        if (smallestSide < 2 * longestListRange) throw new RecipeException($"the box is too small: every side must be at least {2 * longestListRange:0.##} for this interaction range");
        foreach (var (a, b) in Pairs()) listRangeSquared[a * tableStride + b] = MathF.Pow(InteractionRange(a, b) + skin, 2);
        uniformRange = Pairs().All(p => InteractionRange(p.a, p.b) == longest);

        IEnumerable<(int a, int b)> Pairs() => Enumerable.Range(0, kinds * kinds).Select(k => (k / kinds, k % kinds));

        // Never more cells than atoms, or empty space would cost more than the atoms.
        double cellVolume = 1;
        for (int d = 0; d < Dimensions; d++) cellVolume *= longestListRange;
        double boxVolume = (double)boxSize[0] * boxSize[1] * boxSize[2];
        double widen = Math.Max(1, Math.Pow(boxVolume / cellVolume / Math.Max(64, AtomCount), 1.0 / Dimensions));
        double cell = longestListRange * widen;
        cellsX = Math.Max(1, (int)(boxSize[0] / cell * CellsPerRangeX));
        cellsY = Math.Max(1, (int)(boxSize[1] / cell));
        cellsZ = is3D ? Math.Max(1, (int)(boxSize[2] / cell)) : 1;
        reachX = (int)Math.Ceiling(longestListRange / (boxSize[0] / cellsX));

        cellStart = new int[cellsX * cellsY * cellsZ + 1];
        cellOf = Allocate<int>(AtomCount);
        byBand = Allocate<int>(AtomCount);
        order = Allocate<int>(AtomCount);
        newIndexOf = Allocate<int>(AtomCount);
        listStart = Allocate<int>(AtomCount);
        listCount = Allocate<int>(AtomCount);
        lists = new Buffer<int>[chunkCount];
        for (int c = 0; c < chunkCount; c++) lists[c] = new Buffer<int>(ChunkSize * 16);
        blockCount = (AtomCount + BlockSize - 1) / BlockSize;
        bandCount = Math.Min(Math.Clamp(AtomCount / 512, 1, 256), cellStart.Length - 1);
        bandStart = new int[bandCount + 1];
        blockBandStart = new int[blockCount * bandCount];
        (cellJob, scatterJob, bandJob, permuteJob, listJob) = (AssignCells, ScatterToBands, SortBand, Permute, BuildLists);
    }

    /// <summary>The distance up to which unbonded atoms of these elements can affect each other.</summary>
    float InteractionRange(int elementA, int elementB)
    {
        int pair = elementA * tableStride + elementB;
        float range = Recipe.Physics.Repulsion > 0 ? 1 : 0;
        if (attractionStrength[pair] != 0) range = Math.Max(range, 1 + 1 / attractionInverseRange[pair]);
        return CanReactUnbonded(elementA, elementB) ? Math.Max(range, Recipe.Reactions.Radius) : range;
    }

    void DisposeNeighbours()
    {
        foreach (var l in lists) l.Dispose();
    }

    static int CellIndex(int position, int cells) => (int)((ulong)(uint)position * (uint)cells >> 32);
    int Cell(int x, int y, int z) => CellIndex(x, cellsX) + cellsX * (CellIndex(y, cellsY) + cellsY * CellIndex(z, cellsZ));

    (int from, int to) Range(int chunk) => (chunk * ChunkSize, Math.Min(AtomCount, (chunk + 1) * ChunkSize));

    /// <summary>Sorts the atoms by cell and builds fresh neighbour lists.</summary>
    void Rebuild()
    {
        SortByCell(byReference: false);
        workers.Run(chunkCount, permuteJob);
        (atoms, spare) = (spare, atoms);
        workers.Run(chunkCount, listJob);
        indexOfId = null;
        RebuildCount++;
    }

    /// <summary>Restores the lists of a snapshot, whose atoms are already sorted by their reference positions.</summary>
    void RebuildFromReference()
    {
        SortByCell(byReference: true);
        workers.Run(chunkCount, listJob);
        for (int i = 0; i < AtomCount; i++) // can only happen if the recipe was given a smaller skin since
        {
            int* p = atoms.Position + 4 * i;
            var moved = new Vector3((p[0] - refX[i]) * scaleX, (p[1] - refY[i]) * scaleY, (p[2] - refZ[i]) * scaleZ);
            if (moved.LengthSquared() <= skin * skin / 4) continue;
            Rebuild();
            return;
        }
    }

    /// <summary>
    /// Fills order, newIndexOf and cellStart. A stable counting sort in two passes that can both run in parallel: blocks of
    /// atoms are first distributed over bands (ranges of cells), then every band is sorted on its own.
    /// </summary>
    void SortByCell(bool byReference)
    {
        sortByReference = byReference;
        workers.Run(blockCount, cellJob);
        int sum = 0;
        for (int band = 0; band < bandCount; band++)
        {
            bandStart[band] = sum;
            for (int block = 0; block < blockCount; block++)
            {
                ref int entry = ref blockBandStart[block * bandCount + band];
                (entry, sum) = (sum, sum + entry);
            }
        }
        bandStart[bandCount] = sum;
        workers.Run(blockCount, scatterJob);
        workers.Run(bandCount, bandJob);
        cellStart[^1] = AtomCount;
    }

    int Band(int cell) => (int)((long)cell * bandCount / (cellStart.Length - 1));

    void AssignCells(int block)
    {
        var counts = blockBandStart.AsSpan(block * bandCount, bandCount);
        counts.Clear();
        for (int i = block * BlockSize; i < Math.Min(AtomCount, (block + 1) * BlockSize); i++)
        {
            int* p = atoms.Position + 4 * i;
            cellOf[i] = sortByReference ? Cell(refX[i], refY[i], refZ[i]) : Cell(p[0], p[1], p[2]);
            counts[Band(cellOf[i])]++;
        }
    }

    void ScatterToBands(int block)
    {
        var next = blockBandStart.AsSpan(block * bandCount, bandCount);
        for (int i = block * BlockSize; i < Math.Min(AtomCount, (block + 1) * BlockSize); i++) byBand[next[Band(cellOf[i])]++] = i;
    }

    void SortBand(int band)
    {
        // The cells c with Band(c) == band.
        long cells = cellStart.Length - 1;
        int first = (int)((band * cells + bandCount - 1) / bandCount), end = (int)(((band + 1) * cells + bandCount - 1) / bandCount);
        int from = bandStart[band], to = bandStart[band + 1];
        var start = cellStart.AsSpan(first, end - first);
        start.Clear();
        for (int k = from; k < to; k++) start[cellOf[byBand[k]] - first]++;
        int sum = from;
        for (int c = 0; c < start.Length; c++) (start[c], sum) = (sum, sum + start[c]);
        for (int k = from; k < to; k++)
        {
            int i = byBand[k], at = start[cellOf[i] - first]++;
            order[at] = i;
            newIndexOf[i] = at;
        }
        for (int c = start.Length - 1; c > 0; c--) start[c] = start[c - 1];
        if (start.Length > 0) start[0] = from;
    }

    void Permute(int chunk)
    {
        var (from, to) = Range(chunk);
        for (int i = from; i < to; i++)
        {
            int old = order[i];
            var position = Vector128.Load(atoms.Position + 4 * old);
            position.Store(spare.Position + 4 * i);
            refX[i] = position[0];
            refY[i] = position[1];
            refZ[i] = position[2];
            spare.Vx[i] = atoms.Vx[old];
            spare.Vy[i] = atoms.Vy[old];
            spare.Vz[i] = atoms.Vz[old];
            spare.Species[i] = atoms.Species[old];
            spare.Element[i] = atoms.Element[old];
            spare.Id[i] = atoms.Id[old];
            int bonds = spare.BondCount[i] = atoms.BondCount[old];
            for (int k = 0; k < bonds; k++) spare.Bonds[i * MaxBonds + k] = newIndexOf[atoms.Bonds[old * MaxBonds + k]];
        }
    }

    void BuildLists(int chunk)
    {
        if (is3D) BuildLists<Yes>(chunk); else BuildLists<No>(chunk);
    }

    void BuildLists<T3D>(int chunk) where T3D : ISwitch
    {
        var (from, to) = Range(chunk);
        var buffer = lists[chunk];
        int* list = buffer.Pointer;
        int used = 0;
        bool oneRange = uniformRange;
        var (sx, sy, sz) = (Vector256.Create(scaleX), Vector256.Create(scaleY), Vector256.Create(scaleZ));
        var ascending = Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7);
        fixed (int* cells = cellStart)
        {
            for (int i = from; i < to; i++)
            {
                int start = used;
                var (xi, yi, zi) = (Vector256.Create(refX[i]), Vector256.Create(refY[i]), Vector256.Create(refZ[i]));
                float* rangeRow = listRangeSquared + atoms.Element[i] * tableStride;
                var range = Vector256.Create(rangeRow[0]);
                var (x0, x1) = Reach(CellIndex(refX[i], cellsX), reachX, cellsX);
                var (y0, y1) = Reach(CellIndex(refY[i], cellsY), 1, cellsY);
                var (z0, z1) = T3D.On ? Reach(CellIndex(refZ[i], cellsZ), 1, cellsZ) : (0, 0);
                for (int z = z0; z <= z1; z++)
                    for (int y = y0; y <= y1; y++)
                    {
                        int* row = cells + cellsX * (Wrap(y, cellsY) + cellsY * Wrap(z, cellsZ));
                        // Where the row crosses the edge of the box, it continues in a second stretch of memory.
                        int k = row[Math.Max(x0, 0)], end = row[Math.Min(x1, cellsX - 1) + 1], k2 = 0, end2 = 0;
                        if (x0 < 0) (k2, end2) = (row[x0 + cellsX], row[cellsX]);
                        else if (x1 >= cellsX) (k2, end2) = (row[0], row[x1 - cellsX + 1]);
                        int needed = used + (end - k) + (end2 - k2) + 24; // room for full vectors at the end
                        if (needed > buffer.Length)
                        {
                            buffer.Grow(needed, used);
                            list = buffer.Pointer;
                        }
                        while (true)
                        {
                            for (; k < end; k += 8)
                            {
                                var dx = Vector256.ConvertToSingle(xi - Vector256.Load(refX + k)) * sx;
                                var dy = Vector256.ConvertToSingle(yi - Vector256.Load(refY + k)) * sy;
                                var r2 = dx * dx + dy * dy;
                                if (T3D.On)
                                {
                                    var dz = Vector256.ConvertToSingle(zi - Vector256.Load(refZ + k)) * sz;
                                    r2 += dz * dz;
                                }
                                if (!oneRange) range = Lookup(rangeRow, Vector256.Load(atoms.Element + k));
                                uint hits = (Vector256.LessThan(r2, range) & Vector256.GreaterThan(r2, Vector256<float>.Zero)).ExtractMostSignificantBits();
                                hits &= 0xffu >> Math.Max(0, 8 - (end - k));
                                Simd.Pack(Vector256.Create(k) + ascending, hits).Store(list + used);
                                used += BitOperations.PopCount(hits);
                            }
                            if (k2 >= end2) break;
                            (k, end, end2) = (k2, end2, 0);
                        }
                    }
                listStart[i] = start;
                listCount[i] = used - start;
                // Fill up to a full vector with the atom itself, which the force kernel ignores.
                Vector256.Create(i).Store(list + used);
                used = start + (used - start + 7 & ~7);
            }
        }
    }

    static int Wrap(int c, int cells) => c < 0 ? c + cells : c >= cells ? c - cells : c;

    /// <summary>Cells to visit along one axis, each exactly once even in a small box.</summary>
    static (int, int) Reach(int c, int reach, int cells) => cells > 2 * reach ? (c - reach, c + reach) : (0, cells - 1);
}
