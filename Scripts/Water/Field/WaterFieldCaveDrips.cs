using UnityEngine;

// Cave drips for generated caves (caves + water): drops fall from ceilings near the camera onto the water below
// (a ripple, WaterRipples.Emit, which snaps onto the field water) or onto dry floor (a small splash, no ripple).
//
// Spot finding reuses the water field's CPU column grid (WaterGrid: per column up to Layers open-air layers with Floor,
// Ceil and the Sky flag) and WaterField.SamplePoint for "is there water under this ceiling" - no density sampling, no
// CaveNetwork. A column layer with a roof (not Sky) is a candidate when a hash of its world cell passes: a higher
// chance over water than over dry floor. The hash uses absolute world cell indices, so the same ceiling gives the
// same drip however the window is positioned. A rescan (default 1 s) keeps the `maxDrips` best candidates (water
// first, then nearest), so the set follows the camera and is bounded. No per-frame allocation, no worker.
// The water answers come from the field's point query, 1-3 frames after the rescan asks them: a rescan that found
// points without an answer is followed by one quick rescan (QuickRescan s later) that finds them landed.
public sealed class WaterFieldCaveDrips : MonoBehaviour
{
    public struct Spot
    {
        public Vector3 top;      // the drop leaves the ceiling here
        public float landY;      // water surface, or dry floor
        public bool wet;         // lands on water: a ripple; else a small splash
        public uint id;          // hash of the world cell: the identity across rescans
        public float key;        // selection rank (smaller is kept)
        public float period, phase;   // s
        public float impactAt;   // Time.time of the drop in flight's landing; < 0 none
        public long lastN;       // drip index last released
    }

    public delegate bool WaterQuery(Vector3 p, out bool known, out float surface);

    public struct Params
    {
        public int wetPer1000, dryPer1000;   // chance a candidate cell holds a drip, per mille
        public float minFall, maxFall;       // m of air under the ceiling
        public static Params Default => new Params { wetPer1000 = 30, dryPer1000 = 6, minFall = 0.8f, maxFall = 40f };
    }

    [Tooltip("Drips are kept within this distance of the camera (m).")]
    public float radius = 30f;
    [Tooltip("The most drips alive at once.")]
    public int maxDrips = 24;
    [Tooltip("Seconds between rescans (keep it under WaterPointQueries.KeepSeconds, or every rescan waits for its water).")]
    public float rescanInterval = 1f;
    public const float QuickRescan = 0.2f;   // s: the rescan after one that asked water it had no answer for
    public float rippleGain = 0.7f;
    public bool visibleDrops = true;

    Spot[] _spots, _scratch;
    int _count;
    float _nextScan;
    int _unknown;        // points the current rescan asked that had no answer yet
    bool _quick;         // the next rescan is the quick one
    WaterQuery _query;
    ParticleSystem _drops, _splash;
    ParticleSystem.EmitParams _ep;

    public int Count => _count;

    // ---------------------------------------------------------------- selection (pure; the tests call it)

    // Fills `result` (its Length is the cap) with the best spots within `radius` of `centre`; returns how many.
    // Water spots rank by 0.6 x distance, dry ones by distance x 2.5 (squared-distance keys), ties by id.
    public static int Select(WaterGrid g, WaterQuery water, Vector3 centre, float radius, in Params p, Spot[] result)
    {
        if (g == null || water == null || result == null || result.Length == 0) return 0;
        int cap = result.Length, count = 0;
        float cell = g.Cell;
        int i0 = Mathf.RoundToInt(g.Origin.x / cell), j0 = Mathf.RoundToInt(g.Origin.z / cell);   // world cell index of column 0
        int ia = Mathf.Max(0, Mathf.FloorToInt((centre.x - radius - g.Origin.x) / cell));
        int ib = Mathf.Min(g.N - 1, Mathf.FloorToInt((centre.x + radius - g.Origin.x) / cell));
        int ja = Mathf.Max(0, Mathf.FloorToInt((centre.z - radius - g.Origin.z) / cell));
        int jb = Mathf.Min(g.N - 1, Mathf.FloorToInt((centre.z + radius - g.Origin.z) / cell));
        float r2 = radius * radius;
        for (int j = ja; j <= jb; j++)
            for (int i = ia; i <= ib; i++)
                for (int l = 0; l < WaterColumns.Layers; l++)
                {
                    int idx = g.Index(i, j, l);
                    uint fl = g.Flags[idx];
                    if ((fl & WaterColumns.FlagValid) == 0 || (fl & WaterColumns.FlagSky) != 0) continue;   // open sky has no ceiling
                    float ceil = g.Ceil[idx], floor = g.Floor[idx];
                    if (!(ceil > floor) || ceil - floor < p.minFall) continue;                                // no air below
                    if (!Enclosed(g, i, j, l, ceil)) continue;                                                 // an outdoor overhang is no cave
                    int ci = i0 + i, cj = j0 + j;
                    uint h = TerrainNoise.Hash((uint)ci, (uint)cj, 0xD21Bu + (uint)Mathf.RoundToInt(ceil * 4f));
                    int roll = (int)((h >> 8) % 1000u);
                    if (roll >= Mathf.Max(p.wetPer1000, p.dryPer1000)) continue;                             // cheap early-out
                    float jx = ((h & 0xFF) / 255f - 0.5f) * 0.9f, jz = (((h >> 24) & 0xFF) / 255f - 0.5f) * 0.9f;
                    float x = g.Origin.x + (i + 0.5f + jx) * cell, z = g.Origin.z + (j + 0.5f + jz) * cell;
                    float dx = x - centre.x, dz = z - centre.z, d2 = dx * dx + dz * dz;
                    if (d2 > r2) continue;
                    // water(...) is true when this column holds water; `known` is false where the field has no data (skip)
                    bool wet = water(new Vector3(x, floor + 0.05f, z), out bool known, out float surface);
                    if (!known) continue;
                    float land = wet ? surface : floor;
                    if (ceil - land < p.minFall || ceil - land > p.maxFall) continue;                          // flooded to the roof / absurd
                    if (roll >= (wet ? p.wetPer1000 : p.dryPer1000)) continue;
                    var s = new Spot
                    {
                        top = new Vector3(x, ceil - 0.05f, z), landY = land, wet = wet, id = h,
                        key = wet ? 0.36f * d2 : 6.25f * d2, impactAt = -1f, lastN = long.MinValue,
                        period = 1.5f + 4.5f * (((h >> 4) & 0xFFF) / 4095f), phase = ((h >> 12) & 0xFFFF) / 65535f
                    };
                    count = Insert(result, count, cap, s);
                }
        return count;
    }

    // Roof enclosure from the column data (layers are stored bottom-up): the roof qualifies when nothing is above it
    // (solid to the top of the scan), or the next layer up starts at least MinRoof above it (a real rock mass), or at
    // least MinRoofUnderSky when that layer is open sky. A thin shelf with air above, a natural arch or an undercut
    // bank therefore does not drip.
    public const float MinRoof = 3f, MinRoofUnderSky = 8f;
    public static bool Enclosed(WaterGrid g, int i, int j, int l, float ceil)
    {
        for (int u = l + 1; u < WaterColumns.Layers; u++)
        {
            int idx = g.Index(i, j, u);
            uint fl = g.Flags[idx];
            if ((fl & WaterColumns.FlagValid) == 0) continue;
            float thick = g.Floor[idx] - ceil;
            return thick >= ((fl & WaterColumns.FlagSky) != 0 ? MinRoofUnderSky : MinRoof);
        }
        return g.ScanTop - ceil >= MinRoof;   // nothing above: solid to the top of the scan, which must be rock enough
    }

    static int Insert(Spot[] r, int count, int cap, in Spot s)
    {
        int pos = count;
        while (pos > 0 && (r[pos - 1].key > s.key || (r[pos - 1].key == s.key && r[pos - 1].id > s.id))) pos--;
        if (pos >= cap) return count;
        int last = count < cap ? count : cap - 1;
        for (int k = last; k > pos; k--) r[k] = r[k - 1];
        r[pos] = s;
        return count < cap ? count + 1 : count;
    }

    // Index of the drip a spot is on at time t (stateless: a drip releases when this changes).
    public static long DripIndex(in Spot s, float t) => (long)Mathf.Floor(t / s.period + s.phase);

    // Fall time of a drop released at rest over h metres.
    public static float FallTime(float h) => Mathf.Sqrt(2f * Mathf.Max(0f, h) / 9.81f);

    // ---------------------------------------------------------------- component

    void Awake()
    {
        _query = Query;
        int cap = Mathf.Max(1, maxDrips);
        _spots = new Spot[cap]; _scratch = new Spot[cap];
    }

    bool Query(Vector3 p, out bool known, out float surface)
    {
        bool wet = FieldQuery(p, out known, out surface);
        if (!known) _unknown++;
        return wet;
    }

    // The live field's answer for a drip spot: the point query (16 B a spot, answered 1-3 frames after the first ask),
    // never the 129 x 129 query gather, so drips work where nothing else keeps that gather alive.
    internal static bool FieldQuery(Vector3 p, out bool known, out float surface)
    {
        surface = 0f; known = false;
        var f = WaterField.Instance;
        if (f == null) return false;
        known = f.TrySamplePoint(p, out var s);
        if (!known || !s.valid) return false;
        surface = s.surface;
        return true;
    }

    void MakeParticles()
    {
        _drops = NewSystem("CaveDrops", 128, 0.05f);
        _splash = NewSystem("CaveDripSplash", 256, 0.03f);
    }

    ParticleSystem NewSystem(string name, int max, float size)
    {
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = false; main.playOnAwake = false; main.maxParticles = max;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.gravityModifier = 1f; main.startSize = size; main.startLifetime = 1f;
        var em = ps.emission; em.enabled = false;
        var sh = ps.shape; sh.enabled = false;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = WaterParticles.SoftMaterial(name);
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        ps.Play();
        return ps;
    }

    void OnDisable() { _count = 0; }

    void OnDestroy()
    {
        if (_drops != null) Destroy(_drops.GetComponent<ParticleSystemRenderer>().sharedMaterial);
        if (_splash != null) Destroy(_splash.GetComponent<ParticleSystemRenderer>().sharedMaterial);
    }

    void Update()
    {
        var f = WaterField.Instance;
        if (f == null || f.Grid == null || !f.Ready) return;
        Transform v = f.viewer;
        Vector3 cam = v != null ? v.position : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);
        float t = Time.time;
        if (t >= _nextScan)
        {
            _unknown = 0;
            Rescan(f.Grid, cam, t);
            _quick = _unknown > 0 && !_quick;   // once: points outside the field's data would never answer
            _nextScan = t + (_quick ? QuickRescan : Mathf.Max(0.1f, rescanInterval));
        }
        if (_count == 0) return;
        if (visibleDrops && _drops == null) MakeParticles();
        float r2 = (radius + 4f) * (radius + 4f);
        for (int i = 0; i < _count; i++)
        {
            ref Spot s = ref _spots[i];
            if ((s.top - cam).sqrMagnitude > r2) continue;
            float fall = FallTime(s.top.y - s.landY);
            if (s.impactAt >= 0f && t >= s.impactAt) { Impact(in s); s.impactAt = -1f; }
            long n = DripIndex(in s, t + fall);   // released `fall` early so the drop lands on the beat
            if (n != s.lastN)
            {
                bool first = s.lastN == long.MinValue;
                s.lastN = n;
                if (first) continue;              // a fresh spot waits for its next beat
                s.impactAt = t + fall;
                if (visibleDrops && _drops != null)
                {
                    _ep.position = s.top; _ep.velocity = Vector3.zero; _ep.startLifetime = fall + 0.05f;
                    _ep.startSize = 0.05f; _ep.startColor = new Color(0.85f, 0.92f, 1f, 0.7f);
                    _drops.Emit(_ep, 1);
                }
            }
        }
    }

    void Rescan(WaterGrid g, Vector3 cam, float t)
    {
        int cap = _spots.Length;
        if (maxDrips != cap && maxDrips >= 1) { cap = maxDrips; _spots = new Spot[cap]; _scratch = new Spot[cap]; _count = 0; }
        int n = Select(g, _query, cam, radius, Params.Default, _scratch);
        // keep the live state (beat index, drop in flight) of spots that survive, by id
        for (int k = 0; k < n; k++)
            for (int o = 0; o < _count; o++)
                if (_spots[o].id == _scratch[k].id) { _scratch[k].lastN = _spots[o].lastN; _scratch[k].impactAt = _spots[o].impactAt; break; }
        var tmp = _spots; _spots = _scratch; _scratch = tmp; _count = n;
    }

    void Impact(in Spot s)
    {
        Vector3 at = new Vector3(s.top.x, s.landY, s.top.z);
        if (s.wet)
        {
            float g01 = 0.7f + 0.6f * ((s.id >> 20) & 0xFF) / 255f;
            WaterRipples.Emit(at, rippleGain * g01);
        }
        if (!visibleDrops || _splash == null) return;
        int k = s.wet ? 2 : 4;
        for (int i = 0; i < k; i++)
        {
            uint h = TerrainNoise.Hash(s.id, (uint)i, (uint)(Time.frameCount & 0xFFFF));
            float a = (h & 0xFFFF) / 65535f * 6.2832f, sp = 0.4f + 0.8f * ((h >> 16) & 0xFF) / 255f;
            _ep.position = at + Vector3.up * 0.02f;
            _ep.velocity = new Vector3(Mathf.Cos(a) * sp * 0.6f, sp * 1.2f, Mathf.Sin(a) * sp * 0.6f);
            _ep.startLifetime = 0.5f; _ep.startSize = 0.03f;
            _ep.startColor = new Color(0.85f, 0.92f, 1f, 0.6f);
            _splash.Emit(_ep, 1);
        }
    }
}
