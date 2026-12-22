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

9. **Straw layer** (`GrassSettings.strawLayer` -> `Config/GrassStrawSettings.asset`, material `Materials/GrassStraw.mat`, keyword
   `_GRASS_STRAW`): upright round stems with nodes and heads, in tufts. Lab only (**Y** toggles).
   - **Variant:** `#pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER` (exclusive). The grass variant's DXBC is byte-identical to
     the thatch v2 build (output-identical for the main layer since the look pass); straw maths exist only in the straw variant. Straw look knobs that are material properties live on GrassStraw.mat
     (`_Translucency` 0.25, `_Specular` 1.2, `_SpecNormalUp` 0.15, `_RootDarken` 0, `_FarFlatten` 0.6, `_TipYellow` 0).
   - **Cluster scatter** (`clusterCellSize` > 0 turns it on, `_GrassCluster.x`): centres on a jittered world grid (cell hash + `layerSeed`);
     the one triangle whose grid-plane projection holds the centre emits all of its stems (canonical edge-ownership test, so exactly one
     owner, also across tiles). Cell 3.5 m, chance 0.5 x bald boost (`baldDensityBoost` 1.2), radius 0.12-0.3 m, 6-20 stems (denser
     toward the centre), tilt 0.04 centre .. 0.42 edge, per-cluster height x (1 +- 0.25), `clusterColorVariation` 0.8 between
     `clusterGreenColor` and `clusterBleachColor`, `clusterBiomeTint` 0.25. CSMeasure is skipped in cluster mode.
   - **Stem:** `bladeHeight` 0.75, `bladeWidth` 5 mm, 12 segments (`highLodSegments`, 25 vertices; rows sit on each node and over the head),
     round tube normals rebuilt per pixel, wind on the top third (`strawWindMid` 0.2), `layerWindScale` 0.6, sway 25 % slower.
     Fade: thin 20, end 30; shadows within 25 m, stems drawn at least `strawShadowMinWidth` 1.5 cm wide in the caster.
   - **Kinds** (`types[i]`, `density` = per-cluster pick weight, one kind per cluster): wheat ear (0.3), dry reed (0.25, 1.3x tall, no
     head), foxtail (0.3, back-lit cylinder head), broken straw (0.15, folds ~105 deg at a node, fans wide); meadow pass Task 2 added
     nodding oat (0.22, 8 spikelets on pedicels from the top 30 %), reed plume (0.12, 1.55x tall, 8 feathery branches hanging to one
     side over the nod), foxtail barley (0.18, a short ear with 8 long silky awns), timothy (0.2, 1.3x tall, long upright cylinder).
     Colours are baked into the record (base = stem, tip = head). The weights renormalise (sum 1.0 -> 1.72): the same cells keep their
     tufts (chance 0.5 -> 0.56 only adds cells), but a tuft can now pick another kind.
   - **Pendant pieces** (meadow pass Task 2, `GrassType.pendant*`, `_GrassKindPendant*`): a strip of 12 + 5n segments
     (`GrassSystem.StrawPendantSegments`; straw heads 62 = 10 pieces) draws the stem on its first 12 segments (the old 12-segment rows; row 12
     zero-width) and then n pieces of 5 rows, each starting and ending in a zero-width row (zero-area joins, as the flower lobes). A piece:
     attachment on the stem's own centre line at its t (same sway, control points, nodes), a pedicel at the splay angle that loses its
     rise and sags by the droop, a body (spikelet / plume branch / awn) hanging toward lerp(splay, down, droop), curved, swung by the
     stem's wind push + sway x `pendantSwing` and fluttering across (`pendantFlutterHz`, amplitude 30 % calm + wind + gust); gravity is
     world (planet) up. Lengths shrink with the stem's fade, widths widen with it; bodies are never under 0.35 px. Rows of kinds without
     pieces (and unused pieces) go to the root in `BuildBladeAt` (zero area, no work). The 3-segment shadow strip is all stem; layers with pieces use `shadowFullStrip`. A kind's count is clamped to the strip's room.
     CPU mirror: `GrassBladeCpu.StrawPiecePoint`.
   - **Limits:** `GRASS_CLUSTER_MAX_CELLS` 8: a triangle wider than 8 cells (28 m) silently drops clusters; ownership assumes shared-edge
     vertices are bitwise identical (true for lab tiles; chunks with inexact origins or planet frames can double or drop a tuft ~1e-6
     per cluster). Stems sit on the owning triangle's plane (1 cm sunk), so on strongly curved ground outer roots can float or sink a few cm.
   - Pool 48 x 4096 x 32 B = 6 MB. Stats line in the F1 HUD.

10. **Flower layer** (`GrassSettings.flowerLayer` -> `Config/GrassFlowerSettings.asset`, material `Materials/GrassFlower.mat`, keyword
    `_GRASS_FLOWER`): simple procedural flowers in patches. Lab only (**U** toggles).
    - **Patch scatter** (`clusterCellSize` 5, `clusterOwnEachStem` on, `_GrassCluster4.x`): like clusters, but every triangle whose bounds
      reach the patch disc tests each stem's own root and emits those inside it, so roots lie on the real ground (no float on hills).
      Chance 0.9 (meadow pass Task 3, was 0.6: the keep test is monotone, so every old patch stays), radius 0.5-1.5 m, 5-30 flowers,
      `clusterKindMix` 0.1 (10 % re-picked to another kind), `clusterMixedPatchChance` 0.2 (a fifth of the patches re-pick half their
      stems: mixed patches), `clusterLegacyKinds` 4 + `clusterLegacyChance` 0.6 (fix round 1: the patches the 0.6 chance kept stay exactly
      as they were - kind, stems, re-picks; the patches the raise added take the appended kinds and are the only mixed ones), coverage preference: a Gaussian
      around main coverage `clusterCoveragePreferred` 0.55, width 0.3, floor 15 % of chance. `layerSeed` 3, no bald boost.
    - **Head:** the strip is the stem (5 segments) plus 12 lobes of 5 rows (petal, disc, pedicel, leaf; unused lobes collapse to zero area):
      65 segments, 131 vertices (`highLodSegments` cap 65). `shadowFullStrip` makes the shadow bin use the full strip. Heads face up, turn
      35 % toward the sun, nod with the stem tip, bob (0.04 rad calm + 0.16 at full wind, 1.3 Hz); from 4 m they turn up to 40 % toward the
      camera (fully by 16 m) so far heads read as dots. Flat parts are two-sided (normal mirrored per pixel).
    - **Stems:** 0.52 m, 3.5 mm, stiff (`layerWindScale` 0.75, sway 15 % slower), `minBladePixels` 0, thin 24, end 32 (one LOD), shadows within 20 m.
    - **Kinds:** daisy (0.35; 11 strap petals, yellow disc, 20 % pink tips), buttercup (0.30; 5 petal glossy cup), violet cluster (0.20; three
      small crossed-disc balls), clover (0.15; ball of 6 crossed discs over 3 leaflets). Ball heads shade like spheres via a per-vertex view bulge
      (`flowerBallBulge` 0.8). Meadow pass Task 3 (`FlowerHead` 4-7, own branches of `GrassFlowerHeadPt`; the old four unchanged):
      dandelion (0.18; 8 + 3 blunt strap florets in two rings over a domed disc; 25 % seed clocks = a white ball of six crossed radial discs
      with five filaments poking out, `flowerAccentChance` = clock chance, accent colour = the clock), poppy (0.15; four broad blunt petals
      as a cup, an outer and a higher inner pair, dark basal blotches and stamens, a green capsule; 30 % nodding buds = a two-pedicel hook
      and a hanging green ovoid, `flowerAccentChance` = bud chance), cornflower (0.14; nine funnel florets with a lopsided tooth, random
      length/flare, dark purple centre, green involucre below), yarrow (0.13; flat umbel of nine domed floret-cluster discs, white to cream
      per cluster, three rays below; `flowerPetalWidth` = a cluster's radius). Profiles: `kGrassStrapR/W`, `kGrassPoppyR/W`,
      `kGrassFunnelR/W/S` (zero width at both ends, so the lobe joins stay zero-area), drawn by `GrassFlowerPetalT`. Size: `flowerSizeScale`
      1.3 x every head radius (one knob, in `GrassSystem.FlowerUniforms`); stems `bladeHeight` 0.59 m (was 0.52).
    - **Limits:** ~0.37 flowers/m^2 expected (meadow pass Task 3; was 0.25); worst case 1.08/m^2 x 131 = under 20 % of the grass's vertices (was 15 %). Shadows add the same again: with `shadowFullStrip` every flower within 20 m casts a 131-vertex strip per shadow cascade.
      The patch keep test reads coverage at the centre only. `GrassPatchKept` assumes world-Y up (derive up from the patch centre before TerrainGrass
      draws flowers on a curved world). Ownership is in the grid plane, so overhanging ground can own a root twice. ShadowCaster does not apply the far
      camera turn. Pool 48 x 1024 x 32 B = 1.5 MB.

11. **Tall-grass stands** (`GrassSettings.standLayer` -> `Config/GrassStandSettings.asset` and `standAwnLayer` ->
    `Config/GrassStandAwnSettings.asset`, `Materials/GrassStraw.mat`, meadow pass Task 2): dense patches of wheat-like stems that cover
    areas like a small wild cereal field. Lab only (**I** toggles both).
    - Patch mode: cell 11 m, radius 1.5-2.5 m, `clusterStemsPerM2` (the stem count follows the disc's area, x 0.85-1.15, clamped to
      `clusterStems`; cap `GrassSettings.MaxClusterStems` 1000), `clusterEdgeHeight` 0.55 (full height to 55 % of the radius, then a
      smooth fall), bald boost 0.5 x a coverage preference around 0.35 (width 0.35: bald to medium cover), tilt 0.03-0.1.
    - Wheat stands: wheat (0.7, nodding ear) and rye (0.3, slender ear, taller), 35 stems/m^2, chance 0.6, the plain 12-segment strip
      (25 vertices), `layerSeed` 5, slot 8192. Awned stands: barley (0.55, heavy nod, 5 long awns), bearded wheat (0.3, 5 short awns),
      wild oat (0.15, 5 spikelets), 30 stems/m^2, chance 0.2, 37 segments (75 vertices), `layerSeed` 7, slot 6400. Per patch ripeness:
      head colour toward `flowerPetalColor2`. 12 % of stems re-picked to another kind of the layer.
    - Sway together: `strawSwayCoherence` 0.75: every stem shares one bob and one flutter frequency (no drift) and a phase that
      drifts over the ground (`strawSwayWave` 0.06 cycles/m) + 25 % per-stem; the WindField gusts move them as one. Straws: 0.
    - Bladeheight 0.95 m x kind, thin 26, end 36, shadows (full strip) within 20 m.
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
    - **Drawn by the flower variant:** head types 8-11 (`FlowerHead.Plantain`, `DandelionRosette`, `Fern`, `Sorrel`) of the same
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
    - **Kinds:** plantain (0.34; 7 broad oval ribbed leaves, 5 veins, a thin green-brown spike on a 30 cm stalk, 45 % a second stalk, 40 %
      ripe-brown spikes), dandelion leaf rosette (0.28; 6 flat runcinate leaves of two segments each - a back-hooked tooth, the sinus as
      the join (both rows the same point with a 0.1 midrib wing, the join quad zero-area), an arrow-head end lobe; no stalk: its stem rows sit on the root), small fern (0.2; an arching 34 cm frond of 6
      pinna pairs above a bare stipe - one 5-row lobe is a whole pair across the rachis - and 85 % a second frond of 5 pairs on its own
      rachis lobe), sorrel (0.18; 3 arrow leaves rising steeply, a 52 cm stalk reddening into a panicle of 8 rust seed branches, 35 % darker
      ripe). Colours: `strawColor` the stalk, `headColor` -> `flowerPetalColor2` the leaves (per patch), `flowerCentreColor` the spike /
      seeds, `flowerAccentColor` ripe. Per kind `weedLeafLength`, `weedLeafSag`, `weedRibs` (veins drawn per pixel from u across the
      strip, so they converge at the leaf's ends; anti-aliased, gone with the far flatten), `weedSpikeRadius`, `weedSecondChance`
      (`_GrassWeedKind`); a weed's `_GrassFlowerKind.y` is its leaf length.
    - **Patches:** cell 2.8 m, chance 0.75 x bald boost 0.8 x a coverage preference around 0.2 (width 0.3: bald to thin cover), radius
      0.35-1 m, 3-12 plants, loose (ragged 0.4, falloff 0.5, 35 % strays out to 2.5 x the radius), 25 % re-picked kinds, 30 % mixed
      patches, `layerSeed` 8. `upBlend` 0.4 (rosettes follow the ground more than flowers).
    - **Distance / budget:** thin 14, end 22 (one LOD), shadows (full strip) within 12 m, pool 48 x 1024 x 32 B = 1.5 MB. Worst case (every
      cell a 12-plant patch) 1.53 plants/m^2 x 131 vertices = 22 % of the grass's vertices (`WeedAsset_LowNearOnlyAndCheap`); expected
      ~0.3/m^2 where the grass is thin, far fewer in dense cover. The cull's per-blade Hi-Z sphere (1.25 x record height) must hold the
      rosette's leaves: rosette kinds keep a record height above the capped leaf reach (plantain heightScale 0.9, dandelion rosette 1.05;
      the asset test models +-15 % per plant and per leaf and the widen cap).
    - **Limits:** rosettes lie on the root triangle's interpolated ground normal (a plane), so on curved ground leaf tips can lift
      or touch a little; the dandelion rosette's empty stem rows still run (12 vertices at the root). No CPU mirror of the weed geometry (as the flower heads).

13. **Meadow LOD** (meadow pass Task 6, `GrassSettings.meadowLod`; every straw / stand / straw-head / flower / weed layer): three
    levels, each its own strip, index range and indirect args (`GrassSystem.LodCount` 3; CSCull bin 2 = far, grass never fills it
    and skips its draw; grass / thatch allocate no far region, `_ShadowRegion` 2). Full within `highLodDistance`, low to `farLodDistance`, far to `fadeEnd`; each plant's switches are
    moved by `lodDither` x (its hash - 0.5) (`GRASS_LOD_DITHER_SALT`, the same in CSCull and Grass.shader) and over `morphRange`
    before its own switch it morphs into the next level (dropped pieces / lobes narrow to zero width, kept ones widen, a 5-row
    straw piece's rows 1 and 3 slide onto the 3-row kite's edges), so the switch is exact. Low / far strip = `*LodStemSegments`
    stem segments + `*LodPieces` pieces of `*LodPieceRows` rows (3 = the full piece's rows 0, 2, 4). Straw pendants: an evenly
    spaced subset of the full pieces, widened sqrt(full / kept). Flower / weed lobes: `GrassSystem.FlowerLodLobes` per head type
    (centre disc + evenly spaced petals / florets widened by their share; balls keep crossed discs; seed clocks / poppy buds have
    their own maps; weeds keep the spike / panicle and evenly spaced leaves or pinna pairs, the dandelion rosette both segments of
    a leaf), packed into `_GrassFlowerLod(Alt)`; at most `MaxLodLobes` 4. 4-to-7-segment straw stems give the seed head 2 rows (`GrassStrawHeadSegsOf`), the middle one raised so the head keeps the 4-row profile area (`GrassStrawHeadNodeP`), morphed at the same t. Shadows: `shadowFullStrip` layers cast the low strip, the plain straws the far 4-segment stem
    (a 2-row seed head). Strips (vertices full / low / far) and distances: straws 25/11/9 at 12.5/20 m, straw heads 125/35/21 at 12.5/21, wheat stands 25/11/9 at 12.5/21, awned stands 75/29/15 at 13/22, flowers 131/35/25 at 12.5/21, weeds 131/35/31 at 12/16.5 (centred dither 2 m, weeds 1.5; morph 1.5 m, weeds 1.25): full detail to at least 10 m for every plant. Lab view about -45..-63 % vertex invocations per layer (`Lod_StripCountsPerLayer`; report
    `.superpowers/sdd/2026-12-22-meadow-variety-ground-blend/task-6-report.md`). Grass and thatch: unchanged (DXBC identical).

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
| thatch layer | `Config/GrassThatchSettings.asset` (height, density, `layerTint`, `layerOliveVariation`, `layerDryFraction`/`layerDryColor`, `layerTwinHeightVariation`, `highLodDistance` 14, `layerWindScale`, `layerSpecScale`, `baldDensityBoost`, `thinStart`/`fadeEnd`); `GrassLab.thatchTileMargin`; T toggles |
| straw layer | `Config/GrassStrawSettings.asset` (cluster cell/chance/radius/stems/tilt/colours, `types` kinds, `strawRoundness`, `strawWindMid`, `strawShadowMinWidth`); `Materials/GrassStraw.mat`; Y toggles |
| tall-grass stands | `Config/GrassStandSettings.asset` + `GrassStandAwnSettings.asset` (patch cell/chance/radius, `clusterStemsPerM2`, `clusterEdgeHeight`, `clusterCoveragePreferred`, `strawSwayCoherence`/`strawSwayWave`, `types` kinds incl. pendants); I toggles |
| straw pendants | per kind `pendantCount`/`Start`/`SplayDeg`/`Droop`/`Pedicel`/`Length`/`Width`/`Spread`/`Swing`/`Flutter`/`Curve`; per layer `pendantFlutterHz` and `highLodSegments` = 12 + 5 x the most pieces (`Config/GrassStrawHeadSettings.asset`); `clusterLegacyKinds` when appending kinds |
| flower layer | `Config/GrassFlowerSettings.asset` (patch cell/chance/radius/count, `clusterCoveragePreferred`, `clusterKindMix`, flower look header, `types` kinds); `Materials/GrassFlower.mat`; U toggles |
| meadow weeds | `Config/GrassWeedSettings.asset` (patch cell/chance/radius/count, loose-patch knobs, `clusterCoveragePreferred` 0.2, `baldDensityBoost`, `types` kinds: `flowerHead` Plantain..Sorrel, `weedLeafLength`/`weedLeafSag`/`weedRibs`/`weedSpikeRadius`/`weedSecondChance`, `flowerPetals` = leaves, `flowerCupDeg` = leaf rise, `flowerPetalWidth`, `flowerCentreSize` = spike share / fern stipe); `Materials/GrassFlower.mat`; P toggles |
| wind | `Config/WindSettings.asset` (WIND.md) |
| textures | `Tools~/GrassTextures/gen_grass_textures.py` (`python -I`, deterministic) |

## Rules
- Blade positions are world-keyed and `precise`; Forward, DepthOnly and DepthNormals must stay position-identical:
  run `python Tools~/ShaderParity/shader_parity.py Grass` after shader edits.
- Keep the C# mirrors (`GrassBladeCpu`, `GrassClumpCpu`, `GrassTypeCpu`, `GrassHiZCpu`) in sync with the HLSL.
- D3D11: an indirect-args buffer has no raw/structured view (counters are mirrored in a structured buffer and CopyBuffer'd).
- Look checklist and the UNRUN Editor tests: docs/grass-research/2026-12-21-LOOK-CHECKLIST.md (parent repo).     broken straw (0.15, folds ~105 deg at a node, fans wide), timothy (0.2, meadow pass Task 2: 1.3x tall, long upright cylinder).
     Colours are baked into the record (base = stem, tip = head). `clusterLegacyKinds` 4: a tuft keeps its old kind (same hash) with
     probability 1.0 / 1.2 and otherwise becomes timothy (`GrassPickClusterKind`); chance 0.5 -> 0.56 only adds cells.
   - **Straw heads layer** (`GrassSettings.strawHeadLayer` -> `Config/GrassStrawHeadSettings.asset`, same material, drawn and toggled
     with the straws): the kinds with hanging pieces, so only they pay the long strip (62 segments, 125 vertices): nodding oat (8
     spikelets on pedicels from the top 30 %), reed plume (1.55x tall, 10 narrow feathery branches hanging to one side over the nod),
     foxtail barley (a short ear with 8 long silky awns). Cell 4.5 m, chance 0.4, 6-16 stems, `layerSeed` 6, full-strip shadows
     within 15 m.
   - **Pendant pieces** (meadow pass Task 2, `GrassType.pendant*`, `_GrassKindPendant*`): a strip of 12 + 5n segments
     (`GrassSystem.StrawPendantSegments`; straws 52 = 8 pieces) draws the stem on its first 12 segments (the old 12-segment rows; row 12
     zero-width) and then n pieces of 5 rows, each starting and ending in a zero-width row (zero-area joins, as the flower lobes). A piece:
     attachment on the stem's own centre line at its t (same sway, control points, nodes), a pedicel at the splay angle that loses its
     rise and sags by the droop, a body (spikelet / plume branch / awn) hanging toward lerp(splay, down, droop), curved, swung by the
     stem's wind push + sway x `pendantSwing` and fluttering across (`pendantFlutterHz`, amplitude 30 % calm + wind + gust); gravity is
     world (planet) up. Lengths shrink with the stem's fade, widths widen with it; bodies are never under 0.35 px. Rows of kinds without
     pieces (and unused pieces) go to the root in `BuildBladeAt` (zero area, no work). The 3-segment shadow strip is all stem, so the
     straw layer's pieces cast nothing (its old kinds' casters are unchanged); the stands use `shadowFullStrip`.
     CPU mirror: `GrassBladeCpu.StrawPiecePoint`.
   - **Limits:** `GRASS_CLUSTER_MAX_CELLS` 8: a triangle wider than 8 cells (28 m) silently drops clusters; ownership assumes shared-edge
     vertices are bitwise identical (true for lab tiles; chunks with inexact origins or planet frames can double or drop a tuft ~1e-6
     per cluster). Stems sit on the owning triangle's plane (1 cm sunk), so on strongly curved ground outer roots can float or sink a few cm.
   - Pool 48 x 4096 x 32 B = 6 MB. Stats line in the F1 HUD.

10. **Flower layer** (`GrassSettings.flowerLayer` -> `Config/GrassFlowerSettings.asset`, material `Materials/GrassFlower.mat`, keyword
    `_GRASS_FLOWER`): simple procedural flowers in patches. Lab only (**U** toggles).
    - **Patch scatter** (`clusterCellSize` 5, `clusterOwnEachStem` on, `_GrassCluster4.x`): like clusters, but every triangle whose bounds
      reach the patch disc tests each stem's own root and emits those inside it, so roots lie on the real ground (no float on hills).
      Chance 0.9 (meadow pass Task 3, was 0.6: the keep test is monotone, so every old patch stays), radius 0.5-1.5 m, 5-30 flowers,
      `clusterKindMix` 0.1 (10 % re-picked to another kind), `clusterMixedPatchChance` 0.2 (a fifth of the patches re-pick half their
      stems: mixed patches), `clusterLegacyKinds` 4 + `clusterLegacyChance` 0.6 (fix round 1: the patches the 0.6 chance kept stay exactly
      as they were - kind, stems, re-picks; the patches the raise added take the appended kinds and are the only mixed ones), coverage preference: a Gaussian
      around main coverage `clusterCoveragePreferred` 0.55, width 0.3, floor 15 % of chance. `layerSeed` 3, no bald boost.
    - **Head:** the strip is the stem (5 segments) plus 12 lobes of 5 rows (petal, disc, pedicel, leaf; unused lobes collapse to zero area):
      65 segments, 131 vertices (`highLodSegments` cap 65). `shadowFullStrip` makes the shadow bin use the full strip. Heads face up, turn
      35 % toward the sun, nod with the stem tip, bob (0.04 rad calm + 0.16 at full wind, 1.3 Hz); from 4 m they turn up to 40 % toward the
      camera (fully by 16 m) so far heads read as dots. Flat parts are two-sided (normal mirrored per pixel).
    - **Stems:** 0.52 m, 3.5 mm, stiff (`layerWindScale` 0.75, sway 15 % slower), `minBladePixels` 0, thin 24, end 32 (one LOD), shadows within 20 m.
    - **Kinds:** daisy (0.35; 11 strap petals, yellow disc, 20 % pink tips), buttercup (0.30; 5 petal glossy cup), violet cluster (0.20; three
      small crossed-disc balls), clover (0.15; ball of 6 crossed discs over 3 leaflets). Ball heads shade like spheres via a per-vertex view bulge
      (`flowerBallBulge` 0.8). Meadow pass Task 3 (`FlowerHead` 4-7, own branches of `GrassFlowerHeadPt`; the old four unchanged):
      dandelion (0.18; 8 + 3 blunt strap florets in two rings over a domed disc; 25 % seed clocks = a white ball of six crossed radial discs
      with five filaments poking out, `flowerAccentChance` = clock chance, accent colour = the clock), poppy (0.15; four broad blunt petals
      as a cup, an outer and a higher inner pair, dark basal blotches and stamens, a green capsule; 30 % nodding buds = a two-pedicel hook
      and a hanging green ovoid, `flowerAccentChance` = bud chance), cornflower (0.14; nine funnel florets with a lopsided tooth, random
      length/flare, dark purple centre, green involucre below), yarrow (0.13; flat umbel of nine domed floret-cluster discs, white to cream
      per cluster, three rays below; `flowerPetalWidth` = a cluster's radius). Profiles: `kGrassStrapR/W`, `kGrassPoppyR/W`,
      `kGrassFunnelR/W/S` (zero width at both ends, so the lobe joins stay zero-area), drawn by `GrassFlowerPetalT`. Size: `flowerSizeScale`
      1.3 x every head radius (one knob, in `GrassSystem.FlowerUniforms`); stems `bladeHeight` 0.59 m (was 0.52).
    - **Limits:** ~0.37 flowers/m^2 expected (meadow pass Task 3; was 0.25); worst case 1.08/m^2 x 131 = under 20 % of the grass's vertices (was 15 %). Shadows add the same again: with `shadowFullStrip` every flower within 20 m casts a 131-vertex strip per shadow cascade.
      The patch keep test reads coverage at the centre only. `GrassPatchKept` assumes world-Y up (derive up from the patch centre before TerrainGrass
      draws flowers on a curved world). Ownership is in the grid plane, so overhanging ground can own a root twice. ShadowCaster does not apply the far
      camera turn. Pool 48 x 1024 x 32 B = 1.5 MB.

11. **Tall-grass stands** (`GrassSettings.standLayer` -> `Config/GrassStandSettings.asset`, `Materials/GrassStraw.mat`, meadow pass
    Task 2): large dense patches of wheat-like stems that cover areas like a small wild cereal field. Lab only (**I** toggles).
    - Patch mode: cell 11 m, chance 0.6 x bald boost 0.5 x a coverage preference around 0.35 (width 0.35: bald to medium cover), radius
      1.5-3.2 m, `clusterStemsPerM2` 12 (the stem count follows the disc's area, clamped 40-360), `clusterEdgeHeight` 0.55 (full height
      to 55 % of the radius, then a smooth fall), 12 % of stems re-picked to another kind, tilt 0.03-0.1, `layerSeed` 5.
    - Kinds: wheat (0.55, nodding ear), bearded wheat (0.2, 5 short awns), barley (0.13, heavy nod, 5 long awns), wild oat (0.12,
      5 spikelets). Stems 0.95 m x kind (0.84-1.03 m), 4.5 mm; per patch ripeness: head colour toward `flowerPetalColor2`.
    - Sway together: `strawSwayCoherence` 0.75 pulls every stem's bob/flutter toward one frequency and a phase that drifts over the
      ground (`strawSwayWave` 0.06 cycles/m); the WindField gusts move them as one. Straw layer: 0 (unchanged).
    - 37 segments (75 vertices), thin 26, end 36, shadows (full strip) within 20 m, pool 48 x 4096 x 32 B = 6 MB.
    - Limits: GRASS_CLUSTER_MAX_CELLS 8 is far away (a 1 m triangle + 6.4 m reach over 11 m cells is 1-2 cells); per-triangle scatter cost
      is up to ~4 patches x 360 stems x 2 passes of hashes (once per tile). Ownership as the flowers (grid plane, world-Y up).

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
| thatch layer | `Config/GrassThatchSettings.asset` (height, density, `layerTint`, `layerOliveVariation`, `layerDryFraction`/`layerDryColor`, `layerTwinHeightVariation`, `highLodDistance` 14, `layerWindScale`, `layerSpecScale`, `baldDensityBoost`, `thinStart`/`fadeEnd`); `GrassLab.thatchTileMargin`; T toggles |
| straw layer | `Config/GrassStrawSettings.asset` (cluster cell/chance/radius/stems/tilt/colours, `types` kinds, `strawRoundness`, `strawWindMid`, `strawShadowMinWidth`); `Materials/GrassStraw.mat`; Y toggles |
| tall-grass stands | `Config/GrassStandSettings.asset` (patch cell/chance/radius, `clusterStemsPerM2`, `clusterEdgeHeight`, `clusterCoveragePreferred`, `strawSwayCoherence`/`strawSwayWave`, `types` kinds incl. pendants); I toggles |
| straw pendants | per kind `pendantCount`/`Start`/`SplayDeg`/`Droop`/`Pedicel`/`Length`/`Width`/`Spread`/`Swing`/`Flutter`/`Curve`; per layer `pendantFlutterHz` and `highLodSegments` = 12 + 5 x the most pieces |
| flower layer | `Config/GrassFlowerSettings.asset` (patch cell/chance/radius/count, `clusterCoveragePreferred`, `clusterKindMix`, flower look header, `types` kinds); `Materials/GrassFlower.mat`; U toggles |
| wind | `Config/WindSettings.asset` (WIND.md) |
| textures | `Tools~/GrassTextures/gen_grass_textures.py` (`python -I`, deterministic) |

## Rules
- Blade positions are world-keyed and `precise`; Forward, DepthOnly and DepthNormals must stay position-identical:
  run `python Tools~/ShaderParity/shader_parity.py Grass` after shader edits.
- Keep the C# mirrors (`GrassBladeCpu`, `GrassClumpCpu`, `GrassTypeCpu`, `GrassHiZCpu`) in sync with the HLSL.
- D3D11: an indirect-args buffer has no raw/structured view (counters are mirrored in a structured buffer and CopyBuffer'd).
- Look checklist and the UNRUN Editor tests: docs/grass-research/2026-12-21-LOOK-CHECKLIST.md (parent repo).
