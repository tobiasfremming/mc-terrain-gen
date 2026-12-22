using UnityEngine;

// One grass sub-type (look pass 1 Task 2, Ghost of Tsushima). CSScatter picks a type per blade from the type map
// (GrassSettings.typeMap) and stores its index in the record's type byte. Everything scales the shared settings.
// Straws (Task 4) and flowers (Task 6) reuse the type id as their kind. TODO(flora): pampas.
// The head a flower kind draws (Grass.shader _GRASS_FLOWER, GrassFlowerHeadPt; = _GrassFlowerKind.x).
// Meadow pass Task 4: 8..11 are low meadow weeds (Config/GrassWeedSettings.asset), drawn by the same variant from the same
// strip, their lobes placed around the plant instead of on a head (GrassWeedPoint).
// Bramble + clover plan Task 2: 12 is white clover, a weed too (ground-frame trefoils + a round head built inside the weed
// path; not the flower layer's Ball clover).
public enum FlowerHead
{
    Daisy = 0, Cup = 1, Clustered = 2, Ball = 3, Dandelion = 4, Poppy = 5, Cornflower = 6, Yarrow = 7,
    Plantain = 8, DandelionRosette = 9, Fern = 10, Sorrel = 11, WhiteClover = 12,
}

[System.Serializable]
public class GrassType
{
    public string name = "meadow";
    [Tooltip("Blade height x this.")]
    [Range(0.1f, 3f)] public float heightScale = 1f;
    [Tooltip("Blade width x this. The record stores the width against 2 x bladeWidth, so past ~1.6 the widest blades clip.")]
    [Range(0.2f, 1.6f)] public float widthScale = 1f;
    [Tooltip("Static tilt (lean, the random and away-from-clump part; not the downhill slope part) x this.")]
    [Range(0f, 3f)] public float tiltScale = 1f;
    [Tooltip("Blade bend (arch) x this.")]
    [Range(0f, 3f)] public float bendScale = 1f;
    [Tooltip("Added to how far the tip goes toward the dry yellow (0 = only the grass map's dryness and the clump).")]
    [Range(-1f, 1f)] public float tipYellow = 0f;
    [Tooltip("Voronoi clump cell size x this (clumpCellSize is the base).")]
    [Range(0.1f, 4f)] public float clumpCellScale = 1f;
    [Tooltip("Blade density x this, relative to the biome's grassDensity (which still multiplies). Blended by the type map's weights per triangle; the per-blade pick is weighted by it too.")]
    [Range(0f, 4f)] public float density = 1f;

    // Straws/thatch/ground pass Task 4: a cluster layer (GrassSettings.clusterCellSize > 0) drawn with a _GRASS_STRAW
    // material treats each type as a straw kind: the cluster picks one by the types' density (as weights), and these
    // shape and colour it. Grass layers ignore them.
    [Header("Straw kind (cluster layers drawn with a _GRASS_STRAW material; grass ignores these)")]
    [Tooltip("sRGB stem colour. Each cluster moves it toward GrassSettings.clusterGreenColor or clusterBleachColor (clusterColorVariation).")]
    public Color strawColor = new Color(0.80f, 0.70f, 0.45f, 1f);
    [Tooltip("sRGB seed-head colour (headLength > 0), moved per cluster like the stem but less.")]
    public Color headColor = new Color(0.70f, 0.55f, 0.28f, 1f);
    [Tooltip("Fraction of the stem's length that is a seed head at the top (0 = no head: the tip bleaches instead).")]
    [Range(0f, 0.5f)] public float headLength = 0f;
    [Tooltip("The head's widest point x the stem's width.")]
    [Range(1f, 5f)] public float headWidth = 2.5f;
    [Tooltip("0 = an ear (wheat/oat: widens fast, narrows toward the top), 1 = a cylinder (foxtail/timothy).")]
    [Range(0f, 1f)] public float headShape = 0f;
    [Tooltip("The head's smoothness (the stem's is GrassSettings.strawSmoothness). Ears are rougher than the glossy stem.")]
    [Range(0f, 0.9f)] public float headSmoothness = 0.45f;
    [Tooltip("The head's translucency x the material's (a fluffy foxtail head glows when back-lit).")]
    [Range(0f, 4f)] public float headTranslucency = 1f;
    [Tooltip("The stem narrows by this over its top 30 % (under a head: the neck).")]
    [Range(0f, 0.8f)] public float tipTaper = 0.3f;
    [Tooltip("Degrees. Most a node turns the stem above it (each node by 40..100 % of this, by hash).")]
    [Range(0f, 30f)] public float nodeKinkDeg = 6f;
    [Tooltip("Chance a stem has a second, upper node kink (zigzag); the lower one is always there.")]
    [Range(0f, 1f)] public float secondNodeChance = 0.5f;
    [Tooltip("Chance a stem is broken: it folds over at its lower node, outward, by brokenFoldDeg.")]
    [Range(0f, 1f)] public float brokenChance = 0f;
    [Tooltip("Degrees a broken stem folds at its node (+-15 % by hash).")]
    [Range(0f, 150f)] public float brokenFoldDeg = 95f;

    // Meadow pass Task 2: pendant pieces hanging from a straw's top (an oat's spikelets on pedicels, a reed's plume
    // branches, barley's awns). Drawn only by a straw layer whose strip has room for them (highLodSegments = 12 + 5 x
    // pieces, GrassSystem.StrawPendantSegments); every kind of that layer pays the longer strip (unused rows collapse).
    [Header("Straw pendants (pieces hanging from the top; 0 = none)")]
    [Tooltip("Pieces per stem (spikelets, plume branches, awns), at most 10 and at most what the layer's strip holds.")]
    [Range(0, 10)] public int pendantCount = 0;
    [Tooltip("Fraction of the stem (t) where the attachments start; they spread from here to the top (0.7 = the top 30 %). Over an ear: its start (1 - headLength).")]
    [Range(0.5f, 1f)] public float pendantStart = 0.72f;
    [Tooltip("Degrees between the stem and a piece where it leaves it (+-20 % per piece). Oat pedicels ~55, plume branches ~35, awns ~15.")]
    [Range(0f, 90f)] public float pendantSplayDeg = 50f;
    [Tooltip("How far a piece's body hangs from its splay direction toward straight down under its weight (0 = sticks out, 1 = hangs plumb). The pedicel loses this much of its rise and sags by 60 % of it.")]
    [Range(0f, 1f)] public float pendantDroop = 0.8f;
    [Tooltip("Metres: the pedicel (thin stalk from the stem to the body), +-15 % per piece; 0 = the body starts on the stem (awns).")]
    [Range(0f, 0.15f)] public float pendantPedicel = 0.03f;
    [Tooltip("Metres: the body's length (spikelet, plume branch, awn), +-15 % per piece.")]
    [Range(0.005f, 0.3f)] public float pendantLength = 0.022f;
    [Tooltip("Metres: the body's widest width (never drawn narrower than ~1/3 pixel).")]
    [Range(0.0005f, 0.03f)] public float pendantWidth = 0.005f;
    [Tooltip("1 = pieces all around the stem; toward 0 they gather on one side, over the stem's nod (a reed's one-sided plume).")]
    [Range(0f, 1f)] public float pendantSpread = 1f;
    [Tooltip("How much a piece swings with the wind, x the stem's own push (above 1: the heads swing more than the stem).")]
    [Range(0f, 4f)] public float pendantSwing = 1.5f;
    [Tooltip("Flutter of a piece across its hanging direction (unit-vector amplitude, ~radians): calm 30 %, more with wind and gusts.")]
    [Range(0f, 0.6f)] public float pendantFlutter = 0.15f;
    [Tooltip("How much the body arcs from the pedicel's direction into its hanging direction (0 = straight).")]
    [Range(0f, 1f)] public float pendantCurve = 0.5f;

    // Straws/thatch/ground pass Task 6: a patch layer (clusterOwnEachStem) drawn with a _GRASS_FLOWER material treats each
    // type as a flower kind: strawColor is the stem's colour, headColor the petals', headSmoothness / headTranslucency the
    // petals' look. Grass and straw layers ignore these.
    [Header("Flower kind (patch layers drawn with a _GRASS_FLOWER material; grass and straws ignore these)")]
    [Tooltip("Daisy: a raised yellow disc and flat petals. Cup: broad petals rising around a small centre (buttercup). Clustered: 1-3 small ball heads, the side ones on pedicels. Ball: a round head of crossed discs over three leaflets (clover). Dandelion: a full flat head of strap florets in two rings (flowerAccentChance of them a white seed clock). Poppy: four broad petals in a cup, dark blotches and stamens, a green capsule (flowerAccentChance of them a nodding bud). Cornflower: a ring of ragged funnel florets over a green involucre. Yarrow: a flat umbel of nine small white floret clusters (flowerPetalWidth = a cluster's radius). Weeds (meadow pass Task 4, the weed layer): Plantain = a rosette of broad ribbed leaves + a thin seed spike (sometimes two); DandelionRosette = flat toothed leaves, no stalk; Fern = one or two arching fronds of pinna pairs; Sorrel = arrow leaves + a tall stalk with a rust-red seed panicle; WhiteClover = trefoil leaves on short petioles lying near the ground (bramble + clover plan Task 2), flowerAccentChance of the plants also a round white head on a slightly taller stalk.")]
    public FlowerHead flowerHead = FlowerHead.Daisy;
    [Tooltip("Metres: the head's radius (petal tip / ball radius; clustered: each small head's), +-15 % per flower.")]
    [Range(0.002f, 0.06f)] public float flowerHeadRadius = 0.02f;
    [Tooltip("Daisy / cup: petals (3..11). Clustered: small heads per stem (1..3). Cornflower: florets (5..9). Ball, dandelion, poppy, yarrow: unused (fixed). Weeds: leaves (white clover: trefoils of a flowering plant, 1..3; a leafy plant has one more).")]
    [Range(1, 11)] public int flowerPetals = 9;
    [Tooltip("Degrees. Cup, poppy: how far the petals rise (a buttercup ~50, a poppy ~40). Daisy, dandelion: their slight rise (+- a per-petal jitter). Cornflower: the florets' flare (x 0.7..1.3 each). Weeds: the leaves' rise (white clover: the petioles' angle above the ground).")]
    [Range(-30f, 80f)] public float flowerCupDeg = 6f;
    [Tooltip("A petal's half width x the head radius (daisy strap ~0.14, buttercup ~0.5). Weeds: a leaf's half width x its length (white clover: a leaflet's).")]
    [Range(0.03f, 0.8f)] public float flowerPetalWidth = 0.14f;
    [Tooltip("The centre's radius x the head radius (daisy disc, cup centre). Weeds: the spike / panicle's share of the stalk, the fern's bare stipe; white clover: a leaflet's share of the leaf length (the rest is the petiole).")]
    [Range(0.05f, 0.6f)] public float flowerCentreSize = 0.3f;
    [Tooltip("sRGB centre colour: the daisy's disc, the cup's centre and petal bases, the clustered heads' undersides, the clover's pale floret bases. White clover (weed): the head's florets and the leaflets' pale chevron.")]
    public Color flowerCentreColor = new Color(0.95f, 0.72f, 0.10f, 1f);
    [Tooltip("sRGB second petal colour: each patch's petals sit between headColor and this (mostly per patch, a little per flower).")]
    public Color flowerPetalColor2 = new Color(0.98f, 0.96f, 0.88f, 1f);
    [Tooltip("sRGB accent on the petal tips of some flowers (flowerAccentChance): the pink-tipped daisy. White clover: the old, drooping florets at the bottom of some heads.")]
    public Color flowerAccentColor = new Color(0.86f, 0.45f, 0.55f, 1f);
    [Tooltip("Daisy: chance a flower has accent-tipped petals. Dandelion: chance it is a seed clock (in the accent colour). Poppy: chance it is a nodding bud. White clover: chance a plant flowers (a head on a stalk; the others are leaf-only, one trefoil more). Other heads: unused.")]
    [Range(0f, 1f)] public float flowerAccentChance = 0f;
    [Tooltip("Degrees: the most a head tilts away from up at random (per flower, by hash; on top of the sun turn and the stem's nod).")]
    [Range(0f, 60f)] public float flowerHeadTiltDeg = 18f;
    [Tooltip("Ball heads (clustered, clover, the white clover weed's head) are crossed cards whose rows all sit on the rim, so their radial normals lie in each card's plane: they lean this far toward the viewer (the light in the ShadowCaster), so the head shades like a sphere instead of flat cones. 0 = plain radial normals.")]
    [Range(0f, 1f)] public float flowerBallBulge = 0.8f;

    // Meadow pass Task 4: the weed heads (FlowerHead.Plantain .. Sorrel). Colours: strawColor = the stalk / rachis,
    // headColor -> flowerPetalColor2 = the leaves (per patch), flowerCentreColor = the spike / seed panicle,
    // flowerAccentColor = ripe spikes (flowerAccentChance of them). flowerPetals = leaves (plantain 3..9, dandelion rosette
    // 3..6, sorrel 1..4), flowerCupDeg = the leaves' rise, flowerPetalWidth = a leaf's (fern: a pinna's) half width x its
    // length, flowerCentreSize = the spike / panicle's share of the stalk (fern: the bare stipe's share of the frond).
    // White clover (bramble + clover plan Task 2): weedLeafLength = a leaf's petiole + leaflet, flowerCentreSize = the
    // leaflet's share of it, flowerCupDeg = the petioles' angle above the ground, weedSpikeRadius = the head's radius,
    // flowerAccentChance = the flowering share, flowerCentreColor = florets + chevron, flowerAccentColor = old florets.
    [Header("Weed kind (FlowerHead Plantain .. WhiteClover; flowers ignore these)")]
    [Tooltip("Metres: a rosette leaf's length (fern: the longest pinna's; white clover: petiole + leaflet), +-15 % per plant, x the layer's flowerSizeScale. Inner (younger) leaves are shorter.")]
    [Range(0.02f, 0.3f)] public float weedLeafLength = 0.12f;
    [Tooltip("How far a leaf arches back down toward its tip (x r^2 of its length; about sin(flowerCupDeg) lays the tip on the ground). Fern: the pinnae's droop.")]
    [Range(0f, 1f)] public float weedLeafSag = 0.3f;
    [Tooltip("Paler veins along each leaf, converging at its ends (per pixel): 1 = a midrib, 3 / 5 / 7 = parallel veins (plantain). 0 = none.")]
    [Range(0, 7)] public int weedRibs = 1;
    [Tooltip("Metres. Plantain: the seed spike's radius. Sorrel: a seed branch's half width. White clover: the flower head's radius (x flowerSizeScale).")]
    [Range(0.001f, 0.012f)] public float weedSpikeRadius = 0.004f;
    [Tooltip("Plantain: chance of a second flower stalk with its own spike. Fern: chance of a second frond. Others: unused.")]
    [Range(0f, 1f)] public float weedSecondChance = 0.5f;
}

// Everything that tunes the GPU grass, as an asset shared by TerrainGrass (the
// world) and GrassLab (the test scene). Which ground grows grass, how densely
// and in what colours is NOT here: that lives on each Biome (grassDensity,
// grassColorBase/Tip) so it travels with the biome like its shading does.
[CreateAssetMenu(fileName = "GrassSettings", menuName = "Marching Cubes/Grass Settings")]
public class GrassSettings : ScriptableObject
{
    [Header("Blade shape (m)")]
    public float bladeHeight = 0.55f;
    public float bladeWidth = 0.05f;
    [Range(0f, 0.9f)] public float heightVariation = 0.35f;
    [Range(0f, 0.9f)] public float widthVariation = 0.25f;
    [Tooltip("Random static lean per blade: sin of the tilt at the full per-blade tilt hash (blade heights the tip leans). The mean tilt is ~0.42 of it (0.35 -> ~8 deg). Its direction is the blade's own tilt azimuth (random, turned away from the clump centre). Baked at scatter time. 0 = blades stand straight before the wind and the slope touch them.")]
    [Range(0f, 1f)] public float lean = 0.35f;
    [Tooltip("0 = blades stand along the terrain normal, 1 = along gravity. Real grass grows toward the light, so mostly up.")]
    [Range(0f, 1f)] public float upBlend = 0.6f;
    [Tooltip("Blades tilt downhill on slopes: this x sin(slope angle) is added to the static tilt (blade heights) along the downhill direction. On top of upBlend.")]
    [Range(0f, 2f)] public float slopeBend = 0.6f;

    [Header("Clumps (Voronoi, world space)")]
    [Tooltip("Metres. Size of a Voronoi clump cell: the blades in one clump share height, facing, bend and colour.")]
    public float clumpCellSize = 1.8f;
    [Tooltip("Cells. Domain warp of the clump lookup by a low-frequency world noise, so clump borders wander instead of running straight. 0 = plain Voronoi.")]
    [Range(0f, 0.5f)] public float clumpWarp = 0.35f;
    [Tooltip("How far each blade turns toward its clump's facing. 0 = random facings (GoT), 1 = the whole clump faces one way.")]
    [Range(0f, 1f)] public float clumpFacingStrength = 0.25f;
    [Tooltip("Most a root is pulled toward its clump centre (fraction of the distance). Scaled per clump by a cubed hash (most clumps barely pull, a few fully) and faded to 0 at the clump border (over 0.35 cell of F2-F1), so bald patches stay rare, soft and irregular.")]
    [Range(0f, 1f)] public float clumpPull = 0.3f;
    [Tooltip("Clump height scale range: 1 +- this. Feathered across the border band, so neighbouring clumps never meet in a hard step.")]
    [Range(0f, 0.9f)] public float clumpHeightVariation = 0.25f;
    [Tooltip("Height scale of blades on the clump border (outskirts): blades shorten from 1 (half a cell of F2-F1 inside) to this on the border.")]
    [Range(0.2f, 1f)] public float clumpEdgeHeight = 0.55f;
    [Tooltip("Width of the short outskirts rim, in F2-F1 units (the clump lookup's distance difference, about 2x the true distance to the border, so 0.5 is a rim only ~0.25 cell wide). Raise toward 1.0 for a wider short rim.")]
    [Range(0.2f, 1.5f)] public float clumpEdgeBand = 0.5f;
    [Tooltip("How far each blade's static tilt turns from a random direction toward 'away from the clump centre' (GoT clumps splay outward). 0 = random lean directions.")]
    [Range(0f, 1f)] public float clumpAwayStrength = 0.5f;

    [Header("Grass map")]
    [Tooltip("Tileable, linear: R = height scale (0..1 -> 0.6..1.4), G = dryness (tips toward yellow), B = reserved type mask. None = neutral. TODO(world-domain): World Domain / biome maps replace it.")]
    public Texture2D grassMap;
    [Tooltip("Metres per repeat of the grass map.")]
    public float grassMapTile = 40f;

    [Header("Grass types (GoT type map)")]
    [Tooltip("Grass sub-types, at most 8; the record's type byte is the index. The type map's RGBA channels are the weights of types 0..3 (types 4..7 are reserved: no map channel reaches them yet). Empty = one default meadow type.")]
    public GrassType[] types =
    {
        new GrassType { name = "meadow" },
        new GrassType { name = "short dry", heightScale = 0.55f, tipYellow = 0.3f, density = 1.2f },
    };
    [Tooltip("World-space type weights, linear, tileable: RGBA = weight of type 0..3. Each blade gathers the 4 texels around its root (bilinear weights) and picks one type by its hash, so borders dither. None = type 0 everywhere. TODO(world-domain): World Domain / biome maps replace it.")]
    public Texture2D typeMap;
    [Tooltip("Metres per repeat of the type map.")]
    public float typeMapTile = 64f;

    [Header("Wind")]
    [Tooltip("The scene's WindField uses these settings when GrassLab/TerrainGrass create it (WindField.Ensure). Wind speed, gusts and the trample spring live there.")]
    public WindSettings wind;

    [Header("Placement")]
    [Tooltip("Ground steeper than this (degrees) starts thinning out.")]
    [Range(0f, 90f)] public float slopeStartDeg = 22f;
    [Tooltip("Ground steeper than this (degrees) has no grass.")]
    [Range(0f, 90f)] public float slopeEndDeg = 45f;
    [Tooltip("Multiplies every biome's grassDensity.")]
    public float densityScale = 1f;
    [Tooltip("Density multiplier per clipmap level. Coarser rings are far away and already thinned by the distance fade, so they need far fewer blades scattered.")]
    public float[] levelDensity = { 1f, 0.3f };
    [Tooltip("Highest clipmap level that gets grass. 0 = only the ring around the player (~48 m), 1 = out to ~96 m.")]
    [Range(0, 3)] public int maxLevel = 1;

    [Header("Distance")]
    [Tooltip("Far thinning starts (m): from here to fadeEnd 3 of every 4 blades shrink away (by hash) and the survivors widen to keep the coverage (Ghost of Tsushima). Merged with the pixel floor, never doubled.")]
    public float thinStart = 24f;
    [Tooltip("No blades beyond this (m). A quarter of the blades are left just inside it.")]
    public float fadeEnd = 70f;
    [Tooltip("Within this distance blades have 7 segments (15 vertices); beyond it 3 segments (7 vertices).")]
    public float highLodDistance = 14f;
    [Tooltip("Over the last this many metres before highLodDistance the 7-segment blade morphs into the 3-segment shape, so the switch never pops.")]
    public float morphRange = 4f;
    [Tooltip("Vertex rows toward the blade tip (GoT): row r of N sits at t = 1 - (1 - r/N)^bias along the blade, so the bend is smoother near the tip. 1 = even rows. Both LODs.")]
    [Range(1f, 2.5f)] public float vertexTipBias = 1.6f;
    [Tooltip("Segments of the high-LOD strip (vertices = 2 x this + 1). 7 for grass; a straw layer uses more (its head and its nodes each want rows), a flower layer GrassSystem.FlowerSegments (its stem and head lobes). Per layer: the index buffer is built per GrassSystem.")]
    [Range(3, GrassSystem.MaxHighSegments)] public int highLodSegments = 7;
    [Tooltip("Metres. Within highLodDistance, blades shorter than this draw as two 3-segment blades (the second re-hashed, offset 6 cm) instead of one 7-segment blade.")]
    public float shortBladeHeight = 0.3f;
    [Tooltip("Meadow LOD (meadow pass Task 6; straw and flower layers): three detail levels, each its own strip and indirect draw - full within highLodDistance, low to farLodDistance, far to fadeEnd. The low and far strips keep the stem with fewer rows and collapse the pendant pieces (straws) or head lobes (flowers, weeds) to a few, widened so their colour and cover stay; over morphRange before each switch a plant morphs into the next level's shape (dropped pieces narrow away, kept ones widen), and lodDither spreads each plant's switch (centred: +-lodDither/2 by a per-plant hash). Shadows use the low strip (shadowFullStrip) or the far one (a 4-segment stem for plain straws). Off: the grass / thatch LOD (7 -> 3 segments).")]
    public bool meadowLod = false;
    [Tooltip("Metres (meadowLod): the low -> far switch, between highLodDistance and fadeEnd.")]
    public float farLodDistance = 20f;
    [Tooltip("Metres (meadowLod): each plant's switch distances are pulled in by up to this much (a per-plant hash, the same in CSCull and Grass.shader), so a switch never forms a ring.")]
    public float lodDither = 2f;
    [Tooltip("Stem segments of the low strip (meadowLod). Straws: 5 = rows on the root, node A, halfway up, the head's base and middle, the tip (8 and more keep the full stem's 4 head segments); flowers and weeds: 5, the full stem.")]
    [Range(2, 12)] public int lowLodStemSegments = 5;
    [Tooltip("Pieces the low strip keeps (meadowLod): straw pendants (an evenly spaced subset of the full strip's, widened by sqrt(full / kept)) or flower / weed head lobes (at most GrassSystem.MaxLodLobes; which ones per head type: GrassSystem.FlowerLodLobes).")]
    [Range(0, 10)] public int lowLodPieces = 4;
    [Tooltip("Rows per kept piece / lobe of the low strip: 5 = the full shape, 3 = collapsed to its rows 0, 2, 4 (a kite; flower and weed lobes widen 1.35x to keep their area).")]
    [Range(3, 5)] public int lowLodPieceRows = 3;
    [Tooltip("Stem segments of the far strip (meadowLod): 3 = root, node A, the head's base, the tip (a stem with a coloured tip; the old 3-segment shadow caster).")]
    [Range(2, 12)] public int farLodStemSegments = 3;
    [Tooltip("Pieces / lobes the far strip keeps (meadowLod), as lowLodPieces.")]
    [Range(0, 10)] public int farLodPieces = 2;
    [Tooltip("Rows per kept piece / lobe of the far strip (3 or 5), as lowLodPieceRows.")]
    [Range(3, 5)] public int farLodPieceRows = 3;
    [Tooltip("Anti-aliasing: a blade is never drawn narrower than this many pixels. Blades farther out widen and the cull keeps the same fraction of them, so the covered ground stays the same (fewer, wider blades) instead of sub-pixel blades sparkling as the camera moves. 0 = off.")]
    [Range(0f, 3f)] public float minBladePixels = 1f;
    [Tooltip("The most a blade widens for minBladePixels (beyond that distance blades thin below it again).")]
    [Range(1f, 8f)] public float maxPixelWiden = 4f;

    [Header("Occlusion")]
    [Tooltip("Hi-Z occlusion (Ghost of Tsushima): slots (CSSlotCull) and, with bladeOcclusion, blades (CSCull) wholly behind last frame's depth are skipped before LOD binning. Needs GrassHiZFeature on the camera's URP renderer (PC_Renderer); without it, or on the first frame, nothing is occlusion-culled.")]
    public bool occlusionCulling = true;
    [Tooltip("Metres. A blade's nearest point must be this far behind the occluder's farthest depth to be culled. Covers last frame's depth holding grass that sways (grass occluding grass) and other small motion.")]
    public float occlusionDepthMargin = 1f;
    [Tooltip("Shrub GPU system plan, Task 4. The per-slot Hi-Z test (CSSlotCull: whole tiles / chunks behind last frame's depth skip CSCull) always runs with occlusionCulling; this adds the per-blade test in CSCull (9 projections + 4 texel loads per blade that passed the frustum), which only pays where a slot straddles a crest. On = the status quo. The F4 sweep in GrassLab ('blade occlusion on / off') picks the default; expected off.")]
    public bool bladeOcclusion = true;

    [Header("Interaction")]
    [Tooltip("Blades within this radius of the viewer bend away from it (the radius of the viewer's GrassBender in TerrainGrass and GrassLab). 0 = off.")]
    public float trampleRadius = 1.1f;

    [Header("Budget")]
    [Tooltip("Blade records per chunk slot. A 16 m LOD0 chunk at 60 blades/m^2 needs ~15k on flat ground, more on slopes. Overflow is dropped, never crashes.")]
    public int slotCapacity = 20480;
    [Tooltip("How many chunks can carry grass at once. Pool memory = slots x capacity x 32 bytes.")]
    public int maxSlots = 96;
    [Tooltip("Visible blades per LOD bin per frame. The cull kernel clamps to this.")]
    public int maxVisiblePerLod = 1 << 20;
    [Tooltip("Chunk (re)scatters per frame. Each is one small compute dispatch; this only bounds the burst at world load.")]
    public int scattersPerFrame = 24;

    [Header("Rendering")]
    public Material material;
    public ComputeShader compute;
    [Tooltip("Blades within shadowDistance cast shadows (a separate 3-segment ShadowsOnly draw, culled by distance and a light-swept frustum test, never by the camera frustum or Hi-Z, so off-screen and hidden blades still throw their shadows into view).")]
    public bool castShadows = true;
    [Tooltip("Blades receive the main light's shadows (terrain, rocks, trees and, with castShadows, each other) in the Forward pass.")]
    public bool receiveShadows = true;
    [Tooltip("Metres from the eye. Only blades nearer than this cast shadows (frame-time guard: the shadow pass draws 7 vertices per blade, every cascade it overlaps).")]
    public float shadowDistance = 25f;
    [Tooltip("Metres. Each blade's own shadow cutoff is dithered over the last this many metres before shadowDistance (a per-blade hash), so the casters thin out instead of a ring popping as you move.")]
    public float shadowFadeBand = 3f;
    [Tooltip("Metres. The shadow pass pushes every blade this far away from the light on top of URP's depth/normal bias (the 3-segment caster and the 7-segment receiver differ by up to a few mm, and thin blades self-shadow at grazing angles). Too much: shadows detach from the roots (peter-panning).")]
    [Range(0f, 0.2f)] public float shadowDepthOffset = 0.03f;
    [Tooltip("Beyond shadowDistance blades cast nothing, so they would look brighter than the self-shadowed near field. This darkens their sun light toward the root, x (1 - t), by up to this much, faded in over the same band. 0 = off.")]
    [Range(0f, 1f)] public float shadowFakeStrength = 0.3f;
    [Tooltip("The shadow bin draws the full high-LOD strip instead of the 3-segment one (a flower layer: its heads are rows past the stem, so a 3-segment caster would drop them); with meadowLod the low strip (heads collapsed, meadow pass Task 6). Off for grass (the main layer leaves it off).")]
    public bool shadowFullStrip = false;

    [Tooltip("GrassLab's ground when its own groundMaterial is empty: soil near, the grass colour painted in far away (GrassLabGround.shader). TODO(sandterrain): the real terrain shader gets GrassFarColor later.")]
    public Material groundMaterial;
    [Tooltip("Bakes this layer's ground coverage (GrassGroundCoverage) into the texture the lab ground samples (Shaders/Compute/GrassCoverageBake.compute; GrassLab rebakes after every main scatter). Empty: no bake, the ground reads as fully covered.")]
    public ComputeShader groundCoverageBake;

    [Header("Layer (grass ground pass Task 2: the thatch)")]
    [Tooltip("A second, short layer drawn under this one (GoT layers short grass under tall), from its own settings asset (Config/GrassThatchSettings.asset). GrassLab draws it (T toggles). Only read on the main layer: a layer's own underLayer is ignored.")]
    public GrassSettings underLayer;
    [Tooltip("The layer's green tint: multiplied on the biome's blade colours (sRGB, as the colours are authored; above 1 lightens). White = the biome colours. The thatch: a touch lighter than the main grass so it reads in the gaps. Dry blades (layerDryFraction) do not take it.")]
    [ColorUsage(false, true)] public Color layerTint = Color.white;
    [Tooltip("The wind's effect on this layer's blades (lean push and trample, bob, flutter) x this. The WindField is shared, so both layers sway with the same wind; short thatch sways less.")]
    [Range(0f, 2f)] public float layerWindScale = 1f;
    [Tooltip("This layer's specular x this (on top of the Grass material's _Specular, which both layers share).")]
    [Range(0f, 2f)] public float layerSpecScale = 1f;
    [Tooltip("Per blade (hash), up to this much of the green tint turns olive (yellower, less blue): fresh-to-olive variety. 0 = off; the main layer leaves it 0.")]
    [Range(0f, 1f)] public float layerOliveVariation = 0f;
    [Tooltip("The fraction of this layer's blades (chosen per blade by hash) drawn as dry straw in layerDryColor instead of the green biome colour; the tip-yellow ramp only partly carries over (the dry target runs it on the straw colours, already close to its dry yellow). 0 = off; the main layer leaves it 0.")]
    [Range(0f, 1f)] public float layerDryFraction = 0f;
    [Tooltip("The dry blades' straw colour (sRGB); roots a little darker, tips a little paler.")]
    public Color layerDryColor = new Color(0.82f, 0.72f, 0.44f, 1f);
    [Tooltip("Short blades drawn as twins (shortBladeHeight, highLodDistance): the second blade's height x (1 - this x a per-blade hash), so the two stems differ. 0 = the same height (the main layer leaves it 0).")]
    [Range(0f, 0.9f)] public float layerTwinHeightVariation = 0f;
    [Tooltip("0 for the main layer (keep it 0: the lab ground follows the main layer's unshifted clumps). Another layer uses its own number, so its blades and clumps do not mirror the main ones: the per-triangle seed salt changes and the clump lookup shifts by this x (131.7, 97.3, 71.9) m.")]
    [Range(0, 16)] public int layerSeed = 0;
    [Tooltip("More of this layer where the layer it sits under is bald: density x lerp(1, 1 + this, 1 - that layer's GrassGroundCoverage) (GrassSystem.coverageSource). 0 = off; the main layer leaves it 0.")]
    [Range(0f, 2f)] public float baldDensityBoost = 0f;

    [Tooltip("The straw layer (straws/thatch/ground pass Task 4, Config/GrassStrawSettings.asset): sparse tufts of dry stems in several kinds. GrassLab draws it (Y toggles). Only read on the main layer.")]
    public GrassSettings strawLayer;
    [Tooltip("The flower layer (straws/thatch/ground pass Task 6, Config/GrassFlowerSettings.asset): sparse patches of simple flowers (daisy, buttercup, clustered violet heads, clover; meadow pass Task 3: dandelion, poppy, cornflower, yarrow). GrassLab draws it (U toggles). Only read on the main layer.")]
    public GrassSettings flowerLayer;
    [Tooltip("The tall-grass stands (meadow pass Task 2, Config/GrassStandSettings.asset): large patches of wheat/rye/barley-like stems, a few wild oats, that cover areas like a small wild cereal field. Straw material, patch mode. GrassLab draws it (I toggles). Only read on the main layer.")]
    public GrassSettings standLayer;
    [Tooltip("The straws with hanging heads (meadow pass Task 2 fix round 1, Config/GrassStrawHeadSettings.asset): nodding oats, reed plumes, foxtail barley tufts. Their own layer so only they pay the long pendant strip. GrassLab draws it with the straws (Y). Only read on the main layer.")]
    public GrassSettings strawHeadLayer;
    [Tooltip("The awned stands (meadow pass Task 2 fix round 1, Config/GrassStandAwnSettings.asset): fewer patches of barley, bearded wheat and wild oats among the wheat stands. Their own layer so the wheat keeps the short strip. GrassLab draws it with the stands (I). Only read on the main layer.")]
    public GrassSettings standAwnLayer;
    [Tooltip("The meadow weeds (meadow pass Task 4, Config/GrassWeedSettings.asset): low plantain and dandelion leaf rosettes, small ferns and sorrel in loose patches, likeliest where the grass is thin. Flower material and variant (weed heads), patch mode. GrassLab draws it (P toggles). Only read on the main layer.")]
    public GrassSettings weedLayer;

    [Header("Cluster scatter (straws, Task 4; flowers reuse it)")]
    [Tooltip("Metres. Above 0 this layer scatters tufts instead of a lawn: cluster centres on a jittered world grid of this cell size (one per cell at most), each with a stem count, radius, kind, height and dryness of its own. 0 = off (every grass layer).")]
    public float clusterCellSize = 0f;
    [Tooltip("Chance a cell has a cluster, x the bald boost (1 + baldDensityBoost x (1 - the main grass's coverage): more tufts where the tall grass is bald) and x the biome/slope gate.")]
    [Range(0f, 1f)] public float clusterChance = 0.5f;
    [Tooltip("Metres: the cluster's radius range (x min, y max), per cluster by hash. Stems sit denser toward the centre.")]
    public Vector2 clusterRadius = new Vector2(0.12f, 0.3f);
    [Tooltip("Stems per cluster (x min, y max), per cluster by hash.")]
    public Vector2Int clusterStems = new Vector2Int(6, 20);
    [Tooltip("Static tilt (sin) of a stem at the cluster's centre (x) and at its edge (y), pointing away from the centre: the tuft fans out. x the kind's tiltScale.")]
    public Vector2 clusterTilt = new Vector2(0.04f, 0.42f);
    [Tooltip("How far each cluster's colour moves from the kind's toward greenish-dry (clusterGreenColor) or bleached (clusterBleachColor), by hash; stems vary a little more within a cluster.")]
    [Range(0f, 1f)] public float clusterColorVariation = 0.8f;
    [Tooltip("sRGB: the greenish-dry end of the per-cluster colour variation.")]
    public Color clusterGreenColor = new Color(0.58f, 0.62f, 0.34f, 1f);
    [Tooltip("sRGB: the bleached end.")]
    public Color clusterBleachColor = new Color(0.93f, 0.89f, 0.74f, 1f);
    [Tooltip("Moves the stem colour (the kind's, after the cluster variation) this far toward the biome's grass tip colour, so the biome still leads the palette (TerrainGrass). 0 = the kind colours only. Cluster layers only.")]
    [Range(0f, 1f)] public float clusterBiomeTint = 0.25f;

    [Header("Patches (flowers, Task 6; cluster layers only)")]
    [Tooltip("Every triangle a cluster's disc reaches emits the stems whose own roots fall inside it (exactly on the ground, for patches up to ~1.5 m wide), instead of the one triangle under the centre emitting the whole tuft on its own plane (fine for small straw tufts). Off for grass and straws.")]
    public bool clusterOwnEachStem = false;
    [Tooltip("Patch layers: the main grass coverage (GrassGroundCoverage, 0 bald .. 1 full) where patches are likeliest.")]
    [Range(0f, 1f)] public float clusterCoveragePreferred = 0.55f;
    [Tooltip("Patch layers: how far from clusterCoveragePreferred the chance falls off (a Gaussian of this width; never below 15 %). 0 = no preference. Needs the main layer as the coverage source (GrassLab sets it).")]
    [Range(0f, 1f)] public float clusterCoverageWidth = 0f;
    [Tooltip("Patch layers: the fraction of stems (by hash) of another kind than their patch's (patches are mostly one kind). 0 = every patch is one kind.")]
    [Range(0f, 0.5f)] public float clusterKindMix = 0f;
    [Tooltip("Patch layers (stands, meadow pass Task 2): stems per m^2 of patch disc, so a patch is as dense whatever its radius (x 0.85..1.15 per patch, clamped to clusterStems). 0 = the stem count is picked from clusterStems (flowers).")]
    [Range(0f, 40f)] public float clusterStemsPerM2 = 0f;
    [Tooltip("Patch layers (stands): the stems' height at the patch rim; full height out to 55 % of the radius, then a smooth fall to this. 0 = the flowers' linear 1 .. 0.85 over the radius.")]
    [Range(0f, 1f)] public float clusterEdgeHeight = 0f;
    [Tooltip("Cluster / patch layers whose kinds were appended to: the number of kinds the layer had before. A cluster keeps its old kind with probability oldWeights / allWeights (the same kind it had, from the same hash) and otherwise takes one of the appended kinds, so adding kinds never reshuffles the old ones. 0 = off (every kind picked by one weighted hash).")]
    [Range(0, 8)] public int clusterLegacyKinds = 0;
    [Tooltip("Patch layers with clusterLegacyKinds: the layer's clusterChance before it was raised. The patches that chance kept (the same patches, same hash) keep exactly their old kind, stems and per-stem re-picks; only the patches added by the raise take the appended kinds (and only they can be mixed patches). 0 = off (every patch picks by clusterLegacyKinds' weight split).")]
    [Range(0f, 1f)] public float clusterLegacyChance = 0f;
    [Tooltip("Patch layers (meadow pass Task 3): chance a patch is a mixed one, half its stems re-picked to any kind (the rest re-pick clusterKindMix). 0 = off.")]
    [Range(0f, 1f)] public float clusterMixedPatchChance = 0f;
    [Tooltip("Patch layers with clusterLegacyChance whose old patches were already mixed (clusterMixedPatchChance was on before the kinds were appended; the weed layer, bramble + clover plan Task 2): the old patches keep their mixed-patch draw too, so they stay exactly as they were. Off: old patches are never mixed (the flower layer, whose mixed patches came with its appended kinds).")]
    public bool clusterLegacyMixed = false;

    [Header("Loose patches (meadow pass Task 3; patch layers only, all 0 = the hard disc)")]
    [Tooltip("Ragged outline: each patch's radius varies by +- this around it (a 2- and 3-lobed wave, phases per patch), so patches are irregular blobs, not discs.")]
    [Range(0f, 0.6f)] public float clusterRagged = 0f;
    [Tooltip("Radial falloff: 0 = stems spread over the disc (a little denser toward the centre) to a hard edge; 1 = their density falls smoothly to zero at the rim. The stem count stays the same (the centre gets denser).")]
    [Range(0f, 1f)] public float clusterFalloff = 0f;
    [Tooltip("Fraction of a patch's stems that are strays, scattered sparsely (even per area) between the radius and clusterStrayReach x the radius. They take the rim height. Taken from the patch's stems (the count stays the same).")]
    [Range(0f, 0.5f)] public float clusterStrayFraction = 0f;
    [Tooltip("The strays' outer radius x the patch radius (clusterStrayFraction > 0). Widens how far each triangle looks for patches.")]
    [Range(1f, 3f)] public float clusterStrayReach = 2f;

    [Header("Flower look (drawn with a _GRASS_FLOWER material: Materials/GrassFlower.mat)")]
    [Tooltip("Every flower kind's head size (petals, discs, balls, umbels, clocks, buds) x this, proportions kept: the layer-wide size knob (the stems' height is bladeHeight).")]
    [Range(0.5f, 2f)] public float flowerSizeScale = 1f;
    [Tooltip("How far heads turn toward the sun (the main light) from up, by its horizontal part (a low sun turns them most).")]
    [Range(0f, 1f)] public float flowerSunFacing = 0.35f;
    [Tooltip("Far heads turn this far toward the camera (from 4 m, fully by 16 m), so they read as colour dots instead of edge-on slivers.")]
    [Range(0f, 1f)] public float flowerFarFaceCamera = 0.4f;
    [Tooltip("Radians: head bob in calm air (x) and added at full wind (y).")]
    public Vector2 flowerHeadBob = new Vector2(0.04f, 0.16f);
    [Tooltip("Hz of the head bob (+-25 % per flower; a second, smaller nod across runs 1.37x faster).")]
    [Range(0.1f, 5f)] public float flowerHeadBobHz = 1.3f;
    [Tooltip("The share of the wind's tip push that the stem's middle (p2) gets: low = stiff, bending near the head.")]
    [Range(0f, 1f)] public float flowerStemWindMid = 0.35f;
    [Tooltip("The stem's smoothness.")]
    [Range(0f, 0.9f)] public float flowerStemSmoothness = 0.45f;
    [Tooltip("Flowers sway slower than grass: the bob and flutter frequencies x (1 - this).")]
    [Range(0f, 0.9f)] public float flowerSwaySlowdown = 0.15f;
    [Tooltip("Metres: the ShadowCaster draws a stem at least this wide.")]
    [Range(0f, 0.05f)] public float flowerShadowMinWidth = 0.01f;
    [Tooltip("Weed layers (meadow pass Task 4): far survivors of the thinning grow their heads by sqrt(widen) (up to 2x); rosette leaves and fern pinnae grow at most this much, so they stay inside the cull's per-blade bound (1.25 x the record height).")]
    [Range(1f, 2f)] public float weedLeafWidenCap = 1.3f;

    [Header("Straw shape (drawn with a _GRASS_STRAW material: Materials/GrassStraw.mat)")]
    [Tooltip("Radians: the tube normal at the strip's edges is turned this far from the facing (rebuilt per pixel as a circle profile, so ~0.45 pi reads as a round stem). The grass blade uses 0.4.")]
    [Range(0f, 1.55f)] public float strawRoundness = 1.4f;
    [Tooltip("Straws sway slower than grass: the bob and flutter frequencies x (1 - this).")]
    [Range(0f, 0.9f)] public float strawSwaySlowdown = 0.25f;
    [Tooltip("The share of the wind's tip push that the stem's middle (p2) gets: low = stiff, bending in its top third (grass: 0.5).")]
    [Range(0f, 1f)] public float strawWindMid = 0.2f;
    [Tooltip("The stem's smoothness: straw is glossy, and the tube's normals turn it into a narrow stripe along the stem.")]
    [Range(0f, 0.9f)] public float strawSmoothness = 0.78f;
    [Tooltip("A node is this much wider than the stem.")]
    [Range(0f, 1f)] public float strawNodeWiden = 0.3f;
    [Tooltip("A node is this much darker.")]
    [Range(0f, 0.5f)] public float strawNodeDarken = 0.12f;
    [Tooltip("The stem darkens toward the root by this (over its bottom 35 %).")]
    [Range(0f, 0.8f)] public float strawRootDarken = 0.3f;
    [Tooltip("Metres: the ShadowCaster draws a stem at least this wide (about one shadow texel at the shadow distance), so thin stems still cast at 25 m instead of dropping out between texels.")]
    [Range(0f, 0.05f)] public float strawShadowMinWidth = 0.015f;
    [Tooltip("0 = every stem bobs and flutters at its own phase and frequency (tufts). Toward 1 the stems share one frequency and a phase that drifts slowly over the ground (strawSwayWave), so a stand sways together with a small per-stem phase.")]
    [Range(0f, 1f)] public float strawSwayCoherence = 0f;
    [Tooltip("Cycles per metre of the shared sway's phase wave over the ground (strawSwayCoherence above 0): 0.06 = one wave every ~17 m.")]
    [Range(0f, 0.5f)] public float strawSwayWave = 0.06f;
    [Tooltip("Hz of the pendant pieces' flutter (+-25 % per piece; snapped to the sway clock).")]
    [Range(0.2f, 8f)] public float pendantFlutterHz = 2.6f;

    // Bumped by every inspector edit (OnValidate). Height, width, facing and tilt are baked into the blades when they
    // are scattered, so owners that keep blades (GrassLab) rescatter when this changes. Not saved.
    [System.NonSerialized] public int version;

    public const int MaxTypes = 8;   // = GRASS_MAX_TYPES
    public const int MaxClusterStems = 1000;   // stems per cluster / patch (a stand's 2.5 m patches at 35/m^2 reach ~800)
    public const int MapTypes = 4;   // = GRASS_MAP_TYPES (RGBA)

    static readonly GrassType s_defaultType = new GrassType();

    public int TypeCount => types != null && types.Length > 0 ? Mathf.Min(types.Length, MaxTypes) : 1;

    public GrassType TypeAt(int i) => types != null && i < types.Length && types[i] != null ? types[i] : s_defaultType;

    // The largest heightScale over the types (bounds, culling pads).
    public float MaxTypeHeightScale
    {
        get
        {
            float m = 0f;
            for (int i = 0; i < TypeCount; i++) m = Mathf.Max(m, TypeAt(i).heightScale);
            return Mathf.Max(m, 0.01f);
        }
    }

    // _GrassTypeParams / _GrassTypeParams2 (GrassScatter.compute): a = (height, width, tilt, bend) scales,
    // b = (tip yellow, clump cell scale, density, 0). Unused slots repeat type 0 (never picked). Returns the number of
    // types the map can pick from (1..4).
    public int FillTypeParams(Vector4[] a, Vector4[] b)
    {
        int n = TypeCount;
        for (int i = 0; i < MaxTypes; i++)
        {
            var t = TypeAt(i < n ? i : 0);
            a[i] = new Vector4(t.heightScale, t.widthScale, t.tiltScale, t.bendScale);
            b[i] = new Vector4(t.tipYellow, Mathf.Max(0.1f, t.clumpCellScale), Mathf.Max(0f, t.density), 0f);
        }
        return Mathf.Min(n, MapTypes);
    }

    // Everything about the types that is baked into the blades (TerrainGrass rescatters when it changes).
    public int TypesHash()
    {
        int h = System.HashCode.Combine(TypeCount, typeMap != null ? typeMap.GetInstanceID() : 0, typeMapTile);
        for (int i = 0; i < TypeCount; i++)
        {
            var t = TypeAt(i);
            h = System.HashCode.Combine(h, t.heightScale, t.widthScale, t.tiltScale, t.bendScale, t.tipYellow, t.clumpCellScale, t.density);
            h = System.HashCode.Combine(h, t.strawColor, t.headColor, t.headLength, t.flowerPetalColor2);   // cluster layers bake these too
        }
        return h;
    }

    public long PoolBytes => (long)Mathf.Max(1, maxSlots) * Mathf.Max(64, slotCapacity) * GrassSystem.BladeStride;

    void OnValidate()
    {
        bladeHeight = Mathf.Max(0.01f, bladeHeight);
        bladeWidth = Mathf.Max(0.001f, bladeWidth);
        slopeEndDeg = Mathf.Max(slopeEndDeg, slopeStartDeg + 0.5f);
        thinStart = Mathf.Max(0f, thinStart);
        fadeEnd = Mathf.Max(fadeEnd, thinStart + 1f);
        highLodDistance = Mathf.Max(0f, highLodDistance);
        morphRange = Mathf.Clamp(morphRange, 0.01f, Mathf.Max(0.01f, highLodDistance));
        shortBladeHeight = Mathf.Max(0f, shortBladeHeight);
        farLodDistance = Mathf.Max(farLodDistance, highLodDistance);
        lodDither = Mathf.Max(0f, lodDither);
        shadowDistance = Mathf.Max(0f, shadowDistance);
        shadowFadeBand = Mathf.Clamp(shadowFadeBand, 0f, shadowDistance);
        slotCapacity = Mathf.Clamp(slotCapacity, 64, 1 << 18);
        maxSlots = Mathf.Clamp(maxSlots, 1, 2048);
        maxVisiblePerLod = Mathf.Clamp(maxVisiblePerLod, 1024, 1 << 22);
        scattersPerFrame = Mathf.Max(1, scattersPerFrame);
        clumpCellSize = Mathf.Max(0.05f, clumpCellSize);
        grassMapTile = Mathf.Max(0.01f, grassMapTile);
        typeMapTile = Mathf.Max(0.01f, typeMapTile);
        if (types != null && types.Length > MaxTypes) System.Array.Resize(ref types, MaxTypes);
        if (levelDensity == null || levelDensity.Length == 0) levelDensity = new[] { 1f };
        clusterCellSize = Mathf.Max(0f, clusterCellSize);
        clusterRadius = new Vector2(Mathf.Max(0f, clusterRadius.x), Mathf.Max(clusterRadius.x, clusterRadius.y));
        clusterStems = new Vector2Int(Mathf.Clamp(clusterStems.x, 1, MaxClusterStems), Mathf.Clamp(clusterStems.y, Mathf.Clamp(clusterStems.x, 1, MaxClusterStems), MaxClusterStems));
        highLodSegments = Mathf.Clamp(highLodSegments, 3, GrassSystem.MaxHighSegments);
        version++;
    }
}
