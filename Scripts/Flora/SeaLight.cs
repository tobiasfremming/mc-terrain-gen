using UnityEngine;

// GpuFloraLab's sea as WaterPlant.shader and SeaBed.shader read it: the water levels, and what the water takes of the light
// going down, in GemsWater's own colours (GemsWaterLive.Eye, GemsUnder.hlsl), so that plants, bed and water agree. Looked
// at from the air it takes nothing here: there GemsWater's surface puts the water over what lies under it. It also steps the
// water's movement (SeaSurge) while water plants are in sight. After GemsWater's own LateUpdate.
[DefaultExecutionOrder(10005)]
public class SeaLight : MonoBehaviour
{
    static readonly int ID_Time = Shader.PropertyToID("_SeaTime"), ID_Levels = Shader.PropertyToID("_SeaLevels"), ID_Pond = Shader.PropertyToID("_SeaPond"), ID_Absorb = Shader.PropertyToID("_SeaAbsorb"),
        ID_AbsorbPond = Shader.PropertyToID("_SeaAbsorbPond"), ID_Scatter = Shader.PropertyToID("_SeaScatter"), ID_ScatterPond = Shader.PropertyToID("_SeaScatterPond"), ID_Ground = Shader.PropertyToID("_GemsGround");

    public Camera cam;
    [System.NonSerialized] public GemsWater water;
    [System.NonSerialized] public WaterPlantSystem plants;
    [System.NonSerialized] public WaterPlantSettings settings;
    [System.NonSerialized] public bool drawn = true;       // the plants are switched on

    SeaSurge _surge;
    Material _sea;
    float _time, _prev;

    // What goes of the light per metre (rgb), as GemsWater dims a view under water; going down it counts 0.7 of that (GemsDeepColour).
    public static Vector3 Dim(GemsWater w, bool pond) => (pond ? w.freshDim : new Vector3(2.6f, 0.85f, 0.75f)) * (2.2f / Mathf.Max(0.1f, pond ? w.freshSight : w.sight));
    // 0 looking from the air, 1 from half a metre under water.
    public static float Below(float eyeDepth) => Mathf.SmoothStep(0f, 1f, eyeDepth * 2f);

    void OnEnable() => Publish();
    void OnDisable()
    {
        Shader.SetGlobalVector(ID_Levels, new Vector4(-1000f, -1000f, 0f, 0f));
        foreach (int id in new[] { ID_Absorb, ID_AbsorbPond, ID_Scatter, ID_ScatterPond }) Shader.SetGlobalVector(id, Vector4.zero);
        _surge?.Dispose(); _surge = null; _sea = null;
    }

    void LateUpdate()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        _prev = _time; _time += dt;
        Publish();
        if (settings == null || settings.compute == null || water == null || cam == null) return;
        _surge ??= new SeaSurge(settings.compute, new Vector2(0f, -90f));
        if (plants == null || !drawn || !plants.InSight) { _surge.Rest(settings.movement, dt); return; }
        if (_sea == null)
        {
            // GemsWater keeps its materials to itself; the sea's tiles carry the one with the waves in it
            var tile = water.transform.Find("Sea");
            var r = tile != null ? tile.GetComponentInChildren<MeshRenderer>(true) : null;
            if (r != null) _sea = r.sharedMaterial;
        }
        _surge.Step(settings.movement, _sea, cam.transform.position + Vector3.down * 0.4f, water.waves.windAngle, dt);
        plants.Pose(_surge, _sea);      // the plants in sight, as this step has them: before anything is drawn
        water.FillGround(plants.Material);
        if (_sea != null) plants.Material.SetTexture(ID_Ground, _sea.GetTexture(ID_Ground));
    }

    void Publish()
    {
        Shader.SetGlobalVector(ID_Time, new Vector4(_time, _prev, 0f, 0f));
        Shader.SetGlobalVector(ID_Levels, new Vector4(GpuFloraLayout.SeaLevel, GpuFloraLayout.PondLevel, 1f, 0f));
        Vector2 c = GpuFloraLayout.PondCentre, r = GpuFloraLayout.PondRadii * 1.3f;
        Shader.SetGlobalVector(ID_Pond, new Vector4(c.x, c.y, 1f / r.x, 1f / r.y));
        if (water == null) return;
        float below = Below(water.EyeDepth);
        Shader.SetGlobalVector(ID_Absorb, Dim(water, false) * (0.7f * below));
        Shader.SetGlobalVector(ID_AbsorbPond, Dim(water, true) * (0.7f * below));
        Shader.SetGlobalVector(ID_Scatter, water.waterColour.linear * 1.6f);
        Shader.SetGlobalVector(ID_ScatterPond, water.freshColour.linear * 1.6f);
    }
}
