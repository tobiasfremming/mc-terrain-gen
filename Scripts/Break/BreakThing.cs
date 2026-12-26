using System.Collections.Generic;
using UnityEngine;

// Something that can break: a building that stands on the ground (no Rigidbody) or a loose thing. Tell it what happens with Load; all sums run on BreakWorld's thread.
// Each part of it is a child with a visible mesh and one or more convex colliders.
public sealed class BreakThing : MonoBehaviour
{
    public BreakGraph graph; public Rigidbody body; public Vector3 origin;      // origin: where the transform is, in the axes the parts were made in
    [System.NonSerialized] public bool busy, dead, loose; [System.NonSerialized] public float born, quietUntil, weight, wait; [System.NonSerialized] public GameObject disguise;       // disguise: the object it was made from, shown until something breaks
    public readonly List<BreakLoad> loads = new List<BreakLoad>(); public readonly Dictionary<BreakPart, GameObject> shown = new Dictionary<BreakPart, GameObject>(); readonly Dictionary<Rigidbody, Vector3> _on = new Dictionary<Rigidbody, Vector3>(); static readonly List<Rigidbody> s_old = new List<Rigidbody>();
    public BreakPart take; public Vector3 pull; public bool repaint; float _look = -1f;

    public Transform Frame => disguise != null ? disguise.transform : transform;
    // Where it is for the physics: what one sees of a moving thing lags a little behind (interpolation), and colliders are hit where they are.
    public void Where(out Vector3 at, out Quaternion turn) { var b = Body; if (b != null) { at = b.position; turn = b.rotation; } else { var f = Frame; at = f.position; turn = f.rotation; } }
    Rigidbody Body => disguise != null ? _own != null ? _own : _own = disguise.GetComponent<Rigidbody>() : body; Rigidbody _own;
    public Vector3 In(Vector3 world) { Where(out var p, out var q); return origin + BreakMath.Back(q) * (world - p); }
    public Vector3 Out(Vector3 own) { Where(out var p, out var q); return p + q * (own - origin); }
    public Vector3 Way(Vector3 world) { Where(out _, out var q); return BreakMath.Back(q) * world; }
    // A touch is told after the step that made it, the place is from before it.
    Vector3 _p, _v, _w; Quaternion _q; bool _known; void FixedUpdate() { if (!loose) return; Where(out _p, out _q); var b = Body; if (b != null) { _v = b.linearVelocity; _w = b.angularVelocity; } _known = true; }
    BreakWorld.Flight Before => loose && _known ? new BreakWorld.Flight { set = true, at = _p, turn = _q, speed = _v, spin = _w } : default;
    // The part at a place of its own axes (null: none), and whether that is a pane or a pot: thin, and goes as a whole.
    // Asked of what is shown, not of the graph: that may be at work on a thread.
    BreakPart PartAt(Vector3 own)
    {
        if (shown.Count == 0) return graph != null && graph.parts.Count == 1 ? graph.parts[0] : null; BreakPart best = null; float near = 0.15f; foreach (var kv in shown) { if (shown.Count == 1) return kv.Key; Vector3 o = kv.Key.In(own), h = kv.Key.half; float d = new Vector3(Mathf.Max(Mathf.Abs(o.x) - h.x, 0f), Mathf.Max(Mathf.Abs(o.y) - h.y, 0f), Mathf.Max(Mathf.Abs(o.z) - h.z, 0f)).magnitude; if (d >= near && d > 0f) continue; if (kv.Key.CellAt(o) < 0) d += 0.01f; if (d < near) { near = d; best = kv.Key; } } return best;
    }
    static bool Brittle(BreakPart p) => p is BreakPlate && p.whole;
    static float Bendy(BreakPart p) => p == null || p.material is null || BreakWorld.Bend == null ? 0f : p.stuff.bends;
    // The same blow for whoever bends metal. True: taken.
    bool Bent(BreakPart p, Vector3 at, Vector3 way, float impulse, float energy, float sharp, bool blast) { float b = Bendy(p); if (b <= 0f) return false; return BreakWorld.Bend(new BreakBend { thing = this, part = p, at = at, way = way, push = impulse, energy = energy, sharp = Mathf.Max(sharp, 1f), blast = blast }); }
    // A blast on its bending parts. True: there is nothing else to break.
    public bool Bent(ExplosionHit e, float open)
    {
        bool all = shown.Count > 0; if (!all || BreakWorld.Bend == null) return false; s_parts.Clear(); s_parts.AddRange(shown.Keys); foreach (var p in s_parts) { if (Bendy(p) <= 0f) { all = false; continue; } Vector3 own = p.In(In(e.point)), near = Out(p.Out(new Vector3(Mathf.Clamp(own.x, -p.half.x, p.half.x), Mathf.Clamp(own.y, -p.half.y, p.half.y), Mathf.Clamp(own.z, -p.half.z, p.half.z)))), to = near - e.point; if (to.sqrMagnitude < 1e-4f) to = Out(p.at) - e.point; if (to.magnitude > e.radius) { all = false; continue; } float far = Mathf.Max(to.magnitude, 0.05f), area = 4f * p.half.x * p.half.y, push = Explosion.Push(e.energy, Mathf.Max(far, 0.1f)) * (1f + 0.6f * e.heave) * open * area; if (!Bent(p, near, to.normalized, push, 0.5f * push * push / Mathf.Max(p.Mass, 0.01f), 1f, true)) all = false; } return all;
    }

    public static BreakThing Of(Collider c) { if (c == null) return null; var t = c.GetComponentInParent<BreakThing>(); if (t != null) return t; var b = c.GetComponentInParent<Breakable>(); return b != null ? b.thing : null; }
    // World space. It is answered some frames later.
    public void Load(BreakLoad l) { if (dead || graph == null) return; Vector3 at = l.at, way = l.way; l.at = In(at); l.way = Way(way); Take(l, at, way); }
    // The place is kept in its own axes from here on: it may fall and turn while the sums run.
    bool Take(BreakLoad l, Vector3 at, Vector3 way, BreakWorld.Flight? before = null, List<BreakThing> made = null)
    {
        var w = BreakWorld.Ensure(); var on = l.kind == BreakLoadKind.Blow || l.kind == BreakLoadKind.Landing ? PartAt(l.at) : null; if (Bent(on, at, way.normalized, l.kind == BreakLoadKind.Blow ? l.mass * l.speed : l.push, l.kind == BreakLoadKind.Blow ? l.Joules : 0.5f * l.push * l.push / Mathf.Max(weight, 0.1f), l.sharp, false) || !graph.Breaks) return false;
        if (l.kind == BreakLoadKind.Blow && l.Joules > 3f && !busy && Brittle(on)) { if (!before.HasValue) l.given = 0.5f * l.mass * l.speed; loads.Add(l); if (w.Now(this, before ?? default, made)) { w.Puff(at, -way.normalized, 0.02f, on.material); return true; } if (loads.Count == 0) return false; } else loads.Add(l); w.Ask(this); if (l.kind != BreakLoadKind.Blow && l.kind != BreakLoadKind.Landing) return false; float m = l.kind == BreakLoadKind.Blow ? l.mass * l.speed * l.speed : l.push * l.push / Mathf.Max(weight, body != null ? body.mass : 50f), E = 0.5f * m; if (E < 3f) return false;
        // the mark, dust and grit at once, before any sum
        BreakPart p = null; float near = 0.15f; foreach (var kv in shown) { Vector3 o = kv.Key.In(l.at), h = kv.Key.half; o = new Vector3(Mathf.Max(Mathf.Abs(o.x) - h.x, 0f), Mathf.Max(Mathf.Abs(o.y) - h.y, 0f), Mathf.Max(Mathf.Abs(o.z) - h.z, 0f)); if (o.magnitude < near) { near = o.magnitude; p = kv.Key; } } if (p == null) return false;
        float size = BreakGraph.Dented(p, E * Mathf.Max(l.sharp, 1f)); Mark(new BreakResult.Mark { part = p, at = p.Seen(p.In(l.at)), way = BreakMath.Back(p.turn) * l.way, size = size, crack = new Vector4(0f, 0f, 0f, p.stuff.Grain ? 0f : -2f * size), early = true }); Paint(p); w.Puff(at, -way.normalized, size, p.material); return false;
    }

    // ---- where it has been struck: drawn by the shader, in the part's axes, so pieces keep their share of it ------------------------------------

    public readonly Dictionary<BreakPart, List<BreakResult.Mark>> marks = new Dictionary<BreakPart, List<BreakResult.Mark>>(); const int kMost = 6;
    static readonly Vector4[] s_a = new Vector4[kMost], s_b = new Vector4[kMost], s_c = new Vector4[kMost]; static MaterialPropertyBlock s_block; static readonly int kHit = Shader.PropertyToID("_Hit"), kWay = Shader.PropertyToID("_HitWay"), kPlan = Shader.PropertyToID("_HitPlan"), kCount = Shader.PropertyToID("_HitCount");
    void Mark(BreakResult.Mark m)
    {
        if (!marks.TryGetValue(m.part, out var l)) marks[m.part] = l = new List<BreakResult.Mark>(); int same = l.FindIndex(o => (o.at - m.at).sqrMagnitude < 0.25f * m.size * m.size); if (same >= 0) { var o = l[same]; m.size = Mathf.Max(m.size, o.size); if (o.crack.w > 0f && o.crack.w > m.crack.w || m.crack.w <= 0f && o.crack.w < m.crack.w) m.crack = o.crack; l.RemoveAt(same); }
        if (l.Count >= kMost) { int least = 0; for (int i = 1; i < l.Count; i++) if (l[i].size + Mathf.Abs(l[i].crack.w) < l[least].size + Mathf.Abs(l[least].crack.w)) least = i; l.RemoveAt(least); } l.Add(m);
    }
    // What the sums say takes the place of the first guess.
    public void Told(BreakResult r)
    {
        s_done.Clear(); foreach (var kv in marks) if (kv.Value.RemoveAll(m => m.early) > 0) s_done.Add(kv.Key); foreach (var m in r.marks) { var q = m; foreach (var (old, now) in r.swapped) if (q.part == old) q.part = now; Mark(q); if (!s_done.Contains(q.part)) s_done.Add(q.part); } foreach (var p in s_done) Paint(p);
    }
    // A crack that is on its way: seen before the pieces are cut.
    public void Early(BreakResult.Mark[] l) { foreach (var m in l) { var q = m; q.early = true; Mark(q); Paint(q.part); } }
    public bool Bounds(out Bounds b) { b = default; bool any = false; if (disguise != null && disguise.TryGetComponent(out Renderer d)) { b = d.bounds; return true; } foreach (var g in shown.Values) if (g != null && g.TryGetComponent(out Renderer r)) { if (any) b.Encapsulate(r.bounds); else b = r.bounds; any = true; } return any; }
    static readonly List<BreakPart> s_done = new List<BreakPart>();
    // A part that was cut finer round a blow is another one now, but the same thing to look at.
    public void Swap(BreakResult r) { foreach (var (old, now) in r.swapped) { if (shown.TryGetValue(old, out var g)) { shown.Remove(old); shown[now] = g; } if (marks.TryGetValue(old, out var l)) { marks.Remove(old); marks[now] = l; } if (take == old) take = now; } }
    // Marks go on to the pieces, but not the crack along which it parted: that is their edge now.
    public void Inherit(BreakThing from, BreakPart p) { List<BreakResult.Mark> l = null; if (!from.marks.TryGetValue(p, out l) && from.shown.Count == 1) foreach (var o in from.marks.Values) l = o; if (l == null || l.Count == 0) return; l = new List<BreakResult.Mark>(l); for (int i = 0; i < l.Count; i++) { var m = l[i]; if (m.part != p && m.part.whole && m.crack.w > 0.99f * m.part.half.magnitude) { m.crack = Vector4.zero; l[i] = m; } } marks[p] = l; Paint(p); }
    public void Paint(BreakPart p)
    {
        if (!shown.TryGetValue(p, out var g) || g == null || !g.TryGetComponent(out MeshRenderer r) || !marks.TryGetValue(p, out var l)) return; System.Array.Clear(s_a, 0, kMost); System.Array.Clear(s_b, 0, kMost); System.Array.Clear(s_c, 0, kMost);
        for (int i = 0; i < l.Count; i++) { var m = l[i]; s_a[i] = new Vector4(m.at.x, m.at.y, m.at.z, m.size); s_b[i] = new Vector4(m.way.x, m.way.y, m.way.z, m.crack.w < 0f ? -m.crack.w : p.stuff.Grain ? 0f : 4f * m.size); s_c[i] = m.crack.w > 0f ? m.crack : Vector4.zero; }
        s_block ??= new MaterialPropertyBlock(); s_block.Clear(); s_block.SetVectorArray(kHit, s_a); s_block.SetVectorArray(kWay, s_b); s_block.SetVectorArray(kPlan, s_c); s_block.SetFloat(kCount, l.Count); r.SetPropertyBlock(s_block);
    }
    public void Hit(Vector3 at, Vector3 way, float mass, float speed, float sharp = 1f) => Load(new BreakLoad { kind = BreakLoadKind.Blow, at = at, way = way.normalized, mass = mass, speed = speed, sharp = sharp });
    // For fire (heat, charring), rot and water: takes this share of the strength away near a place.
    public void Weaken(Vector3 at, float reach, float share) => Load(new BreakLoad { kind = BreakLoadKind.Weaken, at = at, reach = reach, energy = share });
    // For the wind system: a pressure over the whole thing, N a square metre (about 0.6 v^2). One question each time it is called; call it for strong gusts only.
    public void Wind(Vector3 push) => Load(new BreakLoad { kind = BreakLoadKind.Wind, way = push.normalized, energy = push.magnitude });
    // Pulls a whole part away.
    // way: which way it is pulled, world; left out: away from the middle.
    public void Take(BreakPart p, Vector3 way = default) { if (dead) return; take = p; pull = way; BreakWorld.Ensure().Ask(this); }
    public BreakPart PartOf(Collider c) { foreach (var kv in shown) if (kv.Value != null && c.transform.IsChildOf(kv.Value.transform)) return kv.Key; return null; }

    // What lies on it now. leans: trees, in its axes (BreakWood).
    public readonly List<BreakRest> leans = new List<BreakRest>();
    public void Rests(List<BreakRest> to) { to.AddRange(leans); s_old.Clear(); foreach (var kv in _on) { if (kv.Key == null) { s_old.Add(kv.Key); continue; } if (kv.Key.linearVelocity.sqrMagnitude < 1f) to.Add(new BreakRest { at = In(kv.Value), mass = kv.Key.mass }); } foreach (var b in s_old) _on.Remove(b); }

    public void Touched(Collision c)
    {
        if (dead || c.contactCount == 0) return; var p = c.GetContact(0); for (int i = 1; i < c.contactCount; i++) { var o = c.GetContact(i); if (o.impulse.sqrMagnitude > p.impulse.sqrMagnitude) p = o; } if (!loose && c.rigidbody != null) { _on[c.rigidbody] = p.point; if (c.rigidbody.mass > 25f) _look = Time.time + 1.2f; }
        float push = c.impulse.magnitude, speed = c.relativeVelocity.magnitude, E = 0.5f * push * speed; if (graph == null || !graph.Breaks) return;
        // by a body: its mass and speed, both as they were before the touch. into: the way into this thing
        var by = c.rigidbody; if (by != null && by.isKinematic) by = null; Vector3 into = p.normal, vr = c.relativeVelocity; if (Vector3.Dot(vr, into) < 0f) vr = -vr; float vn = Vector3.Dot(vr, into), own = loose && body != null ? body.mass : 1e9f, mass = by != null ? by.mass * own / (by.mass + own) : own < 1e8f ? own : 0f; var f = Before; Vector3 at = f.set ? origin + BreakMath.Back(f.turn) * (p.point - f.at) : In(p.point), way = f.set ? BreakMath.Back(f.turn) * into : Way(into); var on = speed < 1.5f ? null : PartAt(at); bool thin = Brittle(on); if (!thin && by != null) mass = Mathf.Min(mass, 1.2f * push / Mathf.Max(vn, 0.1f)); if (by != null || thin) E = 0.5f * mass * vn * vn;      // a big thing that touches with one corner brings only a share of its mass, the engine knows which
        if (speed < 1.5f || E < 4f || Time.time < quietUntil || Time.time - born < 0.15f) return; if (loose && graph.count < 2 && !graph.parts[0].whole) return; if (!BreakWorld.Ensure().Room(E)) return;
        quietUntil = Time.time + 0.12f;
        if (mass > 0f && (by != null || thin))
        {
            var b = new BreakLoad { kind = BreakLoadKind.Blow, at = at, way = way, mass = mass, speed = vn, sharp = 1f }; if (!thin) { Take(b, p.point, into); return; }
            // what it costs the one that struck: the energy of the cracks and what it pushes along. On the ground: it slides on, it does not bounce
            float goes = by != null ? Mathf.Sqrt(Mathf.Clamp(1f - on.needs * BreakGraph.Strength / Mathf.Max(E, 1e-3f), 0.15f, 1f)) * by.mass / (by.mass + 0.2f * Mathf.Min(on.Mass, by.mass)) : 0f; if (by != null) b.given = by.mass * vn * (1f - goes); Vector3 was = f.speed + vr; if (by == null) f.speed += into * vn;
            s_made.Clear(); if (!Take(b, p.point, into, f, s_made))
            {   // no time left in this frame, but it will break: neither of them bounces, the pieces come a few frames later from where it was
                if (E < on.needs * BreakGraph.Strength || loads.Count == 0) return; if (loose && body != null && f.set) { body.position = f.at; body.rotation = f.turn; body.linearVelocity = f.speed; body.angularVelocity = f.spin; } if (by != null && shown.TryGetValue(on, out var o)) { by.linearVelocity = was - into * (vn * (1f - goes)); BreakWorld.Ensure().Pass(by.gameObject, o, 0.5f); } return;
            }
            if (by == null) return; by.linearVelocity = was - into * (vn * (1f - goes)); foreach (var o in s_made) if (o != null) BreakWorld.Ensure().Pass(by.gameObject, o.gameObject, 0.5f); return;
        }
        var l = new BreakLoad { kind = BreakLoadKind.Landing, at = p.point, way = p.normal, push = push, sharp = 1f }; if (!loose || !_known) { Load(l); return; } l.at = origin + BreakMath.Back(_q) * (p.point - _p); l.way = BreakMath.Back(_q) * p.normal; Take(l, p.point, p.normal);
    }
    static readonly List<BreakPart> s_parts = new List<BreakPart>(); static readonly List<BreakThing> s_made = new List<BreakThing>();
    public void Left(Collision c) { if (c.rigidbody != null) _on.Remove(c.rigidbody); }
    void OnCollisionEnter(Collision c) { if (loose && graph != null) Touched(c); }
    // something heavy came to rest on it: does it carry that?
    void Update() { if (_look > 0f && Time.time > _look) { _look = -1f; BreakWorld.Ensure().Ask(this); } }
    void OnDestroy() { dead = true; foreach (var kv in shown) Free(kv.Value); }
    public static void Free(GameObject g) { if (g == null) return; if (g.TryGetComponent(out MeshFilter f) && f.sharedMesh != null) Destroy(f.sharedMesh); foreach (var c in g.GetComponents<MeshCollider>()) if (c.sharedMesh != null && !BreakWorld.Shared.Contains(c.sharedMesh)) Destroy(c.sharedMesh); Destroy(g); }
}

// On the colliders of a building: things without a Rigidbody hear of a touch only there.
public sealed class BreakTouch : MonoBehaviour { [System.NonSerialized] public BreakThing thing; void OnCollisionEnter(Collision c) { if (thing != null) thing.Touched(c); } void OnCollisionExit(Collision c) { if (thing != null) thing.Left(c); } }
