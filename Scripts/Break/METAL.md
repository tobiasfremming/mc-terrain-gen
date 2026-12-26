# Metal that bends

Bars, posts, pipes and rods bend where the load is too high; sheets, barrels and pans take dents. Both stay. Between blows it is all rigid bodies and costs nothing.

- `MetalThing.Bar(...)` (along x; `fast` says where the ground or a frame holds it) and `MetalThing.Sheet(...)` with a shape from `MetalShapes`. `MetalStuff.WroughtIron`, `Steel`, `Copper`, `.Painted(colour)`.
- `thing.Hit(at, way, joules, radius, kg)`, `thing.Blast(from, push)`. `MetalWorld` hears `ItemHits.Happened` and `Explosion.Happened` itself; falling and thrown things tell it by their touch.
- Lab: `MetalCorner` puts itself beside the house of SmashLab (x 9, z -5). `MetalCorner.byItself = false` leaves it out.

## Which way was chosen

| way | for | against |
|---|---|---|
| finite elements, springs between points | right for any shape | too slow, unstable for stiff metal, needs steps all the time |
| dents only in the shader | cheapest | colliders and shadows do not follow, few dents |
| **mesh made finer at the hit and moved for good, on a thread** | dents add up, colliders follow, nothing to do between blows | the mesh grows a little with each new dent (at most 14000 points) |
| bars: a chain of hinged bodies | the engine does it | jitters, and it never stays bent by itself |
| **bars: a line of nodes, the most loaded one turns until the energy is used up** | keeps its length, right for held, fixed and loose bars | twisting is left out |

## How it works

- `MetalBar`: what holds the bar is looked up behind each node along the blow. Bending load from the two nearest holds, from a fixed foot, or in the air from its own weight. The part of the blow that only springs back is taken off first; metal hardens where it has bent, so the bend spreads. It stops when it lies on something. `Weigh` does the same for its own weight and what lies on it, a little each time.
- `MetalSkin.Dent`: depth from the energy, thickness and strength of the sheet, starting from the dent that is there. It goes no further than to what lies behind. `Finer` splits edges near the hit.
- **Blast** (`MetalSkin.Buckle`): a sheet bulges away from the charge, a barrel or pan is pushed in on the near side, with folds. The depth goes with push x size / (thickness x root of density x strength), as in blast tests of plates; the number in front is set for the game, not measured. A loose thing flies off too.
- **Tearing**: a dent or buckle that goes too deep opens as a star of cracks. The flaps bend along the blow and curl, one crumpled scrap comes off. At most three holes in a thing. A bar bent to and fro parts where it was bent most (`MetalThing.Lost`). The colliders do not know of holes.
- **Heat**: `MetalThing.Heat` asks `FireHeat.At` at up to nine places along a bar, one in each collider of a sheet, four times a second; far from fire only one place. It warms by thickness, `MetalWorld.hurry` (5) times as fast as it really would. Half the strength is left at `MetalStuff.half` (600 C iron, 380 C copper); above that it also creeps, so a bar sags under its own weight. It glows from about 520 C and gives no light of its own.
- **Iron parts of BREAK's buildings** (`MetalLink`, `BreakWorld.Bend`): with the first blow a part whose `BreakStuff.bends` is above 0 gets a `MetalThing` in its place. BREAK goes on as if it were straight; when BREAK drops the part, it falls as bent metal. `CastIron` (bends 0) cracks.

Lab: hold J in SmashLab to heat the place one looks at as a big fire would.

Not in it yet: twisting, saving, sheets sagging from heat (they only get softer), a bent beam carrying less in BREAK's sums, light from glowing metal.
