# GPU grass (Scripts/Grass, Ghost of Tsushima style)

Entry points: `GrassSystem` (pool, compute, indirect draws), `GrassLab` (test scene, `Assets/Scenes/GrassLab.unity`),
`TerrainGrass` (the world). Settings: `Config/GrassSettings.asset` (`GrassSettings`), wind: `Scripts/Wind/WIND.md`.

## Pipeline
1. **Scatter** (`CSScatter`, once per chunk mesh; `Shaders/Compute/GrassScatter.compute`): one thread per triangle, blade count
   from area x biome density x slope.
2. **Clumps** (`GrassClumpAt` in `GrassCommon.hlsl`, mirror `GrassClumpCpu`): a 3x3 Voronoi grid in world space (`clumpCellSize`),
   its lookup domain-warped by a low-frequency value noise (`clumpWarp` 0.35 cell) so borders wander; it also returns F2-F1
   (`gap`, 0 on a border). Blades share the clump's height scale (feathered to the neighbour's across the border band), bend
   and colour variant; facing is mostly random (`clumpFacingStrength` 0.25). Blades shorten toward the border
   (`clumpEdgeHeight` 0.55 over half a cell of gap). Roots are pulled toward the centre only a little: `clumpPull` x a cubed
   per-clump hash x smoothstep(0, 0.35 cell, gap), so density on a border is never a zero line. The static tilt has its own
   azimuth: random, turned away from the clump centre by `clumpAwayStrength` 0.5, plus `slopeBend` x sin(slope) downhill;
   magnitude sin = `lean` x tilt01 (mean ~8 deg at lean 0.35).
   The tileable `Textures/Grass/GrassMap.png` (R height 0.6..1.4, G dryness) stands in for GoT's painted maps
   (TODO(world-domain): replace by World Domain / biome maps). The clump height feather is a gap-weighted mean over all
   3x3 neighbours (weight 1 - smoothstep(0, 0.35 cell, d_i - F1)), so three-clump corners have no straight step.
2b. **Grass types** (GoT type map; `GrassSettings.types`, max 8; mirror `GrassTypeCpu`): `Textures/Grass/GrassTypeMap.png`
   (`typeMap`, `typeMapTile` 64 m) holds RGBA weights of types 0..3 (soft blobs). CSScatter loads the 4 texels around the
   unpulled root, blends them bilinearly and picks one type by the blade hash, weighted by weight x the type's `density`,
   so borders dither blade by blade. The type id goes in the record's type byte. Each type scales height, width, static
   tilt, bend, the dry-tip amount (`tipYellow`, added) and the clump cell (`clumpCellScale`); its density multiplies the
   triangle's blade count (map-weighted mean at the centroid, on top of the biome density). Asset: 0 meadow, 1 short dry
   (height 0.55, tipYellow +0.3, density 1.2). Types 4..7 have no map channel yet. TODO(flora): flowers / wheat / pampas
   reuse the type id.
3. **Record**: 32-byte `Blade` (root, oct up, facing 9 / tilt azimuth 7 / tilt sin 8 / bend 8, height/width/side curve,
   hash + type + AO, RGB565 base and tip). Exact packing: `GrassCommon.hlsl`.
4. **CSCull** (every frame, over visible slots): far thinning (keep 1/W, W up to 4, merged with the pixel floor; hash-stable so
   it never pops), frustum, Hi-Z occlusion against last frame's depth (`GrassHiZFeature` on PC_Renderer, `GrassHiZ.compute`),
   then the LOD bin: 7-segment (15 vertices) within `highLodDistance`, else 3-segment (7 vertices); blades under
   `shortBladeHeight` near the camera draw as two 3-segment blades. Culled by the occlusion pass are counted for the stats.
   **Shadow casters** (look pass 1 Task 7) go in a third list/bin first, before the camera tests: blades within
   `shadowDistance` (25 m; each blade's cutoff dithered over `shadowFadeBand`) whose bound, swept along the sun's forward
   by pad / sin(elevation), still touches the camera frustum. No camera frustum, no Hi-Z: off-screen and hidden blades still
   throw their shadows into view. The CPU slot test does the same with a swept AABB (`ShadowSlotVisible`); slots carry
   main/shadow flags in `_VisibleSlots.z`. That bin is one extra `ShadowsOnly` draw (3 segments, no morph, short blades as
   twins like bin 1); the two LOD draws cast nothing.
5. **Vertex shader** (`Grass.shader`, `GrassBlade.hlsl`): rows are biased toward the tip (`t = 1 - (1 - row/segs)^vertexTipBias`, 1.6;
   both LODs, so the 7 -> 3 morph targets the low blade's edges at the same mapping; vertex counts unchanged). Cubic Bezier from the record (lean, bend arch, side curve), tip pushed
   by the WindField's grass spring (absolute-speed lean + trample, `WindGrassPush`) + fine noise, plus a 2.2 Hz whip bob and a 4.5 Hz flutter (WIND.md; clock `_WindSwayTime`, wrapped at 256 s with frequencies snapped to 1/256 Hz); rounded normal, glancing-angle
   widen, pixel floor, the 7 -> 3 segment morph over `morphRange` and the fade-out height shrink before `fadeEnd`.
6. **Shading** (Forward pass): base -> tip colour (yellowing, `_TipYellow`), world colour map (`GrassColor.png`, `_ColorTile`),
   vein and gloss strips across the width, translucency, root AO, far flatten to the mean colour. Specular (GoT "very
   glossy", look pass 1 Task 6): GGX x Schlick Fresnel (F0 0.045), smoothness = the gloss strip (0.85 vein .. 0.55 edges)
   x lerp(0.75, 1.1, t) toward the tip, on a spec normal leaned toward the terrain/clump up by `_SpecNormalUp` 0.45 so
   upright blades catch the sun (diffuse keeps the blade normal); far, spec only drops 30 % by `fadeEnd` (the sheen
   stays). Bent blades in gusts show glossy streaks: that is how gust fronts read. Beyond `shadowDistance` the sun is
   dimmed toward the root by `shadowFakeStrength` x (1 - t) (faded in over the cutoff band), standing in for the
   self-shadow the near field casts. ShadowCaster: the normal flipped to face the light (URP's normal bias then pushes
   away from it) + `shadowDepthOffset` along the light.
7. **Far ground**: `GrassFarColor.hlsl` is shared by the blades' far flatten and the ground (`GrassLabGround.shader`), so
   the blades dissolve into the painted ground. TODO(sandterrain): call it from SandTerrain.shader later (7 min compile).
   **Near ground follows the grass** (grass ground pass Task 1): `GrassGroundCoverage` (`GrassCommon.hlsl`, mirror
   `GrassClumpCpu.GroundCoverage`) is the expected blade cover from the same clump field: the root pull's density
   1 / det(J) (soft bald rings inside the pull band, denser cores), x the type density, x the outskirts height scale; one
   3x3 clump lookup at the dominant type's cell. `GrassSystem.PublishGroundGlobals` publishes the scatter's vectors and type
   map as `_GrassGround*` globals (GrassLab: with every scatter).
   **Baked coverage + texture layers** (straws/thatch/ground pass Task 3; replaced the procedural litter / pebbles / moss):
   - `GrassCoverageBake` (`Shaders/Compute/GrassCoverageBake.compute`, `GrassSettings.groundCoverageBake`) bakes
     `GrassGroundCoverage` at texel centres into an R8 texture over the lab field (0.1 m texels, `GrassLab.coverageTexel`;
     144 m = 1440^2 = 2 MB, sides capped at 2048) after every main scatter; globals `_GrassCoverageTex` / `_GrassCoverageRect`
     (xy min corner, zw 1 / size; zero = none, coverage 1). Kernel params come from `GrassSystem.BindGroundCoverage`.
   - `GrassLabGround.shader` samples it once (bilinear, 1 outside the rect) and mixes CC0 texture sets (`Textures/Ground`,
     SOURCES.md): dense cover = flattened dry grass (`_DryGrassMix`) + dark soil, darkened x `_UnderDarken`; bald = soil;
     cracked mud (tinted warm, `_MudTint`) in macro patches (`_MudScale` 5 m, `_MudAmount`) where cover is low-to-medium;
     optional moss (opt-in, `_MossAmount` 0) in dense hollows below `_MossMaxHeight`. At most 3 layers (smallest weight
     subtracted); dry grass vs dark soil and the mud patches are sharp masks, so most pixels read one layer. Height blend
     (score = w x (1 + height x contrast), survivors x w again), anti-tiling by hashed rotation/offset variants picked by a ~4 m
     noise (neighbouring variants blend over a narrow band: mostly one tap), low-frequency tint, whiteout normals, GGX with
     the masks' roughness and AO. DepthNormals writes the geometric normal unless the material toggle
     `_GROUND_DEPTHNORMALS_TEXTURED` is on (dominant layer, one tap). Zero-weight layers and taps are skipped by branch;
     beyond fadeEnd nothing is sampled. Null slots: grey / bump / white.
   - The analytic `GrassGroundCoverage` jumps where the second-nearest clump point switches inside the pull band; the bake
     softens those jumps over one texel (`Ground_BakedCoverageMatchesAnalytic` checks the continuous parts).

8. **Thatch layer** (grass ground pass Task 2): a second `GrassSystem` (`GrassSettings.underLayer` -> `Config/GrassThatchSettings.asset`):
   short (0.12 m), floppy, dense (`densityScale` 2.5 = 150/m^2 in the lab) under-grass that fills the gaps between the main
   clumps. Same `Grass.mat` and shader; everything per layer (pool, args, distances, LOD, shadows, MaterialPropertyBlock) lives
   on the instance, so the two share no buffers. Settings (Layer header): `layerTint` (0.80, 0.64, 0.42, x the biome colour),
   `layerWindScale` 0.4, `layerSpecScale` 0.45, `layerSeed` 1 (shifts the clump lookup so its roots never sit on the main
   blades; the main stays 0), `baldDensityBoost` 0.6. It fades earlier than the main layer (`thinStart` 10, `fadeEnd` 18 vs
   24 / 70), every blade is one 3-segment blade (`highLodDistance` 0, `shortBladeHeight` 0), no shadow casting, receives shadows.
   - **Bald boost:** the main system is `coverageSource`; the scatter reads the main clump field (`_GrassMain*`) and multiplies
     the density by `1 + baldDensityBoost x (1 - GrassGroundCoverage)` (mean over the triangle's corners and centroid), then
     rejection-samples each blade (up to 4 tries) toward the bald parts. A main layer (boost 0) scatters bit for bit as before.
   - **Wind / trample rule:** per draw `_GrassLayer` (x wind scale, y spec scale) and `_GrassLayerTint`. Only the steady wind
     lean, bob, flutter and fine noise scale with `layerWindScale`; the spring's deviation from rest (trample, gust overshoot)
     stays at 1x, so every `GrassBender` flattens the thatch fully.
   - **Per-layer cap:** `_MaxPerTri` is a scatter uniform (`GrassSystem.MaxPerTriangle`): 96 for a main layer, 192 for an
     under-layer (bald thatch triangles reach ~120).
   - **Pool:** GrassLab keeps thatch only on tiles within `fadeEnd` + `thatchTileMargin` (6 m) of the eye (released past +12 m),
     `maxSlots` 24 x 49152 blades x 32 B = 36 MB, `scattersPerFrame` 6 (the first frame / R spreads over ~4 frames).
   - GrassLab: **T** toggles it. TerrainGrass does not draw `underLayer` yet (lab only).
   - A hand-made MaterialPropertyBlock that draws Grass.shader must set `_GrassLayer` (1, 1) and `_GrassLayerTint` white, or the
     albedo reads black.

## Where the knobs live
| What | Where |
|---|---|
| blade size, lean, up blend, slope bend | `GrassSettings` Blade shape (lean and slope bend are baked at scatter) |
| clump size, warp, facing, pull, height, outskirts height, away tilt | `GrassSettings` Clumps |
| grass map, tile | `GrassSettings.grassMap`, `grassMapTile` |
| grass types, type map | `GrassSettings.types` (height/width/tilt/bend/tipYellow/clumpCellScale/density), `typeMap`, `typeMapTile` 64 |
| vertex rows | `vertexTipBias` 1.6 (1 = even rows) |
| LOD / thinning / fade | `highLodDistance` 14, `morphRange` 4, `shortBladeHeight` 0.3, `thinStart` 24, `fadeEnd` 70 |
| pixel floor | `minBladePixels`, `maxPixelWiden` |
| occlusion | `occlusionCulling`, `occlusionDepthMargin` (1 m); `flipY` on GrassHiZFeature |
| trample | `trampleRadius` (the viewer's GrassBender radius); every character with a `GrassBender` tramples (WIND.md); push and spring in WindSettings. GrassLab: B toggles 3 rolling test benders |
| shadows | `castShadows` (on), `shadowDistance` 25, `shadowFadeBand` 3, `shadowDepthOffset` 0.03, `shadowFakeStrength` 0.3; `receiveShadows` |
| specular, translucency, tip yellow, colour map | `Materials/Grass.mat`: `_Specular` 1.3, `_SpecNormalUp` 0.45, `_Translucency`, `_RootDarken`, `_TipYellow` 0.35, `_ColorTile` 25 |
| far ground colour | `Materials/GrassLabGround.mat`; `_FarMul` 0.85 on the ground material |
| near ground under the grass | `GrassLabGround.mat`: layer textures + tile sizes (`_SoilTile` 2, `_MudTile` 3, `_DryTile` 1.5, `_MossTile` 2 m), tints, `_MudAmount` 0.45, `_MudScale` 5, `_DryGrassMix` 0.7, `_MossAmount` 0 (opt-in), `_HeightBlend` 0.7, `_UnderDarken` 0.6, `_NormalStrength` 1, `_RoughnessMul` 1.1, `_AntiTile` on, `_TintVariation` 0.12, `_BiomeTint` 0.15, `_DepthNormalsTextured` off, `_CoverageRange` (0.45, 0.9); coverage texel `GrassLab.coverageTexel` 0.1 m |
| thatch layer | `Config/GrassThatchSettings.asset` (height, density, `layerTint`, `layerWindScale`, `layerSpecScale`, `baldDensityBoost`, `thinStart`/`fadeEnd`); `GrassLab.thatchTileMargin`; T toggles |
| wind | `Config/WindSettings.asset` (WIND.md) |
| textures | `Tools~/GrassTextures/gen_grass_textures.py` (`python -I`, deterministic) |

## Rules
- Blade positions are world-keyed and `precise`; Forward, DepthOnly and DepthNormals must stay position-identical:
  run `python Tools~/ShaderParity/shader_parity.py Grass` after shader edits.
- Keep the C# mirrors (`GrassBladeCpu`, `GrassClumpCpu`, `GrassTypeCpu`, `GrassHiZCpu`) in sync with the HLSL.
- D3D11: an indirect-args buffer has no raw/structured view (counters are mirrored in a structured buffer and CopyBuffer'd).
- Look checklist and the UNRUN Editor tests: docs/grass-research/2026-12-21-LOOK-CHECKLIST.md (parent repo).
