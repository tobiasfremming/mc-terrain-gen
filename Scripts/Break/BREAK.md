# Breaking

Things made of parts that break where the load is too high. Asleep it costs nothing; the mark, dust and grit of a hit come in the same frame, the pieces right at it a few frames later, and what gives way because of it after that, step by step. Two threads do the sums; the scene takes the pieces in slices of 2 to 4 ms.
Fine chipping of small stones is another tool. Both listen to `ItemHits.Happened`.

## Use it

- **A building**: a list of `BreakPartDef` (place, size, turn, material). Parts that touch are joined by themselves, parts that touch the ground stand on it. `BreakSets.House()` is an example. `BreakWorld.Ensure().Make(name, () => parts, place, turn, ground)`; `ground` null makes it a loose thing.
- **Any mesh**: the component `Breakable` (material, durable, anchored). It keeps its own look until it breaks.
- **What happens to it**: `thing.Hit(point, way, kg, m/s)`, `Explosion.At(point, joules)` (a stick is `Explosion.Stick`; also `heave`, 0 sudden .. 1 slow like powder, and `smoke`), `thing.Take(part)`; falling things and thrown items tell it themselves.
- **Hooks for others**: `thing.Weaken(point, reach, share)` for fire and rot, `thing.Wind(newton per m2)`, `BreakWorld.Broke` (place, kg, material) for sound and dust, `BreakWorld.Flew` (place, speed, size of a fast piece), `Explosion.Happened`. Nobody calls the first two yet. Set `BreakWorld.standInFlash` false once a real blast is drawn.

## Tools, charges, trees (SmashLab)

- **Tools**: `Tool` is the `Item.origin` of a swung thing and says how sharp it is on wood and on stone (`BreakWorld.Sharp`). Meshes come from `ToolShape`. How hard it hits is the real swing (`ItemHit.mass`, `speed`).
- **Explosives**: `Explosive` assets in Config/Break/Explosives (sticks, heave, smoke, fuse, kg, model). `Dynamite.Lay(kind, ground, yaw, lit)` puts one there; `Explosive.Of(sticks)` makes one of any strength. All of them end in `Explosion.At`. A blast near a charge sets it off.
- **What stands between**: `Blast.Open(from, to, push, own)`: the share of the push that arrives, used for things, loose items, trees, other charges and the player.
- **The player**: `BlastPush` on the camera (push and shake can be switched off). `Blast.Wet` is the one place for water: set `Blast.Wet = p => GemsWater.DepthAt(p) > 0f`; who has the feet under water is left out.
- **Trees**: `BreakTrees` tells a `WoodWorld` what comes: blasts strike trunk and limbs and fell what is near enough, an axe fells after enough blows. `BreakTrees.Torn` is set to `WoodWorld.Blast` in SmashLab: a blast tears the trunk off.
- **What sets a charge off** (`Chain`, plain sums): sticks and crates within 2.0 / 3.9 / 8.4 m of 1 / 3 / 10 sticks, a powder keg within 3.6 / 6.3 / 11.6 m, in the order of their distance (`Chain.Delay`), two kegs never less than 0.06 s apart (`Chain.Wait`). What stands between counts. A keg also goes off from fire at it, an open flame (`Bottles.Flame`) and now and then from a hard hit; farther out (5 to 8 m from one stick) it tips over and sometimes rolls (`Chain.Tip`, `Chain.Aside`, `Chain.Shove`), or bursts (`PowderKeg.Burst`): staves and loose `Powder` that goes up in one flash. Only a charge with a `Dynamite` on it hears of all this: SmashTools gives one to every charge that lies about, other scenes call `Dynamite.On(body, false)`.
- Panes are asked up to 2 times `Explosion.Reach`, pots up to 1.5 times; everything else up to it.
- **Falling wood**: `BreakWood(woodWorld)`, `Step(dt)` once a frame after `WoodLink.Step` (that one empties `WoodWorld.things`). `WoodHits` finds where moving wood meets parts, how fast, and how many kg are in the blow: the stiff piece about its middle, but through a branch no more than it bears. The thing gets that as a blow; `BreakGraph.Through` says beforehand if the wood goes on, and it loses the speed that the cracks and the pushed pieces take. What holds is put into `WoodWorld.things`, so wood lies on it, and its weight counts (`BreakThing.leans`); when that breaks later, the wood falls on. Asleep while no tree moves, and only things near moving wood are looked at.

## Bottles

- `BottleBreak` sets itself as `Bottles.Smash` before the scene loads. The patterns (`BottlePattern`) are cut on a thread and made into meshes a few a frame as soon as there are bottles in the scene; in the frame of the hit the one for that height is turned to the true contact and let go. A bottle without speed (cracked by heat) only falls apart.
- The neck stays in one piece with the cloth; `BottleBlow.neck` is the place of its flame. Shards are bodies (at most `most`) that lie for `lies` seconds, the finest splinters and drops are only drawn.
- The wet mark is `Shaders/Break/BreakWet.shader`; set `BottleBreak.Marks = false` where the fuel draws its own. `BottleBreak.Full = false` throws empty ones. `BottleBreak.Burst` (place, m/s) is for the sound.
- A blast bursts whole bottles near it by its push alone (180 N s/m2; less behind a wall); inside the fireball their fuel catches.
- Charges: heat at the charge (`FireHeat.At(p, true)`) lights the fuse after a second or two in flames (`Dynamite.Heat`); below 8 kW/m2 never.
- A build must have BreakGlass and BreakWet in it (Always Included Shaders or a material): they are looked up by name.

## Material values (`BreakMaterial`, assets in Config/Break)

| value | what more of it does |
|---|---|
| pull, press, shear | needs more load before a crack opens; pull is the weak one in stone, brick, clay |
| lasts (durability) | a blow that is a little too weak wears it less: more such blows until it gives |
| toughness (the panel's brittleness, turned round) | cracks cost more energy: fewer pieces, more blows |
| stiffness | bends less, takes up less of a blow, breaks more suddenly |
| density | heavier: more load of its own, harder to throw |
| across the grain | below 1 it is wood: splits along x |
| crumbles | more and smaller pieces, rougher faces |
| cell | usual distance between places where it can part |

`durable` on a part multiplies strength and toughness of that one object. Values can be changed while playing (raise `version`).

## How it works

- `BreakPart`: the shape and its cells. `BreakPlate`: flat parts, beams and turned pots. `BreakBody`: any other shape, on a grid. Thin brittle sheets and compact stones have one cell; when they have had enough energy they go to sherds round the hit, or split by a rough crack.
- `BreakGraph`: cells joined by faces that carry pull, shear, bending and twist. A blow is a load at rest that stores the same energy; the worst faces open, the rest is worked out again until it holds. What no longer hangs together with the ground falls (`BreakChunk`). A blow that is held wears the faces above 40 % of their strength.
- Where it is hit: the place is kept in the thing's own axes, so it moves along while the sums run. A plate is cut finer round it (`BreakPlate.Refine`), the cells the push can shear out leave (`BreakGraph.Punch`), boulders get their crack through that very point along the easiest way (`BreakBody.Choose`), sherds are smallest there. The shader draws the crushed spot and cracks (`BreakThing.Paint`).
- In steps: `BreakGraph.Quick` does what happens at the hit, `Follow` one step of the rest each time while `more` is true; `Run` does it all at once. What sags 9 cm has lost its hold and parts at its joints (`Sagged`); what only lies on something lifts and lies down again (`Lift`, `Seat`).
- Every loose piece has a graph (`BreakGraph.Of`). `Breaks` is false for sherds and chips too small to go to pieces once more: nothing is asked of them.
- Push: a loose thing was pushed by the engine, its pieces share that and add nothing in sum; from a standing one they take at most half of the blow's.
- `BreakCuts`: panes and pots are cut beforehand on the lowest thread, each kind in about ten to twenty ways (up to 10 MB a kind); the one nearest to the blow is turned to it and moved the last centimetres, so that the cracks start where it was struck. Until they are ready, or where none fits, they are cut on the spot as before (12 - 30 ms). `BreakWorld.Waiting`: how many are still to come.
- A blast in front of a stone wall knocks out a hole about 0.9 m across for one stick (by the power 0.6 of the sticks); further off it cracks and weakens the stone and does not open it (`BreakGraph.Blow`, `Round`).
- A blast asks for 3 ms in its frame and 2 ms in the next ones (`BreakWorld.Spread`). A charge that it sets off stays where it lies until it goes off.
- `BreakWorld.Renew(build)`: what was there is seen until all of the new is ready, then the old goes and the new comes over some frames, at most 40 parts or 8 ms each; `spares` makes everything once more beforehand.
- Falling wood: `Through` and the sums of the graph can differ by a little: now and then a limb passes a beam that stays. Twigs under 1 cm are left out. Loose pieces do not lift a tree that lies on them.
- SmashLab puts back one part a frame (`Parts`). Trees are grown on a thread (`WoodStage.PlantSoon`) and take the old one's place when they are ready: about a second after the start, at once later. `BreakWorld.Sweep` takes away crumbs, dust, broken glass, wet marks, loose powder and the wind of blasts; `BreakWorld.Swept` tells whoever left smoke or flames.
- `FirstBlast`: compiles what a blast calls beforehand, 3 ms a frame, a second after the start, and lets every listener hear one tiny blast far below. `Explosion.First`: how long each part of the first real one took (before, each listener, between them, after, the words), how often memory was swept, and the frames round it, the four from the blast on with their three longest parts and the engine's five. `FirstBlast.Slow`: the frames over 50 ms of the first five seconds, the same way. `BlastClock.Of(name)`: one line that puts a method into both. `Explosion.Tell`: every blast says so in the log.
- Panes and pots go in the very step of the touch (`BreakWorld.Now`, 8 ms a frame, the rest some frames later): from the place and speed they had before it, and what struck them flies on with what the cracks left it.
- A part has as many convex colliders as it takes to leave its openings free (`BreakPlate.Hulls`, at most 20 standing, 8 flying).
- A part pulled out goes away towards the one who pulls; what stood on it goes down on that side first, slippery for 1.5 s, so that it does not stay hanging on its other supports. What a blast only lifts a hand's breadth lands on its feet again (`Seat`).
- A blast asks the nearest thing first, buildings before the loose things beside them.
- A boulder that will split shows its crack at once (`BreakGraph.soon`), the pieces follow when they are cut.
- `BreakFast` (Scripts/Fast, Burst): the equations. The factor of the whole building is kept and used to start from after faces have opened.
- `BreakWorld`: thread, slices, limits (`most`, `mostAtOnce`), crumbs. `BreakThing`: one building or piece.

- Metal: `BreakStuff.bends` > 0 and a `BreakWorld.Bend` that is set: every blow, landing or blast on such a part is handed over as a `BreakBend`; true means nothing cracks. `BreakPart.bent` is asked to move the points when a part's shape is made anew. The graph still counts the part as straight.

Not in it: water and wind loads by themselves, pieces that grow together again, saving.
