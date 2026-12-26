# World Lab

`Marching Cubes / World Lab` makes `Assets/Scenes/WorldLab.unity` (run again: only what is missing). The whole generated world, 267 x 149 km at full size, under SkyLab's sky, weather and snow.
**A look at the world, not the game's terrain yet**: a surface without caves, digging, colliders, plants or real water.

- Click the map or a button to go there. F fly / walk, M map, wheel speed, Shift fast. SkyLab's keys and panel work as there (Tab, C, X, `,` `.`). It starts with the preset "the wind's": the world's own weather.
- `WorldLab.cs`: ten rings of 256 x 256 cells, 1 m to 512 m wide, 65 km far. `WorldTiles.compute` works a ring out when the camera has moved two of its cells. From high up the finest are left out.
- `WorldHeight.hlsl`: the saved 75 m cells as a smooth surface, plus the project's erosion filter for finer valleys, plus bumps. `WorldData.Height` is the same in C# (within 5 cm): **change both**.
- The scene's origin moves with you (each jump, and after 20 km). y 0 is the map's height at the origin, as SkyLab counts it; the sea is at `-WorldLab.BaseY`.
- Snow: `SkyWet.hlsl`, from the snow system, which has it from the weather over **this** world's climate. Only ice that never melts is WorldLab's own (`lastingIce`). The soft snow one leaves prints in needs colliders, so it is not there yet.
- Assets of its own, so nothing here changes SkyLab: `WorldLabSky.asset`, `WorldLabWind.asset`. "Save as default" in the sky's panel writes to the first.

## Files in Config/WorldLab (not in git, about 145 MB)
Written by `Marching Cubes / World Build` (`Editor/WorldBuild/WORLD_BUILD.md`). All start in the south-west corner, x east, then z north, little endian.

- `World.bytes`: `WLD1`, int width, int depth, float cell (m, 75 as a rule), float low, high (-1500, 4200, further when a world needs it), 0 | u16 height (low + v / 65535 * (high - low), lakes filled) | 4 x u8 rain, temperature, volcanism, sand | 4 x u8 water, canyon, dolomite, river flow.
- `Weather.bytes`: a `WindMapData` at 222 m. The scene builder writes the hash of the World Domain settings into it, or `WindSystem` would simulate the old world instead.
- `Water.bytes`: `WWT1`, int width, int depth, float cell, float low, high (a head of 24 bytes), then one whole layer after the other:
  - u8 kind: 0 land, 1 open sea, 2 inland sea, 3 lake, 4 river, 5 delta channel
  - u16 level: the still water's surface, m above the sea, scaled as above (on land the ground)
  - u16 bed: the ground under it, same scale
  - i8 flow x, i8 flow z: the way it runs, / 127; 0 where it stands
  - u8 width: of rivers and channels in m, an estimate from the flow. Narrower than a cell: a line of cells
  - u8 shore: cells to the nearest land (from sea and lakes) or to the nearest sea or lake (from the rest), at most 255
- `Land.bytes`: `WLI1`, int width, int depth, float cell, then float32 layers: height, rain, temperature, volcanism, and the climate's noises for heat, rain, pressure. What the chosen world is eroded from.
- `Places.txt`: the buttons under the map, one a line: name;share of the map east;north;m above the ground.
- `Saved.json`: the World Build settings of this world.
- A place in the scene is at map metres `(WorldLab.OriginX + x, WorldLab.OriginZ + z)`; its cell is those / the file's cell.
