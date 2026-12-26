# GpuFloraLab - every GPU plant in one garden

Scene: `Assets/Scenes/GpuFloraLab.unity` (parent repo; the older `FloraLab.unity` is the L-system mesh-plant lab and is
unrelated). Code: `GpuFloraLab.cs` (the MonoBehaviour), `GpuFloraLayout.cs` (the plan, pure and deterministic), tests
`Tests/EditMode/GpuFloraLayoutTests.cs`, plan plot `Tools~/PlantGates/gpu_floralab_layout.py` (a Python mirror of the
layout; `python gpu_floralab_layout.py out.png` draws it top-down and checks overlaps).

## Use
Open the scene and press Play. The camera starts flying over the garden (the overview). Assets are found in the Editor
(`Config/GrassSettings.asset` is set in the scene; shrub species, computes and materials are looked up like GrassLab does).

| Key | |
|---|---|
| 0 / Home | overview (start view) |
| 1-9 | jump to a group: 1 Flowers, 2 Weeds, 3 Straws, 4 Hanging-head straws, 5 Cereal stands, 6 Mixed meadow, 7 Shrubs, 8 Oaks (5 trees), 9 Pines (10 trees) |
| Tab | next view |
| WASD, Shift, Space, F (E / Q), mouse | GrassLabController: walk / fly; the jump keys leave you flying, F lands |
| L | bed / group / shrub / tree labels (IMGUI, bed labels within 32 m, tree labels within 90 m, group labels within 150 m) |
| F1 | stats: GPU ms (GrassLabPerf), visible plants and vertices per group, shrubs, one line per tree species |
| F2 | freeze cull (yellow frustum), H Hi-Z occlusion (grass + shrubs) |
| J / K / F3 | shrubs and trees on/off, shrub debug view, shrub path (renderers -> system mesh -> system tubes; trees follow) |
| F9 / Shift+F9 | leaf blobs of the beech and the box on/off / their shadows from the blobs or from the leaves |
| Shift+F3 | far plants as pictures on/off. The path is now `system mesh` from the start (`plantPath`); the renderers of F3 are built when first asked for |
| O / P | oaks / pines on/off (A/B a tree set for GPU ms in F1) |
| C / Shift+C | the areas in turn: cool woods, conifers, blossom and autumn, dry lands, cool / garden / dry shrubs, tropical trees, tropical plants, wild flowers / draw the plants in them on, off |
| X / Shift+X | the sea side in turn: beach, waterline, pond, then each stand of water plants / water plants on, off |
| in the water | WASD swim where you look, Space or E up, Q down, Shift faster; walk out where it is shallow; F flies |
| Shift+O | the old oaks and high-crowned pine (OakTree, PineHighCrown: leaf-cluster cards) or the new (SummerOak, PineHighCrownSprays: separate leaves and needle sprays; default) in the same places; builds the shrubs and trees again (a short wait) |
| T / M / G | thatch, mixed-meadow plot, gust particles |
| Y | lab snow on the trees (`labSnow`, Task 7k): off / 0 / 4 / 12 / 25 kg/m2 per tree instance (ShrubSystem.SetSnow, system path); off = the global `_TreeSnow` |
| R | rebuild every bed and the plot from the current assets (inspector edits of a layer asset show up) |
| N | write a note on the plant in view (also: the "note" button under a label while the cursor is free, Esc) |

## Plant notes (N)

Write what a plant needs changing while standing in front of it (`GpuFloraLab.Notes.cs`, file format in `PlantNoteLog.cs`).
N picks the bed, shrub, tree or mixed plot nearest the middle of the view (within `labelDistance`, trees within
`treeLabelDistance` of their label over the crown, 25 degrees); each label also
gets a "note" button while the cursor is free. The box opens with your last note on that plant, selected, so typing
replaces it. **Save** (Ctrl+Enter) appends the note; **Same as last time** sends the previous note again (marked
"repeat of #N"); **Cancel** (Esc). While the box is open the lab keys and walking are off. Labels show the open notes,
e.g. "Clover (2 notes)".

Notes go to `<project>/Captures/PlantNotes/notes.txt` (append-only, never rewritten), with a screenshot taken without
the GUI in `shots/NNNN.png`, the camera position and the lab toggles. The agent reads that file and marks a note handled
by adding a line `#NNNN what was done` to `done.txt` in the same folder; the lab rereads both every 3 s.

## Sea, pond and water plants (X)
Behind the start view the lawn runs down a beach into a bay (sea level -2 m, 13 m deep; walk in, float from 1.45 m of water,
dive). Plan and ground: `GpuFloraLayout.Shore.cs` (pure; `Shore(x, z, h)` turns the rolling height into beach, sea floor
and pond, one slope with no step). Lab side: `GpuFloraLab.Sea.cs`. Water: one `GemsWater` for sea and pond
(level map `GpuFloraLayout.StillLevel`), values as in GemsWaterLab; the land is an island. `SeaLight` gives plants and bed
their colours under water. Swimming: `LabSwimmer` beside `GrassLabController`.

| Stand | Depth (m) | How |
|---|---|---|
| Pondweed, water lilies (pond) | 0.5-1.7 | GPU scatter / placed on the surface with stalks to the mud |
| Bladder wrack | 0.15-2.6 | on boulders |
| Sea lettuce, eelgrass, red feather weed | 0.45-3.4, 1.6-6, 3-9 | GPU scatter in patches |
| Kelp forest | 6.5-15 | GPU scatter, grows to the surface, its top lies along under it |
| Anemones, soft coral, tube sponges, sea fans, staghorn coral | 3-15 | on boulders |

`WaterPlantSystem` draws them the way the grass is drawn (32-byte records, one compute for scatter and cull with Hi-Z,
indirect draws, three levels of detail + a shadow bin); shapes in `WaterPlantMeshes`, growth, sway, colours and distances per
kind in `Config/WaterPlants/WaterPlants.asset` (press R after an edit). The water moves them (`SeaSurge`, `SeaFlow`
in `Shaders/WaterPlantCommon.hlsl`): GemsWater's long waves plus a 6 s swell, as strong as the smoothed wind. A stand out of its plants' range is not dispatched. Waterline: two reed beds (straw layer
"dry reed" and "reed plume", 2.3 x the height) and two kept, labelled places: bald cypress (pond), mangrove (shore).
Tests: `Tests/EditMode/GpuFloraSeaTests.cs`.

## Layout (`GpuFloraLayout.Build`)
Across the garden: the meadow beds in the middle, bushes in a strip on each side (hazel and bramble west, the new shrubs
east), the trees outside them (oaks and new trees west; pines, olives and new olives east), the sea to the south. The text
below is older where it differs, and so is `gpu_floralab_layout.py` (it does not know the bush strips or the shore).

A trial field along a gently meandering north-south path (thatch only, no tall grass) with three cross paths. West of
the path, south to north: **Flowers** (8 beds), **Straws** (5), **Hanging-head straws** (3). East: **Weeds** (5),
**Cereal stands** (wheat, rye, barley, bearded wheat, wild oat; larger beds), the **Mixed meadow** plot (every GrassLab
meadow layer with its own asset, as GrassLab draws it, over the main grass + thatch). North past the last cross path: the
**shrub row**, hazel variantSeeds 0-5 then bramble variantSeeds 0-3. Round the garden, the **grove** (GPU trees plan
2026-12-23, Task 11 + look round 1): key 8: **5 Oaks** west (OakTree variantSeeds 13, 25, 12 and the calmer, straighter
OakTreeCalm 6, 1) and key 9: **10 Pines** east (formal upright 9, 14, informal upright 13, 15, slanting 4, 12, windswept 15,
literati 13, 7, ancient 2, 4); oaks x -48..-39 z -31..19, pines x 37..49 z -27..15
(`GpuFloraLayout.AddStand`). Per-tree scale 0.75-1.3 (golden-ratio spread, so every stand has small and big trees); trunks
>= 0.6 x (crown radius a + crown radius b) apart (crown radius = half the harness's built width, `TreeCrownRadii`, x
scale), alternate trees stepped out so a stand is two loose rows; the crown kept on the ground across x; >= 6 m from beds
and paths. Random yaw, except the windswept pine: its downwind side (baked at object +X, `windDirDeg` 0) is turned onto
the scene wind (`WindField.GlobalVector`, else the wind settings' `globalDirection`, else `groveWindAzimuthDeg`). Each
tree species is one ShrubSystem plus one ShrubRenderer per tree, both with `treeSystemSettings` (=
`ShrubSystemSettings.TreeScale()`, trees only) and the Tree* materials; the F3 path picks which one draws. Beds sit in two staggered rows per group; centres,
sizes and rotations are jittered by a fixed hash and each outline is a ragged rounded rectangle (superellipse n = 3), so
the garden is tidy but not a grid. The main grass is left out of beds and paths (whole 0.5 m cells), the thatch out of
beds. Ground: GrassLab's rolling tiles (8 x 8 of 16 m = +-64 m since the grove, was 6 x 6; hills 1.2 m), its ground material
and coverage bake.

### The areas (2026-12-26)
The generated plants stand by the lands they come from (`GpuFloraLayout.NewStands`), all north of the old garden (z 30 and
on): cool woods north-west, conifers behind them, blossom and autumn trees north-east, the dry lands north of those (the new
olives stay by the old ones), and each area's shrubs along the path. The shrubs of the first batch stay in the east bush strip.
North of z 124.5 begin the **tropics** (z to 192; `tilesNorth` 8): no lawn, a floor of bare soil (`ForestFloor`), so the
grass still needs no more than its 96 tiles. 41 models: palms, tree ferns, bananas, a traveller's tree, bamboo, monsteras,
philodendrons, elephant ears, gingers, heliconias, ferns, bromeliads, and the trees over them (kapok, strangler fig, mango,
breadfruit, rainbow eucalyptus, frangipani, cacao); coconut palms at the north beach. The spots were packed by a tool and written
down; `GpuFloraLayoutTests` checks them. The Python plan does not know the areas.

### Built as you come near (2026-12-26, `GpuFloraLab.Grow.cs`)
Trees and shrubs are no longer built at Play. A kind is built in the background when you are within `growDistance` (trees 150 m, bushes
90 m) of one of its plants, nearest first, `growThreads` (3) at a time; its meshes are made one tree a frame. The Console says how long a
batch took, the longest step on the main thread and the memory in use; F1 says how many kinds stand, sleep and wait.
`ShrubData.LetGoOfBark` then gives the bark's arrays and the meshes' own copies back (about 20 MB for a big tree).
Graphics memory (4 GB on the user's card): the finest bark, the largest thing a tree has there, is only loaded while you are within some
25-45 m of one (`ShrubSystem.SetNearBark`; the next LOD is drawn until it is there). A kind whose plants are all far-off pictures
sleeps (`farKindsSleep`): its system goes, the pictures stay (`PlantPictures.Sleep / Wake`), and it is built again when you are back
within 10 m of where the pictures begin. O, P, J and Shift+C hide sleeping kinds too; Shift+F3 (no pictures) wakes those near you.
The tropics' floor is a picture of fallen leaves drawn at Play (`Litter`). Pale threads and dark specks in the air are the wind's
ribbons and leaves (G), not plants.

## How a single-kind bed works
Each bed is its own `GrassSystem` over its own raised soil mesh (rendered with a plain lit soil material; the scatter
uses the same mesh minus its skirt). Its settings are a runtime copy of the layer asset (`GpuFloraLab.BedCopy`,
`ScriptableObject.Instantiate`): `types` = that one kind (density 1), cluster / patch knobs from `FillFor(layer)` so the
bed is filled (cell, radius, stems, chance 1), no coverage preference, no legacy kinds, no mixing, a one-slot pool, and
`fadeEnd` raised to `bedFadeEnd` (70 m) so the garden reads from the overview. Shapes, colours, strips, LOD and wind are
the layer's own. No shader or compute change. The source assets are never written.

## Cost (rough, offline estimate; F1 shows the live numbers)
- Systems: 1 main grass + 1 thatch + 26 beds + 6 plot layers = 34 GrassSystems (a bed builds on first sight, draws
  only within its fadeEnd), + 10 ShrubRenderers (or 2 ShrubSystems on F3), + 12 tree ShrubRenderers (or 6 tree
  ShrubSystems on F3). The numbers here are from before the kinds were built in the background (see above).
- Trees (offline TREECOST, Task 10): ~250-270k camera vertices per oak at 15 m (leaves dominate), ~70-80k at 50 m;
  F1 prints the live "verts per visible tree" per species against the old oak's 27k; O / P give the GPU ms A/B.
- Main grass since the 8 x 8 field: 64 tiles scattered (was 36; F1 "main grass ... tiles"), so +78 % scatter work at
  Start, pool records and per-frame slot culls. Ground inside the 70 m fade grows +43-57 % (centre / overview / the
  8 view), all of it past the 24 m thinStart except at the overview (full-density area 952 -> 1645 m^2: the old field
  ended 1 m behind the start camera). Expect F1's main-grass blades to rise most at the overview; offline estimate.
- Bed plants (full LOD, all beds in view): straws ~1.1k stems x 25 v, hanging heads ~0.6k x 125, wheat/rye ~1k x 25,
  awned ~1.4k x 75, flowers ~0.9k x 131, weeds ~0.3k x 131: about **0.4 M vertices** at most, much less with LOD and
  thinning. Pools: < 2 MB in all.
- Main grass: 36 tiles (GrassLab draws 81), same density and LOD; the mixed plot ~70 m^2 of meadow layers.

## Look checklist (UNRUN: written offline, nothing seen in the Editor yet)
- Beds read as one kind each and are filled (not bald, not a solid block). Knobs: `GpuFloraLab.FillFor` per layer
  (cell smaller = denser; stands / awns `perM2` 18 / 16).
- Soil mounds sit on the lawn without a gap or a floating lip (`bedRaise` 0.07 m; the skirt dips 3 cm under the ground).
- Straw and hanging-head tufts near a bed edge may overhang its rim (a tuft is emitted whole by the triangle under its
  centre); patch kinds are clipped by the outline.
- Paths: thatch only; far away the ground shader paints its grass colour, so paths fade into the lawn beyond ~20 m.
- Main grass edges along beds and paths follow 0.5 m cells (a slightly stepped edge); `cellsPerTile` 32.
- Labels: readable, not cluttered (L toggles; `labelDistance`).
- Tests UNRUN: `GpuFloraLayoutTests` (determinism, one bed per kind, no overlaps, shrub spacing, asset kind table, bed
  copy; grove: trees clear of beds and paths, spaced by crown, counts and group order, inside the field, windswept yaw).
- Grove: trees stand on the lawn (trunks seated on the lowest ground under them), sizes vary a lot within each stand,
  crowns overlap like a stand, not a fence; the windswept pine streams with the wind (gust particles, G); labels over the
  crowns ("Pine literati seed 13"); O / P A/B in F1.
