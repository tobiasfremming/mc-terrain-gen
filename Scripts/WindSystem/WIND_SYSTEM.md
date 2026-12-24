# The layered wind

World wind -> region (32 km tiles) -> local (4 km tiles), each blown by the one above. Seen in **Marching Cubes / Wind Maps**, felt in
**WindLab** (Marching Cubes / Labs / Build WindLab, then Play). Design: `docs/superpowers/specs/2026-12-22-layered-wind-system-design.md`.

| Layer | Cell | From | Changes |
|---|---|---|---|
| World (`WindWorldLayer`) | 256 across the map | World Domain pressure + land/sea season + moving highs and lows, pressure force and Coriolis turn, then a flow solve over the big mountains | all the time; a pure function of the clock |
| Region (`WindTileCache`) | 250 m | World Domain elevation: flow solve, shelter, valleys, coast | terrain part baked once per tile, wind applied live |
| Local (`WindTileCache`) | 32 m | World Domain elevation **+ the game's terrain field** | the same |

`WindComposer.Compose` applies the rules in order: solved flow, shelter, valleys (per layer), sea breeze and slope winds (by the hour), updraft,
ground drag, height. `WindFlowSolver` solves each tile for a unit east and a unit north wind; any wind is a blend of the two, which is why the
wind can change every tick without solving again. Tiles overlap by half and are blended, so there are no seams.

## Live levels

`WindEddies` / `WindLevels`: region and local each run a small simulation on a 128 x 128 grid round the viewer. A level is given the wind of the
one above, bent by its own terrain, and keeps its **own pressure map**: highs and lows of its size that are born, drift with the wind and die
(`eddySize`). Pressure gradient + Coriolis turn them into wind (`eddyStrength`), which carries itself and is kept from piling up as in GPU Gems
38. The result is what the next level down is given, so a gust of the region reaches the grass. It lives in `WindWorldState`, so maps, grass and
`Sample()` see the same gusts. Runs on the worker, on the world clock (WindLab: x8). `WindTerms.Eddies` switches it; trees never read it. The
Pressure view of the Region and Local maps shows the level's own highs and lows.

## Using it

- `WindSystem.Active.Sample(scenePos, heightAboveGround, out WindSample s)`: wind, updraft, storm, pressure, moisture, turbulence, any height
  (clouds, gliders). Main thread, never blocks.
- `WindSystem.Active.BaseAt(x, z)`: what the grass gets, 2 m up. Squeezed toward `grassSpeed` (4 m/s, what the grass look is tuned for) by
  `grassResponse`: unsqueezed, 1-2 m/s only jitters the grass and 8+ pins it flat. `Sample()` and the maps are the real wind.
- The gust under a thunderstorm (`WindModel.StormGust`): up to `stormGust` (7 m/s) along the wind that blows, less in shelter, gone a kilometre up; from `WeatherMap.gust`, so nothing without thunder.
- Gust fronts (`WindSettings.frontScale`, `frontStrength`; `WindFront` in WindField.compute): ~140 m swells and lulls that carry the
  gusts, only with a WindSystem. Fine noise stops speeding up past `globalSpeed` (`WindField.DriftCap`).
- `Model.LongTerm(mx, mz)`: what plants need in one answer: `strong`, `mean`, `toward` (where the strong winds push; its length is how steady that is, 0..1),
  `Degrees` for `ShrubSpecies.windDirDeg`. Ridges and windward slopes get more of it, closed hollows and lee slopes less (`reliefWind`, `reliefRange`).
  The wind that blows near the ground does the same (at most `reliefMost` m/s more), so grass, sand, snow and plants agree. 0 switches it off. `WorldWindGround` gives it the saved world's own ground.
- `Model.LongTermWind(mx, mz)`: x strong, y mean wind over the years, 10 m up. Independent of today's weather and of who asks first. Any thread;
  blocks while its tile bakes. `Model.Suitability(...)` turns it into 0..1.
- Plants: `PlantSpecies.maxWind` (0 = off, the default) and `windSoftness`; read by `PlantScatter` on flat worlds with a WindSystem.
- Grass: `WindField` takes direction and strength from here when a WindSystem is in the scene and keeps its own noise, gusts and vorticles
  (`Scripts/Wind/WIND.md`). Without one, nothing changes.
- Map size: `WindSystemSettings.wind.mapHeightKm`, pole to pole (100 km works, also in Play). The scene's place is a share of the map, so it moves along. Winds stay in m/s and storms keep their rhythm.

In a storm the textures, and `BaseAt`, hold a stronger wind than `Sample` (`Scripts/Wind/WIND.md`, Storms). `StormWindAt(pos)` is that one near the ground, `StormHere(x, z)` how stormy it is.

## Where it runs

The layers run on one CPU thread (`WindWorker`), once a second; the grass texture runs on the GPU every frame, blending the last two grids
(`WindTimeline`: a new grid takes over only when the blend has arrived, so pausing, slowing or a late grid never makes the wind step). The
slow layers are on the CPU because plant placement and terrain heights are C#. The weather (`WeatherSim`: clouds, rain, thunder, fog,
snow, `Scripts/Sky/WEATHER.md`) runs on the same thread and is the only part of the world layer with memory; it starts over from the climate's odds after a jump of the clock.

## Terrain

`IWindTerrain.Height(mx, mz, filter)` is the only way the wind asks for the game's terrain; `WindSystem.FieldTerrain` answers it from a
`DensityField` (heightfields directly, others by a search from above). Which field:

- a scene with an `MCChunkManager` on a flat world: its `PhysicsField`, the same edit-aware ground water and rigidbodies ask;
- else `WindSystemSettings.detailTerrain` (WindLab, the Wind Maps window), shifted to its gentlest part
  and lowered by `detailScale` (0.4: at full height the mountains are too steep for grass) (`WindSystem.LabTerrain`).

There is no shared height lookup in the project yet: the "surface column service" of docs/perf-research/2026-12-18-system-map-and-optimizations.md
section 4.1 is a design. Once it exists, an `IWindTerrain` that reads it is all the wind needs. It must answer on worker threads and always give
the same height, or trees move.

Tiles are baked once, so digging is not felt by itself: call `WindSystem.InvalidateTerrain(bounds)` after big changes.

## Files made in the Editor

`Config/WindSystem/WindSystem.asset` (settings) and `WorldMap.bytes` (the settled World Domain map; derived, not in git). Without the map file
Play simulates World Domain first, which takes a few seconds.

## Offline

`Tools~/WindHarness/wind_harness.py test` runs `Tests/EditMode/WindModelTests.cs` without Unity; `maps` draws maps on a stand-in world.

The world wind follows World Domain, a port of David A. Roberts' work: https://davidar.io/post/sim-glsl. Made to be believable, not a weather model.
