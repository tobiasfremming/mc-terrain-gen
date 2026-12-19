using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Fall sheets of the water field (plan 2026-12-18-water-field-phase2, Task D). Every `interval` s a compute pass
// (Shaders/Water/Field/WaterFieldFalls.compute) compacts the sim's fall-lip cells (FallMaskBuffer) into a small list
// with their outflow and their LANDING (a ballistic arc from the lip speed traced on the GPU through the columns'
// open intervals to the first water surface or floor below); the list is read back asynchronously: the two counters
// first (true lips and fed steps, in separate regions of the buffer), then only the records written (a few KB, never
// the whole buffer or window). A scan whose records overflow a region logs it. Lip cells next to each other along the lip line, falling the same way at about the same height, form
// one lip: width = chain length x cell, flow = the cells' summed outflow, speed = LipSpeed(flow / width, depth).
//
// Each lip is drawn with the old falls' look (WaterRivers, which the user rates highly in the caves): the layered core
// and whitewater shell (MarchingCubes/WaterFall, WaterRivers.BuildFallMesh on the ballistic spine), falling strands
// near the camera for narrow falls (WaterFallStrands + WaterFallLod), spray shed along the drop (WaterFallSpray), and
// at the landing a whitewater splash and a mist cloud (WaterRivers' foot mist and splash settings). A lip whose landing
// has no open sky is a cave fall: _CaveDark on the sheets, the mist lit only by lanterns (dark underground).
//
// A lip's visuals are rebuilt only when its cells (overlap), flow or drop change by more than `rebuildChange` (20 %);
// a fall of several steps (JoinSteps) when its top, foot or width move (SameSheet). A sheet whose lip is not seen
// stays for `graceScans` scans (a flickering step does not rebuild it); lips that vanish (a dig moved the lip) are
// destroyed after that, so a sheet follows its lip within ~1.5 s.
// The debug renderer's curtains are off while this component is enabled.
[RequireComponent(typeof(WaterField))]
public sealed class WaterFieldFalls : MonoBehaviour
{
    public const string LipsPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldFalls.compute";
    public const int Capacity = 4096;       // true lip cells per scan (their own region: fed steps never push one out)
    public const int FedCapacity = 8192;    // fed steps per scan

    [StructLayout(LayoutKind.Sequential)]
    public struct LipCell
    {
        public uint cell, info;
        public float flow, depth, surface, landY, landDist, landDepth;
        public int Dir => (int)(info & 255u);
        public uint LandFlags => (info >> 8) & 255u;
        public bool HitRock => (info & (1u << 16)) != 0;
        // The lip falls into a hole in a pond (WaterFieldFalls.compute PondHole): a drain, no sheet.
        public bool PondHole => (info & (1u << 17)) != 0;
        // A fed step: the overfall test holds but the cell is fed by a fall above (no fall bit), so it is part of that
        // fall (WaterFieldFalls.compute; JoinSteps follows a fall through them). Never a sheet of its own.
        public bool FedStep => (info & (1u << 18)) != 0;
    }

    public struct Lip
    {
        public int dir, cells;
        public float width, flow, speed, depth, drop, landDepth;
        public Vector3 lip, lipDir, landing;
        public bool cave;
        public int[] cellIds;   // sorted
        public int steps;       // steps joined into this fall (JoinSteps); 1 for a single lip
        public Vector3 way;     // the fall's way in plan (unit): top to foot, or where its water goes when it barely runs
        public bool wayFromAxis;   // no better way known: the lip's axis direction
        public Vector3[] spine; // a chained fall's fall line, lip to landing (null: the ballistic Arc of one lip)
    }

    public ComputeShader lipsShader;
    [Tooltip("Seconds between lip scans.")]
    public float interval = 0.5f;
    [Tooltip("A lip carrying less (m^3/s) draws no sheet.")]
    public float minFlow = 0.005f;
    [Tooltip("A lip dropping less (m) draws no sheet.")]
    public float minDrop = DefaultMinDrop;
    public const float DefaultMinDrop = 1.5f;   // CaveLab lists no waterfall under this
    [Tooltip("Rebuild a lip's visuals when its cells, flow or drop change by more than this fraction.")]
    public float rebuildChange = 0.2f;
    [Tooltip("Scans a sheet whose lip is not seen stays (a step that flickers for a scan does not rebuild its fall).")]
    public int graceScans = 2;
    [Tooltip("At most this many sheets, nearest the camera first.")]
    public int maxSheets = 48;
    public float drawRange = 300f;
    [Tooltip("Falls this wide or narrower are drawn as falling strands near the camera.")]
    public float narrowFallWidth = 4f;
    public float strandRange = 120f;
    [Tooltip("Foot mist particles per second per unit of mist scale (WaterRivers.mistRate).")]
    public float mistRate = 1.2f;
    public int mistMaxParticles = 300;

    sealed class Sheet { public Lip lip; public int misses; public GameObject go; public readonly List<Mesh> meshes = new List<Mesh>(); }

    WaterField _field;
    WaterFieldSim _bound;
    ComputeBuffer _bLips, _bCount;
    int _k = -1;
    float _acc;
    int _stage;   // 0 idle, 1 counters requested, 2 records requested
    AsyncGPUReadbackRequest _rCount, _rLips, _rFed;
    int _nLips, _nFed;
    WaterFieldSim _pendingSim;
    int _lipCap = Capacity, _fedCap = FedCapacity;
    LipCell[] _cells = new LipCell[Capacity + FedCapacity];
    int _cellCount;
    readonly List<Lip> _lips = new List<Lip>(), _all = new List<Lip>();
    readonly List<Sheet> _sheets = new List<Sheet>();
    Transform _root;
    Material _fallSky, _fallCave, _strandSky, _strandCave, _mistSky, _mistCave;
    bool _mistSkyLit, _mistCaveLit;
    static readonly uint[] kZero = { 0u, 0u };

    public WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());
    public IReadOnlyList<Lip> Lips => _lips;
    public int SheetCount => _sheets.Count;
    public int Rebuilt { get; private set; }   // sheets built so far (tests: an unchanged lip is kept)
    public int LipCellCount => _cellCount;
    // Records of the last scan that found no room (true lips, fed steps): 0 unless a region overflowed.
    public int LipsDropped { get; private set; }
    public int FedDropped { get; private set; }

    // Smaller regions (tests: overflow on a small window). Takes effect at the next scan.
    public void SetCapacity(int lips, int fed)
    {
        _lipCap = Mathf.Max(1, lips); _fedCap = Mathf.Max(1, fed);
        _cells = new LipCell[_lipCap + _fedCap];
        _bLips?.Release(); _bLips = null;
        _stage = 0;
    }
    // Lip cells of the last scan that fall into a hole in a pond (drains: no sheet), and the most seen in one scan.
    public int PondHoleCells { get; private set; }
    public int PondHoleCellsMax { get; private set; }
    bool _pondHoleLogged;

    void OnDisable()
    {
        ClearSheets();
        _bLips?.Release(); _bCount?.Release();
        _bLips = _bCount = null;
        _stage = 0; _bound = null;
    }

    void OnDestroy()
    {
        foreach (var m in new[] { _fallSky, _fallCave, _strandSky, _strandCave, _mistSky, _mistCave }) Kill(m);
    }

    static void Kill(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }

    // ------------------------------------------------------------------ scanning

    bool Ensure()
    {
#if UNITY_EDITOR
        if (lipsShader == null) lipsShader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(LipsPath);
#endif
        if (lipsShader == null) return false;
        if (_k < 0) _k = lipsShader.FindKernel("CSLips");
        if (_bLips == null) _bLips = new ComputeBuffer(_lipCap + _fedCap, Marshal.SizeOf<LipCell>());
        if (_bCount == null) _bCount = new ComputeBuffer(2, 4);
        return true;
    }

    void Dispatch(WaterFieldSim sim, WaterGrid g)
    {
        _bCount.SetData(kZero);
        var cs = lipsShader;
        cs.SetBuffer(_k, "_Floor", sim.FloorBuffer);
        cs.SetBuffer(_k, "_Ceil", sim.CeilBuffer);
        cs.SetBuffer(_k, "_Flags", sim.FlagsBuffer);
        cs.SetBuffer(_k, "_FallMask", sim.FallMaskBuffer);
        cs.SetBuffer(_k, "_Links", sim.LinksBuffer);
        cs.SetBuffer(_k, "_Depth", sim.DepthBuffer);
        cs.SetBuffer(_k, "_Flux", sim.FluxBuffer);
        cs.SetBuffer(_k, "_Lips", _bLips);
        cs.SetBuffer(_k, "_LipCount", _bCount);
        cs.SetInt("_N", g.N); cs.SetInt("_L", WaterColumns.Layers); cs.SetInt("_Cap", _lipCap); cs.SetInt("_FedCap", _fedCap);
        cs.SetFloat("_Cell", g.Cell); cs.SetFloat("_G", WaterFieldSim.Gravity);
        cs.SetFloat("_MinFlow", 1e-4f);
        cs.SetFloat("_FallDrop", 1.5f * g.Cell);   // = WaterFieldSim's _FallDrop
        cs.Dispatch(_k, (g.N * g.N + 63) / 64, 1, 1);
    }

    // Blocking scan (tests, tools): dispatch, read the lip cells back, chain them into Lips.
    public void ScanNow()
    {
        var f = Field;
        if (f == null || f.Sim == null || !Ensure()) return;
        Dispatch(f.Sim, f.Grid);
        var c = new uint[2];
        _bCount.GetData(c);
        Counts(c[0], c[1]);
        if (_nLips > 0) _bLips.GetData(_cells, 0, 0, _nLips);
        if (_nFed > 0) _bLips.GetData(_cells, _nLips, _lipCap, _nFed);
        _cellCount = _nLips + _nFed;
        CountPondHoles(f.Grid);
        FindAll(f.Grid);
    }

    // The records to read from the two counters; an overflow is reported (once per scan that has one).
    void Counts(uint lips, uint fed)
    {
        _nLips = (int)Math.Min(lips, (uint)_lipCap);
        _nFed = (int)Math.Min(fed, (uint)_fedCap);
        LipsDropped = (int)(lips - (uint)_nLips);
        FedDropped = (int)(fed - (uint)_nFed);
        if (LipsDropped > 0 || FedDropped > 0)
            Debug.LogWarning($"[WaterFieldFalls] scan overflow: {lips} lip cells (room {_lipCap}), {fed} fed steps (room {_fedCap}); " +
                             $"{LipsDropped} lips and {FedDropped} fed steps dropped this scan (falls may be cut short).");
    }

    // Falls from the last records: every fall down to half of minFlow (a drawn sheet whose flow dips stays: no
    // rebuild flicker at the threshold), and Lips, those at minFlow or more (new sheets are built only for these).
    void FindAll(WaterGrid g)
    {
        FindLips(_cells, _cellCount, g, 0.5f * minFlow, minDrop, _all);
        _lips.Clear();
        foreach (var l in _all) if (l.flow >= minFlow) _lips.Add(l);
    }

    // Diagnostic (2026-12-19 stream-look diagnosis 1.4): how often a fall forms in a cell whose landing column is
    // surrounded by lake. Logged once per component, the first time it happens; those cells draw no sheet.
    void CountPondHoles(WaterGrid g)
    {
        int n = 0, first = -1;
        for (int k = 0; k < _cellCount; k++) if (_cells[k].PondHole) { n++; if (first < 0) first = k; }
        PondHoleCells = n;
        PondHoleCellsMax = Math.Max(PondHoleCellsMax, n);
        if (n == 0 || _pondHoleLogged || g == null) return;
        _pondHoleLogged = true;
        var lc = _cells[first];
        int col = (int)lc.cell / WaterColumns.Layers;
        var at = new Vector3(g.Origin.x + (col % g.N + 0.5f) * g.Cell, lc.surface, g.Origin.z + (col / g.N + 0.5f) * g.Cell);
        Debug.Log($"[WaterFieldFalls] {n} of {_cellCount} lip cells fall into a hole in a pond (the landing column is surrounded by lake): " +
                  $"treated as drains, no sheet. First at {at}, surface {lc.surface:F2} m, flow {lc.flow:F3} m3/s (logged once).");
    }

    // Builds / keeps / removes the sheets for the current Lips.
    public void ApplyNow() => Apply();

    void LateUpdate()
    {
        var f = Field;
        var sim = f != null ? f.Sim : null;
        if (sim != _bound) { ClearSheets(); _lips.Clear(); _all.Clear(); _stage = 0; _bound = sim; _acc = interval; }
        if (sim == null || !Ensure()) return;
        if (_stage == 1 && _rCount.done)
        {
            // the counters: then only the records written, from each region
            _stage = 0;
            if (_pendingSim == sim && !_rCount.hasError)
            {
                var c = _rCount.GetData<uint>();
                Counts(c[0], c[1]);
                int stride = Marshal.SizeOf<LipCell>();
                if (_nLips > 0) _rLips = AsyncGPUReadback.Request(_bLips, _nLips * stride, 0);
                if (_nFed > 0) _rFed = AsyncGPUReadback.Request(_bLips, _nFed * stride, _lipCap * stride);
                _stage = 2;
            }
        }
        if (_stage == 2 && (_nLips == 0 || _rLips.done) && (_nFed == 0 || _rFed.done))
        {
            _stage = 0;
            if (_pendingSim == sim && (_nLips == 0 || !_rLips.hasError) && (_nFed == 0 || !_rFed.hasError))
            {
                if (_nLips > 0) Unity.Collections.NativeArray<LipCell>.Copy(_rLips.GetData<LipCell>(), 0, _cells, 0, _nLips);
                if (_nFed > 0) Unity.Collections.NativeArray<LipCell>.Copy(_rFed.GetData<LipCell>(), 0, _cells, _nLips, _nFed);
                _cellCount = _nLips + _nFed;
                CountPondHoles(f.Grid);
                FindAll(f.Grid);
                Apply();
            }
        }
        _acc += Time.deltaTime;
        if (_acc >= interval && _stage == 0)
        {
            _acc = 0f;
            Dispatch(sim, f.Grid);
            _rCount = AsyncGPUReadback.Request(_bCount);
            _pendingSim = sim; _stage = 1;
        }
    }

    // ------------------------------------------------------------------ lips from lip cells

    // A lip runs across its fall direction: along z for +-x falls, along x for +-z falls.
    static void Line(int dir, int i, int j, out int along, out int line)
    {
        if (dir < 2) { line = i; along = j; } else { line = j; along = i; }
    }

    // Lip cells and fed steps into falls: lateral groups (GroupSteps), joined where the water joins them (JoinSteps).
    // Falls below minFlow or minDrop are left out, and so are cells that fall into a hole in a pond (PondHole: drains,
    // not falls). Returns the number of those.
    public static int FindLips(LipCell[] cells, int count, WaterGrid g, float minFlow, float minDrop, List<Lip> dst)
    {
        dst.Clear();
        if (count <= 0 || g == null) return 0;
        int holes = 0;
        for (int r = 0; r < count; r++) if (cells[r].PondHole) holes++;
        if (holes > 0)
        {
            var kept = new LipCell[count - holes];
            int w = 0;
            for (int r = 0; r < count; r++) if (!cells[r].PondHole) kept[w++] = cells[r];
            cells = kept; count = w;
            if (count == 0) return holes;
        }
        var steps = new List<Step>();
        GroupSteps(cells, count, g, steps);
        var falls = new List<Lip>(steps.Count);
        JoinSteps(cells, steps, g, falls);
        foreach (var lip in falls)
            if (lip.flow >= minFlow && lip.drop >= minDrop) dst.Add(lip);
        return holes;
    }

    // Lateral groups of lip cells and fed steps: same direction, neighbours along the lip line (same line, adjacent along it),
    // surfaces within 1.5 cells. Each is one step (a Lip of one step) for JoinSteps.
    static void GroupSteps(LipCell[] cells, int count, WaterGrid g, List<Step> steps)
    {
        int L = WaterColumns.Layers, n = g.N;
        float c = g.Cell, tol = 1.5f * c;
        var byKey = new Dictionary<long, List<int>>(count);
        long Key(int dir, int line, int along) => ((long)dir * (n + 2) + line) * (n + 2) + along;
        for (int r = 0; r < count; r++)
        {
            int col = (int)cells[r].cell / L;
            Line(cells[r].Dir, col % n, col / n, out int along, out int line);
            long k = Key(cells[r].Dir, line, along);
            if (!byKey.TryGetValue(k, out var lst)) byKey[k] = lst = new List<int>(1);
            lst.Add(r);
        }
        var parent = new int[count];
        for (int r = 0; r < count; r++) parent[r] = r;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        for (int r = 0; r < count; r++)
        {
            int col = (int)cells[r].cell / L;
            Line(cells[r].Dir, col % n, col / n, out int along, out int line);
            if (!byKey.TryGetValue(Key(cells[r].Dir, line, along + 1), out var next)) continue;
            foreach (int s in next)
                if (Mathf.Abs(cells[s].surface - cells[r].surface) <= tol)
                {
                    int a = Find(r), b = Find(s);
                    if (a != b) parent[a] = b;
                }
        }
        var groups = new Dictionary<int, List<int>>();
        for (int r = 0; r < count; r++)
        {
            int root = Find(r);
            if (!groups.TryGetValue(root, out var lst)) groups[root] = lst = new List<int>();
            lst.Add(r);
        }
        foreach (var grp in groups.Values)
        {
            int dir = cells[grp[0]].Dir;
            var alongs = new HashSet<int>();
            double flow = 0, depth = 0, surf = 0, landY = 0, landDist = 0, landDepth = 0, alongSum = 0, caveW = 0, wSum = 0;
            int line0 = 0;
            var ids = new int[grp.Count];
            bool fed = true;
            for (int k = 0; k < grp.Count; k++)
            {
                var lc = cells[grp[k]];
                int col = (int)lc.cell / L;
                Line(dir, col % n, col / n, out int along, out int line);
                alongs.Add(along); alongSum += along; line0 = line;
                double w = Mathf.Max(lc.flow, 1e-6f);
                wSum += w;
                flow += lc.flow; depth += lc.depth; surf += lc.surface;
                landY += w * lc.landY; landDist += w * lc.landDist; landDepth += w * lc.landDepth;
                uint fl = lc.LandFlags != 0 ? lc.LandFlags : g.Flags[lc.cell];
                if ((fl & WaterColumns.FlagSky) == 0) caveW += w;
                ids[k] = (int)lc.cell;
                fed &= lc.FedStep;
            }
            Array.Sort(ids);
            int m = grp.Count;
            var lip = new Lip
            {
                dir = dir, cells = m, cellIds = ids,
                width = alongs.Count * c,
                flow = (float)flow,
                depth = (float)(depth / m),
                landDepth = (float)(landDepth / wSum),
                cave = caveW > 0.5 * wSum,
            };
            lip.speed = LipSpeed(lip.flow / lip.width, lip.depth);
            float faceLine = dir == 0 || dir == 2 ? line0 + 1 : line0;   // the face on the fall side of the lip cells
            float mid = (float)(alongSum / m) + 0.5f;
            float y = (float)(surf / m);
            lip.lipDir = dir == 0 ? Vector3.right : dir == 1 ? Vector3.left : dir == 2 ? Vector3.forward : Vector3.back;
            lip.lip = dir < 2
                ? new Vector3(g.Origin.x + faceLine * c, y, g.Origin.z + mid * c)
                : new Vector3(g.Origin.x + mid * c, y, g.Origin.z + faceLine * c);
            float ly = (float)(landY / wSum), ld = (float)(landDist / wSum);
            lip.landing = lip.lip + lip.lipDir * ld;
            lip.landing.y = ly;
            lip.drop = y - ly;
            lip.steps = 1;
            var st = new Step { lip = lip, fed = fed };
            st.recs.AddRange(grp);
            steps.Add(st);
        }
    }

    // One step of a fall: a lateral group of lip cells (FindLips), a true lip or a fed step.
    sealed class Step
    {
        public Lip lip;
        public bool fed;                       // every cell is a fed step (no fall bit)
        public readonly List<int> recs = new List<int>(2);
        public int next = -1, preds;           // the step its water lands on (JoinSteps), and how many land on it
    }

    static readonly int[] kDX = { 1, -1, 0, 0 }, kDZ = { 0, 0, 1, -1 };
    const float kPoolDepth = 0.15f;   // a landing this deep is standing water: the fall ends there
    const int kWalk = 8;              // cells a landing's water is followed downhill to the next step
    const int kWindow = 2;            // steps above and below a joint whose run must average 45 degrees

    // A fall is the water from one lip down to where it stops falling (2026-12-19 waterfall-rooms report and its fix
    // round 1). The field's columns turn a steep chute (CaveNetwork's cave falls: straight 56-75 degree tunnels from a
    // river's knee to its plunge pool) into a staircase: a lip, a landing on the chute floor, fed steps (the sim sets no
    // fall bit on a cell fed by a fall above; WaterFieldFalls.compute reports them as FedStep records) and the next lip.
    // Drawn one by one that was a dozen 2 m sheets and no waterfall. Steps are joined only where the WATER joins them:
    //  - successor: each record's landing cell (the layer its arc lands in), then up to kWalk cells to the linked
    //    neighbour with the lowest floor, level or down, or to a lip cell beside it (the true downhill path, through
    //    open intervals only: links need an open overlap, so never through rock to another layer). The first step reached, lower than the step and not behind
    //    its lip, is a candidate; the one most of the step's flow reaches is the successor. A landing in standing water
    //    (landDepth >= kPoolDepth) ends the walk there, and so does a flat run of more than 2 cells to the next lip (a
    //    pool between two falls);
    //  - steep: the run over the joint (kWindow steps up and down the chain, top lip to bottom lip) must average 45
    //    degrees or more, so a step-pool bed (1.5 m drops, 2 m pools: about 30 degrees) stays separate falls while the
    //    chute's staircase (its flat landings included) is one;
    //  - across: two steps whose cells are linked neighbours, surfaces within 1.5 cells, directions not opposite, and
    //    whose water lands together (landings within 1.5 cells plus a quarter of the smaller drop in height, 3 cells in
    //    plan) are one sheet of water (a chute 2-5 cells wide, parallel lanes). A pond's small outlet beside a big fall
    //    lands far from it and stays its own fall.
    // Each connected set of steps with at least one true lip is one Lip: the top lip, the landing of its lowest
    // terminal steps, the inflow (the steps nothing lands on), the lateral extent of its lips as the width, centred,
    // and a smooth fall line (the top lip's arc, then a height-weighted average of the steps, smoothed in plan, kept in
    // open air above the water and the floor). A single true lip is unchanged (spine null: the ballistic Arc). Fed
    // steps never draw on their own.
    static void JoinSteps(LipCell[] cells, List<Step> steps, WaterGrid g, List<Lip> falls)
    {
        int n = steps.Count;
        float c = g.Cell;
        var owner = new Dictionary<int, int>(n * 2);
        for (int s = 0; s < n; s++) foreach (int r in steps[s].recs) owner[(int)cells[r].cell] = s;
        var votes = new Dictionary<int, float>();
        var cand = new int[n];
        for (int a = 0; a < n; a++)
        {
            var A = steps[a];
            votes.Clear();
            cand[a] = -1;
            foreach (int r in A.recs)
            {
                int b = FollowLanding(cells[r], g, owner, out Vector3 land);
                if (b < 0 || b == a) continue;
                var B = steps[b].lip;
                if (B.lip.y > A.lip.lip.y - 0.25f * c) continue;   // strictly lower: chains never loop
                float h = Vector2.Distance(new Vector2(land.x, land.z), new Vector2(B.lip.x, B.lip.z));
                if (h > Mathf.Max(0f, land.y - B.lip.y) + 2f * c) continue;   // a pool or flat run between two falls
                Vector3 ahead = B.lip - A.lip.lip; ahead.y = 0f;
                if (Vector3.Dot(ahead, A.lip.lipDir) < -1.5f * c) continue;    // behind the lip
                votes.TryGetValue(b, out float v0);
                votes[b] = v0 + Mathf.Max(cells[r].flow, 1e-6f);
            }
            float bv = 0f;
            foreach (var kv in votes) if (kv.Value > bv || (kv.Value == bv && kv.Key < cand[a])) { bv = kv.Value; cand[a] = kv.Key; }
        }
        // the steepest feeder of each step (the window walks up through it)
        var up = new int[n];
        for (int s = 0; s < n; s++) up[s] = -1;
        for (int a = 0; a < n; a++)
        {
            int b = cand[a];
            if (b >= 0 && (up[b] < 0 || steps[a].lip.flow > steps[up[b]].lip.flow)) up[b] = a;
        }
        for (int a = 0; a < n; a++)
        {
            int b = cand[a];
            if (b < 0) continue;
            int top = a, bot = b;
            for (int k = 0; k < kWindow && up[top] >= 0; k++) top = up[top];
            for (int k = 0; k < kWindow && cand[bot] >= 0; k++) bot = cand[bot];
            Vector3 t = steps[top].lip.lip, f = steps[bot].lip.lip;   // lip to lip: each step's own fall counted once
            if (t.y - f.y < Vector2.Distance(new Vector2(t.x, t.z), new Vector2(f.x, f.z))) continue;   // under 45 degrees
            steps[a].next = b;
            steps[b].preds++;
        }
        // connected sets: successors and lateral neighbours
        var parent = new int[n];
        for (int s = 0; s < n; s++) parent[s] = s;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        void Union(int x, int y) { x = Find(x); y = Find(y); if (x != y) parent[x] = y; }
        for (int a = 0; a < n; a++)
        {
            if (steps[a].next >= 0) Union(a, steps[a].next);
            var A = steps[a].lip;
            foreach (int r in steps[a].recs)
            {
                uint id = cells[r].cell;
                for (int d = 0; d < 4; d++)
                {
                    int nb = LinkedNeighbour(g, (int)id, d);
                    if (nb < 0 || !owner.TryGetValue(nb, out int b) || b == a || Find(a) == Find(b)) continue;
                    var B = steps[b].lip;
                    if (A.dir == (B.dir ^ 1)) continue;   // flowing apart
                    var other = cells[steps[b].recs[0]];
                    foreach (int q in steps[b].recs) if ((int)cells[q].cell == nb) { other = cells[q]; break; }
                    if (Mathf.Abs(other.surface - cells[r].surface) > 1.5f * c) continue;
                    float dy = Mathf.Abs(A.landing.y - B.landing.y), dxz = Vector2.Distance(new Vector2(A.landing.x, A.landing.z), new Vector2(B.landing.x, B.landing.z));
                    if (dy > 1.5f * c + 0.25f * Mathf.Min(A.drop, B.drop) || dxz > 3f * c) continue;   // lands elsewhere
                    Union(a, b);
                }
            }
        }
        var sets = new Dictionary<int, List<int>>();
        for (int s = 0; s < n; s++)
        {
            int root = Find(s);
            if (!sets.TryGetValue(root, out var lst)) sets[root] = lst = new List<int>(1);
            lst.Add(s);
        }
        var lips = new List<Lip>(sets.Count);
        var members = new List<List<int>>(sets.Count);
        foreach (var set in sets.Values)
        {
            bool anyLip = false;
            foreach (int s in set) anyLip |= !steps[s].fed;
            if (!anyLip) continue;
            var l = set.Count == 1 ? steps[set[0]].lip : Fall(cells, steps, set, g);
            Way(cells, steps, set, g, owner, ref l);
            lips.Add(l);
            members.Add(set);
        }
        // parallel lanes: a fall lying on a bigger one (same way, inside its height range, within the half widths and
        // 1.5 cells of its line) whose water reaches it across open ground is part of its sheet
        var order = new List<int>(lips.Count);
        for (int k = 0; k < lips.Count; k++) order.Add(k);
        order.Sort((x, y) => lips[y].drop.CompareTo(lips[x].drop) != 0 ? lips[y].drop.CompareTo(lips[x].drop) : x.CompareTo(y));
        var kept = new List<int>();
        var into = new int[lips.Count];
        var fallOf = new Dictionary<int, int>(owner.Count);
        for (int k = 0; k < lips.Count; k++) foreach (int st in members[k]) foreach (int r in steps[st].recs) fallOf[(int)cells[r].cell] = k;
        foreach (int b in order)
        {
            into[b] = -1;
            foreach (int a in kept)
                if (Parallel(lips[a], lips[b], c) && Reaches(cells, steps, members[b], lips[b], lips[a], a, fallOf, g)) { into[b] = a; break; }
            if (into[b] < 0) kept.Add(b);
        }
        foreach (int a in kept)
        {
            List<int> set = null;
            for (int b = 0; b < lips.Count; b++)
                if (into[b] == a) { if (set == null) set = new List<int>(members[a]); set.AddRange(members[b]); }
            if (set == null) { falls.Add(lips[a]); continue; }
            var mf = Fall(cells, steps, set, g);
            Way(cells, steps, set, g, owner, ref mf);
            falls.Add(mf);
        }
    }

    // Whether fall b lies on the bigger fall a: running the same way (within 45 degrees in plan, against a's way over
    // b's heights), inside a's height range, and its top, middle and foot within the half widths and 1.5 cells of a's
    // line.
    static bool Parallel(in Lip a, in Lip b, float c)
    {
        if (b.lip.y > a.lip.y + c || b.landing.y < a.landing.y - 1.5f * c) return false;
        // a's way over b's height range where a runs there, else a's way overall
        Vector3 ra = a.way, rb = b.way;
        if (a.spine != null)
        {
            Vector3 d = LineAt(a.spine, b.landing.y) - LineAt(a.spine, b.lip.y); d.y = 0f;
            if (d.magnitude > c) ra = d.normalized;
        }
        if (Vector3.Dot(ra, rb) < 0.7071f) return false;
        float reach = 0.5f * (a.width + b.width) + 1.5f * c;
        for (int k = 0; k < 3; k++)
        {
            float y = Mathf.Lerp(b.lip.y, b.landing.y, 0.5f * k);
            Vector3 pb = b.spine != null ? LineAt(b.spine, y) : Vector3.Lerp(b.lip, b.landing, 0.5f * k);
            Vector3 pa = a.spine != null ? LineAt(a.spine, y) : Vector3.Lerp(a.lip, a.landing, Mathf.InverseLerp(a.lip.y, a.landing.y, y));
            if (Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(pb.x, pb.z)) > reach) return false;
        }
        return true;
    }

    // A fall's way in plan (Lip.way): top to foot when it runs more than a cell; else where its water goes from the
    // landing (the step it reaches, or the last cell of a walk that went downhill: a staircase lip on a diagonal chute
    // goes down the chute, not along its cell axis); else the lip's axis (wayFromAxis).
    static void Way(LipCell[] cells, List<Step> steps, List<int> set, WaterGrid g, Dictionary<int, int> owner, ref Lip l)
    {
        float c = g.Cell;
        Vector3 d = l.landing - l.lip; d.y = 0f;
        l.wayFromAxis = false;
        if (d.magnitude > c) { l.way = d.normalized; return; }
        int rBest = -1;   // the true lip record with the most water (a fed one if there is none)
        foreach (int s in set)
            foreach (int r in steps[s].recs)
                if (rBest < 0 || (cells[rBest].FedStep && !cells[r].FedStep) ||
                    (cells[rBest].FedStep == cells[r].FedStep && cells[r].flow > cells[rBest].flow)) rBest = r;
        if (rBest >= 0)
        {
            int b = FollowLanding(cells[rBest], g, owner, out Vector3 land, out int last);
            Vector3 to = Vector3.zero;
            bool have = false;
            if (b >= 0 && !set.Contains(b)) { to = steps[b].lip.lip; have = true; }
            else if (last >= 0)
            {
                // only a walk that went downhill says where the water goes (level ground: it spreads every way)
                int land0 = LayerHolding(g, Mathf.FloorToInt((land.x - g.Origin.x) / c), Mathf.FloorToInt((land.z - g.Origin.z) / c), land.y);
                int col = last / WaterColumns.Layers;
                to = new Vector3(g.Origin.x + (col % g.N + 0.5f) * c, 0f, g.Origin.z + (col / g.N + 0.5f) * c);
                have = land0 >= 0 && g.Floor[last] < g.Floor[land0] - 0.5f * c;
            }
            if (have)
            {
                Vector3 w = to - l.lip; w.y = 0f;
                if (w.magnitude > c) { l.way = w.normalized; return; }
            }
        }
        l.way = l.lipDir; l.wayFromAxis = true;
    }

    // Whether fall b's water reaches fall a across open ground: from one of b's lips, cell by cell toward a's line
    // (across b's run), every cell linked to the last and its floor at most 1.5 cells above that lip's water, until a
    // cell of a or one within a's half width of its line. A rock pillar or a wall between two falls keeps them apart.
    static bool Reaches(LipCell[] cells, List<Step> steps, List<int> bSteps, in Lip b, in Lip a, int aIndex, Dictionary<int, int> fallOf, WaterGrid g)
    {
        float c = g.Cell;
        int tries = 0;
        foreach (int st in bSteps)
            foreach (int r in steps[st].recs)
            {
                if (++tries > 8) return false;
                var rc = cells[r];
                var at = FacePoint(rc, g);
                Vector3 on = a.spine != null ? LineAt(a.spine, rc.surface) : Vector3.Lerp(a.lip, a.landing, Mathf.InverseLerp(a.lip.y, a.landing.y, rc.surface));
                Vector3 to = on - at; to.y = 0f;
                int d = Mathf.Abs(to.x) >= Mathf.Abs(to.z) ? (to.x >= 0f ? 0 : 1) : (to.z >= 0f ? 2 : 3);
                int cur = (int)rc.cell, n = Mathf.CeilToInt(to.magnitude / c) + 1;
                for (int k = 0; k <= n; k++)
                {
                    if (fallOf.TryGetValue(cur, out int f) && f == aIndex) return true;
                    int col = cur / WaterColumns.Layers;
                    var p = new Vector2(g.Origin.x + (col % g.N + 0.5f) * c, g.Origin.z + (col / g.N + 0.5f) * c);
                    if (k > 0 && Vector2.Distance(p, new Vector2(on.x, on.z)) <= 0.5f * a.width) return true;
                    if (k == n) break;
                    int nb = LinkedNeighbour(g, cur, d);
                    if (nb < 0 || g.Floor[nb] > rc.surface + 1.5f * c) break;
                    cur = nb;
                }
            }
        return false;
    }

    // The cell-layer that layer `idx` exchanges water with in direction d, or -1.
    static int LinkedNeighbour(WaterGrid g, int idx, int d)
    {
        int L = WaterColumns.Layers;
        uint l = (g.Links[idx] >> (d * 8)) & 255u;
        if (l == 255u) return -1;
        int col = idx / L, i = col % g.N + kDX[d], j = col / g.N + kDZ[d];
        if (i < 0 || j < 0 || i >= g.N || j >= g.N) return -1;
        int nb = g.Index(i, j, (int)l);
        return (g.Flags[nb] & WaterColumns.FlagValid) != 0 ? nb : -1;
    }

    // Where a record's water lands (the point, and its cell-layer: the open interval holding the landing height).
    static Vector3 LandingPoint(in LipCell r, WaterGrid g)
    {
        int col = (int)r.cell / WaterColumns.Layers, d = r.Dir;
        float c = g.Cell, run = 0.5f * c + 0.01f + r.landDist;
        return new Vector3(g.Origin.x + (col % g.N + 0.5f) * c + kDX[d] * run, r.landY, g.Origin.z + (col / g.N + 0.5f) * c + kDZ[d] * run);
    }

    static Vector3 FacePoint(in LipCell r, WaterGrid g)
    {
        int col = (int)r.cell / WaterColumns.Layers, d = r.Dir;
        float c = g.Cell;
        return new Vector3(g.Origin.x + (col % g.N + 0.5f + 0.5f * kDX[d]) * c, r.surface, g.Origin.z + (col / g.N + 0.5f + 0.5f * kDZ[d]) * c);
    }

    // The valid layer of column (i, j) whose open interval holds y (0.1 m of slack), the highest such; -1 if none.
    static int LayerHolding(WaterGrid g, int i, int j, float y)
    {
        if (i < 0 || j < 0 || i >= g.N || j >= g.N) return -1;
        int best = -1; float bf = float.NegativeInfinity;
        for (int l = 0; l < WaterColumns.Layers; l++)
        {
            int idx = g.Index(i, j, l);
            if ((g.Flags[idx] & WaterColumns.FlagValid) == 0) continue;
            if (g.Floor[idx] <= y + 0.1f && g.Ceil[idx] >= y - 0.1f && g.Floor[idx] > bf) { bf = g.Floor[idx]; best = idx; }
        }
        return best;
    }

    // The step the record's water reaches from its landing (see JoinSteps), or -1.
    static int FollowLanding(in LipCell r, WaterGrid g, Dictionary<int, int> owner, out Vector3 land) => FollowLanding(r, g, owner, out land, out _);

    // ... and the last cell the water reached (-1 when it lands nowhere).
    static int FollowLanding(in LipCell r, WaterGrid g, Dictionary<int, int> owner, out Vector3 land, out int last)
    {
        land = LandingPoint(r, g);
        int cur = LayerHolding(g, Mathf.FloorToInt((land.x - g.Origin.x) / g.Cell), Mathf.FloorToInt((land.z - g.Origin.z) / g.Cell), land.y);
        last = cur;
        if (cur < 0 || cur == (int)r.cell) return -1;
        Span<int> seen = stackalloc int[kWalk + 2];
        int ns = 0;
        seen[ns++] = (int)r.cell;
        for (int k = 0; ; k++)
        {
            if (owner.TryGetValue(cur, out int s)) return s;
            if (k == kWalk || (k == 0 && r.landDepth >= kPoolDepth)) return -1;
            seen[ns++] = cur;
            // a lip beside us that our water can enter takes it; else the lowest linked neighbour, level or down
            int best = -1; float bf = g.Floor[cur] + 0.05f;
            for (int d = 0; d < 4; d++)
            {
                int nb = LinkedNeighbour(g, cur, d);
                if (nb < 0 || g.Floor[nb] > g.Floor[cur] + 0.1f) continue;
                bool was = false;
                for (int q = 0; q < ns && !was; q++) was = seen[q] == nb;
                if (was) continue;
                if (owner.ContainsKey(nb)) { best = nb; break; }
                if (g.Floor[nb] < bf) { bf = g.Floor[nb]; best = nb; }
            }
            if (best < 0) return -1;
            cur = best;
            last = cur;
        }
    }

    // One connected set of steps as one Lip (see JoinSteps).
    static Lip Fall(LipCell[] cells, List<Step> steps, List<int> set, WaterGrid g)
    {
        float c = g.Cell;
        int top = -1;
        foreach (int s in set) if (!steps[s].fed && (top < 0 || steps[s].lip.lip.y > steps[top].lip.lip.y)) top = s;
        var head = steps[top].lip;
        // the foot: the terminal steps (their water lands nowhere further) within 2 m of the lowest, flow-weighted
        float lowest = float.MaxValue;
        foreach (int s in set) if (steps[s].next < 0) lowest = Mathf.Min(lowest, steps[s].lip.landing.y);
        Vector3 foot = Vector3.zero; double fw = 0, footDepth = 0, inflow = 0, caveW = 0, allW = 0;
        var ids = new List<int>();
        var pts = new List<Vector4>();   // xyz, weight: every record's face and landing
        var surf = new Dictionary<int, float>();
        foreach (int s in set)
        {
            var st = steps[s];
            if (st.next < 0 && st.lip.landing.y <= lowest + 2f)
            {
                double w = Mathf.Max(st.lip.flow, 1e-6f);
                foot += st.lip.landing * (float)w; fw += w; footDepth += w * st.lip.landDepth;
            }
            allW += Mathf.Max(st.lip.flow, 1e-6f);
            if (st.lip.cave) caveW += Mathf.Max(st.lip.flow, 1e-6f);
            ids.AddRange(st.lip.cellIds);
            foreach (int r in st.recs)
            {
                float w = Mathf.Max(cells[r].flow, 1e-6f);
                var fp = FacePoint(cells[r], g);
                pts.Add(new Vector4(fp.x, fp.y, fp.z, w));
                var lp = LandingPoint(cells[r], g);
                pts.Add(new Vector4(lp.x, lp.y, lp.z, w));
                int idx = (int)cells[r].cell;
                surf[idx] = surf.TryGetValue(idx, out float sv) ? Mathf.Max(sv, cells[r].surface) : cells[r].surface;
            }
        }
        foot /= (float)fw;
        // the fall's water: the most that crosses one 1.5 m band of height over its lips (a lane's next lip is more
        // than 1.5 m lower, so a band holds each lane once: the same water is not counted once per step)
        {
            var band = new Dictionary<int, double>();
            foreach (int s in set)
                foreach (int r in steps[s].recs)
                {
                    int bi = Mathf.FloorToInt((head.lip.y - cells[r].surface) / 1.5f);
                    band.TryGetValue(bi, out double q0);
                    band[bi] = q0 + cells[r].flow;
                }
            inflow = head.flow;
            foreach (var q in band.Values) inflow = Math.Max(inflow, q);
        }
        var m = head;
        m.steps = set.Count;
        m.flow = (float)inflow;
        m.cave = caveW > 0.5 * allW;
        m.landDepth = (float)(footDepth / fw);
        ids.Sort();
        int u = 0;
        for (int k = 0; k < ids.Count; k++) if (k == 0 || ids[k] != ids[k - 1]) ids[u++] = ids[k];
        m.cellIds = ids.GetRange(0, u).ToArray();
        m.cells = u;
        if (head.lip.y - foot.y < 0.5f) { m.landing = foot; m.drop = head.lip.y - foot.y; return m; }

        // the fall line: the top lip's arc, from the middle of the lips level with it (parallel lanes' tops), then the
        // steps averaged by height (sigma 2 m), smoothed in plan
        Vector3 top0 = head.lip, T0 = new Vector3(-head.lipDir.z, 0f, head.lipDir.x);
        {
            float lo = 0f, hi = 0f;
            for (int k = 0; k < pts.Count; k += 2)
            {
                var p = new Vector3(pts[k].x, pts[k].y, pts[k].z);
                if (Mathf.Abs(p.y - head.lip.y) > 0.5f * c || Mathf.Abs(Vector3.Dot(p - head.lip, head.lipDir)) > 1.5f * c) continue;
                float t = Vector3.Dot(p - head.lip, T0);
                if (Mathf.Abs(t) > 0.5f * head.width + 3f * c) continue;
                lo = Mathf.Min(lo, t); hi = Mathf.Max(hi, t);
            }
            top0 += T0 * (0.5f * (lo + hi));
        }
        float run0 = Vector2.Distance(new Vector2(head.lip.x, head.lip.z), new Vector2(head.landing.x, head.landing.z));
        var spine = Arc(top0, head.lipDir, head.speed, Mathf.Max(head.landing.y, foot.y), run0);
        float yArc = spine[spine.Count - 1].y;
        for (float y = yArc - 0.5f; y > foot.y + 0.25f; y -= 0.5f)
        {
            double sx = 0, sz = 0, sw = 0;
            foreach (var p in pts)
            {
                float t = (p.y - y) / 2f;
                if (t * t > 9f) continue;
                double w = p.w * Math.Exp(-t * t);
                sx += w * p.x; sz += w * p.z; sw += w;
            }
            var prev = spine[spine.Count - 1];
            spine.Add(sw > 1e-9 ? new Vector3((float)(sx / sw), y, (float)(sz / sw)) : new Vector3(prev.x, y, prev.z));
        }
        spine.Add(new Vector3(foot.x, Mathf.Min(foot.y, spine[spine.Count - 1].y - 0.01f), foot.z));
        var arr = spine.ToArray();
        SmoothPlan(arr, 16);   // 1-2-1 passes over 0.5 m of height: a plan sigma of about 1.4 m

        // across: the lateral extent of the lips about the line in 2 m bands of height; the sheet is as wide as the
        // median band (the chute's lanes, not the widest ledge they spill over) and centred on each band's extent
        Vector3 runDir = foot - head.lip; runDir.y = 0f;
        Vector3 R = runDir.magnitude > c ? runDir.normalized : head.lipDir;
        Vector3 T = new Vector3(-R.z, 0f, R.x);
        float y0 = arr[0].y;
        int bands = Mathf.Max(1, Mathf.CeilToInt((y0 - arr[arr.Length - 1].y) / 2f) + 1);
        var bMin = new float[bands]; var bMax = new float[bands]; var bAny = new bool[bands];
        for (int k = 0; k < pts.Count; k += 2)   // the lips (every record's face; its landing follows it)
        {
            var p = pts[k];
            float t = Vector3.Dot(new Vector3(p.x, p.y, p.z) - LineAt(arr, p.y), T);
            int bi = Mathf.Clamp(Mathf.FloorToInt((y0 - p.y) / 2f), 0, bands - 1);
            if (!bAny[bi]) { bMin[bi] = bMax[bi] = t; bAny[bi] = true; }
            else { bMin[bi] = Mathf.Min(bMin[bi], t); bMax[bi] = Mathf.Max(bMax[bi], t); }
        }
        var ext = new List<float>(bands);
        var mid = new float[bands];
        for (int bi = 0; bi < bands; bi++) if (bAny[bi]) { ext.Add(bMax[bi] - bMin[bi]); mid[bi] = 0.5f * (bMin[bi] + bMax[bi]); }
        ext.Sort();
        m.width = Mathf.Max(head.width, (ext.Count > 0 ? ext[ext.Count / 2] : 0f) + c);
        // bands without lips take the nearest band's centre; then smoothed
        for (int bi = 0, last = -1; bi < bands; bi++)
        {
            if (bAny[bi]) { if (last < 0) for (int q = 0; q < bi; q++) mid[q] = mid[bi]; else for (int q = last + 1; q < bi; q++) mid[q] = Mathf.Lerp(mid[last], mid[bi], (q - last) / (float)(bi - last)); last = bi; }
            else if (bi == bands - 1 && last >= 0) for (int q = last + 1; q < bands; q++) mid[q] = mid[last];
        }
        var tmp = new float[bands];
        for (int pass = 0; pass < 4; pass++)
        {
            for (int bi = 0; bi < bands; bi++) tmp[bi] = 0.25f * mid[Mathf.Max(0, bi - 1)] + 0.5f * mid[bi] + 0.25f * mid[Mathf.Min(bands - 1, bi + 1)];
            Array.Copy(tmp, mid, bands);
        }
        for (int k = 0; k < arr.Length; k++)
        {
            float fb = Mathf.Clamp((y0 - arr[k].y) / 2f - 0.5f, 0f, bands - 1);
            int b0 = Mathf.FloorToInt(fb), b1 = Mathf.Min(bands - 1, b0 + 1);
            arr[k] += T * Mathf.Lerp(mid[b0], mid[b1], fb - b0);
        }

        // in open air: above the floor and the water, under the ceiling. Each point that is not gets the smallest push
        // down the run, back, or to either side that is; the pushes are spread over their neighbours and smoothed, so
        // the line bends round a ledge or a wall rather than stepping out of it; a point still in rock or water after
        // that is pushed alone.
        var push = new Vector3[arr.Length];
        var wide = new Vector3[arr.Length];
        for (int iter = 0; iter < 3; iter++)
        {
            bool any = false;
            for (int k = 0; k < arr.Length; k++) { push[k] = k == 0 ? Vector3.zero : PushToOpen(g, arr[k], R, T, surf); any |= push[k] != Vector3.zero; }
            if (!any) break;
            for (int k = 0; k < arr.Length; k++)
            {
                Vector3 best = Vector3.zero;
                for (int q = Mathf.Max(1, k - 4); q <= Mathf.Min(arr.Length - 1, k + 4); q++) if (push[q].sqrMagnitude > best.sqrMagnitude) best = push[q];
                wide[k] = k == 0 ? Vector3.zero : best;
            }
            for (int pass = 0; pass < 6; pass++)
            {
                for (int k = 1; k + 1 < arr.Length; k++) push[k] = 0.25f * wide[k - 1] + 0.5f * wide[k] + 0.25f * wide[k + 1];
                for (int k = 1; k + 1 < arr.Length; k++) wide[k] = push[k];
            }
            for (int k = 1; k < arr.Length; k++) arr[k] += wide[k];
        }
        for (int k = 1; k < arr.Length; k++) arr[k] += PushToOpen(g, arr[k], R, T, surf);
        m.spine = arr;
        m.lip = arr[0];
        m.landing = arr[arr.Length - 1];
        m.drop = m.lip.y - m.landing.y;
        m.lipDir = R;
        return m;
    }

    // Plan (xz) smoothing of a fall line, its ends kept.
    static void SmoothPlan(Vector3[] a, int passes)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            Vector3 prev = a[0];
            for (int k = 1; k + 1 < a.Length; k++)
            {
                Vector3 b = a[k], d = a[k + 1];
                a[k] = new Vector3(0.25f * prev.x + 0.5f * b.x + 0.25f * d.x, b.y, 0.25f * prev.z + 0.5f * b.z + 0.25f * d.z);
                prev = b;
            }
        }
    }

    // The smallest push along +-R (0.25 m steps, up to 3 m) that puts p in open air, else the smallest along +-T (a wall
    // beside the line); zero when it is open or none does.
    static Vector3 PushToOpen(WaterGrid g, Vector3 p, Vector3 R, Vector3 T, Dictionary<int, float> surf)
    {
        if (Open(g, p, surf)) return Vector3.zero;
        for (int axis = 0; axis < 2; axis++)
        {
            Vector3 A = axis == 0 ? R : T;
            for (float o = 0.25f; o <= 3f; o += 0.25f)
            {
                if (Open(g, p + A * o, surf)) return A * o;
                if (Open(g, p - A * o, surf)) return -A * o;
            }
        }
        return Vector3.zero;
    }

    // Whether p is in open air at least 5 cm above its column's floor and water (a known step surface there) and under
    // its ceiling. Inside the scanned band (Origin.y to ScanTop) a point in no open interval is in rock, a column with
    // none at all included (a tunnel's wall); off the grid or out of the band is unknown, taken as open.
    static bool Open(WaterGrid g, Vector3 p, Dictionary<int, float> surf)
    {
        int i = Mathf.FloorToInt((p.x - g.Origin.x) / g.Cell), j = Mathf.FloorToInt((p.z - g.Origin.z) / g.Cell);
        if (i < 0 || j < 0 || i >= g.N || j >= g.N || p.y < g.Origin.y || p.y > g.ScanTop) return true;
        for (int l = 0; l < WaterColumns.Layers; l++)
        {
            int idx = g.Index(i, j, l);
            if ((g.Flags[idx] & WaterColumns.FlagValid) == 0) continue;
            float bed = g.Floor[idx];
            if (surf.TryGetValue(idx, out float s)) bed = Mathf.Max(bed, s);
            if (p.y >= bed + 0.05f && p.y <= g.Ceil[idx] - 0.05f) return true;
        }
        return false;
    }

    // The point of a fall line at height y (its top above, its foot below).
    static Vector3 LineAt(Vector3[] spine, float y)
    {
        if (y >= spine[0].y) return spine[0];
        for (int i = 0; i + 1 < spine.Length; i++)
            if (spine[i + 1].y <= y) return Vector3.Lerp(spine[i], spine[i + 1], Mathf.InverseLerp(spine[i].y, spine[i + 1].y, y));
        return spine[spine.Length - 1];
    }

    // ------------------------------------------------------------------ sheet matching (pure, for tests and tools)

    // Whether a built sheet's lip `a` still shows lip `b`. Single lips: the same direction, 80 % of the cells, flow and
    // drop within rebuildChange. Falls (spines): the top within 2 cells (or half the width), the foot within 3 cells (or
    // 10 % of the drop), the width within 1.5 cells (or 30 %): a fall whose steps flicker or whose flow ramps keeps its
    // sheet.
    public static bool SameSheet(in Lip a, in Lip b, float cell, float rebuildChange = 0.2f)
    {
        if (a.cave != b.cave) return false;
        if (a.spine == null && b.spine == null)
        {
            if (a.dir != b.dir) return false;
            float overlap = Shared(a.cellIds, b.cellIds) / (float)Mathf.Max(a.cells, b.cells);
            if (overlap < 1f - rebuildChange) return false;
            if (Mathf.Abs(a.flow - b.flow) > rebuildChange * Mathf.Max(a.flow, 1e-4f)) return false;
            return Mathf.Abs(a.drop - b.drop) <= Mathf.Max(0.5f, rebuildChange * a.drop);
        }
        if ((a.lip - b.lip).magnitude > Mathf.Max(2f * cell, 0.5f * a.width)) return false;
        if ((a.landing - b.landing).magnitude > Mathf.Max(3f * cell, 0.1f * a.drop)) return false;
        return Mathf.Abs(a.width - b.width) <= Mathf.Max(1.5f * cell, 0.3f * a.width);
    }

    // Whether lip w lies on the built sheet `a` (its top on a's fall line within the half widths and a cell, between
    // a's top and foot): a fragment of a's water (a step that flickered and split the fall).
    public static bool OnSheet(in Lip a, in Lip w, float cell)
    {
        if (w.lip.y > a.lip.y + 0.5f * cell || w.lip.y < a.landing.y - 0.5f * cell || w.landing.y < a.landing.y - 1.5f * cell) return false;
        Vector3 on = a.spine != null ? LineAt(a.spine, w.lip.y)
                                     : Vector3.Lerp(a.lip, a.landing, Mathf.InverseLerp(a.lip.y, a.landing.y, w.lip.y));
        return Vector2.Distance(new Vector2(on.x, on.z), new Vector2(w.lip.x, w.lip.z)) <= 0.5f * (a.width + w.width) + cell;
    }

    // Which built sheets still show a wanted lip (haveMatch: the want index, or -1) and which wanted lips need a new
    // sheet (wantBuild). A sheet unmatched for `misses + 1 <= grace` scans stays (hysteresis: a step that flickers for
    // a scan does not rebuild the fall), and a wanted lip lying on a staying sheet builds nothing. An unmatched sheet
    // lying on a wanted lip that is not on it in turn (the fall grew longer) is dropped at once (haveMatch -2). A wanted
    // lip under buildFlow keeps a sheet it matches but never builds one (flow hysteresis at the minFlow threshold).
    public static void PlanSheets(IReadOnlyList<Lip> have, IReadOnlyList<int> misses, IReadOnlyList<Lip> want, float cell,
                                  int grace, int[] haveMatch, bool[] wantBuild, float rebuildChange = 0.2f, float buildFlow = 0f)
    {
        var taken = new bool[want.Count];
        for (int h = 0; h < have.Count; h++)
        {
            haveMatch[h] = -1;
            for (int w = 0; w < want.Count; w++)
                if (!taken[w] && SameSheet(have[h], want[w], cell, rebuildChange)) { haveMatch[h] = w; taken[w] = true; break; }
        }
        // an unmatched sheet a new or kept lip covers (the fall grew past it) goes now (-2), not after its grace
        for (int h = 0; h < have.Count; h++)
        {
            if (haveMatch[h] >= 0) continue;
            for (int w = 0; w < want.Count; w++)
                if (!taken[w] && want[w].flow >= buildFlow && OnSheet(want[w], have[h], cell) && !OnSheet(have[h], want[w], cell)) { haveMatch[h] = -2; break; }
        }
        for (int w = 0; w < want.Count; w++)
        {
            wantBuild[w] = !taken[w] && want[w].flow >= buildFlow;
            if (!wantBuild[w]) continue;
            for (int h = 0; h < have.Count && wantBuild[w]; h++)
                if ((haveMatch[h] >= 0 || (haveMatch[h] == -1 && misses[h] + 1 <= grace)) && OnSheet(have[h], want[w], cell)) wantBuild[w] = false;
        }
    }

    static int Shared(int[] a, int[] b)
    {
        int i = 0, j = 0, s = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { s++; i++; j++; }
            else if (a[i] < b[j]) i++; else j++;
        }
        return s;
    }

    // Speed (m/s) of water leaving a lip carrying qm m^2/s at depth d (mirrors the compute's LipSpeed): at least
    // critical flow u_c = (g qm)^(1/3) at the brink, up to 1.5 u_c for a fast approach.
    public static float LipSpeed(float qm, float d)
    {
        float uc = Mathf.Pow(Mathf.Max(WaterFieldSim.Gravity * qm, 1e-9f), 1f / 3f);
        return Mathf.Clamp(qm / Mathf.Max(d, 1e-3f), uc, 1.5f * uc);
    }

    // The fall line: water leaving the lip at v0 (horizontal) and falling, sampled by fallen height, stopping across at
    // the traced landing distance (an arc cut short by a wall goes straight down from there).
    public static List<Vector3> Arc(Vector3 lip, Vector3 dir, float v0, float landY, float landDist)
    {
        float drop = Mathf.Max(0.5f, lip.y - landY);
        int n = Mathf.Clamp(Mathf.CeilToInt(drop / 0.5f), 6, 160);
        var s = new List<Vector3>(n + 1);
        for (int k = 0; k <= n; k++)
        {
            float sf = drop * k / n;
            float t = Mathf.Sqrt(2f * sf / WaterFieldSim.Gravity);
            s.Add(lip + dir * Mathf.Min(v0 * t, Mathf.Max(0f, landDist)) + Vector3.down * sf);
        }
        return s;
    }

    // ------------------------------------------------------------------ sheets

    Vector3 ViewerPos()
    {
        var f = Field;
        if (f.viewer != null) return f.viewer.position;
        var cam = Camera.main;
        return cam != null ? cam.transform.position : f.Centre;
    }

    void Apply()
    {
        var vp = ViewerPos();
        var want = new List<Lip>();
        foreach (var l in _all)
            if ((l.lip - vp).sqrMagnitude <= drawRange * drawRange) want.Add(l);
        want.Sort((a, b) => (a.lip - vp).sqrMagnitude.CompareTo((b.lip - vp).sqrMagnitude));
        if (want.Count > maxSheets) want.RemoveRange(maxSheets, want.Count - maxSheets);

        var have = new List<Lip>(_sheets.Count);
        var misses = new List<int>(_sheets.Count);
        foreach (var sh in _sheets) { have.Add(sh.lip); misses.Add(sh.misses); }
        var match = new int[have.Count];
        var build = new bool[want.Count];
        float cell = Field != null && Field.Grid != null ? Field.Grid.Cell : 1f;
        PlanSheets(have, misses, want, cell, graceScans, match, build, rebuildChange, minFlow);
        var next = new List<Sheet>(want.Count);
        for (int s = 0; s < _sheets.Count; s++)
        {
            var sh = _sheets[s];
            if (match[s] >= 0) { sh.misses = 0; next.Add(sh); }
            else if (match[s] == -1 && sh.misses + 1 <= graceScans) { sh.misses++; next.Add(sh); }
            else Drop(sh);
        }
        for (int w = 0; w < want.Count; w++)
        {
            if (!build[w]) continue;
            var sh = Build(want[w]);
            if (sh != null) next.Add(sh);
        }
        _sheets.Clear();
        _sheets.AddRange(next);
    }

    static void Drop(Sheet s)
    {
        foreach (var m in s.meshes) Kill(m);
        Kill(s.go);
    }

    void ClearSheets()
    {
        foreach (var s in _sheets) Drop(s);
        _sheets.Clear();
    }

    Transform Root()
    {
        if (_root != null) return _root;
        var go = new GameObject("Fall sheets");
        go.transform.SetParent(transform, false);
        _root = go.transform;
        return _root;
    }

    Material FallMaterial(bool cave)
    {
        var m = cave ? _fallCave : _fallSky;
        if (m != null) return m;
        var sh = Shader.Find("MarchingCubes/WaterFall");
        if (sh == null) return null;
        m = new Material(sh) { name = cave ? "WaterField fall (cave)" : "WaterField fall", hideFlags = HideFlags.DontSave };
        m.SetFloat("_CaveDark", cave ? 1f : 0f);
        var atlas = WaterParticles.FallAtlas;
        if (atlas != null) { m.SetTexture("_Atlas", atlas); m.SetFloat("_UseAtlas", 1f); }
        if (cave) _fallCave = m; else _fallSky = m;
        return m;
    }

    Material StrandMaterial(bool cave)
    {
        var m = cave ? _strandCave : _strandSky;
        if (m != null) return m;
        var sh = Shader.Find("MarchingCubes/WaterFallStrands");
        var atlas = WaterParticles.FallAtlas;
        if (sh == null || atlas == null) return null;
        m = new Material(sh) { name = cave ? "WaterField fall strands (cave)" : "WaterField fall strands", hideFlags = HideFlags.DontSave };
        m.SetTexture("_Atlas", atlas);
        m.SetFloat("_CaveDark", cave ? 1f : 0f);
        if (cave) _strandCave = m; else _strandSky = m;
        return m;
    }

    Material MistMaterial(bool cave, out bool lit)
    {
        if (cave)
        {
            if (_mistCave == null) _mistCave = WaterParticles.LitSoftMaterial("WaterField fall mist (cave)", true, out _mistCaveLit);
            lit = _mistCaveLit; return _mistCave;
        }
        if (_mistSky == null) _mistSky = WaterParticles.LitSoftMaterial("WaterField fall mist", false, out _mistSkyLit);
        lit = _mistSkyLit; return _mistSky;
    }

    // Unlit particles would glow in a dark cave: dimmed there (WaterRivers.Tint).
    static Color Tint(Color c, bool cave, bool lit) => cave && !lit ? new Color(c.r * 0.22f, c.g * 0.22f, c.b * 0.22f, c.a * 0.7f) : c;

    Sheet Build(Lip l)
    {
        var mat = FallMaterial(l.cave);
        if (mat == null) return null;
        float v0 = Mathf.Clamp(l.speed, 0.6f, 6f);
        float landDist = Vector2.Distance(new Vector2(l.lip.x, l.lip.z), new Vector2(l.landing.x, l.landing.z));
        var spine = l.spine != null && l.spine.Length >= 2 ? new List<Vector3>(l.spine) : Arc(l.lip, l.lipDir, l.speed, l.landing.y, landDist);
        uint seed = (uint)(l.cellIds[0] * 131 + l.dir);
        var s = new Sheet { lip = l };
        s.go = new GameObject($"Fall sheet {l.width:F0} m x {l.drop:F0} m");
        s.go.transform.SetParent(Root(), false);
        var mesh = WaterRivers.BuildFallMesh(spine, l.lipDir, l.width, v0, seed, true);
        s.meshes.Add(mesh);
        s.go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = s.go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        var strandMat = l.width <= narrowFallWidth ? StrandMaterial(l.cave) : null;
        if (strandMat != null)
        {
            var sgo = new GameObject("Fall strands");
            sgo.transform.SetParent(s.go.transform, false);
            var sm = WaterRivers.BuildStrandMesh(spine, l.lipDir, l.width, v0, seed);
            s.meshes.Add(sm);
            sgo.AddComponent<MeshFilter>().sharedMesh = sm;
            var smr = sgo.AddComponent<MeshRenderer>();
            smr.sharedMaterial = strandMat;
            smr.shadowCastingMode = ShadowCastingMode.Off;
            smr.receiveShadows = false;
            var lod = s.go.AddComponent<WaterFallLod>();
            lod.near = smr; lod.far = mr; lod.range = strandRange;
            lod.centre = spine[spine.Count / 2];
        }
        var mist = MistMaterial(l.cave, out bool lit);
        float k = WaterRivers.MistScale(l.drop, l.width);
        var sprayGo = new GameObject("Fall spray");
        sprayGo.transform.SetParent(s.go.transform, false);
        sprayGo.AddComponent<WaterFallSpray>().Set(spine, l.lipDir, l.width, v0, k, mist, Tint(new Color(0.92f, 0.96f, 1f, 1f), l.cave, lit));
        Mist(s.go.transform, l, k, mist, lit);
        Splash(s.go.transform, l, mist, lit);
        Rebuilt++;
        return s;
    }

    // Mist at the landing (WaterRivers.MakeMist's settings): faint puffs that build up, scaled by MistScale.
    void Mist(Transform parent, Lip l, float k, Material mat, bool lit)
    {
        var go = new GameObject("Fall mist");
        go.transform.SetParent(parent, false);
        go.transform.position = l.landing + Vector3.up * 0.3f;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f + 1.5f * k, 2.5f + 3f * k);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f + 0.4f * k, 1f + 2.5f * k);
        main.startSize = new ParticleSystem.MinMaxCurve(0.5f + 1.2f * k, 1.2f + 3.5f * k);
        main.startColor = Tint(new Color(0.9f, 0.95f, 1f, Mathf.Clamp(0.03f + 0.05f * k, 0.03f, 0.1f)), l.cave, lit);
        main.gravityModifier = -0.02f;
        main.maxParticles = Mathf.Clamp(Mathf.RoundToInt(30f + 270f * k), 20, Mathf.Max(20, mistMaxParticles));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = Mathf.Clamp(mistRate * 60f * k, 3f, 160f);
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Hemisphere;
        shape.radius = Mathf.Max(0.5f, 0.5f * l.width + 1.5f * k);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.8f));
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
    }

    // Whitewater at the impact (WaterRivers.MakeSplash's settings): short-lived, fast, bright spray; rate by drop x width.
    void Splash(Transform parent, Lip l, Material mat, bool lit)
    {
        var go = new GameObject("Fall splash");
        go.transform.SetParent(parent, false);
        go.transform.position = l.landing + Vector3.up * 0.2f;
        go.transform.rotation = Quaternion.FromToRotation(Vector3.forward, Vector3.up);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.4f, 1.1f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(2f, 5f + 0.3f * l.drop);
        main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 1.2f);
        main.startColor = Tint(new Color(1f, 1f, 1f, 0.35f), l.cave, lit);
        main.gravityModifier = 1f;
        main.maxParticles = Mathf.Max(8, mistMaxParticles);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = Mathf.Clamp(6f * l.drop * l.width, 20f, 300f);
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 35f;
        shape.radius = Mathf.Max(0.5f, 0.45f * l.width);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
    }
}
