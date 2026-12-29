using System.Runtime.CompilerServices;

/// Throwaway research engine: single-threaded Langevin particles + local pair rules. Units: atom diameter = 1, kT = 1, mass = 1.
public unsafe class Sim
{
    public const int MB = 8; // max bonds per atom
    public Recipe R; public RuleSet Rules; public int N, D; public float[] X, Y, Z, Vx, Vy, Vz, Fx, Fy, Fz; public ushort[] Sp; public int[] Bn, Bl; public byte[] T0;
    public int[] Valence; float[,] eps, wid; float maxRange; public float[] L = new float[3], H = new float[3];
    public long Step, Reactions, Rebuilds; public double[] Prof = new double[5]; public string[] Names;
    int[] pi = new int[1024], pj = new int[1024]; int np; float[] rx, ry, rz; float listCut;
    int[] best, bestRule; uint[] bestPri; ushort[] initState; ulong rng; bool[] anyRule; int S; bool anyAttract;
    int[] head, next; int floodSide;
    public int ListedPairs => np;

    public Sim(Recipe r)
    {
        R = r; D = r.dim; Names = r.elements.Keys.ToArray(); var els = r.elements.Values.ToArray(); rng = (ulong)r.seed * 0x9E3779B97F4A7C15UL + 12345;
        int minStates = els.Max(e => e.state) + 1;
        var rings = r.seeds.Where(q => q.ring > 0).ToArray(); var mols = r.seeds.Where(q => q.ring == 0).Select(s => (at: s.mol.Split('-').Select(ParseAtom).ToArray(), s.count)).ToArray();
        foreach (var m in mols) minStates = Math.Max(minStates, m.at.Max(a => a.s) + 1); foreach (var g in rings) minStates = Math.Max(minStates, ParseAtom(g.mol).s + 1);
        Rules = new RuleSet(Names, r.rules, minStates); S = Rules.S;
        N = els.Sum(e => e.count) + mols.Sum(m => m.at.Length * m.count) + rings.Sum(g => g.count * (g.ring + g.inside.Sum(q => q.Split('-').Length)));
        X = new float[N]; Y = new float[N]; Z = new float[N]; Vx = new float[N]; Vy = new float[N]; Vz = new float[N]; Fx = new float[N]; Fy = new float[N]; Fz = new float[N];
        rx = new float[N]; ry = new float[N]; rz = new float[N]; Sp = new ushort[N]; T0 = new byte[N]; Bn = new int[N]; Bl = new int[N * MB];
        best = new int[N]; bestRule = new int[N]; bestPri = new uint[N]; initState = new ushort[N]; next = new int[N]; head = new int[0];
        Valence = els.Select(e => Math.Min(e.valence, MB)).ToArray();
        for (int d = 0; d < 3; d++) { L[d] = d < D ? r.box[Math.Min(d, r.box.Length - 1)] : 1e9f; H[d] = L[d] / 2; }
        eps = new float[Names.Length, Names.Length]; wid = new float[Names.Length, Names.Length];
        foreach (var a in r.attract) // "T T eps width"
        {
            var q = a.Split(' ', StringSplitOptions.RemoveEmptyEntries); int i = Array.IndexOf(Names, q[0]), j = Array.IndexOf(Names, q[1]);
            eps[i, j] = eps[j, i] = float.Parse(q[2]); wid[i, j] = wid[j, i] = float.Parse(q[3]); maxRange = Math.Max(maxRange, wid[i, j]); anyAttract = true;
        }
        listCut = Math.Max(1f + maxRange, r.reactRadius) + r.skin;

        int n = 0;
        foreach (var m in mols) for (int c = 0; c < m.count; c++)
            {
                float x = U() * L[0], y = U() * L[1], z = D == 3 ? U() * L[2] : 0; var (dx, dy, dz) = Dir(); int s0 = n;
                foreach (var a in m.at) { X[n] = x; Y[n] = y; Z[n] = z; Put(n, a.t, a.s, els[a.t].state); if (n > s0) Link(n - 1, n); x += dx; y += dy; z += dz; n++; }
            }
        for (int gi = 0, placed = 0; gi < rings.Length; gi++) for (int c = 0; c < rings[gi].count; c++, placed++)
            {
                var g = rings[gi]; int tot = rings.Sum(q => q.count), per = (int)Math.Ceiling(Math.Sqrt(tot)); float cx = L[0] * ((placed % per) + .5f) / per, cy = L[1] * ((placed / per) + .5f) / per, rad = g.ring / (2 * MathF.PI); var a = ParseAtom(g.mol); int s0 = n;
                for (int k = 0; k < g.ring; k++, n++) { X[n] = cx + rad * MathF.Cos(2 * MathF.PI * k / g.ring); Y[n] = cy + rad * MathF.Sin(2 * MathF.PI * k / g.ring); Z[n] = H[2] * (D == 3 ? 1 : 0); Put(n, a.t, a.s, els[a.t].state); if (k > 0) Link(n - 1, n); }
                Link(n - 1, s0); int row = 0;
                foreach (var q in g.inside) { var at = q.Split('-').Select(ParseAtom).ToArray(); for (int k = 0; k < at.Length; k++, n++) { X[n] = cx + k - at.Length / 2f; Y[n] = cy + 1.5f * row; Z[n] = H[2] * (D == 3 ? 1 : 0); Put(n, at[k].t, at[k].s, els[at[k].t].state); if (k > 0) Link(n - 1, n); } row++; }
            }
        for (int t = 0; t < els.Length; t++) for (int c = 0; c < els[t].count; c++, n++) { X[n] = U() * L[0]; Y[n] = U() * L[1]; Z[n] = D == 3 ? U() * L[2] : 0; Put(n, t, els[t].state, els[t].state); }
        anyRule = new bool[S * S]; for (int i = 0; i < S; i++) for (int j = 0; j < S; j++) anyRule[i * S + j] = Rules.Pair[i * S + j] != null || Rules.Pair[(2 * S + i) * S + j] != null || Rules.Pair[(3 * S + i) * S + j] != null;
        WrapAll(); Build();
        for (int it = 0; it < 300; it++) // relax overlaps from random placement
        {
            Forces();
            for (int i = 0; i < N; i++) { X[i] += Math.Clamp(Fx[i] * 0.002f, -.1f, .1f); Y[i] += Math.Clamp(Fy[i] * 0.002f, -.1f, .1f); if (D == 3) Z[i] += Math.Clamp(Fz[i] * 0.002f, -.1f, .1f); }
            CheckList();
        }
        for (int i = 0; i < N; i++) { Vx[i] = Ns(); Vy[i] = Ns(); if (D == 3) Vz[i] = Ns(); }
    }

    (int t, int s) ParseAtom(string a) { int k = a.IndexOfAny("0123456789".ToCharArray()); return (Array.IndexOf(Names, a[..k]), int.Parse(a[k..])); }
    void Put(int n, int t, int s, int s0) { T0[n] = (byte)t; Sp[n] = (ushort)(t * Rules.NStates + s); initState[n] = (ushort)(t * Rules.NStates + s0); }
    ulong Nx() { rng ^= rng << 13; rng ^= rng >> 7; rng ^= rng << 17; return rng; }
    float U() => (Nx() >> 40) * (1f / (1 << 24));
    float Ns() => (U() - 0.5f) * 3.4641016f * MathF.Sqrt(R.kT); // uniform noise with matched variance
    (float, float, float) Dir() { while (true) { float a = U() * 2 - 1, b = U() * 2 - 1, c = D == 3 ? U() * 2 - 1 : 0, q = a * a + b * b + c * c; if (q < 1 && q > .01f) { q = 1 / MathF.Sqrt(q); return (a * q, b * q, c * q); } } }
    void WrapAll()
    {
        for (int i = 0; i < N; i++)
        {
            if (X[i] < 0) X[i] += L[0]; else if (X[i] >= L[0]) X[i] -= L[0];
            if (Y[i] < 0) Y[i] += L[1]; else if (Y[i] >= L[1]) Y[i] -= L[1];
            if (D == 3) { if (Z[i] < 0) Z[i] += L[2]; else if (Z[i] >= L[2]) Z[i] -= L[2]; }
        }
    }
    public bool Bonded(int i, int j) { for (int k = i * MB, e = k + Bn[i]; k < e; k++) if (Bl[k] == j) return true; return false; }
    bool ShareNeighbour(int i, int j) { for (int k = i * MB, e = k + Bn[i]; k < e; k++) if (Bonded(Bl[k], j)) return true; return false; }
    bool Near(int i, int j) { if (ShareNeighbour(i, j)) return true; for (int k = i * MB, e = k + Bn[i]; k < e; k++) if (ShareNeighbour(Bl[k], j)) return true; return false; } // path of 2 or 3 bonds
    void Link(int i, int j) { Bl[i * MB + Bn[i]++] = j; Bl[j * MB + Bn[j]++] = i; }
    void Unlink(int i, int j) { Rem(i, j); Rem(j, i); }
    void Rem(int i, int j) { int b = i * MB; for (int k = 0; k < Bn[i]; k++) if (Bl[b + k] == j) { Bl[b + k] = Bl[b + --Bn[i]]; return; } }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] static float Mi(float d, float l, float h) => d > h ? d - l : d < -h ? d + l : d;

    void CheckList()
    {
        float lim = R.skin * R.skin * 0.25f;
        for (int i = 0; i < N; i++)
        {
            float a = Mi(X[i] - rx[i], L[0], H[0]), b = Mi(Y[i] - ry[i], L[1], H[1]), c = D == 3 ? Mi(Z[i] - rz[i], L[2], H[2]) : 0;
            if (a * a + b * b + c * c > lim) { WrapAll(); Build(); return; }
        }
    }

    void Build() // cell binning -> Verlet pair list
    {
        Rebuilds++; np = 0; bool d3 = D == 3;
        int nx = (int)(L[0] / listCut), ny = (int)(L[1] / listCut), nz = d3 ? (int)(L[2] / listCut) : 1; int nc = nx * ny * nz;
        if (nx < 3 || ny < 3 || (d3 && nz < 3)) throw new Exception("box too small");
        if (head.Length < nc) head = new int[nc]; Array.Fill(head, -1);
        for (int i = 0; i < N; i++)
        {
            int c = Math.Min((int)(X[i] / L[0] * nx), nx - 1) + nx * Math.Min((int)(Y[i] / L[1] * ny), ny - 1); if (d3) c += nx * ny * Math.Min((int)(Z[i] / L[2] * nz), nz - 1);
            next[i] = head[c]; head[c] = i;
        }
        float c2 = listCut * listCut; int z0 = d3 ? -1 : 0, z1 = d3 ? 1 : 0;
        for (int cz = 0; cz < nz; cz++) for (int cy = 0; cy < ny; cy++) for (int cx = 0; cx < nx; cx++)
                {
                    int c = cx + nx * (cy + ny * cz); if (head[c] < 0) continue;
                    for (int dz = z0; dz <= z1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                            {
                                int code = dz * 9 + dy * 3 + dx; if (code < 0) continue; // half stencil
                                int ox = cx + dx, oy = cy + dy, oz = cz + dz; if (ox < 0) ox += nx; else if (ox >= nx) ox -= nx; if (oy < 0) oy += ny; else if (oy >= ny) oy -= ny; if (oz < 0) oz += nz; else if (oz >= nz) oz -= nz;
                                int o = ox + nx * (oy + ny * oz);
                                for (int i = head[c]; i >= 0; i = next[i]) for (int j = code == 0 ? next[i] : head[o]; j >= 0; j = next[j])
                                    {
                                        float a = Mi(X[i] - X[j], L[0], H[0]), b = Mi(Y[i] - Y[j], L[1], H[1]), q = a * a + b * b; if (d3) { float w = Mi(Z[i] - Z[j], L[2], H[2]); q += w * w; }
                                        if (q >= c2) continue;
                                        if (np == pi.Length) { Array.Resize(ref pi, np * 2); Array.Resize(ref pj, np * 2); }
                                        pi[np] = i; pj[np++] = j;
                                    }
                            }
                }
        Array.Copy(X, rx, N); Array.Copy(Y, ry, N); Array.Copy(Z, rz, N);
    }

    void Forces()
    {
        Array.Clear(Fx); Array.Clear(Fy); Array.Clear(Fz); float cut = 1f + maxRange, cut2 = cut * cut, l0 = L[0], l1 = L[1], l2 = L[2], h0 = H[0], h1 = H[1], h2 = H[2]; bool d3 = D == 3; float fr = R.freeRepel, rep = R.repel; int ns = Rules.NStates;
        fixed (float* x = X, y = Y, z = Z, fx = Fx, fy = Fy, fz = Fz) fixed (int* pI = pi, pJ = pj, bn = Bn)
        {
            for (int k = 0; k < np; k++)
            {
                int i = pI[k], j = pJ[k]; float a = Mi(x[i] - x[j], l0, h0), b = Mi(y[i] - y[j], l1, h1), c = 0, q = a * a + b * b; if (d3) { c = Mi(z[i] - z[j], l2, h2); q += c * c; }
                if (q >= cut2 || q < 1e-8f) continue; float r = MathF.Sqrt(q), f;
                if (r < 1f) { f = rep * (1f - r); if (fr != 1f && ((bn[i] == 0 && Sp[i] % ns == 0) || (bn[j] == 0 && Sp[j] % ns == 0))) f *= fr; }
                else if (anyAttract) { float e = eps[T0[i], T0[j]]; if (e == 0) continue; float w = wid[T0[i], T0[j]]; if (r > 1f + w) continue; f = -e * (MathF.PI / (2 * w)) * MathF.Sin(MathF.PI * (r - 1f) / w); }
                else continue;
                f /= r; a *= f; b *= f; fx[i] += a; fy[i] += b; fx[j] -= a; fy[j] -= b; if (d3) { c *= f; fz[i] += c; fz[j] -= c; }
            }
        }
        for (int i = 0; i < N; i++)
        {
            int n = Bn[i]; if (n == 0) continue;
            for (int k = 0; k < n; k++) { int j = Bl[i * MB + k]; if (j > i) Spring(i, j, R.bondK, R.bondLen); }
            if (n == 2 && R.bendK > 0) Spring(Bl[i * MB], Bl[i * MB + 1], R.bendK, 2 * R.bondLen); // stiffness; conserves momentum
        }
    }
    void Spring(int i, int j, float k, float rest)
    {
        float a = Mi(X[i] - X[j], L[0], H[0]), b = Mi(Y[i] - Y[j], L[1], H[1]), c = D == 3 ? Mi(Z[i] - Z[j], L[2], H[2]) : 0; float r = MathF.Sqrt(a * a + b * b + c * c) + 1e-6f, f = -k * (r - rest) / r;
        Fx[i] += a * f; Fy[i] += b * f; Fz[i] += c * f; Fx[j] -= a * f; Fy[j] -= b * f; Fz[j] -= c * f;
    }

    public void DoStep()
    {
        Step++; long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); Forces(); long t1 = System.Diagnostics.Stopwatch.GetTimestamp(); float c1 = MathF.Exp(-R.gamma * R.dt), c2 = MathF.Sqrt(1 - c1 * c1), dt = R.dt; bool d3 = D == 3;
        for (int i = 0; i < N; i++)
        {
            Vx[i] = c1 * Vx[i] + Fx[i] * dt + c2 * Ns(); Vy[i] = c1 * Vy[i] + Fy[i] * dt + c2 * Ns(); X[i] += Vx[i] * dt; Y[i] += Vy[i] * dt;
            if (d3) { Vz[i] = c1 * Vz[i] + Fz[i] * dt + c2 * Ns(); Z[i] += Vz[i] * dt; }
        }
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp(); CheckList(); long t3 = System.Diagnostics.Stopwatch.GetTimestamp(); if (Step % R.reactEvery == 0) React(); long t4 = System.Diagnostics.Stopwatch.GetTimestamp();
        Prof[0] += t1 - t0; Prof[1] += t2 - t1; Prof[2] += t3 - t2; Prof[3] += t4 - t3;
        if (R.flood != null && Step % R.flood.period == 0) Flood();
        if (R.cosmic > 0)
        {
            float ex = R.cosmic * N; int hits = (int)ex; if (U() < ex - hits) hits++;
            for (int h = 0; h < hits; h++) { int i = Math.Min(N - 1, (int)(U() * N)); Sp[i] = (ushort)(T0[i] * Rules.NStates + (int)(U() * Rules.NStates)); }
        }
    }
    void Flood() // Hutton's flood: one half of space is washed out and refilled with raw material
    {
        bool hi = floodSide++ % 2 == 1; float w = L[0] * R.flood.fraction;
        for (int i = 0; i < N; i++)
        {
            if (hi ? X[i] < L[0] - w : X[i] >= w) continue;
            while (Bn[i] > 0) Unlink(i, Bl[i * MB]); Sp[i] = initState[i];
            X[i] = U() * w * .9999f + (hi ? L[0] - w : 0); Y[i] = U() * L[1] * .9999f; if (D == 3) Z[i] = U() * L[2] * .9999f;
        }
        WrapAll(); Build();
        for (int it = 0; it < 60; it++) { Forces(); for (int i = 0; i < N; i++) { X[i] += Math.Clamp(Fx[i] * 0.002f, -.1f, .1f); Y[i] += Math.Clamp(Fy[i] * 0.002f, -.1f, .1f); if (D == 3) Z[i] += Math.Clamp(Fz[i] * 0.002f, -.1f, .1f); } CheckList(); }
    }

    static uint Hash(uint a, uint b, uint c) { uint h = a * 0x9E3779B1u ^ b * 0x85EBCA77u ^ c * 0xC2B2AE3Du; h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15; return h; }

    // Order-independent (thread-/GPU-safe) scheme: every atom proposes its highest-priority partner; a reaction happens only if the choice is mutual.
    void React()
    {
        Array.Fill(best, -1); Array.Clear(bestPri); float rr = R.reactRadius * R.reactRadius; uint st = (uint)(Step + R.seed * 7919L);
        for (int k = 0; k < np; k++)
        {
            int i = pi[k], j = pj[k]; if (!anyRule[Sp[i] * S + Sp[j]]) continue;
            float a = Mi(X[i] - X[j], L[0], H[0]), b = Mi(Y[i] - Y[j], L[1], H[1]), c = D == 3 ? Mi(Z[i] - Z[j], L[2], H[2]) : 0;
            if (a * a + b * b + c * c > rr || Bonded(i, j)) continue;
            Try(i, j, 0, st); if (Rules.HasGem && Rules.Pair[(2 * S + Sp[i]) * S + Sp[j]] != null && ShareNeighbour(i, j)) Try(i, j, 2, st);
            if (Rules.HasGem && Rules.Pair[(3 * S + Sp[i]) * S + Sp[j]] != null && Near(i, j)) Try(i, j, 3, st);
        }
        for (int i = 0; i < N; i++) for (int k = 0; k < Bn[i]; k++) { int j = Bl[i * MB + k]; if (j > i) Try(i, j, 1, st); }
        for (int i = 0; i < N; i++)
        {
            int j = best[i]; if (j < i || best[j] != i) continue; int code = bestRule[i], rel = code >> 16, ix = code & 0xffff; var r = Rules.Pair[(rel * S + Sp[i]) * S + Sp[j]][ix];
            Sp[i] = r.sa; Sp[j] = r.sb; bool was = rel == 1; if (r.bond && !was) Link(i, j); else if (!r.bond && was) Unlink(i, j); Reactions++; Rules.Fired[r.src]++;
        }
        for (int i = 0; i < N; i++) { var u = Rules.Uni[Sp[i]]; if (u == null || best[i] >= 0) continue; foreach (var r in u) if (U() < r.p) { Sp[i] = r.sa; Reactions++; Rules.Fired[r.src]++; break; } }
    }
    void Try(int i, int j, int rel, uint st)
    {
        if (i > j) (i, j) = (j, i); var list = Rules.Pair[(rel * S + Sp[i]) * S + Sp[j]]; if (list == null) return;
        for (int q = 0; q < list.Count; q++)
        {
            var r = list[q]; if (r.bond && rel != 1 && (Bn[i] >= Valence[T0[i]] || Bn[j] >= Valence[T0[j]])) continue;
            uint h = Hash((uint)i + (uint)(q + 8 * rel) * 1000003u, (uint)j, st); if (r.p < 1f && h * (1f / 4294967296f) >= r.p) continue;
            uint pri = Hash(h, 77, st) | 1; int code = rel << 16 | q;
            if (pri > bestPri[i]) { bestPri[i] = pri; best[i] = j; bestRule[i] = code; }
            if (pri > bestPri[j]) { bestPri[j] = pri; best[j] = i; bestRule[j] = code; }
        }
    }
    public float Temperature() { double e = 0; for (int i = 0; i < N; i++) e += Vx[i] * Vx[i] + Vy[i] * Vy[i] + (D == 3 ? Vz[i] * Vz[i] : 0); return (float)(e / (D * (double)N)); }
}
