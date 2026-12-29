namespace ChemLab;

/// <summary>One comparison: the highest number of molecules within the same time, with and without a few of them at the start.</summary>
/// <param name="Generations">Longest line of exact copies of this molecule in the seeded soup.</param>
/// <param name="Copied">The molecule that was copied from parent to child most often in the seeded soup, or empty.</param>
public sealed record GrowthTrial(int Seed, long Steps, int Placed, int Seeded, int Control, bool Multiplied, int Generations, string Copied)
{
    public int Made => Seeded - Placed;
}

public sealed record GrowthResult(string Molecule, string Form, string Verdict, bool CopiesItself, List<GrowthTrial> Trials);

/// <summary>
/// Finds out by experiment whether a molecule speeds up its own production. A few copies are put into a fresh soup that has
/// the same matter as the recipe, all of it as free atoms. If they multiply, the same soup is run for the same time without
/// them. A molecule that also appears there forms by itself; only one that needs its own kind copies itself.
/// The test knows nothing about the rules and does not care how the copying works.
/// </summary>
public static class GrowthTest
{
    const int Samples = 200;

    /// <summary>The recipe's matter, taken apart into free atoms. Floods are left out: they would remove the few seeds at random.</summary>
    public static Recipe Soup(Recipe recipe, bool keepFloods = false)
    {
        var soup = recipe.Copy();
        var names = recipe.Elements.Keys.ToArray();
        foreach (var molecule in recipe.Molecules)
            foreach (var atom in molecule.Atoms(recipe).SelectMany(part => part)) soup.Elements[names[atom.element]].Count += molecule.Count;
        foreach (var molecule in soup.Molecules) molecule.Count = 0; // still listed, so that all states keep their meaning
        if (!keepFloods) soup.Environment.Flood = null;
        return soup;
    }

    /// <summary>
    /// The molecules of a run that are worth testing: those that were copied from parent to child, then the most common ones.
    /// </summary>
    public static List<string> Candidates(Engine engine, MoleculeAnalysis analysis, int limit) =>
        engine.Family.Copied.Where(c => c.Copies >= 2).Take((limit + 1) / 2).Select(c => c.Species)
            .Concat(analysis.MostCommon(limit).Where(m => m.count >= 3).Select(m => m.name)).Distinct().Take(limit).ToList();

    /// <param name="steps">Give up if the molecule has not multiplied by then.</param>
    public static GrowthTrial Try(Recipe recipe, Specimen specimen, int seed, long steps, int copies = 4)
    {
        var soup = Soup(recipe);
        soup.Seed = seed;
        var counts = soup.Elements.Values.Select(e => e.Count).ToArray();
        // How many could there be if all matter were used?
        int possible = specimen.Elements.GroupBy(e => e).Min(g => counts[g.Key] / g.Count());
        if (possible < 3) return new GrowthTrial(seed, 0, 0, 0, 0, false, 0, "");
        copies = Math.Min(copies, Math.Max(1, possible / 5));
        int target = Math.Min(8 * copies, (copies + possible) / 2);

        var seeded = soup.Copy();
        foreach (int e in specimen.Elements) seeded.Elements.Values.ElementAt(e).Count -= copies;
        using var engine = new Engine(seeded, 1, Enumerable.Repeat(specimen, copies).ToList());
        var (most, at) = Follow(engine, specimen.Name, steps, target);
        // If time ran out, tripling is enough to call it growth.
        bool multiplied = most >= Math.Min(target, 3 * copies);
        int generations = engine.Family.Copied.FirstOrDefault(c => c.Species == specimen.Name)?.Generations ?? 0;
        string copied = engine.Family.Copied.FirstOrDefault(c => c.Generations >= 2)?.Species ?? "";
        if (!multiplied) return new GrowthTrial(seed, engine.Step, copies, most, 0, false, generations, copied);
        using var control = new Engine(soup, 1);
        return new GrowthTrial(seed, at, copies, most, Follow(control, specimen.Name, at, int.MaxValue).most, true, generations, copied);
    }

    /// <summary>
    /// Runs until there are enough molecules of this kind, and returns the highest number and when it was reached. Not the
    /// last one: a stage of a longer process becomes rare again when its raw materials run out.
    /// </summary>
    static (int most, long at) Follow(Engine engine, string name, long until, int enough)
    {
        long interval = Math.Max(1, until / Samples);
        var (most, at) = (0, 0L);
        while (true)
        {
            int count = new MoleculeAnalysis(engine).Species.GetValueOrDefault(name).count;
            if (count > most) (most, at) = (count, engine.Step);
            if (most >= enough || engine.Step >= until) return (most, at);
            engine.Run(Math.Min(interval, until - engine.Step));
        }
    }

    public static GrowthResult Judge(Specimen specimen, List<GrowthTrial> trials)
    {
        var multiplied = trials.Where(t => t.Multiplied).ToList();
        int needed = multiplied.Count(t => t.Control * 4 <= t.Made), alone = multiplied.Count(t => t.Control * 4 >= t.Made * 3);
        // Half-built copies multiply as well, but only because the finished molecule does.
        var stageOf = multiplied.Where(t => t.Generations == 0 && t.Copied != "").GroupBy(t => t.Copied).OrderByDescending(g => g.Count()).FirstOrDefault();
        bool own = stageOf is null || stageOf.Count() * 2 < multiplied.Count;
        string Share(int n) => n == trials.Count ? "" : $" in {n} of {trials.Count} trials";
        string verdict = trials.All(t => t.Placed == 0) ? "too large for the matter in the recipe"
            : multiplied.Count == 0 ? "does not multiply"
            : needed * 2 >= multiplied.Count ? (own ? "copies itself" : $"is a stage in the copying of {stageOf!.Key}") + Share(needed)
            : alone * 2 >= multiplied.Count ? "forms by itself" + Share(alone)
            : "forms by itself, but faster with a seed" + Share(multiplied.Count);
        return new GrowthResult(specimen.Name, specimen.Form, verdict, own && needed * 2 >= trials.Count, trials);
    }

    /// <summary>Tests several molecules at the same time, each with several random seeds.</summary>
    public static List<GrowthResult> Run(Recipe recipe, IReadOnlyList<Specimen> specimens, int seeds, long steps, int copies, int parallel)
    {
        var trials = new GrowthTrial[specimens.Count, seeds];
        Parallel.For(0, specimens.Count * seeds, new ParallelOptions { MaxDegreeOfParallelism = parallel },
            k => trials[k / seeds, k % seeds] = Try(recipe, specimens[k / seeds], 1 + k % seeds, steps, copies));
        return specimens.Select((s, i) => Judge(s, Enumerable.Range(0, seeds).Select(k => trials[i, k]).ToList())).ToList();
    }
}
