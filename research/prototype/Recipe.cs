using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

public class ElemR { public int count; public int state; public int valence = 8; public string color = "#cccccc"; public float draw = 1f; }
public class SeedR { public string mol; public int count = 1; public int ring; public string[] inside = { }; } // ring = n: closed ring of n copies of the single atom 'mol', with 'inside' molecules placed in it
public class FloodR { public long period; public float fraction = 0.5f; }

public class Recipe
{
    public string name = "run"; public int dim = 2; public float[] box = { 60, 60, 60 };
    public int seed = 1; public long steps = 100000; public float dt = 0.02f, kT = 1f, gamma = 1f;
    public float repel = 100, bondK = 200, bondLen = 1f, bendK = 0, reactRadius = 1.3f, freeRepel = 1f, skin = 0.9f;
    public int reactEvery = 5; public float cosmic = 0; public FloodR flood;
    public Dictionary<string, ElemR> elements = new(); public string[] rules = { }; public string[] attract = { };
    public SeedR[] seeds = { };
    public long metricsEvery = 2000, framesEvery = 0; public int width = 900; public int supersample = 2;

    public static Recipe Load(string fn, string[] overrides)
    {
        var node = JsonNode.Parse(File.ReadAllText(fn), null,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var o in overrides) // --set path.to.key=value
        {
            var kv = o.Split('=', 2); var path = kv[0].Split('.');
            var cur = node; for (int i = 0; i < path.Length - 1; i++) cur = int.TryParse(path[i], out var ix) ? cur[ix] : cur[path[i]];
            JsonNode val; try { val = JsonNode.Parse(kv[1]); } catch { val = kv[1]; }
            if (int.TryParse(path[^1], out var k)) cur[k] = val; else cur[path[^1]] = val;
        }
        return node.Deserialize<Recipe>(new JsonSerializerOptions { IncludeFields = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });
    }
}

/// Rule text:  "A1 + B0 -> A2-B1 @0.1"
///   A,B,Xy  element names (capitalised);  x y z  type variables (same letter = same type)
///   0,1,2.. state;  '+' not bonded to each other;  '-' bonded;  '^' not bonded but sharing a bonded neighbour;  '~' not bonded but connected within 3 bonds
///   single-atom rule: "A3 -> A0 @1e-5"
public class RuleSet
{
    public const int RelFree = 0, RelBond = 1, RelGem = 2, RelNear = 3;
    public struct R { public float p; public ushort sa, sb; public bool bond; public int src; }
    public string[] Types; public int NStates, S; public string[] Text; public long[] Fired;
    public List<R>[] Pair;           // [(rel*S + si)*S + sj]
    public List<R>[] Uni;            // [si]
    public bool HasGem;

    static readonly Regex Side2 = new(@"^([A-Z][a-z]*|[a-z])(\d+)\s*([+\-^~])\s*([A-Z][a-z]*|[a-z])(\d+)$");
    static readonly Regex Side1 = new(@"^([A-Z][a-z]*|[a-z])(\d+)$");

    public RuleSet(string[] types, string[] rules, int minStates)
    {
        Types = types; Text = rules; Fired = new long[rules.Length];
        NStates = Math.Max(minStates, rules.SelectMany(r => Regex.Matches(r.Split('@')[0], @"[A-Za-z](\d+)").Select(m => int.Parse(m.Groups[1].Value) + 1)).DefaultIfEmpty(1).Max());
        S = types.Length * NStates; Pair = new List<R>[4 * S * S]; Uni = new List<R>[S];
        for (int k = 0; k < rules.Length; k++) Add(rules[k], k);
    }

    int T(string t, int[] env)
    {
        if (!char.IsUpper(t[0])) return env[t[0] - 'a'];
        int i = Array.IndexOf(Types, t); return i >= 0 ? i : throw new Exception("unknown element " + t);
    }

    int Id(Match m, int g, int[] env) => T(m.Groups[g].Value, env) * NStates + int.Parse(m.Groups[g + 1].Value);

    static void AddTo(ref List<R> list, R r)
    {
        list ??= new();
        foreach (var o in list) if (o.src == r.src && o.sa == r.sa && o.sb == r.sb) return; // symmetric variable expansion
        list.Add(r);
    }

    void Add(string text, int src)
    {
        var at = text.Split('@'); float p = at.Length > 1 ? float.Parse(at[1]) : 1f;
        var lr = at[0].Split("->"); string left = lr[0].Trim(), right = lr[1].Trim();
        var vars = Regex.Matches(at[0], @"(?<![A-Za-z])([a-z])\d").Select(m => m.Groups[1].Value[0] - 'a').Distinct().ToArray();
        int combos = 1; foreach (var _ in vars) combos *= Types.Length;
        for (int c = 0; c < combos; c++)
        {
            var env = new int[26]; int cc = c; foreach (var v in vars) { env[v] = cc % Types.Length; cc /= Types.Length; }
            var m1 = Side1.Match(left);
            if (m1.Success) { var r1 = Side1.Match(right); AddTo(ref Uni[Id(m1, 1, env)], new R { p = p, sa = (ushort)Id(r1, 1, env), src = src }); continue; }
            var a = Side2.Match(left); var b = Side2.Match(right);
            if (!a.Success || !b.Success) throw new Exception("cannot parse rule: " + text);
            int rel = a.Groups[3].Value switch { "+" => RelFree, "-" => RelBond, "^" => RelGem, _ => RelNear }; if (rel >= RelGem) HasGem = true;
            int i = Id(a, 1, env), j = Id(a, 4, env), i2 = Id(b, 1, env), j2 = Id(b, 4, env); bool bond = b.Groups[3].Value == "-";
            if (i / NStates != i2 / NStates || j / NStates != j2 / NStates) throw new Exception("rule must conserve atom types: " + text);
            AddTo(ref Pair[(rel * S + i) * S + j], new R { p = p, sa = (ushort)i2, sb = (ushort)j2, bond = bond, src = src });
            if (i != j) AddTo(ref Pair[(rel * S + j) * S + i], new R { p = p, sa = (ushort)j2, sb = (ushort)i2, bond = bond, src = src });
        }
    }
}
