using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// A pour of water at this transform's xz (Task 12d): `volume` m^3 runs downhill, fills the depressions it meets,
// spills on and merges them (WaterPour, fill-spill-merge), and the lakes it ends in are registered with WaterSystem
// with `preset`. Nothing about the lake is authored but the amount of water: where it ends up is the terrain's call.
//
// The grid (gridSize, gridCellSize) is centred on the source: water that reaches its edge drains away. With
// startAtLowest the pour moves first to the lowest ground cell within lowestSearchRadius ("pour a sea at the lowest
// region"). runOnStart pours by itself once the terrain's field exists; WaterLab drives its sources instead
// (PourRoutine, in order, on one shared ground grid when their squares overlap, so a later source never registers
// water overlapping an earlier one's lakes). Up is PlanetGravity.UpAt: radial on a planet, +Y on a flat world.
//
// Debug: the spill paths (Task 13's stream input) and lake outlines as gizmos when selected; SetSpillLines draws
// them in the game view too (WaterLab: F9).
public class WaterPourSource : MonoBehaviour
{
    [Tooltip("Water poured (m^3). A lake 40 m x 30 m about 2 m deep is ~1500 m^3.")]
    [Min(0f)] public float volume = 1500f;
    public WaterPreset preset;

    [Header("Where the water may go")]
    [Tooltip("Side (m) of the square ground grid centred on the source; water reaching its edge drains away.")]
    [Min(10f)] public float gridSize = 1000f;
    [Tooltip("Ground grid cell (m): the coarse simulation. The drawn shore comes from the fine fill (fineCellSize).")]
    [Min(0.25f)] public float gridCellSize = 4f;
    [Tooltip("Cell (m) of the WaterFlood footprint each lake is drawn with.")]
    [Min(0.1f)] public float fineCellSize = 0.75f;
    [Tooltip("Move the pour to the lowest ground cell within lowestSearchRadius before pouring.")]
    public bool startAtLowest = false;
    [Min(0f)] public float lowestSearchRadius = 150f;

    [Header("Which lakes are kept")]
    [Tooltip("Lakes shallower than this (m, at their deepest point) are not registered: puddles on the way.")]
    [Min(0f)] public float minLakeDepth = 0.3f;
    [Tooltip("Register at most this many lakes, largest first.")]
    [Min(1)] public int maxLakes = 8;
    [Tooltip("A lake that reached its spill level is drawn this far (m) under it.")]
    [Min(0f)] public float fullMargin = 0.15f;

    [Header("Running")]
    public bool runOnStart = false;
    [Tooltip("Ground sampling work per frame (ms) before yielding.")]
    [Min(0.5f)] public float frameBudgetMs = 8f;

    public PourResult Result { get; private set; }
    public Vector3 PouredAt { get; private set; }   // the pour cell's ground (after startAtLowest)
    public readonly List<PouredLake> Registered = new List<PouredLake>();
    public bool Done { get; private set; }

    readonly List<int> _ids = new List<int>();
    PourJob _job;   // this pour's ground workers (stopped on disable)
    readonly List<LineRenderer> _lines = new List<LineRenderer>();
    Material _lineMat;

    // The largest registered lake (null if none).
    public PouredLake MainLake => Registered.Count > 0 ? Registered[0] : null;

    // The pour's up: radial on a planet (PlanetGravity), +Y on a flat world.
    public Vector3 Up() => PlanetGravity.UpAt(transform.position);

    public const int MinGridCells = 10;   // a registered lake on fewer grid cells than this gets a warning

    public PourSettings Settings()
    {
        var s = PourSettings.Default(transform.position);
        s.up = Up();
        s.size = gridSize;
        s.cellSize = gridCellSize;
        s.fineCellSize = fineCellSize;
        s.fullMargin = fullMargin;
        s.minLakeDepth = minLakeDepth;
        s.maxFootprints = maxLakes;
        s.frameBudgetMs = frameBudgetMs;
        return s;
    }

    IEnumerator Start()
    {
        if (!runOnStart) yield break;
        DensityField field = null;
        for (int i = 0; i < 30 && (field = FindField()) == null; i++) yield return null;
        if (field == null) { Debug.LogWarning($"[WaterPour] {name}: no density field (MCChunkManager) in the scene."); yield break; }
        yield return PourRoutine(field, null);
    }

    public static DensityField FindField()
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        return m != null ? m.PhysicsField : null;
    }

    // This source's own ground-grid columns (gridSize / gridCellSize, squared).
    public long OwnColumns
    {
        get { long n = Mathf.Max(3, Mathf.CeilToInt(gridSize / Mathf.Max(0.05f, gridCellSize))); return n * n; }
    }

    // A set of sources sampled on one ground grid (grid null: a single source on its own grid).
    public sealed class GridGroup
    {
        public readonly List<WaterPourSource> members = new List<WaterPourSource>();
        public PourHeightGrid grid;
        public long ownColumns;          // the members' own columns, summed
        public long Columns => grid != null ? grid.Count : ownColumns;
        internal Vector2 min, max;       // the squares' bounds in the plan's frame
        internal float cell;
        internal Vector3 up;
    }

    // Groups sources whose squares overlap into shared ground grids, but only where sharing pays: two groups merge
    // when their squares overlap, they share an up, and the merged square at their finest cell has no more columns
    // than maxRatio x the columns they would sample apart (and at most maxCells). Merging repeats until nothing
    // changes, so no source lands in two grids. Deterministic (list order). Overlapping water from sources that keep
    // their own grids is handled by the pour's exclusion.
    public static List<GridGroup> PlanGrids(IList<WaterPourSource> sources, int maxCells, float maxRatio = 1.25f)
    {
        var groups = new List<GridGroup>();
        WaterPourSource first = null;
        foreach (var s in sources) if (s != null) { first = s; break; }
        if (first == null) return groups;
        Vector3 up0 = first.Up(), c0 = first.transform.position;
        WaterSystem.TangentFrame(up0, out Vector3 t, out Vector3 b);
        foreach (var s in sources)
        {
            if (s == null) continue;
            Vector3 r = s.transform.position - c0;
            var p = new Vector2(Vector3.Dot(r, t), Vector3.Dot(r, b));
            float h = 0.5f * s.gridSize;
            var g = new GridGroup { ownColumns = s.OwnColumns, min = p - new Vector2(h, h), max = p + new Vector2(h, h), cell = s.gridCellSize, up = s.Up() };
            g.members.Add(s);
            groups.Add(g);
        }
        long Cols(Vector2 mn, Vector2 mx, float cell)
        {
            long n = Mathf.Max(3, Mathf.CeilToInt(Mathf.Max(mx.x - mn.x, mx.y - mn.y) / Mathf.Max(0.05f, cell)));
            return n * n;
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < groups.Count && !changed; i++)
                for (int j = i + 1; j < groups.Count && !changed; j++)
                {
                    GridGroup a = groups[i], c = groups[j];
                    if (Vector3.Dot(a.up, c.up) < 0.9999f) continue;
                    if (a.max.x < c.min.x || c.max.x < a.min.x || a.max.y < c.min.y || c.max.y < a.min.y) continue;
                    Vector2 mn = Vector2.Min(a.min, c.min), mx = Vector2.Max(a.max, c.max);
                    float cell = Mathf.Min(a.cell, c.cell);
                    long cols = Cols(mn, mx, cell), apart = a.ownColumns + c.ownColumns;
                    if (cols > maxCells || cols > maxRatio * apart) continue;
                    a.min = mn; a.max = mx; a.cell = cell; a.ownColumns = apart;
                    a.members.AddRange(c.members);
                    groups.RemoveAt(j);
                    changed = true;
                }
        }
        foreach (var g in groups)
        {
            if (g.members.Count < 2) continue;
            float side = Mathf.Max(g.max.x - g.min.x, g.max.y - g.min.y);
            Vector2 mid = 0.5f * (g.min + g.max);
            g.grid = PourHeightGrid.Create(c0 + t * mid.x + b * mid.y, g.up, side, g.cell);
        }
        return groups;
    }

    // Pours, then registers the lakes at least minLakeDepth deep (largest first, at most maxLakes) that overlap none
    // of `exclude` (water already registered by someone else). Logs what it found. Re-entrant: a second call
    // replaces the first one's lakes. `shared`: an already sampled ground grid (PlanGrids) to pour on instead of
    // sampling this source's own; gridSize / gridCellSize are then the shared grid's.
    public IEnumerator PourRoutine(DensityField field, IList<WaterFootprint> exclude, PourHeightGrid shared = null)
    {
        Unregister();
        Done = false;
        var s = Settings();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = new PourResult();
        Vector3 at = transform.position;

        long sampleMs = 0;
        var grid = shared;
        if (grid == null)
        {
            grid = PourHeightGrid.Create(at, s.up, s.size, s.cellSize);
            _job = new PourJob();
            var it = WaterPour.SampleGroundRoutine(field, grid, s, true, _job);
            while (it.MoveNext()) yield return null;
            sampleMs = watch.ElapsedMilliseconds;
        }

        if (startAtLowest)
        {
            // the lowest ground cell of the grid within lowestSearchRadius of the source
            Vector2 p0 = grid.ToPlane(at);
            int best = -1;
            for (int i = 0; i < grid.Count; i++)
            {
                if (float.IsNaN(grid.ground[i]) || (grid.CellUV(i) - p0).sqrMagnitude > lowestSearchRadius * lowestSearchRadius) continue;
                if (best < 0 || grid.ground[i] < grid.ground[best]) best = i;
            }
            if (best >= 0) at = grid.CellCentre(best);
        }

        var src = new[] { new PourSource { position = at, volume = volume } };
        var run = WaterPour.RunRoutine(field, s, src, result, true, grid);
        while (run.MoveNext()) yield return null;
        result.sharedGrid = shared != null;
        result.sampleMs = sampleMs;
        Result = result;
        PouredAt = result.grid.TryCell(at, out int cell) ? result.grid.CellCentre(cell) : at;

        Register(exclude);
        watch.Stop();
        Debug.Log($"[WaterPour] {name} at {PouredAt}: {result.Describe(minLakeDepth)} Registered {Registered.Count} lake(s); {watch.ElapsedMilliseconds} ms over several frames.");
        if (Registered.Count == 0)
            Debug.LogWarning($"[WaterPour] {name}: no lake at least {minLakeDepth} m deep - the water " +
                             (result.drained > 0.5 * result.poured ? "ran off the grid" : "spread shallow") + ". Pour elsewhere, pour more, or carve a basin.");
        Done = true;
        if (_lines.Count > 0) SetSpillLines(true);
    }

    // Whether any wet cell of `f` lies in one of `others`.
    public static bool Overlaps(WaterFootprint f, IList<WaterFootprint> others)
    {
        if (f == null || others == null) return false;
        float c = f.cellSize;
        for (int y = 0; y < f.height; y++)
            for (int x = 0; x < f.width; x++)
            {
                if (!f.wet[y * f.width + x]) continue;
                Vector3 p = f.origin + f.tangent * ((x + 0.5f) * c) + f.bitangent * ((y + 0.5f) * c);
                foreach (var o in others) if (o != null && o != f && o.Contains(p)) return true;
            }
        return false;
    }

    void Register(IList<WaterFootprint> exclude)
    {
        if (Result == null) return;
        var water = WaterSystem.GetOrCreate();
        foreach (var lake in Result.lakes)
        {
            if (Registered.Count >= maxLakes) break;
            if (lake.maxDepth < minLakeDepth || lake.footprint == null) continue;
            if (Overlaps(lake.footprint, exclude)) continue;   // water someone registered already
            if (lake.cells < MinGridCells)
                Debug.LogWarning($"[WaterPour] {name}: the lake at {lake.pit} covers only {lake.cells} grid cells of {Result.grid.cellSize:F2} m - " +
                                 "its level from the volume is coarse (the drawn shore is still the fine fill). Use a smaller grid cell.");
            _ids.Add(water.Register(lake.ToDesc(preset)));
            Registered.Add(lake);
        }
    }

    public void Unregister()
    {
        var water = WaterSystem.Instance;
        if (water != null) foreach (int id in _ids) water.Unregister(id);
        _ids.Clear();
        Registered.Clear();
    }

    void OnDisable()
    {
        _job?.Stop();
        _job = null;
        Unregister();
        SetSpillLines(false);
    }

    void OnDestroy()
    {
        if (_lineMat != null) Destroy(_lineMat);
    }

    // Game-view lines along the spill paths (cyan: from a lake, yellow: the source's run-off, red end: off the grid).
    public void SetSpillLines(bool on)
    {
        foreach (var lr in _lines) if (lr != null) Destroy(lr.gameObject);
        _lines.Clear();
        if (!on || Result == null) return;
        if (_lineMat == null)
        {
            var sh = Shader.Find("Sprites/Default");   // vertex colours and alpha; no fallback that would draw opaque white
            if (sh == null) { Debug.LogWarning("[WaterPour] Shader Sprites/Default not found: no spill-path lines (the gizmos still show them)."); return; }
            _lineMat = new Material(sh);
        }
        foreach (var sp in Result.spills)
        {
            if (sp.points.Count < 2) continue;
            var go = new GameObject("Spill path");
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = _lineMat;
            lr.useWorldSpace = true;
            lr.widthMultiplier = 0.4f;
            lr.positionCount = sp.points.Count;
            for (int i = 0; i < sp.points.Count; i++) lr.SetPosition(i, sp.points[i] + Vector3.up * 0.3f);
            Color c = sp.fromLake >= 0 ? new Color(0.2f, 0.9f, 1f) : new Color(1f, 0.85f, 0.2f);
            lr.startColor = c;
            lr.endColor = sp.toLake >= 0 ? c : new Color(1f, 0.2f, 0.2f);
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _lines.Add(lr);
        }
    }

    public bool SpillLinesShown => _lines.Count > 0;

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.3f, 0.7f, 1f);
        Gizmos.DrawWireSphere(Done ? PouredAt : transform.position, 2f);
        Gizmos.DrawWireCube(transform.position, new Vector3(gridSize, 1f, gridSize));
        if (Result == null) return;
        foreach (var sp in Result.spills)
        {
            Gizmos.color = sp.fromLake >= 0 ? Color.cyan : Color.yellow;
            for (int i = 1; i < sp.points.Count; i++) Gizmos.DrawLine(sp.points[i - 1] + Vector3.up * 0.3f, sp.points[i] + Vector3.up * 0.3f);
        }
        Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.9f);
        foreach (var lake in Registered) lake.footprint?.DrawGizmoOutline();
    }
}
