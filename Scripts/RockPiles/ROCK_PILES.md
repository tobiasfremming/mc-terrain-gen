# Rock piles

Piles of rocks that touch, without a simulation, after Peytavie, Galin, Grosjean and Merillou, "Procedural Generation of Rock Piles using Aperiodic Tiling" (Pacific Graphics 2009).

- `RockTiles.cs`: space is filled with rocks, each the cell of a seed point under its own stretched distance (the paper's section 4). `Fill(inside, box, detail)` returns the rocks of a shape; `inside` is metres to its surface, above 0 inside. `RockTileParams` has size, mix of sizes, flatness, wear.
- `StoneHut.cs`: the shape of a borie (dry stone hut). `StoneVillage.cs`: huts round a yard, walls, a pen, an open way in.
- `StoneSight.cs`: a hut's stones that show from the room between those in front of them, or through its door and window from outside. They are marked and always drawn; other stones whose outer side looks away from you are left out (`WorldPick.compute`, `WorldMasonry.Level`). Without it the sky shows through the upper wall.
- `../World/Villages.cs`: where in the world settlements are. `../World/WorldVillages.cs`: draws them and gives their walls to your feet. `Shaders/World/WorldStone.shader`.

## Shapes and loose rocks
- `RockShape.cs`: a stone cut plane by plane, chipped edges, own corners for each side. `StoneForm`: Fieldstone, Slab, Scree, Cobble, Boulder. Fine relief: `Textures/Rocks/RockDetail.png` (2D array, made by `Tools~/RockTextures/make_rock_detail.py`).
- `LooseRocks.cs`: single rocks for the land, about 1 m long, from a kind and a number: a block between tilted joints, big then small pieces broken off.
- `../World/RockScatter.cs`: where they lie, from slope, soil, bedrock, rivers and the sea. Five sizes (0.18 to 5.8 m), each on its own grid of the world, so the same wherever you come from. How much of the ground they cover: the tables `kScree`, `kRiver`, `kSteep`, `kShore`, `kTill`, `kBare`, small to large.
- `../World/WorldRocks.cs`: a library of 8 shapes x 5 kinds x 4 levels, drawn instanced (`_LOOSE` in the stone shader). Rocks over 0.9 m are in the way of your feet.
- `../World/WorldRocksLoose.cs`: striking and digging. A rock is only drawn until it is touched; then it becomes a body of its own (`Take`) that falls, rolls and breaks by `Scripts/Break`. Rocks whose ground is dug away fall (`Dug`, `Lies`). Forgotten together with the digging when the land is built anew.
- Snow: whitened by `SkyWet.hlsl`; in the `_LOOSE` shader the upper half is also lifted by the depth of the snow.
- Not yet: explosions do not loosen them, rocks beyond 640 m.

What differs from the paper:
- Seeds hang on coloured corners `Period` cells apart, so rocks may lie across tiles without precomputing 256 tiles: a rock is worked out from the 27 cells round it.
- No voxels: each direction from the seed is worked out by itself, with edges and corners rounded and contacts kept (the paper's omega). Much faster, but contacts are less exact, and a rock that would fold round another is cut to what its seed can see.
- `courses` shifts every other layer by half a stone, for masonry.
- `fitted` (Fieldstone and Slab: huts, stone walls, footings, the ring round the fire; not paving, scree, loose rocks): all seeds measure alike and a stone's size is taken off the distance instead of dividing it (a power diagram). Then every border is flat, both stones have the same side there and the cells fill space with nothing left over. Flat sides laid on the paper's bent borders left 24-28 % of the wall open before any wear. Wear (`gap`, `rough`, pieces broken off, hollow sides) keeps off the middle of each side, where the two touch: the paper's omega (section 5). `gap` and `rough` are how wide the joints are.
- Laid slabs (`Slate` in RockTiles): courses of unequal height (`Course`), most ends break freely while the flat sides they rest on are kept, sheets broken off instead of drawn in. `StoneSet.Fill` lets slabs stand out of the wall further, each its own way (`_ragged`), but not into doors and windows.
- From far off (level 0) a fitted stone is 12 of its own corners, not a ball inside it: that ball left 70 % of a wall open.

## Avalanches
- `../World/RockSlides.cs`: where rock has come down (one try for each 170 m of land): from a steep place downhill until friction stops it. `Deep`: the shape of the heap. `RockScatter.slides` puts blocks on it and stones round it.
- `../World/WorldSlides.cs`: draws the heaps, squares of 10 m, filled by `RockTiles`, four levels (9, 45, 170, 900 m; the last with bigger rocks). A struck rock leaves its square and becomes a body (`WorldRocksLoose.cs`).
- A square: about 400 rocks, 126 000 / 16 500 / 8 100 / 1 300 triangles. `skin` in `Rocks` 0.55 of a rock: 0.22 leaves holes.
- Ideas for speed, after measuring: cull single rocks and what hills hide (the grass has a Hi-Z pyramid), heaps out of shared, instanced tiles.

Tests: `RockPilesTests`, `LooseRocksTests`, `RockSlidesTests`.
