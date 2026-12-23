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
| 1-7 | jump to a group: 1 Flowers, 2 Weeds, 3 Straws, 4 Hanging-head straws, 5 Cereal stands, 6 Mixed meadow, 7 Shrubs |
| Tab | next view |
| WASD, Shift, Space, F (E / Q), mouse | GrassLabController: walk / fly; the jump keys leave you flying, F lands |
| L | bed / group / shrub labels (IMGUI, bed labels within 32 m, group labels within 150 m) |
| F1 | stats: GPU ms (GrassLabPerf), visible plants and vertices per group, shrubs |
| F2 | freeze cull (yellow frustum), H Hi-Z occlusion (grass + shrubs) |
| J / K / F3 | shrubs on/off, shrub debug view, shrub path (renderers -> system mesh -> system tubes) |
| T / M / G | thatch, mixed-meadow plot, gust particles |
| R | rebuild every bed and the plot from the current assets (inspector edits of a layer asset show up) |
| N | write a note on the plant in view (also: the "note" button under a label while the cursor is free, Esc) |

## Plant notes (N)

Write what a plant needs changing while standing in front of it (`GpuFloraLab.Notes.cs`, file format in `PlantNoteLog.cs`).
N picks the bed, shrub or mixed plot nearest the middle of the view (within `labelDistance`, 25 degrees); each label also
gets a "note" button while the cursor is free. The box opens with your last note on that plant, selected, so typing
replaces it. **Save** (Ctrl+Enter) appends the note; **Same as last time** sends the previous note again (marked
"repeat of #N"); **Cancel** (Esc). While the box is open the lab keys and walking are off. Labels show the open notes,
e.g. "Clover (2 notes)".

Notes go to `<project>/Captures/PlantNotes/notes.txt` (append-only, never rewritten), with a screenshot taken without
the GUI in `shots/NNNN.png`, the camera position and the lab toggles. The agent reads that file and marks a note handled
by adding a line `#NNNN what was done` to `done.txt` in the same folder; the lab rereads both every 3 s.

## Layout (`GpuFloraLayout.Build`)
A trial field along a gently meandering north-south path (thatch only, no tall grass) with three cross paths. West of
the path, south to north: **Flowers** (8 beds), **Straws** (5), **Hanging-head straws** (3). East: **Weeds** (5),
**Cereal stands** (wheat, rye, barley, bearded wheat, wild oat; larger beds), the **Mixed meadow** plot (every GrassLab
meadow layer with its own asset, as GrassLab draws it, over the main grass + thatch). North past the last cross path: the
**shrub row**, hazel variantSeeds 0-5 then bramble variantSeeds 0-3. Beds sit in two staggered rows per group; centres,
sizes and rotations are jittered by a fixed hash and each outline is a ragged rounded rectangle (superellipse n = 3), so
the garden is tidy but not a grid. The main grass is left out of beds and paths (whole 0.5 m cells), the thatch out of
beds. Ground: GrassLab's rolling tiles (6 x 6 of 16 m, hills 1.2 m), its ground material and coverage bake.

## How a single-kind bed works
Each bed is its own `GrassSystem` over its own raised soil mesh (rendered with a plain lit soil material; the scatter
uses the same mesh minus its skirt). Its settings are a runtime copy of the layer asset (`GpuFloraLab.BedCopy`,
`ScriptableObject.Instantiate`): `types` = that one kind (density 1), cluster / patch knobs from `FillFor(layer)` so the
bed is filled (cell, radius, stems, chance 1), no coverage preference, no legacy kinds, no mixing, a one-slot pool, and
`fadeEnd` raised to `bedFadeEnd` (70 m) so the garden reads from the overview. Shapes, colours, strips, LOD and wind are
the layer's own. No shader or compute change. The source assets are never written.

## Cost (rough, offline estimate; F1 shows the live numbers)
- Systems: 1 main grass + 1 thatch + 26 beds + 6 plot layers = 34 GrassSystems (a bed builds on first sight, draws
  only within its fadeEnd), + 10 ShrubRenderers (or 2 ShrubSystems on F3).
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
  copy).
