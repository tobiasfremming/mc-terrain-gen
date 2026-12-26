# The World scene

`Assets/Scenes/World.unity`, made by **Marching Cubes / World**: the generated world (Config/WorldLab), life size, to walk and dig in. Every other scene shows one system; this one is to hold them all.

| Step | What | State |
|---|---|---|
| 1 | The ground: marching cubes from the world map, with svaberg, islands, beaches, cliffs, reefs and basalt; meshed on the processor | built |
| 2 | Far land to 49 km, sky, weather, wind | built |
| 3 | The same ground on the graphics card | |
| 4 | Water (now: a level sheet, no swimming) | |
| 5 | Caves | |
| 6 | Plants and grass around you | |
| 7 | Ground colours and rock types by climate, close up | |

## How the ground is made
- `SiteModel.Read` loads the three files and adds coasts and islands (SITE.md). `broad: true` leaves out what hills do to the wind: a site lookup is then about a hundred times faster, and colour does not need it.
- `WorldGround` gives the height on lattices of 0.5 m, 1 m, 2 m ... with straight lines between the points. Chunks above each other, their slopes, their edges and your feet all use those same numbers. A tile is the size of a chunk (32 cells). Finer detail than a lattice can show fades out (`TerrainNoise.DetailFade`).
- `WorldGroundField` hands it to `MCChunkManager`. A chunk that the ground does not pass through is left out (`Misses`); the main thread only asks tiles that are there already.
- Positions are metres from an origin on the map, one for each start place, in whole metres: a float has no room for half metres 100 km out. y is metres above the sea.
- `WorldGroundPaint` paints five pictures from above (256 m, 1, 4, 16 and 65 km across; alpha: how deep under the sea) on a thread; `WorldGround.shader` lays them over the land and puts bare rock on steep sides.

- `WorldGround.KindAt` says which ground lies at a point, on the surface or under it; digging, prints and breaking get their hardness from it (Config/Ground).
- Beyond the edge of the map the ground sinks into deep sea.

## Travelling
- Hold G: a pillar of light stands where you look, on land up to 48 km off (`WorldAim.Meets`). Let go: you are there. Right click: stay.
- M: the map (`WorldMap`). Wheel zooms, drag moves, a click takes you there. It is painted once when the world is read, and again finer for the part you zoom into.
- Within 1.5 km you only move. Further off `GoTo` lays the ground out anew with that place as the origin, as the nine places do. Over the sea you arrive flying.

## Far land, sky and wind
- `WorldFarLand`: five rings of a grid with cells of 16 to 256 m, from the same `WorldGround` as the chunks, so no second copy of the land's formulas is needed. Worked out on a thread, 1 to 6 s a ring. Where something finer lies over a ring it is sunk by 1.5 cells, near you by 400 m more, so no hole you dig reaches it.
- `Chunks` repeats MCChunkManager's `ComputeBoxes`: change both.
- Sky, weather and snow are SkyLab's, with World Lab's assets (`Config/WorldLab/WorldLabSky.asset`, `WorldLabWind.asset`): the climate of this world. Each place sets the wind's origin, the latitude and the sea level (y 0 for all).
- One date: the weather's clock is set to the sky's day at the start and when another day is chosen (`WorldScene.OneDate`). In between both run on, and a day of the world is 7.6 of the sky's. When the game has its own calendar the sky should follow the world's clock instead.
- Snow on the chunks is `Snow/SnowTerrain.shader`, on the far land `Sky/SkyWet.hlsl`.
- `WorldWater.shader`: the sea, coloured by its depth and what lies on its floor.

## Trees
- `WorldTrees`: two threads plant 128 m pieces of land, the nearest first, out to `reach` (1500 m), with `PlantSolver`: the same woods as in Plant Lab. Kept by place, not by where you stand.
- Near you they are the real ones, one `ShrubSystem` a species, `near` (45 m) and `most` (36) set how many. Bushes (hazel, bramble) only within `bushes` (32 m).
- All others are pictures (`WorldTreePictures`): each grown tree is taken from 8 sides at 2 heights when the scene starts, with its own shader in an even light, so a changed tree is right here too. `WorldTree.shader` stands them up in one draw and lights, wets and snows them.
- Beyond the last trees the woods are a colour on the ground: `WorldWoods`, two small maps (16 and 65 km) of how much of the land is under crowns, by the rules that plant the trees (`PlantSolver.Woods`; a test compares the two).
- PineHighCrown is left out until its crown is done (`WorldTrees.Species`). Snow does not bend the trees yet.

## Landforms of rock

Islands, sea stacks, mesas, arches, pillars, dolomites, karst, granite spires, the great canyon, Mediterranean hills, chalk cliffs and rifts are real 3D ground (caves, overhangs, digging), made with Stonecutter (`Scripts/Terrain/RockLayers.cs`; skill `stonecutter-terrain`).

- `Rock/RockForm.cs`: one landform, all of it from a seed. `Ground` is the ground under and between the rock, `Rock` the distance to it (**below 0 in rock**, the other way round than the density), `Paint` the ground seen from above, `Top` where you would stand, `Stand` the best place to see it from. `Tabled.cs`: those that lay out a map of themselves first (canyon, hills); only the last three keep theirs.
- `Rock/RockForms.cs`: where they stand: climate and rock (`Fit`), the lie of the land (`Survey`), then the best places first, whose circles never meet, away from settlements and known places. How to add one and choose its numbers: skill `rock-form-placement`.
- Rifts stand where the plates part: `Config/Site/Parting.bytes`, worked out for the present world and refused for any other (a sum of its heights is kept in it).
- `WorldGround.Under` is the ground without the rock, `Height` the top of what is there, `Land` the world before any landform. `WorldGroundField` puts both together: density = max(under - y, -rock). It skips what is far from rock on a coarse grid, then `LoosePieces` removes what hangs in the air.
- The rock's colours are tables by kind in `Shaders/World/WorldGround.shader` (`kBed`, `kRuns`, `kGrows`, `kCanyon`), told the 24 nearest landforms by `WorldScene.ShowForms`. Vertex colour r: -1 ground, 0 bare rock, 1 overgrown.
- The buttons in the panel take you to the nearest of a kind, and again to the next.

## Known gaps
- Outside the landforms the ground is one height at each place, until you dig; the cave systems are not in yet.
- The canyon and the gorges have no river. The plant solver still sees the sea where an island stands. Physics can touch a loose piece of rock that the mesh has dropped.
- Digging shows the colour of the surface.
- Far trees throw no shadow. You can walk through trees.

Tests: `WorldGroundTests`, `WorldTreesTests`, `RockFormsTests`, `RockFormsFieldTests`.

## Settlements

`Villages` looks once, when the world is read, for places to live in squares of 4.5 km: level, dry, 45-900 m from fresh water, loose rock near by, summers of 9 degrees or more. The half-size world has 31. **Nearest stone village** in the panel goes to the next one; on the map they are the marks without a name.
`WorldVillages` makes each hut and wall on a thread in four levels (to 13 m, 60 m, 260 m, 2.6 km). Their walls are added to the ground's density for your feet only: digging does not break them. No tree grows in a settlement (`Villages.Cleared`), its yard and path are bare earth (`Villages.Trodden`).

The colour of the woods (`WorldWoods`) begins where the planters have got to, not only at `reach`: after a jump the land further off is wooded at once.
