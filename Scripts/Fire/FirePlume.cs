using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The smoke and flames of large fires near by (burning crowns, a house, a big heap, a pool of fuel): the same fluid as an explosion's cloud, fed all the time. Fires that stand close together share one.
//   Gas comes out of what really burns (the clumps of a crown, each heap), so flames, billows and smoke are one thing. The box is 48 x 72 x 48 cells, lies along the way the smoke goes and leans over with the wind.
//   At its far end it goes over into a wide, faint column (FireSmoke). The fires' own columns are reckoned on all the while, unseen, so that they are there when an explosion takes the fluid.
//   Called by FireSmoke once a frame. At most Plumes of the Most fluids.
public sealed partial class FireBlast
{
    public static int Plumes = 2;                                       // fires with a fluid at once; 0: columns only
    public static float PlumeFrom = 250f, PlumeNear = 170f;             // kW; m from the eye
    // One fire as FireSmoke is told of it. site: whose; null: a tree's, a pool's.
    internal struct Source { public Vector3 at, wind, kind; public float kw, size, ground; public FireSite site; public int plume; }

    // A clump of flames. seed: its own number, so that it flickers by itself and goes on doing so when others come and go.
    internal struct Spot { public Vector3 at; public float kw, seed; }
    internal sealed class Plume
    {
        public Boom boom; public Vector3 mid, axis = Vector3.up, side = Vector3.right, axisWas, sideWas, wind, kind; public float kw, spread = 1f, wide = 8f, share, cold, looks, ground, time; public bool tree, fades; public Vector4 map; public Vector3 lo, hi; public Vector2 drift, drifts; public float rises, rain;       // drift: of the lumps with the wind; drifts, rises: in the last step
        public readonly List<Spot> spots = new List<Spot>();       // time: the fluid's own, that runs slower the wider its box is
        public Vector3 Cross => Vector3.Cross(side, axis);
        // How far along the box, 0..1, and whether inside it
        public float Along(Vector3 p, out bool inside)
        {
            float cell = boom.box.w * boom.L; Vector3 d = p - boom.at - (Vector3)boom.box * boom.L; float x = Vector3.Dot(d, side) / (cell * kAcross), y = Vector3.Dot(d, axis) / (cell * kLong), z = Vector3.Dot(d, Cross) / (cell * kAcross); inside = x > 0f && x < 1f && y > 0f && y < 1f && z > 0f && z < 1f; return y;
        }
        // How much wider the box is than an explosion's of these units, and how much slower all goes in it
        public float Grain => 8f / wide; public float Slow => Mathf.Sqrt(wide / 8f);
        public float Shown => boom.fluid == null ? 0f : boom.Shown;
    }
    const float kAcross = 48f, kLong = 72f;        // kN; as constants, for what also runs outside Unity
    static readonly List<Plume> s_plumes = new List<Plume>(); internal static List<Plume> AllPlumes => s_plumes; static float s_noPlume;
    const float kOut0 = 0.55f, kOut1 = 0.97f, kClimbs = 1.7f;          // where along the box the far smoke takes over; how fast hot smoke rises, in the fluid's units

    // m, the width of a plume's box: what burns (half its width: spread) and room for the smoke to roll up beside it
    internal static float WideOf(float kw, float spread) => 2f * spread + 14f * Mathf.Max(0.6f, Mathf.Pow(Mathf.Max(kw, 1f) / 3000f, 0.2f));
    // The way the smoke goes from a fire in a box so wide.
    internal static Vector3 WayOf(Vector3 wind, float wide) { wind.y = 0f; float L = wide / 8f; return (Vector3.up * (kClimbs * Mathf.Sqrt(9.81f * L)) + wind).normalized; }

    // How much of what is drawn at p by other means a plume shows already: the smoke fluid over a camp's flames.
    internal static float Covered(Vector3 p) { float most = 0f; foreach (var q in s_plumes) if (q.Shown > most) { q.Along(p, out bool inside); if (inside) most = q.Shown; } return most; }
    // Of far smoke at p: 1 beyond the box, going to 0 inside it.
    internal static float Beyond(Plume q, Vector3 p) { if (q.boom.fluid == null) return 1f; float y = q.Along(p, out bool inside); return Mathf.Lerp(1f, inside || y < kOut0 ? Mathf.SmoothStep(0f, 1f, (y - kOut0) / (kOut1 - kOut0)) : 1f, q.Shown); }

    // Once a frame, before the columns: which fires have a plume (Source.plume, -1 none), and a step of each.
    internal static void Burn(List<Source> fires, Vector3 eye, float dt)
    {
        for (int i = 0; i < fires.Count; i++) { var f = fires[i]; f.plume = -1; fires[i] = f; } if (fires.Count == 0 && s_plumes.Count == 0) return;
        // to the plume they stand in; what is left, to the strongest one near by, as a new one
                for (int i = 0; i < fires.Count; i++)
        {
            // the strongest that can take it in: its box grows. So two that have grown towards each other become one
            var f = fires[i]; float most = 0f; for (int k = 0; k < s_plumes.Count; k++) { var q = s_plumes[k]; if (!q.boom.leaves && q.kw > most && Reach(q.mid, Mathf.Max(q.wide * q.boom.L, Mathf.Min(q.wide * q.boom.L + 14f, 60f)), f.at) < 1f) { most = q.kw; f.plume = k; } } fires[i] = f;
        }
        if (s_plumes.Count < Plumes && Time.time > s_noPlume && (s_spare.Count > 0 || Used < Most))
        {
            int best = -1; float most = 0f; for (int i = 0; i < fires.Count; i++) if (fires[i].plume < 0) { float sum = 0f; for (int j = 0; j < fires.Count; j++) if (fires[j].plume < 0 && Reach(fires[i].at, 20f, fires[j].at) < 1f) sum += fires[j].kw; float away = (fires[i].at - eye).magnitude, m = sum / (away * away + 100f); if (sum >= PlumeFrom && away < PlumeNear && m > most) { most = m; best = i; } }
            if (best >= 0)
            {
                if (s_one == null) s_one = FireRoot.New("Fire blast").AddComponent<FireBlast>(); var b = fires[best]; if (Ready())
                {
                    Fluid fluid = null; for (int i = s_spare.Count - 1; i >= 0 && fluid == null; i--) { fluid = s_spare[i]; s_spare.RemoveAt(i); if (fluid.Lost) { fluid.Dispose(); fluid = null; } } fluid ??= new Fluid(); fluid.phase = new Vector2(0f, 1f);
                    float sum = 0f, wide = 1f; Vector3 mid = Vector3.zero; for (int i = 0; i < fires.Count; i++) if (fires[i].plume < 0 && Reach(b.at, 20f, fires[i].at) < 1f) { sum += fires[i].kw; mid += fires[i].kw * fires[i].at; } mid /= sum;
                    for (int i = 0; i < fires.Count; i++) if (fires[i].plume < 0 && Reach(b.at, 20f, fires[i].at) < 1f) { var f = fires[i]; f.plume = s_plumes.Count; fires[i] = f; Vector3 d = f.at - mid; d.y = 0f; wide = Mathf.Max(wide, d.magnitude + f.size); }
                    float W = WideOf(sum, wide), L = W / 8f; var q = new Plume { mid = mid, kw = sum, spread = wide, wind = Wind(b, mid), kind = b.kind, ground = b.ground }; q.axis = q.axisWas = WayOf(q.wind, W); q.side = q.sideWas = Flat(Vector3.right, q.axis);
                    q.boom = new Boom { at = mid, L = L, T = Mathf.Sqrt(L / 9.81f), last = 1f, burns = 1f, ceiling = 99f, high = 9f, fluid = fluid, plume = q, seed = Mathf.Repeat(mid.x * 0.13f + mid.z * 0.29f, 1f), met = true }; s_plumes.Add(q);
                }
            }
        }
        for (int k = 0; k < s_plumes.Count; k++) s_one.Run(s_plumes[k], k, fires, eye, dt);
        for (int k = s_plumes.Count - 1; k >= 0; k--)
        {
            var q = s_plumes[k]; if (q.boom.fluid != null && !(q.fades && q.share <= 0f)) continue; if (q.boom.fluid != null) { q.boom.fluid.idle = 0f; s_spare.Add(q.boom.fluid); q.boom.fluid = null; } else s_noPlume = Time.time + 4f;
            s_plumes.RemoveAt(k); for (int i = 0; i < fires.Count; i++) { var f = fires[i]; if (f.plume == k) f.plume = -1; else if (f.plume > k) f.plume--; fires[i] = f; }
        }
    }
    // 0 in the middle .. 1 too far off to share a fluid so wide
    internal static float Reach(Vector3 mid, float wide, Vector3 at) { Vector3 d = at - mid; return Mathf.Max(new Vector2(d.x, d.z).magnitude / (0.45f * wide), Mathf.Abs(d.y) / (0.5f * wide)); }
    static Vector3 Flat(Vector3 v, Vector3 n) { v -= n * Vector3.Dot(v, n); return v.sqrMagnitude > 1e-4f ? v.normalized : Vector3.Cross(n, Mathf.Abs(n.x) < 0.7f ? Vector3.right : Vector3.forward).normalized; }
    static Vector3 Wind(in Source f, Vector3 mid) { Vector3 up = mid + Vector3.up * 6f, w = FireWind.At(FireWind.Scene(up), f.wind, Vector3.zero, 0f, up, f.ground, Time.time); w.y = 0f; return w; }

    // ---- where it burns ----------------------------------------------------------------------------------------------------------------------

    const int kSpots = 256; static readonly List<Vector4> s_clumps = new List<Vector4>(); static readonly List<TreeFireStage> s_stages = new List<TreeFireStage>(); static float s_stagesAt = -9f; static int s_clumpsAt = -1;
    static class Cells { public static readonly Dictionary<Vector3Int, int> all = new Dictionary<Vector3Int, int>(); }
    // The clumps of flame in burning trees, w: kW.
    static List<Vector4> Clumps()
    {
        if (s_clumpsAt == Time.frameCount) return s_clumps; s_clumpsAt = Time.frameCount; s_clumps.Clear(); if (Time.time - s_stagesAt > 2f || Time.time < s_stagesAt) { s_stagesAt = Time.time; s_stages.Clear(); s_stages.AddRange(FindObjectsByType<TreeFireStage>(FindObjectsSortMode.None)); }
        foreach (var s in s_stages) if (s != null && s.fire != null) foreach (var b in s.fire.burns) if (b.hot) foreach (var c in b.clumps) if (c.kw > 2f) s_clumps.Add(new Vector4(c.at.x, c.at.y, c.at.z, c.kw)); return s_clumps;
    }
    // Flames of burning trees too far off for their own (TreeFireStage.flamesWithin), as small ones of FireSmokeDraw; they come as those go.
    internal static int FarFlames(FireSparks.Spark[] to, int from, int most, Vector3 eye)
    {
        int n = 0; Clumps(); foreach (var s in s_stages) if (s != null && s.fire != null) foreach (var b in s.fire.burns) if (b.hot) foreach (var c in b.clumps)
        {
            float far = (c.at - eye).magnitude, left = Mathf.Clamp01(4f * far / s.flamesWithin - 3f) * Mathf.Clamp01(5f - far / 100f); if (left < 0.03f || c.kw < 4f) continue; float half = Mathf.Max(0.12f * Mathf.Pow(c.kw, 0.4f), 0.0015f * far) * Mathf.Sqrt(left); int i = n; if (n < most) n++; else { i = 0; for (int k = 1; k < most; k++) if (to[from + k].size < to[from + i].size) i = k; if (to[from + i].size >= half) continue; }
            to[from + i] = new FireSparks.Spark { at = c.at + Vector3.up * (0.6f * half), size = half, go = FireWind.Scene(c.at), heat = 2f + Mathf.Repeat(c.at.x * 3.7f + c.at.z * 5.3f, 1f) };
        }
        return n;
    }
    static readonly List<Spot> s_raw = new List<Spot>();
    // At most kSpots places out of many: those in one cell of space count as one, in ever larger cells.
    internal static void Gather(List<Spot> from, List<Spot> to)
    {
        to.Clear(); if (from.Count <= kSpots) { to.AddRange(from); return; }
        var cells = Cells.all; for (float cell = 1.3f; ; cell *= 1.3f)
        {
            to.Clear(); cells.Clear(); bool fits = true;
            foreach (var p in from)
            {
                var c = new Vector3Int(Mathf.FloorToInt(p.at.x / cell), Mathf.FloorToInt(p.at.y / cell), Mathf.FloorToInt(p.at.z / cell)); if (!cells.TryGetValue(c, out int i)) { if (to.Count == kSpots) { fits = false; break; } i = to.Count; cells[c] = i; to.Add(new Spot { seed = Mathf.Repeat(c.x * 3.7f + c.y * 7.1f + c.z * 5.3f, 97f) }); }
                var s = to[i]; s.at += p.kw * p.at; s.kw += p.kw; to[i] = s;
            }
            if (!fits) continue; for (int i = 0; i < to.Count; i++) { var s = to[i]; s.at /= s.kw; to[i] = s; } return;
        }
    }
    // Places in a fire of which only its middle, width and power are known.
    internal static void Strew(Vector3 mid, float size, float kw, List<Spot> to)
    {
        int n = Mathf.Clamp(Mathf.RoundToInt(6f * size), 1, 16); for (int i = 0; i < n; i++) { float a = 2.4f * i, out_ = n > 1 ? size * Mathf.Sqrt((i + 0.5f) / n) : 0f; to.Add(new Spot { at = mid + new Vector3(Mathf.Cos(a) * out_, n > 1 ? 0.3f * size * (Mathf.Repeat(0.618f * i, 1f) - 0.5f) : 0f, Mathf.Sin(a) * out_), kw = kw * (0.5f + Mathf.Repeat(0.755f * i, 1f)) / n, seed = 7.3f * i }); }
    }
    // Where the wood or the fuel of one fire burns.
    static void Parts(in Source f, List<Spot> to)
    {
        int first = to.Count; float sum = 0f; if (f.site != null)
        {
            void Put(Vector3 at, float much) { if (much < 1e-3f) return; sum += much; to.Add(new Spot { at = at, kw = much, seed = Mathf.Repeat(7.3f * (to.Count - first), 97f) }); }
            foreach (var p in f.site.Wood.parts) if (p.flame > 0.04f) Put(0.5f * (p.log.a + p.log.b), p.flame * p.area); foreach (var p in f.site.flames) if (p.flame > 0.04f) Put(0.5f * (p.a + p.b), p.flame * p.radius * (p.b - p.a).magnitude * 6.3f);
        }
        if (to.Count - first < 3) { to.RemoveRange(first, to.Count - first); Strew(f.at, Mathf.Min(f.size, 6f), f.kw, to); return; } for (int i = first; i < to.Count; i++) { var s = to[i]; s.kw *= f.kw / sum; to[i] = s; }
    }

    // ---- running ----------------------------------------------------------------------------------------------------------------------------

    void Run(Plume q, int own, List<Source> fires, Vector3 eye, float dt)
    {
        var b = q.boom; b.age += dt; b.away = (q.mid - eye).magnitude; Leave(b, dt); if (b.fluid == null) return; if (b.fluid.Lost) { b.fluid.Dispose(); b.fluid = null; return; }
        // what burns now
        float kw = 0f; Vector3 mid = Vector3.zero, wind = Vector3.zero, kind = Vector3.zero; float ground = 0f; foreach (var f in fires) if (f.plume == own) { kw += f.kw; mid += f.kw * f.at; wind += f.kw * f.wind; kind += f.kw * f.kind; ground += f.kw * f.ground; }
        s_raw.Clear(); q.tree = false;
        if (kw > 1f)
        {
            mid /= kw; wind /= kw; kind /= kw; ground /= kw; float reach = q.wide * b.L, clumps = 0f; foreach (var c in Clumps()) if (Reach(q.mid, reach, c) < 1.1f) { s_raw.Add(new Spot { at = c, kw = c.w, seed = Mathf.Repeat(Mathf.Round(c.x) * 3.7f + Mathf.Round(c.y) * 7.1f + Mathf.Round(c.z) * 5.3f, 97f) }); clumps += c.w; } q.tree = clumps > 0.3f * kw;
            // the trees' own fires are those clumps
            foreach (var f in fires) if (f.plume == own && f.kw > 1f) { bool there = false; if (clumps > 0f && (f.site == null || !f.site.onGround)) foreach (var c in Clumps()) if ((f.at - (Vector3)c).sqrMagnitude < 25f) { there = true; break; } if (!there) Parts(f, s_raw); }
            Gather(s_raw, q.spots); float most = 1f; foreach (var p in q.spots) { Vector3 d = p.at - mid; d.y = 0f; most = Mathf.Max(most, d.magnitude + 0.6f); }
            float soon = 1f - Mathf.Exp(-dt / 1.5f); q.kw = Mathf.Lerp(q.kw, kw, soon); q.mid = Vector3.Lerp(q.mid, mid, soon); q.spread = Mathf.Lerp(q.spread, most, soon); q.kind = Vector3.Lerp(q.kind, kind, soon); q.ground = Mathf.Lerp(q.ground, ground, soon); q.wide = Mathf.Lerp(q.wide, Mathf.Clamp(WideOf(q.kw, q.spread) / b.L, 7f, 56f), soon);
            q.wind = Vector3.Lerp(q.wind, Wind(new Source { wind = wind, ground = ground }, q.mid), 1f - Mathf.Exp(-dt / 2f));
        }
        else q.spots.Clear();
        q.rain = Mathf.Lerp(q.rain, SkyWeather.RainAt(q.mid), 1f - Mathf.Exp(-dt / 2f));
        // it stays till the last smoke has gone up; if another one has its fires now, or there may be fewer, it goes at once
        q.cold = kw > 0.4f * PlumeFrom ? 0f : q.cold + dt; bool given = false; if (q.cold > 0f) foreach (var o in s_plumes) given |= o != q && o.kw > q.kw && Reach(o.mid, o.wide * o.boom.L, q.mid) < 1f; q.fades = own >= Plumes || given || q.cold > 6f + 8f * b.T * q.Slow || b.away > 1.2f * PlumeNear;
        q.share = Mathf.Clamp01(q.share + (q.fades ? -dt / 2.5f : b.t > 3.5f ? dt / 1.5f : 0f));
        bool start = !b.drew; if (Time.time > q.looks) { q.looks = Time.time + 5f; Look(q); }
        _cmd ??= new CommandBuffer { name = "Blast" }; _cmd.Clear(); _cmd.BeginSample("Fire plume"); if (start) { Turn(q, 1e3f); b.box = b.was = Box(b, 0f); Common(b, b.fluid, 0.02f, true); Fill(b.fluid.gas[0], 3, kN * kFine); Fill(b.fluid.vel[0], 1, kN); Fill(b.fluid.rest0[0], 0, kN); Fill(b.fluid.rest1[0], 0, kN); Empty(b.fluid.p); Empty(b.fluid.lit[0]); Empty(b.fluid.burn[0]); Blocks(b.fluid); b.drew = true; }
        // one step a picture at most, fewer far off
        float slow = q.Slow, far = b.away / b.L * q.Grain, step = slow * (far > 25f ? 0.14f : far > 12f ? 0.10f : 0.07f); b.owed = Mathf.Min(b.owed + dt / b.T, 0.2f * slow); bool any = start; if (b.owed >= step) { float go = Mathf.Min(b.owed, 0.14f * slow); b.owed -= go; q.time += go / slow;
            // at an uneven pace, or the same gaps would come by again and again; not at all in still air
            q.rises = 1.4f * go / slow; float pace = Mathf.Clamp01((q.wind.magnitude - 1f) / 3f) * Mathf.Clamp(0.5f + 0.45f * FireNoise.At(1.3f * q.time, 3.1f, b.seed), 0.1f, 1f); q.drifts = new Vector2(q.wind.x, q.wind.z) * (pace * go * b.T / b.L * q.Grain); q.drift += q.drifts; Turn(q, go * b.T); Step(b, b.fluid, go); any = true; }
        _cmd.EndSample("Fire plume"); if (any) Graphics.ExecuteCommandBuffer(_cmd);
    }
    // The box turns with the wind, without rolling.
    static void Turn(Plume q, float dt) { q.axisWas = q.axis; q.sideWas = q.side; q.axis = Vector3.Slerp(q.axis, WayOf(q.wind, q.wide * q.boom.L), 1f - Mathf.Exp(-dt / 3f)).normalized; q.side = Flat(q.side, q.axis); if (dt > 100f) { q.axisWas = q.axis; q.sideWas = q.side; } }
    static Vector4 Box(Plume q) { var b = q.boom; float w = q.wide; Vector3 at = (q.mid - b.at) / b.L - (0.5f * w) * (q.side + q.Cross) - q.axis * (0.1375f * w + 0.6f * Mathf.Min(q.spread, 6f) / b.L); return new Vector4(at.x, at.y, at.z, w / kN.x); }

    // The ground alone: what is narrower than some metres (trunks, crowns, a house that burns) is no wall to the smoke.
    readonly float[] _low = new float[kMap * kMap];
    void Look(Plume q)
    {
        if (!_rays.IsCreated) { _rays = new Unity.Collections.NativeArray<RaycastCommand>(kMap * kMap, Unity.Collections.Allocator.Persistent); _hits = new Unity.Collections.NativeArray<RaycastHit>(kMap * kMap, Unity.Collections.Allocator.Persistent); }
        var b = q.boom; float wide = 2f * q.wide * b.L, cell = wide / kMap, top = 0.75f * wide, floor = Mathf.Min(q.ground, q.mid.y - 0.5f); Vector3 from = new Vector3(q.mid.x - 0.5f * wide, q.mid.y + top, q.mid.z - 0.5f * wide); var how = new QueryParameters(~0, false, QueryTriggerInteraction.Ignore);
        for (int z = 0, k = 0; z < kMap; z++) for (int x = 0; x < kMap; x++, k++) _rays[k] = new RaycastCommand(from + new Vector3((x + 0.5f) * cell, 0f, (z + 0.5f) * cell), Vector3.down, how, top + wide); RaycastCommand.ScheduleBatch(_rays, _hits, 64).Complete();
        for (int k = 0; k < _map.Length; k++) { var c = _hits[k].collider; _map[k] = c == null || Moves(c) ? floor : _hits[k].point.y; } Open(_map, _low, kMap, Mathf.Clamp(Mathf.CeilToInt(6f / cell), 1, 6));
        // rock over the fire (a cave): the rays saw its top; then a level floor
        if (_low[(kMap / 2) * kMap + kMap / 2] > q.mid.y - 0.2f) for (int k = 0; k < _low.Length; k++) _low[k] = floor;
        var data = b.fluid.ground.GetRawTextureData<Vector2>(); for (int k = 0; k < _map.Length; k++) data[k] = new Vector2((_low[k] - b.at.y) / b.L, 0f); b.fluid.ground.Apply(false, false); q.map = new Vector4((from.x - b.at.x) / b.L, (from.z - b.at.z) / b.L, b.L / wide, 99f);
    }
    // The lowest near each place, then the highest of those: hills stay, what is narrower than 2 r + 1 places goes.
    internal static void Open(float[] map, float[] to, int n, int r)
    {
        var lo = new float[map.Length]; for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) { float m = float.MaxValue; for (int j = Mathf.Max(0, z - r); j <= Mathf.Min(n - 1, z + r); j++) for (int i = Mathf.Max(0, x - r); i <= Mathf.Min(n - 1, x + r); i++) m = Mathf.Min(m, map[j * n + i]); lo[z * n + x] = m; }
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) { float m = float.MinValue; for (int j = Mathf.Max(0, z - r); j <= Mathf.Min(n - 1, z + r); j++) for (int i = Mathf.Max(0, x - r); i <= Mathf.Min(n - 1, x + r); i++) m = Mathf.Max(m, lo[j * n + i]); to[z * n + x] = m; }
    }

    static readonly int k_axis = Id("_BAxis"), k_axisWas = Id("_BAxisWas"), k_open = Id("_BOpen"), k_feeds = Id("_BFeeds"), k_feed = Id("_BFeed"), k_feedLo = Id("_BFeedLo"), k_feedHi = Id("_BFeedHi"), k_feedLook = Id("_BFeedLook"), k_axisLook = Id("_BAxisLook"), k_end = Id("_BEnd"), k_grain = Id("_BGrain"), k_burn = Id("_BBurn"), k_drift = Id("_BDrift"); static GraphicsBuffer s_feedBuffer;
    static readonly Vector4[] s_axis = new Vector4[3], s_axisWas = new Vector4[3], s_feed = new Vector4[2 * kSpots];
    static void Axes(Boom b) { if (b.plume is Plume q) { s_axis[0] = q.side; s_axis[1] = q.axis; s_axis[2] = q.Cross; s_axisWas[0] = q.sideWas; s_axisWas[1] = q.axisWas; s_axisWas[2] = Vector3.Cross(q.sideWas, q.axisWas); } else { s_axis[0] = s_axisWas[0] = Vector3.right; s_axis[1] = s_axisWas[1] = Vector3.up; s_axis[2] = s_axisWas[2] = Vector3.forward; } }
    // What a steady fire's fluid is told besides Common, or instead.
    void Steady(Boom b, float dt)
    {
        Axes(b); var cs = s_cs; var q = b.plume; _cmd.SetComputeVectorArrayParam(cs, k_axis, s_axis); _cmd.SetComputeVectorArrayParam(cs, k_axisWas, s_axisWas); _cmd.SetComputeIntParam(cs, k_open, q != null ? 1 : 0); int n = q != null ? q.spots.Count : 0; _cmd.SetComputeIntParam(cs, k_feeds, n);
        if (s_feedBuffer == null || !s_feedBuffer.IsValid()) { s_feedBuffer?.Dispose(); s_feedBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2 * kSpots, 16); } _cmd.SetComputeBufferParam(cs, s_k[14], k_feed, s_feedBuffer); if (q == null) { _cmd.SetComputeVectorParam(cs, k_grain, new Vector4(1f, 0f, 1f, 0f)); return; }
        // a fire that has grown since has a wider box in the same units: all goes slower, is thinner and coarser by as much
        float slow = q.Slow, metre = 1f / b.L, cell = q.wide * b.L / kAcross; Vector3 lo = Vector3.one * 1e6f, hi = -lo;
        for (int i = 0; i < n; i++)
        {
            // as large as its flame, but no smaller than the cells can show: then weaker
            var s = q.spots[i]; float own = Mathf.Clamp(0.42f * Mathf.Pow(s.kw / 20f, 0.33f), 0.35f, 1.1f), r = Mathf.Max(own, 0.85f * cell), up = Mathf.Clamp(1.5f + 0.4f * Mathf.Pow(s.kw / 20f, 0.4f), 1.6f, 2.8f), much = Mathf.Clamp(0.25f + 0.25f * Mathf.Sqrt(s.kw / 12f), 0.25f, 1f) * Mathf.Sqrt(own / r) * Rained(s.kw, q.rain);
            Vector3 p = (s.at - b.at) * metre; r *= metre; s_feed[2 * i] = new Vector4(p.x, p.y, p.z, r); s_feed[2 * i + 1] = new Vector4(much, s.seed, up, 0f); lo = Vector3.Min(lo, p - Vector3.one * (1.1f * r)); hi = Vector3.Max(hi, p + new Vector3(1.1f, 3.2f, 1.1f) * r);
        }
        // the gas is put in along the way it goes in a step
        Vector3 blown = q.wind * (b.T / b.L * dt); blown.y = 0f; lo = Vector3.Min(lo, lo + blown); hi = Vector3.Max(hi, hi + blown); float gale = Gale(q.wind.magnitude);
        // what has just gone out burns down in its place
        q.lo = Vector3.Min(lo, Vector3.Lerp(q.lo, lo, 0.05f)); q.hi = Vector3.Max(hi, Vector3.Lerp(q.hi, hi, 0.05f)); if (n == 0) { q.lo = Vector3.Max(q.lo, -99f * Vector3.one); q.hi = Vector3.Min(q.hi, 99f * Vector3.one); }
        if (n > 0) _cmd.SetBufferData(s_feedBuffer, s_feed, 0, 0, 2 * n); _cmd.SetComputeVectorParam(cs, k_feedLo, new Vector4(q.lo.x, q.lo.y, q.lo.z, q.rises)); _cmd.SetComputeVectorParam(cs, k_drift, new Vector4(q.drift.x, q.drift.y, q.drifts.x, q.drifts.y)); _cmd.SetComputeVectorParam(cs, k_feedHi, q.hi); _cmd.SetComputeVectorParam(cs, k_feedLook, new Vector4(1f - Mathf.Exp(-dt * b.T / 0.35f), 0.88f, 0.5f, 5f * (1f + 2f * gale) / slow)); _cmd.SetComputeVectorParam(cs, k_grain, new Vector4(q.Grain, 1.4f * Mathf.Repeat(q.time, 4000f), 0.92f, 4.5f * gale / slow));
        Vector3 wind = q.wind * (b.T / b.L); _cmd.SetComputeFloatParam(cs, k_time, Mathf.Repeat(q.time, 4000f) + 7f * b.seed); _cmd.SetComputeVectorParam(cs, k_groundAt, q.map); _cmd.SetComputeVectorParam(cs, k_wind, new Vector4(wind.x, 0f, wind.z, 0f));
        _cmd.SetComputeVectorParam(cs, k_how, new Vector4(0.1f / slow, 6f, 1.4f, 1.3f / slow)); _cmd.SetComputeVectorParam(cs, k_how2, new Vector4(0f, 1.1f * (1f + 0.5f * q.kind.y), 0.1f / slow, 2f)); Vector3 sun = FireSmokeDraw.ToSun; _cmd.SetComputeVectorParam(cs, k_sun, new Vector4(sun.x, sun.y, sun.z, 0.9f * Hides(q)));
    }
    // 0 up to a fresh breeze .. 1 in a gale: flames are torn off short, and burn hotter at the wood. wind: m/s
    internal static float Gale(float wind) => Mathf.SmoothStep(0f, 1f, (wind - 5f) / 8f);
    // What rain leaves of a small flame; a large one hardly minds
    internal static float Rained(float kw, float rain) => 1f - 0.85f * Mathf.Clamp01(rain) * Mathf.Exp(-kw / 15f);
    static float Hides(Plume q) => 64f / q.wide;       // in 1 / unit: as thick to look through, however wide it is
    static void BindSteady(Boom b, MaterialPropertyBlock m)
    {
        Axes(b); m.SetVectorArray(k_axisLook, s_axis); var q = b.plume; m.SetVector(k_end, q != null ? new Vector4(kOut0, kOut1, q.Grain, 0.4f) : new Vector4(0f, 0f, 1f, 0f)); if (q == null) return;
        // wood: grey-brown; fuel: black; wet: white
        Vector3 soot = Vector3.Lerp(new Vector3(0.21f, 0.19f, 0.17f), new Vector3(0.07f, 0.063f, 0.057f), q.tree ? 0f : q.kind.z); soot = Vector3.Lerp(soot, new Vector3(0.62f, 0.62f, 0.62f), 0.8f * q.kind.y);
        m.SetVector(k_soot, new Vector4(soot.x, soot.y, soot.z, 2.7f * brightness / FireEye.Exposure)); Vector4 look = m.GetVector(k_look); look.x = Hides(q) * b.Shown; m.SetVector(k_look, look); m.SetVector(k_dust, new Vector4(b.dust.x, b.dust.y, b.dust.z, 0f));
    }
    // The fire's own lamps: it lights its smoke from inside already.
    static bool Own(Plume q, Light l) => l != null && Reach(q.mid, q.wide * q.boom.L, l.transform.position) < 0.8f && ((l.transform.position - q.mid).magnitude < q.spread + 4f);
}
