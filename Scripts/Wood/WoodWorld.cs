using System;
using System.Collections.Generic;
using UnityEngine;

// All breakable trees of a scene. Trees at rest cost a load check now and then; trees in danger get a WoodTree (rods); far ones only tip over. WOOD.md.
public sealed partial class WoodWorld
{
    public readonly WoodSettings settings;
    public Func<float, float, float> ground = (x, z) => 0f;                 // height at world x, z
    public Func<Vector3, Vector3> wind = p => Vector3.zero;                 // m/s at a world point
    public Func<Vector3, float> wetness = p => 0.35f;                        // of the soil, 0 .. 1: wet ground lets roots go sooner
    public Func<Vector3, float> soil = p => 1f;                              // how well the ground holds roots: 1 middling, less where it is thin
    public Vector3 gravity = new Vector3(0f, -9.81f, 0f), viewer;
    public event Action<WoodEvent> OnBreak;
    public event Action<WoodTwig> OnTwig;                                   // the wind took a twig
    public event Action<WoodLeaves> OnLeaves;                               // leaves shaken off a crown that lands
    public readonly List<WoodCapsule> stones = new List<WoodCapsule>();     // world space; anything that never moves
    public readonly List<WoodCapsule> things = new List<WoodCapsule>();     // the same for what others put down (logs, stones of a camp): they may clear and refill it
    public readonly List<WoodTree> trees = new List<WoodTree>();            // the ones with rods: moving, or broken and lying
    public Func<int, bool> mayWake, mayBreak;                               // whoever draws the trees may have no room: then a tree stays at rest, or its first break waits
    public int CheckedLast { get; private set; }

    sealed class Stand { public PlantSnow laden; public float[] kept, hungLoad, soft, shook; public Vector3[] hungAt; public Quaternion[] hungTurn; public float snowWas, snowed, frail, tried; public WoodShape shape; public PlantWind plant; public Vector3 foot; public Quaternion turn; public float scale, danger, tip, tipSpeed, tipEnd; public Vector3 tipAxis; public uint seed; public WoodCondition condition; public float[] weak; public WoodTree tree; public bool gone, tipping, uproots; public float cut, sunk, sinks, sinkSpeed; public Vector3 pull; public float tired = 1f, loosened, uproot, shed, shedNext, shedLast; public float[] shaken; public readonly List<int> lost = new List<int>(); }
    readonly List<Stand> _stands = new List<Stand>(); readonly Stack<WoodTree> _pool = new Stack<WoodTree>(); readonly Stack<WoodBreak> _breaks = new Stack<WoodBreak>();
    readonly List<WoodEvent> _events = new List<WoodEvent>(); readonly Stack<int> _free = new Stack<int>();
    Vector3[] _m = new Vector3[256], _f = new Vector3[256], _w = new Vector3[256]; float[] _k = new float[256], _s = new float[256]; WoodState[] _at = new WoodState[256];
    float[] _bump = new float[256]; int _next; uint _serial;

    public WoodWorld(WoodSettings settings = null) { this.settings = settings ?? new WoodSettings(); }

    // ---- the API ---------------------------------------------------------------------------------------------------
    public int Add(WoodShape shape, Vector3 foot, Quaternion turn, float scale, uint seed, WoodCondition condition = default, PlantWind? plant = null, PlantSnow? snow = null)   // plant: the wind it stands; snow: what snow does to it
    {
        var s = new Stand { laden = snow ?? shape.kind.snow, plant = plant ?? shape.kind.plant, shape = shape, foot = foot, turn = turn, scale = scale, seed = seed, condition = condition };
        if (_free.Count > 0) { int i = _free.Pop(); _stands[i] = s; return i; }
        _stands.Add(s); return _stands.Count - 1;
    }
    public void Remove(int tree) { var s = _stands[tree]; if (s.gone) return; Sleep(s); s.gone = true; _free.Push(tree); }
    public IReadOnlyList<int> Lost(int tree) => _stands[tree].lost;          // the twigs the wind has taken, by their first segment
    public float Shaken(int tree, int rod) => _stands[tree].shaken?[rod] ?? 0f;   // share of its leaves that were shaken or blown off, while it stands at rest
    public WoodTree Tree(int tree) => _stands[tree].tree;                    // null while it stands at rest
    public float Rooting(int tree) => _stands[tree].uproot;                  // the same for its roots
    public bool Uprooted(int tree) { var s = _stands[tree]; return s.tree != null ? s.tree.roots.moved && s.tree.harmed && s.tree.roots.most >= WoodRoots.Harm : s.tip > 0f && s.uproots; }   // its plate has lifted
    public float Danger(int tree) => _stands[tree].danger;                   // stress / strength at its worst joint, last time it was looked at
    // A far tree that tips over: its turn on top of its own. False: it stands.
    public bool Tipped(int tree, out Quaternion turn) { var s = _stands[tree]; turn = WoodMath.FromRotVec(s.tipAxis * s.tip); return s.tip > 0f; }

    // A blow, N s, at a world point: creature, stone, blast. Gives the rod hit, -1: nothing.
    public int Strike(int tree, Vector3 point, Vector3 impulse)
    {
        var t = Wake(tree); if (t == null) return -1; int r = t.Nearest(point, out _); if (r < 0) return -1; t.Rouse(r); float dead = Mathf.Max(t.condition.dead, r < t.shape.count && t.shape.deadRod[r] ? 0.8f : 0f), size = t.rods[r].radius, J = impulse.magnitude;
        // a blow snaps thin wood where it lands; the wind's slow bending, that a green limb rides out, is the rods' business. 220 N s: green to 7 cm, dead to 13
        if (r > 0 && t.rods[r].free == 0 && J > 1.6e5f * size * size * Mathf.Lerp(1f, 0.35f, dead) && t.BreakOf(r) == null && !Fresh(t, r) && MayBreak(t)) { var b = t.Crack(r, Take(), Vector3.zero, 0f, settings); t.eased[r] = 0f; Report(t, b, WoodEventKind.Crack); }
        t.Push(r, t.Held(r, point), impulse); t.jolted = t.age + 1.5f; t.calm = 0f; var on = _stands[tree]; int limb = r < t.shape.count ? t.shape.Limbs.of[r] : 0;
        if (dead < 0.5f && !t.down && !t.fallen && SnowOf(on) * (on.kept?[limb] ?? 1f) > 0.3f) t.freed[limb] = 2f; else Shake(on, r, Mathf.Min(1 + (int)(J / 50f), 6));     // a green limb under snow loses the snow, not its twigs and leaves
        Tell(new WoodEvent { kind = WoodEventKind.Strike, tree = tree, segment = Seg(t, r), point = point, energy = impulse.sqrMagnitude / Mathf.Max(2f * t.rods[r].mass, 1f), radius = t.rods[r].radius }); return r;
    }
    // A blow of p N s at the tip of a sound tree's rod without waking it: would it matter? stress / strength.
    public float Look(int tree, float gust = 1.6f) { var s = _stands[tree]; return s.danger = CheckStand(s, gust); }
    // Fire: share of the radius of this segment's branch that is burnt away. Kept while the tree sleeps.
    public void Weaken(int tree, int segment, float share)
    {
        var s = _stands[tree]; int r = s.shape.rodOf[segment]; if (s.weak == null) s.weak = new float[s.shape.count]; if (share <= s.weak[r]) return; s.weak[r] = Mathf.Min(share, 0.95f); s.tree?.Burn(r, s.weak[r]);
    }
    // Lightning: splits the trunk lengthwise round the point struck. Once: a tree that is split already stays as it is.
    public bool Split(int tree, Vector3 point)
    {
        if (_stands[tree].tree is WoodTree was && was.count > was.shape.count) return false; var t = Wake(tree); if (t == null || t.Toppled || !MayBreak(t)) return false; int r = t.Nearest(point, out _, 0.03f); while (r >= 0 && t.shape.fork[r] && t.rods[r].parent >= 0) r = t.rods[r].parent; if (r < 0 || r >= t.shape.count) return false;
        while (r > 0 && t.shape.segments[t.shape.segmentOf[r]].level > 0 && t.rods[r].parent >= 0 && t.rods[r].parent < t.shape.count) r = t.rods[r].parent;
        uint h = WoodMath.Hash(t.seed, 991u); float top = t.state[r].at.y, low = Mathf.Max(0.9f, top * Mathf.Lerp(0.22f, 0.45f, WoodMath.Hash01(h, 1u))); int i = r; while (t.rods[i].parent >= 0 && t.state[i].at.y > low) i = t.rods[i].parent; if (t.rods[i].parent < 0 && t.state[i].at.y < 0.3f && Higher(t, i) is var on && on >= 0) i = on;
        float a = WoodMath.Hash01(h, 2u) * 6.28f; Vector3 n = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)), best = n; float even = 1e9f;   // the way that shares the limbs most evenly
        for (int k = 0; k < 8; k++) { float b = a + k * Mathf.PI / 8f; var d = new Vector3(Mathf.Cos(b), 0f, Mathf.Sin(b)); float one = 0f; for (int j = i + 1; j < t.shape.count; j++) if (t.shape.fork[j] && !t.shape.fork[t.rods[j].parent < 0 ? 0 : t.rods[j].parent]) one += Mathf.Sign(Vector3.Dot(t.rods[j].axis, d)) * t.rods[j].radius * t.rods[j].radius; one = Mathf.Abs(one); if (one < even) { even = one; best = d; } }
        float leans = 0f; for (int j = i; j < t.shape.count; j++) if (t.rods[j].mass > 0f && t.rods[j].free == 0) leans += t.rods[j].mass * Vector3.Dot(t.state[j].at + t.state[j].turn * t.rods[j].com - t.state[i].at, best); if (leans < 0f) best = -best;   // the half that hangs out the most comes off
        WoodBreak x = Take(), y = Take(); int made = t.Split(i, best, settings, x, y); if (made == 0) { _breaks.Push(x); _breaks.Push(y); return false; }
        foreach (var b in new[] { x, y }) { b.tree = t; for (int k = b.rod, c = 0; c < made; c++) { Vector3 way = t.state[k].turn * best * (b == x ? -1f : 1f); t.Push(k, t.foot + t.state[k].at + t.state[k].turn * t.rods[k].com, way * (t.rods[k].mass * 1.2f)); int up = -1; foreach (int j in Kids(t, k)) if (b == x ? j < t.shape.count && !t.shape.fork[j] : j >= t.shape.count) up = j; if (up < 0) break; k = up; } }
        Tell(new WoodEvent { kind = WoodEventKind.Split, tree = tree, segment = Seg(t, i), point = point, energy = 5e6f, radius = t.rods[i].radius, green = true }); t.calm = 0f; return true;
    }
    // The rod that carries the trunk on from rod i as it stands now, -1: none. The second half of a split trunk (rods from shape.count on, which the shape knows nothing of) is not asked.
    static int Higher(WoodTree t, int i) { int up = -1; foreach (int k in Kids(t, i)) if (k < t.shape.count && !t.shape.fork[k]) up = k; return up; }
    static IEnumerable<int> Kids(WoodTree t, int i) { for (int k = 0; k < t.count; k++) if (t.rods[k].parent == i && t.rods[k].free == 0) yield return k; }

    // The axe: a notch towards way, a cut from behind, a strip left to hinge on.
    public bool Fell(int tree, Vector3 way, float holds = 0.13f)
    {
        way.y = 0f; way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.right; var s = _stands[tree];
        if (Far(s) || Awake() >= settings.mostAwake && s.tree == null) { Tip(s, way); return true; }
        if (s.tree != null && !s.tree.down && s.tree.rods[0].free == 0) foreach (var x in s.tree.breaks) if (x.wound && !x.done) { Topple(s.tree, x, way, 1f); return true; }   // a blast has done most of it
        var t = Wake(tree); if (t == null || t.rods[0].free != 0 || t.Toppled || t.BreakOf(0) != null || !MayBreak(t)) return false; int r = t.Lowest;
        while (t.rods[r].end.magnitude + t.state[r].at.y < 0.45f) { int up = Higher(t, r); if (up < 0) break; r = up; }
        if (t.BreakOf(r) != null) return false; t.Rouse(r);   // one that lost a limb and came to rest again lies frozen until something rouses it
        t.Crack(r, Take(), -way, holds, settings); t.down = true; t.Fell(way); t.calm = 0f; Report(t, t.breaks[t.breaks.Count - 1], WoodEventKind.Crack); return true;
    }
    // A charge that is strong enough (over: how many times) tears the trunk through at its height: long splinters, longer the stronger it is, no saw cut. from: the charge; way: level, away from it. True: it is going down.
    public bool Blast(int tree, Vector3 from, Vector3 way, float over)
    {
        way.y = 0f; way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.right; var s = _stands[tree]; if (s.gone || s.tip > 0f) return false;
        if (Far(s) || Awake() >= settings.mostAwake && s.tree == null) { Tip(s, way); return true; }
        var t = Wake(tree); if (t == null || t.fallen || t.rods[0].free != 0 || t.rods[0].mass <= 0f || t.Toppled || !MayBreak(t)) return false;
        int r = t.Lowest; float y = Mathf.Clamp(from.y - t.foot.y, 0.3f, 0.5f * s.shape.height * s.scale); while (t.PointAt(r, 1f).y - t.foot.y < y) { int up = Higher(t, r); if (up < 0) break; r = up; }
        WoodBreak old = null; for (int k = r; k >= 0; k = t.rods[k].parent) foreach (var x in t.breaks) if (x.rod == k) { if (!x.wound || x.done) return false; old = x; }   // cut or broken already
        if (old != null) { Topple(t, old, way, Mathf.Max(over, 1f)); return true; }
        float low = t.state[r].at.y, len = t.PointAt(r, 1f).y - t.foot.y - low; t.Rouse(r); Topple(t, t.Crack(r, Take(), -way, 0f, settings, Mathf.Clamp01((y - low) / Mathf.Max(len, 0.01f)) * t.rods[r].end.magnitude, Mathf.Max(over, 1f)), way, Mathf.Max(over, 1f)); return true;
    }
    // It goes, by a tear that is there. The kick at the break: all above it starts to turn over its far edge at once, so that the near side gapes in the first frames.
    void Topple(WoodTree t, WoodBreak b, Vector3 way, float over)
    {
        int r = b.rod; t.Rouse(r); if (b.wound) { b.wound = false; b.Take(Mathf.RoundToInt(Mathf.Lerp(7f, 2f, (over - 1f) / 4f))); t.version++; }
        Vector3 hinge = t.state[r].at, spin = Vector3.Cross(Vector3.up, way) * Mathf.Lerp(0.35f, 0.8f, (over - 1f) / 5f); for (int i = 0; i < t.count; i++) { int k = i; while (k != r && k >= 0 && t.rods[k].free == 0) k = t.rods[k].parent; if (k != r) continue; ref WoodState q = ref t.state[i]; q.spin += spin; q.speed += Vector3.Cross(spin, q.at + q.turn * t.rods[i].com - hinge); }
        t.down = true; t.Fell(way); t.calm = 0f; Torn(t, b, way);
    }
    void Torn(WoodTree t, WoodBreak b, Vector3 way) => Tell(new WoodEvent { kind = WoodEventKind.Crack, tree = t.id, segment = Seg(t, b.rod), point = t.ShownAt(b.rod, 0f) - way * (1.6f * b.radius), energy = t.shape.mass, radius = b.radius, green = b.brittle < 0.5f, blast = way });

    // ---- explosions --------------------------------------------------------------------------------------------------
    // m/s that blasts add to the wind at a world point: the mean over the last frame (s).
    public Func<Vector3, float, Vector3> blow;
    public float blastPush = 4f;                                             // how many times its wind a blast is for the limbs: 1 is real, and wood is too stiff to show it
    public float looseWind = 30f;                                            // m/s, the most of it that what is loose or falls feels: the drawn wave lasts a hundred times longer than a real one, and would carry limbs off
    readonly List<int> _near = new List<int>();
    // A blast of so many J. Its wind comes by itself through blow; this readies the trees it will reach: those that feel at least 'from' m/s wake (as many as there is room for, the nearest first), and it tears at the trunks beside it.
    // open: the share that gets to a place past what stands between.
    public void Boom(Vector3 point, float energy, float heave = 0f, float from = 4f, Func<Vector3, float> open = null)
    {
        var w = BlastWind.Of(point, energy, heave, 0f); float far = w.Reach(from); _near.Clear();
        for (int i = 0; i < _stands.Count; i++) { var s = _stands[i]; if (!s.gone && s.tip <= 0f && Away(s, point) < far + (s.tree != null && s.tree.harmed ? s.shape.height * s.scale : 0f)) _near.Add(i); }
        _near.Sort((a, b) => Away(_stands[a], point).CompareTo(Away(_stands[b], point)));
        foreach (int i in _near)
        {
            var s = _stands[i]; if (s.tree != null) Toss(s.tree, point, energy, heave, open); Hurt(i, s, point, energy / Explosion.Stick, heave, open); if (Far(s) || s.tree != null && (s.tree.fallen || s.tree.rods[0].free != 0)) continue;
            var t = Wake(i); if (t == null) continue; if (t.harmed && !t.down) t.Rouse(0); t.calm = 0f; if (w.Speed(Away(s, point)) > 25f) t.jolted = Mathf.Max(t.jolted, t.age + 1.5f);
        }
    }
    static float Away(Stand s, Vector3 p) { Vector3 d = p - s.foot; d.y = 0f; return d.magnitude; }
    // Sticks of dynamite that fell a trunk this thick (m) with this much air between: untamped, laid against it. A slow charge pushes more than it cuts.
    public static float Fells(float across, float gap, float heave) => 5f * Mathf.Pow(across, 1.5f) * (1f + gap * gap / 0.81f) * (1f + 0.7f * heave);

    // The trunk beside a charge: enough, and it goes; less tears its near side open, and the next charge goes on from there.
    void Hurt(int tree, Stand s, Vector3 point, float sticks, float heave, Func<Vector3, float> open)
    {
        if (s.plant.bends) return; float y = point.y - s.foot.y, high = s.shape.height * s.scale, d = Away(s, point); if (y < -0.5f || y > 0.5f * high || d > 12f) return; float cut = Mathf.Clamp(y, 0.6f, 0.5f * high), r = 0f; for (int i = 0, n = 0; i >= 0 && n < 64 && s.shape.still[i].at.y * s.scale <= cut; i = s.shape.next[i], n++) { ref WoodRod k = ref s.shape.rods[i]; r = Mathf.Lerp(k.radius, k.tipRadius, (cut / s.scale - s.shape.still[i].at.y) / Mathf.Max(k.end.magnitude, 0.01f)); } r *= s.scale;
        Vector3 at = new Vector3(s.foot.x, s.foot.y + cut, s.foot.z); float over = sticks / Fells(2f * r, Mathf.Max(0f, d - r), heave); if (over < 0.05f) return; if (open != null) over *= open(at); if (over < 0.05f) return;
        Vector3 way = s.foot - point; way.y = 0f; way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.right; at.y = s.foot.y + Mathf.Max(y, 0.3f);
        WoodBreak old = null; if (s.tree != null) foreach (var b in s.tree.breaks) if (b.wound && !b.done) old = b; if (over + (old?.hurt ?? 0f) >= 1f) { Blast(tree, at, way, Mathf.Max(over, 1f)); return; }
        if (Far(s)) return; var t = Wake(tree); if (t == null || t.down || t.fallen || t.rods[0].free != 0 || t.Toppled || !MayBreak(t)) return;
        if (old != null) { old.hurt += over; t.Rouse(old.rod); old.Take(Mathf.Min(old.left, WoodBreak.Keeps(old.hurt))); t.version++; Torn(t, old, way); return; }
        int rod = t.Lowest; while (t.PointAt(rod, 1f).y < at.y && t.Next(rod) >= 0) rod = t.Next(rod); foreach (var b in t.breaks) if (b.rod < t.shape.count && t.shape.segments[t.shape.segmentOf[b.rod]].level == 0) return;
        float low = t.PointAt(rod, 0f).y, len = t.PointAt(rod, 1f).y - low; t.Rouse(rod); Torn(t, t.Crack(rod, Take(), -way, 0f, settings, Mathf.Clamp01((at.y - low) / Mathf.Max(len, 0.01f)) * t.rods[rod].end.magnitude, over), way);
    }
    // Wood that lies there. The blast pushes it away, a charge on or in the ground throws it up with the earth of its hole, and one close enough breaks it.
    void Toss(WoodTree t, Vector3 point, float energy, float heave, Func<Vector3, float> open)
    {
        float sticks = energy / Explosion.Stick, hole = 1.4f * Mathf.Pow(sticks, 1f / 3f), up = point.y - ground(point.x, point.z), earth = Mathf.Clamp01(1.2f - up / (0.4f * hole)) * Mathf.Clamp01(1.3f + 0.5f * up / hole), g = -gravity.y; int near = -1; float close = 1e9f, place = 0f; bool any = false;
        for (int i = 0; i < t.count; i++)
        {
            int q = t.Root(i); if (t.rods[i].mass <= 0f || t.rods[q].free == 0 && !(t.fallen && t.BreakOf(0) == null)) continue; Vector3 a = t.PointAt(i, 0f), e = t.PointAt(i, 1f) - a; float u = Mathf.Clamp01(Vector3.Dot(point - a, e) / Mathf.Max(e.sqrMagnitude, 1e-6f)), r = t.rods[i].radius, d = Mathf.Max((a + e * u - point).magnitude - r, 0f); if (d > 12f * hole) continue;
            if (d < close && r > 0.03f) { close = d; near = i; place = u * e.magnitude; }
            Vector3 mid = a + 0.5f * e, to = mid - point; float far = Mathf.Max(to.magnitude, 0.05f), m = t.rods[i].mass, share = open != null ? open(mid + Vector3.up * (r + 0.1f)) : 1f; Vector3 v = to / far * Mathf.Min(Explosion.Push(energy, Mathf.Max(d, 0.1f)) * (1f + 0.6f * heave) * share * 1.2f * r * e.magnitude / m, 5f);
            to.y = 0f; float away = to.magnitude / hole; if (earth > 0f && away < 1.2f && mid.y - point.y < 1.5f * hole) v += (Vector3.up + to * (0.5f / hole)) * (earth * Mathf.Sqrt(1.6f * g * hole) * Mathf.Min(1.2f * (1.2f - away), 1f)); if (v.sqrMagnitude < 0.04f) continue;
            t.Rouse(i); t.Push(i, mid, Vector3.ClampMagnitude(v, 12f) * m); any = true;
        }
        if (!any) return; t.calm = t.lull = t.creak = 0f; if (near < 0) return;
        if (t.rods[near].free != 0 || t.rods[near].parent < 0) { near = near < t.shape.count ? t.Next(near) : -1; place = -1f; if (near < 0 || t.rods[near].free != 0) return; }       // its own lower end has no joint
        float over = sticks / Fells(2f * t.rods[near].radius, close, heave); if (over < 1.5f || t.BreakOf(near) != null || Fresh(t, near) || !MayBreak(t)) return; t.Crack(near, Take(), Vector3.zero, 0f, settings, Mathf.Clamp(place, 0.1f, 0.9f * t.rods[near].end.magnitude), over); t.eased[near] = 0f; Report(t, t.breaks[t.breaks.Count - 1], WoodEventKind.Crack);
    }
    // The lab's hand: draws a point of a branch towards a place, never harder than force (N). rod -1: lets go.
    public void Pull(int tree, int rod, Vector3 local, Vector3 to, float force) { var t = rod >= 0 ? Wake(tree) : _stands[tree].tree; if (t == null) return; if (rod >= 0 && t.sway > 0f) { Vector3 p = t.foot + t.state[rod].at + t.state[rod].turn * local; to += p - t.Drawn(rod, p); } t.pulled = rod; t.pullAt = local; t.pullTo = to; t.pullForce = force; if (rod >= 0) { t.Rouse(rod); t.calm = 0f; } }

    public void PullTip(int tree, int rod, Vector3 to, float force) { var t = Wake(tree); if (t != null) Pull(tree, rod, t.rods[rod].end, to, force); }

    // Gives a tree its rods. Null: no room (the budget), or gone.
    public WoodTree Wake(int tree)
    {
        var s = _stands[tree]; if (s.gone || s.tip > 0f) return null; if (s.tree != null) return s.tree; if (Awake() >= settings.mostAwake || mayWake != null && !mayWake(tree)) return null;
        var t = _pool.Count > 0 ? _pool.Pop() : new WoodTree(); t.Set(s.shape, tree, s.foot, s.turn, s.scale, s.seed, s.condition, settings, s.weak, wetness(s.foot), soil(s.foot), s.loosened, s.plant); foreach (int j in s.lost) s.shape.Drop(j, t.start); if (s.shaken != null) { Array.Copy(s.shaken, t.shaken, s.shape.count); t.leafy = 1; } Room(t.rods.Length); t.Balance(gravity, _m, _f); t.tired = 1f; t.Tire(s.tired); t.roots.Cut(s.cut, s.pull, Weight(s)); t.serial = ++_serial; t.Regroup(); s.tree = t; { float lies = SnowOf(s); if (lies > 0f) { t.Hang(s.kept, lies, s.laden.bends, 0f); t.Bend(0f, true); } } trees.Add(t); return t;
    }
    // Back to rest as it grew. Only for trees that broke nothing (or to clear a wreck away).
    public void Sleep(int tree) => Sleep(_stands[tree]);
    void Sleep(Stand s) { if (s.tree == null) return; s.loosened = s.tree.roots.most; s.tired = s.tree.tired; if (s.tree.leafy > 0) { s.shaken ??= new float[s.shape.count]; Array.Copy(s.tree.shaken, s.shaken, s.shape.count); } foreach (var b in s.tree.breaks) { b.tree = null; _breaks.Push(b); } s.tree.breaks.Clear(); trees.Remove(s.tree); _pool.Push(s.tree); s.tree = null; }
    public int Awake() { int n = 0; foreach (var t in trees) if (t.awake > 0) n++; return n; }

    WoodBreak Take() => _breaks.Count > 0 ? _breaks.Pop() : new WoodBreak();
    static int Seg(WoodTree t, int r) => t.shape.segmentOf[r < t.shape.count ? r : t.twin[r]];
    bool Far(Stand s, float share = 1f) => (s.foot - viewer).sqrMagnitude > settings.detailDistance * settings.detailDistance * share * share;
    void Tell(in WoodEvent e) => _events.Add(e);
    void Report(WoodTree t, WoodBreak b, WoodEventKind k) => Tell(new WoodEvent { kind = k, tree = t.id, segment = Seg(t, b.rod), point = t.ShownAt(b.rod, 0f), energy = Mathf.Max(b.energy, 0.5f * t.rods[b.rod].bend * 1e-4f), radius = b.radius, green = b.brittle < 0.5f });
    void Room(int n) { if (_m.Length < n) { _m = new Vector3[n]; _f = new Vector3[n]; _w = new Vector3[n]; _k = new float[n]; _s = new float[n]; _at = new WoodState[n]; _bump = new float[n]; } }

    // ---- load check of a tree at rest: some microseconds, nothing kept ------------------------------------------------
    float CheckStand(Stand s, float gust)
    {
        var h = s.shape; Room(h.count + WoodTree.Spare); Quaternion inv = WoodMath.Conj(s.turn); float top = h.height * s.scale;
        Vector3 w0 = inv * wind(s.foot + Vector3.up * (0.35f * top)), w1 = inv * wind(s.foot + Vector3.up * top);   // the wind low and high in the crown
        for (int i = 0; i < h.count; i++)
        {
            float dead = Mathf.Max(s.condition.dead, h.deadRod[i] ? 0.8f : 0f), k = WoodTree.Strength(h, i, s.seed, dead, s.condition.dry, s.scale, settings, s.plant); float b = s.weak != null ? s.weak[i] : 0f; k *= (1f + (WoodTree.Braced(h, i, s.seed, s.condition.dead, k, s.scale, s.plant) - 1f) * WoodTree.Keeps(b)) * WoodTree.Left(b); if (h.deadRod[i]) k *= WoodTree.Light(s.condition.dry, s.condition.dead) / WoodTree.Light(s.condition.dry, dead);   // Check weighs the whole tree alike, and a dead limb on a living tree is lighter
            _k[i] = k; _w[i] = Vector3.LerpUnclamped(w0, w1, Mathf.Max(0f, (h.still[i].at.y / h.height - 0.35f) / 0.65f));
        }
        float load = SnowOf(s), heavy = 0f; float worst = WoodFast.Check(h.rods, h.still, h.order, h.count, _k, _w, inv * gravity * (s.scale * WoodTree.Light(s.condition.dry, s.condition.dead)), gust * WoodTree.Sail(s.condition.bare, s.condition.dead), _s, _m, _f, s.plant.folds);
        s.uproot = (new Vector2(_m[0].x, _m[0].z).magnitude + s.pull.magnitude * h.mass * -gravity.y) * s.scale * s.scale * s.scale / WoodRoots.Keeps(WoodRoots.Hold(h, s.seed, s.condition.dead, s.scale, wetness(s.foot), soil(s.foot), s.plant), s.cut, s.pull, Weight(s)); if (load > 0f) { for (int i = 0; i < h.count; i++) { float w = Bears(s, i) * load * (s.kept?[h.Limbs.of[i]] ?? 1f); if (w > 0f) heavy = Mathf.Max(heavy, _s[i] + w); } if (heavy < s.tried - 0.2f) s.tried = 0f; if (heavy > 1f && heavy > s.tried + 0.05f) { worst = Mathf.Max(worst, heavy); if (gust > 1.5f) s.tried = heavy; } }      /* snow alone wakes nothing before something breaks */ if (Over(s) > 0f) { s.uproot = Mathf.Max(s.uproot, 1.5f); worst = Mathf.Max(worst, 1f); } return worst;
    }

    // How far the gusts are over the wind in which a long dead tree goes, as a share of it. 0 for the living.
    float Over(Stand s) => s.condition.dead <= 0.5f || s.plant.bends ? 0f : Mathf.Max(0f, wind(s.foot + Vector3.up * (0.8f * s.shape.height * s.scale)).magnitude / 1.5f / Mathf.Max(1f, s.plant.Burnt(s.plant.Goes(s.seed, s.shape.height * s.scale, s.condition.dead), WoodTree.Left(TrunkGone(s)))) - 1f);
    // Share of the radius burnt away where its trunk is thinnest, in the lower part.
    static float TrunkGone(Stand s) { if (s.weak == null) return 0f; float most = 0f; var h = s.shape; for (int i = 0; i < h.count; i++) if (s.weak[i] > most && !h.fork[i] && h.segments[h.segmentOf[i]].level == 0 && h.still[i].at.y < 0.5f * h.height) most = s.weak[i]; return most; }

    // ---- the frame ---------------------------------------------------------------------------------------------------
    public void Step(float dt)
    {
        if (!(dt > 0f)) return;
        _time += dt; for (int i = 0; i < trees.Count; i++) if (trees[i].awake > 0 && !trees[i].fallen) Shed(_stands[trees[i].id]);
        // trees at rest: a few looked at per frame, in turn
        CheckedLast = 0;
        for (int k = 0; k < _stands.Count && CheckedLast < 6; k++)
        {
            _next = (_next + 1) % _stands.Count; var s = _stands[_next]; if (s.gone || s.tip > 0f) continue;
            if (s.tree != null)
            {   // what stands broken or leaning feels a harder wind than the one it came to rest in
                var t = s.tree; if (t.awake > 0 || t.fallen || t.rods[0].free != 0 || t.rods[0].mass <= 0f) continue; CheckedLast++; float u = wind(s.foot + Vector3.up * (0.8f * s.shape.height * s.scale)).magnitude; if (u > Mathf.Max(14f, t.restWind + 6f) && !Far(s) && Awake() < settings.mostAwake) { t.restWind = u; t.Rouse(0); } continue;
            }
            float lies = SnowOf(s); if (s.kept != null && lies > s.snowWas) for (int i = 0; i < s.kept.Length; i++) s.kept[i] += (lies - s.snowWas) / lies * (1f - s.kept[i]); s.snowWas = lies; s.danger = CheckStand(s, 1.6f); CheckedLast++; Shed(s); if (lies > 0f) Slides(_next, s, lies); if (s.tree != null) continue;   // far off, or with no rods left to give, it goes over as one piece (1.42: then as many fall as with rods)
            if (Mathf.Max(s.danger, s.uproot) > settings.wakeAt) { bool room = Awake() < settings.mostAwake; if (!Far(s) && room) Wake(_next); else if (Far(s, 0.4f) && (s.uproot > 1.42f || s.danger > 1.3f && TrunkGoes(s))) Tip(s, s.cut > 0.3f ? s.pull : wind(s.foot + Vector3.up * s.shape.height * s.scale)); }
        }
        foreach (var s in _stands) if (s.tipping) TipStep(s, dt);
        int n = Mathf.Clamp(Mathf.CeilToInt(dt / settings.step - 1e-3f), 1, 4); float h = Mathf.Min(dt / n, settings.step);
        for (int i = trees.Count - 1; i >= 0; i--) if (trees[i].awake > 0) { var t = trees[i]; Surround(t, dt); Still(t); if (!t.down && !t.fallen && t.tired > 0.01f && t.roots.angle < 0.3f) { float over = Over(_stands[t.id]); if (over > 0f) t.Tire(Mathf.Exp(-dt * (t.roots.moved ? 0.9f : Mathf.Min(1.2f + 5f * over, 2.5f)))); } }
        Snows(dt); for (int k = 0; k < n; k++) Substep(h);
        foreach (var t in trees) if (t.sinks > t.sunk && t.rods[0].free != 0) t.Sink(dt, -gravity.y);     // a stump that is no rod
        int lying = 0; for (int i = trees.Count - 1; i >= 0; i--) { var t = trees[i]; if (t.awake > 0) Rest(t, dt); else if (t.harmed && ++lying > settings.mostKept) { WoodTree old = t; foreach (var o in trees) if (o.awake == 0 && o.serial < old.serial) old = o; var s = _stands[old.id]; Sleep(s); s.gone = true; OnCleared?.Invoke(old.id); break; } }
        for (int i = 0; i < _events.Count; i++) OnBreak?.Invoke(_events[i]); _events.Clear();
    }
    public event Action<int> OnCleared;   // the oldest wreck was taken away

    public WoodCondition Condition(int tree) => _stands[tree].condition;

    // Thin twigs come off in any storm, too small to wake anything: the harder the gusts, the more have gone, and a storm that goes on takes one now and then.
    float _time;
    void Shed(Stand s)
    {
        float dt = _time - s.shedLast; s.shedLast = _time; s.shed = Mathf.Max(0f, s.shed - dt / 90f); if (_time < s.shedNext || s.plant.twigs <= 0f || s.shape.twigs.Length == 0 || s.lost.Count >= 80 || Far(s)) return;
        float gust = wind(s.foot + Vector3.up * (0.8f * s.shape.height * s.scale)).magnitude / 1.6f, all = Mathf.Min((gust - s.plant.twigs) * 1.25f * (1f + Mathf.Max(s.condition.dead, s.condition.dry)), 0.15f * s.shape.twigs.Length); if (s.shed + 1f > all) return;
        uint h = WoodMath.Hash(s.seed + 31u, (uint)s.lost.Count * 7u + (uint)(_time * 60f)); int j = s.shape.twigs[(int)(h % (uint)s.shape.twigs.Length)]; s.shedNext = _time + 0.4f + 1.8f * WoodMath.Hash01(h, 5u); if (s.lost.Contains(j)) return; int r = s.shape.rodOf[j]; if (s.tree != null && s.tree.start[j] > 0f) return;
        s.shed += 1f; Drop(s, j);
    }
    // Twigs that a blow knocks off the branch it hits.
    void Shake(Stand s, int rod, int most) { if (s.lost.Count < 120) foreach (int j in s.shape.twigs) if (most > 0 && s.shape.rodOf[j] == rod && !s.lost.Contains(j) && s.tree.start[j] <= 0f) { Drop(s, j); most--; } }
    void Drop(Stand s, int j)
    {
        int r = s.shape.rodOf[j]; s.lost.Add(j); ref ShrubSegment g = ref s.shape.segments[j]; Vector3 p = (g.Pivot - s.shape.segments[s.shape.segmentOf[r]].Pivot) * s.scale;
        if (s.tree != null) { s.shape.Drop(j, s.tree.start); s.tree.version++; p = s.tree.Drawn(r, s.foot + s.tree.state[r].at + s.tree.state[r].turn * (p - s.tree.shift[r])) - s.foot; } else p = Laden(s) ? s.turn * (s.hungAt[r] * s.scale + s.hungTurn[r] * p) : s.turn * (g.Pivot * s.scale);
        OnTwig?.Invoke(new WoodTwig { tree = _stands.IndexOf(s), segment = j, point = s.foot + p, radius = g.axisRadius0.w * s.scale, length = g.Length * 2f * s.scale, needles = s.shape.kind.density < 900f, bare = s.condition.dead > 0.5f || s.shape.deadRod[r] });
    }

    bool TrunkGoes(Stand s) { var h = s.shape; for (int i = 0; i < h.count; i++) if (_s[i] > 1.3f && !h.fork[i] && h.segments[h.segmentOf[i]].level == 0 && h.still[i].at.y < 0.62f * h.height) return true; return false; }

    // Once a frame: the ground and the wind at every rod.
    void Surround(WoodTree t, float dt)
    {
        float swings = 0f, rise = t.lifts > 0f ? 1.2f * dt : 1e6f; t.lifts -= dt;
        for (int k = 0; k < t.awake; k++)
        {
            int i = t.order[k]; ref WoodState s = ref t.state[i]; Vector3 tip = s.at + s.turn * t.rods[i].end, w = t.foot + tip; float reach = Mathf.Max(t.rods[i].pad * 1.5f, 0.5f) + s.speed.magnitude * dt * 2f, y = ground(w.x, w.z);
            t.wind[i] = wind(w) * (t.fallen || t.rods[t.Root(i)].free != 0 ? Mathf.Lerp(0.12f, 1f, (w.y - y) / 8f) : 1f);   // what lies on the ground lies in its shelter
            if (blow != null)
            {
                Vector3 b = blow(w, dt); float u = b.sqrMagnitude; t.Throw(i, b, dt); t.Lean(i, b, dt); swings = Mathf.Max(swings, Mathf.Max(Mathf.Max(t.thrown[i].sqrMagnitude, 0.01f * t.throwing[i].sqrMagnitude), Mathf.Max(600f * t.leant[i].sqrMagnitude, 20f * t.leaning[i].sqrMagnitude))); if (u > 0.01f)
                {
                    t.wind[i] += t.down || t.fallen || t.rods[t.Root(i)].free != 0 ? Vector3.ClampMagnitude(b, looseWind) : b * blastPush; if (u > 25f) t.blasted = t.age + 0.3f; float had = t.shaken[i]; int leaves = t.Blow(i, Mathf.Sqrt(u), dt); if ((int)(t.shaken[i] * 9f) > (int)(had * 9f)) Shake(_stands[t.id], i, 1);
                    if (leaves > 0) OnLeaves?.Invoke(new WoodLeaves { tree = t.id, count = leaves, point = t.Drawn(i, t.foot + s.at + s.turn * t.rods[i].dragAt), speed = s.speed + 0.5f * b, spread = t.rods[i].pad, needles = t.shape.kind.density < 900f, brown = t.condition.dead > 0.5f || t.shape.deadRod[i] });
                }
            }
            if (w.y - y > reach + t.rods[i].end.magnitude) { s.ground = new Vector4(0f, 1f, 0f, y - t.foot.y); continue; }
            const float e = 0.25f; var n = new Vector3(ground(w.x - e, w.z) - ground(w.x + e, w.z), 2f * e, ground(w.x, w.z - e) - ground(w.x, w.z + e)).normalized; s.ground = new Vector4(n.x, n.y, n.z, Mathf.Min(Vector3.Dot(n, new Vector3(tip.x, y - t.foot.y, tip.z)), rise < 1e5f ? s.ground.w + rise : 1e9f));
        }
        t.swings = swings < 1e-6f ? 0f : swings; if (swings > 1e-4f) t.calm = 0f;   // it stays awake until its twigs hang still
        if (t.swings > 0f || t.laden || t.sags) t.Bend(dt); else if (t.sway > 0f) { t.sway = 0f; Array.Clear(t.bent, 0, t.bent.Length); Array.Clear(t.moved, 0, t.moved.Length); }
    }

    void Substep(float h)
    {
        // moving trees push each other, and their own loose pieces
        for (int a = 0; a < trees.Count; a++)
        {
            var A = trees[a]; if (A.awake == 0) continue; Room(A.rods.Length); if (A.group > 1) WoodFast.Meet(A.rods, A.state, A.order, A.awake, A.brokeFrom, A.rods, A.state, A.order, A.awake, Vector3.zero, true, h, 0.02f, _bump);
            for (int b = a + 1; b < trees.Count; b++) { var B = trees[b]; if (B.awake == 0 || (A.foot - B.foot).sqrMagnitude > 3600f) continue; Room(B.rods.Length); WoodFast.Meet(A.rods, A.state, A.order, A.awake, A.brokeFrom, B.rods, B.state, B.order, B.awake, B.foot - A.foot, false, h, 0.02f, _bump); }
        }
        for (int a = 0; a < trees.Count; a++) if (trees[a].awake > 0) One(trees[a], h);
    }

    void One(WoodTree t, float h)
    {
        t.Outside(h, -gravity.y); t.age += h;
        var step = new WoodStep { dt = h, gravity = gravity, root = t.turn, folds = t.plant.folds, groundPush = settings.groundPush, groundGrip = settings.groundGrip };
        t.stress = WoodFast.Step(t.rods, t.state, t.work, t.order, t.awake, t.strength, t.wind, t.share, t.around, t.arounds, step);
        if (t.sinks > t.sunk) t.Sink(h, -gravity.y);
        if (t.roots.Step(t, h, -gravity.y)) { t.calm = 0f; Tell(new WoodEvent { kind = WoodEventKind.Uproot, tree = t.id, segment = 0, point = t.foot - t.roots.way * t.roots.radius, energy = t.shape.mass * 9.81f, radius = t.roots.radius, green = true }); }
        // the fibres of the breaks
        for (int k = 0; k < t.breaks.Count; k++)
        {
            var b = t.breaks[k]; if (b.done || t.quiet[t.Root(b.rod)] < 0f) continue; int p = t.rods[b.rod].parent; int was = b.left; b.Step(ref t.rods[b.rod], ref t.state[b.rod], p >= 0 ? t.state[p].turn : t.turn, p >= 0 ? t.state[p].spin : Vector3.zero, h); if (was - b.left > 0) t.calm = 0f;
            if (b.left == 0) { b.done = true; if (b.peels) for (int j = 0; j < t.count; j++) if (t.Root(j) == t.Root(b.rod) && Under(t, j, b.rod)) t.rods[j].damping = Mathf.Max(t.rods[j].damping, 0.12f);     /* a whole half that lands on its limbs: they give and stay, they are no springs that lift it again */ t.Loosen(b.rod); t.Sort(); t.Regroup(); t.Lost(b.rod); Report(t, b, WoodEventKind.Break); }
        }
        // new breaks: the most strained joint first, not next to a fresh one
        bool brief = t.age < t.blasted && !t.down; float ease = h / (h + (brief ? 0.06f : 0.012f)), stands = brief ? 0.65f : 1f; int cracks = 0;   // a blast is over sooner than wood gives way: what counts is how long it pushes, and for so short a time a joint holds half as much again
        if (t.age < 0.05f) return;
        for (int k = 0; k < t.awake; k++) { int i = t.order[k]; t.eased[i] += (t.share[i] - t.eased[i]) * ease; float had = t.shaken[i]; int leaves = t.Shake(i, h); if (t.down && t.shaken[i] > had && (int)(t.shaken[i] * 9f) > (int)(had * 9f)) Shake(_stands[t.id], i, 1); if (leaves > 0) OnLeaves?.Invoke(new WoodLeaves { tree = t.id, count = leaves, point = t.Drawn(i, t.foot + t.state[i].at + t.state[i].turn * t.rods[i].dragAt), speed = t.state[i].speed, spread = t.rods[i].pad, needles = t.shape.kind.density < 900f, brown = t.condition.dead > 0.5f || t.shape.deadRod[i] }); }
        while (cracks < 3)
        {
            int worst = -1; float most = 1f; bool down = t.down || t.fallen; for (int k = 0; k < t.awake; k++) { int i = t.order[k]; float strain = down || t.rods[t.Root(i)].free != 0 ? t.eased[i] / t.holds[i] : (t.age < t.jolted ? t.eased[i] * stands : t.eased[i] * stands / t.braced[i]) + t.weighs[i]; if (strain > most && t.rods[i].free == 0 && !(i == 0 && t.roots.moved) && !Fresh(t, i) && !(t.count == t.shape.count && t.start[t.shape.segmentOf[i]] > 0f)) { most = strain; worst = i; } }
            if (worst < 0) break; if (!MayBreak(t)) { t.eased[worst] = 0f; break; } var b = t.Crack(worst, Take(), Vector3.zero, 0f, settings); t.eased[worst] = 0f; t.calm = 0f; cracks++; Report(t, b, WoodEventKind.Crack);
        }
    }
    static bool Under(WoodTree t, int j, int rod) { for (; j >= 0; j = t.rods[j].parent) { if (j == rod) return true; if (t.rods[j].free != 0) return false; } return false; }
    bool MayBreak(WoodTree t) => t.breaks.Count > 0 || mayBreak == null || mayBreak(t.id);
    static bool Fresh(WoodTree t, int i)
    {
        foreach (var b in t.breaks) { if (b.rod == i) { if (!b.done) return true; continue; } if (b.since > 0.12f) continue; int p = t.rods[i].parent, q = t.rods[b.rod].parent; if (b.rod == p || q == i || (p >= 0 && (p == q || t.rods[p].parent == b.rod)) || (q >= 0 && t.rods[q].parent == i)) return true; }
        return false;
    }

    // What stands still round the tree: stones, trees at rest, wrecks. A tree at rest that is hit hard wakes.
    void Still(WoodTree t)
    {
        int n = 0; void Put(Vector3 a, Vector3 b, float ra, float rb, int tree, int rod) { if (n == t.around.Length) Array.Resize(ref t.around, Math.Max(2 * n, 64)); t.around[n++] = new WoodCapsule { a = a - t.foot, b = b - t.foot, ra = ra, rb = rb, tree = tree, rod = rod }; }
        Vector3 lo = Vector3.one * 1e9f, hi = -lo; for (int k = 0; k < t.awake; k++) { int i = t.order[k]; Vector3 p = t.state[i].at + t.foot, q = p + t.state[i].turn * t.rods[i].end; lo = Vector3.Min(lo, Vector3.Min(p, q)); hi = Vector3.Max(hi, Vector3.Max(p, q)); } lo -= Vector3.one * 0.5f; hi += Vector3.one * 0.5f;
        bool Near(Vector3 a, Vector3 b) => Mathf.Min(a.x, b.x) < hi.x && Mathf.Max(a.x, b.x) > lo.x && Mathf.Min(a.z, b.z) < hi.z && Mathf.Max(a.z, b.z) > lo.z && Mathf.Min(a.y, b.y) < hi.y && Mathf.Max(a.y, b.y) > lo.y;
        foreach (var c in stones) if (Near(c.a, c.b)) Put(c.a, c.b, c.ra, c.rb, -1, -1);
        foreach (var c in things) if (Near(c.a, c.b)) Put(c.a, c.b, c.ra, c.rb, -1, -1);
        for (int j = 0; j < _stands.Count; j++)
        {
            var s = _stands[j]; if (s.gone || s.tree == t || s.tip > 0f || (s.tree != null && s.tree.awake > 0 && !s.tree.harmed)) continue; float r = (s.shape.height + 12f) * s.scale; if (s.foot.x + r < lo.x || s.foot.x - r > hi.x || s.foot.z + r < lo.z || s.foot.z - r > hi.z) continue;
            if (s.tree == null)
            {
                bool touch = false; for (int i = 0; i < s.shape.count && !touch; i++) { if (s.shape.rods[i].radius < 0.03f) continue; Vector3 p = s.foot + s.turn * (s.shape.still[i].at * s.scale), q = p + s.turn * (s.shape.rods[i].end * s.scale); if (Near(p, q)) touch = Touches(t, p, q, s.shape.rods[i].radius * s.scale + 0.1f); }
                if (touch && Wake(j) == null) for (int i = 0; i < s.shape.count; i++) { if (s.shape.rods[i].radius < 0.05f) continue; Vector3 p = s.foot + s.turn * (s.shape.still[i].at * s.scale), q = p + s.turn * (s.shape.rods[i].end * s.scale); if (Near(p, q)) Put(p, q, s.shape.rods[i].radius * s.scale, s.shape.rods[i].tipRadius * s.scale, j, i); }
            }
            else for (int i = 0; i < s.tree.count; i++) if (s.tree.quiet[s.tree.Root(i)] < 0f && s.tree.rods[i].radius > 0.04f) { Vector3 p = s.foot + s.tree.state[i].at, q = p + s.tree.state[i].turn * s.tree.rods[i].end; if (Near(p, q)) Put(p, q, s.tree.rods[i].radius, s.tree.rods[i].tipRadius, j, i); }
        }
        if (t.group > 1) for (int i = 0; i < t.count; i++) if (t.quiet[t.Root(i)] < 0f && t.rods[i].radius > 0.04f) Put(t.foot + t.state[i].at, t.PointAt(i, 1f), t.rods[i].radius, t.rods[i].tipRadius, t.id, i);
        t.arounds = n;
    }
    static bool Touches(WoodTree t, Vector3 p, Vector3 q, float r)
    {
        p -= t.foot; q -= t.foot; Vector3 lo = Vector3.Min(p, q) - Vector3.one * r, hi = Vector3.Max(p, q) + Vector3.one * r;
        for (int k = 0; k < t.awake; k++) { int i = t.order[k]; if (t.rods[i].radius < 0.02f || t.state[i].speed.sqrMagnitude < 0.16f) continue; /* leaning on a neighbour does not wake it, hitting it does */ Vector3 a = t.state[i].at, b = a + t.state[i].turn * t.rods[i].end; float e = t.rods[i].radius; if (Mathf.Min(a.x, b.x) - e < hi.x && Mathf.Max(a.x, b.x) + e > lo.x && Mathf.Min(a.y, b.y) - e < hi.y && Mathf.Max(a.y, b.y) + e > lo.y && Mathf.Min(a.z, b.z) - e < hi.z && Mathf.Max(a.z, b.z) + e > lo.z) return true; }
        return false;
    }

    // The lowest rod of the trunk that came down.
    static int Foot(WoodTree t) { foreach (var b in t.breaks) if ((b.flat || b.blown) && b.rod < t.shape.count) return b.rod; return 0; }
    // A trunk that landed on its limbs: they carry it for a moment, creak, and give way one by one, the most strained first, until it lies low or none is overloaded. True: not yet at rest.
    const float kLow = 0.9f; const int kCreaks = 16;
    bool Creak(WoodTree t, float dt)
    {
        if (t.creaks >= kCreaks) return false; int foot = Foot(t), root = t.Root(foot); if (t.quiet[root] < 0f) return false; if (_bump[root] < 0.5f) t.creak += dt; if (t.creak < 1.2f) return true; t.creak = 0.7f;
        if (Height(t) < kLow) { t.creaks = kCreaks; return false; }
        int worst = -1; float most = 0.12f; for (int k = 0; k < t.awake; k++) { int i = t.order[k]; if (i >= t.shape.count || t.rods[i].free != 0 || t.rods[i].radius < 0.025f || t.Root(i) != root || t.shape.segments[t.shape.segmentOf[i]].level == 0 || Fresh(t, i) && t.BreakOf(i) == null) continue; float load = t.eased[i]; var open = t.BreakOf(i); if (open != null) { if (open.since < 0.6f) continue; load = t.state[i].torque.magnitude / Mathf.Max(1e-3f, open.full); } if (load > most) { most = load; worst = i; } }
        if (worst < 0 || !MayBreak(t)) { t.creaks = kCreaks; return false; }
        t.creaks++; var torn = t.BreakOf(worst); if (torn != null) { torn.Give(0.5f * most); return true; }     // green wood that only bent so far
        t.strength[worst] *= Mathf.Min(1f, 0.5f * most); var b = t.Crack(worst, Take(), Vector3.zero, 0f, settings); t.eased[worst] = 0f; Report(t, b, WoodEventKind.Crack); return true;
    }
    // m between the ground and the underside of a fallen trunk, its lower two thirds.
    public float Height(WoodTree t)
    {
        int i = Foot(t); float sum = 0f, len = 0f; Vector3 at = t.foot + t.state[i].at; for (int n = 0; i >= 0 && n < 40 && len < 0.6f * t.shape.height * t.scale; n++)
        {
            Vector3 e = t.state[i].turn * t.rods[i].end, m = t.foot + t.state[i].at + 0.5f * e; float l = e.magnitude; sum += l * Mathf.Max(0f, m.y - t.rods[i].radius - ground(m.x, m.z)); len += l; int up = -1; foreach (int k in Kids(t, i)) if (k < t.shape.count && !t.shape.fork[k] && t.rods[k].free == 0) up = k; i = up;
        }
        return len > 0f ? sum / len : 0f;
    }

    // Pieces that lie still are frozen where they are; a whole tree that calms down goes back to rest.
    void Rest(WoodTree t, float dt)
    {
        for (int k = 0; k < t.awake; k++) _bump[t.order[k]] = 0f;
        for (int k = 0; k < t.awake; k++) { int i = t.order[k], r = t.Root(i); ref WoodState s = ref t.state[i]; float v = (s.speed + Vector3.Cross(s.spin, s.turn * (t.rods[i].end - t.rods[i].com))).magnitude; if (v > _bump[r]) _bump[r] = v; }
        if (t.roots.moved && t.roots.angle > (t.condition.dead > 0.5f ? 0.38f : WoodRoots.Down)) t.fallen = true; if (t.roots.moved && t.roots.angle > 0.35f) t.down = true;
        // what is down comes to rest: the last rocking dies away, sooner the longer nothing has broken
        if (!t.fallen) foreach (var b in t.breaks) if (b.rod < t.shape.count && t.shape.segments[t.shape.segmentOf[b.rod]].level == 0) { Vector3 g = t.shape.rods[b.rod].axis; if (Vector3.Dot(t.state[b.rod].turn * g, t.turn * g) < (b.done ? 0.9f : 0.6f)) t.fallen = true; }
       
        bool still = t.pulled < 0; t.lull = still && t.broken == t.version ? t.lull + dt : 0f; t.broken = t.version; float ease = Mathf.Clamp01((t.lull - 1f) * 0.4f), slow = 1f / (1f + 3f * ease * dt);
        if (ease > 0f) for (int k = 0; k < t.awake; k++) { int i = t.order[k], r = t.Root(i); if (_bump[r] < 1.2f && (t.fallen || t.rods[r].free != 0)) { t.state[i].speed *= slow; t.state[i].spin *= slow; } }
        bool changed = false; int prop = t.fallen && Creak(t, dt) ? t.Root(Foot(t)) : -1;
        for (int k = 0; k < t.awake; k++)
        {
            int i = t.order[k]; if (t.Root(i) != i || i == prop) continue; if ((t.felling || t.Peels) && t.rods[i].free == 0) { t.calm = t.quiet[i] = 0f; continue; } bool loose = t.rods[i].free != 0; if (!loose && !t.harmed) { t.calm = _bump[i] < 0.25f && t.stress < 0.8f * settings.wakeAt && t.pulled < 0 ? t.calm + dt : 0f; if (t.calm > 2f && (!evens || Even(_stands[t.id], dt))) { Sleep(_stands[t.id]); return; } continue; }
            if (_bump[i] < (loose || t.fallen ? 0.10f + 0.10f * ease : 0.05f) && t.pulled < 0) { t.quiet[i] += dt; if (t.quiet[i] > (loose || t.fallen ? 0.6f : 1.5f)) { t.quiet[i] = -1f; changed = true; if (i == 0) t.restWind = wind(t.foot + Vector3.up * (0.8f * t.shape.height * t.scale)).magnitude; } } else t.quiet[i] = Mathf.Max(0f, t.quiet[i] - 2f * dt);
        }
        if (changed) t.Sort();
    }

    // ---- far away: the whole tree as one stick on a hinge --------------------------------------------------------------
    public bool Tipping(int tree) => _stands[tree].tipping;
    public void Place(int tree, out Vector3 foot, out Quaternion turn, out float scale) { var s = _stands[tree]; foot = s.foot; turn = s.turn; scale = s.scale; }
    void Tip(Stand s, Vector3 way)
    {
        if (s.tip > 0f || s.tree != null || mayWake != null && !mayWake(_stands.IndexOf(s))) return; way.y = 0f; way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.right; s.tipAxis = Vector3.Cross(Vector3.up, way); s.uproots = s.uproot > 1f && !(s.condition.dead > 0.5f ? s.plant.Snaps(s.seed, s.condition.dead) : TrunkGoes(s)); s.tip = 0.02f; s.tipSpeed = 0.05f; s.tipping = true; float reach = s.shape.height * s.scale * 0.8f; Vector3 p = s.foot + way * reach;
        s.tipEnd = Mathf.PI * 0.5f - Mathf.Atan2(ground(p.x, p.z) - s.foot.y + 0.10f * reach, reach); Tell(new WoodEvent { kind = s.uproots ? WoodEventKind.Uproot : WoodEventKind.Break, tree = _stands.IndexOf(s), segment = 0, point = s.foot, energy = s.shape.mass * 9.81f, radius = s.shape.rods[0].radius * s.scale, green = true });
    }
    void TipStep(Stand s, float dt)
    {
        if (s.sunk < s.sinks) { s.sinkSpeed -= gravity.y * dt; s.sunk = Mathf.Min(s.sunk + s.sinkSpeed * dt, s.sinks); if (s.sunk >= s.sinks) s.sinkSpeed = 0f; }
        s.tipSpeed += dt * (1.5f * -gravity.y / Mathf.Max(s.shape.height * s.scale * 0.75f, 1f) * Mathf.Sin(s.tip) - 0.12f * s.tipSpeed); s.tip += s.tipSpeed * dt;
        if (s.tip > s.tipEnd) { s.tip = s.tipEnd; s.tipSpeed *= -0.12f; if (Mathf.Abs(s.tipSpeed) < 0.03f && s.sunk >= s.sinks) s.tipping = false; }
    }
}
