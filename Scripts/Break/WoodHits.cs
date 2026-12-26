using System;
using System.Collections.Generic;
using UnityEngine;

// Where moving wood meets things that can break, and with how much. Plain sums, no Unity calls; BreakWood asks it once a frame, only while a tree moves near such a thing.
// A part of a thing is a few round bars ("bones") along its long side, with its openings left out. A WoodWorld takes the same bars as things that wood lies on (WoodWorld.things).
public sealed class WoodHits
{
    public struct Bone { public Vector3 a, b; public float r; public bool open; internal float shut; }       // open: the wood is going through here, until it has been out of it for a moment
    public sealed class Target { public object thing; public BreakPart part; public bool loose; public float mass; public Vector3 speed; public Bone[] bones = Array.Empty<Bone>(); public Vector3 lo, hi; internal int last = -1; internal float until; }
    // at, way: world, the way the wood goes; mass: what of the wood is in the blow; soft: N/m, how hard wood is at that place; through: it goes on.
    public struct Blow { public Target target; public int tree, rod; public Vector3 at, way; public float mass, speed, soft, radius; public bool through; public float left; }
    public readonly List<Blow> blows = new List<Blow>(); public bool Touching { get; private set; }

    const float kSlow = 1f, kShock = 0.03f;                // m/s: slower than this it only leans on it. s: how long a blow lasts, a branch passes on what it can bear for so long
    struct Body { public int group; public float mass; public Vector3 centre; } readonly List<Body> _bodies = new List<Body>(); struct Found { public Blow b; public int group; public Vector3 n; } readonly List<Found> _found = new List<Found>(); float _time;

    // The bones of the cells it still has, in the part's own axes.
    public static Bone[] Bones(BreakPart p, bool[] own)
    {
        var to = new List<Bone>(); Vector3 h = p.half; if (p is BreakBody || p.whole && p is BreakPlate q && q.Potted)
        {   // round things: along the longest side
            if (!(p is BreakBody)) { float R = p.half.x / Mathf.PI, H = Mathf.Sqrt(Mathf.Max(p.reach * p.reach - R * R, 0f)); to.Add(new Bone { a = new Vector3(0f, -Mathf.Max(H - R, 0f), 0f), b = new Vector3(0f, Mathf.Max(H - R, 0f), 0f), r = Mathf.Min(R, Mathf.Max(H, 0.03f)) }); return to.ToArray(); }
            int l = h.x >= h.y && h.x >= h.z ? 0 : h.y >= h.z ? 1 : 2; float r = 0.45f * (h.x + h.y + h.z - h[l]); var d = Vector3.zero; d[l] = Mathf.Max(h[l] - r, 0f); to.Add(new Bone { a = -d, b = d, r = r }); return to.ToArray();
        }
        bool tall = h.y > h.x; float len = tall ? h.y : h.x, wide = tall ? h.x : h.y, thick = Mathf.Max(h.z, 0.02f), rad = Mathf.Min(thick, Mathf.Max(wide, 0.02f)); int rows = Mathf.Max(1, Mathf.CeilToInt(2f * wide / Mathf.Max(1.7f * rad, 0.12f))), steps = Mathf.Max(2, Mathf.CeilToInt(2f * len / 0.1f)); if (wide < 1.3f * rad) rows = 1;
        for (int j = 0; j < rows; j++)
        {
            float w = rows == 1 ? 0f : Mathf.Lerp(-wide + rad, wide - rad, rows == 1 ? 0.5f : j / (rows - 1f)); int from = -1; for (int i = 0; i <= steps; i++)
            {
                bool there = false; if (i < steps) { float s = -len + (i + 0.5f) * 2f * len / steps; int c = p.CellAt(tall ? new Vector3(w, s, 0f) : new Vector3(s, w, 0f)); there = c >= 0 && c < own.Length && own[c]; } if (there) { if (from < 0) from = i; continue; } if (from < 0) continue;
                float a = -len + from * 2f * len / steps, b = -len + i * 2f * len / steps, cut = Mathf.Min(rad, 0.5f * (b - a)); a += cut; b -= cut; to.Add(new Bone { a = tall ? new Vector3(w, a, 0f) : new Vector3(a, w, 0f), b = tall ? new Vector3(w, b, 0f) : new Vector3(b, w, 0f), r = rad }); from = -1;
            }
        }
        return to.ToArray();
    }
    // The bones of a part that stands or lies at `at`, turned by `turn`: into the target, with its box.
    public static void Place(Target t, Bone[] own, Vector3 at, Quaternion turn)
    {
        if (t.bones.Length != own.Length) t.bones = new Bone[own.Length]; Vector3 lo = Vector3.one * 1e9f, hi = -lo; for (int i = 0; i < own.Length; i++) { var o = own[i]; ref var w = ref t.bones[i]; w.a = at + turn * o.a; w.b = at + turn * o.b; w.r = o.r; var e = Vector3.one * o.r; lo = Vector3.Min(lo, Vector3.Min(w.a, w.b) - e); hi = Vector3.Max(hi, Vector3.Max(w.a, w.b) + e); } t.lo = lo; t.hi = hi;
    }
    // Does this wood touch it, and where?
    public static bool On(Target t, Vector3 a, Vector3 b, float r, out Vector3 at) { at = default; foreach (var o in t.bones) if (!o.open && Apart(a, b, o.a, o.b, out _, out float v) < (r + o.r) * (r + o.r)) { at = Vector3.Lerp(o.a, o.b, v); return true; } return false; }
    // The box round all of a tree's moving wood.
    public static bool Box(WoodTree t, out Vector3 lo, out Vector3 hi) { lo = Vector3.one * 1e9f; hi = -lo; for (int k = 0; k < t.awake; k++) { int i = t.order[k]; if (t.rods[i].mass <= 0f) continue; Vector3 a = t.PointAt(i, 0f), b = t.PointAt(i, 1f); lo = Vector3.Min(lo, Vector3.Min(a, b)); hi = Vector3.Max(hi, Vector3.Max(a, b)); } return hi.x >= lo.x; }
    // Is any moving wood near this box?
    public static bool Near(WoodTree t, Vector3 lo, Vector3 hi) { if (t.awake == 0) return false; for (int k = 0; k < t.awake; k++) { int i = t.order[k]; if (t.rods[i].mass <= 0f) continue; Vector3 a = t.PointAt(i, 0f), b = t.PointAt(i, 1f); if (Mathf.Min(a.x, b.x) < hi.x && Mathf.Max(a.x, b.x) > lo.x && Mathf.Min(a.y, b.y) < hi.y && Mathf.Max(a.y, b.y) > lo.y && Mathf.Min(a.z, b.z) < hi.z && Mathf.Max(a.z, b.z) > lo.z) return true; } return false; }

    // What happens within the next frame. Wood that goes through is slowed here; blows says what to tell the things.
    public void Step(IReadOnlyList<WoodTree> trees, List<Target> targets, float dt)
    {
        blows.Clear(); Touching = false; _time += dt; if (targets.Count == 0 || !(dt > 0f)) return; for (int i = 0; i < targets.Count; i++) { var g = targets[i]; g.last = -1; }
        for (int n = 0; n < trees.Count; n++) if (trees[n].awake > 0) One(trees[n], targets, dt);
        foreach (var g in targets) for (int k = 0; k < g.bones.Length; k++) if (g.bones[k].open) { if (_in.Contains((g, k))) g.bones[k].shut = _time + 0.25f; else if (_time > g.bones[k].shut) g.bones[k].open = false; } _in.Clear();
    }
    readonly HashSet<(Target, int)> _in = new HashSet<(Target, int)>();

    void One(WoodTree t, List<Target> targets, float dt)
    {
        _found.Clear(); _bodies.Clear(); for (int k = 0; k < t.awake; k++)
        {
            int i = t.order[k]; ref var rod = ref t.rods[i]; ref var s = ref t.state[i]; if (rod.mass <= 0f || rod.radius < 0.01f) continue; Vector3 a = t.PointAt(i, 0f), b = t.PointAt(i, 1f), com = t.foot + s.at + s.turn * rod.com; float fast = s.speed.magnitude + s.spin.magnitude * rod.end.magnitude, pad = rod.radius + 0.05f + 1.5f * fast * dt; Vector3 lo = Vector3.Min(a, b) - Vector3.one * pad, hi = Vector3.Max(a, b) + Vector3.one * pad;
            for (int j = 0; j < targets.Count; j++)
            {
                var g = targets[j]; if (lo.x > g.hi.x || hi.x < g.lo.x || lo.y > g.hi.y || hi.y < g.lo.y || lo.z > g.hi.z || hi.z < g.lo.z) continue;
                for (int c = 0; c < g.bones.Length; c++)
                {
                    ref var o = ref g.bones[c]; float d2 = Apart(a, b, o.a, o.b, out float u, out float v); float r = Mathf.Lerp(rod.radius, rod.tipRadius, u), dist = Mathf.Sqrt(d2), gap = dist - r - o.r; if (gap < 0.03f) { Touching = true; if (gap < 0f) _in.Add((g, c)); } if (o.open) continue;
                    Vector3 p = Vector3.Lerp(a, b, u), q = Vector3.Lerp(o.a, o.b, v), vel = s.speed + Vector3.Cross(s.spin, p - com) - g.speed; Vector3 nrm = dist > 1e-3f ? (p - q) / dist : -vel.normalized; float vn = -Vector3.Dot(vel, nrm); if (vn < kSlow || gap > 1.3f * vn * dt + 0.01f) continue;
                    _found.Add(new Found { group = s.group, n = nrm, b = new Blow { target = g, tree = t.id, rod = i, at = q + nrm * o.r, way = -nrm, speed = vn, radius = r, soft = 4e7f * r } });
                }
            }
        }
        if (_found.Count == 0) return;
        // of each piece of wood on each part only the hardest place; what is in it is shared by the parts it meets at once
        _found.Sort((x, y) => x.group != y.group ? x.group.CompareTo(y.group) : Weigh(t, y).CompareTo(Weigh(t, x))); for (int f = 0; f < _found.Count;)
        {
            int e = f, group = _found[f].group, parts = 0; while (e < _found.Count && _found[e].group == group) { var g = _found[e].b.target; if (g.last != group * 1000 + t.id % 1000) { g.last = group * 1000 + t.id % 1000; parts++; } else { var z = _found[e]; z.b.target = null; _found[e] = z; } e++; }
            for (int x = f; x < e; x++) if (_found[x].b.target != null) Meet(t, _found[x], parts, dt); f = e;
        }
    }
    static float Weigh(WoodTree t, in Found f) => t.rods[f.b.rod].mass * f.b.speed * f.b.speed;

    void Meet(WoodTree t, in Found f, int share, float dt)
    {
        var b = f.b; var g = b.target; b.mass = Behind(t, b.rod, f.group, b.at, f.n, b.speed) / share; float E = 0.5f * b.mass * b.speed * b.speed, need, m2, hole;
        if (g.part.whole && g.part is BreakPlate) { need = g.part.needs * BreakGraph.Strength; b.through = E > need; m2 = 0.2f * g.mass; hole = 99f; }
        else if (g.loose) { need = 0f; b.through = g.mass < 0.5f * b.mass; m2 = g.mass; hole = 99f; }
        else { hole = BreakGraph.Through(g.part, b.mass, b.speed, b.soft, out need, out m2); b.through = hole > 0f; }
        if (!b.through) { if (_time < g.until) return; g.until = _time + 0.12f; blows.Add(b); return; }
        // it goes on with what the cracks and the pieces that it pushes along leave it
        float v1 = b.speed * b.mass / (b.mass + m2), left = v1 * v1 - 2f * need / b.mass; b.left = left > 0f ? Mathf.Sqrt(left) : 0f; t.Push(b.rod, b.at, f.n * (b.mass * (b.speed - b.left))); t.calm = 0f; blows.Add(b);
        float wide = hole + b.radius + 0.12f; for (int c = 0; c < g.bones.Length; c++) { ref var o = ref g.bones[c]; if (Apart(o.a, o.b, b.at, b.at, out _, out _) < wide * wide) { o.open = true; _in.Add((g, c)); } }
    }
    // kg of the wood that count at this place: the whole stiff piece about its middle, but through a thin branch no more than it bears.
    float Behind(WoodTree t, int rod, int group, Vector3 at, Vector3 n, float speed)
    {
        Body b = default; bool had = false; foreach (var o in _bodies) if (o.group == group) { b = o; had = true; } if (!had) { b.group = group; for (int i = 0; i < t.count; i++) if (t.state[i].group == group && t.rods[i].mass > 0f) { float m = t.rods[i].mass; b.mass += m; b.centre += m * (t.foot + t.state[i].at + t.state[i].turn * t.rods[i].com); } if (b.mass > 0f) b.centre /= b.mass; _bodies.Add(b); }
        ref var r = ref t.rods[rod]; if (b.mass <= 0f) return r.mass; Vector3 arm = Vector3.Cross(at - b.centre, n); float lever = arm.magnitude, I = 0f; if (lever > 1e-3f) { Vector3 ax = arm / lever; for (int i = 0; i < t.count; i++) if (t.state[i].group == group && t.rods[i].mass > 0f) { Vector3 d = t.foot + t.state[i].at + t.state[i].turn * t.rods[i].com - b.centre; I += t.rods[i].mass * (Vector3.Cross(d, ax).sqrMagnitude + 0.08f * t.rods[i].end.sqrMagnitude); } }
        float stiff = 1f / (1f / b.mass + (I > 0f ? lever * lever / I : 0f)), bears = 0.785f * r.radius * r.radius * r.radius * Mathf.Clamp(t.strength[rod], 1e7f, 8e7f) / Mathf.Max(r.end.magnitude, 0.3f); return Mathf.Min(stiff, r.mass + bears * kShock / Mathf.Max(speed, 0.5f));
    }

    // Distance squared of two lines a-b and c-d, and where along them.
    static float Apart(Vector3 a, Vector3 b, Vector3 c, Vector3 d, out float s, out float t)
    {
        Vector3 u = b - a, v = d - c, w = a - c; float A = u.sqrMagnitude, E = v.sqrMagnitude, F = Vector3.Dot(v, w); if (A < 1e-9f && E < 1e-9f) { s = t = 0f; return w.sqrMagnitude; }
        if (A < 1e-9f) { s = 0f; t = Mathf.Clamp01(F / E); } else { float C = Vector3.Dot(u, w); if (E < 1e-9f) { t = 0f; s = Mathf.Clamp01(-C / A); } else { float B = Vector3.Dot(u, v), D = A * E - B * B; s = D > 1e-9f ? Mathf.Clamp01((B * F - C * E) / D) : 0.5f; t = (B * s + F) / E; if (t < 0f) { t = 0f; s = Mathf.Clamp01(-C / A); } else if (t > 1f) { t = 1f; s = Mathf.Clamp01((B - C) / A); } } }
        return (a + u * s - c - v * t).sqrMagnitude;
    }
}
