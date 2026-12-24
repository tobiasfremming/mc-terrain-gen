using System.Collections.Generic;
using UnityEngine;

// What there is to see and set in the Ground Lab. Esc frees the mouse, a click beside the panel takes it back. H hides it.
public sealed class GroundLabPanel : MonoBehaviour
{
    const float kW = 340f; static bool s_hidden;
    GroundLab _lab; Vector2 _scroll; string _said = "", _held; float _at; bool _dragged;
    readonly Dictionary<string, LandSlider> _sliders = new Dictionary<string, LandSlider>();

    void Awake() => _lab = GetComponent<GroundLab>();
    void OnEnable() => GrassLabController.PanelAt += OnPanel;
    void OnDisable() => GrassLabController.PanelAt -= OnPanel;
    static Rect Box => new Rect(10f, 10f, kW, Screen.height - 20f);
    static bool OnPanel(Vector2 p) => !s_hidden && Box.Contains(p);
    static IGroundEdits Edits => GroundEditing.Backend;

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.H)) s_hidden = !s_hidden; if (Input.GetKeyDown(KeyCode.Backspace)) GroundLab.Back(); if (Input.GetKeyDown(KeyCode.N)) Step(1); if (Input.GetKeyDown(KeyCode.B)) Step(-1); if (Input.GetKeyDown(KeyCode.P)) _lab.Plants = !_lab.Plants; if (Input.GetKeyDown(KeyCode.M)) _lab.Map = (LandMap.Kind)(((int)_lab.Map + 1) % 3);
        if (Input.GetKeyDown(KeyCode.L)) { if (_lab.FromAbove) GroundLab.Open(_lab.Ground, _lab.Land); else GroundLab.OpenLand(_lab.Land); }
    }

    // The next ground that has a land; from above, the next land
    void Step(int by)
    {
        if (_lab.FromAbove) { GroundLab.OpenLand(GroundLab.Next(_lab.lands, _lab.Land, by)); return; }
        int i = System.Array.IndexOf(_lab.grounds, _lab.Ground), c = _lab.grounds.Length; for (int s = 1; s <= c; s++) { var g = _lab.grounds[((i + s * by) % c + c) % c]; if (g != null && GroundLab.LandsOf(g).Count > 0) { GroundLab.Open(g); return; } }
    }

    void OnGUI()
    {
        if (_lab == null || _lab.Land == null || _lab.Ground == null) return;       // the scene is about to load again
        if (GroundLab.LookIsBeingBuilt) GUI.Box(new Rect(Screen.width * 0.5f - 230f, 12f, 460f, 44f), "Unity is still building shaders. A land seen for the first time\nis blue and cyan until its own is ready, up to a few minutes.");
        if (s_hidden) { GUI.Label(new Rect(12f, 8f, 200f, 22f), "H: panel"); return; }
        GUILayout.BeginArea(Box, GUI.skin.box); _scroll = GUILayout.BeginScrollView(_scroll);
        GUI.enabled = GroundLab.CanGoBack; if (GUILayout.Button("back to where you were (Backspace)")) GroundLab.Back(); GUI.enabled = true;
        if (_lab.FromAbove) LandPart(); else GroundPart();
        GUILayout.Space(8f); EditPart(); GUILayout.EndScrollView(); GUILayout.EndArea();
    }

    void GroundPart()
    {
        var g = _lab.Ground; GUILayout.Label($"<b>{g.displayName}</b> on {_lab.Land.displayName}", Rich);
        GUILayout.Label(_lab.Spot.share >= 0.6f ? $"{100f * _lab.Spot.share:0} % of the ground round the start is {g.displayName.ToLowerInvariant()}" : $"Only {100f * _lab.Spot.share:0} % of the ground round the start is {g.displayName.ToLowerInvariant()}: this land has little of it");
        GUILayout.BeginHorizontal(); if (GUILayout.Button("< B")) Step(-1); if (GUILayout.Button("another place")) GroundLab.OtherPlace(); if (GUILayout.Button("N >")) Step(1); GUILayout.EndHorizontal();
        Grounds(g);
        GUILayout.Space(6f); Drag(g, "hardness", "hardness"); Own(g, "footprint", "footprints", g.Print); Own(g, "liveWater", "washed away by water", g.Wash); Own(g, "slowErosion", "holds against erosion", g.Resist); Drag(g, "steepest", "steepest it lies");
        GUILayout.Label("For plants (Marching Cubes / Site Maps shows the world with it, once saved):"); Drag(g, "soil.depth.x", "soil depth, usual (m)"); Drag(g, "soil.depth.y", "soil depth, most (m)"); Drag(g, "soil.holds", "holds water"); Drag(g, "soil.rich", "rich soil");
        GUILayout.Label("Water digging here comes later."); Rocks();
        GUILayout.Space(6f); GUILayout.Label("Its lands, from above:"); foreach (var l in GroundLab.LandsOf(g)) if (GUILayout.Button(l.displayName)) GroundLab.OpenLand(l);
        GUILayout.Label("Its lands, on the ground:"); foreach (var l in GroundLab.LandsOf(g)) { GUI.enabled = l != _lab.Land; if (GUILayout.Button(l.displayName)) GroundLab.Open(g, l); GUI.enabled = true; }
    }

    // now: the one you stand on, not to be pressed
    void Grounds(GroundType now)
    {
        for (int i = 0; i < _lab.grounds.Length; i++)
        {
            if (i % 3 == 0) GUILayout.BeginHorizontal(); var o = _lab.grounds[i]; if (o == null) { GUILayout.Label("(missing)", GUILayout.Width(kW / 3f - 14f)); if (i % 3 == 2 || i == _lab.grounds.Length - 1) GUILayout.EndHorizontal(); continue; } bool has = GroundLab.LandsOf(o).Count > 0; GUI.enabled = has && o != now; if (GUILayout.Button(has ? o.displayName : o.displayName + " (no land)", GUILayout.Width(kW / 3f - 14f))) GroundLab.Open(o); GUI.enabled = true;
            if (i % 3 == 2 || i == _lab.grounds.Length - 1) GUILayout.EndHorizontal();
        }
    }

    void LandPart()
    {
        var l = _lab.Land; GUILayout.Label($"<b>{l.displayName}</b> from above. Q up, E down, Shift fast", Rich);
        GUILayout.BeginHorizontal(); if (GUILayout.Button("< B")) Step(-1); if (GUILayout.Button("another place")) GroundLab.OtherPlace(); if (GUILayout.Button("N >")) Step(1); GUILayout.EndHorizontal();
        if (GUILayout.Button($"down to the ground: {_lab.Ground.displayName} (L)")) GroundLab.Open(_lab.Ground, l);
        foreach (var (g, where) in new[] { (l.steep, "steep"), (l.middle, "between"), (l.flat, "level") }) if (g == null) GUILayout.Label(where + ": no ground set"); else if (GUILayout.Button($"{where}: {g.displayName}")) GroundLab.Open(g, l);
        GUILayout.BeginHorizontal(); GUILayout.Label("map (M)", GUILayout.Width(60f)); for (int i = 0; i < 3; i++) { bool on = (int)_lab.Map == i; if (GUILayout.Toggle(on, ((LandMap.Kind)i).ToString().ToLowerInvariant(), GUI.skin.button) && !on) _lab.Map = (LandMap.Kind)i; } GUILayout.EndHorizontal();
        GUILayout.Space(6f); GUILayout.Label("The land is built again when you let go:"); foreach (var k in l.keySettings) Drag(l.Generator, k, LandSlider.Words(k), true); Rocks();
        GUILayout.Space(6f); GUILayout.Label("All grounds:"); Grounds(null);
    }

    void Rocks()
    {
        bool plants = GUILayout.Toggle(_lab.Plants, "plants and grass (P)"); if (plants != _lab.Plants) _lab.Plants = plants;
        if (GroundLab.RockGround(_lab.Land, _lab.FromAbove ? null : _lab.Ground) == null) { GUILayout.Label("No rocks belong here yet."); return; }
        float now = _held == "rocks" ? _at : _lab.Rocks; GUILayout.Label(now < 0.05f ? "rocks: none" : $"rocks: {now:0.0} times as many"); float n = GUILayout.HorizontalSlider(now, 0f, 3f); if (n != now) { _held = "rocks"; _at = n; } if (_held == "rocks" && Up) { _lab.Rocks = _at; _held = null; }
    }

    static bool Up => !Input.GetMouseButton(0);

    // One of the three numbers a ground can have of its own; else it follows from the hardness
    void Own(GroundType g, string field, string label, float now)
    {
        bool own = (float)GroundEditing.Get(g, field) >= 0f, want = GUILayout.Toggle(own, own ? label + ", of its own" : $"{label}: {now:0.00}, from hardness"); if (want != own) Set(g, field, want ? now : -1f, false); if (own) Drag(g, field, label);
    }

    // onRelease: for what takes the terrain to build again
    void Drag(ScriptableObject o, string field, string label, bool onRelease = false)
    {
        string id = o.name + "." + field; if (!_sliders.TryGetValue(id, out var s)) { if (!LandSlider.For(o, field, out s)) { GUILayout.Label("no setting " + field); return; } if (field == "liveWater") s.max = 2f; _sliders[id] = s; }
        float was = LandSlider.Number(GroundEditing.Get(o, field)), now = _held == id ? _at : was; bool changed = Edits != null && Edits.Changed(o, field);
        if (s.kind == LandSlider.Kind.Switch) { bool on = GUILayout.Toggle(was > 0.5f, label); if (on != was > 0.5f) Set(o, field, on, false); return; }
        GUILayout.BeginHorizontal(); GUILayout.Label((changed ? "* " : "") + label + "  " + now.ToString(s.kind == LandSlider.Kind.Whole ? "0" : "0.###")); if (changed && GUILayout.Button("back", GUILayout.Width(44f))) { Edits.ResetValue(o, field); _lab.MapAgain(); } GUILayout.EndHorizontal();
        float n = GUILayout.HorizontalSlider(now, Mathf.Min(s.min, was), Mathf.Max(s.max, was));
        if (n != now) { if (onRelease) _held = id; else { Set(o, field, s.Value(n), _held == id && _dragged); _held = id; _dragged = true; } _at = n; }
        if (_held == id && Up) { if (onRelease) Set(o, field, s.Value(_at), false); _held = null; _dragged = false; }
    }

    void Set(ScriptableObject o, string field, object value, bool sameDrag) { if (Edits == null) { _said = "Changes need the Editor."; return; } Edits.Set(o, field, value, sameDrag); _said = ""; _lab.MapAgain(); }

    void EditPart()
    {
        if (Edits == null) { GUILayout.Label("Changes need the Editor."); return; }
        GUILayout.BeginHorizontal(); GUI.enabled = Edits.CanUndo; if (GUILayout.Button("undo")) { Edits.Undo(); _lab.MapAgain(); } GUI.enabled = Edits.CanRedo; if (GUILayout.Button("redo")) { Edits.Redo(); _lab.MapAgain(); } GUI.enabled = true;
        ScriptableObject o = _lab.FromAbove ? _lab.Land.Generator : (ScriptableObject)_lab.Ground; if (GUILayout.Button("as it was at Play")) { Edits.BackToOpened(o); _lab.MapAgain(); } GUILayout.EndHorizontal();
        GUI.enabled = Edits.Unsaved; if (GUILayout.Button(Edits.Unsaved ? "save *" : "saved")) try { Edits.Save(); _said = "Saved. The version before is in Config/Ground/History~."; } catch (System.Exception e) { _said = "Not saved: " + e.Message; Debug.LogException(e); } GUI.enabled = true;
        if (_said != "") GUILayout.Label(_said); GUILayout.Label("Esc mouse, H panel, Backspace back, N B next, L land or ground, P plants");
    }

    static GUIStyle s_rich; static GUIStyle Rich => s_rich ??= new GUIStyle(GUI.skin.label) { richText = true };
}
