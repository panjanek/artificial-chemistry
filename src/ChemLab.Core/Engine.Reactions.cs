using System.Numerics;
using System.Runtime.Intrinsics;

namespace ChemLab;

/// <summary>
/// Reactions. Every atom picks its favourite among all reactions open to it, by a random priority that both partners compute
/// identically. A reaction happens when both picked each other, so an atom reacts at most once per round and the outcome does
/// not depend on the order in which pairs are examined.
/// </summary>
public sealed unsafe partial class Engine
{
    int* favourite, favouriteEntry;   // chosen partner (-1 = none) and index of the rule entry
    byte[] pairMask = [], speciesMask = [];
    byte* unbondedRule;               // 1 if some rule applies to an unbonded pair of these species
    List<int>[] agreed = [];          // per chunk: atoms whose choice is mutual, listed once per pair
    List<(int atom, int entry)>[] single = [];
    Action<int> proposeJob = null!, agreeJob = null!;
    ulong pairKey, singleKey;
    float reactionRadiusSquared;

    void InitReactions()
    {
        favourite = Allocate<int>(AtomCount);
        favouriteEntry = Allocate<int>(AtomCount);
        (pairMask, speciesMask) = (Rules.PairMask, Rules.SpeciesMask);
        unbondedRule = Allocate<byte>(pairMask.Length);
        for (int k = 0; k < pairMask.Length; k++) unbondedRule[k] = (pairMask[k] & ~RuleSet.BondedBit) != 0 ? (byte)1 : (byte)0;
        agreed = new List<int>[chunkCount];
        single = new List<(int, int)>[chunkCount];
        for (int c = 0; c < chunkCount; c++) (agreed[c], single[c]) = ([], []);
        reactionRadiusSquared = Recipe.Reactions.Radius * Recipe.Reactions.Radius;
        (proposeJob, agreeJob) = (Propose, Agree);
        InitTriples();
    }

    bool CanReactUnbonded(int elementA, int elementB)
    {
        int n = Rules.StateCount, s = Rules.SpeciesCount;
        for (int a = elementA * n; a < (elementA + 1) * n; a++)
            for (int b = elementB * n; b < (elementB + 1) * n; b++)
            {
                if ((Rules.PairMask[a * s + b] & ~RuleSet.BondedBit) != 0) return true;
                if (Rules.HasTriples && ((Rules.TripleMask[a * s + b] | Rules.TripleMask[b * s + a]) & RuleSet.ApartBit) != 0) return true;
            }
        return false;
    }

    void React()
    {
        pairKey = Noise.Key(Recipe.Seed, Step, 4);
        singleKey = Noise.Key(Recipe.Seed, Step, 7);
        tripleKey = Noise.Key(Recipe.Seed, Step, 8);
        workers.Run(chunkCount, proposeJob);
        if (Rules.HasTriples) SettleOffers();
        workers.Run(chunkCount, agreeJob);
        for (int c = 0; c < chunkCount; c++)
        {
            foreach (int i in agreed[c])
            {
                int j = favourite[i];
                ref var rule = ref Rules.PairEntries[favouriteEntry[i]];
                // Entries are written for the atom with the lower id first.
                var (a, b) = atoms.Id[i] < atoms.Id[j] ? (i, j) : (j, i);
                bool bonded = AreBonded(a, b);
                if (Log is not null) Note(rule.Source, [a, b], [rule.NewA, rule.NewB], rule.BondAfter ? [(0, 1)] : []);
                atoms.Species[a] = rule.NewA;
                atoms.Species[b] = rule.NewB;
                if (rule.BondAfter && !bonded)
                {
                    Link(a, b);
                    Family.Joined(a, b);
                }
                else if (!rule.BondAfter && bonded)
                {
                    Unlink(a, b);
                    Family.Separated([a, b]);
                }
                RefreshTag(a);
                RefreshTag(b);
                Fired[rule.Source]++;
                ReactionCount++;
            }
        }
        if (Rules.HasTriples) ReactInTriples();
        for (int c = 0; c < chunkCount; c++)
        {
            foreach (var (i, entry) in single[c])
            {
                int j = favourite[i];
                if (j == InTriple || (j >= 0 && favourite[j] == i)) continue; // it has just reacted with others
                ref var rule = ref Rules.SingleEntries[entry];
                if (Log is not null) Note(rule.Source, [i], [rule.NewA], []);
                atoms.Species[i] = rule.NewA;
                RefreshTag(i);
                Fired[rule.Source]++;
                ReactionCount++;
            }
        }
    }

    /// <summary>Must be called before the reaction is carried out.</summary>
    void Note(int rule, int[] who, int[] species, (int, int)[] bondsAfter)
    {
        var before = new List<(int, int)>();
        for (int i = 0; i < who.Length; i++)
            for (int j = i + 1; j < who.Length; j++) if (AreBonded(who[i], who[j])) before.Add((i, j));
        Log!.Add(new(Step, rule, [.. who.Select((a, k) => (atoms.Id[a], atoms.Element[a], StateOf(a), species[k] % Rules.StateCount))], [.. before], bondsAfter));
    }

    void Propose(int chunk)
    {
        var (from, to) = Range(chunk);
        int* list = lists[chunk].Pointer;
        int species = Rules.SpeciesCount;
        single[chunk].Clear();
        bool triples = Rules.HasTriples;
        if (triples)
        {
            offers[chunk].Clear();
            for (int i = from; i < to; i++) highest[i] = 0;
        }
        for (int i = from; i < to; i++)
        {
            favourite[i] = -1;
            int si = atoms.Species[i];
            byte open = speciesMask[si];
            if (open == 0) continue;
            ulong best = 0;
            if ((open & (RuleSet.ApartBit | RuleSet.SharedBit | RuleSet.NearBit)) != 0)
            {
                int* k = list + listStart[i], end = k + listCount[i];
                int row = si * species;
                for (; k < end; k += 8)
                {
                    // Most pairs have no rule at all, so look that up before measuring distances.
                    uint candidates = 0;
                    for (int b = 0; b < 8; b++) candidates |= (uint)unbondedRule[row + atoms.Species[k[b]]] << b;
                    if (candidates == 0) continue;
                    for (candidates &= WithinReactionRadius(i, k); candidates != 0; candidates &= candidates - 1)
                    {
                        int j = k[BitOperations.TrailingZeroCount(candidates)];
                        if (AreBonded(i, j)) continue;
                        int mask = pairMask[row + atoms.Species[j]];
                        if ((mask & RuleSet.ApartBit) != 0) Consider(i, j, Relation.Apart, ref best);
                        if ((mask & (RuleSet.SharedBit | RuleSet.NearBit)) == 0) continue;
                        bool shared = ShareNeighbour(i, j);
                        if ((mask & RuleSet.SharedBit) != 0 && shared) Consider(i, j, Relation.SharedNeighbour, ref best);
                        if ((mask & RuleSet.NearBit) != 0 && (shared || ThreeBondsApart(i, j))) Consider(i, j, Relation.Near, ref best);
                    }
                }
            }
            if ((open & RuleSet.BondedBit) != 0)
                for (int k = 0; k < atoms.BondCount[i]; k++) Consider(i, atoms.Bonds[i * MaxBonds + k], Relation.Bonded, ref best);
            if (triples)
            {
                if ((open & RuleSet.MiddleBit) != 0) ConsiderTriples(i, chunk, ref best);
                highest[i] = best;
            }
            if ((open & RuleSet.SingleBit) != 0)
                for (int q = Rules.SingleStart[si]; q < Rules.SingleStart[si + 1]; q++)
                    if (Noise.Pair(singleKey, (uint)atoms.Id[i], (uint)q) >> 32 < Rules.SingleEntries[q].Threshold) { single[chunk].Add((i, q)); break; }
        }
    }

    /// <summary>One bit for each of the eight listed neighbours, set if it is close enough to react. Padding is never close.</summary>
    uint WithinReactionRadius(int i, int* neighbours)
    {
        int* p = atoms.Position;
        LoadNeighbours(p, neighbours, out var x, out var y, out var z, out _);
        var dx = Vector256.ConvertToSingle(Vector256.Create(p[4 * i]) - x) * Vector256.Create(scaleX);
        var dy = Vector256.ConvertToSingle(Vector256.Create(p[4 * i + 1]) - y) * Vector256.Create(scaleY);
        var dz = Vector256.ConvertToSingle(Vector256.Create(p[4 * i + 2]) - z) * Vector256.Create(scaleZ);
        var r2 = dx * dx + dy * dy + dz * dz;
        return (Vector256.LessThan(r2, Vector256.Create(reactionRadiusSquared)) & Vector256.GreaterThan(r2, Vector256<float>.Zero)).ExtractMostSignificantBits();
    }

    void Consider(int i, int j, Relation relation, ref ulong best)
    {
        var (a, b) = atoms.Id[i] < atoms.Id[j] ? (i, j) : (j, i);
        int s = Rules.SpeciesCount, key = ((int)relation * s + atoms.Species[a]) * s + atoms.Species[b];
        for (int q = Rules.PairStart[key]; q < Rules.PairStart[key + 1]; q++)
        {
            ref var rule = ref Rules.PairEntries[q];
            if (rule.BondAfter && relation != Relation.Bonded && (atoms.BondCount[a] >= maxBonds[atoms.Element[a]] || atoms.BondCount[b] >= maxBonds[atoms.Element[b]])) continue;
            ulong chance = Noise.Pair(pairKey + (ulong)q * 0xD1342543DE82EF95, (uint)atoms.Id[a], (uint)atoms.Id[b]);
            if (chance >> 32 >= rule.Threshold || (rule.Far && AreNear(a, b))) continue;
            ulong priority = Noise.Mix(chance + 1) | 1;
            if (priority <= best) continue;
            best = priority;
            favourite[i] = j;
            favouriteEntry[i] = q;
        }
    }

    void Agree(int chunk)
    {
        var (from, to) = Range(chunk);
        var list = agreed[chunk];
        list.Clear();
        for (int i = from; i < to; i++)
        {
            int j = favourite[i];
            if (j > i && favourite[j] == i) list.Add(i);
        }
    }

    // ---------------------------------------------------------------- bonds

    bool AreBonded(int i, int j)
    {
        int* bonds = atoms.Bonds + i * MaxBonds;
        for (int k = 0; k < atoms.BondCount[i]; k++) if (bonds[k] == j) return true;
        return false;
    }

    bool ShareNeighbour(int i, int j)
    {
        int* bonds = atoms.Bonds + i * MaxBonds;
        for (int k = 0; k < atoms.BondCount[i]; k++) if (AreBonded(bonds[k], j)) return true;
        return false;
    }

    bool ThreeBondsApart(int i, int j)
    {
        int* bonds = atoms.Bonds + i * MaxBonds;
        for (int k = 0; k < atoms.BondCount[i]; k++) if (ShareNeighbour(bonds[k], j)) return true;
        return false;
    }

    /// <summary>Connected through two or three bonds. Only for atoms that are not bonded to each other.</summary>
    bool AreNear(int i, int j) => ShareNeighbour(i, j) || ThreeBondsApart(i, j);

    void Link(int i, int j)
    {
        atoms.Bonds[i * MaxBonds + atoms.BondCount[i]++] = j;
        atoms.Bonds[j * MaxBonds + atoms.BondCount[j]++] = i;
    }

    void Unlink(int i, int j)
    {
        Remove(i, j);
        Remove(j, i);

        void Remove(int from, int partner)
        {
            int* bonds = atoms.Bonds + from * MaxBonds;
            for (int k = 0; k < atoms.BondCount[from]; k++)
                if (bonds[k] == partner) { bonds[k] = bonds[--atoms.BondCount[from]]; break; }
            RefreshTag(from);
        }
    }

    /// <summary>Must be called after every change of an atom's state or bonds.</summary>
    void RefreshTag(int i) =>
        atoms.Position[4 * i + 3] = atoms.Element[i] | (atoms.BondCount[i] == 0 && atoms.Species[i] % Rules.StateCount == 0 ? SoftFlag : 0);
}
