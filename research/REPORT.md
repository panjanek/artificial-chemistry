# Artificial chemistry: findings, design and roadmap

29 December 2026. Based on a review of `legacy/`, a literature check, and about 40 runs of a throwaway prototype (`research/prototype`, about 500 lines of C#, no packages).

**Update, same day:** step 1 of the roadmap is built, including most of the speed work. Section 11 has the results. Step 2, pictures and videos, followed (section 12), and then step 3, the tools for exploration (section 13). Sections 4 and 6 were corrected with more seeds and measurements on an idle machine; corrections are marked.

## 1. Recommendations

| Question | Recommendation | Main evidence |
|---|---|---|
| Rules as text or C#? | **Text rules inside the recipe**, compiled to a lookup table. No C# plug-ins at first. | Every chemistry below, including your catalyst example (4 rules) and a replicator (9 rules), fitted in one line per rule. |
| What may a rule see? | Two atoms (type + state), whether they are bonded, and a **short-range context** ("connected within 3 bonds"). Never the whole molecule. | The published replicator jammed without the context and worked with it (section 4.2). |
| 2D or 3D? | One engine with `dim: 2` or `3`. **Start in 2D** for cells and visuals. Use 3D for self-assembling lipids and when strands block each other. | Section 5. 2D is not automatically cheaper. |
| GPU? | **CPU. A GPU version is not worth building for this machine now.** *(corrected)* | Section 6: the finished CPU engine beats a simple GPU version from 10,000 atoms up. |
| Language | C# / .NET 10, console only, software renderer | An 800-pixel frame costs about 60 ms on one core, with no window or graphics driver involved. |

The long-term goals look reachable with purely local rules. In small, partly designed form, the prototype already shows template replication, selection, predation, and membranes that grow while strands replicate inside. What it does **not** show is any of these arising from an unseeded soup, or cells dividing.

![Chemistries](media/fig1-chemistries.png)

Videos: [cell-growth.mp4](media/cell-growth.mp4), [predator-prey.mp4](media/predator-prey.mp4)

## 2. What the legacy application does

It is a WPF + OpenGL 4.3 application. Compute shaders bin the atoms into a 3D grid and integrate forces. Every 100 steps the atoms are copied to the CPU, where C# classes decide which bonds form or break.

**Worth keeping as ideas:** grid binning, sphere-impostor rendering, separate force settings for same-molecule and other-molecule pairs, colouring the grid so that threads do not collide, and saving settings as JSON.

**Problems to avoid:**

| Problem | Where | Consequence |
|---|---|---|
| Cutoff of 60 with bonds of 3 and forces that end at 40 | [Simulation.cs:82](../legacy/Chemistry3D/Models/Simulation.cs#L82) | With default settings about 330 candidates are checked per atom, of which about 13 interact. |
| The CPU waits for the GPU on every step (cell counts are read back) | [SolverProgram.cs:154](../legacy/Chemistry3D/Gpu/SolverProgram.cs#L154) | The GPU is never kept busy. |
| One step per user-interface callback | [MainWindow.xaml.cs:103](../legacy/Chemistry3D/MainWindow.xaml.cs#L103) | Speed is tied to the display. |
| Speed is pushed up or down artificially | [solver.comp:346](../legacy/Chemistry3D/shaders/solver.comp#L346) | There is no real temperature, so equilibrium and rates mean little. |
| The flattening force has no counter-force | [solver.comp:305](../legacy/Chemistry3D/shaders/solver.comp#L305) | Molecules can propel themselves. |
| Reaction chance is rolled per grid cell, not per pair | [ChemistryBase.cs:340](../legacy/Chemistry3D/Chemistries/ChemistryBase.cs#L340) | Whole regions react or pause together. |
| Unseeded random generators per thread | [ChemistryBase.cs:486](../legacy/Chemistry3D/Chemistries/ChemistryBase.cs#L486) | Runs cannot be repeated. |
| Marking a whole molecule as "reacted" crosses the thread partitions | [ChemistryBase.cs:425](../legacy/Chemistry3D/Chemistries/ChemistryBase.cs#L425) | Race condition for large molecules. |
| Rules count atoms in the whole molecule | [HydroCarbonPolimerization.cs:125](../legacy/Chemistry3D/Chemistries/HydroCarbonPolimerization.cs#L125) | An atom "knows" about distant atoms. That is scripting rather than emergence, and it is expensive. |

## 3. Literature that matters here

- **Hutton 2002, Squirm3** ([paper](https://faculty.cc.gatech.edu/~turk/bio_sim/articles/hutton_rep_molecules.pdf)). Atoms have a type and a state, and eight local pair rules copy any strand `e8-…-f1`. Periodic "floods" that replace half of the world gave selection, always towards the shortest strand. With rare random state changes, replicators appeared from an unseeded soup after about 400,000 iterations. The author names the missing piece: selection only ever favoured shorter molecules.
- **Hutton 2007, cells** ([source code](https://github.com/timhutton/squirm3)). A membrane ring with a genome that copies itself and divides. The code uses more than 40 rules, some of them with three atoms. I read the code, not the paper.
- **Cabaret 2023–24, self-reproducing vesicles** ([arXiv 2311.10761](https://arxiv.org/html/2311.10761v2)). Only four particle types and two reactions in 2D give vesicles that grow, repair themselves and split. It has no heredity, and the paper gives almost no numbers.
- **Cooke, Kremer, Deserno 2005, lipids** ([arXiv cond-mat/0502418](https://ar5iv.labs.arxiv.org/html/cond-mat/0502418)). One head and two tail beads self-assemble into 3D membranes without simulated water. Good parameters are listed there.
- **Parasites and space** (Takeuchi and Hogeweg, [2009](https://pmc.ncbi.nlm.nih.gov/articles/PMC2757730), [2008](https://pmc.ncbi.nlm.nih.gov/articles/PMC2390529); search summaries only). Replicators survive parasites when they form spatial patterns or live in compartments. This argues against stirring the system too well.
- **ASAL 2024** ([arXiv 2412.17799](https://arxiv.org/html/2412.17799v2); search summary only). Uses vision-language models to search for interesting artificial-life simulations. Your plan of having Claude look at frames is a hands-on version of this.

## 4. Experiments

Units: atom diameter = 1, temperature = 1, time step = 0.02. Systems had 450–2,100 atoms. Recipes are in `research/recipes`.

### 4.1 Simple chemistries

| Recipe | Result |
|---|---|
| 01 catalytic chain (your example) | Works with 4 rules. Six catalysts grew six unbranched chains of 127–169 atoms and used 99% of the material. |
| 02 living polymer, one rule | Chains **and** 37 closed rings, from triangles upwards. Rings were not in the rules. |
| 03 branching gel, reversible bonds | Large networks with about 230 loops in total. The largest holds 21–79% of all atoms, depending on the seed *(corrected: 79% was one lucky seed)*. |
| 05 lipid-like `H-T-T` | 3D: disc-shaped bilayer patches. 2D: shapeless blobs for all three settings tried. |

Your example, as a recipe:

```
B0 + A0 -> B1-A2        catalyst picks up the first A (A2 = chain end)
B1 + A0 -> B2-A1        a second A docks on the same B
A1 ^ A2 -> A2-A3        both hang on the same B: they bond (triangle), the new A becomes the end
B2-A3   -> B1+A4        the old end lets go of B; repeat
```

### 4.2 Self-replication: the most useful result

One 4-atom strand (`E-A-B-F`) was placed in a soup of 1,500 free atoms.

| Rules | Space | Copies made | Seeds |
|---|---|---|---|
| Hutton's 8 rules as published | 2D | usually jams (16 of 22); otherwise falls apart into short mutants such as `EF` (6 of 22). Faithful copies never win. *(corrected)* | 22, both engines |
| + context: R4 only joins atoms within 3 bonds | 2D | 2 of 3 jam on the first copy; the third made 7 clean copies and 68 frozen ones | 3 |
| + context + **proofreading** (a wrongly placed atom can fall off) | 2D | **249, all correct**, until food ran out | 3 of 3 |
| + context, no proofreading | 3D | **249–251** | 2 of 2 |
| Hutton's 8 rules as published | 3D | replicates but **mutates** (`EF`, `EBF`, `EAF`, …) | 1 run |

There were two separate causes of failure:

1. **Cross-talk.** Two neighbouring copies bond to each other, because the rule cannot tell "my copy" from "the neighbour's copy". A small local context fixes it.
2. **Wrong side.** In 2D a new atom can attach on the opposite side of the template and cannot swing around it. In 3D it can. In 2D, making the attachment reversible repairs it.

Cross-talk is also a natural source of mutation. The published rules in 3D produced shorter variants on their own, and `EF` became the most common. That makes error rate something to tune, not just to remove.

### 4.3 Selection, predation, cells

These are partly designed: I wrote the rules and placed the first molecules.

- **Selection** (09). Eight long strands (`EABCDF`) against two short ones (`EAF`), with floods. The short one won in all 3 seeds, and the long one was extinct within 120,000 steps each time.
- **Predation** (10). Strands containing G break up strands containing B, and the pieces become food. Prey rose from 12 to 120, then fell to 0 while predators rose from 4 to 208.
  **Control:** without the attack rule, prey wins 244 to 10 (2 seeds each). So predators win *because* they attack. They wiped out the prey, so coexistence still has to be found.
- **Cells** (11). Ring membranes let free atoms through and keep strands in. They grew from 50 to 95–142 atoms while one strand inside became 40–56.
  With fast membrane growth, 2 of 8 membranes tore open, because two insertions next to each other cut the ring. With slower growth they still tear sometimes: at least 8 of 40 in the prototype and 4 of 44 in the new engine *(corrected: the first 0 of 8 was luck)*. In runs where all four stayed closed, 0–35 of about 205 strands were outside, so some do get through.

### 4.4 Automatic search for chemistries

A script invented 27 random rule sets and scored each one by "many identical copies of molecules with 4 or more atoms". Working replicators score 0.66 and jammed ones 0. The best random chemistry scored 0.95, but it only made 108 copies of `ABBA` that then stopped. That is self-assembly, not replication.

So the approach works technically, but the score also needs a **growth test**: does the molecule speed up its own production? (It exists now, see section 13.) Nine of the 27 runs were cut short by the busy machine, so treat this as a proof of concept only.

## 5. 2D or 3D

![2D vs 3D](media/fig2-2d-vs-3d.png)

| | 2D | 3D |
|---|---|---|
| Membrane for a cell | A ring of about 50–100 atoms | A closed shell, likely thousands of atoms |
| Lipids assembling by themselves | Not achieved | Bilayer discs formed quickly; closed vesicles not reached in my short runs |
| Strands blocking each other | A real problem; needs proofreading | Solved by the extra dimension |
| CPU time to 125 replicator copies | 4.8–5.5 s | **2.2–2.3 s** |
| CPU time per step, lipids | 0.19 ms (1,260 atoms) | 1.9 ms (1,800 atoms) |
| Reading a frame | Everything is visible | Atoms hide each other |

The replicator comparison is not like for like: the 3D runs had a different density and did not need proofreading. It still shows that "2D is faster" does not hold in general, because slower chemistry can cancel the cheaper steps.

## 6. CPU or GPU

Measured on the idle machine, microseconds per step. "Simple" is the same basic algorithm on both sides, without neighbour lists. GPU: Intel Arc 140T (integrated), without any read-back between steps. The last columns are the finished engine from step 1, which also computes bonds and reactions.

| Case | Atoms | Simple, 16 threads | Simple, GPU | **New engine, 1 thread** | **New engine, 12 threads** |
|---|---|---|---|---|---|
| 2D, short range | 10,000 | 222 | 67 | 168 | **37** |
| 2D, short range | 50,000 | 1,156 | 292 | 859 | **149** |
| 2D, short range | 200,000 | 5,389 | 1,630 | 4,684 | **730** |
| 3D, short range | 50,000 | 2,446 | 454 | 1,622 | **293** |
| 3D, lipids | 50,000 | 10,334 | 1,913 | 2,942 | **538** |

- With equal, simple algorithms the GPU is 3–5 times faster than 16 threads. Neighbour lists, a better memory layout and vector instructions gain more than that on the CPU.
- A GPU version with the same refinements would be faster again, but it is much more work, and small systems gain little. For exploration, many small runs side by side are the better use of this machine.
- A separate graphics card would change the comparison. The rule format is a plain table, and reactions use a "both atoms must choose each other" scheme that does not depend on order, so both could still move to a GPU without changing recipes.

## 7. Rule language

I recommend text over C# because rules as data can be varied from the command line, generated and mutated by a script, stored with the results, checked before a run, and later uploaded to a GPU. They also cannot cheat by looking at a whole molecule. The cost is that unusual ideas need a language extension. If that happens often, add a C# hook then.

```
A0 + B0 -> A1-B1 @0.1      not bonded -> bonded, with probability per attempt
A1-B1   -> A0 + B0 @1e-4   bond breaks
A1 ^ A2 -> A2-A3           not bonded, but both bonded to the same atom
x3 ~ y6 -> x2-y3           connected within 3 bonds; x, y = any type (same letter = same type)
A5      -> A0 @0.01        change by itself
A1-B1 + C0 -> A0 + B1-C1   three atoms, added in step 3
```

Extensions the experiments showed to be needed:

1. **Three-atom rules** — done. `a:M1-b:M1 + c:M0 -> a:M1-c:M1-b:M1` inserts an atom in one move, and membranes no longer tear (section 13).
2. **State sets**, `y{1-9}` or `y*`. The predator needed nine nearly identical lines.
3. **"Not connected nearby"** as a condition, so an enzyme does not attack its own molecule.
4. **Named states** (`A.end` instead of `A2`), to keep larger chemistries readable.

Attraction, stiffness and number of bonds per element are physical settings in the recipe, not rules.

## 8. The new application

The design as proposed. All of it exists now, with `family.csv` in place of `events.bin`; the [README](../README.md) describes how to use it. Step 3 added `growth` and `family`.

```
chemlab run recipe.json [--set kT=1.2] [--seed 7] [--out runs/x]    simulate
chemlab resume runs/x --steps 1e6                                   continue from a snapshot
chemlab sweep recipe.json --vary kT=0.8..1.4:4 --seeds 5            many runs in parallel + one summary table
chemlab check recipe.json                                           validate and expand rules, list unreachable states
chemlab render runs/x --follow largest --size 1920x1080             single images, any moment of the run
chemlab video runs/x                                                MP4 through ffmpeg
chemlab bench                                                       speed test
```

**Recipe (JSON with comments):** space, physics, elements, attractions, starting molecules, rules, environment (food supply, floods, mutation), outputs, stop conditions. Unknown fields must be an error.

**One folder per run:**

| File | Content |
|---|---|
| `recipe.json` | The exact settings after overrides, plus seed and program version |
| `summary.json` | Final numbers and warnings. Claude reads this first. |
| `metrics.csv` | Bonds, sizes, rings, temperature and reaction rate over time |
| `species.csv` | Count of each distinct molecule over time |
| `family.csv` | Births and ends, for family trees of replicators. Replaces the planned list of every reaction, which would be larger and is not needed: any run can be repeated exactly. |
| `snapshots/` | Full state, for resuming and re-rendering |
| `frames/`, `sheet.png` | Images, and one overview sheet of the whole run |

**Engine:** separate arrays per property, neighbour lists rebuilt only when atoms have moved far enough, a proper thermostat (Langevin), reactions every 5th step, and a fixed seed that gives identical results for any thread count.

**Projects:** `ChemLab.Core` (rules, physics, analysis), `ChemLab.Render`, `ChemLab.Cli`, `ChemLab.Tests`.

### Improvements over the original idea

- **Separate simulation from rendering.** Decide on cameras, colours and moments after the run. (As built, the run is recalculated for this; see section 12.)
- **Keep matter flowing.** Every closed replicator run stopped when food ran out. Evolution needs decay, floods or a food supply as a standard recipe section.
- **Always run controls.** Compare against the same recipe with one rule removed, over several seeds. That is how the predator result became trustworthy.
- **Check claims geometrically.** The torn membranes looked fine in the picture; only a test showed the leak.
- **Give sequences a function.** With replication speed as the only advantage, the shortest strand always wins. Longer genomes need letters that *do* something, such as attack, defend or build membrane.

## 9. Roadmap

| Step | Content | Done when |
|---|---|---|
| **1. Core** — done, see section 11 | New solution, rule parser + `check`, 2D/3D physics, `run`, metrics, species, snapshots, tests | Recipes 01–03 and 08 give the results above; the same seed gives an identical run |
| **2. Pictures** — done, see section 12 | `render`, `video`, overview sheet, colouring by molecule or state, 3D depth cues | One command turns a run into an MP4 |
| **3. Exploration** — done, see section 13 | `sweep`, controls, growth test, family trees, three-atom rules. The other extensions in section 7 are still open. | Replicators are detected automatically without naming them |
| **4. Speed** — done with step 1 | Multi-threading, vectorised forces, final benchmark, decision on a GPU backend | Measured on an idle machine |
| **5. Evolution** | Food supply, tunable mutation, letters with functions, predators and prey that coexist | A longer strand beats a shorter one because of what it does |
| **6. Cells** | Membrane material made by the genome, growth, division; then an inner compartment as a nucleus | A cell divides and both halves carry a genome |
| **7. Emergence** | Random and guided search, unseeded soups, long runs | A replicator nobody designed |

Cell division (6) and undesigned replicators (7) are open research; the literature shows both are possible in similar systems.

**Chemistries to try next (not tested yet):** alternating copolymers (`ABAB`), rings of a fixed size through stiffness, stars around a multi-bond centre, a two-molecule cycle in which each helps make the other, vesicles that produce their own lipids (Cabaret), and hydrogen-bond-like weak pairing between strands.

## 10. Limits, and how to repeat this

- Small systems, short runs, and mostly one to three seeds per result. Three claims had to be corrected once I ran more seeds, so treat the others with the same number of seeds as provisional.
- The prototype is for research only and should not become the application. It is single-threaded and has almost no error handling.

Build and run (from `research/`):

```powershell
dotnet build prototype -c Release -o work/bin
```
```powershell
work/bin/chemlab.exe run recipes/11-cell.json --out work/out/cell --set framesEvery=4000
```

Repeat the CPU/GPU benchmark (about a minute):

```powershell
dotnet run --project gpubench -c Release -- 1.0
```

## 11. Step 1: what was built and checked

`src/ChemLab.Core` (rules, physics, analysis), `src/ChemLab.Cli` (the `chemlab` program) and `tests/ChemLab.Tests`. The recipes in `recipes/` use the new format and are renumbered: 04 is the lipid recipe, and 05–10 are the old 06–11.

**Chemistry.** All recipes were run at full length with three seeds:

| Recipe | New engine | Prototype |
|---|---|---|
| 01 catalytic chain | 6 chains, 4–8 of 906 atoms left over | 6 chains, 99% used |
| 02 living polymer | 31–38 rings, 0–1 free atoms | 37 rings |
| 03 branching gel (7 seeds) | largest network 322–1,159 atoms, 224–236 loops | 342–1,191 atoms, 219–235 loops (5 seeds) |
| 07 replicator with proofreading | 245–249 copies, 3 of 3 seeds | 249, 3 of 3 |
| 08 selection | the short strand wins, 3 of 3 | 3 of 3 |
| 09 predator, and control | prey extinct 3 of 3; without the attack, prey takes everything 3 of 3 | same outcome |
| 10 cell (11 seeds) | 40 of 44 membranes closed | at most 32 of 40 |

**Physics.** Forces agree with a slow reference that checks every pair. Diffusion agrees with theory within 6%. The temperature averages 1.00–1.035 instead of 1; the excess comes from the time step and stiff bonds.

**Repeatability.** The same recipe and seed give byte-identical files with 1 to 16 threads, and a resumed run equals an uninterrupted one.

**Speed**, one run at a time on the idle machine, microseconds per step:

| Recipe | Atoms | Prototype | New, 1 thread | New, 4 threads |
|---|---|---|---|---|
| 01 catalytic chain | 906 | 26 | 13 | 8 |
| 07 replicator | 1,504 | 51 | 27 | 14 |
| 03 branching gel | 1,500 | 67 | 40 | 18 |
| 04 lipids in 3D | 1,800 | 1,077 | 174 | 72 |

What helped most:

- Storing x, y, z and the element of an atom together, so one load fetches a whole neighbour. This cut the force time by more than half.
- Finding neighbours in contiguous rows of sorted atoms, eight at a time.
- A thread pool that waits for finished work instead of for every thread. Before that, one paused thread could make a step 30 times slower.

Using all 16 cores is often slower than using 12, so the program leaves some free. When starting several runs at once, use `--threads 1`.

## 12. Step 2: pictures and videos

`src/ChemLab.Render` draws the pictures without a graphics card or extra packages. `run` now also writes `sheet.png`, and `sheet`, `render` and `video` work on any finished run.

![Four cells after 100,000 steps, coloured by molecule](media/step2-cells.png)

**Pictures come from repeating the run, not from stored data.** This changes the original plan. Drawing only from snapshots would mean deciding before a run which moments will matter, or storing hundreds of states. A typical 2D run takes only seconds to repeat, and the repeat is exact. The commands start from the nearest snapshot and compare with every snapshot at which they stop. The price is time for large or 3D systems: the lipid recipe needs about half a minute per pass.

**Time lapse or smooth motion.** Atoms move randomly, so a video can show the whole run or smooth motion, not both. Median distance an atom moves between two frames, in atom diameters:

| Steps per frame | Free atom | Bonded, 2D recipes 07 and 10 | Bonded, 3D lipids | Length of a 400,000-step run at 30 fps |
|---|---|---|---|---|
| 40 | 0.8 | 0.5–0.6 | 0.5 | 5.6 min |
| 160 | 2.1–2.3 | 1.0–1.1 | 0.8 | 83 s |
| 667 | 4.2–4.6 | 1.6–2.7 | 1.4 | 20 s |

By default a video shows the whole run in 30 seconds. Growth and large structures are easy to follow, but small molecules jump. `--every 40` with `--from` gives a smooth close-up. I also tried motion blur, averaging eight moments per frame. It turned molecules into smears and doubled the file size, so it was removed.

**Speed** on the idle machine: 8 ms for a 1080 x 1080 frame of the cell recipe, 11 ms for a 1080 x 810 frame of the 3D lipids. A 30-second video of the cell recipe takes 18 seconds and is 40 MB; random motion compresses badly, and `--quality 28` makes it smaller.

**Useful for analysis:** colouring by species separates the predators from their prey, and colouring by molecule lets you follow each membrane. Still, a picture is no proof. In recipe 10 with seed 1, the red membrane looks closed at step 36,364, but its bonds show that it has already torn (its largest loop has 5 atoms). The other three stay closed to the end, with loops of 117 to 127 atoms.

## 13. Step 3: tools for exploration

New: `sweep` with automatic controls, a record of descent with the command `family`, the growth test, and rules for three atoms. The [README](../README.md#exploring) explains their use.

### Replicators are found without naming them

`sweep` looks at which molecules were copied from parent to child, and puts the most copied ones through the growth test. The program knows only the rules, not which molecule is supposed to replicate.

| Recipe | Seeds | Steps | Reported as replicator |
|---|---|---|---|
| 01 chain, 02 polymer, 03 gel | 6 each | 100,000 | none |
| 04 lipids in 3D | 4 | 8,000 | none |
| 05 Hutton's rules as published | 12 | 400,000 | `EF` 3, `EAF` 1, `EABF` 1, none 7 |
| 06 with context | 12 | 400,000 | `EABF` 6, none 6 |
| 07 with proofreading | 6 | 100,000 | `EABF` 6 of 6 |
| 08 selection | 6 | 100,000 | `EAF` 6 of 6 |
| 09 predator | 6 | 100,000 | `EGF`, the predator, 6 of 6 |
| 09b without the attack | 6 | 100,000 | `EBF`, the prey, 6 of 6 |
| 10 cell | 6 | 100,000 | `EAF` 6 of 6 |

In recipes 05 and 06, "none" mostly means that the first strand jammed before it made a copy, so there was nothing to find. With 96 seeds of recipe 06, 43 had made no copy after 100,000 steps.

**Hard cases.** A polymer whose bonds keep breaking looks like a replicator to the family record: pieces break off, and new atoms join them. It counted 346 "copies" of `AA` over 5 generations. The growth test was not fooled. `AA` was just as common without a seed, and the verdict was "forms by itself" for all four molecules tested. The same goes for a gel with fast bonds. Half-built copies are recognised as well, as "a stage in the copying of `EABF`".

### A takeover, seen in the family tree

![Family tree of recipe 05, seed 1](media/step3-family.png)

Recipe 05, seed 1. Time runs to the right, and each line is one molecule. The first strands of `EABF` (magenta) jam for most of the run. When they come free, a copying error produces `EAF` (green), and another error in that line produces `EF` (blue), which ends up with more members than all others together. The growth test explains why (three trials each, four strands at the start):

| Strand | Time to multiply at least eightfold |
|---|---|
| `EF` | 4,000–8,000 steps |
| `EBF` | 12,000–20,000 steps |
| `EAF` | 16,000–20,000 steps |
| `EABF` | not reached; four- to almost eightfold after 350,000–480,000 steps |

This is evolution by mutation and selection, but in the direction section 8 warns about: shorter is faster, and nothing rewards a longer strand. That is the subject of step 5.

### Controls

![The replicator recipe without each of its rules](media/step3-controls.png)

Recipe 07 without each of its nine rules in turn, 4 seeds, 60,000 steps: 44 runs in 10 seconds. Every rule is needed. Without any one of eight of them there is not a single copy. Without the ninth, the proofreading rule, there are 4 copies on average instead of 123.

### Three-atom rules stop membranes from tearing

Recipe 10 grows its membranes with four rules for two atoms, which leave the ring open for a moment. Recipe 10b does the same with one rule for three atoms. 12 seeds with 4 membranes each, 300,000 steps, checked by the largest closed loop of each membrane:

| Growth rule | Torn membranes | Mean size at the end (50 at the start) |
|---|---|---|
| Four pair rules (recipe 10) | 5 of 48 | 112 |
| Insertion, probability 0.0002 (recipe 10b) | **0 of 48** | 109 |
| Insertion, 0.0005 | 0 of 48 | 124 |
| Insertion, 0.002 | 0 of 48 | 125 |

This confirms the explanation in section 4.3. With insertion in one move, a ring cannot open at all, however fast it grows.

### Cost and limits

- Recipes without three-atom rules give exactly the same numbers as before. The family record costs about 1% of the speed on average (between 7% faster and 6% slower, mostly noise). Recipe 10b runs up to 7% slower than recipe 10.
- The growth test compares structures by name and treats a molecule as a whole. A pair of different molecules that make each other would be reported only through its members.
- A molecule passes if it triples while the unseeded soup makes at most a quarter as many. A very slow replicator can be missed: recipe 06 was, until `sweep` was allowed three attempts.
- The `*` in sweep tables is a rough guide, not a statistical test that accounts for the number of comparisons.
- 166 automatic tests cover all of this.
