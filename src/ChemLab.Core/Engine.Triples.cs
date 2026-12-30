using System.Numerics;

namespace ChemLab;

/// <summary>
/// Reactions of three atoms. The atom in the middle looks for partners and offers the reaction it likes best. It happens if
/// no other offer or pair reaction has a higher priority for any of the three atoms. As with pairs, the order in which atoms
/// are examined does not matter. All of this is skipped if the recipe has no such rules.
/// </summary>
public sealed unsafe partial class Engine
{
    readonly record struct Offer(int A, int B, int C, int Entry, ulong Priority);

    const int InTriple = -2;                  // as favourite: reacts in a group of three this round
    ulong* highest;                           // the best priority offered to each atom so far
    List<Offer>[] offers = [];                // per chunk
    List<(int atom, bool bonded)>[] partners = [];
    readonly List<Offer> accepted = [];
    byte* apartInTriple;                      // 1 if some three-atom rule has these (middle, outer) species touching
    ulong tripleKey;

    void InitTriples()
    {
        if (!Rules.HasTriples) return;
        highest = Allocate<ulong>(AtomCount);
        offers = new List<Offer>[chunkCount];
        partners = new List<(int, bool)>[chunkCount];
        for (int c = 0; c < chunkCount; c++) (offers[c], partners[c]) = ([], []);
        apartInTriple = Allocate<byte>(Rules.TripleMask.Length);
        for (int k = 0; k < Rules.TripleMask.Length; k++) apartInTriple[k] = (byte)(Rules.TripleMask[k] & RuleSet.ApartBit);
    }

    /// <summary>Looks at all pairs of partners of atom b, and keeps the best reaction if it beats the best pair reaction.</summary>
    void ConsiderTriples(int b, int chunk, ref ulong best)
    {
        int middle = atoms.Species[b], row = middle * Rules.SpeciesCount;
        var found = partners[chunk];
        found.Clear();
        for (int k = 0; k < atoms.BondCount[b]; k++)
        {
            int j = atoms.Bonds[b * MaxBonds + k];
            if ((Rules.TripleMask[row + atoms.Species[j]] & RuleSet.BondedBit) != 0) found.Add((j, true));
        }
        int* n = lists[chunk].Pointer + listStart[b], end = n + listCount[b];
        for (; n < end; n += 8)
        {
            uint candidates = 0;
            for (int i = 0; i < 8; i++) candidates |= (uint)apartInTriple[row + atoms.Species[n[i]]] << i;
            if (candidates == 0) continue;
            for (candidates &= WithinReactionRadius(b, n); candidates != 0; candidates &= candidates - 1)
            {
                int j = n[BitOperations.TrailingZeroCount(candidates)];
                if (!AreBonded(b, j)) found.Add((j, false));
            }
        }

        Offer? offer = null;
        for (int p = 0; p < found.Count; p++)
            for (int q = p + 1; q < found.Count; q++)
            {
                // Entries are written for the outer atom with the lower id first.
                var (first, second) = atoms.Id[found[p].atom] < atoms.Id[found[q].atom] ? (found[p], found[q]) : (found[q], found[p]);
                var (start, stop) = Rules.FindTriples(middle, (first.bonded, atoms.Species[first.atom]), (second.bonded, atoms.Species[second.atom]));
                if (start == stop || AreBonded(first.atom, second.atom)) continue;
                float apart = DistanceSquared(first.atom, second.atom);
                bool touching = apart < reactionRadiusSquared;
                for (int e = start; e < stop; e++)
                {
                    ref var rule = ref Rules.TripleEntries[e];
                    if (rule.AllTouch && !(rule.ReachSquared > 0 ? apart < rule.ReachSquared : touching)) continue; // for example because new bonds need contact
                    if (apart < rule.GapSquared) continue;
                    // If the same three atoms fit the rule in another way with the same result, only one of them has a chance.
                    if (touching && (rule.Symmetric & 1) != 0 && atoms.Id[first.atom] < atoms.Id[b]) continue;
                    if (touching && (rule.Symmetric & 2) != 0 && atoms.Id[second.atom] < atoms.Id[b]) continue;
                    if (!HasRoom(first, second, b, rule.BondsAfter)) continue;
                    ulong chance = Noise.Pair(Noise.Pair(tripleKey + (ulong)e * 0xD1342543DE82EF95, (uint)atoms.Id[first.atom], (uint)atoms.Id[second.atom]), (uint)atoms.Id[b], 0);
                    if (chance >> 32 >= rule.Threshold) continue;
                    if (rule.Far != 0 && !AreFar(first.atom, b, second.atom, rule.Far)) continue;
                    ulong priority = Noise.Mix(chance + 1) | 1;
                    if (priority <= best) continue;
                    best = priority;
                    offer = new Offer(first.atom, b, second.atom, e, priority);
                }
            }
        if (offer is not { } o) return;
        favourite[b] = -1;
        offers[chunk].Add(o);
    }

    bool HasRoom((int atom, bool bonded) first, (int atom, bool bonded) second, int middle, int after)
    {
        int ab = after & 1, bc = after >> 1 & 1, ac = after >> 2, wasAb = first.bonded ? 1 : 0, wasBc = second.bonded ? 1 : 0;
        bool Fits(int atom, int change) => change <= 0 || atoms.BondCount[atom] + change <= maxBonds[atoms.Element[atom]];
        return Fits(first.atom, ab + ac - wasAb) && Fits(second.atom, bc + ac - wasBc) && Fits(middle, ab + bc - wasAb - wasBc);
    }

    /// <summary>True if none of these pairs is connected through three bonds or fewer.</summary>
    bool AreFar(int a, int b, int c, byte pairs) =>
        ((pairs & RuleSet.FirstPair) == 0 || !AreNear(a, b)) && ((pairs & RuleSet.SecondPair) == 0 || !AreNear(b, c)) && ((pairs & RuleSet.OuterPair) == 0 || !AreNear(a, c));

    float DistanceSquared(int i, int j)
    {
        int* a = atoms.Position + 4 * i, b = atoms.Position + 4 * j;
        float dx = (a[0] - b[0]) * scaleX, dy = (a[1] - b[1]) * scaleY, dz = (a[2] - b[2]) * scaleZ;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>Decides which offers are accepted. The atoms of the others keep their choice and do not react this round.</summary>
    void SettleOffers()
    {
        accepted.Clear();
        foreach (var list in offers)
            foreach (var o in list)
            {
                Raise(o.A, o.Priority);
                Raise(o.C, o.Priority);
            }
        foreach (var list in offers)
            foreach (var o in list)
                if (highest[o.A] == o.Priority && highest[o.B] == o.Priority && highest[o.C] == o.Priority)
                {
                    accepted.Add(o);
                    favourite[o.A] = favourite[o.B] = favourite[o.C] = InTriple;
                }

        void Raise(int atom, ulong priority)
        {
            if (priority <= highest[atom]) return;
            highest[atom] = priority;
            favourite[atom] = -1;
        }
    }

    void ReactInTriples()
    {
        foreach (var (a, b, c, entry, _) in accepted)
        {
            ref var rule = ref Rules.TripleEntries[entry];
            if (Log is not null)
            {
                int after = rule.BondsAfter;
                Note(rule.Source, [a, b, c], [rule.NewA, rule.NewB, rule.NewC], [.. new[] { (0, 1, RuleSet.FirstPair), (1, 2, RuleSet.SecondPair), (0, 2, RuleSet.OuterPair) }.Where(p => (after & p.Item3) != 0).Select(p => (p.Item1, p.Item2))]);
            }
            (atoms.Species[a], atoms.Species[b], atoms.Species[c]) = (rule.NewA, rule.NewB, rule.NewC);
            ReadOnlySpan<(int i, int j, int pair)> pairs = [(a, b, RuleSet.FirstPair), (b, c, RuleSet.SecondPair), (a, c, RuleSet.OuterPair)];
            bool broken = false;
            foreach (var (i, j, pair) in pairs) // first make room
            {
                if ((rule.BondsAfter & pair) != 0 || !AreBonded(i, j)) continue;
                Unlink(i, j);
                broken = true;
            }
            foreach (var (i, j, pair) in pairs)
            {
                if ((rule.BondsAfter & pair) == 0 || AreBonded(i, j)) continue;
                Link(i, j);
                Family.Joined(i, j);
            }
            if (broken) Family.Separated([a, b, c]);
            RefreshTag(a);
            RefreshTag(b);
            RefreshTag(c);
            Fired[rule.Source]++;
            ReactionCount++;
        }
    }
}
