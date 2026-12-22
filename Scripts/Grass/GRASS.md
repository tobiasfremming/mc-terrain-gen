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
   **Occlusion in two levels** (shrub GPU system plan, Task 4; mirror `GrassHiZCpu`):
   - **Box bound.** The Hi-Z test takes a box `(c, e)` instead of a cube (same 9 projections, 4 loads; the cube is e = (r, r, r),
     so `IsOccluded` is unchanged). A blade's box (`BladeBox`) is the cylinder around its up `u` that holds the upper
     hemisphere of radius h: radius 1.12 h + w + 0.06 (+ `_GrassHeadReach` for meadow heads / pendants / weed leaves),
     half-height 0.56 h + w + 0.06, centre root + u h / 2; nearest depth pulled toward the eye by `dot(|fwd|, e) + margin`.
     The box top is ~1.2 h above the root (the old cube ~1.8 h), so near a crest the rect is smaller and picks a finer mip.
   - **Slot test first** (`CSSlotCull`, one thread per listed slot; `GrassHiZCpu.IsSlotOccluded`): the slot's AABB, padded by
     the blade pad + far widen + head reach, against the pyramid. An occluded slot loses `SLOT_MAIN` only (its `SLOT_SHADOW`
     stays: shadow lists never use Hi-Z, so a hidden slot within 25 m still casts); the kept slots are compacted into
     `_CulledSlots`, `CSSlotFinalize` writes the dispatch counts, `CopyBuffer` into `_slotCullArgs` and CSCull runs as
     `DispatchIndirect` (kept x capacity threads instead of listed x capacity). With no pyramid (H off, no feature, first
     frame, stale pyramid) the slot kernels are skipped and CSCull dispatches directly as before (zero added cost).
   - **`bladeOcclusion`** (per layer, default true = status quo): the per-blade box test inside CSCull over the slot test.
     Hidden blades already skip pixel shading through depth priming, so the blade test only saves vertex work where a slot
     straddles a crest; the F4 rows "blade occlusion on / off" decide its default (expected off).
   - **F2 freeze cull** (`PlantCullFreeze`): the grass and shrub culls keep the camera's eye, planes and Hi-Z pyramid of that
     moment (yellow frustum lines); fly away to see what was culled. `GrassHiZFeature.IsFresh` accepts the frozen pyramid only
     while frozen; release restores the live view and the freshness rule.
   **Grass behind a hill still draws** (user report 2026-12-22). Grass Hi-Z has **never been confirmed working in the
   Editor**, so first prove it on the clear case, then read the rest. Check, in the Game view (Scene view closed):
   1. F1: the `occlusion` line must read `on` (not `on, no Hi-Z yet (GrassHiZFeature on the renderer?)`: then nothing is culled).
   2. **O wall first**: drop the wall (O), stand behind it, F2 (freeze), fly up (F, E) and look back. Grass behind the wall
      must be gone, `Hi-Z occluded` (tiles line) and `culled by occlusion` > 0.
   3. If the grass behind the wall is still there and both counters stay 0: tick **`flipY`** on GrassHiZFeature
      (`Assets/Settings/PC_Renderer.asset`; off today, and its reasoning for D3D11 + URP Render Graph is unverified - a pyramid
      read mirrored top-to-bottom culls almost nothing) and repeat step 2. Record which setting works.
   Only once the O wall check passes is the rest **expected** (the test is conservative so it never culls visible grass):
   (1) `occlusionDepthMargin` is 1 m: a blade must sit more than ~1 m + its box depth (~1.2 h) behind the depth the hill
   wrote, and the GrassLab hills are gentle (`hillHeight` 2.5 x (perlin + 0.35 perlin) = up to about +-3.4 m over a 45 m
   `hillScale`) seen from eye height, so most grass "behind" a crest is only a few metres behind it in depth, or pokes over it
   on screen. (WindLab uses its own `groundOverride`, so these lab-hill numbers do not apply there.) (2) A 16 m lab tile is
   rarely wholly hidden: one corner over the crest keeps the whole slot (then the blade test, if on, works per blade).
   (3) Near a crest a lookup's 2x2 texels (farthest depth wins) often include sky, which reads as the far plane: not
   occluded. (4) The Scene view builds no Hi-Z pyramid of its own: the grass is culled once a frame for the Game camera and
   every camera draws that list, so a Scene view camera behind a hill sees what the Game camera kept (shrubs cull per camera
   and get no Hi-Z test in the Scene view at all); judge occlusion in the Game view or with F2. (5) Shadow casters within
   25 m are kept on purpose (they still draw in the shadow pass). Then: stand behind a hill, F2, fly up; try
   `occlusionDepthMargin` 0.25 with F2.
   **Shadow casters** (look pass 1 Task 7) go in a third list/bin first (grass; meadow layers use bin 3 / region 3, section 13), before the camera tests: blades within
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
    **Baked coverage + texture layers** (straws/thatch/ground pass Task 3; meadow pass Task 1 softened it):
    - `GrassCoverageBake` (`Shaders/Compute/GrassCoverageBake.compute`, `GrassSettings.groundCoverageBake`) bakes
      `GrassGroundCoverage` at texel centres into an R8 texture over the lab field (0.1 m texels, `GrassLab.coverageTexel`;
      144 m = 1440^2 = 2 MB, sides capped at 2048) after every main scatter; globals `_GrassCoverageTex` / `_GrassCoverageRect`
      (xy min corner, zw 1 / size; zero = none, coverage 1). Kernel params come from `GrassSystem.BindGroundCoverage`.
    - `GrassLabGround.shader` samples it once and mixes CC0 texture sets (`Textures/Ground`, SOURCES.md): dense cover = flattened dry
      grass (`_DryGrassMix`) + dark soil, darkened x `_UnderDarken`; bald = soil; cracked mud (`_MudTint`) in macro patches
      (`_MudScale` 5 m, `_MudAmount`, border `_MudSoftness` 0.3 = fades over 1-2 m) where cover is low-to-medium; moss patches (`_MossAmount`
      0.4, `_MossScale` 3.5 m, olive `_MossTint`) wherever there is grass (coverage above `_MossMinCoverage` 0.3, no height gate),
      leaning to where the dry straw is sparse. At most 3 layers (smallest weight subtracted).
    - **No clump-cell pattern (meadow pass Task 1):** the coverage is read at a domain-warped position (`_CoverageWarp`: 3 m period, 0.85 m
      amplitude, below period / 3.4 so it never folds), blurred through the bake's mip chain (`_CoverageBlur` 1 m, so the fade width is in
      metres, not texels) and mixed with an independent macro noise (`_CoverageNoise` 0.35, 4 m); the dense weight is
      smoothstep(`_CoverageRange` (0.2, 0.9)). The dry-vs-soil mask has `_DryMixSoftness` 0.45. Under-grass darkening follows the blurred
      coverage only (the blades' shade, not the macro noise). Height blend `_HeightBlend` 0.3 (score = w x (1 + height x contrast)),
      anti-tiling by hashed rotation/offset variants picked by a ~4 m noise, low-frequency tint, whiteout normals.
    - **Matte ground:** roughness = lerp(`_RoughnessMin` 0.85, 1, mask.r x `_RoughnessMul` 1.1), GGX lobe x `_GroundSpecular` 0.35. DepthNormals
      writes the geometric normal unless `_GROUND_DEPTHNORMALS_TEXTURED` is on (dominant layer, one tap). Zero-weight layers and taps are
      skipped by branch; beyond fadeEnd nothing is sampled. Null slots: grey / bump / white. Static cost ~1100 slots (was 891).
    - The analytic `GrassGroundCoverage` jumps where the second-nearest clump point switches inside the pull band; the bake
      softens those jumps over one texel (`Ground_BakedCoverageMatchesAnalytic` checks the continuous parts).

8. **Thatch layer v2** (`GrassSettings.underLayer` -> `Config/GrassThatchSettings.asset`): a second `GrassSystem` of short (0.12 m), floppy,
   dense (`densityScale` 2.5 = 150/m^2 in the lab) under-grass filling the gaps between the main clumps. Same `Grass.mat` and
   shader; pool, args, distances, LOD, shadows and MaterialPropertyBlock live on the instance.
   - **Two stems per record:** the short-blade twin path is on (`shortBladeHeight` 0.5, `highLodDistance` 14, `morphRange` 4): each
     record draws 2 x 3-segment blades within 14 m (the second shrinks away 10..14 m; `layerTwinHeightVariation` 0.35 makes it
     shorter by up to 35 %). Beyond 14 m one blade; thins 10, gone 18 (`thinStart`/`fadeEnd`). `bladeWidth` 0.03, no shadow casting.
   - **Green / dry mix** (per-layer, neutral for the main layer): `layerTint` (1.05, 1.06, 0.95) is an HDR green tint;
     `layerOliveVariation` 0.6 (per-blade olive shift); `layerDryFraction` 0.3 of blades are hashed dry, lerping 0.6..1 toward
     `layerDryColor` (0.84, 0.74, 0.46 sRGB straw; the tip-yellow ramp only partly carries over). `GrassSystem.LayerUniforms`
     builds `_GrassLayer` (wind, spec, olive, twin height) / `_GrassLayerTint` / `_GrassLayerDry` and is reused by every layer.
   - `layerWindScale` 0.4, `layerSpecScale` 0.85, `layerSeed` 1 (roots never sit on main blades), `baldDensityBoost` 0.6.
   - **Bald boost:** the main system is `coverageSource`; the density is multiplied by `1 + baldDensityBoost x (1 - GrassGroundCoverage)`
     and each blade is rejection-sampled (up to 4 tries) toward bald ground. Main (boost 0) scatters bit for bit as before.
   - **Wind / trample rule:** only the steady lean, bob, flutter and fine noise scale with `layerWindScale`; the spring's deviation
     (trample, gust overshoot) stays 1x.
   - **Caps / pool:** `_MaxPerTri` 96 main, 192 under-layer. Tiles within `fadeEnd` + `thatchTileMargin` (6 m), `maxSlots` 24 x 49152
     x 32 B = 36 MB, `scattersPerFrame` 6. Worst-case visible about 392k of 524k (`Thatch_TwinsWithinCapacity`). **T** toggles.
   - Lab only: TerrainGrass does not draw `underLayer`. A hand-made MaterialPropertyBlock for Grass.shader must set `_GrassLayer`
     (1, 1) and `_GrassLayerTint` white (unset `_GrassLayerDry` = no dry blades, fine).

9. **Straw layers** (`GrassSettings.strawLayer` -> `Config/GrassStrawSettings.asset` and `strawHeadLayer` -> `Config/GrassStrawHeadSettings.asset`,
   material `Materials/GrassStraw.mat`, keyword `_GRASS_STRAW`): upright round stems with nodes and heads, in tufts. Lab only (**Y** toggles both).
   - **Variant:** `#pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER` (exclusive). The grass variant's DXBC is byte-identical to
     the thatch v2 build; straw maths exist only in the straw variant. Look knobs on GrassStraw.mat (`_Translucency` 0.25, `_Specular` 1.2,
     `_SpecNormalUp` 0.15, `_RootDarken` 0, `_FarFlatten` 0.6, `_TipYellow` 0).
   - **Cluster scatter** (`clusterCellSize` > 0 turns it on, `_GrassCluster.x`): centres on a jittered world grid (cell hash + `layerSeed`);
     the one triangle whose grid-plane projection holds the centre emits all of its stems (canonical edge-ownership test, so exactly one
     owner, also across tiles). Straws: cell 3.5 m, chance 0.56 x bald boost 1.2, radius 0.12-0.3 m, 6-20 stems (denser toward the centre),
     tilt 0.04 centre .. 0.42 edge, per-cluster height x (1 +- 0.25), `clusterColorVariation` 0.8 between `clusterGreenColor` and
     `clusterBleachColor`, `clusterBiomeTint` 0.25, `layerSeed` 2. CSMeasure is skipped in cluster mode.
   - **Stem:** `bladeHeight` 0.75, `bladeWidth` 5 mm, 12 segments (25 vertices; rows sit on each node and over the head), round tube normals
     rebuilt per pixel, wind on the top third (`strawWindMid` 0.2), `layerWindScale` 0.6, sway 25 % slower. Fade: thin 20, end 30; shadows
     within 25 m, stems drawn at least `strawShadowMinWidth` 1.5 cm wide in the caster. Meadow LOD: section 13.
   - **Straws kinds** (`types[i]`, `density` = per-cluster pick weight, one kind per cluster): wheat ear (0.3), dry reed (0.25, 1.3x tall,
     no head), foxtail (0.3, back-lit cylinder head), broken straw (0.15, folds ~105 deg at a node, fans wide), timothy (0.2, 1.3x tall, long
     upright cylinder). `clusterLegacyKinds` 4: a tuft keeps its old kind (same hash) with probability 1.0 / 1.2 and otherwise becomes timothy
     (`GrassPickClusterKind`); chance 0.5 -> 0.56 only adds cells. Colours are baked into the record (base = stem, tip = head).
   - **Straw heads layer** (the kinds with hanging pieces, so only they pay the long strip: 62 segments, 125 vertices): nodding oat (8
     spikelets on pedicels from the top 30 %), reed plume (1.55x tall, 10 narrow feathery branches hanging to one side over the nod), foxtail
     barley (a short ear with 8 long silky awns). Cell 4.5 m, chance 0.4, 6-16 stems, `layerSeed` 6, shadows within 15 m (the low strip with meadow LOD on, section 13).
   - **Pendant pieces** (`GrassType.pendant*`, `_GrassKindPendant*`): a strip of 12 + 5n segments (`GrassSystem.StrawPendantSegments`; heads
     62 = 10 pieces) draws the stem on its first 12 segments (row 12 zero-width) and then n pieces of 5 rows, each starting and ending in
     a zero-width row (zero-area joins, as the flower lobes). A piece: attachment on the stem's own centre line at its t (same sway, control
     points, nodes), a pedicel at the splay angle that loses its rise and sags by the droop, a body (spikelet / plume branch / awn) hanging
     toward lerp(splay, down, droop), curved, swung by the stem's wind push + sway x `pendantSwing` and fluttering across
     (`pendantFlutterHz`; 30 % calm + wind + gust); gravity is world (planet) up. Lengths shrink with the stem's fade, widths widen with it;
     bodies are never under 0.35 px. Rows of kinds without pieces (and unused pieces) go to the root in `BuildBladeAt` (zero area). A kind's
     count is clamped to the strip's room. CPU mirror: `GrassBladeCpu.StrawPiecePoint`.
   - **Limits:** `GRASS_CLUSTER_MAX_CELLS` 8: a triangle wider than 8 cells (28 m) silently drops clusters; ownership assumes shared-edge
     vertices are bitwise identical (true for lab tiles; chunks with inexact origins or planet frames can double or drop a tuft ~1e-6
     per cluster). Stems sit on the owning triangle's plane (1 cm sunk), so on strongly curved ground outer roots can float or sink a few cm.
   - Pool 48 x 4096 x 32 B = 6 MB. Stats line in the F1 HUD.

10. **Flower layer** (`GrassSettings.flowerLayer` -> `Config/GrassFlowerSettings.asset`, material `Materials/GrassFlower.mat`, keyword
    `_GRASS_FLOWER`): simple procedural flowers in patches. Lab only (**U** toggles).
    - **Patch scatter** (`clusterCellSize` 5, `clusterOwnEachStem` on, `_GrassCluster4.x`): like clusters, but every triangle whose bounds
      reach the patch disc tests each stem's own root and emits those inside it, so roots lie on the real ground (no float on hills).
      Chance 0.9 (was 0.6: the keep test is monotone, so every old patch stays), radius 0.5-1.5 m, 5-30 flowers, `clusterKindMix` 0.1
      (10 % re-picked to another kind), `clusterMixedPatchChance` 0.3 (30 % of the patches re-pick half their stems: mixed patches),
      `clusterLegacyKinds` 4 + `clusterLegacyChance` 0.6 (the patches the 0.6 chance kept stay exactly as they were - kind, stems, re-picks;
      the patches the raise added take the appended kinds and are the only mixed ones), coverage preference: a Gaussian around main
      coverage `clusterCoveragePreferred` 0.55, width 0.3, floor 15 % of chance. `layerSeed` 3, no bald boost.
    - **Head:** the strip is the stem (5 segments) plus 12 lobes of 5 rows (petal, disc, pedicel, leaf; unused lobes collapse to zero area):
      65 segments, 131 vertices. `shadowFullStrip` makes the shadow bin use the low strip (heads collapsed). Heads face up, turn 35 % toward
      the sun, nod with the stem tip, bob (0.04 rad calm + 0.16 at full wind, 1.3 Hz); from 4 m they turn up to 40 % toward the camera (fully
      by 16 m) so far heads read as dots. Flat parts are two-sided (normal mirrored per pixel).
    - **Stems:** 0.59 m, 3.5 mm, stiff (`layerWindScale` 0.75, sway 15 % slower), `minBladePixels` 0, thin 24, end 32, shadows within 20 m.
      Meadow LOD: section 13. Material: `_Translucency` 0.8, `_Specular` 0.8, `_RootDarken` 0.3, `_FarFlatten` 0.35.
    - **Kinds (8):** daisy (0.35; 11 strap petals, yellow disc, 20 % pink tips), buttercup (0.30; 5 petal glossy cup), violet cluster (0.20;
      three small crossed-disc balls), clover (0.15; ball of 6 crossed discs over 3 leaflets). Ball heads shade like spheres via a per-vertex
      view bulge (`flowerBallBulge` 0.8). `FlowerHead` 4-7 (own branches of `GrassFlowerHeadPt`; the old four unchanged): dandelion (0.18;
      8 + 3 blunt strap florets in two rings over a domed disc; 25 % seed clocks = a white ball of six crossed radial discs with five
      filaments poking out, `flowerAccentChance` = clock chance), poppy (0.15; four broad blunt petals as a cup, dark basal blotches and
      stamens, a green capsule; 30 % nodding buds = a two-pedicel hook and a hanging green ovoid), cornflower (0.14; nine funnel florets with a
      lopsided tooth, dark purple centre, green involucre), yarrow (0.13; flat umbel of nine domed floret-cluster discs, white to cream, three
      rays below; `flowerPetalWidth` = a cluster's radius). Profiles `kGrassStrapR/W`, `kGrassPoppyR/W`, `kGrassFunnelR/W/S`, drawn by
      `GrassFlowerPetalT`. Size: `flowerSizeScale` 1.3 x every head radius (one knob, `GrassSystem.FlowerUniforms`).
    - **Limits:** ~0.37 flowers/m^2 expected; worst case 1.08/m^2 x 131 = under 20 % of the grass's vertices. Shadows add the same again
      (every flower within 20 m casts a strip per shadow cascade). The patch keep test reads coverage at the centre only. `GrassPatchKept`
      assumes world-Y up (derive up from the patch centre before TerrainGrass draws flowers on a curved world). Ownership is in the grid
      plane, so overhanging ground can own a root twice. ShadowCaster does not apply the far camera turn. Pool 48 x 1024 x 32 B = 1.5 MB.

11. **Tall-grass stands** (`GrassSettings.standLayer` -> `Config/GrassStandSettings.asset` and `standAwnLayer` ->
    `Config/GrassStandAwnSettings.asset`, `Materials/GrassStraw.mat`, meadow pass Task 2): dense patches of wheat-like stems that cover
    areas like a small wild cereal field. Lab only (**I** toggles both).
    - Patch mode: cell 11 m, radius 1.5-2.5 m, `clusterStemsPerM2` (the stem count follows the disc's area, x 0.85-1.15, clamped to
      `clusterStems`; cap `GrassSettings.MaxClusterStems` 1000), `clusterEdgeHeight` 0.55 (full height to 55 % of the radius, then a
      smooth fall), bald boost 0.5 x a coverage preference around 0.35 (width 0.35: bald to medium cover), tilt 0.03-0.1.
    - Wheat stands: wheat (0.7, nodding ear) and rye (0.3, slender ear, taller), 35 stems/m^2, chance 0.6, the plain 12-segment strip
      (25 vertices), `layerSeed` 5, slot 10496. Awned stands: barley (0.55, heavy nod, 5 long awns), bearded wheat (0.3, 5 short awns),
      wild oat (0.15, 5 spikelets), 30 stems/m^2, chance 0.2, 37 segments (75 vertices), `layerSeed` 7, slot 8960. Per patch ripeness:
      head colour toward `flowerPetalColor2`. 12 % of stems re-picked to another kind of the layer.
    - Sway together: `strawSwayCoherence` 0.75: every stem shares one bob and one flutter frequency (no drift) and a phase that
      drifts over the ground (`strawSwayWave` 0.06 cycles/m) + 25 % per-stem; the WindField gusts move them as one. Straws: 0.
    - Blade height 0.95 m x kind, thin 26, end 36, shadows (low strip) within 20 m. Wheat stands cover about 6 % of the ground (`clusterChance` 0.6 x the coverage preference). Meadow LOD: section 13.
    - Loose patches (meadow pass Task 3, the user: "the clusters a little less clusters"; `_GrassCluster6`, `GrassPatchLooseR`): ragged
      outline `clusterRagged` 0.35 (radius x 1 +- 0.35 by a 2- and 3-lobed angular wave per patch), `clusterFalloff` 0.6 (the radial
      spread blended toward the (1 - r^2) areal profile: density fades to the rim, same stem count), `clusterStrayFraction` 0.2 of the
      stems (the patch's last ones: triangles that miss the core radius x (1 + ragged) loop only those) scattered evenly per area out to `clusterStrayReach` 2 x the radius (they take the rim height). Ownership stays per stem: the
      cell reach and the disc-vs-triangle test widen by `GrassSystem.PatchExtent` (2 here, 1 for every hard-disc layer). Slots 10496 /
      8960 (a 16 m tile at the stands' density bound). All 0 = the hard disc (flowers, every other layer: output-identical).
    - Limits: GRASS_CLUSTER_MAX_CELLS 8 is far away (2 cells per triangle with the 2x reach); per-triangle patch loop up to ~4 patches x 800 stems
      x 2 passes (once per tile scatter). Ownership as the flowers (grid plane, world-Y up).

12. **Meadow weeds** (`GrassSettings.weedLayer` -> `Config/GrassWeedSettings.asset`, `Materials/GrassFlower.mat`, meadow pass Task 4):
    low broadleaf weeds in loose patches, likeliest where the grass is thin. Lab only (**P** toggles).
    - **Drawn by the flower variant:** head types 8-12 (`FlowerHead.Plantain`, `DandelionRosette`, `Fern`, `Sorrel`, `WhiteClover`) of the same
      65-segment strip (stem rows + 12 lobes of 5 rows, zero-width ends). `GrassWeedPoint` places the lobes in world space around the
      plant instead of on a head: rosette leaves in the ground frame at the root (the ground normal recovered from the record's up and
      `_GrassWeed.x` = upBlend, `GrassWeedGroundNormal`; sideDir projected into it; `GrassWeedLeaf`: an
      arch rising at `flowerCupDeg` and sagging back by `weedLeafSag` x r^2, 1.2 cm above the sunk root, the tip pushed by 20 % of the
      stalk's wind), spikes / seed branches / fern pinnae on the stalk's own Bezier (never detached), a second stalk or frond on a sibling
      curve (`GrassWeedSibling`: the record's control points turned about up). Lobe order (fix round 1): the leaves first, largest first,
      then spikes / seed branches (fern: main frond, then the second), so a shorter strip keeping the first lobes keeps the rosette (Task 6
      LOD). Each successive leaf starts 2 mm higher (no z-fighting); leaves and pinnae grow at most `weedLeafWidenCap` 1.3 (not sqrt(widen),
      up to 2x) on far survivors, so they stay inside the per-blade Hi-Z bound.
      Grass and straw variants byte-identical; the flower kinds' output unchanged (the weed path is a branch on `_GrassFlowerKind.x > 7.5`;
      `flowerLook.w` is saturated where it was read, `GrassFlowerPt.ribs/shade` are 0 for flower parts).
    - **Kinds:** plantain (0.34; 7 broad oval ribbed leaves, 5 veins, a thin green-brown spike on a 36 cm stalk, 45 % a second stalk, 40 %
      ripe-brown spikes), dandelion leaf rosette (0.28; 6 flat runcinate leaves of two segments each - a back-hooked tooth, the sinus as
      the join (both rows the same point with a 0.1 midrib wing, the join quad zero-area), an arrow-head end lobe; no stalk: its stem rows sit on the root), small fern (0.2; an arching 34 cm frond of 6
      pinna pairs above a bare stipe - one 5-row lobe is a whole pair across the rachis - and 85 % a second frond of 5 pairs on its own
      rachis lobe), sorrel (0.18; 3 arrow leaves rising steeply, a 52 cm stalk reddening into a panicle of 8 rust seed branches, 35 % darker
      ripe), white clover (0.25, appended by the bramble + clover plan Task 2; see below). Colours: `strawColor` the stalk, `headColor` -> `flowerPetalColor2` the leaves (per patch), `flowerCentreColor` the spike /
      seeds, `flowerAccentColor` ripe. Per kind `weedLeafLength`, `weedLeafSag`, `weedRibs` (veins drawn per pixel from u across the
      strip, so they converge at the leaf's ends; anti-aliased, gone with the far flatten), `weedSpikeRadius`, `weedSecondChance`
      (`_GrassWeedKind`); a weed's `_GrassFlowerKind.y` is its leaf length.
    - **White clover** (`FlowerHead.WhiteClover` 12, bramble + clover plan Task 2; its own `GrassWeedPoint` branch, not the flower
      layer's `Ball` clover): each plant 3 trefoils (`flowerPetals`), a leaf = 3 lobes = its three leaflets 120 deg apart on one
      petiole (each leaflet lobe's rows 0-1 are a thin petiole wedge from the root, rows 1-4 the obovate leaflet: narrow base,
      widest at 0.8, a blunt tip), the petiole rising at `flowerCupDeg` 38 (+-25 % per leaf) to ~3 cm, the leaflets nearly level and
      sagging by `weedLeafSag`, `weedLeafLength` 6.5 cm = petiole + leaflet, `flowerCentreSize` 0.32 = the leaflet's share (2.1 cm),
      `flowerPetalWidth` 0.42 its half width. Pale chevron: row 2 of each leaflet 40 % toward `flowerCentreColor` (a per-vertex band,
      not a sharp V). `flowerAccentChance` 0.45 of the plants flower (the same hash as the alt LOD map): a round white head on the
      record's stalk (0.128 m, a little over the leaves) - lobe 9 a disc facing the camera (the light in the ShadowCaster), 10 and 11 two
      upright discs crossed about the stalk's top tangent, radius `weedSpikeRadius` 9.5 mm, its centre 0.75 radii past the stalk's top,
      radial normals with `flowerBallBulge` 0.8, the lower florets of some heads toward `flowerAccentColor` (old, brown). Leaf-only
      plants have no stalk (its rows on the root) and a fourth trefoil in lobes 9-11. Wind: the stalk as every weed; a petiole's top
      moves by the stalk's lean x 0.5 x its length, the leaflet tips 20 % more (x r^2, as the rosettes). LOD (`FlowerLodLobes`): flowering
      plants keep the head's camera disc + one leaflet of each trefoil (leaflet i % 3, widened 1.65), leafy ones one leaflet of each
      of their 4 trefoils; low == far (the weed layer's rooms are equal), so far is a subset of low. In a collapsed 3-row lobe a
      leaflet's row 0 slides from the root to the petiole's top (`g_GrassLobeKite`, morphed), so its kite is the leaflet, not a wedge
      from the ground. Old patches unchanged: `clusterLegacyKinds` 4, `clusterLegacyChance` 0.75 (the old chance), `clusterChance`
      raised to 0.9 (the new patches, ~1/6 of all, take the clover; their stems re-pick 25 %), and `clusterLegacyMixed` (new,
      `_GrassCluster4.x` 2): the old patches keep their mixed-patch draw - without it a legacy chance makes every old patch unmixed,
      which changed the weed layer's old mixed patches (`Weed_CloverKeepsOldPatches`). Limits: the petiole is a wedge (0 at the root),
      the chevron a band; heads have no florets' detail (three cards); no stolons (each plant is a record on its own).
    - **Patches:** cell 2.8 m, chance 0.75 (0.9 with the clover's patches; legacy 0.75) x bald boost 0.8 x a coverage preference around 0.2 (width 0.3: bald to thin cover), radius
      0.35-1 m, 3-12 plants, loose (ragged 0.4, falloff 0.5, 35 % strays out to 2.5 x the radius), 25 % re-picked kinds, 30 % mixed
      patches, `layerSeed` 8. `upBlend` 0.4 (rosettes follow the ground more than flowers).
    - **Distance / budget:** thin 14, end 22 (meadow LOD, section 13), shadows (low strip) within 12 m, pool 48 x 1024 x 32 B = 1.5 MB. Worst case (every
      cell a 12-plant patch) 1.53 plants/m^2 x 131 vertices = 22 % of the grass's vertices (`WeedAsset_LowNearOnlyAndCheap`); expected
      ~0.3/m^2 where the grass is thin, far fewer in dense cover. The cull's per-blade Hi-Z box (`GrassHiZCpu.BladeBox`: radius 1.12 h +
      width + 0.06, half-height 0.56 h + width + 0.06, both + `MaxHeadReach`, which includes the weed leaves' capped reach and the
      clover head) must hold the leaves; the asset test checks the longest leaf lying flat fits the box even without the head reach
      at the shortest record (+-15 % per plant and per leaf, the widen cap; the clover's 0.112 m < 0.143 m is the tightest).
    - **Limits:** rosettes lie on the root triangle's interpolated ground normal (a plane), so on curved ground leaf tips can lift
      or touch a little; the dandelion rosette's empty stem rows still run (12 vertices at the root). No CPU mirror of the weed geometry (as the flower heads).

13. **Meadow LOD** (meadow pass Task 6, `GrassSettings.meadowLod`; straws, straw heads, both stand layers, flowers, weeds). Grass and
    thatch are untouched (their DXBC is byte-identical).
    - **Levels:** `GrassSystem.LodCount` 3, CSCull bins full (0) / low (1) / far (2), each with its own strip, index range and indirect
      args (84-byte args, CopyBuffer mirror as before). Grass and thatch never fill bin 2 (far distance 1e30, dither 0, no far draw) and
      allocate no far region (`_ShadowRegion` 2; meadow layers 3).
    - **Distances** (full -> low at `highLodDistance`, low -> far at `farLodDistance`, gone at `fadeEnd`): straws 12.5 / 20 / 30, heads
      12.5 / 21 / 30, wheat stands 12.5 / 21 / 36, awned stands 13 / 22 / 36, flowers 12.5 / 21 / 32, weeds 12 / 16.5 / 22. Full detail holds
      to at least 10 m for every plant (earliest morph start; the test asserts it).
    - **Dither:** each plant's switches move by `lodDither` x (hash - 0.5), centred (2 m; weeds 1.5), same salt and hash in CSCull and
      Grass.shader (`GRASS_LOD_DITHER_SALT`), so a plant's morph ends exactly where it changes bin: no ring.
    - **Morph:** over `morphRange` (1.5 m; weeds 1.25) before its own switch a plant morphs into the next level's shape in closed form
      (dropped pieces / lobes narrow to zero width, kept ones widen; 5-row piece rows 1 and 3 slide onto the 3-row kite's edges). Exact for
      straw pieces; for flower lobes a width approximation (odd rows x 0.66); fern odd rows land slightly off the kite edge.
    - **Strips** (vertices full / low / far; stem segments + pieces x rows): straws 25 / 11 / 9 (5 / 4 stem, no pieces), straw heads
      125 / 35 / 21 (5+4x3 / 4+2x3), wheat stands 25 / 11 / 9, awned stands 75 / 29 / 15 (5+3x3 / 4+1x3), flowers 131 / 35 / 25 (5+4x3 /
      3+3x3), weeds 131 / 35 / 31 (5+4x3 / 3+4x3). Settings: `lowLodStemSegments`, `lowLodPieces`, `lowLodPieceRows`, `farLod*`.
    - **What low / far keep:** straw pendants an evenly spaced subset widened by sqrt(full / kept); 4-7-segment stems give the seed head 2
      rows (`GrassStrawHeadSegsOf`) with the middle raised to keep the 4-row profile area (`GrassStrawHeadNodeP`), morphed at the same t.
      Flower / weed lobes via `GrassSystem.FlowerLodLobes` (at most `MaxLodLobes` 4, packed in `_GrassFlowerLod(Alt)`): centre disc + evenly
      spaced petals / florets widened (k 0.55-0.75; a smaller room keeps an evenly spaced subset of the larger room's petals,
      `AddEvenNested`, so far is a subset of low: bramble + clover plan Task 2 fix round 1, `Lod_FarLobesSubsetOfLow`); clustered keeps its side-head pedicels; ball its crossed discs; clock / poppy bud own
      maps; weeds the spike / panicle plus leaves or pinna pairs (rosette: both segments of a leaf); far lobes are a subset of low.
    - **Shadows:** `shadowFullStrip` layers cast the low strip; the plain straws the far 4-segment stem (2-row head, +2 vertices per caster).
    - **Budgets** (modelled, lab view vertex invocations, no pixel floor): straws -47 %, heads -60 %, wheat -52 %, awned -61 %, flowers
      -63 %, weeds -45 % (shadows -56..-73 %, straws +29 %). Straws, wheat and weeds miss the 60 % target on purpose: near look outranks it.
      Memory: one more visible-list region per meadow layer instance. Not measured on the GPU.
    - **Knobs:** raise `highLodDistance` for a calmer near look, lower it (and `farLodDistance`) for frame time; `lodDither` / `morphRange`
      for pop; widen factors in `FlowerLodLobes` if low-LOD petals look chunky. HUD: the "meadow LOD" line (full / low / far counts and vertex totals).

## Softness (`GrassSoftFeature`, `Shaders/GrassSoft.shader`)
A light blur that hides how crisp simulated blades are. It is the wind's own motion blur: motion vector minus the camera's part
(from depth), over a fixed shutter time (movement / frame time x shutter), so 30, 60 and 120 fps look alike, a lag spike does not
grow it and turning or walking blurs nothing. Plus a sub-pixel softening of blade edges that grows out to 25 m.
Which pixels: the MotionVectors passes write stencil bits into the *motion* depth buffer, whose stencil nobody else uses (Grass 64: movement +
edges, Shrub 32: movement only); creatures, trunks, ground and sky get none. A tap counts only if a plant in front sweeps over the
pixel, or the pixel is a moving plant and the tap lies behind it, so nothing in front of the grass is smeared.
Before TAA (event BeforeRenderingTransparents, after the sky's haze, before rain and water), which averages the 4 taps' noise.
No pass runs while it is off, at strength 0, in the Scene view or when no grass was drawn. `Z` on / off, `Shift+Z` sliders (this Play only; "keep"
writes them to the feature).

## Where the knobs live
| What | Where |
|---|---|
| blade size, lean, up blend, slope bend | `GrassSettings` Blade shape (lean and slope bend are baked at scatter) |
| clump size, warp, facing, pull, height, outskirts height, away tilt | `GrassSettings` Clumps |
| grass map, tile | `GrassSettings.grassMap`, `grassMapTile` |
| grass types, type map | `GrassSettings.types` (height/width/tilt/bend/tipYellow/clumpCellScale/density), `typeMap`, `typeMapTile` 64 |
| vertex rows | `vertexTipBias` 1.6 (1 = even rows) |
| LOD / thinning / fade (grass) | `highLodDistance` 14, `morphRange` 4, `shortBladeHeight` 0.3, `thinStart` 24, `fadeEnd` 70 |
| meadow LOD (straws / heads / stands / flowers / weeds) | `meadowLod`, `highLodDistance` 12-13, `farLodDistance` 16.5-22, `lodDither` 2 (weeds 1.5), `morphRange` 1.5 (weeds 1.25), `lowLod*` / `farLod*` strips (section 13) |
| pixel floor | `minBladePixels`, `maxPixelWiden` |
| occlusion | `occlusionCulling` (H), `occlusionDepthMargin` 1 m (per layer; try 0.5 / 0.25 with F2: smaller culls more behind crests, risk: grass revealed behind swaying grass), `bladeOcclusion` true (per-blade test over the slot test; F4 rows decide); `flipY` on GrassHiZFeature; GrassLab HUD: `dispatched slots`, `Hi-Z occluded`, `cull threads`, `blade test`, `margin`; F2 freeze cull |
| trample | `trampleRadius` (the viewer's GrassBender radius); every character with a `GrassBender` tramples (WIND.md); push and spring in WindSettings. GrassLab: B toggles 3 rolling test benders |
| shadows | `castShadows` (on), `shadowDistance` 25, `shadowFadeBand` 3, `shadowDepthOffset` 0.03, `shadowFakeStrength` 0.3; `receiveShadows` |
| specular, translucency, tip yellow, colour map | `Materials/Grass.mat`: `_Specular` 1.3, `_SpecNormalUp` 0.45, `_Translucency`, `_RootDarken`, `_TipYellow` 0.35, `_ColorTile` 25 |
| far ground colour | `Materials/GrassLabGround.mat`; `_FarMul` 0.85 on the ground material |
| near ground under the grass | `GrassLabGround.mat`: layer textures + tile sizes (`_SoilTile` 2, `_MudTile` 3, `_DryTile` 1.5, `_MossTile` 2 m), tints, coverage read (`_CoverageRange` (0.2, 0.9), `_CoverageWarp` (3 m period, 0.85 m amplitude), `_CoverageBlur` 1 m, `_CoverageNoise` 0.35, `_CoverageNoiseScale` 4 m, `_DryMixSoftness` 0.45), mud (`_MudAmount` 0.45, `_MudScale` 5, `_MudSoftness` 0.3), moss (`_MossAmount` 0.4, `_MossScale` 3.5, `_MossMinCoverage` 0.3), `_DryGrassMix` 0.7, `_HeightBlend` 0.3, `_UnderDarken` 0.6, matte (`_RoughnessMin` 0.85, `_RoughnessMul` 1.1, `_GroundSpecular` 0.35), `_NormalStrength` 1, `_AntiTile` on, `_TintVariation` 0.12, `_BiomeTint` 0.15, `_DepthNormalsTextured` off; coverage texel `GrassLab.coverageTexel` 0.1 m |
| thatch layer | `Config/GrassThatchSettings.asset` (height, density, `layerTint`, `layerOliveVariation`, `layerDryFraction`/`layerDryColor`, `layerTwinHeightVariation`, `highLodDistance` 14, `layerWindScale`, `layerSpecScale`, `baldDensityBoost`, `thinStart`/`fadeEnd`); `GrassLab.thatchTileMargin`; T toggles |
| straw layer | `Config/GrassStrawSettings.asset` (cluster cell/chance/radius/stems/tilt/colours, `types` kinds, `strawRoundness`, `strawWindMid`, `strawShadowMinWidth`); `Materials/GrassStraw.mat` (`_Specular` 1.2, `_Translucency` 0.25, `_SpecNormalUp` 0.15); Y toggles |
| tall-grass stands | `Config/GrassStandSettings.asset` + `GrassStandAwnSettings.asset` (patch cell/chance/radius, `clusterStemsPerM2`, `clusterEdgeHeight`, `clusterCoveragePreferred`, loose patches `clusterRagged`/`clusterFalloff`/`clusterStrayFraction`/`clusterStrayReach`, `strawSwayCoherence`/`strawSwayWave`, `types` kinds incl. pendants); I toggles |
| straw pendants / heads layer | per kind `pendantCount`/`Start`/`SplayDeg`/`Droop`/`Pedicel`/`Length`/`Width`/`Spread`/`Swing`/`Flutter`/`Curve`; per layer `pendantFlutterHz` and `highLodSegments` = 12 + 5 x the most pieces (`Config/GrassStrawHeadSettings.asset`); `clusterLegacyKinds` when appending kinds |
| flower layer | `Config/GrassFlowerSettings.asset` (patch cell/chance/radius/count, `clusterCoveragePreferred`, `clusterKindMix`, `clusterMixedPatchChance`, `flowerSizeScale` 1.3, flower look header, `types` kinds); `Materials/GrassFlower.mat`; U toggles |
| meadow weeds | `Config/GrassWeedSettings.asset` (patch cell/chance/radius/count, loose-patch knobs, `clusterCoveragePreferred` 0.2, `baldDensityBoost`, `types` kinds: `flowerHead` Plantain..WhiteClover, `clusterLegacyKinds` 4 / `clusterLegacyChance` 0.75 / `clusterLegacyMixed`, `weedLeafLength`/`weedLeafSag`/`weedRibs`/`weedSpikeRadius`/`weedSecondChance`, `flowerPetals` = leaves, `flowerCupDeg` = leaf rise, `flowerPetalWidth`, `flowerCentreSize` = spike share / fern stipe); `Materials/GrassFlower.mat`; P toggles |
| wind | `Config/WindSettings.asset` (WIND.md) |
| softness | `GrassSoftFeature` on `Assets/Settings/PC_Renderer.asset`, for every scene: `strength` 0.5 (scales the rest), `shutter` 1/15 s, `longest` 10 px, `edge` 1.2 px (at 1080p) |
| textures | `Tools~/GrassTextures/gen_grass_textures.py` (`python -I`, deterministic) |

## Rules
- Blade positions are world-keyed and `precise`; Forward, DepthOnly and DepthNormals must stay position-identical:
  run `python Tools~/ShaderParity/shader_parity.py Grass` after shader edits.
- Keep the C# mirrors (`GrassBladeCpu`, `GrassClumpCpu`, `GrassTypeCpu`, `GrassHiZCpu`: `IsOccluded`, `IsOccludedBox` / `BladeBox`, and the slot test `IsSlotOccluded` = `CSSlotCull`) in sync with the HLSL.
- D3D11: an indirect-args buffer has no raw/structured view (counters are mirrored in a structured buffer and CopyBuffer'd).
- Look checklist and the UNRUN Editor tests: docs/grass-research/2026-12-21-LOOK-CHECKLIST.md (parent repo).
