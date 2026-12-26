using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// One metal thing: a bar that bends (bar) or a sheet, barrel, pan that takes dents. It is a rigid body between blows and costs nothing then; a blow is worked out on MetalWorld's thread and seen one or two
// frames later, with its colliders. What stands fast has a kinematic Rigidbody, so that it hears of touches too.
public sealed class MetalThing : MonoBehaviour
{
    public MetalBar bar; public MetalSkin skin; [System.NonSerialized] public bool ofHouse; [System.NonSerialized] public int told = -1; [System.NonSerialized] public float hottest = 20f;      // ofHouse: stands for a part of a BreakThing, which tells it of blows (MetalLink); told: the frame of the last blow, so that none counts twice; hottest: degrees C
    public Rigidbody body; public bool stands; [System.NonSerialized] public int blows; [System.NonSerialized] public float bent, deep;      // bent: rad in all; deep: the last dent, m
    internal int stage; internal bool dead; internal float heavy; bool _newMesh, _moved; float _quiet; readonly MetalHit[] _hits = new MetalHit[4], _now = new MetalHit[4]; int _waiting, _count, _pieces; bool _weigh, _blast, _again; Vector3 _blastWay, _blastFrom, _down; int _doing; const int kHit = 1, kBlast = 2, kWeigh = 3, kGlow = 4;
    MetalBar _low, _high; MetalSkin _lowSkin, _highSkin, _scrap; Vector3 _scrapAt, _scrapWay; bool _tornOff;      // what has come off, made on the thread
    Vector3[] _spots; float[] _hot, _now2, _soft, _creep; int _ask; float _asked = -1f, _shownHot = 20f; bool _glow;      // heat: at some places of it (rest axes)
    float _blastPush, _look = -1f; float[] _more; uint _seed;
    Mesh _mesh; readonly List<Transform> _straight = new List<Transform>(); int[] _first, _ids; Mesh[] _hull; MeshCollider[] _solid; Vector3Int _cells; Vector3 _lo, _hi; Vector3[] _far; float[] _reach; bool[] _any; static int[] s_fan; readonly Dictionary<Rigidbody, Vector3> _on = new Dictionary<Rigidbody, Vector3>(); static readonly RaycastHit[] s_met = new RaycastHit[12]; static readonly List<Rigidbody> s_gone = new List<Rigidbody>();

    public static MetalThing Of(Collider c) => c != null ? c.GetComponentInParent<MetalThing>() : null;

    // ---- making -----------------------------------------------------------------------------------------------------------------------

    // Along x. fast: asked with 0 .. 1 along it, true where the ground or a frame holds it (null: a loose bar).
    public static MetalThing Bar(string name, MetalStuff stuff, float length, float high, float wide, bool round, float wall, Vector3 at, Quaternion turn, Transform under, System.Func<float, bool> fast = null)
    {
        var b = new MetalBar(length, high, wide, wall, round, stuff); bool any = false; if (fast != null) for (int i = 0; i < b.n; i++) any |= b.fast[i] = fast((float)i / (b.n - 1)); var t = Begin(name, new MetalShapes().Bar(length, high, wide, round, wall, b.n - 1).Skin(stuff), at, turn, under); t.bar = b; t.Ready(); t.Body(b.mass, any); t.body.centerOfMass = b.Centre(); return t;
    }
    static MetalThing Left(string name, MetalBar b, MetalSkin skin, Transform from, float hot) { var t = Begin(name, skin, from.position, from.rotation, from.parent); t.bar = b; t.Ready(); t.Body(b.mass, b.Fast); t.body.centerOfMass = b.Centre(); t.Warm(hot); return t; }
    void Ready() { _more = new float[bar.n]; _first = new int[11]; _pieces = bar.Straights(_first, 0.3f * Mathf.Min(bar.high, bar.wide)); Straight(); _spots = null; Spots(); }
    // thin, deepest (no dent goes deeper): m. cells: how many convex colliders along x, y and z.
    public static MetalThing Sheet(string name, MetalStuff stuff, MetalShapes shape, float thin, float mass, Vector3Int cells, float deepest, Vector3 at, Quaternion turn, Transform under, bool stands = false) => Sheet(name, shape.Skin(stuff, thin), mass, cells, deepest, at, turn, under, stands);
    static MetalThing Sheet(string name, MetalSkin s, float mass, Vector3Int cells, float deepest, Vector3 at, Quaternion turn, Transform under, bool stands)
    {
        s.deepest = deepest; var t = Begin(name, s, at, turn, under); int n = cells.x * cells.y * cells.z, w = MetalSkin.Corners; t._cells = cells; t._lo = s.lo; t._hi = s.hi; t._far = new Vector3[n * w]; t._reach = new float[n * w]; t._any = new bool[n]; t._hull = new Mesh[n]; t._solid = new MeshCollider[n]; t._ids = new int[n];
        if (s_fan == null) { s_fan = new int[(w - 2) * 3]; for (int i = 0; i < w - 2; i++) { s_fan[3 * i + 1] = i + 1; s_fan[3 * i + 2] = i + 2; } } s.Hulls(cells, t._lo, t._hi, t._far, t._reach, t._any); t.Hulls(); t.Bake(); t.Solid(); t.Body(mass, stands); t.Spots(); return t;
    }
    static MetalThing Begin(string name, MetalSkin skin, Vector3 at, Quaternion turn, Transform under)
    {
        var w = MetalWorld.Ensure(); var go = new GameObject(name) { hideFlags = HideFlags.DontSave }; go.transform.SetParent(under, false); go.transform.SetPositionAndRotation(at, turn); var t = go.AddComponent<MetalThing>(); t.skin = skin; foreach (char c in name) t._seed = t._seed * 31 + c; t._seed &= 0xffff; t._mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave }; t._mesh.MarkDynamic(); t._newMesh = true; t.Show();
        // the surface is a child: a MeshCollider beside a MeshFilter would take its mesh
        var seen = new GameObject("surface") { hideFlags = HideFlags.DontSave }; seen.transform.SetParent(go.transform, false); seen.AddComponent<MeshFilter>().sharedMesh = t._mesh; seen.AddComponent<MeshRenderer>().sharedMaterial = w.LookOf(skin.stuff); w.things.Add(t); return t;
    }
    void Body(float mass, bool fast) { stands = fast; heavy = mass; body = gameObject.AddComponent<Rigidbody>(); body.mass = mass; body.isKinematic = fast; body.maxDepenetrationVelocity = 1f; if (!fast) { body.interpolation = RigidbodyInterpolation.Interpolate; body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative; } _quiet = Time.time + 0.5f; }

    // ---- what happens to it: world space, main thread -------------------------------------------------------------------------------------

    // energy: J. radius, mass: of what struck it. Nothing is pushed here: the engine or the hand has done that.
    public void Hit(Vector3 at, Vector3 way, float energy, float radius, float mass)
    {
        if (energy < 2f || dead) return; blows++; var h = new MetalHit { at = transform.InverseTransformPoint(at), way = transform.InverseTransformDirection(way).normalized, energy = energy, radius = radius, mass = mass };
        if (_waiting < _hits.Length) _hits[_waiting++] = h; else { int least = 0; for (int i = 1; i < _waiting; i++) if (_hits[i].energy < _hits[least].energy) least = i; if (_hits[least].energy < energy) _hits[least] = h; } MetalWorld.Ensure().Wake(this);
    }
    // N s a square metre from a place: a loose bar flies off, one that stands fast bends; a sheet buckles either way.
    public void Blast(Vector3 from, float push)
    {
        Vector3 way = body.worldCenterOfMass - from; float d = way.magnitude; way = d > 1e-3f ? way / d : Vector3.up;
        if (!stands) { Vector3 e = skin.hi - skin.lo; float I = 0.7f * push * Mathf.Max(e.x * e.y, Mathf.Max(e.y * e.z, e.z * e.x)); body.AddForceAtPosition(Vector3.ClampMagnitude(way * I, 15f * heavy) + Vector3.up * Mathf.Min(0.15f * I, 3f * heavy), body.worldCenterOfMass + 0.1f * Random.insideUnitSphere, ForceMode.Impulse); if (bar != null) return; }
        if (_blast && _blastPush > push) return; blows++; _blast = true; _blastFrom = transform.InverseTransformPoint(from); _blastWay = transform.InverseTransformDirection(way); _blastPush = push; MetalWorld.Ensure().Wake(this);
    }
    void OnCollisionEnter(Collision c)
    {
        if (c.contactCount == 0) return; var p = c.GetContact(0); for (int i = 1; i < c.contactCount; i++) { var o = c.GetContact(i); if (o.impulse.sqrMagnitude > p.impulse.sqrMagnitude) p = o; } var r = c.rigidbody; bool free = r != null && !r.isKinematic; if (bar != null && free) { _on[r] = p.point; if (r.mass > 2f) _look = Time.time + 0.6f; }
        float speed = c.relativeVelocity.magnitude, E = 0.5f * c.impulse.magnitude * speed; if (speed < 1.5f || E < 4f || Time.time < _quiet) return; _quiet = Time.time + 0.08f; Vector3 e = c.collider.bounds.extents; Hit(p.point, p.normal, E, Mathf.Clamp(0.35f * Mathf.Min(e.x, Mathf.Min(e.y, e.z)), 0.01f, 0.12f), free ? r.mass : 1e4f);
    }
    void OnCollisionExit(Collision c) { if (c.rigidbody != null) _on.Remove(c.rigidbody); }

    // Before the thread takes it: what stands behind each node, what lies on it. False: nothing to do.
    internal bool Look()
    {
        if (_look > 0f && Time.time > _look) { _look = -1f; _weigh = bar != null; } _doing = 0; if (_hot != null && _glow) System.Array.Copy(_hot, _now2, _hot.Length); _count = _waiting; _waiting = 0; for (int i = 0; i < _count; i++) _now[i] = _hits[i]; if (bar == null) { for (int i = 0; i < _count; i++) _now[i].room = Room(transform.TransformPoint(_now[i].at), transform.TransformDirection(_now[i].way)); return Do(_count > 0 ? kHit : _blast ? kBlast : _glow ? kGlow : 0); } if (_count == 0 && !_blast && !_weigh) return Do(_glow ? kGlow : 0); Do(_count > 0 ? kHit : _blast ? kBlast : kWeigh);
        if (_count > 0) Behind(transform.TransformDirection(_now[0].way)); else if (_blast) Behind(transform.TransformDirection(_blastWay));
        else { Behind(Vector3.down); _down = transform.InverseTransformDirection(Vector3.down); System.Array.Clear(_more, 0, _more.Length); s_gone.Clear(); foreach (var kv in _on) { if (kv.Key == null) s_gone.Add(kv.Key); else if (kv.Key.linearVelocity.sqrMagnitude < 0.5f) _more[bar.Nearest(transform.InverseTransformPoint(kv.Value))] += kv.Key.mass; } foreach (var g in s_gone) _on.Remove(g); }
        return true;
    }
    bool Do(int what) { _doing = what; return what != 0; }
    // How far a sheet can go in before it meets what it lies on.
    float Room(Vector3 at, Vector3 way)
    {
        float free = 1f; int n = Physics.RaycastNonAlloc(at - way * 0.02f, way, s_met, 0.5f, ~0, QueryTriggerInteraction.Ignore); for (int k = 0; k < n; k++) { var c = s_met[k].collider; if (c is CharacterController || c.transform.IsChildOf(transform)) continue; var r = c.attachedRigidbody; if (r == null || r.isKinematic || r.mass > heavy) free = Mathf.Min(free, Mathf.Max(s_met[k].distance - 0.02f - skin.thin - 0.004f, 0f)); } return free;
    }
    void Behind(Vector3 way)
    {
        float half = 0.5f * Mathf.Max(bar.high, bar.wide); for (int i = 0; i < bar.n; i++)
        {
            float free = 1f; int n = Physics.RaycastNonAlloc(transform.TransformPoint(bar.p[i]), way, s_met, half + 1f, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++) { var c = s_met[k].collider; if (c is CharacterController || c.transform.IsChildOf(transform)) continue; var r = c.attachedRigidbody; if (r == null || r.isKinematic || r.mass > 0.5f * bar.mass) free = Mathf.Min(free, Mathf.Max(s_met[k].distance - half, 0f)); } bar.gap[i] = free;
        }
    }

    // ---- on the thread -------------------------------------------------------------------------------------------------------------------

    internal void Solve()
    {
        _moved = _newMesh = _tornOff = false; int had = skin.count, hadTris = skin.tris; Softer();
        if (bar != null)
        {
            for (int i = 0; i < _count; i++) skin.Scar(_now[i].at, 0.4f * _now[i].radius); float gave = 0f; if (_doing == kHit) for (int i = 0; i < _count; i++) gave += bar.Blow(_now[i]); else if (_doing == kBlast) gave = bar.Blast(_blastWay, _blastPush); else if (_doing == kWeigh) { if (_creep != null) bar.soft = _creep; gave = bar.Weigh(_down, _more, hottest > 450f ? 0.02f : 0.05f); bar.soft = _soft; _again = gave > 1e-3f; }
            bent += gave; _moved = gave > 0f; if (_moved) { skin.Follow(bar); _pieces = bar.Straights(_first, 0.3f * Mathf.Min(bar.high, bar.wide)); int torn = bar.Torn(); if (torn >= 0) Part(torn); }
        }
        else { if (_doing == kBlast) { deep = skin.Buckle(_blastFrom, _blastPush, stands ? 1f : 0.7f, _seed++); _moved = deep > 0f; } for (int i = 0; i < _count; i++) { float d = skin.Dent(_now[i], stands ? 0.8f : 0.9f * heavy / Mathf.Max(heavy + _now[i].mass, 1e-3f), _seed++); if (d > 0f) { deep = d; _moved = true; } else skin.Scar(_now[i].at, 0.4f * _now[i].radius); } if (_moved) { skin.Hulls(_cells, _lo, _hi, _far, _reach, _any); float a = skin.Ripped(out _scrapAt); if (a > 0.04f) Scrap(a); } }
        _newMesh = skin.count != had || skin.tris != hadTris;
    }
    // The bar parts: two of its kind with torn ends, each where it was.
    void Part(int torn)
    {
        _low = bar.Rest(torn, true); _high = bar.Rest(torn, false); _lowSkin = End(_low, 1, torn); _highSkin = End(_high, -1, torn + 7); _tornOff = true;
    }
    MetalSkin End(MetalBar b, int end, int seed) { var s = new MetalShapes().Bar(b.length, b.high, b.wide, b.round, b.wall, 2 * (b.n - 1)).Torn(b.length, end, 0.7f * b.step, Mathf.Min(b.high, b.wide), seed).Skin(skin.stuff); s.Follow(b); return s; }
    // What comes out of the hole: a small crumpled piece.
    void Scrap(float a)
    {
        float w = 0.42f * a; _scrap = new MetalShapes().Sheet(1.25f * w, w, skin.thin, 0.22f * w).Skin(skin.stuff, skin.thin); _scrap.finest = 0.1f * w; float k = 0.27f * _scrap.thin * Mathf.Sqrt(skin.stuff.density * skin.stuff.yield * 1.3e6f); _scrap.Buckle(new Vector3(0.1f * w, 0.05f * w, -2f), k, 1f, _seed + 3); _scrapWay = _doing == kBlast ? (_scrapAt - _blastFrom).normalized : _now[0].way; _tornOff = true;
    }

    // ---- heat --------------------------------------------------------------------------------------------------------------------------------

    void Spots()
    {
        if (_spots != null) return; if (bar != null) { int n = Mathf.Clamp(Mathf.CeilToInt(bar.length / 0.15f), 2, 9); _spots = new Vector3[n]; for (int i = 0; i < n; i++) _spots[i] = new Vector3(((i + 0.5f) / n - 0.5f) * bar.length, 0f, 0f); }
        else { var l = new List<Vector3>(); for (int c = 0; c < _any.Length; c++) if (_any[c]) { Vector3 m = default; int w = MetalSkin.Corners; for (int k = 0; k < w; k++) m += _far[c * w + k] / w; l.Add(m); } _spots = l.ToArray(); } _hot = new float[_spots.Length]; _now2 = new float[_spots.Length]; Warm(20f);
    }
    void Warm(float all) { for (int i = 0; i < _hot.Length; i++) _hot[i] = all; hottest = all; }
    Vector3 Spot(int i) { if (bar == null) return transform.TransformPoint(_spots[i]); bar.At(_spots[i], out var p, out _); return transform.TransformPoint(p); }
    // Main thread, now and then. Cold and far from any fire it costs one question. hurry: times as fast as it really warms.
    internal void Heat(float hurry)
    {
        float dt = _asked < 0f ? 0.25f : Mathf.Min(Time.time - _asked, 1f); if (stage > 1) return; _asked = Time.time; int n = _hot.Length; if (hottest < 40f) { _ask = (_ask + 1) % n; if (FireHeat.At(Spot(_ask), true) < 800f) return; }
        float thick = bar == null ? 0.5f * skin.thin : bar.wall > 0f ? bar.wall : 0.25f * Mathf.Min(bar.high, bar.wide), carry = 1f / (skin.stuff.density * 520f * thick), most = 20f, was = hottest; for (int i = 0; i < n; i++) _hot[i] = Warmer(_hot[i], FireHeat.At(Spot(i), true), carry, dt * hurry); float along = bar != null ? Mathf.Min(0.2f, 1.2e-5f * hurry * dt / Mathf.Max(Sq(bar.length / n), 1e-4f)) : 0f;
        for (int i = 0; i < n; i++) { if (i > 0 && along > 0f) { float d = along * (_hot[i] - _hot[i - 1]); _hot[i] -= d; _hot[i - 1] += d; } most = Mathf.Max(most, _hot[i]); } hottest = most;
        if (Mathf.Max(most, was) > 250f && Mathf.Abs(most - _shownHot) > 6f || most > 450f && bar != null) { _shownHot = most; _glow = true; if (bar != null && most > 450f) _look = Time.time; MetalWorld.Ensure().Wake(this); }
    }
    static float Sq(float x) => x * x;
    // Degrees C after dt s in so much heat (W/m2). In the embers it is hotter than what FireHeat, made for wood, says at most. carry: 1 / (J a square metre and degree).
    public static float Warmer(float hot, float heat, float carry, float dt)
    {
        heat *= 1f + 0.7f * Mathf.Clamp01((heat - 20e3f) / 30e3f); for (int i = 0; i < 4; i++) { float K = hot + 273f, out_ = 0.8f * 5.67e-8f * (K * K * K * K - 7.37e9f) + 12f * (hot - 20f) * Mathf.Clamp01(1f - heat / 30e3f), by = (0.8f * heat - out_) * carry * 0.25f * dt, to = hot + by, rest = heat > 1f || hot > 20f ? Mathf.Pow(Mathf.Max(heat / 5.67e-8f + 7.37e9f, 0f), 0.25f) - 273f : 20f; hot = by > 0f ? Mathf.Min(to, Mathf.Max(rest, hot)) : Mathf.Max(to, Mathf.Min(rest, hot)); } return Mathf.Max(hot, 20f);
    }
    // On the thread: what heat has left of its strength, and the glow.
    void Softer()
    {
        if (!_glow || _now2 == null) return; int n = _now2.Length; var s = skin.stuff; if (bar == null) { float most = 20f; for (int i = 0; i < n; i++) most += _now2[i] / n; skin.soft = s.Left(most); }
        else { if (_soft == null || _soft.Length != bar.n) { _soft = new float[bar.n]; _creep = new float[bar.n]; } for (int i = 0; i < bar.n; i++) { float f = Mathf.Clamp((i + 0.5f) / bar.n * n - 0.5f, 0f, n - 1.001f); int k = (int)f; float hot = Mathf.Lerp(_now2[k], _now2[Mathf.Min(k + 1, n - 1)], f - k); _soft[i] = s.Left(hot); _creep[i] = s.Creeps(hot); } bar.soft = _soft; }
        skin.Heat(_spots, _now2, n);
    }

    internal void Bake() { for (int i = 0; i < _ids.Length; i++) if (_any[i]) Physics.BakeMesh(_ids[i], true); }

    // ---- back on the main thread -----------------------------------------------------------------------------------------------------------

    void Show()
    {
        if (_newMesh) { _mesh.Clear(); _mesh.indexFormat = IndexFormat.UInt32; } _mesh.SetVertices(skin.p, 0, skin.count); _mesh.SetNormals(skin.dir, 0, skin.count); _mesh.SetColors(skin.look, 0, skin.count); if (_newMesh) { _mesh.SetUVs(0, skin.rest, 0, skin.count); _mesh.SetIndices(skin.tri, 0, skin.tris, MeshTopology.Triangles, 0, false); } _mesh.bounds = new Bounds(0.5f * (skin.lo + skin.hi), skin.hi - skin.lo); _newMesh = false;
    }
    // True: the thread has colliders to cook.
    internal bool Apply()
    {
        if (_tornOff && bar != null) { Parted(); return false; } Show(); if (!_moved) return false; if (bar == null) { if (_tornOff) { _tornOff = false; Off(); } Hulls(); return true; } Straight(); body.centerOfMass = bar.Centre(); if (!stands) body.WakeUp(); return false;
    }
    internal void Done() { _glow = false; if (_doing == kBlast) _blast = false; else if (_doing == kWeigh) { _weigh = false; if (_again) _look = Time.time + 0.04f; } }
    // This one keeps the end that is held, or the longer one.
    void Parted()
    {
        _tornOff = false; bool low = _low.Fast || !_high.Fast && _low.n >= _high.n; MetalBar mine = low ? _low : _high, other = low ? _high : _low; MetalSkin a = low ? _lowSkin : _highSkin, b = low ? _highSkin : _lowSkin; var o = Left(name, other, b, transform, hottest); Vector3 v = stands ? Vector3.zero : body.linearVelocity, w = stands ? Vector3.zero : body.angularVelocity;
        bar = mine; skin = a; _soft = _creep = null; _newMesh = true; Show(); Ready(); Warm(hottest); if (ofHouse) o.transform.SetParent(MetalWorld.Ensure().transform, true); if (stands && !mine.Fast) Free(Vector3.zero, Vector3.zero); heavy = mine.mass; body.mass = mine.mass; body.centerOfMass = mine.Centre();
        if (!o.stands) { o.body.linearVelocity = v + transform.TransformDirection(_doing == kBlast ? _blastWay : _count > 0 ? _now[0].way : Vector3.zero) * 1.5f; o.body.angularVelocity = w; } _low = _high = null; _lowSkin = _highSkin = null; _on.Clear(); _look = Time.time + 0.1f; Lost?.Invoke(this, o);
    }
    void Off()
    {
        var e = _scrap.hi - _scrap.lo; float m = Mathf.Max(e.x * e.y * _scrap.thin * _scrap.stuff.density, 0.02f); var t = Sheet("scrap", _scrap, m, Vector3Int.one, 0.3f * e.y, transform.TransformPoint(_scrapAt + _scrapWay * 0.05f), transform.rotation * BreakMath.Axes(Vector3.Cross(_scrapWay, Vector3.one * 0.6f), _scrapWay), transform.parent, false); t.Warm(hottest); t.body.linearVelocity = (stands ? Vector3.zero : body.linearVelocity) + transform.TransformDirection(_scrapWay) * (_doing == kBlast ? 9f : 2.5f); t.body.angularVelocity = 8f * Random.insideUnitSphere; _scrap = null;
    }
    // What stood fast falls: the building it was a part of has let it go.
    public void Free(Vector3 speed, Vector3 spin)
    {
        ofHouse = false; transform.SetParent(MetalWorld.Ensure().transform, true); if (bar != null) System.Array.Clear(bar.fast, 0, bar.n); stands = false; body.isKinematic = false; body.interpolation = RigidbodyInterpolation.Interpolate; body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative; body.linearVelocity = speed; body.angularVelocity = spin; _quiet = Time.time + 0.2f;
    }
    public static event System.Action<MetalThing, MetalThing> Lost;      // a bar has parted: what is left, what came off
    void Hulls() { int w = MetalSkin.Corners; for (int i = 0; i < _hull.Length; i++) { if (!_any[i]) continue; if (_hull[i] == null) { _hull[i] = new Mesh { name = "hull", hideFlags = HideFlags.DontSave }; _ids[i] = _hull[i].GetInstanceID(); _hull[i].SetVertices(_far, i * w, w); _hull[i].SetTriangles(s_fan, 0); } else _hull[i].SetVertices(_far, i * w, w); } }
    internal void Solid() { for (int i = 0; i < _hull.Length; i++) { if (!_any[i]) continue; if (_solid[i] == null) { _solid[i] = gameObject.AddComponent<MeshCollider>(); _solid[i].convex = true; } else _solid[i].sharedMesh = null; _solid[i].sharedMesh = _hull[i]; } if (body != null && !stands) body.WakeUp(); }
    void Straight()
    {
        for (int i = 0; i < Mathf.Max(_pieces, _straight.Count); i++)
        {
            if (i >= _straight.Count) { var g = new GameObject("piece") { hideFlags = HideFlags.DontSave }; g.transform.SetParent(transform, false); if (bar.round) g.AddComponent<CapsuleCollider>().direction = 0; else g.AddComponent<BoxCollider>(); _straight.Add(g.transform); }
            var t = _straight[i]; bool on = i < _pieces; if (t.gameObject.activeSelf != on) t.gameObject.SetActive(on); if (!on) continue; int a = _first[i], b = _first[i + 1]; Vector3 d = bar.p[b] - bar.p[a]; float l = d.magnitude; t.localPosition = 0.5f * (bar.p[a] + bar.p[b]); t.localRotation = BreakMath.Axes(d, bar.q[(a + b) / 2] * Vector3.up); if (bar.round) { var c = t.GetComponent<CapsuleCollider>(); c.radius = 0.5f * bar.high; c.height = l; } else t.GetComponent<BoxCollider>().size = new Vector3(l, bar.high, bar.wide);
        }
    }
    void Update() { if (_look > 0f && Time.time > _look && stage == 0) MetalWorld.Ensure().Wake(this); }
    void OnDestroy() { dead = true; if (_mesh != null) Destroy(_mesh); if (_hull != null) foreach (var h in _hull) if (h != null) Destroy(h); if (MetalWorld.Instance != null) MetalWorld.Instance.things.Remove(this); }
}
