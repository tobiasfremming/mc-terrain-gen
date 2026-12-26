using System;
using System.Collections.Generic;
using UnityEngine;

public enum BreakLoadKind { Blow, Landing, Blast, Wind, Weaken }

// One thing that happens to it, in the building's axes.
public struct BreakLoad
{
    public BreakLoadKind kind; public Vector3 at, way;      // way: unit, where the blow goes
    public float mass, speed;                               // blow: kg behind it, m/s
    public float push;                                      // landing: N s
    public float given;                                     // blow on a pane or pot: N s its pieces take with them, if not all of mass x speed
    public float energy;                                    // blast: J. wind: N a square metre, along way. weaken: the share of the strength that goes (fire, rot, water)
    public float reach;                                     // weaken: m round `at`. blast: how slow it is, 0 dynamite .. 1 powder (ExplosionHit.heave)
    public float soft;                                      // blow: N/m, how much the thing that strikes gives; 0: hard
    public float sharp;                                     // 1 blunt .. 4 an axe's edge: the same blow on a smaller spot
    public float Joules => kind == BreakLoadKind.Blow ? 0.5f * mass * speed * speed : energy;
}
public struct BreakRest { public Vector3 at; public float mass; }       // something that lies on it

// What came loose: one rigid body.
public sealed class BreakChunk
{
    public readonly List<(BreakPart part, bool[] own)> bits = new List<(BreakPart, bool[])>();
    public Vector3 centre, velocity, spin; public float mass; public BreakGraph graph;
}
public sealed class BreakResult
{
    public readonly List<BreakChunk> chunks = new List<BreakChunk>(); public readonly List<int> changed = new List<int>(); public readonly List<(Vector3 at, float size, BreakPart part)> grit = new List<(Vector3, float, BreakPart)>();
    public readonly List<(BreakPart old, BreakPart now)> swapped = new List<(BreakPart, BreakPart)>();      // cut finer round a blow
    public struct Mark { public BreakPart part; public Vector3 at, way; public float size; public Vector4 crack; public bool early; } public readonly List<Mark> marks = new List<Mark>();       // where it was struck, in the part's axes; crack: a long one through it, xyz across it, w how far it has run
    public int rounds, solves, iterations, factors, broken; public float worst, first, ms; public bool all, more;   // more: call Follow, the rest is still to be worked out. worst: greatest load over strength at the end; first: under the first blow; all: nothing is left of a loose thing
}

// Cells and what holds them: parts that touch are joined by themselves. Asleep it costs nothing. Run answers one event; everything here may happen on a worker thread.
public sealed class BreakGraph
{
    public readonly List<BreakPart> parts = new List<BreakPart>(); public bool anchored;
    public int count; public int[] part, cell; public Vector3[] mid; public float[] mass; public byte[] off; int[][] _node;       // a cell's number here, -1: not in this thing
    public float[] hurt;                                    // of whole parts: the share of the needed energy they have had
    public BreakLink[] links = Array.Empty<BreakLink>(); public int linkCount;
    // kind 0 inside a part, 1 joint, 2 hinge, 3 ground; left: the strength that blows have left, 0 .. 1; pull, shear: Pa, joints and ground; along: 1 the crack crosses the grain; loose: it rocks and slips, but still carries what lies on it; cut: taken away by hand, never lies down again
    public struct Hold { public float area, iu, iv, cu, cv, left, pull, shear, along; public byte kind; public bool loose, lies, cut; public int face, pa, pb; }
    public Hold[] holds = Array.Empty<Hold>(); public float[] ratio; bool[] _open;
    public static float Strength = 1f;                      // the lab's slider over everything
    public static Vector3 Gravity = new Vector3(0f, -9.81f, 0f);

    BreakFactor _f; bool _stale = true; double[] _weight, _hit, _uw, _u1, _room; float _soft; int _lastIt; Vector3[] _momentum; BreakResult _r; readonly List<BreakRest> _rests = new List<BreakRest>();

    // ---- putting together --------------------------------------------------------------------------------------------------------

    // ground: height at x, z, in the building's axes; null: nothing holds it (a loose thing).
    public static BreakGraph Build(IEnumerable<BreakPart> list, Func<float, float, float> ground)
    {
        var g = new BreakGraph { anchored = ground != null }; g.parts.AddRange(list); foreach (var p in g.parts) g.count += p.count; g.Room(g.count); int k = 0;
        for (int i = 0; i < g.parts.Count; i++) { var p = g.parts[i]; g._node[i] = new int[p.count]; for (int c = 0; c < p.count; c++, k++) { g._node[i][c] = k; g.part[k] = i; g.cell[k] = c; g.mid[k] = p.mid[c]; g.mass[k] = p.mass[c]; } }
        var l = new List<BreakLink>(); var h = new List<Hold>(); for (int i = 0; i < g.parts.Count; i++) for (int f = 0; f < g.parts[i].faces.Count; f++) { var w = g.parts[i].faces[f]; g.Add(l, h, w, g._node[i][w.a], g._node[i][w.b], new Hold { kind = 0, face = f, pa = i, pb = i }); }
        if (g.parts.Count > 1 || ground != null)
        {
            var skins = new List<BreakPart.Skin>[g.parts.Count]; for (int i = 0; i < skins.Length; i++) { var s = g.parts[i].half; skins[i] = new List<BreakPart.Skin>(); g.parts[i].Surface(Mathf.Clamp(Mathf.Min(s.x, Mathf.Min(s.y, s.z)) * 0.7f, 0.02f, 0.07f), skins[i]); }
            for (int i = 0; i < skins.Length; i++) for (int j = i + 1; j < skins.Length; j++) g.Touch(i, j, skins, l, h); if (ground != null) for (int i = 0; i < skins.Length; i++) g.Stand(i, skins[i], ground, l, h);
        }
        g.links = l.ToArray(); g.holds = h.ToArray(); g.linkCount = l.Count; g.ratio = new float[l.Count]; g._open = new bool[l.Count]; g.Stiffen(); return g;
    }
    void Room(int n) { part = new int[n]; cell = new int[n]; mid = new Vector3[n]; mass = new float[n]; off = new byte[n]; _node = new int[parts.Count][]; hurt = new float[parts.Count]; _momentum = new Vector3[n]; }

    void Add(List<BreakLink> l, List<Hold> h, in BreakFace w, int a, int b, Hold o)
    {
        o.area = w.area; o.iu = w.iu; o.iv = w.iv; o.cu = w.cu; o.cv = w.cv; o.left = 1f; o.along = 1f; if (parts[o.pa].stuff.Grain && o.kind == 0) { float c = Vector3.Dot(w.n, parts[o.pa].turn * Vector3.right); o.along = c * c; }
        h.Add(o); l.Add(new BreakLink { a = a, b = b, at = w.at, n = w.n, u = w.u, v = w.v, ra = w.at - mid[a], rb = b >= 0 ? w.at - mid[b] : default });
    }
    // Which cells of two parts touch: points of one part's outside that are in the other.
    void Touch(int i, int j, List<BreakPart.Skin>[] skins, List<BreakLink> l, List<Hold> h)
    {
        BreakPart p = parts[i], q = parts[j]; if ((p.at - q.at).magnitude > p.reach + q.reach + 0.03f) return; var one = Meet(p, q, skins[i], 1f); var two = Meet(q, p, skins[j], -1f); float A = 0f, B = 0f; foreach (var s in one.Values) A += s.area; foreach (var s in two.Values) B += s.area; if (A + B < 1e-5f) return; bool swap = B > A;
        BreakMaterial.Joint(p.stuff, q.stuff, out float pull, out float shear, out bool hinge); if (p.laid || q.laid) { hinge = true; pull = 0.01f; } float firm = 1e6f * Mathf.Min(p.durable, q.durable);
        foreach (var kv in swap ? two : one) { int c = (int)(kv.Key >> 32), d = (int)(uint)kv.Key; var s = kv.Value; if (s.area < 2e-5f) continue; if (swap) { int t = c; c = d; d = t; } int a = _node[i][c], b = _node[j][d]; Add(l, h, s.Face(mid[b] - mid[a]), a, b, new Hold { kind = hinge ? (byte)2 : (byte)1, face = -1, pa = i, pb = j, pull = pull * firm, shear = shear * firm }); }
    }
    sealed class Patch
    {
        public float area; public Vector3 sum, n; readonly List<(Vector3 p, float a)> _all = new List<(Vector3, float)>(); public void Put(Vector3 p, Vector3 way, float a) { area += a; sum += p * a; n += way * a; _all.Add((p, a)); }
        public BreakFace Face(Vector3 between)
        {
            Vector3 c = sum / area, w = n.magnitude > 0.3f * area ? n.normalized : between.normalized, u = Vector3.Cross(w, Mathf.Abs(w.x) < 0.8f ? Vector3.right : Vector3.up).normalized, v = Vector3.Cross(w, u); float su = 0f, sv = 0f;
            foreach (var (p, a) in _all) { float x = Vector3.Dot(p - c, u), y = Vector3.Dot(p - c, v); su += a * y * y + a * a / 12f; sv += a * x * x + a * a / 12f; } return new BreakFace { at = c, n = w, u = u, v = v, area = area, iu = su, iv = sv, cu = Mathf.Sqrt(3f * su / area), cv = Mathf.Sqrt(3f * sv / area) };
        }
    }
    static Dictionary<long, Patch> Meet(BreakPart p, BreakPart q, List<BreakPart.Skin> skin, float sign)
    {
        var to = new Dictionary<long, Patch>(); float far = (q.reach + 0.03f) * (q.reach + 0.03f);
        foreach (var s in skin) { Vector3 w = p.Out(s.p), n = p.turn * s.n; if ((w - q.at).sqrMagnitude > far) continue; int d = q.CellAt(q.In(w + n * 0.015f)); if (d < 0) continue; long key = (long)s.cell << 32 | (uint)d; if (!to.TryGetValue(key, out var o)) to[key] = o = new Patch(); o.Put(w, n * sign, s.area); } return to;
    }
    void Stand(int i, List<BreakPart.Skin> skin, Func<float, float, float> ground, List<BreakLink> l, List<Hold> h)
    {
        var p = parts[i]; var to = new Dictionary<int, Patch>(); foreach (var s in skin) { Vector3 w = p.Out(s.p), n = p.turn * s.n; if (w.y > ground(w.x, w.z) + 0.02f) continue; if (!to.TryGetValue(s.cell, out var o)) to[s.cell] = o = new Patch(); o.Put(w, n.y < -0.5f ? n : Vector3.down, s.area); }
        foreach (var kv in to) { float hold = !p.stuff.Grain ? 0.1e6f : Mathf.Abs((p.turn * Vector3.right).y) > 0.7f ? 0.6e6f : 0.03e6f; Add(l, h, kv.Value.Face(Vector3.down), _node[i][kv.Key], -1, new Hold { kind = 3, face = -1, pa = i, pb = i, pull = hold, shear = 3f * hold }); }      // a post stands a little in the ground
    }

    // Springs from the materials' stiffness. Again after a material changed.
    public void Stiffen()
    {
        float top = 0f; for (int k = 0; k < linkCount; k++)
        {
            ref var l = ref links[k]; ref var h = ref holds[k]; BreakStuff a = parts[h.pa].stuff, b = parts[h.pb].stuff; float E = 1e9f * Mathf.Min(a.stiff, b.stiff), d, slide = 0.4f; if (h.kind == 0) { E *= Mathf.Lerp(a.across, 1f, h.along); d = Mathf.Max(Mathf.Abs(Vector3.Dot(mid[l.b] - mid[l.a], l.n)), 0.02f); if (a.Grain) slide = 0.08f; }
            else if (h.kind == 3) { E = Mathf.Min(E, 2e9f); d = 0.2f; } else { E *= a.Grain || b.Grain ? 0.3f : 1f; d = Mathf.Clamp(Mathf.Abs(Vector3.Dot(mid[l.b] - mid[l.a], l.n)), 0.05f, 0.5f); }
            float s = E / d, turn = h.kind == 2 || h.loose ? 0.02f : 1f; l.pull = s * h.area; l.slide = (h.loose ? 0.02f : 1f) * slide * l.pull; l.bendU = turn * s * h.iu; l.bendV = turn * s * h.iv; l.twist = turn * slide * s * (h.iu + h.iv); top = Mathf.Max(top, l.pull);
        }
        _soft = anchored ? 0f : 1e-6f * Mathf.Max(top, 1f); _stale = true; _uw = null;
    }

    // ---- the factor ------------------------------------------------------------------------------------------------------------------

    static int Bits(ulong v) { v -= v >> 1 & 0x5555555555555555UL; v = (v & 0x3333333333333333UL) + (v >> 2 & 0x3333333333333333UL); v = v + (v >> 4) & 0x0F0F0F0F0F0F0F0FUL; return (int)(v * 0x0101010101010101UL >> 56); }
    // Which cell goes first: always the one with the fewest neighbours, so that the factor stays small.
    void Order()
    {
        int n = count, w = (n + 63) / 64; var near = new ulong[n][]; for (int i = 0; i < n; i++) near[i] = new ulong[w]; for (int k = 0; k < linkCount; k++) { int a = links[k].a, b = links[k].b; if (b < 0) continue; near[a][b >> 6] |= 1UL << (b & 63); near[b][a >> 6] |= 1UL << (a & 63); }
        var f = _f = new BreakFactor { n = n, order = new int[n], place = new int[n], start = new int[n + 1] }; var rows = new int[n][]; var deg = new int[n]; for (int i = 0; i < n; i++) foreach (ulong u in near[i]) deg[i] += Bits(u); var done = new bool[n];
        for (int k = 0; k < n; k++)
        {
            int best = -1; for (int i = 0; i < n; i++) if (!done[i] && (best < 0 || deg[i] < deg[best])) best = i; done[best] = true; f.order[k] = best; f.place[best] = k; var row = near[best]; var l = new List<int>(); for (int i = 0; i < w; i++) for (ulong u = row[i]; u != 0; u &= u - 1) l.Add(i * 64 + Bits((u & (~u + 1)) - 1)); rows[k] = l.ToArray();
            foreach (int i in l) { var o = near[i]; int d = 0; for (int x = 0; x < w; x++) o[x] |= row[x]; o[i >> 6] &= ~(1UL << (i & 63)); o[best >> 6] &= ~(1UL << (best & 63)); for (int x = 0; x < w; x++) d += Bits(o[x]); deg[i] = d; }
        }
        var all = new List<int>(); for (int k = 0; k < n; k++) { f.start[k] = all.Count; all.Add(k); var r = rows[k]; for (int i = 0; i < r.Length; i++) r[i] = f.place[r[i]]; Array.Sort(r); all.AddRange(r); } f.start[n] = all.Count; f.row = all.ToArray(); f.val = new double[36 * all.Count]; f.aa = new int[linkCount]; f.bb = new int[linkCount]; f.ab = new int[linkCount];
        for (int k = 0; k < linkCount; k++) { int a = f.place[links[k].a]; f.aa[k] = f.start[a]; if (links[k].b < 0) continue; int b = f.place[links[k].b]; f.bb[k] = f.start[b]; int lo = Mathf.Min(a, b), hi = Mathf.Max(a, b), at = Array.BinarySearch(f.row, f.start[lo] + 1, f.start[lo + 1] - f.start[lo] - 1, hi); f.ab[k] = a > b ? at : ~at; }
    }
    public int Blocks => _f != null ? _f.row.Length : 0;
    bool Ready()
    {
        if (_f == null) { Order(); _stale = true; } int N = 6 * count; if (_room == null) { _room = new double[5 * N]; _hit = new double[N]; _u1 = new double[N]; _weight = new double[N]; } if (!_stale) return true;
        if (!BreakFast.Factor(_f, links, linkCount, _soft)) return false; _stale = false; _lastIt = 0; if (_r != null) _r.factors++; return true;
    }
    public void Prepare() { Renew(); if (!Ready() || !anchored) return; _rests.Clear(); Weigh(null); _uw = new double[6 * count]; Solve(_weight, _uw); Sink(); }
    // A new building sinks into its joints: wood on stone slips a little and lifts here and there. Nothing inside a part may go.
    void Sink() { int round = 0; for (; round < 12; round++) { float most = 0f; Look(_uw, null, 0); for (int k = 0; k < linkCount; k++) if (holds[k].kind >= 2) most = Mathf.Max(most, ratio[k]); else ratio[k] = Mathf.Min(ratio[k], 0.99f); if (most <= 1f) break; double much = 1e30; Crack(0.6f, new BreakResult(), ref much); Solve(_weight, _uw); } if (round > 0) _stale = true; }
    void Solve(double[] b, double[] x) { if (_lastIt > 16) { _stale = true; Ready(); } _lastIt = BreakFast.Solve(_f, links, linkCount, off, b, x, _room, _soft, 0.003, 220); if (_r != null) { _r.solves++; _r.iterations += _lastIt; } }

    void Put(double[] f, int i, Vector3 at, Vector3 q) { Vector3 t = Vector3.Cross(at - mid[i], q); int k = 6 * i; f[k] += q.x; f[k + 1] += q.y; f[k + 2] += q.z; f[k + 3] += t.x; f[k + 4] += t.y; f[k + 5] += t.z; }
    void Weigh(IReadOnlyList<BreakRest> rests) { Array.Clear(_weight, 0, _weight.Length); for (int i = 0; i < count; i++) if (off[i] == 0) { Put(_weight, i, mid[i], Gravity * mass[i]); if (_wind != default) { var p = parts[part[i]]; float t = 2f * p.half.z, side = p is BreakPlate ? p.vol[cell[i]] / t : Mathf.Pow(p.vol[cell[i]], 2f / 3f), face = p is BreakPlate ? Mathf.Abs(Vector3.Dot(_wind.normalized, p.turn * Vector3.forward)) : 1f; Put(_weight, i, mid[i], _wind * (side * face)); } } if (rests != null) foreach (var r in rests) { int i = At(r.at); if (i >= 0) Put(_weight, i, r.at, Gravity * r.mass); } }

    // The cell at a place, else the nearest one that is left.
    public int At(Vector3 p)
    {
        for (int i = 0; i < parts.Count; i++) { var q = parts[i]; if ((p - q.at).sqrMagnitude > (q.reach + 0.05f) * (q.reach + 0.05f)) continue; int c = q.CellAt(q.In(p)); if (c >= 0 && _node[i][c] >= 0 && off[_node[i][c]] == 0) return _node[i][c]; }
        int best = -1; float d = float.MaxValue; for (int i = 0; i < count; i++) { if (off[i] != 0) continue; float e = (mid[i] - p).sqrMagnitude; if (e < d) { d = e; best = i; } } return best;
    }

    // ---- how near to breaking ----------------------------------------------------------------------------------------------------------

    static Vector3 V(double[] x, int k, double[] y, double s) => y == null ? new Vector3((float)x[k], (float)x[k + 1], (float)x[k + 2]) : new Vector3((float)(x[k] + s * y[k]), (float)(x[k + 1] + s * y[k + 1]), (float)(x[k + 2] + s * y[k + 2]));
    float Ratio(int k, double[] x, double[] y, double s)
    {
        ref var l = ref links[k]; ref var h = ref holds[k]; Vector3 ta = V(x, 6 * l.a + 3, y, s), d = -V(x, 6 * l.a, y, s) - Vector3.Cross(ta, l.ra), w = -ta; if (l.b >= 0) { Vector3 tb = V(x, 6 * l.b + 3, y, s); d += V(x, 6 * l.b, y, s) + Vector3.Cross(tb, l.rb); w += tb; }
        float A = h.area, dn = Vector3.Dot(d, l.n), N = l.pull * dn / A, S = l.slide * (d - l.n * dn).magnitude / A, mu = Mathf.Abs(l.bendU * Vector3.Dot(w, l.u)), mv = Mathf.Abs(l.bendV * Vector3.Dot(w, l.v)), hold = Mathf.Max(h.left * Strength, 1e-3f), squeeze = Mathf.Max(0f, -N);
        if (h.kind == 2) { _open[k] = N > 0f; return Mathf.Max(N / (h.pull * hold), S / (h.shear * hold + 0.6f * squeeze)); }
        // on the ground it may stand on its edge before it tips
        if (h.kind == 3) return Mathf.Max(Mathf.Max(N / (h.pull * hold), S / (h.shear * hold + 0.7f * squeeze)), mu / (0.9f * squeeze * A * h.cu + h.pull * hold * h.iu / h.cu) + mv / (0.9f * squeeze * A * h.cv + h.pull * hold * h.iv / h.cv));
        float pull, press, shear; if (h.kind == 0) { var p = parts[h.pa]; float f = 1e6f * p.durable; pull = p.stuff.pull * f * Mathf.Lerp(p.stuff.across, 1f, h.along); press = p.stuff.press * f * Mathf.Lerp(Mathf.Max(p.stuff.across, 0.2f), 1f, h.along); shear = p.stuff.shear * f; } else { pull = h.pull; shear = h.shear; press = 30f * pull; _open[k] = N > 0f; }
        float bend = mu * h.cu / h.iu + mv * h.cv / h.iv, turn = Mathf.Abs(l.twist * Vector3.Dot(w, l.n)) * Mathf.Max(h.cu, h.cv) / (h.iu + h.iv); return Mathf.Max(Mathf.Max((N + bend) / (pull * hold), (bend - N) / (press * hold)), (S + turn) / (shear * hold + 0.5f * squeeze));
    }
    float Look(double[] x, double[] y, double s) { float most = 0f; for (int k = 0; k < linkCount; k++) most = Mathf.Max(most, ratio[k] = links[k].gone != 0 ? 0f : Ratio(k, x, y, s)); return most; }
    // For the display: 0 .. 1 for each cell of a part.
    public float[] Loads(int p) { var o = new float[parts[p].count]; for (int k = 0; k < linkCount; k++) { if (links[k].gone != 0) continue; Mark(links[k].a, ratio[k]); if (links[k].b >= 0) Mark(links[k].b, ratio[k]); } return o; void Mark(int i, float r) { if (part[i] == p) o[cell[i]] = Mathf.Max(o[cell[i]], r); } }
    public float[] Worn(int p) { var o = new float[parts[p].faces.Count]; bool any = false; for (int k = 0; k < linkCount; k++) if (holds[k].kind == 0 && holds[k].pa == p) { o[holds[k].face] = links[k].gone != 0 ? 1f : holds[k].left < 0.85f ? 0.85f * (1f - holds[k].left) : 0f; any |= o[holds[k].face] > 0f; } return any ? o : null; }
    public bool[] Own(int p) { var o = new bool[parts[p].count]; for (int c = 0; c < o.Length && c < _node[p].Length; c++) { int i = _node[p][c]; o[c] = i >= 0 && off[i] == 0; } return o; }

    // ---- an event ------------------------------------------------------------------------------------------------------------------------

    // All of it at once (tests, or where time does not matter).
    public BreakResult Run(IReadOnlyList<BreakLoad> loads, IReadOnlyList<BreakRest> rests, Vector3 velocity = default, Vector3 spin = default)
    {
        var r = Quick(loads, rests); while (r.more && !r.all) Add(r, Follow(rests)); foreach (var c in r.chunks) { c.velocity += velocity + Vector3.Cross(spin, c.centre - Centre()); c.spin += spin; } return r;
    }
    static void Add(BreakResult r, BreakResult o)
    {
        r.chunks.AddRange(o.chunks); foreach (int p in o.changed) if (!r.changed.Contains(p)) r.changed.Add(p); r.grit.AddRange(o.grit); r.marks.AddRange(o.marks); r.swapped.AddRange(o.swapped); r.rounds += o.rounds; r.solves += o.solves; r.iterations += o.iterations; r.factors += o.factors; r.broken += o.broken; r.worst = o.worst; if (r.first == 0f) r.first = o.first; r.ms += o.ms; r.all |= o.all; r.more = o.more;
    }
    // What a blow does where it lands: no equations. The rest is done by Follow, a step at a time, for as long as `more` says so: a building comes down piece after piece.
    public BreakResult Quick(IReadOnlyList<BreakLoad> loads, IReadOnlyList<BreakRest> rests)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); var r = Begin(rests); Array.Clear(_momentum, 0, count); _wind = default; if (loads != null) foreach (var l in loads) if (l.kind == BreakLoadKind.Wind) _wind += l.way * l.energy;
        if (loads != null) foreach (var l in loads) if (l.kind == BreakLoadKind.Weaken) Weaken(l, r); else if (l.kind != BreakLoadKind.Wind && (anchored || r.chunks.Count == 0)) Blow(l, r); _settle = anchored; _hop = true; return Rest(r, t0);
    }
    public BreakResult Follow(IReadOnlyList<BreakRest> rests)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); var r = Begin(rests); if (!Ready()) { _todo.Clear(); _settle = false; return End(r, t0); }
        if (_todo.Count > 0) { var b = _todo[0]; _todo.RemoveAt(0); if (anchored) { Weigh(_rests); Solve(_weight, _uw); } Answer(b, r); } else if (_settle) { Array.Clear(_momentum, 0, count); _settle = Settle(r); } return Rest(r, t0);
    }
    BreakResult Rest(BreakResult r, long t0) { if (!anchored && r.chunks.Count > 0) { var of = new int[count]; int n = Groups(of); for (int g = 0; g < n; g++) Loosen(of, g, r); r.all = true; _todo.Clear(); } r.more = !r.all && (_todo.Count > 0 || _settle); return End(r, t0); }
    public bool More => _todo.Count > 0 || _settle;
    sealed class Todo { public BreakLoad l; public Vector3[] I; public int hit; public float beat, striker; } readonly List<Todo> _todo = new List<Todo>(); bool _settle;

    // Takes a part out by hand (a post is pulled away): it comes back as a loose thing.
    public BreakResult Take(int p, IReadOnlyList<BreakRest> rests) { var r = Out(p, rests); while (r.more) Add(r, Follow(rests)); return r; }
    public BreakResult Out(int p, IReadOnlyList<BreakRest> rests)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); var r = Begin(rests); Array.Clear(_momentum, 0, count); for (int k = 0; k < linkCount; k++) if (holds[k].pa == p != (holds[k].pb == p) || holds[k].kind == 3 && holds[k].pa == p) { links[k].gone = 1; holds[k].cut = true; } Fall(r, null); _settle = anchored; return Rest(r, t0);
    }
    Vector3 _wind; int _seen;
    // Fire and rot: the strength near a place goes down for good.
    void Weaken(in BreakLoad l, BreakResult r) { for (int k = 0; k < linkCount; k++) { if (links[k].gone != 0) continue; float f = 1f - (links[k].at - l.at).magnitude / Mathf.Max(l.reach, 0.01f); if (f <= 0f) continue; holds[k].left *= 1f - Mathf.Clamp01(l.energy) * Mathf.Min(1f, 2f * f); if (holds[k].kind == 0) Changed(holds[k].pa, r); } }
    // Values changed in a material asset since the last event.
    void Renew() { int sum = 0; foreach (var p in parts) { if (p.material is null) continue; if (p.seen != p.material.version) p.Renew(); sum += p.material.version; } if (sum == _seen) return; _seen = sum; for (int i = 0; i < count; i++) mass[i] = parts[part[i]].mass[cell[i]]; _has = false; _centre = default; Stiffen(); }
    BreakResult Begin(IReadOnlyList<BreakRest> rests) { Renew(); _r = new BreakResult(); _rests.Clear(); if (rests != null) _rests.AddRange(rests); if (anchored && _uw == null) _uw = new double[6 * count]; return _r; }
    BreakResult End(BreakResult r, long t0) { r.ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000f / System.Diagnostics.Stopwatch.Frequency; _r = null; return r; }
    Vector3 _centre; bool _has; public Vector3 Centre() { if (!_has) { float m = 0f; for (int i = 0; i < count; i++) { m += mass[i]; _centre += mid[i] * mass[i]; } _centre /= m; _has = true; } return _centre; }

    void Blow(in BreakLoad l, BreakResult r)
    {
        int hit = -1; float M = 0f, sharp = Mathf.Max(l.sharp, 1f), beat; for (int i = 0; i < count; i++) if (off[i] == 0) M += mass[i]; if (M <= 0f) return; bool blast = l.kind == BreakLoadKind.Blast; if (blast) Near(l, r); int n = count; var I = new Vector3[n];
        if (blast)
        {
            beat = 1200f; for (int i = 0; i < n; i++)
            {
                if (off[i] != 0) continue; var p = parts[part[i]]; Vector3 d = mid[i] - l.at; float far = Mathf.Max(d.magnitude, 0.02f); d /= far; float t = 2f * p.half.z, size = Mathf.Pow(p.vol[cell[i]], 1f / 3f), area, near = Mathf.Max(far, 0.5f * size); if (p.whole) near = Mathf.Max(0.1f, far - 0.6f * size);
                if (p is BreakPlate) { float side = p.vol[cell[i]] / t, c = Mathf.Abs(Vector3.Dot(d, p.turn * Vector3.forward)); area = side * c + t * Mathf.Sqrt(side) * Mathf.Sqrt(Mathf.Max(0f, 1f - c * c)); } else area = size * size;
                float open = Shade(l.at, i), push = Explosion.Push(l.energy, near) * area * open, into = 0.02f * open * l.energy * Mathf.Min(0.5f, area / (12.57f * near * near)); push += Mathf.Sqrt(0.2f * into * mass[i]); push *= 1f + 0.6f * l.reach; into *= 1f - 0.75f * l.reach; I[i] = d * push;
                if (p.whole || Lone(i)) { float E = (p.CellAt(p.In(l.at + 0.15f * d)) >= 0 ? 3f : 1f) * into + 0.5f * push * push / mass[i]; if (p is BreakBody rock) { float gap = Mathf.Max(rock.Gap(p.In(l.at)), 0f), w = 0.25f * Mathf.Pow(l.energy / Explosion.Stick, 1f / 3f); E = (gap <= 0f ? 0.008f : 0.0028f) * (1f - 0.7f * l.reach) * l.energy / (1f + gap * gap / (w * w)) + 0.1f * push * push / mass[i]; } if (Hurt(i, E, l.at, d, anchored ? push : 0f, r)) I[i] = default; }
            }
        }
        else
        {
            hit = At(l.at); if (hit < 0) return; var p = parts[part[hit]]; bool land = l.kind == BreakLoadKind.Landing; float push = land ? l.push : l.mass * l.speed, E = land ? 0.5f * push * push / M : l.Joules, hard = Mathf.Clamp(1e6f * p.stuff.stiff, 4e6f, 5e7f); if (l.soft > 0f) hard = Mathf.Min(hard, l.soft); beat = land ? 900f : Mathf.Sqrt(hard / Mathf.Max(l.mass, 0.05f));
            if (p.whole || Lone(hit)) { if (Hurt(hit, E * sharp, l.at, l.way, l.given > 0f ? l.given : anchored ? push : 0f, r)) return; I[hit] = l.way * push; }
            else
            {
                Dent(p, l.at, l.way, E * sharp, r); float hole = Hole(p, push * beat * sharp / Kept(hit), E); if (hole > 0f && Finer(part[hit], l.at, hole, r)) { hit = At(l.at); n = count; I = new Vector3[n]; } if (!p.stuff.Grain && p is BreakPlate) { Punch(hit, l, push, beat, sharp, E, r); Fall(r, I); if (!anchored && r.chunks.Count > 0) return; if (off[hit] != 0) push *= 0.5f; } if (off[hit] != 0) { hit = At(l.at); if (hit < 0) return; } I[hit] += l.way * push;
            }
            if (anchored) _momentum[hit] += I[hit];      // a loose body is pushed by whoever hit it
        }
        // the free fall and turning of a loose thing take most of the push up; only the rest strains it
        if (!anchored) Balance(I, l.at, hit); float striker = l.kind == BreakLoadKind.Blow ? l.mass : 0f;
        float reach = 0f; Vector3 from = l.at; if (blast)
        {   // a cell that the blast throws harder than all that holds it
            float wide = 0.45f * Mathf.Pow(l.energy / Explosion.Stick, 0.6f); reach = 1.5f * wide; var need = new float[n]; for (int k = 0; k < linkCount; k++) if (links[k].gone == 0) { float e = holds[k].kind == 3 ? 0f : Need(k); need[links[k].a] += e; if (links[k].b >= 0) need[links[k].b] += e; } for (int k = 0; k < linkCount; k++) if (links[k].gone == 0 && (Thrown(links[k].a) || links[k].b >= 0 && Thrown(links[k].b))) Tear(k, r);
            bool Thrown(int i) => 0.5f * I[i].sqrMagnitude / mass[i]  > (Round(i, wide) ? need[i] + mass[i] : 3f * need[i] + 2f * mass[i]);
        }
        // right in front of the charge: there it makes its hole. Further off the stone cracks and is weakened, but stays
        bool Round(int i, float wide) { var p = parts[part[i]]; if (p.stuff.Grain || !(p is BreakPlate)) return false; Vector3 o = p.In(from), q = p.In(mid[i]); float x = Mathf.Clamp(o.x, -p.half.x, p.half.x) - q.x, y = Mathf.Clamp(o.y, -p.half.y, p.half.y) - q.y; return x * x + y * y < wide * wide; }
        bool torn = blast; if (!torn && parts[part[hit]].stuff.Grain) { float hold = 0f; for (int k = 0; k < linkCount; k++) if (links[k].gone == 0 && (links[k].a == hit || links[k].b == hit)) hold += Slide(k) * holds[k].area; torn = (float)(I[hit].magnitude * beat) * sharp > hold; }
        if (torn) for (int k = 0; k < linkCount; k++)
        {
            ref var q = ref links[k]; if (q.gone != 0 || holds[k].kind == 3) continue; float ma = mass[q.a] + (q.a == hit ? striker : 0f), mb = mass[q.b] + (q.b == hit ? striker : 0f); var dv = I[q.a] / ma - I[q.b] / mb; float E = 0.5f * ma * mb / (ma + mb) * dv.sqrMagnitude * (blast ? 1f : 0.25f); if (E <= 0f) continue; float need = Need(k); if (blast && holds[k].kind > 0 && dv.sqrMagnitude < 1.5f) { if (E > need) holds[k].left *= 0.8f; continue; }      // it only hops, and lies down again
            if (E > need && !(blast && holds[k].kind == 0 && !parts[holds[k].pa].stuff.Grain && !Round(q.a, reach) && !Round(q.b, reach))) Tear(k, r); else if (E > need) holds[k].left *= 0.6f; else holds[k].left *= 1f - 0.5f * E / need;
        }
        if (blast) for (int i = 0; i < n; i++) _momentum[i] += I[i]; Fall(r, I); if (!anchored && r.chunks.Count > 0) return; if (blast && anchored) for (int i = 0; i < n; i++) if (!parts[part[i]].stuff.Grain) I[i] *= 0.3f; if (linkCount > 0) _todo.Add(new Todo { l = l, I = I, hit = hit, beat = beat, striker = striker });
    }

    // ---- where it lands -----------------------------------------------------------------------------------------------------------------------

    // The strength that earlier blows have left round a cell.
    float Kept(int i) { float a = 0f, s = 0f; for (int k = 0; k < linkCount; k++) if (links[k].gone == 0 && holds[k].kind == 0 && (links[k].a == i || links[k].b == i)) { a += holds[k].area; s += holds[k].area * holds[k].left; } return a > 0f ? Mathf.Max(s / a, 0.1f) : 1f; }
    // Would a blow on a sound part go through? m across, 0: it holds. need: J that it takes; knocked: kg that it pushes out.
    public static float Through(BreakPart p, float mass, float speed, float soft, out float need, out float knocked)
    {
        need = knocked = 0f; float r = Hole(p, mass * speed * Mathf.Sqrt(Mathf.Min(Mathf.Clamp(1e6f * p.stuff.stiff, 4e6f, 5e7f), soft) / Mathf.Max(mass, 0.05f)), 0.5f * mass * speed * speed); if (r <= 0f) return 0f; float t = 2f * p.half.z; if (p.stuff.Grain) { float f = 1e6f * p.stuff.pull * p.durable * Strength, S = 4f * p.half.y * p.half.z; need = Mathf.Max(p.stuff.tough * p.durable * Strength * S, f * f / 1.8e11f * S * Mathf.Min(2f * p.half.x, 1.5f)); if (0.5f * mass * speed * speed < 2f * need) return 0f; knocked = Mathf.Min(p.Mass, p.stuff.density * 4f * p.half.y * p.half.z * 0.6f); return r; } need = 6.2832f * r * 3f * t * p.stuff.tough * p.durable * Strength; knocked = p.stuff.density * 3.1416f * r * r * t; return r;
    }
    // m: a hole that this push could knock out, by the strength round its rim and the energy for the cracks. 0: too weak or too thick for one.
    static float Hole(BreakPart p, float force, float E)
    {
        if (!(p is BreakPlate)) return 0f; float t = 2f * p.half.z, f = 1e6f * p.durable * Strength; if (p.stuff.Grain) return E > 0.04f * p.stuff.tough * p.durable * Strength * 4f * p.half.y * p.half.z ? 0.1f : 0f;
        float r = Mathf.Min(force / (6.2832f * t * p.stuff.shear * f), 0.5f * E / (6.2832f * 3f * t * p.stuff.tough * p.durable * Strength)); return r < 0.25f * t ? 0f : Mathf.Clamp(r, 0.4f * t, Mathf.Min(1f, 0.45f * Mathf.Min(2f * p.half.x, 2f * p.half.y) + 0.05f));
    }
    void Dent(BreakPart p, Vector3 at, Vector3 way, float E, BreakResult r, Vector4 crack = default)
    {
        float size = Dented(p, E); if (crack.w <= 0f && !p.stuff.Grain) crack.w = -Mathf.Clamp(size * (3f + 5f * p.stuff.Brittle), 0f, 0.6f * p.half.magnitude); r.marks.Add(new BreakResult.Mark { part = p, at = p.Seen(p.In(at)), way = BreakMath.Back(p.turn) * way, size = size, crack = crack });
    }
    public volatile BreakResult.Mark[] soon;        // it will split along this: to be seen while the pieces are still being cut
    // m across that a blow of E J crushes.
    public static float Dented(BreakPart p, float E) => Mathf.Clamp(0.016f * Mathf.Pow(Mathf.Max(E, 0f) / Mathf.Max(p.stuff.press * p.durable * Strength, 0.5f), 1f / 3f), 0.004f, 0.25f);
    // The parts nearest to a charge are cut finer where it stands.
    void Near(in BreakLoad l, BreakResult r)
    {
        float w = 1.1f * (1f - 0.35f * l.reach) * Mathf.Min(Mathf.Pow(l.energy / Explosion.Stick, 1f / 3f), 3f); var all = new List<(float d, int p, Vector3 at)>(); for (int i = 0; i < parts.Count; i++) { if (!(parts[i] is BreakPlate q) || q.whole || q.stuff.Grain) continue; Vector3 o = q.In(l.at), on = new Vector3(Mathf.Clamp(o.x, -q.half.x, q.half.x), Mathf.Clamp(o.y, -q.half.y, q.half.y), Mathf.Clamp(o.z, -q.half.z, q.half.z)); float d = (o - on).magnitude; if (d < 0.9f * w) all.Add((d, i, q.Out(on))); }
        all.Sort((a, b) => a.d.CompareTo(b.d)); for (int i = 0; i < all.Count && i < 3; i++) { var (d, p, at) = all[i]; float hole = Mathf.Min(Mathf.Sqrt(w * w - d * d), 0.9f * Mathf.Min(parts[p].half.x, parts[p].half.y) + 0.1f); if (hole > 0.5f * parts[p].half.z) Finer(p, at, hole, r); }
    }
    // Small cells round a blow, smallest where it landed: whatever the pattern was, it can now part there.
    bool Finer(int pi, Vector3 at, float r, BreakResult to)
    {
        if (count > 900) return false; var old = (BreakPlate)parts[pi]; var np = old.Refine(old.In(at), r, Own(pi), out var from, out var cut); if (np == null) return false; int was = count, more = np.count - old.count; count += more;
        Array.Resize(ref part, count); Array.Resize(ref cell, count); Array.Resize(ref mid, count); Array.Resize(ref mass, count); Array.Resize(ref off, count); Array.Resize(ref _momentum, count); foreach (var t in _todo) Array.Resize(ref t.I, count); var node = _node[pi]; Array.Resize(ref node, np.count); for (int c = old.count, k = was; c < np.count; c++, k++) { node[c] = k; part[k] = pi; cell[k] = c; } _node[pi] = node; parts[pi] = np;
        for (int c = 0; c < np.count; c++) { int i = node[c]; if (i < 0 || !cut[from[c]]) continue; mid[i] = np.mid[c]; mass[i] = np.mass[c]; if (np.vol[c] < 1e-7f) off[i] = 1; }
        // what held the old cells goes over to the new ones
        var had = new Dictionary<long, Hold>(); var gone = new HashSet<long>(); var l = new List<BreakLink>(linkCount + 40); var h = new List<Hold>(linkCount + 40); long Key(int a, int b) => a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;
        for (int k = 0; k < linkCount; k++)
        {
            var q = links[k]; var o = holds[k]; int ca = o.pa == pi && part[q.a] == pi ? cell[q.a] : -1, cb = q.b >= 0 && part[q.b] == pi ? cell[q.b] : -1; bool a = ca >= 0 && cut[ca], b = cb >= 0 && cut[cb]; if (!a && !b) { l.Add(q); h.Add(o); continue; }
            if (o.kind == 0) { long key = Key(ca, cb); had[key] = o; if (q.gone != 0) gone.Add(key); continue; } if (a) { q.a = Heir(ca, q.at); q.ra = q.at - mid[q.a]; } if (b) { q.b = Heir(cb, q.at); q.rb = q.at - mid[q.b]; } l.Add(q); h.Add(o);
        }
        for (int f = 0; f < np.faces.Count; f++)
        {
            var w = np.faces[f]; if (!(w.area > 0f) || !cut[from[w.a]] && !cut[from[w.b]]) continue; int a = node[w.a], b = node[w.b]; if (a < 0 || b < 0) continue; long key = Key(from[w.a], from[w.b]); bool same = from[w.a] == from[w.b]; Hold o = default; if (!same && !had.TryGetValue(key, out o)) continue; float left = same ? 1f : o.left; Add(l, h, w, a, b, new Hold { kind = 0, face = f, pa = pi, pb = pi }); var n = h[h.Count - 1]; n.left = left; h[h.Count - 1] = n; if (off[a] != 0 || off[b] != 0 || !same && gone.Contains(key)) { var q = l[l.Count - 1]; q.gone = 1; l[l.Count - 1] = q; }
        }
        links = l.ToArray(); holds = h.ToArray(); linkCount = l.Count; ratio = new float[linkCount]; _open = new bool[linkCount]; _torn = null; _f = null; _room = null; if (anchored) Stiffen(); else { float soft = _soft; Stiffen(); _soft = Mathf.Max(_soft, soft); } to.swapped.Add((old, np)); Changed(pi, to); return true;
        int Heir(int c, Vector3 p) { int d = np.CellAt(np.In(p)); if (d >= 0 && from[d] == c && np.vol[d] >= 1e-7f) return node[d]; int best = node[c]; float near = float.MaxValue; for (int i = 0; i < np.count; i++) { if (from[i] != c || np.vol[i] < 1e-7f) continue; float e = (np.mid[i] - p).sqrMagnitude; if (e < near) { near = e; best = node[i]; } } return best; }
    }
    // The cells round the blow that it pushes out: as wide as its force can shear off and its energy can crack. Else it only loosens them.
    void Punch(int hit, in BreakLoad l, float push, float beat, float sharp, float E, BreakResult r)
    {
        int pi = part[hit]; var near = new List<(float d, int i)>(); for (int i = 0; i < count; i++) if (part[i] == pi && off[i] == 0) { float d = (mid[i] - l.at).magnitude; if (d < 1.3f) near.Add((i == hit ? -1f : d, i)); } near.Sort((a, b) => a.d.CompareTo(b.d)); var of = new Dictionary<int, List<int>>(); for (int k = 0; k < linkCount; k++) { if (links[k].gone != 0) continue; To(links[k].a, k); if (links[k].b >= 0) To(links[k].b, k); } void To(int i, int k) { if (!of.TryGetValue(i, out var o)) of[i] = o = new List<int>(); o.Add(k); }
        var set = new HashSet<int>(); float hold = 0f, need = 0f, force = push * beat * sharp, m = 0f, best = 0f; int many = 0, tried = 0; foreach (var (_, i) in near) { if (++tried > 40) break; set.Add(i); m += mass[i]; if (of.TryGetValue(i, out var o)) foreach (int k in o) { int j = links[k].a == i ? links[k].b : links[k].a; float f = (holds[k].kind == 3 ? 0.3f : 1f) * Slide(k) * holds[k].area, e = holds[k].kind == 3 ? 0f : Need(k); if (j >= 0 && set.Contains(j)) { hold -= f; need -= e; } else { hold += f; need += e; } } if (force > hold && 0.5f * E * sharp > need) { many = tried; best = m; } else if (tried == 1) best = -force / Mathf.Max(hold, 1f); }
        if (many == 0) { float share = Mathf.Min(1f, -best); for (int c = 0; c < near.Count && c < 7; c++) if (of.TryGetValue(near[c].i, out var o)) foreach (int k in o) if (holds[k].kind < 3) { holds[k].left *= 1f - 0.45f * share / Mathf.Max(parts[pi].stuff.Lasts, 0.05f); if (holds[k].kind == 0) Changed(pi, r); } return; }
        set.Clear(); for (int c = 0; c < many; c++) set.Add(near[c].i); float left = 0.5f * E * sharp; for (int k = 0; k < linkCount; k++) { if (links[k].gone != 0) continue; bool a = set.Contains(links[k].a), b = links[k].b >= 0 && set.Contains(links[k].b); if (a != b) { left -= holds[k].kind == 3 ? 0f : Need(k); _apart = true; Rip(k, r); } }
        // what is left of the energy breaks it up, from the blow outwards
        for (int c = 0; c < many && left > 0f; c++) if (of.TryGetValue(near[c].i, out var o)) foreach (int k in o) if (links[k].gone == 0) { left -= 2f * Need(k); if (left < 0f) break; Rip(k, r); }
        // they share the push; the ones in the middle get more of it
        float W = 0f; for (int c = 0; c < many; c++) W += mass[near[c].i] * Share(c); for (int c = 0; c < many; c++) { int i = near[c].i; var J = l.way * (0.5f * push * mass[i] * Share(c) / W); if (anchored) _momentum[i] += J; } float Share(int c) => 1f / (0.3f + Mathf.Max(near[c].d, 0f) / Mathf.Max(near[many - 1].d, 0.05f));
        // apart a little, together nothing
        float v0 = Mathf.Min(1.5f, Mathf.Sqrt(0.1f * E / best)); Vector3 sum = default, from = l.at, way = l.way; for (int c = 0; c < many; c++) sum += Aside(c) * mass[near[c].i]; sum /= best; for (int c = 0; c < many; c++) { int i = near[c].i; _momentum[i] += (Aside(c) - sum) * mass[i]; } Vector3 Aside(int c) { Vector3 d = mid[near[c].i] - from; d -= way * Vector3.Dot(d, way); return d.normalized * v0 * (0.4f + BreakMath.Hash(near[c].i, 7)); }
    }
    void Rip(int k, BreakResult r) { links[k].gone = 1; r.broken++; if (holds[k].kind == 0) Changed(holds[k].pa, r); r.grit.Add((links[k].at, Mathf.Sqrt(holds[k].area), parts[holds[k].pa])); }

    // ---- and further away ---------------------------------------------------------------------------------------------------------------------------

    void Answer(Todo b, BreakResult r)
    {
        int n = count, hit = b.hit; var I = b.I; var l = b.l; float beat = b.beat, striker = b.striker; if (hit >= 0 && off[hit] != 0) return; Array.Clear(_hit, 0, _hit.Length);
        for (int i = 0; i < n; i++) if (off[i] == 0 && I[i] != default) Put(_hit, i, i == hit ? l.at : mid[i], I[i]); if (!Any(_hit)) return; Array.Clear(_u1, 0, _u1.Length); Solve(_hit, _u1);
        double P = Dot(_hit, _u1), W = 0; for (int i = 0; i < n; i++) W += mass[i] * (double)V(_u1, 6 * i, null, 0).sqrMagnitude; if (striker > 0f && off[hit] == 0) W += striker * (double)(V(_u1, 6 * hit, null, 0) + Vector3.Cross(V(_u1, 6 * hit + 3, null, 0), l.at - mid[hit])).sqrMagnitude; if (!(P > 0) || !(W > 0)) return;
        // the blow as a load at rest that stores the same energy: the thing swings, the contact gives a little
        double s = 1 / Math.Sqrt(W / P + 1.0 / (beat * (double)beat)), energy = 0.5 * s * s * P;
        for (int round = 0; round < 14; round++)
        {
            float most = Look(anchored ? _uw : _u1, _u1, anchored ? s : s - 1); if (r.first == 0f) r.first = most; r.worst = most; r.rounds++; if (most <= 1f)
            {   // it held, but not for nothing
                for (int k = 0; k < linkCount; k++) { float q = ratio[k]; if (q < 0.4f || links[k].gone != 0) continue; if (anchored && q - Ratio(k, _uw, null, 0) < 0.15f) continue; q = (q - 0.4f) / 0.6f; holds[k].left *= 1f - 0.6f * q * q / Mathf.Max(parts[holds[k].pa].stuff.Lasts, 0.05f); if (holds[k].kind == 0) Changed(holds[k].pa, r); } break;
            }
            if (!Crack(0.75f, r, ref energy)) break;
            int was = r.chunks.Count; Fall(r, I); if (!anchored && r.chunks.Count > 0) return; bool fell = r.chunks.Count > was; if (fell) for (int i = 0; i < n; i++) if (off[i] != 0) for (int c = 0; c < 6; c++) _hit[6 * i + c] = 0; if (energy <= 0 || !Any(_hit)) break;
            Solve(_hit, _u1); if (anchored) { if (fell) Weigh(_rests); Solve(_weight, _uw); } double p2 = Dot(_hit, _u1); if (!(p2 > 0)) break; if (fell) energy *= Math.Min(1, p2 / P); s = Math.Min(s, Math.Sqrt(2 * energy / p2)); P = p2;
        }
    }
    // Opens the faces that are loaded above their strength, down to a share of the worst one. Of two faces on opposite sides of one cell only the worse one goes: the crack takes the load off the other.
    bool Crack(float share, BreakResult r, ref double energy)
    {
        _pick.Clear(); for (int k = 0; k < linkCount; k++) if (links[k].gone == 0 && ratio[k] > 1f) _pick.Add(k); _pick.Sort((a, b) => ratio[b] != ratio[a] ? ratio[b].CompareTo(ratio[a]) : a.CompareTo(b)); int done = 0; float top = 0f; _torn ??= new int[count]; Array.Clear(_torn, 0, count); float high = anchored ? Centre().y : 0f; foreach (int k in _pick)
        {
            if (ratio[k] < share * top) break; ref var l = ref links[k]; ref var h = ref holds[k]; if (h.kind == 3) { if (h.loose) { float lift = Lie(k) * h.cu * h.cu / (2f * Mathf.Max(high - l.at.y, 0.3f)); if (lift > energy) continue; energy -= lift; } }
            else { _apart = Stretched(k); if (Behind(l.a, k) || Behind(l.b, k)) continue; energy -= 2f * Need(k); _torn[l.a] = k + 1; _torn[l.b] = k + 1; } Tear(k, r); _apart = true; done++; if (top == 0f) top = ratio[k]; if (energy <= 0) break;
        }
        return done > 0; bool Behind(int i, int k) { int o = _torn[i] - 1; if (o < 0) return false; Vector3 a = links[k].at - mid[i], b = links[o].at - mid[i]; return Vector3.Dot(a, b) < -0.3f * a.magnitude * b.magnitude; }
    }
    readonly List<int> _pick = new List<int>(); int[] _torn; bool _apart = true;        // _apart: the next face goes for good, it is pulled and not pressed
    bool Stretched(int k) => holds[k].kind == 0 || _open[k];
    // N with which it lies on this foot.
    float Lie(int k) { ref var l = ref links[k]; return Mathf.Max(0f, l.pull * Vector3.Dot(V(_uw, 6 * l.a, null, 0) + Vector3.Cross(V(_uw, 6 * l.a + 3, null, 0), l.ra), l.n)); }
    // Pa at which this face slides off.
    float Slide(int k) { ref var h = ref holds[k]; return (h.kind == 0 ? 1e6f * parts[h.pa].stuff.shear * parts[h.pa].durable : h.shear) * h.left * Strength; }
    // J to open this face.
    float Need(int k)
    {
        ref var h = ref holds[k]; float t = 1e9f; if (h.kind < 3) t = Mathf.Min(parts[h.pa].stuff.tough * parts[h.pa].durable * (h.kind == 0 ? Mathf.Lerp(parts[h.pa].stuff.across, 1f, h.along) : 1f), parts[h.pb].stuff.tough * parts[h.pb].durable); if (h.kind == 1 || h.kind == 2) t = Mathf.Min(t, 60f); return t * h.area * h.left * Strength;
    }
    static bool Any(double[] x) { foreach (double v in x) if (v != 0) return true; return false; }
    static double Dot(double[] a, double[] b) { double s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }

    // Does what is left carry its own weight, and what lies on it? True: something came down, ask again.
    bool Settle(BreakResult r)
    {
        _seats = 4; if (_hop) { _hop = false; for (int k = 0; k < linkCount; k++) if (holds[k].lies && links[k].gone != 0 && Mathf.Abs(links[k].n.y) > 0.5f && off[links[k].a] == 0 && (links[k].b < 0 || off[links[k].b] == 0)) links[k].gone = 0; }      // what hopped under the blow lies down again
        if (_flips == null || _flips.Length != linkCount) _flips = new byte[linkCount]; else Array.Clear(_flips, 0, linkCount); int was = r.chunks.Count;
        for (int round = 0; round < 90; round++)
        {
            Weigh(_rests); Solve(_weight, _uw); r.rounds++; if (Sagged(r)) { Fall(r, null); if (r.chunks.Count > was) return true; } if (Lift(r)) { Fall(r, null); if (r.chunks.Count > was) return true; continue; }
            float most = Look(_uw, null, 0); r.worst = most; if (most <= 1f) { _seats = 0; return false; } double much = 1e30; Crack(SettleShare, r, ref much); Fall(r, null); if (r.chunks.Count > was) return true;
        }
        return false;
    }
    // What goes down a hand's breadth has lost its hold: it parts from the rest at its joints and falls, before its lever tears at everything else.
    bool Sagged(BreakResult r)
    {
        const float far = 0.09f; float[] sum = null, all = null; bool any = false; for (int i = 0; i < count; i++) if (off[i] == 0) { float y = -(float)_uw[6 * i + 1]; if (y > far) any = true; } if (!any) return false; sum = new float[parts.Count]; all = new float[parts.Count]; for (int i = 0; i < count; i++) if (off[i] == 0) { sum[part[i]] += mass[i] * -(float)_uw[6 * i + 1]; all[part[i]] += mass[i]; }
        bool Down(int i) => parts[part[i]].stuff.Grain ? sum[part[i]] > 0.75f * far * all[part[i]] : -_uw[6 * i + 1] > far; bool cut = false;
        for (int k = 0; k < linkCount; k++) { if (links[k].gone != 0 && !holds[k].lies) continue; bool a = Down(links[k].a), b = links[k].b >= 0 && Down(links[k].b); if (a == b || holds[k].kind == 0 && ratio[k] < 0.5f) continue; holds[k].lies = false; if (links[k].gone == 0) { Rip(k, r); cut = true; } } return cut;
    }
    const float SettleShare = 0.8f; byte[] _flips; int _seats; bool _hop;
    // What only lies on something lifts where it would be pulled, and lies down again where it would sink in.
    bool Lift(BreakResult r)
    {
        bool any = false; for (int k = 0; k < linkCount; k++)
        {
            if (!holds[k].lies || _flips[k] > 5) continue; ref var l = ref links[k]; if (off[l.a] != 0 || l.b >= 0 && off[l.b] != 0) { holds[k].lies = false; continue; }
            Vector3 d = V(_uw, 6 * l.a, null, 0) + Vector3.Cross(V(_uw, 6 * l.a + 3, null, 0), l.ra); if (l.b >= 0) d -= V(_uw, 6 * l.b, null, 0) + Vector3.Cross(V(_uw, 6 * l.b + 3, null, 0), l.rb); float into = Vector3.Dot(d, l.n);
            if (l.gone != 0 ? into > 1e-6f : into * l.pull < -20f) { l.gone = (byte)(l.gone != 0 ? 0 : 1); _flips[k]++; any = true; }
        }
        return any;
    }
    void Changed(int p, BreakResult r) { if (!r.changed.Contains(p)) r.changed.Add(p); }
    void Loose(int k) { holds[k].loose = true; ref var l = ref links[k]; l.bendU *= 0.02f; l.bendV *= 0.02f; l.twist *= 0.02f; l.slide *= 0.02f; }
    void Tear(int k, BreakResult r)
    {
        if ((holds[k].kind == 1 || holds[k].kind == 2) && _open[k]) { if (!holds[k].loose) { holds[k].kind = 2; Loose(k); } holds[k].lies = true; }
        if (holds[k].loose && holds[k].kind < 3 && !holds[k].lies && Mathf.Abs(links[k].n.y) > 0.5f) { holds[k].lies = true; holds[k].shear *= 50f; return; }      // it slid a little on what it lies on, and lies there still
        if (holds[k].kind > 0 && !holds[k].loose && (holds[k].kind == 3 || !_apart)) { if (holds[k].kind == 1) holds[k].kind = 2; Loose(k); return; }      // what lies on something first rocks and slips a little, and only goes when that does not help
        links[k].gone = 1; r.broken++; if (holds[k].kind == 0) Changed(holds[k].pa, r); r.grit.Add((links[k].at, Mathf.Sqrt(holds[k].area), parts[holds[k].pa]));
    }

    // A lump of stone or brick that came out of a wall: it can go to smaller ones.
    bool Lone(int i) { var p = parts[part[i]]; return linkCount == 0 && count == 1 && p is BreakPlate && !p.whole && !p.stuff.Grain && p.vol[cell[i]] > 1e-3f; }

    // Whole things: J that count up until it goes to pieces. push: N s that the pieces take with them, spread round the blow; a loose thing has its push already.
    bool Hurt(int i, float E, Vector3 at, Vector3 way, float push, BreakResult r)
    {
        int q = part[i], c = cell[i]; var p = parts[q]; Vector3 own = p.In(at), to = BreakMath.Back(p.turn) * way; List<BreakPart> bits; Vector4 crack = default;
        if (Lone(i)) { float need = 700f * p.durable * p.stuff.pull * Mathf.Pow(p.vol[c], 2f / 3f) * Strength; if (E < 0.1f * need) return false; hurt[q] += E / need; Dent(p, at, way, E, r); if (hurt[q] < 1f) return false; var o = ((BreakPlate)p).Crush(c, own, Mathf.Clamp(2 + (int)Mathf.Log(E / need, 2f), 2, 5)); if (o == null) return false; bits = new List<BreakPart> { o }; }
        else { bool through = p.Bear(own, to, E, Strength, out crack); Dent(p, at, way, E, r, crack); hurt[q] = Mathf.Max(hurt[q], crack.w > 0f ? 0.5f : 0f); if (!through) return false; if (crack.w > 0f) soon = r.marks.ToArray(); bits = p.Shatter(own, to, E / Strength); if (bits.Count == 0) return false; }
        off[i] = 1; Changed(q, r); for (int k = 0; k < linkCount; k++) if (links[k].a == i || links[k].b == i) links[k].gone = 1; r.grit.Add((at, Mathf.Min(0.4f * Mathf.Pow(p.vol[c], 1f / 3f), 0.4f), p)); int first = r.chunks.Count;
        foreach (var b in bits) for (int k = 0; k < (b is BreakPlate ? b.count : 1); k++)
        {
            if (b is BreakPlate && b.vol[k] < 1e-8f || Lone(i) && b.count > p.count && k < p.count && k != c) continue; var one = new bool[b.count]; var o = new BreakChunk(); o.bits.Add((b, one)); if (b is BreakPlate) { one[k] = true; o.mass = b.mass[k]; o.centre = b.mid[k]; if (!b.stuff.Grain && b.vol[k] > 1e-3f) o.graph = Alone(b, k); }
            else { o.mass = b.Mass; for (int j = 0; j < b.count; j++) { one[j] = true; o.centre += b.mid[j] * (b.mass[j] / o.mass); } if (b.whole && o.mass > 0.3f) o.graph = Build(new[] { b }, null); } r.chunks.Add(o);
        }
        // apart from each other without a push in sum; what was struck directly goes with the blow
        float size = Mathf.Max(Mathf.Pow(p.vol[c], 1f / 3f), 0.05f), all = 0f, W = 0f; Vector3 sum = default; for (int k = first; k < r.chunks.Count; k++) { var o = r.chunks[k]; Vector3 d = o.centre - at; float near = 1f / (0.35f + d.magnitude / size); o.velocity = (d.normalized - 0.35f * way) * near; o.spin = new Vector3(near, 0f, 0f); all += o.mass; W += o.mass * near; sum += o.mass * o.velocity; }
        float e = 0f; for (int k = first; k < r.chunks.Count; k++) { var o = r.chunks[k]; o.velocity -= sum / all; e += 0.5f * o.mass * o.velocity.sqrMagnitude; } float speed = Mathf.Sqrt(0.06f * E / Mathf.Max(e, 1e-6f)), most = 0f; for (int k = first; k < r.chunks.Count; k++) most = Mathf.Max(most, r.chunks[k].velocity.magnitude); speed = Mathf.Min(speed, 9f / Mathf.Max(most, 1e-3f));
        for (int k = first; k < r.chunks.Count; k++) { var o = r.chunks[k]; o.velocity = o.velocity * speed + way * Mathf.Min(push * o.spin.x / W, 25f); float roll = Mathf.Min(0.5f * o.velocity.magnitude / Mathf.Max(Mathf.Pow(o.mass / Mathf.Max(p.stuff.density, 1f), 1f / 3f), 0.03f), 6f); o.spin = Vector3.Cross(way, (o.centre - at).normalized) * roll; } return true;
    }
    // Does a blow do anything to it? Not to a sherd, chip or splinter too small to go to pieces once more.
    public bool Breaks => count > 0 && !_crumb; bool _crumb;
    // Every loose piece has a graph, also one that nothing breaks: whoever asks it finds its cells there.
    public static BreakGraph Of(BreakChunk c)
    {
        if (c.graph != null) return c.graph; var g = new BreakGraph(); int n = 0; foreach (var (p, own) in c.bits) { g.parts.Add(p); foreach (bool o in own) if (o) n++; } g.count = n; g.Room(n); int i = 0; bool small = true;
        for (int k = 0; k < g.parts.Count; k++) { var (p, own) = c.bits[k]; g._node[k] = new int[p.count]; for (int q = 0; q < p.count; q++) { g._node[k][q] = -1; if (q >= own.Length || !own[q]) continue; g._node[k][q] = i; g.part[i] = k; g.cell[i] = q; g.mid[i] = p.mid[q]; g.mass[i++] = p.mass[q]; } small &= p.whole || !p.stuff.Grain; }
        g.ratio = new float[0]; g._open = new bool[0]; g._crumb = small; return c.graph = g;
    }
    // One cell of a part as a thing of its own.
    static BreakGraph Alone(BreakPart p, int c) { var g = new BreakGraph(); g.parts.Add(p); g.count = 1; g.Room(1); g._node[0] = new int[p.count]; for (int i = 0; i < p.count; i++) g._node[0][i] = -1; g._node[0][c] = 0; g.cell[0] = c; g.mid[0] = p.mid[c]; g.mass[0] = p.mass[c]; g.ratio = new float[0]; g._open = new bool[0]; return g; }

    // What stands between a blast and a cell keeps most of it off.
    float Shade(Vector3 from, int to)
    {
        float open = 1f; Vector3 d = mid[to] - from; for (int i = 0; i < parts.Count && open > 0.2f; i++)
        {
            if (i == part[to]) continue; var p = parts[i]; float t = Mathf.Clamp01(Vector3.Dot(p.at - from, d) / Mathf.Max(d.sqrMagnitude, 1e-6f)); if ((from + d * t - p.at).sqrMagnitude > p.reach * p.reach) continue;
            if (p is BreakPlate && !p.whole) { Vector3 a = p.In(from), b = p.In(mid[to]); if (a.z > 0f == b.z > 0f) continue; int c = p.CellAt(Vector3.Lerp(a, b, a.z / (a.z - b.z))); if (c >= 0 && _node[i][c] >= 0 && off[_node[i][c]] == 0) open *= 0.25f; }
            else if (p is BreakBody) for (int k = 1; k < 8; k++) { int c = p.CellAt(p.In(from + d * (k / 8f))); if (c >= 0 && _node[i][c] >= 0 && off[_node[i][c]] == 0) { open *= 0.2f; break; } }
        }
        return open;
    }

    void Balance(Vector3[] I, Vector3 at, int hit)
    {
        Vector3 F = default, T = default, c = Centre(); float M = 0f, xx = 0f, yy = 0f, zz = 0f, xy = 0f, xz = 0f, yz = 0f;
        for (int i = 0; i < count; i++) { M += mass[i]; Vector3 q = mid[i] - c, w = i == hit ? at - c : q; F += I[i]; T += Vector3.Cross(w, I[i]); float s = 0.1f * Mathf.Pow(parts[part[i]].vol[cell[i]], 2f / 3f); xx += mass[i] * (q.y * q.y + q.z * q.z + s); yy += mass[i] * (q.x * q.x + q.z * q.z + s); zz += mass[i] * (q.x * q.x + q.y * q.y + s); xy -= mass[i] * q.x * q.y; xz -= mass[i] * q.x * q.z; yz -= mass[i] * q.y * q.z; }
        float a0 = yy * zz - yz * yz, a1 = xz * yz - xy * zz, a2 = xy * yz - xz * yy, det = xx * a0 + xy * a1 + xz * a2;
        var turn = new Vector3(a0 * T.x + a1 * T.y + a2 * T.z, a1 * T.x + (xx * zz - xz * xz) * T.y + (xy * xz - xx * yz) * T.z, a2 * T.x + (xy * xz - xx * yz) * T.y + (xx * yy - xy * xy) * T.z) / Mathf.Max(det, 1e-20f); for (int i = 0; i < count; i++) I[i] -= mass[i] * (F / M + Vector3.Cross(turn, mid[i] - c));
    }

    // ---- what no longer holds --------------------------------------------------------------------------------------------------------------

    int Groups(int[] of)
    {
        var up = new int[count]; for (int i = 0; i < count; i++) up[i] = i; int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; } for (int k = 0; k < linkCount; k++) { if (links[k].gone != 0 || links[k].b < 0) continue; int a = Root(links[k].a), b = Root(links[k].b); if (a != b) up[Mathf.Max(a, b)] = Mathf.Min(a, b); }
        var name = new Dictionary<int, int>(); for (int i = 0; i < count; i++) { if (off[i] != 0) { of[i] = -1; continue; } int r = Root(i); if (!name.TryGetValue(r, out int g)) name[r] = g = name.Count; of[i] = g; } return name.Count;
    }
    void Fall(BreakResult r, Vector3[] I)
    {
        var of = new int[count]; int n = Groups(of); if (!anchored) { if (n > 1) for (int g = 0; g < n; g++) Loosen(of, g, r); return; }
        var held = new bool[n]; for (int k = 0; k < linkCount; k++) if (links[k].b < 0 && links[k].gone == 0 && of[links[k].a] >= 0) held[of[links[k].a]] = true; if (I != null || _seats-- > 0) Seat(of, n, held); for (int g = 0; g < n; g++) if (!held[g]) Loosen(of, g, r); if (I != null) for (int i = 0; i < count; i++) if (off[i] != 0) I[i] = default;
    }
    // What a blast only made hop falls back into its seat: it lies there loose from now on.
    void Seat(int[] of, int n, bool[] held)
    {
        for (int turn = 0; turn < 3; turn++)
        {
            var bears = new int[n]; var foot = new bool[n]; bool any = false; for (int k = 0; k < linkCount; k++) { ref var l = ref links[k]; if (l.b < 0) { if (l.gone != 0 && off[l.a] == 0 && of[l.a] >= 0 && !held[of[l.a]] && !holds[k].cut) { bears[of[l.a]]++; foot[of[l.a]] = true; } continue; } if (!holds[k].lies || l.gone == 0 || l.b < 0 || off[l.a] != 0 || off[l.b] != 0 || Mathf.Abs(l.n.y) < 0.5f) continue; int a = of[l.a], b = of[l.b]; if (a < 0 || b < 0 || held[a] == held[b]) continue; bool up = held[b] ? mid[l.a].y > mid[l.b].y : mid[l.b].y > mid[l.a].y; if (up) bears[held[b] ? a : b]++; }
            for (int g = 0; g < n; g++)
            {
                if (held[g] || bears[g] < 2) continue; float m = 0f; Vector3 p = default; for (int i = 0; i < count; i++) if (of[i] == g) { m += mass[i]; p += _momentum[i]; } if (p.magnitude > (foot[g] ? 2.2f : 1f) * m) continue;      // 1 m/s: it hops 5 cm; what stands on feet of its own comes down on them again
                for (int k = 0; k < linkCount; k++) { ref var l = ref links[k]; if (l.b < 0 && l.gone != 0 && off[l.a] == 0 && of[l.a] == g && !holds[k].cut) l.gone = 0; if (!holds[k].lies || l.gone == 0 || l.b < 0) continue; int a = of[l.a], b = of[l.b]; if (a == g && b >= 0 && held[b] || b == g && a >= 0 && held[a]) l.gone = 0; } for (int i = 0; i < count; i++) if (of[i] == g) _momentum[i] = default; held[g] = true; any = true;
            }
            if (!any) return;
        }
    }
    void Loosen(int[] of, int g, BreakResult r)
    {
        var c = new BreakChunk(); var push = Vector3.zero; for (int i = 0; i < count; i++) if (of[i] == g) { c.mass += mass[i]; c.centre += mid[i] * mass[i]; push += _momentum[i]; } if (c.mass <= 0f) return; c.centre /= c.mass;
        float turn = 0f; var T = Vector3.zero; for (int i = 0; i < count; i++) if (of[i] == g) { T += Vector3.Cross(mid[i] - c.centre, _momentum[i]); turn += mass[i] * ((mid[i] - c.centre).sqrMagnitude + 0.1f * Mathf.Pow(parts[part[i]].vol[cell[i]], 2f / 3f)); } c.velocity = Vector3.ClampMagnitude(push / c.mass, 25f); c.spin = Vector3.ClampMagnitude(T / turn, 8f);
        // nothing threw it, it lost a support: it goes down on that side first and turns over those it still has, as it would a moment later. Without this start it can stay lying on two of them
        if (anchored && push.sqrMagnitude < 1e-4f * c.mass * c.mass)
        {
            Vector3 on = default; int feet = 0; for (int k = 0; k < linkCount; k++) { int a = links[k].a, b = links[k].b; if (b < 0 || Mathf.Abs(links[k].n.y) < 0.5f || of[a] == g == (of[b] == g)) continue; int o = of[a] == g ? b : a, i = o == a ? b : a; if (off[o] != 0 || mid[o].y > mid[i].y) continue; on += links[k].at; feet++; }
            if (feet > 0) { Vector3 d = c.centre - on / feet, flat = new Vector3(d.x, 0f, d.z); float l = flat.magnitude; if (l > 0.1f) { c.spin = Vector3.Cross(Vector3.up, flat / l) * 0.6f; c.velocity = Vector3.Cross(c.spin, d); } }
        }
        int cells = 0; for (int p = 0; p < parts.Count; p++) { bool[] own = null; for (int k = 0; k < parts[p].count; k++) { int i = _node[p][k]; if (i < 0 || of[i] != g) continue; own ??= new bool[parts[p].count]; own[k] = true; cells++; } if (own != null) { c.bits.Add((parts[p], own)); Changed(p, r); } }
        if (cells > 1 || c.bits[0].part.whole || !c.bits[0].part.stuff.Grain) c.graph = Sub(of, g); for (int i = 0; i < count; i++) if (of[i] == g) off[i] = 1; for (int k = 0; k < linkCount; k++) if (off[links[k].a] != 0) links[k].gone = 1; r.chunks.Add(c);
    }
    // The same cells and holds as a thing of its own. Factored only when something hits it.
    BreakGraph Sub(int[] of, int g)
    {
        var s = new BreakGraph(); var map = new Dictionary<int, int>(); var to = new int[count]; int n = 0; for (int i = 0; i < count; i++) { to[i] = -1; if (of[i] != g) continue; to[i] = n++; if (!map.ContainsKey(part[i])) { map[part[i]] = s.parts.Count; s.parts.Add(parts[part[i]]); } }
        s.count = n; s.Room(n); for (int p = 0; p < s.parts.Count; p++) { s._node[p] = new int[s.parts[p].count]; for (int c = 0; c < s._node[p].Length; c++) s._node[p][c] = -1; }
        for (int i = 0; i < count; i++) { int k = to[i]; if (k < 0) continue; int p = map[part[i]]; s.part[k] = p; s.cell[k] = cell[i]; s.mid[k] = mid[i]; s.mass[k] = mass[i]; s._node[p][cell[i]] = k; s.hurt[p] = hurt[part[i]]; }
        var l = new List<BreakLink>(); var h = new List<Hold>(); float top = 1f; for (int k = 0; k < linkCount; k++) { var q = links[k]; if (q.gone != 0 || q.b < 0 || to[q.a] < 0 || to[q.b] < 0) continue; q.a = to[q.a]; q.b = to[q.b]; var o = holds[k]; o.pa = map[o.pa]; o.pb = map[o.pb]; l.Add(q); h.Add(o); top = Mathf.Max(top, q.pull); }
        s.links = l.ToArray(); s.holds = h.ToArray(); s.linkCount = l.Count; s.ratio = new float[l.Count]; s._open = new bool[l.Count]; s._soft = 1e-6f * top; return s;
    }
}
