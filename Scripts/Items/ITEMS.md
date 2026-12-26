# Items: pick up, carry, place, light

| File | What |
|---|---|
| `Item`, `ItemMath` | one thing: kind, shape as capsules, weight, moisture, char; cutting wood |
| `Bag`, `Flint`, `Placing` | plain rules without a scene: slots and weight, will sparks take, how a thing comes to rest |
| `ItemBody`, `ItemWorld` | things lying in the scene (rigid bodies), and what the fire does to them |
| `Hands`, `HandsUi` | the player: looking, taking, ghost, throwing, striking, blowing. `HandKeys` holds all keys |
| `Swing`, `HandsSwing` | the held thing on the arm; what it meets (`ItemHits`); fire near the hand |
| `ItemMeshes`, `ItemHull` | the looks; the coarse body a stone collides with (at most 92 triangles, PhysX takes 255) |
| `BarkMap`, `WoodLook.hlsl` | where bark lies on wood; bark, char, embers and ash for every shader that draws wood |
| `ItemSources` | `GrassSource`, loose stones and wood strewn over a lab |
| `CampFire` | `ICampFire`, what items need from a fire, and the stand-in `PracticeFire` |
| `Links/` | the real fire (`FireSiteLink`), broken trees (`WoodLink`), the camp in FlameLab (`FlameCamp`), the burning stick (`Brand` the rules, `HeldFire` the flame) |

**Placing** lays a thing on what is there instead of dropping it. Lying wood takes the line over the two highest points on either side of its middle. Thin sticks
(up to 5.5 cm radius) tilted upwards have their foot in the ground and stay until hit hard or burnt to under half; the next ones lean on the first one's top.
Thicker wood has to lean on something. Dry grass and twigs have no physics; they sink when what is under them goes.

**Another source of items** (the small rocks of the world): implement `IItemSource`, add it to `ItemWorld.sources`. `Aim` is asked every frame and must not
allocate; `Take` hides the scattered instance and returns `Item.Stone(half, seed)`.

**In another scene:** `Hands.Ensure(camera)`, `var w = ItemWorld.Ensure(); w.fire = new FireSiteLink(); w.held = new HeldFire(w, null)`; with breakable trees also `new WoodLink(woodWorld, w)`.

## Swinging and hitting

- `Swing.Begins` tells a swing from a click: 0.12 s and a real movement, or a very quick one, or 0.35 s held. Everything shorter stays a click.
- The thing is a spring with a limit to its force about the shoulder. Weight and length make it late and wide; nothing is set by hand for a kind of item.
- Each picture is cut into up to 12 steps of 3 to 10 cm at the tip. In every step the whole length is tested; where it would be inside something it stops, slides or springs back, and the hand gives way at a wall. Held into a pile it leans on it softly; only a swing (`Hands.Strike`, from 1.5 m/s) knocks things about.
- `ItemHits.Happened`: one `ItemHit` for each contact faster than `hitsFrom`: item, share (0 thick end, 1 thin end), point, normal, way, speed, mass behind it, energy, impulse, and what was hit (collider, item, or a source's own tree and rod). Stones on stones, animals and sounds should start here. Things without colliders implement `ISwingTarget` and join `ItemWorld.targets`.

## A stick that burns in the hand

- `Item.along` splits it into eight pieces with their own water, heat, char and weight. It is made when a flame first reaches the stick and stays with it, on the ground and in a fire too.
- `Brand` runs `FireWood` on the pieces. `Apart` sets how slowly fire creeps, `Brittle` when the burnt end falls. Tip up it lasts longest, tip down burns fast to the hand. `Reaches`: only flames right there heat it, so the hand end stays cool. `Out`: it gutters from some 8 m/s of the scene's wind, goes out at 10 to 12, and its ember lights it again within `Embers` seconds of shelter.
- `Bag.limit` (40 kg) and `ItemWorld.drying` / `dryingSpeed` (green wood beside a fire) are settings.

## Looks

- Vertex colours are linear, as the trees' are. Bark is a scan divided by its own mean times the vertex colour, so the colour of the tree is the colour of the piece.
- TEXCOORD1 of wood: x metres round, y metres along from the root end, z 1 bark / 0 wood, w girth in metres. `BarkMap` makes it for pieces that do not bring it.
- `Resources/Items/BarkOak.mat` and `BarkPine.mat` hold the shrubs' scans (Textures/Shrub), their size in metres and their mean. `ItemWorld.MaterialOf` picks one by `Item.bark`.
- `WoodChar` (WoodLook.hlsl): needs how charred, how hot, how much is gone, and the air. Glow only in cracks and patches, fanned on the side the wind meets; `_EmberLight` on the material scales it.
- Wet is rain only (`Item.Wet`): the sap of green wood does not darken it.

## Burnt wood changes its shape

- `Scripts/Fire/BurnShape.cs` and `Shaders/Wood/BurnShape.hlsl`: the rules (thinning, lumps, round ends, splits, bending, twist, sag, leaves), shared with the trees. The same sums twice: change both.
- `BurnSkin`: a log's or stick's eight pieces, how charred, hot and eaten each is, on which side, and its middle line now. Made when the wood first lies in a fire (`Item.Skin`). `Item.chain` follows it, so collisions, placing and swinging need to know nothing of it.
- A log is one to three pieces to the fire. `BurnSkin.Spread` deals its loss, char and heat out to the eight by what reaches each (`ItemWorld.Feel`).
- Bending after Melek & Keyser 2007: towards the side that chars faster, kept when it cools. Limits: `MostBend`, `Through` (share gone at which it breaks).
- `Item.BreakOff` makes two items of one without moving anything. `AshBeds` draws what is left: scorched earth first, then ash, both by the wood that has really gone (`AshTile`), under the piece that burnt, a little down the wind. Colours, height and cover: `Resources/Items/Ash.mat`.
- Where it glows: `BurnSkin.Warm` sums what the other burning wood sends to each of the eight pieces and from which way (`Reached`, `toward`); where the fire has measured along the wood (`FirePart.heats`, `BurnSkin.Tell`, `Eat`) that counts instead, and wood under 260 deg C stays bark. The shader (`WoodLook.hlsl`: `heat`, `away`) glows only where that is much, on the side it comes from, with a ragged edge. What no heat reaches stays bark.

## A bottle to throw

- `Bottle` holds the numbers (when it breaks, how fast it is thrown), `Wick` the cloth's fire, `BottleFires` the scene side: flames, lighting, breaking. `FlameCamp.bottles` lie in FlameLab. Lit at any open flame, by a burning stick or with the flint (`Flint.Cloth`, 85 % at a full strike); hold G to throw.
- Bottle in the hand, flint in the bag: the key of chipping (`StoneWork.work`, R) brings the bottle before the eyes and the flint into the other hand; mouse aims, click strikes, R done (`HandsFlint.cs`, `FlintStrike`). When the cloth burns the flint goes away by itself.
- `OpenFlame`: where flames stand (`ICampFire.Flames`: fireplaces, torches, sticks, other bottles, trees, fuel). A cloth in the hand catches within 0.25 m of one, in half a second; a bottle that lies about within 0.1 m. Looking at a flame, the held button brings the cloth to it (`Hands.Flames`, `Swing.Toward`), up to `Swing.Far` from the shoulder: some 1.8 m from the middle of a campfire. `ICampFire.Around` is the heat; it cracks the glass and lights the cloth only in flames nobody has told `Flames` of.
- A hard hit raises `Bottles.Smash` (the breaking makes the pieces) and then `Bottles.Spill` (the fuel on the ground). Each is set once by its maker; without them there is a plain stand-in.
- `Bottles.Flame`: an open flame touches a place. What can be lit and is no wood listens to it.

### How the whole bottle is drawn

- `Shaders/Items/Bottle.shader`, `BottlePass.hlsl` (Unity's side) and `BottleLook.hlsl` (the sums). One shell; each pixel's ray is followed through front wall, liquid, cloth and back wall by the outlines `Bottle.Profile` and `Bottle.Inside`. So nothing has to be sorted, and thickness, dark rims and the amber are right from every side. The shards keep BREAK's shader (`BottleMeshes.Look`) and the same tint.
- `BottleLiquid` (`Item.liquid`): `fill` 0..1 up to the brim (`Bottle.Room` litres; as a rule 0.5 l), `Item.GlassBottle(seed, fill)`. The surface is a plane on a damped pendulum fed by the bottle's acceleration; `Level` finds the height that keeps the volume. `Foam` makes bubbles. What is spilt is `Litres`.
- Two draws: what comes through (multiplied), then reflections and glow (added). The picture behind is bent with URP's opaque texture, which has the flames in it; without it (mobile) the bottle is only tinted.
- `BottleLayer`: a bottle with a flame between it and the eye is drawn just before the flames instead of with the transparent things.
- Colours: `BOTTLE_AMBER`, `BOTTLE_GLASS`, `BOTTLE_BENDS` at the top of `BottleLook.hlsl`; the glass is `Bottle.Glass`. `Resources/Items/Bottle.mat` keeps the shader in a build.
- An empty child named "liquid" on a bottle in the world: switched off, the bottle is empty (SmashTools).

## Layers on the ground

- `GroundLayer` draws ash (and other layers of dirt) after the solid things and before sky and fire: `"LightMode" = "GroundLayer"` in the shader, `GroundLayer.Show()` in every frame it is needed. Not a queue in the solid range: with depth priming such a layer vanishes.

## Heat from outside

- `ICampFire.Around`: everything that burns near a place, trees and burning ground too (`FireHeat.Others`). Loose wood catches from it by `Catching` and gets a fireplace of its own while there is `Room`; wood in a fireplace is warmed by `Feel`. Bottles that lie in it crack (`Wick.Cracks`) and go the same way as thrown ones, with speed 0.
- `SmashCamp`: a campfire and four bottles in SmashLab. `BreakWorld.Swept` puts it back over several frames: fires, cloths and sparks out and the hand empty at once (`Hands.Empty`, `HeldFire.Clear`, `BottleFires.Clear`, `FireSiteLink.PutOut`), then new things for old.
