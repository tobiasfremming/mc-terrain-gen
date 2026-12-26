# Wood: trees that break

Standing trees cost a load check now and then. A tree in danger gets rods, breaks where its wood gives, and lies still again. Scene: `Scenes/BreakLab.unity`.

| File | |
|---|---|
| `Fast/WoodFast.cs` | the loops (Burst): load check, rod step, contacts |
| `WoodShape` | per species and seed: which segments are rods, their mass, wind area, what they bear |
| `WoodTree` | one awake tree; `FillPose` writes the renderer's pose |
| `WoodBreak` | one break: 32 fibres |
| `PlantWind` | how much wind a plant stands; the plant tells it |
| `WoodRoots`, `WoodPlate` | what holds a tree in the ground; the plate of earth that comes up with it |
| `WoodWorld` | all trees; the API |
| `WoodShrubs`, `WoodParts` | the same for trees a ShrubSystem draws; which instance shows which part |
| `WoodPieces` | aim at, chop, take and saw lying wood |
| `WoodMeshes`, `WoodWound`, `WoodEnds`, `WoodChips`, `WoodStage`, `BreakLab` | drawing and the lab |

## How it works
**Rods.** Every grammar segment thicker than 1.2 cm and of level 0 to 2 is a rod (oak 140-175, pine 99-206). Twigs, leaf clusters and leaves ride on them. Rods form a tree, so the joints' springs (E I / L, implicit) are solved exactly in two sweeps, tips to root and back: true stiffness at any mass ratio, no iterations. Position-based rods were passed over: their stiffness depends on the iteration count, and a tree's masses differ ten-thousandfold.

**Load check.** The same sweep once, without motion: stress 4 M / (pi r^3) + axial against strength.

**Strength** is the larger of clear wood x `soundness` (with flaws by seed, forks 0.8, dry up to 1.4, dead down to 0.28) and what the plant's `PlantWind` asks. Never less than 1.6 x its own weight.

**How much wind: the plant tells it** (`PlantWind`, mean m/s, gusts to 1.6 times on top): `roots`, `trunk`, `limbs`, `deadLimbs`, `twigs`, `snaps`, `dead`, `deadSnaps`, `folds`, `bends`. Hand it in with `WoodWorld.Add(..., plant)`, `WoodShrubs.Add`, `WoodStage.Follow` or `ShrubDrivenTrees.Follow`; `PlantWind.Of(species)` is a table of guesses until the plants have their own. This module only computes with it: load, size, spread by seed, deadness, `WoodWorld.wetness`, `WoodWorld.soil` (1 for now). Too much breaks in a storm: raise that plant's number.

**A break** is 32 fibres over some decimetres. Green fibres tear by stretch, one after another from the stretched side, and the joint keeps its bend: it hangs on a strip. Dead ones tear by stress: it snaps, short and jagged. A blow far over its strength makes green wood brittle, and limbs over 16 cm tear sooner than thin ones. The ends are built from the same fibres.

**Twigs** under 2 cm thick are no rods. The wind takes them one by one from `PlantWind.twigs` on: about four a tree in a storm of 20, sixteen at 30. The tree sleeps on; the twig leaves the drawing (`Lost`), and `OnTwig` lets a small pooled one sail down.

**Extreme wind.** `WoodRoots`: the ground holds a moment, by `PlantWind.roots` x height x seed x wetness x soil. At 0.6 of it the joint of rod 0 moves under the lee edge of the root plate, and the plate's earth hangs on the rod. Past the moment the plate turns for good, and the farther, the less it holds: it rocks through some gusts and goes over. Event `Uproot`. The share `snaps` has a weak place in the trunk and breaks there instead. No terrain is changed: the plate and the bare patch are meshes. A tree that came to rest broken or leaning wakes again in a harder wind. A tree far off, or one without a free slot, tips over as one piece.

**A limb lost** (`WoodTree.Lost`): the open crown lets the wind through, so the other limbs hold longer (`Opens`), and the lopsided jolts loosen the foot by as much as the sail shrank. So an oak loses one to three limbs and then still goes in its own wind.

**Dead trees in the wind** go as a whole. Their limbs hold more than the tree does (`Braced`); once the gusts pass `PlantWind.dead` every one works the roots, or the weak place in the trunk, looser (`Tire`) until it goes the way it leans. Only the landing breaks it up. An axe, a blow or a blast breaks it as before (`jolted`, `down`).

One storm rising from 20 to 60 m/s over twelve of each: green pines go at 34 to 48 (9 of 12), green oaks at 55 to 66 when it rises to 70 (7 of 12, one before 60), dead oaks at 32 to 39, dead pines at 24 to 38, all of them and with no limb lost before.

**Blows.** `Strike` snaps thin wood where it lands: 220 N s takes a green branch to about 7 cm thick and a dead one to about 10, and shakes twigs off a thicker one. A trunk does not care.

**Blast.** `WoodWorld.Blast(tree, from, way, over)` tears the trunk through at the height of the charge. The near side gapes in the first frames (9 cm after 0.3 s at `over` 1, about 25 at 8), splinters and bark fly off it (`WoodEvent.blast`), and the strip on the far side is through within a second. It falls away from the charge; one that leans hard the other way does so only if the charge was well over enough. The torn zone is at most as long as twice the trunk piece it is in, so on an oak it stays about 60 cm.

**A split trunk.** Both halves are meshes of our own (`WoodMeshes.Half`) and ride on rows of their own in the pose (`WoodTree.HalfRow`; a pose needs `WoodTree.Rows`). The split segments themselves are not drawn, so nothing may ride on their rows. What grew on the second half moves with that one (`StubRow`). The half that hangs out the most comes off: its foot tears on by itself from the split face (`WoodBreak.peels`) and holds only as much as lets it creak open from the first second on (`loosens`), and it is down 2 to 6 s after the stroke; the other stands on its half of the wood. The two meshes are made on a thread (`WoodMeshes.Halves`), handed over one a frame, and until both are there `WoodTree.whole` keeps the trunk drawn in one piece (whoever draws them clears it). A limb is left out up to near the bark (`Rooted`) and closed with a knot, for its tube begins at the trunk's axis; one that goes on from the trunk's top end only as far as it is inside. `WoodWarm.Run` compiles all this while the scene loads, the rest (stage, fire, a ShrubSystem's trees) on a thread after it.

**A trunk that is no circle.** `WoodBreak.rim` takes its outline (`WoodMeshes.Rim`, from a loop of points); torn ends, sawn ends and wounds follow it. Null, as now everywhere: round. Until somebody sets it for the ShrubSystem's trees, a blast that only wounds one of them shows no hole: the real bark is about one and a half to twice as wide as our rods, and the hole would lie inside it (`WoodParts.Read`, `WoodBreak.Hole`).

**Bark.** `WoodMeshes.Round` is the one outline that tube and torn end share, so the bark lies tight on a stump. TEXCOORD1 = metres round, metres along from the root end, 1 bark / 0 bare wood, girth in metres. The textures are the species' own (`WoodMeshes.Dress`, `WoodBark.hlsl`), divided by their mean; the vertex colour (linear) carries that mean, `WoodKind.bark`, towards `young` on thin branches.

**Explosions.** `WoodWorld.Boom(point, energy, heave, from, open)` readies the trees a blast will reach; its wind (`BlastWind`, Scripts/Wind) comes through `WoodWorld.blow`, with the delay of the distance. WoodStage does both by itself from `Explosion.Happened`.
Limbs feel that wind `blastPush` (4) times, twigs swing over by a spring of their own (`WoodTree.Throw`), leaves come off from 18 m/s on. A blast is short: for 0.3 s joints hold half as much again and a peak counts less than how long it lasts. A tree stays awake until its twigs hang still.
That bends green wood hardly at all, and more push would break it. What one sees is drawn on top, in the pose only: `WoodTree.Lean` leans the whole tree, each rod on a spring of its own, over 2 to 3 s (`kLean` how far, `kSlows` how soon it is over, `kMost` the farthest it goes however strong the blast). It loads no joint; `ShownAt` is where a rod is drawn, `PointAt` where it is reckoned with (hits, taking).
What is loose or falls feels the real wind only, `looseWind` (30 m/s) at most.
The trunk: `Fells(across, gap, heave)` is how many sticks fell it. Less than that leaves a wound (`WoodBreak.wound`): the near side torn open, the tree stands on the rest, and further charges add up. An axe (`Fell`) goes on from the wound. SmashLab's oak (1.2 m thick at the cut) and pine go down to ten sticks half a metre from the bark.

**Felling.** When the trunk has gone over 40 degrees the notch closes and the last holding wood tears, so the butt comes off the stump. An oak still lies propped on its big low limbs, 58 to 81 degrees from upright.

**Dead trees.** Rot makes a dead tree weak, but a thick limb keeps a sound core and wood stands a short blow better than a steady load: from the moment the foot is cut or torn loose (`WoodTree.down`), and for every loose piece, a joint holds `holds` times its strength (`deadBlow`). So a dead tree comes down as a tree, twigs and thin branches snap, limbs mostly stay. It wears the same leaves standing and falling: `WoodCondition.Bare`, brown.

**Leaves.** What hits the ground loses leaves (`WoodTree.shaken`, a share per rod, up to half, dry ones to three quarters) and some twigs; `OnLeaves` tells who draws them falling (`WoodChips`). Never all at once.

**Budget** (`WoodSettings`): `mostAwake` trees with rods, farther than `detailDistance` they only tip over, `mostKept` wrecks lie. Everything is pooled.

**Down.** A felled tree is pushed until it is over: never still upright on its cut. A trunk that lands on its limbs overloads them; they creak and give way one by one, up to 16, until it lies lower than 0.9 m on average. Thick green limbs may still hold it 1.5 to 2 m up.

## Fire
`TreeFire.cs` (plain C#) is Pirk et al. 2017 in a cheap form: every rod has one piece of wood and one tuft (its twigs and leaves), both `FireWood.Part`s that follow `FireWood.One`, as camp logs do. Water boils off, then it burns; char shields thick wood. Heat goes along the wood, through hot air (`FireHeat.Plume`), by glow, from leaf to leaf, and by embers downwind. Burnt wood is thinner in the WoodWorld (`Weaken`), so it sags, cracks and falls; at 80 % of its radius it parts (`Through`).

* `TreeFireStage` comes with every `WoodStage` (`burns`): up to four `FireSite`s follow the strongest flames; everything else that burns has the tongues of `TreeFlames` (`WoodFlames.shader`), up to 640 in one call, all along each limb. `dryness` is the one number; `drynessOf` replaces it per tree. Later the plants answer `IPlantState`.
* A small fire 1 m from a trunk does nothing. A campfire against it lights a dry or dead tree in 2 to 4 minutes, a pine sooner; a green one needs a big fire for many minutes. Soaked: it only smokes.
* It takes heat from `FireSite`s and from everything in `FireHeat.Others` (burning ground, blasts), a flash of a quarter second too: that burns dry leaves and twigs and scorches the trunk.
* From tree to tree 9 m apart: in drought and wind in 1 to 3 minutes, on and on; in a green summer it singes the next one and dies.
* Leaves wither, brown and curl first (`Burn.wither`), some seconds in the flames, longer in warm air, and only then burn, over a minute or two for a crown (`kLinger`). A flash withers them at once.
* Cost: one tree a frame has its turn, two when many burn; the hot air is summed for some 50 pieces a frame in Burst (`WoodFast.Warm`, the same sums as `FireHeat.Plume` and `Glow`: change both). Offline without Burst 0.1 ms for one oak and 0.4 ms for five together. The wood that creaks and falls is WoodWorld's cost and comes on top. The panel shows the whole of `TreeFireStage.Update`.
* A burnt joint stands `WoodTree.Left(share)` of its limit: the cube of the radius left, less for hot wood. `Feel` looks every four seconds whether that still holds in the gusts. An oak limb good for 73 m/s goes at 49 with a tenth of its radius gone, at 18 with three tenths, by its own weight at 45 %. What braces a dead tree goes with the wood.
* Glow: only under the tongues (`TreeFlames.Spot`, `Place`, `Count` = `NearFlame` in Wood.shader: change both), brighter from afar, where the cracks are thinner than a pixel.
* `TreeFire.Lightning(tree, point)` splits the trunk, scars it and the limb it came in by, and lights in places what held less than 0.45 kg of water a kg (dry or dead wood; not a green summer's). Green wood is only scalded (`Burn.steams`): a burst of steam, then wisps, none after some 16 s; what has gone up hangs in still air for half a minute more. Steam is given to `FireSmoke` as no fire (`TreeFire.Smokes`), or 250 kW of it would get a fluid with flames. In heavy rain (1) that goes out in seconds, in 0.4 to 0.6 in minutes.
* **The weather's lightning** (`TreeStrikes`, made by `TreeFireStage`): a strike near the camera asks `SkyStrike.Draws` as its leader starts; a tall tree within 50 m may take it, by chance (nearly always beside it, a quarter at 50 m; low ones less and from less far; the taller of two rather than the nearer), and the bolt ends in its highest tip. `SkyWeather.Struck` then lands it. Nothing runs between strikes. `TreeFireStage.Strike(tree)` aims one: the button "Lightning" of the panel; without a sky it draws the bolt itself, with a lamp for 0.4 s. SkyLab's "strike near" (`SkyStrike.Asked`) takes a tree within 120 m of the camera 8 times in 10; the weather's own do as above. In a scene with a sky: menu Marching Cubes / Trees for Lightning (in Play).
* `Ignite(tree, point)` for sparks and torches. `HeatAt` is in `FireHeat.Others`.
* Looks: charred twigs bend up and twist (`BurnShape`, Melek and Keyser 2007), leaves brown, curl and burn off with a glowing edge, bark is `WoodLook.hlsl`'s char. `_WoodBurn` has two rows a segment.
* Trees nearer than 60 m burn at 10 steps a second, others at 2 or 1; farther than 45 m nothing breaks from fire until one comes near.
* Not there: burning grass or ground, and pieces that were picked up keep only `burnt`, not their heat.

## Use
```csharp
int id = world.Add(shape, foot, turn, scale, seed, condition, plant);   // or WoodStage.Plant
world.Step(dt);                                  // ground, wind, stones, things: set by the owner
world.Strike(id, point, impulse);  world.Fell(id, way);  world.Split(id, point);  world.Blast(id, from, way, over);
world.Weaken(id, segment, share);                // fire: share of the radius gone; kept while the tree sleeps
world.Sweep(a, b, radius, out tree, out rod, out point, out normal);   // the nearest wood to a thing in the hand, standing or lying; not the pieces that were taken
world.OnBreak += e => ...;                       // Crack, Break, Split, Strike, Uproot; J, place, radius
```
**Pieces.** `Aim` finds lying wood, `Peek` weighs it, `Chop` cuts it, `Take` hands it over as a `WoodPiece` (mesh, capsules, mass, moisture). The stick comes without side branches: thin ones vanish, stout ones stay as pieces and leave a knot. A piece cannot be put back yet: that would be a `Stand` with the piece's chain as its segments.

**Lying wood in a blast** (`WoodWorld.Toss`, from `Boom`): each rod gets the push on its side; over a charge on or in the ground it also goes up with the earth, as far as the hole will reach (1.4 m x cube root of the sticks). One and a half times what fells a trunk so thick breaks it. The hole itself comes some tenths later (`Moved`).

**Snow.** `TreeSnow` (Scripts/Snow, installs itself) keeps one number round the viewer, kg per m2 of crown from above: it grows with the weather's snow (1 cm is 1 kg), clings four times as well near 0 degrees, goes with wind and warmth (`SnowLoad`). `TreeSnow.Hand` or the snow slider of a lab goes before the weather; `_TreeSnow` is the same for shaders.
- `PlantSnow` (like `PlantWind`, by species until the plant tells it): `bends` 0..1, the setting for how far a tree droops; `holds`, kg/m2 before it slides; `breaks`, kg/m2 at which the weakest limb goes in still air.
- How a tree hangs is worked out, not simulated, and drawn on top like the lean (`WoodLimbs.Hang`, half a millisecond, only when the load changes): `ShrubSnowDroop` (Scripts/Shrub) gives the angles for this and for the trees a ShrubSystem moves. The rods stay as they grew, but whatever comes from outside meets the limb as drawn, in snow and in the sway of a blast: `Point`, `Sweep`, `Aim`, `Rod`, `Nearest`, `Strike`, `Split`, `Pull` take and give drawn places (`WoodTree.ShownAt`; `Held` and `Drawn` go between the two; a tree at rest: `Laden`), and so do all events. Give `Strike` a `ShownAt`, not a `PointAt`. Only wood against wood and things (`WoodHits`) still goes by the rods.
- Its weight counts as strain on the joints of the limbs (`weighs`), added to the wind's. It wakes a tree only when something breaks. Trunks do not break by snow. Snow does not make the sway slower.
- It lets go limb by limb (`LetGo`; every bough is a limb, and so is everything thinner than 8 cm where it leaves thick wood; limb 0 is the trunk alone): shaken by a blow, a blast, a neighbour, or by itself when full, in a thaw or a gust, near the viewer only. A blow takes it off the limb it meets and shakes some off the others, once: a jolt a limb has stood takes nothing more. What falls takes a part of what lies on the limbs below. The limb springs up; `OnSnow` for whoever draws it (`WoodChips.Snow`: lumps, powder).
- What slides off a limb goes on one clock (`WoodTree.Slide`): 0.35 s for a twig, 0.9 s for a thick limb, each rod at its own moment (`Goes`). Then its white goes (`LiesOn`, in `pivotPrev.w` of the pose, our own meshes only) and `OnSnow` tells of its lumps (`WoodWorld.Falls`), whoever draws the tree. `WoodChips` shows at most 90 pieces at once and 120 a second of it. A blow on a green, standing limb under snow takes the snow, not its twigs and leaves.
- `WoodShrubs.setSnow`: give it the ShrubSystem's SetSnow. Its trees know one load each, so the limbs become alike before such a tree goes back to the wind.
- **The real trees in BreakLab** (key U, `WoodGrove`): one ShrubSystem per species, all of them one `IDrivenShrubs` for the stage (`DrivenMany`, its numbers are system and instance in one). It grows them on a thread, adds all variants before the first instance, ticks the systems in LateUpdate, and gives them a WindField that follows the wind slider. Faults go to the console and, in red, to the panel. Snow is not connected to their look: `WoodGrove.HookSnow` is the one place for it; until then a laden tree stays awake, so that its limbs do not jump. `BreakLab.real` starts with them.
- One ShrubSystem per species is for the lab only, not for a forest: each has its own buffers, its own pools (16 wind slots, 64 cuts), and its own culling and draws for every camera. A forest wants one ShrubSystem that holds all species, with the look (bark, leaves) read per variant, and one pool of slots and cuts for all. Then `DrivenMany` and `WoodGrove` go, and one `ShrubDrivenTrees` is enough. The system is the trees session's; nothing of this is built.
- `breaks` must lie over `holds` (by a sixth, for the flaws in the wood), or ordinary snow breaks sound limbs. Dead and burnt ones still go.
- Drawn on our own trees by Wood.shader, by how deep it lies. On limbs a rounded bank, thicker and thinner along them with gaps (`WoodMeshes.Ridge`, in the bark's alpha; `Bank`). On the clumps of leaves closed round lumps (`WoodMeshes.Pads`, 26 points each): from about 1 kg/m2 small and few, then more, higher and wider, until neighbours run into each other. Change `LumpGrow` in both. Leaves and needles hang down under it (`Hang`, by `WoodTree.lying`, so they swing back up as it goes) and stick out below the lumps. A pine's leaf is a card with a fan of needles cut out of it (`Needles`), never thinner than a pixel.
- From below the lumps are lit by what comes through (`Through`). White goes by `WoodTree.lying`, what lies there, not by `hung`, the spring by which the limb hangs: that swings through nothing and back.
- Fire (`TreeFire.Tick`): snow on a limb takes three quarters of the heat and wets it (`Covers`), so it catches later; once 0.2 kg/m2 of it have melted at its hottest place the rest slides off as slush (`Melt`), and the limb stays wet for about a minute. Flames, burning neighbours and campfires count; the hot air of a campfire spreads under the crown (`Rises`, for snow only). Green leaves do not catch from one spark: `dryness`.

**The ground moves.** `world.Moved(bounds)` (WoodStage calls it on `GroundMoved.Settled`; `WoodDug.cs`) after digging, a crater or filling. The `ground` function must already give the new heights. Within the bounds, lying wood whose ground is another now wakes and falls, or is lifted slowly. A standing tree loses the share of its root plate that stands over the hole (`Undercut`): under a quarter it only holds less, near half it goes over towards the hole, from three quarters on it falls in with its plate. A stump goes straight down. One that was cut within the lowest rod is no rod any more: only its torn end is drawn, with the last place of the pose (`WoodTree.Foot`), and that goes down. Roots do not grow back when the hole is filled.

## Trees of a ShrubSystem
`WoodShrubs` drives them through `IDrivenShrubs`; `ShrubDrivenTrees` passes that on to the real system (its driven trees hook, `ShrubDriven.cs`), `DrivenShrubsStub` only keeps count, for tests.
```csharp
var trees = new ShrubDrivenTrees(system);  var shrubs = stage.Use(trees);
int instance = system.AddInstance(variant, p, q, 1f), id = trees.Follow(stage, species, WoodKind.Oak, instance, variant, p, q, 1f, seed);
shrubs.Fell += (gone, tree) => system.RemoveInstance(gone);
```
Order in a frame: the stage's `Update` steps and uploads, the owner's `LateUpdate` ticks the system, the stage's `LateUpdate` (order 50) draws the torn ends with the frames of that tick. A new variant builds the system's pools anew: the poses of what lies still are then uploaded again (`Waits`), one frame late.
What broke off is shown by a second instance of the same variant (`AddPiece`), whatever the number of pieces; a piece that broke off a piece needs a third, and more are never needed. `WoodParts` gives each its range per segment: the stub up to the torn zone, the piece from there on, the torn ends' own mesh between. So the standing tree goes back to the wind at once, unless a limb still hangs from it by fibres; fallen parts keep their slots.

A tree wakes only if a slot is free and breaks only if there is a place for its cut. If not, first a tree that only misses twigs is whole again, then the oldest thing at rest out of sight makes room: pieces vanish, a fallen tree goes, one that lost limbs is whole again. None: the break waits. If there is no instance for a piece, it stays with the tree, which then stands still.

**Growing a tree** takes up to a second or two, so a thread of WoodStage's does it (`WoodGrow.cs`); the main one only makes the Mesh, one a frame. `PlantSoon(..., then)` plants it when it is ready and gives its number to `then`; in a coroutine `while (!stage.Grown(species, seed, kind)) yield return null;` before `Plant` (needs real frames between the asks). `Plant` alone still waits for it. The last eight grown trees that nobody uses are kept, so putting a lab back grows nothing anew. A tree put up while old snow drains away carries it, and 25 kg/m2 crack an oak in an instant: `TreeSnow.Settle()` first.

**Torn ends** take half a millisecond each to shape: `WoodStage.shapesPerFrame`. Until its turn a break shows the whole branch (`WoodBreak.pending`, `WoodTree.Shown`).

## Limits
Loose pieces do not lift trees they lie under. Chips only meet the ground. A split trunk cannot be split again: lightning only scars and lights it. Where a half of it breaks across, it ends at the nearest joint, with a splintered face there.
Offline checks: `Tests/EditMode/WoodTests.cs`.
