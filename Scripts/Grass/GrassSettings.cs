using UnityEngine;

// One grass sub-type (look pass 1 Task 2, Ghost of Tsushima). CSScatter picks a type per blade from the type map
// (GrassSettings.typeMap) and stores its index in the record's type byte. Everything scales the shared settings.
// TODO(flora): flowers, wheat and pampas come later and reuse the type id.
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
    [Tooltip("Metres. Within highLodDistance, blades shorter than this draw as two 3-segment blades (the second re-hashed, offset 6 cm) instead of one 7-segment blade.")]
    public float shortBladeHeight = 0.3f;
    [Tooltip("Anti-aliasing: a blade is never drawn narrower than this many pixels. Blades farther out widen and the cull keeps the same fraction of them, so the covered ground stays the same (fewer, wider blades) instead of sub-pixel blades sparkling as the camera moves. 0 = off.")]
    [Range(0f, 3f)] public float minBladePixels = 1f;
    [Tooltip("The most a blade widens for minBladePixels (beyond that distance blades thin below it again).")]
    [Range(1f, 8f)] public float maxPixelWiden = 4f;

    [Header("Occlusion")]
    [Tooltip("Hi-Z occlusion in CSCull (Ghost of Tsushima): blades wholly behind last frame's depth are skipped before LOD binning. Needs GrassHiZFeature on the camera's URP renderer (PC_Renderer); without it, or on the first frame, nothing is occlusion-culled.")]
    public bool occlusionCulling = true;
    [Tooltip("Metres. A blade's nearest point must be this far behind the occluder's farthest depth to be culled. Covers last frame's depth holding grass that sways (grass occluding grass) and other small motion.")]
    public float occlusionDepthMargin = 1f;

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

    [Tooltip("GrassLab's ground when its own groundMaterial is empty: soil near, the grass colour painted in far away (GrassLabGround.shader). TODO(sandterrain): the real terrain shader gets GrassFarColor later.")]
    public Material groundMaterial;

    [Header("Layer (grass ground pass Task 2: the thatch)")]
    [Tooltip("A second, short layer drawn under this one (GoT layers short grass under tall), from its own settings asset (Config/GrassThatchSettings.asset). GrassLab draws it (T toggles). Only read on the main layer: a layer's own underLayer is ignored.")]
    public GrassSettings underLayer;
    [Tooltip("Multiplied on the biome's blade colours (sRGB, as the colours are authored). White = the biome colours. The thatch: darker, drier, browner.")]
    public Color layerTint = Color.white;
    [Tooltip("The wind's effect on this layer's blades (lean push and trample, bob, flutter) x this. The WindField is shared, so both layers sway with the same wind; short thatch sways less.")]
    [Range(0f, 2f)] public float layerWindScale = 1f;
    [Tooltip("This layer's specular x this (on top of the Grass material's _Specular, which both layers share).")]
    [Range(0f, 2f)] public float layerSpecScale = 1f;
    [Tooltip("0 for the main layer (keep it 0: the lab ground follows the main layer's unshifted clumps). Another layer uses its own number, so its blades and clumps do not mirror the main ones: the per-triangle seed salt changes and the clump lookup shifts by this x (131.7, 97.3, 71.9) m.")]
    [Range(0, 16)] public int layerSeed = 0;
    [Tooltip("More of this layer where the layer it sits under is bald: density x lerp(1, 1 + this, 1 - that layer's GrassGroundCoverage) (GrassSystem.coverageSource). 0 = off; the main layer leaves it 0.")]
    [Range(0f, 2f)] public float baldDensityBoost = 0f;

    // Bumped by every inspector edit (OnValidate). Height, width, facing and tilt are baked into the blades when they
    // are scattered, so owners that keep blades (GrassLab) rescatter when this changes. Not saved.
    [System.NonSerialized] public int version;

    public const int MaxTypes = 8;   // = GRASS_MAX_TYPES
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
        version++;
    }
}
