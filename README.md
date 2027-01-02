# Artificial Chemistry

A command line simulator for experimenting with artificial chemistries. Atoms are soft balls that move, collide and bond in 2D or 3D, and react by simple local rules written in a text file. The goal is to find out what emerges. So far these are polymers, membranes, molecules that copy themselves, predators that feed on them, and cells with a genome that grow, divide and compete, in 2D and in 3D.

![A colony of cells in 3D, every cell in its own colour](research/media/shot-colony-3d.jpg)

*Cells in 3D. This colony grew from nine cells with a genome inside ([recipe 30](recipes/30-family-3d.json), 658,000 atoms). The red lines are threads that will divide a cell.*

No rule counts the cells, and none tells a cell when or where to divide. The parts of the cells and their rules were designed, though. What is new here and what is not is in [section 25 of the report](research/REPORT.md#25-the-full-video-and-what-is-new). Experiments, design and roadmap are in the same [report](research/REPORT.md). The first version of this project, a GPU application with a 3D view, is kept in `legacy/` for reference.

## Gallery

The pictures are from the [films](#videos), which are made with this program.

### In two dimensions

<table>
<tr>
<td width="33%" valign="top"><img src="research/media/shot-strand.jpg" alt="A strand of four atoms with a nearly finished copy beside it"><br>A strand of four atoms builds a copy of itself from loose ones (<a href="recipes/07-replicator-proofreading.json">recipe 07</a>)</td>
<td width="33%" valign="top"><img src="research/media/shot-hunt.jpg" alt="Two red strands among many green ones"><br>Predators (red) can only copy themselves with an atom that they take from their prey (green) (<a href="recipes/23-one-predator.json">recipe 23</a>)</td>
<td width="33%" valign="top"><img src="research/media/shot-thread.jpg" alt="A round cell with coloured strands and a long yellow thread inside"><br>A cell in 2D. Its genome makes the wall, the pressure inside, and the yellow thread that will divide it (<a href="recipes/28-colony.json">recipe 28</a>)</td>
</tr>
<tr>
<td width="33%" valign="top"><img src="research/media/shot-division.jpg" alt="Two round cells side by side"><br>The same cell a little later: the thread has pulled the walls together, and there are two cells</td>
<td width="33%" valign="top"><img src="research/media/shot-colony-2d.jpg" alt="A cluster of about thirty round cells with outlines in different colours"><br>The colony that grew from this one cell. Related cells have similar colours</td>
<td width="33%" valign="top"><img src="research/media/shot-selection.jpg" alt="Many blue cells and a few orange ones"><br>Natural selection between cells: those with strands that make wall (blue) have nearly replaced those with cheaters (orange) (<a href="recipes/29-round-cheaters.json">recipe 29</a>)</td>
</tr>
</table>

### In three dimensions

<table>
<tr>
<td width="33%" valign="top"><img src="research/media/shot-predators-3d.jpg" alt="Many red and some green strands in a box"><br>Predators and prey in 3D, after the predators have multiplied (<a href="recipes/21-eating-predators.json">recipe 21</a>, film 6)</td>
<td width="33%" valign="top"><img src="research/media/shot-bubbles-3d.jpg" alt="Blue and yellow lumps and rounded pieces in a box"><br>Loose lipids gather by themselves and hide their yellow tails from the open (<a href="recipes/04-lipids-3d.json">recipe 04</a>)</td>
<td width="33%" valign="top"><img src="research/media/shot-wall-3d.jpg" alt="Close-up of a cut ball: a yellow layer between two blue ones, and coloured strands inside"><br>The wall of a 3D cell, cut open: a double layer of lipids, with the genome inside (<a href="recipes/26-generations-3d.json">recipe 26</a>)</td>
</tr>
<tr>
<td width="33%" valign="top"><img src="research/media/shot-ring-3d.jpg" alt="A blue ball with a red line on it, in a cloud of red dots"><br>A thread grows around the cell. When its ends meet, the ring contracts</td>
<td width="33%" valign="top"><img src="research/media/shot-division-3d.jpg" alt="Two cut balls, one blue and one violet, with strands inside and a red ring"><br>After the division, cut open: two cells, each with its own genome</td>
<td width="33%" valign="top"><img src="research/media/shot-family-3d.jpg" alt="Four balls in blue, turquoise and violet that touch each other"><br>Two divisions later: a family of four</td>
</tr>
</table>

## Quick start

Needs the .NET 10 SDK.

```powershell
dotnet build -c Release
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe run recipes/07-replicator-proofreading.json
```

One strand `EABF` turns a soup of 1,500 atoms into about 250 copies of itself in roughly six seconds. The run folder then contains `sheet.png`, an overview of the whole run. To get a video (needs [ffmpeg](https://ffmpeg.org) on the PATH):

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe video runs/replicator-proofreading-s1
```

| Command | Purpose |
|---|---|
| `chemlab run <recipe.json>` | Simulate and save the results in a folder |
| `chemlab resume <run folder> --steps 1e6` | Continue from the latest snapshot, exactly as if the run had never stopped |
| `chemlab sweep <recipe.json>` | Run many variants of a recipe with several seeds and compare them |
| `chemlab growth <run folder>` | Test which molecules of a run copy themselves |
| `chemlab search <recipe.json>` | Look for rules that make molecules copy themselves |
| `chemlab family <run folder>` | Show and draw who descends from whom |
| `chemlab sheet <run folder>` | Redraw the overview, for example in other colours |
| `chemlab render <run folder>` | Save single pictures (PNG) |
| `chemlab video <run folder>` | Make a video (MP4) |
| `chemlab film <film.json>` | Make a video of several shots, described in a file |
| `chemlab check <recipe.json>` | Explain a recipe and report likely mistakes |
| `chemlab bench` | Measure the speed of this machine |

`chemlab help` lists all options. `--set` changes any recipe entry without editing the file, for example `--set physics.temperature=1.2 --set elements.A.count=500`.

## Recipes

A recipe is a JSON file; comments are allowed and misspelled entries are reported. Only `elements` is required.

```jsonc
{
  "name": "example",
  "steps": 300000,
  "space": { "dim": 2, "size": [60, 60] },          // or 3 and [20, 20, 20]; the edges wrap around
  "physics": { "stiffness": 10 },                   // also temperature, friction, repulsion, bondStrength, bondLength, tension, freeRepulsion, freeAttraction, dt
  "elements": {
    "A": { "count": 900, "maxBonds": 3 },
    "B": { "count": 6, "stiffness": 300, "tension": 1.1 }   // chains bend less around a B than elsewhere
  },
  "attraction": [ { "between": ["A", "A"], "strength": 0.5, "range": 1 } ],   // below 0: they keep each other at a distance
  "molecules": [ { "structure": "B1-A2", "count": 3 } ],   // or a ring, see "Cells" below, or random chains, see "Search"
  "rules": [ "B0 + A0 -> B1-A2", "B1 + A0 -> B2-A1", "A1 ^ A2 -> A2-A3", "B2-A3 -> B1+A4" ],
  "environment": { "flood": { "every": 30000, "fraction": 0.5 }, "mutation": 0 },   // mutation: chance per atom and step of a random new state
  "output": { "metricsEvery": 2000, "snapshotEvery": 50000, "pictures": 12 }   // pictures on the overview sheet, 0 for none
}
```

Units: atom diameter 1, atom mass 1, and energies in units of the temperature. `tension` above 1 makes chains pull themselves straight a little, which keeps walls smooth. An element can have its own `stiffness` and `tension`: they apply where one of its atoms is the middle one. It can also have its own `friction`, for its atoms that have reacted: more friction makes a structure hard to push along. With `"freeAttraction": 0`, only atoms that have reacted (state above 0) attract others, so that free atoms do not cover a sticky surface.

### Rules

An atom has an element, which never changes, and a state, which rules can change. `A3` is an atom of element A in state 3.

| Rule | Meaning |
|---|---|
| `A0 + B0 -> A1-B1 @0.1` | Two atoms that touch and are not bonded become bonded, with a probability of 0.1 per reaction round |
| `A1-B1 -> A0 + B0` | A bond breaks |
| `A1 ^ A2 -> A2-A3` | Not bonded to each other, but both bonded to the same atom |
| `x3 ~ y6 -> x2-y3` | Not bonded, but connected through at most three bonds. `x`, `y`: any element; the same letter means the same element |
| `A5 -> A0 @0.01` | One atom changes by itself |
| `A1-B1 + C0 -> A0 + B1-C1` | Three atoms; the middle one touches or is bonded to both others. Here a bond moves from A to C |
| `a:M1-b:M1 + c:M0 -> a:M1-c:M1-b:M1` | Names tell which atom is which when the order changes. Here an atom is inserted into a chain |
| `x10-y* -> x10+y10` | `*` = any state. Here a chain falls apart, atom by atom |
| `A{1-5,7} + B0 -> A*-B1` | `A` in one of these states. On the right, `*` keeps the state that the atom has |
| `x5+y0 -> x7-y6 @0.001 where x y in A B C and x != y` | Conditions on the elements behind the small letters. Here a copying error: next to an A, a B or C is built in instead of another A |
| `a:M1 + b:S1 + c:M1 -> a:M2-c:M2 + b:S1 where a !~ c` | The opposite of `~`, for atoms with names. Here S joins two parts of a wall, but not two atoms of the same corner |
| `a:M2-b:M2 + c:S1 -> a:M3-b:M3 + c:S1 where a + c` | S must touch both. Without the condition, only the middle atom has to touch the other two |
| `a:Z1-b:Z1-c:Z1 -> a:Z1-c:Z1 + b:Z2 @0.01 where a + c < 2.3` | The outer two may be up to 2.3 apart instead of touching. Here a chain leaves out an atom, and the new bond draws its ends together: a small motor |
| `a:Z2-b:Z3 + c:Z0 -> a:Z2-b:Z2-c:Z3 where a + c > 2` | The outer two must be at least 2 apart. Here a chain only takes an atom that continues its line, so it grows straight |
| `off` | No rule. The place in the list stays, so other rules keep their numbers |
| `A0 + B0 -> A1-B1 // they join` | A remark. Videos can show it when the rule is used, see `--reactions` |

Of three atoms, exactly those joined by `-` are bonded, before and after. `^` and `~` work only between two atoms. If several rules fit the same atoms, chance decides; a rule with a named state does not take precedence over one with `*`.

There is a reaction round every 5 steps (`reactions.every`), and an atom reacts at most once per round.

## Results

Each run gets a folder, by default `runs/<name>-s<seed>`:

| File | Content |
|---|---|
| `summary.json` | Final numbers, how often each rule fired, and warnings |
| `metrics.csv` | Free atoms, bonds, molecule sizes, loops, rings, reactions and temperature over time |
| `species.csv` | The most common molecules over time |
| `family.csv` | Births and ends of molecules that were built on a parent |
| `cells.csv` | Closed cells over time: size, contents, mother, and the cell around them, if there are any. In 3D, `wall` is the number of molecules in the wall, and `area` is the volume inside |
| `selection.csv` | How selection acts on a trait, if the recipe names one, see [below](#selection-between-cells-and-inside-them) |
| `recipe.json` | The exact settings used |
| `snapshots/` | Complete states; the last one is always saved |
| `sheet.png` | Overview of the run. After `resume` it shows the added part; `chemlab sheet` draws all of it |
| `frames/`, `video.mp4` | Written by `render` and `video`, which replace earlier ones |
| `growth.json`, `family.png` | Written by `growth` and `family` |

The same recipe and seed give identical files, whatever the number of threads. This holds on one machine and program version; a different processor type or .NET version may round differently.

Molecules are named by structure: `EABF` is a chain, `ring:AAAA` a ring, `tree:A4B1#5e0c` a branched molecule, and `net2:A5B4#91ab` one with two loops. The code after `#` tells different shapes with the same composition apart.

## Cells

A cell is a molecule whose bonds enclose an area, whatever it is made of. `run` finds them by geometry, so a torn membrane does not count. Rings of fewer than 12 atoms are ignored. This starts with a cell that contains a smaller one with four strands in it:

```jsonc
"molecules": [ { "ring": "M1", "size": 90, "inside": [
    { "ring": "K1", "size": 60, "inside": [ { "structure": "E8-B1-S1-F1", "count": 4 } ] }
] } ]
```

Each cell has a number in `cells.csv`, which it keeps while it exists. When it divides, the part with more of its wall keeps the number, and the other part gets a new one and an entry for its mother. A cell that is pinched in the middle is still one cell, and two cells whose walls stick together are still two. `run` sums it up:

```
11 closed cells, 10 divisions, 10 of them with molecules on both sides
```

The column `atoms` names an atom in the wall. With it, `--follow` keeps the cell in the middle of a picture.

`sweep` compares these numbers as well (`cells`, `divisions`, `completeDivisions`).

[Recipe 15](recipes/15-dividing-cells.json) is a cell that makes its own membrane, grows and divides. In [recipe 16](recipes/16-nucleus.json) it has a nucleus. The cells of [recipe 22](recipes/22-round-cells.json) are rounder and stay apart, because particles that cannot leave press the wall outwards. In [recipe 24](recipes/24-genome-cells.json) the genome is needed for all of it: it makes the wall, the particles and a thread that pulls the walls together, and the neck is only cut if there is genome on both sides. Without the genome, nothing happens at all.

In [recipe 28](recipes/28-colony.json), one such cell becomes a colony of round cells. In recipe 24 the cells stop dividing after a while, because their strands wait for food, or for a loose atom that is caught in the wrong place. Section 24 of the [report](research/REPORT.md) has the causes one by one. With seed 1, there are 14 separate cells after 270,000 steps, and four more that are still joined to their neighbours. After 430,000 steps (`--steps 430000`) there are 31 in all.

`"at": [70, 30]` places a single ring or shell with its middle at this point. Without it, all of them are spread evenly over the space. `"outside": true` places molecules anywhere except in rings and shells. Recipes 24 and 25 use this for particles that destroy a genome outside of a cell.

In 3D, `{ "shell": "H0-T0-T0", "size": 2400, "inside": [ ... ] }` builds a hollow ball with a wall of two layers of these chains, as in [recipe 20](recipes/20-cell-3d.json). Attraction holds it together, not bonds. `cells.csv` therefore finds these bubbles in another way: all chains of the kind that the shell is made of are one wall if their last atoms touch, and every space that such a wall encloses is the inside of a cell. Two cells that lie against each other may share a wall. Openings of up to about two atoms count as closed, because hardly anything gets through them. Torn bubbles, drops and flat pieces do not count.

[Recipe 25](recipes/25-dividing-cell-3d.json) is such a ball that grows and divides. Its genome makes new lipids and marks some of them. On the outside, marks start a thread that grows straight on around the cell. When its ends meet, a messenger runs along it to find out if it is a closed ring. Only a closed ring contracts, and it cuts the ball in two. This is a large simulation of about 39,000 atoms; `cells.csv` reports two cells from step 31,000 of 60,000 on, and the neck is cut at about 33,500.

The cells of [recipe 26](recipes/26-generations-3d.json) live on for several generations. Compared with recipe 25, the genome works more slowly, so that the wall stays smooth. It also makes particles that press the wall outwards from inside, and threads are checked more carefully before they contract. In eight runs all cells divided, and their families had 2 to 4 cells with a working genome after 90,000 steps. Later the space gets crowded, and in most runs walls then open between neighbours. Daughters get different numbers of strands, and those with more of them grow faster. With 215,000 atoms, it takes about an hour on two cores.

[Recipe 30](recipes/30-family-3d.json) has a faster version of this chemistry, and nine cells in a space twice as large. Cells hardly drift, so a single one would become a tight clump. After 25,500 steps, there are 18 of them. Later, some grow together again. This is the largest recipe, with 658,000 atoms: it takes 20 to 25 minutes on six fast cores.

### Selection between cells and inside them

If some molecules in the cells contain an element and others do not, `"output": { "trait": "B" }` follows what becomes of it. The share of the molecules with a B can change in two ways: cells with more of them leave more descendants than others (*between cells*), or the share shifts within the cells (*inside cells*). The program splits every change exactly into these two parts and adds them up:

```
molecules with B in cells: 50% at first, 100% at last; selection between cells +109, inside cells -59 points
```

`selection.csv` has the course of all this, and `sweep` compares the numbers as `traitPercent`, `betweenCells` and `insideCells`. A cell counts together with all the cells that split off from it.

[Recipe 27](recipes/27-cheaters.json) shows both at work. The B of its genome makes the wall of the cell, and now and then a strand loses it. Strands without a B are shorter and are copied faster, so they take over inside a cell. But the wall of such a cell no longer grows: it fills up and bursts, or it shrinks away, and cells with more B take its place. After 1.5 million steps, 26 to 62% of the strands still had a B in eight runs. If every strand makes wall, so that B is of no use, 1 to 21% did:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/27-cheaters.json --seeds 4 --no-growth --variant "B is of no use: rules.12=F1 + M0 -> F1 + M12 @0.005"
```

[Recipe 29](recipes/29-round-cheaters.json) does the same with the round cells of recipe 28, which are easier to tell apart. Six cells start with different shares of both kinds of strands. After 250,000 steps, 83, 71 and 55% of the strands had a B in three runs. If B is of no use, it was 20, 4 and 16%. The first run was continued to 400,000 steps for film 10, and ended with 96%.

## Exploring

### Sweep and controls

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/07-replicator-proofreading.json --controls --steps 60000
```

`--controls` adds the recipe without each of its rules in turn, and without its starting molecules. This shows what each rule is good for. `--vary` tries other values; several of them are combined with each other:

| Example | Values |
|---|---|
| `--vary physics.temperature=0.8,1,1.2` | These three |
| `--vary physics.temperature=0.8..1.4:4` | Four, evenly spaced |
| `--vary environment.mutation=0.0001..0.01:3log` | Three, each larger by the same factor |

Entries that belong together can change together, and `--variant` adds one variant with a name and any number of changes. For a rule, the value `off` removes it, and `rules.+` adds one. Rules are counted from 0 here.

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/12-evolving-predators.json --vary "elements.B.count=300,200;elements.G.count=300,400" --steps 200000
```
```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep recipes/11-coexistence.json --variant "no attack: rules.13=off" --variant "no decay: rules.14=off" --track EBF,EGF --no-growth --seeds 6 --steps 600000
```

Every variant runs with four seeds unless `--seeds` says otherwise. The sweep's folder contains `variants.csv` (averages, lowest and highest values), `runs.csv` (one line per run), `sheet.png` (the last moment of each variant with seed 1), and an ordinary run folder for each run, such as `v02-s3`.

The final state does not show whether two species live side by side or one of them is about to die out. `--track EBF,EGF` counts these molecules throughout. The table then shows their average, lowest and highest number in the second half of the runs, in how many runs they are still alive, and otherwise when they were last seen. `tracks.csv` has all counts over time. In a pattern, `*` stands for any atoms and `?` for one: `E*F` counts all strands from E to F, including `EEBF`, which is a strand with an unfinished copy.

A `*` in the table means that all values lie above or below all values of the first variant. With four seeds, this happens by chance once in 35 comparisons, so a large table will contain a few false ones. Use more seeds for anything that matters.

### Which molecules copy themselves?

`run` records who descends from whom: if a molecule builds another one on itself from free atoms and lets go of it, it becomes a parent. `family` sums this up and draws a tree. Things that merely break and grow, such as polymers, also leave traces there, so descent alone is no proof.

`growth` is the proof. It places a few copies of a molecule in a fresh soup of free atoms, without floods and random mutations. It then runs the same soup twice more: without the molecules, and with the same molecules taken apart into loose atoms. A molecule copies itself if it multiplies only where whole ones were placed. If it also appears without any, it forms by itself. If its loose atoms are enough, it is a state that spreads from atom to atom. Without `--molecule`, it chooses the most copied and most common molecules. `sweep` runs this test automatically and lists what it finds under "replicator".

Some molecules live on others, such as a predator on its prey. If a molecule was copied in the run but does not multiply alone, `growth` tests it again together with the other copied molecules, which are then in both soups:

```
EGF: copies itself in 5 of 6 trials, but only together with EBF
```

`--with EBF` or `--with "EBF x50"` chooses the company yourself.

`run` and `sweep` also report **heredity** in bits: how much the structure of a parent says about the structure of its child. If all children look alike, or do not resemble their parents, it is 0. If two kinds are equally common and each has only children of its own kind, it is 1 bit, with four kinds 2 bits. Like the growth test, this needs no knowledge of the rules.

### Search

`search` looks for rules nobody has thought of:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe search recipes/17-random-soup.json --states 10 --rules 14 --most-rules 24 --count 6000 --seed 2
```

It invents rule sets, runs a small soup with each, and keeps the best one of every niche: by the size of the molecule that was copied, by heredity, and by what the growth test says about it. New rule sets are the kept ones with one to three random changes. `--random` makes every rule set from scratch instead, for comparison. If the recipe already has rules, the search starts from them.

The folder contains `search.csv` with every rule set that was tried, and `best-01.json` and so on, which are ordinary recipes for `run`, `sweep` and `growth`. This takes about ten minutes. Most finds do not hold up when they are tested again with new seeds, and some searches find nothing that does, so check them:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe sweep runs/random-soup-search/best-01.json --seeds 8 --steps 100000
```

Something has to start the first molecule. `"molecules": [ { "random": 3, "count": 40 } ]` turns some of the free atoms into chains of three with random elements and states. `environment.mutation` gives atoms a random new state now and then.

[Recipe 18](recipes/18-found-replicator.json) and [recipe 19](recipes/19-found-pair.json) are two finds of this search, cut down to the four rules that matter. Recipe 18 starts from free atoms alone.

## Pictures and videos

`sheet`, `render` and `video` share most options:

| Option | Meaning |
|---|---|
| `--color element` | Colours from the recipe (`"elements": { "A": { "color": "#22aaee" } }`). Also `state`, `molecule` (each molecule its own colour) and `species` (same structure, same colour) |
| `--from 20000 --to 50000` | Only this part of the run |
| `--every 40` | Steps between pictures |
| `--follow largest`, `--zoom 2` | Keep a molecule in the middle and enlarge it. `--follow 17` follows the molecule that contains atom 17 |
| `--turn 360` | 3D: turn the box |
| `--unused 0` | Hide free atoms that have not reacted yet |

### Videos

Atoms tremble much faster than molecules move. A video therefore shows every atom at its average position over about 0.4 seconds of film (twice the value of `--smooth`), while bonds appear and disappear at their true time. Molecules are drawn clearly and free atoms faintly. These options matter most:

| Option | Meaning |
|---|---|
| `--every 3` | Steps between pictures: 2 to 5 shows how atoms connect, 40 how molecules move, and much more is a time lapse. The number is for 30 pictures per second; with another `--fps`, the video runs at the same speed |
| `--every 3..20` | Slow while the followed molecule gains or loses a bond, faster in between |
| `--highlight EABF,E*F` | Draw only these molecules clearly. The default, `2+`, is every molecule |
| `--faint 0.05`, `--glow 0.5` | How visible everything else is, and how much the highlighted molecules glow |
| `--vivid 2` | Stronger colours for everything that is drawn clearly. Free atoms in the background keep theirs. 1 changes nothing |
| `--bonded M=#5b8def` | Another colour for an element, but only in molecules |
| `--loose H,T`, `--layer 8` | Which free atoms are shown in the background, and in 3D only those in a slice of this thickness through the middle of the picture. A close-up of a wall then shows the atoms that it takes in |
| `--follow EABF` | Follow the first molecule with this name |
| `--outline "G=#f43f5e,B=#a3e635"` | Draw a line around each molecule that contains G or B, so that families can be told apart although every atom has its own colour |
| `--stretch 1.3` | Draw a bond that catches a free atom long and glowing at first, and let it pull the atom in. This changes the picture only |
| `--snap 1.4` | Draw a bond that breaks in red, and let its two sides jump apart for a moment. This changes the picture only as well |
| `--fill M=own` | Colour the inside of each closed cell whose wall contains M. `own`, also for `--outline`, gives every cell its own colour, and cells without molecules inside are grey. `mix` is the colour of the outlines of the molecules inside, each by its share. In 3D, the walls of bubbles get these colours, a wall that stays open turns grey, and `--cut` opens each bubble in its own middle |
| `--fill M=family` | As `own`, also for `--outline`, but daughters get a colour close to that of their mother. A daughter begins with the colour of her mother and takes on her own within about two seconds |
| `--divisions 1` | With `--fill`: mother and daughter shine softly for about two seconds when a cell divides. This is only for divisions after which both have something inside |
| `--no-edge` | With `--fill`: every cell is drawn once and in one piece, also where it has grown or moved beyond the edge of the box. Without it, the rest of such a cell appears at the opposite side. In 2D, loose atoms go on as far as the picture reaches |
| `--reactions all` | A box with the latest reactions of the followed molecule, in the colours of its atoms, and with the remarks from the recipe. `--reactions 5-37` shows it from second 5 to 37 |
| `--count "G=predators,B=prey"` | A flat panel with the number of molecules that contain G or B, and how it changes. `E!B=cheaters` counts those with E but without B, and `cells=cells` closed cells with molecules inside. `"40-68 G=predators"` shows it from second 40 to 68. If the numbers are of very different size, each gets a curve of its own. The panel and the box with the reactions use the same place, the lower right corner. Captions begin on the left and end before it |
| `--counter cells=cells` | The same numbers without a panel and without curves |
| `--snapshots` | Show only moments of which there is a snapshot, so that nothing has to be calculated again. For large runs with a small `snapshotEvery` |
| `--fixed-box` | 3D: with `--follow`, only the camera moves. Without it, the edge of the box moves along, and whatever lies on it is drawn smaller. This is for close-ups away from the middle of a box with large cells |
| `--cut 1`, `--open H,T` | 3D: cut away the front half, here only of atoms H and T, to look into a bubble |
| `--text "2-7 A strand"` | A caption. `"@1200+5 The first copy"` starts it at step 1,200 |
| `--clean pictures` | Keep the pictures without words in this folder, one video for each shot. As long as only words change (captions, numbers, reactions), they are drawn onto the old pictures in a minute or two. Empty the folder when the program itself has changed |

Most of them can change during the video: `--zoom "0:4, 10:4, 20:1"` stays at 4 until second 10 and has moved out to 1 by second 20. How a strand catches its first atoms:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe video runs/replicator-proofreading-s1 --seconds 20 --every "3..20" --follow EABF --zoom 4 --size 1920x1080
```

`chemlab film` joins several such shots with cross-fades, and with a title picture if the file has a `title`. The files in [films](films) make this series:

| Film | Shows |
|---|---|
| [1-replicator](films/1-replicator.json) | A strand of four atoms copies itself, until the camera has moved back far enough to show a whole space full of them |
| [2-nobody-designed-it](films/2-nobody-designed-it.json) | Self-copying chains from a random search start by accident in a box of free atoms, and three families use them up |
| [3-predators](films/3-predators.json) | Strands that need an atom of another strand to copy themselves, first one hunt and then the whole population. It starts with a single prey and a single predator |
| [4-cell](films/4-cell.json) | The genome of a cell makes its wall, its pressure and the threads that divide it. One cell becomes a colony, in which related cells have similar colours |
| [5-replicator-3d](films/5-replicator-3d.json), [6-predator-3d](films/6-predator-3d.json) | The same kinds of strands in three dimensions, until predators outnumber their prey |
| [7-cell-3d](films/7-cell-3d.json) | Loose molecules form a two-layered membrane |
| [8-dividing-cell-3d](films/8-dividing-cell-3d.json) | A bubble whose genome makes its wall and the ring that divides it, next to an empty bubble |
| [9-generations-3d](films/9-generations-3d.json) | A cell in 3D takes in loose atoms for its wall and for the thread that divides it, and becomes a family. Then nine cells in a larger space become a colony. Related cells have similar colours |
| [10-selection](films/10-selection.json) | Six round cells with two kinds of strands. One kind is copied faster, the other one makes the wall of the cells, and wins |

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe film films/1-replicator.json --out videos/1-replicator.mp4
```

Drawing takes long, above all for large 3D spaces. With `--clean <folder>`, several calls can work on one film at the same time, each on one shot (`--shot 1`, `--shot 2` and so on), and a last call without `--shot` puts the shots together and draws the words. `--pieces 4` draws each shot at four places at the same time, and joins the pieces.

For the final version, `--size 3840x2160 --fps 60` makes the same film larger and smoother. The simulation stays the same: the additional pictures show steps that lie between the usual ones and, where there are not enough steps, averages between them.

Films 1, 3, 4, 7, 9 and 10 were joined to a video of ten minutes in this way. In 4K with 60 pictures per second, drawing it took about five hours on all 16 threads of the computer, and the finished file has 4 GB. Try a smaller size first: `--size 1280x720 --shot 1`.

`chemlab join` puts finished videos of the same size one after the other, with music if there is any. Music that is too short starts again, and fades out at the end:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe join videos/1-replicator.mp4 videos/3-predators.mp4 --out videos/all.mp4 --crossfade 1.5 --music song.mp3
```

If a film is meant for that, make it with `--fade 0 --joined 1.5`: then its numbers and boxes in the corners leave early enough for those of the next film.

`film` runs the recipes first and keeps them in `runs/films` in the current folder, so that a second attempt is quicker. Runs and videos get large, so it is a good idea to start it from a folder outside the repository.

### How it works

Nothing has to be planned before a run. Because a run depends only on its recipe, these commands simply calculate it again, starting from the nearest snapshot, and draw any moment you ask for. They compare the result with the snapshots they reach and warn if it differs, for example after a change of the program. For long runs, set `snapshotEvery` so that a late moment does not require a repeat from the start.

## Tests

```powershell
dotnet test -c Release
```

They cover the rule language, forces against a slow reference calculation, diffusion and temperature against theory, reaction rates, repeatability, snapshots, the family record, heredity, cells and their division, the growth test, sweeps, random rules and the search, the behaviour of the main recipes, and the pictures and videos.
