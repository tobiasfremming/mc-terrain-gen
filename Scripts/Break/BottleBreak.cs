using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// A thrown bottle bursts in the frame of the hit (Bottles.Smash): the patterns are cut beforehand (BottlePattern), here they are put where the bottle was, turned to the true contact, and fly on with its speed.
// Shards are bodies that lie and glint for a while; the finest splinters and the drops are only drawn; the wet mark lies on what was hit. Sets itself up; nothing to add to a scene.
public sealed class BottleBreak : MonoBehaviour
{
    public static bool Full = true;             // false: an empty bottle (SmashLab)
    public static bool Marks = true;            // the wet mark; false as soon as the fuel on the ground draws its own
    public static event Action<Vector3, float> Burst;      // place, m/s: for the sound
    [Tooltip("s a large shard lies there; small ones go sooner.")] public float lies = 70f; [Tooltip("Most shards lying about; the oldest go first.")] public int most = 110;
    static BottleBreak s_i;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)] static void Begin() { Full = Marks = true; Burst = null; Bottles.Smash = Smash; var go = new GameObject("Broken glass"); DontDestroyOnLoad(go); s_i = go.AddComponent<BottleBreak>(); }

    sealed class Made { public BottlePattern of; public Mesh[] mesh, hull; public int next, users; public bool ready, old; public bool asked; public volatile bool baked; }
    struct Lying { public GameObject go; public Rigidbody rb; public Made of; public float until; public bool neck; public MeshRenderer cloth; public float cools; }
    static readonly float[] s_heights = { 0.03f, 0.2f, 0.38f, 0.56f, 0.74f, 0.95f };
    readonly Made[] _ready = new Made[s_heights.Length]; readonly BottlePattern[] _cut = new BottlePattern[s_heights.Length]; readonly bool[] _asked = new bool[s_heights.Length]; readonly List<Made> _all = new List<Made>(); readonly List<Lying> _shards = new List<Lying>(); uint _seed = 11; float _look; bool _wanted; PhysicsMaterial _slip; Material _glass, _wet; MaterialPropertyBlock _block;

    void OnEnable() { GroundMoved.Settled += Moved; s_i = this; Explosion.Happened += Blown; }
    void OnDisable() { GroundMoved.Settled -= Moved; Explosion.Happened -= Blown; if (s_i == this) s_i = null; }
    // Shards, splinters, drops and wet marks away; the next Update takes them.
    public static void Clear() { var b = s_i; if (b == null) return; for (int i = 0; i < b._shards.Count; i++) { var s = b._shards[i]; s.until = -1f; b._shards[i] = s; } for (int i = 0; i < b._grains.Length; i++) b._grains[i].left = 0f; foreach (var w in b._spots) Drop(w); b._spots.Clear(); }
    void OnDestroy() { foreach (var s in _shards) if (s.go != null) Destroy(s.go); foreach (var m in _all) Free(m); foreach (var w in _spots) Drop(w); if (_glass != null) Destroy(_glass); if (_wet != null) Destroy(_wet); if (_slip != null) Destroy(_slip); if (_chip != null) Destroy(_chip); if (_drop != null) Destroy(_drop); }
    static void Free(Made m) { if (m.mesh != null) foreach (var x in m.mesh) if (x != null) Destroy(x); if (m.hull != null) foreach (var x in m.hull) if (x != null) Destroy(x); }

    // ---- beforehand --------------------------------------------------------------------------------------------------------------------

    // One pattern for each height, a new one after each use. Only once there are bottles in the scene.
    void Prepare()
    {
        if (!_wanted) { if (Time.unscaledTime < _look) return; _look = Time.unscaledTime + 0.5f; if (BottleFires.Instance == null) return; _wanted = true; }
        for (int i = 0; i < _ready.Length; i++)
        {
            var m = _ready[i]; if (m != null && m.ready && !m.old || m != null && !m.ready) { if (!m.ready) { Step(m); return; } continue; }
            if (_cut[i] != null) { var n = new Made { of = _cut[i] }; _cut[i] = null; _asked[i] = false; _all.Add(n); _ready[i] = n; Retire(m); continue; }
            if (_asked[i]) continue; _asked[i] = true; int k = i; uint seed = _seed++; ThreadPool.QueueUserWorkItem(_ => { try { Volatile.Write(ref _cut[k], new BottlePattern(s_heights[k], seed)); } catch (Exception e) { Debug.LogException(e); } }); return;
        }
    }
    void Retire(Made m) { if (m != null && m.users == 0) { _all.Remove(m); Free(m); } }
    // A few meshes a frame, then the colliders are cooked on a thread. now: all at once and without the thread.
    static void Step(Made m, bool now = false)
    {
        int n = m.of.shards.Count; m.mesh ??= new Mesh[n]; m.hull ??= new Mesh[n]; for (int many = now ? n : 5; many > 0 && m.next < n; many--, m.next++)
        {
            var s = m.of.shards[m.next]; var a = m.mesh[m.next] = new Mesh { name = "Shard", hideFlags = HideFlags.DontSave }; a.SetVertices(s.look.at); a.SetNormals(s.look.dir); a.SetUVs(0, s.look.rest); a.SetTriangles(s.look.tri, 0); if (s.hull == null) continue; var h = m.hull[m.next] = new Mesh { name = "Shard hull", hideFlags = HideFlags.DontSave }; h.SetVertices(s.hull.at); h.SetTriangles(s.hull.tri, 0);
        }
        if (now || m.next < n) return; if (m.asked) { if (m.baked) m.ready = true; return; } m.asked = true; var ids = new List<int>(); foreach (var h in m.hull) if (h != null) ids.Add(h.GetInstanceID()); ThreadPool.QueueUserWorkItem(_ => { try { foreach (int id in ids) Physics.BakeMesh(id, true); } catch (Exception e) { Listeners.Log(e); } m.baked = true; });
    }

    // ---- the hit ------------------------------------------------------------------------------------------------------------------------------

    static bool Smash(ref BottleBlow b) { if (s_i == null) return false; try { s_i.Do(ref b); return true; } catch (Exception e) { Listeners.Log(e); return false; } }      // whatever fails here: the fuel, the fire and the clearing up after it still come
    void Do(ref BottleBlow b)
    {
        if (!Full) b.litres = 0f; Vector3 n = b.normal.sqrMagnitude > 0.5f ? b.normal.normalized : Vector3.up; b.splash = Bottle.Onward(b.velocity, n); Vector3 own = Quaternion.Inverse(b.turn) * (b.point - b.at); float at = Mathf.InverseLerp(-0.105f, 0.055f, own.y);
        int k = 0; for (int i = 1; i < s_heights.Length; i++) if (Mathf.Abs(s_heights[i] - at) < Mathf.Abs(s_heights[k] - at)) k = i; Made m = null; for (int i = 0; i < _ready.Length; i++) { int j = (k + (i + 1) / 2 * ((i & 1) == 0 ? 1 : -1) + 2 * _ready.Length) % _ready.Length; if (_ready[j] != null && _ready[j].ready) { m = _ready[j]; k = j; break; } }
        if (m == null) { m = _ready[k]; if (m == null) { m = _ready[k] = new Made { of = new BottlePattern(s_heights[k], _seed++) }; _all.Add(m); } if (m.next < m.of.shards.Count) Step(m, true); m.ready = true; }       // never thrown so soon in play: cut it now
        m.old = true; _wanted = true; Look(); float side = Mathf.Atan2(own.z, own.x); if (own.x * own.x + own.z * own.z < 1e-5f) side = 6.2832f * UnityEngine.Random.value; Quaternion turn = b.turn * Quaternion.AngleAxis(-side * Mathf.Rad2Deg, Vector3.up); Vector3 from = b.at + n * 0.004f; float into = Mathf.Max(0f, -Vector3.Dot(b.velocity, n)); Vector3 along = b.velocity + n * into;
        Vector3 eye = b.point + n * 0.01f; float floor = n.y > 0.6f && (b.on != null || b.velocity.sqrMagnitude < 1f) ? b.point.y : Physics.Raycast(eye, Vector3.down, out var h, 20f, ~0, QueryTriggerInteraction.Ignore) ? h.point.y : b.point.y - 20f; bool gentle = b.velocity.sqrMagnitude < 1f;      // cracked by the heat where it lies: it only falls apart
        for (int i = 0; i < m.of.shards.Count; i++)
        {
            var s = m.of.shards[i]; Vector3 p = from + turn * s.middle, r = p - b.point, flat = r - n * Vector3.Dot(r, n); flat = flat.sqrMagnitude > 1e-8f ? flat.normalized : Vector3.zero; float near = Mathf.Exp(-r.magnitude / 0.05f), big = s.neck || s.bottom ? 0.5f : 1f, u = UnityEngine.Random.value, w = UnityEngine.Random.value;
            // on along the surface with most of its speed, apart to the sides, a little back; what is still far from the wall goes on into it and bounces off by itself
            Vector3 v = along * Mathf.Lerp(0.55f, 0.95f, u) + flat * (into * big * (0.10f + 0.30f * near * w + 0.10f * u)) + n * (into * (0.05f + 0.25f * near * w)) - n * (into * 0.45f * Mathf.Clamp01(Vector3.Dot(r, n) / 0.12f)) + 0.4f * Vector3.Cross(b.spin, r) + UnityEngine.Random.insideUnitSphere * (0.03f * into);
            if (gentle) v += flat * UnityEngine.Random.Range(0.1f, 0.35f);
            if (s.size < 0.008f && !s.neck && !s.bottom) { Bit(false, p, v, 1.3f * s.size, floor, UnityEngine.Random.Range(15f, 30f)); continue; } var go = Piece(m, i, p, turn, s, v); m.users++; float stay = s.neck || s.bottom ? 1.5f * lies : lies * Mathf.Clamp(s.size / 0.045f, 0.25f, 1f) * Mathf.Lerp(0.8f, 1.2f, w); var l = new Lying { go = go, rb = go.GetComponent<Rigidbody>(), of = m, until = Time.time + stay, neck = s.neck }; if (s.neck) b.neck = Cloth(go, s, ref l, b.lit); _shards.Add(l);
        }
        // the finest splinters, and what was in it
        for (int i = 0; i < (gentle ? 8 : 46); i++) Bit(false, eye + UnityEngine.Random.insideUnitSphere * 0.02f, along * UnityEngine.Random.Range(0.2f, 1f) + (UnityEngine.Random.insideUnitSphere + 0.5f * n) * (into * 0.35f * UnityEngine.Random.value + 0.4f), UnityEngine.Random.Range(0.002f, 0.007f), floor, UnityEngine.Random.Range(10f, 25f));
        if (b.litres > 0f) { for (int i = 0; i < (gentle ? 12 : 70); i++) { var d = UnityEngine.Random.insideUnitSphere; d -= n * Vector3.Dot(d, n); Bit(true, eye + d * 0.04f, along * UnityEngine.Random.Range(0.3f, 1.05f) + (d * 0.55f + n * (0.3f * UnityEngine.Random.value)) * (into * UnityEngine.Random.value + 0.5f), UnityEngine.Random.Range(0.003f, 0.012f), floor, 3f); } if (Marks) try { Wet(b, n, along); } catch (Exception e) { Listeners.Log(e); } }
        for (int i = 0; i < _shards.Count - most; i++) { var o = _shards[i]; o.until = Mathf.Min(o.until, Time.time + 0.5f); _shards[i] = o; } Vector3 where = b.point; float fast = b.speed; if (Burst != null) foreach (Action<Vector3, float> l in Burst.GetInvocationList()) try { l(where, fast); } catch (Exception x) { Listeners.Log(x); }
    }
    GameObject Piece(Made m, int i, Vector3 p, Quaternion q, BottlePattern.Shard s, Vector3 v)
    {
        var go = new GameObject(s.neck ? "bottle neck" : "shard");      // no DontSave: such things outlive Play, in pink
        go.transform.SetPositionAndRotation(p, q); go.transform.SetParent(transform, true);
        if (m.hull[i] != null) { var c = go.AddComponent<MeshCollider>(); c.convex = true; c.sharedMesh = m.hull[i]; c.sharedMaterial = _slip; } go.AddComponent<MeshFilter>().sharedMesh = m.mesh[i]; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = _glass; r.shadowCastingMode = ShadowCastingMode.Off;
        var rb = go.AddComponent<Rigidbody>(); rb.mass = Mathf.Max(s.mass, 0.004f); rb.centerOfMass = Vector3.zero; rb.interpolation = RigidbodyInterpolation.Interpolate; rb.maxDepenetrationVelocity = 0.5f; rb.maxAngularVelocity = 40f; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; rb.linearDamping = 0.05f; rb.angularDamping = 0.4f; rb.linearVelocity = v; rb.angularVelocity = UnityEngine.Random.insideUnitSphere * Mathf.Min(v.magnitude / Mathf.Max(s.size, 0.02f) * (s.neck || s.bottom ? 0.25f : 0.5f), 32f); return go;
    }
    // The rag stays in the neck. BottleFires puts the flame on the place that is given back.
    Transform Cloth(GameObject neck, BottlePattern.Shard s, ref Lying l, bool lit)
    {
        var tip = new GameObject("cloth fire").transform; tip.SetParent(neck.transform, false); tip.localPosition = Bottle.Cloth - s.middle; if (ItemWorld.Instance == null) return tip; var go = new GameObject("cloth"); go.transform.SetParent(neck.transform, false); go.transform.localPosition = -s.middle; go.AddComponent<MeshFilter>().sharedMesh = BottleMeshes.Cloth; l.cloth = go.AddComponent<MeshRenderer>(); l.cloth.sharedMaterial = ItemWorld.Instance.Material; l.cools = lit ? Time.time + 7f : 0f; Char(l.cloth, lit ? 0.35f : 0.05f, lit ? 480f : 15f); return tip;
    }
    void Char(MeshRenderer r, float black, float heat) { _block ??= new MaterialPropertyBlock(); _block.Clear(); _block.SetVector("_ItemState", new Vector4(black, heat, 0f, 0f)); _block.SetColor("_ItemTint", Color.white); r.SetPropertyBlock(_block); }

    void Look()
    {
        if (_glass != null) return; _glass = new Material(BottleMeshes.Look) { name = "Broken bottle", enableInstancing = true }; _slip = new PhysicsMaterial("Glass") { dynamicFriction = 0.35f, staticFriction = 0.4f, bounciness = 0.32f, bounceCombine = PhysicsMaterialCombine.Maximum, frictionCombine = PhysicsMaterialCombine.Average };
        var s = Shader.Find("MarchingCubes/BreakWet"); if (s != null) _wet = new Material(s) { name = "Wet mark" };
    }

    void Update()
    {
        using var clocked = BlastClock.Of("BottleBreak.Update");
        Prepare(); float now = Time.time; for (int i = _shards.Count - 1; i >= 0; i--)
        {
            var s = _shards[i]; if (s.cloth != null && s.cools > 0f) { float t = Mathf.Clamp01((s.cools - now) / 7f); Char(s.cloth, Mathf.Lerp(0.95f, 0.35f, t), Mathf.Lerp(40f, 480f, Mathf.Sqrt(t))); if (t <= 0f) { s.cools = 0f; _shards[i] = s; } }
            float left = s.until - now; if (s.go != null && left > 0f && s.go.transform.position.y > -4000f) { if (left < 0.5f) s.go.transform.localScale = Vector3.one * Mathf.Max(2f * left, 0.02f); continue; } if (s.go != null) Destroy(s.go); _shards.RemoveAt(i); if (--s.of.users == 0 && s.of.old && Array.IndexOf(_ready, s.of) < 0) { _all.Remove(s.of); Free(s.of); }
        }
        Spots(); Bits();
    }
    void Blown(ExplosionHit e)
    {
        foreach (var s in _shards) { if (s.rb == null) continue; Vector3 w = s.rb.worldCenterOfMass - e.point; float d = w.magnitude; if (d > e.radius) continue; float v = Explosion.Push(e.energy, Mathf.Max(d, 0.1f)) * 0.1f; if (v > 0.3f) s.rb.AddForce((w / Mathf.Max(d, 0.05f) + 0.3f * Vector3.up) * Mathf.Min(v, 18f), ForceMode.VelocityChange); }
        // whole ones near it burst by the push itself and are carried off by it; inside the fireball their fuel catches
        var bottles = BottleFires.Instance; var world = ItemWorld.Instance; if (bottles == null || world == null) return;
        for (int i = world.bodies.Count - 1; i >= 0; i--)
        {
            if (i >= world.bodies.Count) continue; var b = world.bodies[i]; if (b == null || b.item.wick == null) continue; Vector3 at = b.transform.position, w = at - e.point; float d = w.magnitude; if (d > e.radius) continue; float push = Explosion.Push(e.energy, d); if (push < kBursts) continue; push *= Blast.Open(e.point, at, push, b.transform); if (push < kBursts) continue;
            Vector3 way = d > 0.02f ? w / d : Vector3.up; float v = Mathf.Min(push * kArea / Bottle.Mass, 18f); bottles.Broken(b, new BottleBlow { at = at, turn = b.transform.rotation, velocity = b.rb.linearVelocity + v * (way + 0.3f * Vector3.down), spin = b.rb.angularVelocity, point = at - way * Bottle.Wide, normal = Vector3.up, speed = v, lit = d < 1.6f * Mathf.Pow(e.energy / Explosion.Tnt, 1f / 3f) });
        }
    }
    const float kBursts = 180f, kArea = 0.75f * 2f * Bottle.Wide * Bottle.Height;       // N s/m2 that breaks one: as a throw at 3 to 4 m/s does; m2 it is pushed on

    // ---- splinters and drops: only drawn -----------------------------------------------------------------------------------------------------

    struct Grain { public Vector3 at, v, spin; public Quaternion q; public float size, floor, left; public bool wet; } readonly Grain[] _grains = new Grain[260]; int _next, _alive; Mesh _chip, _drop; readonly List<Matrix4x4> _chips = new List<Matrix4x4>(), _drops = new List<Matrix4x4>();
    void Bit(bool wet, Vector3 at, Vector3 v, float size, float floor, float left) { _grains[_next] = new Grain { wet = wet, at = at, v = v, q = UnityEngine.Random.rotation, spin = UnityEngine.Random.insideUnitSphere * 900f, size = size, floor = floor, left = left }; _next = (_next + 1) % _grains.Length; _alive = 1; }
    void Moved(Bounds b) { b.Expand(0.2f); for (int i = 0; i < _grains.Length; i++) if (_grains[i].left > 0f && b.Contains(_grains[i].at) && Physics.Raycast(_grains[i].at + 0.5f * Vector3.up, Vector3.down, out var h, 30f)) _grains[i].floor = h.point.y; for (int i = _spots.Count - 1; i >= 0; i--) if (_spots[i].look != null && b.Intersects(_spots[i].look.bounds)) { Drop(_spots[i]); _spots.RemoveAt(i); } }
    void Bits()
    {
        if (_alive == 0) return; _alive = 0; float dt = Time.deltaTime; _chips.Clear(); _drops.Clear(); Vector3 mid = Vector3.zero; for (int i = 0; i < _grains.Length; i++)
        {
            ref var g = ref _grains[i]; if (g.left <= 0f) continue; _alive++; g.left -= dt; float low = g.floor + 0.001f; if (g.at.y > low || g.v.y > 0.05f) { g.v += Physics.gravity * dt; g.at += g.v * dt; if (!g.wet) g.q = Quaternion.Euler(g.spin * dt) * g.q; if (g.at.y < low) { if (g.wet) { g.left = 0f; continue; } g.at.y = low; g.v = g.v.y < -0.8f ? new Vector3(0.55f * g.v.x, -0.3f * g.v.y, 0.55f * g.v.z) : Vector3.zero; if (g.v == Vector3.zero) g.q = Quaternion.Euler(UnityEngine.Random.Range(-14f, 14f), g.q.eulerAngles.y, UnityEngine.Random.Range(-14f, 14f)); } }
            mid = g.at; float k = g.size * Mathf.Clamp01(3f * g.left); if (!g.wet) _chips.Add(Matrix4x4.TRS(g.at, g.q, Vector3.one * k)); else { float v = g.v.magnitude; _drops.Add(Matrix4x4.TRS(g.at, v > 0.01f ? Quaternion.FromToRotation(Vector3.up, g.v / v) : Quaternion.identity, new Vector3(k, k * (1f + Mathf.Min(0.25f * v, 2.5f)), k))); }
        }
        if (_chip == null) { _chip = Solid("Splinter", new[] { new Vector3(-0.5f, 0f, -0.35f), new Vector3(0.6f, 0f, -0.1f), new Vector3(-0.1f, 0f, 0.5f), new Vector3(0f, 0.16f, 0f), new Vector3(0f, -0.16f, 0f) }, new[] { 0, 3, 1, 1, 3, 2, 2, 3, 0, 0, 1, 4, 1, 2, 4, 2, 0, 4 }, 0.25f); var o = new Vector3[6]; for (int i = 0; i < 6; i++) { o[i] = Vector3.zero; o[i][i / 2] = (i & 1) == 0 ? 0.5f : -0.5f; } _drop = Solid("Drop", o, new[] { 0, 2, 4, 2, 1, 4, 1, 3, 4, 3, 0, 4, 2, 0, 5, 1, 2, 5, 3, 1, 5, 0, 3, 5 }, 0f, true); }
        var rp = new RenderParams(_glass) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = new Bounds(mid, Vector3.one * 80f) }; if (_chips.Count > 0) Graphics.RenderMeshInstanced(rp, _chip, 0, _chips); if (_drops.Count > 0) Graphics.RenderMeshInstanced(rp, _drop, 0, _drops);
    }
    static Mesh Solid(string name, Vector3[] p, int[] t, float edge, bool round = false)
    {
        var l = new BreakLook(); for (int i = 0; i < t.Length; i += 3) { Vector3 a = p[t[i]], b = p[t[i + 1]], c = p[t[i + 2]]; if (Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c) < 0f) { var s = b; b = c; c = s; } l.Flat(a, b, c, edge); } if (round) for (int i = 0; i < l.at.Count; i++) l.dir[i] = l.at[i].normalized;
        var m = new Mesh { name = name, hideFlags = HideFlags.DontSave }; m.SetVertices(l.at); m.SetNormals(l.dir); m.SetUVs(0, l.rest); m.SetTriangles(l.tri, 0); return m;
    }

    // ---- the wet mark ---------------------------------------------------------------------------------------------------------------------------

    sealed class Spot { public GameObject go; public Mesh mesh; public MeshRenderer look; public float born; } readonly List<Spot> _spots = new List<Spot>(); const float kDries = 40f; static readonly int kDry = Shader.PropertyToID("_Dry");
    static readonly WetMark s_mark = new WetMark();
    // It lies on what is there: every point is looked up.
    void Wet(in BottleBlow b, Vector3 n, Vector3 along)
    {
        if (_wet == null) return; Transform on = b.on != null ? b.on.transform : null; var s = s_mark; s.Build(b.point, n, along, b.litres, Under, () => UnityEngine.Random.value, Mathf.PerlinNoise);
        var go = new GameObject("Wet mark"); var mesh = new Mesh { name = "Wet mark", hideFlags = HideFlags.DontSave }; mesh.SetVertices(s.at); mesh.SetNormals(s.normal); mesh.SetColors(s.wet); mesh.SetTriangles(s.tri, 0); mesh.RecalculateBounds(); go.AddComponent<MeshFilter>().sharedMesh = mesh; var look = go.AddComponent<MeshRenderer>(); look.sharedMaterial = _wet; look.shadowCastingMode = ShadowCastingMode.Off; go.transform.SetParent(on != null ? on : transform, true);
        _spots.Add(new Spot { go = go, mesh = mesh, look = look, born = Time.time }); if (_spots.Count > 8) { Drop(_spots[0]); _spots.RemoveAt(0); }
        bool Under(Vector3 p, out Vector3 at, out Vector3 up) { bool hit = Physics.Raycast(p + n * 0.1f, -n, out var h, 0.25f, ~0, QueryTriggerInteraction.Ignore) && Vector3.Dot(h.normal, n) > 0.3f && (h.rigidbody == null || on != null && h.collider.transform.IsChildOf(on)); at = h.point; up = h.normal; return hit; }
    }
    static void Drop(Spot s) { if (s.mesh != null) Destroy(s.mesh); if (s.go != null) Destroy(s.go); }
    void Spots() { for (int i = _spots.Count - 1; i >= 0; i--) { var s = _spots[i]; float t = (Time.time - s.born) / kDries; if (s.go == null || t >= 1f) { Drop(s); _spots.RemoveAt(i); continue; } _block ??= new MaterialPropertyBlock(); _block.Clear(); _block.SetFloat(kDry, t); s.look.SetPropertyBlock(_block); } }
}
