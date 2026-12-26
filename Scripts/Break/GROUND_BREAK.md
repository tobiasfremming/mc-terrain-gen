# Blasts in the ground

`Explosion.At(point, energy)` is all it takes. `GroundBreak` listens by itself; nothing has to be put in a scene.

| File | |
|---|---|
| `GroundStuff.cs` | how each ground breaks (soil, sand, gravel, clay, rock), its colours, and how big a hole a charge makes, with sources |
| `GroundCrater.cs` | one hole: shape, slumping, writing it into the terrain's edits, the arcs of the lumps. All on a worker |
| `GroundCracks.cs` | the cracks in rock, a small map made on the worker |
| `GroundTell.cs` | hands a hole to the terrain's edits: by `SetVoxels` and `MarkChanged` where `TerrainModificationSystem` has them, else written by the worker and told by reflection |
| `GroundBreak.cs` | hears the blast, starts the worker, tells the terrain, draws the dirt, gives the biggest lumps a body for some seconds |
| `GroundSpray.cs` | the first dirt, thrown in the frame of the flash and drawn from one ready set of lumps, so that nobody sees the ground whole while the hole is worked out |
| `GroundStir.cs` | what lies there from earlier blasts when the ground changes under it |
| `GroundMoved.cs` | "the ground is another here": one event for everybody |
| `GroundPatch.cs`, `GroundStripes.cs`, `GroundBreakLab.cs` | the lab: five grounds side by side (Marching Cubes / Labs / Build GroundBreakLab) |
| `GroundHeights.cs` | heights of dug ground kept at hand, for those who ask all the time (`WoodWorld.ground`): call `Forget(bounds)` on `GroundMoved.Dug` |
| `GroundLogs.cs` | a felled trunk and its stump for a lab. GroundBreakLab has two on the soil, and an oak and a pine (WoodStage, BreakTrees) |
| `Shaders/Break/Ground*` | dirt painted on the ground, lumps, the lab's ground |

- `GroundBreak.Bigger` (3): real holes are small, a stick on soil opens half a metre. 1 is life size.
- Force: width and depth go with the cube root of the energy, so 1000 sticks open ten times what one does. Big holes also look different (`GroundCrater.grown`, 0 to about 10 sticks, 1 at 1000): flatter, steps and slumped blocks at the edge, layers in the wall, bigger and more lumps, longer rays.
- A slow charge: `heave` 0..1 in `ExplosionHit` if it is there (float), else `GroundBreak.Heave`. 1 is black powder: more lumps close by, less far throw, more soot.
- `GroundBreak.Hit(point, energy, width)`: a dent from a heavy fall. `GroundBreak.Cratered`: place, size and colours of a new hole, for the dust in the air.
- `GroundBreak.StuffAt(p, out stuff)`: the ground and its colours, at once. `GroundBreak.Flung`: the clods leave now.
- `GroundBreak.MainMs` (0.5): what new holes may take of the main thread a frame. The work is cut into small steps (`StepNames`; Profiler: "GroundBreak: ..."; `Took`, `Worst` in ms); at least one is done a frame.
- `GroundBreak.Warms` (on): about half a second after the start one hidden hole in soil and one in rock go through all steps and draws, far below the camera, so that the first real blast finds shaders, code and bodies ready. `Warm`: done. Only where there is ground to dig.
- **When the ground changes** (a new hole, digging, filling), the lumps of all older holes in those bounds are looked at again, on a worker (`GroundStir`), and only those that no longer lie on the ground are changed, one hole a frame. No ground: they fall, tumble and slide till they lie. Near a new blast (`Reach`, 5 radii): thrown, by its push. In the middle of the new hole: out with its dirt, the smallest are lost. Under new dirt: a little is lifted on top, more than a third of its size is covered whole. The painted dirt and soot of an old hole go where they were dug away or covered. Cracks in rock stay painted where the ground is less than about half a metre lower.
- **Level again** (the lab): `GroundPatch.Whole(shown)` builds only the dug chunks anew and keeps the old ground until then; `GroundBreak.Abandon(ground)` drops holes in the making, `Clear()` the dirt.
- `GroundMoved.Dug` / `GroundMoved.Settled` (bounds, main thread): anything else that lies on the ground can listen. `Dug`: the density has changed. `Settled`: the colliders are there as well, rays find the new ground, sleeping bodies there have been woken.
- `GroundBreak.Wash(0..1)`: rain washes the dirt paler. Nobody calls it yet.
- The hole is in the physical edits: it stays, chunks and colliders follow, water and creatures hear of it. The dirt of the newest 24 holes stays (`MostHoles`).
- The dirt is painted through the depth texture, by the pass in `Scripts/Items/GroundLayer.cs`: after the opaques, before the sky haze and the flames. That pass draws by queue: dirt (Transparent-400), then ash (Transparent-390). Without a `GroundLayer.Show()` in the frame no dirt is drawn. Not yet tried on the mobile renderer.

## What other parts would have to give

- **Edits**: `SetVoxels` and `MarkChanged` are on their way and are taken by themselves once they are there. A hole then lands some frames later; the lumps already know its shape, and blasts close by wait until it has landed. What somebody else digs in the same voxels between the working out and the landing is lost.
- **Grass** grows again in the hole, because it is scattered on the new mesh. `_GroundBare[32]` (xyz, radius) and `_GroundBareCount` are set for it: leave a blade out where it stands within one.
- **Terrain shader**: real lying dirt would be a layer in it: a small map of thickness and kind round the player, as snow has, read once in SandTerrain. Then dirt would get its wetness, snow and distance looks too.

## The cover's box (crater1i)

The frame of a hole is mirrored (U x V = -N). GroundCover.shader draws its box in it, so the far sides count as fronts and the shader has `Cull Back`; with `Cull Front` nothing of the cover is seen. Ground whose field says nothing (no GroundType, hardness exactly 0) is soil.

## What the cover is painted on (crater1j)

The cover finds the ground in the depth picture, so it also meets whatever stands or lies there. It tells them apart by height: the ground's mesh is less than 0.04 m above the map's height round a hole and at most a third of a cell in it
(measured: 5 grounds, 3 charges, cells of 0.5 and 1 m). What is higher (boulders, legs, trunks) gets nothing; the dirt fades out within the lowest 0.1-0.2 m, in the hole 0.3 m. Do not go by the direction of the triangles again: it jumps from
one to the next, and the dirt then ends in steps. Where the old ground was not found (an edge, a cliff), thrown dirt fades out over one place of the coarse grid.
