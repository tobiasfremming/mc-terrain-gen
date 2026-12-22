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
}
