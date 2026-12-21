using UnityEngine;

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
    [Tooltip("Random static lean per blade, in blade heights. 0 = all blades stand straight before the wind touches them.")]
    [Range(0f, 1f)] public float lean = 0.25f;
    [Tooltip("0 = blades stand along the terrain normal, 1 = along gravity. Real grass grows toward the light, so mostly up.")]
    [Range(0f, 1f)] public float upBlend = 0.6f;

    [Header("Clumps (Voronoi, world space)")]
    [Tooltip("Metres. Size of a Voronoi clump cell: the blades in one clump share height, facing, bend and colour.")]
    public float clumpCellSize = 1.8f;
    [Tooltip("How far each blade turns toward its clump's facing. 0 = random facings, 1 = the whole clump faces one way.")]
    [Range(0f, 1f)] public float clumpFacingStrength = 0.6f;
    [Tooltip("How far roots are pulled toward the clump centre (fraction of the distance, scaled by a per-blade hash).")]
    [Range(0f, 1f)] public float clumpPull = 0.25f;
    [Tooltip("Clump height scale range: 1 +- this.")]
    [Range(0f, 0.9f)] public float clumpHeightVariation = 0.45f;

    [Header("Grass map")]
    [Tooltip("Tileable, linear: R = height scale (0..1 -> 0.6..1.4), G = dryness (tips toward yellow), B = reserved type mask. None = neutral. TODO(world-domain): World Domain / biome maps replace it.")]
    public Texture2D grassMap;
    [Tooltip("Metres per repeat of the grass map.")]
    public float grassMapTile = 40f;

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
    [Tooltip("Blades within this radius of the viewer bend away from it (the WindField's trample radius). 0 = off.")]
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
    public bool castShadows = false;
    public bool receiveShadows = true;
    [Tooltip("GrassLab's ground when its own groundMaterial is empty: soil near, the grass colour painted in far away (GrassLabGround.shader). TODO(sandterrain): the real terrain shader gets GrassFarColor later.")]
    public Material groundMaterial;

    // Bumped by every inspector edit (OnValidate). Height, width, facing and tilt are baked into the blades when they
    // are scattered, so owners that keep blades (GrassLab) rescatter when this changes. Not saved.
    [System.NonSerialized] public int version;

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
        slotCapacity = Mathf.Clamp(slotCapacity, 64, 1 << 18);
        maxSlots = Mathf.Clamp(maxSlots, 1, 2048);
        maxVisiblePerLod = Mathf.Clamp(maxVisiblePerLod, 1024, 1 << 22);
        scattersPerFrame = Mathf.Max(1, scattersPerFrame);
        clumpCellSize = Mathf.Max(0.05f, clumpCellSize);
        grassMapTile = Mathf.Max(0.01f, grassMapTile);
        if (levelDensity == null || levelDensity.Length == 0) levelDensity = new[] { 1f };
        version++;
    }
}
