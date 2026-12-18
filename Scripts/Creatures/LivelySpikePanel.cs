using UnityEngine;

// SPIKE (2026-10-29, LivelySpike): the lab's A/B switches for the "less robotic" layers. Attached automatically to the
// VesperLab object of the scene played (the Wingwalker lab, the Vesper lab) - no scene edit; it shows only when the
// creature's species has the LivelySpike module.
//   L              every layer on / off (instant A/B)
//   Shift+1..6     one layer: 1 timing, 2 swing, 3 pace, 4 head, 5 breath, 6 weight
// (with the M menu closed: its 1..n pick commands). The state is on screen, top right. Static switches: every individual.
public sealed class LivelySpikePanel : MonoBehaviour
{
    static readonly string[] kNames = { "1 timing jitter", "2 swing shape", "3 pace variation", "4 head lead + look", "5 breathing", "6 landing weight" };
    VesperLab lab;
    string text;
    bool dirty = true;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Attach()
    {
        var lab = FindAnyObjectByType<VesperLab>();
        if (lab != null && lab.GetComponent<LivelySpikePanel>() == null) lab.gameObject.AddComponent<LivelySpikePanel>();
    }

    void Awake() => lab = GetComponent<VesperLab>();

    void Update()
    {
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        if (Input.GetKeyDown(KeyCode.L)) { LivelyRuntime.Master = !LivelyRuntime.Master; dirty = true; }
        if (shift)
            for (int i = 0; i < LivelyRuntime.FeatureCount; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) { LivelyRuntime.Enabled[i] = !LivelyRuntime.Enabled[i]; dirty = true; }
    }

    static readonly Rect kRect = new Rect(0f, 10f, 230f, 172f);

    void OnGUI()
    {
        if (lab == null || lab.Sim == null || lab.Sim.Lively == null) return;
        if (dirty)
        {
            // rebuilt only when a switch changes (no strings per frame)
            var sb = new System.Text.StringBuilder(256);
            sb.Append("SPIKE lively: ").Append(LivelyRuntime.Master ? "ON" : "OFF").Append("  (L)\n");
            for (int i = 0; i < LivelyRuntime.FeatureCount; i++)
                sb.Append(LivelyRuntime.Enabled[i] ? (LivelyRuntime.Master ? "[x] " : "[-] ") : "[ ] ").Append(kNames[i]).Append('\n');
            sb.Append("Shift+1..6 toggles one");
            text = sb.ToString();
            dirty = false;
        }
        Rect r = kRect;
        r.x = Screen.width - r.width - 10f;
        GUI.Box(r, GUIContent.none);
        r.x += 8f; r.y += 6f; r.width -= 16f; r.height -= 12f;
        GUI.Label(r, text);
        // clickable too, when the cursor is free (M menu open)
        Rect b = new Rect(Screen.width - 70f, 14f, 56f, 20f);
        if (GUI.Button(b, LivelyRuntime.Master ? "all off" : "all on")) { LivelyRuntime.Master = !LivelyRuntime.Master; dirty = true; }
    }
}
