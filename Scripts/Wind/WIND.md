# Wind (Scripts/Wind)

One scene-wide `WindField` (found or made by `WindField.Ensure(settings)`), tuned by a `WindSettings` asset
(`Config/WindSettings.asset`, referenced from `GrassSettings.wind`). It works like Ghost of Tsushima's wind
(Bill Rockenbeck, GDC 2021 "Blowing from the West"): **Vector + Noise + Vorticles + Displacement**.

## The model (per frame, `Shaders/Compute/WindField.compute`)
1. **Vector.** `globalDirection x globalSpeed x strengthScale` (m/s).
2. **Noise.** A living pressure field: `p = fBm(xz / pressureScaleLarge + drift, t x evolve) + 0.5 fBm(xz / pressureScaleSmall + drift, ...)`.
   The drift is the global vector integrated over time (the pattern travels with the wind), and the time axis makes it change
   shape (`pressureEvolve`). The wind is World Domain's Buffer C formula (`Scripts/WorldDomain/WORLD_DOMAIN.md`):
   `v = -grad p x pressureGain + rot90(grad p) x coriolis`, then `v / (1 + |v|) x globalSpeed x strengthScale`.
   grad p is in noise units (per scale length), as World Domain's is in its own uv units. Two octaves = GoT's two gust scales.
3. **Vorticles.** Up to 256 invisible wind particles (`WindField.Vorticle`), summed by brute force into every texel:
   vortex (tangential, `u (1 - u^2)^2 x 3.5`), straight gust (along its direction, `(1 - u^2)^2`), outward blast (radial,
   the vortex profile); u = distance / radius, faded in and out over `min(life / 4, 1.5 s)`. A CPU spawner emits gusts
   (`gustSpawnPerSecond`, radius/strength ranges) `extent x 0.45` upwind of the target; gusts and vortices drift with the
   global vector, blasts stay put. Gameplay adds more with `AddVorticle`.
4. **Displacement (the grass spring).** An underdamped spring per texel of a second, finer texture (`interactResolution`
   over `interactExtent`): `a = -k (d - rest) - c v`, `k = (2 pi responseHz)^2`, `c = 2 responseDamping (2 pi responseHz)`
   (1.2 Hz, 0.35: a gust step overshoots by ~31 % and settles in about a second). The rest point is the sum of its sources
   (`InteractRest` in WindField.compute, look pass 1 Task 4): the **wind lean** of this frame's wind texture
   (`WindLeanPush`, below) + the **trample** outward around `target.position - up x eyeHeight` (`(1 - u)^2 x tramplePush`);
   Task 8 adds the GrassBender splats there. `AddImpulse` kicks the velocity once. A texel with no history (new at the edge
   as the camera moves, or the first frame) starts at its rest point. Substeps <= 1/120 s, dt clamped to 0.1 s.

Both textures are centred on the target and their origins snap to whole texels, so a fixed world point does not swim. The
interaction spring reads last frame's texture shifted by that whole-texel step (no resampling, no smear).

## Shader side (`Shaders/Compute/WindCommon.hlsl`)
| Global | Format / layout |
|---|---|
| `_WindTex`, `_WindTexPrev` | RGBAHalf: rg horizontal wind m/s (world x, z), b gust 0..1 (how far the wind runs above the global, in global speeds), a unused |
| `_WindInteract`, `_WindInteractPrev` | RGBAHalf: rg the grass spring's tip push (blade heights, world x, z: wind lean + trample, sprung), ba its velocity |
| `_WindOrigin`, `_WindOriginPrev` | xy world x/z of the wind texture's min corner, z texel (m), w extent (m); w = 0: no field, samples are 0 |
| `_WindInteractOrigin`, `...Prev` | the same for the interaction textures |
| `_WindGlobal` | xy global vector (m/s, x strengthScale), z globalSpeed, w wind time (s) |
| `_WindVorticles`, `_WindVorticleCount` | StructuredBuffer<WindVorticle> (48 bytes), 256 slots; dead when age >= life |
| `_WindGrass` | x leanMax (rad), y 1 / leanU0^2, z 1 / leanU0 |
| `_WindGrassBob`, `_WindGrassFlutter` | (bobHz, bobAmp, bobWindAmp, flutterHz), (flutterAmp, flutterGustAmp, flutterTwist, 0) |
| `_WindFine`, `_WindFinePrev` | x 1 / fineNoiseScale, y fineNoiseAmp, zw scroll offset (cells, wrapped by the 256-cell period) |

Helpers: `WindSample`, `WindSamplePrev` (xyz m/s, w gust), `WindInteractSample(Prev)` (xyz spring push, w its blend
weight), `WindLeanRad` / `WindLeanPush` (the lean mapping), `WindGrassLean` (direct lean of a sample), `WindGrassPush`
(the grass tip push: spring inside, direct past it), `WindFineNoise`, `WindVorticleVelocity`. The Prev variants are last
frame's textures (ping-pong), for the MotionVectors pass.

**Lean from the absolute speed** (research section 7): `lean = leanMax x (1 - exp(-U^2 / U0^2))` (65 deg, U0 8 m/s: 2 m/s
leans 0.07 rad, 4 m/s 0.26, 12 m/s 1.02), pushed as `tan(lean)` blade heights so an upright blade's chord turns by exactly
the lean in GrassControlPoints. Calm wind leaves the blades at their static scatter tilt (5-10 deg).

Edges: every wind sample fades over the last 8 texels of its texture (`WindEdgeFade`, world space) to the global vector
(no gust). The grass hands over from the spring to the direct lean of the wind sample over the spring texture's last 32
texels (8 m, `WIND_SPRING_BLEND_TEXELS`); at rest both are the same lean. Nothing clamps its edge texel outward.

Grass (`Grass.shader`): tip push = `WindGrassPush` + fine noise along the local wind (`fineNoiseAmp x noise x
saturate(U / U0)`, ~1.5 m cells scrolling at 3x the global wind), on p3 fully and p2 half; plus the sway: bob along the
facing (`bobHz` +-20 %, amplitude `bobAmp + bobWindAmp x saturate(U / U0)`, 0.25 rad root-to-tip lag: a whip) and flutter
along the side (`flutterHz` +-30 %, `flutterAmp + flutterGustAmp x gust`, with a twist of the facing x t^2). The
MotionVectors pass uses the Prev textures, `_WindFinePrev` and `_LastTimeParameters` for every term.

## Gust particles (`WindGustParticles`)
GoT shows its wind with what the gusts carry. `WindGustParticles` (GrassLab adds it; G toggles) keeps 4096 particles on the
GPU (`Shaders/Compute/WindParticles.compute`, 32-byte `WindParticle` in `WindParticleCommon.hlsl`):
- **CSSpawn:** a dead slot spawns within 40 m of the target, only where the gust channel is above 0.55 or inside a live
  vorticle's core. Kind 0 (70 %) = leaf or grass bit from near the ground, kind 1 = faint streak 0.4..3.5 m up.
- **CSUpdate:** velocity eases toward wind x 0.8..1.1 (per particle) with drag; leaves fall, are lifted by gusts
  (gust x 2.2 m/s) and flutter, and lie still on the ground unless a gust pushes them; streaks ride the wind and die on
  touchdown. Live particles are listed (leaves from the front of `_Alive`, streaks from the back) and counted into a
  Structured mirror of two IndirectDrawArgs, `Graphics.CopyBuffer`'d into the args buffer (D3D11 rule).
- **Draw** (`Shaders/WindParticle.shader`, `Materials/WindParticle.mat` via `WindSettings.particleMaterial`): one
  `RenderPrimitivesIndirect` per kind (one material each: leaves AlphaTest with depth/normals/motion/shadow passes,
  streaks Transparent). Leaves tumble about a seeded axis (rotation from seed and time) and lie flat at rest; streaks are
  velocity-stretched camera-facing quads, alpha 0.15, premultiplied half-additive.
- Ground height comes from `groundHeight` (GrassLab: `GroundHeight`) sampled on a 33^2 grid around the target.

## Knobs (`Config/WindSettings.asset`)
| Knob | Default | Effect |
|---|---|---|
| `globalDirection`, `globalSpeed` | (1, 0, 0.3), 4 m/s | the Vector layer |
| `leanMaxDeg`, `leanU0` | 65 deg, 8 m/s | grass lean from the absolute speed (first knobs if the field looks blown flat or dead) |
| `responseHz`, `responseDamping` | 1.2 Hz, 0.35 | the grass spring (wind lean + trample): overshoot and settle |
| `bobHz`, `bobAmp`, `bobWindAmp` | 2.2 Hz, 0.02, 0.06 | per-vertex bob (blade heights) |
| `flutterHz`, `flutterAmp`, `flutterGustAmp`, `flutterTwist` | 4.5 Hz, 0.015, 0.05, 4 rad/bh | flutter, strong in gusts |
| `fineNoiseScale`, `fineNoiseSpeed`, `fineNoiseAmp` | 1.5 m, 3x, 0.15 | per-blade fine noise in the grass shader |
| `resolution`, `extent` | 128, 160 m | wind texture (1.25 m texels) |
| `interactResolution`, `interactExtent` | 256, 64 m | trample / impulse texture (0.25 m texels) |
| `pressureScaleLarge/Small`, `pressureEvolve`, `pressureGain`, `coriolis` | 60 m, 12 m, 0.15, 0.4, 0.35 | the Noise layer |
| `gustSpawnPerSecond`, `gustRadius`, `gustStrength`, `seed` | 0.6, 6..18 m, 3..7 m/s, 1 | the CPU gust spawner |
| `tramplePush`, `maxDisplacement` | 1.5, 2.5 | trample rest push and the spring's largest push (blade heights) |
| `particleCompute`, `particleMaterial` | assets | gust particles (G in GrassLab); density = `attemptsPerSecond` on `WindGustParticles`, the 0.55 gust threshold is in WindParticles.compute |

Per-owner: `WindField.strengthScale`, `trampleRadius`, `eyeHeight`, `spawnGusts`, `target`.

## Local wind sources (API)
`WindField.Instance` (or `WindField.Ensure(settings)`):
- `int AddVorticle(WindField.Vorticle v)`: a vortex (`KindVortex`, axisOrDir.y sign = spin), straight gust (`KindGust`,
  axisOrDir = push direction) or outward blast (`KindBlast`) with pos, radius, strength (m/s), life and age. Returns the
  slot or -1 (full: 256 slots, or life <= 0). Not scaled by `strengthScale`. Use for a creature's wingbeat, an explosion,
  a passing vehicle: the same Vector + Noise + Vorticles sum as the global wind, so grass, particles and (later) trees all feel it.
- `void AddImpulse(Vector3 pos, float radius, Vector3 push)`: a one-off velocity kick (blade heights per second, `(1-u^2)^2`
  falloff) into the displacement spring; the grass overshoots and settles. Up to 64 per frame.
The global wind stays the one `WindSettings`; a second, moving local field is a later refactor if more than vorticles are needed.

## TODO
- `// TODO(world-domain):` replace globalDirection/globalSpeed with `WorldDomainSimulator.Wind` sampled at the target's map
  uv once World Domain is integrated (`WindField.Update`, `WindSettings`, `TerrainGrass.Awake` which still ignores `cfg.windDir`).
- `// TODO(world-domain):` local pressure from the World Domain pressure map instead of fBm (`WindField.compute`, `WindCommon.hlsl`).
- TODO(trees): tree and branch wind from the same field (GoT rigs plants with joints, separate trunk and branch controls,
  layered leaf ripple; HZD bends trunk by height, branch by distance to the trunk, leaf by distance to the branch). Our
  L-system plants (`LSkeleton`) can bake per-vertex branch level + pivot (Pivot Painter style) and sample `WindSample`
  in the plant shaders. See docs/grass-research/2026-12-21-grass-research.md, section "TODO (later): tree and branch wind".
- Gust look-ahead lift over terrain (GoT): skipped, GrassLab is flat enough; needs a ground height source.
- Planets: the field is horizontal in world x/z; a globe needs a tangent-frame version.
- Trample height: GrassLab fades the trample out over the first 0.75 m above standing height (jump, fly). TerrainGrass
  (player transform at the feet) does not yet.
- Gust particles on real terrain: `groundHeight` needs a terrain height source (TerrainGrass does not add the component yet).
- Particle minors: flutter phase jumps at `_time % 3600`, resting leaf y-bob, streaks are unfogged.
