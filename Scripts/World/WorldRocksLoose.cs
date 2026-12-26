using System.Collections.Generic;
using UnityEngine;

// Loose rocks you strike or dig free. Untouched they are only drawn (WorldRocks.cs); the one that is touched becomes a thing of its own: it falls, rolls, and goes to pieces by Scripts/Break.
// What was taken away stays away as long as this land stands; the ground you dug is forgotten at the same time.
public sealed partial class WorldRocks
{
    public struct Spot { public float far; public Vector3 at; public (int, int, int) tile; public int i; public StoneForm kind; public SiteGround rock; public uint id; public float size; public Vector3 middle; public Quaternion turn; }
    // A blow: kg, m/s and times a second. A stone of 0.4 to 1 m goes at the first or second, one of 5 m after about ten
    public const float BlowMass = 12f, BlowSpeed = 15f, BlowEvery = 0.45f; public const int MostFree = 80;
    public static float Lasts(StoneForm k) => k == StoneForm.Slab ? 0.03f : 1f;      // a flat stone hit across snaps in two
    public static int Steps(StoneForm k) => 30;

    sealed class Free { public Vector3 half; public GameObject go; public Rigidbody body; public Mesh mesh; public Spot s; public Breakable whole; public readonly List<(Vector3 at, Vector3 way)> blows = new List<(Vector3, Vector3)>(); }
    readonly HashSet<(int, int, int, uint)> _gone = new HashSet<(int, int, int, uint)>(); readonly List<Free> _free = new List<Free>(); readonly Mesh[] _hulls = new Mesh[Kinds * Shapes]; readonly Dictionary<(SiteGround, int), BreakMaterial> _stuffs = new Dictionary<(SiteGround, int), BreakMaterial>(); readonly List<(float when, Vector3 at, float r)> _dug = new List<(float, Vector3, float)>(); Material _plain; float _struck; volatile Big[] _moved = new Big[0];
    public WorldSlides heaps; public BreakMaterial granite, sandstone; public int Loosened => _free.Count;

    // ---- what you look at: the nearest rock before `reach`
    public bool Aim(Vector3 from, Vector3 way, float reach, out Spot spot)
    {
        spot = default; float best = reach; foreach (var kv in _tiles) { var t = kv.Value; if (!t.Shown || t.rocks.Length == 0 || t.box.SqrDistance(from) > reach * reach || !t.box.IntersectRay(new Ray(from, way))) continue; for (int i = 0; i < t.rocks.Length; i++) { ref var r = ref t.rocks[i]; if (r.size <= 0f || (r.at - from).sqrMagnitude > (reach + r.size) * (reach + r.size)) continue; float d = Meets(from - r.at, way, t.src[i].turn, Half(t.src[i])); if (d >= 0f && d < best) { best = d; spot = Of(kv.Key, t, i); } } }
        spot.far = best; spot.at = from + way * best; return spot.size > 0f;
    }
    Spot Of((int, int, int) key, Tile t, int i) { var s = t.src[i]; return new Spot { tile = key, i = i, kind = s.kind, rock = s.rock, id = s.id, size = s.size, middle = s.at, turn = s.turn }; }
    Vector3 Half(in RockScatter.Stone s) => _lib.half[(int)s.kind * Shapes + (int)Shape(s.id)] * s.size;
    // Metres along a ray to an egg round the origin, -1: past it
    public static float Meets(Vector3 from, Vector3 way, Quaternion turn, Vector3 half)
    {
        var b = new Quaternion(-turn.x, -turn.y, -turn.z, turn.w); half *= 0.95f; Vector3 o = Turned(b, from), d = Turned(b, way); o = new Vector3(o.x / half.x, o.y / half.y, o.z / half.z); d = new Vector3(d.x / half.x, d.y / half.y, d.z / half.z); float A = d.sqrMagnitude, B = Vector3.Dot(o, d), C = o.sqrMagnitude - 1f; if (C <= 0f) return 0f; float D = B * B - A * C; if (D < 0f) return -1f; float t = (-B - Mathf.Sqrt(D)) / A; return t >= 0f ? t : -1f;
    }
    static Vector3 Turned(Quaternion q, Vector3 v) { var u = new Vector3(q.x, q.y, q.z); return v + 2f * Vector3.Cross(u, Vector3.Cross(u, v) + q.w * v); }

    // ---- hold the key on a rock: true when there was one, so the ground behind it is left alone
    public bool Strike(Vector3 from, Vector3 way, float reach)
    {
        if (_ground == null || _lib == null) return false; bool body = Physics.Raycast(from, way, out var hit, reach) && hit.rigidbody != null; if (body) reach = hit.distance; bool still = Aim(from, way, reach, out var s); WorldSlides.Spot h = default; bool heaped = heaps != null && heaps.Aim(from, way, still ? s.far : reach, out h); if (!still && !body && !heaped) return false; if (Time.time - _struck < BlowEvery) return true; _struck = Time.time; if ((heaped || still) && !Physics.Raycast(heaped ? h.middle : s.middle, Vector3.down, 300f)) return true;      // just arrived: the ground has no collider yet, the rock would fall through it
        if (heaped) { heaps.Out(h); var f = Take(h); if (h.size > 0.6f) Blow(f, h.at, way); else f.body.AddForceAtPosition((Vector3.up * 2f + way) * f.body.mass, h.at, ForceMode.Impulse); return true; }
        if (still) { var f = Take(s); if (s.size > 0.6f) Blow(f, s.at, way); else if (f != null) f.body.AddForceAtPosition((Vector3.up * 2f + way) * f.body.mass, s.at, ForceMode.Impulse); return true; }      // a small one comes out of the ground first
        foreach (var f in _free) if (f.body == hit.rigidbody) { Blow(f, hit.point, way); return true; } BreakThing.Of(hit.collider)?.Hit(hit.point, way, BlowMass, BlowSpeed, 2f); return true;
    }
    void Blow(Free f, Vector3 at, Vector3 way) { if (f == null) return; if (f.whole == null) { f.whole = f.go.AddComponent<Breakable>(); f.whole.material = Stuff(f.s.rock, f.s.id); f.whole.durable = Lasts(f.s.kind); f.whole.fineness = Steps(f.s.kind); } f.blows.Add((f.go.transform.InverseTransformPoint(at), f.go.transform.InverseTransformDirection(way))); }

    // ---- the ground was dug: what no longer lies on anything falls, a moment later, when the digging is done
    public void Dug(Vector3 at, float r) { if (_dug.Count > 0 && (_dug[_dug.Count - 1].at - at).sqrMagnitude < 0.04f) return; _dug.Add((Time.time + 0.15f, at, r)); }
    void Fall((float when, Vector3 at, float r) d, System.Func<Vector3, float> solid)
    {
        var fall = new List<Spot>(); foreach (var kv in _tiles) { var t = kv.Value; if (t.rocks.Length == 0 || t.box.SqrDistance(d.at) > d.r * d.r) continue; for (int i = 0; i < t.rocks.Length; i++) { ref var r = ref t.rocks[i]; float near = d.r + 0.5f * r.size; if (r.size > 0f && (r.at - d.at).sqrMagnitude < near * near && !Lies(solid, r.at, t.src[i].turn, Half(t.src[i]))) fall.Add(Of(kv.Key, t, i)); } }
        foreach (var s in fall) Take(s);
    }
    // Whether the ground still carries it: at two of five places under it
    public static bool Lies(System.Func<Vector3, float> solid, Vector3 at, Quaternion turn, Vector3 half) { int n = 0; for (int k = 0; k < 5; k++) { var o = k == 0 ? Vector3.zero : new Vector3(k == 1 ? 1f : k == 2 ? -1f : 0f, 0f, k == 3 ? 1f : k == 4 ? -1f : 0f) * 0.5f; var p = at + Turned(turn, new Vector3(o.x * half.x, -half.y * Mathf.Sqrt(1f - o.sqrMagnitude), o.z * half.z)); if (solid(p + Vector3.down * 0.06f) > 0f) n++; } return n >= 2; }

    Free Take(in Spot s)
    {
        if (!_tiles.TryGetValue(s.tile, out var t) || t.rocks[s.i].size <= 0f) return null; t.rocks[s.i].size = 0f; Gone(t, s.i); lock (_lock) _gone.Add((s.tile.Item1, s.tile.Item2, s.tile.Item3, s.id)); if (s.size > kBig) { var middle = s.middle; t.big = t.big.FindAll(b => b.at != middle); Close(); }
        Room(s.middle); var o = new Free { s = s, go = new GameObject($"Loose {s.kind}") { hideFlags = HideFlags.DontSave } };
        o.go.transform.SetPositionAndRotation(s.middle, s.turn); o.mesh = Own(s); o.go.AddComponent<MeshFilter>().sharedMesh = o.mesh; var m = o.go.AddComponent<MeshRenderer>(); m.sharedMaterial = _plain ??= Plain();
        var c = new GameObject("Hull").transform; c.SetParent(o.go.transform, false); c.localScale = Vector3.one * s.size; int shape = (int)s.kind * Shapes + (int)Shape(s.id); if (_hulls[shape] == null) { var r = LooseRocks.Make(s.kind, Shape(s.id) + 1u, 0); _hulls[shape] = new Mesh { name = "Rock hull", hideFlags = HideFlags.HideAndDontSave, vertices = r.points, triangles = r.triangles }; } var k = c.gameObject.AddComponent<MeshCollider>(); k.convex = true; k.sharedMesh = _hulls[shape];
        o.body = o.go.AddComponent<Rigidbody>(); var h = o.half = _lib.half[shape] * s.size; o.body.mass = Mathf.Max(0.5f, 2600f * 4.6f * h.x * h.y * h.z); o.body.maxDepenetrationVelocity = 0.6f; o.body.interpolation = RigidbodyInterpolation.Interpolate; _free.Add(o); return o;
    }
    void Room(Vector3 middle) { if (_free.Count < MostFree) return;int worst = 0; float w = -1f; for (int i = 0; i < _free.Count; i++) { float v = (_free[i].go.transform.position - middle).magnitude / (0.1f + _free[i].s.size); if (v > w) { w = v; worst = i; } } Lose(worst); }
    // One out of a heap: its own shape
    Free Take(in WorldSlides.Spot h)
    {
        Room(h.middle); var s = new Spot { kind = StoneForm.Scree, rock = h.of, id = h.rock.id, size = h.size, middle = h.middle, turn = Quaternion.identity }; var o = new Free { s = s, go = new GameObject("Loose rock") { hideFlags = HideFlags.DontSave } }; o.go.transform.position = h.middle; var r = h.rock; WorldVillages.Lay(ref o.mesh, WorldVillages.Heaped(new List<RockTiles.Rock> { new RockTiles.Rock { points = r.points, normals = r.normals, triangles = r.triangles, id = r.id, kind = r.kind, bedX = r.bedX, bedY = r.bedY } }, h.of, p => 0f)); o.go.AddComponent<MeshFilter>().sharedMesh = o.mesh; o.go.AddComponent<MeshRenderer>().sharedMaterial = _plain ??= Plain(); var k = o.go.AddComponent<MeshCollider>(); k.convex = true; k.sharedMesh = o.mesh;
        o.half = o.mesh.bounds.extents; o.body = o.go.AddComponent<Rigidbody>(); o.body.mass = Mathf.Max(0.5f, 2600f * 4.2f * o.half.x * o.half.y * o.half.z); o.body.maxDepenetrationVelocity = 0.6f; o.body.interpolation = RigidbodyInterpolation.Interpolate; _free.Add(o); return o;
    }
    Material Plain() { var m = new Material(_mat) { name = "Loose rock, taken", hideFlags = HideFlags.HideAndDontSave }; m.DisableKeyword("_LOOSE"); return m; }

    // The rock as a mesh of its own, with the same colour and grain
    static Mesh Own(in Spot s)
    {
        var r = LooseRocks.Make(s.kind, Shape(s.id) + 1u, 2); int n = r.points.Length; var p = new Vector3[n]; var c = new Color[n]; var own = new List<Vector4>(n); var lay = new List<Vector4>(n); var tint = WorldVillages.Tint(s.rock, s.id); tint = new Color(Mathf.Sqrt(Mathf.Clamp01(tint.r)), Mathf.Sqrt(Mathf.Clamp01(tint.g)), Mathf.Sqrt(Mathf.Clamp01(tint.b)));
        for (int i = 0; i < n; i++) { p[i] = r.points[i] * s.size; c[i] = new Color(tint.r, tint.g, tint.b, Mathf.Lerp(0.42f, 1f, Mathf.Clamp01(0.55f + 1.6f * Turned(s.turn, r.points[i]).y + 0.25f * Turned(s.turn, r.normals[i]).y))); own.Add(new Vector4(p[i].x, p[i].y, p[i].z, (int)s.kind + (s.id >> 9 & 255u) / 256f)); lay.Add(new Vector4(0f, 0f, 0f, 1f)); }
        var m = new Mesh { name = "Loose rock", hideFlags = HideFlags.HideAndDontSave, vertices = p, normals = r.normals, colors = c }; m.SetUVs(0, own); m.SetUVs(1, lay); m.triangles = r.triangles; m.RecalculateBounds(); return m;
    }
    // What it is made of, in the colour of its kind: three shades of a rock, not one for each stone
    BreakMaterial Stuff(SiteGround rock, uint id)
    {
        int shade = (int)(TerrainNoise.Hash(id, 5u, 1u) % 3u); var c = WorldVillages.Tint(rock, id); float grey = 0.33f * (c.r + c.g + c.b); shade = grey < 0.22f ? 0 : grey < 0.32f ? 1 : 2; if (_stuffs.TryGetValue((rock, shade), out var o)) return o; var from = rock == SiteGround.Sandstone || rock == SiteGround.DesertRock ? sandstone : granite; o = from != null ? UnityEngine.Object.Instantiate(from) : BreakMaterial.Make(rock == SiteGround.Sandstone || rock == SiteGround.DesertRock ? "Sandstone" : "Granite"); o.name = $"{rock} {shade}"; o.hideFlags = HideFlags.HideAndDontSave; o.tint = c.gamma; return _stuffs[(rock, shade)] = o;
    }

    // ---- once a frame
    public void Step(System.Func<Vector3, float> solid)
    {
        if (solid != null) for (int i = _dug.Count - 1; i >= 0; i--) if (Time.time >= _dug[i].when) { var d = _dug[i]; _dug.RemoveAt(i); Fall(d, solid); }
        if (_free.Count == 0) { if (_moved.Length > 0) _moved = new Big[0]; return; } var big = new List<Big>(); for (int i = _free.Count - 1; i >= 0; i--)
        {
            var f = _free[i]; if (f.go == null || !f.go.activeSelf || f.go.transform.position.y < f.s.middle.y - 200f) { Lose(i); continue; }      // to pieces: they are BreakWorld's now
            if (f.s.size > kBig) big.Add(new Big { at = f.go.transform.position, turn = f.go.transform.rotation, half = f.half });
            if (f.blows.Count > 0 && f.whole.thing != null && f.whole.thing.graph != null) { foreach (var (at, way) in f.blows) f.whole.thing.Hit(f.go.transform.TransformPoint(at), f.go.transform.TransformDirection(way), BlowMass, BlowSpeed, 2f); f.blows.Clear(); }
        }
        _moved = big.ToArray();
    }
    void Lose(int i) { var f = _free[i]; _free.RemoveAt(i); if (f.go != null) UnityEngine.Object.Destroy(f.go); UnityEngine.Object.Destroy(f.mesh); }
    void Forget() { while (_free.Count > 0) Lose(_free.Count - 1); _dug.Clear(); _moved = new Big[0]; lock (_lock) _gone.Clear(); }
    void EndLoose() { Forget(); foreach (var m in _hulls) if (m != null) UnityEngine.Object.Destroy(m); foreach (var m in _stuffs.Values) UnityEngine.Object.Destroy(m); if (_plain != null) UnityEngine.Object.Destroy(_plain); }
}
