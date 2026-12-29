using System.Diagnostics;
// chemlab run recipe.json --out dir [--set path.to.key=value ...] [--max-seconds s]
if (Environment.GetEnvironmentVariable("CHEMLAB_PRIO") != "normal") Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; // be polite to other work
string recipe = args[1], outDir = "out"; var sets = new List<string>(); double maxSec = 1e9;
for (int i = 2; i < args.Length; i++) { if (args[i] == "--out") outDir = args[++i]; else if (args[i] == "--set") sets.Add(args[++i]); else if (args[i] == "--max-seconds") maxSec = double.Parse(args[++i]); else throw new Exception("unknown argument " + args[i]); }

var R = Recipe.Load(recipe, sets.ToArray()); Directory.CreateDirectory(outDir); var s = new Sim(R); int frame = 0; var sw = Stopwatch.StartNew(); Analysis A = null;
using var met = new StreamWriter(Path.Combine(outDir, "metrics.csv")); met.WriteLine("step,bonds,bondedFrac,molecules,maxSize,weightAvg,cycles,rings,species,reactions,temperature,seconds");
using var spc = new StreamWriter(Path.Combine(outDir, "species.csv")); spc.WriteLine("step,species,count");
void Metrics()
{
    A = new Analysis(s);
    met.WriteLine($"{s.Step},{A.Bonds},{(double)A.Bonded / s.N:F3},{A.Molecules},{A.MaxSize},{A.WeightAvg:F2},{A.Cycles},{A.Rings},{A.Species.Count},{s.Reactions},{s.Temperature():F3},{sw.Elapsed.TotalSeconds:F1}");
    foreach (var k in A.Species.OrderByDescending(k => k.Value).ThenBy(k => k.Key).Take(15)) spc.WriteLine($"{s.Step},{k.Key},{k.Value}");
}
void Frame() => Render.Frame(s, Path.Combine(outDir, $"frame_{frame++:00000}.png"), s.Step * 1.0 / Math.Max(1, R.steps) * Math.PI * .5);

Metrics(); if (R.framesEvery > 0) Frame(); bool cut = false;
while (s.Step < R.steps)
{
    s.DoStep(); if (R.framesEvery > 0 && s.Step % R.framesEvery == 0) Frame();
    if (s.Step % R.metricsEvery == 0) { Metrics(); if (sw.Elapsed.TotalSeconds > maxSec) { cut = true; break; } }
}
Metrics(); double sec = sw.Elapsed.TotalSeconds, cpu = Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds; var o = new System.Text.StringBuilder();
o.AppendLine($"[{R.name}] {R.dim}D N={s.N} steps={s.Step}{(cut ? " (TIME CUT)" : "")} {sec:F1}s {1e6 * sec / s.Step:F0}us/step (cpu {1e6 * cpu / s.Step:F0}) pairs/atom={2.0 * s.ListedPairs / s.N:F1} rebuildEvery={(double)s.Step / s.Rebuilds:F1} T={s.Temperature():F2}");
o.AppendLine($"  bonded={(double)A.Bonded / s.N * 100:F0}% molecules={A.Molecules} max={A.MaxSize} wAvg={A.WeightAvg:F1} cycles={A.Cycles} rings={A.Rings} species={A.Species.Count} reactions={s.Reactions}");
double pf = 1e6 / Stopwatch.Frequency / s.Step; o.AppendLine($"  us/step: forces {s.Prof[0] * pf:F0}, integrate {s.Prof[1] * pf:F0}, neighbour list {s.Prof[2] * pf:F0}, reactions {s.Prof[3] * pf:F0}");
o.AppendLine("  top: " + string.Join("  ", A.Species.OrderByDescending(k => k.Value).ThenBy(k => k.Key).Take(8).Select(k => $"{k.Key} x{k.Value}")));
for (int i = 0; i < R.rules.Length; i++) o.AppendLine($"  rule {R.rules[i],-34} fired {s.Rules.Fired[i]}");
File.WriteAllLines(Path.Combine(outDir, "final.csv"), new[] { "id,element,state,x,y,z,bonds" }.Concat(Enumerable.Range(0, s.N).Select(i => $"{i},{s.Names[s.T0[i]]},{s.Sp[i] % s.Rules.NStates},{s.X[i]:F3},{s.Y[i]:F3},{s.Z[i]:F3},{string.Join(" ", s.Bl.Skip(i * Sim.MB).Take(s.Bn[i]))}")));
Console.Write(o); File.WriteAllText(Path.Combine(outDir, "summary.txt"), o.ToString());
