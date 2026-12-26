using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using WorldBuild;

// Makes a world (Marching Cubes / World Build): plates, continents, climate, erosion, ice, rivers, deltas, water map. The build runs beside the Editor;
// Save puts the result where WorldLab reads it and moves the last world to History~. Every edit can be undone, and each row has its own way back. See WORLD_BUILD.md.
public sealed class WorldBuildWindow : EditorWindow
{
    public const string kFolder = "Assets/TerrainGen/Config/WorldLab/", kAsset = kFolder + "WorldBuild.asset", kKeep = "Library/WorldBuild.last"; const string kDomain = "Assets/TerrainGen/Config/WorldDomain.asset";
    const float kPanel = 400f;

    public struct Row { public string head, path, label, tip; public float min, max; }
    static Row H(string head) => new Row { head = head };
    static Row R(string path, string label, float min, float max, string tip) => new Row { path = path, label = label, min = min, max = max, tip = tip };
    public static readonly Row[] Rows =
    {
        H("Size"),
        R("world.worldSize", "World size", 0.25f, 1.5f, "1 is 267 x 149 km. 0.5 is half as wide and half as high: the same continents with half the way between them, mountains 0.7 as high, rivers and valleys made anew. Works for every seed."),
        H("A new world (not used by seed 0)"),
        R("plates.landShare", "Land", 0.2f, 0.7f, "Share of the map that is land."),
        R("plates.continentShare", "Plates with land", 0.2f, 1f, "Share of the plates that carry a continent."),
        R("plates.plateSpacing", "Plate size", 30f, 90f, "Kilometres between the middles of neighbouring plates. Smaller: more and smaller continents."),
        R("plates.travel", "Plate travel", 0f, 60f, "Kilometres the plates slide. More: longer and higher ranges where they meet."),
        R("plates.hotSpots", "Hot spots", 0, 20, "Places in the open sea where volcanic islands rise."),
        R("plates.steps", "Movement steps", 10, 60, "In how many steps the plates slide. More is smoother and slower."),
        R("plates.tries", "Worlds tried", 1, 200, "So many worlds are tried roughly; the best one is made."),
        H("Slopes"),
        R("world.mountainSlope", "Mountains", 0.1f, 2f, "The steepest slope that lasts in the mountains, metres up per metre along."),
        R("world.hillSlope", "Hills", 0.02f, 0.5f, "The steepest slope that lasts in the hills."),
        R("world.plainSlope", "Plains", 0.002f, 0.1f, "The steepest slope that lasts on the plains. Lower: flatter."),
        R("world.calmSlope", "Calm below", 0.02f, 0.4f, "Land with a mean slope under this becomes plains. Higher: more plains."),
        R("world.ruggedSlope", "Rugged above", 0.05f, 0.8f, "Land with a mean slope over this becomes mountains. Higher: fewer mountains."),
        H("Ice"),
        R("world.ice", "Glaciers", 0f, 2f, "How hard the glaciers of the ice age dug: 0 not at all, 1 as in Norway, 2 extreme. Off for now: their valleys still look too much like trenches."),
        R("world.iceCold", "Ice below", 0f, 1f, "Where the temperature (0 to 1) was under this, snow became ice. Higher: fjords and lakes nearer the equator."),
        R("world.fjordDepth", "Fjord depth", 0f, 2500f, "Metres the largest glaciers dug."),
        H("Water"),
        R("world.riverBends", "River bends", 0f, 2f, "How much rivers wander on flat land. 0: they run straight, as in the first chosen world."),
        R("world.smallStreams", "Small streams", 1e5f, 1e7f, "Square metres of wet land a stream needs to cut a valley. Lower: more small valleys."),
        R("world.deltas", "Deltas", 0, 200, "At most so many river deltas."),
        R("world.deltaSize", "Delta size", 0f, 1f, "How much sand the rivers leave at the coast."),
        R("world.lakes", "Extra lakes", 0, 200, "Basins dug along the rivers besides the lakes the ice left. Many of them look sprinkled."),
        R("world.lakeDepth", "Lake from", 0.2f, 10f, "Metres of water from which a hollow counts as a lake."),
        R("world.pitArea", "Fill pits under", 0f, 500f, "Closed pits below the sea, smaller than this many square kilometres, become land."),
        H("Rock"),
        R("world.canyonHardness", "Canyon rock", 0f, 0.95f, "How hard the canyon rock is. Harder: higher and steeper walls."),
        R("world.dolomiteHardness", "Dolomite rock", 0f, 0.95f, "How hard the Dolomite rock is."),
        R("world.dolomiteHeight", "Dolomite height", 0f, 1500f, "Metres the hard towers may stand above their surroundings."),
        H("Detail and time"),
        R("world.cell", "Cell", 50f, 300f, "Metres between points. 75 is the normal one; 300 gives a rough world in a few seconds. Half the cell takes four times the time and memory."),
        R("world.steps", "Erosion steps", 0f, 0f, "Steps on each level, from coarse to fine. The last level has the cell above, each one before it twice the cell of the next."),
    };

    [SerializeField] WorldBuildSettings settings; [SerializeField] int layer; [SerializeField] float zoom = 1f; [SerializeField] Vector2 middle = new Vector2(0.5f, 0.5f);
    SerializedObject _so, _new; WorldBuildSettings _fresh; WorldBuildJob _job; bool _locked, _burst; BuildResult _r; Land _l; Texture2D _map; string _notes, _madeWith = "", _kept, _word, _problem; float _share, _top; Vector2 _scroll; int _under = -1;
    public bool Busy => _job != null; public bool Holds => _locked; public BuildResult Result => _r; public string MadeWith => _madeWith; public string Notes => _notes; public string KeepIn = kKeep; public WorldBuildSettings Settings { get => settings; set { settings = value; _so = null; } }

    [MenuItem("Marching Cubes/World Build")]
    public static void Open() { var w = GetWindow<WorldBuildWindow>("World Build"); w.minSize = new Vector2(900f, 480f); if (w.settings == null) w.Create(); w.Show(); }

    void OnEnable()
    {
        wantsMouseMove = true; _fresh = CreateInstance<WorldBuildSettings>(); _fresh.hideFlags = HideFlags.HideAndDontSave; _new = new SerializedObject(_fresh); if (settings == null) settings = AssetDatabase.LoadAssetAtPath<WorldBuildSettings>(kAsset);
        _kept = WorldKeep.Title(KeepIn); EditorApplication.update += Tick; EditorApplication.quitting += StopNow; AssemblyReloadEvents.beforeAssemblyReload += StopNow; Undo.undoRedoPerformed += Repaint;
    }
    void OnDisable()
    {
        EditorApplication.update -= Tick; EditorApplication.quitting -= StopNow; AssemblyReloadEvents.beforeAssemblyReload -= StopNow; Undo.undoRedoPerformed -= Repaint; Stop(false);
        if (_map != null) DestroyImmediate(_map); if (_fresh != null) DestroyImmediate(_fresh);
    }

    // Ends a build that still runs. Scripts load again only when its thread has ended: at once as a rule, else a moment after the window has closed
    void StopNow() => Stop(true);
    void Stop(bool leaving)
    {
        var j = _job; _job = null; if (j == null) { Release(); return; }
        j.Cancel(); if (j.Wait(leaving ? 30000 : 1000) || leaving) { Release(); return; }
        _locked = false; EditorApplication.CallbackFunction wait = null; wait = () => { if (!j.Done) return; EditorApplication.update -= wait; EditorApplication.UnlockReloadAssemblies(); }; EditorApplication.update += wait;
    }
    void Release() { if (!_locked) return; _locked = false; EditorApplication.UnlockReloadAssemblies(); }

    public void Build(Land saved = null)
    {
        if (_job != null || settings == null) return; _word = null; _problem = settings.world.Problem(); if (_problem != null) return;
        if (settings.world.seed == 0 && saved == null) { saved = WorldFiles.ReadLand(kFolder + "Land.bytes", out _problem); if (saved == null) return; }
        _burst = FlowBurst.Prepare();
        EditorApplication.LockReloadAssemblies(); _locked = true;      // a script that is saved meanwhile waits for the build
        try { _job = new WorldBuildJob(settings.world, settings.plates, saved, Name(settings.world.seed), EditorJsonUtility.ToJson(settings, true), KeepIn); } catch { Release(); throw; }
    }
    static string Name(int seed) => seed == 0 ? "The chosen world" : "Seed " + seed;

    void Tick()
    {
        if (_job == null) return; if (!_job.Done) { Repaint(); return; }
        var j = _job; _job = null; Release();
        if (j.Problem != null) _problem = j.Problem;
        else if (j.Result != null)
        {
            Take(j.Result, j.Land, j.Title, j.Notes); _word = j.Warning; if (j.Warning == null) _kept = j.Title;
        }
        else _word = "Stopped. The last map is still here.";
        Repaint();
    }

    void Take(BuildResult r, Land l, string title, string notes)
    {
        _r = r; _l = l; _madeWith = title; _notes = notes; int n = _r.world.size.N, land = 0; _top = 0f; foreach (float h in _r.world.height) { if (h > 0f) land++; if (h > _top) _top = h; } _share = (float)land / n; Paint();
    }

    void ShowKept() { if (WorldKeep.Read(KeepIn, out var r, out var l, out var t, out var notes)) { Take(r, l, t, notes); _burst = true; } else { _kept = null; _word = "The last built world cannot be read any more. Build it again: the same seed and settings give the same world."; } }

    void Paint()
    {
        if (_r == null) return; var s = _r.world.size; if (_map != null) DestroyImmediate(_map);
        _map = new Texture2D(s.W, s.H, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp }; _map.LoadRawTextureData(WorldPicture.Paint(_r, _l, layer)); _map.Apply(false, true);
    }

    void OnGUI()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(kPanel))) Panel();
            using (new EditorGUILayout.VerticalScope()) Map();
        }
    }

    void Panel()
    {
        var chosen = (WorldBuildSettings)EditorGUILayout.ObjectField("Settings", settings, typeof(WorldBuildSettings), false); if (chosen != settings) Settings = chosen;
        if (settings == null)
        {
            EditorGUILayout.HelpBox("There are no settings yet (" + kAsset + ").", MessageType.Info); if (GUILayout.Button("Make them")) Create(); if (_problem != null) EditorGUILayout.HelpBox(_problem, MessageType.Error); return;
        }
        if (_so == null || _so.targetObject != settings) _so = new SerializedObject(settings); _so.Update();

        var seed = _so.FindProperty("world.seed");
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.PropertyField(seed, new GUIContent("Seed", "The same seed and settings always give the same world. 0 is the chosen world, made from its saved land."));
            if (GUILayout.Button(new GUIContent("New seed", "Another world altogether."), GUILayout.Width(74f))) { GUI.FocusControl(null); seed.intValue = 1 + (int)((uint)Guid.NewGuid().GetHashCode() % 999999u); }
            using (new EditorGUI.DisabledScope(seed.intValue == 0)) if (GUILayout.Button(new GUIContent("The chosen world", "Seed 0"), GUILayout.Width(118f))) { GUI.FocusControl(null); seed.intValue = 0; }
        }
        _scroll = EditorGUILayout.BeginScrollView(_scroll); bool off = false; float wide = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = 130f;
        foreach (var r in Rows)
        {
            if (r.head != null) { if (off) EditorGUI.EndDisabledGroup(); off = r.head == Rows[0].head; EditorGUILayout.Space(4f); EditorGUILayout.LabelField(r.head, EditorStyles.boldLabel); if (off) EditorGUI.BeginDisabledGroup(seed.intValue == 0); continue; }
            var p = _so.FindProperty(r.path); var back = _new.FindProperty(r.path); var name = new GUIContent(r.label, r.tip);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (p.isArray) using (new EditorGUILayout.VerticalScope()) EditorGUILayout.PropertyField(p, name, true);
                else if (p.propertyType == SerializedPropertyType.Integer) EditorGUILayout.IntSlider(p, (int)r.min, (int)r.max, name); else EditorGUILayout.Slider(p, r.min, r.max, name);
                using (new EditorGUI.DisabledScope(SerializedProperty.DataEquals(p, back))) if (GUILayout.Button(new GUIContent("Reset", "Only this value, back to what it was made with. Can be undone."), EditorStyles.miniButton, GUILayout.Width(46f))) { GUI.FocusControl(null); _so.CopyFromSerializedProperty(back); }
            }
        }
        if (off) EditorGUI.EndDisabledGroup(); EditorGUILayout.Space(4f); EditorGUILayout.PropertyField(_so.FindProperty("worldDomain")); EditorGUIUtility.labelWidth = wide; EditorGUILayout.EndScrollView(); _so.ApplyModifiedProperties();

        if (_job != null)
        {
            EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(false, 22f), _job.Progress, _job.Stage); if (GUILayout.Button("Cancel", GUILayout.Height(26f))) _job.Cancel();
            EditorGUILayout.LabelField("Scripts saved meanwhile are compiled when the build ends.", EditorStyles.miniLabel);
        }
        else if (GUILayout.Button("Build", GUILayout.Height(30f))) Build();
        bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
        using (new EditorGUI.DisabledScope(_r == null || _job != null || playing || _r.problems.Count > 0)) if (GUILayout.Button(new GUIContent("Save to WorldLab", playing ? "Not while Play is on." : "Write this world where WorldLab reads it."), GUILayout.Height(26f))) Save();
        EditorGUILayout.LabelField("The world saved now moves to " + kFolder + "History~; the three newest stay there.", EditorStyles.wordWrappedMiniLabel);
        if (_problem != null) EditorGUILayout.HelpBox(_problem, MessageType.Error); if (_word != null) EditorGUILayout.HelpBox(_word, MessageType.Info);
    }

    void Map()
    {
        int l = EditorGUILayout.Popup("Show", layer, WorldPicture.Layers); if (l != layer) { layer = l; Paint(); }
        var area = GUILayoutUtility.GetRect(10f, 10f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)); var e = Event.current;
        if (_r == null || _map == null)
        {
            if (_kept != null && _job == null && GUI.Button(new Rect(area.center.x - 150f, area.center.y + 14f, 300f, 26f), "Show the last built world: " + _kept)) ShowKept();
            EditorGUI.LabelField(area, _job != null ? "" : "Press Build. The normal cell takes some minutes at most; a cell of 300 m a few seconds.", EditorStyles.centeredGreyMiniLabel); return;
        }
        var s = _r.world.size; float aspect = (float)s.W / s.H, w = Mathf.Min(area.width, area.height * aspect), h = w / aspect; var box = new Rect(area.x + (area.width - w) / 2f, area.y, w, h); float part = 1f / zoom;
        Vector2 At(Vector2 m) => new Vector2(middle.x + ((m.x - box.x) / w - 0.5f) * part, middle.y - ((m.y - box.y) / h - 0.5f) * part);
        if (box.Contains(e.mousePosition))
        {
            if (e.type == EventType.ScrollWheel) { var at = At(e.mousePosition); zoom = Mathf.Clamp(zoom * Mathf.Pow(1.12f, -e.delta.y), 1f, 40f); middle += at - (new Vector2(middle.x + ((e.mousePosition.x - box.x) / w - 0.5f) / zoom, middle.y - ((e.mousePosition.y - box.y) / h - 0.5f) / zoom)); part = 1f / zoom; e.Use(); }
            else if (e.type == EventType.MouseDrag) { middle += new Vector2(-e.delta.x / w, e.delta.y / h) * part; e.Use(); }
            else if (e.type == EventType.MouseMove) Repaint();
        }
        middle = new Vector2(Mathf.Clamp(middle.x, part / 2f, 1f - part / 2f), Mathf.Clamp(middle.y, part / 2f, 1f - part / 2f));
        if (e.type == EventType.Repaint) { GUI.DrawTextureWithTexCoords(box, _map, new Rect(middle.x - part / 2f, middle.y - part / 2f, part, part), false); _under = -1; if (box.Contains(e.mousePosition)) { var p = At(e.mousePosition); _under = Mathf.Clamp((int)(p.y * s.H), 0, s.H - 1) * s.W + Mathf.Clamp((int)(p.x * s.W), 0, s.W - 1); } }
        var line = EditorGUILayout.GetControlRect(); if (e.type == EventType.Repaint) EditorStyles.label.Draw(line, _under >= 0 ? WorldPicture.Describe(_r, _l, _under) : "Wheel: zoom    drag: move", false, false, false, false);
        EditorGUILayout.LabelField($"{_madeWith}: land {_share:P0}, of it plains {_r.plains:P0}, hills {_r.hills:P0}, mountains {_r.mountains:P0}; highest {_top:0} m; {s.W} x {s.H} points, built in {_r.seconds:0} s{(_burst ? "" : " without Burst")}");
        if (_r.problems.Count > 0) EditorGUILayout.HelpBox($"{_r.problems.Count} problems with the water, so it cannot be saved:\n" + string.Join("\n", _r.problems.Take(5)), MessageType.Error);
    }

    void Save()
    {
        if (settings.worldDomain == null) { _problem = "The settings name no World Domain settings, so the wind would not take this world's climate."; return; }
        if (!WorldSave.Save(_r, _l, WindMapData.HashOf(settings.worldDomain), _notes, kFolder, DateTime.Now, out _problem)) return;
        foreach (var f in WorldSave.Files) AssetDatabase.ImportAsset(kFolder + f); _word = _madeWith + " is saved. Marching Cubes / World Lab, then Play."; _problem = null;
    }

    void Create()
    {
        var s = LoadOrMake(kAsset, out _problem); if (s != null) Settings = s;
    }

    // Never over a file that is there: CreateAsset would replace tuned settings with new ones
    public static WorldBuildSettings LoadOrMake(string path, out string problem)
    {
        problem = null; var s = AssetDatabase.LoadAssetAtPath<WorldBuildSettings>(path); if (s != null) return s;
        if (File.Exists(path)) { problem = path + " is there but cannot be loaded. Nothing was changed; look at the Console."; return null; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)); s = CreateInstance<WorldBuildSettings>(); s.worldDomain = AssetDatabase.LoadAssetAtPath<WorldDomainSettings>(kDomain); AssetDatabase.CreateAsset(s, path); AssetDatabase.SaveAssetIfDirty(s); return s;
    }
}
