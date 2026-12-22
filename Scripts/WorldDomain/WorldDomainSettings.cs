// World Domain settings: every tunable of the ported Shadertoy "worlddomain" (Shaders/Compute/WorldDomain).
// Defaults are the Shadertoy constants, so a fresh asset reproduces the Shadertoy map at the same resolution.
// Channel meanings: Scripts/WorldDomain/WORLD_DOMAIN.md. Preview: Marching Cubes / World Domain.
using UnityEngine;

[CreateAssetMenu(fileName = "WorldDomain", menuName = "Marching Cubes/World Domain Settings")]
public class WorldDomainSettings : ScriptableObject
{
    [Tooltip("Shaders/Compute/WorldDomain/WorldDomain.compute")]
    public ComputeShader compute;

    [Header("Map")]
    [Tooltip("Simulation resolution (Shadertoy iResolution). The map's noise extent is worldScale * aspect by worldScale, " +
             "so the aspect ratio changes the world; a different resolution at the same aspect only changes detail.")]
    public Vector2Int resolution = new Vector2Int(800, 450);
    [Tooltip("Frames simulated, frame 0 included. Climate and hydrology are feedback loops that settle over frames; " +
             "rivers need roughly as many frames as the longest drainage path has hydrology cells.")]
    [Min(1)] public int frames = 1000;
    [Tooltip("Map pixels per hydrology cell (HYDRO_CELL_SIZE).")]
    [Range(1, 16)] public int hydroCellSize = 4;
    [Tooltip("SEA_LEVEL: heights below are ocean.")]
    [Range(0f, 1f)] public float seaLevel = 0.67f;
    [Tooltip("WORLD_SCALE: noise units across the map height (bigger = more, smaller continents).")]
    [Min(0.01f)] public float worldScale = 1.75f;
    [Tooltip("Shift of the terrain and volcanism noise (Shadertoy's mouse offset; -0.1,-0.1 = mouse never clicked). " +
             "The climate variation noise does not move with it (as in the Shadertoy). Use it as the world seed.")]
    public Vector2 terrainOffset = new Vector2(-0.1f, -0.1f);

    [Header("Volcanism (Buffer A)")]
    public float volcanicRegionScale = 1.8f;
    [Range(0f, 1.5f)] public float volcanicRegionMin = 0.55f;
    [Range(0f, 1.5f)] public float volcanicRegionMax = 0.88f;

    [Header("Terrain analysis (Buffer B)")]
    public float slopeRadius = 0.012f;
    public float reliefRadius = 0.08f;
    public float maxCoastDistance = 0.35f;
    public float pressureRadius = 0.20f;

    [Header("Wind (Buffer C)")]
    public float gradientRadius = 0.04f;
    public float coriolisStrength = 2.0f;
    public float pressureForce = 0.4f;

    [Header("Moisture (Buffer D)")]
    public float transportStep = 0.065f;
    [Range(0f, 1f)] public float transportBlend = 0.72f;
    public float upliftStrength = 0.16f;
    public float rainVisualScale = 15f;

    [Header("Hydrology (Buffer C)")]
    [Tooltip("HYDRO_EPS: tiny gradient across filled lakes so water finds the overflow.")]
    public float hydroEps = 0.00002f;
    [Tooltip("MAJOR_RIVER_FLOW: flow drawn as a river (view 16, 17).")]
    public float majorRiverFlow = 0.00018f;
    [Tooltip("LAKE_MIN_DEPTH: filled depth drawn as a lake.")]
    public float lakeMinDepth = 0.012f;
    [Tooltip("DEPOSIT_THRESHOLD: deposition drawn yellow.")]
    public float depositThreshold = 0.00002f;

    public Vector2Int ClampedResolution => new Vector2Int(Mathf.Max(16, resolution.x), Mathf.Max(16, resolution.y));
    public Vector2Int HydroSize
    {
        get
        {
            var r = ClampedResolution;
            int c = Mathf.Max(1, hydroCellSize);
            return new Vector2Int(Mathf.Max(1, r.x / c), Mathf.Max(1, r.y / c));
        }
    }
}
