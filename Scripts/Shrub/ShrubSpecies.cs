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
    [Tooltip("Stiffness floor for every stem (level 0) segment, 0..1 (0 = off): a rooted cane is held at both ends, so it bends less in the wind (target bend x (1 - 0.55 stiffness)).")]
    [Range(0f, 1f)] public float caneStiffness = 0f;
    [Tooltip("Leaf volumes whose attach point is lower than this (metres, after the fit) are dropped, so foliage near a descending cane tip does not sit in the ground. 0 = off (the on-condition is > 0, so a missing field can never turn it on).")]
    public float volumeMinHeight = 0f;
    [Tooltip("> 0: a rooting cane ends this high above the ground (metres, its centreline; bramble plan 2026-12-22 Task 2) instead of tipBuryDepth below it. The build cuts the cane where its own path meets the ground (the build's ground lookup, ShrubBuild.Build's groundAt; flat y = 0 without one) + tipClearance, so the arch is shortened, never kinked; the wind step then keeps every segment end at least half of it above the instance's ground grid (ShrubGround.Grid). 0 = off (buried tips, no wind clamp: the hazel).")]
    public float tipClearance = 0f;

    [Header("Berries and flowers (off: berryClusterChance 0; bramble plan 2026-12-22 Task 3)")]
    [Tooltip("Share of side-shoot ends (level 1 axis tips) that carry a cluster of berries or flowers (by the shoot's hash). 0 = none: no part records, nothing drawn (the hazel).")]
    [Range(0f, 1f)] public float berryClusterChance = 0f;
    [Tooltip("Deepest grammar level whose axis tips may carry a cluster: 1 = side-shoot ends only (default); 2 also the short fruiting spurs a grammar grows off its side shoots (bramble: side clusters along the laterals). Volume twigs never carry one.")]
    [Range(1, 2)] public int berryMaxLevel = 1;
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
