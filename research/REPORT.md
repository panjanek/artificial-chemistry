# Artificial chemistry: findings, design and roadmap

29 December 2026. Based on a review of `legacy/`, a literature check, and about 40 runs of a throwaway prototype (`research/prototype`, about 500 lines of C#, no packages).

**Update, same day:** step 1 of the roadmap is built, including most of the speed work. Section 11 has the results. Step 2, pictures and videos, followed (section 12), and then step 3, the tools for exploration (section 13). Sections 14 and 15 have experiments on evolution, which reach the goal of step 5. Section 16 is step 6: cells that divide, and a nucleus. Section 17 is step 7: replicators that a search found, and soups that start from free atoms. Section 18 is about calmer videos, and a bubble in 3D that its own contents tear open. Section 19 has the second version of the films, predators with a visible reason to hunt, and rounder cells. In section 20, a genome makes a cell grow and divide, predators start from a single one, and a bubble divides in 3D. In section 21, a genome does that in 3D too, and the films get larger spaces. In section 22, cells in 3D live on for several generations. Section 23 has natural selection between cells: strands that do nothing for their cell win inside it, and lose with it. Section 24 explains why the cells stopped dividing, and has colonies of cells in 2D and 3D. Section 25 is about the full video, and compares the results with earlier work: what is new, and what is not. Sections 4 and 6 were corrected with more seeds and measurements on an idle machine; corrections are marked.

## 1. Recommendations

| Question | Recommendation | Main evidence |
|---|---|---|
| Rules as text or C#? | **Text rules inside the recipe**, compiled to a lookup table. No C# plug-ins at first. | Every chemistry below, including your catalyst example (4 rules) and a replicator (9 rules), fitted in one line per rule. |
| What may a rule see? | Two atoms (type + state), whether they are bonded, and a **short-range context** ("connected within 3 bonds"). Never the whole molecule. | The published replicator jammed without the context and worked with it (section 4.2). |
| 2D or 3D? | One engine with `dim: 2` or `3`. **Start in 2D** for cells and visuals. Use 3D for self-assembling lipids and when strands block each other. | Section 5. 2D is not automatically cheaper. |
| GPU? | **CPU. A GPU version is not worth building for this machine now.** *(corrected)* | Section 6: the finished CPU engine beats a simple GPU version from 10,000 atoms up. |
| Language | C# / .NET 10, console only, software renderer | An 800-pixel frame costs about 60 ms on one core, with no window or graphics driver involved. |

The long-term goals look reachable with purely local rules. In small, partly designed form, the prototype already shows template replication, selection, predation, and membranes that grow while strands replicate inside. What it does **not** show is any of these arising from an unseeded soup, or cells dividing. *(Shown later: cells that divide in section 16, and replicators from an unseeded soup in section 17. Predators and cells still need a designed start.)*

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
  **Control:** without the attack rule, prey wins 244 to 10 (2 seeds each). So predators win *because* they attack. They wiped out the prey. (Coexistence was found later, see section 14.)
- **Cells** (11). Ring membranes let free atoms through and keep strands in. They grew from 50 to 95–142 atoms while one strand inside became 40–56.
  With fast membrane growth, 2 of 8 membranes tore open, because two insertions next to each other cut the ring. With slower growth they still tear sometimes: at least 8 of 40 in the prototype and 4 of 44 in the new engine *(corrected: the first 0 of 8 was luck)*. In runs where all four stayed closed, 0–35 of about 205 strands were outside, so some do get through.

### 4.4 Automatic search for chemistries

A script invented 27 random rule sets and scored each one by "many identical copies of molecules with 4 or more atoms". Working replicators score 0.66 and jammed ones 0. The best random chemistry scored 0.95, but it only made 108 copies of `ABBA` that then stopped. That is self-assembly, not replication.

So the approach works technically, but the score also needs a **growth test**: does the molecule speed up its own production? (It exists now, see section 13.) Nine of the 27 runs were cut short by the busy machine, so treat this as a proof of concept only. (Section 17 has the finished search.)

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
2. **State sets**, `y{1-9}` or `y*` — done, together with conditions such as `where x y in A B and x != y`. The predator needed nine nearly identical lines (section 14).
3. **"Not connected nearby"** as a condition — done with step 6, as `where a !~ c`, together with `where a + c` for a three-atom rule in which all three must touch (section 16).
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
| **5. Evolution** — goal reached, see sections 14 and 15 | Inherited mutation, steady decay, food that must be caught, predators and prey that coexist, letters with different jobs. All of it works with rules alone. | Longer strands evolve and stay because of what they do |
| **6. Cells** — done, see section 16 | Membrane material made by the genome, growth, division; then an inner compartment as a nucleus | A cell divides and both halves carry a genome |
| **7. Emergence** — done, see section 17 | Random and guided search, unseeded soups, long runs | A replicator nobody designed |
| **8. Films** — added later, done, see sections 18 to 20, 24 and 25 | Calm videos with captions, reactions and counters, several shots, music | One complete video |
| **9. Cells in 3D** — added later, done, see sections 20 to 22 and 24 | A closed double layer with a genome that makes the wall and divides the cell | Cells live for several generations |
| **10. Selection between cells** — added later, done in 2D, see sections 23 and 24 | Strands that are of use to their cell against strands that are not | Useful strands last only where they are of use |

Cell division (6) and undesigned replicators (7) were open questions when this plan was made; the literature showed that both are possible in similar systems.

**Still open:**

- **Selection in 3D.** All strands in the 3D cells are of the same kind. It would take two kinds, as in recipe 27, and many more cells than the 18 of recipe 30.
- **A wall that wears out in 3D**, so that cells cannot get larger than their genome allows. Without it, the colony does not keep growing (section 24).
- **Genomes that get longer inside cells.** Outside of cells, letters with different jobs make longer strands worthwhile (section 15). In cells, strands with two or three B grew more slowly than those with one (section 23, single runs). Letters with different jobs have not been tried there.
- **Cells that nobody designed.** The search of section 17 finds replicators, not cells.

**Chemistries to try next (not tested yet):** alternating copolymers (`ABAB`), rings of a fixed size through stiffness, stars around a multi-bond centre, a two-molecule cycle in which each helps make the other, and hydrogen-bond-like weak pairing between strands. *(Vesicles that produce their own lipids were on this list too; sections 21 and 22 have them.)*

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

By default a video shows the whole run in 30 seconds. Growth and large structures are easy to follow, but small molecules jump. `--every 40` with `--from` gives a smooth close-up. I also tried motion blur, averaging eight moments per frame. It turned molecules into smears and doubled the file size, so it was removed. (Section 18 has a better way: averaging the paths instead of the pictures.)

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

## 14. Experiments before step 5: evolution

The question was which mechanics step 5 really needs. Answer: **no change to the engine so far**. What was missing was mostly in the rules. All runs use small 2D boxes of about 1,300 atoms.

### Predators evolve from prey, and both persist

![Prey and predators over time, with controls](media/predator-coexistence.png)

In recipe 09, one side always wiped out the other: 36 of 36 runs, over nine combinations of attack and death rates. Predators there also grow from free atoms, so they do not need their prey. Recipe 11 changes two things:

- **One meal, one copy.** A resting predator is hungry (`E12-G1`). Eating changes `G1` to `G13`, which passes the signal on to `E`, and only then can the strand copy itself once.
- **Steady decay.** Every strand can fall apart, `F1 -> F10 @0.0001`, so matter keeps moving.

| Recipe 11 and controls | Runs | Outcome |
|---|---|---|
| Complete, 1.2 million steps | 16 | both persist in all 16; on average about 49 prey and 112 predators |
| Predators need no meal | 6 | prey extinct in all 6 |
| No attack | 6 | predators extinct in all 6 |
| No decay | 6 | the numbers freeze: all matter is locked up |

The numbers swing irregularly. They mostly move in opposite directions, but there are no regular cycles.

Recipe 12 starts with **prey only** and lets a copying error turn B into G, or G into B, now and then (`x5+y0 -> x7-y6 @0.0003 where x y in B G and x != y`). Predators appeared and settled at about 100 in 14 of 14 runs, and passed 30 after 150,000 to 500,000 steps. If the attack does not feed the attacker, or if there is no attack, there are only stray mutants, one or two on average and never more than six (14 of 14 runs). In seed 1, the family record shows 35 such mutations; the 138 predators alive at the end descend from five of them, in lines of up to 39 exact copies.

What was designed: the rules for attack, hunger and copying errors. What was not: that a predator appears, spreads and leaves enough prey to live on.

### Attack alone does not pay

An earlier version had three letters: B can be attacked, C attacks B, and A does nothing but is immune. Starting from `EBBF`, evolution removed B in 6 of 6 runs (1–8% of the letters left, against 16–44% without the attack). But attackers did not beat the harmless immune strands. When B had fallen to half, C made up more than half of the rest in 9 of 16 runs with a strong attack, 6 of 16 with a weak one, and 9 of 16 where C did nothing. (An earlier series gave 3, 9 and 5 of 16, so 16 runs still scatter a lot.) So evolution found *immunity*, not attack: killing frees food for everyone nearby. **A function must benefit the strand that has it.** The meal does that; a membrane could do the same for shared products.

### Parasites

In one of the first 24 long runs, both species died out. A copying mistake had produced `EF`, a strand without letters. It copies fastest, cannot be attacked, and took all E and F. One rule prevents it: `E8-F1 -> E0+F0`, so a strand without letters falls apart. With three `EF` strands planted on purpose, both species survived in 8 of 8 runs with the rule. Without it, predators averaged 10 or fewer near the end in 8 of 8, and were extinct in 4.

### Steady decay is better than floods

Two strands of equal length, `EAAF` and `EBBF`, compete for E and F. Average losses are the same. 13 runs each, 500,000 steps:

| Turnover | Equal strands: spread of the final share | B dies slightly more often: A ahead | Strands, average (lowest) |
|---|---|---|---|
| Floods | ± 0.22 | 12 of 13, average share 0.79 | 97 (37) |
| Decay | **± 0.11** | **13 of 13, average share 0.84** | 145 (110) |

Decay leaves less to chance. One warning: if each letter is scarce by itself, strands with different letters do not really compete, and the shares stay near one half whatever the turnover. My first version of this test had that flaw.

### What was missing, and what still is

| Mechanic | Evidence | Now |
|---|---|---|
| **Any state in a rule**, and groups of letters | Falling apart took 13 nearly identical lines. I forgot one, `x10-y10`, and the debris spoiled a whole experiment. Recipe 09 had the same gap. Copying errors needed one line per pair of letters. | built: `x10-y*`, `y{1-9}`, `where x y in A B` |
| **Following chosen molecules over time in `sweep`**, and changing several entries together | Coexistence cannot be seen in a final state. Every experiment here needed a separate script. | built: `--track`, `--variant`, linked `--vary` |
| **A growth test for molecules that live on others** | `growth` said that the predator `EGF` "does not multiply", because its fresh soup contained only free atoms and no prey. | built: "copies itself in 5 of 6 trials, but only together with EBF" |
| **A reason to be long** | All winners here have one letter or a fixed length. | found, see section 15 |

The setting `environment.mutation` is of little use for evolution. It changes atom states, which damages strands but does not change what they pass on. Copying errors as rules do.

With these tools, two commands of about a minute each repeat the main results and their controls:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/11-coexistence.json --seeds 7 --steps 600000 --track EBF,EGF --no-growth --variant "no meal needed: rules.10=off; rules.13=G1 + B1 -> G1+B10 @0.3; molecules.1.structure=E8-G1-F1" --variant "no attack: rules.13=off" --variant "no decay: rules.14=off"
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/12-evolving-predators.json --seeds 7 --track EBF,EGF --no-growth --variant "attack without a meal: rules.14=G1 + B1 -> G1+B10 @0.3" --variant "no attack: rules.14=off"
```

Average numbers in the second half of the runs (lowest to highest), 7 seeds each:

| | Prey `EBF` | Predators `EGF` |
|---|---|---|
| Recipe 11 | 49 (11–111) | 112 (79–147) |
| no meal needed | extinct in 7 of 7 | 148 (113–183) |
| no attack | 259 (230–285) | extinct in 7 of 7 |
| no decay | 294 (258–308) | 35 (20–62) |
| Recipe 12, starting with prey only | 56 (10–224) | 100 (30–138) |
| attack without a meal | 241 (208–268) | 0.9 (0–5) |
| no attack | 245 (217–269) | 0.8 (0–4) |

Notes on the tools:

- All 14 recipes, as they were before, give byte-identical results with the new program. Recipes 09, 09b, 11 and 12 now use `x10-y*` and are different runs of nearly the same rules. Their results have not changed: in recipe 09 the prey dies out in 7 of 7 runs, and in 09b the predators do.
- In recipe 12, `growth` cannot prove that `EGF` copies itself. Predators appear there without a seed as well, through copying errors of the prey. Recipe 11 has the same rules without copying errors and settles it.
- A few predators can starve before they find prey. With 4 at the start they multiplied in 4 of 6 trials, with 12 in 5 of 6.
- 202 automatic tests cover all of this.

## 15. Why should a strand be long?

Until now the shortest strand that worked always won, because it is copied fastest. Longer strands need an advantage that pays for the extra time. Two were found. Both follow the rule from section 14: a function must benefit the strand that has it.

![Length and jobs over time](media/longer-strands.png)

### More letters catch more food

In recipe 13, a strand needs a meal for each copy. Food is an atom in the right state (`N1`) that recovers slowly after it has been eaten. Any letter can catch it (`A1 + N1 -> A13+N0 @0.02`) and passes it along the strand to E, where copying starts.

Without mutation, strands with 1, 2, 3, 4, 6 and 8 letters competed. 9 runs each, 800,000 steps, food caught at every contact:

| | Mean number of letters at the end (range over runs) |
|---|---|
| Letters catch the food | **2.1** (1.5–2.8) |
| Control: the end E catches it, so length is no help | 1.1 (1.0–1.1) |
| Control: 30 times as much food | 1.1 (1.0–1.2) |

There is a best length in between. A likely explanation: more letters shorten the wait for a meal but lengthen the copying. It fits that the best length grows when waiting matters more. With food that is hard to catch, half the decay and half the food, the mean was 4.3 (4.1–4.8 in 7 runs).

Recipe 13 lets length evolve. Now and then a letter is inserted into a strand or lost from it, each with a three-atom rule. 7 runs each, 2 million steps, average of the last fifth:

| Start | Letters catch the food | Control: E catches it |
|---|---|---|
| 1 letter | 2.1 (1.8–2.3) | 1.1 (1.1–1.2) |
| 7 letters | 2.6 (2.0–2.9) | 1.4 (1.2–1.8) |

Short strands grow and long ones shrink towards about the same length. Letters are lost two to three times as often as they are inserted here, so mutation alone cannot explain the growth. A first version had it the other way round: six insertions for each loss. That pushed strands up by itself, and long ones did not shrink within 1.6 million steps.

### Different letters for different jobs

In recipe 14, A catches food and S protects: an F that is bonded to S decays four times more slowly. A strand of one letter can do only one of the two, and S works only in the last place.

Nine strands with one to three letters competed without mutation. `EAASF` was the most common in 9 of 9 runs, with 73–99% of all strands. `EASAF` and `ESAAF` have the same letters in another order and disappeared. If S does nothing, `EAAAF` or `EAAF` wins (9 of 9). If the end catches the food, `ESF` wins (9 of 9).

**Evolution finds such strands by itself.** Recipe 14 starts with `EAF` only and allows copying errors, insertions and losses. Share of strands with both an A and an S in the last place, 7 runs each, 1.6 million steps:

| | A catches food | E catches food |
|---|---|---|
| **S protects** | **85%** (82–87%), mean length 2.3 | 11% (5–16%), length 1.2 |
| **S does nothing** | 2% (0–3%), length 1.8 | 5% (1–13%), length 1.2 |

In a second series, all 14 runs ended with 81–87%. The strands that evolve, `EASF` and `EAASF`, pass the growth test. `ESF` is always present too, at about 14%. It cannot feed and does not multiply; it is what remains when a strand loses its A.

![Family tree of recipe 14, seed 1](media/two-jobs-family.png)

Recipe 14, seed 1. Green is the original `EAF`, blue `EASF`, magenta `EAASF`. All `EAF` lines die out, and nearly all survivors descend from one founder.

The result is not finely tuned. Food that is 5 times easier or 4 times harder to catch, twice the food, or a third of the insertions still gave 78–91% after 1.2 million steps (4 runs each). With half the protection it was 84–91% in three runs, and 40% and rising slowly in the fourth.

### What this shows, and what it does not

- **Designed:** what each letter does, and that errors occur. **Not designed:** the length, the combination and the order. They are found by mutation and selection.
- The strands are still short, two to three letters on average. Length follows from the number of jobs and from how much a strand gains by doing one of them better. More jobs should give longer strands; that has not been tested.
- The program did not have to be changed.
- For step 6 this suggests giving the letters jobs that a cell needs, such as making membrane, so that a genome with several genes has a reason to exist.

Two commands repeat the evolution experiments, in about four minutes each:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/13-length-pays.json --seeds 7 --no-growth --track EAF,EAAF,EAAAF,EAAAAF --vary "rules.14=A1 + N1 -> A13+N0 @0.02,E8 + N1 -> E11+N0 @0.02" --vary "molecules.0.structure=E8-A1-F1,E8-A1-A1-A1-A1-A1-A1-A1-F1"
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/14-two-jobs.json --seeds 7 --no-growth --track "ESF,E*A*SF,E*AF" --vary "rules.20=S1-F1 -> S1-F15,off" --vary "rules.15=A1 + N1 -> A13+N0 @0.02,E8 + N1 -> E11+N0 @0.02"
```

## 16. Step 6: cells that divide, and a nucleus

A cell now makes its own membrane, grows and divides, and both halves carry a genome. In a second recipe the genome sits in a nucleus with its own wall, and nucleus and cell both divide.

![One cell becomes fifteen](media/dividing-cells.png)

Recipe 15, seed 4. The box wraps around at its edges. Video: [dividing-cells.mp4](media/dividing-cells.mp4)

### How it works

The genome is the strand `EBSF`. It is copied as before, and two of its letters have a job in the cell:

- **B makes membrane.** It turns a free atom M0 into M12 (`B1 + M0 -> B1 + M12`). Only M12 can be inserted into the wall. M0 slips through a wall, M12 does not, so what a genome makes stays in its own cell.
- **S lets the wall divide.** Where an S touches two parts of the wall, they join. The rest follows from rules for the wall alone, except for the check: the wall is cut only after an S has touched the joint from each side.

![The steps of a division](media/division-steps.png)

Recipe 15, seed 1. If the check is not passed, the joint opens again after a while.

**Designed:** these jobs, the joints, the check and the cut. **Not designed:** when and where a cell divides, how large the halves are, and how many strands each gets. No rule knows what a cell is, how large it is, or how many genomes it has.

### Does it divide properly?

Recipe 15, 7 seeds each, 300,000 steps, starting with one cell of 60 wall atoms and 8 strands:

| | Divisions | With genomes on both sides | Cells with genomes at the end, per run |
|---|---|---|---|
| **Recipe 15** | 78 | **78** | 7–14 |
| Without the check | 261 | 206 (79%) | 17–24 |
| Approval of a joint never expires | 123 | 118 (96%) | 11–24 |
| S does not stick to the membrane | 63 | 63 | 6–13 |
| Genome without S (`EBF`) | 0 | | 1, grown to 1,350 wall atoms |
| Genome without B (`ESF`) | 0 | | 1, still 60 wall atoms |

- The first division comes after 90,000 to 110,000 steps, when the cell has filled the box and its wall is folded.
- The halves are unequal. The smaller one gets 17% of the wall (median; half of them get 8–39%) and 8 or 9 strands. Only 2 of 78 started with a single strand.
- Without the check, membranes also leak: 15 to 21 strands were outside all cells at the end, against one at most.
- **It lasts.** In four runs of a million steps, all 86 divisions left genomes on both sides, and 10 to 15 cells with genomes were alive at the end. No cell with a genome ever vanished. 31 cells lost their last strand, shrank and disappeared, because nothing replaced the atoms that their walls lost.

### A nucleus

In recipe 16 the genome makes the inner wall K, and K in turn makes the outer wall M. Both walls divide by the same kind of rules. What must be on both sides is an S for the nucleus, and a nucleus (`K1`) for the cell.

![A cell with a nucleus](media/nucleus.png)

Recipe 16, seed 3. 14 seeds each, 300,000 steps:

| | Divisions of nuclei, with genomes on both sides | Divisions of cells, with genomes on both sides |
|---|---|---|
| **Recipe 16** | 88 of 88 | 10 of 12 |
| Outer wall without the check | 83 of 85 | 24 of 376 |
| Genome without S | none | none |
| Genome without B | none | none |

- In all 12 divisions of a cell, both halves got at least one nucleus. In the two that do not count, the strands in a small nucleus had already decayed.
- **Division of the whole cell is rare.** It happened in 8 of 14 runs. Nuclei divide more often than the cell, so most cells have several.
- The outer wall must grow at the pace of the nucleus. When it was made three times faster, it crumpled and hardly divided.

### Faults found on the way

Most of the work went into finding out why walls tore or cells came out empty. Replaying a run in steps of 10 showed the cause each time:

| Fault | Remedy |
|---|---|
| Two atoms of the same corner joined, which led to torn walls | New condition `where a !~ c`: the two must not be connected nearby. With the final rules it makes no measurable difference any more (78 of 78 without it). |
| A genome approved the far joint by reaching past the near one | New condition `where a + c`: it must touch both atoms |
| Strands acted through the wall from outside | Reaction radius 1.25 instead of 1.3 |
| Atoms beside a joint are blocked, but the block could end too early. A second joint then formed next to the first, and the wall was cut between them. In recipe 16, 2 of 14 outer walls tore. | The block ends only when no joint is left beside the atom. Then none of 14 tore. |
| A joint stayed approved after the only strand on that side had decayed | Approval expires (recipe 15). In recipe 16 it made cell divisions rarer, so it is left out there. |
| **The count was wrong.** Neighbours whose walls stuck together were counted as one cell, and as a division when they came loose. | The record now uses the past of each wall. All numbers here were measured after this correction. |

### What this shows, and what it does not

- The genome now has a use for the cell: a cell without a genome shrinks, and one without B or S does not grow or divide. What is still missing for selection between cells is variation: all genomes here are the same, and there is no mutation.
- Cells do not control their size. They divide because they are crowded. With earlier versions of the rules, cells in larger, emptier boxes hardly ever divided.
- Neighbours often stick together for a long time, because S also joins the walls of two different cells. With the check in place, no two cells ever merged.
- Everything here is 2D. In 3D a ring encloses nothing; a cell would need a closed surface.
- The new program gives byte-identical results for the 14 older recipes that were compared. 245 automatic tests cover all of this, including the check, the nucleus and the counting of cells.

A run of recipe 15 takes about ten seconds. Each of the two sweeps takes about three minutes:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe run recipes/15-dividing-cells.json
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/15-dividing-cells.json --seeds 7 --no-growth --variant "no check: rules.23=M25-M25 -> M26-M26; rules.24=M24-M24 -> M27-M27" --variant "approval lasts: rules.25=off; rules.26=off" --variant "no S: molecules.0.inside.0.structure=E8-B1-F1" --variant "no B: molecules.0.inside.0.structure=E8-S1-F1"
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/16-nucleus.json --seeds 14 --no-growth --variant "no check: rules.40=M25-M25 -> M26-M26; rules.41=M24-M24 -> M27-M27"
```

## 17. Step 7: replicators nobody designed

A search through random rules found molecules that copy themselves. Four rules are enough. Both finds also start from nothing but free atoms, in 8 of 8 runs each. What they pass on is very little: one letter, not a sequence.

![From free atoms to three kinds of replicators](media/found-replicator.png)

Recipe 18, seed 2, starting without any molecule. Video: [found-replicator.mp4](media/found-replicator.mp4)

### How the search works

`chemlab search` invents rule sets, runs a small soup with each (435 atoms, 25,000 steps) and looks at what was copied from parent to child. It keeps the best rule set of every niche and makes new ones by changing one to three of its rules. Niches differ in the size of the copied molecule, in heredity, and in what the growth test says. The search is told nothing about how copying could work.

The first molecules come from chance: 40 chains of three atoms with random letters and states, and rare random changes of state.

**Heredity in bits** is a new measure: how much the structure of a parent says about that of its child. It is 0 for polymers that merely grow and break, and 0.8 to 1.3 for known replicators with two kinds of strands.

### A stricter growth test

The first "replicator" of the search was false. Single activated atoms picked up a free atom and let go again, so the same atoms without their bond did just as well. The growth test now has a second control: the same molecules, taken apart into loose atoms. The main strands of recipes 07, 08, 09, 12 and 15 still pass, with 0 copies from loose atoms in every trial.

### Guided against random search

Four searches each, 6,000 rule sets per search, 10 states:

| | Guided | Entirely random |
|---|---|---|
| Something was built on a parent at least once | 20,377 of 24,000 | 2,023 of 24,000 |
| At least 5 copies of one molecule | 13,451 | 17 |
| Best of every niche | 72 | 10 |
| Of these, "copies itself" according to the search | 12 | 0 |
| Confirmed with new seeds, at least 2 of 3 trials | **4** | **0** (of all 17) |

- **Most finds are not what they seem.** Of the 12 that the search believed in, 8 failed when they were tested again. In another 27, only a state spreads from atom to atom.
- Of the four that passed, three come from the same search and share their ancestors. The fourth, from another search, is weak: 2 of 3 trials and few copies. Two of the four searches found nothing. So this is a rare success, not a reliable method.
- The common ancestor of the good finds was a random rule set that copied nothing. The first one the search believed in was number 438. Recipe 18 comes from number 3,611 and recipe 19 from number 5,999.

### What was found

Both finds had 17 to 22 rules. Four of them do the work, and recipes 18 and 19 contain only those, unchanged.

![The copying cycle](media/replicator-cycle.png)

Recipe 18 in a small box, coloured by state. The chain grows from three atoms to five and breaks into three and two. The two takes up one more atom and is complete as well.

| | Recipe 18: chain of three | Recipe 19: pair |
|---|---|---|
| Cycle | 3 → 5 → 3 + 2, then 2 → 3 | 2 → 5 → 3 + 2, then 3 → 4 → 2 + 2 |
| Copies itself, growth test | 3 of 3, for each of `AAA`, `BBB`, `CCC` | 3 of 3 |
| Same atoms, loose | 1–3 instead of 18–24 | 2–3 instead of 17–27 |
| Smallest start | **one atom in state 4** | **a bonded pair** `A4-A5`; no single atom works, in any state |
| Kinds that breed true | 3 (one per letter), 1.5 bits | 1 |

This is growth and fission, not copying from a template. It is much simpler than the designed replicators, and it carries much less: the letter of the first atom, and nothing else.

Recipe 18 is a borderline case. The loose atoms of the finished molecule do nothing, but an atom in state 4, which occurs halfway through the cycle, is enough. Recipe 19 is a molecule in the strict sense: without the bond nothing happens.

### Starting from free atoms only

No molecule at the start; random changes of state are the only source of new things. 8 seeds each:

| | Recipe 18 | Recipe 19 |
|---|---|---|
| Accidents only, very rare | 8 of 8 (2 in 10 million per atom and step; first copies after 10,000 to 97,000 steps) | 8 of 8 (1 in 10 million; 136,000 to 322,000 steps) |
| Accidents and floods | 8 of 8, still copying after 5 million steps | 8 of 8, still copying after 1 million steps |

- Recipe 18 needs one accident: a free atom that gets state 4. Recipe 19 needs two. An atom in state 5 first makes a long, dead chain. If an atom inside that chain then gets state 4, the chain falls apart into pairs that multiply. Placing such chains confirms this: 3 of 3 with the second accident, 0 of 3 without it.
- **Every rule counts.** Recipe 18 without rule 1, 2 or 3: no copies in any of 8 runs. Without rule 4, the two that breaks off stays a two: 15 copies on average instead of 116.
- **Nothing better comes later.** With floods, recipe 18 made 17,000 to 21,000 births per run in 5 million steps, in lines of up to 73 generations. `AAA`, `BBB` and `CCC` stayed about equally common to the end in all 16 runs (two rates of accidents), because each kind eats only its own letter. Molecules of five or more atoms were copied a few times at most.

### Copying too well prevents the beginning

Hutton's rules as published, which jammed or mutated in section 4.2, do start by themselves: with random changes of state (1 in 100,000 per atom and step) and floods, the pair `EF` appears and takes over in 8 of 8 runs of 2 million steps. Recipe 07, which copies almost without errors, never starts (0 of 8). Its rule for closing a copy needs two atoms that are already connected nearby, so a first strand can never form.

Adding one sloppy rule changes that. `x3+y6 -> x2-y3` lets two strangers bond, with a small probability:

| Probability of the sloppy rule | Starts from free atoms | Copies of a placed `EABF` in 150,000 steps |
|---|---|---|
| 0 (recipe 07) | 0 of 8 | 233 |
| **0.001** | **8 of 8** | **217** |
| 0.01 | 8 of 8 | 171 |
| 0.1 | 8 of 8 | 48 |
| 1 | not run | 21 |

So there is a useful range. At one in a thousand, a soup starts on its own and a longer strand is still copied well. But what starts is always `EF`, the shortest strand possible. In 2 million steps nothing longer took over.

### What did not work

- **Predators do not evolve from free atoms.** Recipe 12 (section 14) without its starting strands: in 8 runs of 4 million steps no strand from E to F was ever recorded. With the sloppy rule at 0.01, a few appeared again and again, but no line got going. The likely reason: in that recipe `EF` falls apart at once, so the easiest beginning is closed.
- **Searching on from the finds gives new molecules, but no sequences.** From recipe 18, 1,440 further rule sets led to chains with two letters, such as `AAB` and `AC`. They hold up (6 of the 7 that the search believed in; 3 of 3 from recipe 19). But the second letter is written in a rule: `x8 + x0 -> x6-x5` had become `A8 + B0 -> A6-B5`. The parent still passes on one letter at most.

### What this shows, and what it does not

- The goal of step 7 is reached in its literal sense: a replicator nobody designed, found by a search that did not know what to look for, and starting from free atoms.
- **It cannot evolve further.** Recipe 18 has three kinds because there are three letters. There is no sequence that could get better at anything.
- Evolution of longer strands (sections 14 and 15) still needs a designed start. Joining the two is the open problem: rules that begin by themselves *and* carry a sequence.
- The search used one size of soup, one density and three letters. With 24,000 rule sets it saw a tiny part of what is possible.
- The new program gives byte-identical results for the 18 older recipes that were compared. 274 automatic tests cover all of this.

The search takes about ten minutes on this machine:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe search recipes/17-random-soup.json --states 10 --rules 14 --most-rules 24 --count 6000 --seed 2
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe run recipes/18-found-replicator.json --seed 2
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/07-replicator-proofreading.json --seeds 8 --steps 2000000 --no-growth --variant "sloppy: molecules.0.count=0; environment.mutation=0.00001; environment.flood.every=50000; rules.+=x3+y6 -> x2-y3 @0.001"
```

## 18. Calm videos, and a bubble that bursts

![A bubble with strands inside, cut open and then bursting](media/bubble-3d.png)

### Why the atoms trembled

A bond vibrates once in about 16 steps, and a video has 3 to 100 steps between two pictures. Every picture therefore caught the vibration at another moment. `video` now averages the path of each atom over about 0.4 seconds of film and then moves bonded atoms back to the proper distance, because averaging alone would shrink molecules that turn quickly. The bonds themselves are not averaged: a bond is drawn when it exists. Tests compare the bonds in the pictures with those in the simulation.

The other changes are for the eye: molecules are bright and free atoms faint, the video can slow down while the followed molecule changes, and `film` joins several shots with captions. The seven files in `films/` make the series.

### A closed bubble in 3D

Section 16 ended with cells in 2D only. Twelve attempts to get a closed bubble in 3D from loose lipids (800 to 1,600 molecules, several strengths, ranges and stiffnesses, 0.9 to 2.1 million steps) gave lumps and flat sheets, some of them joined across the edge of the box, but no closed bubble. So a bubble can now be placed at the start (`"shell"` in a recipe). It is designed, not emerged. Recipe 20 puts three strands of recipe 07 into a bubble of 2,400 lipids:

| | Seeds | Result after 60,000 steps |
|---|---|---|
| With strands inside | 1–4 | **Bursts in 4 of 4**, between steps 40,000 and 60,000 |
| Without strands | 1–3 | Whole in 3 of 3 |

- **The wall is selective without any rule for it.** Single atoms cross it slowly, about ten in 1,000 steps. Before the wall tore, no strand was outside at any check.
- **The strands feed on what leaks in.** They use up the food inside within 10,000 steps, at about 80 strands. After that they grow only as fast as atoms arrive, to between 140 and 170.
- **Then the wall tears.** One hole opens and the strands escape. In the run of the film, their number outside rises from 6 to 613 within 10,000 steps.
- The bubble does not divide. For that, the strands would have to make new lipids, as they make wall material in recipe 15. That is the natural next experiment for 3D.

The numbers come from counting atoms and strands inside and outside the mean radius of the wall every 5,000 steps. A small bubble of 1,000 lipids got thin spots by itself in 1 of 3 runs, so size matters.

## 19. Films that explain, predators that eat, and rounder cells

![A predator takes an atom of its prey; a cell pinches off a second one](media/films-2.png)

### What changed in the pictures

- **Every atom keeps the colour of its element.** A line with a faint area marks the family of a molecule. In the first films, whole molecules were painted red or green, which hid that prey (`EBF`) and predator (`EGF`) differ in one atom only.
- **A new bond can be seen.** The atom lights up, a long thin bond appears and pulls it in. This happens in the picture only, because longer bonds in the simulation change the chemistry:

| Reach of a reaction (3 seeds, 200,000 steps) | Strands of recipe 07 | Complete cell divisions in recipe 15 |
|---|---|---|
| 1.3 (07) and 1.25 (15), as before | 243 | 6 |
| 1.5 | 244 | 0.7 |
| 1.8 | 248 | 0 |

  Simple strands do not mind. In cells, a longer reach probably lets atoms react through the wall; I did not look closer.
- **A box lists the reactions** of the followed molecule, with a remark from the recipe. In fast parts, another box counts molecules or cells.

The counters also corrected a caption. In film 2 the three families do **not** compete, as the first version said: each one stops when all atoms of its own kind are used up.

### Predators with a reason to hunt

In recipe 11 a predator must break a prey before it can copy itself, but this is a rule and nothing more: the atoms of the prey become free, and anyone may use them. In recipe 21, the `E` of a predator (state 12) can hold only the `E` of a prey that was just bitten (state 20). One atom of the prey therefore becomes part of the new predator, and the film can show it. Unused remains turn into free atoms after about 1,000 steps.

Predators and prey both lived on in 9 of 9 runs of 800,000 steps, at about 75 to 145 strands each. In 3D (40 × 22.5 × 22.5, 300,000 steps) both lived on in 4 of 4 runs. There the predators need patience: they start with 8, fall to 2 in the worst run, and need 100,000 to 250,000 steps before they level off at 50 to 95 next to 95 to 160 prey.

### Rounder cells

The cells of recipe 15 filled 70% of the space and had a roundness of about 0.1 (4π · area / wall², a circle has 1). In recipe 22, attraction and repulsion play no part. Three changes made the difference:

- **Pressure.** Small particles (W) that cannot cross the wall are outside from the start, and the genome makes more of them inside.
- **A stiffer wall** (stiffness 300 instead of 25), and less food for the genome.
- **Two walls join only if they belong to the same cell** and a particle from inside lies between them. Different cells can no longer grow together.

| Variant (4 seeds, 400,000 steps) | Divisions with genome on both sides | Cells, with genome | Wall at the first division | Roundness at the end |
|---|---|---|---|---|
| Pressure, stiffness 100, food 100 | 7 to 9 | 12–15, 7–8 | 208–382 | 0.68–0.76 |
| The same, but a wall may join only with genome on both sides | 1 to 3 | 2–4, 1–4 | 329–573 | 0.06–0.13 |
| **Recipe 22:** stiffer wall, food 30, particles made more slowly | 3 to 6 | 13–17, 3–6 | 123–262 | 0.61–0.73 |
| The same, stiffness 600 and more pressure | 6 to 11 | 12–16, 5–8 | 169–239 | 0.56–0.71 |

Less food means fewer divisions, but the first one comes while the cell is still small enough to follow. The last variant looks better in this table; but its first cell was larger in 3 of 4 seeds. **Film 4 shows seed 4 of recipe 22, chosen because it tells the story best:** its first division comes at the smallest wall of all these runs. Exact steps: a cell with 2 strands separates at 78,715, and at 184,730 the first cell splits into parts of 93 and 83 wall atoms with 6 strands each.

What still does not work:

- **More than half of the closed walls are empty.** The rule sees two walls close to each other, not what lies on both sides. Empty bubbles never grow.
- **The first cell sprawls** before it divides, because it grows faster than it pinches.
- Division is not tied to copying the genome, so in film 4 a daughter gets anything from no strand to half of them.

## 20. A genome that does the work, a single predator, and a bubble that divides in 3D

### Was the genome needed before?

For growth yes, for division no. The cell of recipe 22 without its strands keeps exactly 50 wall atoms for 200,000 steps, also with 40 pressure particles inside: pressure alone does nothing, because the wall only takes in atoms that a genome has prepared. But the walls joined and separated by themselves, which is why more than half of the closed walls were empty.

### Recipe 24: nothing happens without the genome

![A cell divides: thread, neck, cut, and three cells](media/genome-cells.png)

The genome `EBSF` prepares loose atoms by touching them:

- **B** makes wall material and particles that cannot leave the cell (pressure), as before.
- **S** makes yellow building blocks (Z). They form a thread that is rooted in the wall. When its free end touches the wall somewhere else, it holds on.
- **The thread gets shorter.** One rule leaves out a block and bonds its two neighbours, which are up to 2.3 apart. The bond is stretched and pulls: this is a motor, and it draws the neck.
- **The cut needs a genome on both sides.** The F of a strand marks pressure particles that touch it, and the joint waits for a marked particle on either side. The marks fade.
- **Outside, a naked genome is destroyed** by particles that start only there (`"outside": true`). Without this, strands that slipped out multiplied there.

Each part of the genome has its own job (200,000 steps, 2 seeds each):

| Genome | Atoms in the wall: start, end | Divisions |
|---|---|---|
| None | 50, 50 | 0 |
| Without B (`ESF`) | 50, 50 | 0 |
| Without S (`EBF`) | 50, 529–632 | 0 |
| **Complete (`EBSF`)** | 50, see below | 0 to 2 |

In 7 runs of 450,000 steps there were 6 divisions: five of the seven first cells divided, one of them twice. The first cut came at a wall of 81 to 109 atoms, and not at 123 to 262 as in recipe 22. At the end there were 11 cells with genome and 2 empty ones.

| Seed | Step of the cut | Atoms in the two walls |
|---|---|---|
| 1 | 124,000 | 60 and 24 |
| 2 (film 4) | 45,000; 139,000 | 58 and 33; 50 and 36 |
| 3 | 90,000 | 76 and 33 |
| 5 | 113,000 | 90 and 15 |
| 7 | 178,000 | 67 and 14 |
| 4, 6 | none | |

What it does not do well:

- **It is slower than recipe 22**, with 0 to 2 divisions instead of 3 to 6 in about the same time. Seed 2 is the best of the seven, and film 4 shows it for this reason.
- **Some daughters are tiny.** Those with 14 and 15 wall atoms are the two that were empty at the end: each had a single strand and lost it. The place of the neck is chance.
- **Only small cells are round** (roundness 1.1 up to 60 wall atoms). The large ones are at 0.4 to 0.7, as in recipe 22.
- **Strands can get stuck in a wall**, half inside and half outside.
- **Growth slows down.** After the first cut of film 4, the larger cell grows from 58 to 86 wall atoms in 85,000 steps. After the second one it needs 300,000 steps for 10 atoms, and the smallest cell hardly grows at all. Many strands are stuck half copied. Probably food runs short; I did not test this.
- **The parts were designed.** I wrote the motor and the two-sided cut. Where a thread takes root, where the neck forms and who gets how many strands is left to chance.

`cells.csv` no longer counts threads that hang on a wall as a part of it.

### One prey, one predator

Prey copies itself from loose atoms alone, so a single one is enough. Recipe 23 starts with one prey and one predator. A predator that waits too long starves (`G1 -> G10`), and the first prey may be far away. In 14 runs of 200,000 steps each, prey always survived; the predators depended on their patience:

| Chance to starve per step | Predators alive at the end |
|---|---|
| 0.0005 (recipe 21) | 3 of 14 |
| 0.0002 | 5 of 14 |
| **0.0001 (recipe 23)** | 7 of 14 |

Film 3 shows seed 9. Prey rises to 209 at step 46,000; then the predators multiply, and from step 100,000 on there are about 120 to 150 of them and 20 to 45 prey.

### Bonds that break

A bond that breaks now glows red, snaps, and its two sides jump apart for a moment (`--snap`). This is drawn only. A real push was tested in a copy of the program: it gives both atoms a speed away from each other whenever a bond breaks.

| Push (speed) | Strands of recipe 07 after 30,000 steps, 3 seeds | Prey / predators of recipe 21 after 120,000 steps, 3 seeds |
|---|---|---|
| 0 | 14, 3, 0 | 124/100, 86/131, 115/112 |
| 3 | 34, 35, 9 | 123/87, 129/86, 137/85 |
| 10 | 69, 34, 62 | 88/120, 79/128, 68/148 |

It breaks nothing here, but it changes the results: finished copies separate faster, and a strong push favours predators. All recipes would have to be tuned again, and cells were not tested. So it stays a drawing.

### Can a cell divide in 3D?

![A bubble of 2,860 lipids is cut in two by a ring that contracts](media/bubble-divides-3d.png)

Its wall can. This was tested with a bubble and a ring of atoms (red) around its outside, which gets shorter by the same motor rule as the threads above. It is an experiment outside of the recipes, and nothing in it makes lipids or the ring:

- The ring cut the bubble into two parts in 7 of 8 runs, but with 2,400 lipids the walls tore: two small balls need more lipids in their outer layer than one large ball.
- With 20 to 30% spare lipids in the outer layer, two runs ended with two closed bubbles, for example of 1,501 and 1,359 lipids. With 40% the wall failed.
- A ring on the inside failed in 3 of 3 runs. Two kinds of lipids that avoid each other only tore the bubble.

For a cell like in film 4, two things are missing: a genome that makes lipids, and one that builds the ring. Both have a working model in 2D. The lipids must arrive mostly in the outer layer. *(Built since then: section 21. The outer layer turned out to be less important than the place of the ring.)*

## 21. A bubble in 3D that grows and divides by its genome, and larger spaces

### Recipe 25: how it works

![A bubble with a genome grows a ring and divides; the empty bubble next to it does not change](media/dividing-cell-3d.png)

The cell starts as a closed bubble of 4,500 lipids with 14 strands `EBSF` inside. Nothing makes a wall or a thread except rules that need these strands:

1. **B makes lipids.** It charges a head of the wall. A charged head turns a loose tail atom into oil, which dissolves in the wall; two drops of oil join to a tail, and the tail catches a loose head. Making the oil at the wall matters: oil made anywhere else gathers in drops of its own.
2. **S marks some of the new lipids.** The mark is on the head and fades. Inside the cell the genome wipes it, so marks only last on the outside.
3. **Two marks that meet outside start a thread.** It has two growing ends. An end takes a loose block only if the block continues its line (`where a + c > 2.2`), so the thread grows straight on, and on a ball this leads around it.
4. **A messenger finds out if the ring is closed.** Where two ends meet, one waits and the other one sends a messenger along the thread. If it comes back to the waiting end, the thread is a ring. If it finds a loose end, these were two threads, and they simply become one longer thread. An end that ties onto the middle of a thread sends a messenger as well; if that thread turns out to be another one, the newcomer falls apart. No atom needs to know the whole ring.
5. **Only a closed ring contracts**, with the motor of recipe 24: it leaves out one block at a time. The blocks that are set free stay on the wall for a while and wipe marks, so no second ring starts.

### What was in the way

Most of the work went into threads. Each line is something that first went wrong, seen in the runs:

| Problem | What helped |
|---|---|
| A ring that contracts slowly slides to one side and off; a fast one cuts through the wall, which heals behind it | A motor in between (0.001 to 0.003 per round) |
| Where the ring sits decides the size of the daughters: 0.57 of the radius from the middle gives 12 to 15% of the wall, 0.26 gives 29%, 0.05 gives 47% | Threads that grow straight, so that they follow a great circle |
| Threads curled up, and small loops closed | `tension` 1.4 for the thread. `stiffness` had little effect |
| Threads grew through the wall into the cell. A ring that is partly inside cannot cut | An end only grows on heads that were touched from outside, and an end that does not touch such a head gets shorter again |
| Two threads that met took it for a closed ring, and both fell apart | The messenger |
| An end tied onto its own thread just behind its tip, and made a tiny loop | Blocks must age before an end can tie onto them |
| Several rings at once disturbed each other | In part: the blocks from a contracting ring wipe the marks. A signal carried by particles outside was too weak |
| Bubbles of fewer than about 2,000 lipids open and become a cup | A larger cell from the start: 4,500 lipids |

### How often it works

The recipe as it is, one cell in a space of 50 x 42 x 42, six runs of 60,000 steps from the start:

| Seed | First cut at step | Lipids in the parts at step 60,000 | Strands in them |
|---|---|---|---|
| 1 | about 47,000 | 5,946 and 521 | 63 and 0 |
| 2 | about 56,500 | 5,827 and 831 (and a drop of 221) | 116 and 3 |
| **3 (the default)** | **about 33,500** | **3,601 and 3,088** | **45 and 27** |
| 4 | about 50,500 | 4,255 and 2,440 | 86 and 29 |
| 5 | none | 6,565 (and a drop of 238) | 86 |
| 6 | about 49,500 | 3,411 and 3,245 | 60 and 37 |

The same with an empty bubble in a space twice as large (100 x 42 x 42, about 78,000 atoms), as in film 8:

| Seed | First cut at step | Lipids in the parts, soon after | Strands in them | At step 60,000 |
|---|---|---|---|---|
| 1 | about 40,500 | 4,580 and 1,441 | 68 and 2 | The small part has lost its genome and has stopped growing |
| 2 | about 56,500 | 5,404, 1,224 and 485 | 52, 1 and 0 | Three parts, two cuts |
| **4 (film 8)** | **52,950** | **3,765 and 3,013** | **59 and 43** | **Two cells of 3,932 and 3,180 lipids, both growing** |
| 5 | about 36,500 | 4,759 and 966 | 47 and 0 | The empty part has joined the cell again |
| 3, 6 | none | | | One cell of 7,115 and 7,009 lipids |

So 9 of 12 cells divided, and 4 of them into two large parts that both keep their genome and go on growing. In the others the small part got few strands or none. The size of the daughters follows from where the ring closed: in seed 5 of the second table half a radius away from the middle. Of the cells there that did not divide, seed 3 closed and contracted two rings without a cut, because large parts of them had got through the wall, and in seed 6 a long thread never closed properly. The empty bubbles kept their 4,500 lipids in all six runs.

| Genome | Lipids after 45,000 steps | Threads |
|---|---|---|
| None (the empty bubbles) | 4,500 | none |
| Without B (`ESF`) | 4,500 | none |
| Without S (`EBF`) | 6,008 | none |
| **Complete (`EBSF`)** | about 6,100 | yes |

What to keep in mind:

- **The parts were designed**, as in recipe 24: the way to make lipids, the straight thread, the messenger, the motor. Where a thread starts, where the ring closes, and who gets how many strands is left to chance.
- **The numbers of the last rules come from few runs.** I changed the rules until about half of the cells divided, and then counted anew with fixed rules, but only twelve runs.
- **A ring can still be mistaken.** If both ends of a thread run into the thread itself at about the same time, the messenger from one end finds the joint of the other one, and takes this for a closed ring. The thread then falls apart, and nothing is cut. Film 8 shows it: a first thread of 107 blocks is lost in this way at step 37,300. Then two new threads start, meet, become one, and close to the ring that divides the cell.
- **Oil gathers in one drop inside the cell** in some runs.
- **A second generation begins, but it does not live on.** Threads start on both daughters soon after the first division. I let seeds 3 and 6 of the first table run on to step 110,000. In seed 6 one daughter divided again at about step 82,500, into 3,192 lipids with 65 strands and 366 lipids without any. In seed 3 a small part of 583 lipids came off at about 97,500 and joined again, and at 105,000 the two cells had merged, with many strands outside. By then loose atoms were running out: about 7,500 of the 8,000 lipids that this space has heads for. More generations need more space and material, and rings that close nearer to the middle of small cells. Section 22 has cells that live on.

### Larger spaces

The films now use larger spaces, which also changed what happens in them:

- **Predators in 3D overtake their prey**, as in 2D. In film 6 the box is 8 times as large as before and the run goes on to step 300,000. Strands of prey and predators: 100 and 20 at the start, 1,808 and 22 at step 20,000, equal numbers at about 83,000, and about 350 and 1,060 from step 140,000 on. Both persist. To get there, predators must survive the long time without enough prey: they die of hunger with 0.0001 per round, as in recipe 23, and not 0.0005 as in recipe 21.
- **One prey and one predator (recipe 23) need more luck in a larger space.** In a space of 160 x 90, predators were still there at the end in 2 of 8 runs, and before in 7 of 14. The film shows one of these two (seed 6).
- **The cell of recipe 24** divided 0 to 2 times in 300,000 steps in this space (seeds 1 to 8: 7 divisions in all), and in 10 more runs of 200,000 steps not once. The film shows one of the best (seed 8). An empty wall next to it keeps its 50 atoms to the end, among the same loose atoms.

### New in the program

- `where a + c > 2`: a distance that the outer two atoms of a rule must at least have.
- `stiffness` and `tension` per element, and `freeAttraction`, see the README. With `freeAttraction` 0, loose atoms do not stick to a wall that attracts building blocks.

## 22. Cells in 3D that live for several generations

Section 21 ended with a cell that divides once. Its daughters did not live on: they merged, tore open, or never divided. In [recipe 26](../recipes/26-generations-3d.json) they do, and one cell becomes a family.

![Cells of two runs, from film 9: one cell with its genome divides into two and then four; in the other run, there are five cells at the end, and one of them is empty](media/generations-3d.png)

The recipe has the same parts as recipe 25. It starts with one cell of 4,500 wall molecules and 32 strands `EBSF`, in a space of 90 x 66 x 66 with about 233,000 atoms.

### What was in the way

Slices through the walls, and replays of single moments, showed the causes. They turned out to be connected:

| What went wrong | Why | What helped |
|---|---|---|
| Walls crumpled, tore at the old neck, and daughters merged | The cell doubled its wall in about 20,000 steps, but one attempt of a ring takes about 10,000. Unfinished wall molecules, tails without a head, gathered in drops, and these held the wall open: 78 of them in a whole cell, 680 after a division | The genome works at half speed. Unfinished molecules fall apart again (0.001 per round) |
| The wall could not follow the ring and folded inwards | Too much friction with the surroundings, which are not simulated as moving with it | `friction` 0.3 instead of 1 |
| Too soft, a cell creases; too firm, the ring slides off to one side | Particles inside press the wall outwards. The number per wall molecule decides | The genome makes particles that cannot get out (0.027 per round and strand, and they fall apart with 0.002) |
| Cells became firmer from generation to generation | Strands copied themselves faster than they made wall: 140 wall molecules per strand at the start, 80 after 60,000 steps | Copying is a third slower, so that the two keep pace |
| A thread was taken for a ring, and fell apart | Three threads had tied onto each other within 200 steps, and the messenger from one joint took the next joint for its own | The messenger waits at a joint (0.002 per round, 2,500 steps on average). The joint of a stranger falls apart within a few hundred steps, and then the messenger walks on |
| Threads went around the cell two or three times before they closed | The two ends passed each other side by side | An end also ties on through one loose block in between |
| Threads destroyed each other | A thread that runs into another one falls apart, and there were three or four at a time | Fewer marks, so that there is usually one thread |
| Strands got through at the neck while it was cut | Not certain. A ring of 60 blocks contracts in about 5,000 steps, and the wall has little time to close behind it | Atoms of the thread feel 10 instead of 0.3 friction, as if they were anchored, and the ring takes about twice as long. This is new in the program |

The first line cost the most time, because I looked for the cause in the place where the wall tore. Weaker attraction, a coat on the outer heads, fewer particles outside and a slower motor changed nothing. All cells that did not divide had smooth walls, so I took the division for the cause, and not the growth.

The last line began as a mistake. Many divisions are uneven, and I took it that rings slide to one side while they contract. So I gave the thread more friction, and the next four runs divided better. A direct test then showed that this was not the reason. I took four rings that had just closed, and let each of them contract with and without the extra friction. The plane of a ring divides the wall in two, and the table gives the share of the smaller side:

| Ring | When closed | Friction 0.3: end of the contraction | Friction 10: end of the contraction |
|---|---|---|---|
| 1 | 39% | 37% | 38% |
| 2 | 28% | 30% | 29% |
| 3 | 22% | 23% | 20% |
| 4 | 47% | 47% | 47% |

A ring cuts where it closed, with or without the friction. What does differ: from the same four starting states, strands had passed from one cell to the other in three of four runs without the friction (11, 7 and 2 strands within 50,000 steps), and in none with it. These are few runs, so I keep the friction without being sure of the reason.

Where a ring closes is chance: a thread is not stiff enough to come back exactly to its start after one lap. I tried two ways to centre it, a ring that first grows and threads that age faster, and neither helped. So daughters differ in size, and the smallest ones get few strands or none.

### How often it works

The recipe as it is, eight runs of 120,000 steps from the start. I chose the numbers of the rules with other runs, and then counted these eight without another change:

| Seed | First division at step | Smaller part of the wall | Divisions up to step 90,000, and those with more than 4 strands on both sides | Cells with more than 4 strands at 60,000 | at 90,000 | at 120,000 | Strands that crossed up to 60,000 | up to 90,000 |
|---|---|---|---|---|---|---|---|---|
| 1 | 40,000 | 29% (14 of 55 strands) | 3, 3 | 3 | 3 | 2 | 0 | 7 |
| 2 | 32,000 | 41% (22 of 54 strands) | 7, 3 | 3 | 4 | 3 | 5 | 27 |
| 3 | 19,000 | 18% (4 of 45 strands) | 3, 1 | 1 | 2 | 4 | 4 | 5 |
| **4 (the default)** | 55,000 | 15% (4 of 74 strands) | 3, 2 | 1 | 3 | 4 | 0 | 0 |
| 5 | 24,000 | 43% (18 of 52 strands) | 14, 3 | 1 | 2 | 2 | 23 | 52 |
| 6 | 34,000 | 32% (13 of 58 strands) | 3, 3 | 2 | 2 | 2 | 0 | 35 |
| 7 | 25,000 | 42% (20 of 46 strands) | 4, 3 | 2 | 4 | 4 | 1 | 94 |
| 8 | 25,000 | 45% (17 of 44 strands) | 8, 4 | 4 | 4 | 7 | 0 | 108 |

![Size of every cell over time in two of the runs](media/generations-tree.png)

- **All eight cells divided.** With recipe 25, nine of twelve had. In six of the eight, the smaller part got 29 to 45% of the wall and 13 to 22 strands; in the other two only four strands.
- **The families live on.** At step 90,000, each has 2 to 4 cells with more than four strands. In seeds 1, 2, 4 and 7, one of them or more is a granddaughter of the first cell, and in seed 8 this comes later, with 11 strands at step 120,000. Great-granddaughters appeared in five families, but with few strands.
- **Neighbours still mix sometimes.** "Crossed" counts strands that were in one cell and are in another one 1,000 steps later. Up to step 60,000 this is rare except in seed 5, where the two cells were one again at step 40,000, and the smaller one came back without strands. Later the cells fill the space and press on each other, walls open where they touch, and two cells are one for a while, or for good. By step 120,000, one strand had crossed in seed 4 and 417 in seed 2. Some of the later divisions are therefore cells that had joined and come apart again: they are the jumps in the right half of the picture.
- **After about 100,000 steps the space is full.** Of 34,000 loose heads, 23,000 to 28,000 are left at step 60,000, 15,000 to 21,000 at step 90,000, and 5,500 to 11,300 at the end.

| Genome | Wall molecules after 60,000 steps | Threads | Divisions |
|---|---|---|---|
| None | 4,500 | none | 0 |
| Without B (`ESF`) | 4,499, although the strands grew to 66 | none | 0 |
| Without S (`EBF`) | 12,390 | none | 0 |
| Complete, but no material for threads | 9,901 | none | 0 |
| **Complete, seed 8** | **14,216 in four cells** | **yes** | **3** |

These are single runs with the same seed. Without S the cell only got larger, and at the end its wall tore open.

### Cells with more genome grow faster

Daughters get their strands by chance, between none and more than half. This makes a difference that nobody has written into a rule. For all eight runs, up to step 90,000, I took every stretch of 8,000 steps in which a cell neither divided nor joined another one:

| Strands in the cell | Stretches | New wall molecules per 1,000 steps |
|---|---|---|
| none | 2 | 0 |
| 1 to 4 | 7 | 15 |
| 5 to 14 | 10 | 43 |
| 15 to 29 | 19 | 71 |
| 30 to 59 | 44 | 96 |
| 60 and more | 13 | 117 |

A cell without strands stays as it is. More strands make more wall, but not in proportion, because they share the surface that they work on. So cells differ in how fast they grow, and a cell passes on what it has when it divides. For natural selection, one thing is missing: all strands are the same. They would have to differ in a way that is copied, for example strands that copy themselves fast but make little wall, against strands that make much wall. Inside a cell the first kind would win, and among cells the second one.

### What to keep in mind

- **The parts were designed**, as in recipes 24 and 25. Left to chance are where a thread starts, where the ring closes, and who gets how many strands.
- **Daughters are often uneven.** About half of the divisions give the smaller part at least 30% of the wall.
- **A thread is still sometimes taken for a ring.** In the eight runs, 71 threads of 12 blocks or more began to contract, and 13 of them were not closed at the next look (every 1,000 steps). An open thread cannot cut a cell in two, so such an attempt is lost.
- **Oil gathers in a drop inside large cells** in some runs, as before.
- **Cells are found from their shape.** The program calls every closed inside a cell, and two cells may share a wall. Openings of up to about two atoms count as closed. The strands mostly confirm this: they stay in the cell that the program sees them in, apart from those counted in the table.

### New in the program

- `friction` for an element, for its atoms that have reacted.
- `cells.csv` finds cells in 3D by their closed insides, so cells that touch are still counted as two. Section 21 counted walls that do not touch. In recipe 25, the insides separate at step 31,000, and the walls at 33,500.
- Molecules inside a shell are placed side by side if they do not fit in one column, so a cell can start with more of them.
- In 3D, `--fill M=own` gives the wall of every cell its own colour, and `--cut` opens every cell in its own middle.

## 23. Natural selection between cells

Section 22 ended with one thing missing: strands that differ in a way that is copied. In [recipe 27](../recipes/27-cheaters.json) they do, and selection acts in two places at once, with opposite results. Inside a cell, strands that do nothing for it win. Among cells, those win that have few such strands.

![Cells with strands of both kinds, at four moments](media/cheaters.png)

*Blue: strands with B, which make wall. Orange: cheaters without B. Grey: walls. Three moments of one run, and the end of a control. At step 950,000, a large round cell on the left is packed with cheaters. At step 1,000,000 it has burst.*

### Two kinds of strands

The recipe continues recipe 15, in 2D, because a run there takes minutes instead of an hour. The genome is again `EBSF`, and its B makes the wall. The second kind is `ESF`, a strand without B:

- **It is copied faster, because it is shorter.** No rule says so. In open space, with strands of 0, 1, 2 and 3 B together, the shortest was the most common after 50,000 steps in three of three runs.
- **It uses the wall that others make.** In a cell with both kinds, it lives as well as they do. I call such strands cheaters.

I first tried strands with two and three B as well, as better wall makers. In single runs their cells grew more slowly than those with one B, because the longer strands were copied too slowly.

In recipe 15, a cell without B lives forever: its wall keeps its atoms, and nothing happens to it. Four additions make it possible for cells to die, and for their place to be taken:

| New rule | Effect |
|---|---|
| A wall atom leaves now and then (0.00004 per round) | A wall must be renewed, or it shrinks |
| A wall that is stretched too far tears, and then unravels | A cell that fills up without a larger wall bursts |
| Outside, a naked genome is destroyed | Strands need a cell |
| A strand loses its B (0.000002 per round), and cannot get it back | Cheaters keep appearing |

The limit for tearing comes from a measurement. I looked at wall atoms with one other between them. In two healthy runs, none of about 2,300 such pairs was more than 2.3 apart; in a cell crowded with `ESF`, half of them were more than 2.4 apart. The rule tears at 2.4, with a small chance per round, so that a short jolt does no harm. The rules for wear and tearing do not look at what is in a cell.

### First test: who wins where?

| Start | Steps | Wall makers in the end |
|---|---|---|
| Three cells with `EBSF`, three with `ESF` | 300,000 | 100% in 8 of 8 runs. After 100,000 steps, no cell with `ESF` was left |
| Six cells with three strands of each kind | 1,200,000 | First down to 4 to 15%. Then 100% in 5 runs, 72 and 56% in two. In one run, all cells died |

Strands do not lose their B in these runs yet. The first line is selection between cells alone, the second one shows both levels. Within 100,000 to 200,000 steps the cheaters take over inside the cells. But when a cell divides, a daughter sometimes gets only makers, by chance. Such cells grow and divide, while the cells full of cheaters burst. In five runs the makers had all cells for themselves after 590,000 to 1,130,000 steps, and in two they were still ahead or spreading at the end. In the eighth run the cheaters ruined everything: no maker was left at step 514,000, and the last cell died at 566,000.

### Second test: cheaters that keep appearing

Recipe 27 starts with twelve cells that have only `EBSF`. For the control, one rule is different: every strand makes wall at the same rate (`F1` instead of `B1`), so that B is of no use to the cell. Everything else is the same, also the loss of B. 8 runs each, 1.5 million steps:

![Share of strands that make wall, over time](media/cheaters-share.png)

| | Strands with B at the end | Change through selection between cells | Change inside cells |
|---|---|---|---|
| **B makes the wall** | **51%** (26 to 62) | **+43** (+16 to +66) | −93 (−111 to −75) |
| Every strand makes the wall | 8% (1 to 21) | −34 (−38 to −28) | −58 (−64 to −47) |

The changes are in percentage points, summed over the run, and together they are the whole change from 100%. The split is exact, see below.

- **Inside cells, the cheaters win**, with or without a use for B. This part also contains the loss of B itself.
- **Between cells, the makers win, but only if B is of use.** In the control this part is negative: there, cells with many of the short strands get ahead of the others.
- **It comes in waves.** In every run with a useful B, the share of makers rose again by 8 to 32 points at some time, in seed 4 from 34 to 62%. In the control, it never rose by more than 6 points.
- **It takes long.** Until about step 600,000 the two groups look alike, and only from step 1,200,000 on do they not overlap any more. A cell must first lose its last makers, and then it lives on its old wall for a while.

**It does not settle, but it lasts.** Four of the runs went on to 3 million steps. After step 1,500,000, the share of makers moved between 20 and 94%, and its mean was 44 to 62%, depending on the run. The run that was lowest at step 1,500,000, with 26%, was at 86% later. Over 3 million steps, selection between cells added 119 to 159 points, and the changes inside cells took away 180 to 214. Both go on all the time, and neither side wins. In the picture, the mean of the second panel is over these four runs from 1,500,000 on, and that of the first one over the seven runs that still had cells.

Two more controls, 4 runs each:

| | Strands with B at the end |
|---|---|
| No cells: 60 strands `EBSF` in open space | 8 to 10% |
| Cells that cannot divide (the first rule for joints is off) | All cells died, the last ones between steps 588,000 and 1,146,000 |

### How cells end

For all 16 runs of the second test, I took what a cell contained when the program saw it for the last time. Divided by the time that cells of this kind had lived, this gives the ends per million steps:

| In the cell | B makes the wall | Every strand makes the wall |
|---|---|---|
| Only strands with B | 1.1 | 1.0 |
| Both kinds | 0.7 | 0.2 |
| **Only cheaters** | **4.0** | 1.4 |
| Nothing | 10.6 | 10.2 |

If B is of use, cells with only cheaters end about four times as often as those with only makers. Some of them burst: 22 of the 84 had more than 15 strands, and walls tore 17 to 29 times per run. In the others the wall wears down until it has fewer than 12 atoms, and the program does not count that as a cell any more. Cells with both kinds last as long as those with only makers. This is why selection between cells is slow: it does not see the cheaters until the makers are nearly gone.

### Where this is known from

This is the *stochastic corrector* of Szathmáry and Demeter ([1987](https://originoflife.net/stochastic_corrector)): genes that compete in a cell can live together if cells are selected, and if chance gives daughters different shares. It has been seen with real molecules. Matsumura and others ([2016](https://pubmed.ncbi.nlm.nih.gov/27940874/)) copied RNA in droplets. Parasites, shorter strands that are copied faster, took over in bulk. Droplets alone only slowed this down; droplets that were selected for what the RNA does prevented it. My control with the useless B corresponds to their droplets without selection. I know both papers from summaries, not from the full text.

The way to split a change into two levels comes from the Price equation. A cell counts together with everything that has split off from it since the last look. If its descendants have a larger part of all strands than it had, its share of makers gains weight: this is selection between cells. What changes in the share from a cell to its descendants belongs to the inside.

### What to keep in mind

- **Designed:** that B makes the wall, that it can be lost, that walls wear out and tear, and that strands cannot live outside. **Not designed:** that cheaters are faster, that their cells burst, and which of the two levels is stronger.
- **Cheaters are not beaten.** They come back in every run, and selection between cells only holds them back. That needs cells that divide and die often enough. With walls that wear out about four times faster (0.00015), all cells with strands were gone in 4 of 4 runs of the mixed start, within 120,000 steps.
- **Chance is large.** In the second half of the runs, only 15 to 40 cells with strands live at a time. With the mixed start, in a space half as large, two runs came down to a single cell before they recovered, and one did not recover.
- **The cells are not pretty.** They have more wall than they need, and lie in folds, as in recipe 15.
- **Two mistakes on the way.** At first no strand ever lost its B, and I had two groups of runs with 100% makers. The control gave it away, because there nothing should hold cheaters back. Strands were too stiff for the rule: a new bond needs contact, unless the rule allows a longer reach (`where a + c < 2.3`).

  The second one came to light when I looked at the steep jumps in the curves. Up to ten cells disappeared at once, healthy ones among them. The walls of neighbours are often joined for a while, at the joints from which a division starts, and about a third of the cells were joined to another one. A tear ran on through the joints and took the neighbours along. Now a joint lets go before the tear reaches it. I tested this from the state just before such an event, four times each: with the old rules, all six cells of a joined group were lost every time, and with the new ones at most the full cell and an empty one. All numbers above were measured after this correction. The first series, with the old rules, gave the same picture with a larger distance: 39 to 76% with a useful B, 1 to 12% without.

### New in the program

- `"output": { "trait": "B" }` follows an element in the molecules inside cells, and reports how much of its change comes from selection between cells and inside them. `selection.csv` has the course, and `sweep` compares the numbers.
- The check of a recipe warned that the space of recipe 27 is too full, although atoms move there almost as freely as in recipe 15 (70 to 82% of the mean squared shift). It now takes into account that free atoms hardly get in the way if `freeRepulsion` is low.
- 348 automatic tests.

This repeats the second test with its control and the cells that cannot divide, in about 40 minutes on 8 cores:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/27-cheaters.json --seeds 8 --no-growth --variant "every strand makes wall: rules.12=F1 + M0 -> F1 + M12 @0.005" --variant "no division: rules.16=off"
```

## 24. Why the cells stopped dividing, and colonies

In film 4, the number of cells stopped at three, and the number of strands stayed about the same. The question was whether these belong together. They do: the strands were alive, but most of them were waiting. Section 20 had suspected a lack of food. That was one of several causes, and not the first one.

![One cell becomes a colony](media/colony.png)

*[Recipe 28](../recipes/28-colony.json), seed 1. Every cell that has come off gets its own colour. Cells of the same colour are still joined. Grey: walls without strands.*

### What the strands were waiting for

I looked at the states of the atoms in cells that had stopped, and changed one rule at a time.

| What was in the way | What helped |
|---|---|
| **A copy got stuck.** A loose atom that a strand had caught on the wrong side was held for about 5,000 steps | It is let go sooner (0.01 instead of 0.001 per round). Without this, the number of strands stood still |
| **Food did not get in fast enough.** There were seven to eight times fewer loose atoms per area inside than outside, because cells are crowded (1.49 atoms per area, outside 1.14) | 45% more food in the space, and less filler. Growth was about three times as fast |
| **The wall was too long.** Cells had more wall than they needed, and folded | The wall wears out everywhere on the outside, and takes in new atoms only where it is stretched. A cell can only have as much wall as its genome keeps up, so it stays round |
| **Joints did not notice the genome** in a wall that is stretched, so that walls joined but were not cut | A mark may also arrive at the next atom of the wall |

After that the strands multiplied, and the opposite problem appeared: the cells did not divide often enough, and one of them became a giant. A thread could hold on to a wall when it was only 20 blocks long, and so it cut off small pieces with two or three strands, which starved. In a large cell, on the other hand, threads gave up long before they had crossed it. What a cell needs is a sense of its own size. It now has one, although no rule measures anything:

- **Threads are stiff and grow forwards**, instead of curling up.
- **A thread holds on only if it meets the wall head-on**, and when it has at least 25 blocks. In a small cell there is no room for that.
- **A short thread soon gives up, a long one hardly ever does** (0.001 and 0.0002 per round). So a small cell grows first, and a large one gets divided.

Each step alone made something else worse. For example, threads that hold on at 30 blocks but grow slowly led to one giant with 149 strands and no division.

### Result

Both recipes in the same space of 240 by 135, with one cell at the start, after 230,000 steps. In brackets: cells that can be told apart but are still joined to another one.

| Seed | Rules of recipe 24: cells | Strands | Recipe 28: cells | Strands |
|---|---|---|---|---|
| 1 | 1 (+1) | 15 | **10 (+5)** | 134 |
| 2 | 1 | 14 | **6 (+3)** | 99 |
| 3 | 2 (+1) | 19 | **7 (+1)** | 124 |

With seed 1, there are 14 cells after 270,000 steps, and four more that are still joined. They hold 176 strands, and the largest wall has 77 atoms. Most cells are close to circles: a roundness of 1 is a circle of bonds that touch each other, and the mean is 1.1 to 1.2, because the walls are slightly stretched.

The film shows seed 1, the best of the three.

I let seed 1 run on. It does not slow down, because at step 500,000, three quarters of the atoms are still loose. But its cells differ more and more: half of them have nine strands or fewer, and the largest one has 271.

| Step | Cells with a genome | Walls without one | Strands | Strands in the largest cell |
|---|---|---|---|---|
| 100,000 | 4 | 5 | 28 | 11 |
| 200,000 | 9 | 2 | 96 | 42 |
| 300,000 | 13 | 3 | 216 | 84 |
| 400,000 | 27 | 1 | 524 | 96 |
| 430,000 (end of film 4) | **31** | 3 | 672 | 147 |
| 500,000 | 39 | 2 | 1,036 | 271 |

These numbers include cells that are still joined to another one.

### Cells without a genome

One of them is there on purpose: the empty wall that lies next to the first cell at the start, as a control. The others come from divisions. Of the 59 cells that had come off by step 500,000, ten had no strand from the beginning, and seven started with one to three strands and lost them. None of them ever got strands again. Their walls shrink to 12 atoms and break up after a while, so there are never more than a few at a time.

The rules allow this. A joint is cut only if a particle that has touched a strand has arrived on both of its sides. This mark lasts for about 10,000 steps, though, and a strand can drift back to the other side in that time. Then the mark says "there is a genome here", but it is out of date.

So these cells are to be expected, but they are not needed for anything. I tried marks that fade sooner, with one run each until step 320,000:

| The mark fades (per round) | Cells that came off | Of these, without any strand | With one or two |
|---|---|---|---|
| 0.0005 (recipe 28) | 22 | 4 | 6 |
| 0.002 | 14 | 1 | 6 |
| 0.005 | 30 | **1** | 7 |

Daughters with one or two strands remain. They are the real problem of small numbers: whether both sides get enough is left to chance.

### Two mistakes that looked like physics

- **Cells vanished that were still there.** The program finds cells by walking around the areas that bonds enclose. Where a wall lay across itself, this failed, and an intact cell was missing from the count and lost its colour. Now a crossing counts as a corner.
- **A thread dissolved a whole wall.** I had let threads count their length with the states 1 to 10. But in the rules for copying, `x10` means "falls apart" for every element, and this spread through the thread into the wall. States that are free for one element can have a meaning in a general rule.

### Selection between round cells

[Recipe 29](../recipes/29-round-cheaters.json) repeats section 23 with these cells: strands with a B make wall and pressure, those without do nothing for their cell and are copied faster. Six cells start with different shares.

![Selection between round cells](media/round-cheaters.png)

*Blue: strands with B. Orange: strands without. The colour of a cell shows its mixture.*

| Seed | Share of strands with B: start, 50,000, 100,000, 250,000 steps | Selection between cells | Inside cells |
|---|---|---|---|
| 1 (film 10) | 56, 45, 63, **83%** | +42 | -15 |
| 2 | 56, 50, 52, **71%** | +38 | -23 |
| 3 | 56, 41, 50, **55%** | +22 | -24 |
| 1, B of no use | 56, 28, 25, **20%** | -9 | -27 |
| 2, B of no use | 56, 28, 13, **4%** | -30 | -22 |
| 3, B of no use | 56, 32, 26, **16%** | -19 | -21 |

The last two columns are percentage points, as in section 23. In the control, every strand makes wall and pressure, with or without a B. Inside the cells, the shorter strands win in all six runs. Between the cells, strands with a B win only where the B does something. Seed 1 ran on until step 400,000 for the film. By then, **96%** of the strands have a B, and there are 33 cells with strands instead of six.

Two things are clearer than in section 23. The cells are round and stay apart, so that one can see which one lives. And the outcome comes sooner, within 250,000 steps instead of 1.5 million, because the cells start with different shares, and because their walls wear out.

### The same question in 3D

In film 9, too, the number of cells stopped at three or four. I looked for the brakes in the same way, mostly with one or two runs per variant, so the numbers are only a guide.

- **Strands were waiting here as well.** 38 of 41 strands stood still, although there was enough food, because a copy starts so rarely (0.0016 per round). With 0.005 to 0.01, the strands multiply two to three times as fast.
- **But the wall does not follow.** After 18,000 steps, a cell with 38 strands had 5,898 wall molecules, and one with 89 strands 6,386. So more strands alone do not make more cells. The wall takes in material at a pace that depends mostly on its own size, and on the food around it.
- **Daughters hung together for a long time.** The ring gets shorter so slowly that it was still around the neck 10,000 steps after the insides had separated. In between, the neck opened again now and then, and two cells were one. A ring that is much faster from the start is worse: it pinches off small buds, most of them without strands. What helps is a ring that is slow at first and fast when it is small, and whose last blocks also take apart the wall in the neck.
- **Several threads get in each other's way.** A thread that runs into another one falls apart. Of large cells with 4,000 wall molecules and more food, none had divided after 14,000 steps in two runs, although their threads were up to 142 blocks long. With five times fewer starts, the ring closed in both runs, and one of the cells divided into halves with 55 and 49 strands within 16,000 steps.
- **Blocks of a thread must not age too quickly.** An end can only tie onto old blocks, which keeps a thread from closing in a small loop at its own tip. With three times faster ageing, six of eight daughters were small buds with one to eight strands. With slow ageing, five of eleven got 10 to 15.
- **The cut must not be too short.** After the ring has cut the neck, its last three blocks go on taking wall molecules apart for about 2,500 steps. That looked harmful, because cells sometimes grew together again soon after. But with a five times shorter time there were 10 to 12 cells between steps 19,000 and 21,750, instead of 12 to 14.
- **Walls that repel each other leak.** I tried this to keep neighbours apart. But the repulsion also acts within each wall.
- **Daughters do not drift apart.** A cell has about 8,000 atoms and moved only 0.4 to 0.9 atom diameters in 10,000 steps. So a family from one cell becomes a clump, and the next ring can cut into the wall of a neighbour. Then the two holes probably grow together, because cells often merged soon after a cut. This is why [recipe 30](../recipes/30-family-3d.json) starts with nine cells in a larger space.

Nine cells in a space of 130 by 80 by 80, with 658,000 atoms. Each row is one run with the same start:

| A thread starts (per round) | Blocks age (per round) | Cells after 14,250 steps | After 23,500 | Most, up to step |
|---|---|---|---|---|
| 0.05 | 0.001 | 13 | 12 | 13, up to 23,500 |
| 0.01 | 0.003 | 9 | 13 | 15, up to 27,250 |
| **0.01** | **0.001** | 10 | 14 | **18**, up to 32,750 |

![Eighteen cells in 3D](media/family-3d.png)

*Recipe 30 near step 26,700. Every cell has its own colour. Grey: a wall that has been open for a longer time. Red: threads.*

The last row is recipe 30, and the end of film 9. From step 25,500 to 28,250 there are 18 cells if one counts those that open for a moment (up to 1,250 steps). After that some grow together again, and by step 32,750 there are 16. So this is not yet a population that keeps growing. What is missing in 3D is what recipe 28 has in 2D: a wall that wears out, so that a cell cannot get larger than its genome allows. The cells here only get larger, up to 6,500 wall molecules, and the larger they are, the longer a thread has to be.

### What to keep in mind

- **Designed:** the threads, their patience, and the wear of the wall. **Not designed:** when a cell divides, where, and who gets how many strands.
- **The balance is delicate.** Growth and division must have about the same pace. With threads that start a little less often (0.0002 instead of 0.0003), one cell in seed 1 became more than twice as large as the others.
- **Not every daughter lives.** Some get no strands at all, and those that get only one or two often lose them. Their empty walls shrink.
- **Food runs out in the end.** The space holds a fixed number of atoms, so a colony cannot grow forever.

### New in the program

- Shots have more options: `vivid` for stronger colours of molecules, `loose` and `layer` for the loose atoms near a wall, `counter` for numbers without a diagram, `snapshots` for very large runs, and `fill "M=mix"` for cells that show the mixture of their strands. The box with the reactions is half as large.
- `"at"` places a ring or a shell.
- `fixed-box` lets the camera look at a point away from the middle of a 3D box. Before, the edge of the box moved along with the camera, and cells on it were drawn as tiny balls. In 3D, cells keep their colour when they open or join for a moment, and walls that stay open turn grey.
- The numbers and their curves are in a flat panel in the lower right corner, captions begin on the left, and the step is at the top right. So the middle of the picture stays free.
- `clean` keeps the pictures of every shot without words. New captions or another layout then take a minute or two instead of hours, and several shots can be drawn at the same time.
- `chemlab join` puts films together, with crossfades and music.
- A film can be made with 60 pictures per second and looks the same, see below.
- `pieces` draws a long shot at several places at the same time. A piece follows the pictures and the colours before its start for a while. Even so, some atoms in a tightly packed wall end up in another place than in the piece before. So the atoms of that piece move there during its last half second. Across a joint, they then move no further than usual (0.032 atom diameters on average in a 3D cell, instead of 0.18 without this). Without edges of the box, a loose molecule can also be drawn at another side in the next piece, which does not know where it came from. In the big 3D colony, one strand vanished at a joint and another one jumped. So the next piece now draws this half second as well, and the piece before fades into it.
- A larger picture shows the same as a small one. Before, the lines around cells, the glow and the shadows between atoms had a size in pixels, so in 4K they were only half as wide.
- `fill "M=family"` gives daughters a colour close to that of their mother, `divisions` lets both shine for a moment when a cell divides, and `no-edge` draws every cell in one piece, see below.
- 384 automatic tests.

### Families, divisions, and cells at the edge

**Cells that came apart in the picture.** In one shot, a cluster of yellow atoms and a red thread flickered in the middle of the 3D colony for a moment. They belonged to a cell that lies across the edge of the periodic space. As long as its wall is closed, the program knows that it is one cell, and draws it in one piece. But its wall opened a few times for some hundred steps. Then every molecule was on its own, and those beyond the edge appeared at the opposite side. The colony of recipe 28 had a similar problem: it has grown beyond the upper edge, so the rest of these cells was at the bottom of the picture.

Three things solve this:

- What belongs to a cell stays with it as long as this cell cannot be found.
- The middle of each cell is followed as a path that goes on beyond the edge. A daughter starts next to her mother.
- With `no-edge`, every cell is drawn once, where this path has led it. What leaks out of a cell stays near it.

Three smaller faults of the same kind remained. When two free atoms in a cell join, it takes up to 100 steps in 3D until the program knows in which cell the new molecule is. Until then it was sometimes drawn in another cell, and then jumped. Now it is at once where the nearest atom of a wall is. A thread sometimes reaches from one cell into the next one, although these two are drawn at different sides. Each part of it is now drawn with the wall that it touches, otherwise it would hang in empty space. And a molecule that really moves from one cell to another may have to get to the other side of the picture. It fades and comes back there within 0.6 seconds.

One fault of this kind was left in the 3D films: faint coloured specks that lit up in empty space. When a cell loses an atom, this atom is free, and a free atom may be drawn at the opposite side. The light of the breaking bond was drawn at the same place. It now stays at the cell that loses the atom. At least one very dim speck is left in the final video, at about 7:57 and for half a second; its cause is not known yet.

The simulation is the same as before. This only changes where things are drawn.

**Colours of families.** All cells of a run are put in one row: daughters at both sides of a founder, each followed by her own descendants, and small families first. The place in this row is the hue. In the colony with 52 recorded cells, half of the daughters are within about 10 degrees of their mother on the colour circle. Two neighbours in the row also differ in brightness. A daughter starts with the colour of her mother and takes on her own within about two seconds.

**Divisions.** Mother and daughter shine for about two seconds, but only if both have something inside. The light begins when there are two cells. At first it began a little earlier, around both halves together, and then jumped. A wall that closes again after it was open does not count as a new cell.

### Sixty pictures per second without a new simulation

A smaller time step would be the wrong way to get more pictures. Heat is random at every step, so a run with half the step is a different run: cells divide elsewhere and at other times, and no caption or camera would fit any more. The probabilities of the rules are given for one reaction round, that is, for five steps, so they would have to change as well.

It is not necessary either. A film shows only a part of the steps that are calculated, and each picture is an average of the positions around its moment. At 60 pictures per second, 539 of the 613 seconds of the six films still have at least one step per picture. In the other 74 seconds, the slowest close-ups, two pictures sometimes lie within one step, down to 0.35 steps per picture. The average then moves on smoothly from one to the next.

Five things in the drawing were counted in pictures instead of seconds, though: the pace of a film, how long and how brightly a new bond flashes, up to which pace bonds are stretched, how fast atoms and colours follow their averages, and how often atoms that overlap are pushed apart. All of them now depend on time. A test compares both rates: at a slow pace, an atom is less than 0.01 atom diameters from where it is at 30 pictures per second.

## 25. The full video, and what is new

### The video

Films 1, 3, 4, 7, 9 and 10, joined with cross-fades and music: 9 minutes and 55 seconds in 3840 by 2160 with 60 pictures per second. All 35,730 pictures were drawn in one night, in 4.9 hours on all 16 threads. Runs, steps and cameras are those of the last draft in 1920 by 1080, so the larger version shows the same scenes at the same moments.

![A colony of cells in 3D](media/shot-colony-3d.jpg)

*The end of film 9: recipe 30, seen from close by. Colours show who descends from whom.*

- **Every picture was read back and compared with the draft.** There are no faulty pictures, no jumps, and none that stand still, apart from the fade-in.
- **Two small flaws are left**, both in the 3D colony: the dim speck of section 24, and loose strands that shrink to a thin line for less than half a second.
- **The pictures without words are worth keeping.** With `clean`, every shot stays available without captions. A short upright version for phones was cut from them without drawing anything again. Mirrored along the diagonal, a wide picture becomes an upright one, and the light still comes from the upper left.

### What is new, and what is not

Before publishing, I looked for earlier work that shows the same. Some papers were not freely available, and the last column says what I could read.

| Work | Space | Wall of the cell | Genome that is copied | Division | Read |
|---|---|---|---|---|---|
| Ono and Ikegami [1999](https://arxiv.org/abs/adap-org/9905002) | 2D, grid | closed film | no | yes, and daughters go on | paper |
| Madina, Ono and Ikegami [2003](https://doi.org/10.1007/978-3-540-39432-7_7) | 3D, grid | not known | not known | not known | title only |
| Madina and Ikegami [2004](https://doi.org/10.7551/mitpress/1429.003.0078) | 3D, free particles | "simple protocellular structures" | not known | not known | abstract |
| Fellermann and others [2006](https://arxiv.org/abs/nlin/0612024) | 3D, free particles | none; a drop of oil with a skin of surfactants | yes, at the surface | yes, one cycle | part of the paper |
| Hutton [2007](https://doi.org/10.1162/artl.2007.13.1.11) | 2D | ring of bonded atoms | yes, and it makes enzymes | yes | abstract and code |
| Cabaret [2023](https://arxiv.org/abs/2311.10761) | 2D, free particles | closed | no | yes, several in a row | paper |
| Here, recipes 24 and 28 | 2D, free particles | ring of bonded atoms | yes, and it makes the wall | yes, up to 39 cells from one | |
| Here, recipes 26 and 30 | 3D, free particles | double layer of lipids | yes, and it makes the wall | yes, over several generations | |

**Not new:**

- Strands that copy themselves from local rules (Hutton 2002), and cells in 2D with a genome that divide (Hutton 2007).
- Vesicles that grow, repair themselves and divide (Cabaret), and a complete life cycle of a simple protocell in 3D (Fellermann).
- Selection between compartments that holds cheaters in check (Szathmáry and Demeter; Takeuchi and Hogeweg [2009](https://doi.org/10.1371/journal.pcbi.1000542)).
- The lipid model (Cooke, Kremer and Deserno [2005](https://arxiv.org/abs/cond-mat/0502418)).

**Not found elsewhere:** all of this together in 3D, that is, free particles, a wall that is a double layer of lipids, a genome that is copied inside and makes this wall, and a ring that divides the cell, over several generations. I may have missed something, and the two papers by Madina and Ikegami are the closest ones that I could not read.

**What can be claimed.** No new structures were discovered. The parts of the cells and their rules were designed, step by step and with many failures (sections 16 to 24). What was not designed is what the parts do together: when a cell divides and where, who gets how many strands, which families last, and that cheaters win inside a cell and lose with it. The replicators of section 17 are the exception. A search found their rules, but what they do, copying a short strand, is known.
