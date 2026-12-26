using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The heaps of RockSlides round you: real piles of RockTiles, in squares of 10 m. Close by every rock is fine, further off plainer, far off fewer and bigger ones. Made on a thread, the nearest first.
// A rock of a heap can be struck: it comes out (WorldRocks makes it a thing of its own) and its square is made anew without it.
public sealed class WorldSlides : IDisposable
{
    public const float Square = 10f, Reach = 900f; const int kGrid = 25; static readonly float[] kUntil = { 9f, 45f, 170f, Reach }; static readonly int[] kDetail = { 2, 1, 0, 0 };
    public sealed class Made { public WorldVillages.Data look; public List<RockTiles.Rock> rocks; public float[] top; public Mesh done; }
    sealed class Part { public RockSlides.Slide s; public float x, z; public Vector3 middle; public Mesh mesh; public int level = -1, asked = -1, doneLevel; public Made made, done; public GameObject solid; public bool anew; }
    sealed class Heap { public RockSlides.Slide s; public Vector3 at; public Part[] parts; }
    readonly Material _mat; readonly List<Heap> _heaps = new List<Heap>(); readonly HashSet<(uint, uint)> _gone = new HashSet<(uint, uint)>(); readonly List<Part> _todo = new List<Part>(); readonly object _lock = new object(); Thread _work; volatile bool _over; volatile string _wrong; volatile Part[] _near = new Part[0]; volatile List<RockSlides.Slide> _found; WorldGround _ground; RockSlides _slides; Vector3 _you, _looked = Vector3.one * 1e9f; bool _look;
    public string Wrong => _wrong; public int Rocks { get; private set; } public int Triangles { get; private set; }

    public WorldSlides(Shader stone, Texture2DArray relief) { _mat = new Material(stone) { name = "Rock heaps", hideFlags = HideFlags.HideAndDontSave }; if (relief != null) _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", relief != null ? 1f : 0f); _work = new Thread(Work) { IsBackground = true, Name = "Rock heaps", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); }
    public void Stand(WorldGround g, RockSlides slides) { Leave(); lock (_lock) { _ground = g; _slides = slides; } }
    public void Leave() { lock (_lock) { _todo.Clear(); _ground = null; _slides = null; _found = null; _look = false; _gone.Clear(); } foreach (var h in _heaps) Drop(h); _heaps.Clear(); _near = new Part[0]; _looked = Vector3.one * 1e9f; }
    static void Drop(Heap h) { foreach (var p in h.parts) Drop(p); }
    static void Drop(Part p) { if (p.mesh != null) UnityEngine.Object.Destroy(p.mesh); if (p.solid != null) { UnityEngine.Object.Destroy(p.solid.GetComponent<MeshCollider>().sharedMesh); UnityEngine.Object.Destroy(p.solid); } p.mesh = null; p.solid = null; p.made = null; }

    static int Level(float away, int now) { for (int i = 0; i < kUntil.Length; i++) if (away < kUntil[i] * (now >= 0 && now <= i ? 1.15f : 1f)) return i; return -1; }
    public void Draw(Vector3 you)
    {
        if (_ground == null || _wrong != null) return; _you = you; if ((you - _looked).sqrMagnitude > 1600f) { _looked = you; lock (_lock) { _look = true; Monitor.PulseAll(_lock); } }
        var found = _found; if (found != null)
        {
            _found = null; for (int i = _heaps.Count - 1; i >= 0; i--) if (!found.Contains(_heaps[i].s)) { lock (_lock) _todo.RemoveAll(p => p.s == _heaps[i].s); Drop(_heaps[i]); _heaps.RemoveAt(i); }
            foreach (var s in found) if (!_heaps.Exists(h => h.s == s)) { var l = new List<Part>(); int r = Mathf.CeilToInt(s.reach / Square); for (int j = -r; j < r; j++) for (int i = -r; i < r; i++) { float x = i * Square, z = j * Square, m = x + 0.5f * Square, n = z + 0.5f * Square, y = 0f, best = 1e9f; for (int k = 0; k < s.line.Length; k++) { float d = (s.line[k] - new Vector2(m, n)).magnitude - 1.4f * s.wide[k]; if (d < best) { best = d; y = s.y[k]; } } if (best < 0.75f * Square) l.Add(new Part { s = s, x = x, z = z, middle = new Vector3((float)(s.x - _ground.x) + m, y, (float)(s.z - _ground.z) + n) }); } _heaps.Add(new Heap { s = s, at = new Vector3((float)(s.x - _ground.x), 0f, (float)(s.z - _ground.z)), parts = l.ToArray() }); }
        }
        Rocks = Triangles = 0; bool other = false; foreach (var h in _heaps) foreach (var p in h.parts)
        {
            Made m; int l; lock (_lock) { m = p.done; l = p.doneLevel; p.done = null; } if (m != null) { WorldVillages.Lay(ref p.mesh, m.look); p.made = m; p.level = l; Solid(p, h.at); other = true; }
            float away = Mathf.Max(0f, (p.middle - you).magnitude - 0.71f * Square); int want = Level(away, p.level); if (want != p.asked || p.anew) { p.anew = false; p.asked = want; lock (_lock) { _todo.Remove(p); if (want >= 0) { _todo.Add(p); Monitor.PulseAll(_lock); } } if (want < 0 && p.mesh != null) { Drop(p); p.level = -1; other = true; } }
            if (p.mesh == null || p.made.look.stones == 0) continue; Rocks += p.made.look.stones; Triangles += p.made.look.triangles.Length / 3; Graphics.RenderMesh(new RenderParams(_mat) { worldBounds = new Bounds(h.at + p.made.look.box.center, p.made.look.box.size), receiveShadows = true, shadowCastingMode = away < 170f ? ShadowCastingMode.On : ShadowCastingMode.Off }, p.mesh, 0, Matrix4x4.Translate(h.at));
        }
        if (other) { var o = new List<Part>(); foreach (var h in _heaps) foreach (var p in h.parts) if (p.made != null && p.made.top != null) o.Add(p); _near = o.ToArray(); }
    }

    // To throw things at: the tops of the rocks, 0.4 m apart
    static void Solid(Part p, Vector3 at)
    {
        if (p.made.done == null) { if (p.solid != null && p.made.top == null) { UnityEngine.Object.Destroy(p.solid.GetComponent<MeshCollider>().sharedMesh); UnityEngine.Object.Destroy(p.solid); p.solid = null; } if (p.made.top == null) return; }
        var v = new Vector3[kGrid * kGrid + 0]; var t = new List<int>(); float step = Square / (kGrid - 1); for (int j = 0, k = 0; j < kGrid; j++) for (int i = 0; i < kGrid; i++, k++) { float y = p.made.top[k]; v[k] = new Vector3(p.x + i * step, y > -1e8f ? y : 0f, p.z + j * step); if (i + 1 < kGrid && j + 1 < kGrid && y > -1e8f && p.made.top[k + 1] > -1e8f && p.made.top[k + kGrid] > -1e8f && p.made.top[k + kGrid + 1] > -1e8f) { t.Add(k); t.Add(k + kGrid); t.Add(k + 1); t.Add(k + 1); t.Add(k + kGrid); t.Add(k + kGrid + 1); } }
        if (p.solid != null) { UnityEngine.Object.Destroy(p.solid.GetComponent<MeshCollider>().sharedMesh); if (t.Count == 0) { UnityEngine.Object.Destroy(p.solid); p.solid = null; } } if (t.Count == 0) return; if (p.solid == null) { p.solid = new GameObject("Rock heap") { hideFlags = HideFlags.DontSave }; p.solid.transform.position = at; p.solid.AddComponent<MeshCollider>(); }
        p.solid.GetComponent<MeshCollider>().sharedMesh = new Mesh { name = "Rock heap", hideFlags = HideFlags.HideAndDontSave, vertices = v, triangles = t.ToArray() };
    }
    public Func<Vector3, float> With(Func<Vector3, float> solid) => p => { float d = solid(p); foreach (var q in _near) { float x = p.x - q.middle.x + 0.5f * Square, z = p.z - q.middle.z + 0.5f * Square; if (x < 0f || z < 0f || x > Square || z > Square) continue; var m = q.made; if (m != null && m.top != null) { float y = Top(m.top, x, z); if (y > -1e8f) d = Mathf.Max(d, Mathf.Min(0.7f * (y - p.y), p.y - y + 6f)); } } return d; };
    // Height of the heap at a place of a square; -1e9: none
    public static float Top(float[] top, float x, float z) { float u = Mathf.Clamp(x / Square * (kGrid - 1), 0f, kGrid - 1.001f), v = Mathf.Clamp(z / Square * (kGrid - 1), 0f, kGrid - 1.001f); int i = (int)u, j = (int)v, k = j * kGrid + i; float a = top[k], b = top[k + 1], c = top[k + kGrid], d = top[k + kGrid + 1]; if (a < -1e8f || b < -1e8f || c < -1e8f || d < -1e8f) return -1e9f; return Mathf.Lerp(Mathf.Lerp(a, b, u - i), Mathf.Lerp(c, d, u - i), v - j); }

    // ---- the rock you look at
    public struct Spot { public float far; public Vector3 at; internal object part; public RockTiles.Rock rock; public Vector3 middle; public SiteGround of; public float size; }
    public bool Aim(Vector3 from, Vector3 way, float reach, out Spot spot)
    {
        spot = default; float best = reach; foreach (var p in _near) { var m = p.made; if (m?.rocks == null || (p.middle - from).sqrMagnitude > (reach + Square) * (reach + Square)) continue; var at = p.middle - new Vector3(p.x + 0.5f * Square, p.middle.y, p.z + 0.5f * Square); foreach (var r in m.rocks) { var o = from - at - r.at; float b = Vector3.Dot(o, way), rad = 0.7f * r.reach, c = o.sqrMagnitude - rad * rad, D = b * b - c; if (D < 0f) continue; float t = Mathf.Max(0f, -b - Mathf.Sqrt(D)); if (b > 0f && c > 0f || t >= best) continue; best = t; spot = new Spot { part = p, rock = r, middle = at + r.at, of = p.s.rock, size = 2f * r.reach }; } }
        spot.far = best; spot.at = from + way * best; return spot.rock != null;
    }
    public void Out(in Spot s) { var p = (Part)s.part; lock (_lock) _gone.Add((p.s.seed, s.rock.id)); p.made.rocks.Remove(s.rock); p.anew = true; }

    // ---- the thread
    void Work()
    {
        try
        {
            while (!_over)
            {
                Part p = null; bool look; RockSlides from; WorldGround g; lock (_lock) { while (!_over && !_look && _todo.Count == 0) Monitor.Wait(_lock); if (_over) return; look = _look; _look = false; from = _slides; g = _ground; if (!look) { float least = 1e30f; foreach (var q in _todo) { float a = (q.middle - _you).sqrMagnitude; if (a < least) { least = a; p = q; } } _todo.Remove(p); } } if (g == null) continue;
                if (look) { var l = new List<RockSlides.Slide>(); from.Near(g.x + _you.x, g.z + _you.z, Reach, l); lock (_lock) if (g == _ground) _found = l; continue; }
                int level = p.asked; if (level < 0) continue; var m = Make(from, p.s, p.x, p.z, level, r => { lock (_lock) return _gone.Contains((p.s.seed, r)); }); lock (_lock) if (g == _ground && p.asked == level) { p.done = m; p.doneLevel = level; }
            }
        }
        catch (Exception e) { _wrong = "rock heaps: " + e.Message; Debug.LogException(e); }
    }
    public static Made Make(RockSlides from, RockSlides.Slide s, float x, float z, int level, Func<uint, bool> gone)
    {
        var rocks = from.Rocks(s, x, z, Square, kDetail[level], level == 3); if (gone != null) rocks.RemoveAll(r => gone(r.id)); var o = new Made { look = WorldVillages.Heaped(rocks, s.rock, p => from.Under(s, p)), rocks = level == 0 ? rocks : null }; if (level > 1) return o;
        // the tops, seen from above
        var top = o.top = new float[kGrid * kGrid]; for (int i = 0; i < top.Length; i++) top[i] = -1e9f; float step = Square / (kGrid - 1); foreach (var r in rocks) for (int t = 0; t < r.triangles.Length; t += 3) { Vector3 a = r.points[r.triangles[t]] + r.at, b = r.points[r.triangles[t + 1]] + r.at, c = r.points[r.triangles[t + 2]] + r.at; float w = (b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x); if (Mathf.Abs(w) < 1e-9f) continue; int i0 = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - x) / step)), i1 = Mathf.Min(kGrid - 1, Mathf.FloorToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - x) / step)), j0 = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - z) / step)), j1 = Mathf.Min(kGrid - 1, Mathf.FloorToInt((Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - z) / step)); for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) { float px = x + i * step - a.x, pz = z + j * step - a.z, u = (px * (c.z - a.z) - pz * (c.x - a.x)) / w, v = ((b.x - a.x) * pz - (b.z - a.z) * px) / w; if (u < 0f || v < 0f || u + v > 1f) continue; float y = a.y + u * (b.y - a.y) + v * (c.y - a.y); if (y > top[j * kGrid + i]) top[j * kGrid + i] = y; } }
        // gaps between rocks and the seams to the next square: what lies beside them
        for (int turn = 0; turn < 2; turn++) { var was = (float[])top.Clone(); for (int j = 0; j < kGrid; j++) for (int i = 0; i < kGrid; i++) if (was[j * kGrid + i] < -1e8f) { float sum = 0f; int n = 0; for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { int q = i + a, w = j + b; if (q < 0 || w < 0 || q >= kGrid || w >= kGrid || was[w * kGrid + q] < -1e8f) continue; sum += was[w * kGrid + q]; n++; } if (n >= 3) top[j * kGrid + i] = sum / n; } }
        return o;
    }

    public void Dispose() { Leave(); _over = true; lock (_lock) Monitor.PulseAll(_lock); UnityEngine.Object.Destroy(_mat); }
}
