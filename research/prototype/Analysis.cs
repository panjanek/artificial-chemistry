using System.Text;

/// Finds molecules (connected components) and gives each a structural name, so identical molecules can be counted.
public class Analysis
{
    public int Molecules, MaxSize, Bonds, Cycles, Bonded, Rings; public double WeightAvg; public Dictionary<string, int> Species = new(); public int[] MolId;

    public Analysis(Sim s)
    {
        int n = s.N; MolId = new int[n]; Array.Fill(MolId, -1); var st = new Stack<int>(); var mem = new List<int>(); int id = 0; double w2 = 0;
        for (int a = 0; a < n; a++)
        {
            if (MolId[a] >= 0) continue; mem.Clear(); st.Push(a); MolId[a] = id; int deg = 0, maxDeg = 0;
            while (st.Count > 0) { int i = st.Pop(); mem.Add(i); deg += s.Bn[i]; maxDeg = Math.Max(maxDeg, s.Bn[i]); for (int k = 0; k < s.Bn[i]; k++) { int j = s.Bl[i * Sim.MB + k]; if (MolId[j] < 0) { MolId[j] = id; st.Push(j); } } }
            id++; int e = deg / 2; Bonds += e; if (mem.Count < 2) continue;
            Molecules++; Bonded += mem.Count; w2 += (double)mem.Count * mem.Count; MaxSize = Math.Max(MaxSize, mem.Count);
            int cyc = e - mem.Count + 1; Cycles += cyc; if (cyc == 1 && maxDeg == 2) Rings++;
            string name = Name(s, mem, cyc, maxDeg); Species[name] = Species.GetValueOrDefault(name) + 1;
        }
        WeightAvg = Bonded > 0 ? w2 / Bonded : 0;
    }

    static string Name(Sim s, List<int> mem, int cyc, int maxDeg)
    {
        if (maxDeg <= 2 && cyc == 0 && mem.Count <= 40) // linear chain: spell the sequence
        {
            int start = mem.First(i => s.Bn[i] == 1), prev = -1, cur = start; var sb = new StringBuilder();
            while (true)
            {
                sb.Append(s.Names[s.T0[cur]]); int nx = -1; for (int k = 0; k < s.Bn[cur]; k++) { int j = s.Bl[cur * Sim.MB + k]; if (j != prev) nx = j; }
                if (nx < 0) break; prev = cur; cur = nx;
            }
            string f = sb.ToString(), r = s.Names.All(x => x.Length == 1) ? new string(f.Reverse().ToArray()) : f; return string.CompareOrdinal(f, r) <= 0 ? f : r;
        }
        var cnt = string.Concat(mem.GroupBy(i => s.T0[i]).OrderBy(g => g.Key).Select(g => s.Names[g.Key] + g.Count()));
        return (cyc == 0 ? (maxDeg > 2 ? "tree:" : "chain:") : cyc == 1 && maxDeg == 2 ? "ring:" : $"net{cyc}:") + cnt;
    }
}
