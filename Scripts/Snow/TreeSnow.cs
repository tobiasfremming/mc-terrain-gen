using UnityEngine;

// Snow that lies on the trees, one number for all round the viewer: kg per m2 of crown, seen from above, on a crown that holds as much as falls. What a tree makes of it says PlantSnow; which of its limbs have let go, WoodWorld.
// Shaders: _TreeSnow, the same number at the viewer. Installs itself on Play like SnowSystem.
public sealed class TreeSnow : MonoBehaviour
{
    public static float Hand = -1f;                         // kg/m2 everywhere, -1: SnowSystem's depth by hand, then the weather
    public static float Load { get; private set; }          // at the viewer
    public static float Degrees { get; private set; } = -5f;
    public static float Grip => SnowLoad.Grip(Degrees);     // 0 dry powder .. 1 wet and sticky
    public static float Thaw => Mathf.Clamp01(Degrees / 3f);
    static float s_height, s_perMetre;
    // What Hand says lies there at once, instead of coming or going at 12 kg/m2 a second: for a lab that puts new trees up, which the old snow would break before it is gone.
    public static void Settle() { if (Hand >= 0f) { Load = Mathf.Min(Hand, SnowLoad.Most); Shader.SetGlobalFloat(kSnow, Load); } }
    // Higher up more, as on the ground.
    public static float At(Vector3 world) => Load <= 0f ? 0f : Mathf.Min(SnowLoad.Most, Load * Mathf.Clamp(1f + (world.y - s_height) * s_perMetre, 0f, 2.5f));

    static readonly int kSnow = Shader.PropertyToID("_TreeSnow");
    const float kHigher = 1f / 400f;                        // SnowSystem's
    double _days; float _lay; bool _first = true;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        Hand = -1f; Load = 0f; Degrees = -5f; s_perMetre = 0f; Shader.SetGlobalFloat(kSnow, 0f);
        var go = new GameObject("TreeSnow"); DontDestroyOnLoad(go); go.AddComponent<TreeSnow>();
    }

    void Update()
    {
        var sky = SkySystem.Active; bool weather = sky != null && sky.Running && sky.Get<SkyWeather>() != null; float hand = Hand;
        if (hand < 0f && SnowSystem.Active != null) hand = SnowSystem.HandDepth >= 0f ? SnowSystem.HandDepth : SnowSystem.Active.Settings.byHand;
        var cam = Camera.main; Vector3 at = weather ? sky.Frame.camera : cam != null ? cam.transform.position : Vector3.zero;
        if (weather) Degrees = SkyWeather.TemperatureAt(at);
        s_height = at.y; s_perMetre = MCChunkManager.Instance != null && hand < 0f ? kHigher : 0f;
        if (hand >= 0f) { Load = Mathf.MoveTowards(Load, Mathf.Min(hand, SnowLoad.Most), 12f * Time.deltaTime); if (Load <= 0f && hand <= 0f) Load = 0f; _first = true; }
        else if (!weather || SnowSystem.Active == null) { Load = 0f; _first = true; }
        else
        {
            float lies = SnowSystem.Active.Depth; double days = sky.Frame.days;       // Depth has what the hand lets fall in it too
            if (_first) { Load = Degrees < 1f ? Mathf.Min(0.6f * lies, 0.6f * SnowLoad.Most) : 0f; _first = false; }
            else
            {
                float hours = Mathf.Clamp((float)(days - _days) * 24f, 0f, 48f), speed = 0f; if (WindSystem.Active != null && WindSystem.Active.Sample(at, 10f, out var w)) speed = new Vector2(w.velocity.x, w.velocity.z).magnitude;
                Load = SnowLoad.Next(Load, Mathf.Max(0f, lies - _lay), Degrees, speed, hours); if (Load < 0.01f) Load = 0f;
            }
            _lay = lies; _days = days;
        }
        Shader.SetGlobalFloat(kSnow, Load);
    }
}
