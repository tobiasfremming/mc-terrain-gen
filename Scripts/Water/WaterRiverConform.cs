using System.Collections.Generic;
using UnityEngine;

// Rivers and streams that lie ON the terrain (water: feedback 2026-12-18, W2/W3). A river's path (a hydrology bake,
// or a cave stream's ~10 points per passage) is only a centreline: between its points it cuts corners, and a flat
// cross-section floats over a falling bank. So on a worker, against the real density (positive = solid):
//   1. resample the path to <= `spacing` m (the fall indices remapped);
//   2. (caves) find the channel: per point, the lowest bed within `channelSearch` m across the path, the shifts
//      smoothed along it;
//   3. per point, the bed under the centre (air found at or above the water line, then down to the first rock,
//      bisected); the water stands on it: surface = bed + clamp(path surface - bed, 0.08, depth);
//   4. per side, walk out at the water line: rock = the bank (the ribbon tucks 0.2 m under it); no ground within
//      0.3 m under the water = the edge (no sheet over lower ground); the centre moves to the middle of the two;
//   5. a light smoothing of the surface along the path; rocks re-seated on the bed;
//   6. falls: a ballistic spine from the lip (v0 along the flow, g down) until it reaches the foot's level or hits
//      rock, then down the slope to the foot - the sheet drops where the ground drops, not a slanted plane.
// Points inside a fall keep their path (the sheet draws them). Pure given a thread-safe field.
public static class WaterRiverConform
{
    public struct Settings
    {
        public float spacing;        // resample step (m)
        public float channelSearch;  // lateral search for the channel (m), 0: none
        public float minDepth, maxDepth;
        public float fallSpeed;      // lip speed (m/s) of the falls' ballistic spine
        public float maxExtend;      // how far a stream with no water at its end is led on downhill (m); 0: not
        public float rockEvery;      // one stream rock per this many m of stream on average (more on steep runs); 0: none
        public bool springs;         // rock piles at sources
        public Vector2 rockSize;     // stream rock sizes (m)
        public List<WaterBodyDesc> bodies;   // the water already there (a snapshot): streams ending in one need nothing
        public uint seed;
        public static Settings Surface => new Settings { spacing = 2f, channelSearch = 1.5f, minDepth = 0.06f, maxDepth = 0.45f, fallSpeed = 1.8f,
                                                         maxExtend = 150f, rockEvery = 2.5f, rockSize = new Vector2(0.35f, 1.3f), springs = true };
        public static Settings Cave => new Settings { spacing = 1.25f, channelSearch = 2.5f, minDepth = 0.06f, maxDepth = 0.35f, fallSpeed = 1.4f,
                                                      maxExtend = 60f, rockEvery = 0f, rockSize = new Vector2(0.3f, 0.9f), springs = false };   // no stones in cave streams (user)
    }

    static bool Solid(DensityField f, float x, float y, float z) => f.Sample(new Vector3(x, y, z), 0f) > 0f;

    // The bed under (x, z): air found at or above y (up to y + up), then down to the first rock (to y - down),
    // bisected to ~2 cm. NaN when there is no air (buried) or no rock (over a void).
    public static float BedBelow(DensityField f, float x, float y, float z, float up, float down)
    {
        float ya = y;
        while (Solid(f, x, ya, z)) { ya += 0.25f; if (ya > y + up) return float.NaN; }
        float hi = ya, lo;
        while (true)
        {
            float yn = hi - 0.5f;
            if (yn < y - down) return float.NaN;
            if (Solid(f, x, yn, z)) { lo = yn; break; }
            hi = yn;
        }
        for (int k = 0; k < 5; k++) { float m = 0.5f * (lo + hi); if (Solid(f, x, m, z)) lo = m; else hi = m; }
        return 0.5f * (lo + hi);
    }

    public static void Conform(DensityField f, HydrologyAsset h, Settings s)
    {
        if (f is null || h is null) return;   // not Unity's ==: this runs on a worker
        // the rivers are independent here (each writes only its own points and falls): conformed on a few dedicated
        // threads (the conform was 40-50 s on one for the labs' 50-105 streams)
        int next = -1;
        System.Exception err = null;
        int nThreads = Mathf.Clamp(System.Environment.ProcessorCount - 2, 1, 6);
        var threads = new System.Threading.Thread[nThreads];
        for (int t = 0; t < nThreads; t++)
        {
            threads[t] = new System.Threading.Thread(() =>
            {
                try
                {
                    for (int r; (r = System.Threading.Interlocked.Increment(ref next)) < h.rivers.Count;) ConformOne(f, h, s, r);
                }
                catch (System.Exception e) { err = e; }
            }) { IsBackground = true, Name = "WaterRiverConform" };
            threads[t].Start();
        }
        foreach (var th in threads) th.Join();
        if (err != null) throw new System.Exception("WaterRiverConform: " + err.Message, err);
        AfterRivers(f, h, s);
    }

    static void ConformOne(DensityField f, HydrologyAsset h, Settings s, int r)
    {
        {
            var map = Resample(h.rivers[r], s.spacing);
            foreach (var fd in h.falls)
                if (fd.river == r && map != null) { fd.from = map[Mathf.Clamp(fd.from, 0, map.Length - 1)]; fd.to = map[Mathf.Clamp(fd.to, 0, map.Length - 1)]; }
            var skip = new bool[h.rivers[r].points.Length];
            foreach (var fd in h.falls)
                if (fd.river == r) for (int i = fd.from + 1; i < fd.to && i < skip.Length; i++) skip[i] = true;
            float lake = float.NaN;
            int fl = h.rivers[r].fromLake;
            // (the bake's spill is NOT used: seen in Unity, a stream whose first point lay outside the poured lake was
            // held at the spill, 0.9 m over its bed; only water actually registered under the start sets a level)
            // the lake as poured (W13: a pour short of the spill drew the water lower than the stream's start, which
            // then climbed out of it): the registered body holding the stream's first point sets the level
            if (s.bodies != null && h.rivers[r].points.Length > 0)
            {
                Vector3 p0 = h.rivers[r].points[0];
                foreach (var b in s.bodies)
                    if (b.footprint != null && WaterSystem.InsideBody(b, p0) && Mathf.Abs(b.level - p0.y) < 12f)
                    {
                        lake = float.IsNaN(lake) ? b.level : Mathf.Min(lake, b.level);
                        break;
                    }
            }
            ConformRiver(f, h.rivers[r], s, skip, lake);
        }
    }

    static void AfterRivers(DensityField f, HydrologyAsset h, Settings s)
    {
        foreach (var k in h.rocks)
        {
            float bed = BedBelow(f, k.position.x, k.position.y + 0.5f * k.size, k.position.z, 2f, 4f + k.size);
            if (!float.IsNaN(bed)) k.position.y = bed + 0.4f * k.size;   // drawn 0.15 size lower, 0.4 size half-height: 0.15 size embedded
        }
        Terminate(f, h, s);
        if (s.springs) Springs(f, h, s);
        StreamRocks(f, h, s);
        foreach (var fd in h.falls)
        {
            if (fd.river < 0 || fd.river >= h.rivers.Count) continue;
            var rv = h.rivers[fd.river];
            int a = Mathf.Clamp(fd.from, 0, rv.points.Length - 1), b = Mathf.Clamp(fd.to, 0, rv.points.Length - 1);
            Vector3 top = fd.top, foot = fd.foot;
            // W14b (surface): a carved plunge pool at the foot fills up to where the river leaves it (its conformed
            // surface past the fall; the flood stops at the real spill if lower), so the river flows out of the pool
            if (h.pools != null)
                foreach (var pl in h.pools)
                {
                    if (pl.kind != "plunge") continue;
                    float dx = pl.floor.x - fd.foot.x, dz = pl.floor.z - fd.foot.z;
                    if (dx * dx + dz * dz > (pl.radius + 4f) * (pl.radius + 4f)) continue;
                    int outI = Mathf.Clamp(b + 1, 0, rv.points.Length - 1);
                    float outlet = Mathf.Max(pl.floor.y + 0.3f, rv.surface[outI]);
                    var pr = WaterCaveLakes.Pour(f, new WaterCaveLakes.Request
                    {
                        seed = new Vector3(pl.floor.x, outlet, pl.floor.z), targetLevel = outlet, depthBelow = Mathf.Max(3f, outlet - pl.floor.y + 2f),
                        boxSize = 2f * (pl.radius + 4f), cell = 0.5f, layer = 0.25f, shoreReach = 2f,
                    });
                    if (pr.ok)
                    {
                        if (h.terminalPools == null) h.terminalPools = new List<WaterBodyDesc>();
                        h.terminalPools.Add(pr.desc);
                        if (s.bodies != null) s.bodies.Add(pr.desc);
                    }
                    break;
                }
            // W14: the fall reaches the water below it as conformed (the stream's surface past the fall), or the ground
            int landing = Mathf.Clamp(b + 1, 0, rv.points.Length - 1);
            if (landing > a) foot.y = Mathf.Min(foot.y, rv.surface[landing]);
            float ground = BedBelow(f, foot.x, foot.y + 0.5f, foot.z, 2f, 30f);
            if (!float.IsNaN(ground))
            {
                // the water it lands in (a registered body over the foot), else the ground: never above either
                float landOn = ground;
                if (s.bodies != null)
                    foreach (var bd in s.bodies)
                        if (bd.level >= ground - 0.05f && bd.level <= foot.y + 0.5f && WaterSystem.InsideBody(bd, foot)) { landOn = Mathf.Max(landOn, bd.level); }
                if (foot.y > landOn + 0.3f && (landing <= a || rv.surface[landing] < foot.y - 0.05f || float.IsNaN(rv.surface[landing]))) foot.y = landOn;
                foot.y = Mathf.Max(foot.y, ground);
            }
            Vector3 dir = foot - top; dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) { dir = rv.points[Mathf.Min(a + 1, rv.points.Length - 1)] - rv.points[Mathf.Max(a - 1, 0)]; dir.y = 0f; }
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;
            fd.spine = SmoothSpine(f, BallisticSpine(f, top, foot, dir, s.fallSpeed));
            if (fd.spine != null && fd.spine.Length >= 2) fd.foot = fd.spine[fd.spine.Length - 1];
        }
    }

    static uint Hash(uint a, uint b, uint c) => TerrainNoise.Hash(a, b, c);
    static float U(uint h) => (h & 0xFFFFFF) / 16777215f;

    // Whether p lies on another river (a join or a continuation: cave streams do not record them).
    static bool OnOtherRiver(HydrologyAsset h, int self, Vector3 p)
    {
        for (int r = 0; r < h.rivers.Count; r++)
        {
            if (r == self) continue;
            var pts = h.rivers[r].points;
            for (int i = 0; i < pts.Length; i++)
            {
                float dx = pts[i].x - p.x, dz = pts[i].z - p.z;
                if (dx * dx + dz * dz < 6.25f && Mathf.Abs(pts[i].y - p.y) < 1.5f) return true;
            }
        }
        return false;
    }

    static bool InWater(List<WaterBodyDesc> bodies, Vector3 p, float surface)
    {
        if (bodies == null) return false;
        foreach (var b in bodies)
            if (Mathf.Abs(b.level - surface) < 2f && b.level >= surface - 0.6f && WaterSystem.InsideBody(b, p)) return true;
        return false;
    }

    // W5: a stream ends in water. One that ends in no lake, no river and none of the water already there is led on
    // downhill (steepest descent on the bed, 2 m steps) until it reaches water or a pit; a pit gets a pool, poured
    // (WaterCaveLakes' 3D flood: surface or cave) - the stream fades into it.
    static void Terminate(DensityField f, HydrologyAsset h, Settings s)
    {
        if (s.maxExtend <= 0f) return;
        for (int r = 0; r < h.rivers.Count; r++)
        {
            var rv = h.rivers[r];
            int n = rv.points.Length;
            if (n < 2 || rv.toLake >= 0 || rv.toRiver >= 0 || rv.endsInWater) continue;
            Vector3 end = rv.points[n - 1];
            if (InWater(s.bodies, end, rv.surface[n - 1]) || OnOtherRiver(h, r, end)) continue;
            Vector3 dir = end - rv.points[n - 2]; dir.y = 0f;
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;
            var p = new List<Vector3>(rv.points); var w = new List<float>(rv.width); var d = new List<float>(rv.depth); var y = new List<float>(rv.surface);
            Vector3 cur = end;
            float width = rv.width[n - 1];
            bool reached = false, pit = false;
            for (float run = 0f; run < s.maxExtend; run += 2f)
            {
                float best = cur.y - 0.01f; Vector3 bp = cur; bool found = false;
                for (int k = 0; k < 16; k++)
                {
                    float a = k * Mathf.PI / 8f;
                    var o = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    Vector3 q = cur + o * 2f;
                    float bed = BedBelow(f, q.x, cur.y + 1.5f, q.z, 2.5f, 6f);
                    if (float.IsNaN(bed)) continue;
                    float score = bed - 0.03f * Vector3.Dot(o, dir);
                    if (bed < cur.y - 0.01f && score < best) { best = score; bp = new Vector3(q.x, bed, q.z); found = true; }
                }
                if (!found) { pit = true; break; }
                Vector3 step = bp - cur; step.y = 0f; dir = step.normalized;
                cur = bp;
                width = Mathf.Max(0.8f, width * 0.97f);
                p.Add(cur); w.Add(width); d.Add(0.15f); y.Add(cur.y + 0.15f);
                if (InWater(s.bodies, cur, cur.y + 0.15f)) { reached = true; break; }
            }
            rv.points = p.ToArray(); rv.width = w.ToArray(); rv.depth = d.ToArray(); rv.surface = y.ToArray();
            rv.leavesRegion = true;   // the ribbon fades out over its last metres: into the water it reaches
            if (reached || !pit) continue;
            var res = WaterCaveLakes.Pour(f, new WaterCaveLakes.Request
            {
                seed = cur, targetLevel = cur.y + 0.9f, depthBelow = 3f, boxSize = 24f, cell = 0.5f, layer = 0.25f, shoreReach = 3f, darkness = 0f,
            });
            if (res.ok)
            {
                if (h.terminalPools == null) h.terminalPools = new List<WaterBodyDesc>();
                h.terminalPools.Add(res.desc);
                if (s.bodies != null) s.bodies.Add(res.desc);
            }
        }
    }

    // W5: a stream that starts from no lake starts at a spring: a pile of rocks around its source.
    static void Springs(DensityField f, HydrologyAsset h, Settings s)
    {
        for (int r = 0; r < h.rivers.Count; r++)
        {
            var rv = h.rivers[r];
            if (rv.points.Length < 2 || rv.fromLake >= 0) continue;
            Vector3 src = rv.points[0];
            if (OnOtherRiver(h, r, src) || InWater(s.bodies, src, rv.surface[0])) continue;   // a continuation, or out of water
            Vector3 back = rv.points[0] - rv.points[1]; back.y = 0f;
            back = back.sqrMagnitude > 1e-6f ? back.normalized : Vector3.back;
            Vector3 side = new Vector3(-back.z, 0f, back.x);
            int count = 4 + (int)(Hash(s.seed, (uint)r, 0x5A1u) % 3u);
            float big = s.rockSize.y * 1.7f;
            for (int k = 0; k < count; k++)
            {
                uint hk = Hash(s.seed, (uint)r, 0x5A2u + (uint)k);
                float a = (U(hk) - 0.5f) * 2.4f;                    // a half ring behind the source
                float dist = 0.6f + 1.6f * U(hk >> 7);
                Vector3 q = src + (back * Mathf.Cos(a) + side * Mathf.Sin(a)) * dist;
                float size = Mathf.Lerp(0.55f, 1f, U(hk >> 13)) * big;
                float bed = BedBelow(f, q.x, rv.surface[0] + 0.5f, q.z, 2f, 4f);
                if (float.IsNaN(bed)) continue;
                h.rocks.Add(new HydrologyAsset.RockData { position = new Vector3(q.x, bed + 0.4f * size, q.z), size = size, seed = hk, river = r });
            }
        }
    }

    // W6: a lot of rocks in streams: one per `rockEvery` m on average, twice as many on steep runs (and bigger), edge
    // biased, never in a fall.
    static void StreamRocks(DensityField f, HydrologyAsset h, Settings s)
    {
        if (s.rockEvery <= 0f) return;
        var inFall = new HashSet<long>();
        foreach (var fd in h.falls) for (int i = fd.from; i <= fd.to; i++) inFall.Add(((long)fd.river << 32) | (uint)i);
        for (int r = 0; r < h.rivers.Count; r++)
        {
            var rv = h.rivers[r];
            int n = rv.points.Length;
            for (int i = 1; i < n - 1; i++)
            {
                if (inFall.Contains(((long)r << 32) | (uint)i)) continue;
                Vector3 seg = rv.points[i + 1] - rv.points[i - 1]; seg.y = 0f;
                float len = 0.5f * seg.magnitude;
                if (len < 1e-3f) continue;
                float slope = Mathf.Abs(rv.surface[i - 1] - rv.surface[i + 1]) / (2f * len);
                bool steep = slope > 0.08f;
                float p = len / s.rockEvery * (steep ? 2f : 1f);
                uint hk = Hash(s.seed ^ 0x9E3779B9u, (uint)r, (uint)i);
                if (U(hk) >= p) continue;
                Vector3 t = seg / (2f * len), nrm = new Vector3(-t.z, 0f, t.x);
                float u = U(hk >> 5) * 2f - 1f;
                u = Mathf.Sign(u) * Mathf.Sqrt(Mathf.Abs(u)) * 0.5f;   // edge biased
                float size = Mathf.Lerp(s.rockSize.x, s.rockSize.y, U(hk >> 11)) * (steep ? 1.3f : 1f);
                size = Mathf.Min(size, 0.7f * rv.width[i]);
                Vector3 q = rv.points[i] + nrm * (u * rv.width[i]) + t * ((U(hk >> 17) - 0.5f) * len);
                float bed = BedBelow(f, q.x, rv.surface[i] + 0.3f, q.z, 1.5f, 3f);
                if (float.IsNaN(bed)) continue;
                h.rocks.Add(new HydrologyAsset.RockData { position = new Vector3(q.x, bed + 0.4f * size, q.z), size = size, seed = hk, river = r });
            }
        }
    }

    // Inserts points so no step exceeds `spacing` (linear in every channel). Returns old index -> new index (null if
    // unchanged).
    static int[] Resample(HydrologyAsset.RiverData r, float spacing)
    {
        if (r.points == null || r.points.Length < 2 || spacing <= 0f) return null;
        int n = r.points.Length;
        var map = new int[n];
        var p = new List<Vector3>(); var w = new List<float>(); var d = new List<float>(); var y = new List<float>();
        for (int i = 0; i < n; i++)
        {
            map[i] = p.Count;
            p.Add(r.points[i]); w.Add(r.width[i]); d.Add(r.depth[i]); y.Add(r.surface[i]);
            if (i == n - 1) break;
            Vector3 dv = r.points[i + 1] - r.points[i]; dv.y = 0f;
            int k = Mathf.CeilToInt(dv.magnitude / spacing);
            for (int j = 1; j < k; j++)
            {
                float t = j / (float)k;
                p.Add(Vector3.Lerp(r.points[i], r.points[i + 1], t)); w.Add(Mathf.Lerp(r.width[i], r.width[i + 1], t));
                d.Add(Mathf.Lerp(r.depth[i], r.depth[i + 1], t)); y.Add(Mathf.Lerp(r.surface[i], r.surface[i + 1], t));
            }
        }
        r.points = p.ToArray(); r.width = w.ToArray(); r.depth = d.ToArray(); r.surface = y.ToArray();
        return map;
    }

    public static void ConformRiver(DensityField f, HydrologyAsset.RiverData r, Settings s, bool[] skip, float lakeLevel = float.NaN)
    {
        int n = r.points.Length;
        if (n < 2) return;
        var nrm = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            Vector3 t = r.points[Mathf.Min(i + 1, n - 1)] - r.points[Mathf.Max(i - 1, 0)]; t.y = 0f;
            t = t.sqrMagnitude > 1e-8f ? t.normalized : Vector3.forward;
            nrm[i] = new Vector3(-t.z, 0f, t.x);
        }
        // 2. the channel (caves): the lowest bed across the path
        if (s.channelSearch > 0f)
        {
            var shift = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (skip[i]) continue;
                float best = float.MaxValue, bo = 0f;
                for (float o = -s.channelSearch; o <= s.channelSearch + 1e-3f; o += 0.5f)
                {
                    Vector3 c = r.points[i] + nrm[i] * o;
                    float bed = BedBelow(f, c.x, r.surface[i], c.z, 2f, 4f);
                    if (float.IsNaN(bed)) continue;
                    float score = bed + 0.05f * Mathf.Abs(o);
                    if (score < best) { best = score; bo = o; }
                }
                shift[i] = bo;
            }
            Smooth(shift, skip, 4, 0.3f * s.spacing);
            for (int i = 0; i < n; i++) if (!skip[i]) r.points[i] += nrm[i] * shift[i];
        }
        // 3. banks: per point the reach on each side at the water line; the centre offset and width smoothed along the
        //    path (W9: per-point offsets made the ribbon zigzag over the cave floor)
        var off = new float[n];
        var banks = new int[n];
        var path = (float[])r.surface.Clone();
        for (int i = 0; i < n; i++)
        {
            if (skip[i]) continue;
            Vector3 c = r.points[i];
            float bed = BedBelow(f, c.x, r.surface[i], c.z, 2f, 6f);
            if (float.IsNaN(bed)) continue;
            float depth = Mathf.Clamp(0.85f * Mathf.Max(r.depth[i], s.minDepth), s.minDepth, s.maxDepth);
            float surf = bed + Mathf.Clamp(r.surface[i] - bed, 0.08f, depth);
            float hw = 0.5f * r.width[i];
            float step = Mathf.Clamp(hw / 8f, 0.2f, 0.5f);
            float L = Side(f, c, -nrm[i], surf, bed - 0.3f, hw, step, out bool bankL), R = Side(f, c, nrm[i], surf, bed - 0.3f, hw, step, out bool bankR);
            off[i] = 0.5f * (R - L);
            r.width[i] = Mathf.Max(0.6f, L + R);
            banks[i] = (bankL ? 1 : 0) + (bankR ? 1 : 0);
        }
        Smooth(off, skip, 4, 0.3f * s.spacing);
        Smooth(r.width, skip, 2, float.MaxValue);
        // 4. the water on the bed under the smoothed centre
        var bedY = new float[n];
        for (int i = 0; i < n; i++)
        {
            bedY[i] = float.NaN;
            if (skip[i]) continue;
            Vector3 c = r.points[i] + nrm[i] * off[i];
            float bed = BedBelow(f, c.x, path[i], c.z, 2f, 6f);
            if (float.IsNaN(bed)) { r.points[i] = new Vector3(c.x, r.points[i].y, c.z); continue; }
            float depth = Mathf.Clamp(0.85f * Mathf.Max(r.depth[i], s.minDepth), s.minDepth, s.maxDepth);
            // W12 (seen in Unity: 0.45 m over a flat bed, ribbon = mesh = density): water without banks cannot stand
            // deep - with no bank on either side it is a film on the ground, with one a shallow sheet
            if (banks[i] == 0) depth = s.minDepth;
            else if (banks[i] == 1) depth = Mathf.Min(depth, 0.15f);
            r.points[i] = new Vector3(c.x, bed, c.z);
            {
                // the smoothed centre and width checked again at the final water line: no edge past its support
                // (seen in Unity: cave edges up to 1.5 m over the ground after the smoothing moved them)
                float surfNow = bed + Mathf.Clamp(path[i] - bed, 0.06f, depth);
                float hw2 = 0.5f * r.width[i], st2 = Mathf.Clamp(hw2 / 8f, 0.2f, 0.5f);
                float L2 = Side(f, c, -nrm[i], surfNow, bed - 0.3f, hw2, st2, out _), R2 = Side(f, c, nrm[i], surfNow, bed - 0.3f, hw2, st2, out _);
                r.width[i] = Mathf.Max(0.2f, 2f * Mathf.Min(hw2, Mathf.Min(L2, R2)));   // may narrow to 0.2 m over a step (a 0.6 m floor put the edges over the drop: 5 of 618 edges > 1 m in Unity)
            }
            r.surface[i] = bed + Mathf.Clamp(path[i] - bed, 0.08f, depth);
            bedY[i] = bed;
        }
        // 5. water runs downhill (W10: out of a lake the first points sat low in the lake's basin and the surface
        //    climbed to the outlet): no point is lower than one downstream of it - a dip fills to the sill below it
        for (int i = n - 2; i >= 0; i--)
            if (!skip[i] && !skip[i + 1]) r.surface[i] = Mathf.Max(r.surface[i], Mathf.Min(r.surface[i + 1], r.surface[i] + 0.4f));   // a small dip fills; a deeper one is run through (W12: a filled 3 m dip floated over the ground)
        // out of a lake: the points still in its basin are at its level (the lake hides them), none above it
        if (!float.IsNaN(lakeLevel))
        {
            bool inBasin = true;
            for (int i = 0; i < n; i++)
            {
                if (skip[i]) break;
                if (inBasin && !float.IsNaN(bedY[i]) && bedY[i] >= lakeLevel - 0.05f) inBasin = false;   // the sill
                if (inBasin) r.surface[i] = lakeLevel;
                r.surface[i] = Mathf.Min(r.surface[i], lakeLevel);
            }
        }
        for (int i = 0; i < n; i++) if (!float.IsNaN(bedY[i])) r.depth[i] = r.surface[i] - bedY[i];
    }

    // `passes` of a [1 2 1] smoothing over runs of non-skipped points (ends kept), then the change between
    // neighbours limited to maxStep.
    static void Smooth(float[] a, bool[] skip, int passes, float maxStep)
    {
        int n = a.Length;
        var t = new float[n];
        for (int p = 0; p < passes; p++)
        {
            System.Array.Copy(a, t, n);
            for (int i = 1; i < n - 1; i++)
                if (!skip[i] && !skip[i - 1] && !skip[i + 1]) a[i] = 0.25f * t[i - 1] + 0.5f * t[i] + 0.25f * t[i + 1];
        }
        if (maxStep >= float.MaxValue) return;
        for (int i = 1; i < n; i++)
            if (!skip[i] && !skip[i - 1]) a[i] = Mathf.Clamp(a[i], a[i - 1] - maxStep, a[i - 1] + maxStep);
    }

    // How far the water reaches on one side: the bank (rock at the water line; tucked 0.2 m under it), or the last
    // step with ground within 0.3 m under the water (beyond it the edge would hover over lower ground); hw if neither.
    // floorY: the lowest the water's floor may go under the edge (the centre's bed - 0.3 m): beyond it the edge would
    // hover over a drop.
    static float Side(DensityField f, Vector3 c, Vector3 dir, float surf, float floorY, float hw, float step, out bool bank)
    {
        bank = false;
        for (float d = step; d <= hw + 0.6f; d += step)
        {
            Vector3 p = c + dir * d;
            if (Solid(f, p.x, surf - 0.03f, p.z)) { bank = true; return Mathf.Min(d + 0.2f, hw + 0.6f); }
            if (d <= hw && !Solid(f, p.x, floorY, p.z)) return Mathf.Max(d - step, 0.1f);   // the ground under the edge no lower than the centre's bed - 0.3 m (W12)
        }
        return hw;
    }

    // The fall's spine: water leaving the lip at v0 along `dir` falls on a parabola until it reaches the foot's
    // level. Where it hits rock the surface decides: a floor (normal up) - it runs down the ground towards the foot,
    // launching again where the ground drops away; a wall or bulge (normal sideways) - it is pushed off it (0.6 m out,
    // 0.5 m/s) and falls on. Never along a wall inside the rock (the sheet would show as slivers through it).
    // Monotone in y.
    public static Vector3[] BallisticSpine(DensityField f, Vector3 top, Vector3 foot, Vector3 dir, float v0)
    {
        var pts = new List<Vector3> { top };
        Vector3 start = top, vh = dir * v0, last = top;
        for (int phase = 0; phase < 24; phase++)
        {
            // free fall from `start` with horizontal velocity vh
            Vector3 prev = start;
            bool hit = false; Vector3 a = start;
            for (float t = 0.04f; t < 12f; t += 0.04f)
            {
                Vector3 q = start + vh * t + Vector3.down * (4.905f * t * t);
                if (q.y <= foot.y)
                {
                    float k = (prev.y - foot.y) / Mathf.Max(1e-4f, prev.y - q.y);
                    pts.Add(Vector3.Lerp(prev, q, k));
                    return pts.ToArray();
                }
                if (Solid(f, q.x, q.y, q.z))
                {
                    Vector3 lo = prev, hi = q;
                    for (int k = 0; k < 6; k++) { var m = 0.5f * (lo + hi); if (Solid(f, m.x, m.y, m.z)) hi = m; else lo = m; }
                    a = lo; hit = true;
                    break;
                }
                if ((q - last).sqrMagnitude > 0.16f) { pts.Add(q); last = q; }
                prev = q;
            }
            if (!hit) { pts.Add(new Vector3(last.x, foot.y, last.z)); return pts.ToArray(); }
            if ((a - last).sqrMagnitude > 0.01f && a.y < last.y) { pts.Add(a); last = a; }
            Vector3 n = Normal(f, a);
            if (n.y < 0.6f)
            {
                // a wall: off it and on down
                Vector3 nh = new Vector3(n.x, 0f, n.z);
                nh = nh.sqrMagnitude > 1e-6f ? nh.normalized : -dir;
                start = new Vector3(a.x, a.y - 0.05f, a.z) + nh * 0.6f;
                if (Solid(f, start.x, start.y, start.z)) break;   // a crevice: no way down
                vh = nh * 0.5f;
                continue;
            }
            // a floor: down the ground towards the foot, launching again where it drops away
            Vector3 cur = last;
            bool launched = false;
            for (int st = 0; st < 400; st++)
            {
                Vector3 to = foot - cur; to.y = 0f;
                if (to.magnitude < 0.6f || cur.y <= foot.y + 0.05f) { pts.Add(new Vector3(cur.x, foot.y, cur.z)); return pts.ToArray(); }
                Vector3 nx = cur + to.normalized * 0.5f;
                float bed = BedBelow(f, nx.x, cur.y + 0.3f, nx.z, 1f, 1.5f);
                if (float.IsNaN(bed))
                {
                    // the ground drops away: fall from here
                    if (Solid(f, nx.x, cur.y, nx.z)) { pts.Add(new Vector3(cur.x, foot.y, cur.z)); return pts.ToArray(); }
                    start = new Vector3(nx.x, cur.y, nx.z); vh = to.normalized * 1f; launched = true;
                    break;
                }
                nx.y = Mathf.Min(cur.y - 0.01f, bed + 0.1f);
                pts.Add(nx); cur = nx; last = nx;
            }
            if (!launched) break;
        }
        if (last.y > foot.y + 0.05f) pts.Add(new Vector3(last.x, foot.y, last.z));
        return pts.ToArray();
    }

    // The fall line made smooth (the push-offs along a bulging wall left a jagged staircase): resampled every 1 m of
    // fall, its plan position smoothed (8 [1 2 1] passes, the ends kept), then every point kept 0.4 m out of the rock
    // (pushed along the rock's normal, then smoothed again lightly). Monotone in y.
    public static Vector3[] SmoothSpine(DensityField f, Vector3[] sp)
    {
        if (sp == null || sp.Length < 3) return sp;
        float top = sp[0].y, drop = top - sp[sp.Length - 1].y;
        if (drop < 1f) return sp;
        int n = Mathf.Clamp(Mathf.CeilToInt(drop) + 1, 3, 200);
        var p = new Vector3[n];
        int seg = 0;
        for (int k = 0; k < n; k++)
        {
            float y = top - drop * k / (n - 1);
            while (seg < sp.Length - 2 && sp[seg + 1].y > y) seg++;
            float t = Mathf.InverseLerp(sp[seg].y, sp[seg + 1].y, y);
            p[k] = Vector3.Lerp(sp[seg], sp[seg + 1], t);
        }
        var q = new Vector3[n];
        for (int pass = 0; pass < 10; pass++)
        {
            System.Array.Copy(p, q, n);
            for (int k = 1; k < n - 1; k++)
            {
                Vector3 m = 0.25f * q[k - 1] + 0.5f * q[k] + 0.25f * q[k + 1];
                p[k] = new Vector3(m.x, q[k].y, m.z);
            }
            if (pass == 7)
                for (int k = 1; k < n; k++)
                    for (int it = 0; it < 8; it++)
                    {
                        Vector3 nn = Normal(f, p[k]);
                        Vector3 nh = new Vector3(nn.x, 0f, nn.z);
                        if (f.Sample(p[k] - nh.normalized * 0.4f, 0f) <= 0f && f.Sample(p[k], 0f) <= 0f) break;
                        if (nh.sqrMagnitude < 1e-6f) break;
                        p[k] += nh.normalized * 0.25f;
                    }
        }
        return p;
    }

    // The density's outward normal at p (central differences, 0.25 m).
    static Vector3 Normal(DensityField f, Vector3 p)
    {
        const float e = 0.25f;
        float dx = f.Sample(p + new Vector3(e, 0f, 0f), 0f) - f.Sample(p - new Vector3(e, 0f, 0f), 0f);
        float dy = f.Sample(p + new Vector3(0f, e, 0f), 0f) - f.Sample(p - new Vector3(0f, e, 0f), 0f);
        float dz = f.Sample(p + new Vector3(0f, 0f, e), 0f) - f.Sample(p - new Vector3(0f, 0f, e), 0f);
        Vector3 g = new Vector3(dx, dy, dz);   // points into the rock (positive = solid)
        return g.sqrMagnitude > 1e-12f ? -g.normalized : Vector3.up;
    }
}
