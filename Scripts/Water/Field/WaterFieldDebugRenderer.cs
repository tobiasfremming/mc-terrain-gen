using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Debug look of the unified water field (Shaders/Water/Field/WaterFieldDebug.shader): the water surface and the fall
// curtains drawn procedurally straight from the sim's buffers (Graphics.RenderPrimitives, no mesh, no readback), over
// a square of columns within drawRadius of the camera. Port of the spike's renderer. The real look is
// WaterFieldSurfaceRenderer (Launch adds it); these tiles draw only with drawTiles (off by default; tilesKey F12 in the
// labs swaps between the two). This component also holds the lab controls, the HUD and the queued start lakes.
// The curtains are not drawn while WaterFieldFalls (the fall sheets, Launch adds it) is enabled.
//
// labControls (the labs turn it on): K adds a spring where you look (springRate, 0.2 m^3/s), J toggles rain
// (RainAt = rainMmPerHour everywhere, 50 mm/h), H toggles fast-forward; the HUD line shows awake tiles, the field's
// GPU ms per frame (WaterField's CustomSampler recorder) and volume / drained / sourced. TerrainDigger's R digs, and
// the field rebuilds the dug columns by itself. warmUpSeconds fast-forwards that much water time once the window is
// built, so springs have run before the first look.
[RequireComponent(typeof(WaterField))]
public sealed class WaterFieldDebugRenderer : MonoBehaviour
{
    public const string ShaderName = "MarchingCubes/Water/FieldDebug";
    public const string SimPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute";
    public const string ColumnsPath = "Assets/TerrainGen/Shaders/Water/Field/WaterColumns.compute";

    public Shader shader;
    [Tooltip("Columns within this distance (m) of the camera are drawn.")]
    public float drawRadius = 160f;
    public Color shallow = new Color(0.25f, 0.45f, 0.42f, 1f), deep = new Color(0.03f, 0.12f, 0.16f, 1f);

    [Header("Lab controls")]
    public bool labControls;
    public bool showHud = true;
    public KeyCode springKey = KeyCode.K, rainKey = KeyCode.J, fastKey = KeyCode.H;
    [Tooltip("Draw the debug tiles (and curtains). Off: only WaterFieldSurfaceRenderer draws the water.")]
    public bool drawTiles;
    [Tooltip("Lab key: swap between the debug tiles and the surface renderer.")]
    public KeyCode tilesKey = KeyCode.F12;
    public float springRate = 0.2f;
    public float rainMmPerHour = 50f;
    [Tooltip("Water seconds fast-forwarded once the window is built (0: none).")]
    public float warmUpSeconds;
    public float hudY = 80f;
    [Tooltip("Start lakes are filled one after another within this many ms per frame (at least one lake per frame).")]
    public float lakeFillBudgetMs = 4f;

    WaterField _field;
    Material _surf, _curtain;
    WaterFieldSim _bound, _boundMat;
    bool _raining, _warmed, _warming;
    string _hud;
    float _hudAt;
    GUIStyle _style;

    public WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());
    public bool Raining => _raining;

    // A GameObject with a WaterField (window `window` m centred on `centre`, begun), this renderer (tiles only with
    // debugTiles) and, unless debugTiles, the surface renderer (surfaceShader / cornersShader: null = by name / path), plus
    // the fall sheets (WaterFieldFalls, enabled with fallSheets).
    public static WaterFieldDebugRenderer Launch(Transform parent, Vector3 centre, float window, ComputeShader sim, ComputeShader columns, Shader shader,
                                                 bool debugTiles = false, Shader surfaceShader = null, ComputeShader cornersShader = null,
                                                 bool fallSheets = true)
    {
#if UNITY_EDITOR
        if (sim == null) sim = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(SimPath);
        if (columns == null) columns = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(ColumnsPath);
#endif
        if (shader == null) shader = Shader.Find(ShaderName);
        var go = new GameObject("Water field");
        if (parent != null) go.transform.SetParent(parent, false);
        var wf = go.AddComponent<WaterField>();
        wf.windowSize = window;
        wf.simShader = sim;
        wf.columnsShader = columns;
        var mcm = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        if (mcm != null) wf.densityShader = mcm.densityCompute;
        var r = go.AddComponent<WaterFieldDebugRenderer>();
        r.shader = shader;
        var s = go.AddComponent<WaterFieldSurfaceRenderer>();
        s.shader = surfaceShader;
        s.cornersShader = cornersShader;
        r.SetTiles(debugTiles);
        go.AddComponent<WaterFieldFalls>().enabled = fallSheets;
        wf.Begin(centre);
        return r;
    }

    void Awake() => _field = GetComponent<WaterField>();

    void OnDestroy()
    {
        Kill(_surf);
        Kill(_curtain);
    }
    static void Kill(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }


    // After WaterField.Update has recorded this frame's steps.
    void LateUpdate()
    {
        if (Field == null) return;
        FillQueuedStep(lakeFillBudgetMs);
        TrackSim();
        if (labControls) Controls();
        if (drawTiles) Draw();
    }

    // Start lakes: the labs queue (seed, level) pairs; once the window is built they are flooded with
    // WaterField.FillBasin (before the warm-up runs). A seed on an island top or in rock is resolved by FillBasin itself (no blind lower retry: it could flood a cavity under a shallow pool);
    // lakes outside the window are dropped. The queue is emptied on the first frame the window is Ready.
    readonly List<(Vector3 seed, float level, float radius)> _fills = new List<(Vector3, float, float)>();
    public void QueueLake(Vector3 seed, float level, float maxRadius = float.PositiveInfinity) { _fills.Add((seed, level, maxRadius)); }
    public void ClearQueuedLakes() { _fills.Clear(); }

    // Fills queued lakes in order, always at least one, until budgetMs has passed; true once the queue is empty (the
    // summary line is logged then). Nothing happens before the window is Ready.
    int _fillN, _fillCapped, _fillSkipped;
    double _fillTotal;
    readonly System.Text.StringBuilder _fillLog = new System.Text.StringBuilder();
    internal bool FillQueuedStep(float budgetMs)
    {
        var f = _field != null ? _field : Field;
        if (_fills.Count == 0) return true;
        if (f == null || !f.Ready) return false;
        if (_fillTotalCount == 0) { _fillTotalCount = _fills.Count; _fillN = _fillCapped = _fillSkipped = 0; _fillTotal = 0; _fillLog.Clear(); _filled.Clear(); }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var (seed, level, radius) = _fills[0];
            _fills.RemoveAt(0);
            double a = f.FillBasin(seed, level, radius);   // islands and rock seeds are handled by FillBasin's own 5 x 5 search
            var rep = f.LastFill;
            if (a > 0) { _fillTotal += a; _fillN++; }
            // a seed outside the window (or with no cell) was not searched: skipped, not capped (it read "leaks at X, capped
            // at X (spill at (0, 0, 0))" before, and counted as capped)
            if (rep.skipped != null) _fillSkipped++;
            else if (!rep.holds) _fillCapped++;
            if (rep.startCell >= 0) _filled.Add(rep);
            _fillLog.Append($"\n  seed {seed} r {radius:F0}: requested {rep.requested:F2}, " +
                            (rep.skipped != null ? $"skipped ({rep.skipped})" : rep.holds ? "holds" : $"leaks at {rep.escape:F2}, capped at {rep.used:F2} (spill at {rep.spillAt})") +
                            $", {a:F0} m3");
        } while (_fills.Count > 0 && sw.Elapsed.TotalMilliseconds < budgetMs);
        if (_fills.Count > 0) return false;
        Debug.Log($"[WaterField] start lakes: {_fillN} of {_fillTotalCount} filled, {_fillCapped} capped under their design level, {_fillSkipped} skipped (no sim, outside the window, its tile not built, or no open cell at the seed), {_fillTotal:F0} m3 (with the pressure head: cells under rock below the level are filled to it){_fillLog}");
        _fillTotalCount = 0;
        return true;
    }
    int _fillTotalCount;

    // The warm-up waits for the start lakes: it may start once the queue is empty.
    internal bool WarmupMayStart() => _fills.Count == 0;

    // The start lakes' fill reports, for the settled-level log after the warm-up (LogSettledLakes).
    readonly List<WaterField.FillReport> _filled = new List<WaterField.FillReport>();

    // Per start lake: the requested and filled levels against the surface at its start cell now (a sync readback).
    public void LogSettledLakes()
    {
        var f = _field;
        if (f == null || f.Sim == null || _filled.Count == 0) return;
        var d = f.Sim.ReadDepthNow();
        var sb = new System.Text.StringBuilder();
        foreach (var rep in _filled)
        {
            if (rep.startCell < 0 || rep.startCell >= d.Length) continue;
            float s = f.Sim.SurfaceOf(rep.startCell, d[rep.startCell]);
            sb.Append($"\n  start {rep.start}: requested {rep.requested:F2}, filled {rep.used:F2}, now {s:F2} ({s - rep.requested:+0.00;-0.00} m)");
        }
        Debug.Log($"[WaterField] start lakes after {f.SimTime:F0} s of water time:{sb}");
    }

    void Controls()
    {
        var f = _field;
        if (Input.GetKeyDown(fastKey)) { f.FastForward = !f.FastForward; _warming = false; }
        if (Input.GetKeyDown(rainKey)) SetRain(!_raining);
        if (Input.GetKeyDown(springKey)) SpringWhereYouLook();
        if (Input.GetKeyDown(tilesKey)) SetTiles(!drawTiles);
        if (warmUpSeconds > 0f && !_warmed && f.Ready && _bound == f.Sim && WarmupMayStart())
        {
            if (!_warming) { _warming = true; _warmStart = f.SimTime; f.FastForward = true; }
            else if (f.SimTime - _warmStart >= warmUpSeconds) { _warmed = true; _warming = false; f.FastForward = false; LogSettledLakes(); }
        }
    }
    double _warmStart;

    // Tiles on: the surface renderer (if any) is off, and the other way round.
    public void SetTiles(bool on)
    {
        drawTiles = on;
        var s = GetComponent<WaterFieldSurfaceRenderer>();
        if (s != null) s.enabled = !on;
    }

    public void SetRain(bool on)
    {
        _raining = on;
        float rate = rainMmPerHour / 1000f / 3600f;
        Field.RainAt = on ? (p => rate) : (System.Func<Vector3, float>)null;
    }

    // K: a spring on the ground where the camera looks (300 m).
    public int SpringWhereYouLook()
    {
        var cam = Camera.main;
        if (cam == null) return -1;
        if (!Physics.Raycast(cam.transform.position, cam.transform.forward, out var hit, 300f, ~0, QueryTriggerInteraction.Ignore)) return -1;
        int id = Field.AddSpring(hit.point + hit.normal * 0.2f, springRate);
        Debug.Log(id >= 0 ? $"[WaterField] spring {id} at {hit.point}, {springRate} m3/s" : $"[WaterField] no spring at {hit.point} (outside the window or in rock)");
        return id;
    }

    // A new window (Begin again, a new sim): warm it up too.
    void TrackSim()
    {
        var sim = _field.Sim;
        if (sim == null || sim == _bound) return;
        _bound = sim;
        if (_warming) _field.FastForward = false;
        _warmed = _warming = false;
    }

    bool EnsureMaterials()
    {
        if (_surf != null) return true;
        if (shader == null) shader = Shader.Find(ShaderName);
        if (shader == null) { if (!_warned) Debug.LogError($"[WaterFieldDebugRenderer] shader {ShaderName} not found"); _warned = true; return false; }
        _surf = new Material(shader) { name = "WaterFieldDebug surface" };
        _curtain = new Material(shader) { name = "WaterFieldDebug curtains" };
        _curtain.SetFloat("_Mode", 1f);
        _boundMat = null;
        return true;
    }
    bool _warned;

    void Draw()
    {
        var sim = _field.Sim;
        var g = _field.Grid;
        if (sim == null || g == null || !EnsureMaterials()) return;
        if (sim != _boundMat)
        {
            foreach (var m in new[] { _surf, _curtain })
            {
                m.SetBuffer("_Floor", sim.FloorBuffer); m.SetBuffer("_Ceil", sim.CeilBuffer);
                m.SetBuffer("_Flags", sim.FlagsBuffer); m.SetBuffer("_Links", sim.LinksBuffer);
                m.SetBuffer("_Depth", sim.DepthBuffer); m.SetBuffer("_Flux", sim.FluxBuffer);
                m.SetBuffer("_Vel", sim.VelocityBuffer);
            }
            _boundMat = sim;
        }
        var cam = Camera.main;
        Vector3 vp = cam != null ? cam.transform.position : _field.Centre;
        float c = g.Cell;
        int side = Mathf.Clamp(Mathf.CeilToInt(2f * drawRadius / c), 1, g.N);
        int i0 = Mathf.Clamp(Mathf.FloorToInt((vp.x - g.Origin.x) / c) - side / 2, 0, g.N - side);
        int j0 = Mathf.Clamp(Mathf.FloorToInt((vp.z - g.Origin.z) / c) - side / 2, 0, g.N - side);
        int L = WaterColumns.Layers;
        foreach (var m in new[] { _surf, _curtain })
        {
            m.SetInt("_N", g.N); m.SetInt("_L", L);
            m.SetInt("_I0", i0); m.SetInt("_J0", j0); m.SetInt("_W", side);
            m.SetFloat("_Cell", c); m.SetFloat("_FallDrop", 1.5f * c);
            m.SetVector("_Origin", g.Origin);
            m.SetColor("_Shallow", shallow); m.SetColor("_Deep", deep);
        }
        float y0 = g.Origin.y, y1 = g.ScanTop;
        var bounds = new Bounds(new Vector3(g.Origin.x + (i0 + 0.5f * side) * c, 0.5f * (y0 + y1), g.Origin.z + (j0 + 0.5f * side) * c),
                                new Vector3(side * c, y1 - y0 + 10f, side * c));
        int count = side * side * L;
        var rp = new RenderParams(_surf) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
        Graphics.RenderPrimitives(rp, MeshTopology.Triangles, count * 6, 1);
        var falls = GetComponent<WaterFieldFalls>();
        if (falls != null && falls.enabled) return;   // the fall sheets draw the falls
        var rc = new RenderParams(_curtain) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
        Graphics.RenderPrimitives(rc, MeshTopology.Triangles, count * 4 * 6, 1);
    }

    public string HudLine()
    {
        var f = Field;
        if (f == null || f.Sim == null) return "Water field: not running";
        string build = f.Ready ? "" : $", building {f.TileCount - f.PendingTiles}/{f.TileCount} tiles";
        return $"Water field: {f.AwakeTiles}/{f.TileCount} tiles awake{build}, GPU {f.GpuMsPerFrame:F2} ms/frame ({f.StepsLastFrame} steps), " +
               $"volume {f.Volume:F0} m3, drained {f.Drained:F0}, sourced {f.Sourced:F0}, {f.SpringCount} springs" +
               (f.PointAsksDropped > 0 ? $", {f.PointAsksDropped} point asks DROPPED" : "") +
               (_raining ? $", rain {rainMmPerHour:F0} mm/h" : "") + (f.FastForward ? (_warming ? ", WARM-UP" : ", FAST") : "") +
               $"   [{springKey} spring, {rainKey} rain, {fastKey} fast, {tilesKey} {(drawTiles ? "surface" : "debug tiles")}, R dig]";
    }

    void OnGUI()
    {
        if (!labControls || !showHud) return;
        if (_hud == null || Time.unscaledTime >= _hudAt) { _hud = HudLine(); _hudAt = Time.unscaledTime + 0.25f; }
        _style ??= new GUIStyle(GUI.skin.label) { fontSize = 14 };
        Color old = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.Label(new Rect(11, hudY + 1, 1600, 24), _hud, _style);
        GUI.color = old;
        GUI.Label(new Rect(10, hudY, 1600, 24), _hud, _style);
    }
}
