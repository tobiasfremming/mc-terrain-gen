using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Ripples on the water field (2026-12-19, W5). The field surface (WaterFieldSurface.shader) takes the project's ripples
// (WaterRipples.hlsl, the same analytic wave trains as Water.shader) from two kinds of source:
//
//   transient  the 32 WaterRipples sources: everything that already calls WaterRipples.Emit / TryEmit (a wader's
//              WaterRippleEmitter, cave drips, geysers, the old falls' feet, the lab's click) now lands on field water
//              too (WaterRipples snaps a source to the field's surface under it), plus terrain edits that touch water
//              (EmitForEdit, from WaterField.OnTerrainEdited).
//   steady     up to MaxSources continuous sources, published every frame (_WaterFieldRipple*): where a stream enters
//              standing water (an inflow MOUTH) and where a fall lands in a pool (a WaterFieldFalls lip's landing in
//              water). Each re-emits forever, its gain from the discharge: SteadyGain(Q) = sqrt(Q / fullFlow), so a
//              trickle sends out a ring now and then and a real stream a dense train (WaterSteadyRippleGrad).
//
// Mouths are found on the GPU (Shaders/Water/Field/WaterFieldRipples.compute CSInflow: receiver cells of standing water
// fed by a sloped, flowing donor) every `interval` s, compacted and read back asynchronously (a few KB, never the
// window); FindMouths chains neighbouring receivers into mouths. Sources fade in and out over `fadeSeconds` and are
// matched across scans by position, so nothing pops when a scan moves a mouth by a cell.
[RequireComponent(typeof(WaterField))]
public sealed class WaterFieldRipples : MonoBehaviour
{
    public const string InflowPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldRipples.compute";
    public const int Capacity = 2048;
    public const int MaxSources = 16;   // = MC_FIELD_RIPPLE_SOURCES in WaterRipples.hlsl
    // The receiver test (CSInflow): standing water at least PondDepth deep, level with the water beyond it within
    // FlatSlope per cell (half the stream look's full slope); the donor's surface above it by FlowSlope per cell (the
    // stream look's full slope, WaterFieldSurfaceRenderer.ThinSlopeHi).
    // PondDepth 0.2 -> 0.1 (2026-12-19): a stream's surface drops onto a pond's level where the bank meets the water, a
    // cell or so in from the shore - on a bank of 0.15 the receiver there is ~16 cm deep, and at 0.2 no receiver was ever
    // found (Ripples_StreamIntoPond_MouthAtInlet: no mouth; the offline sim port: 0 receivers at 0.2, the inlet's at 0.15
    // and below, 17 of the spring's 30 l/s, 1.1 m from the shore).
    public const float PondDepth = 0.1f, MinInflow = 2e-4f;
    public static float FlowSlope => WaterFieldSurfaceRenderer.ThinSlopeHi;
    public static float FlatSlope => 0.5f * WaterFieldSurfaceRenderer.ThinSlopeHi;

    [StructLayout(LayoutKind.Sequential)]
    public struct InflowCell { public uint cell, dir; public float q, surface; }

    public struct Mouth
    {
        public Vector3 position;   // on the receivers' surface, at the mouth line (half a cell toward the donors)
        public float flow;         // m^3/s
        public float halfWidth;    // m
        public int cells;
    }

    struct Source { public Vector3 pos; public float gain, target, alpha, halfWidth, seed, scale, clock; public bool fall; }

    public ComputeShader inflowShader;
    [Tooltip("Seconds between inflow scans.")]
    public float interval = 0.5f;
    [Tooltip("Inflow (m^3/s) at which a mouth's ripples are full; gain = sqrt(Q / this).")]
    public float fullFlow = 0.05f;
    [Tooltip("A fall's flow (m^3/s) at which its landing's ripples are full.")]
    public float fullFallFlow = 0.03f;
    [Tooltip("Amplitude of a fall's landing relative to a mouth's (falls churn harder).")]
    public float fallAmplitude = 1.6f;
    [Tooltip("Sources farther than this from the camera are left out (m).")]
    public float range = 90f;
    [Tooltip("Seconds over which a source fades in or out.")]
    public float fadeSeconds = 1f;
    [Tooltip("Ripples where a terrain edit touches water (gain; 0 = off).")]
    public float editGain = 1f;

    WaterField _field;
    WaterFieldSim _bound;
    ComputeBuffer _bCells, _bCount;
    int _k = -1;
    float _acc;
    bool _pending;
    AsyncGPUReadbackRequest _rCount, _rCells;
    WaterFieldSim _pendingSim;
    readonly InflowCell[] _cells = new InflowCell[Capacity];
    int _cellCount;
    readonly List<Mouth> _mouths = new List<Mouth>();
    readonly List<Source> _sources = new List<Source>();
    readonly List<Source> _found = new List<Source>();
    readonly Vector4[] _uPos = new Vector4[MaxSources];
    readonly Vector4[] _uInfo = new Vector4[MaxSources];
    readonly int[] _pick = new int[MaxSources];
    static readonly uint[] kZero = { 0u };

    static readonly int ID_Sources = Shader.PropertyToID("_WaterFieldRipples");
    static readonly int ID_Info = Shader.PropertyToID("_WaterFieldRippleInfo");
    static readonly int ID_Count = Shader.PropertyToID("_WaterFieldRippleCount");
    static readonly int ID_Origin = Shader.PropertyToID("_WaterFieldRippleOrigin");

    public WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());
    public IReadOnlyList<Mouth> Mouths => _mouths;
    public int InflowCellCount => _cellCount;
    public int SourceCount => _sources.Count;
    public int PublishedCount { get; private set; }

    void Start()
    {
        if (!Application.isPlaying) return;
        // the transient sources need a live WaterRipples, and the player a wake (as WaterLab sets them up)
        if (WaterRipples.Instance == null && FindFirstObjectByType<WaterRipples>() == null) gameObject.AddComponent<WaterRipples>();
        WaterRippleEmitter.EnsureOnPlayer();
    }

    void OnDisable()
    {
        _bCells?.Release(); _bCount?.Release();
        _bCells = _bCount = null;
        _pending = false; _bound = null;
        _sources.Clear(); _mouths.Clear();
        PublishedCount = 0;
        Shader.SetGlobalFloat(ID_Count, 0f);
    }

    bool Ensure()
    {
#if UNITY_EDITOR
        if (inflowShader == null) inflowShader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(InflowPath);
#endif
        if (inflowShader == null) return false;
        if (_k < 0) _k = inflowShader.FindKernel("CSInflow");
        if (_bCells == null) _bCells = new ComputeBuffer(Capacity, Marshal.SizeOf<InflowCell>());
        if (_bCount == null) _bCount = new ComputeBuffer(1, 4);
        return true;
    }

    void Dispatch(WaterFieldSim sim, WaterGrid g)
    {
        _bCount.SetData(kZero);
        var cs = inflowShader;
        cs.SetBuffer(_k, "_Floor", sim.FloorBuffer);
        cs.SetBuffer(_k, "_Ceil", sim.CeilBuffer);
        cs.SetBuffer(_k, "_Flags", sim.FlagsBuffer);
        cs.SetBuffer(_k, "_Links", sim.LinksBuffer);
        cs.SetBuffer(_k, "_FallMask", sim.FallMaskBuffer);
        cs.SetBuffer(_k, "_Depth", sim.DepthBuffer);
        cs.SetBuffer(_k, "_Flux", sim.FluxBuffer);
        cs.SetBuffer(_k, "_Inflow", _bCells);
        cs.SetBuffer(_k, "_InflowCount", _bCount);
        cs.SetInt("_N", g.N); cs.SetInt("_L", WaterColumns.Layers); cs.SetInt("_Cap", Capacity);
        cs.SetFloat("_Cell", g.Cell); cs.SetFloat("_WetDepth", WaterFieldCorners.WetDepth);
        cs.SetFloat("_PondDepth", PondDepth); cs.SetFloat("_FlatSlope", FlatSlope); cs.SetFloat("_FlowSlope", FlowSlope);
        cs.SetFloat("_MinQ", MinInflow);
        int cells = g.N * g.N * WaterColumns.Layers;
        cs.Dispatch(_k, (cells + 63) / 64, 1, 1);
    }

    // Blocking scan (tests, tools): dispatch, read back, chain into Mouths, rebuild the sources.
    public void ScanNow()
    {
        var f = Field;
        if (f == null || f.Sim == null || !Ensure()) return;
        Dispatch(f.Sim, f.Grid);
        var c = new uint[1];
        _bCount.GetData(c);
        _cellCount = (int)Math.Min(c[0], (uint)Capacity);
        if (_cellCount > 0) _bCells.GetData(_cells, 0, 0, _cellCount);
        FindMouths(_cells, _cellCount, f.Grid, _mouths);
        Rebuild();
    }

    void LateUpdate()
    {
        var f = Field;
        var sim = f != null ? f.Sim : null;
        if (sim != _bound) { _sources.Clear(); _mouths.Clear(); _pending = false; _bound = sim; _acc = interval; }
        if (sim != null && Ensure())
        {
            if (_pending && _rCount.done && _rCells.done)
            {
                _pending = false;
                if (_pendingSim == sim && !_rCount.hasError && !_rCells.hasError)
                {
                    _cellCount = (int)Math.Min(_rCount.GetData<uint>()[0], (uint)Capacity);
                    var src = _rCells.GetData<InflowCell>();
                    for (int k = 0; k < _cellCount; k++) _cells[k] = src[k];
                    FindMouths(_cells, _cellCount, f.Grid, _mouths);
                    Rebuild();
                }
            }
            _acc += Time.deltaTime;
            if (_acc >= interval && !_pending)
            {
                _acc = 0f;
                Dispatch(sim, f.Grid);
                _rCount = AsyncGPUReadback.Request(_bCount);
                _rCells = AsyncGPUReadback.Request(_bCells);
                _pendingSim = sim; _pending = true;
            }
        }
        Step(Time.deltaTime);
        var cam = Camera.main;
        Publish(cam != null ? cam.transform.position : (f != null ? f.Centre : Vector3.zero));
    }

    // ------------------------------------------------------------------ mouths

    // Chains receiver cells into mouths: receivers in 8-neighbouring columns with surfaces within 0.1 m are one mouth.
    // A mouth's flow is the receivers' summed inflow, its position their inflow-weighted centre moved half a cell toward
    // the donors (the mouth line) on their mean surface, its half width half the receivers' count in cells (a mouth is
    // about one receiver row wide), at most 4 m.
    public static void FindMouths(InflowCell[] cells, int count, WaterGrid g, List<Mouth> dst)
    {
        dst.Clear();
        if (count <= 0 || g == null) return;
        int L = WaterColumns.Layers, n = g.N;
        float c = g.Cell;
        var byCol = new Dictionary<int, List<int>>(count);
        for (int r = 0; r < count; r++)
        {
            int col = (int)cells[r].cell / L;
            if (!byCol.TryGetValue(col, out var lst)) byCol[col] = lst = new List<int>(1);
            lst.Add(r);
        }
        var parent = new int[count];
        for (int r = 0; r < count; r++) parent[r] = r;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        for (int r = 0; r < count; r++)
        {
            int col = (int)cells[r].cell / L, i = col % n, j = col / n;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    if ((di | dj) == 0) continue;
                    int ni = i + di, nj = j + dj;
                    if (ni < 0 || nj < 0 || ni >= n || nj >= n) continue;
                    if (!byCol.TryGetValue(nj * n + ni, out var lst)) continue;
                    foreach (int s in lst)
                        if (Mathf.Abs(cells[s].surface - cells[r].surface) <= 0.1f) parent[Find(s)] = Find(r);
                }
        }
        var groups = new Dictionary<int, int>();
        var acc = new List<(double q, double x, double y, double z, int cells)>();
        for (int r = 0; r < count; r++)
        {
            int root = Find(r);
            if (!groups.TryGetValue(root, out int gi)) { gi = acc.Count; groups[root] = gi; acc.Add((0, 0, 0, 0, 0)); }
            var cr = cells[r];
            int col = (int)cr.cell / L, i = col % n, j = col / n;
            Vector2 off = Dir(cr.dir) * 0.5f;
            double q = cr.q;
            var a = acc[gi];
            a.q += q;
            a.x += q * (g.Origin.x + (i + 0.5f + off.x) * c);
            a.z += q * (g.Origin.z + (j + 0.5f + off.y) * c);
            a.y += q * cr.surface;
            a.cells++;
            acc[gi] = a;
        }
        foreach (var a in acc)
        {
            if (a.q <= 0) continue;
            dst.Add(new Mouth
            {
                position = new Vector3((float)(a.x / a.q), (float)(a.y / a.q), (float)(a.z / a.q)),
                flow = (float)a.q,
                halfWidth = Mathf.Clamp(0.5f * a.cells * c, 0.5f * c, 4f),
                cells = a.cells,
            });
        }
    }

    static Vector2 Dir(uint d) => d == 0 ? new Vector2(1, 0) : d == 1 ? new Vector2(-1, 0) : d == 2 ? new Vector2(0, 1) : new Vector2(0, -1);

    // ------------------------------------------------------------------ steady sources

    // 0..1: a steady source's gain from its discharge (m^3/s): sqrt(Q / full). A trickle of 1 l/s at full 0.05 is 0.14.
    public static float SteadyGain(float flow, float full) => Mathf.Clamp01(Mathf.Sqrt(Mathf.Max(0f, flow) / Mathf.Max(full, 1e-6f)));

    // Pulses per second of a steady source of gain g (the clock published in info.w advances at this rate).
    public static float PulseRate(float g) => 0.5f + 2.5f * g;

    // CPU mirror of WaterSteadyRippleGrad's envelope (WaterRipples.hlsl; keep the two identical): the amplitude factor
    // at r m from the mouth's line for gain g (before the wave's cos), `clock` the source's pulse clock, given the waves.
    public static float SteadyEnvelope(float r, float clock, float g, float seed, float amplitude, float speed, float reach, float core, float height)
    {
        speed = Mathf.Max(speed, 0.01f);
        float reachS = Mathf.Max(reach, 0.01f) * (0.6f + 0.9f * g);
        if (r >= reachS) return 0f;
        float rr = 1f - r / reachS;
        float x = clock - (r / speed) * PulseRate(g) + seed;
        float ph = x - Mathf.Floor(x);
        float pulse = Mathf.Pow(Mathf.Clamp01(Mathf.Sin(Mathf.PI * ph)), 8f - 7f * g);
        float t = Mathf.Clamp01(r / Mathf.Max(core, 0.001f));
        return g * amplitude * height * t * t * (3f - 2f * t) * rr * rr * pulse;
    }

    static float Seed(Vector3 p)
    {
        float s = Mathf.Sin(Mathf.Floor(p.x) * 12.9898f + Mathf.Floor(p.z) * 78.233f) * 43758.547f;
        return s - Mathf.Floor(s);
    }

    // The sources of the last scan: the mouths and the falls' landings in water, matched to the live sources by
    // position (within 1.5 m, same kind: they keep their seed and fade); unmatched live ones fade out.
    void Rebuild()
    {
        _found.Clear();
        foreach (var m in _mouths)
            _found.Add(new Source { pos = m.position, target = SteadyGain(m.flow, fullFlow), halfWidth = m.halfWidth, scale = 1f, fall = false });
        var falls = GetComponent<WaterFieldFalls>();
        if (falls != null && falls.isActiveAndEnabled)
            foreach (var lip in falls.Lips)
            {
                if (lip.landDepth < 0.05f) continue;   // lands on dry rock: no pool to ripple
                float g = SteadyGain(lip.flow, fullFallFlow) * (0.6f + 0.4f * Mathf.Clamp01(lip.drop / 6f));
                _found.Add(new Source { pos = lip.landing, target = g, halfWidth = Mathf.Clamp(0.5f * lip.width, 0.25f, 4f), scale = fallAmplitude, fall = true });
            }
        for (int s = 0; s < _sources.Count; s++) { var src = _sources[s]; src.target = 0f; _sources[s] = src; }
        foreach (var nf in _found)
        {
            if (nf.target <= 0.001f) continue;
            int best = -1;
            float bestD = 1.5f * 1.5f;
            for (int s = 0; s < _sources.Count; s++)
            {
                if (_sources[s].fall != nf.fall) continue;
                float d = (_sources[s].pos - nf.pos).sqrMagnitude;
                if (d < bestD) { bestD = d; best = s; }
            }
            if (best >= 0)
            {
                var src = _sources[best];
                src.pos = nf.pos; src.target = Mathf.Max(src.target, nf.target); src.halfWidth = nf.halfWidth; src.scale = nf.scale;
                _sources[best] = src;
            }
            else
            {
                var src = nf;
                src.gain = nf.target; src.alpha = 0f; src.seed = Seed(nf.pos);
                _sources.Add(src);
            }
        }
    }

    // Fades: alpha toward 1 while a source is found (0 once it is gone), its gain eases toward the target.
    void Step(float dt)
    {
        float a = dt / Mathf.Max(fadeSeconds, 0.01f);
        for (int s = _sources.Count - 1; s >= 0; s--)
        {
            var src = _sources[s];
            src.alpha = Mathf.MoveTowards(src.alpha, src.target > 0f ? 1f : 0f, a);
            if (src.target > 0f) src.gain = Mathf.Lerp(src.gain, src.target, Mathf.Clamp01(2f * dt));
            src.clock = Mathf.Repeat(src.clock + dt * PulseRate(Mathf.Clamp01(src.gain * src.alpha)), 1f);
            if (src.alpha <= 0f && src.target <= 0f) { _sources.RemoveAt(s); continue; }
            _sources[s] = src;
        }
    }

    // The globals for this frame: the MaxSources strongest (gain over distance) within range of `origin`.
    public void Publish(Vector3 origin)
    {
        int m = 0;
        float r2 = range * range;
        for (int s = 0; s < _sources.Count; s++)
        {
            var src = _sources[s];
            float d2 = (src.pos - origin).sqrMagnitude;
            if (d2 > r2 || src.alpha * src.gain <= 0.001f) continue;
            float score = src.alpha * src.gain / (1f + Mathf.Sqrt(d2) / 20f);
            if (m < MaxSources) { _pick[m++] = s; continue; }
            int worst = 0;
            float ws = float.MaxValue;
            for (int k = 0; k < m; k++)
            {
                var o = _sources[_pick[k]];
                float sc = o.alpha * o.gain / (1f + (o.pos - origin).magnitude / 20f);
                if (sc < ws) { ws = sc; worst = k; }
            }
            if (score > ws) _pick[worst] = s;
        }
        for (int k = 0; k < MaxSources; k++)
        {
            if (k < m)
            {
                var src = _sources[_pick[k]];
                _uPos[k] = new Vector4(src.pos.x - origin.x, src.pos.y - origin.y, src.pos.z - origin.z, Mathf.Clamp01(src.gain * src.alpha));
                _uInfo[k] = new Vector4(src.halfWidth, src.seed, src.scale, src.clock);
            }
            else { _uPos[k] = Vector4.zero; _uInfo[k] = Vector4.zero; }
        }
        PublishedCount = m;
        Shader.SetGlobalVectorArray(ID_Sources, _uPos);
        Shader.SetGlobalVectorArray(ID_Info, _uInfo);
        Shader.SetGlobalFloat(ID_Count, m);
        Shader.SetGlobalVector(ID_Origin, origin);
    }

    // Tests: advance the fades (EditMode runs no LateUpdate).
    internal void StepForTest(float dt) => Step(dt);

    // Tests: the published source positions (world) and gains of the last Publish.
    public Vector4 PublishedSource(int k, Vector3 origin) => new Vector4(_uPos[k].x + origin.x, _uPos[k].y + origin.y, _uPos[k].z + origin.z, _uPos[k].w);

    // ------------------------------------------------------------------ disturbances

    // A terrain edit (bounds b) that touches the field's water: a ripple on the surface over the edit's centre and over
    // its four sides (where there is water), at most three. From WaterField.OnTerrainEdited.
    public const int EditSlots = 4;
    public const float EditMinInterval = 0.25f, EditMinDistance = 2f;
    // The pacing of edit ripples. Its clock is realtimeSinceStartup (monotonic: timeSinceLevelLoad restarts on a scene load
    // and would leave stale births counting as alive); a clock that still runs backwards resets it.
    internal sealed class EditPacer
    {
        readonly float[] _born = { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
        float _last = float.NegativeInfinity;
        Vector3 _at;

        // Edit ripples that may still be born now for an edit centred at `c` (0: too soon near the last one, or all slots alive).
        public int Free(float now, float life, Vector3 c)
        {
            if (now < _last) { for (int i = 0; i < _born.Length; i++) _born[i] = float.NegativeInfinity; _last = float.NegativeInfinity; }
            if (now - _last < EditMinInterval && (c - _at).sqrMagnitude < EditMinDistance * EditMinDistance) return 0;
            int alive = 0;
            for (int i = 0; i < EditSlots; i++) if (now - _born[i] < life) alive++;
            return EditSlots - alive;
        }
        public void Born(float now, float life)
        {
            for (int i = 0; i < EditSlots; i++) if (!(now - _born[i] < life)) { _born[i] = now; return; }
        }
        public void Done(float now, Vector3 c) { _last = now; _at = c; }
    }
    internal static readonly EditPacer Pacer = new EditPacer();

    // Returns false when it found no water data for the edit yet (the point query was asked: WaterField retries it from
    // Tick for a moment as the answers land); true when done (emitted, paced out, or nothing to do).
    public static bool EmitForEdit(WaterField f, Bounds b)
    {
        if (f == null || WaterRipples.Instance == null) return true;
        var rip = f.GetComponent<WaterFieldRipples>();
        float gain = rip != null ? rip.editGain : 1f;
        if (gain <= 0f) return true;
        // pacing: a brush drag fires an edit per frame; at most EditSlots edit ripples alive, and one burst per
        // EditMinInterval s within EditMinDistance of the last, so a drag cannot flush the 32-slot ring
        float now = Time.realtimeSinceStartup, life = WaterRipples.Instance.life;
        int free = Pacer.Free(now, life, b.center);
        if (free <= 0) return true;
        Vector3 c = b.center, e = 0.5f * b.extents;
        int made = 0;
        bool unknown = false;
        Vector3 last = new Vector3(float.NaN, 0f, 0f);
        for (int k = 0; k < 5 && made < 3; k++)
        {
            Vector3 p = c + (k == 1 ? new Vector3(e.x, 0f, 0f) : k == 2 ? new Vector3(-e.x, 0f, 0f) : k == 3 ? new Vector3(0f, 0f, e.z) : k == 4 ? new Vector3(0f, 0f, -e.z) : Vector3.zero);
            p.y = b.max.y;   // the layer the edit reaches up into
            // the point query, not Sample: an edit per frame (a brush drag) must not keep the 129 x 129 gather alive
            if (!f.TrySamplePoint(p, out var s)) { unknown = true; continue; }
            if (!s.valid || s.surface < b.min.y - 0.5f) continue;   // the edit does not reach this water
            var at = new Vector3(p.x, s.surface, p.z);
            if (made > 0 && (at - last).sqrMagnitude < 0.25f) continue;
            if (made >= free) break;
            WaterRipples.Emit(at, gain);
            Pacer.Born(now, life);
            last = at; made++;
        }
        if (made > 0) Pacer.Done(now, b.center);
        return made > 0 || !unknown;
    }
}
