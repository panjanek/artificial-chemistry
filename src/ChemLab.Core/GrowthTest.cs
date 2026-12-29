namespace ChemLab;

/// <summary>One comparison: the highest number of molecules within the same time, with and without a few of them at the start.</summary>
/// <param name="Loose">The highest number if the soup starts with the same atoms in the same states, but not bonded to each other.</param>
/// <param name="Generations">Longest line of exact copies of this molecule in the seeded soup.</param>
/// <param name="Copied">The molecule that was copied from parent to child most often in the seeded soup, or empty.</param>
public sealed record GrowthTrial(int Seed, long Steps, int Placed, int Seeded, int Control, int Loose, bool Multiplied, int Generations, string Copied)
{
    public int Made => Seeded - Placed;
    /// <summary>It multiplied, but only if there was one at the start.</summary>
    public bool NeedsSeed => Multiplied && Control * 4 <= Made;
    /// <summary>And its atoms alone were not enough.</summary>
    public bool NeedsWhole => NeedsSeed && Loose * 4 <= Made;
}

/// <param name="Company">Molecules that were in both soups from the start, such as "EBF x55"; empty if there were none.</param>
public sealed record GrowthResult(string Molecule, string Form, string Company, string Verdict, bool CopiesItself, List<GrowthTrial> Trials);

/// <summary>Other molecules that a molecule may need, such as the prey of a predator.</summary>
public sealed record Companion(Specimen Molecule, int Count)
{
    public override string ToString() => $"{Molecule.Name} x{Count}";
}

/// <summary>
/// Finds out by experiment whether a molecule speeds up its own production. A few copies are put into a fresh soup that has
/// the same matter as the recipe, all of it as free atoms. If they multiply, the same soup is run for the same time without
/// them. A molecule that also appears there forms by itself; only one that needs its own kind copies itself. In a third soup
/// the molecules are taken apart. If that works as well, it is a state that spreads from atom to atom, and not the molecule.
/// Some molecules live on others. For them, both soups can contain companions as well.
/// The test knows nothing about the rules and does not care how the copying works.
/// </summary>
public static class GrowthTest
{
    const int Samples = 200;

    /// <summary>
    /// The recipe's matter, taken apart into free atoms. Floods are left out, because they would remove the few seeds at random,
    /// and so are accidents that change states, because they could make a seed in the soup that must not have any.
    /// </summary>
    public static Recipe Soup(Recipe recipe, bool keepEnvironment = false)
    {
        var soup = recipe.Copy();
        var names = recipe.Elements.Keys.ToArray();
        foreach (var molecule in recipe.Molecules)
            foreach (var atom in molecule.Atoms(recipe).SelectMany(part => part)) soup.Elements[names[atom.element]].Count += molecule.Count;
        foreach (var molecule in soup.Molecules) molecule.Count = 0; // still listed, so that all states keep their meaning
        if (!keepEnvironment) (soup.Environment.Flood, soup.Environment.Mutation) = (null, 0);
        return soup;
    }

    /// <summary>
    /// The molecules of a run that are worth testing: those that were copied from parent to child, then the most common ones.
    /// </summary>
    public static List<string> Candidates(Engine engine, MoleculeAnalysis analysis, int limit) =>
        engine.Family.Copied.Where(c => c.Copies >= 2).Take((limit + 1) / 2).Select(c => c.Species)
            .Concat(analysis.MostCommon(limit).Where(m => m.count >= 3).Select(m => m.name)).Distinct().Take(limit).ToList();

    /// <summary>Up to four molecules that were copied over at least two generations, as many as there are now.</summary>
    public static List<Companion> Copied(Engine engine, MoleculeAnalysis analysis) =>
        engine.Family.Copied.Where(c => c.Generations >= 2 && analysis.Species.ContainsKey(c.Species)).Take(4)
            .Select(c => new Companion(Specimen.MostCommon(engine, analysis, c.Species)!, analysis.Species[c.Species].count)).ToList();

    /// <summary>Reduces the numbers in proportion if the companions would use more than half of an element, so that enough is left as food.</summary>
    static List<Companion> LeaveFood(Recipe recipe, IEnumerable<Companion> company)
    {
        var counts = Soup(recipe).Elements.Values.Select(e => e.Count).ToArray();
        var list = company.ToList();
        double share = list.SelectMany(c => c.Molecule.Elements.Select(e => (e, c.Count))).GroupBy(x => x.e).Select(g => 0.5 * counts[g.Key] / g.Sum(x => x.Count)).Append(1).Min();
        return list.Select(c => c with { Count = Math.Max(1, (int)(share * c.Count)) }).ToList();
    }

    /// <param name="steps">Give up if the molecule has not multiplied by then.</param>
    /// <param name="company">Placed in the soup with and without the molecule.</param>
    public static GrowthTrial Try(Recipe recipe, Specimen specimen, int seed, long steps, int copies = 4, IReadOnlyList<Companion>? company = null)
    {
        var soup = Soup(recipe);
        soup.Seed = seed;
        var others = (company ?? []).SelectMany(c => Enumerable.Repeat(c.Molecule, c.Count)).ToList();
        Take(soup, others);
        var counts = soup.Elements.Values.Select(e => e.Count).ToArray();
        // How many could there be if all matter were used?
        int possible = specimen.Elements.GroupBy(e => e).Min(g => counts[g.Key] / g.Count());
        if (possible < 3) return new GrowthTrial(seed, 0, 0, 0, 0, 0, false, 0, "");
        copies = Math.Min(copies, Math.Max(1, possible / 5));
        int target = Math.Min(8 * copies, (copies + possible) / 2);

        var seeded = soup.Copy();
        var own = Enumerable.Repeat(specimen, copies).ToList();
        Take(seeded, own);
        using var engine = new Engine(seeded, 1, [.. others, .. own]);
        var (most, at) = Follow(engine, specimen.Name, steps, target);
        // If time ran out, tripling is enough to call it growth.
        bool multiplied = most >= Math.Min(target, 3 * copies);
        int generations = engine.Family.Copied.FirstOrDefault(c => c.Species == specimen.Name)?.Generations ?? 0;
        string copied = engine.Family.Copied.FirstOrDefault(c => c.Generations >= 2)?.Species ?? "";
        if (!multiplied) return new GrowthTrial(seed, engine.Step, copies, most, 0, 0, false, generations, copied);
        using var control = new Engine(soup, 1, others);
        using var loose = new Engine(seeded, 1, [.. others, .. own.SelectMany(m => m.Apart())]);
        return new GrowthTrial(seed, at, copies, most, Follow(control, specimen.Name, at, int.MaxValue).most, Follow(loose, specimen.Name, at, int.MaxValue).most, true, generations, copied);
    }

    /// <summary>Removes the free atoms from which these molecules could be built.</summary>
    static void Take(Recipe soup, IEnumerable<Specimen> molecules)
    {
        var elements = soup.Elements.Values.ToArray();
        foreach (int e in molecules.SelectMany(m => m.Elements))
            if (--elements[e].Count < 0) throw new RecipeException($"the recipe does not have enough {soup.Elements.Keys.ElementAt(e)} for that many molecules");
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

    /// <param name="onlyInCompany">The molecule has already been tested without the companions and did not multiply.</param>
    public static GrowthResult Judge(Specimen specimen, List<GrowthTrial> trials, IReadOnlyList<Companion>? company = null, bool onlyInCompany = false)
    {
        string names = string.Join(" and ", (company ?? []).Select(c => c.Molecule.Name));
        string together = names == "" ? "" : onlyInCompany ? $", but only together with {names}" : $", together with {names}", present = names == "" ? "" : $" where {names} is present";
        var multiplied = trials.Where(t => t.Multiplied).ToList();
        int needed = multiplied.Count(t => t.NeedsSeed), alone = multiplied.Count(t => t.Control * 4 >= t.Made * 3);
        int spreads = multiplied.Count(t => t.NeedsSeed && !t.NeedsWhole);
        // Half-built copies multiply as well, but only because the finished molecule does.
        var stageOf = multiplied.Where(t => t.Generations == 0 && t.Copied != "").GroupBy(t => t.Copied).OrderByDescending(g => g.Count()).FirstOrDefault();
        bool own = stageOf is null || stageOf.Count() * 2 < multiplied.Count;
        string Share(int n) => n == trials.Count ? "" : $" in {n} of {trials.Count} trials";
        string verdict = trials.All(t => t.Placed == 0) ? "too large for the matter in the recipe"
            : multiplied.Count == 0 ? "does not multiply" + (names == "" ? "" : onlyInCompany ? $", alone or together with {names}" : together)
            : needed * 2 >= multiplied.Count && spreads * 2 >= needed ? "comes from a state that spreads: its loose atoms do the same" + Share(spreads) + together
            : needed * 2 >= multiplied.Count ? (own ? "copies itself" : $"is a stage in the copying of {stageOf!.Key}") + Share(needed) + together
            : alone * 2 >= multiplied.Count ? "forms by itself" + present + Share(alone)
            : "forms by itself" + present + ", but faster with a seed" + Share(multiplied.Count);
        return new GrowthResult(specimen.Name, specimen.Form, string.Join(", ", company ?? []), verdict, own && needed * 2 >= trials.Count && spreads * 2 < needed, trials);
    }

    /// <summary>Tests several molecules at the same time, each with several random seeds.</summary>
    /// <param name="company">Molecules to place in every soup as well.</param>
    /// <param name="copied">
    /// Molecules that were copied in the run, see <see cref="Copied"/>. One of them that does not multiply alone obviously
    /// did so in the run, so it is tested again together with the others.
    /// </param>
    public static List<GrowthResult> Run(Recipe recipe, IReadOnlyList<Specimen> specimens, int seeds, long steps, int copies, int parallel,
        IReadOnlyList<Companion>? company = null, IReadOnlyList<Companion>? copied = null)
    {
        var results = Test(specimens.Select(s => (s, company ?? [])).ToList(), false);
        var again = new List<(int index, List<Companion> others)>();
        for (int i = 0; i < specimens.Count; i++)
        {
            var others = (copied ?? []).Where(c => c.Molecule.Name != specimens[i].Name).ToList();
            bool tried = results[i].Trials.Any(t => t.Placed > 0), wasCopied = others.Count < (copied?.Count ?? 0);
            if (tried && wasCopied && others.Count > 0 && !results[i].Trials.Any(t => t.Multiplied)) again.Add((i, LeaveFood(recipe, others)));
        }
        var second = Test(again.Select(a => (specimens[a.index], (IReadOnlyList<Companion>)a.others)).ToList(), true);
        for (int i = 0; i < again.Count; i++) results[again[i].index] = second[i];
        return results;

        List<GrowthResult> Test(List<(Specimen molecule, IReadOnlyList<Companion> company)> tests, bool onlyInCompany)
        {
            var trials = new GrowthTrial[tests.Count, seeds];
            foreach (var t in tests) Take(Soup(recipe), t.company.SelectMany(c => Enumerable.Repeat(c.Molecule, c.Count))); // is there enough matter?
            Parallel.For(0, tests.Count * seeds, new ParallelOptions { MaxDegreeOfParallelism = parallel },
                k => trials[k / seeds, k % seeds] = Try(recipe, tests[k / seeds].molecule, 1 + k % seeds, steps, copies, tests[k / seeds].company));
            return tests.Select((t, i) => Judge(t.molecule, Enumerable.Range(0, seeds).Select(k => trials[i, k]).ToList(), t.company, onlyInCompany)).ToList();
        }
    }
}
