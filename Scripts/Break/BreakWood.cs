using System.Collections.Generic;
using UnityEngine;

// Falling trees and limbs (Scripts/Wood) and things that break: wood breaks what it lands on, goes on slower, and lies on what holds. Call Step once a frame, after WoodLink.Step (that empties WoodWorld.things).
// Asleep while no tree moves; then only things whose box moving wood is near are looked at.
public sealed class BreakWood
{
    readonly WoodWorld _wood; readonly WoodHits _hits = new WoodHits(); readonly List<WoodHits.Target> _near = new List<WoodHits.Target>(); readonly HashSet<BreakThing> _here = new HashSet<BreakThing>(); float _rest, _look;
    readonly List<(WoodTree tree, Vector3 lo, Vector3 hi)> _moving = new List<(WoodTree, Vector3, Vector3)>();
    struct Lying { public BreakThing thing; public GameObject on; public int tree, rod; } readonly List<Lying> _lying = new List<Lying>();       // wood at rest on them
    sealed class Known { public GameObject of; public WoodHits.Bone[] own; public WoodHits.Target target = new WoodHits.Target(); public int seen; } readonly Dictionary<BreakPart, Known> _known = new Dictionary<BreakPart, Known>(); readonly List<BreakPart> _old = new List<BreakPart>(); int _frame;
    public float Ms { get; private set; } readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
    public BreakWood(WoodWorld wood) { _wood = wood; }

    public void Step(float dt)
    {
        var w = BreakWorld.Instance; if (w == null || !(dt > 0f)) return; if (_lying.Count > 0 && (_look += dt) > 0.2f) { _look = 0f; Watch(w); } if (_wood.Awake() == 0) { if (_near.Count > 0) Leans(); _near.Clear(); _known.Clear(); return; } _watch.Restart(); _near.Clear(); _here.Clear(); _frame++;
        _moving.Clear(); foreach (var t in _wood.trees) if (t.awake > 0 && WoodHits.Box(t, out var lo, out var hi)) _moving.Add((t, lo, hi));
        foreach (var t in w.things)
        {
            if (t == null || t.dead || t.graph == null || !t.gameObject.activeSelf || t.loose && t.weight > 0f && t.weight < 0.3f || !t.Bounds(out var box)) continue; Vector3 from = box.min - Vector3.one * 0.8f, to = box.max + Vector3.one * 0.8f; bool near = false; foreach (var (tree, lo, hi) in _moving) if (lo.x < to.x && hi.x > from.x && lo.y < to.y && hi.y > from.y && lo.z < to.z && hi.z > from.z && WoodHits.Near(tree, from, to)) { near = true; break; } if (!near) continue;
            if (t.shown.Count == 0) { if (t.disguise != null && t.graph.parts.Count == 1) Add(t, t.graph.parts[0], t.disguise); continue; } foreach (var kv in t.shown) if (kv.Value != null) Add(t, kv.Key, kv.Value);
        }
        if (_near.Count > 0)
        {
            _hits.Step(_wood.trees, _near, dt); foreach (var b in _hits.blows) Tell(b); foreach (var g in _near) if (g.bones.Length > 0) foreach (var o in g.bones) if (!o.open) _wood.things.Add(new WoodCapsule { a = o.a, b = o.b, ra = o.r, rb = o.r, tree = -1, rod = -1 });
            if (_hits.Touching && (_rest += dt) > 1.5f) { _rest = 0f; Leans(); }
        }
        if (_frame % 60 == 0) { _old.Clear(); foreach (var kv in _known) if (_frame - kv.Value.seen > 60) _old.Add(kv.Key); foreach (var p in _old) _known.Remove(p); } Ms = Mathf.Lerp(Ms, (float)_watch.Elapsed.TotalMilliseconds, 0.1f);
    }
    void Add(BreakThing t, BreakPart p, GameObject shown)
    {
        if (!_known.TryGetValue(p, out var k)) _known[p] = k = new Known(); if (k.of != shown) { if (t.busy) { if (k.own == null) return; } else { int i = t.graph.parts.IndexOf(p); if (i < 0) return; bool[] own; if (t.graph.count == 0 || t.graph.part == null) { own = new bool[p.count]; for (int c = 0; c < own.Length; c++) own[c] = true; } else own = t.graph.Own(i); k.own = WoodHits.Bones(p, own); k.of = shown; } }
        k.seen = _frame; var g = k.target; g.thing = t; g.part = p; g.loose = t.loose; var b = t.disguise != null ? t.disguise.GetComponent<Rigidbody>() : t.body; g.mass = t.loose && b != null ? b.mass : p.Mass; g.speed = t.loose && b != null && !b.isKinematic ? b.linearVelocity : Vector3.zero; t.Where(out _, out Quaternion q); WoodHits.Place(g, k.own, t.Out(p.at), q * p.turn); if (g.bones.Length > 0) { _near.Add(g); _here.Add(t); }
    }
    void Tell(in WoodHits.Blow b)
    {
        var t = (BreakThing)b.target.thing; if (t == null || t.dead) return; var body = t.disguise != null ? t.disguise.GetComponent<Rigidbody>() : t.body;
        if (t.loose && body != null && !body.isKinematic) { float m = b.mass * body.mass / (b.mass + body.mass); body.AddForceAtPosition(b.way * Mathf.Min(m * b.speed, 20f * body.mass), b.at, ForceMode.Impulse); }
        t.Load(new BreakLoad { kind = BreakLoadKind.Blow, at = b.at, way = b.way, mass = b.mass, speed = b.speed * BreakWorld.Ensure().force, sharp = 1f, soft = b.soft });
    }
    // What it lay on broke: it falls on. It was cut up or taken away: its weight is gone.
    void Watch(BreakWorld w)
    {
        for (int i = _lying.Count - 1; i >= 0; i--)
        {
            var l = _lying[i]; WoodTree tree = null; foreach (var t in _wood.trees) if (t.id == l.tree) tree = t; bool there = tree != null && l.rod < tree.count && tree.rods[l.rod].mass > 0f, holds = l.thing != null && !l.thing.dead && l.on != null; if (there && holds) continue;
            _lying.RemoveAt(i); if (there) { _wood.Pull(l.tree, l.rod, Vector3.zero, tree.PointAt(l.rod, 0f), 0f); _wood.Pull(l.tree, -1, default, default, 0f); } if (l.thing != null && !l.thing.dead) { l.thing.leans.Clear(); w.Ask(l.thing); }
        }
    }
    // What the wood that has come to rest weighs on them: does it hold that?
    void Leans()
    {
        var w = BreakWorld.Instance; foreach (var t in _here) if (t != null) t.leans.Clear(); _lying.RemoveAll(l => l.thing != null && _here.Contains(l.thing));      // what is gone altogether is left to Watch: the wood on it must fall on
        float g = Mathf.Max(-_wood.gravity.y, 1f); foreach (var k in _near) { var t = k.thing as BreakThing; if (t == null || t.dead || t.loose) continue; foreach (var tree in _wood.trees) { float kg = 0f, most = 0f; int rod = 0; Vector3 at = default; for (int i = 0; i < tree.count; i++) { float N = tree.state[i].struck; if (N < 30f || tree.state[i].speed.sqrMagnitude > 1f || !WoodHits.On(k, tree.PointAt(i, 0f), tree.PointAt(i, 1f), tree.rods[i].radius + 0.04f, out var p)) continue; float m = Mathf.Min(N / g, 3000f); kg += m; at += m * p; if (m > most) { most = m; rod = i; } } if (kg > 5f) { t.leans.Add(new BreakRest { at = t.In(at / kg), mass = kg }); _known.TryGetValue(k.part, out var known); _lying.Add(new Lying { thing = t, on = known?.of, tree = tree.id, rod = rod }); } } }
        foreach (var t in _here) if (t != null && !t.dead && t.leans.Count > 0) w.Ask(t);
    }
}
