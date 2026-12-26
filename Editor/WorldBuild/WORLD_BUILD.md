# World Build

`Marching Cubes / World Build` makes a whole world, 267 x 149 km unless you choose another size, and saves it where WorldLab reads it. **Nothing in the game's own terrain changes yet.**

1. Pick a seed. 0 is the chosen world, made from its saved land. "New seed" gives other plates, continents, volcanoes, climate and rivers. The same seed and settings give the same bytes every time.
   "World size" 1 is 267 x 149 km, 0.5 half of that each way. The continents and climate belts stay the same and lie closer; mountains get lower by the root of it (0.5: 0.7 as high) and a little steeper; rivers and valleys are made anew at their true size, so there are fewer large rivers. Things measured in metres (atolls, real islands such as Tjøme) keep their size, so real islands may need a new place in `Config/Site/Site.asset`.
2. Build. It runs beside the Editor; scripts you save meanwhile are compiled when it ends. For a quick look set Cell to 300: a few seconds, but no fine valleys.
3. Look at the map: layers, wheel zoom, drag, values under the pointer.
4. Save to WorldLab, run `Marching Cubes / World Lab` once, press Play.

A finished world is also kept in `Library/WorldBuild.last` (about 500 MB at 75 m, replaced by the next build): when Unity has loaded scripts again, "Show the last built world" brings it back to look at and save.

Each row has its own Reset, and Ctrl+Z works. Settings live in `Config/WorldLab/WorldBuild.asset`.

## How a world is made
| Stage | Code (`Core/`) | What it does |
|---|---|---|
| Plates | `Plates.cs` | Worlds are tried roughly, the 8 best moved in full, the best one kept. Plates slide, crumple, sink, part; hot spots leave islands |
| Continents | `Continents.cs` | Bends the coasts, lays World Domain's noise over them, sets the sea level, runs the climate |
| Erosion | `Erosion.cs`, `Flow.cs` | From coarse to fine: the ground rises, rivers cut, no slope stays steeper than its rock holds |
| River bends | `Meanders.cs` | Rivers wander on flat land: outer banks wear away, loops cut themselves off, hills and hard rock hold the river. "River bends" 0 leaves them as the erosion made them |
| Valley floors, deltas | `Shape.cs` | Flat floors along rivers, sand and channels at the coast |
| Ice | `Ice.cs` | Off by default (Glaciers 0): the valleys still look like trenches. Snow on cold mountains runs down the valleys and digs: U-valleys, hanging side valleys, long lakes, fjords |
| Extra lakes | `Lakes.cs` | Off unless asked for |
| Water map | `Water.cs` | Sea, lakes, rivers, channels, with level and direction. Rivers that rise or end nowhere are reported, and such a world cannot be saved |
| Climate | `Climate.cs` | Pressure, wind, rain and temperature once more, on the finished ground |

Seed 0 skips the first two and reads `Config/WorldLab/Land.bytes` (`Tools~/WorldBuildHarness/export_land.py` makes it from the prototype).

## Files
Formats: `Scripts/WorldLab/WORLD_LAB.md`, their one home. Besides the three `.bytes`, a save writes `Places.txt` (WorldLab's buttons) and `Saved.json` (the settings it was made with).

The world that was there moves to `Config/WorldLab/History~/<date time>/`. The three newest stay. **A folder with any other name is never touched: rename one to keep it.** `BD` is the first chosen world, without ice and with "River bends" 0. Its deltas had a hard rim in the sea that the program no longer makes. To bring one back, close Play and copy its files over those in `Config/WorldLab`.

## For programmers
- `Core/` is plain C# without UnityEditor or graphics card, so the game can use it later.
- Chance comes only from `WorldNoise.Hash`. No `System.Random`, no clock, nothing that depends on the number of threads. No thread pool: it has crashed Mono here (`Rows.cs`).
- Tests, outside Unity: `dotnet run -c Release --project Tools~/WorldBuildHarness -- [filter]`. A whole world with files: `-- world 75 <folder> seed=5 ice=1`, and `picture.py World.bytes out.png` draws it. Goldens: `make_goldens.py`.
- `FlowBurst.cs` compiles the two steps that run on one thread. Without Burst the result is the same, only later.
