#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;

// The depth of the snow and its glitter by hand, in the labs with a sky. It holds for this Play only and goes before the weather.
public sealed class SnowLabPanel : MonoBehaviour
{
    bool _lab;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (FindFirstObjectByType<SnowLabPanel>() != null) return;
        var go = new GameObject("Snow Lab Panel"); DontDestroyOnLoad(go);
        go.AddComponent<SnowLabPanel>();
    }

    string _drift = "";
    void Start() => _lab = FindFirstObjectByType<GrassLabController>() != null;
    void OnEnable() => GrassLabController.PanelAt += OnPanel;
    void OnDisable() => GrassLabController.PanelAt -= OnPanel;

    static Rect Box => new Rect(Screen.width - 380f, Screen.height - 266f, 370f, 112f);       // over the grass softness
    bool Shown => _lab && Screen.width >= 1300 && SnowSystem.Active != null && SkySystem.Active != null;
    bool OnPanel(Vector2 p) => Shown && Box.Contains(p);

    void OnGUI()
    {
        if (!Shown) return;
        GUI.depth = -10;
        var b = Box; var snow = SnowSystem.Active; float hand = SnowSystem.HandDepth;
        GUI.Box(b, GUIContent.none);
        GUI.Label(new Rect(b.x + 8f, b.y + 5f, 200f, 22f), hand < 0f ? "snow as the weather has it" : "snow by hand");
        if (hand >= 0f && GUI.Button(new Rect(b.x + 268f, b.y + 5f, 94f, 22f), "weather")) SnowSystem.HandDepth = -1f;
        GUI.Label(new Rect(b.x + 8f, b.y + 31f, 90f, 22f), "depth");
        float now = hand < 0f ? snow.Depth : hand, n = GUI.HorizontalSlider(new Rect(b.x + 100f, b.y + 37f, 190f, 18f), now, 0f, 60f);
        GUI.Label(new Rect(b.x + 298f, b.y + 31f, 70f, 22f), now.ToString("0.0") + " cm");
        if (Mathf.Abs(n - now) > 1e-4f) SnowSystem.HandDepth = n;
        // what looks right goes into Snow.asset, "glitter"
        GUI.Label(new Rect(b.x + 8f, b.y + 57f, 90f, 22f), "glitter");
        now = snow.Glitter; n = GUI.HorizontalSlider(new Rect(b.x + 100f, b.y + 63f, 190f, 18f), now, 0f, 4f);
        GUI.Label(new Rect(b.x + 298f, b.y + 57f, 70f, 22f), now.ToString("0.00"));
        if (Mathf.Abs(n - now) > 1e-4f) SnowSystem.HandGlitter = n;
        GUI.Label(new Rect(b.x + 8f, b.y + 83f, 90f, 22f), "sand about");
        hand = SnowSystem.HandSand; now = hand < 0f ? snow.Sand : hand; n = GUI.HorizontalSlider(new Rect(b.x + 100f, b.y + 89f, 130f, 18f), now, 0f, 40f);
        GUI.Label(new Rect(b.x + 236f, b.y + 83f, 60f, 22f), now.ToString("0.0") + " cm");
        if (Mathf.Abs(n - now) > 1e-4f) SnowSystem.HandSand = n;
        if (hand >= 0f && GUI.Button(new Rect(b.x + 298f, b.y + 83f, 64f, 22f), "storm")) SnowSystem.HandSand = -1f;
        if (snow.Sand <= 0f && snow.Heaped <= 0f) return;
        // the deepest drift of a storm round here
        if (GUI.Button(new Rect(b.x + 8f, b.y - 26f, 90f, 22f), "find drift")) snow.FindDrift((p, d, way) => _drift = d <= 0f ? "none" : $"{100f * d:0} cm at x {p.x:0.0}, z {p.z:0.0}, wind to {Mathf.Repeat(Mathf.Atan2(way.x, way.y) * Mathf.Rad2Deg, 360f):0} deg");
        GUI.Label(new Rect(b.x + 104f, b.y - 26f, 262f, 22f), _drift);
    }
}
#endif
