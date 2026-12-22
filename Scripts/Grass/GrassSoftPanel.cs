#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;

// The grass softness by hand, in every scene (it installs itself on Play):
//   Z  on / off, to compare      Shift+Z  the sliders on / off (they start shown in the labs when the view is wide enough, hidden elsewhere)
// The sliders hold for this Play only; "keep" writes them to the renderer feature, for every scene.
public sealed class GrassSoftPanel : MonoBehaviour
{
    bool _show;
    float _noteUntil;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (FindFirstObjectByType<GrassSoftPanel>() != null) return;
        var go = new GameObject("Grass Soft Panel");
        DontDestroyOnLoad(go);
        go.AddComponent<GrassSoftPanel>();
    }

    void Start() => _show = FindFirstObjectByType<GrassLabController>() != null && Screen.width >= 1300;     // in a small view it would lie on SkyLab's weather
    void OnEnable() => GrassLabController.PanelAt += OnPanel;
    void OnDisable() => GrassLabController.PanelAt -= OnPanel;

    static Rect Box => new Rect(Screen.width - 380f, Screen.height - 148f, 370f, 138f);
    bool OnPanel(Vector2 p) => _show && GrassSoftFeature.GrassDrawn && Box.Contains(p);

    void Update()
    {
        if (!Input.GetKeyDown(KeyCode.Z)) return;
        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) { _show = !_show; return; }
        var s = GrassSoftFeature.Current;
        s.on = !s.on;
        GrassSoftFeature.Live = s;
        _noteUntil = Time.unscaledTime + 1.5f;
    }

    static bool Slider(float x, float y, string name, ref float v, float max, string shown)
    {
        GUI.Label(new Rect(x + 8f, y, 90f, 22f), name);
        float n = GUI.HorizontalSlider(new Rect(x + 100f, y + 6f, 190f, 18f), v, 0f, max);
        GUI.Label(new Rect(x + 298f, y, 70f, 22f), shown);
        if (n == v) return false;
        v = n; return true;
    }

    void OnGUI()
    {
        if (GrassSoftFeature.Instance == null) return;
        GUI.depth = -10;
        var s = GrassSoftFeature.Current;
        if (!_show || !GrassSoftFeature.GrassDrawn)
        {
            if (Time.unscaledTime < _noteUntil) GUI.Label(new Rect(Screen.width - 180f, Screen.height - 32f, 170f, 22f), s.on ? "soft grass on" : "soft grass off");
            return;
        }
        var b = Box;
        GUI.Box(b, GUIContent.none);
        bool on = GUI.Toggle(new Rect(b.x + 8f, b.y + 5f, 250f, 22f), s.on, " soft grass   (Z; Shift+Z hides this)");
        bool changed = on != s.on; s.on = on;
        changed |= Slider(b.x, b.y + 30f, "strength", ref s.strength, 1f, s.strength.ToString("0.00"));
        changed |= Slider(b.x, b.y + 56f, "shutter", ref s.shutter, 0.125f, (s.shutter * 1000f).ToString("0") + " ms");
        changed |= Slider(b.x, b.y + 82f, "longest", ref s.longest, 20f, s.longest.ToString("0.0") + " px");
        changed |= Slider(b.x, b.y + 108f, "soft edges", ref s.edge, 3f, s.edge.ToString("0.0") + " px");
        if (changed) GrassSoftFeature.Live = s;
#if UNITY_EDITOR
        if (GrassSoftFeature.Live != null && GUI.Button(new Rect(b.x + 296f, b.y + 5f, 66f, 22f), "keep"))
        {
            GrassSoftFeature.Instance.settings = s;
            UnityEditor.EditorUtility.SetDirty(GrassSoftFeature.Instance);
            GrassSoftFeature.Live = null;
        }
#endif
    }
}
#endif
