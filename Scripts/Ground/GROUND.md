# Ground types, land types and the Ground Lab

A **ground** (`GroundType`, `Config/Ground/`) is what you stand on: sand, granite, turf. It has a hardness from 0 to 1, and from that follow how deep a foot sinks in, how fast running water
carries it off and how well it holds against erosion. A ground can have its own number for each; -1 means "from the hardness".

A **land** (`LandType`, `Config/Land/`) is a landform made by a generator: dunes, a canyon, mountains. It says which ground is steep, which between and which level. One ground lies on many
lands and one land has up to three grounds. The generator, the look and the plants stay in the land's `Biome`, which points back at the land (`Biome.land`).

- `GroundType.soil`: how deep it is (usual, most), how well it holds water and how rich it is, for plants. What the place makes of it: `Scripts/Site/SITE.md`.
- `LandType.Shares(upness, height)` gives how much of each ground lies at a place. Its limits are the terrain shader's own (`SandTerrain.mat`, the `Pick...` functions), without the noise the
  shader wanders its borders with. `GroundAssetTests.TheSlopesAreTheShaders` fails when the two part.
- `MCChunkManager.PrintAt(p)` is how deep a foot sinks in there, `GroundAt(p)` the ground itself. A biome without a land uses its old `hardness`.
- Snow is not a ground: the snow system lays it over all of them.
- **Marching Cubes / Build / Ground Assets** writes the files that are missing. It never changes one that is there.

## Ground Lab (`Scenes/GroundLab.unity`)

One ground fills the scene, on a real land with its rocks, or the land is seen from above with its settings.

| Key | |
|---|---|
| Esc / click beside the panel | free the mouse / take it back |
| N, B | next, previous ground (from above: land) |
| L | the land from above, and back |
| Backspace | back to the view before, as often as you like |
| M | map: off, grounds, hardness (blue soft, red hard) |
| P | plants and grass, off at first because they hide the ground |
| H | hide the panel |

What you change is there at once. It is in the file only after **save**, and every save first puts the version before in `Config/Ground/History~/<date time>/` (the newest 50 stay; a folder you
rename stays for good). Undo and redo, "back" for one value, "as it was at Play" for the ground or land you look at. If you leave Play without saving you are asked; going back puts a copy of your changes in the history too. The number of rocks is for looking only.

Rocks lie by `RockLabSetup`'s table for the land's biome, in the ground's rock style, on a copy of the biome.

Not there yet: soil has no land; water that digs; the fine prints of the sand on other soft ground (they get the coarser ones).
