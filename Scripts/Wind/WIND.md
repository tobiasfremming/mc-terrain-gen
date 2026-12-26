# Wind (Scripts/Wind)

One scene-wide `WindField` (found or made by `WindField.Ensure(settings)`), tuned by a `WindSettings` asset
(`Config/WindSettings.asset`, referenced from `GrassSettings.wind`). It works like Ghost of Tsushima's wind
(Bill Rockenbeck, GDC 2021 "Blowing from the West"): **Vector + Noise + Gusts + Vorticles + Displacement**.

## The model (per frame, `Shaders/Compute/WindField.compute`)
1. **Vector.** `globalDirection x globalSpeed x strengthScale` (m/s). With a `WindSystem` in the scene (`Scripts/WindSystem/WIND_SYSTEM.md`)
   direction and speed come from the layered wind instead, per texel (`WindBase.hlsl`); the noise scales with that speed (at least 1 m/s)
   and its turbulence.
2. **Noise.** A living pressure field of three layers (look pass 1 Task 5, "more chaotic, like the old sum-of-sines"):
   `grad p = sum_i w_i grad fBm_i(xz / scale_i + drift_i, t x evolve x scroll_i)`, scales `pressureScaleLarge/Mid/Small`
   (60 / 24 / 10 m), weights `pressureWeights` (1, 0.6, 0.4). Each drift is the global vector x `pressureScroll_i`
   (1, 1.6, 2.4) integrated over time in doubles, so the small layers run faster than the wind and through the large one
   (interference); they also evolve faster (`pressureEvolve` x the same factor). The large layer is domain-warped by
   `pressureWarp` (0.3 noise units, through the central differences). Each layer is a 3-octave fBm whose sub-octaves finer
   than 2.5 wind texels are dropped (`WindField.PressureOctaves`; at 1.25 m texels the small layer keeps 10 m and 4.9 m).
   The wind is World Domain's Buffer C formula (`Scripts/WorldDomain/WORLD_DOMAIN.md`):
   `v = -grad p x pressureGain + rot90(grad p) x coriolis`, then `v / (1 + pressureSoftness |v|) x globalSpeed x
   strengthScale` (gain 1.0 and softness 0.5: higher contrast than World Domain's 0.4 and 1; the noise wind reaches up to 2x
   the global speed where the pressure is steep). grad p is in noise units (per scale length), as World Domain's is in its
   own uv units.
3. **Gusts** (GoT: the noise *magnitude* scrolled downwind, "on large fields you can see gusts blow through"). In the wind
   frame (along, across the global direction): `g = smoothstep(0.57 - gustBand / 2, 0.57 + gustBand / 2, 0.65 n1 + 0.35 n2 +
   gustCoverage - 0.5)`, n1 value noise with cells `gustScale` (25 m) across and `gustScale x gustStretch` (12.5 m) along,
   so the gusts are bands across the wind (walls that travel downwind), n2 the same 2.13x finer, both scrolled by the
   accumulated distance (integral of the global speed, doubles) and evolving slowly (`gustEvolve` 0.02: a gust lives
   longer than its 40 s crossing of the field). Two taps downwind (`gustTail` x the along cell, 10 m and 20 m) shape it:
   where the gust ahead is weaker this is the leading edge, which takes a band 0.35x as wide (a sharp front facing
   downwind); then `s += (1 - s) 0.85 g1`, `s += (1 - s) 0.6 g2` blends in the gust that has passed (a long tail, smooth,
   no max kinks). The wind (global + noise) is multiplied by `1 + gustStrength x g` (0.8: 4 m/s -> 7.2 m/s in a full gust,
   a ~36 deg lean). World-keyed: continuous across the texture's recentre. `WindField.GustAt(xz, GustNow)` is the CPU mirror
   (tests, gameplay). Measured on a JS copy of the mirror (one seed, 21.6k samples): g > 0.55 on ~17 % of the field,
   gust-free (g < 0.05) on ~59 %, mean g 0.20; at 4 m/s the local speed is 2.2 / 4.8 / 8.7 m/s (5 / 50 / 95 %), lean
   5 / 20 / 45 deg (the noise alone: 2.1 / 4.4 / 6.4 m/s).
4. **Vorticles.** Up to 256 invisible wind particles (`WindField.Vorticle`), summed by brute force into every texel:
   vortex (tangential, `u (1 - u^2)^2 x 3.5`), straight gust (along its direction, `(1 - u^2)^2`), outward blast (radial,
   the vortex profile); u = distance / radius, faded in and out over `min(life / 4, 1.5 s)`. A CPU spawner emits straight gusts
   (`vorticleSpawnPerSecond` 0.1/s, the gust layer carries the gusts; radius/strength ranges) `extent x 0.45` upwind of the target; gusts and vortices drift with the
   global vector, blasts stay put. Gameplay adds more with `AddVorticle`.
5. **Displacement (the grass spring).** An underdamped spring per texel of a second, finer texture (`interactResolution`
   over `interactExtent`): `a = -k (d - rest) - c v`, `k = (2 pi responseHz)^2`, `c = 2 responseDamping (2 pi responseHz)`
   (1.2 Hz, 0.35: a gust step overshoots by ~31 % and settles in about a second). The rest point is the sum of its sources
   (`InteractRest` in WindField.compute, look pass 1 Task 4): the **wind lean** of this frame's wind texture
   (`WindLeanPush`, below) + every **GrassBender**'s splat (`InteractBenderRest`: outward from its foot, `(1 - u)^2 x
   tramplePush x strength`, stretched into a motion trail; see "Grass benders" below). `AddImpulse` kicks the velocity once. A texel with no history (new at the edge
   as the camera moves, or the first frame) starts at its rest point. Substeps <= 1/120 s, dt clamped to 0.1 s.

Both textures are centred on the target and their origins snap to whole texels, so a fixed world point does not swim. The
interaction spring reads last frame's texture shifted by that whole-texel step (no resampling, no smear).

## Shader side (`Shaders/Compute/WindCommon.hlsl`)
| Global | Format / layout |
|---|---|
| `_WindTex`, `_WindTexPrev` | RGBAHalf: rg horizontal wind m/s (world x, z), b gust 0..1 (the gust layer g, or a vorticle's push in global speeds where larger), a unused |
| `_WindInteract`, `_WindInteractPrev` | RGBAHalf: rg the grass spring's tip push (blade heights, world x, z: wind lean + trample, sprung), ba its velocity |
| `_WindOrigin`, `_WindOriginPrev` | xy world x/z of the wind texture's min corner, z texel (m), w extent (m); w = 0: no field, samples are 0 |
| `_WindInteractOrigin`, `...Prev` | the same for the interaction textures |
| `_WindGlobal` | xy global vector (m/s, x strengthScale), z globalSpeed, w wind time (s) |
| `_WindVorticles`, `_WindVorticleCount` | StructuredBuffer<WindVorticle> (48 bytes), 256 slots; dead when age >= life |
| `_WindGrass` | x leanMax (rad), y 1 / leanU0^2, z 1 / leanU0 |
| `_WindGrassBob`, `_WindGrassFlutter` | (bobHz, bobAmp, bobWindAmp, flutterHz), (flutterAmp, flutterGustAmp, flutterTwist, 0) |
| `_WindFine`, `_WindFinePrev` | x 1 / fineNoiseScale, y fineNoiseAmp, zw scroll offset (cells, wrapped by the 256-cell period) |
| `_WindSwayTime` | x wind time mod 256 s (`WindField.SwayPeriod` = `GRASS_SWAY_PERIOD`), y last frame's (same wrap), zw 0 |

Helpers: `WindSample`, `WindSamplePrev` (xyz m/s, w gust), `WindInteractSample(Prev)` (xyz spring push, w its blend
weight), `WindLeanRad` / `WindLeanPush` (the lean mapping), `WindGrassLean` (direct lean of a sample), `WindGrassPush`
(the grass tip push: spring inside, direct past it), `WindFineNoise`, `WindVorticleVelocity`. The Prev variants are last
frame's textures (ping-pong), for the MotionVectors pass.

**Lean from the absolute speed** (research section 7): `lean = leanMax x (1 - exp(-U^2 / U0^2))` (65 deg, U0 8 m/s: 2 m/s
leans 0.07 rad, 4 m/s 0.25, 12 m/s 1.02), pushed as `tan(lean)` blade heights so an upright blade's chord turns by exactly
the lean in GrassControlPoints. Calm wind leaves the blades at their static scatter tilt (5-10 deg).

Edges: every wind sample fades over the last 8 texels of its texture (`WindEdgeFade`, world space) to the global vector
(no gust). The grass hands over from the spring to the direct lean of the wind sample over the spring texture's last 32
texels (8 m, `WIND_SPRING_BLEND_TEXELS`); at rest both are the same lean. Nothing clamps its edge texel outward.

Grass (`Grass.shader`): tip push = `WindGrassPush` + fine noise along the local wind (`fineNoiseAmp x noise x
(1 - exp(-U^2 / U0^2))`, the lean fraction: 0.06 at 2 m/s; ~1.5 m cells scrolling at 3x the global wind), on p3 fully and p2 half; plus the sway: bob along the
facing (`bobHz` +-20 %, amplitude `bobAmp + bobWindAmp x saturate(U / U0)`, 0.25 rad root-to-tip lag: a whip) and flutter
along the side (`flutterHz` +-30 %, `flutterAmp + flutterGustAmp x gust`, with a twist of the facing x t^2). The
sway clock is `_WindSwayTime` (the wind time wrapped by 256 s; every bob/flutter frequency is snapped to whole cycles
per 256 s, `GrassSwayHz`, so the wrap is seamless and the phase stays float-exact in long sessions). The MotionVectors
pass uses the Prev textures, `_WindFinePrev` and `_WindSwayTime.y` for every term.

## Gust particles (`WindGustParticles`)
GoT shows its wind with what the gusts carry. `WindGustParticles` (GrassLab and so WindLab add it; G toggles) keeps 4096 particles on the
GPU (`Shaders/Compute/WindParticles.compute`, 32-byte `WindParticle` in `WindParticleCommon.hlsl`). Slots 0..159 are ribbons, the rest leaves
and grass bits. Both ride `_WindTex`, so in Fluid mode they go round things and curl in swirls.
- **CSSpawn:** a dead slot spawns within 40 m of the target, only where the gust channel is above 0.55 (gusts, whirls) or inside a live
  vorticle's core, and never in still air (inside a rock). **Kicks:** a body faster than `kickSpeed.x` throws leaves up behind it, gust or
  not (`WindShapes.Movers`: everything moving in the fluid; Cheap mode: the grass benders only), less the higher it is
  (`WindShape.high`). At most 16 circles, the nearest to the target; a creature is up to three.
- **CSUpdate:** leaves ease toward the wind x 0.8..1.1, are lifted by gusts up to about 9 m, flutter, are drawn toward the middle of a whirl
  (`WhirlPull`; drag alone flings them out), and lie still on the ground unless a gust pushes them. Ribbons keep a height above the ground,
  follow its slope (up to 45 degrees), weave a little and write where they are into `_Trail`. Live particles are listed (leaves from the front of `_Alive`, ribbons from the back)
  and counted into a Structured mirror of two IndirectDrawArgs, `Graphics.CopyBuffer`'d into the args buffer (D3D11 rule).
- **Trails:** 24 past positions per ribbon in one ring that all ribbons step together (`ribbonSeconds` / 23, at most one step a frame). The
  fade is computed from the age, not the index, so the tail does not jump when the ring steps.
- **Draw** (`Shaders/WindParticle.shader`, `Materials/WindParticle.mat` via `WindSettings.particleMaterial`): one
  `RenderPrimitivesIndirect` per kind (one material each: leaves AlphaTest with depth/normals/motion/shadow passes,
  ribbons Transparent). Leaves tumble about a seeded axis (rotation from seed and time) and lie flat at rest; ribbons are
  camera-facing strips, `_StreakAlpha` 0.3, premultiplied half-additive.
- **Cost** in the Editor (2026-12-22, WindLab, 952 x 614): about 0.25 ms a frame, of which 0.1 ms simulation.
- Ground height comes from `groundHeight` (GrassLab: `GroundHeight`) sampled on a 33^2 grid around the target, again when the target
  changes cell. If the ground itself changes, call `Dispose()`: the next step starts afresh (WindLab's L).

## Knobs (`Config/WindSettings.asset`)
| Knob | Default | Effect |
|---|---|---|
| `globalDirection`, `globalSpeed` | (1, 0, 0.3), 4 m/s | the Vector layer (the base; local speed varies with noise and gusts) |
| `leanMaxDeg`, `leanU0` | 65 deg, 8 m/s | grass lean from the absolute speed (first knobs if the field looks blown flat or dead) |
| `responseHz`, `responseDamping` | 1.2 Hz, 0.35 | the grass spring (wind lean + trample): overshoot and settle |
| `bobHz`, `bobAmp`, `bobWindAmp` | 2.2 Hz, 0.02, 0.06 | per-vertex bob (blade heights) |
| `flutterHz`, `flutterAmp`, `flutterGustAmp`, `flutterTwist` | 4.5 Hz, 0.015, 0.05, 4 rad/bh | flutter, strong in gusts |
| `fineNoiseScale`, `fineNoiseSpeed`, `fineNoiseAmp` | 1.5 m, 3x, 0.15 | per-blade fine noise in the grass shader |
| `resolution`, `extent` | 128, 160 m | wind texture (1.25 m texels) |
| `interactResolution`, `interactExtent` | 256, 64 m | trample / impulse texture (0.25 m texels) |
| `pressureScaleLarge/Mid/Small`, `pressureWeights`, `pressureScroll` | 60 / 24 / 10 m, (1, 0.6, 0.4), (1, 1.6, 2.4) | the Noise layers |
| `pressureWarp`, `pressureEvolve`, `pressureGain`, `coriolis`, `pressureSoftness` | 0.3, 0.15, 1.0, 0.35, 0.5 | warp, change, contrast, turn, normaliser |
| `gustStrength`, `gustCoverage`, `gustBand`, `gustScale`, `gustStretch`, `gustTail`, `gustEvolve` | 0.8, 0.36, 0.2, 25 m, 0.5, 0.8, 0.02 | the Gust layer (coverage +-0.01 moves the g > 0.55 share by ~2.5 points) |
| `vorticleSpawnPerSecond`, `vorticleRadius`, `vorticleStrength`, `seed` | 0.1, 6..18 m, 3..7 m/s, 1 | the CPU vorticle spawner |
| `tramplePush`, `maxDisplacement` | 1.5, 2.5 | a bender's rest push at its centre (x its `strength`) and the spring's largest push (blade heights) |
| `benderTrailSeconds`, `benderTrailMaxRadii`, `benderTrailTaper` | 0.25 s, 2, 0.5 | a moving bender's trail: length (velocity x s), cap in radii, push share at its end |
| `benderSpeedBoost`, `benderSpeedRef`, `benderDrag` | 0.5, 4 m/s, 0.4 | extra push and combing along a bender's motion at speed |
| `particleCompute`, `particleMaterial` | assets | gust particles (G in GrassLab) |
| on `WindGustParticles`: `attemptsPerSecond`, `ribbonAttemptsPerSecond` | 1500, 300 | density of the leaves, of the ribbons |
| `gustThreshold` | 0.55 | where both spawn (~17 % of the field, the fronts and their near tails) |
| `kicksPerSecond`, `kickSpeed` | 90, 2..6 m/s | leaves a fast body kicks up, and from which speed to which |
| `ribbonSeconds` | 1.4 s | how far back a ribbon reaches |

Per-owner: `WindField.strengthScale`, `eyeHeight` (target height above the ground: where spawned gusts start), `spawnGusts`,
`target`. Per bender: `GrassBender.radius`, `strength`, `footOffset`, `heightAboveGroundFade`, `groundMask`.

## Local wind sources (API)
`WindField.Instance` (or `WindField.Ensure(settings)`):
- `int AddVorticle(WindField.Vorticle v)`: a vortex (`KindVortex`, axisOrDir.y sign = spin), straight gust (`KindGust`,
  axisOrDir = push direction) or outward blast (`KindBlast`) with pos, radius, strength (m/s), life and age. Returns the
  slot or -1 (full: 256 slots, or life <= 0). Not scaled by `strengthScale`. Use for a creature's wingbeat, an explosion,
  a passing vehicle: the same Vector + Noise + Vorticles sum as the global wind, so grass, particles and (later) trees all feel it.
- `void AddImpulse(Vector3 pos, float radius, Vector3 push)`: a one-off velocity kick (blade heights per second, `(1-u^2)^2`
  falloff) into the displacement spring; the grass overshoots and settles. Up to 64 per frame.
The global wind stays the one `WindSettings`; a second, moving local field is a later refactor if more than vorticles are needed.

## Explosions (`BlastWind.cs`)

`BlastWind.At(point, time)` is the wind of all blasts there, m/s (time: `Time.time`); `At(point, since, time)` the mean over a frame. Add it to a CPU wind. Every `Explosion.Happened` adds a wave by itself.
A front runs out at 340 m/s with the wind of a real blast of that energy (3 sticks: 23 m/s at 12 m, 8 at 30), blows for `Length`, then sucks back; in all the air goes nowhere. Real ones last a few ms: `Longer` (110) draws them out. `Strength` 1 is real.
In the texture it is eight blast vorticles in one another, written anew each frame (`WindField.Blasts`), at most 45 m/s: no shader knows of it, and grass, bushes, flames, snow, sand and particles get it with the wind they read. The last ten blasts at most.

## Grass benders (`GrassBender`, look pass 1 Task 8)
GoT tramples grass around every character, not only the hero. Anything that should push grass gets a `GrassBender`:
- **Registry.** Enabled benders sit in a static list (`GrassBender.Active`, OnEnable / OnDisable; ExecuteAlways so edit mode
  and domain reloads follow the same lifecycle). Never cleared: the project enters play mode with no domain and no scene
  reload, so scene benders registered in edit mode get no second OnEnable; SubsystemRegistration only prunes destroyed ones.
  A bender may enable before any WindField exists or while it is disposed: the field reads the list on each `Step`.
  `GrassBender.Gather` drops destroyed entries and skips disabled ones, so nothing stale is uploaded.
- **Upload.** Each `Step` gathers up to `WindField.MaxBenders` (64) whose splat reaches the spring texture, nearest the
  target first, into `_Benders` (StructuredBuffer<float4>, 2 per bender: (foot x, foot z, radius, push), (trail x,
  trail z, drag x, drag z)); `WindField.BenderCount` is how many went up.
- **Splat** (`InteractBenderRest`, WindField.compute): push outward from the nearest point of a segment from the foot back
  along its path (trail = -velocity x `benderTrailSeconds`, at most `benderTrailMaxRadii` 2 radii), `(1 - u)^2` over `radius`,
  tapering to `benderTrailTaper` 0.5 at the trail's end, x `tramplePush x strength x (1 + benderSpeedBoost x saturate(speed / benderSpeedRef))`, plus
  `benderDrag x saturate(speed / benderSpeedRef)` of it along the motion (blades combed the way it moves). The spring's
  1.2 Hz lag adds the rest of the trail: grass a bender has left springs back up behind it. Benders add; the spring clamps
  the total at `maxDisplacement`. Velocity: smoothed position delta per Step (80 ms), > 40 m/s is a teleport (0), a
  skipped frame (no field stepping) restarts it.
- **Height fade.** The push fades out over `heightAboveGroundFade` (0.75 m) of the foot (`transform.position - up x
  footOffset`) above the ground: `groundHeight` when the owner supplies one (GrassLab), otherwise a raycast down
  (`groundMask`, nearest hit, the bender's own colliders skipped, triggers ignored): first over the fade band; a miss
  there with ground further down (50 m) = airborne, no push; no ground below at all (no colliders) = on the ground.
- **Who has one.** GrassLab: the camera rig (`footOffset` = eye height, radius = `GrassSettings.trampleRadius`, the old fly
  fade kept by the height fade) and B's three rolling test spheres. TerrainGrass: the viewer (its own bender if it has
  one, otherwise one it makes with radius `GrassSettings.trampleRadius` and `footOffset` from its body like
  FootprintEmitter: CharacterController `(height / 2 - center.y) x lossyScale.y` (PlayerBootstrap: 1 m), else the
  Collider's bounds bottom; a bare Camera viewer tramples under itself with no height fade, as before).
- **A creature** (not wired yet; the Creature module is untouched): add a `GrassBender` to the creature root (or one per
  foot / body segment for a big animal: each is one of the 64), `footOffset` = root height above its feet, radius about
  the body's half-width, `strength` ~1 (a heavy animal 1.5). The creature's colliders are skipped by its own raycast.
  Benders are cheap (one raycast each per frame, two when airborne; one loop iteration per spring texel); past 64 near
  the camera the far ones are dropped.
- **Known limit: world up.** The foot offset, the height fade and the raycast all use world up, and the splat is in world
  x/z: on a planet (radial up) a bender far from the pole fades wrongly and its splat skews. Needs the tangent-frame
  version together with the field itself.

## Storms (`WindStorm.cs`, `WindDevils.cs`, `Shaders/Compute/WindDevils.hlsl`)

Only with a `WindSystem` in the scene. `WindStorm.Of` reads thunder, rain, snow and the sandstorm at 9 x 9 points of the 4 km square, or what was set by hand in the sky (eased
over 5 s). `WindSystem.Amplify` raises the grass's wind toward the storm's mean (`WindSettings.storm`: rain 10, snow 15, thunder 16, sand 22 m/s near the ground), never below what
blows already. Light rain (to 0.4) and a quiet snowfall (to 0.35) are no storm. `share` is 0 then, and every pixel is what it was without this code.

- **The real wind stays the real wind.** `WindSystem.Sample` is not raised: weather, snow drifts, clouds and dust go by it, so a storm cannot feed itself.
  `WindSystem.StormWindAt(pos)` gives the raised one, for what is only seen.
- **Gusts** (`CSWind`, `_Storm`): squalls and lulls lie further apart, the wind swings with them, a soft ceiling holds the peaks. The pattern travels at 12 m/s at most
  (`WindStorm.Run`), or grass and trees only shake.
- A **snowstorm of the sandstorm's kind** (`SkyDust.Blizzard`) blows as a sandstorm: all that is said here of sandstorms holds for it. The snow that falls in it drives as hard.
- **Fluid mode** in a sandstorm: more, larger and faster eddies, stronger swirl, whirls let go in turn behind the six nearest trees and stones (`WindFluid.Shed`), and
  `FluidSettings.maxSpeed`, which also throws out anything broken. Other storms get 40 % of it.
- **Dust devils**: up to 8, exact numbers in `_WindDevils`, so grass, fluid and sand agree. `_WindTex` has their sideways wind; for the air use `WindSample + WindDevilExtra`.
- `fluidInSandstorm` (off): a Cheap scene gets the fluid while a sandstorm stands.
- `WindStorm.Clear` zeroes the globals on every script reload: they outlive scripts.

## TODO
- TODO(trees): tree and branch wind from the same field (GoT rigs plants with joints, separate trunk and branch controls,
  layered leaf ripple; HZD bends trunk by height, branch by distance to the trunk, leaf by distance to the branch). Our
  L-system plants (`LSkeleton`) can bake per-vertex branch level + pivot (Pivot Painter style) and sample `WindSample`
  in the plant shaders. See docs/grass-research/2026-12-21-grass-research.md, section "TODO (later): tree and branch wind".
- Gust look-ahead lift over terrain (GoT): skipped, GrassLab is flat enough; needs a ground height source.
- Gust layer frame: the stretch is in the global direction's frame about the world origin, so changing `globalDirection`
  rotates the whole pattern (a jump far from the origin). Fine while the direction is a constant; a World Domain wind that
  turns needs the frame accumulated (or the stretch dropped) first.
- Planets: the field is horizontal in world x/z; a globe needs a tangent-frame version.
- Bender ground on planets: the height fade and the splat are world-y / world-xz; a globe needs the tangent-frame version too.
- Gust particles on real terrain: `groundHeight` needs a terrain height source (TerrainGrass does not add the component yet).
- Particle minors: flutter phase jumps at `_time % 3600`, resting leaf y-bob, ribbons are unfogged.

## Fluid mode

`WindSettings.mode` / `WindField.mode`: **Cheap** (everything above) or **Fluid**: the same wind, taken round trees, rocks, banks and bodies by
`FluidSim2D` (`Scripts/Fluid/FLUID.md`). Default Cheap; WindLab runs Fluid (V switches). Design:
`docs/superpowers/specs/2026-12-22-fluid-wind-design.md`. Knobs: `WindSettings.fluid`.

`CSWind` writes to `_drive` instead of `_WindTex`; `WindFluid` steps the fluid over the same 160 m square (256^2) and writes drive + fluid to
`_WindTex`, so grass, shrubs and particles need no change. The fluid is **only the difference** things make. Never simulate the whole wind with
it: gust fronts are air piling up, which the pressure step removes.

Things in the air (`WindShapes`, circles): every `GrassBender`, every spine creature of the `CreatureWorld` (three circles; a wingbeat near the
ground is a blast vorticle), and whoever calls `WindShapes.Add` (`IWindShapes`; WindLab's trees and rocks). Not yet: `PlantScatter`'s trees, the
octopus. The ground is read every 2.5 m from `WindField.ground` or the WindSystem.

Swirls: `WindFluidSettings.swirl` is FluidLab's swirls slider (vorticity confinement): it strengthens swirls that are there. Open ground has
none, so eddies (`eddies`, `eddyRadius`, `eddySpin`) are spun up in the fluid at random
places and left to it: they drift, stretch, merge and die within `wakeSeconds`. Where the wind turns more than it shears, the gust channel rises, so
blades flutter and gust particles spawn and lift there.

Cost of the whole wind step in the Editor, CPU + GPU, 80 shapes: Cheap 0.2 ms, Fluid 0.75 ms (2026-12-22). CPU callers (`WindSystem.Sample`) do not see the fluid.
