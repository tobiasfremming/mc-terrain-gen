#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;

// The depth of the snow by hand, in the labs with a sky. It holds for this Play only and goes before the weather.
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

    void Start() => _lab = FindFirstObjectByType<GrassLabController>() != null;
    void OnEnable() => GrassLabController.PanelAt += OnPanel;
    void OnDisable() => GrassLabController.PanelAt -= OnPanel;

    static Rect Box => new Rect(Screen.width - 380f, Screen.height - 214f, 370f, 60f);       // over the grass softness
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
    }
}
#endif
