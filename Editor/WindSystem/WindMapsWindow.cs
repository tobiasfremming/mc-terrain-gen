using System;
using UnityEditor;
using UnityEngine;

// Marching Cubes / Wind Maps: the layered wind as maps. World -> click a place -> Region (32 km) -> Local (4 km).
// In Play mode with a WindSystem it follows the game's clock; otherwise it has its own.
public class WindMapsWindow : EditorWindow
{
    const int kStreaks = 1400;
    const double kDebounce = 0.4;

    WindSystemSettings settings;
    Editor settingsEditor;
    string openedJson;
    int openedFor;

    WindLayer layer = WindLayer.World;
    WindMapView view = WindMapView.Speed;
    WindTerms terms = WindTerms.All;
    bool arrows, streaks = true, playing = true, showSettings;
    float speed = 60f;      // world seconds per second
    float height = 2f;
    double clock;
    float treeMaxWind = 12f, treeSoftness = 4f;

    WindMapData map; int mapHash;
    WindModel model, brokenModel;
    double rebuildAt = double.MaxValue, lastTick, lastPost;
    WindWorker worker;
    WindWorker.Result shown;
    WindWorldState gameState;
    bool stale = true, waiting;
    string status = "";
    Texture2D tex;
    Color32[] pixels;
    int scale = 4;
    readonly WindStreaks drift = new WindStreaks(kStreaks);
    Vector2 scroll;
    Rect mapRect;
    Vector2? hover;
    WeatherForecast forecast; readonly WeatherPoint[] ahead = new WeatherPoint[12]; int known;

    [MenuItem("Marching Cubes/Wind Maps")]
    static void Open()
    {
        var w = GetWindow<WindMapsWindow>("Wind Maps");
        w.minSize = new Vector2(900, 460);
        w.Show();
    }

    void OnEnable()
    {
        worker = new WindWorker();
        // private fields survive a recompile or Play, the worker and its grids do not
        waiting = false; stale = true; shown = null; forecast = null; model = brokenModel = null; map = null; status = ""; lastPost = 0.0;
        wantsMouseMove = true;
        if (settings == null) settings = AssetDatabase.LoadAssetAtPath<WindSystemSettings>(WindMapBaker.kSettingsPath);
        lastTick = EditorApplication.timeSinceStartup;
        rebuildAt = lastTick;
        EditorApplication.update += Tick;
        Undo.undoRedoPerformed += Changed;
    }

    void OnDisable()
    {
        EditorApplication.update -= Tick;
        Undo.undoRedoPerformed -= Changed;
        worker?.Dispose(); worker = null;
        if (settingsEditor != null) DestroyImmediate(settingsEditor);
        if (tex != null) DestroyImmediate(tex);
    }

    void Changed() { rebuildAt = EditorApplication.timeSinceStartup + kDebounce; Repaint(); }

    WindSystem Live => Application.isPlaying && WindSystem.Active != null && WindSystem.Active.Model != null && WindSystem.Active.settings == settings ? WindSystem.Active : null;

    void Tick()
    {
        double now = EditorApplication.timeSinceStartup, dt = Math.Min(now - lastTick, 0.2);
        if (dt < (Application.isPlaying ? 0.1 : 0.03)) return;   // the game comes first
        lastTick = now;
        if (settings == null || worker == null) return;
        var live = Live;
        if (live == null && Application.isPlaying && WindSystem.Active != null && WindSystem.Active.settings == settings && WindSystem.Active.Model == null) return;   // about to start
        bool moving = live != null;
        if (live != null) { if (model != live.Model) { model = live.Model; stale = true; } clock = live.Clock; }
        else if (now >= rebuildAt || model == null && rebuildAt == double.MaxValue && status == "") Rebuild();
        if (model == null || model == brokenModel) return;
        if (live == null && playing) { clock += dt * speed; moving = true; }
        if (live == null && known < ahead.Length) moving = true;     // a standing clock still works on the forecast
        if (moving && now - lastPost > (Application.isPlaying ? 1.0 : 0.25)) stale = true;   // what the user changes is asked for at once

        try
        {
            if (worker.TryTake(out var r))
            {
                waiting = false;
                if (r.req.model == model && r.req.layer == layer)
                {
                    worker.Recycle(shown);
                    shown = r; forecast = live != null && live.Latest != null ? live.Latest.forecast : r.forecast;
                    known = forecast != null ? forecast.Read(Place.x, Place.y, clock, ahead) : 0;
                    status = "";
                    Fit();
                }
                else { worker.Recycle(r); stale = true; }
            }
        }
        catch (InvalidOperationException e) { Debug.LogException(e); status = e.Message; waiting = false; shown = null; brokenModel = model; Repaint(); return; }
        if (stale && !waiting) { lastPost = now; Post(); }
        if (shown != null) { DrawOverlay((float)dt); Repaint(); }
    }

    void Rebuild()
    {
        rebuildAt = double.MaxValue;
        int hash = settings.worldDomain != null ? WindMapData.HashOf(settings.worldDomain) : 0;
        if (map == null || hash != mapHash)
        {
            map = WindMapBaker.EnsureFresh(settings, out string problem);
            mapHash = hash;
            if (map == null) { status = problem; model = null; return; }
        }
        place = WindSite.Place(settings.position, settings.wind, map);
        model = new WindModel(map, settings.wind, settings.detailTerrain != null ? WindSystem.LabTerrain(settings.detailTerrain, place, settings.detailScale) : null);
        if (clock == 0.0) clock = settings.wind.DaySeconds * 11.0 / 24.0;
        status = "Computing...";
        stale = true;
    }

    Vector2 place;   // map metres
    Vector2 Place { get { var l = Live; return l != null ? new Vector2((float)l.OriginX, (float)l.OriginZ) : place; } }

    void Post()
    {
        var q = new WindWorker.Request { model = model, layer = layer, time = clock, height = height, terms = terms };
        if (layer == WindLayer.World) { q.nx = 256; q.nz = Mathf.RoundToInt(256f / model.map.Aspect); q.cell = model.frame.WidthM / q.nx; }
        else
        {
            q.nx = q.nz = 128;
            q.cell = layer == WindLayer.Region ? model.p.regionCell : model.p.localCell;
            Vector2 c = Place;
            q.x0 = Math.Round(c.x / q.cell) * q.cell - 64.0 * q.cell; q.z0 = Math.Round(c.y / q.cell) * q.cell - 64.0 * q.cell;
            q.longTerm = layer == WindLayer.Local && (view == WindMapView.StrongWind || view == WindMapView.TreeSuitability);
        }
        var live = Live;
        if (live == null) q.forecastWork = playing ? 0 : 16;
        if (live != null)
        {
            q.terrainRevision = live.TerrainRevision;
            if (live.Latest != null && live.contributions == terms)   // the very wind the game has, gusts and all
            {
                if (gameState == null || gameState.w != live.Latest.state.w || gameState.h != live.Latest.state.h) gameState = live.Latest.req.model.NewState();
                gameState.CopyFrom(live.Latest.state);
                q.given = gameState;
            }
        }
        q.paint = new WindMapPaint
        {
            scale = layer == WindLayer.World ? 4 : 6, view = view, arrowSpacing = arrows ? 26 : 0, arrowFull = layer == WindLayer.World ? 18f : 12f,
            maxWind = treeMaxWind, softness = treeSoftness,
        };
        worker.Post(q);
        waiting = true; stale = false;
    }

    // Texture and streaks to the size of the picture shown.
    void Fit()
    {
        scale = shown.req.paint.scale;
        int w = shown.req.nx * scale, h = shown.req.nz * scale;
        if (tex != null && tex.width == w && tex.height == h) return;
        if (tex != null) DestroyImmediate(tex);
        tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        pixels = new Color32[w * h];
    }

    // Streaks drift with the wind shown: faster wind, longer streak.
    void DrawOverlay(float dt)
    {
        if (tex == null || pixels == null) { tex = null; Fit(); }
        Array.Copy(shown.pixels, pixels, pixels.Length);
        if (streaks)
        {
            drift.Draw(shown, scale, dt, layer == WindLayer.World ? 2.2f : 5f, pixels, Color.white);
        }
        tex.SetPixelData(pixels, 0);
        tex.Apply(false);
    }

    void OnGUI()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            using (var s = new EditorGUILayout.ScrollViewScope(scroll, GUILayout.Width(320))) { scroll = s.scrollPosition; Side(); }
            using (new EditorGUILayout.VerticalScope()) Map();
        }
    }

    void Side()
    {
        settings = (WindSystemSettings)EditorGUILayout.ObjectField("Settings", settings, typeof(WindSystemSettings), false);
        if (settings == null)
        {
            if (GUILayout.Button("Create Config/WindSystem/WindSystem.asset")) { settings = WindMapBaker.EnsureSettings(); Changed(); }
            return;
        }
        if (openedFor != settings.GetInstanceID()) { openedFor = settings.GetInstanceID(); openedJson = EditorJsonUtility.ToJson(settings); Changed(); }

        EditorGUI.BeginChangeCheck();
        layer = (WindLayer)GUILayout.Toolbar((int)layer, new[] { "World", "Region 32 km", "Local 4 km" });
        view = (WindMapView)EditorGUILayout.EnumPopup("Show", view);
        if (EditorGUI.EndChangeCheck()) { stale = true; if (shown != null && shown.req.layer != layer) { worker.Recycle(shown); shown = null; status = "Computing..."; } }
        bool trees = view == WindMapView.StrongWind || view == WindMapView.TreeSuitability;
        if (trees && layer != WindLayer.Local) EditorGUILayout.HelpBox("The long-term wind trees react to is worked out per 4 km: open the Local tab.", MessageType.Info);
        EditorGUI.BeginChangeCheck();
        if (view == WindMapView.TreeSuitability)
        {
            treeMaxWind = EditorGUILayout.Slider("Tree stands up to (m/s)", treeMaxWind, 1f, 30f);
            treeSoftness = EditorGUILayout.Slider("Thins out over (m/s)", treeSoftness, 0f, 10f);
        }
        arrows = EditorGUILayout.Toggle("Arrows", arrows);
        if (EditorGUI.EndChangeCheck()) stale = true;
        streaks = EditorGUILayout.Toggle("Moving streaks", streaks);
        EditorGUI.BeginChangeCheck();
        height = EditorGUILayout.Slider("Metres above ground", height, 1f, 2000f);
        if (EditorGUI.EndChangeCheck()) stale = true;

        EditorGUILayout.Space();
        if (Live != null) EditorGUILayout.LabelField("Clock", "following the game");
        else
        {
            playing = EditorGUILayout.Toggle("Run the weather", playing);
            speed = EditorGUILayout.Slider("Speed (x)", speed, 1f, 600f);
            double day = settings.wind.DaySeconds, year = day * settings.wind.yearDays;
            EditorGUI.BeginChangeCheck();
            float d = EditorGUILayout.Slider("Day of the year", (float)(Math.Floor(clock % year / day)), 0f, Mathf.Max(1f, settings.wind.yearDays - 1f));
            float hour = EditorGUILayout.Slider("Hour", (float)(clock % day / day * 24.0), 0f, 23.99f);
            if (EditorGUI.EndChangeCheck()) { clock = Math.Floor(clock / year) * year + Math.Floor(d) * day + hour / 24.0 * day; stale = true; }
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Contributions", EditorStyles.boldLabel);
        EditorGUI.BeginChangeCheck();
        foreach (WindTerms t in Enum.GetValues(typeof(WindTerms)))
        {
            if (t == WindTerms.None || t == WindTerms.All) continue;
            bool on = EditorGUILayout.ToggleLeft(ObjectNames.NicifyVariableName(t.ToString()), (terms & t) != 0);
            terms = on ? terms | t : terms & ~t;
        }
        if (EditorGUI.EndChangeCheck()) stale = true;

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Place", settings.position == Vector2.zero ? "chosen automatically" : $"{Place.x / 1000f:F1}, {Place.y / 1000f:F1} km");
        if (settings.position != Vector2.zero && GUILayout.Button("Choose automatically")) SetPlace(Vector2.zero);

        Forecast();

        EditorGUILayout.Space();
        if (GUILayout.Button(new GUIContent("Revert to when opened", "Settings as this window first showed them (undoable).")))
        {
            Undo.RecordObject(settings, "Revert Wind System settings");
            EditorJsonUtility.FromJsonOverwrite(openedJson, settings);
            Touched();
        }
        showSettings = EditorGUILayout.Foldout(showSettings, "Settings (map size, weather, terrain...)", true);
        if (!showSettings) return;
        Editor.CreateCachedEditor(settings, null, ref settingsEditor);
        EditorGUI.BeginChangeCheck();
        settingsEditor.OnInspectorGUI();
        if (EditorGUI.EndChangeCheck()) Touched();
    }

    void Forecast()
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("The day ahead there", EditorStyles.boldLabel);
        if (model == null) return;
        double hour = model.p.DaySeconds / 24.0;
        for (int i = 0; i < ahead.Length; i++)
        {
            if (i >= known) { EditorGUILayout.LabelField(playing && Live == null ? "..." : "being worked out", EditorStyles.miniLabel); break; }
            var a = ahead[i]; string falls = a.rain + a.snow > 0.08f ? $"   {a.millimetres:F1} mm/h" : "", snow = a.snowDepth >= 1f ? $"   {a.snowDepth:F0} cm snow" : "";
            EditorGUILayout.LabelField($"{a.time / hour % 24.0:00}:00", $"{a.kind}   {a.temperature:F0} deg C   cover {a.cover:P0}{falls}{snow}", EditorStyles.miniLabel);
        }
        if (playing && Live == null && known < ahead.Length) EditorGUILayout.LabelField("Stop \"Run the weather\" to have all of it quickly.", EditorStyles.miniLabel);
    }

    void Touched() { EditorUtility.SetDirty(settings); settings.version++; Changed(); }

    void SetPlace(Vector2 share)
    {
        Undo.RecordObject(settings, "Move wind place");
        settings.position = share;
        EditorUtility.SetDirty(settings);
        Changed();
    }

    void Map()
    {
        Rect area = GUILayoutUtility.GetRect(10, 10, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        Rect legend = GUILayoutUtility.GetRect(10, 40, GUILayout.ExpandWidth(true));
        if (shown == null || tex == null || model == null) { GUI.Label(area, status, EditorStyles.centeredGreyMiniLabel); return; }
        float aspect = (float)tex.width / tex.height, w = Mathf.Min(area.width, area.height * aspect), h = w / aspect;
        mapRect = new Rect(area.x + (area.width - w) * 0.5f, area.y, w, h);
        GUI.DrawTexture(mapRect, tex, ScaleMode.StretchToFill, false);

        var q = shown.req; double ex = q.cell * q.nx, ez = q.cell * q.nz;
        if (q.layer != WindLayer.Local)
        {
            float bx = Mathf.Max(8f, (float)((q.layer == WindLayer.World ? 128 * model.p.regionCell : 128 * model.p.localCell) / ex) * w);
            Vector2 c = Place;
            var at = new Vector2(mapRect.x + (float)((c.x - q.x0) / ex) * w, mapRect.yMax - (float)((c.y - q.z0) / ez) * h);
            Handles.DrawSolidRectangleWithOutline(new Rect(at.x - bx * 0.5f, at.y - bx * 0.5f, bx, bx), Color.clear, Color.white);
        }

        var e = Event.current;
        if (e.isMouse || e.type == EventType.MouseMove) hover = mapRect.Contains(e.mousePosition) ? e.mousePosition : (Vector2?)null;
        if (hover.HasValue)
        {
            double mx = q.x0 + (hover.Value.x - mapRect.x) / w * ex, mz = q.z0 + (mapRect.yMax - hover.Value.y) / h * ez;
            int i = Mathf.Clamp((int)((mx - q.x0) / q.cell), 0, q.nx - 1), j = Mathf.Clamp((int)((mz - q.z0) / q.cell), 0, q.nz - 1);
            var s = shown.samples[j * q.nx + i];
            string strong = shown.longTerm != null ? $"   long-term strong wind {shown.longTerm[j * q.nx + i].x:F1} m/s" : "";
            string sky = "";
            var of = q.given ?? shown.state;
            if (of.weather != null)
            {
                var a = WeatherRules.Point(of.weather, q.model.frame.UV(mx, mz), s.ground, q.model.frame.Latitude(mz), s.world.magnitude);
                sky = $"\n{a.kind}: {a.temperature:F0} deg C (dew point {a.dewPoint:F0}), humidity {a.humidity:P0}, cover {a.cover:P0}, {a.millimetres:F1} mm/h, thunder {a.thunder:P0}, fog {a.fog:P0}, dust {a.dust:P0}, snow {a.snowDepth:F0} cm";
            }
            GUI.Box(new Rect(mapRect.x + 6, mapRect.yMax - 76, 620, 70),
                $"{mx / 1000:F1}, {mz / 1000:F1} km   ground {s.ground:F0} m   {(s.roughness < -0.5f ? "sea" : "land")}{strong}\n" +
                $"wind {s.Speed:F1} m/s (region {s.region.magnitude:F1}, world {s.world.magnitude:F1})   up {s.velocity.y:+0.0;-0.0}   turbulence {s.turbulence:P0}\n" +
                $"pressure {s.pressure:F2}   storm {s.storm:P0}   moisture {s.moisture:P0}   shelter {s.shelter:P0}" + sky, EditorStyles.helpBox);
            if (e.type == EventType.MouseDown && e.button == 0 && q.layer != WindLayer.Local)
            {
                SetPlace(new Vector2((float)(mx / model.frame.WidthM), (float)(mz / model.frame.HeightM)));
                e.Use();
            }
        }

        var (lo, hi, unit) = WindMapPainter.Range(view, q.layer);
        for (int k = 0; k < 60; k++) EditorGUI.DrawRect(new Rect(legend.x + 60 + k * 4, legend.y + 4, 4, 12), WindMapPainter.LegendColor(view, k / 59f));
        GUI.Label(new Rect(legend.x + 4, legend.y + 1, 56, 18), lo.ToString("0.#"), EditorStyles.miniLabel);
        GUI.Label(new Rect(legend.x + 306, legend.y + 1, 160, 18), hi.ToString("0.#") + " " + unit, EditorStyles.miniLabel);
        GUI.Label(new Rect(legend.x + 4, legend.y + 20, legend.width, 18),
            $"{ex / 1000:F0} x {ez / 1000:F0} km, north up.  {(q.layer == WindLayer.Local ? "" : "Click to choose the place (Region, Local and WindLab show it).  ")}{shown.windMs:F0} ms per update ({shown.weatherMs:F1} the weather), off the main thread",
            EditorStyles.miniLabel);
    }
}
