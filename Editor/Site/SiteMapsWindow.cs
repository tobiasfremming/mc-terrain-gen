using System;
using System.IO;
using UnityEditor;
using UnityEngine;

// Marching Cubes / Site Maps: what every place of the saved world is like for plants. Click the world for a closer look; point at a place for its numbers.
public sealed class SiteMapsWindow : EditorWindow
{
    public const string kFolder = "Assets/TerrainGen/Config/Site", kAsset = kFolder + "/Site.asset"; const string kWorld = "Assets/TerrainGen/Config/WorldLab/", kOwnWind = kWorld + "WorldLabWind.asset"; const float kSide = 330f; const int kWide = 640, kNear = 400;

    [SerializeField] SiteMapView.Layer _layer; [SerializeField] bool _near, _numbers, _needs; [SerializeField] int _plant = -1;    // -1 a site layer, 0 the leading tree, from 1 a plant
    PlantNeeds[] _plants = new PlantNeeds[0]; SerializedObject _plantSo;
    [SerializeField] Vector2 _at; [SerializeField] float _km = 6f;
    SiteSettings _settings; SerializedObject _so; WorldData _data; SiteWater _water; WindModel _broad, _fine; SiteMapJob _job, _shown, _whole; Texture2D _tex; Color32[] _pix; string _problem; double _again = double.MaxValue; Vector2 _scroll; int _over = -1;

    [MenuItem("Marching Cubes/Site Maps")] static void Open() { var w = GetWindow<SiteMapsWindow>("Site Maps"); w.minSize = new Vector2(1000f, 460f); w.Show(); }

    void OnEnable() { wantsMouseMove = true; EditorApplication.delayCall += () => { if (this == null) return; var woody = PlantNeedsBuilder.Ensure(); var low = PlantNeedsBuilder.All(PlantNeedsBuilder.kGrasses); _plants = new PlantNeeds[woody.Length + low.Length]; woody.CopyTo(_plants, 0); low.CopyTo(_plants, woody.Length); Paint(); Repaint(); }; EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += StopNow; Undo.undoRedoPerformed += Undone; Again(); }
    void OnDisable() { EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= StopNow; Undo.undoRedoPerformed -= Undone; StopNow(); if (_tex != null) DestroyImmediate(_tex); }
    void StopNow() { _job?.Stop(); _job = null; }
    void Again() => _again = EditorApplication.timeSinceStartup;
    void Undone() { Paint(); Later(); }
    void Later() { _whole = null; _again = EditorApplication.timeSinceStartup + 0.6; }

    // The file, made with the grounds of Config/Ground when it is not there. What is there is the user's
    public static SiteSettings Ensure()
    {
        var s = AssetDatabase.LoadAssetAtPath<SiteSettings>(kAsset); if (s != null || File.Exists(kAsset)) return s; if (!AssetDatabase.IsValidFolder(kFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "Site");
        s = CreateInstance<SiteSettings>(); for (int i = 0; i < GroundMix.Count; i++) s.grounds[i] = GroundAssetBuilder.LoadGround(((SiteGround)i).ToString()); AssetDatabase.CreateAsset(s, kAsset); AssetDatabase.SaveAssetIfDirty(s); return s;
    }

    bool Load()
    {
        if (_raw != null) return true;
        foreach (var f in new[] { "World.bytes", "Water.bytes", "Weather.bytes" }) if (!File.Exists(kWorld + f)) { _problem = "There is no " + kWorld + f + ". Marching Cubes / World Build makes the world."; return false; }
        var data = WorldData.Load(File.ReadAllBytes(kWorld + "World.bytes"), true); var water = SiteWater.Load(File.ReadAllBytes(kWorld + "Water.bytes")); var map = WindMapData.FromBytes(File.ReadAllBytes(kWorld + "Weather.bytes"));
        if (data == null || water == null || map == null) { _problem = "A file of the world in " + kWorld + " is damaged. Save the world again in World Build."; return false; } if (data.width != water.width || data.depth != water.depth) { _problem = "World.bytes and Water.bytes are of two different worlds. Save the world again in World Build."; return false; }
        var own = AssetDatabase.LoadAssetAtPath<WindSystemSettings>(kOwnWind); var from = own != null ? own : WindMapBaker.EnsureSettings(); var p = JsonUtility.FromJson<WindParams>(JsonUtility.ToJson(from.wind)); if (own == null) { p.elevationMetresPerUnit = 10000f; p.scaleElevationWithMap = false; }
        p.mapHeightKm = data.SizeZ / 1000f; _broad = new WindModel(map, p); _fineOf = d => new WindModel(map, p, new WorldWindGround(d, _broad)); _raw = data; _rawWater = water; _with = null; return true;
    }

    // The saved world with its coasts and islands, made again when their numbers change
    WorldData _raw; SiteWater _rawWater; string _with; Func<WorldData, WindModel> _fineOf;
    void Coasts(SiteParams p)
    {
        string with = p.shores + " " + p.islands + " " + string.Join(";", Array.ConvertAll(_settings.islands, r => JsonUtility.ToJson(r))); if (with == _with) return; var d = _raw; var w = _rawWater; var warmth = new SiteClimate(_broad, true); Shores.Add(ref d, w, warmth, p); Islands.Add(ref d, ref w, warmth, p, _settings.Stamps()); _data = d; _water = w; _fine = _fineOf(d); _with = with;
    }

    void Begin()
    {
        StopNow(); _problem = null; if (_settings == null) _settings = Ensure(); if (_settings == null) { _problem = kAsset + " cannot be read."; return; } if (_so == null || _so.targetObject != _settings) _so = new SerializedObject(_settings);
        if (!_near && _whole != null) { Show(_whole); return; } if (!Load()) return; _settings.Read(out var soils, out var steepest, out var numbers); Coasts(numbers); var m = new SiteModel(_data, _water, new SiteClimate(_near ? _fine : _broad, !_near), soils, steepest, numbers);
        if (!_near) { double c = _data.SizeX / kWide; _job = new SiteMapJob(m, 0.0, 0.0, c, kWide, (int)(_data.SizeZ / c)); return; }
        double cell = _km * 1000.0 / kNear; _job = new SiteMapJob(m, _at.x * _data.SizeX - 0.5 * kNear * cell, _at.y * _data.SizeZ - 0.5 * kNear * cell, cell, kNear, kNear);
    }

    void Tick()
    {
        if (EditorApplication.timeSinceStartup >= _again) { _again = double.MaxValue; try { Begin(); } catch (Exception e) { Debug.LogException(e); _problem = e.Message; } Repaint(); }
        if (_job == null) return; Repaint(); if (!_job.Ended) return; var j = _job; _job = null; if (j.Fault != null) { Debug.LogException(j.Fault); _problem = j.Fault.Message; return; } if (!j.Whole) return; if (!_near) _whole = j; Show(j);
    }

    void Show(SiteMapJob j) { _shown = j; _over = -1; Paint(); }
    void Paint()
    {
        if (_shown == null) return; int n = _shown.w * _shown.h; if (_tex == null || _tex.width != _shown.w || _tex.height != _shown.h) { if (_tex != null) DestroyImmediate(_tex); _tex = new Texture2D(_shown.w, _shown.h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear }; _pix = new Color32[n]; }
        var g = new Color32[GroundMix.Count]; for (int i = 0; i < g.Length; i++) g[i] = _settings != null && i < _settings.grounds.Length && _settings.grounds[i] != null ? (Color32)_settings.grounds[i].mapColour : new Color32(128, 128, 128, 255); float relief = _shown.cell > 100.0 ? 1.1f : 0.7f;
        if (_plant >= 0 && _plant <= _plants.Length) PaintPlants(relief); else for (int i = 0; i < n; i++) _pix[i] = SiteMapView.Colour(_layer, _shown.sites[i], g, relief); _tex.SetPixels32(_pix); _tex.Apply(false);
    }

    void PaintPlants(float relief)
    {
        var s = _shown.sites; if (_plant > 0) { var p = _plants[_plant - 1]; var a = p.asks; float w = p.Stands; Color32 c = p.mapColour; for (int i = 0; i < s.Length; i++) _pix[i] = SiteMapView.Plant(c, PlantFit.Of(a, w, s[i], out _), s[i], relief); return; }
        var trees = Array.FindAll(_plants, q => q.tree); var asks = Array.ConvertAll(trees, q => q.asks); var stands = Array.ConvertAll(trees, q => q.Stands); for (int i = 0; i < s.Length; i++) { int k = PlantFit.Leads(asks, stands, s[i], out float fit); _pix[i] = SiteMapView.Plant(k < 0 ? SiteMapView.kBare : (Color32)trees[k].mapColour, fit, s[i], relief); }
    }

    // The ten plants that suit it best, and what holds it back
    string PlantWords(in SiteConditions s)
    {
        if (s.water || _plants.Length == 0) return ""; var l = new System.Collections.Generic.List<(float f, string t)>(); foreach (var p in _plants) { float f = p.Fit(s, out var why); l.Add((f, $"{p.displayName} {100f * f:0} %" + (f > 0.95f ? "" : ", " + SiteMapView.Why(why)))); } l.Sort((a, b) => b.f.CompareTo(a.f)); if (l.Count > 10) l.RemoveRange(10, l.Count - 10); return "\n\n" + string.Join("\n", l.ConvertAll(q => q.t));
    }

    void Plants()
    {
        GUILayout.Space(4f); GUILayout.Label("Where plants would grow, from their needs alone:"); var names = new string[_plants.Length + 1]; names[0] = "Leading tree"; for (int i = 0; i < _plants.Length; i++) names[i + 1] = _plants[i] != null ? _plants[i].displayName : "(gone)";
        int now = GUILayout.SelectionGrid(_plant, names, 3); if (now != _plant) { _plant = now; _plantSo = null; Paint(); GUIUtility.ExitGUI(); } if (_plant < 0) return;
        if (_plant == 0) { foreach (var p in _plants) if (p != null && p.tree) { var r = GUILayoutUtility.GetRect(100f, 16f); EditorGUI.DrawRect(new Rect(r.x, r.y + 2f, 12f, 12f), p.mapColour); GUI.Label(new Rect(r.x + 16f, r.y, 200f, 16f), p.displayName + " (paler: grows poorly)", EditorStyles.miniLabel); } return; }
        if (_plant > _plants.Length) return; var plant = _plants[_plant - 1]; _needs = EditorGUILayout.Foldout(_needs, "What it needs (" + plant.name + ".asset)", true); if (!_needs) return; if (_plantSo == null || _plantSo.targetObject != plant) _plantSo = new SerializedObject(plant); _plantSo.Update(); var q = _plantSo.FindProperty("asks"); var end = q.GetEndProperty();
        for (bool into = true; q.NextVisible(into) && !SerializedProperty.EqualContents(q, end); into = false) EditorGUILayout.PropertyField(q); if (_plantSo.ApplyModifiedProperties()) Paint(); GUI.enabled = EditorUtility.IsDirty(plant); if (GUILayout.Button("save " + plant.name)) AssetDatabase.SaveAssetIfDirty(plant); GUI.enabled = true;
    }

    void OnGUI()
    {
        GUILayout.BeginArea(new Rect(6f, 6f, kSide, position.height - 12f)); _scroll = GUILayout.BeginScrollView(_scroll);
        var l = (SiteMapView.Layer)GUILayout.SelectionGrid(_plant >= 0 ? -1 : (int)_layer, Array.ConvertAll((SiteMapView.Layer[])Enum.GetValues(typeof(SiteMapView.Layer)), SiteMapView.Name), 3); if ((int)l >= 0 && (l != _layer || _plant >= 0)) { _layer = l; _plant = -1; Paint(); GUIUtility.ExitGUI(); }
        if (_plant < 0) Legend(); Plants(); GUILayout.Space(6f);
        if (_near) { if (GUILayout.Button("back to the whole world")) { _near = false; Again(); } EditorGUI.BeginChangeCheck(); _km = EditorGUILayout.Slider("kilometres across", _km, 1f, 24f); if (EditorGUI.EndChangeCheck()) _again = EditorApplication.timeSinceStartup + 0.6; GUILayout.Label("Click: move there."); }
        else GUILayout.Label("Click the world for a closer look.\nIts wind here is the wide one, without small ridges.", EditorStyles.wordWrappedLabel);
        if (_job != null) EditorGUI.ProgressBar(GUILayoutUtility.GetRect(kSide - 30f, 18f), _job.Progress, "working it out"); if (_problem != null) EditorGUILayout.HelpBox(_problem, MessageType.Warning);
        GUILayout.Space(6f); GUILayout.Label(_shown != null && _over >= 0 ? SiteMapView.Words(_shown.sites[_over]) + PlantWords(_shown.sites[_over]) : "Point at a place for its numbers.", EditorStyles.wordWrappedLabel, GUILayout.MinHeight(170f)); Numbers();
        GUILayout.EndScrollView(); GUILayout.EndArea(); Map();
    }

    void Legend()
    {
        if (_layer == SiteMapView.Layer.Ground)
        {
            if (_settings == null) return; for (int i = 0; i < GroundMix.Count; i++) { if (i % 3 == 0) GUILayout.BeginHorizontal(); var r = GUILayoutUtility.GetRect(100f, 16f); var g = i < _settings.grounds.Length ? _settings.grounds[i] : null; EditorGUI.DrawRect(new Rect(r.x, r.y + 2f, 12f, 12f), g != null ? g.mapColour : Color.grey); GUI.Label(new Rect(r.x + 16f, r.y, r.width - 16f, 16f), g != null ? g.displayName : (SiteGround)i + " (missing)", EditorStyles.miniLabel); if (i % 3 == 2 || i == GroundMix.Count - 1) GUILayout.EndHorizontal(); }
            return;
        }
        var bar = GUILayoutUtility.GetRect(kSide - 30f, 12f); for (int i = 0; i < 40; i++) EditorGUI.DrawRect(new Rect(bar.x + bar.width * i / 40f, bar.y, bar.width / 40f + 1f, bar.height), SiteMapView.Ramp(_layer, (i + 0.5f) / 40f));
        var (low, high) = SiteMapView.Ends(_layer); GUILayout.BeginHorizontal(); GUILayout.Label(low, EditorStyles.miniLabel); GUILayout.FlexibleSpace(); GUILayout.Label(high, EditorStyles.miniLabel); GUILayout.EndHorizontal();
    }

    void Numbers()
    {
        if (_so == null || _so.targetObject == null) return; _numbers = EditorGUILayout.Foldout(_numbers, "Numbers (Config/Site/Site.asset)", true); if (!_numbers) return; float label = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = 120f; _so.Update(); var p = _so.FindProperty("numbers"); var end = p.GetEndProperty();
        for (bool into = true; p.NextVisible(into) && !SerializedProperty.EqualContents(p, end); into = false) EditorGUILayout.PropertyField(p); if (_so.ApplyModifiedProperties()) Later(); EditorGUIUtility.labelWidth = label;
        GUILayout.Label("Each ground's own soil is in its file in Config/Ground, with sliders in the Ground Lab.", EditorStyles.wordWrappedMiniLabel); GUILayout.BeginHorizontal(); GUI.enabled = EditorUtility.IsDirty(_settings); if (GUILayout.Button("save")) AssetDatabase.SaveAssetIfDirty(_settings); GUI.enabled = true; if (GUILayout.Button("work it out again")) { _whole = null; _data = null; Again(); } GUILayout.EndHorizontal();
    }

    void Map()
    {
        if (_tex == null || _shown == null) return; var room = new Rect(kSide + 14f, 6f, position.width - kSide - 20f, position.height - 12f); float k = Mathf.Min(room.width / _tex.width, room.height / _tex.height); var r = new Rect(room.x, room.y, _tex.width * k, _tex.height * k); GUI.DrawTexture(r, _tex);
        var e = Event.current; if (!r.Contains(e.mousePosition)) { if (e.type == EventType.MouseMove && _over >= 0) { _over = -1; Repaint(); } return; } int x = Mathf.Clamp((int)((e.mousePosition.x - r.x) / k), 0, _tex.width - 1), y = Mathf.Clamp((int)((r.yMax - e.mousePosition.y) / k), 0, _tex.height - 1);
        if (e.type == EventType.MouseMove) { _over = y * _tex.width + x; Repaint(); }
        if (e.type == EventType.MouseDown && e.button == 0 && _data != null) { _at = new Vector2((float)((_shown.x0 + (x + 0.5) * _shown.cell) / _data.SizeX), (float)((_shown.z0 + (y + 0.5) * _shown.cell) / _data.SizeZ)); _near = true; Again(); e.Use(); }
    }
}
