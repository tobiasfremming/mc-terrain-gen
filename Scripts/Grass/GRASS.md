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
   x lerp(0.75, 1.1, t) toward the tip, on a spec normal leaned toward the terrain/clump up by `_SpecNormalUp` 0.4 so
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
   map as `_GrassGround*` globals (GrassLab: with every scatter). The ground mixes dense (dark green-brown x
   `_UnderDarken`) and bald (damp soil + litter streaks + 2-4 cm pebbles + moss) by it, all procedural on `_SoilColor`, with
   a finite-difference micro-normal; the detail fades to plain soil by `_DetailFade`, so the far look is unchanged.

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
| specular, translucency, tip yellow, colour map | `Materials/Grass.mat`: `_Specular` 1, `_SpecNormalUp` 0.4, `_Translucency`, `_RootDarken`, `_TipYellow` 0.35, `_ColorTile` 25 |
| far ground colour | `Materials/GrassLabGround.mat`; `_FarMul` 0.85 on the ground material |
| near ground under the grass | `GrassLabGround.mat`: `_LitterAmount` 0.6, `_PebbleDensity` 0.12, `_MossAmount` 0.35, `_UnderDarken` 0.6, `_DetailFade` 22, `_CoverageRange` (0.45, 0.9), `_DetailNormal` 1 |
| wind | `Config/WindSettings.asset` (WIND.md) |
| textures | `Tools~/GrassTextures/gen_grass_textures.py` (`python -I`, deterministic) |

## Rules
- Blade positions are world-keyed and `precise`; Forward, DepthOnly and DepthNormals must stay position-identical:
  run `python Tools~/ShaderParity/shader_parity.py Grass` after shader edits.
- Keep the C# mirrors (`GrassBladeCpu`, `GrassClumpCpu`, `GrassTypeCpu`, `GrassHiZCpu`) in sync with the HLSL.
- D3D11: an indirect-args buffer has no raw/structured view (counters are mirrored in a structured buffer and CopyBuffer'd).
- Look checklist and the UNRUN Editor tests: docs/grass-research/2026-12-21-LOOK-CHECKLIST.md (parent repo).
