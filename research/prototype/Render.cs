using System.Buffers.Binary;
using System.IO.Compression;

/// Headless software renderer (z-buffered sphere impostors + capsule bonds, supersampled) and a tiny PNG writer. No GPU, no packages.
public static class Render
{
    static (float r, float g, float b) Hex(string h) { int v = Convert.ToInt32(h.TrimStart('#'), 16); return ((v >> 16) / 255f, (v >> 8 & 255) / 255f, (v & 255) / 255f); }

    public static void Frame(Sim s, string file, double orbit)
    {
        var R = s.R; int ss = R.supersample, W = R.width * ss, Hh = (int)(R.width * (s.D == 3 ? 0.75 : s.L[1] / s.L[0])); Hh = Hh / 2 * 2 * ss;
        var col = new float[W * Hh * 3]; var zb = new float[W * Hh]; Array.Fill(zb, float.MaxValue);
        for (int y = 0; y < Hh; y++) for (int x = 0; x < W; x++) { float dx = (x - W / 2f) / W, dy = (y - Hh / 2f) / W, v = 1f - 1.1f * (dx * dx + dy * dy); int o = (y * W + x) * 3; col[o] = .035f * v; col[o + 1] = .045f * v; col[o + 2] = .075f * v; }
        var pal = R.elements.Values.Select(e => Hex(e.color)).ToArray(); var draw = R.elements.Values.Select(e => e.draw).ToArray(); int ns = s.Rules.NStates;
        float ca = (float)Math.Cos(orbit), sa = (float)Math.Sin(orbit), ct = MathF.Cos(.35f), st = MathF.Sin(.35f), LL = Math.Max(s.L[0], s.L[1]), cam = 2.3f * LL;
        var P = new (float x, float y, float z, float r)[s.N];
        for (int i = 0; i < s.N; i++)
        {
            if (s.D == 2) { P[i] = (s.X[i] / s.L[0] * W, s.Y[i] / s.L[1] * Hh, 0, 0.5f / s.L[0] * W); continue; }
            float x = s.X[i] - s.H[0], y = s.Y[i] - s.H[1], z = s.Z[i] - s.H[2], x1 = ca * x + sa * z, z1 = -sa * x + ca * z, y1 = ct * y - st * z1, z2 = st * y + ct * z1 + cam, f = 1.25f * W / z2;
            P[i] = (W / 2f + x1 * f, Hh / 2f + y1 * f, z2, 0.5f * f);
        }
        float Fog(float z) => s.D == 2 ? 1f : Math.Clamp(1.25f - (z - (cam - LL * .7f)) / (LL * 1.5f), .18f, 1f);

        for (int i = 0; i < s.N; i++) for (int k = 0; k < s.Bn[i]; k++)
            {
                int j = s.Bl[i * Sim.MB + k]; if (j < i) continue; var a = P[i]; var b = P[j];
                if (Math.Abs(a.x - b.x) > a.r * 8 || Math.Abs(a.y - b.y) > a.r * 8 || Math.Abs(a.z - b.z) > 6) continue; // wrapped around the periodic box
                float w = (a.r + b.r) * .22f, dx = b.x - a.x, dy = b.y - a.y, l2 = dx * dx + dy * dy + 1e-6f, fg = Fog((a.z + b.z) / 2);
                for (int y = Math.Max(0, (int)(Math.Min(a.y, b.y) - w)); y <= Math.Min(Hh - 1, Math.Max(a.y, b.y) + w); y++)
                    for (int x = Math.Max(0, (int)(Math.Min(a.x, b.x) - w)); x <= Math.Min(W - 1, Math.Max(a.x, b.x) + w); x++)
                    {
                        float t = Math.Clamp(((x - a.x) * dx + (y - a.y) * dy) / l2, 0, 1), ex = x - a.x - t * dx, ey = y - a.y - t * dy, d = MathF.Sqrt(ex * ex + ey * ey); if (d > w) continue;
                        float zz = a.z + t * (b.z - a.z) - .2f; int q = y * W + x; if (zz > zb[q]) continue; zb[q] = zz; float sh = (1 - .5f * d / w) * fg;
                        col[q * 3] = .85f * sh; col[q * 3 + 1] = .85f * sh; col[q * 3 + 2] = .9f * sh;
                    }
            }
        for (int i = 0; i < s.N; i++)
        {
            var p = P[i]; int t = s.T0[i]; if (draw[t] <= 0) continue; var c = pal[t]; float r = p.r * draw[t]; bool food = s.Bn[i] == 0 && s.Sp[i] % ns == 0;
            float dim = (food ? .45f : 1f) * Fog(p.z); if (food) r *= .65f;
            for (int y = Math.Max(0, (int)(p.y - r)); y <= Math.Min(Hh - 1, p.y + r); y++) for (int x = Math.Max(0, (int)(p.x - r)); x <= Math.Min(W - 1, p.x + r); x++)
                {
                    float dx = (x - p.x) / r, dy = (y - p.y) / r, q = dx * dx + dy * dy; if (q > 1) continue; float nz = MathF.Sqrt(1 - q), zz = p.z - .5f * nz * draw[t]; int o = y * W + x; if (zz > zb[o]) continue; zb[o] = zz;
                    float df = Math.Max(0, -.45f * dx - .55f * dy + .7f * nz), sp = MathF.Pow(df, 24) * .45f * dim, li = (.28f + .8f * df) * dim;
                    col[o * 3] = c.r * li + sp; col[o * 3 + 1] = c.g * li + sp; col[o * 3 + 2] = c.b * li + sp;
                }
        }
        int w0 = W / ss, h0 = Hh / ss; var img = new byte[h0 * (w0 * 3 + 1)]; float inv = 1f / (ss * ss);
        for (int y = 0; y < h0; y++) for (int x = 0; x < w0; x++) for (int ch = 0; ch < 3; ch++)
                {
                    float v = 0; for (int a = 0; a < ss; a++) for (int b = 0; b < ss; b++) v += col[((y * ss + a) * W + x * ss + b) * 3 + ch];
                    img[y * (w0 * 3 + 1) + 1 + x * 3 + ch] = (byte)(255 * Math.Clamp(MathF.Pow(v * inv, 1 / 1.35f), 0, 1));
                }
        Png(file, w0, h0, img);
    }

    static void Png(string fn, int w, int h, byte[] raw)
    {
        using var f = File.Create(fn); f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var hd = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(hd, w); BinaryPrimitives.WriteInt32BigEndian(hd.AsSpan(4), h); hd[8] = 8; hd[9] = 2; Chunk(f, "IHDR", hd);
        using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(raw);
        Chunk(f, "IDAT", ms.ToArray()); Chunk(f, "IEND", Array.Empty<byte>());
    }
    static readonly uint[] Crc = Enumerable.Range(0, 256).Select(n => { uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ c >> 1 : c >> 1; return c; }).ToArray();
    static void Chunk(Stream f, string t, byte[] d)
    {
        var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, d.Length); f.Write(b); var td = System.Text.Encoding.ASCII.GetBytes(t).Concat(d).ToArray(); f.Write(td);
        uint c = ~0u; foreach (var x in td) c = Crc[(c ^ x) & 255] ^ c >> 8; BinaryPrimitives.WriteUInt32BigEndian(b, ~c); f.Write(b);
    }
}
