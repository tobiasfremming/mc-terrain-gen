# Near fire: flames as a burning fluid

A fire is a `FireSite`: a heap of wood and stones that may change while it burns, or fixed burning shapes (a torch).
It owns a small 3D fluid in a box round the flames. `FlameLab` shows it (Marching Cubes / Labs / Build FlameLab).

| File | What |
|---|---|
| `FireFluid3D.cs`, `Shaders/Fire/FireFluid3D.compute` | the fluid: velocity on coarse cells, gas (fuel, heat, smoke) on cells half as wide |
| `FireRenderer.cs`, `Shaders/Fire/FireMarch.compute`, `FireComposite.shader` | marches the box and lays it over the picture |
| `FireWood.cs` | per piece of wood: heat, water, char, fuel, flame. Plain C#, ten times a second |
| `FireSite.cs` | puts them together: the box, how often it steps, wind and shelter, the lamp |
| `FireEye.cs`, `FireShelter.cs` | how far the eye opens to a fire at night; what stands to windward outside the box |
| `SmokeColumn.cs`, `FireSmoke.cs`, `FireSmokeDraw.cs`, `Resources/Fire/*` | the smoke above the box, sparks, far flames |
| `FireWind.cs` | the wind for smoke and sparks (`FireWind`), heat of all fires at a point (`FireHeat`) |
| `FlameLab.cs` | campfire, torch, log; day, dusk, night; sliders |

## Why it looks like this
* The gas carries a fuel value that falls while it burns. Light comes from a thin band of that value, and what lies between two samples of the march
  is summed beforehand in a table. So a sheet of flame can be thinner than a cell and still have a clean edge.
* The gas is read with a cubic filter (8 reads); with a linear one the grid shows as square corners.
* The finest detail is noise looked up at places the gas carries with it (two sets, 0.8 s each, blended). It stretches and turns with the flame.
* The marcher carries the gas on by the time since the last step, so the fluid may run at 30 Hz.
* No tone mapping of its own: it writes HDR light before the scene's own.

## Wind
Inflow = `WindField` at the fire (if the scene has one) + `FireSite.wind`, slower near the ground. Logs and stones are solid in the fluid, so shelter is
not a rule: a ring of stones takes the wind among the logs down, a gap lets most of it in. What stands further off (boulders, walls, a hillside; anything with a collider) is
found by 12 rays to windward twice a second (`FireShelter`) and takes its share off the inflow, by height. With the fluid wind on, the scene's wind already goes round things.
`FireSite.AtWood`: the fluid holds its speeds under `maxSpeed`, which flattens a strong wind among the logs; for the blow-out that is taken out again.
`FireWood.Holds(strength)`: the wind (as in the open) a fire stands. A lit twig about 3.5 m/s, a campfire about 11. In a ring it stands more.
Blown out, hot charred wood stays as embers; more air makes them glow, and in a lull they light the fire again.

A moderate wind fans a fire: brighter up to about 6 m/s, lower and longer. Only from 0.8 of the wind that puts it out are flames blown off the wood (`FireFluid3D.stress`, measured
at the wood, so a sheltered fire stays bright). A blown out torch (`shapes`) keeps an ember for 10 s and catches again when the wind drops (`FireSite.Ember`).

What wind does to the flames themselves is 0 in calm air (`fluid.stir`, `uneven`, `stretchCooling`, `blownOff`): whirls that go with the wind break them up;
the gas burns away unevenly, and faster where the flow shears, or all of it would go out at one distance, as if cut; stretched gas cools; part of the
burning patches is blown off. The carried detail fades where the flow has pulled its places too long (w of the places), or it shows as hatching.

## Light
`CSMeasure` sums what the flame sends out by the same band of light as the picture (calm campfire about 0.33 W/sr red, 14 m/s about 0.05: cooler, shorter flames).
A lamp of just that strength (0.1) lights nothing: a real flame is about a thousand times as bright as the ground near it, on the screen only a few times. So the lamp gets
`FireEye.Opens` times as much: 360 in the dark, half at a scene light of 0.05, about 10 beside the noon sun, a little more for small fires. `FireEye.sceneLight` >= 0 sets the
scene's light by hand: a cave by day needs that. Two lamps a fire: one in the flames (shadows, if `lampShadows`), one higher up, or both along a long flat fire.

## Smoke
The nearest fires (`FireRise.Most` 2, within `FireRise.Near` 45 m) have a second, coarser fluid over the flames' box: `FireRise.cs`, `Shaders/Fire/FireRise.hlsl` (kernels, in `FireFluid3D.compute`), drawn by
`Resources/Fire/FireRiseLook.hlsl`. 11 m long along the way the smoke goes, 4.5 m wide, smoke in 7 cm cells, 20 steps a second and carried on in between. It takes the lower box's speed, warmth and fading
smoke; what leaves at its end feeds the column. It fades in and out over 3 s. Hot wood without a flame smokes by itself (`FireWood.Fumes`), thick and white, and stops within about a minute.
A dry hot fire smokes little, a wet or half-lit one much; from some 300 kW on it is brown to dark (`SmokeColumn.Sooty`). Fires share a column by `SmokeColumn.Pull` (their power and distance, never the camera): one crown, one column. It is drawn smoothed (`Smooth`), so that no bend is tighter than the tube is wide. A column begins no wider than its power allows (`Widest`), above a crown rather than in it. `FireRise.Most = 0` leaves the column alone.

In the box the fluid's smoke; above it one of at most 12 columns. A column is up to 57 pieces along its path, moved on the CPU (40-80 us a step): hot air lifts it, layered air stops it, the wind
at each piece's own height bends it, so gusts travel along it. The pieces join to one bent tube, marched at half size with noise that belongs to the smoke. It starts just where the fluid's smoke
fades (`SmokeLeaves`, the same function in the gas step and in `CSMeasure`), with as much smoke as leaves there. Fires close together share a column. Far off: fewer steps and larger pieces, then none.
Kinds (`SmokeKind`): Dry thin blue-grey, Wet thick white, Dark. `FireSmoke.Feed(at, kW, size, kind, dt)` each frame for a fire that is no `FireSite`; `FireSparks.Burst(at, size, count)`.
Not in it: a shade on the ground, the whirls of the wind texture, the way round trees and walls.

## Large fires
From `FireBlast.PlumeFrom` 250 kW on, within `PlumeNear` 170 m, fires that stand close together share one fluid of the explosions' kind (`FirePlume.cs`, a part of `FireBlast`; kernels and picture are the same files). It is fed all the time.
At most `Plumes` 2 of the `Most` 3 fluids. An explosion that finds none free takes the furthest plume's, which fades in 0.3 to 0.5 s; the fires' columns are reckoned on all the while, unseen (`Col.hide`), and are there again at once.
It burns at up to 256 places (`Gather`): the clumps of burning trees (`TreeFire.Burn.clumps`), the burning logs and beams of a `FireSite`, or places strewn over the width of any other fire. The kernel `Burn` makes of them a field of small upright flames that follows softly (0.35 s), each flickering a little by its own number (from its place, so nothing jumps when others go out); gas comes out of that field in tongues with gaps between. In strong wind the gas goes in along the way it is carried in a step (`parts` in `CSBlastCorrect`): put in at once it stood in a row of equal puffs. There the gaps drift with the wind (`_BDrift`), and from 5 to 13 m/s (`Gale`) flames burn hotter at the wood and are torn off sooner. Rain weakens small flames (`Rained`). In still air all this is off.
The box is as wide as what burns with room around it (`WideOf`), up to 56 L; whirls and folds grow with it (`Plume.Grain`) and time runs slower (`Plume.Slow`). Air may come in through its sides. The smoke ends in billows within the box, and the far column takes over as wide and as dark (`FarWide`, `FarCovers`, `FarPale` in `FireSmoke`). A fire near by joins the strongest plume; the weaker one whose fires are taken goes at once, as do those over `Plumes`.
The box is `WideOf` m wide (one oak 25, three 44) and one and a half times as long. It lies along the way the smoke goes (`WayOf`): `_BAxis` are its own directions, all speeds and places stay the world's, so it may turn while it runs. An explosion has the world's axes.
All its sides are open (`_BOpen`), and the ground may cut through it: a map of heights from rays every 5 s, from which `Open` takes what is narrower than about 12 m (trunks, crowns, a house). Those are no walls to the smoke.
From 0.55 to 0.97 of its length the picture goes over into a wide faint column (`Fed.far`, `Beyond`). Everything is scaled to the box: a fire that grows gets a wider one in the same units, and `slow` takes the rates down.
One step a picture at most: about 25 a second near by, half as many beyond 25 L.
Beyond `TreeFireStage.flamesWithin` the clumps of burning trees show as small flames (`FirePlume.FarFlames`, the 64 largest, out to 400-500 m).

## Heat for others
`FireHeat.At(point, others)` W/m^2 from all fires, the hot air leaning with the wind. `FireHeat.Others`: what burns without a `FireSite`. `FireSite.flames` + `Changed()`: burning branches in a site's fluid.
`FireLog.heats, chars, lefts` at four places along a piece, `hotSide` where the heat comes from.

## Explosions
`FireBlast.At(point, joules, heave, smoke, dust colour, dusty)` draws one: flash, fireball, smoke, dust, the shock in the air and over the ground, a light, and smoke out of the hole. `FireBlast.Trail(at, speed, size, seconds)`
leaves smoke behind what flies off. `BlastLink.cs` calls both for `Explosion.At`, `GroundBreak.Flung` and `BreakWorld.Flew`, and switches BREAK's stand-in flash off.
The cloud is a fluid of its own (`Resources/Fire/Blast.compute`, picture `BlastLook.hlsl`) in the blast's own units: L = 2.6 m x (kg TNT)^(1/3), the fireball's radius (1 stick 1.5 m, 1000 sticks 15 m), and T = sqrt(L / g).
Always 48 x 72 x 48 cells (gas twice as fine), so a big one costs no more; it also needs fewer steps a second: two a picture for the first 0.3 T, then at most one.  The ground, walls and ceilings are looked up with 1024 rays, three times; under a roof with 1024 more upwards, every 1.5 s for as long as there is one: it is a patch with edges, and gone when it is gone.
A blast within 2.4 L and 4 T of another (0.25 to 1.7 times its size) goes off in that one's fluid as one more burst (`Join`, `CSBlastAdd`); so a chain of six costs one fluid. The box widens for it.
At most `Most` 3 fluids at once, none beyond `Far` 90 L: the others get flash, shock, the dust over their hole and a puff. When all are in use and a fuse is about to end (`FireBlast.Coming`, set in `BlastLink`), the oldest cloud
(over 6 T) fades in 0.5 s beforehand; a blast nobody saw coming waits up to 0.3 s for its fireball while the oldest fades.
Lamps near by light the cloud (`CSBlastLamps`, a texture of its own, `SmokeLamps.Choose`): the four strongest point and spot lights at the cloud, those close together as one, what is over added to the nearest direction, 7 steps of shadow each in the cloud's own smoke,
once a step of the fluid and not at all without lamps. Its own lamp is left out. No smoke gets more than `LampMost`. Columns get theirs a puff at a time on the processor (`Others`): one-sided, without shadow. Lightning is no Light: `SkyLightning.Flash` gives its light and place, `SmokeLamps.Flash` what smoke gets of it, anew every picture; its shadow in the cloud (`_BLit.w`, 7 steps) is made only while a stroke lasts, from its leader on. The list is what URP sees in the last picture.
The dust over the hole (`Boom.Cover`, pass 8) hides the ground from the first picture for 0.2 + 0.1 R s over 1.5 R, because the hole itself comes some frames later; R is the crater's radius from `GroundSize.Hole`. It is worked out, not marched.
All lamps together are held down by what they give at the eye (`_soft`). The march enters a dense skin by small steps; with even steps the skin shows dots.
`FireBlast.WarmUp` runs every kernel and pass once, one a frame, about a second after the start (`warmUp` switches it off). Fires between 1.1 and 3.5 L are blown out.
Under water only a glow, no fire, smoke or dust: `FireBlast.Depth` (metres under the surface at a point), or else `Blast.Wet`. Both are dry until someone sets them.
Its heat and the fires it leaves: below. Not in it: the ripple of grass.

## Fire on the ground
`FireGround.Spill(point, normal, way, litres, lit)` (joined to `Bottles.Spill`) pours fuel; `FireGround.Heat` (from `BlastLink`) is a blast: 0.6 to 4 s of heat within 2 L, not through walls, and small patches of burning litter round the crater.
`FuelFilm.cs` holds the rules, plain C#: places of 13 cm that run on to the next one, downhill first, while thicker than the ground holds (stone 0.8 mm, soil 1.5, sand 2; a wall a fifth), and burn about 0.05 mm/s; those at the rim faster. More fuel lies deeper.
Half a litre burns about 21 s on stone, 31 to 35 s on soil; 0.25 to 2 l 19 to 43 s in all; a patch of litter 8 to 14 s. Unlit it dries up in 4 (stone) to 9 minutes (soil); `Bottles.Flame`, any fire near it or a blast lights it. Patches need soil, no snow, and ground less than 0.45 wet. Rain from about 0.35 on puts flames out; `Blast.Wet` at once; `Douse` by hand.
All heat goes into `FireHeat.Others`. At most `MostPools` 14, 32 places each; `Boxes` 2 of them within `Within` 24 m have a fluid (as the trees' flames: `FireSite.flames`, Low), the rest the cheap flames of `FireSparks.hlsl` and one lamp. These have the fluid's mean colour (green 0.30, blue 0.05 of the red) and `FuelFilm.High`: 0.25 kW^0.4 m at most. A place on a wall gives the fluid a piece of wall behind it (`FireSite.walls`), or the wind would blow its flames into the wall.
Marks: `Resources/Fire/FuelMark.shader`, one box a pool, laid over the picture by depth through `GroundLayer`. They stay until their pool is needed, or the ground there is dug away.
`FireSite.relights`: a blown-out torch catches again whenever the wind falls under 0.7 x `holds` (4.9 m/s), however long it blew; the lab sets it while "the wood lasts for ever".
A pool's fluid begins with gas that does not burn yet. So `FireSite.flare` (0.8 s) burns it faster and hides nothing at first, and the cheap flames stay and shrink until then.
A blast lays the flames down: `FireSite` gives `FireWind.Blast` to the fluid as `push`, the cheap flames take it as wind.

## Drawing order, and what stays after Play
Dust on the ground (pass 9), smoke behind, fires, smoke before, ripple of the shock, sparks. Within the smoke of one side: first the fluids (explosions, plumes, smoke over camp fires; the furthest first) into a picture of their own with the depth at which each ray meets them; then all columns and trails.
A ray marches every piece it meets **at once** (`SmokeAll` in FireSmoke.hlsl): where columns pass through each other their smoke is added place by place, and the fluids' picture is met at its depth. So there is no order of pieces that could flip; never go back to blending piece over piece. `SmokeTiles` gives each square of 16 rays the pieces it may show, any order, 255 at most; a ray takes its 32 nearest. The nearest flames cut the ray in two (`s_fire`): what lies behind them is drawn before them.
Two fluids that overlap are still laid over each other whole, by their middles.
`FireBlast.ClearAll` takes away blasts, plumes, columns, sparks and fires on the ground; it hears `BreakWorld.Swept`. Camp fires burn on. For 3 s after it only camp fires and new blasts smoke (`Hushed`): trees are put back one by one and the last still burn.
Objects made in Play come from `FireRoot.New` (no DontSave; DontDestroyOnLoad), so they go when Play ends. Give a new one no `hideFlags`.
Smoke at a place where a blast's cloud stands is in that cloud: `FireBlast.Taken` (0..1) takes it from every column, trail and smoke fluid, both when it is made and when it is drawn. Columns end over 3.5 widths, never at a plane.
A cloud stands at least `kStays` (26 s) and thins by 0.10 a second after 13 T. A stick beside a keg goes under in the keg's fireball (`Swallow`); like charges share a fluid, and the shader fills the cold wall between them.
`FireBlast.Slow` (a string): pictures over 60 ms while warming or up to 3 s after a blast, with what was done just before.
`FireBlast.WarmUp` runs every kernel and pass once after the start of a scene, a thing a frame: the blast's, then the fluid's, the march, the fuel's mark. A new kernel or pass belongs in it. The scripts are compiled by `FirstBlast` (Scripts/Break): a new class of fire belongs in its list.

## A carried flame
`onGround = false`, wood none, `shapes` the burning part, `rate` 60. The box follows the transform by whole cells, the gas stays in the world, the source is swept between steps.
Small boxes are kept (0.7 x 1 x 0.7 m is a good size). `Changed()` after altering `shapes` at rest. `HeatAt(point)` in W/m^2; `FireWood.Part.heated` takes it.

## Savings (`FireCost`, each a switch in the lab's panel)
* Tiles: gas is computed only in tiles of 4 cells that gas can reach in this step, or that burn. The result is the same.
* Leap (off): the march leaps over tiles without gas. No gain on the software device; to be timed on the card.
* CalmBox: a narrower box below 1.2 m/s, wide again above 2; the new box takes the burning gas over (`FireFluid3D.TakeOver`), whole cells apart.
* HalfRays: at most one ray for 2 x 2 pixels. TwoFrames: the air half of a step runs half a step before the gas half.

## Knobs that matter
* `fluid.length` size of the flames; `fluid.burnRate` higher = shorter, quicker; `fluid.lift` how fast they climb; `fluid.tear` how much wind shortens them.
* `cover` share of the wood that burns. `look.thin`, `look.coolest/hottest`, `look.brightness` colour and glare.
* Cost: `quality`, `rate`, `middle`, `far`, `tooFar`, `FireRenderer.RayBudget`, `FireRise.Most`, `FireRise.Rate`, `FireSmokeDraw.RiseBudget`, `look.stride`, `look.smooth`, `fluid.pressurePasses`.

## Limits
48 burning pieces, 48 solids a fire; more are left out of the fluid. Orthographic cameras draw no fire. Two lamps a fire, without shadows unless asked (6 shadow maps for the one).
Heat shimmer is not built. Smoke is drawn before the flames when it lies behind the nearest fire, else after.

## Read
GPU Gems 3 ch. 30 (Crane, Llamas, Tariq); Fedkiw, Stam, Jensen 2001 (vorticity confinement); Nguyen, Fedkiw, Jensen 2002 (fire, expansion);
Selle et al. 2008 (MacCormack); Pirk et al. 2017 (wood combustion). Ideas only, no code taken.
