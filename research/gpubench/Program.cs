// Same algorithm on CPU (C#, 1..n threads) and GPU (OpenGL 4.3 compute, headless hidden window, no read-back between steps):
// bin atoms into fixed-capacity cells -> per atom: repulsion (+ optional attraction) + nearest reaction partner + Langevin update.
using System.Diagnostics;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

double secs = args.Length > 0 ? double.Parse(args[0]) : 1.0; int[] threads = { 1, 4, Environment.ProcessorCount };
var win = new NativeWindow(new NativeWindowSettings { StartVisible = false, API = ContextAPI.OpenGL, APIVersion = new Version(4, 3), Profile = ContextProfile.Core, ClientSize = new Vector2i(64, 64) });
win.MakeCurrent(); Console.WriteLine($"GPU: {GL.GetString(StringName.Renderer)} | CPU threads: {Environment.ProcessorCount}");
Console.WriteLine($"{"case",-26}{"N",8} | " + string.Join("", threads.Select(t => $"{"cpu x" + t,10}")) + $"{"gpu",10}   (microseconds per step)");
var cases = new (string name, int dim, float dens, float range, int cap, int[] ns)[] {
    ("2D short range (1.3)", 2, .40f, 1.3f, 8, new[]{ 2000, 10000, 50000, 200000 }),
    ("3D short range (1.3)", 3, .20f, 1.3f, 8, new[]{ 2000, 10000, 50000, 200000 }),
    ("3D lipid range (2.6)", 3, .40f, 2.6f, 32, new[]{ 2000, 10000, 50000 }) };
foreach (var c in cases) foreach (int n in c.ns)
    {
        float L = MathF.Pow(n / c.dens, 1f / c.dim); int nc = (int)(L / c.range); int cells = c.dim == 2 ? nc * nc : nc * nc * nc; var rnd = new Random(1);
        var pos = new Vector4[n]; var vel = new Vector4[n]; for (int i = 0; i < n; i++) pos[i] = new Vector4((float)rnd.NextDouble() * L, (float)rnd.NextDouble() * L, c.dim == 3 ? (float)rnd.NextDouble() * L : 0, 0);
        Console.Write($"{c.name,-26}{n,8} | ");
        foreach (int t in threads) Console.Write($"{Cpu(c.dim, L, nc, cells, c.cap, c.range, pos, vel, t, secs),10:F0}");
        Console.WriteLine($"{Gpu(c.dim, L, nc, cells, c.cap, c.range, pos, vel, secs),10:F0}");
    }

static double Cpu(int D, float L, int nc, int cells, int cap, float range, Vector4[] pos0, Vector4[] vel0, int threads, double secs)
{
    int n = pos0.Length; var pos = (Vector4[])pos0.Clone(); var np = new Vector4[n]; var vel = (Vector4[])vel0.Clone(); var cnt = new int[cells]; var slot = new int[cells * cap]; var partner = new int[n];
    float r2max = range * range, half = L / 2, inv = nc / L; int chunk = Math.Max(256, n / (threads * 4)), chunks = (n + chunk - 1) / chunk; var po = new ParallelOptions { MaxDegreeOfParallelism = threads }; uint step = 0;
    void Bin(int ch) { for (int i = ch * chunk, e = Math.Min(n, i + chunk); i < e; i++) { int c = Math.Min((int)(pos[i].X * inv), nc - 1) + nc * Math.Min((int)(pos[i].Y * inv), nc - 1); if (D == 3) c += nc * nc * Math.Min((int)(pos[i].Z * inv), nc - 1); int k = Interlocked.Increment(ref cnt[c]) - 1; if (k < cap) slot[c * cap + k] = i; } }
    void Move(int ch)
    {
        for (int i = ch * chunk, e = Math.Min(n, i + chunk); i < e; i++)
        {
            var p = pos[i]; int cx = Math.Min((int)(p.X * inv), nc - 1), cy = Math.Min((int)(p.Y * inv), nc - 1), cz = D == 3 ? Math.Min((int)(p.Z * inv), nc - 1) : 0; float fx = 0, fy = 0, fz = 0, bestd = 1.69f; int best = -1;
            for (int dz = D == 3 ? -1 : 0; dz <= (D == 3 ? 1 : 0); dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = cx + dx, y = cy + dy, z = cz + dz; if (x < 0) x += nc; else if (x >= nc) x -= nc; if (y < 0) y += nc; else if (y >= nc) y -= nc; if (z < 0) z += nc; else if (z >= nc) z -= nc;
                        int c = x + nc * (y + nc * z), m = Math.Min(cnt[c], cap);
                        for (int k = 0; k < m; k++)
                        {
                            int j = slot[c * cap + k]; if (j == i) continue; var q = pos[j]; float ax = p.X - q.X, ay = p.Y - q.Y, az = p.Z - q.Z;
                            if (ax > half) ax -= L; else if (ax < -half) ax += L; if (ay > half) ay -= L; else if (ay < -half) ay += L; if (az > half) az -= L; else if (az < -half) az += L;
                            float d2 = ax * ax + ay * ay + az * az; if (d2 >= r2max || d2 < 1e-9f) continue; if (d2 < bestd) { bestd = d2; best = j; }
                            float r = MathF.Sqrt(d2), f = r < 1 ? 100 * (1 - r) : range > 2 ? -.89f * MathF.Sin(1.9635f * (r - 1)) : 0; f /= r; fx += ax * f; fy += ay * f; fz += az * f;
                        }
                    }
            partner[i] = best; uint h = (uint)i * 0x9E3779B1u ^ step * 0x85EBCA77u; float N() { h ^= h << 13; h ^= h >> 17; h ^= h << 5; return (h * 2.3283064e-10f - .5f) * 3.4641f * .198f; }
            var v = vel[i]; v.X = .98f * v.X + .02f * Math.Clamp(fx, -100, 100) + N(); v.Y = .98f * v.Y + .02f * Math.Clamp(fy, -100, 100) + N(); if (D == 3) v.Z = .98f * v.Z + .02f * Math.Clamp(fz, -100, 100) + N(); vel[i] = v;
            float W(float a) => a < 0 ? a + L : a >= L ? a - L : a; np[i] = new Vector4(W(p.X + v.X * .02f), W(p.Y + v.Y * .02f), D == 3 ? W(p.Z + v.Z * .02f) : 0, 0);
        }
    }
    void One() { step++; Array.Clear(cnt); if (threads == 1) { for (int k = 0; k < chunks; k++) Bin(k); for (int k = 0; k < chunks; k++) Move(k); } else { Parallel.For(0, chunks, po, Bin); Parallel.For(0, chunks, po, Move); } (pos, np) = (np, pos); }
    var sw = Stopwatch.StartNew(); while (sw.Elapsed.TotalSeconds < secs * .4) One(); sw.Restart(); int s = 0; while (sw.Elapsed.TotalSeconds < secs) { One(); s++; } return sw.Elapsed.TotalMilliseconds * 1000 / s;
}

static double Gpu(int D, float L, int nc, int cells, int cap, float range, Vector4[] pos, Vector4[] vel, double secs)
{
    int n = pos.Length; string head = $@"#version 430
layout(local_size_x=64) in; const int D={D},NC={nc},CAP={cap},N={n}; const float L={L:F6},RANGE={range:F3}; uniform uint step;
layout(std430,binding=0) buffer A{{vec4 pos[];}}; layout(std430,binding=1) buffer B{{vec4 npos[];}}; layout(std430,binding=2) buffer C{{vec4 vel[];}}; layout(std430,binding=3) buffer E{{int cnt[];}}; layout(std430,binding=4) buffer F{{int slot[];}}; layout(std430,binding=5) buffer G{{int partner[];}};
ivec3 cellOf(vec3 p){{ ivec3 c=min(ivec3(p*(float(NC)/L)),ivec3(NC-1)); if(D==2)c.z=0; return c; }}
int id(ivec3 c){{ return c.x+NC*(c.y+NC*c.z); }}
";
    int bin = Prog(head + "void main(){ uint i=gl_GlobalInvocationID.x; if(i>=N)return; int c=id(cellOf(pos[i].xyz)); int k=atomicAdd(cnt[c],1); if(k<CAP) slot[c*CAP+k]=int(i); }");
    int move = Prog(head + @"uint h; float rn(){ h^=h<<13; h^=h>>17; h^=h<<5; return (float(h)*2.3283064e-10-.5)*3.4641*.198; }
void main(){ uint i=gl_GlobalInvocationID.x; if(i>=N)return; vec3 p=pos[i].xyz,f=vec3(0); ivec3 c0=cellOf(p); float bestd=1.69; int best=-1; int z0=D==3?-1:0,z1=D==3?1:0;
 for(int dz=z0;dz<=z1;dz++)for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++){ ivec3 c=c0+ivec3(dx,dy,dz); c+=NC*ivec3(lessThan(c,ivec3(0))); c-=NC*ivec3(greaterThanEqual(c,ivec3(NC))); int ci=id(c),m=min(cnt[ci],CAP);
  for(int k=0;k<m;k++){ int j=slot[ci*CAP+k]; if(j==int(i))continue; vec3 a=p-pos[j].xyz; a-=L*round(a/L); float d2=dot(a,a); if(d2>=RANGE*RANGE||d2<1e-9)continue; if(d2<bestd){bestd=d2;best=j;}
   float r=sqrt(d2); float g=r<1.?100.*(1.-r):(RANGE>2.?-.89*sin(1.9635*(r-1.)):0.); f+=a*(g/r); } }
 partner[i]=best; h=i*0x9E3779B1u^step*0x85EBCA77u; vec3 v=.98*vel[i].xyz+.02*clamp(f,-100.,100.)+vec3(rn(),rn(),D==3?rn():0.); vel[i]=vec4(v,0); p+=v*.02; p-=L*floor(p/L); npos[i]=vec4(p,0); }");
    int[] b = new int[6]; GL.GenBuffers(6, b); int[] size = { n * 16, n * 16, n * 16, cells * 4, cells * cap * 4, n * 4 };
    for (int k = 0; k < 6; k++) { GL.BindBuffer(BufferTarget.ShaderStorageBuffer, b[k]); if (k == 0) GL.BufferData(BufferTarget.ShaderStorageBuffer, size[k], pos, BufferUsageHint.DynamicCopy); else if (k == 2) GL.BufferData(BufferTarget.ShaderStorageBuffer, size[k], vel, BufferUsageHint.DynamicCopy); else GL.BufferData(BufferTarget.ShaderStorageBuffer, size[k], IntPtr.Zero, BufferUsageHint.DynamicCopy); GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, k, b[k]); }
    int us = GL.GetUniformLocation(move, "step"), g = (n + 63) / 64; uint st = 0;
    void Batch(int m) { for (int q = 0; q < m; q++) { GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, b[st % 2]); GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, b[1 - st % 2]); GL.BindBuffer(BufferTarget.ShaderStorageBuffer, b[3]); GL.ClearBufferData(BufferTarget.ShaderStorageBuffer, PixelInternalFormat.R32i, PixelFormat.RedInteger, PixelType.Int, IntPtr.Zero); GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit); GL.UseProgram(bin); GL.DispatchCompute(g, 1, 1); GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit); GL.UseProgram(move); GL.Uniform1(us, ++st); GL.DispatchCompute(g, 1, 1); GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit); } GL.Finish(); }
    var sw = Stopwatch.StartNew(); while (sw.Elapsed.TotalSeconds < secs * .4) Batch(20); sw.Restart(); int s = 0; while (sw.Elapsed.TotalSeconds < secs) { Batch(50); s += 50; } double us1 = sw.Elapsed.TotalMilliseconds * 1000 / s;
    var chk = new Vector4[n]; GL.BindBuffer(BufferTarget.ShaderStorageBuffer, b[st % 2]); GL.GetBufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, n * 16, chk); if (chk.Any(p => !float.IsFinite(p.X) || p.X < 0 || p.X > L)) Console.Write(" [BAD GPU STATE]"); GL.DeleteBuffers(6, b); return us1;
}
static int Prog(string src) { int s = GL.CreateShader(ShaderType.ComputeShader); GL.ShaderSource(s, src); GL.CompileShader(s); GL.GetShader(s, ShaderParameter.CompileStatus, out int ok); if (ok == 0) throw new Exception(GL.GetShaderInfoLog(s)); int p = GL.CreateProgram(); GL.AttachShader(p, s); GL.LinkProgram(p); return p; }
