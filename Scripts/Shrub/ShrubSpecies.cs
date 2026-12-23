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
    [Tooltip("Smooth centreline (GPU trees plan 2026-12-23, Task 3d): every curved axis (thicker than straightBelowRadius) gets extra rings where its centreline bends, so the swept Hermite through the nodes never shows a polyline corner at a joint (each ring-to-ring turn <= ~6 deg at LOD0, ~10 / ~15 deg at LOD1 / LOD2; up to 2 x maxRingsPerSegment rings a segment). Off = the old ring spacing. On for every tree species. The tube path (ShrubSystem _SHRUB_TUBE) keeps its own ring count on the same curve.")]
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
    [Tooltip("Wind bias (Task 3d; windswept): every grammar lateral (levels 1 and 2) turns about its attach node toward the downwind side - its heading by this x the angle to downwind, its elevation lowered by half of this - more on higher branches (0.55 at the base .. 1 at the top) and again for the level-2 branches on them (outer wood turns most). Rigid: lengths, joint radii, leaf volumes ride along. 0 = off.")]
    [Range(0f, 1f)] public float windBias = 0f;
    [Tooltip("Downwind direction for windBias, degrees from +X toward +Z in the plant's object space (0 = +X = the unjittered trunkLeanDeg direction). An instance turned by yaw needs this minus its yaw.")]
    public float windDirDeg = 0f;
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

    static readonly int kCoreFade = Shader.PropertyToID("_ShrubCoreFade"), kCoreLook = Shader.PropertyToID("_ShrubCoreLook");

    // Shrub.shader _SHRUB_CORE (shrub shell-core plan 2026-12-22): the takeover band + far radius, the interior look.
    public static void SetCore(MaterialPropertyBlock m, ShrubSpecies sp)
    {
        if (sp == null || sp.build == null) return;
        var b = sp.build;
        m.SetVector(kCoreFade, new Vector4(b.coreTakeover.x, Mathf.Max(b.coreTakeover.y, b.coreTakeover.x + 0.01f), Mathf.Clamp(b.coreFarScale, 0.05f, 1.5f), 0f));
        m.SetVector(kCoreLook, new Vector4(Mathf.Clamp01(b.coreDarken), Mathf.Clamp01(b.coreAo), Mathf.Clamp01(b.coreEdge), Mathf.Max(0.5f, b.coreNoiseCells)));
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
