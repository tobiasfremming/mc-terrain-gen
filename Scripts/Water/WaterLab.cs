using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// The water look scene's driver (Scenes/WaterLab.unity, built by WaterLabSceneBuilder). On Play it places
// water on the generated terrain from point queries on the density field - nothing is placed by hand.
//
// Poured water (Task 12d, the default): with pourWater on, every WaterPourSource in `pourSources` (the builder makes
// one per carved basin of WaterLabCaves.asset) is POURED - its volume runs downhill and fills whatever depressions
// it meets (WaterPour, fill-spill-merge), nearest to the player first; a later source never registers water
// overlapping an earlier one's lakes; sources whose squares overlap share one ground grid. With pour sources the
// basin search below never runs. The player then lands on the shore of the nearest body. With no lake deep enough a
// source logs where the water went (ran off, or spread shallow). The basin search below is the fallback (pourWater
// off, or no sources) and stays for bodies that want a fixed basin.
//
// Finding the water: F5 / F6 go to the next / previous body (all of them, poured or searched), with a label
// "Water i/N: name, size, depth" at the top left; F10 toggles a beacon (a tall faint line) over every body; the
// gizmos mark each body in the Scene view. F9 shows the pours' spill paths.
//
//   Lake        candidates: the 64 ground points sampled in a 400 m square around the origin (stratified 8 x 8,
//               jittered by `seed`), lowest first, each settled downhill to its local minimum (4 m steps). A
//               candidate holds a lake when its basin is closed: the spill level (WaterFlood.FindSpillLevel, the
//               lowest level whose fill leaks, bisected to 5 cm on a 1.5 m search grid) gives
//               level = min(ground + lakeDepth, spill - SpillMargin), and the final 0.75 m fill at that level must
//               not leak (if it does, the spill is searched again on the fine grid). Under minContainedDepth (1 m)
//               of water the candidate is rejected and the next tried. Radii 25 m x 18 m bound the fill (3 x the
//               radius), preset SurfaceLake.
//   Black pool  the next candidate at least lake radius + pool radius + 20 m from the lake and outside its water,
//               the same way with radius 8 m and poolDepth; preset CaveLake - the two presets side by side.
//   Sea         (Task 12c) the same on a second sample square (seaSearchSize, centred on seaSearchCentre, away
//               from the lake): the first basin whose contained water (up to seaMaxDepth deep) is at least
//               seaMinExtent wide, else the widest contained one (with a warning); never a leaked fill.
//               Preset Ocean (the swell).
//   Stream      (Task 13) F7 / F8 are reserved for the stream head and the waterfall foot; they do nothing yet.
//
// Keys: F5 / F6 next / previous water body (teleport the player to its shore, facing the water), F10 beacons, F9
// spill paths. World-generic placement code; the lab itself is a flat world, up = +Y.
//
// Water field (useWaterField, the default): the live water field (WaterField + WaterFieldSurfaceRenderer, a 512 m window
// on the origin) replaces the old water: the pours, the river ribbons and falls and the geysers are not built (the
// code stays; turn useWaterField off for them). Springs (riverSpringRate) sit at the baked rivers' natural heads and
// the water finds the lakes itself. F5 / F6 go to the baked lakes' shores, F7 to the next spring, F8 to the next fall;
// K spring where you look, J rain, H fast-forward, F12 debug tiles / surface, R digs (TerrainDigger) and the water follows.
//
// Ripples (Task 12b, the Fly way): the player gets a WaterRippleEmitter (wading makes a wake), and a left click
// or R drops a full ripple (gain 1) where the view ray (the screen centre while the cursor is locked) meets the
// water.
public class WaterLab : MonoBehaviour
{
    public WaterPreset surfaceLake;
    public WaterPreset caveLake;

    [Header("Placement")]
    public int seed = 1;
    public float squareSize = 400f;
    public int sampleCount = 64;
    public float lakeDepth = 3f;
    public Vector2 lakeRadii = new Vector2(25f, 18f);
    public float poolRadius = 8f;
    public float poolDepth = 2f;
    [Tooltip("A basin must hold at least this much water (m) at its centre below its spill level, or the next candidate is tried.")]
    public float minContainedDepth = 1f;
    [Tooltip("Walk each site downhill to the local minimum before levelling the water (keeps the ellipse in a basin).")]
    public bool settleToLocalMinimum = true;
    public bool spawnAtLakeOnStart = true;
    [Tooltip("Flood-fill each body's basin from its centre (WaterFlood) instead of drawing the authored ellipse.")]
    public bool floodFill = true;

    [Header("Sea (Task 12c)")]
    public WaterPreset ocean;
    public bool spawnSea = true;
    public Vector3 seaSearchCentre = new Vector3(800f, 0f, 0f);
    public float seaSearchSize = 600f;
    [Tooltip("Deepest the sea may be at its centre (m); its basin's spill level usually caps it first.")]
    public float seaMaxDepth = 30f;
    [Tooltip("Half-size (m) of the sea's fill grid.")]
    public float seaExtent = 200f;
    public float seaCellSize = 2f;
    [Tooltip("Search grid cell (m) for the sea's spill level (the final fill uses seaCellSize).")]
    public float seaSearchCellSize = 4f;
    [Tooltip("Wanted width (m) of the sea; the widest contained basin is used when none is this wide.")]
    public float seaMinExtent = 300f;
    public int seaMaxCandidates = 6;

    [Header("Poured water (Task 12d)")]
    [Tooltip("Place the lake, pool and sea by pouring water from the sources below (fill-spill-merge) instead of the basin search.")]
    public bool pourWater = true;
    [Tooltip("The pour sources (one per basin), poured nearest to the player first. Empty: the WaterPourSource children are used.")]
    public List<WaterPourSource> pourSources = new List<WaterPourSource>();
    public KeyCode spillLinesKey = KeyCode.F9;
    [Tooltip("Most columns a shared ground grid may have; sources share a grid only when it costs at most 1.25x their own grids (WaterPourSource.PlanGrids).")]
    public int sharedGridMaxCells = 250000;

    [Header("Keys")]
    public KeyCode nextWaterKey = KeyCode.F5;
    public KeyCode prevWaterKey = KeyCode.F6;
    public KeyCode beaconKey = KeyCode.F10;
    [Tooltip("Height (m) of the F10 beacons above the water.")]
    public float beaconHeight = 60f;
    public KeyCode streamHeadKey = KeyCode.F7;      // Task 13: next river
    public KeyCode waterfallFootKey = KeyCode.F8;   // Task 13: next waterfall
    public KeyCode geyserKey = KeyCode.F11;         // next geyser
    public KeyCode eruptKey = KeyCode.G;            // the nearest geyser erupts now

    [Header("Rivers, falls, geysers (Task 13)")]
    public WaterRivers rivers;
    public List<WaterGeyser> geysers = new List<WaterGeyser>();
    public KeyCode rippleKey = KeyCode.R;

    [Header("Water field (unified water sim, Phase 1)")]
    public bool useWaterField = true;
    public ComputeShader waterFieldSim, waterFieldColumns;
    public Shader waterFieldShader;
    [Tooltip("The water field's surface (null: by name / path).")]
    public Shader waterSurfaceShader;
    public ComputeShader waterCornersShader;
    [Tooltip("Start with the water field's debug tiles instead of the surface renderer (F12 swaps them in play).")]
    public bool debugTiles;
    [Tooltip("Fall sheets (WaterFieldFalls) where the field's water drops over a lip: sheet, spray, splash, mist.")]
    public bool fallSheets = true;
    public float waterFieldWindow = 512f;
    [Tooltip("m^3/s of each spring at a baked river's natural head.")]
    public float riverSpringRate = 0.3f;
    public float waterFieldWarmUp = 60f;


    public struct Sites
    {
        public bool valid;
        public Vector3 lakeGround;   // ground under the lake centre
        public float lakeLevel;
        public float lakeSpill;      // the level at which the lake's basin leaks (+Infinity: not within the search)
        public WaterFootprint lakeFootprint;   // the final fill at lakeLevel (never leaked)
        public bool hasPool;
        public Vector3 poolGround;
        public float poolLevel;
        public float poolSpill;
        public WaterFootprint poolFootprint;
        public Vector3 highest;      // the highest sample: the stream head of Task 13
        public int lakeCandidates, poolCandidates;   // low points tried
    }

    // FindSitesRoutine's output (an iterator cannot return a struct).
    public sealed class SitesResult { public Sites sites; }

    // A basin that holds water: its ground (the seed), level, spill level and final fill.
    public struct Basin
    {
        public Vector3 ground;
        public float level;
        public float spill;
        public WaterFootprint footprint;
        public float Width => footprint != null && footprint.wetCount > 0
            ? Mathf.Max(footprint.boundsMax.x - footprint.boundsMin.x, footprint.boundsMax.y - footprint.boundsMin.y) : 0f;
    }

    public const float SpillMargin = 0.15f;      // the water stops this far under its spill level
    public const float SpillTolerance = 0.05f;   // bisection precision of the spill level
    public const float SearchCellSize = 1.5f;    // spill search grid for the lake and pool (final fill: 0.75 m)
    public const int MaxCandidates = 12;         // low points tried per body

    public Sites LastSites { get; private set; }

    DensityField _field;
    int _lakeId = -1, _poolId = -1, _seaId = -1;
    WaterFootprint _lakeFootprint, _poolFootprint, _seaFootprint;

    // Every water body the lab placed, for F5 / F6, the label, the beacons and the gizmos.
    public struct LabBody
    {
        public string name;
        public WaterBodyDesc desc;
        public float width, depth;
    }
    readonly List<LabBody> _bodies = new List<LabBody>();
    public IReadOnlyList<LabBody> Bodies => _bodies;
    int _current = -1;
    string _label;          // the OnGUI line, rebuilt only when the current body or the list changes
    GUIStyle _labelStyle;
    PourJob _job;           // the shared grid's ground workers (stopped on disable)
    readonly List<GameObject> _beacons = new List<GameObject>();
    Material _beaconMat;
    readonly List<Vector3> _samples = new List<Vector3>();

    // The old water is not built in water field mode: WaterRivers and the geysers are switched off before their Start.
    void Awake()
    {
        if (!useWaterField) return;
        if (rivers != null) rivers.enabled = false;
        foreach (var g in geysers) if (g != null) g.gameObject.SetActive(false);
    }

    IEnumerator Start()
    {
        // the chunk manager publishes its field in Awake/OnEnable; wait a frame in case it is late
        for (int i = 0; i < 30 && FieldNow() == null; i++) yield return null;
        _field = FieldNow();
        if (_field == null) { Debug.LogWarning("[WaterLab] No density field (MCChunkManager) in the scene."); yield break; }
        if (useWaterField) { FieldStart(); yield break; }

        if (pourWater)
        {
            var sources = PourSources();
            if (sources.Count > 0)
            {
                yield return PourStart(sources);   // the basin search below never runs with pour sources
                yield break;
            }
            Debug.Log("[WaterLab] pourWater is on but there are no WaterPourSources: falling back to the basin search.");
        }

        _samples.Clear();
        // one candidate per frame (each is a spill search plus a fill): no long stall on Play
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = new SitesResult();
        yield return FindSitesRoutine(_field, Vector3.zero, seed, squareSize, sampleCount, lakeDepth, lakeRadii.x, poolRadius, poolDepth,
                                      settleToLocalMinimum, _samples, minContainedDepth, result);
        watch.Stop();
        var sites = result.sites;
        LastSites = sites;
        Debug.Log($"[WaterLab] Basin search: {sites.lakeCandidates} lake + {sites.poolCandidates} pool candidates, {watch.ElapsedMilliseconds} ms (over several frames).");
        if (!sites.valid)
        {
            Debug.LogWarning($"[WaterLab] No closed basin in the {squareSize} m sample square holds {minContainedDepth} m of water " +
                             $"({MaxCandidates} low points tried, seed {seed}): no lake. Try another seed or a larger square.");
            yield break;
        }

        var water = WaterSystem.GetOrCreate();
        var lake = new WaterBodyDesc
        {
            centre = sites.lakeGround, up = Vector3.up, radii = lakeRadii, level = sites.lakeLevel, preset = surfaceLake,
        };
        _lakeFootprint = floodFill ? sites.lakeFootprint : null;
        lake.footprint = _lakeFootprint;
        _lakeId = water.Register(lake);
        AddBody("Lake (searched)", lake, FootprintWidth(sites.lakeFootprint, 2f * lakeRadii.x), sites.lakeLevel - sites.lakeGround.y);
        if (sites.hasPool)
        {
            var pool = new WaterBodyDesc
            {
                centre = sites.poolGround, up = Vector3.up, radii = new Vector2(poolRadius, poolRadius), level = sites.poolLevel, preset = caveLake,
            };
            _poolFootprint = floodFill ? sites.poolFootprint : null;
            pool.footprint = _poolFootprint;
            _poolId = water.Register(pool);
            AddBody("Black pool (searched)", pool, FootprintWidth(sites.poolFootprint, 2f * poolRadius), sites.poolLevel - sites.poolGround.y);
        }
        _current = 0;

        Debug.Log($"[WaterLab] Lake at {sites.lakeGround} level {sites.lakeLevel:F2} (spill {sites.lakeSpill:F2}, {sites.lakeFootprint.wetCount} wet cells)" +
                  (sites.hasPool ? $"; black pool at {sites.poolGround} level {sites.poolLevel:F2} (spill {sites.poolSpill:F2})" : "; no pool site") +
                  $". {nextWaterKey}/{prevWaterKey} next/previous water, {beaconKey} beacons, click/{rippleKey} ripple, {streamHeadKey} river, {waterfallFootKey} waterfall, {geyserKey} geyser, {eruptKey} erupt.");
        if (spawnAtLakeOnStart) GoToShore(sites.lakeGround, sites.lakeLevel, lakeRadii.x, _lakeFootprint, Vector3.right);
        SetUpRipples();

        if (spawnSea && ocean != null) yield return PlaceSea(water);
    }

    // The pour sources: the list, else the WaterPourSource children; active ones, nearest to the player first.
    List<WaterPourSource> PourSources()
    {
        var list = new List<WaterPourSource>();
        foreach (var p in pourSources) if (p != null && p.isActiveAndEnabled && !list.Contains(p)) list.Add(p);
        if (list.Count == 0)
            foreach (var p in GetComponentsInChildren<WaterPourSource>()) if (p.isActiveAndEnabled) list.Add(p);
        Vector3 from = PlayerPosition();
        list.Sort((a, b) => HorizontalDistance(a.transform.position, from).CompareTo(HorizontalDistance(b.transform.position, from)));
        return list;
    }

    Vector3 PlayerPosition()
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        return ctrl != null ? ctrl.transform.position : Vector3.zero;
    }

    static float HorizontalDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

    // Task 12d: pour every source (nearest first; each excludes the water before it; overlapping squares share one
    // ground grid), then put the player on the shore of the nearest body.
    IEnumerator PourStart(List<WaterPourSource> sources)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var taken = new List<WaterFootprint>();
        if (!spawnSea) sources.RemoveAll(p => p.preset != null && p.preset == ocean);

        // shared ground grids only where sharing pays (WaterPourSource.PlanGrids); sampled once per group
        var gridOf = new Dictionary<WaterPourSource, PourHeightGrid>();
        foreach (var group in WaterPourSource.PlanGrids(sources, sharedGridMaxCells))
        {
            if (group.grid == null) continue;
            var gw = System.Diagnostics.Stopwatch.StartNew();
            _job = new PourJob();
            var it = WaterPour.SampleGroundRoutine(_field, group.grid, group.members[0].Settings(), true, _job);
            while (it.MoveNext()) yield return null;
            var g = group.grid;
            Debug.Log($"[WaterLab] Shared ground grid for {group.members.Count} pour sources ({string.Join(", ", group.members.ConvertAll(m => m.name))}): " +
                      $"{g.nx}x{g.nz} cells of {g.cellSize:F2} m = {g.Count} columns (apart: {group.ownColumns}; " +
                      $"{g.windowColumns} windowed + {g.fullColumns} full scans), {gw.ElapsedMilliseconds} ms.");
            foreach (var m in group.members) gridOf[m] = g;
        }

        SetUpRipples();
        var summary = new System.Text.StringBuilder();
        foreach (var src in sources)
        {
            gridOf.TryGetValue(src, out var grid);
            yield return src.PourRoutine(_field, taken, grid);
            Take(src, taken);
            string label = src.name.StartsWith("Pour: ") ? src.name.Substring(6) : src.name;
            for (int k = 0; k < src.Registered.Count; k++)
            {
                var lake = src.Registered[k];
                AddBody(k == 0 ? label : $"{label} ({k + 1})", lake.ToDesc(src.preset), lake.Width, lake.maxDepth);
            }
            if (summary.Length > 0) summary.Append("; ");
            var main = src.MainLake;
            summary.Append(main != null ? $"{label} {main.Width:F0} m wide, {main.maxDepth:F1} m deep{(main.drained ? " (open)" : "")}" : $"{label}: none");
        }

        // the nearest body's shore
        Vector3 from = PlayerPosition();
        int nearest = -1;
        for (int i = 0; i < _bodies.Count; i++)
            if (nearest < 0 || HorizontalDistance(_bodies[i].desc.SurfaceCentre, from) < HorizontalDistance(_bodies[nearest].desc.SurfaceCentre, from))
                nearest = i;
        if (spawnAtLakeOnStart && nearest >= 0) GoToBody(nearest);
        else if (spawnAtLakeOnStart && sources.Count > 0)
            PlacePlayer(sources[0].PouredAt + Vector3.up * 2f + Vector3.left * 6f, sources[0].PouredAt);
        if (rivers != null) rivers.ClipUnder(BodyDescs());   // no ribbon under the lakes' water
        watch.Stop();
        Debug.Log($"[WaterLab] Poured water from {sources.Count} source(s): {_bodies.Count} body(ies) - {summary}. {watch.ElapsedMilliseconds} ms in all. " +
                  $"{nextWaterKey}/{prevWaterKey} next/previous water, {beaconKey} beacons, {spillLinesKey} spill paths, click/{rippleKey} ripple.");
    }

    static void Take(WaterPourSource src, List<WaterFootprint> taken)
    {
        foreach (var l in src.Registered) if (l.footprint != null) taken.Add(l.footprint);
    }

    void ToggleSpillLines()
    {
        var sources = PourSources();
        bool on = !sources.Exists(p => p.SpillLinesShown);
        foreach (var p in sources) p.SetSpillLines(on);
    }

    static float FootprintWidth(WaterFootprint f, float fallback) => f != null && f.wetCount > 0
        ? Mathf.Max(f.boundsMax.x - f.boundsMin.x, f.boundsMax.y - f.boundsMin.y) : fallback;

    void AddBody(string name, WaterBodyDesc desc, float width, float depth)
    {
        _bodies.Add(new LabBody { name = name, desc = desc, width = width, depth = depth });
        UpdateLabel();
        if (_beacons.Count > 0) SetBeacons(true);   // keep the beacons in step
    }

    // The body's shore: the first of the four directions with a real shore, else a raised spawn.
    // The body's shore (the first of the four directions with a real shore, else a raised spawn), facing the
    // middle of the water and looking ViewPitch down. If the terrain under the spot is not meshed yet (no collider),
    // the player is held there (CharacterGravity's hold, stretched meanwhile, as CaveLab does) and placed again once
    // it is, so the view settles on the real ground.
    void GoToBody(int index)
    {
        if (index < 0 || index >= _bodies.Count || _field == null) return;
        _current = index;
        UpdateLabel();
        var b = _bodies[index];
        var d = b.desc;
        float radius = 0.5f * Mathf.Max(1f, b.width);
        Vector3 middle = BodyMiddle(d);
        Vector3 pos = default;
        bool found = false;
        Vector3[] dirs = { Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        foreach (var dir in dirs)
            if (d.footprint != null && FindShore(_field, d.footprint, d.level, dir, out _, out bool raised) && !raised)
            { pos = ShorePosition(d.SurfaceCentre, d.level, radius, d.footprint, dir); found = true; break; }
        if (!found) pos = ShorePosition(d.SurfaceCentre, d.level, radius, d.footprint, Vector3.right);
        if (_settle != null) StopCoroutine(_settle);
        _settle = StartCoroutine(PlaceAndSettle(pos, middle));
    }

    public const float ViewPitch = 8f;          // degrees down when arriving at a body
    public const float SettleTimeout = 12f;     // seconds to wait for the ground under a spawn to be meshed
    Coroutine _settle;

    // The middle of the water: the centre of the footprint's wet bounds on the surface plane (else SurfaceCentre).
    static Vector3 BodyMiddle(in WaterBodyDesc d)
    {
        var f = d.footprint;
        if (f == null || f.wetCount == 0) return d.SurfaceCentre;
        Vector2 m = 0.5f * (f.boundsMin + f.boundsMax);
        return f.PlaneToWorld(m.x, m.y);
    }

    IEnumerator PlaceAndSettle(Vector3 pos, Vector3 lookAt)
    {
        PlacePlayer(pos, lookAt);
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        var cg = ctrl != null ? ctrl.GetComponent<CharacterGravity>() : null;
        float savedHold = cg != null ? cg.maxHoldSeconds : 0f;
        if (cg != null) cg.maxHoldSeconds = Mathf.Max(savedHold, SettleTimeout + 2f);   // no snap while the chunks stream in
        float start = Time.time;
        bool waited = false;
        while (Time.time - start < SettleTimeout && !Physics.Raycast(pos + Vector3.up * 0.5f, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
        {
            waited = true;
            yield return null;
        }
        if (waited) PlacePlayer(pos, lookAt);   // again, on the meshed ground
        if (cg != null) cg.maxHoldSeconds = savedHold;
        _settle = null;
    }

    int _riverIndex = -1, _fallIndex = -1, _geyserIndex = -1;

    // F7: the bank of the next river, 6 m beside its middle, looking at the water.
    void GoToRiver()
    {
        if (rivers == null || rivers.RiverMidpoints.Count == 0) { Debug.Log("[WaterLab] No rivers (bake the hydrology)."); return; }
        var bodies = BodyDescs();
        int count = rivers.hydrology.rivers.Count;
        for (int tries = 0; tries < count; tries++)
        {
            _riverIndex = (_riverIndex + 1) % count;
            if (!rivers.TryLowlandPoint(_riverIndex, bodies, out Vector3 p, out Vector3 flow, out float w)) continue;
            // a three-quarter view from above the bank: beside the river and a little downstream, looking back up it
            Vector3 side = Vector3.Cross(Vector3.up, flow);
            Vector3 spot = p + side * (0.5f * w + 14f) + flow * 10f;
            if (!GroundAt(_field, spot.x, spot.z, out float y)) y = p.y;
            Vector3 pos = new Vector3(spot.x, Mathf.Max(y, p.y) + 2.5f, spot.z);
            if (_settle != null) StopCoroutine(_settle);
            _settle = StartCoroutine(PlaceAndSettle(pos, p - flow * 15f));
            StartCoroutine(LookUpAt(p - flow * 15f));
            Debug.Log($"[WaterLab] River {_riverIndex + 1}/{count}: a calm reach, {w:F0} m wide.");
            return;
        }
        Debug.Log("[WaterLab] No calm river reach outside the lakes.");
    }

    float EstimateWidth(int r)
    {
        var h = rivers != null ? rivers.hydrology : null;
        if (h == null || r >= h.rivers.Count) return 4f;
        var w = h.rivers[r].width;
        return w[w.Length / 2];
    }

    // F8: 12 m out from the next waterfall's foot, looking at its middle.
    void GoToFall()
    {
        if (rivers == null || rivers.Falls.Count == 0) { Debug.Log("[WaterLab] No waterfalls in the hydrology."); return; }
        _fallIndex = (_fallIndex + 1) % rivers.Falls.Count;
        var f = rivers.Falls[_fallIndex];
        // a three-quarter view: out from the face and 45 degrees to the side, far enough for the whole height
        // (vertical field of view ~60 deg: the fall's height plus margin fits at ~1.1 x that distance)
        Vector3 away = f.foot - f.top; away.y = 0f;
        away = away.sqrMagnitude > 1e-4f ? away.normalized : Vector3.right;
        Vector3 side = Vector3.Cross(Vector3.up, away);
        float dist = Mathf.Clamp(1.1f * (f.drop + f.width) + 8f, 20f, 160f);
        Vector3 mid = 0.5f * (f.top + f.foot);
        Vector3 spot = f.foot + (away + side).normalized * dist;
        if (!GroundAt(_field, spot.x, spot.z, out float y)) y = f.foot.y;
        Vector3 pos = new Vector3(spot.x, Mathf.Max(y, f.foot.y) + 2f, spot.z);
        if (_settle != null) StopCoroutine(_settle);
        _settle = StartCoroutine(PlaceAndSettle(pos, mid));
        StartCoroutine(LookUpAt(mid));
        Debug.Log($"[WaterLab] Waterfall {_fallIndex + 1}/{rivers.Falls.Count}: {f.drop:F1} m drop.");
    }

    // F11: 15 m from the next geyser.
    void GoToGeyser()
    {
        if (geysers.Count == 0) { Debug.Log("[WaterLab] No geysers."); return; }
        _geyserIndex = (_geyserIndex + 1) % geysers.Count;
        var g = geysers[_geyserIndex];
        if (g == null) return;
        StandBeside(g.transform.position, 18f);
        StartCoroutine(LookUpAt(g.transform.position + Vector3.up * (0.4f * g.Height)));
        Debug.Log($"[WaterLab] Geyser {_geyserIndex + 1}/{geysers.Count}: every {g.Period:F0} s, ~{g.Height:F0} m. {eruptKey}: erupt now.");
    }

    // After the settle: look at the geyser's column, a little above the vent.
    IEnumerator LookUpAt(Vector3 target)
    {
        yield return null;
        while (_settle != null) yield return null;
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null) yield break;
        Vector3 eye = ctrl.transform.position + Vector3.up * 1.6f;
        Vector3 d = target - eye;
        float pitch = -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;   // + = down
        ctrl.SetPitch(pitch);
    }

    List<WaterBodyDesc> BodyDescs()
    {
        var list = new List<WaterBodyDesc>(_bodies.Count);
        foreach (var b in _bodies) list.Add(b.desc);
        return list;
    }

    void EruptNearest()
    {
        Vector3 p = PlayerPosition();
        WaterGeyser best = null;
        foreach (var g in geysers)
            if (g != null && (best == null || (g.transform.position - p).sqrMagnitude < (best.transform.position - p).sqrMagnitude)) best = g;
        if (best != null) best.Trigger();
    }

    // Stands on the ground `dist` m east of `target` (else the first free side), looking at it.
    void StandBeside(Vector3 target, float dist)
    {
        if (_field == null) return;
        Vector3[] dirs = { Vector3.right, Vector3.forward, Vector3.left, Vector3.back };
        foreach (var d in dirs)
        {
            Vector3 spot = target + d * dist;
            if (!GroundAt(_field, spot.x, spot.z, out float y)) continue;
            if (y < target.y - 0.5f) continue;   // in the water or below it: try another side
            if (_settle != null) StopCoroutine(_settle);
            _settle = StartCoroutine(PlaceAndSettle(new Vector3(spot.x, y + 2f, spot.z), target));
            return;
        }
        PlacePlayer(target + Vector3.up * 4f + Vector3.right * dist, target);
    }

    void CycleWater(int step)
    {
        if (_bodies.Count == 0) return;
        int next = _current < 0 ? (step > 0 ? 0 : _bodies.Count - 1) : ((_current + step) % _bodies.Count + _bodies.Count) % _bodies.Count;
        GoToBody(next);
    }

    // F10: a tall faint line over every body, seen from far away.
    void SetBeacons(bool on)
    {
        foreach (var g in _beacons) if (g != null) Destroy(g);
        _beacons.Clear();
        if (!on) return;
        if (_beaconMat == null)
        {
            var sh = Shader.Find("Sprites/Default");   // vertex colour and alpha; no fallback that would draw opaque white poles
            if (sh == null) { Debug.LogWarning("[WaterLab] Shader Sprites/Default not found: no beacons (the Scene-view gizmos still mark the water)."); return; }
            _beaconMat = new Material(sh);
        }
        foreach (var b in _bodies)
        {
            var go = new GameObject("Water beacon: " + b.name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = _beaconMat;
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            Vector3 c = b.desc.SurfaceCentre, up = b.desc.up;
            lr.SetPosition(0, c);
            lr.SetPosition(1, c + up * beaconHeight);
            lr.widthMultiplier = Mathf.Clamp(0.02f * b.width, 0.6f, 4f);
            lr.startColor = new Color(0.3f, 0.9f, 1f, 0.55f);
            lr.endColor = new Color(0.3f, 0.9f, 1f, 0f);
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _beacons.Add(go);
        }
    }

    void UpdateLabel()
    {
        if (_bodies.Count == 0) { _label = null; return; }
        int i = Mathf.Clamp(_current, 0, _bodies.Count - 1);
        var b = _bodies[i];
        _label = $"Water {i + 1}/{_bodies.Count}: {b.name}, {b.width:F0} m wide, {b.depth:F1} m deep   " +
                 $"[{nextWaterKey}/{prevWaterKey} next/prev, {beaconKey} beacons]";
    }

    // No allocation per call: the string is cached (UpdateLabel), the style made once.
    void OnGUI()
    {
        if (_label == null) return;
        _labelStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 14 };
        Color old = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.Label(new Rect(11, 9, 900, 24), _label, _labelStyle);
        GUI.color = old;
        GUI.Label(new Rect(10, 8, 900, 24), _label, _labelStyle);
    }

    void OnDrawGizmos()
    {
        foreach (var b in _bodies)
        {
            Vector3 c = b.desc.SurfaceCentre, up = b.desc.up;
            Gizmos.color = new Color(0.3f, 0.9f, 1f, 0.35f);
            Gizmos.DrawLine(c, c + up * beaconHeight);
            Gizmos.DrawWireSphere(c + up * beaconHeight, 2f);
        }
    }

    // The sea: the low points of its own square, lowest first; each candidate's basin is filled to just under its
    // spill level (at most seaMaxDepth deep). The first at least seaMinExtent wide wins, else the widest. One
    // candidate per frame (each costs a spill search on the coarse grid plus one fine fill).
    IEnumerator PlaceSea(WaterSystem water)
    {
        var pts = SampleGround(_field, seaSearchCentre, seed + 101, seaSearchSize, sampleCount);
        if (pts.Count == 0) { Debug.LogWarning("[WaterLab] No ground in the sea square."); yield break; }
        pts.Sort((a, b) => a.y.CompareTo(b.y));
        var radii = new Vector2(seaExtent, seaExtent) / WaterFlood.DefaultExtentPerRadius;
        var tried = new List<Vector3>();
        Basin best = default;
        bool found = false;
        int candidates = 0;
        for (int i = 0; i < pts.Count && candidates < seaMaxCandidates; i++)
        {
            Vector3 ground = settleToLocalMinimum ? SettleDownhill(_field, pts[i]) : pts[i];
            if (NearAny(tried, ground, 10f) || (found && best.footprint.Contains(ground))) continue;
            tried.Add(ground);
            candidates++;
            yield return null;
            if (!TryFillBasin(_field, ground, radii, seaMaxDepth, minContainedDepth, seaSearchCellSize, seaCellSize, seaExtent, out Basin basin))
                continue;
            if (!found || basin.Width > best.Width) { best = basin; found = true; }
            if (basin.Width >= seaMinExtent) break;
        }
        if (!found) { Debug.LogWarning($"[WaterLab] No closed basin in the sea square holds {minContainedDepth} m of water: no sea."); yield break; }
        if (best.Width < seaMinExtent)
            Debug.LogWarning($"[WaterLab] No contained sea basin is {seaMinExtent} m wide; using the widest ({best.Width:F0} m).");
        var sea = new WaterBodyDesc
        {
            centre = best.ground, up = Vector3.up, radii = radii, level = best.level, preset = ocean, footprint = best.footprint,
        };
        _seaFootprint = best.footprint;
        _seaId = water.Register(sea);
        AddBody("Sea (searched)", sea, best.Width, best.level - best.ground.y);
        Debug.Log($"[WaterLab] Sea at {best.ground} level {best.level:F2} (spill {best.spill:F2}), {best.footprint.wetCount} wet cells of {seaCellSize} m, " +
                  $"{best.Width:F0} m wide, swell {WaterOcean.Amplitude(sea):F2} m.");
    }

    // A ripple component (if the scene has none) and a wake emitter on the player.
    void SetUpRipples()
    {
        if (WaterRipples.Instance == null && FindFirstObjectByType<WaterRipples>() == null) gameObject.AddComponent<WaterRipples>();
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null || ctrl.GetComponent<WaterRippleEmitter>() != null) return;
        var emitter = ctrl.gameObject.AddComponent<WaterRippleEmitter>();
        var cc = ctrl.GetComponent<CharacterController>();
        if (cc != null) emitter.contactOffset = cc.center + Vector3.down * (0.5f * cc.height);   // the feet
    }

    // Left click or R: a ripple where the view ray first meets the water (not through terrain in front of it).
    void DropRipple()
    {
        var cam = Camera.main;
        var water = WaterSystem.Instance;
        if (cam == null || water == null) return;
        Ray ray = Cursor.lockState == CursorLockMode.Locked ? cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f))
                                                            : cam.ScreenPointToRay(Input.mousePosition);
        if (!water.Raycast(ray, 500f, out Vector3 hit)) return;
        if (Physics.Raycast(ray, out RaycastHit ground, 500f, ~0, QueryTriggerInteraction.Ignore) &&
            ground.distance < Vector3.Distance(ray.origin, hit) - 0.05f) return;
        WaterRipples.Emit(hit, 1f);
    }

    // ---- the water field (useWaterField) -----------------------------------------------------------------------

    WaterFieldDebugRenderer _water;
    readonly List<Vector3> _springAt = new List<Vector3>();
    readonly List<Vector3> _springLook = new List<Vector3>();
    int _fieldLake = -1, _fieldSpring = -1, _fieldFall = -1;

    public WaterField Water => _water != null ? _water.Field : null;
    public IReadOnlyList<Vector3> WaterSprings => _springAt;

    HydrologyAsset Hydro => rivers != null ? rivers.hydrology : null;

    void FieldStart()
    {
        _water = WaterFieldDebugRenderer.Launch(transform, Vector3.zero, waterFieldWindow, waterFieldSim, waterFieldColumns, waterFieldShader,
            debugTiles, waterSurfaceShader, waterCornersShader, fallSheets);
        _water.labControls = true;
        _water.warmUpSeconds = waterFieldWarmUp;
        var f = _water.Field;
        int added = 0, failed = 0, first = -1;
        var h = Hydro;
        if (h != null && f.Grid != null)
        {
            float half = 0.5f * f.Grid.N * f.Grid.Cell;
            for (int r = 0; r < h.rivers.Count; r++)
            {
                var rv = h.rivers[r];
                if (rv.fromLake >= 0 || rv.points == null || rv.points.Length < 2) continue;   // natural sources only
                Vector3 p = rv.points[0];
                if (Mathf.Abs(p.x - f.Centre.x) > half || Mathf.Abs(p.z - f.Centre.z) > half) continue;
                int id = f.AddSpring(p + Vector3.up * 0.3f, riverSpringRate);
                if (id < 0) id = f.AddSpring(p + Vector3.up * 1.2f, riverSpringRate);
                if (id < 0) { failed++; continue; }
                _springAt.Add(p);
                _springLook.Add(rv.points[Mathf.Min(rv.points.Length - 1, 12)]);
                if (first < 0 && rv.toLake >= 0) first = added;
                added++;
            }
        }
        if (h != null)
            foreach (var lk in h.lakes)   // the baked lakes start full, to their spill level
                _water.QueueLake(new Vector3(lk.centre.x, lk.spill - 0.5f, lk.centre.y), lk.spill - 0.05f, Mathf.Max(lk.radii.x, lk.radii.y) * 1.5f + 8f);
        _label = $"Water field: {added} springs of {riverSpringRate} m3/s at the river heads   " +
                 $"[{nextWaterKey}/{prevWaterKey} lakes, {streamHeadKey} next spring, {waterfallFootKey} next fall]";
        Debug.Log($"[WaterLab] Water field: {added} springs at the baked rivers' natural heads ({failed} not placed); the old water is off.");
        if (spawnAtLakeOnStart && added > 0) { _fieldSpring = Mathf.Max(0, first) - 1; FieldSpring(); }
    }

    // F7: beside the next spring, looking down its river.
    void FieldSpring()
    {
        if (_springAt.Count == 0) return;
        _fieldSpring = (_fieldSpring + 1) % _springAt.Count;
        Vector3 p = _springAt[_fieldSpring], look = _springLook[_fieldSpring];
        Vector3 back = p - look; back.y = 0f;
        back = back.sqrMagnitude > 1e-4f ? back.normalized : Vector3.left;
        Vector3 spot = p + back * 8f + Vector3.Cross(Vector3.up, back) * 4f;
        if (!GroundAt(_field, spot.x, spot.z, out float y)) y = p.y;
        if (_settle != null) StopCoroutine(_settle);
        _settle = StartCoroutine(PlaceAndSettle(new Vector3(spot.x, y + 2.5f, spot.z), look));
        StartCoroutine(LookUpAt(look));
        _label = $"Spring {_fieldSpring + 1}/{_springAt.Count} (river head) at {p:F0}   [{streamHeadKey} next spring, {nextWaterKey}/{prevWaterKey} lakes, {waterfallFootKey} falls]";
    }

    // F5 / F6: the shore of the next baked lake (where the field's water collects).
    void FieldLake(int step)
    {
        var h = Hydro;
        if (h == null || h.lakes.Count == 0) return;
        int n = h.lakes.Count;
        _fieldLake = _fieldLake < 0 ? (step > 0 ? 0 : n - 1) : ((_fieldLake + step) % n + n) % n;
        var lk = h.lakes[_fieldLake];
        var c = new Vector3(lk.centre.x, lk.spill, lk.centre.y);
        StandBeside(c, Mathf.Max(lk.radii.x, lk.radii.y) + 8f);
        _label = $"Lake {_fieldLake + 1}/{n} (baked): {2f * Mathf.Max(lk.radii.x, lk.radii.y):F0} m, spill {lk.spill:F1} m   [{nextWaterKey}/{prevWaterKey} lakes, {streamHeadKey} springs, {waterfallFootKey} falls]";
    }

    // F8: out from the next baked fall's foot, looking at it.
    void FieldFall()
    {
        var h = Hydro;
        if (h == null || h.falls.Count == 0) return;
        _fieldFall = (_fieldFall + 1) % h.falls.Count;
        var fa = h.falls[_fieldFall];
        Vector3 mid = 0.5f * (fa.top + fa.foot);
        StandBeside(fa.foot, Mathf.Clamp(1.1f * fa.drop + 10f, 15f, 80f));
        StartCoroutine(LookUpAt(mid));
        _label = $"Fall {_fieldFall + 1}/{h.falls.Count}: {fa.drop:F1} m drop   [{waterfallFootKey} next fall, {streamHeadKey} springs, {nextWaterKey}/{prevWaterKey} lakes]";
    }

    void OnDisable()
    {
        if (_water != null) Destroy(_water.gameObject);
        _water = null;
        var water = WaterSystem.Instance;
        if (water != null)
        {
            if (_lakeId >= 0) water.Unregister(_lakeId);
            if (_poolId >= 0) water.Unregister(_poolId);
            if (_seaId >= 0) water.Unregister(_seaId);
        }
        _lakeId = _poolId = _seaId = -1;
        _job?.Stop();
        _job = null;
        _bodies.Clear();
        _current = -1;
        _label = null;
        SetBeacons(false);
    }

    void OnDestroy()
    {
        if (_beaconMat != null) Destroy(_beaconMat);
    }

    void Update()
    {
        if (useWaterField)
        {
            if (Input.GetKeyDown(nextWaterKey)) FieldLake(+1);
            if (Input.GetKeyDown(prevWaterKey)) FieldLake(-1);
            if (Input.GetKeyDown(streamHeadKey)) FieldSpring();
            if (Input.GetKeyDown(waterfallFootKey)) FieldFall();
            return;
        }
        if (Input.GetKeyDown(nextWaterKey)) CycleWater(+1);
        if (Input.GetKeyDown(prevWaterKey)) CycleWater(-1);
        if (Input.GetKeyDown(beaconKey)) SetBeacons(_beacons.Count == 0);
        if (Input.GetKeyDown(spillLinesKey)) ToggleSpillLines();
        if (Input.GetMouseButtonDown(0) || Input.GetKeyDown(rippleKey)) DropRipple();
        if (Input.GetKeyDown(streamHeadKey)) GoToRiver();
        if (Input.GetKeyDown(waterfallFootKey)) GoToFall();
        if (Input.GetKeyDown(geyserKey)) GoToGeyser();
        if (Input.GetKeyDown(eruptKey)) EruptNearest();
    }

    static DensityField FieldNow()
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        return m != null ? m.PhysicsField : null;
    }

    // Puts the player on the shore in direction `dir` from the water's centre, facing it, never below the level:
    // on the first cell past the water whose ground is at least ShoreClearance above the level (+2 m, standing),
    // else raised to max(ground, level) + RaisedSpawnHeight at the first dry cell. Without a footprint, `radius + 6`
    // m out, with the same never-below-the-level rule.
    void GoToShore(Vector3 centre, float level, float radius, WaterFootprint footprint, Vector3 dir)
    {
        if (_field == null) return;
        PlacePlayer(ShorePosition(centre, level, radius, footprint, dir), centre);
    }

    Vector3 ShorePosition(Vector3 centre, float level, float radius, WaterFootprint footprint, Vector3 dir)
    {
        Vector3 pos;
        if (footprint != null && FindShore(_field, footprint, level, dir, out Vector3 shore, out bool raised))
            pos = raised ? new Vector3(shore.x, Mathf.Max(shore.y, level) + RaisedSpawnHeight, shore.z) : shore + Vector3.up * 2f;
        else
        {
            Vector3 spot = centre + dir * (radius + 6f);
            if (!GroundAt(_field, spot.x, spot.z, out float y)) y = level;
            pos = new Vector3(spot.x, Mathf.Max(y, level) + 2f, spot.z);
        }
        return pos;
    }

    // Teleports the player to pos, facing `lookAt` horizontally and looking ViewPitch down.
    void PlacePlayer(Vector3 pos, Vector3 lookAt)
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null) return;
        Vector3 look = lookAt - pos; look.y = 0f;

        var t = ctrl.transform;
        var cc = t.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;   // a CharacterController ignores direct transform writes while enabled
        t.SetPositionAndRotation(pos, Quaternion.LookRotation(look.sqrMagnitude > 1e-4f ? look.normalized : Vector3.forward, Vector3.up));
        var aligner = t.GetComponent<GravityAligner>();
        if (aligner != null) aligner.ResetOrientation();
        if (cc != null) cc.enabled = true;
        ctrl.SetPitch(ViewPitch);
    }

    // ---- placement (pure: field in, sites out; used by the tests) -----------------------------------------

    public const float ShoreClearance = 0.3f;     // a spawn's ground must be this far above the level
    public const float RaisedSpawnHeight = 1.8f;  // fallback spawn height above max(ground, level)

    // The spawn point on the shore: walking from the footprint's centre along `dir` (projected onto the plane) in
    // half-cell steps, past the water, the first point whose ground (GroundAt) is at least ShoreClearance above
    // `level` - the nearest such point to the centre in that direction; point = that ground, raised = false.
    // When none is found within the grid plus 30 m, point = the first dry point's ground (y = the ground, or the
    // level without ground) and raised = true: the caller spawns at max(point.y, level) + RaisedSpawnHeight.
    // False only when the footprint has no water or the walk never leaves the water.
    public static bool FindShore(DensityField field, WaterFootprint f, float level, Vector3 dir, out Vector3 point, out bool raised)
    {
        point = default;
        raised = false;
        if (f == null || f.wetCount == 0) return false;
        Vector2 d = new Vector2(Vector3.Dot(dir, f.tangent), Vector3.Dot(dir, f.bitangent));
        if (d.sqrMagnitude < 1e-8f) d = Vector2.right;
        d.Normalize();
        Vector2 o = f.OriginPlane;
        float step = 0.5f * f.cellSize, maxDist = 0.75f * Mathf.Max(f.width, f.height) * f.cellSize + 30f;
        bool wasWet = false, haveDry = false;
        Vector3 firstDry = default;
        for (float r = 0f; r <= maxDist; r += step)
        {
            Vector2 p = d * r;
            int x = Mathf.FloorToInt((p.x - o.x) / f.cellSize), y = Mathf.FloorToInt((p.y - o.y) / f.cellSize);
            if (f.Wet(x, y)) { wasWet = true; continue; }   // outside the grid counts as dry
            if (!wasWet) continue;   // a dry seed-neighbour start: walk on into the water first
            Vector3 w = f.PlaneToWorld(p.x, p.y);
            float gy = level;
            bool hasGround = field != null && GroundAt(field, w.x, w.z, out gy);
            if (!hasGround) gy = level;
            if (!haveDry) { haveDry = true; firstDry = new Vector3(w.x, gy, w.z); }
            if (hasGround && gy >= level + ShoreClearance) { point = new Vector3(w.x, gy, w.z); return true; }
        }
        if (!haveDry) return false;
        point = firstDry;
        raised = true;
        return true;
    }

    // The water a basin at `ground` holds: the spill level from a coarse search (searchCell), then
    // level = min(ground + depth, spill - SpillMargin) filled at cellSize; if the fine fill leaks (a gap the
    // coarse grid missed) the spill is searched again on the fine grid. False when less than minDepth of water
    // stays at the centre, or the fill finds no water. Deterministic.
    public static bool TryFillBasin(DensityField field, Vector3 ground, Vector2 radii, float depth, float minDepth,
                                    float searchCell, float cellSize, float maxExtent, out Basin basin)
    {
        basin = default;
        var body = new WaterBodyDesc { centre = ground, up = Vector3.up, radii = radii, level = ground.y + depth };
        float cap = ground.y + depth + SpillMargin + SpillTolerance;
        float spill = WaterFlood.FindSpillLevel(field, body, ground.y, cap, searchCell, maxExtent, SpillTolerance, out _);
        float level = Mathf.Min(ground.y + depth, spill - SpillMargin);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (level - ground.y < minDepth) return false;
            body.level = level;
            var f = WaterFlood.Fill(field, body, cellSize, maxExtent);
            if (!f.leaked && f.wetCount > 0)
            {
                basin = new Basin { ground = ground, level = level, spill = spill, footprint = f };
                return true;
            }
            if (f.wetCount == 0) return false;
            float fine = WaterFlood.FindSpillLevel(field, body, ground.y, level, cellSize, maxExtent, SpillTolerance, out _);
            spill = Mathf.Min(spill, fine);
            level = Mathf.Min(level - SpillTolerance, spill - SpillMargin);
        }
        return false;
    }

    static bool NearAny(List<Vector3> pts, Vector3 p, float dist)
    {
        foreach (var q in pts) if (Horizontal(q - p) < dist) return true;
        return false;
    }

    // Lake and pool sites (see the class comment). Candidates are the samples lowest first, settled downhill,
    // duplicates (within 10 m of a tried one) skipped, at most MaxCandidates per body. sites.valid is false when
    // no candidate holds minDepth of water.
    public static Sites FindSites(DensityField field, Vector3 origin, int seed, float squareSize = 400f, int sampleCount = 64,
                                  float lakeDepth = 3f, float lakeRadius = 25f, float poolRadius = 8f, float poolDepth = 2f,
                                  bool settle = true, List<Vector3> samplesOut = null, float minDepth = 1f)
    {
        var result = new SitesResult();
        var it = FindSitesRoutine(field, origin, seed, squareSize, sampleCount, lakeDepth, lakeRadius, poolRadius, poolDepth,
                                  settle, samplesOut, minDepth, result);
        while (it.MoveNext()) { }
        return result.sites;
    }

    // FindSites, yielding (null) after every candidate; the result lands in `result` when the iterator ends.
    public static IEnumerator FindSitesRoutine(DensityField field, Vector3 origin, int seed, float squareSize, int sampleCount,
                                               float lakeDepth, float lakeRadius, float poolRadius, float poolDepth,
                                               bool settle, List<Vector3> samplesOut, float minDepth, SitesResult result)
    {
        var sites = new Sites();
        result.sites = sites;
        var pts = SampleGround(field, origin, seed, squareSize, sampleCount);
        if (samplesOut != null) samplesOut.AddRange(pts);
        if (pts.Count == 0) yield break;

        pts.Sort((a, b) => a.y.CompareTo(b.y));
        sites.highest = pts[pts.Count - 1];
        var lakeRadii = new Vector2(lakeRadius, lakeRadius);
        var poolRadii = new Vector2(poolRadius, poolRadius);
        float lakeExtent = WaterFlood.DefaultExtentPerRadius * lakeRadius;
        float poolExtent = WaterFlood.DefaultExtentPerRadius * poolRadius;

        var tried = new List<Vector3>();
        int candidates = 0;
        Basin lake = default;
        for (int i = 0; i < pts.Count && candidates < MaxCandidates && !sites.valid; i++)
        {
            Vector3 g = settle ? SettleDownhill(field, pts[i]) : pts[i];
            if (NearAny(tried, g, 10f)) continue;
            tried.Add(g);
            candidates++;
            sites.lakeCandidates = candidates;
            bool ok = TryFillBasin(field, g, lakeRadii, lakeDepth, minDepth, SearchCellSize, WaterFlood.DefaultCellSize, lakeExtent, out lake);
            result.sites = sites;
            yield return null;
            if (!ok) continue;
            sites.valid = true;
            sites.lakeGround = lake.ground;
            sites.lakeLevel = lake.level;
            sites.lakeSpill = lake.spill;
            sites.lakeFootprint = lake.footprint;
        }
        result.sites = sites;
        if (!sites.valid) yield break;

        float minSep = lakeRadius + poolRadius + 20f;
        tried.Clear();
        candidates = 0;
        for (int i = 0; i < pts.Count && candidates < MaxCandidates; i++)
        {
            if (Horizontal(pts[i] - lake.ground) < minSep) continue;
            Vector3 g = settle ? SettleDownhill(field, pts[i]) : pts[i];
            if (Horizontal(g - lake.ground) < minSep || lake.footprint.Contains(g)) continue;   // ran down into the lake's basin
            if (NearAny(tried, g, 10f)) continue;
            tried.Add(g);
            candidates++;
            sites.poolCandidates = candidates;
            bool okPool = TryFillBasin(field, g, poolRadii, poolDepth, minDepth, SearchCellSize, WaterFlood.DefaultCellSize, poolExtent, out Basin pool);
            result.sites = sites;
            yield return null;
            if (!okPool) continue;
            if (pool.footprint.Contains(lake.ground)) continue;
            sites.hasPool = true;
            sites.poolGround = pool.ground;
            sites.poolLevel = pool.level;
            sites.poolSpill = pool.spill;
            sites.poolFootprint = pool.footprint;
            break;
        }
        result.sites = sites;
    }

    // `count` ground points, stratified over a square of side `size` centred on `origin` (one jittered point per
    // cell of a ceil(sqrt(count)) grid, deterministic for the seed). Points with no ground are skipped.
    public static List<Vector3> SampleGround(DensityField field, Vector3 origin, int seed, float size, int count)
    {
        var pts = new List<Vector3>(count);
        int n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(count)));
        float cell = size / n;
        var rng = new System.Random(seed);
        for (int k = 0; k < count; k++)
        {
            int cx = k % n, cz = k / n;
            float x = origin.x - 0.5f * size + (cx + (float)rng.NextDouble()) * cell;
            float z = origin.z - 0.5f * size + (cz + (float)rng.NextDouble()) * cell;
            if (GroundAt(field, x, z, out float y)) pts.Add(new Vector3(x, y, z));
        }
        return pts;
    }

    // Steepest descent in 4 m steps over the 8 neighbours until no neighbour is lower (at most 64 steps).
    public static Vector3 SettleDownhill(DensityField field, Vector3 ground, float step = 4f, int maxSteps = 64)
    {
        Vector3 p = ground;
        for (int s = 0; s < maxSteps; s++)
        {
            Vector3 best = p;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    Vector3 d = new Vector3(dx, 0f, dz).normalized * step;
                    // local search: from 12 m above the current ground, 36 m down
                    if (!TerrainQuery.TryFindGround(field, new Vector3(p.x + d.x, p.y + 12f, p.z + d.z), Vector3.up, 0f, 36f, out var q, out _))
                        continue;
                    if (q.y < best.y - 0.01f) best = q;
                }
            if (best == p) break;
            p = best;
        }
        return p;
    }

    // Topmost ground at (x, z): scans down through the field's height bounds (or -100..300 m without bounds).
    public static bool GroundAt(DensityField field, float x, float z, out float y)
    {
        y = 0f;
        float lo = -100f, hi = 300f;
        if (field.TryGetHeightBounds(out float minH, out float maxH))
        {
            lo = Mathf.Max(minH - 2f, -600f);
            hi = Mathf.Min(maxH + 2f, 600f);
        }
        if (!TerrainQuery.TryFindGround(field, new Vector3(x, hi, z), Vector3.up, 0f, hi - lo, out var p, out _)) return false;
        y = p.y;
        return true;
    }

    static float Horizontal(Vector3 v) => new Vector2(v.x, v.z).magnitude;

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.8f, 0.2f);
        foreach (var p in _samples) Gizmos.DrawWireSphere(p, 1.5f);
        var s = LastSites;
        if (!s.valid) return;
        Gizmos.color = Color.cyan; Gizmos.DrawLine(s.lakeGround, new Vector3(s.lakeGround.x, s.lakeLevel, s.lakeGround.z));
        if (s.hasPool) { Gizmos.color = Color.black; Gizmos.DrawLine(s.poolGround, new Vector3(s.poolGround.x, s.poolLevel, s.poolGround.z)); }
        Gizmos.color = Color.red; Gizmos.DrawWireSphere(s.highest, 3f);
        // the flood-filled water: the wet cells' outlines
        Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.9f);
        _lakeFootprint?.DrawGizmoOutline();
        Gizmos.color = new Color(0.1f, 0.1f, 0.15f, 0.9f);
        _poolFootprint?.DrawGizmoOutline();
        Gizmos.color = new Color(0.1f, 0.4f, 0.8f, 0.9f);
        _seaFootprint?.DrawGizmoOutline();
    }
}
