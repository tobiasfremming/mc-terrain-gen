# Procedural hazel shrub

A hazel-like multi-stem shrub grown with the project's L-system, drawn with its own shader and moved by the scene's
Ghost-of-Tsushima wind field. Offline-verified only (tests UNRUN, nothing seen in the Editor). Plan and spec:
`docs/superpowers/plans|specs/2026-12-22-procedural-shrub*.md`. Place it with `GrassLab` (J, K).
Drawn two ways (GrassLab F3): six `ShrubRenderer`s (the original path, status quo and the F3 baseline) or one instanced
`ShrubSystem` (shrub GPU system plan, `docs/superpowers/plans|specs/2026-12-22-shrub-gpu-system-and-occlusion*.md`) with
the instanced mesh bark or procedural tube bark. The ShrubRenderer stays the default until the user's F4 sweep says otherwise.

## Pipeline

1. **Species** (`Config/Shrub/HazelShrub.asset`, `ShrubSpecies`): grammar ref (`HazelShrubGrammar.asset`), six variant seeds
   (11, 23, 37, 41, 59, 73), build knobs (`ShrubBuildSettings`), look knobs (bark/leaf colours, translucency, teeth).
2. **Build** (`ShrubBuild.Build(species, seed)`, CPU, once per shrub): grammar -> skeleton -> branch table, leaf volumes,
   leaf records, bark mesh + two bark LOD meshes. Deterministic per seed.
3. **Renderer** (`ShrubRenderer`, a MonoBehaviour; the F3 baseline, deleted with `ShrubWind.compute` once the user signs off the ShrubSystem): uploads the tables, steps the wind once per frame (LateUpdate,
   `ShrubWind.compute` CSStep), and per camera (`beginCameraRendering`) culls leaves (CSLeafCull) and draws:
   bark (one LOD, or two cross-fading), near and far leaf strips (indirect, no shadows) and one ShadowsOnly draw of the casters.
3b. **ShrubSystem** (a plain class, one per species; section below): the same build per variant, every instance through one
   wind dispatch, one cull command buffer and one indirect draw per pass / bin.
4. **Shader** (`Shaders/Shrub.shader`): bark, and leaves with keyword `_SHRUB_LEAF`; the ShrubSystem paths add
   `_SHRUB_INSTANCED` (instance + slot frames from the part list) and `_SHRUB_TUBE` (procedural tubes; implies the instanced
   data path). The `''` / `_SHRUB_LEAF` variants stay byte-identical (identity base 566ccde3, PlantGates README). Passes: Forward, ShadowCaster, DepthOnly,
   DepthNormals (SSAO needs it), MotionVectors. Both read the same frames the compute wrote, so bark and leaves move as one.

## Bramble (second species, 2026-12-22)

`Config/Shrub/BrambleShrub.asset` + `BrambleShrubGrammar.asset`: a dense mounded thicket (dense pass 2026-12-22, the user:
"add more berry clusters ... way more leaves ... the branches are just hanging and it looks a bit depressed"). 6-9 canes
from a crown in two kinds: primocanes (55 %, launch 8-38 deg, arch turn T 95-120 deg, 28-36 segments) arch back down to
the ground; floricanes (45 %, stouter, launch 3-25 deg, T 45-80, 15-22 segments) stand tall and end in the air leaning out
(seeds 1-8/17/29/44: 2-5 a bush, lowest tip 0.31 m). Both: an asymmetric bell of arch bias over the segment index (peak
c 6-11, rise 3-5 segments, descent 4-8) with an uneven share per segment x rand(0.4, 1.6), 2 deg/segment droop after
the peak, sideways kinks +-14 and a pitch kink up to 9 deg in a random plane. Laterals (9 in 20 segments from the 2nd to
c + v + 1, never the last two) launch 35-60 deg out and 35-60 up and climb 16-26 deg/segment toward the sky for 3-5
crooked segments; leaf clusters on most of their segments, a fruiting spur (level 2, two short segments) on 1 in 4, a
leaf cluster at the tip; leaf clusters on short stalks straight on the cane (more on the descent). heightRange 1.4-1.9 m
(fit lands 1.81-1.85), width 2.4-3.4 m. Seeds 5, 17, 29, 44. Same leaf shader, wind and both draw paths as the hazel; the only compute change is the ground-aware tip clamp (below), off for the hazel, and the per-species wind response (Wind model).
Build knobs it turns on (all default OFF in `ShrubBuildSettings`, so the hazel builds bit-identical: harness digests over 14
seeds):
- **Rooting canes** (`rootCaneTips`, `tipMinRise` 0.3): a level 0 axis that has risen and comes back down is cut on its
  own path (no kink, only shorter); its end node is dead (continuation, laterals, markers dropped). `ShrubData.GroundedTips`
  / `CaneCount` (CPU only). `caneStiffness` (1) floors every stem segment's stiffness; `volumeMinHeight` (0.15 m; 0 = off,
  on when > 0) drops clusters near the ground.
- **Ground-aware tips** (`tipClearance` 0.03; bramble plan 2026-12-22 Task 2; the user: "make sure they dont touch the
  ground"; ruling: end just above the ground, not pinned). Build: the cut is where the cane's path first comes down to
  the ground found by a lookup + tipClearance (`ShrubBuild.Build(species, seed, groundAt)`, groundAt = the ground in the
  variant's OBJECT space, `ShrubGround.ObjectGround(worldHeight, pos, rot, scale)`; null = flat y = 0; bisection on the
  true ground along the segment). With tipClearance 0 the old buried cut (`tipBuryDepth`) applies. Wind: after each
  segment's compose, CSStep turns it up about its moved pivot (vertical plane through its moved end, smallest angle,
  bisection + secant: continuous) if its drawn centreline would dip under its floor. Samples: the arc's middle
  (nlerp(q0, q1, 0.5): the arc sags ~L x angle / 4 below its chord), the end, and a look-ahead L / 2 past the end along
  the end frame (the heading the next segment starts in; without it a parent ends on the floor heading into it and its
  child can only clear it by hooking straight up). Floor per sample = ground + `0.5 x tipClearance`, or the sample's
  REST height above the ground - 2 mm where lower (degrades smoothly, the rest pose never clamps; the three lifts are
  computed once per reset per segment and kept in the spring state's spare rot.w / vel.w / extra.z, extra.w = 1);
  kinematic only (springs untouched); children compose on the lifted frame and Prev is the lifted one (motion vectors).
  The turn is capped at 1 rad (`SHRUB_GROUND_MAX_TURN`): a segment that cannot clear its floor within it takes the
  capped turn, so the pose saturates continuously instead of snapping back. A cut that would leave a tip stub under
  3 cm stretches the previous segment to the cut point instead (a short segment's clamp turn per height change ~ 1 /
  length: a 5 mm stub turned 0.5 rad per frame). The ground there is a per-instance **4 x 4 cubic (Lagrange) grid** over the variant's
  footprint + 0.5 m (`ShrubGround.Grid`, 5 float4: rect + 4 rows, object space). Both computes: `ShrubWind.compute`
  (uniforms `_ShrubGround[5]`, `_ShrubGroundLift`; ruling exception to the frozen baseline) and `ShrubSystem.compute`
  (`_InstanceGround`, 5 float4 per instance, a 5-entry stub when off, loaded once per group; `_ShrubGroundLift`); every
  renderer / system sets the lift every step (0 = skipped: the hazel, motion identical). CPU mirror
  `ShrubWindModel.GroundLift` + `Step(..., ground, groundLift)`. A clearance species' tube reach uses 0.45 x len for the arc
  (~1.8 rad: the 1 rad cap on top of the spring; hazel 0.2 ~ 0.75 rad); measured bends <= 0.83 rad. Because the build depends on
  the ground, a variant is right only on the ground it was built for: GrassLab builds one bramble variant per spot
  (ShrubSystem `AddVariant(seed, groundObj)`, `AddInstance(..., worldGround)`; ShrubRenderer `groundHeight`, read once at
  Build with its transform).
  Limits: the grid is 4 x 4 over ~3.5 m, so ground bumps narrower than ~1.3 m are smoothed away and a cubic can
  overshoot at ledges / steps (real terrain: check, or go to a finer grid); tipClearance, the lift and the grid are in
  the variant's OBJECT units, so an instance scale != 1 scales the clearance with it.
  Harness (seed 5; `TIPREST`, `TIPGROUND`, `SEGPOP`, `TIPPOP`, `LABGROUND`, `LABPOP`, TUBEBOX): curved test ground
  (slope 0.18 + 10 cm bumps) rest tip gaps 3.01-3.11 cm, grid error 0.86 cm; clamped, the lowest drawn-centreline point
  (t .25/.5/.75/1) stays 0.34 cm above the true ground at 9 / 20 / 30 m/s, the bark surface 0.39 cm, tips >= 1.59 cm
  (without the clamp -4.8 / -14.9 / -15.1 cm). Pops (every segment): largest per-step frame turn 0.109 rad at 60 Hz =
  the unclamped value, shrinking x3.7-3.9 per 4x finer step. Lab ground (managed Perlin stand-in, 300 spots): plane-fit
  error 3.45 cm, 4 x 4 cubic grid 0.10 cm; least planar spot rest gap 3.00-3.01 cm, clamped lowest 1.50 cm (surface
  1.00 cm), per-step turn 0.12-0.14 rad (unclamped 0.11).
- **Prickles** (`thornsPerMetre` 40, `thornLength`, `thornBaseRadius`, `thornMinAxisRadius`, `thornMaxLevel` 1): 3-sided
  cones baked into the LOD0 bark after each axis (`EmitThorns`, RNG keyed by plant seed + segment), UV1 = (segment, t, level; tip vertex level 3 = the young
  tint), UV0.z = 0 (non-ring, like the tip cap). Not in LOD1/2, not in the tube bark (`_SHRUB_TUBE` has no prickles).
- **Compound leaves** (`leafletsPerLeaf` (3, 5), `leafletSpread` 52, `leafletOuterScale` 0.7): `PlaceCompoundLeaves` spends
  a volume's budget as palmate leaves; the leaflets are ordinary leaf records sharing one petiole base on the twig and one
  thinning rank, fanned around the leaf's face (terminal on a longer stalk, outer ones smaller, drooping). Each volume's
  count is trimmed down to a sum of the odd sizes (`TrimToWholeLeaves`: 4 -> 3, 7 -> 6), so every leaf has 3 or 5 leaflets.
- **Seating** (`ShrubGround`): GrassLab puts a bramble on the least-squares plane of the ground within
  `brambleGroundRadius` (1.3 m): origin on the plane, up = its normal; the build then looks up the real ground under it
  (ground-aware tips above), so the plane's residual (up to ~3.5 cm on the lab's hills at 1.5 m) no longer reaches the tips.
- Budget (harness, 11 seeds; dense pass 2026-12-22, before -> after): canes 4-7 -> 6-9, laterals 3-17 -> 34-59 (+ 21-46
  fruiting spurs), leaf volumes 38-80 -> 152-239, leaflets 250-570 -> 1829-1900 (`maxLeaves` 1900 binds on 9 of 11; 478-622
  compound leaves, 3.0-3.9 leaflets each; blades 4.5-8 cm), bark LOD0 4.4k-8.4k -> 11.2k-19.2k vertices (prickles 410-750 ->
  670-1150 at `thornsPerMetre` 28), parts 15-90 on 3-14 clusters -> 160-380 on 30-66 clusters. The hazel is 10k-24k bark
  vertices and ~1340 leaves: the bramble is ~1.4x its leaves, ~0.8x its bark on average (max 19.2k vs 24k), parts
  +0.06-0.14 x the near leaf vertices. Harness after the dense pass (seed 5, ground figures above are the pre-pass habit):
  TIPREST gap 3.04-3.12 cm, grid error 1.30 cm; TIPGROUND clamped lowest centreline 0.06 cm (surface 0.29 cm, 0 under,
  max bend 0.93 rad), tips >= 1.37 cm; SEGPOP 0.223 rad/step at 60 Hz (x3.4, x3.7 finer); LABPOP 0.229 rad at 60 Hz
  shrinking only x2.0 / x2.4 at 4x finer steps (was x3.2 / x3.8: a step-size-dependent clamp turn somewhere; look item);
  TUBEBOX 0 outside (max bend 0.98); PARTTEST 284 parts >= 0.80 mm inside the bark; wind composed <= 1.10 rad, bad False.
- **Berries and flowers** (bramble plan 2026-12-22 Task 3; the user: "give them a nice texture and normal map and such so
  that it looks like the actual berries"). Build (`ShrubBuild.PlaceParts`, after the tubes; all knobs off by default:
  `berryClusterChance` 0): a cluster at a side-shoot end (level 1 axis tip; with `berryMaxLevel` 2 also a level 2 spur
  tip: the bramble's side clusters along its laterals) with `berryClusterChance` 0.6 (the shoot's own RNG),
  `berriesPerCluster` (3, 8): a terminal item on the tip, the rest on stalks (`berryStalkLength` 8-20 mm) along
  the last `clusterLength` 0.1 m, golden-angle around the shoot, 35-65 deg off it; berries hang lower the riper they are.
  Ripeness per berry from a hash (`ripenessMix` green / red / black 0.2 / 0.35 / 0.45); `flowerClusterChance` 0.25 of the
  clusters flower (`flowerShare` 0.65 open flowers, the rest small green berries); `berryRadius` 5.5-8 mm across (a berry
  is 1.2 x longer along its stalk axis), `flowerRadius` 11-15 mm; caps `maxBerries` 360 / `maxFlowers` 80; nothing within
  `partGroundClearance` 4 cm of the (looked-up) ground. Record `ShrubPart` 32 B (ShrubData.cs = ShrubCommon.hlsl): the
  ShrubLeaf words the cull reads (volume + rank, segment + t, f16 reach | f16 stalk length) + the stalk base's rest offset
  from the segment line onto the shoot's BARK centreline (f16 x3; ShrubTubeCpu.RingAt at build), the stalk direction
  (oct), kind / ripeness / radius, roll / hash. The base moves by the segment's frame at t like the bark ring there, so it
  stays inside the drawn shoot (PARTTEST seed 5, 30 m/s gusts: >= 1.37 mm inside the bark); the body rides the stalk.
  CPU mirror `ShrubWindModel.PartBase / PartCalyx / BerryCentre`. Harness 11 seeds: 131-323 berries + 23-80 flowers on
  30-66 shoots / spurs per bramble (before the dense pass 15-76 + 0-22 on 3-14).
  Drawing (`Shrub.shader` keyword `_SHRUB_PART`, see its header): berry = a card through its centre turned to the eye,
  ray-cast per pixel against the ellipsoid, own SV_Depth in all four camera passes, outline cut in over the drupelet seams
  (mask B), normal from the object-space map (`normalize(tex * 2 - 1)` in the berry frame, never UnpackNormal),
  `albedo = lerp(alb x ripeTint / 0.70, sepal, mask.a)`, smoothness = mask R x the ripeness gloss (0.45 / 0.75 / 1.0),
  AO mask G, a little light through unripe drupelets; MotionVectors move a pixel with its berry's centre. Shadow: the
  card turns to the light and casts the ellipsoid's outline (no depth). Flower = an octagon cup facing along its stalk,
  five obovate petals cut per pixel, faint veins, a green centre with a ring of anthers, translucent, white to faint pink
  (`petalBlush` on ~35 %). Stalks = ribbons turned to the view. Colours on `ShrubSpecies` (berryGreen / Red / Black,
  sepalGreen, berryGloss, petalColour / Blush, flowerCentre, stalkColour) via `ShrubLook.SetParts`.
  Culling: no compute edit. ShrubRenderer runs CSLeafClear + CSLeafCull a second time on the part buffer (own 17 counter
  words + same-size args, own lists); ShrubSystem runs CSShrubClear (scratch dispatch buffer, `_MeshWords` 0) + CSLeafCull
  (DispatchIndirect, the same listed instances; the leaf dispatch x covers max(leaves, parts)) + CSFinalize with the
  **part variant table** (`ShrubSystemCpu.Pack`: `partVariants` = the variants with firstLeaf / leafCount = the parts')
  after everything else. So parts are thinned by their nearest volume's keep fraction (a kept part grows by sqrt of the
  leaves' grow), frustum / Hi-Z tested per camera, shadow lists swept along the sun without Hi-Z, F2 freeze respected,
  and they follow keys 2 / 3. Materials `ShrubPart.mat` / `ShrubPartInstanced.mat` (GrassLab `shrubPartMaterial`,
  `shrubPartInstancedMaterial`, filled in the Editor; `ShrubRenderer.partMaterial`, `ShrubSystem.partMaterial`); none set
  or no parts (the hazel): no buffers, no dispatch, no draw. Stats: `ShrubRenderer.ReadPartCounts`,
  `ShrubSystemStats.parts*`, HUD lines. Cost model: 13 vertices a card, berries + flowers 0.04-0.13 x the near leaves'
  vertices (seed 5: 975 vs 9,648); the berry pixel shader writes depth (no early Z on those pixels).
- **Bramble bark set**: `ShrubSpecies.barkAlbedo / barkNormal / barkMask` (Textures/Shrub/Bark_Bramble_*) and
  `barkDesaturate` 0 go on both paths' property blocks over the bark material's (`ShrubLook.SetBark`; mesh bark and
  tubes); bramble `barkTileMetres` 0.10, `barkTint` white, `youngBarkTint` (0.85, 1, 0.75). The hazel sets none of them.
- GrassLab: `brambleSpecies`, `brambleSpots` (3), `brambleGroundRadius`; ShrubRenderers (in the shared list, so J K 1-6 H
  apply) and a second ShrubSystem (`_brambleSystem`, F3 / H / K / ticks via `ForSystems`).
- Harness: `python run_shrub.py --species ../../../Config/Shrub/BrambleShrub.asset --dump --plot-seeds 1,2,3,4,5,6,7,8`
  (reads the species' build settings and seeds; `habit:`, and with tipClearance `TIPREST` / `TIPGROUND` / `TIPPOP` / `LABGROUND`, else `TIPLIFT`).

## Leaf shell + volume core (2026-12-22, both species; plan `docs/superpowers/plans/2026-12-22-shrub-shell-core.md`)

The user: "having parts of the volume there and leaves only on the 'outside'" + "lod leaves ... until it's very far away".
Offline-verified only (tests UNRUN, nothing seen in the Editor). **Default OFF since the user's look pass (2026-12-22: "the
shrub now has some random clumps on it" = the cores, dark lumps; a core lighting pass from the foliage research spike waits
on the user's decision).** `ShrubBuild.ShellCoreEnabled` defaults to false, GrassLab starts with **key 7** off; key 7 turns
shell + core ON for comparison (read at build: a change respawns every shrub of both paths), the F4 row **"7 shell+core on"**
times it against "all on" (= the pre-plan build, thinning and LOD; harness `digest(off)` = the default build, equal to the
pre-plan digests on all 14 hazel seeds; the build harness still checks the shell build as its main build, WindProg runs the
default).
- **Shell (build).** `ShrubBuildSettings` "Leaf shell + volume core" (all off with `shellInner` 0). A volume that wants
  >= `coreMinLeaves` leaves is a shell volume: its leader / side twig ends are pushed out to `shellTwigReach` (0.95) of the
  ellipsoid (`PushOut`, no extra random draws), its leaves sit only on the twig parts beyond 0.9 x `shellInner`
  (`ShellStarts` / `ShellF`, shared among the twigs by that length), tips turned `shellOutward` (0.45) outward
  (`ShellTip`), and it gets `shellLeafFraction` (0.55) of the plain allocation (min `minLeavesPerVolume`, then the
  whole-compound-leaf trim). Leaves stay pinned to their twigs (the hard rule). Harness: 97-100 % of the shell leaves'
  blade middles in the band, median norm 0.95-1.03 (plain 0.56-0.71).
- **Core (record + mesh).** `ShrubData.Cores` (one `ShrubLeaf`-layout record per shell volume, `ShrubCore` in ShrubData.cs:
  volume | rank 0, attach segment at t 1, localPos = (coreScale, coreLump), f16 reach) + `CoreBind` (42 words per core).
  Mesh from `SV_VertexID`: a lat-long ellipsoid, poles + 5 rings x 8 (42 vertices, 80 triangles); far = poles + rings
  0/2/4 (26 vertices, 48 triangles, a subset). Index buffer `ShrubCore.Indices` (240 + 144), outward wound, material Cull
  Back. Rest vertex = centre + rot (dir x radii x scale x lump(hash)). **Each vertex is pinned with the volume's leaf
  whose petiole base is nearest it** (that leaf's segmentT) and moves by that segment's frames at t (`ShrubMovePoint`),
  so relative to that leaf it only turns rigidly with it: harness CORETEST (30 m/s gusts) ride error 0.0002 mm, core
  vertices farther out than their nearest blade middle 0.2-0.3 % at rest, <= 1 % in any step. `reach` = the twig-chain
  arc to the pin + the far-scale offset: the cull sphere around the moved attach point holds the core in every pose.
- **Shader** `_SHRUB_CORE` (`Materials/ShrubCore.mat`, `ShrubCoreInstanced.mat` + `_SHRUB_INSTANCED`): shadowed interior
  foliage (leaf colours x `coreDarken`, AO toward its underside `coreAo`, two-octave leaf-noise cells `coreNoiseCells`
  breaking colour and occlusion, wrap diffuse with the main light's shadows, SH ambient, no translucency / gloss); the
  outline cut into leafy cells over the rim band `coreEdge` (`ShrubCoreCover`, the same clip in Forward / DepthOnly /
  DepthNormals / MotionVectors; ShadowCaster cuts its own from the light: parity `sc_variants` 'own'). No SV_Depth.
  Uniforms (property block, `ShrubLook.SetCore`): `_ShrubCoreFade` (takeover x, y; far scale), `_ShrubCoreLook`.
- **LOD.** Near leaves 18 v / far strip 10 v at `lodDistance` as before; with a shell the species' `coreThinning`
  (18 m -> 55 m, keep 0.55) replaces thinStart / thinEnd / keepFar; across `coreTakeover` (55 -> 75 m) the compute drops
  the leaves (and berries / flowers) by rank (`_ShrubCoreCull` x, y; dithered, no pop) while the core grows from
  coreScale to `coreFarScale` (0.95) and lightens to the whole-volume look; past 75 m the core alone (leafy edge). Core
  near / far mesh switch at `lodDistance` (dithered per core). Leaf shadow casters: `coreShadowThin` 0.5 of them dropped
  by rank (`_ShrubCoreCull` z); the core casts (far mesh). CPU mirror `ShrubCore.LeafKeep`.
- **Compute** (both CSLeafCull): one uniform `_ShrubCoreCull` (0 = the old cull; every dispatcher sets it: leaves and
  parts the species' values with a shell, cores 0). Cores ride the part path: ShrubRenderer a third CSLeafClear /
  CSLeafCull on `_cores` (own 17 counters + args, near / far / shadow draws); ShrubSystem `CullCores` with the core
  variant table (`ShrubSystemCpu.Pack`: cores, coreVariants, coreBind, maxCores; `coreListCapacity` 4096), the leaf
  dispatch's x covers max(leaves, parts, cores); `RestBounds` holds the core spheres. Materials: `coreMaterial` on both
  (GrassLab fills them); missing with a shell = leaves without cores (warning).
- **Knobs (hazel / bramble):** shellInner 0.7 / 0.6, coreScale 0.62 / 0.55, the rest equal (see the assets).
- **Modelled cost** (harness MODEL, camera vertices / shadow-caster vertices, plain -> shell + core; per shrub): hazel
  5 m ~24k/13.4k -> 18-24k/6-9.5k, 20 m ~12k/12k -> 10-14k/6-9.5k, 60 m ~4.7k -> 6-9k/4.7-7.3k (leaves now persist),
  80 m ~4.7k -> 2.6-4.9k; bramble 5 m ~61k/34k -> 40-50k/14-17k, 20 m ~31k -> 23-28k/14-17k, 60 m ~12k -> 13-16k/9-12k,
  80 m ~12k -> 4-6k. Fullness (side-view cover of the volumes' silhouette): hazel 0.46-0.60 -> 0.70-0.78 at 5 m, 0.74-0.88
  -> 0.81-0.92 at 60-80 m; bramble 0.23-0.32 -> 0.50-0.57 at 5 m, 0.49-0.64 -> 0.85-0.88 at 80 m. Leaves: hazel ~1340 ->
  750-920 (-32..-44 %), bramble ~3400 -> 1880-2200 (-35..-45 %).
- **Fix round 1 (review of d4821941):** a core is decided after the leaf allocation: only a volume whose plain
  allocation reaches `coreMinLeaves` (hazel 12, bramble 16) gets one and keeps max(shellLeafFraction x it,
  `coreShellMinLeaves` 10 / 12) leaves; the core radius is coreScale x k, k = clamp(sqrt(2 x sum 0.5 L^2 / ellipsoid
  area), 0.4, 1) (in practice ~0.4: cores now 0.25-0.4 of the volume), shrunk so no berry / flower body is inside
  (harness: 0 inside). Every other volume of a shell build is flagged `attachPoint.w < 0` and both CSLeafCulls exempt
  its leaves from the takeover and the shadow thinning (they never vanish). The takeover / shadow thinning only run
  while the cores draw (`CoresActive`). Near-only core vertices (rings 1, 3) take their far neighbours' mean lump
  (`ShrubCore.VertexLump` = `ShrubCoreLump`): no self-shadow patches from the far-mesh caster. GrassLab resets
  `ShrubBuild.ShellCoreEnabled` on disable. Finding: a volume's own leaves cover only ~0.11-0.15 of its silhouette and
  ~0 of the core's middle (they sit in 2-5 clumps at the twig ends); the core is hidden, if at all, by other volumes.
  Core shading is unchanged pending the foliage-shading research spike (where: `Shrub.shader` `_SHRUB_CORE` Forward
  `Frag` computes the lighting from the interpolated ellipsoid normal; `ShrubCoreCover` is the clip shared by Forward,
  DepthOnly, DepthNormals, MotionVectors and, with the light as view, the ShadowCaster).
- **Limits / risks:** cores can show as dark lumps where the shell is thin (small volumes, gaps between twig ends); the
  lat-long core is faceted inside ~2 m; past the takeover the core is a smooth leafy blob (no individual leaves); the
  core is drawn for every volume that wants >= coreMinLeaves (almost all of the bramble's); the respawn on key 7 hitches.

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

**Per-species wind response** (bramble wind pass 2026-12-22; the user: "the bramble is too resilient to wind. It should blow a
lot"). `ShrubBuildSettings` "Wind response" -> `ShrubWindResponse` (in `ShrubWindModel.cs`, copied into `ShrubData.Wind` at
build, read by `ShrubWindModel.Step`): per level (x 0, y 1, z 2, w 3+) `windBendByLevel` (x the target bend),
`windFrequencyByLevel` (x the spring Hz and its buffeting), `windTurbulenceByLevel` (x the buffeting amplitude); scalars
`windDamping` (x the damping ratio) and `windLeafGain` (x the volume deformation a volume twig takes on). GPU: CSStep of
**both** `ShrubWind.compute` and `ShrubSystem.compute` read `_ShrubWindBend`, `_ShrubWindHz`, `_ShrubWindTurb`,
`_ShrubWindResp` (x damping, y leaf gain), each sent as **value - 1** (`ShrubWindResponse.Uniforms`) so an unset uniform is
the identity; every dispatcher sets all four (the compute assets are shared by the species). All 1 = the hazel, bit for bit
(CPU frame digests of hazel seeds 11 / 23 over 600 gusting steps equal HEAD's; harness wind output and WINDEQ unchanged; the
Shrub.shader binaries unchanged against HEAD, 27 rows 0/10). The clamp limits it: the ground clamp turns a segment at most
1 rad, so cane (level 0) bend or buffeting above ~1 drives canes into the ground hard enough to pop (TIPPOP stops scaling
with dt: bend 1.2 or buffeting 2 on canes popped 15-52 cm per step at 30 m/s); the liveliness goes into levels 1+.
- Bramble: `caneStiffness` 0 (was 1, left from the buried-tip design; ground-aware tips end free), bend (1, 2, 2, 1.6),
  Hz (0.75, 1.1, 1.3, 1.4), buffeting (1, 2.2, 2.2, 2.2), damping 0.85, leaf gain 2.2. Harness `WINDRESP` (seed 5, gusting,
  flat-ground clamp; typical = rms, cane / shoot = axis tips, bend = the axis's own, sway = rms swing about the mean):
  20 m/s cane bend 0.26 -> 0.36 rad (max 0.88 -> 1.06), tip disp 8.2 -> 15.0 cm (max 24 -> 39), sway 4.9 -> 9.3 cm;
  shoots 0.15 -> 0.44 rad (max 0.53 -> 1.50), disp 10.1 -> 19.8 cm (max 34 -> 62), speed 28 -> 102 cm/s; leaf tips speed
  34 -> 128 cm/s, sway 5.4 -> 12.9 cm. Hazel for scale (20 m/s): cane sway 9.8 cm, shoot speed 54, leaf speed 87 cm/s.
  Checks: TIPGROUND clamped lowest 0.05-0.06 cm, 0 under at 9 / 20 / 30 m/s; LABGROUND least planar spot 0.83 cm (surface
  0.47 cm); TIPPOP 4.55 / 1.69 / 0.71 cm at 60 / 240 / 960 Hz (before 3.28 / 1.02 / 0.30; `caneStiffness` 0 alone 17.9 /
  5.85 / 1.55); TUBEBOX 0 outside (clamped max bend 0.96 rad, inside the 0.45 len arc); PARTTEST 284 parts >= 0.80 mm
  inside; stable at dt 1/240 .. 0.2 (composed <= 2.2 rad), NaN 0; largest move 0.91 m (a leaf tip, 30 m/s; shoot tips 0.69 m) inside the
  ShrubSystem wind reach 0.35 H + 0.5 = 1.15 m.

## Culling and LOD

- Leaves: per-volume distance thinning (`thinStart/thinEnd/keepFar`; kept leaves grow to keep the cover), frustum sphere test,
  Hi-Z against the grass pyramid (read only, Game cameras with `GrassHiZFeature`), near (18 verts) / far (10 verts) lists by
  `lodDistance` (dithered per leaf), shadow-caster list (frustum swept along the sun, within the shadow distance, no Hi-Z).
- Shading: flattens toward the volume normals (`farShading`), leaves turn toward the eye (`billboard`, zero near).
- Bark: three meshes (LOD1 about 1/3, LOD2 about 1/9 of the triangles) switched by distance to the shrub centre (`barkLodDistances`),
  cross-faded with complementary dithers over `barkLodFade` (both cast). LOD2 drops the volume twigs.
- A shrub no camera or sun can see skips the cull dispatch.

## ShrubSystem (one manager for every shrub of a species)

`Scripts/Shrub/ShrubSystem.cs` (+ `ShrubSystemCpu.cs` mirror, `ShrubTubeCpu.cs`), `Shaders/Compute/ShrubSystem.compute`,
`Materials/ShrubBarkInstanced.mat` (`_SHRUB_INSTANCED`), `ShrubLeafInstanced.mat` (`_SHRUB_LEAF` + `_SHRUB_INSTANCED`),
`ShrubTube.mat` (`_SHRUB_TUBE`). Owner creates it, calls `Tick(dt)` from LateUpdate and `Dispose()`; GrassLab does all three.

**API.** `new ShrubSystem(species, compute, barkInstanced, leafInstanced, tube (may be null), settings)`;
`int AddVariant(uint seed)` (ShrubBuild once; add every variant before the instances: a late one repacks and resets every
wind slot); `int AddInstance(variant, pos, rot, scale)` (-1 when full; free list, sub-range SetData); `RemoveInstance(id)`;
`SetWindDistance(m)`; toggles `drawEnabled, drawBark, drawLeaves, leafShadows, barkShadows, windStep, occlusionCulling,
debugView, barkMode (Mesh | Tubes), statsCamera, collectStats` (stats copies + readbacks only while on; GrassLab = F1 HUD shown); `Stats` (`ShrubSystemStats`, read back twice a second from the stats camera).

**Buffers / records** (std430; C# `ShrubData.cs`, HLSL `ShrubCommon.hlsl`, CPU mirror `ShrubSystemCpu` / `ShrubTubeCpu`):
| Buffer | Record | Lab size |
|---|---|---|
| `_Variants` | `ShrubVariant` 64 B: first / count of segments, depth entries, volumes, leaves, tubes + rest AABB centre / extents | 6 |
| `_Segments`, `_DepthStart`, `_Volumes`, `_Leaves`, `_SegVolume` | the ShrubRenderer records concatenated per variant; ids stay variant-local (tube segment ids 16 bit, leaf segment id 20 bit: `Pack` rejects more) | 7,525 / 856 / 8,052 |
| `_Tubes` | `ShrubTube` 32 B: up to 4 segment ids of one axis, next / previous segment, f16 sink + parent radius, flags (level, root, straight, collar, count, firstOfAxis, endsAxis), maxRadius, axisStart | 3,313 strands |
| `_Instances` | `ShrubInstance` 48 B: posScale, rotation quat, variant, windSlot (0xFFFFFFFF = rest pose), world-keyed hash, flags (bit 0 alive) | 6 (capacity 1024) |
| wind pool | per slot x the largest variant: `ShrubSegState` 48 B + frames 96 B per segment, volume state 96 B | `windPool` 16 slots |
| `_ShrubPartList` | `uint2` (instance, local part) per list: leaves near / far / shadow, tube bins 0-2 + tube shadow, per-(variant, LOD) bark instance lists | capacities in settings |
| counters | 43 words (Structured + CopySource): draws 0-6 x 5 args words (0-2 tube bins, 3 tube shadow, 4 leaf near, 5 leaf far, 6 leaf shadow), then [35] instances visible, [36] occluded, [37] frustum culled, [38] shadow-only, [39] leaves frustum, [40] leaves occluded, [41] tubes frustum, [42] tubes occluded; CopyBuffer into a 43-word IndirectArguments + CopyDestination args buffer | < 1 KB |
| dispatch | 6 words: leaf cull (x, y = listed instances, 1), tube cull (x, y, 1); args the same size, DispatchIndirect at byte 0 / 12 | |
| mesh lists | list = (variant x 3 + LOD) x 2 + shadowOnly, 5 args words each (`RenderMeshIndirect`, start command = list) | 36 |

**Frame flow.**
- `Tick` (LateUpdate, "Shrub.Wind"): `ShrubSystemCpu.AssignWindSlots(.., slotLeave)` picks wind slots for instances within
  `windDistance` of the stats camera's eye (nearest first, kept while in range); a new slot resets to rest and ramps in over
  1 s (`SlotRamp`); one leaving the range ramps out over `RampOutSeconds` 1 and is freed at `ReleaseSeconds` 2.5; coming back
  within windDistance - `ReentryHysteresis` (2 m) keeps the slot and ramps back continuously. Then ONE CSStep dispatch, one
  256-thread group per active slot (the chain-depth barriers stay inside a group). Unslotted instances draw the rest pose.
- `beginCameraRendering` (Game cameras, Scene view / reflection only with toggle 6 on), one command buffer timed
  "Shrub.Cull": CSShrubClear; CSInstanceCull (one thread per instance: rest AABB x transform grown by the wind reach
  `0.35 H + 0.5`; frustum, Hi-Z box margin 0.05, shadow sweep without Hi-Z, distance -> listed instances + bark LOD lists
  with the dithered cross-fade); CopyBuffer dispatch args; CSLeafCull and CSTubeCull via DispatchIndirect (x = part chunk
  of 64, y = listed instance; per part frustum, Hi-Z box, shadow sweep, LOD bin); CSFinalize clamps every count to its
  capacity; CopyBuffer the draw / mesh args (+ the stats copy for the stats camera). Draws: mesh bark `RenderMeshIndirect` per
  (variant, LOD) list in use (a CPU estimate from instance distances picks which lists to submit), or the tube bins 0-2 +
  tube shadow; leaves near / far / shadow `RenderPrimitivesIndexedIndirect`.
- Part tests = "slot then blade" of the grass: the instance Hi-Z gates the part pass; per-part Hi-Z runs only for listed instances.

**World-scale hooks (not built).** Instance add / remove (streaming adds per chunk); far instances carry no wind state; a
reserved far list in CSInstanceCull for impostors; GPU-side wind-slot assignment (or priority stealing with ramp-out) when the
pool is full or instance counts outgrow the CPU pass (a full pool leaves in-range instances at rest until a slot frees, >=
`ReleaseSeconds` after one leaves); the per-camera CPU list estimate in DrawBark is O(instances).

### Cheaper with the distance and in a wood (2026-12-26)
Nothing here has run in Unity yet; the numbers are from an offline simulation (150 trees, 1.7 m eye height, 960 x 540).
- `ShrubSystemSettings.ForSize(height)` (GpuFloraLab trees, PlantLab, TreeLab; off by default elsewhere): bark LODs at 1.5 x and 4 x the plant's
  height (at most 24 / 60 m), wind to 5 x (at most 80 m), `leafMinPixels` 2.2 (no blade smaller: fewer, larger ones with the same cover;
  `_ShrubLeafPx`, `ShrubTreeKeep`), `barkShadowCoarser` 1 (the shadow is drawn from the next coarser bark, past `barkShadowNear`).
- Occlusion, every ShrubSystem: `ShrubSystemCpu.PackCells` = up to 32 boxes round the wood and leaves of a variant, each riding on a segment;
  `CSInstanceCull` (`ShrubCellsSeen`) tests them against the frustum and last frame's Hi-Z, and the way of their shadows too. The one box
  padded by the wind reach (0.35 H + 0.5 m) never was hidden. A driven plant keeps its box.
- A wood is full of pinholes: of 120 trees in view 13 had no visible pixel (the test itself found none of them), 77 showed under a tenth. So the cull also measures the share that shows
  (`ShrubHiZOpen`, bits 8-15 of the listed entry): under 0.4 the leaves get up to 2.7 x larger and fewer, under 0.3 the bark one LOD coarser (ForSize only).
- `AnyInView`: a camera that sees none of a system's plants, nor a shadow of one, culls and draws nothing; unseen, its wind stands still.
- What cannot hold anything is not drawn (2026-12-26): `AnyInView` notes for every plant whether this camera may see it or a shadow of it. Leaf, part, blob and bark lists that the distance rules out are not sent,
  and `worldBounds` is the box of what is in a draw, so URP leaves out the shadow cascades it does not touch. The limits are the cull's own, with a margin: change one, change both (`LeafList`, `NearList`, `CoreSeen`).
- Grass and beds the same way: `GrassSystem.LevelHolds` (`GrassSystem.skipEmpty` off: as before). `GrassHiZFeature.flipY` stays off: URP draws the depth into a texture, bottom row first.
- Wind of a slot nobody sees (nor its shadow): stepped one frame in eight, not while there is snow (its droop must not catch up in view).
- `SetFar(id, on)` + `PlantPictures`: past 8 x its height (55 .. 130 m) a plant is one card with a picture of itself (World's WorldTree.shader) and
  is not touched by the system at all. 8 sides x 2 heights, taken at the start, four a frame.

### Placed, large leaves (2026-12-26; the tropical plants; not yet seen in Unity)
`ShrubBuildSettings.placedLeaves` (off: every older species builds as before): the grammar says where each leaf stands, in metres.
`V(length, roundness, pairs, angle, lift)` is one leaf along the turtle with its face to the turtle's up, or with pairs > 0 that many
leaflets on both sides of the piece of stalk before it. No volume twigs, no leaf budget; `W` marks a tip that bears flowers or fruit.
`FrondGrammar` (Scripts/TreeGen) writes such grammars from a `FrondRecipe`; `PlantBook.Tropical.cs` holds the plants.
- Leaf outlines (`leafOutline`, uniform `_ShrubBig`, `ShrubBigSurface`): Heart, Split (monstera), Paddle (banana), Fan. `leafCurl` bends any
  lobed or narrow leaf along an arc, which never comes farther from the base than the flat leaf, so the cull sphere holds.
  Heart and Split need a stalk of 0.24 blades or more: the lobes hang behind its end. 0 = the old leaf, to the bit.
- Few leaves are the plant's shape: 80 % or more stay far away, the coarse strip starts at 35 blade lengths, and they never turn to the eye.
- Baked shade: `ShrubLeafShade.BakeFew` (a leaf is dark by the leaves right over it).

### Building faster (2026-12-26)
`ShrubJoint.Query` was half of a big tree's building time; it now works out each ring's side once and big trees take about a third
less in all. The meshes are the same to the bit (digests of 14 plants, all bark LODs). `BakeFew` reads each leaf once: bamboo 1.7 s -> 0.5 s.

### Less graphics memory (2026-12-26; not yet run in Unity)
Estimated for the 121 PlantBook kinds of GpuFloraLab, all loaded: 1.8 GB, of it finest bark 745 MB, drawn-leaf records 319, lists 194,
wind 192, coarser bark 217, leaf and segment records 153. `CreateMeshes(near: false)` + `SetNearBark` keep the finest bark away until
somebody is near; `PlantPictures.Sleep / Wake` let a system go while its pictures stand. Both are the owner's choice: other scenes are
as before. In the tropics' view the estimate is now 1.1 GB, at the start 0.1 GB.

### Leaf blobs (2026-12-26; dense trees, and shadows of many shrubs)
In Unity since 2026-12-26 (beech, box); the user liked them. `ShrubBuildSettings.leafBlobs` (`PlantBook`: `.Blobs(size)`) builds the crown a second time as at most 160 lumpy balls round its leaves
(`ShrubBlobs`; records, mesh and lists of the volume cores, plus `CoreShape`: radius, baked shade, density, normal per vertex). For crowns one cannot see through;
not for weeping, needle or airy ones.
- Every vertex rides on the twig of the leaf nearest it, so a blob moves in the wind as its leaves do.
- Shadow: only the blobs cast (`blobsCast`), at every distance; no leaf does. A blob casts as a disc through its middle, so half of its own leaves stay lit.
- `blobsSeen` off (the box): only the shadow. A small plant has about 2 000 leaves left at 60 m, fewer triangles than its blobs.
- Camera: from `blobFrom` 45 to `blobTo` 62 m the blobs come in leaf by leaf and the leaves go by rank; `blobOuterLeaves` of the outer ones stay.
- Look (`ShrubBlobAt`, `ShrubBlobColour`): leaf shapes cut out of the ball, thinner toward its edge and in sprays, never under 2.5 pixels; coloured by the far leaves' own sums.
  A change of the leaves' colours in Frag must be made in `ShrubBlobColour` too.
- `blobDensity` over 1 fills the shadow, `blobOpen` under 1 lets sky through the balls a camera sees: without it dense small leaves (oak, cypress) become solid balls.
- `PlantBook`: `.Blobs(size, true, dense, open)` far balls + shadow, `.Shade(dense, size)` shadow only. Chosen offline: shadow area 88-112 % of the leaves', near crown at most 14 % brighter (all but two at most 11 %),
  at least 2.3 x fewer shadow triangles near, and still fewer at 30 m or so (a small plant's leaves thin with the distance, its balls do not). Not: maples, aspens, orange, guelder rose (crown too bright), willow, acacias, needles.
- A plant with a cut record keeps its leaves and has no blobs. The old renderers (F3) and the far pictures show the leaves.

## Driven trees hook (GPU trees plan 2026-12-23, Task 7f; ShrubSystem only)

For the fire / wood-breaking tool (another session's consumer is written against these names). CPU book in
`ShrubDriven.cs` (`ShrubDrivenBook`, `ShrubCut`, the public `ShrubSegFrame` / `ShrubVolState`, 96 B each).

- `SetDriven(i)` pins i's wind slot: its own, a free one, or the slot of the unpinned instance farthest from the wind eye
  (that one drops to the rest pose); false only when every slot is pinned. The allocator keeps a
  pinned slot at any distance; `Step` does not list it and CSStep also skips a slot flagged `SHRUB_SLOT_DRIVEN`.
  `ReleaseDriven(i, keepCut)` unpins and sets the slot's reset flag (back to the wind from rest).
- `UploadPose(i, frames, n, vols, m, aabb)`: sub-range SetData into the slot (no allocation); the world `aabb` replaces
  the instance box in CSInstanceCull (`_ShrubSlotBox`) and the CPU bark-LOD estimate. A newly taken slot draws the rest
  pose until the first UploadPose. A variant repack drops a driven pose: `Frames` returns null for the driven
  instance until its next UploadPose (the tool's signal to upload again).
- Cuts: `ReserveCut` / `SetSegRange(i, packed, count)` / `SetSegStart` / `ClearCut`, `PackRange(start, end, run = 0)`.
  The range word (fix round 2, agreed with the consumer):

  | bits | field | value |
  |---|---|---|
  | 0-11 | from | q 0..4094 = q / 4096, 4095 = 1 (exact in float on CPU and GPU) |
  | 12-23 | to | the same |
  | 24-31 | run | 0 at the axis start, +1 after every gap (the consumer fills it) |

  (0, 1, run 0) = `ShrubCut.Whole` = 0x00FFF000; from >= to hidden. Kept: t in [from, to) (to 1 keeps t = 1); the run
  plays no part in the keep test. 64 records x segStride per system, per instance (ShrubInstance.flags bits 8-15 =
  record + 1), so they work on the rest pose, a wind slot or a driven slot and survive slot loss.
  Bark: an instance holding a cut record is drawn from its own bark lists (CSInstanceCull: the second half of the mesh
  lists) with the `_SHRUB_CUT` variant (`_SHRUB_DRYWOOD` + `_SHRUB_INSTANCED` + `_SHRUB_CUT`); every other tree keeps
  the plain bark variant, with no discard (early-Z). In the cut variant's vertex function (every pass, `precise`;
  `ShrubCut.BarkVertex` is the harness mirror) t is clamped into the range: a clamped vertex lands on the cut plane
  within the ring radius there; a hidden segment's vertex is rebuilt on the nearest kept segment of its axis (4 steps
  forward at its range start, else back at its range end; `_ShrubSegNext`), else NaN, so the joint ring and the LODs'
  skipped rings leave no hole; caps (UV0.z 0 / UV0.w <= -1) are hidden on a stub; a fillet vertex drops its blend when
  its other segment's t is cut. Bridges: each vertex carries (run, axisStart) of the segment it ends on, interpolated
  and flat; the pixel shader (ShrubCutClip, every pass) clips where the run varies over the triangle while the axis
  does not, so a triangle spanning a gap (a cracked limb on its fibres, pieces 1 and 3 in one instance) is gone, while
  a joint triangle (two axes) is kept. A sliver within 2.5e-4 of a run step of the provoking vertex survives (2.7 mm
  on a 10.9 m bridge). Leaves / cards / fronds: CSLeafCullTree (7d record path). Tubes: a strand is dropped when all
  its segments are hidden.
  Crack joints (fix round 3): when two neighbouring segments of an axis are both kept on different runs (a cracked
  limb on its fibres), the joint ring (the first segment's t 1 ring, shared by both) can be on one side only. So
  either it moves to the second segment's range start and the ring before it slides to the first segment's range
  end, or it stays and the second segment's first ring slides back to its range start - whichever slide is shorter
  (`ShrubCut.CrackJoint`; ring spans per segment x LOD in `_ShrubSegRings`, `ShrubCut.RingSpans`; the draw's LOD in
  `_ShrubBarkLodIndex`). Neither side loses kept wood; one ring moves to the cut (up to one ring spacing). With
  neither slide possible (an axis start with no inner ring against a one-ring segment), the side that loses less
  keeps the joint ring.
  Fix round 4 (`ShrubCut.MoveOk`): when the first segment has its end ring only, the ring before the joint ring is
  the previous segment's end ring, and it slides only while that segment is kept whole to its end on the same run.
  Otherwise the joint ring stays: either the previous segment is hidden (its ring is rebuilt at this segment's range
  start), or there is a second crack just before it (that ring is the other joint's ring and goes onto this
  segment). When both sides of a crack have one ring each (pine at LOD0/1), the joint ring can serve only one of
  them, and the smaller side's kept length is lost (harness ONERING bound: 0.9 cm on pine 9). A moved ring takes its
  bark V (UV0.y, metres along the stem) from its new t (`ShrubCut.BarkAlongShift` = shader `cutDV`), so the bark
  texture keeps its scale beside a cut.
  Player builds: `_SHRUB_CUT` is a shader_feature_local, so a build keeps it only if an included material uses it:
  `Materials/TreeBarkInstancedCut.mat`, referenced by `GpuFloraLab.treeBarkCutMaterial` and handed to the system as
  `ShrubSystem.CutBarkTemplate` (the run-time copy takes the bark material's properties). Any other owner of a tree
  ShrubSystem must reference it the same way.
- `AddPiece(i)` (same variant + transform, own cut record, at most 2 per source), `RemovePiece(p)`. Piece lifetime: a
  piece lives until RemovePiece (or RemoveInstance); removing its source first orphans it (it stays, drawn, and its
  source's count is freed) and RemovePiece still frees it, with its slot and cut record.
  `Frames(i, out first)` (valid until the next Tick / rebuild).
- Gaps: impostors, ShrubRenderer, the old leaf path (F5 off) and partial tube strands ignore cuts; end caps are the tool's.
- GpuFloraLab Shift+B: cut the nearest oak's biggest limb + a driven piece 4 m out (again: undo).

## Snow on trees, part 1: load + droop (GPU trees plan 2026-12-23, Task 7k; ShrubSystem only)

Agreed with the weather / wood session (their spec: `docs/research/snow-refs/SNOW_RULES.md` in the main repo, "What we
give you"). The snow LOOK (ridges, clumps, tint) is part 2, not built yet.

- The formula: `ShrubSnowDroop.cs` + `Shaders/Compute/ShrubSnowDroop.hlsl` (frozen twins, shared with the weather
  session's rods: `Angle`, `Turn`, `SnowDroopK` 1.5e-6, floor radius 0.035 m, cap 1.2 rad; do not change one side
  alone). Fix round 2 (the one agreed change, with the weather session): `Turn`'s hard clamp at straight down became a
  soft hang limit, `Hang(e, angle)` / `ShrubSnowDroopHang`: the elevation e - angle eases by tanh into
  -`SnowDroopHangLimit` (1.22 rad, ~70 deg) over the last `SnowDroopHangKnee` (0.35 rad); a segment already hanging lower
  keeps its own elevation; angle 0 gives e exactly, it never lifts, the tanh argument is clamped to 10 in both twins.
  At 25 kg/m2 HighCrown's twigs folded in to the trunk went 129 -> 0 (WindProg SNOW25). Built on them for us: `Local` (the droop as a rotation vector in a segment's rest frame, relative to its
  sprout frame q0) and `LoadOf` (which load a segment reads), with HLSL twins of the same names.
- `ShrubSystem.SetSnow(i, kg)` (kg/m2 of crown from above; negative = the global shader float `_TreeSnow`, which the
  weather session sets and ShrubSystem only reads; every instance starts at the global) and
  `SetSnowFromPose(i, on)` (while i is driven or a piece AND posed - fix round 1: a slot that has had its first
  `UploadPose` - each segment's load is its uploaded frame's `pivotPrev.w`).
  `SnowOf`, `SnowFromPose`, `SnowRecord` read back (`SnowFarRecord`: the whole record). Pieces start with their
  source's snow. CPU book: `ShrubSnowBook` (ShrubDriven.cs). GPU: `_ShrubSnow`, one float4 per instance (x load, y 1 =
  the pose carries it now; fix round 2: z the far load eased toward x or the global by `ShrubSnowBook.Ease` each Tick,
  the slots' own ease, < 0 = settled on the global; w its rate; a new instance takes its first value at once, no step
  this frame lands it at once);
  ShrubInstance and every other record are unchanged. The global load and the bends ride in `_ShrubWindResp.zw` (its
  spare lanes), so no other kernel's binary changed.
- Bends: `ShrubSpecies.snowBends` (pine 0.95, oak 0.55, olive 0.3, hazel / bramble 1). The weather session's
  `PlantSnow.bends` is its copy of the same number: change both together.
- Holds (fix round 1): `ShrubSpecies.snowHolds`, kg/m2 (pine 25, oak 24, olive 18, hazel / bramble 14). Only the
  global is capped: `ShrubSnowDroop.GlobalLoad(common, holds, bare) = min(common x lerp(1, 0.4, bare), holds x
  lerp(1, 0.25, bare))`, bare 0 for now (`ShrubSystem.GlobalSnowLoad`). SetSnow values and per-pose loads are not.
- Undriven trees (CSStep, `ShrubWindModel.Step(..., snow)` is the CPU mirror): per segment, the instance load eases
  into `ShrubSegState.extra.x` (critically damped, its rate in `extra.y`: 63 % in 0.8 s rising, 1.0 s falling - fix
  round 1: the old first-order 0.3 s release rang 5-11 swings on the pines at 25 kg/m2), and the droop is added to the
  wind spring's target (`ShrubSlotDroop`: the far pose's own turn of the segment at ramp 0, `ShrubSnowDroopLocal` of the
  eased load at ramp 1); the state's clamp grows by its size. q0 is the segment's
  last composed sprout frame, so the parent's droop (and wind) carries it: children inherit, bends add along a limb,
  and Turn's soft hang limit keeps each segment's own turn above ~70 deg down. Leaves, cards and tufts ride the segment
  frames as before. Load 0 (or bends 0): the step is the old one bit for bit, and a tree pays one record read per group.
- Driven instances: no droop from us (CSStep does not step a driven slot; the tool's pose carries it). Hand-back (fix
  round 1, `ReleaseDriven` of a posed slot): the slot is flagged `SHRUB_SLOT_FROMPOSE` until its wind is in; the reset
  seeds the eased load and the springs at the exact droop from the driven pose still in its frames, unramped: no jump
  to rest and sag back.
- Far trees (fix round 1): an instance without a wind slot draws its variant's drooped rest pose. `CSSnowPose` (one
  group per variant) stores levels 1..3 at holds x 1/3, 2/3, 1 (level 0 = rest) and level 4 at the global load, scale
  1, no wind, the object's -y as down (one pose fits every yaw; a tilted instance droops along its own -y, and its slot
  eases that to world down over its 1 s ramp), in `_ShrubSnowPose` (3 float4 per level and segment). `ShrubFrame`
  (Shrub.shader: every pass, shadows and LODs) and `ShrubSlotFrameRO` (the culls' leaf / tube / pad paths): a tree on
  the global draws level 4 (exact), one with its own SetSnow load blends the two stored levels around its eased far
  load z (fix round 2: the global level takes its place among the fixed ones by load, so an ease back to the global
  lands exactly on level 4; `ShrubSnowFarBindRec` / `ShrubSnowFarPick`). **Far drawing clamps a per-instance load to
  holds** (`ShrubSnowFarLoad`): a SetSnow above the species' holds draws as holds until the tree has a slot, whose
  exact droop takes the full load. Level 4 is rebuilt alone when the global moves by more than
  `ShrubSystem.SnowPoseGlobalStep` (0.05 kg/m2); slots then read that same built global. A new slot seeds from that
  pose (its eased load and rate from the record's z, w) and its droop target is the far pose's turn at ramp 0 (so it
  composes the same pose), the exact droop at ramp 1; it ramps back to it before it is freed. Fix round 2: a slot's
  composed frames are also blended with the far pose by `_WindSlots` word 3 (`ShrubSystem._slotDraw`,
  `ShrubSystemCpu.SlotDrawStep / SlotDrawWeight`): 0 -> 1 over `SlotDrawSeconds` (0.5 s) after it is taken, its wind
  ramp waiting meanwhile (`SlotStartAge` -0.5 s), and back to 0 before it is freed; so between two levels (the far
  pose blends by chord, the slot composes turns: up to ~0.3 m apart on a big pine) it starts and ends exactly at the
  far pose. The cull box
  (CSInstanceCull, `RecomputeBounds`) grows by `_ShrubSnowFar.w` x scale for a tree with snow (its load or its eased far load; the largest drooped end
  shift at 2 x the heaviest load seen, CPU `ShrubWindModel.SnowPoseShift`). Built when a tree first has snow; rebuilt only
  (all four levels) when holds or bends change (> 1 %) or the variants are repacked; the pad when the heaviest load
  grows > 10 %. No snow
  anywhere: `_ShrubSnowFar.x` = 0, a 48-byte stub, nothing read. CPU twins: `ShrubWindModel.SnowPose / SnowPoses /
  SnowFarPose`. Between two stored levels the blend lerps pivots, so a drooping limb's chord is a little short; the
  draw blend above hides that at a slot's start and end (the harness's FAREDGE row: first / out 0, the per-frame move no
  larger than without it; FARSET: a far tree's SetSnow eases, a slot taken mid-ease starts at its far pose).
- ShrubRenderer (F3 path) and ShrubWind.compute (frozen) have no snow.
- GpuFloraLab Y: `labSnow` off / 0 / 4 / 12 / 25 kg/m2 on every tree instance (system path).

## Leafy-twig cards, crown normals, foliage calm (GPU trees plan 2026-12-23, Task 7h; SpeedTree's methods, no SpeedTree asset)

- **Twig cards** (`twigCards`, `ShrubCardKind.Twig`, A/B `ShrubBuild.TwigCardsEnabled`): the oak's cards are leafy twig
  sprays on the pads' real twigs, placed by the frond code (`PlaceFrondCards(..., twigCard: true)`: the twig's own
  growth direction, its pitch kept, turned `twigOutward` away from the pad centre; the face holds world up as far as it
  can). Every frond knob (`frondLength / Coverage / Fill / Droop / Fold / Fan / Roll`, `maxFrondCards`) drives them, and
  `ShrubClumps.Check` runs its frond checks on them (`ShrubCardKinds.FrondLike`). The shader draws them as fronds
  (kind 3); with `_ShrubCrown.w = 1` the near rows (vertex ids < 32) narrow to the spray's outline
  (`ShrubTwigOutline`: 24 % less card area than the full quad). The far and LOD quads stay full, so the far cover holds.
  The crown's loose leaves stay over them. Atlas: `Textures/Shrub/Twig_Oak.png` (`Tools~/ShrubTextures/gen_twig_atlas.py`).
- **Crown normals** (`crownNormalBlend`, `crownPuffiness`, `crownNormalLocal`, `crownLobeRadius`; `_ShrubCrownNormal`):
  SpeedTree's "Parent Puffiness" plus its "Anchor Shift > Puffiness". Each leaf or card's mass normal is blended toward
  (rest point - centre) and puffed by its card-local offset. The centre per volume is `ShrubData.VolumeLobes`, a side buffer
  `_ShrubLobes` (float4, w = 1): with `crownLobeRadius > 0` and the merged crown, the pad centre mean-shifted 4 steps
  over the crown's blobs; otherwise the crown's centre. It is shading only (positions never change; every pass computes
  it in the vertex, or in CSLeafCullTree for the prep) and both faces share it. The fragment floors `vb` at the blend.
- **Look round (controller + user):** `twigHideBark` drops the leaf volumes' own twigs from bark LOD0/LOD1 (as LOD2
  already did; the sprays carry their twig, so no bare twig web past the foliage); `twigLodPixelScale` (oak 1.8) raises
  the twig cards' leaf-LOD pixel thresholds (`ShrubLeafLod.CardLodPixels`, the system and the harness alike) so the big
  sprays take the mid mesh beyond ~25 m. Without a merged crown, `crownLobeRadius > 0` mean-shifts over the leaf
  volumes themselves: one crown-normal centre per foliage clump (PineHighCrown).
- **Foliage calm** (`foliageWindCalm`, `_ShrubCrownNormal.w`): the leaves and cards follow their twig's wind turn only
  (1 - calm) of the way from the pad's frame, and flutter (1 - calm) as much. The bark, tubes and the wind sim are untouched
  (the user liked the pines' sway). Pines 0.35, oaks 0.

## Cloud clumps (GPU trees plan 2026-12-23, Task 7j; PineHighCrown, then OakTree)

- **Why:** fronds lining the limbs leave each clump a thin see-through layer; a cloud needs its VOLUME filled (the user:
  "there is none of that cloudy texture"). Option (c) of the plan, built with ONE card kind: frond / twig cards placed
  as a skin of tufts plus inner tufts. Records, passes and draws are unchanged.
- **Field** (`cloudClumps`, A/B `ShrubBuild.CloudClumpsEnabled`): with the oak's merged crown, its `ShrubCrownField`;
  otherwise `BuildCloudField` = every clump pad's ellipsoid, the vertical radius raised to `cloudThickness` x its mean
  horizontal radius, all x `cloudInflate / CloudIsoShare` (a lone blob's iso sits at 0.5745 of its radii), weight 1,
  x `crownNoise` (billows). Pads closer than about their size merge into one mass; separate limbs keep sky between them.
  `cloudInflate` / `cloudThickness` only shape this per-pad field: the merged crown (the oak) ignores them (not in its asset).
- **Tufts** (`PlaceCloudTufts`, stream seed + 0xC10D0000): skin tufts until their opaque area reaches the field's area x
  `frondCoverage` (underside thinned by `cloudUnderside`); `cloudShell` of all tufts are skin, the rest inner. A skin tuft
  has its middle 0.05-0.35 m under a surface point; its spine runs along the surface (`cloudUpBias` up the slope) and
  rises `cloudTilt` x0.6-1.4 out of it; its face is the surface normal, rolled +-min(`frondRoll`, 30 deg). An inner tuft
  sits 0.5-1.6 m in and tilts twice as steeply. Each is tied to its nearest pad twig point (t quantised first) and rides
  it; a tuft farther than `MaxCrownOffset` - 0.05 from any twig is dropped (no floaters). Over `maxFrondCards` the tufts
  grow (<= `FrondMaxGrow`), then the cover drops.
- **Baked clump AO** (hash bits 10-15, `ShrubLeafShapes.CloudAo`): (1 - `cloudInnerDark` x depth / 1.2 m) x
  (1 - `cloudUnderDark` x (1 - e^(-above / 1 m))), depth = the middle's distance to the skin, above = the foliage straight
  above it (the clump's own underside, lower clumps under higher ones). Droop stays in bits 4-9, the atlas cell in 0-3.
  A cloud build that falls back (no clump surface) writes a neutral `CloudFallbackAo` 0.6 there, not full light.
- **Shader** (`_ShrubCloud`, `ShrubLook.CloudVector`; TREELEAF only, outside the cbuffer): x 1 = the frond vertex
  (`ShrubFrondVertex`) and the ShrubSystem prep (`ShrubPrepFrond`) take the baked AO as the card's AO. Forward, frond /
  twig cards only: the sun term is x lerp(1 - `cloudSunShadow`, 1, ao) x (1 + `cloudRim` x sat(volN . L) x ao^2)
  (the clump's own shadow + a lit rim on the sun side) instead of x lerp(0.6, 1, ao). Shading only: no position changes.
  The light through the blade is x lerp(0.15, 1, ao) / lerp(0.6, 1, ao) too, so dark inner tufts don't glow back-lit.
  The crown normals then shade each clump round its lobe centre (PineHighCrown `crownLobeRadius` 2.6: one per clump).
- **Checks:** `ShrubClumps.Check` treats cloud builds like the merged crown (cover over `CrownArea` x the skin share,
  floaters); the harness CLUMPS row prints `crown cover ... floaters`. Tests (UNRUN): `Cloud_HighCrownFillsClumps` (and
  >= 85 % of tufts face out of their lobe centre), `Twig_OakSpraysAlongTwigs` (oak: >= 65 % face out, AO in 0.05-1, dark + lit).

## Olive cloud crown, loose leaves on their twigs (GPU trees plan 2026-12-23, Task 7l)

- **The olive is on the cloud path.** OliveTree uses twigCards + cloudClumps with its own spray atlas,
  `Textures/Shrub/Twig_Olive.png`. Bake it with `Tools~/ShrubTextures/gen_twig_atlas.py --species olive`.
  - Each cell is an olive spray: opposite lanceolate leaves, about a third of them turned over (the silver underside); fill 0.163.
  - The round Cluster_Olive.png cards (the "disk fans") are no longer built. The atlas stays on disk, unused.
  - crownField is off for the olive. The tufts fill the pads' own cloud field (cloudInflate 0.7, cloudThickness 0.6), as on
    PineHighCrown, so the clumps stay separate masses with sky between them.
- **`crownLeafReach`** (a ShrubBuildSettings bool; default off = the Task 7c rest offsets, bit for bit). On the merged crown,
  a loose leaf farther from its twig point than petiole + blade + `ShrubBuild.CrownLeafReachSlack` (0.02 m) is pulled in
  to that reach.
  - If the pull leaves it deeper inside the crown than `crownLeafBand`'s inner edge, it is dropped and re-drawn (the
    placement loop's guard allows count x 4 tries).
  - It is on for OakTree, OakTreeCalm and OliveTree. On the olive it is a no-op while crownField is off: those leaves
    already sit on their twigs.
  - The harness `LEAFREACH` row reports the leaves beyond reach, their count and area (sum of L^2), and the pulls and drops.
- **The oak's loose leaves** (OakTree, OakTreeCalm): bladeLength 0.12-0.2 -> 0.22-0.32 m, leavesOverClumps 24000 -> 10000.

## Layered pine masses, traced from a photo (GPU trees plan 2026-12-23, Task 7m; PineHighCrown)

- **Why:** the 7j cloud crown read as round, smooth broadleaf balls (the user: "too round and it doesn't read as pine").
  A Scots pine photo was traced (`Tools~/TreeTrace/trace.py`, target `targets/pine_highcrown.json`, overlay
  `targets/pine_highcrown_overlay.png`) and PineHighCrown scored and tuned against its measures (`score.py`). The aim is
  the photo's character, every seed different, not one seed copying its outline.
- **Three knobs, all off by default** (the pads' cloud field only; the merged crown, i.e. the oak, never reads the first and the last):
  - `cloudFlatBase` (0..0.9): each pad's blob is turned to world up (its heading kept, the limb's pitch and roll dropped).
    Its underside is squashed to (1 - this) x its upper half (`ShrubCrownField.Blob.under`). The result is a flat underside under a domed top.
  - `cloudLayerGap` (m): seeded horizontal sky gaps about this far apart cut through the cloud field
    (`ShrubCrownField.LayerGaps`, a multiplier after the noise).
    - Each gap's top is a plane tilted up to 6 deg: the mass above it gets a flat underside.
    - Its bottom hangs 0.35 x gap lower, minus billows: the mass below keeps a lumpy top.
    - A 2D noise opens each gap over only about 60 % of the crown, so it never slices the whole crown.
  - `cloudRagged` (0..1): this share of the rim tufts (the surface facing sideways) rise toward `CloudRaggedTilt` (70 deg)
    and grow up to 1.4 x as long, their middle just outside the skin: sprays poking past the outline.
    - The choice is hashed, so it makes no extra random draws.
- **Dark undersides** come from the existing baked AO (`cloudUnderDark`: the foliage above a tuft). A flat shelf has
  the whole mass above its underside.
- **Tools:**
  - `render_side.py` draws a harness dump like the photo (orthographic, level, white background, box-filtered to the
    photo's pixel height). It is an OFFLINE APPROXIMATION of the Unity look.
  - `score.py` = render -> trace -> a weighted distance to the target (terms and weights in its docstring).
  - The harness's `SHRUB_DUMPONLY=1,2,3` (with a dump folder) builds and dumps only those seeds: the fast tuning loop.

## Bark tubes (`barkMode = Tubes`, keyword `_SHRUB_TUBE`)

- **Strands** (`ShrubBuild.BuildTubes`, after the LOD0 sweep): every axis chain cut into runs of <= 4 consecutive segments.
- **Bins** (`ShrubTubeCpu`): bin 0 8 sides x 4 rings a segment (154 vertices a strand), bin 1 5 x 2 (55), bin 2 3 x 1 (21);
  never more sides than the level allows (`MinBin`). Pick in pixels of the strand's thickest radius from its REST first pivot
  (no sway flicker): drop under `tubeDropPixels` 0.5 (dithered x 0.6-1.4 per strand), bin 0 from `tubeBinPixels.x` 4, bin 1
  from `.y` 1.5 (dither x 0.8-1.2). The shadow list uses `tubeShadowBin` (1) and the same drop.
- **Topology.** One template index buffer per bin; `SV_VertexID` -> (template ring, side). The template is stored end first,
  so the tip cap hangs off ring 0; rings unused by strands under 4 segments, and caps inside an axis, are NaN positions
  (the rasteriser drops them, the VS still runs them).
- **Shape.** Ring centre / tangent from the same Hermite as SweepAxis, radius from ShrubBuild's `RingRadius` (taper, collar,
  root flare, lumps with the same hash, ovality), normal tilted by an analytic dr/ds (the mesh uses a central difference),
  seam from the segment's recorded side; UVs as the mesh bark; every ring vertex moves by its own segment's frame at its t.
- **Joints.** A strand's first ring is evaluated from the segment that ends there at exactly t = 1, so both strands compute it
  from identical inputs (bit-equal: `Tube_JointsBitEqual`); forks keep the sunk start ring + collar flare (`StartRingAt`).
- **Fallback.** No tube material, no tube lists (`tubeListCapacity` 0) or no tubes in the variants: `Tubes` draws the mesh bark.
- **Cost model** (harness `tVerts`, not measured): nothing dropped 1.29x the LOD0 mesh's vertices, at 5 m 0.27x (because ~70 %
  of the strands, the 1-2.5 mm twigs, are dropped), 15 m 0.11x, 30 m 0.07x; the tube VS is ~3.7x the instanced mesh VS in
  DXBC instructions. Next step if tubes must win without the drop: a per-(variant, bin, ring) rest-ring cache.

## Measurement (GrassLab HUD, F1)

- **GPU ms**: `GrassLabPerf` reads `FrameTimingManager` (`GPU x.xx ms (FrameTimingManager)` or `GPU n/a`: Player > Frame
  Timing Stats is off; turning it on is the user's call, else a Development build or the Profiler's GPU module), CPU main /
  render thread, and GPU Recorder samplers `Grass.Cull`, `Shrub.Wind`, `Shrub.Cull` + URP pass totals. Measure with the
  Scene view closed and the Game view maximised.
- **Toggles**: 1 bark, 2 leaves, 3 leaf shadows, 4 bark shadows, 5 wind step, 6 extra cameras; H Hi-Z; F2 freeze cull
  (`PlantCullFreeze`: culls keep the frozen eye, planes and pyramid, yellow frustum lines); F3 shrub path (renderers ->
  system mesh bark -> system tubes); F4 sweep (each row 1 s settle + 2 s median, round robin x 3; rows: all on, 1-6 off,
  H off, blade occlusion on / off, shrub path renderers / system mesh / system tubes; table on the HUD and in the log).
- **Decision rule**: a path or part becomes default-on only if its row is <= the row it replaces at all four views (start,
  among the shrubs, behind the O wall / a hill, ~40 m), noise band +-0.05 ms, three repeats.

## Knobs

- `ShrubSpecies`: `build` (heightRange, radiusScale, ringSidesByLevel, lumpAmplitude, collar, rootFlare, volumeScale/Flatten/Ahead/Lift,
  twigsPerVolume, maxLeaves 1400, leavesPerSquareMetre 70), `barkTileMetres` 0.22, tints, `translucency` 0.55, `bladeWidthRatio` 0.82,
  `teethPerSide` 14, `yellowingFraction` 0.18, `damageFraction` 0.12.
- `ShrubRenderer`: `windScale`, `trampleScale`, `trampleHeight`, thinning, `lodDistance`, `farShading`, `billboard`, `barkLodDistances`,
  `barkLodFade`, `occlusionCulling`, `shadows`, `targetCamera`, `debugView`.
- `ShrubSystemSettings` (GrassLab `shrubSystemSettings`, read when the system is built): `windDistance` 40, `windPool` 16,
  `windScale`, `trampleScale`, `trampleHeight`, leaf thinning / LOD / shading as ShrubRenderer, `barkLodDistances` (10, 24),
  `barkLodFade` 2, `occlusionDepthMargin` 0.05, `shadows`, `layer`, capacities (`instanceCapacity` 1024, `leafListCapacity`
  16384, `barkListCapacity` 256, `tubeListCapacity` 16384), tubes (`tubeShadowBin` 1, `tubeDropPixels` 0.5, `tubeBinPixels`
  (4, 1.5)); `ShrubSystem.barkMode` Mesh (default) / Tubes.
- `GrassLab.shrubPath`: Renderers (default) / SystemMesh / SystemTubes (F3).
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
- Lab stats come from the Game camera only (`statsCamera`); with `statsCamera` empty, from whichever camera culled last.
- Wind above about 30 m/s reads as a storm (volume twig tips reach about 100 degrees).
- Bark up to about 37k triangles per shrub at LOD0; leaves 1400 at most (with the shell ~750-920, + one 42 / 26-vertex core per volume). GPU cost: read it with the GrassLab HUD and F4 sweep (no numbers recorded yet).
- No scatter, no impostor: this is the lab shrub, six at fixed seeds.
- ShrubSystem: one species per system (the species' bark / leaf look constants are per system); instances do not move (add /
  remove only); the wind eye is one camera (statsCamera, else Camera.main); stats are the stats camera's; tube shadows are
  per camera (its own swept frustum), like the leaves.
- The F3 baseline (`ShrubRenderer`, `ShrubWind.compute`, the `''` / `_SHRUB_LEAF` byte-identity gate) is deleted after the
  user signs off the ShrubSystem paths.
- Nothing of the ShrubSystem has run on a GPU yet (tests UNRUN): RenderMeshIndirect with a start command, the static instance
  context in the shader, DispatchIndirect with y = listed instances, NaN-culled template rings, the `_SHRUB_TUBE` ->
  `_SHRUB_INSTANCED` define, the f16 sink, MotionVectors' previous frames.
