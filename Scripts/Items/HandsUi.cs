using UnityEngine;

// A strip with the bag, one line for the thing looked at and one for what to press. Away when nothing is carried or looked at.
[RequireComponent(typeof(Hands))]
public sealed class HandsUi : MonoBehaviour
{
    Hands _hands; GUIStyle _mid, _slot; readonly string[] _text = new string[Bag.Slots]; string _load = ""; int _version = -1;
    static readonly GUIContent s_c = new GUIContent();
    // A dark soft patch behind words: they are read over flames too.
    GUIStyle _patch; Texture2D _soft; readonly string[] _was = new string[4]; readonly float[] _wide = new float[4];
    void OnDestroy() { if (_soft != null) Destroy(_soft); }
    void Patch()
    {
        const int n = 32; _soft = new Texture2D(n, n, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp }; var c = new Color32[n * n];
        for (int i = 0; i < c.Length; i++) { float x = Mathf.Max(0f, Mathf.Abs(i % n - 15.5f) - 4f) / 11f, y = Mathf.Max(0f, Mathf.Abs(i / n - 15.5f) - 4f) / 11f; c[i] = new Color32(255, 255, 255, (byte)(255f * Mathf.SmoothStep(1f, 0f, Mathf.Sqrt(x * x + y * y)))); }
        _soft.SetPixels32(c); _soft.Apply(false, true); _patch = new GUIStyle { border = new RectOffset(12, 12, 12, 12) }; _patch.normal.background = _soft;
    }
    // k: whose width is remembered. Middle at x.
    void Words(int k, float x, float y, string s, GUIStyle g, float a)
    {
        if (string.IsNullOrEmpty(s) || a <= 0f) return; if (!ReferenceEquals(_was[k], s)) { _was[k] = s; s_c.text = s; _wide[k] = g.CalcSize(s_c).x; } float w = _wide[k];
        GUI.color = new Color(0f, 0f, 0f, 0.72f * a); _patch.Draw(new Rect(x - 0.5f * w - 16f, y - 5f, w + 32f, 32f), GUIContent.none, false, false, false, false); Line(new Rect(x - 0.5f * w - 4f, y, w + 8f, 22f), s, g, a);
    }
    // The widest free piece of the bottom of the screen between the labs' panels, the middle one if there are several as good.
    float _left, _right, _askAt = -9f; int _for;
    void Room(float top, float bottom)
    {
        if (Time.unscaledTime < _askAt && _for == Screen.width * 8192 + Screen.height) return; _askAt = Time.unscaledTime + 1f; _for = Screen.width * 8192 + Screen.height; float from = 0f, best = -1f, all = Screen.width;
        for (float x = 0f; x <= all + 8f; x += 8f)
        {
            bool taken = x >= all || GrassLabController.OnPanel(new Vector2(x, top)) || GrassLabController.OnPanel(new Vector2(x, bottom)); if (!taken) continue;
            float wide = Mathf.Min(x - from, 560f) - 0.01f * Mathf.Abs(0.5f * (x + from) - 0.5f * all); if (x > from && wide > best) { best = wide; _left = from; _right = Mathf.Min(x, all); } from = x + 8f;
        }
    }
    void Awake() { _hands = GetComponent<Hands>(); useGUILayout = false; }

    static void Line(Rect r, string s, GUIStyle g, float a)
    {
        if (string.IsNullOrEmpty(s)) return; GUI.color = new Color(0f, 0f, 0f, 0.7f * a); s_c.text = s; GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), s_c, g); GUI.color = new Color(1f, 1f, 1f, a); GUI.Label(r, s_c, g); GUI.color = Color.white;
    }
    void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || !_hands.Busy && Time.time > _hands.MessageUntil) return;
        if (_soft == null) Patch(); _mid ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 14 }; _slot ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 11, wordWrap = true };
        float x = 0.5f * Screen.width, y = 0.5f * Screen.height; var bag = _hands.bag;
        if (_hands.Label.Length > 0 || bag.InHand != null) { GUI.color = new Color(1f, 1f, 1f, 0.6f); GUI.DrawTexture(new Rect(x - 1.5f, y - 1.5f, 3f, 3f), Texture2D.whiteTexture); GUI.color = Color.white; }
        // what one looks at stands under the point; what to press and what happens stand over the bag, out of the way of flames
        const float h = 40f; float top = Screen.height - h - 14f; Room(top - 60f, top + h); float text = _right - _left > 320f ? Mathf.Clamp(x, _left + 160f, _right - 160f) : 0.5f * (_left + _right);
        Words(0, x, y + 22f, _hands.Label, _mid, 0.95f); Words(1, text, top - 52f, _hands.Hint, _mid, 0.95f); if (Time.time < _hands.MessageUntil) Words(2, text, top - 82f, _hands.Message, _mid, Mathf.Clamp01(2f * (_hands.MessageUntil - Time.time)));
        if (_hands.Drawn > 0f) { GUI.color = new Color(1f, 0.8f, 0.5f, 0.8f); GUI.DrawTexture(new Rect(x - 30f, y + 14f, 60f * _hands.Drawn, 3f), Texture2D.whiteTexture); GUI.color = Color.white; }

        float show = bag.InHand != null ? 1f : Mathf.Clamp01(5f - (Time.time - _hands.Shown)); if (bag.Empty || show <= 0f) return;
        if (_version != bag.Version) { _version = bag.Version; for (int i = 0; i < Bag.Slots; i++) { var t = bag.Top(i); _text[i] = t == null ? "" : bag.Count(i) > 1 ? t.name + " x" + bag.Count(i) : t.name; } _load = bag.Arms != null ? $"in your arms: {bag.Arms.name}, {bag.Arms.Mass:0} kg" : $"{bag.Mass:0.#} of {bag.limit:0} kg"; }
        float w = Mathf.Clamp((_right - _left - 12f) / Bag.Slots - 4f, 34f, 62f), strip = Bag.Slots * (w + 4f), left = Mathf.Clamp(x - 0.5f * strip, _left + 6f, Mathf.Max(_left + 6f, _right - 6f - strip));
        for (int i = 0; i < Bag.Slots; i++)
        {
            bool on = i == bag.Selected && bag.Arms == null; var r = new Rect(left + i * (w + 4f), top, w, h); GUI.color = new Color(0f, 0f, 0f, (on ? 0.6f : 0.35f) * show); GUI.DrawTexture(r, Texture2D.whiteTexture);
            if (on) { GUI.color = new Color(1f, 0.85f, 0.6f, 0.9f * show); GUI.DrawTexture(new Rect(r.x, r.yMax - 2f, w, 2f), Texture2D.whiteTexture); } Line(r, _text[i], _slot, (bag.Arms != null ? 0.4f : 1f) * show);
        }
        GUI.color = Color.white; Words(3, left + 0.5f * strip, top - 23f, _load, _slot, 0.9f * show);
    }
}
