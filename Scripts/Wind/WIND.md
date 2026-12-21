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
4. **Displacement.** A damped spring per texel of a second, finer texture (`interactResolution` over `interactExtent`):
   `a = -springK (d - rest) - springDamping v`. The trample moves the rest point outward around
   `target.position - up x eyeHeight` (`(1 - u)^2 x tramplePush`); `AddImpulse` kicks the velocity once.

Both textures are centred on the target and their origins snap to whole texels, so a fixed world point does not swim. The
interaction spring reads last frame's texture shifted by that whole-texel step (no resampling, no smear).

## Shader side (`Shaders/Compute/WindCommon.hlsl`)
| Global | Format / layout |
|---|---|
| `_WindTex`, `_WindTexPrev` | RGBAHalf: rg horizontal wind m/s (world x, z), b gust 0..1 (how far the wind runs above the global, in global speeds), a unused |
| `_WindInteract`, `_WindInteractPrev` | RGBAHalf: rg displacement (blade heights, world x, z), ba its velocity |
| `_WindOrigin`, `_WindOriginPrev` | xy world x/z of the wind texture's min corner, z texel (m), w extent (m); w = 0: no field, samples are 0 |
| `_WindInteractOrigin`, `...Prev` | the same for the interaction textures |
| `_WindGlobal` | xy global vector (m/s, x strengthScale), z globalSpeed, w wind time (s) |
| `_WindVorticles`, `_WindVorticleCount` | StructuredBuffer<WindVorticle> (48 bytes), 256 slots; dead when age >= life |

Helpers: `WindSample`, `WindSamplePrev` (xyz m/s, w gust), `WindInteractSample(Prev)`, `WindGrassLean` (m/s -> blade
heights: / globalSpeed, HZD soft clamp `x (a + 1) / (x + a)`, a = 1.5), `WindVorticleVelocity`. The Prev variants are
last frame's textures (ping-pong), for the MotionVectors pass.

`_WindGrassLean` = WindSettings.grassLeanPerGlobal (0.4): blade-height lean per unit of global wind speed.

Edges: every sample fades over the last 8 texels of its texture (`WindEdgeFade`, world space): the wind to the global
vector (no gust), the interaction to 0. Nothing clamps its edge texel outward.

Grass (`Grass.shader`): tip push = `WindGrassLean(WindSample(root))` + the interaction displacement, on p3 fully and p2 half.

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

## TODO
- `// TODO(world-domain):` replace globalDirection/globalSpeed with `WorldDomainSimulator.Wind` sampled at the target's map
  uv once World Domain drives the world (`WindField.Update`).
- `// TODO(world-domain):` local pressure from the World Domain pressure map instead of fBm (`WindField.compute`).
- Gust look-ahead lift over terrain (GoT): skipped, GrassLab is flat enough; needs a ground height source.
- Trees: the same wind drives branch sway later (GoT uses it for trees too).
- Planets: the field is horizontal in world x/z; a globe needs a tangent-frame version.
- Trample height: GrassLab fades the trample out over the first 0.75 m above standing height (jump, fly). TerrainGrass
  (player transform at the feet) does not yet.
- Gust particles on real terrain: `groundHeight` needs a terrain height source (TerrainGrass does not add the component yet).
