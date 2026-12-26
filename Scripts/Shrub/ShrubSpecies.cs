using System;
using LSystems;
using UnityEngine;

// A shrub species: the grammar that grows its skeleton, the build knobs that
// turn the skeleton into bark, leaf volumes and leaves (ShrubBuild), and the
// look knobs the renderer reads (Task 3). One asset per species; variants
// are seeds. Config/Shrub/HazelShrub.asset is the first one.
[CreateAssetMenu(fileName = "Shrub", menuName = "Marching Cubes/Shrub Species")]
public class ShrubSpecies : ScriptableObject
{
    [Tooltip("The L-system that grows the skeleton. Every tip it wants foliage on ends in a V(r, e) leaf-volume marker: r = radius across in metres, e = elongation along the twig.")]
    public LSystemGrammarAsset grammar;
    [Tooltip("Derivation depth; -1 uses the grammar's own #iterations.")]
    public int iterationsOverride = -1;
    [Tooltip("Seeds of the variants a lab or scatter places. Same seed, same shrub, every time.")]
    public uint[] variantSeeds = { 11u, 23u, 37u, 41u, 59u, 73u };

    public ShrubBuildSettings build = new ShrubBuildSettings();

    [Header("Bark look (renderer)")]
    [Tooltip("Metres of bark one texture tile covers, around and along alike (bark UVs are in metres).")]
    public float barkTileMetres = 0.22f;
    [Tooltip("Multiplied into the bark albedo. Hazel is a smooth grey-brown with paler lenticels.")]
    public Color barkTint = new Color(0.78f, 0.70f, 0.62f, 1f);
    [Tooltip("Twigs (level 2 and up) shade toward this: young hazel shoots are olive-brown and slightly hairy.")]
    public Color youngBarkTint = new Color(0.55f, 0.48f, 0.30f, 1f);
    [Tooltip("The species' own bark set (bramble: Textures/Shrub/Bark_Bramble_*), set per renderer / system by property block over the bark material's (both shrub paths, mesh bark and tubes). Empty: the material's (the hazel).")]
    public Texture2D barkAlbedo;
    public Texture2D barkNormal;
    [Tooltip("R roughness, G AO, B height (linear), as the hazel set.")]
    public Texture2D barkMask;
    [Tooltip("Scan desaturation before the tint (the hazel material's 0.55 greys a coloured set out: 0 for the bramble's). < 0: the material's.")]
    public float barkDesaturate = -1f;

    // GPU trees plan (2026-12-23, Task 6): the tree bark material (Materials/TreeBark.mat, TreeBarkInstanced.mat, keyword
    // _SHRUB_DRYWOOD) shades the bark mesh's damage (UV1.w, ShrubDamage: >= 0.5 dry wood, 0.15..0.5 the callus lip) as
    // bare dry wood with this set; tube strands (_SHRUB_TUBE) shade a dead segment with the same colours (no textures).
    // ShrubLook.SetTree puts them on both paths' property blocks. Off: dryAlbedo empty (the hazel and the bramble).
    [Header("Tree look (dry wood: off = dryAlbedo empty)")]
    [Tooltip("Bare dry wood (Textures/Shrub/Wood_Dry_*): the scan's luminance gives the grain, its colour is replaced by the tints below. Grain runs along V, so it follows the bark twist.")]
    public Texture2D dryAlbedo;
    public Texture2D dryNormal;
    [Tooltip("R roughness, G AO, B height (linear), as the bark sets.")]
    public Texture2D dryMask;
    [Tooltip("Metres of dry wood one texture tile covers (Wood_Dry: 0.5).")]
    public float dryTileMetres = 0.5f;
    [Tooltip("Mean colour of weathered dry wood (sRGB): silver-grey. Bright against the dark living bark.")]
    public Color dryTint = new Color(0.80f, 0.78f, 0.74f, 1f);
    [Tooltip("Younger exposure: orange-gold deadwood (the foxtail pine reference).")]
    public Color dryTintGold = new Color(0.90f, 0.55f, 0.25f, 1f);
    [Tooltip("Freshly stripped, reddish deadwood (the juniper-on-rock reference).")]
    public Color dryTintRed = new Color(0.72f, 0.42f, 0.30f, 1f);
    [Tooltip("Per-tree spread of the deadwood colour: 0 every tree dryTint; 1 trees spread evenly from silver-grey (dryTint) over orange-gold to reddish. Hash per ShrubRenderer seed / per ShrubSystem instance.")]
    [Range(0f, 1f)] public float dryTintJitter = 1f;
    [Tooltip("Per-tree brightness spread of the deadwood, +- this fraction.")]
    [Range(0f, 0.5f)] public float dryValueJitter = 0.12f;
    [Tooltip("Grain contrast of the dry wood (the scan's luminance around its mean x this): fibrous, strong grain. 1 = the scan's own.")]
    [Range(0f, 4f)] public float dryGrain = 1.3f;
    [Tooltip("Dry-wood normal map strength.")]
    [Range(0f, 2f)] public float dryNormalScale = 1.3f;
    [Tooltip("The crease where the callus lip rolls into the dry wood is darkened to this (1 = no crease line). The lip's crown is a lighter, smoother rolled-bark tone.")]
    [Range(0f, 1f)] public float callusDarken = 0.7f;
    [Tooltip("Dark holes (olive fix round 1): bark marked with ShrubOlive.DarkMark (knot-hole sockets, cavity floors) is darkened by this share in the tree bark shader (albedo and occlusion), whatever the bark height. 0 = off (no change).")]
    [Range(0f, 0.9f)] public float holeDarken = 0f;
    public bool UsesDryWood => dryAlbedo != null;

    // GPU trees plan (2026-12-24, Task 7i): the tree bark variant's wood look (Materials/TreeBark*.mat, _SHRUB_DRYWOOD).
    // ShrubLook.SetTree puts _ShrubBarkDisp / _ShrubJointBark on both paths' bark blocks; 0 = off / the Task 3e blend.
    [Header("Tree bark displacement and joint blend (off: barkDisplace 0; Task 7i)")]
    [Tooltip("Close-up bark displacement (SpeedTree displacement, from the bark texture): the bark mask's height (B, about its mean) pushes each bark vertex along its normal by up to +- half this, metres; fades out between barkDisplaceFade.x and .y metres from the camera, with the height mip picked from the distance and the ring spacing (never from derivatives), so every depth pass places the vertex identically. Vertex displacement on the existing rings (no tessellation). 0 = off.")]
    [Range(0f, 0.2f)] public float barkDisplace = 0f;
    [Tooltip("The bark mask's mean height (B, 0..1; gen_tree_assets.py measures it), the displacement's zero level: the bounds pad = barkDisplace x max(mean, 1 - mean). 0 = unknown: the pad is the full barkDisplace.")]
    [Range(0f, 1f)] public float barkHeightMean = 0f;
    [Tooltip("Displacement fade: full up to x metres from the camera, gone at y.")]
    public Vector2 barkDisplaceFade = new Vector2(3f, 8f);
    [Tooltip("Bark thinner than this radius (m) is not displaced (it fades in from half of it): twigs stay smooth.")]
    public float barkDisplaceMinRadius = 0.06f;
    [Tooltip("The finest height mip the displacement reads: the mesh's ring spacing in texels (log2). 0 = derived from the trunk's LOD0 ring spacing, barkTileMetres and a 2048 texture.")]
    [Range(0f, 12f)] public float barkDisplaceMip = 0f;
    [Tooltip("Close-up bark relief (Task 7i look round): parallax occlusion mapping of the bark mask's height (B) in the bark's Forward pass - the furrows' depth in metres (ridge top to furrow floor). Shading only: no depth offset, so the depth passes and the depth prepass are untouched. Fades out between barkParallaxFade.x and .y metres. 0 = off.")]
    [Range(0f, 0.1f)] public float barkParallax = 0f;
    [Tooltip("Parallax fade start / end distance from the camera, metres (LOD0 range only).")]
    public Vector2 barkParallaxFade = new Vector2(2f, 5f);
    [Tooltip("Parallax ray-march steps at a head-on view (more at grazing angles, up to x2); 8-16.")]
    [Range(4, 24)] public int barkParallaxSteps = 12;
    [Tooltip("Self-shadowing in the furrows from the sun (a short march toward the light through the height): 0 = none, 1 = full.")]
    [Range(0f, 1f)] public float barkParallaxShadow = 0f;
    [Tooltip("Furrow width: the parallax marches a blurrier mip of the height (this many mips coarser than the pixel's), so the scan's hairline cracks open into V-shaped grooves that read deep instead of vanishing behind the plates. 3 = 8 texels.")]
    [Range(0f, 5f)] public float barkParallaxWidth = 3f;
    [Tooltip("Joint bark blend (Task 7i item 1): how much the bark height decides where the parent's bark ends on the child's collar (SpeedTree's height blend; the parent's plates win where they stand higher). 0 = the Task 3e value 0.6.")]
    [Range(0f, 3f)] public float jointBarkHeight = 0f;
    [Tooltip("Joint bark blend edge softness (half-width of the cross-fade in blend weight). 0 = the Task 3e value 0.2.")]
    [Range(0f, 0.5f)] public float jointBarkSoftness = 0f;

    [Header("Berry and flower look (renderer; bramble plan 2026-12-22 Task 3)")]
    [Tooltip("Ripeness tints over the neutral drupelet albedo (Textures/Shrub/Berry_Drupelet_*): green (unripe), red (half ripe), black (ripe); the shader blends them by each berry's ripeness.")]
    public Color berryGreen = new Color(0.62f, 0.72f, 0.30f, 1f);
    public Color berryRed = new Color(0.72f, 0.09f, 0.12f, 1f);
    public Color berryBlack = new Color(0.10f, 0.06f, 0.12f, 1f);
    [Tooltip("The calyx (sepals under the berry, mask A).")]
    public Color sepalGreen = new Color(0.30f, 0.42f, 0.16f, 1f);
    [Tooltip("Smoothness scale of the drupelet gloss (mask R) for green, red and black berries: ripe blackberries shine.")]
    public Vector3 berryGloss = new Vector3(0.45f, 0.75f, 1f);
    [Tooltip("Petals (white to faint pink per flower) and the flower's centre (green receptacle, yellow anthers).")]
    public Color petalColour = new Color(0.95f, 0.94f, 0.91f, 1f);
    public Color petalBlush = new Color(0.97f, 0.82f, 0.88f, 1f);
    public Color flowerCentre = new Color(0.62f, 0.66f, 0.30f, 1f);
    [Tooltip("Berry and flower stalks (pedicels).")]
    public Color stalkColour = new Color(0.30f, 0.36f, 0.14f, 1f);

    [Header("Leaf look (renderer)")]
    [Tooltip("Upper side of a healthy leaf (linear-ish sRGB; the shader decides).")]
    public Color leafTop = new Color(0.20f, 0.33f, 0.09f, 1f);
    [Tooltip("Underside: paler and greyer, hazel leaves are softly hairy beneath.")]
    public Color leafUnder = new Color(0.38f, 0.47f, 0.24f, 1f);
    [Tooltip("Colour old or sun-hit leaves drift toward at their edges.")]
    public Color leafAutumn = new Color(0.62f, 0.52f, 0.16f, 1f);
    [Tooltip("Share of leaves (by hash) that show edge yellowing.")]
    [Range(0f, 1f)] public float yellowingFraction = 0.18f;
    [Tooltip("Share of leaves (by hash) with an insect hole or a bitten edge.")]
    [Range(0f, 1f)] public float damageFraction = 0.12f;
    [Tooltip("Light passing through a leaf seen against the sun, 0..1.")]
    [Range(0f, 1f)] public float translucency = 0.55f;
    [Tooltip("Width of the blade as a fraction of its length. Hazel is broadly ovate to round, about 0.8.")]
    [Range(0.3f, 1.2f)] public float bladeWidthRatio = 0.82f;
    [Tooltip("Number of teeth along one edge of the blade (hazel: doubly serrate, ~14 major teeth).")]
    [Range(0, 30)] public int teethPerSide = 14;

    // GPU trees plan (2026-12-23, Task 7): the tree leaf kinds of Shrub.shader _SHRUB_TREELEAF (Materials/TreeLeaf.mat,
    // TreeLeafInstanced.mat): Lobed = the hazel blade's envelope with rounded lobes cut inward (oak), NeedleCard = an
    // alpha-cut needle-spray card (Textures/Shrub/Needle_Pine_Card.png) starting on its twig (no petiole). Blade = the
    // hazel's leaf on ShrubLeaf.mat (nothing below is read). ShrubLook.SetTree puts the uniforms on the leaf blocks.
    [Header("Tree leaves (off: leafShape Blade)")]
    [Tooltip("Blade: the hazel leaf (ShrubLeaf materials). Lobed: an oak leaf (TreeLeaf materials). NeedleCard: pine needle sprays as alpha-cut cards (TreeLeaf materials); cards start on the twig, leafSpread is the card angle off it, bladeLength the card length.")]
    public ShrubLeafShape leafShape = ShrubLeafShape.Blade;
    [Tooltip("Lobed: rounded lobes along each edge (oak 4-7). The veins run out to the lobes.")]
    [Range(1, 9)] public int lobesPerSide = 5;
    [Tooltip("Lobed: how deep the sinuses between the lobes cut in, a fraction of the half-width (0 = the plain envelope).")]
    [Range(0f, 0.9f)] public float lobeDepth = 0.45f;
    [Tooltip("NeedleCard: the needle-spray texture (RGBA, v = 0 at the twig base, rgb grey detail tinted by leafTop, a = coverage at 0.5). Empty: the TreeLeaf material's.")]
    public Texture2D needleCard;
    [Tooltip("NeedleCard: card width / length. Its corner must stay inside the leaf cull sphere: sqrt(1 + a^2 / 4) x bladeLength <= bladeLength + 0.02 m (OnValidate warns).")]
    [Range(0.1f, 1.2f)] public float cardAspect = 0.45f;
    // GPU trees plan Task 7b: leaf-cluster ("clump") cards, built when build.clumpCards is on (a separate card list drawn
    // with the tree leaf material as _ShrubTreeLeaf.x = 2; research 2026-12-23-foliage-clumps §4).
    [Tooltip("Clump cards: the leaf-cluster atlas (4 x 2 cells; RGB grey detail + per-leaf shade, A coverage at 0.5; Tools~/ShrubTextures/gen_cluster_atlas.py). Empty: the TreeLeaf material's.")]
    public Texture2D clusterCard;
    [Tooltip("Clump cards: how far a card turns from the pad's tangent plane toward the eye, x near, y far (over the billboard distances). Oak 0.2 / 0.7; pine 0 / 0.3 (the pad's layers kept).")]
    public Vector2 clumpFacing = new Vector2(0.2f, 0.7f);
    [Tooltip("Clump cards: ambient occlusion under the pad (x this facing straight down, 1 facing up). Oak 0.5, pine 0.4 (dark undersides part the pads).")]
    [Range(0f, 1f)] public float clumpUnderAo = 0.5f;
    [Tooltip("Clump cards: share of the crown's ellipsoid normal mixed into the pad normal (the mass reads as one crown).")]
    [Range(0f, 1f)] public float clumpCrownBlend = 0.35f;
    // GPU trees plan Task 7k (snow on trees): ShrubSnowDroop's bends for this species' undriven trees (ShrubSystem's CSStep).
    // The weather session's PlantSnow.bends is its copy of the same number: change both together.
    [Header("Snow (Task 7k)")]
    [Tooltip("How far the limbs give under snow, 0 stiff .. 1 limp (ShrubSnowDroop's bends): pine 0.95, oak 0.55, olive 0.3, hazel / bramble 1. Thick limbs stay stiff whatever this is (r^3).")]
    [Range(0f, 1f)] public float snowBends = 1f;
    [Tooltip("kg/m2 of crown the species holds (fix round 1): caps the global _TreeSnow (ShrubSnowDroop.GlobalLoad) and is the heaviest of the far trees' drooped rest poses. Pine 25, oak 24, olive 18, hazel / bramble 14. SetSnow values are not capped.")]
    [Min(0f)] public float snowHolds = 14f;
    public bool UsesTreeLeaf => leafShape != ShrubLeafShape.Blade;

    [Header("Large leaves (Lobed or Lanceolate leaves; off: Common, curl 0)")]
    [Tooltip("The outline in place of leafShape's: Heart (elephant ear, philodendron), Split (monstera: a heart cut between its veins, small holes at the midrib), Paddle (banana, bird of paradise), Fan (fan palm, papaya; lobesPerSide x 3 leaflets). Heart and Split need a stalk of 0.24 blades: the lobes hang behind its end.")]
    public ShrubLeafOutline leafOutline = ShrubLeafOutline.Common;
    [Tooltip("How far the blade bends over from its base to its tip, radians. Any Lobed or Lanceolate leaf.")] [Range(0f, 2f)] public float leafCurl = 0f;
    [Tooltip("Split: how deep the cuts go. Paddle: how many of the strips are torn apart. Fan: how far down the leaflets are free.")] [Range(0f, 1f)] public float leafCuts = 0f;
    [Tooltip("How pale the side veins of a large leaf are (1 as on any leaf).")] [Range(0f, 12f)] public float leafVeins = 1f;

    void OnValidate()
    {
        if (leafShape == ShrubLeafShape.NeedleCard && build != null && !ShrubLeafShapes.CardFitsCull(build.bladeLength.y, cardAspect))
            Debug.LogWarning($"ShrubSpecies {name}: a {cardAspect:F2} needle card of {build.bladeLength.y:F3} m reaches {ShrubLeafShapes.CardReach(build.bladeLength.y, cardAspect):F3} m, past the leaf cull sphere ({build.bladeLength.y + ShrubLeafShapes.CullPad:F3} m): its corners can be culled while visible. Lower cardAspect or bladeLength.", this);
    }
}

// The tree leaf kinds (Shrub.shader _SHRUB_TREELEAF, _ShrubTreeLeaf.x: 0 lobed, 1 needle card).
// Lanceolate (Task 13, olive): the lobed path with _ShrubTreeLeaf.y = 0 - a narrow willow-like blade (cuneate base, acute
// tip, no lobes, a midrib only) on the same strip and cull sphere.
public enum ShrubLeafShape { Blade, Lobed, NeedleCard, Lanceolate }
// _ShrubBig.x of Shrub.shader: append only
public enum ShrubLeafOutline { Common, Heart, Split, Paddle, Fan }

public static class ShrubLeafShapes
{
    // CSLeafCull's sphere: (petiole + blade) x grow + this (m)
    public const float CullPad = 0.02f;

    // The farthest point of a needle card from its base on the twig: the top corner, (+-a/2, 1) blade lengths.
    public static float CardReach(float blade, float aspect) => Mathf.Sqrt(1f + aspect * aspect * 0.25f) * blade;

    // A card has no petiole, so its sphere is blade + CullPad.
    public static bool CardFitsCull(float blade, float aspect) => CardReach(blade, aspect) <= blade + CullPad;

    // Clump cards (Task 7b): a square card of half-size h whose centre is off from its twig point, bent by up to sag
    // (its corner) back along its normal. Record: blade slot = reach (|off| + h sqrt 2, rounded up in f16), petiole slot =
    // sag (rounded up); the shader takes h = (reach - |off|) / sqrt 2. The cull sphere (reach + sag) x grow + CullPad holds
    // every point of the card in every pose and at every grow (it scales about the card centre).
    public const float Sqrt2 = 1.41421356f;
    public static float ClumpHalfSize(float reach, float off) => Mathf.Max(0f, reach - off) / Sqrt2;

    // Frond cards (Task 7c): a card of length L and width FrondAspect x L from its base along its spine; the farthest flat
    // point is the tip corner, FrondReach x L from the base. Record: blade slot = reach (|base off| + L x FrondReach,
    // rounded up), petiole slot = extra (fold x W + |droop| x L, rounded up); the shader takes L = (reach - |off|) /
    // FrondReach. The droop (-0.3..0.3, in L at the tip) rides in hash bits 4-9 (6 bits); the fold is the species'.
    public const float FrondAspect = 0.5f;
    public const float FrondReach = 1.0307764f;   // sqrt(1 + (aspect / 2)^2)
    public const float FrondDroopRange = 0.3f;
    public static float FrondLength(float reach, float off) => Mathf.Max(0f, reach - off) / FrondReach;
    public static uint FrondDroopBits(float droop) => (uint)Mathf.RoundToInt(Mathf.Clamp01((droop + FrondDroopRange) / (2f * FrondDroopRange)) * 63f);
    public static float FrondDroop(uint hash16) => ((hash16 >> 4) & 63u) * (2f * FrondDroopRange / 63f) - FrondDroopRange;
    // merged-crown cards (Task 7c): the crown AO in hash bits 4-9 (0..1)
    public static uint CrownAoBits(float ao) => (uint)Mathf.RoundToInt(Mathf.Clamp01(ao) * 63f);
    public static float CrownAo(uint hash16) => ((hash16 >> 4) & 63u) * (1f / 63f);
    // Task 7j cloud clumps: the baked clump AO of a frond / twig card in hash bits 10-15 (0..1; the shader's
    // (hash >> 10) & 63 with _ShrubCloud.x on)
    public static uint CloudAoBits(float ao) => (uint)Mathf.RoundToInt(Mathf.Clamp01(ao) * 63f);
    public static float CloudAo(uint hash16) => ((hash16 >> 10) & 63u) * (1f / 63f);
}

// The build knobs. A plain serializable class (not on the ScriptableObject
// itself) so ShrubBuild.BuildFromSkeleton can be driven without an asset.
[Serializable]
public class ShrubBuildSettings
{
    [Header("Size")]
    [Tooltip("Width a turtle '!' value maps to: radius = width * 0.5 * this. The hazel grammar writes diameters in metres, so 1.")]
    public float radiusScale = 1f;
    [Tooltip("The shrub is scaled uniformly (bark and volumes together) so its height lands in this range, metres. Heights already inside are left alone.")]
    public Vector2 heightRange = new Vector2(1.5f, 2.5f);

    [Header("Bark mesh")]
    [Tooltip("Vertices around a ring, per branch level (0 stems, 1 branches, 2 twigs, 3 volume leaders, 4 volume side twigs). Constant along an axis so rings stitch.")]
    public int[] ringSidesByLevel = { 9, 7, 5, 4, 3 };
    [Tooltip("Ring spacing along a segment: at least this many metres...")]
    public float ringSpacingMin = 0.045f;
    [Tooltip("...or this many radii, whichever is larger. Thick stems get rings every few radii so the lumps read; twigs get few.")]
    public float ringSpacingRadii = 3.5f;
    [Tooltip("At most this many rings per segment.")]
    [Range(1, 8)] public int maxRingsPerSegment = 4;
    [Tooltip("Thinnest radius any ring gets, metres.")]
    public float minRadius = 0.0009f;
    [Tooltip("Radius lumps: amplitude of a smooth noise along each axis (0.1 = +-10%). Hazel is smooth; the grammar adds per-segment width steps on top.")]
    [Range(0f, 0.4f)] public float lumpAmplitude = 0.07f;
    [Tooltip("Wavelength of the lumps along the axis, metres.")]
    public float lumpLength = 0.11f;
    [Tooltip("Cross-section out-of-roundness (two lobes, slowly turning along the axis).")]
    [Range(0f, 0.2f)] public float ovality = 0.05f;
    [Tooltip("Branch collar: a lateral's radius is (1 + this) times wider where it leaves its parent, easing back over collarLength radii. Hides the joint and reads as the bark ridge at a fork.")]
    [Range(0f, 1.5f)] public float collar = 0.55f;
    [Tooltip("How many own radii the collar takes to fade.")]
    public float collarLength = 2.2f;
    [Tooltip("Flare at the stool, same shape as the collar, for stems.")]
    [Range(0f, 1.5f)] public float rootFlare = 0.45f;
    [Tooltip("Stems start this far below the ground so the stool never shows an open tube end, metres.")]
    public float rootSink = 0.06f;
    [Tooltip("Axes thinner than this at their base are swept straight between nodes (no curve smoothing), so leaves and side twigs that sit on the segment LINE sit exactly on the bark.")]
    public float straightBelowRadius = 0.004f;
    [Tooltip("Smooth centreline (GPU trees plan 2026-12-23, Task 3d): every curved axis (thicker than straightBelowRadius) gets extra rings where its centreline bends, so the swept Hermite through the nodes never shows a polyline corner at a joint (each ring-to-ring turn <= ~6 deg at LOD0, ~10 deg at LOD1; up to 2 x the LOD's ring cap a segment: 2 x maxRingsPerSegment at LOD0, 4 at LOD1; the Far LOD is not smoothed, it hands over to the tubes). Off = the old ring spacing. On for every tree species. The tube path (ShrubSystem _SHRUB_TUBE) keeps its own ring count on the same curve.")]
    public bool smoothCentreline = false;

    [Header("Leaf volumes")]
    [Tooltip("Multiplies every V(r) radius.")]
    public float volumeScale = 1f;
    [Tooltip("Vertical radius as a fraction of r: hazel foliage hangs in flat sprays.")]
    [Range(0.2f, 1.2f)] public float volumeFlatten = 0.62f;
    [Tooltip("How far ahead of the twig tip the volume's centre sits, in its own along-radii. 0 = centred on the tip.")]
    [Range(0f, 0.9f)] public float volumeAhead = 0.42f;
    [Tooltip("Lift of the centre above the twig, in vertical radii.")]
    [Range(-0.5f, 0.5f)] public float volumeLift = 0.12f;
    [Tooltip("Thin twigs run into each volume (a leader plus side twigs off it), from small to large volumes.")]
    public Vector2Int twigsPerVolume = new Vector2Int(2, 5);
    [Tooltip("Radius of a volume twig where it starts (clamped to the twig it grows from) and at its end, metres.")]
    public Vector2 volumeTwigRadius = new Vector2(0.0026f, 0.0011f);

    [Header("Leaves")]
    [Tooltip("Hard cap on leaves per shrub. ~18 vertices a near leaf keeps one shrub within the 25k near leaf-vertex budget at 1400.")]
    public int maxLeaves = 1400;
    [Tooltip("Leaves per square metre of volume surface, before the cap scales them down.")]
    public float leavesPerSquareMetre = 70f;
    [Tooltip("Fewest leaves a volume gets, even after the cap.")]
    public int minLeavesPerVolume = 4;
    [Tooltip("Blade length range, metres (hazel 6..12 cm). Bigger volumes draw from the top of the range.")]
    public Vector2 bladeLength = new Vector2(0.065f, 0.12f);
    [Tooltip("Petiole length range, metres (hazel ~1 cm, hairy).")]
    public Vector2 petioleLength = new Vector2(0.007f, 0.015f);
    [Tooltip("Angle between twig and leaf tip, degrees: leaves stand out sideways, a little forward.")]
    public Vector2 leafSpread = new Vector2(50f, 80f);
    [Tooltip("How much a leaf's face turns outward from the volume (0 = all face the sky, 1 = all face outward).")]
    [Range(0f, 1f)] public float faceOutward = 0.35f;
    [Tooltip("Random tilt of the leaf face, degrees.")]
    public float faceJitter = 22f;

    // The tree generator's crowns (Scripts/TreeGen; the way ProcThreeTree clothes a shoot). Off by default: older species
    // build bit for bit as before. Not with clumpCards.
    [Header("Leafy shoots (off: 0)")]
    [Tooltip("Leaves per metre of volume twig, spiralling round it (golden angle) and turned every way, instead of leavesPerSquareMetre and two flat rows. maxLeaves still caps them. 0 = off.")]
    public float leavesPerTwigMetre = 0f;
    [Tooltip("Baked shade per leaf: how much foliage lies above and round it, times a tone per spray and per shoot. The shader dims sky and sun by it (this much, 0..1). 0 = off.")]
    [Range(0f, 1f)] public float leafCrownShade = 0f;

    [Header("Placed leaves (off)")]
    [Tooltip("Every leaf stands where the grammar puts it (Scripts/TreeGen/FrondGrammar): V(length, roundness, pairs, angle, lift) = one leaf along the turtle, facing its up, or with pairs > 0 that many leaflets on both sides of the piece of stalk before it. No twigs, no leaf budget, metres. W marks a tip that bears the flowers or fruit.")]
    public bool placedLeaves = false;
    [Tooltip("Placed leaves: stalk length as a share of the blade.")] [Range(0f, 1f)] public float placedStalk = 0.02f;

    // Bramble (2026-12-22). Every knob below defaults to OFF, so a species asset without them (the hazel) builds
    // exactly as before.
    [Header("Compound leaves (off: 1, 1)")]
    [Tooltip("Leaflets per compound leaf, picked per leaf (odd counts read palmate: 3 or 5 for a bramble). Each leaflet is one ordinary GPU leaf record; the leaflets of a leaf share one petiole base on the twig and fan out around its face. (1, 1) = simple leaves (the hazel path).")]
    public Vector2Int leafletsPerLeaf = new Vector2Int(1, 1);
    [Tooltip("Angle between neighbouring leaflets of a compound leaf, degrees (the terminal leaflet points along the leaf).")]
    public float leafletSpread = 55f;
    [Tooltip("Size of the outermost leaflets relative to the terminal one (the ones in between interpolate).")]
    [Range(0.3f, 1f)] public float leafletOuterScale = 0.7f;

    [Header("Thorns (off: 0)")]
    [Tooltip("Prickles per metre of axis (level <= thornMaxLevel, thicker than thornMinAxisRadius), baked into the LOD0 bark mesh as small 3-sided cones with their segment's UV1 (id, t), so the wind moves them with the bark. 0 = none.")]
    public float thornsPerMetre = 0f;
    [Tooltip("Prickle length range, metres.")]
    public Vector2 thornLength = new Vector2(0.004f, 0.007f);
    [Tooltip("Prickle base radius, metres (clamped to 0.8 x the axis radius).")]
    public float thornBaseRadius = 0.0016f;
    [Tooltip("Axes thinner than this get no prickles, metres.")]
    public float thornMinAxisRadius = 0.0015f;
    [Tooltip("Highest branch level that carries prickles (0 canes, 1 side shoots).")]
    public int thornMaxLevel = 1;

    [Header("Rooting canes (off: false)")]
    [Tooltip("Arching stems (level 0 axes) that bow over and come back down are cut where they first pass tipBuryDepth below the ground (y = 0) after rising tipMinRise: the tip ends buried, everything past it is dropped. The rooting look of a bramble.")]
    public bool rootCaneTips = false;
    [Tooltip("How far below the ground a rooted cane tip ends, metres (after the height fit). Holds the tip in the soil while wind lifts the cane a little (harness: tip lift).")]
    public float tipBuryDepth = 0.1f;
    [Tooltip("A cane must have risen this high (metres, after the fit) before a descent counts as touching down.")]
    public float tipMinRise = 0.3f;
    [Tooltip("Stiffness floor for every stem (level 0) segment, 0..1 (0 = off): a rooted (buried-tip) cane is held at both ends, so it bends less in the wind (target bend x (1 - 0.55 stiffness)). Ground-aware tips (tipClearance > 0) end free above the ground: leave it 0.")]
    [Range(0f, 1f)] public float caneStiffness = 0f;
    [Tooltip("Leaf volumes whose attach point is lower than this (metres, after the fit) are dropped, so foliage near a descending cane tip does not sit in the ground. 0 = off (the on-condition is > 0, so a missing field can never turn it on).")]
    public float volumeMinHeight = 0f;
    [Tooltip("> 0: a rooting cane ends this high above the ground (metres, its centreline; bramble plan 2026-12-22 Task 2) instead of tipBuryDepth below it. The build cuts the cane where its own path meets the ground (the build's ground lookup, ShrubBuild.Build's groundAt; flat y = 0 without one) + tipClearance, so the arch is shortened, never kinked; the wind step then keeps every segment end at least half of it above the instance's ground grid (ShrubGround.Grid). 0 = off (buried tips, no wind clamp: the hazel).")]
    public float tipClearance = 0f;

    [Header("Wind response (both wind paths; all 1 = the hazel's motion, bit for bit; bramble wind pass 2026-12-22)")]
    [Tooltip("x the bend each segment's spring pulls toward, per branch level: x stems / canes (0), y branches / side shoots (1), z twigs (2), w volume twigs (3+, the leaf clusters' wood). 1 = the shared per-level constants (ShrubWindModel.Curv).")]
    public Vector4 windBendByLevel = new Vector4(1f, 1f, 1f, 1f);
    [Tooltip("x each segment spring's natural frequency and its buffeting, per branch level as windBendByLevel (lower = slower, bigger-looking sway: long whippy canes; higher = quicker, thrashing shoots and leaf twigs). 1 = ShrubWindModel.Hz.")]
    public Vector4 windFrequencyByLevel = new Vector4(1f, 1f, 1f, 1f);
    [Tooltip("x every segment spring's damping ratio (lower = more bounce and overshoot after a gust).")]
    [Range(0.3f, 2f)] public float windDamping = 1f;
    [Tooltip("x the per-segment buffeting along and across the wind (the wobble of neighbouring shoots apart from each other), per branch level as windBendByLevel. Canes that touch down: keep x near 1 (the ground clamp turns at most 1 rad per segment; a cane driven far into the ground pops).")]
    public Vector4 windTurbulenceByLevel = new Vector4(1f, 1f, 1f, 1f);
    [Tooltip("x the leaf volume deformation each volume twig takes on (how far the leaf clusters swing and lag).")]
    [Range(0f, 3f)] public float windLeafGain = 1f;

    [Header("Berries and flowers (off: berryClusterChance 0; bramble plan 2026-12-22 Task 3)")]
    [Tooltip("Share of side-shoot ends (level 1 axis tips) that carry a cluster of berries or flowers (by the shoot's hash). 0 = none: no part records, nothing drawn (the hazel).")]
    [Range(0f, 1f)] public float berryClusterChance = 0f;
    [Tooltip("Deepest grammar level whose axis tips may carry a cluster: 1 = side-shoot ends only (default); 2 also the short fruiting spurs a grammar grows off its side shoots (bramble: side clusters along the laterals). Volume twigs never carry one.")]
    [Range(1, 2)] public int berryMaxLevel = 1;
    [Tooltip("The clusters sit on the ends of the leafy twigs on the outside of the crown, where they show, in place of the side-shoot ends (berryMaxLevel is then not read). For the generated plants (PlantBook), whose shoots end inside their leaves.")]
    public bool berriesOnTwigs = false;
    [Tooltip("Berries / flowers per cluster: one terminal at the shoot tip, the rest on their stalks along the last clusterLength of the shoot.")]
    public Vector2Int berriesPerCluster = new Vector2Int(3, 8);
    [Tooltip("Metres of shoot behind the tip the cluster spreads over (after the height fit).")]
    public float clusterLength = 0.09f;
    [Tooltip("Berry radius across, metres (a berry is 1.2 x longer along its stalk axis); green berries are up to 25 % smaller.")]
    public Vector2 berryRadius = new Vector2(0.0055f, 0.008f);
    [Tooltip("Stalk (pedicel) length, metres; the terminal one is shorter.")]
    public Vector2 berryStalkLength = new Vector2(0.008f, 0.02f);
    [Tooltip("Ripeness mix of the berries of a fruiting cluster, relative weights green / red / black (per-berry hash).")]
    public Vector3 ripenessMix = new Vector3(0.2f, 0.35f, 0.45f);
    [Tooltip("Share of clusters that are flowering (their items flowers, or small green berries just set).")]
    [Range(0f, 1f)] public float flowerClusterChance = 0f;
    [Tooltip("In a flowering cluster: share of items that are open flowers (the rest are green berries).")]
    [Range(0f, 1f)] public float flowerShare = 0.6f;
    [Tooltip("Flower radius (petal tips), metres.")]
    public Vector2 flowerRadius = new Vector2(0.011f, 0.015f);
    [Tooltip("Caps per shrub (the budget: each is one 13-vertex card).")]
    public int maxBerries = 240;
    public int maxFlowers = 40;
    [Tooltip("Nothing of a berry or flower comes closer to the ground than this, metres (the build's ground lookup; flat y = 0 without one): a cluster or item that would is dropped.")]
    public float partGroundClearance = 0.04f;

    // Shrub shell + core plan (2026-12-22). shellInner 0 = off: the leaves fill the volume and nothing below is read (the
    // old build, bit-identical); also off while ShrubBuild.ShellCoreEnabled is false (GrassLab key 7, the A/B).
    [Header("Leaf shell + volume core (off: shellInner 0; shrub shell-core plan 2026-12-22)")]
    [Tooltip("> 0: in every volume with at least coreMinLeaves leaves, the leaves sit only in the outer band of the ellipsoid (blade middles at or beyond this fraction of its radius) and the inside is drawn as one dark, lumpy core (Shrub.shader _SHRUB_CORE). 0 = off.")]
    [Range(0f, 0.95f)] public float shellInner = 0f;
    [Tooltip("Shell volumes: the leader and side twigs run out to at least this fraction of the ellipsoid (so the leaves on their outer parts reach the shell).")]
    [Range(0.5f, 1.1f)] public float shellTwigReach = 0.95f;
    [Tooltip("Shell volumes: each leaf's tip turns this much toward the outward direction (0 = as the plain build, 1 = straight out).")]
    [Range(0f, 1f)] public float shellOutward = 0.45f;
    [Tooltip("A core volume keeps this share of its plain-build leaf allocation (at least coreShellMinLeaves): the core fills what the leaves no longer cover. maxLeaves still caps the plain allocation.")]
    [Range(0.1f, 1f)] public float shellLeafFraction = 0.55f;
    [Tooltip("A volume gets a core only when its plain-build leaf allocation (after the maxLeaves cap) reaches this; others keep the plain placement and count, and their leaves are exempt from the takeover and the shadow thinning.")]
    public int coreMinLeaves = 12;
    [Tooltip("Fewest leaves (leaflets) a core volume keeps after shellLeafFraction: enough of a shell to hide its core.")]
    public int coreShellMinLeaves = 10;
    [Tooltip("Core radius as a fraction of the ellipsoid's (x shellInner is the band's inside: keep it at or below it so the core never pokes through the leaves).")]
    [Range(0.2f, 1f)] public float coreScale = 0.62f;
    [Tooltip("Lumps: each core vertex sits up to this share closer to the centre (per-vertex hash).")]
    [Range(0f, 0.5f)] public float coreLump = 0.22f;
    [Tooltip("Core colour = the leaf colours x this (shadowed interior foliage); toward the takeover it brightens to the whole-volume look.")]
    [Range(0f, 1f)] public float coreDarken = 0.42f;
    [Tooltip("Ambient occlusion of the core: x this at its underside, rising to 1 at its top (and x the leafy breakup).")]
    [Range(0f, 1f)] public float coreAo = 0.45f;
    [Tooltip("Leafy edge: share of the silhouette band the leaf-noise cut eats (0 = a smooth blob outline).")]
    [Range(0f, 1f)] public float coreEdge = 0.65f;
    [Tooltip("Leaf-noise cells across one ellipsoid radius (breakup of colour and the edge cut).")]
    public float coreNoiseCells = 5f;
    [Tooltip("m from the eye: the leaves fade out between these (dropped by their thinning rank, dithered; the compute's takeover) while the core grows to coreFarScale and lightens to the whole-volume look. Past y the core alone (with its leafy edge) stands for the volume.")]
    public Vector2 coreTakeover = new Vector2(55f, 75f);
    [Tooltip("Core radius fraction at and past coreTakeover.y (it stands for the whole volume there).")]
    [Range(0.2f, 1.2f)] public float coreFarScale = 0.95f;
    [Tooltip("Leaf distance thinning while the core is on (start m, end m, keep fraction at the end): the leaves keep their LOD strips far out, the takeover then drops the rest. Replaces the renderer's / system's thinStart, thinEnd, keepFar.")]
    public Vector3 coreThinning = new Vector3(18f, 55f, 0.55f);
    [Tooltip("Share of the leaf shadow casters dropped (by thinning rank) while the core is on: the core casts the volume's shadow.")]
    [Range(0f, 0.9f)] public float coreShadowThin = 0.5f;

    [Header("Leaf blobs (ShrubBlobs; needs leafCrownShade)")]
    [Tooltip("The crown a second time as lumpy balls round its leaves: they cast the leaves' shadows, and far away stand for the leaves (ShrubSystemSettings.blobFrom).")] public bool leafBlobs;
    [Tooltip("Off: they only cast. A small plant's few far leaves are cheaper than they are.")] public bool blobsSeen = true;
    [Tooltip("Radius of a ball, as a share of the plant's height.")] [Range(0.02f, 0.3f)] public float blobSize = 0.065f;
    [Tooltip("How closed the balls are, times what the leaves in them cover.")] [Range(0.1f, 4f)] public float blobDensity = 1f;
    [Tooltip("The balls a camera sees, over the ones that cast: below 1 sky shows through far crowns while their shadow stays full.")] [Range(0.1f, 1f)] public float blobOpen = 1f;

    // GPU trees plan (2026-12-23, Task 2). Every knob below defaults to OFF: the bark rings stay on their old arithmetic
    // (ShrubTrunk; hazel and bramble bit-identical). Mesh bark only (the tube path stays round).
    [Header("Trunk sections (off: ridgeDepth 0, buttressFlare 0, forkSwell 0)")]
    [Tooltip("Bark ridges (fluting) around an axis, picked per axis in this range. (0, 0) = none.")]
    public Vector2Int ridgeCount = new Vector2Int(0, 0);
    [Tooltip("Ridge depth, a fraction of the radius (the ring swings +- this between crest and groove). Faded out where a ring has too few sides to draw the ridges (full from 4 sides per ridge, none at 2 or fewer). 0 = off.")]
    [Range(0f, 0.5f)] public float ridgeDepth = 0f;
    [Tooltip("0 round ridges .. 1 broad ridges between sharp, narrow grooves.")]
    [Range(0f, 1f)] public float ridgeSharpness = 0.5f;
    [Tooltip("Highest branch level that gets ridges; level 0 full depth, every level above it half.")]
    [Range(0, 3)] public int ridgeMaxLevel = 0;
    [Tooltip("Root buttresses: lobes around the base of every stem (root axis), picked per stem in this range. (0, 0) = none.")]
    public Vector2Int buttressCount = new Vector2Int(0, 0);
    [Tooltip("Extra radius of a buttress lobe at the ground, a fraction of the radius (the root flare comes on top). 0 = off.")]
    [Range(0f, 3f)] public float buttressFlare = 0f;
    [Tooltip("How many base radii up the stem the buttresses take to fade (to 1/e).")]
    public float buttressHeightRadii = 3f;
    [Tooltip("Fork swell: the parent bulges where a lateral leaves it, by this x the lateral's radius (a Gaussian along the parent). 0 = off.")]
    [Range(0f, 1.5f)] public float forkSwell = 0f;
    [Tooltip("Length of the fork swell along the parent, in the lateral's radii.")]
    public float forkSwellLengthRadii = 2.5f;
    [Tooltip("Bark LOD1 ring sides per level (empty = { 6, 5, 3, 3, 3 }, the shrubs'). Trees want more on the trunk so its ridges survive mid distance.")]
    public int[] ringSidesLod1 = new int[0];
    [Tooltip("Bark LOD2 ring sides per level (empty = { 4, 3, 3, 3, 3 }).")]
    public int[] ringSidesLod2 = new int[0];

    // GPU trees plan (2026-12-23, Task 3b): split strands, step 1 - a deep-fluted split of every stem (level 0) over a
    // span of its length: the grooves between splitStrands strands deepen until the section is that many near-separate
    // lobes joined by a thin web at the axis, blending back to one trunk at both ends. Same ring layout (wind, LODs and
    // damage keep working); stem rings get >= 8 sides per strand at LOD0 (up to 48) and 4 at LOD1 (a plain flute there);
    // LOD2 keeps its sides (round at the mean radius).
    // The gnarl twist spirals the strands round each other (olive). Off: splitDepth 0.
    [Header("Split strands (off: splitDepth 0)")]
    [Tooltip("How far the stem splits over the span, 0..1: 0 = off, 1 = near-separate strands joined by a thin web at the axis.")]
    [Range(0f, 1f)] public float splitDepth = 0f;
    [Tooltip("Number of strands the stem splits into.")]
    [Range(2, 5)] public int splitStrands = 3;
    [Tooltip("Start of the split span, a fraction of the stem's length (it blends in over the first 30 % of the span).")]
    [Range(0f, 1f)] public float splitStart = 0.15f;
    [Tooltip("End of the split span, a fraction of the stem's length (it blends back to one trunk over the last 30 % of the span).")]
    [Range(0f, 1f)] public float splitEnd = 0.6f;
    [Tooltip("Uneven strands (Task 3d), 0..1: per strand its own width (clefts moved by up to 0.2 x the even spacing), per cleft its own depth (down to 1 - 0.65 x this of the full depth: strands fused along that seam), and the clefts wander round the stem along the span (up to 0.15 x the spacing, wavelength gnarlTwistWavelength). 0 = even strands (the old split, bit for bit): a split stem then reads as a drill bit under twist.")]
    [Range(0f, 1f)] public float splitStrandVariation = 0f;
    [Tooltip("Open clefts (Task 13, olive), 0..1: the web joining the strands at the axis thins from 0.1 to 0.02 x the radius, so the clefts read as near gaps between separate strands. 0 = the plain split.")]
    [Range(0f, 1f)] public float splitOpen = 0f;
    [Tooltip("Off (Task 13, olive): the strands stay split to the end of the stem (the span runs from splitStart to the stem's end, no blend back; give the grammar's stem an end in a fork so the strands go on as real limbs). On = they rejoin at splitEnd.")]
    public bool splitRejoin = true;

    // GPU trees plan (2026-12-23, Task 3): ShrubGnarl deforms the swept bark mesh (all three LODs alike). Every knob
    // below defaults to OFF (twist 0, noise 0, knots 0, sinew 0): the pass is skipped, hazel and bramble bit-identical.
    // Mesh bark only (the tube path stays round). Features narrower than 2 LOD0 ring steps are widened to 2 steps, so
    // fine gnarl wants more ring sides / rings (ringSidesByLevel, ringSpacingRadii, maxRingsPerSegment).
    [Header("Gnarl deformers (off: twist 0, gnarlNoise 0, knots 0, sinew 0)")]
    [Tooltip("Spiral grain: the wood's shape (ridges, split strands, burls, knots, cords) spirals about each axis by this many turns per metre, fading on thin wood and 0 where the deformed wood ends. Sane at any rate (rings are resampled, never sheared; verified to 3 turns / m), dense rings keep lobes reading; one float, so an age mapping can scale it. 0 = off.")]
    public float gnarlTwistTurnsPerMetre = 0f;
    [Tooltip("How much the bark texture follows the twist (UV0.x shifted with the wood): 1 = the grain spirals with the shape, 0 = the texture stays straight. Either twist direction (counter-twisted axes run U the other way). Today's Shrub.shader seam blend is seamless while each ring's grain shift stays under its girth minus the blend band: below about 0.9 turn per run on an even stem, further on a tapering one (the hazel test stem holds to 1.6 turns); past it the seam shows a texture line. Task 6 removes the limit by blending on the seam coordinate UV0.x - UV0.w.")]
    [Range(0f, 1f)] public float gnarlTwistBark = 0f;
    [Tooltip("Per-axis share of twist variation: rate x (1 + this x (hash - 0.5)). 2 lets some axes twist the other way.")]
    public float gnarlTwistJitter = 0f;
    [Tooltip("Irregular twist (Task 3d): the twist rate varies along each axis, rate x (1 + 1.25 x this x n(along)) with n a smooth 1D noise in -1..1 (alternating swings of random size and spacing, wavelength gnarlTwistWavelength). 0 = an even spiral (a drill bit); 0.5 = rate swings 0.4..1.6 x; 1 = 2.25 x down to briefly turning back (-0.25 x). Still one base rate (gnarlTwistTurnsPerMetre) that an age mapping can scale. Also sets the split strands' wander wavelength.")]
    [Range(0f, 1f)] public float gnarlTwistVariation = 0f;
    [Tooltip("Wavelength of the twist-rate variation (and of the split strands' wander) along the axis, metres: one fast + one slow stretch.")]
    public float gnarlTwistWavelength = 0.8f;
    [Tooltip("Gnarl noise: push in and out by up to this fraction of the local radius (bulges proud, hollows shallower). 0 = off.")]
    [Range(0f, 1f)] public float gnarlNoise = 0f;
    [Tooltip("Gnarl noise wavelength around the axis, in local radii (twice this along the grain: lumps run like cords).")]
    public float gnarlNoiseRadii = 2.5f;
    [Tooltip("Domain warp of the gnarl noise by a second noise, 0..1 (0 = plain fBm, 1 = swirling, wood-like).")]
    [Range(0f, 1f)] public float gnarlWarp = 0f;
    [Tooltip("Share of the plant's height over which the gnarl strength falls from 1 (at the ground) to gnarlTopFactor (old wood low down). 1 = the whole plant.")]
    [Range(0.05f, 1f)] public float gnarlLowHeightFraction = 0.6f;
    [Tooltip("Gnarl strength above gnarlLowHeightFraction of the height, a fraction of the ground strength. 1 = as strong up top.")]
    [Range(0f, 1f)] public float gnarlTopFactor = 0.35f;
    [Tooltip("Gnarl strength on limbs (level 1+) relative to stems.")]
    [Range(0f, 1.5f)] public float gnarlLimbFactor = 1f;
    [Tooltip("Gnarl strength x (radius / thickest radius)^this: 0 = thin limbs as gnarled as the trunk, 0.5 = old wood more, 1 = by thickness.")]
    [Range(0f, 1f)] public float gnarlRadiusExponent = 0.5f;
    [Tooltip("Gnarl noise hollows relative to its bulges: 0.55 = proud burls over shallow dips, 1 = as deep as the bulges (fluting between cords).")]
    [Range(0f, 1f)] public float gnarlHollows = 0.55f;
    [Tooltip("Segments thinner than this at their base, and every volume twig, are left exactly as swept; gnarl fades in from this to twice it.")]
    public float gnarlMinRadius = 0.02f;
    [Tooltip("Highest branch level that gets gnarled (0 stems only, 1 + main limbs, 2 + branches).")]
    [Range(0, 2)] public int gnarlMaxLevel = 1;
    [Tooltip("Random knots per metre of axis (rounded bumps; knotSunkenShare of them old branch stubs with a sunken centre). 0 = off.")]
    public float knotsPerMetre = 0f;
    [Tooltip("Swelling at each lateral's base on its parent, height x the lateral's radius (longer below the branch). 0 = off.")]
    [Range(0f, 1.5f)] public float knotBranchBase = 0f;
    [Tooltip("Scars per metre of axis: sunken, long along the grain (healed wounds, shed branches). 0 = off.")]
    public float knotScarsPerMetre = 0f;
    [Tooltip("Knot / scar half-size range, in local radii.")]
    public Vector2 knotSize = new Vector2(0.3f, 0.7f);
    [Tooltip("Knot / scar height, in local radii.")]
    [Range(0f, 1f)] public float knotHeight = 0.25f;
    [Tooltip("Share of the random knots with a sunken centre inside a raised rim.")]
    [Range(0f, 1f)] public float knotSunkenShare = 0.4f;
    [Tooltip("Sinew: a cord runs down the parent from under each big lateral, this many child radii high. 0 = off.")]
    [Range(0f, 1.5f)] public float sinew = 0f;
    [Tooltip("Only laterals at least this thick (child radius / parent radius) raise a cord.")]
    [Range(0f, 1f)] public float sinewMinChildRatio = 0.35f;
    [Tooltip("Cord length down the parent, in parent radii (on a stem it always reaches the root flare).")]
    public float sinewLengthRadii = 6f;
    [Tooltip("Cord half-width, in child radii.")]
    public float sinewWidthRadii = 0.6f;

    // GPU trees plan (2026-12-23, Task 13): the olive deformers (ShrubOlive). Every knob defaults OFF: hazel, bramble,
    // oaks and pines build bit for bit as before.
    [Header("Olive deformers (off: ageRadius 0, bossFlare 0, fluteDepth 0, sectionLumps 0, pruneBossesPerMetre 0, cavityChance 0)")]
    [Tooltip("Age by girth: the root stem's base radius (m) at which a tree is young (x, age 0) and ancient (y, age 1), smoothstep between. Age scales every olive deformer below. (0, 0) = off: every tree counts as ancient.")]
    public Vector2 ageRadius = Vector2.zero;
    [Tooltip("With ageRadius on: share of the twist, gnarl noise, knots / scars and split depth the youngest tree keeps (1 = age does not touch them; 0.15 = smooth young bark, a light twist).")]
    [Range(0f, 1f)] public float ageYoungGnarl = 1f;
    [Tooltip("Basal bosses (ovoli): irregular lobes round the root collar and the lower trunk, picked per root stem in this range. (0, 0) = none.")]
    public Vector2Int bossCount = new Vector2Int(0, 0);
    [Tooltip("Basal bosses: the largest lobe's extra radius, a fraction of the radius (x age, x 0.4..1 per lobe). 0 = off.")]
    [Range(0f, 2f)] public float bossFlare = 0f;
    [Tooltip("Basal bosses: how far up the stem the lobes sit, in base radii (their centres; each reaches down into the flare).")]
    public float bossHeightRadii = 3f;
    [Tooltip("Basal bosses: half-width of a lobe around the stem, radians (picked per lobe in this range).")]
    public Vector2 bossSize = new Vector2(0.45f, 0.9f);
    [Tooltip("Spiral fluting: deep grooves with rope-like cords between, picked per axis in this range; the gnarl twist spirals them. (0, 0) = none.")]
    public Vector2Int fluteCount = new Vector2Int(0, 0);
    [Tooltip("Spiral fluting: groove depth, a fraction of the radius (x age; limbs half; the cords stand 0.25 x this proud). Up to 0.45. 0 = off.")]
    [Range(0f, 0.45f)] public float fluteDepth = 0f;
    [Tooltip("Spiral fluting: a groove's half-width as a share of the spacing between grooves (0.1 narrow cuts .. 0.5 grooves meeting).")]
    [Range(0.1f, 0.5f)] public float fluteWidth = 0.35f;
    [Tooltip("Spiral fluting: share of the axis length the flutes run up (fading over the top 30 % of it).")]
    [Range(0f, 1f)] public float fluteHeight = 0.8f;
    [Tooltip("Spiral fluting: highest level that gets flutes (0 stems, 1 + the main limbs / strands).")]
    [Range(0, 2)] public int fluteMaxLevel = 0;
    [Tooltip("Spiral fluting: per groove its own depth (down to 1 - 0.6 x this) and angle, wandering along the axis. 0 = even grooves.")]
    [Range(0f, 1f)] public float fluteVariation = 0.6f;
    [Tooltip("Lumpy section: low harmonics (2, 3, 4) of the radius, this fraction at most (x age; limbs 0.6 x), drifting round as they go up, so the section is never round. 0 = off.")]
    [Range(0f, 0.3f)] public float sectionLumps = 0f;
    [Tooltip("Lumpy section: metres along the axis over which a harmonic's phase drifts by up to half its period.")]
    public float sectionLumpWavelength = 2.5f;
    [Tooltip("Braid on (olive; ShrubBraid): the grammar's U markers are braid strands, wound round one shared axis. Off (default) = U is an ordinary symbol (the pine grammars use U as a production), nothing is braided.")]
    public bool braid = false;
    [Tooltip("Braid (olive.lsys U strands only; ShrubBraid): the shared trunk axis leans up to this many degrees (x a per-seed 0.35..1).")]
    [Range(0f, 30f)] public float braidLeanDeg = 0f;
    [Tooltip("Braid: the shared axis's S-bend amplitude, metres (x a per-seed 0.65..1.15).")]
    public float braidSBend = 0f;
    [Tooltip("Braid: how far the strands open up the braid (their orbit radius grows by this share over its top half): sky gaps between the cords.")]
    [Range(0f, 2f)] public float braidGap = 0.6f;
    [Tooltip("Braid: each strand's orbit radius wanders by this share along the braid, so the grooves vary.")]
    [Range(0f, 0.5f)] public float braidRadiusWander = 0.1f;
    [Tooltip("Pruning bosses per metre of axis (x age): stubby swollen knobs where an old limb was cut, flat dry-wood tops. 0 = off.")]
    public float pruneBossesPerMetre = 0f;
    [Tooltip("Pruning bosses: half-size range in local radii.")]
    public Vector2 pruneBossSize = new Vector2(0.25f, 0.45f);
    [Tooltip("Pruning bosses: height in local radii (the gnarl clamp caps any push at 0.6 r).")]
    [Range(0f, 0.6f)] public float pruneBossHeight = 0.4f;   // (the gnarl clamp caps any push at 0.6 r: higher would do nothing)
    [Tooltip("Pruning bosses: highest level that gets them (0 stems, 1 + main limbs).")]
    [Range(0, 2)] public int pruneMaxLevel = 1;
    [Tooltip("Cavities: chance (x age) that a root stem has hollows opening into it (dry rotten wood inside, a callus lip). 0 = off.")]
    [Range(0f, 1f)] public float cavityChance = 0f;
    [Tooltip("Cavities per stem that has them.")]
    public Vector2Int cavitiesPerTree = new Vector2Int(1, 2);
    [Tooltip("Cavities: half-width around the stem, radians (x), and half-length along it in local radii (y) - each picked per cavity from 0.7 .. 1 x.")]
    public Vector2 cavitySize = new Vector2(0.6f, 2f);
    [Tooltip("Cavities: depth in local radii (never closer than 0.15 r to the axis).")]
    [Range(0f, 0.85f)] public float cavityDepth = 0.5f;
    [Tooltip("Knot holes (olive look round 4, the dark eyes): Task 7i's open knots (prunedKnotChance) become dark eye sockets - a basin inside the lip ring this deep, in knot sizes (never closer than 0.15 r to the axis), its inside marked as the dark callus crease (UV1.w 0.40; the species' callusDarken sets how dark) instead of bare dry wood. 0 = off.")]
    [Range(0f, 2f)] public float knotHoleDepth = 0f;
    [Tooltip("Braid bundles (olive look round 4; olive.lsys U strands with an nb parameter): over braidPartHeight the strand bundles move apart by this x the orbit radius - a hole right through the trunk between them - and part again at the top, so each bundle's lead peels off as one scaffold. 0 = off.")]
    [Range(0f, 3f)] public float braidPart = 0f;
    [Tooltip("Braid bundles: the window, in shares of the braid's height, where the bundles stand apart (the hole).")]
    public Vector2 braidPartHeight = new Vector2(0.4f, 0.62f);
    [Tooltip("Braid bundles: from the window up, each bundle's strands draw together by up to this share of their spread (one rope per scaffold). 0 = off.")]
    [Range(0f, 0.8f)] public float braidBundle = 0f;

    // GPU trees plan (2026-12-23, Task 3c): the trunk spline (ShrubSpline) bends the whole tree - the first stem and
    // everything on it - along a designed curve at skeleton level, so laterals, leaf volumes, leaves, parts, wind and LODs
    // follow; lengths and radii are kept. Combines with the gnarl twist (twisting and bending). Off: both curves empty
    // (or constant), coil turns 0, lean 0.
    [Header("Trunk spline (off: curves empty, trunkCoilTurns 0, trunkLeanDeg 0)")]
    [Tooltip("Sideways offset of the trunk along X, in trunk lengths, as control points evenly spaced from the base (first) to the top (last), Catmull-Rom between them. The curve has zero slope at both ends (it starts upright and ends parallel to the lean). E.g. 0, 0.05, 0.13, 0.16, 0.1, 0.03, 0 = informal upright: out, back, the apex over the base. Slope = (step in value) x (points - 1). The bend lives on the trunk's internodes: give the grammar's trunk 16-20 roughly equal internodes (a coil ~16 per turn) or the trunk reads segmented. Slopes are clamped to 0.95 (the trunk keeps its length, so a bend lowers the top). Empty or constant = off.")]
    public float[] trunkCurveX = new float[0];
    [Tooltip("The same along Z (a curve out of the X plane: a 3D sweep).")]
    public float[] trunkCurveZ = new float[0];
    [Tooltip("Per-seed variation of the curve, 0..1: scale 1 +- this, turned about +Y by +- this x 180 deg (the lean turns with it). 0 = every seed bends the same way.")]
    [Range(0f, 1f)] public float trunkCurveJitter = 0f;
    [Tooltip("Helical coil of the trunk (corkscrew / olive / cascade): turns over the trunk's length. 0 = off.")]
    public float trunkCoilTurns = 0f;
    [Tooltip("Coil radius, in trunk lengths (slope 2 pi turns radius; keep it under ~0.8).")]
    public float trunkCoilRadius = 0f;
    [Tooltip("A straight lean of the whole tree about its base toward +X (turned with the jitter), degrees. Slanting / windswept.")]
    [Range(-60f, 60f)] public float trunkLeanDeg = 0f;
    [Tooltip("Uneven coil (Task 7c, ancient pine), 0..1: the coil's turning rate swings along the trunk (x 1 +- 1.25 this, a smooth per-seed noise: it speeds up, stalls, even turns back briefly) and its radius by +- 0.6 this, so the corkscrew is never a regular helix. 0 = an even coil (the old warp, bit for bit).")]
    [Range(0f, 1f)] public float trunkCoilVariation = 0f;
    [Tooltip("Random bends (Task 7c, ancient pine): 4 slope bumps per seed of random height on the trunk, size (0.35..1 x this, a slope: 0.4 ~ 22 deg) and direction, each over ~5-11 % of the trunk: irregular elbows on top of the designed curve. 0 = off.")]
    [Range(0f, 0.9f)] public float trunkWander = 0f;
    [Tooltip("Wind bias (Task 3d; windswept): every grammar lateral (levels 1 and 2) turns about its attach node toward the downwind side - its heading by this x the angle to downwind, its elevation lowered by half of this - more on higher branches (0.55 at the base .. 1 at the top) and again (x 0.7) for the level-2 branches on them (outer wood turns most). Each branch aims at downwind +- a hashed 25 deg, so the crown fans out on the lee side. Rigid: lengths, joint radii, leaf volumes ride along. 0 = off.")]
    [Range(0f, 1f)] public float windBias = 0f;
    [Tooltip("Downwind direction for windBias, degrees from +X toward +Z in the plant's object space (0 = +X = the unjittered trunkLeanDeg direction). An instance turned by yaw needs this minus its yaw.")]
    public float windDirDeg = 0f;

    // GPU trees plan (2026-12-23, Task 4): bark damage (ShrubDamage) - shari, strips of bare dry wood in the bark mesh
    // (UV1.w = damage: >= 0.5 dry wood, 0.15..0.5 the callus lip; Shrub.shader's dry-wood look is Task 6). The strips sit
    // in pre-twist angle space, so the gnarl twist spirals them with the grain. Off: shariChance 0 (nothing below is
    // read, hazel and bramble bit-identical).
    [Header("Damage (off: shariChance 0)")]
    [Tooltip("Share of trees (per seed) with bare dry-wood strips (shari). 0 = off.")]
    [Range(0f, 1f)] public float shariChance = 0f;
    [Tooltip("Strips per damaged tree (the first on the trunk from the ground up; with lifelines on: strips on the limbs).")]
    public Vector2Int shariStrips = new Vector2Int(1, 2);
    [Tooltip("Strip width, a fraction of the girth (up to 0.9: an old trunk mostly bare).")]
    public Vector2 shariWidth = new Vector2(0.1f, 0.3f);
    [Tooltip("Strip length, metres (pointed at both ends; a trunk strip from the ground starts under it). Lifeline mode: how far up the trunk the dry wood reaches.")]
    public Vector2 shariLength = new Vector2(1f, 4f);
    [Tooltip("Highest branch level that gets strips (0 stems only, 1 + main limbs).")]
    [Range(0, 2)] public int shariMaxLevel = 1;
    [Tooltip("Axes thinner than this at their base get no strips, metres.")]
    public float shariMinRadius = 0.05f;
    [Tooltip("How far the dry wood is sunk below the bark, a fraction of the radius.")]
    [Range(0f, 0.3f)] public float shariDepth = 0.06f;
    [Tooltip("The callus lip: the living bark's rolled edge stands this fraction of the radius proud.")]
    [Range(0f, 0.3f)] public float callusLift = 0.08f;
    [Tooltip("Callus lip width, a fraction of the strip's half-width (never narrower than 1.2 LOD0 ring steps: a narrower lip falls between the ring's vertices).")]
    [Range(0f, 1f)] public float callusWidth = 0.25f;
    [Tooltip("Ragged edges: each edge wanders by up to this x half the strip's half-width (lifelines: x half the lifeline's). 0 = clean edges.")]
    [Range(0f, 1f)] public float shariRagged = 0.35f;
    [Tooltip("Wavelength of the ragged edge along the strip, metres.")]
    public float shariRaggedLength = 0.35f;
    [Tooltip("Lifeline mode (old pines, junipers): the trunk keeps living bark only on this many strips, each aimed at one of the thickest living limbs on it (it spirals up with the twist and arrives under the limb); the rest of the girth is dry wood up to shariLength. 0 = off (plain strips).")]
    [Range(0, 8)] public int shariLifelines = 0;
    [Tooltip("Lifeline width, a fraction of the girth each.")]
    public Vector2 lifelineWidth = new Vector2(0.08f, 0.15f);

    // GPU trees plan (2026-12-23, Task 5): broken branches and jin (ShrubDamage.ChooseBreaks), picked on the skeleton per
    // tree. A broken limb ends at a cut with a jagged splintered end (everything past it, leaves included, dropped; a stub
    // with no foliage left dies and turns to dry wood); a jin is a dead, bare limb (no foliage, thinner, UV1.w = 1, a sharp
    // point), sitting in a dry wound on its parent with a callus lip round it. The dead apex (the leader's top part dead,
    // the old pines' dead spiky top) is a jin on the leader. Never on the trunk's base: levels >= 1 (the apex keeps the
    // trunk's lower part living). Off: brokenChance 0, jinChance 0, deadApexChance 0 (nothing below is read).
    [Header("Broken branches and jin (off: brokenChance 0, jinChance 0, deadApexChance 0)")]
    [Tooltip("Share of trees (per seed) with broken limbs. 0 = off.")]
    [Range(0f, 1f)] public float brokenChance = 0f;
    [Tooltip("Broken limbs per damaged tree.")]
    public Vector2Int brokenPerTree = new Vector2Int(1, 2);
    [Tooltip("Limbs thinner than this at their base never break, metres.")]
    public float brokenMinRadius = 0.03f;
    [Tooltip("Highest branch level that breaks (1 main limbs, 2 their branches).")]
    [Range(1, 2)] public int brokenMaxLevel = 2;
    [Tooltip("Share of the limb's length kept below the break (low = a short stub).")]
    public Vector2 brokenKeep = new Vector2(0.15f, 0.6f);
    [Tooltip("Splinter height at the break, in limb radii (the longest tears; most splinters are shorter).")]
    [Range(0f, 3f)] public float breakJag = 0.8f;
    [Tooltip("Share of trees (per seed) with jins (dead bare limbs). 0 = off.")]
    [Range(0f, 1f)] public float jinChance = 0f;
    [Tooltip("Jins per jinned tree.")]
    public Vector2Int jinPerTree = new Vector2Int(1, 1);
    [Tooltip("Limbs thinner than this at their base never turn to jin, metres.")]
    public float jinMinRadius = 0.02f;
    [Tooltip("Highest branch level that turns to jin.")]
    [Range(1, 2)] public int jinMaxLevel = 2;
    [Tooltip("Jin radius factor (the bark gone, the wood shrunk).")]
    [Range(0.2f, 1f)] public float jinThin = 0.75f;
    [Tooltip("Length of a jin's sharp point beyond its last ring, in its end radii.")]
    [Range(1f, 8f)] public float jinTipTaper = 2.5f;
    [Tooltip("Share of each jin axis' length kept (its sub-branches too, each its own share): below 1 = short spiky jins. (1, 1) = full length.")]
    public Vector2 jinKeep = new Vector2(1f, 1f);
    [Tooltip("The dry wound under a jin runs this many parent radii down its parent as a shari vein (deadwood continuity). 0 = a dry patch round the jin's base only.")]
    [Range(0f, 30f)] public float jinVein = 6f;
    [Tooltip("Share of trees (per seed) whose leader's top part is dead (a dead bare apex above the living crown). 0 = off.")]
    [Range(0f, 1f)] public float deadApexChance = 0f;
    [Tooltip("Share of the leader's length still living below the dead apex (the apex starts at the first node above it).")]
    public Vector2 deadApexKeep = new Vector2(0.6f, 0.85f);
    [Tooltip("Dead fork snag (Task 7c, ancient pine): a grammar that marks a lateral with a J marker (pine.lsys FRK: the trunk forks in two) gets it broken off at this share of its length, jagged; with no foliage on it, it dies back to dry wood from its base (the dead-stub rule). Only read when the skeleton has a J marker.")]
    public Vector2 snagKeep = new Vector2(0.35f, 0.6f);

    [Header("Joint fillets (off: jointFillet false; GPU trees plan 2026-12-23 Task 3e)")]
    [Tooltip("Branches grown together instead of tubes stuck into tubes: denser rings around every sprout, the child's rings buried in the parent clipped, and the bark pushed out onto a smooth fillet (smin of the two tubes) at each fork, with the parent's bark blended up the child's base and the crotch stretching in the wind (tree bark variant only). LOD0 and LOD1; the far LOD and the tube path keep plain joints. Off = the old joints, bit for bit.")]
    public bool jointFillet = false;
    [Tooltip("Fillet blend radius in the smaller local radius (child base / parent at the sprout): 0.6 a tight natural crotch .. 1.0 a soft one; above ~1.2 the crotch swells.")]
    [Range(0.3f, 1.5f)] public float jointBlend = 0.8f;

    // GPU trees plan (2026-12-24, Task 7i): SpeedTree's wood methods. Every knob 0 / off = the build before it, bit for bit.
    [Header("SpeedTree wood (off: all 0; GPU trees plan 2026-12-24 Task 7i)")]
    [Tooltip("Bark texture blend at joins (SpeedTree 'extend a scanned trunk with texture blending', its blend band applied at every fillet joint): how far up the child's base the parent's bark (its UV frame carried into the collar) blends into the child's, in fillet radii k past the crease. 0 = the Task 3e band (0.5 k, narrow). Needs jointFillet. 1.5-2.5: the trunk's bark flows up the limb's collar.")]
    [Range(0f, 4f)] public float jointBarkBand = 0f;
    [Tooltip("Knots at pruned branch sites (SpeedTree knot generator: outer lip, inner, core): where an axis' own lateral pattern (its laterals' spacing and phyllotaxy) continues onto its bare stretches - the clean bole under the crown, gaps between whorls - an old branch fell off. Chance per site, 0..1. 0 = off.")]
    [Range(0f, 1f)] public float prunedKnotChance = 0f;
    [Tooltip("Pruned knot size: half-width in the axis' mean lateral base radius (x, y = random range).")]
    public Vector2 prunedKnotSize = new Vector2(0.6f, 1.1f);
    [Tooltip("Pruned knot height (the lip, SpeedTree Outer Offset), in the knot's own size.")]
    [Range(0f, 1f)] public float prunedKnotHeight = 0.35f;
    [Tooltip("Share of the pruned knots that are healed scars: bark grown over, a rolled lip (the bark shader's callus lip) round a shallow dimple, no dry core. The rest are open knots: lip + sunken dry, dark core (bare wood in the tree bark variant).")]
    [Range(0f, 1f)] public float prunedKnotHealed = 0.5f;
    [Tooltip("Share of the pruned sites that grew a burl instead: a large lumpy dome, prunedBurlSize x the knot size, prunedBurlHeight x the parent radius high.")]
    [Range(0f, 1f)] public float prunedBurlShare = 0f;
    public float prunedBurlSize = 2.5f;
    [Range(0f, 0.6f)] public float prunedBurlHeight = 0.25f;
    [Tooltip("Highest axis level that gets pruned knots (0 trunk only, 1 + main limbs).")]
    [Range(0, 2)] public int prunedKnotMaxLevel = 1;
    [Tooltip("Geometry forces (SpeedTree 'add and apply geometry forces', Attract): limbs bend toward the crown's blob field - one lobe per main limb, the merged-crown noise (ShrubCrownField) - so a limb that sticks out turns back into its lobe and the crown reads as irregular lobed masses with gaps between them. Turn per segment, 0..1 (1 = up to forceMaxTurnDeg). 0 = off.")]
    [Range(0f, 1f)] public float forceAttract = 0f;
    [Tooltip("Lobe size: the blob radii in the spread of each main limb's foliage markers. Larger = rounder, fuller lobes.")]
    public float forceLobeScale = 1.2f;
    [Tooltip("Largest turn per segment the forces (and the collision) may give, degrees.")]
    public float forceMaxTurnDeg = 14f;
    [Tooltip("Cut short (SpeedTree Results: Prune it): a segment whose end lies outside the shape by more than this share of its lobe radius is shortened (down to 0.3 x) so the limb ends at the surface. 0 = off.")]
    [Range(0f, 1f)] public float forceCut = 0f;
    [Tooltip("Lowest level the forces bend (1 = main limbs and up; 0 also the trunk).")]
    [Range(0, 3)] public int forceMinLevel = 1;
    [Tooltip("Adaptive rings (SpeedTree branch generator Segments > Length > Optimization): after the gnarl and the fillets, a ring the mesh does not need - its neighbours interpolate it (position within ringOptimizeTolerance x r, normal within this angle) - is removed; bends, knots, burls, ridge twist and joints keep theirs. Degrees, 0 = off.")]
    [Range(0f, 30f)] public float ringOptimizeAngle = 0f;
    [Tooltip("Adaptive rings: the largest position error a removed ring may leave, in local radii.")]
    [Range(0.005f, 0.2f)] public float ringOptimizeTolerance = 0.03f;
    [Tooltip("Adaptive rings: never a gap longer than this, in local radii (lighting and the bark texture interpolate along it).")]
    public float ringOptimizeMaxGapRadii = 2f;
    [Tooltip("Branch collision (SpeedTree Geometry Force Crawling, Obstruct): during the build each limb segment (level >= 1) that would come within (r + r') x this + 2 cm of another branch turns away from it (up to forceMaxTurnDeg) or, when turning is not enough, stops short. 0 = off.")]
    [Range(0f, 3f)] public float collisionAvoid = 0f;

    [Header("Clump cards (off: clumpCards false; GPU trees plan 2026-12-23 Task 7b)")]
    [Tooltip("Leaf-cluster cards: every volume (pad) gets square alpha cards of a baked leaf cluster on its ellipsoid (0.75-0.95 r, fewer underneath), each riding its nearest twig point, drawn as a separate list (ShrubData.Cards); the loose leaves then sit in a 0.9-1.12 r band over them (leavesOverClumps of them). The species' clusterCard is the atlas. Off = the old build, bit for bit.")]
    public bool clumpCards = false;
    [Tooltip("Card side range, metres (per card).")]
    public Vector2 clumpCardSize = new Vector2(0.7f, 1.1f);
    [Tooltip("Opaque card area per square metre of pad surface (cards are added until the pad has this).")]
    public float clumpCoverage = 1.6f;
    [Tooltip("Share of a card square the atlas covers (alpha >= 0.5; the bake prints it): the opaque area of a card is side^2 x this.")]
    [Range(0.1f, 1f)] public float clumpCardFill = 0.6f;
    [Tooltip("Card density on the pad's underside relative to its top (x this facing straight down).")]
    [Range(0f, 1f)] public float clumpUnderside = 0.5f;
    [Tooltip("Loose leaves over the cards: the leaf cap while clumpCards is on (replaces maxLeaves).")]
    public int leavesOverClumps = 5000;
    [Tooltip("Card budget per tree (0: none). A crown that would need more at clumpCardSize gets bigger cards (up to x1.5 a side), then a thinner cover, as maxLeaves caps the leaves.")]
    public int maxClumpCards = 2500;

    // Task 7c (design docs/research/2026-12-23-foliage-redo-design.md §2): pine foliage as branch-frond cards. With
    // clumpCards and frondCards on, every pad gets frond cards laid along its own twigs (ShrubBuild.PlaceFrondCards)
    // instead of the clump cards on its ellipsoid; the species' clusterCard is then the frond atlas (gen_frond_atlas.py).
    [Header("Frond cards (off: frondCards false; Task 7c, pines)")]
    [Tooltip("Branch-frond cards: each pad's twigs carry tall alpha cards of a baked pine branchlet (4 x 2 cells, base at v 0), lying in the pad plane along the twig, shingled, with a V fold and a droop. Needs clumpCards. Off = the clump cards.")]
    public bool frondCards = false;
    [Tooltip("Frond length range, metres (width = half of it, the atlas cell's aspect). Small pads get shorter fronds.")]
    public Vector2 frondLength = new Vector2(0.7f, 0.9f);
    [Tooltip("Opaque frond area per square metre of the pad's plane area (pi rx rz, seen from above).")]
    public float frondCoverage = 1.6f;
    [Tooltip("Share of a frond card the atlas covers (alpha >= 0.5; gen_frond_atlas.py prints it).")]
    [Range(0.1f, 1f)] public float frondFill = 0.38f;
    [Tooltip("Sag along the frond, in frond lengths at its tip (droop x L x y^2): + hangs, - turns up. Level or slightly drooping on grown trees.")]
    [Range(-0.3f, 0.3f)] public float frondDroop = 0.05f;
    [Tooltip("The droop of the youngest trees (- = tips turned up, as young pine shoots): a tree in the lowest frondYoungShare of heightRange blends from frondDroop to this.")]
    [Range(-0.3f, 0.3f)] public float frondYoungDroop = -0.08f;
    [Tooltip("Share of heightRange (from its bottom) a tree must grow past to count as grown (frondDroop); below it the droop blends toward frondYoungDroop.")]
    [Range(0f, 1f)] public float frondYoungShare = 0.25f;
    [Tooltip("V fold across the frond's spine, in frond widths (each half bends back by this x |x|): an edge-on frond is never a line.")]
    [Range(0f, 0.5f)] public float frondFold = 0.18f;
    [Tooltip("Random fan of the fronds in the pad plane, alternating sides, degrees (low = tidy, parallel sprays).")]
    public Vector2 frondFan = new Vector2(10f, 25f);
    [Tooltip("Random roll of each frond about its spine, degrees (pads are never quite one plane).")]
    public float frondRoll = 10f;
    [Tooltip("How far each pad's plane is levelled toward horizontal, 0..1 (tidy horizontal layers).")]
    [Range(0f, 1f)] public float frondLevel = 0.5f;
    [Tooltip("Frond budget per tree (0: none): over it the fronds grow (up to x1.3 long), then the cover drops.")]
    public int maxFrondCards = 3000;

    // Task 7c (design §3 option B): the oak's merged irregular crown. With clumpCards and crownField on, the cards and loose
    // leaves sit on ONE crown surface (ShrubCrownField: every pad x 0.8 + a blob at every twig end, x 2-octave noise, its
    // iso surface) instead of each pad's ellipsoid; every card faces the field's blurred normal and carries its crown AO.
    // The loose leaves ride a rest offset from their twig (the hybrid: many real leaves near, the cards farther out).
    [Header("Merged crown (off: crownField false; Task 7c, oak)")]
    [Tooltip("One irregular crown surface from a metaball field (pads x 0.8, a lumpy blob at every twig end, x noise): the cards and the loose leaves lie on it, lit by its blurred normal, so pads merge into lobes and the crown lights as one mass. Needs clumpCards. Off = the cards on each pad's ellipsoid.")]
    public bool crownField = false;
    [Tooltip("Radius of the blob at each twig end, metres (squashed 0.6-0.9 in y).")]
    public Vector2 crownTwigBlob = new Vector2(0.55f, 1.15f);
    [Tooltip("Noise multiplied into the field (1 + this x n): bumps and sky holes in the crown.")]
    [Range(0f, 1f)] public float crownNoise = 0.75f;
    [Tooltip("Loose leaves on the crown: the band they sit in round the surface, metres (- inside, + outside).")]
    public Vector2 crownLeafBand = new Vector2(-0.25f, 0.1f);
    [Tooltip("Task 7l: loose leaves stay on their twig - a crown leaf farther from its twig point than its petiole + blade (+ ShrubBuild.CrownLeafReachSlack) is pulled in to that reach; one that then lies deeper inside the crown than crownLeafBand's inner edge (hidden) is dropped. Off = the Task 7c rest offsets (up to ~1 m: leaves floating off the hidden twigs), bit for bit.")]
    public bool crownLeafReach = false;

    // Task 7h (SpeedTree Modeler 10 methods, the leaf mesh generator and lighting pages; methods only, no SpeedTree asset):
    // leafy-twig cards for the oak, crown normals for every tree, calmer foliage. Every knob defaults off.
    [Header("Leafy-twig cards (off: twigCards false; Task 7h, oak)")]
    [Tooltip("Leafy-twig cards: the pad twigs carry frond-shaped cards of a baked twig spray (lobed leaves along a twig; the clusterCard atlas, base at v 0), laid along the twig's own growth direction (pitch kept, not levelled), drawn as a small mesh cut to the spray's outline (the shader narrows the near rows), bent by the frond droop and fold. Uses the frond knobs (length, coverage, fill, droop, fold, fan, roll, budget). Needs clumpCards; with crownField the merged crown's loose leaves stay (the cards replace only the crown's round cards). Off = the old cards. Ignored when frondCards is on.")]
    public bool twigCards = false;
    [Tooltip("How far each twig card turns from its twig's direction toward outward from its pad's centre, 0..1 (sprays reach out of the crown).")]
    [Range(0f, 1f)] public float twigOutward = 0.35f;
    [Tooltip("Task 7h look round: with twig cards, the leaf volumes' own thin twigs get no bark at LOD0 / LOD1 (as LOD2 already): the sprays carry their twig in the atlas, so no bare twig web pokes past the foliage. The twigs stay as wind segments.")]
    public bool twigHideBark = false;
    [Tooltip("Task 7h look round: the twig cards' leaf-LOD pixel thresholds x this (>= 1): the big sprays drop to the cheap mid mesh sooner.")]
    [Range(1f, 4f)] public float twigLodPixelScale = 1f;

    [Header("Crown normals (off: crownNormalBlend 0 and crownPuffiness 0; Task 7h)")]
    [Tooltip("SpeedTree global lighting: the leaves' and cards' shading normal blends toward the vector from the crown centre (or the nearest crown lobe's centre, crownLobeRadius) to the leaf, 0..1. Shading only: positions never change, and every pass reads one normal.")]
    [Range(0f, 1f)] public float crownNormalBlend = 0f;
    [Tooltip("SpeedTree Anchor Shift > Puffiness: the normal is also spherized round each card's / leaf's own centre (puffy cards), 0..1.")]
    [Range(0f, 1f)] public float crownPuffiness = 0f;
    [Tooltip("SpeedTree Parent Puffiness: the centre moves from the crown / lobe centre toward the leaf's pad attach point on its parent branch, 0..1 (local, per branch).")]
    [Range(0f, 1f)] public float crownNormalLocal = 0f;
    [Tooltip("Crown lobes: the mean-shift kernel radius, metres, over the merged crown's blobs (the oak) or, without a merged crown, over the leaf volumes themselves (one centre per foliage clump: PineHighCrown); each pad's leaves turn away from its lobe's centre. 0 = one centre for the whole crown (the crown box's).")]
    public float crownLobeRadius = 0f;

    // Task 7j (option (c) of the plan, one card kind): cloudy crown clumps. The frond / twig cards fill each foliage
    // clump's volume instead of lining the twigs, so a clump reads as one solid, billowing mass at 15-40 m. Off by default.
    [Header("Cloud clumps (off: cloudClumps false; Task 7j, PineHighCrown, then the oak)")]
    [Tooltip("Cloudy clumps: with frondCards (or twigCards) the cards fill a lumpy volume round each clump of pads (a metaball field of the pads, inflated and thickened, x crownNoise; with the oak's merged crown, its crown field): a shell of tufts lying along the surface, tilted out, plus inner tufts (cloudShell), each tied to its nearest pad twig. Each card carries a baked AO (depth into the clump x the foliage above it) that the shader uses for dark insides and undersides, with a lit rim on the sun side. Uses the frond length / coverage (per m^2 of clump surface) / fill / droop / fold / roll / budget knobs. Off = the cards along the twigs.")]
    public bool cloudClumps = false;
    [Tooltip("Clump size: the field's surface round a lone pad sits at about this x the pad's radii (neighbouring pads merge into one mass). Not used with the merged crown (crownField: the oak), whose own field is the clump surface.")]
    [Range(0.4f, 1.6f)] public float cloudInflate = 0.9f;
    [Tooltip("Clump thickness: a pad's vertical radius in the field is at least this x its mean horizontal radius (pads are flat; clouds are not). Not used with the merged crown (crownField: the oak), whose own field is the clump surface.")]
    [Range(0.1f, 1.5f)] public float cloudThickness = 0.75f;
    [Tooltip("Share of the tufts on the clump's skin (the rest sit 0.5-1.6 m inside, dark, so a gap in the skin shows a dark inside, not sky).")]
    [Range(0.3f, 1f)] public float cloudShell = 0.72f;
    [Tooltip("How far a skin tuft rises out of the surface, degrees (0 = lying flat on it like a shingle; the silhouette bristles more as it rises).")]
    [Range(0f, 80f)] public float cloudTilt = 28f;
    [Tooltip("Skin tufts point this much up along the surface (pine shoots turn up), 0..1.")]
    [Range(0f, 1f)] public float cloudUpBias = 0.35f;
    [Tooltip("Tuft density on the clump's underside relative to its top (x this facing straight down).")]
    [Range(0f, 1f)] public float cloudUnderside = 0.6f;
    [Tooltip("Baked AO: darkening of a tuft 1.2 m or more deep in its clump, 0..1.")]
    [Range(0f, 1f)] public float cloudInnerDark = 0.65f;
    [Tooltip("Baked AO: darkening under foliage (the clump itself above a tuft, or a clump higher up), 0..1, saturating past ~2.5 m of foliage above.")]
    [Range(0f, 1f)] public float cloudUnderDark = 0.55f;
    [Tooltip("Shader: how much the baked AO dims the direct sun as well as the sky light, 0..1 (1 = the inside and the underside are in the clump's own shadow).")]
    [Range(0f, 1f)] public float cloudSunShadow = 0.85f;
    [Tooltip("Shader: the lit rim, the extra sun on the clump's skin where its clump normal faces the sun, 0..1.")]
    [Range(0f, 1f)] public float cloudRim = 0.35f;
    // Task 7m (the user: "the cloudy crown on the pine is too round and it doesn't read as pine"; traced from a Scots pine
    // photo, Tools~/TreeTrace): layered, flat-bottomed, ragged pine masses. All off by default (every other species is
    // bit for bit the build before). The pads' cloud field only (not the merged crown).
    [Tooltip("Flat-bottomed clumps: each pad's blob in the cloud field is turned to world up (its heading kept, the limb's pitch and roll dropped) and its underside squashed to (1 - this) x its upper half: a flat underside under a domed top, the layered shelves of an old pine. 0 = off (the pad's own frame, round).")]
    [Range(0f, 0.9f)] public float cloudFlatBase = 0f;
    [Tooltip("Ragged rims: this share of the skin tufts round a clump's rim (where its surface faces sideways) stand out of the surface (up to ~70 deg) and reach past the outline, up to 1.4 x as long: sprays poking out, not a smooth shell. 0 = off.")]
    [Range(0f, 1f)] public float cloudRagged = 0f;
    [Tooltip("Layered clumps: horizontal sky gaps cut through the cloud field at seeded heights about this far apart (metres; each gap ~0.35 x this thick, tilted and broken up by noise, so it never slices the whole crown at once): the masses above each gap get a flat underside and stand apart as layers. 0 = off.")]
    public float cloudLayerGap = 0f;

    [Header("Foliage wind (off: foliageWindCalm 0; Task 7h, pines)")]
    [Tooltip("Calmer foliage: share of the twig's own wind turn (beyond its pad's branch) the leaves, cards and fronds no longer follow, and of the leaf flutter, 0..1. The trunk, the limbs and the bark move exactly as before; the card bases stay on their twigs.")]
    [Range(0f, 1f)] public float foliageWindCalm = 0f;
}

// The species' look knobs that both shrub paths (ShrubRenderer, ShrubSystem) put on their property blocks beyond the
// common ones: the species' own bark set (none: the bark material's, the hazel) and the berry / flower colours of
// Shrub.shader _SHRUB_PART (bramble plan 2026-12-22 Task 3).
public static class ShrubLook
{
    static readonly int kBarkAlbedo = Shader.PropertyToID("_BarkAlbedo"), kBarkNormal = Shader.PropertyToID("_BarkNormal"),
        kBarkMask = Shader.PropertyToID("_BarkMask"), kBarkDesaturate = Shader.PropertyToID("_BarkDesaturate"),
        kBerryGreen = Shader.PropertyToID("_BerryGreen"), kBerryRed = Shader.PropertyToID("_BerryRed"),
        kBerryBlack = Shader.PropertyToID("_BerryBlack"), kBerrySepal = Shader.PropertyToID("_BerrySepal"),
        kBerryGloss = Shader.PropertyToID("_BerryGloss"), kPetal = Shader.PropertyToID("_PetalColour"),
        kPetalBlush = Shader.PropertyToID("_PetalBlush"), kFlowerCentre = Shader.PropertyToID("_FlowerCentre"),
        kStalk = Shader.PropertyToID("_StalkColour");

    // Only what the species sets: the hazel (no textures, barkDesaturate < 0) leaves the block as it was.
    public static void SetBark(MaterialPropertyBlock m, ShrubSpecies sp)
    {
        if (sp == null) return;
        if (sp.barkAlbedo != null) m.SetTexture(kBarkAlbedo, sp.barkAlbedo);
        if (sp.barkNormal != null) m.SetTexture(kBarkNormal, sp.barkNormal);
        if (sp.barkMask != null) m.SetTexture(kBarkMask, sp.barkMask);
        if (sp.barkDesaturate >= 0f) m.SetFloat(kBarkDesaturate, Mathf.Clamp01(sp.barkDesaturate));
    }

    static readonly int kDryAlbedo = Shader.PropertyToID("_DryAlbedo"), kDryNormal = Shader.PropertyToID("_DryNormal"),
        kDryMask = Shader.PropertyToID("_DryMask"), kDryTint = Shader.PropertyToID("_DryTint"),
        kDryTintGold = Shader.PropertyToID("_DryTintGold"), kDryTintRed = Shader.PropertyToID("_DryTintRed"),
        kDryWood = Shader.PropertyToID("_ShrubDryWood"), kDryLook = Shader.PropertyToID("_ShrubDryLook"),
        kDryHue = Shader.PropertyToID("_ShrubDryHue");

    // Shrub.shader _SHRUB_DRYWOOD (mesh bark) and _SHRUB_TUBE (dead tube segments; GPU trees plan 2026-12-23 Task 6):
    // the dry-wood set, its tints and _ShrubDryWood (x tile m, y callus darken, z normal scale, w 0) / _ShrubDryLook
    // (x tint jitter, y grain contrast, z value jitter, w 1 = dry wood on). Sets nothing unless the species uses dry wood
    // (the hazel and the bramble keep their blocks as they were; w then reads 0 and the shader draws no dry wood, so a
    // damaged species without a dry set never shades its dead wood black). Task 7: the tree leaves (_ShrubTreeLeaf
    // x kind 0 lobed / 1 card, y lobes per side, z lobe depth, w card aspect; _NeedleCard) when the species uses them.
    // _ShrubDryWood: x tile m, y callus darken, z dry normal scale, w dark-hole darkening (0 for every species but the olive)
    public static Vector4 DryWoodVector(ShrubSpecies sp) =>
        new Vector4(Mathf.Max(0.01f, sp.dryTileMetres), Mathf.Clamp01(sp.callusDarken), Mathf.Max(0f, sp.dryNormalScale), Mathf.Clamp(sp.holeDarken, 0f, 0.9f));

    // CPU mirror of the tree bark shader's albedo scale on lipped / dark wood (Shrub.shader Forward, _SHRUB_DRYWOOD): the
    // rolled lip's lightening, the callus crease and the dark-hole term, for a UV1.w mark, the bark height (mask B) and a
    // feature-size AA width. 1 = the plain bark albedo (dry wood's own colour also counted as 1).
    public static float BarkMarkAlbedoScale(ShrubSpecies sp, float mark, float maskB, float aa = 0.02f)
    {
        float dE = mark + 0.3f * (maskB - 0.5f);
        float wDry = SmoothStep(0.5f - aa, 0.5f + aa, dE);
        float lip = SmoothStep(0.12f, 0.3f, mark) * (1f - wDry);
        float crease = SmoothStep(0.36f, 0.5f, dE) * (1f - wDry);
        float k = (1f - 0.5f * lip) + 0.5f * lip * 1.4f;   // the lip's lighter grey (lumB x ~1.4 on a grey bark)
        k *= Mathf.Lerp(1f, Mathf.Clamp01(sp.callusDarken), crease);
        float hole = Mathf.Clamp(sp.holeDarken, 0f, 0.9f) * Mathf.Clamp01(1f - Mathf.Abs(mark - 0.40f) * 20f);
        return (k * (1f - wDry) + wDry) * (1f - hole);   // the dry share counted at 1 (its own colour); the hole term darkens both
    }

    static float SmoothStep(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

    public static void SetTree(MaterialPropertyBlock m, ShrubSpecies sp)
    {
        if (sp == null) return;
        SetWood(m, sp);
        if (sp.UsesTreeLeaf)
        {
            m.SetVector(kTreeLeaf, TreeLeafVector(sp));
            if (sp.leafOutline != ShrubLeafOutline.Common || sp.leafCurl > 0f) m.SetVector(kBig, new Vector4((int)sp.leafOutline, sp.leafCurl, sp.leafCuts, sp.leafVeins));
            if (sp.needleCard != null) m.SetTexture(kNeedleCard, sp.needleCard);
            m.SetVector(kCrown, CrownVector(sp, false));
            m.SetVector(kCrownNormal, CrownNormalVector(sp));
            m.SetVector(kCloud, CloudVector(sp));   // Task 7j
        }
        if (!sp.UsesDryWood) return;
        m.SetTexture(kDryAlbedo, sp.dryAlbedo);
        if (sp.dryNormal != null) m.SetTexture(kDryNormal, sp.dryNormal);
        if (sp.dryMask != null) m.SetTexture(kDryMask, sp.dryMask);
        m.SetColor(kDryTint, sp.dryTint);
        m.SetColor(kDryTintGold, sp.dryTintGold);
        m.SetColor(kDryTintRed, sp.dryTintRed);
        m.SetVector(kDryWood, DryWoodVector(sp));
        m.SetVector(kDryLook, DryLookVector(sp));
    }

    static readonly int kBarkDisp = Shader.PropertyToID("_ShrubBarkDisp"), kBarkDisp2 = Shader.PropertyToID("_ShrubBarkDisp2"),
        kJointBark = Shader.PropertyToID("_ShrubJointBark"), kBarkPom = Shader.PropertyToID("_ShrubBarkPom"), kBarkPom2 = Shader.PropertyToID("_ShrubBarkPom2");

    // Task 7i (tree bark variant): _ShrubBarkDisp (x amplitude m, y fade start m, z 1 / (fade end - start), w finest mip),
    // _ShrubBarkDisp2 (x min radius m, yzw 0), _ShrubBarkPom (x furrow depth m, y fade start m, z 1 / (fade end - start),
    // w steps), _ShrubBarkPom2 (x furrow self-shadow, y height gradient scale = 2^barkParallaxWidth), _ShrubJointBark (x height contrast, y softness; 0 = the Task 3e 0.6 / 0.2).
    // Set only when the species turns one on: every other block stays as it was (the shader reads 0 = off).
    public static void SetWood(MaterialPropertyBlock m, ShrubSpecies sp)
    {
        if (sp == null) return;
        if (sp.barkDisplace > 0f) { m.SetVector(kBarkDisp, BarkDispVector(sp)); m.SetVector(kBarkDisp2, new Vector4(Mathf.Max(0f, sp.barkDisplaceMinRadius), 0f, 0f, 0f)); }
        if (sp.barkParallax > 0f)
        {
            float p0 = Mathf.Max(0f, sp.barkParallaxFade.x), p1 = Mathf.Max(p0 + 0.1f, sp.barkParallaxFade.y);
            m.SetVector(kBarkPom, new Vector4(sp.barkParallax, p0, 1f / (p1 - p0), Mathf.Clamp(sp.barkParallaxSteps, 4, 24)));
            m.SetVector(kBarkPom2, new Vector4(Mathf.Clamp01(sp.barkParallaxShadow), Mathf.Pow(2f, Mathf.Clamp(sp.barkParallaxWidth, 0f, 5f)), 0f, 0f));
        }
        if (sp.jointBarkHeight > 0f || sp.jointBarkSoftness > 0f) m.SetVector(kJointBark, new Vector4(Mathf.Max(0f, sp.jointBarkHeight), Mathf.Clamp(sp.jointBarkSoftness, 0f, 0.5f), 0f, 0f));
    }

    // _ShrubBarkDisp: the finest mip = log2(texels per LOD0 trunk ring step): the trunk's ring sides around a 0.3 m radius
    // over barkTileMetres on the mask's width (2048 when unknown), so a vertex never samples finer detail than it can carry
    public static Vector4 BarkDispVector(ShrubSpecies sp)
    {
        float mip = sp.barkDisplaceMip;
        if (!(mip > 0f))
        {
            int sides = sp.build != null && sp.build.ringSidesByLevel != null && sp.build.ringSidesByLevel.Length > 0 ? Mathf.Max(3, sp.build.ringSidesByLevel[0]) : 9;
            float res = sp.barkMask != null ? sp.barkMask.width : 2048f;
            float step = 2f * Mathf.PI * 0.3f / sides;
            mip = Mathf.Max(0f, Mathf.Log(Mathf.Max(1f, step / Mathf.Max(0.01f, sp.barkTileMetres) * res), 2f));
        }
        float f0 = Mathf.Max(0f, sp.barkDisplaceFade.x), f1 = Mathf.Max(f0 + 0.1f, sp.barkDisplaceFade.y);
        return new Vector4(Mathf.Max(0f, sp.barkDisplace), f0, 1f / (f1 - f0), mip);
    }

    static readonly int kBig = Shader.PropertyToID("_ShrubBig"), kTreeLeaf = Shader.PropertyToID("_ShrubTreeLeaf"), kNeedleCard = Shader.PropertyToID("_NeedleCard"),
        kClusterCard = Shader.PropertyToID("_ClusterCard"), kClump = Shader.PropertyToID("_ShrubClump"),
        kCrownCentre = Shader.PropertyToID("_ShrubCrownCentre"), kCrownExtents = Shader.PropertyToID("_ShrubCrownExtents"),
        kCrown = Shader.PropertyToID("_ShrubCrown");

    // Task 7c: the build's card kind from the species (= ShrubBuild.BuildFromSkeleton's choice; every variant of a species
    // builds the same kind)
    public static bool UsesFronds(ShrubSpecies sp) =>
        sp != null && sp.build != null && sp.build.clumpCards && sp.build.frondCards && ShrubBuild.ClumpCardsEnabled && ShrubBuild.FrondCardsEnabled;
    // Task 7h: the oak's leafy-twig cards (frond geometry, shader kind 3 with the outline cut _ShrubCrown.w 1)
    public static bool UsesTwigs(ShrubSpecies sp) =>
        sp != null && ShrubBuild.TwigsDrawn(sp.build);
    public static bool UsesCrownField(ShrubSpecies sp) =>
        sp != null && sp.build != null && sp.build.clumpCards && sp.build.crownField && !sp.build.frondCards
        && ShrubBuild.ClumpCardsEnabled && ShrubBuild.CrownFieldEnabled && !(ShrubBuild.ShellCoreEnabled && sp.build.shellInner > 0f);

    // _ShrubCrown (Task 7c): x 1 = loose leaves on rest offsets (the merged crown; leaf blocks), y 1 = merged-crown cards
    // (card blocks), z the frond fold (card blocks), w 0
    public static Vector4 CrownVector(ShrubSpecies sp, bool cards)
    {
        bool crown = UsesCrownField(sp);
        bool twigs = UsesTwigs(sp);
        return new Vector4(!cards && crown ? 1f : 0f, cards && crown && !twigs ? 1f : 0f,
                           cards && (UsesFronds(sp) || twigs) ? Mathf.Clamp(sp.build.frondFold, 0f, 0.5f) : 0f, cards && twigs ? 1f : 0f);
    }

    // _ShrubCrownNormal (Task 7h; leaf and card blocks, the ShrubSystem cull): x crown normal blend, y puffiness, z local
    // (toward the pad's attach point), w foliage wind calm. 0 = the old shading and foliage motion.
    public static Vector4 CrownNormalVector(ShrubSpecies sp) =>
        sp == null || sp.build == null ? Vector4.zero
        : new Vector4(Mathf.Clamp01(sp.build.crownNormalBlend), Mathf.Clamp01(sp.build.crownPuffiness), Mathf.Clamp01(sp.build.crownNormalLocal),
                      Mathf.Clamp01(sp.build.foliageWindCalm));
    static readonly int kCrownNormal = Shader.PropertyToID("_ShrubCrownNormal");

    // _ShrubCloud (Task 7j; leaf and card blocks, the ShrubSystem cull): x 1 = cloud clumps (the frond / twig cards' AO is
    // the baked clump AO in hash bits 10-15), y how much that AO dims the sun, z the sun-side rim, w 0. 0 = off.
    public static bool UsesCloud(ShrubSpecies sp) =>
        sp != null && sp.build != null && sp.build.cloudClumps && ShrubBuild.CloudClumpsEnabled && (UsesFronds(sp) || UsesTwigs(sp));
    // x 2 = leafy shoots: the loose leaves carry the baked shade there (ShrubBuildSettings.leafCrownShade), y its sun dimming
    public static Vector4 CloudVector(ShrubSpecies sp) =>
        sp != null && sp.build != null && sp.build.leafCrownShade > 0f && !sp.build.clumpCards ? new Vector4(2f, Mathf.Clamp01(sp.build.leafCrownShade), 0f, 0f)
        : !UsesCloud(sp) ? Vector4.zero
        : new Vector4(1f, Mathf.Clamp01(sp.build.cloudSunShadow), Mathf.Clamp01(sp.build.cloudRim), 0f);
    static readonly int kCloud = Shader.PropertyToID("_ShrubCloud");

    // Task 7c fix 6: the leaf / card kind the BUILD chose (ShrubData.LeafOffsets / CardKind; the build can fall back from
    // the merged crown to plain clump cards), over what SetTree / SetClump read from the species. Call after them.
    public static void SetBuilt(MaterialPropertyBlock m, ShrubSpecies sp, bool leafOffsets, ShrubCardKind kind, bool cards)
    {
        if (sp == null || !sp.UsesTreeLeaf) return;
        float fold = sp.build != null ? Mathf.Clamp(sp.build.frondFold, 0f, 0.5f) : 0f;
        m.SetVector(kCrown, new Vector4(!cards && leafOffsets ? 1f : 0f, cards && kind == ShrubCardKind.Crown ? 1f : 0f,
                                        cards && ShrubCardKinds.FrondLike(kind) ? fold : 0f, cards && kind == ShrubCardKind.Twig ? 1f : 0f));
        if (!cards || kind == ShrubCardKind.None) return;
        Vector4 tl = TreeLeafVector(sp);
        tl.x = ShrubCardKinds.FrondLike(kind) ? 3f : 2f;
        m.SetVector(kTreeLeaf, tl);
    }

    // The clump card draws (Task 7b), after SetTree on their block: _ShrubTreeLeaf.x = 2 (cluster card), the atlas,
    // _ShrubClump (x facing near, y facing far, z underside AO, w crown blend) and the crown box (object space; ShrubSystem
    // reads its card variant table's rest box instead, = the crown).
    public static void SetClump(MaterialPropertyBlock m, ShrubSpecies sp, Bounds crown)
    {
        if (sp == null) return;
        Vector4 tl = TreeLeafVector(sp);
        tl.x = UsesFronds(sp) || UsesTwigs(sp) ? 3f : 2f;   // Task 7c: 3 = frond cards (the clusterCard is the frond atlas); 7h: twig cards too
        m.SetVector(kTreeLeaf, tl);
        m.SetVector(kCrown, CrownVector(sp, true));
        if (sp.clusterCard != null) m.SetTexture(kClusterCard, sp.clusterCard);
        m.SetVector(kClump, ClumpVector(sp));
        m.SetVector(kCrownCentre, crown.center);
        m.SetVector(kCrownExtents, Vector3.Max(crown.extents, new Vector3(0.05f, 0.05f, 0.05f)));
    }

    // _ShrubClump: x facing near, y facing far (0..1), z underside AO, w crown blend
    public static Vector4 ClumpVector(ShrubSpecies sp) =>
        new Vector4(Mathf.Clamp01(sp.clumpFacing.x), Mathf.Clamp01(sp.clumpFacing.y), Mathf.Clamp01(sp.clumpUnderAo), Mathf.Clamp01(sp.clumpCrownBlend));

    // _ShrubDryLook: x tint jitter, y grain contrast, z value jitter, w 1 when the species has dry wood (else 0: off)
    public static Vector4 DryLookVector(ShrubSpecies sp) =>
        new Vector4(Mathf.Clamp01(sp.dryTintJitter), Mathf.Max(0f, sp.dryGrain), Mathf.Clamp(sp.dryValueJitter, 0f, 0.5f), sp.UsesDryWood ? 1f : 0f);

    // _ShrubTreeLeaf: x 0 lobed / 1 needle card, y lobes per side (0 = lanceolate, Task 13), z lobe depth, w card aspect (width / length)
    public static Vector4 TreeLeafVector(ShrubSpecies sp) =>
        new Vector4(sp.leafShape == ShrubLeafShape.NeedleCard ? 1f : 0f, sp.leafShape == ShrubLeafShape.Lanceolate ? 0f : Mathf.Clamp(sp.lobesPerSide, 1, 9),
                    Mathf.Clamp(sp.lobeDepth, 0f, 0.9f), Mathf.Clamp(sp.cardAspect, 0.1f, 1.2f));

    // ShrubRenderer (one tree per renderer): the per-tree deadwood hue (0..1) from its seed; ShrubSystem instances take
    // theirs from the instance hash in the shader (= ShrubHash01 there).
    public static void SetTreeHue(MaterialPropertyBlock m, ShrubSpecies sp, uint seed)
    {
        if (sp == null || !sp.UsesDryWood) return;
        m.SetFloat(kDryHue, DryHue(seed * 0x9E3779B1u + 0x5D1u));
    }

    // = ShrubHash01 (ShrubCommon.hlsl)
    public static float DryHue(uint h)
    {
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return (h >> 8) * (1f / 16777216f);
    }

    static readonly int kCoreFade = Shader.PropertyToID("_ShrubCoreFade"), kCoreLook = Shader.PropertyToID("_ShrubCoreLook");

    // Shrub.shader _SHRUB_CORE (shrub shell-core plan 2026-12-22): the takeover band + far radius, the interior look.
    public static void SetCore(MaterialPropertyBlock m, ShrubSpecies sp)
    {
        if (sp == null || sp.build == null) return;
        var b = sp.build;
        m.SetVector(kCoreFade, new Vector4(b.coreTakeover.x, Mathf.Max(b.coreTakeover.y, b.coreTakeover.x + 0.01f), Mathf.Clamp(b.coreFarScale, 0.05f, 1.5f), 0f));
        m.SetVector(kCoreLook, new Vector4(Mathf.Clamp01(b.coreDarken), Mathf.Clamp01(b.coreAo), Mathf.Clamp01(b.coreEdge), Mathf.Max(0.5f, b.coreNoiseCells)));
    }

    static readonly int kBlob = Shader.PropertyToID("_ShrubBlob"), kBlob2 = Shader.PropertyToID("_ShrubBlob2");
    // Leaf blobs (ShrubBlobs): from .. to, metres, they come in; shadow: always all there, cut in larger leaves (a shadow map's texel)
    public static void SetBlobs(MaterialPropertyBlock m, ShrubSpecies sp, float from, float to, bool shadow)
    {
        Vector2 blade = sp.build.bladeLength; Vector4 cloud = CloudVector(sp);
        float leaf = Mathf.Max(0.01f, 0.5f * (blade.x + blade.y));
        m.SetVector(kBlob, new Vector4(1f, shadow ? Mathf.Max(1.4f * leaf, 0.08f) : leaf, from, Mathf.Max(to, from + 0.01f)));
        m.SetVector(kBlob2, new Vector4(cloud.y, sp.build.crownNormalBlend, shadow ? 1f : 0f, 1.12f * sp.build.blobOpen));
    }

    public static void SetParts(MaterialPropertyBlock m, ShrubSpecies sp)
    {
        if (sp == null) return;
        m.SetColor(kBerryGreen, sp.berryGreen);
        m.SetColor(kBerryRed, sp.berryRed);
        m.SetColor(kBerryBlack, sp.berryBlack);
        m.SetColor(kBerrySepal, sp.sepalGreen);
        m.SetVector(kBerryGloss, sp.berryGloss);
        m.SetColor(kPetal, sp.petalColour);
        m.SetColor(kPetalBlush, sp.petalBlush);
        m.SetColor(kFlowerCentre, sp.flowerCentre);
        m.SetColor(kStalk, sp.stalkColour);
    }
}
