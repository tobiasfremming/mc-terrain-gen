using System;
using System.Collections.Generic;
using UnityEngine;

// What a build needs for snow: its limbs, that carry it and let it go one by one, and how hard it is on every joint. Object space, scale 1.
public sealed class WoodLimbs
{
    public readonly int[] of;              // rod -> limb; 0: the trunk
    public readonly int[] first;           // limb -> its lowest rod
    public readonly float[] area, radius;  // limb -> m2 of crown from above, m
    public readonly Vector3[] middle;      // limb -> where its snow lies
    public readonly float[] hard;          // rod -> stress of an even load, the worst limb joint 1; the trunk 0
    public readonly float crown;           // m2 from above
    const float kThick = 0.08f, kCell = 0.25f;

    public WoodLimbs(WoodShape sh)
    {
        int n = sh.count; of = new int[n]; var low = new List<int> { 0 };      // every bough is one by itself, and so is the thin wood at its end and each branch along it
        for (int i = 1; i < n; i++) { int p = sh.rods[i].parent; of[i] = p >= 0 ? of[p] : 0; if (p >= 0 && sh.rods[low[of[i]]].radius >= kThick && (sh.fork[i] || of[i] > 0 && sh.rods[i].radius < kThick && sh.rods[p].radius >= kThick)) { of[i] = low.Count; low.Add(i); } }
        first = low.ToArray(); int c = first.Length; area = new float[c]; radius = new float[c]; middle = new Vector3[c]; hard = new float[n]; for (int k = 0; k < c; k++) radius[k] = sh.rods[first[k]].radius;
        // the crown from above; every cluster has its part of that
        var seen = new HashSet<long>(); float sum = 0f; var w = new float[n]; var m = new Vector3[n];
        foreach (var v in sh.volumes) { float R = v.centreRadius.w; sum += R * R; for (float x = -R; x <= R; x += kCell) for (float z = -R; z <= R; z += kCell) if (x * x + z * z <= R * R) seen.Add(((long)Mathf.Floor((v.Centre.x + x) / kCell) << 32) ^ (uint)(int)Mathf.Floor((v.Centre.z + z) / kCell)); }
        crown = seen.Count * kCell * kCell; if (sum > 0f) foreach (var v in sh.volumes) { float a = v.centreRadius.w * v.centreRadius.w / sum * crown; int r = sh.rodOf[v.attachSegment]; w[r] += a; m[r] += v.Centre * a; }
        for (int i = 0; i < n; i++) { ref WoodRod r = ref sh.rods[i]; float flat = new Vector2(r.end.x, r.end.z).magnitude, a = 2f * r.radius * flat; w[i] += a; m[i] += (sh.still[i].at + 0.5f * r.end) * a; area[of[i]] += w[i]; middle[of[i]] += m[i]; }
        for (int k = 0; k < c; k++) middle[k] = area[k] > 0f ? middle[k] / area[k] : sh.still[first[k]].at;
        float most = 0f; for (int i = n - 1; i > 0; i--)
        {
            int p = sh.rods[i].parent; if (p >= 0) { w[p] += w[i]; m[p] += m[i]; } if (w[i] <= 0f || sh.segments[sh.segmentOf[i]].level == 0) continue;
            Vector3 arm = m[i] / w[i] - sh.still[i].at; float r = sh.rods[i].radius; hard[i] = w[i] * new Vector2(arm.x, arm.z).magnitude / (r * r * r); most = Mathf.Max(most, hard[i]);
        }
        if (most > 0f) for (int i = 0; i < n; i++) hard[i] = Mathf.Sqrt(hard[i] / most);        // a root: they grew thicker where they carry more, and no single joint should take it all
    }

    // The frames of a tree at rest that hangs so: as WoodTree.FillPose makes them. pivotPrev.w: the load, for Wood.shader.
    public static void Pose(WoodShape sh, Quaternion[] hang, float[] load, ShrubSegFrame[] poses)
    {
        var segs = sh.segments; var limb = sh.Limbs.of; Quaternion Q(Vector4 v) => new Quaternion(v.x, v.y, v.z, v.w);
        for (int j = 0; j < segs.Length; j++)
        {
            ref ShrubSegment g = ref segs[j]; int p = g.parent, r = sh.rodOf[j]; bool rod = sh.segmentOf[r] == j; Quaternion q0 = Quaternion.identity, q1 = hang[j]; Vector3 at = g.Pivot;
            if (p >= 0) { float w = g.wind.w; q0 = WoodMath.Nlerp(Q(poses[p].q0), Q(poses[p].q1), w); at = WoodTree.On(poses[p], segs[p], w); if (!rod) q1 = q0 * WoodMath.Conj(hang[p]) * hang[j]; } else q0 = q1;
            ref ShrubSegFrame f = ref poses[j]; f.q0 = f.q0Prev = new Vector4(q0.x, q0.y, q0.z, q0.w); f.q1 = f.q1Prev = new Vector4(q1.x, q1.y, q1.z, q1.w); f.pivot = f.pivotPrev = at; f.pivotPrev.w = load[limb[r]];
        }
    }

    // How the tree hangs: the turn of every segment against how it grew, object space. load: kg/m2 by limb; below 0 a limb that has sprung up too far. ShrubSnowDroop has the angles, so that a tree looks the same when a ShrubSystem draws it.
    public static void Hang(WoodShape sh, Quaternion turn, float scale, float bends, float[] load, Quaternion[] hang)
    {
        var segs = sh.segments; var limb = sh.Limbs.of; Quaternion home = WoodMath.Conj(turn);
        for (int j = 0; j < segs.Length; j++)
        {
            ref ShrubSegment s = ref segs[j]; int p = s.parent; Quaternion had = p < 0 ? Quaternion.identity : hang[p]; float l = load[limb[sh.rodOf[j]]]; hang[j] = had; if (l == 0f) continue;
            Vector3 rest = turn * s.Axis; float a = ShrubSnowDroop.Angle(l > 0f ? l : -0.3f * l, bends, s.axisRadius0.w * scale, s.Length * scale, s.level, rest); if (a < 1e-4f) continue;
            Vector3 now = turn * (had * s.Axis), over; if (l > 0f) { Vector3 to = ShrubSnowDroop.Turn(now, rest, a); over = Vector3.Cross(now, to); float sin = over.magnitude; if (sin < 1e-6f) continue; over *= Mathf.Atan2(sin, Vector3.Dot(now, to)) / sin; } else { over = Vector3.Cross(Vector3.up, now); float sin = over.magnitude; if (sin < 1e-3f) continue; over *= -Mathf.Min(a, 0.3f) / sin; }
            hang[j] = WoodMath.Unit(home * WoodMath.FromRotVec(over) * turn * had);
        }
    }
}

// Snow on the trees of a world.
public sealed partial class WoodWorld
{
    public Func<Vector3, float> snow = p => 0f;              // TreeSnow.At
    public Func<float> snowGrip = () => 0.25f, thaw = () => 0f;   // TreeSnow.Grip, Thaw
    public event Action<WoodSnow> OnSnow;                    // a limb has let go
    public bool evens;                                       // whoever draws the trees at rest knows one load per tree only: before a tree goes back to rest its limbs become alike
    const float kSnowNear = 45f; float _snowNext; readonly List<(float at, int tree, int limb)> _drops = new List<(float, int, int)>(); uint _snows;

    float SnowOf(Stand s) => s.laden.Load(snow(s.foot), s.condition.Bare);
    // kg per m2 of crown that lie on it now, the mean of its limbs.
    public float SnowOn(int tree) { var s = _stands[tree]; return s.tip > 0f || s.tree != null && (s.tree.down || s.tree.fallen) ? 0f : SnowOf(s) * Kept(s); }
    static float Kept(Stand s) { if (s.kept == null) return 1f; float sum = 0f, all = 0f; var a = s.shape.Limbs.area; for (int k = 0; k < a.Length; k++) { sum += a[k] * s.kept[k]; all += a[k]; } return all > 0f ? sum / all : 1f; }
    // How a tree at rest hangs, and its load by limb. False: no snow.
    public bool Hangs(int tree, Quaternion[] hang, ref float[] load)
    {
        var s = _stands[tree]; int n = s.shape.Limbs.first.Length; if (load == null || load.Length < n) load = new float[n]; float l = s.tip > 0f ? 0f : SnowOf(s); if (l <= 0f) return false;
        for (int k = 0; k < n; k++) load[k] = l * (s.kept?[k] ?? 1f); WoodLimbs.Hang(s.shape, s.turn, s.scale, s.laden.bends, load, hang); return true;
    }

    // Where the rods of a tree at rest are drawn under its snow (hungAt, hungTurn: object space, scale 1), worked out anew when its load has changed. False: as it grew.
    Quaternion[] _hangs = Array.Empty<Quaternion>();
    bool Laden(Stand s)
    {
        if (s.tip > 0f) return false; float l = SnowOf(s); if (l <= 0f) return false; var h = s.shape; int n = h.Limbs.first.Length; bool same = s.hungLoad != null; if (!same) { s.hungLoad = new float[n]; s.hungAt = new Vector3[h.count]; s.hungTurn = new Quaternion[h.count]; }
        for (int k = 0; k < n && same; k++) same = Mathf.Abs(l * (s.kept?[k] ?? 1f) - s.hungLoad[k]) < 0.1f; if (same) return true; for (int k = 0; k < n; k++) s.hungLoad[k] = l * (s.kept?[k] ?? 1f);
        if (_hangs.Length < h.segments.Length) _hangs = new Quaternion[h.segments.Length]; WoodLimbs.Hang(h, s.turn, s.scale, s.laden.bends, s.hungLoad, _hangs);
        for (int i = 0; i < h.count; i++) { int p = h.rods[i].parent; s.hungTurn[i] = _hangs[h.segmentOf[i]]; s.hungAt[i] = p < 0 ? h.still[i].at : s.hungAt[p] + s.hungTurn[p] * (h.still[i].at - h.still[p].at); }
        return true;
    }

    // What an even load of 1 kg/m2 adds to stress / strength of a joint.
    float Bears(Stand s, int rod)
    {
        var h = s.shape.Limbs.hard; if (h[rod] <= 0f) return 0f;
        if (s.frail <= 0f) { for (int i = 0; i < h.Length; i++) s.frail = Mathf.Max(s.frail, h[i] * Flaw(s, i)); s.frail = Mathf.Max(s.frail, 1e-3f); }
        return h[rod] * Flaw(s, rod) / (s.frail * s.laden.breaks * WoodTree.Left(s.weak != null ? s.weak[rod] : 0f) * Mathf.Lerp(1f, 0.5f, Mathf.Max(s.condition.dead, s.shape.deadRod[rod] ? 0.8f : 0f)));
    }
    static float Flaw(Stand s, int rod) => Mathf.Lerp(0.6f, 1f, WoodMath.Hash01(s.seed * 0x9E37u + 77u, (uint)s.shape.segmentOf[rod]));    // the same flaw as WoodTree.Strength

    // A sleeping tree near by lets a limb go now and then: full, thawing, or in a gust. Such a gust wakes one tree at a time.
    void Slides(int tree, Stand s, float load)
    {
        float dt = Mathf.Min(_time - s.snowed, 2f); s.snowed = _time; if (load < 0.25f * s.laden.holds || _time < _snowNext || Far(s, kSnowNear / settings.detailDistance)) return;
        float gust = wind(s.foot + Vector3.up * (0.8f * s.shape.height * s.scale)).magnitude, full = load / Mathf.Max(0.1f, s.laden.Load(1e6f, s.condition.Bare)), rate = Mathf.Clamp01((full - 0.9f) * 10f) / 40f + thaw() / 12f + Mathf.Max(0f, gust - 9f) / 60f;
        if (WoodMath.Hash01(s.seed + 3u, ++_snows) > rate * dt || Awake() >= settings.mostAwake) return; int n = s.shape.Limbs.first.Length; if (n < 2) return; int k = 1 + (int)(WoodMath.Hash(s.seed, _snows) % (uint)(n - 1)); if ((s.kept?[k] ?? 1f) < 0.5f || Wake(tree) == null) return;
        _snowNext = _time + 2.5f; LetGo(tree, k);
    }

    // The limb's snow slides off; what lies below it is hit.
    // leaves: the share of it that stays at most, a blow that hardly shakes it takes only the loose part. drags: 1 hits the limbs below as hard as it can, 0 not at all.
    public void LetGo(int tree, int limb, bool melting = false, float leaves = 0.25f, float drags = 1f)
    {
        var s = _stands[tree]; var t = s.tree; if (t == null) return; var l = s.shape.Limbs; Need(s); float had = s.kept[limb], load = SnowOf(s) * had; if (load < 0.4f || had < 0.02f) return;
        uint h = WoodMath.Hash(s.seed + 9u, ++_snows); s.kept[limb] = leaves <= 0.25f && had < 0.3f ? 0f : had * leaves * Mathf.Lerp(leaves, 1f, WoodMath.Hash01(h, 1u)); float off = SnowOf(s) * (had - s.kept[limb]) * l.area[limb] * s.scale * s.scale, all = 0f, wet = melting ? 1f : snowGrip(), lasts = Mathf.Lerp(0.35f, 0.9f, Mathf.InverseLerp(0.02f, 0.12f, l.radius[limb] * s.scale)); t.calm = 0f; t.Slide(limb, lasts);
        for (int i = 0; i < s.shape.count; i++) if (l.of[i] == limb) all += Mathf.Max(t.rods[i].pad * t.rods[i].pad, 1e-3f);
        if (_falls.Count < 300) _falls.Add(new Fall { tree = tree, limb = limb, kg = off / Mathf.Max(all, 1e-6f), wet = wet, lasts = lasts });
        if (off < 3f || t.down || t.fallen) return; Vector3 a = l.middle[limb] * s.scale;
        for (int k = 1; k < l.first.Length; k++) { Vector3 b = l.middle[k] * s.scale; float fall = a.y - b.y, near = new Vector2(a.x - b.x, a.z - b.z).magnitude; if (k != limb && fall > 0.4f && near < 0.9f + 0.1f * fall && s.kept[k] > 0.3f && WoodMath.Hash01(h, 10u + (uint)k) < 0.45f * drags && _drops.Count < 200) _drops.Add((_time + Mathf.Sqrt(2f * fall / 9.81f), tree, k)); }
    }
    // The same snow in the air: each rod's falls when its white goes (WoodTree.Goes, LiesOn), in three goes along it if there is enough. Off thick wood it slides to one side.
    struct Fall { public int tree, limb; public float kg, wet, lasts, at; }
    readonly List<Fall> _falls = new List<Fall>();
    void Falls(float dt)
    {
        for (int q = _falls.Count - 1; q >= 0; q--)
        {
            var f = _falls[q]; float was = f.at / f.lasts, now = (f.at + dt) / f.lasts; var s = f.tree < _stands.Count ? _stands[f.tree] : null; var t = s?.tree; if (t == null || s.gone || was > 1.1f) { _falls.RemoveAt(q); continue; } f.at += dt; _falls[q] = f; var of = s.shape.Limbs.of;
            for (int i = 0; i < s.shape.count; i++)
            {
                if (of[i] != f.limb || t.rods[i].mass <= 0f) continue; float pad = t.rods[i].pad, part = f.kg * Mathf.Max(pad * pad, 1e-3f), goes = t.Goes(i); if (part <= 0.05f || goes >= now || goes + 0.3f < was) continue; int n = part > 0.6f ? 3 : 1;
                for (int p = 0; p < n; p++) { float when = goes + 0.15f * p; if (when < was || when >= now) continue; float u = n == 1 ? 0.7f : 0.2f + 0.3f * p; Vector3 side = Vector3.zero; if (t.rods[i].radius > 0.04f) { side = Vector3.Cross(t.ShownAt(i, 1f) - t.ShownAt(i, 0f), Vector3.up).normalized * (WoodMath.Hash01(t.seed + 63u, (uint)i) < 0.5f ? 0.8f : -0.8f); } OnSnow?.Invoke(new WoodSnow { tree = f.tree, point = t.ShownAt(i, u) + side * (1.2f * t.rods[i].radius), speed = 0.5f * t.state[i].speed + side, kg = part / n, spread = Mathf.Max(0.7f * pad, 0.15f), wet = f.wet }); }
            }
        }
    }
    // Fire. How much snow lies on every rod, 0 .. 1 (4 kg/m2 and more). False: none, cover is as it was.
    public bool Covers(int tree, ref float[] cover)
    {
        var s = _stands[tree]; if (s.tip > 0f || s.tree != null && (s.tree.down || s.tree.fallen)) return false; float l = SnowOf(s); if (l < 0.05f) return false; var of = s.shape.Limbs.of; if (cover == null || cover.Length < of.Length) cover = new float[of.Length];
        for (int i = 0; i < of.Length; i++) cover[i] = Mathf.Clamp01(0.25f * l * (s.kept?[of[i]] ?? 1f)); return true;
    }
    // What a fire gives every rod, W/m2, for dt seconds. Snow lets go where it lies on the needles: once kFilm of it has melted at the hottest place of a limb, all of the limb's slides off as slush. near: seen, so the tree wakes for it.
    float[] _warm = Array.Empty<float>();
    public void Melt(int tree, float[] heat, float dt, bool near)
    {
        var s = _stands[tree]; float l = SnowOf(s); if (l < 0.05f) return; var h = s.shape; int n = h.Limbs.first.Length; if (_warm.Length < n) _warm = new float[n]; Array.Clear(_warm, 0, n);
        for (int i = 0; i < h.count; i++) { int k = h.Limbs.of[i]; if (heat[i] > _warm[k]) _warm[k] = heat[i]; }
        const float kMelts = 3.4e5f, kFilm = 0.2f;   // J/kg; kg/m2
        for (int k = 0; k < n; k++)
        {
            float q = _warm[k]; if (q < 300f) continue; Need(s); s.soft ??= new float[n]; float lies = l * s.kept[k]; if (lies < 0.02f) { s.kept[k] = s.soft[k] = 0f; continue; }
            float gone = q * dt / kMelts; s.soft[k] += gone; s.kept[k] = Mathf.Max(0f, s.kept[k] - gone / l); if (s.soft[k] < Mathf.Min(kFilm, 0.5f * lies)) continue;
            s.soft[k] = 0f; if (lies > 0.4f && near && (s.tree != null || Wake(tree) != null)) LetGo(tree, k, true); s.kept[k] = 0f;
        }
    }
    static void Need(Stand s) { if (s.kept != null) return; s.kept = new float[s.shape.Limbs.first.Length]; Array.Fill(s.kept, 1f); }

    // Every frame, for the trees that have rods.
    void Snows(float dt)
    {
        for (int i = _drops.Count - 1; i >= 0; i--) if (_drops[i].at <= _time) { var d = _drops[i]; _drops.RemoveAt(i); if (d.tree < _stands.Count && !_stands[d.tree].gone) LetGo(d.tree, d.limb, false, 0.55f, 0.2f); }     // what falls on it takes part of it along, and hardly goes on from there
        Falls(Mathf.Min(dt, 0.35f)); foreach (var t in trees)
        {
            var s = _stands[t.id]; var l = s.shape.Limbs; float load = SnowOf(s); int n = l.first.Length; if (load <= 0f && !t.laden) { s.snowWas = 0f; continue; }
            if (s.kept != null && load > s.snowWas) for (int k = 0; k < n; k++) s.kept[k] = Mathf.Min(1f, s.kept[k] + (load - s.snowWas) / load * (1f - s.kept[k]) + 1e-5f); s.snowWas = load;      // fresh snow lies on the bare limbs too
            if (load > 0.4f && t.awake > 0) Shaken(t, s, l, load, Mathf.Exp(-0.4f * dt));
            t.Hang(s.kept, load, s.laden.bends, dt); for (int i = 0; i < s.shape.count; i++) t.weighs[i] = t.hung[l.of[i]] > 0f ? Bears(s, i) * load * (s.kept?[l.of[i]] ?? 1f) : 0f;
            if (t.awake == 0 && evens && t.harmed) Even(s, dt); if (t.awake == 0 && !t.fallen && t.rods[0].free == 0 && t.rods[0].mass > 0f && !Far(s) && Awake() < settings.mostAwake) for (int i = 0; i < s.shape.count; i++) if (t.weighs[i] > 1f && t.rods[i].free == 0 && t.rods[i].mass > 0f && t.quiet[t.Root(i)] < 0f && t.BreakOf(i) == null && !(t.count == t.shape.count && t.start[t.shape.segmentOf[i]] > 0f)) { t.Rouse(i); break; }   /* what cannot break is no reason to wake */
        }
    }
    float[] _shook = Array.Empty<float>();
    // Which limbs lose theirs: whatever moves fast enough, dry and full ones sooner; what falls or lies, all.
    void Shaken(WoodTree t, Stand s, WoodLimbs l, float load, float calms)
    {
        int n = l.first.Length; if (_shook.Length < n) _shook = new float[n]; Array.Clear(_shook, 0, n); float high = 0.5f * s.shape.height * s.scale;
        for (int q = 0; q < t.awake; q++) { int i = t.order[q]; if (i >= s.shape.count) continue; float v = t.down || t.fallen || t.rods[t.Root(i)].free != 0 ? 1e3f : t.state[i].speed.magnitude + t.leaning[i].magnitude * high + (t.throwing[i].magnitude * 0.5f); int k = l.of[i]; if (v > _shook[k]) _shook[k] = v; }
        float stands = Mathf.Lerp(0.8f, 2.0f, snowGrip()) * (1.5f - 0.9f * Mathf.Clamp01(load / Mathf.Max(0.1f, s.laden.holds)));
        s.shook ??= new float[n]; for (int k = 0; k < n; k++)
        {   // what has stood a jolt stands the next one like it: only a harder one takes more
            float v = _shook[k] / (stands * Mathf.Lerp(0.6f, 1.6f, WoodMath.Hash01(s.seed + 21u, (uint)k))); s.shook[k] *= calms; if (v < 1f || v < 1.6f * s.shook[k]) continue; s.shook[k] = v; if ((s.kept?[k] ?? 1f) > 0.05f) LetGo(t.id, k, false, Mathf.Clamp(0.85f - 0.2f * v, 0f, 0.65f), v > 4f ? 1f : 0.3f);
        }
    }
    // True: all limbs carry the same.
    static bool Even(Stand s, float dt)
    {
        if (s.kept == null) return true; float mean = Kept(s), far = 0f; for (int k = 0; k < s.kept.Length; k++) { s.kept[k] = Mathf.MoveTowards(s.kept[k], mean, 0.3f * dt); far = Mathf.Max(far, Mathf.Abs(s.kept[k] - mean)); } return far < 0.02f;
    }
}
