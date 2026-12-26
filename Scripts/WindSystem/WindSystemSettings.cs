using UnityEngine;

// The layered wind's asset (Config/WindSystem/WindSystem.asset): tunables, the World Domain map it blows over, and the game terrain on top.
// See WIND_SYSTEM.md. Window: Marching Cubes / Wind Maps.
[CreateAssetMenu(fileName = "WindSystem", menuName = "Marching Cubes/Wind System Settings")]
public class WindSystemSettings : ScriptableObject
{
    public WorldDomainSettings worldDomain;
    [Tooltip("The settled World Domain map (WindMapBaker writes it; derived, not in git). Missing or out of date: generated at Play, which takes a few seconds.")]
    public TextAsset mapData;
    [Tooltip("The game's terrain added on top of the World Domain elevation. Empty: World Domain alone.")]
    public DensityField detailTerrain;
    [Tooltip("Height of detailTerrain, x. The mountains at full height are too steep for grass almost everywhere (it is gone at 45 degrees). A scene with its own terrain world is never scaled.")]
    [Range(0.05f, 1f)] public float detailScale = 0.4f;
    [Header("Grass")]
    [Tooltip("m/s. The wind the grass look (WindSettings) is tuned for: the real wind is squeezed toward it before the grass gets it. The maps and Sample() keep the real wind.")]
    [Min(0.1f)] public float grassSpeed = 4f;
    [Tooltip("1: the grass gets the real wind (calm days only jitter, storms lie flat). 0: always grassSpeed. 0.5: 1.4 m/s feels like 2.4, 9 like 6.")]
    [Range(0f, 1f)] public float grassResponse = 0.5f;
    [Tooltip("The same for wind below grassSpeed, so calm days are calm: at 0.8, 1.4 m/s feels like 1.7. At grassResponse's value: 2.4, as before.")]
    [Range(0f, 1f)] public float grassCalm = 0.8f;
    [Tooltip("Where the scene's origin is, as a share of the map (0..1 east, 0..1 north), so it stays put when the map size changes. (0, 0): a hilly place is picked. Click the map in the Wind Maps window to set it.")]
    public Vector2 position;
    public WindParams wind = new WindParams();

    // Bumped by inspector edits; WindSystem rebuilds its model when it changes.
    [System.NonSerialized] public int version;
    void OnValidate() => version++;

    // Main thread. Null with a reason when there is no World Domain to use.
    public WindMapData LoadMap(out string problem)
    {
        problem = null;
        if (worldDomain == null) { problem = "WindSystemSettings has no World Domain settings."; return null; }
        if (mapData != null)
        {
            var saved = WindMapData.FromBytes(mapData.bytes);
            if (saved != null && saved.settingsHash == WindMapData.HashOf(worldDomain)) return saved;
        }
        if (worldDomain.compute == null || !SystemInfo.supportsComputeShaders) { problem = "World Domain cannot be generated here (no compute shader) and there is no saved map."; return null; }
        Debug.Log("Wind: the saved World Domain map is missing or out of date, simulating it now (a few seconds). Opening Marching Cubes / Wind Maps saves it.");
        var maps = WorldDomainSimulator.Generate(worldDomain);
        if (maps == null) { problem = "World Domain could not be generated."; return null; }
        return WindMapData.FromMaps(maps, worldDomain);
    }
}
