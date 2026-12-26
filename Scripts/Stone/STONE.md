# Stones to chip

A small stone (up to 17 cm, 2.6 kg) can be worked with another one. `StoneWork` sits beside `Hands` on the camera.

**In the game.** Stone in hand, `R`: the stone comes up before the eyes, the best other stone from the bag (or the one looked at) is the hammer. The mouse moves the place, the line shows the flake that would come off, a click strikes. Right button turns the stone, wheel rolls it, `X` shows the other side, `R` ends. A stone swung at a stone on the ground breaks it at the place it hits, by the same rules.

**The rules** (`Knap`). The distance to the edge and the angle there decide the size of the flake; force (weight and kind of the hammer) only has to be enough. Over 108 degrees nothing comes off. The blow goes the way one looks at the stone: turned so that it slants under the face, the flake runs farther (up to twice) and leaves a flatter edge. White line: comes off. Orange: too far in for this hammer. Red: too blunt.

| Kind (`Resources/Stone`) | breaks | good for |
|---|---|---|
| Flint | flakes, glassy with rings | the sharpest edges, last longest |
| Basalt | flakes, matt | larger, tougher, less sharp |
| Granite | crumbles | the hammer |
| Sandstone | crumbles, soft | meant for grinding (not built) |

**What it is now** is measured from the shape after each blow: knife, axe head blank, scraper, sharp flake, flake. Other code reads `StonePiece.Of(item)`: `Sharpness` 0..1, `EdgeLength` m, `EdgeAngle` degrees (0 for a stone that was not worked). `Knap.Wear(piece, joules, hard)` dulls it (1 stone, 0.05 wood); a new flake gives a fresh edge. First use: a sharp stone in hand, `R` at a dry stick shaves tinder off it.

**Making a knife.** 1. A flat or longish flint: strike the broad side 2 to 3 cm in from one end, the end comes off with a flat break. 2. Turn that flat top towards you and strike it 5 to 9 mm in from its rim, best above a ridge or a rounded side: a long flake runs down the stone. Every scar leaves ridges for the next one. 3. Take up a long thin flake and trim it: a blow within 13 mm of its edge only nibbles; take off what sticks out, shape the tip, leave the keen side alone. Far from the edge it breaks in two, and the line says so first. Names (`Knap.Name`): knife = slim, at least 6 cm, keen (up to 50 degrees) along most of a side; chopper = a heavy stone with a strong edge; axe head blank = with that edge across its end.

**Thin walls.** What is thinner than about 3 mm for more than 1 cm, or hangs on a thin neck, breaks off with the blow (`Knap.Snap`). Edges stay.

**Swung at a stone on the ground.** `Knap.Near` takes the best edge within 3.5 cm of where it met, with a stronger arm and a kinder angle than in the hand. No flake: a small bruise, dust and the reason.

**Weight.** `Item.stoneMass` comes from the mesh one sees; `StonePiece.dense` keeps that weight when the grid takes over (`Knap.Weighed`), and flakes inherit it.

**Frames.** Worker: grid, blow, skins, vertices, collider (`StoneMeshes.Make`, `Physics.BakeMesh`). Main thread, one a frame: the stone's mesh, the flake's meshes, the flake's body. `StoneMeshes.Warm` plays one blow nobody sees after the first R.

**How it works.** `StoneFast` (Burst, assembly TerrainGen.Fast) keeps a grid of distances to the old skin plus the list of cracks as formulas. The mesher puts corners on the exact lines where faces meet, so rims stay sharp on a coarse grid. All of it runs in short jobs (`StoneJob`); while one runs the main thread leaves that piece alone.

**Rules for changes.** Never swap the mesh of a body that lies in the world: `ItemWorld.Lift`, `StoneMeshes.Dress`, `ItemWorld.Spawn`. Stones share a bag slot only with their own name.
