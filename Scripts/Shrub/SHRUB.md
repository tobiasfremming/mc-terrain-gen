# Procedural hazel shrub

A hazel-like multi-stem shrub grown with the project's L-system, drawn with its own shader and moved by the scene's
Ghost-of-Tsushima wind field. Offline-verified only (tests UNRUN, nothing seen in the Editor). Plan and spec:
`docs/superpowers/plans|specs/2026-12-22-procedural-shrub*.md`. Place it with `GrassLab` (J, K).

## Pipeline

1. **Species** (`Config/Shrub/HazelShrub.asset`, `ShrubSpecies`): grammar ref (`HazelShrubGrammar.asset`), six variant seeds
   (11, 23, 37, 41, 59, 73), build knobs (`ShrubBuildSettings`), look knobs (bark/leaf colours, translucency, teeth).
2. **Build** (`ShrubBuild.Build(species, seed)`, CPU, once per shrub): grammar -> skeleton -> branch table, leaf volumes,
   leaf records, bark mesh + two bark LOD meshes. Deterministic per seed.
3. **Renderer** (`ShrubRenderer`, a MonoBehaviour): uploads the tables, steps the wind once per frame (LateUpdate,
   `ShrubWind.compute` CSStep), and per camera (`beginCameraRendering`) culls leaves (CSLeafCull) and draws:
   bark (one LOD, or two cross-fading), near and far leaf strips (indirect, no shadows) and one ShadowsOnly draw of the casters.
4. **Shader** (`Shaders/Shrub.shader`): bark, and leaves with keyword `_SHRUB_LEAF`. Passes: Forward, ShadowCaster, DepthOnly,
   DepthNormals (SSAO needs it), MotionVectors. Both read the same frames the compute wrote, so bark and leaves move as one.

## Data layouts (std430; mirrors in `ShrubData.cs` and `Shaders/Compute/ShrubCommon.hlsl`)

- `ShrubSegment` 80 B: pivot+length, axis+r0, side+r1, wind (stiffness, arc length, hash, t on parent), parent, level,
  chainDepth, axisStart. Parents first; sorted by chain depth (`DepthStart` ranges). Levels 0 stem, 1 branch, 2 twig,
  3 volume leader twig, 4 volume side twig.
- `ShrubLeafVolume` 80 B: centre+radius, radii (side, up, along), rotation, attach point, attach segment, first leaf, count, hash.
- `ShrubLeaf` 32 B: volume+thinning rank, twig segment+t, local position, size+petiole (f16), octahedral tip direction, roll+hash.
  Grouped by volume. The petiole base lies on its twig, so leaves are pinned to it.
- Runtime state: segment springs 48 B, segment frames 96 B (q0, q1, pivot, now and previous), volume state 96 B,
  visible-leaf lists 3 x N x 4 B, 17 counter words (3 x 5 args + frustum culled + occluded). About 0.46 MB per shrub plus three bark meshes.
- Bark streams: POSITION, NORMAL, TANGENT, UV0 (metres around / along, girth), UV1 (segment id, t, level). UVs are metres: the shader divides by `barkTileMetres`.

## Wind model

One damped spring per segment (rotation vector about its pivot, in the parent's frame), parents-first composition in a single
one-group dispatch (a barrier between chain depths). Frequency, bend and trample rise up the hierarchy:

| level | 0 stem | 1 branch | 2 twig | 3 leader | 4 side twig |
|---|---|---|---|---|---|
| Hz | 0.90 | 1.55 | 2.45 | 3.40 | 4.20 |
| damping | 0.20 | 0.16 | 0.13 | 0.11 | 0.11 |
| bend rad/m | 0.12 | 0.40 | 0.80 | 0.90 | 1.10 |
| trample rad/segment | 0.05 | 0.10 | 0.18 | 0.22 | 0.22 |

Target bend = cross(axis, wind) x bend x length x (1 - 0.55 stiffness) x lean x (1 + 0.7 gust), lean = 1 - exp(-U^2/81), plus
buffeting sines, plus trample from `GrassBender` (up to 8, height-faded). Targets clamp to 0.45 rad. Volumes have their own spring
(1.9 Hz): wind bend plus inertia of the attach point, applied to the volume's twigs in proportion to their distance from the attach
point, so clusters bend and stretch. Each leaf's body also streams on the downwind side, presses flat upwind and flutters more
toward the edge. A segment at parameter t moves by nlerp(q0, q1, t) about its pivot, so forks never open and leaves never detach.
Wind is sampled from WindCommon at each segment's middle and each volume centre; no wind field: the shrub stands still.
`ShrubWindModel.cs` is the CPU mirror (tests).

## Culling and LOD

- Leaves: per-volume distance thinning (`thinStart/thinEnd/keepFar`; kept leaves grow to keep the cover), frustum sphere test,
  Hi-Z against the grass pyramid (read only, Game cameras with `GrassHiZFeature`), near (18 verts) / far (10 verts) lists by
  `lodDistance` (dithered per leaf), shadow-caster list (frustum swept along the sun, within the shadow distance, no Hi-Z).
- Shading: flattens toward the volume normals (`farShading`), leaves turn toward the eye (`billboard`, zero near).
- Bark: three meshes (LOD1 about 1/3, LOD2 about 1/9 of the triangles) switched by distance to the shrub centre (`barkLodDistances`),
  cross-faded with complementary dithers over `barkLodFade` (both cast). LOD2 drops the volume twigs.
- A shrub no camera or sun can see skips the cull dispatch.

## Knobs

- `ShrubSpecies`: `build` (heightRange, radiusScale, ringSidesByLevel, lumpAmplitude, collar, rootFlare, volumeScale/Flatten/Ahead/Lift,
  twigsPerVolume, maxLeaves 1400, leavesPerSquareMetre 70), `barkTileMetres` 0.22, tints, `translucency` 0.55, `bladeWidthRatio` 0.82,
  `teethPerSide` 14, `yellowingFraction` 0.18, `damageFraction` 0.12.
- `ShrubRenderer`: `windScale`, `trampleScale`, `trampleHeight`, thinning, `lodDistance`, `farShading`, `billboard`, `barkLodDistances`,
  `barkLodFade`, `occlusionCulling`, `shadows`, `targetCamera`, `debugView`.
- Grammar: `Config/Shrub/HazelShrubGrammar.asset` (stem count, kinks, arch, laterals, volume markers).

## Debug view

`ShrubRenderer.debugView` (`_ShrubDebug` in the shader): 0 off, 1 colour by branch level (leaves green), 2 the wind response as
heat. GrassLab: **K** cycles it.

## Limits

- Standalone builds: assign the four references (species, wind compute, bark and leaf materials) on the GrassLab component; Play in the Editor finds them via AssetDatabase.
- Play mode only (no `[ExecuteAlways]`): nothing draws in Edit mode.
- The Scene view draws every shrub, culled for its own camera (no Hi-Z there); the reflection camera draws them too.
- Cameras share the buffers and rely on URP rendering cameras one after another.
- The shadow list comes from the drawing camera's own frustum swept along the sun (every camera culls for itself), so a shadow from far outside that view can be missing.
- The water reflection camera culls and draws the shrubs too (extra cull + draw per reflection render).
- Lab stats are read back from whichever camera culled last (the Scene view, if open), so they may not match the Game view.
- Wind above about 30 m/s reads as a storm (volume twig tips reach about 100 degrees).
- Bark up to about 37k triangles per shrub at LOD0; leaves 1400 at most. GPU cost not measured.
- No scatter, no impostor: this is the lab shrub, six at fixed seeds.
