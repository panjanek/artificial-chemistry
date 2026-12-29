using System.Numerics;

namespace ChemLab;

/// <summary>A molecule taken out of a run, with the states and positions of its atoms, so that it can be placed in another one.</summary>
/// <param name="Name">Structure without states, as in species.csv.</param>
/// <param name="Form">Structure with states, such as E8-A1-B1-F1.</param>
/// <param name="Positions">Relative to the centre, not cut by the edges of the box.</param>
public sealed record Specimen(string Name, string Form, int[] Elements, int[] States, Vector3[] Positions, (int, int)[] Bonds)
{
    public static Specimen Take(Engine engine, List<int> members)
    {
        var index = members.Select((atom, k) => (atom, k)).ToDictionary(p => p.atom, p => p.k);
        var positions = new Vector3[members.Count];
        var bonds = new List<(int, int)>();
        var placed = new bool[members.Count];
        var queue = new Queue<int>([0]);
        placed[0] = true;
        while (queue.TryDequeue(out int k))
            for (int b = 0; b < engine.BondCount(members[k]); b++)
            {
                int j = index[engine.Bond(members[k], b)];
                if (k < j) bonds.Add((k, j));
                if (placed[j]) continue;
                placed[j] = true;
                positions[j] = positions[k] + engine.Offset(members[k], members[j]);
                queue.Enqueue(j);
            }
        var centre = positions.Aggregate(Vector3.Zero, (a, p) => a + p) / members.Count;
        return new Specimen(MoleculeAnalysis.Name(engine, members), MoleculeAnalysis.Name(engine, members, withStates: true),
            [.. members.Select(engine.ElementOf)], [.. members.Select(engine.StateOf)], [.. positions.Select(p => p - centre)], [.. bonds]);
    }

    /// <summary>Its atoms, each on its own.</summary>
    public IEnumerable<Specimen> Apart() => Elements.Select((e, k) => this with { Elements = [e], States = [States[k]], Positions = [Vector3.Zero], Bonds = [] });

    /// <summary>
    /// The most common form of the molecule with this name, or null if there is none. Forms differ in the states of the
    /// atoms: a strand that is just being copied looks different from one at rest.
    /// </summary>
    public static Specimen? MostCommon(Engine engine, MoleculeAnalysis analysis, string name) =>
        Enumerable.Range(0, engine.AtomCount).Where(i => engine.BondCount(i) > 0).GroupBy(i => analysis.MoleculeOf[i])
            .Where(m => analysis.NameOf(m.First()) == name).Select(m => m.ToList())
            .GroupBy(m => MoleculeAnalysis.Name(engine, m, withStates: true))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Take(engine, g.First())).FirstOrDefault();
}
