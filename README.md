# Artificial Chemistry

A command line simulator for experimenting with artificial chemistries. Atoms are soft balls that move, collide and bond in 2D or 3D, and react by simple local rules written in a text file. The goal is to find out what emerges: polymers, membranes, molecules that copy themselves, and eventually something like cells.

![Four artificial cells, each molecule in its own colour; the membrane of the red one has torn](research/media/step2-cells.png)

Work in progress. Findings, design and roadmap are in [research/REPORT.md](research/REPORT.md). The first version of this project, a GPU application with a 3D view, is kept in `legacy/` for reference.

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
| `chemlab sheet <run folder>` | Redraw the overview, for example in other colours |
| `chemlab render <run folder>` | Save single pictures (PNG) |
| `chemlab video <run folder>` | Make a video (MP4) |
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
  "physics": { "stiffness": 10 },                   // also temperature, friction, repulsion, bondStrength, bondLength, freeRepulsion, dt
  "elements": {
    "A": { "count": 900, "maxBonds": 3 },
    "B": { "count": 6 }
  },
  "attraction": [ { "between": ["A", "A"], "strength": 0.5, "range": 1 } ],
  "molecules": [ { "structure": "B1-A2", "count": 3 } ],   // or { "ring": "A1", "size": 50, "inside": ["B1-A2"] }
  "rules": [ "B0 + A0 -> B1-A2", "B1 + A0 -> B2-A1", "A1 ^ A2 -> A2-A3", "B2-A3 -> B1+A4" ],
  "environment": { "flood": { "every": 30000, "fraction": 0.5 }, "mutation": 0 },
  "output": { "metricsEvery": 2000, "snapshotEvery": 50000, "pictures": 12 }   // pictures on the overview sheet, 0 for none
}
```

Units: atom diameter 1, atom mass 1, and energies in units of the temperature.

### Rules

An atom has an element, which never changes, and a state, which rules can change. `A3` is an atom of element A in state 3.

| Rule | Meaning |
|---|---|
| `A0 + B0 -> A1-B1 @0.1` | Two atoms that touch and are not bonded become bonded, with a probability of 0.1 per reaction round |
| `A1-B1 -> A0 + B0` | A bond breaks |
| `A1 ^ A2 -> A2-A3` | Not bonded to each other, but both bonded to the same atom |
| `x3 ~ y6 -> x2-y3` | Not bonded, but connected through at most three bonds. `x`, `y`: any element; the same letter means the same element |
| `A5 -> A0 @0.01` | One atom changes by itself |

There is a reaction round every 5 steps (`reactions.every`), and an atom reacts at most once per round.

## Results

Each run gets a folder, by default `runs/<name>-s<seed>`:

| File | Content |
|---|---|
| `summary.json` | Final numbers, how often each rule fired, and warnings |
| `metrics.csv` | Free atoms, bonds, molecule sizes, loops, rings, reactions and temperature over time |
| `species.csv` | The most common molecules over time |
| `recipe.json` | The exact settings used |
| `snapshots/` | Complete states; the last one is always saved |
| `sheet.png` | Overview of the run. After `resume` it shows the added part; `chemlab sheet` draws all of it |
| `frames/`, `video.mp4` | Written by `render` and `video`, which replace earlier ones |

The same recipe and seed give identical files, whatever the number of threads. This holds on one machine and program version; a different processor type or .NET version may round differently.

Molecules are named by structure: `EABF` is a chain, `ring:AAAA` a ring, `tree:A4B1#5e0c` a branched molecule, and `net2:A5B4#91ab` one with two loops. The code after `#` tells different shapes with the same composition apart.

## Pictures and videos

`sheet`, `render` and `video` share most options:

| Option | Meaning |
|---|---|
| `--color element` | Colours from the recipe (`"elements": { "A": { "color": "#22aaee" } }`). Also `state`, `molecule` (each molecule its own colour) and `species` (same structure, same colour) |
| `--from 20000 --to 50000` | Only this part of the run |
| `--every 40` | Steps between pictures. In a video, 40 shows smooth motion; more is a time lapse in which small molecules jump |
| `--follow largest`, `--zoom 2` | Keep a molecule in the middle and enlarge it. `--follow 17` follows the molecule that contains atom 17 |
| `--turn 360` | 3D: turn the box while the video plays |
| `--unused 0` | Hide free atoms that have not reacted yet |

A close-up of one cell in smooth motion:

```powershell
src/ChemLab.Cli/bin/Release/net10.0/chemlab.exe video runs/cell-s1 --from 20000 --every 40 --seconds 20 --follow 0 --zoom 2
```

Nothing has to be planned before a run. Because a run depends only on its recipe, these commands simply calculate it again, starting from the nearest snapshot, and draw any moment you ask for. They compare the result with the snapshots they reach and warn if it differs, for example after a change of the program. For long runs, set `snapshotEvery` so that a late moment does not require a repeat from the start.

## Tests

```powershell
dotnet test -c Release
```

They cover the rule language, forces against a slow reference calculation, diffusion and temperature against theory, reaction rates, repeatability, snapshots, the behaviour of the main recipes, and the pictures and videos.
