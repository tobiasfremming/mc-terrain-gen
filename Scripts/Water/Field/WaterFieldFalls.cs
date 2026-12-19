using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Fall sheets of the water field (plan 2026-12-18-water-field-phase2, Task D). Every `interval` s a compute pass
// (Shaders/Water/Field/WaterFieldFalls.compute) compacts the sim's fall-lip cells (FallMaskBuffer) into a small list
// with their outflow and their LANDING (a ballistic arc from the lip speed traced on the GPU through the columns'
// open intervals to the first water surface or floor below); the list is read back asynchronously (a few KB, never the
// whole window). Lip cells next to each other along the lip line, falling the same way at about the same height, form
// one lip: width = chain length x cell, flow = the cells' summed outflow, speed = LipSpeed(flow / width, depth).
//
// Each lip is drawn with the old falls' look (WaterRivers, which the user rates highly in the caves): the layered core
// and whitewater shell (MarchingCubes/WaterFall, WaterRivers.BuildFallMesh on the ballistic spine), falling strands
// near the camera for narrow falls (WaterFallStrands + WaterFallLod), spray shed along the drop (WaterFallSpray), and
// at the landing a whitewater splash and a mist cloud (WaterRivers' foot mist and splash settings). A lip whose landing
// has no open sky is a cave fall: _CaveDark on the sheets, the mist lit only by lanterns (dark underground).
//
// A lip's visuals are rebuilt only when its cells (overlap), flow or drop change by more than `rebuildChange` (20 %);
// lips that vanish (a dig moved the lip) are destroyed at the next pass, so a sheet follows its lip within ~1 s.
// The debug renderer's curtains are off while this component is enabled.
[RequireComponent(typeof(WaterField))]
public sealed class WaterFieldFalls : MonoBehaviour
{
    public const string LipsPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldFalls.compute";
    public const int Capacity = 4096;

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
    }

    public struct Lip
    {
        public int dir, cells;
        public float width, flow, speed, depth, drop, landDepth;
        public Vector3 lip, lipDir, landing;
        public bool cave;
        public int[] cellIds;   // sorted
        public int steps;       // lips chained into this fall (ChainCascades); 1 for a single lip
        public Vector3[] spine; // a chained fall's fall line, lip to landing (null: the ballistic Arc of one lip)
    }

    public ComputeShader lipsShader;
    [Tooltip("Seconds between lip scans.")]
    public float interval = 0.5f;
    [Tooltip("A lip carrying less (m^3/s) draws no sheet.")]
    public float minFlow = 0.005f;
    [Tooltip("A lip dropping less (m) draws no sheet.")]
    public float minDrop = 1.5f;
    [Tooltip("Rebuild a lip's visuals when its cells, flow or drop change by more than this fraction.")]
    public float rebuildChange = 0.2f;
    [Tooltip("At most this many sheets, nearest the camera first.")]
    public int maxSheets = 48;
    public float drawRange = 300f;
    [Tooltip("Falls this wide or narrower are drawn as falling strands near the camera.")]
    public float narrowFallWidth = 4f;
    public float strandRange = 120f;
    [Tooltip("Foot mist particles per second per unit of mist scale (WaterRivers.mistRate).")]
    public float mistRate = 1.2f;
    public int mistMaxParticles = 300;

    sealed class Sheet { public Lip lip; public GameObject go; public readonly List<Mesh> meshes = new List<Mesh>(); }

    WaterField _field;
    WaterFieldSim _bound;
    ComputeBuffer _bLips, _bCount;
    int _k = -1;
    float _acc;
    bool _pending;
    AsyncGPUReadbackRequest _rCount, _rLips;
    WaterFieldSim _pendingSim;
    readonly LipCell[] _cells = new LipCell[Capacity];
    int _cellCount;
    readonly List<Lip> _lips = new List<Lip>();
    readonly List<Sheet> _sheets = new List<Sheet>();
    Transform _root;
    Material _fallSky, _fallCave, _strandSky, _strandCave, _mistSky, _mistCave;
    bool _mistSkyLit, _mistCaveLit;
    static readonly uint[] kZero = { 0u };

    public WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());
    public IReadOnlyList<Lip> Lips => _lips;
    public int SheetCount => _sheets.Count;
    public int Rebuilt { get; private set; }   // sheets built so far (tests: an unchanged lip is kept)
    public int LipCellCount => _cellCount;
    // Lip cells of the last scan that fall into a hole in a pond (drains: no sheet), and the most seen in one scan.
    public int PondHoleCells { get; private set; }
    public int PondHoleCellsMax { get; private set; }
    bool _pondHoleLogged;

    void OnDisable()
    {
        ClearSheets();
        _bLips?.Release(); _bCount?.Release();
        _bLips = _bCount = null;
        _pending = false; _bound = null;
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
        if (_bLips == null) _bLips = new ComputeBuffer(Capacity, Marshal.SizeOf<LipCell>());
        if (_bCount == null) _bCount = new ComputeBuffer(1, 4);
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
        cs.SetBuffer(_k, "_Depth", sim.DepthBuffer);
        cs.SetBuffer(_k, "_Flux", sim.FluxBuffer);
        cs.SetBuffer(_k, "_Lips", _bLips);
        cs.SetBuffer(_k, "_LipCount", _bCount);
        cs.SetInt("_N", g.N); cs.SetInt("_L", WaterColumns.Layers); cs.SetInt("_Cap", Capacity);
        cs.SetFloat("_Cell", g.Cell); cs.SetFloat("_G", WaterFieldSim.Gravity);
        cs.SetFloat("_MinFlow", 1e-4f);
        cs.Dispatch(_k, (g.N * g.N + 63) / 64, 1, 1);
    }

    // Blocking scan (tests, tools): dispatch, read the lip cells back, chain them into Lips.
    public void ScanNow()
    {
        var f = Field;
        if (f == null || f.Sim == null || !Ensure()) return;
        Dispatch(f.Sim, f.Grid);
        var c = new uint[1];
        _bCount.GetData(c);
        _cellCount = (int)Math.Min(c[0], (uint)Capacity);
        if (_cellCount > 0) _bLips.GetData(_cells, 0, 0, _cellCount);
        CountPondHoles(f.Grid);
        FindLips(_cells, _cellCount, f.Grid, minFlow, minDrop, _lips);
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
        if (sim != _bound) { ClearSheets(); _lips.Clear(); _pending = false; _bound = sim; _acc = interval; }
        if (sim == null || !Ensure()) return;
        if (_pending && _rCount.done && _rLips.done)
        {
            _pending = false;
            if (_pendingSim == sim && !_rCount.hasError && !_rLips.hasError)
            {
                _cellCount = (int)Math.Min(_rCount.GetData<uint>()[0], (uint)Capacity);
                var src = _rLips.GetData<LipCell>();
                for (int k = 0; k < _cellCount; k++) _cells[k] = src[k];
                CountPondHoles(f.Grid);
                FindLips(_cells, _cellCount, f.Grid, minFlow, minDrop, _lips);
                Apply();
            }
        }
        _acc += Time.deltaTime;
        if (_acc >= interval && !_pending)
        {
            _acc = 0f;
            Dispatch(sim, f.Grid);
            _rCount = AsyncGPUReadback.Request(_bCount);
            _rLips = AsyncGPUReadback.Request(_bLips);
            _pendingSim = sim; _pending = true;
        }
    }

    // ------------------------------------------------------------------ lips from lip cells

    // A lip runs across its fall direction: along z for +-x falls, along x for +-z falls.
    static void Line(int dir, int i, int j, out int along, out int line)
    {
        if (dir < 2) { line = i; along = j; } else { line = j; along = i; }
    }

    // Chains lip cells into lips: same direction, neighbours along the lip line (same line, adjacent along it), lip
    // surfaces within 1.5 cells. Lips below minFlow or minDrop are left out, and so are cells that fall into a hole in
    // a pond (PondHole: drains, not falls). Returns the number of those.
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
        var all = new List<Lip>(groups.Count);
        foreach (var grp in groups.Values)
        {
            int dir = cells[grp[0]].Dir;
            var alongs = new HashSet<int>();
            double flow = 0, depth = 0, surf = 0, landY = 0, landDist = 0, landDepth = 0, alongSum = 0, caveW = 0, wSum = 0;
            int line0 = 0;
            var ids = new int[grp.Count];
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
            all.Add(lip);
        }
        ChainCascades(all, c);
        foreach (var lip in all)
            if (lip.flow >= minFlow && lip.drop >= minDrop) dst.Add(lip);
        return holes;
    }

    // Cascades are one fall. The field's columns turn a steep chute (CaveNetwork's cave waterfalls: a straight 56-75
    // degree tunnel from the river's knee down to the plunge pool) into a staircase: the water leaves a lip, lands on
    // the chute floor a cell or two on, runs down "fed" steps (no lip bit: the sim's lip rule) and leaves the next lip
    // 1.5-4 m lower. Drawn one by one, a 40-90 m fall was a dozen 2 m sheets hugging the floor - no waterfall
    // (2026-12-19 waterfall-rooms report). Lip B continues lip A when B's lip is under A's lip and at or under A's
    // landing (half a cell of slack), and the run from A's landing to B's lip is steeper than 45 degrees beyond two
    // cells (h <= 2 cells + drop, and at most kChainReach cells): a pool or a flat stretch between two falls keeps them
    // apart. Each lip continues at most one (the nearest), so chains never fork or loop. A chain is one Lip: the top
    // lip's place and direction, the last landing, the largest width and flow (the same water passes every step), and
    // a spine through every step's arc for the sheet.
    const float kChainReach = 16f;   // cells

    public static void ChainCascades(List<Lip> lips, float cell)
    {
        int n = lips.Count;
        if (n < 2) return;
        var order = new int[n];
        for (int k = 0; k < n; k++) order[k] = k;
        Array.Sort(order, (a, b) => lips[b].lip.y.CompareTo(lips[a].lip.y));
        var next = new int[n];
        var taken = new bool[n];
        for (int k = 0; k < n; k++) next[k] = -1;
        // the next lip is at most kChainReach cells from the landing: lips bucketed by their lip's column
        float bucket = kChainReach * cell;
        long Key(float x, float z) => ((long)Mathf.FloorToInt(x / bucket) << 32) ^ (uint)Mathf.FloorToInt(z / bucket);
        var byBucket = new Dictionary<long, List<int>>(n);
        for (int b = 0; b < n; b++)
        {
            long k = Key(lips[b].lip.x, lips[b].lip.z);
            if (!byBucket.TryGetValue(k, out var lst)) byBucket[k] = lst = new List<int>(2);
            lst.Add(b);
        }
        bool any = false;
        foreach (int a in order)
        {
            var A = lips[a];
            int best = -1; float bestD = float.MaxValue;
            for (int bz = -1; bz <= 1; bz++)
                for (int bx = -1; bx <= 1; bx++)
                {
                    if (!byBucket.TryGetValue(Key(A.landing.x + bx * bucket, A.landing.z + bz * bucket), out var near)) continue;
                    foreach (int b in near)
                    {
                        if (b == a || taken[b]) continue;
                        var B = lips[b];
                        if (B.lip.y > A.lip.y - 0.25f * cell || B.lip.y > A.landing.y + 0.5f * cell) continue;
                        float h = Vector2.Distance(new Vector2(A.landing.x, A.landing.z), new Vector2(B.lip.x, B.lip.z));
                        float v = A.landing.y - B.lip.y;
                        if (h > 2f * cell + v || h > bucket) continue;
                        float d = h * h + v * v;
                        if (d < bestD) { bestD = d; best = b; }
                    }
                }
            if (best >= 0) { next[a] = best; taken[best] = true; any = true; }
        }
        if (!any) return;
        var merged = new List<Lip>(n);
        for (int a = 0; a < n; a++)
        {
            if (taken[a]) continue;
            if (next[a] < 0) { merged.Add(lips[a]); continue; }
            var head = lips[a];
            var spine = new List<Vector3>();
            var ids = new HashSet<int>();
            var m = head;
            m.flow = 0f; m.width = 0f; m.steps = 0;
            for (int k = a; k >= 0; k = next[k])
            {
                var s = lips[k];
                float run = Vector2.Distance(new Vector2(s.lip.x, s.lip.z), new Vector2(s.landing.x, s.landing.z));
                foreach (var q in Arc(s.lip, s.lipDir, s.speed, s.landing.y, run))
                {
                    var p = q;
                    if (spine.Count > 0) p.y = Mathf.Min(p.y, spine[spine.Count - 1].y - 0.01f);   // the fall line only goes down
                    spine.Add(p);
                }
                foreach (int id in s.cellIds) ids.Add(id);
                m.flow = Mathf.Max(m.flow, s.flow);
                m.width = Mathf.Max(m.width, s.width);
                m.cave |= s.cave;
                m.landing = s.landing; m.landDepth = s.landDepth;
                m.steps++;
            }
            m.landing.y = Mathf.Min(m.landing.y, spine[spine.Count - 1].y);
            m.drop = head.lip.y - m.landing.y;
            m.cellIds = new int[ids.Count];
            ids.CopyTo(m.cellIds);
            Array.Sort(m.cellIds);
            m.cells = m.cellIds.Length;
            Vector3 runDir = m.landing - head.lip; runDir.y = 0f;
            if (runDir.magnitude > cell) m.lipDir = runDir.normalized;   // the sheet faces down the chute
            m.spine = spine.ToArray();
            merged.Add(m);
        }
        // A chute two to five cells wide carries parallel chains (the water spreads across the floor). A chained fall
        // whose top lies on a bigger chained fall's line (within the two half widths and 1.5 cells, at that height) is
        // part of it, and so is a single lip there: one sheet, its width and flow added.
        merged.Sort((a, b) => b.drop.CompareTo(a.drop));
        var kept = new List<Lip>(merged.Count);
        var keptIds = new List<HashSet<int>>(merged.Count);
        foreach (var b in merged)
        {
            int into = -1;
            for (int k = 0; k < kept.Count && into < 0; k++)
            {
                var a = kept[k];
                if (a.spine == null || b.lip.y > a.lip.y + 0.5f * cell || b.lip.y < a.landing.y) continue;
                Vector3 on = LineAt(a.spine, b.lip.y);
                float h = Vector2.Distance(new Vector2(on.x, on.z), new Vector2(b.lip.x, b.lip.z));
                if (h <= 0.5f * (a.width + b.width) + 1.5f * cell) into = k;
            }
            if (into < 0) { kept.Add(b); keptIds.Add(new HashSet<int>(b.cellIds)); continue; }
            var t = kept[into];
            t.flow += b.flow;
            t.width = Mathf.Max(t.width, b.width);
            t.cave |= b.cave;
            t.steps += b.steps;
            foreach (int id in b.cellIds) keptIds[into].Add(id);
            kept[into] = t;
        }
        for (int k = 0; k < kept.Count; k++)
        {
            var t = kept[k];
            if (keptIds[k].Count == t.cellIds.Length) continue;
            t.cellIds = new int[keptIds[k].Count];
            keptIds[k].CopyTo(t.cellIds);
            Array.Sort(t.cellIds);
            t.cells = t.cellIds.Length;
            kept[k] = t;
        }
        lips.Clear();
        lips.AddRange(kept);
    }

    // The point of a fall line at height y (its top above, its foot below).
    static Vector3 LineAt(Vector3[] spine, float y)
    {
        if (y >= spine[0].y) return spine[0];
        for (int i = 0; i + 1 < spine.Length; i++)
            if (spine[i + 1].y <= y) return Vector3.Lerp(spine[i], spine[i + 1], Mathf.InverseLerp(spine[i].y, spine[i + 1].y, y));
        return spine[spine.Length - 1];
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

    bool Same(Lip a, Lip b)
    {
        if (a.dir != b.dir || a.cave != b.cave) return false;
        float overlap = Shared(a.cellIds, b.cellIds) / (float)Mathf.Max(a.cells, b.cells);
        if (overlap < 1f - rebuildChange) return false;
        if (Mathf.Abs(a.flow - b.flow) > rebuildChange * Mathf.Max(a.flow, 1e-4f)) return false;
        return Mathf.Abs(a.drop - b.drop) <= Mathf.Max(0.5f, rebuildChange * a.drop);
    }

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
        foreach (var l in _lips)
            if ((l.lip - vp).sqrMagnitude <= drawRange * drawRange) want.Add(l);
        want.Sort((a, b) => (a.lip - vp).sqrMagnitude.CompareTo((b.lip - vp).sqrMagnitude));
        if (want.Count > maxSheets) want.RemoveRange(maxSheets, want.Count - maxSheets);

        var keep = new bool[_sheets.Count];
        var next = new List<Sheet>(want.Count);
        foreach (var l in want)
        {
            int match = -1;
            for (int s = 0; s < _sheets.Count; s++)
                if (!keep[s] && Same(_sheets[s].lip, l)) { match = s; break; }
            if (match >= 0) { keep[match] = true; next.Add(_sheets[match]); continue; }
            var sh = Build(l);
            if (sh != null) next.Add(sh);
        }
        for (int s = 0; s < _sheets.Count; s++) if (!keep[s]) Drop(_sheets[s]);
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
