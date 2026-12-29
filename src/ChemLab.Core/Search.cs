using System.Globalization;

namespace ChemLab;

/// <summary>One rule set that a search has tried.</summary>
/// <param name="Number">Counts up from 1.</param>
/// <param name="Parent">The chemistry it was made from by changing a few rules; 0 if it is entirely random.</param>
/// <param name="Molecule">The best copied molecule, taken from the soup while there were some; null if there was none.</param>
/// <param name="Proof">What growth tests said about that molecule. Only done if the chemistry would be the best of its niche.</param>
public sealed record Chemistry(int Number, int Parent, IReadOnlyList<string> Rules, Heredity Found, Specimen? Molecule, Proof Proof = Proof.None)
{
    /// <summary>Chemistries in different niches do not compete: by what was proven, by the size of the best copied molecule, and by heredity.</summary>
    public (Proof proof, int size, int bits) Niche => (Proof, Found.BestAtoms switch { < 5 => Found.BestAtoms, < 7 => 5, < 10 => 7, _ => 10 }, Found.Bits switch { < 0.1 => 0, < 0.5 => 1, < 1 => 2, < 2 => 3, _ => 4 });
    /// <summary>Faithful copies of the best molecule; if there is none, a little for anything that was built on a parent.</summary>
    public double Quality => Found.BestCopies > 0 ? Found.BestCopies * Found.BestFidelity : Found.Births / (1.0 + Found.Births);
}

public enum Proof
{
    /// <summary>The molecule did not multiply in a fresh soup, or it does so without a seed.</summary>
    None,
    /// <summary>It needs a seed, but its loose atoms will do: a state spreads from atom to atom.</summary>
    AtomsSpread,
    /// <summary>It multiplies only if whole ones are there: the molecule copies itself.</summary>
    CopiesItself,
}

/// <summary>
/// Looks for rule sets in whose soups molecules copy themselves. The first molecules come from accidents only: from random
/// chains at the start of the recipe or from environment.mutation. The search knows nothing about how copying could work.
/// It keeps the best chemistry of every niche and makes new ones by changing the rules of those.
/// </summary>
public sealed class Search(Recipe recipe, RuleSpace space, int seed)
{
    /// <summary>Chemistries that are tried before the next ones are chosen. Fixed, so that the result does not depend on the number of threads.</summary>
    const int Batch = 48;
    const float ShareOfRandom = 0.1f;
    /// <summary>Growth tests cost more than the soup itself, so molecules with fewer copies are left out.</summary>
    const int WorthTesting = 5;

    readonly SortedDictionary<(Proof proof, int size, int bits), Chemistry> best = [];
    /// <summary>The best chemistry of each niche.</summary>
    public IEnumerable<Chemistry> Best => best.Values;

    /// <param name="guided">If false, all chemistries are entirely random.</param>
    /// <param name="tried">Called for each chemistry, in order.</param>
    public void Run(int count, bool guided, int parallel, Action<Chemistry>? tried = null)
    {
        for (int first = 1; first <= count; first += Batch)
        {
            var plans = new List<(int parent, List<string> rules)>();
            var niches = best.Values.ToList();
            for (int number = first; number < Math.Min(first + Batch, count + 1); number++)
            {
                var random = new Sequence(Noise.Key(seed, number, 20));
                Chemistry Any(ref Sequence r) => niches[(int)(r.Next() * niches.Count)];
                if (guided && number == 1 && recipe.Rules.Count > 0) { plans.Add((0, recipe.Rules)); continue; }
                if (!guided || niches.Count == 0 || random.Next() < ShareOfRandom) { plans.Add((0, space.New(ref random))); continue; }
                var parent = Any(ref random);
                plans.Add((parent.Number, space.Change(parent.Rules, Any(ref random).Rules, ref random)));
            }
            var results = new Chemistry[plans.Count];
            Parallel.For(0, plans.Count, new ParallelOptions { MaxDegreeOfParallelism = parallel },
                k =>
                {
                    var c = Try(recipe, plans[k].rules, seed) with { Number = first + k, Parent = plans[k].parent };
                    results[k] = c.Molecule is not null && c.Found.BestCopies >= WorthTesting && Enum.GetValues<Proof>().Any(p => IsBest(c with { Proof = p })) ? c with { Proof = Prove(c) } : c;
                });
            foreach (var c in results)
            {
                if (IsBest(c)) best[c.Niche] = c;
                tried?.Invoke(c);
            }
        }
    }

    bool IsBest(Chemistry c) => c.Quality > 0 && (!best.TryGetValue(c.Niche, out var champion) || c.Quality > champion.Quality);

    /// <summary>Up to three trials without accidents and floods, two of which must agree. Its children must be mostly of its own kind.</summary>
    Proof Prove(Chemistry c)
    {
        var soup = recipe.Copy();
        soup.Rules = [.. c.Rules];
        int whole = 0, atoms = 0, trials = 0;
        while (whole < 2 && atoms < 2 && trials - whole - atoms < 2)
        {
            var trial = GrowthTest.Try(soup, c.Molecule!, seed + 1000 * ++trials, recipe.Steps);
            if (trial.Copied != c.Molecule!.Name || !trial.NeedsSeed) continue;
            if (trial.NeedsWhole) whole++; else atoms++;
        }
        return whole == 2 ? Proof.CopiesItself : atoms == 2 || whole + atoms >= 2 ? Proof.AtomsSpread : Proof.None;
    }

    public const string Header = "number,parent,births,copies,bits,best,bestAtoms,bestCopies,bestFidelity,generations,kinds,proof,rules";
    /// <summary>One line of search.csv. The rules are separated by semicolons.</summary>
    public static string Row(Chemistry c) => string.Create(CultureInfo.InvariantCulture,
        $"{c.Number},{c.Parent},{c.Found.Births},{c.Found.Copies},{c.Found.Bits:0.###},{c.Found.Best},{c.Found.BestAtoms},{c.Found.BestCopies},{c.Found.BestFidelity:0.###},{c.Found.Generations},{c.Found.Kinds},{c.Proof switch { Proof.CopiesItself => "copies itself", Proof.AtomsSpread => "atoms spread", _ => "" }},{string.Join("; ", c.Rules)}");

    /// <summary>Runs one soup and looks at what was copied in it.</summary>
    public static Chemistry Try(Recipe recipe, IReadOnlyList<string> rules, int seed)
    {
        var soup = recipe.Copy();
        soup.Rules = [.. rules];
        var (heredity, found) = Look(soup, seed);
        return new Chemistry(0, 0, rules, heredity, found.GetValueOrDefault(heredity.Best));
    }

    static (Heredity heredity, Dictionary<string, Specimen> found) Look(Recipe recipe, int seed)
    {
        const int Looks = 10;
        var soup = recipe.Copy();
        soup.Seed = seed;
        using var engine = new Engine(soup, 1);
        var found = new Dictionary<string, Specimen>();
        var events = new List<FamilyEvent>();
        for (int look = 1; look <= Looks; look++)
        {
            engine.Run(soup.Steps * look / Looks - engine.Step);
            events.AddRange(engine.Family.TakeEvents());
            if (events.Count == 0 && look * 2 >= Looks) break; // most rule sets never build anything on a parent
            var copied = engine.Family.Copied.Where(c => c.Generations >= 2).Take(12).ToList();
            if (copied.Count == 0) continue;
            var analysis = new MoleculeAnalysis(engine);
            foreach (var c in copied)
                if (analysis.Species.ContainsKey(c.Species)) found[c.Species] = Specimen.MostCommon(engine, analysis, c.Species)!;
        }
        return (Heredity.Of(events), found);
    }
}
