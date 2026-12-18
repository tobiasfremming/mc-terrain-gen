using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The water of the cave streams and waterfalls (water, caves round). The caves carve the channels and falls
// (CaveNetwork.StreamPaths, caves Task 8D); this asks for them on a dedicated worker thread (a cache miss costs a few
// ms per passage), resamples and smooths each stream's water line (Chaikin x2 over its ~10 points), fades its ends
// (some 7 % of end points sit in rock or a cavern floor), and hands them to a WaterRivers in its cave mode: the
// flowing ribbons (whitewater on steep runs), the fall sheets with spray and mist, lit by the lantern, no sky.
[RequireComponent(typeof(WaterRivers))]
public class WaterCaveStreams : MonoBehaviour
{
    public WaterPreset preset;

    WaterRivers _rivers;
    Thread _worker;
    volatile bool _done;
    List<CaveStream> _streams;
    List<CaveFall> _falls;
    HydrologyAsset _asset;

    public WaterRivers Rivers => _rivers;
    public bool Ready => _asset != null;

    public void Begin(CaveNetwork net, DensityField field, Vector3 centre, float radius)
    {
        _field = field;
        _rivers = GetComponent<WaterRivers>();
        _rivers.cave = true;
        _rivers.preset = preset;
        if (_rivers.streamShader == null) _rivers.streamShader = Shader.Find("MarchingCubes/WaterStream");
        if (_rivers.fallShader == null) _rivers.fallShader = Shader.Find("MarchingCubes/WaterFall");
        var streams = new List<CaveStream>();
        var falls = new List<CaveFall>();
        _worker = new Thread(() =>
        {
            try
            {
                net.StreamPaths(centre, radius, streams, falls);
                // terrace flows (caves C9) run from pool to pool: they end in water poured lazily
                var terraces = new List<CaveTerrace>();
                net.TerracesNear(new Vector2(centre.x, centre.z), radius, terraces);
                var starts = new HashSet<Vector3>();
                foreach (var t in terraces) if (t.flows != null) foreach (var fl in t.flows) if (fl.points != null && fl.points.Length > 0) starts.Add(fl.points[0]);
                for (int k = 0; k < streams.Count; k++)   // by index: TrimInRock may move a stream's first point
                    if (streams[k].points != null && streams[k].points.Length > 0 && starts.Contains(streams[k].points[0])) _endsInWater.Add(k);
                if (field != null) TrimInRock(field, streams);
            }
            catch (System.Exception e) { Debug.LogException(e); }
            _streams = streams; _falls = falls; _done = true;
        }) { IsBackground = true, Name = "WaterCaveStreams" };
        _worker.Start();
    }

    void Update()
    {
        if (!_done || _asset != null) return;
        _worker = null;
        _asset = ToHydrology(_streams, _falls, _endsInWater);
        _rivers.BuildFrom(_asset);
        Debug.Log($"[WaterCaveStreams] {_asset.rivers.Count} cave streams, {_asset.falls.Count} waterfalls.");
        if (preset != null && _falls.Count > 0) StartCoroutine(PourPlungePools(_falls));
    }

    DensityField _field;
    readonly System.Collections.Generic.List<int> _poolIds = new List<int>();

    // A plunge pool under every fall (the caves carve it: CaveFall.pool, poolRadius): poured onto the carved floor
    // like the cave lakes (fine 0.25 m grid, a few ms each), dark, with churning ripples where the fall lands; the
    // fall's foot spray (WaterRivers) is the splash. Ellipse fallback.
    System.Collections.IEnumerator PourPlungePools(List<CaveFall> falls)
    {
        var ws = WaterSystem.GetOrCreate();
        int poured = 0, none = 0;
        var why = new System.Text.StringBuilder();
        for (int i = 0; i < falls.Count; i++)
        {
            var f = falls[i];
            if (f.poolRadius <= 0f) continue;
            float level = f.pool.y - 0.1f;
            var desc = new WaterBodyDesc
            {
                centre = new Vector3(f.pool.x, level, f.pool.z), up = Vector3.up, radii = new Vector2(0.85f * f.poolRadius, 0.85f * f.poolRadius),
                level = level, preset = preset, darkness = 1f,
            };
            if (_field == null) break;
            {
                var res = new WaterCaveLakes.Result();
                var q = PlungePoolRequest(f, preset);
                // W14b: a stream leaving the pool's area starts at its outlet: fill the pool up to it (the flood stops
                // at the real spill if the water would run out lower), so the stream flows out of the pool
                float outlet = OutletLevel(_streams, f);
                if (outlet > q.targetLevel) { q.targetLevel = outlet; q.depthBelow += outlet - (f.pool.y - 0.1f); }
                var it = WaterCaveLakes.PourRoutine(_field, q, res);
                while (it.MoveNext()) yield return null;
                if (res.ok) { desc = res.desc; poured++; if (res.rocks != null) _rivers.AddRocks(res.rocks, 0x9001u + (uint)i); }
                else
                {
                    // no disc: a pool that cannot hold water is left dry (the fall's foot spray still lands there)
                    none++;
                    if (none <= 6) why.Append($"\n  {f.pool}: {res.why}");
                    continue;
                }
            }
            _poolIds.Add(ws.Register(desc));
            var drips = gameObject.AddComponent<WaterCaveDrips>();
            drips.dripPoints = 6;
            Vector3 foot = f.bottom; foot.y = level;
            drips.SetImpact(desc, 0x5100u + (uint)i, foot, Mathf.Max(0.6f, 0.35f * f.width));
            yield return null;
        }
        if (none > 0) Debug.LogWarning($"[WaterCaveStreams] {none} plunge pools hold no water (left dry, no disc):{why}");
        Debug.Log($"[WaterCaveStreams] Plunge pools: {poured} poured onto the carved floor, {none} dry.");
    }

    // The level a stream leaving a fall's pool starts at: the highest stream point within the pool's radius + 4 m in
    // plan and 0..8 m above the pool's water - past the fall's own foot on the stream that carries the fall (its
    // falling points are not an outlet), anywhere on another stream. -inf when none leaves.
    public static float OutletLevel(List<CaveStream> streams, in CaveFall f)
    {
        float best = float.NegativeInfinity, level = f.pool.y - 0.1f, r = f.poolRadius + 4f;
        if (streams == null) return best;
        foreach (var st in streams)
        {
            if (st.points == null || st.points.Length == 0 || st.surface == null) continue;
            int from = 0;
            int kb = -1; float bd = 4f;
            for (int k = 0; k < st.points.Length; k++) { float d = (st.points[k] - f.bottom).sqrMagnitude; if (d < bd) { bd = d; kb = k; } }
            if (kb >= 0) from = kb + 1;   // this stream carries the fall: only what runs on from its foot
            for (int k = from; k < st.points.Length; k++)
            {
                Vector3 p = st.points[k];
                float dx = p.x - f.pool.x, dz = p.z - f.pool.z;
                if (dx * dx + dz * dz > r * r) continue;
                float y = st.surface[k];
                if (y < level - 0.05f || y > level + 8f) continue;
                if (y > best) best = y;
            }
        }
        return best;
    }

    // The pour of a fall's plunge pool (the caves carve it: CaveFall.pool on its floor, poolRadius; water at pool.y - 0.1).
    public static WaterCaveLakes.Request PlungePoolRequest(in CaveFall f, WaterPreset preset)
    {
        float level = f.pool.y - 0.1f;
        return new WaterCaveLakes.Request
        {
            seed = new Vector3(f.pool.x, level, f.pool.z), targetLevel = level, depthBelow = 6f,
            boxSize = 2f * (f.poolRadius + 3f), cell = 0.25f, layer = 0.25f, shoreReach = 1.5f, preset = preset, darkness = 1f, rocksPer100m2 = 0f,   // no stones where the streams fall (user)
        };
    }

    // ~7 % of the passages' end points sit in rock or a cavern's floor: drop end points whose water line is inside
    // the rock (density > 0 a little above the surface), so the ribbon's fade-in/out starts where the water shows.
    public static void TrimInRock(DensityField field, List<CaveStream> streams)
    {
        for (int k = 0; k < streams.Count; k++)
        {
            var s = streams[k];
            if (s.points == null || s.points.Length < 2) continue;
            bool Rock(int i) => field.Sample(new Vector3(s.points[i].x, s.surface[i] + 0.15f, s.points[i].z), 0f) > 0f;
            int a = 0, b = s.points.Length - 1;
            while (a < b && Rock(a)) a++;
            while (b > a && Rock(b)) b--;
            if (a == 0 && b == s.points.Length - 1) continue;
            if (b - a < 1) { s.points = null; streams[k] = s; continue; }
            int n = b - a + 1;
            var p = new Vector3[n]; var w = new float[n]; var y = new float[n];
            System.Array.Copy(s.points, a, p, 0, n); System.Array.Copy(s.width, a, w, 0, n); System.Array.Copy(s.surface, a, y, 0, n);
            s.points = p; s.width = w; s.surface = y;
            streams[k] = s;
        }
    }

    void OnDestroy()
    {
        if (_asset != null) Destroy(_asset);
        var ws = WaterSystem.Instance;
        if (ws != null) foreach (int id in _poolIds) ws.Unregister(id);
        _poolIds.Clear();
    }

    // The streams as an in-memory hydrology: bed 0.3 m under the water line, the falls tied to their stream's
    // nearest points (WaterRivers draws a straight sheet from top to foot when the path does not carry the drop).
    readonly HashSet<int> _endsInWater = new HashSet<int>();

    // endsInWater: indices (in `streams`) of streams known to end in water (terrace flows): not led on (W5).
    public static HydrologyAsset ToHydrology(List<CaveStream> streams, List<CaveFall> falls, HashSet<int> endsInWater = null)
    {
        var a = ScriptableObject.CreateInstance<HydrologyAsset>();
        a.hideFlags = HideFlags.DontSave;
        a.version = 1;
        for (int si = 0; si < streams.Count; si++)
        {
            var s = streams[si];
            if (s.points == null || s.points.Length < 2) continue;
            var p = new List<Vector2>(); var w = new List<float>(); var y = new List<float>();
            for (int i = 0; i < s.points.Length; i++) { p.Add(new Vector2(s.points[i].x, s.points[i].z)); w.Add(s.width[i]); y.Add(s.surface[i]); }
            for (int pass = 0; pass < 2; pass++) Chaikin(p, w, y);
            int n = p.Count;
            var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n], fromLake = -1, leavesRegion = true };
            for (int i = 0; i < n; i++)
            {
                r.surface[i] = y[i];
                r.points[i] = new Vector3(p[i].x, y[i] - 0.3f, p[i].y);
                r.width[i] = Mathf.Max(0.8f, w[i]);
                r.depth[i] = 0.35f;
            }
            int ri = a.rivers.Count;
            a.rivers.Add(r);
            if (endsInWater != null && endsInWater.Contains(si)) r.endsInWater = true;
            if (s.hasFall)
            {
                a.falls.Add(FallOn(r, ri, s.fall));
                // poolRadius 0: the fall lands in a great cavern's lake (caves C8) - no plunge pool; the stream ends in
                // that lake (poured lazily: not led on), and the fall's impact foam and mist sit on the lake's surface
                if (s.fall.poolRadius <= 0f) r.endsInWater = true;
            }
        }
        // falls not attached to a listed stream: on their own, as a one-segment 'river'
        foreach (var f in falls)
        {
            bool known = false;
            foreach (var g in a.falls) if ((g.top - f.top).sqrMagnitude < 0.01f) { known = true; break; }
            if (known) continue;
            var r = new HydrologyAsset.RiverData
            {
                points = new[] { f.top, f.bottom }, width = new[] { f.width, f.width }, depth = new[] { 0.3f, 0.3f },
                surface = new[] { f.top.y, f.bottom.y }, fromLake = -1, leavesRegion = true,
            };
            a.rivers.Add(r);
            Vector3 foot = FootOf(f);
            a.falls.Add(new HydrologyAsset.FallData { river = a.rivers.Count - 1, from = 0, to = 1, top = f.top, foot = foot, drop = f.top.y - foot.y });
        }
        return a;
    }

    static HydrologyAsset.FallData FallOn(HydrologyAsset.RiverData r, int ri, CaveFall f)
    {
        int Nearest(Vector3 q)
        {
            int best = 0; float bd = float.MaxValue;
            for (int i = 0; i < r.points.Length; i++) { float d = (r.points[i] - q).sqrMagnitude; if (d < bd) { bd = d; best = i; } }
            return best;
        }
        int from = Nearest(f.top), to = Nearest(f.bottom);
        if (to < from) (from, to) = (to, from);
        Vector3 foot = FootOf(f);
        return new HydrologyAsset.FallData { river = ri, from = from, to = Mathf.Max(to, from), top = f.top, foot = foot, drop = f.top.y - foot.y };
    }

    // Where a fall lands: its bottom, or - falling into a great cavern's lake (poolRadius 0) - that point on the lake's
    // surface (CaveFall.pool.y - 0.1), so the fall line, its impact foam and mist meet the water.
    static Vector3 FootOf(in CaveFall f) => f.poolRadius <= 0f ? new Vector3(f.bottom.x, f.pool.y - 0.1f, f.bottom.z) : f.bottom;

    static void Chaikin(List<Vector2> p, List<float> a, List<float> b)
    {
        int n = p.Count;
        if (n < 3) return;
        var p2 = new List<Vector2>(2 * n); var a2 = new List<float>(2 * n); var b2 = new List<float>(2 * n);
        p2.Add(p[0]); a2.Add(a[0]); b2.Add(b[0]);
        for (int i = 0; i < n - 1; i++)
        {
            p2.Add(Vector2.Lerp(p[i], p[i + 1], 0.25f)); a2.Add(Mathf.Lerp(a[i], a[i + 1], 0.25f)); b2.Add(Mathf.Lerp(b[i], b[i + 1], 0.25f));
            p2.Add(Vector2.Lerp(p[i], p[i + 1], 0.75f)); a2.Add(Mathf.Lerp(a[i], a[i + 1], 0.75f)); b2.Add(Mathf.Lerp(b[i], b[i + 1], 0.75f));
        }
        p2.Add(p[n - 1]); a2.Add(a[n - 1]); b2.Add(b[n - 1]);
        p.Clear(); p.AddRange(p2); a.Clear(); a.AddRange(a2); b.Clear(); b.AddRange(b2);
    }
}
