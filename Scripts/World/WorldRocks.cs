using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The loose rocks round you: RockScatter says where they lie, a library of LooseRocks what they look like, WorldStone.shader (_LOOSE) draws them. Small ones close by, big ones far off.
// Per frame at most one draw for a kind at a level of detail; pieces of land out of sight are left out.
// With a WorldPick.compute the rocks stay on the graphics card and it chooses among them: the processor only has work when land comes or goes, or you have gone 2 m
public sealed partial class WorldRocks : IDisposable
{
    public const int Shapes = 8, Levels = 4, Kinds = 5, Most = 60000; static readonly float[] kReach = { 40f, 80f, 150f, 300f, 640f };
    [StructLayout(LayoutKind.Sequential)] public struct Corner { public Vector3 p; public uint n; }
    [StructLayout(LayoutKind.Sequential)] public struct Laid { public Vector3 at; public float size; public uint turnA, turnB, tint, what; }     // 32 bytes
    // Every shape at every level. A kind's shapes have as many corners at a level: those with fewer triangles end on one spot
    public sealed class Library { public Corner[] corners; public uint[] tris; public readonly int[] first = new int[Kinds * Levels], each = new int[Kinds * Levels]; public readonly Vector3[] half = new Vector3[Kinds * Shapes], widest = new Vector3[Kinds * Shapes]; }      // widest: over all levels
    public static Library Build()
    {
        var o = new Library(); var c = new List<Corner>(); var t = new List<uint>(); for (int k = 0; k < Kinds; k++) for (int l = 0; l < Levels; l++)
        {
            var made = new RockTiles.Rock[Shapes]; int most = 0; for (int s = 0; s < Shapes; s++) { made[s] = LooseRocks.Make((StoneForm)k, (uint)s + 1u, l); most = Mathf.Max(most, made[s].triangles.Length); } o.first[k * Levels + l] = t.Count; o.each[k * Levels + l] = most;
            for (int s = 0; s < Shapes; s++) { uint from = (uint)c.Count; var r = made[s]; var h = Vector3.zero; for (int i = 0; i < r.points.Length; i++) { var p = r.points[i]; h = Vector3.Max(h, new Vector3(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z))); c.Add(new Corner { p = p, n = Pack(r.normals[i]) }); } o.widest[k * Shapes + s] = Vector3.Max(o.widest[k * Shapes + s], h); if (l == Levels - 1) o.half[k * Shapes + s] = h; for (int i = 0; i < most; i++) t.Add(from + (i < r.triangles.Length ? (uint)r.triangles[i] : 0u)); }
        }
        o.corners = c.ToArray(); o.tris = t.ToArray(); return o;
    }
    static uint Pack(Vector3 n) { uint P(float v) => (uint)Mathf.RoundToInt((Mathf.Clamp(v, -1f, 1f) * 0.5f + 0.5f) * 1023f); return P(n.x) | P(n.y) << 10 | P(n.z) << 20; }
    static uint Two(float a, float b) { uint P(float v) => (uint)(ushort)(short)Mathf.RoundToInt(Mathf.Clamp(v, -1f, 1f) * 32767f); return P(a) | P(b) << 16; }
    public static Laid Pack(in RockScatter.Stone s) { var c = WorldVillages.Tint(s.rock, s.id); uint B(float v) => (uint)Mathf.RoundToInt(255f * Mathf.Sqrt(Mathf.Clamp01(v))); return new Laid { at = s.at, size = s.size, turnA = Two(s.turn.x, s.turn.y), turnB = Two(s.turn.z, s.turn.w), tint = B(c.r) | B(c.g) << 8 | B(c.b) << 16, what = Shape(s.id) | (s.id >> 9 & 255u) << 8 | (uint)s.kind << 16 }; }
    static uint Shape(uint id) => (id >> 4) % Shapes;

    sealed class Tile { public int c, i, j; public Laid[] rocks; public RockScatter.Stone[] src; public readonly int[] from = new int[Kinds + 1]; public Bounds box; public List<Big> big; public int[] blocks; public int on; public bool Shown => on == rocks.Length; }      // on: under so many of its rocks the land is drawn
    const float kBig = 0.9f; struct Big { public Vector3 at, half; public Quaternion turn; }     // to walk into
    readonly Dictionary<(int, int, int), Tile> _tiles = new Dictionary<(int, int, int), Tile>(); readonly Queue<(WorldGround, Tile)> _done = new Queue<(WorldGround, Tile)>(); readonly List<(float far, int c, int i, int j)> _todo = new List<(float, int, int, int)>(); readonly object _lock = new object();
    readonly Material _mat; readonly MaterialPropertyBlock[] _props = new MaterialPropertyBlock[Kinds * Levels]; readonly List<Laid>[] _lists = new List<Laid>[Kinds * Levels]; readonly Plane[] _view = new Plane[6]; Library _lib; GraphicsBuffer _corners, _tris, _rocks; Laid[] _all = new Laid[4096]; WorldGround _ground; Func<double, double, bool> _cleared; RockSlides _slides; Thread _work; volatile bool _over; string _wrong; Vector3 _asked = Vector3.one * 1e9f; volatile Tile[] _near = new Tile[0];
    static class Id { public static readonly int Corners = Shader.PropertyToID("_Corners"), Tris = Shader.PropertyToID("_Tris"), Rocks = Shader.PropertyToID("_Rocks"), First = Shader.PropertyToID("_First"), Tri0 = Shader.PropertyToID("_Tri0"), Each = Shader.PropertyToID("_TriEach"), Kind = Shader.PropertyToID("_Kind"); }
    public string Wrong => _wrong; public int Shown { get; private set; } public int Triangles { get; private set; } public int Waiting { get { lock (_lock) return _todo.Count; } } public bool On = true;

    // What is saved, to turn off and on while you look (None: as it was before 27 December 2026). Card: the graphics card chooses. Hide: with Card, no rocks behind something else; their shadows stay
    [Flags] public enum Saves { None = 0, Card = 1, Hide = 2, All = 3 } public static Saves Use = Saves.All; public int Hidden => _pick?.Hidden ?? 0; public int Outside => _pick?.Outside ?? 0; public int Sent => _pick?.Sent ?? 0;

    // choose: WorldPick.compute; none: the processor sorts the rocks
    public WorldRocks(Shader stone, Texture relief, ComputeShader choose = null)
    {
        _choose = WorldPick<Laid>.Can(choose, "PickRocks") ? choose : null;
        _mat = new Material(stone) { name = "Loose rocks", hideFlags = HideFlags.HideAndDontSave }; _mat.EnableKeyword("_LOOSE"); if (relief != null) { _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", 1f); } for (int g = 0; g < _lists.Length; g++) { _lists[g] = new List<Laid>(); _props[g] = new MaterialPropertyBlock(); }
        _work = new Thread(Work) { IsBackground = true, Name = "Loose rocks", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
    }
    public void Stand(WorldGround g, Func<double, double, bool> cleared, RockSlides slides = null) { Leave(); lock (_lock) { _ground = g; _cleared = cleared; _slides = slides; } }
    public void Leave() { lock (_lock) { _todo.Clear(); _done.Clear(); _ground = null; } foreach (var t in _tiles.Values) Drop(t); _tiles.Clear(); _held.Clear(); _near = new Tile[0]; _asked = Vector3.one * 1e9f; Forget(); }

    void Work()
    {
        try
        {
            var lib = Build(); lock (_lock) _lib = lib; RockScatter at = null; WorldGround of = null; var list = new List<RockScatter.Stone>(); while (!_over)
            {
                (float, int c, int i, int j) next; lock (_lock) { while (!_over && (_todo.Count == 0 || _ground == null)) Monitor.Wait(_lock); if (_over) return; if (_ground != of) { of = _ground; at = new RockScatter(of) { cleared = _cleared, slides = _slides }; } next = _todo[_todo.Count - 1]; _todo.RemoveAt(_todo.Count - 1); }
                list.Clear(); at.Stones(next.c, next.i, next.j, list); lock (_lock) if (_gone.Count > 0) list.RemoveAll(s => _gone.Contains((next.c, next.i, next.j, s.id))); var t = new Tile { c = next.c, i = next.i, j = next.j, rocks = new Laid[list.Count], src = new RockScatter.Stone[list.Count] }; int n = 0; var big = new List<Big>(); Vector3 low = Vector3.one * 1e9f, high = -low; for (int k = 0; k < Kinds; k++) { t.from[k] = n; foreach (var s in list) if ((int)s.kind == k) { t.src[n] = s; t.rocks[n++] = Pack(s); low = Vector3.Min(low, s.at - Vector3.one * s.size); high = Vector3.Max(high, s.at + Vector3.one * s.size); if (s.size > kBig) big.Add(new Big { at = s.at, turn = s.turn, half = lib.half[k * Shapes + (int)Shape(s.id)] * s.size }); } }
                t.from[Kinds] = n; t.box = n > 0 ? new Bounds(0.5f * (low + high), high - low) : default; t.big = big; lock (_lock) if (of == _ground) _done.Enqueue((of, t));
            }
        }
        catch (Exception e) { _wrong = "rocks: " + e.Message; Debug.LogException(e); }
    }

    // What of the land round you is there, what is still to be laid, what is too far now
    void Ask(Vector3 you)
    {
        _asked = you; double x = _ground.x + you.x, z = _ground.z + you.z; var gone = new List<(int, int, int)>(); float Off(int c, int i, int j) { float s = RockScatter.Tile(c); double dx = (i + 0.5) * s - x, dz = (j + 0.5) * s - z; return (float)Math.Sqrt(dx * dx + dz * dz); }
        foreach (var k in _tiles.Keys) if (Off(k.Item1, k.Item2, k.Item3) > kReach[k.Item1] * 1.15f + RockScatter.Tile(k.Item1)) gone.Add(k); foreach (var k in gone) { Drop(_tiles[k]); _tiles.Remove(k); }
        lock (_lock)
        {
            _todo.Clear(); for (int c = 0; c < RockScatter.Classes; c++) { float s = RockScatter.Tile(c), r = kReach[c]; int i0 = (int)Math.Floor((x - r) / s), i1 = (int)Math.Floor((x + r) / s), j0 = (int)Math.Floor((z - r) / s), j1 = (int)Math.Floor((z + r) / s); for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) { float d = Off(c, i, j); if (d < r + 0.5f * s && !_tiles.ContainsKey((c, i, j))) _todo.Add((d / r, c, i, j)); } }
            _todo.Sort((a, b) => b.far.CompareTo(a.far)); Monitor.PulseAll(_lock);
        }
    }

    // ---- a piece of land gets its rocks once the land under all of them is drawn: after a jump they would hang in the air till then
    public Func<Vector3, bool> there; readonly List<Tile> _held = new List<Tile>(); const int kLooks = 6000;
    public int Held => _held.Count;
    // From rock "on": how many now have land under them, one after the other. looks: how many may still be asked about this frame
    public static int Landed(Laid[] rocks, int on, Func<Vector3, bool> there, ref int looks) { while (on < rocks.Length && looks > 0) { looks--; if (!there(rocks[on].at)) break; on++; } return on; }
    bool Land()
    {
        bool any = false; int looks = kLooks; for (int i = _held.Count - 1; i >= 0; i--)
        {
            var t = _held[i]; if (!_tiles.TryGetValue((t.c, t.i, t.j), out var now) || now != t) { _held.RemoveAt(i); continue; }
            t.on = there == null ? t.rocks.Length : Landed(t.rocks, t.on, there, ref looks); if (t.Shown) { _held.RemoveAt(i); any = true; }
        }
        return any;
    }

    void Close() { var near = new List<Tile>(); foreach (var t in _tiles.Values) if (t.Shown && t.big.Count > 0 && t.box.SqrDistance(_asked) < 600f) near.Add(t); _near = near.ToArray(); }      // whose big rocks you may walk into

    public static int Level(float size, float away) { float seen = size / Mathf.Max(away, 0.1f); return seen > kSeen[0] ? 3 : seen > kSeen[1] ? 2 : seen > kSeen[2] ? 1 : 0; }

    public void Draw(Camera cam)
    {
        if (_ground == null || !On || _lib == null) return; Vector3 you = cam.transform.position; if (_corners == null) { _corners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lib.corners.Length, 16); _corners.SetData(_lib.corners); _tris = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lib.tris.Length, 4); _tris.SetData(_lib.tris); _rocks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Most, 32); }
        bool came = false; lock (_lock) while (_done.Count > 0) { var (g, t) = _done.Dequeue(); if (g != _ground) continue; if (_tiles.TryGetValue((t.c, t.i, t.j), out var old)) Drop(old); _tiles[(t.c, t.i, t.j)] = t; _held.Add(t); } if (new Vector2(you.x - _asked.x, you.z - _asked.z).magnitude > 3f) { Ask(you); came = true; } came |= Land(); if (came) { Close(); _planned = false; } if (_choose != null && (Use & Saves.Card) != 0) { Chosen(cam); return; }
        GeometryUtility.CalculateFrustumPlanes(cam, _view); foreach (var l in _lists) l.Clear(); int all = 0; foreach (var t in _tiles.Values)
        {
            if (!t.Shown || t.rocks.Length == 0 || all + t.rocks.Length > Most) continue; float away = Mathf.Sqrt(t.box.SqrDistance(you)); if (away > 30f && !GeometryUtility.TestPlanesAABB(_view, t.box)) continue; float size = RockScatter.Largest(t.c); bool own = away < 14f * size; int level = Level(0.75f * size, away); all += t.rocks.Length;       // close by each rock has its own level; what is just behind you still throws its shadow
            for (int k = 0; k < Kinds; k++) for (int i = t.from[k]; i < t.from[k + 1]; i++) { ref var r = ref t.rocks[i]; if (r.size > 0f) _lists[k * Levels + (own ? Level(r.size, (r.at - you).magnitude) : level)].Add(r); }
        }
        if (_all.Length < all) _all = new Laid[Mathf.Min(Most, all * 2)]; int at = 0; for (int g = 0; g < _lists.Length; g++) { _lists[g].CopyTo(_all, at); at += _lists[g].Count; } if (at > 0) _rocks.SetData(_all, 0, 0, at); Shown = at; Triangles = 0; int first = 0;
        for (int g = 0; g < _lists.Length; g++)
        {
            int n = _lists[g].Count; if (n == 0) continue; var p = _props[g]; p.SetBuffer(Id.Corners, _corners); p.SetBuffer(Id.Tris, _tris); p.SetBuffer(Id.Rocks, _rocks); p.SetInteger(Id.First, first); p.SetInteger(Id.Tri0, _lib.first[g]); p.SetInteger(Id.Each, _lib.each[g]); p.SetInteger(Id.Kind, g / Levels); first += n; Triangles += n * _lib.each[g] / 3; int level = g % Levels;
            Graphics.RenderPrimitives(new RenderParams(_mat) { matProps = p, worldBounds = new Bounds(you, Vector3.one * 2f * (kReach[4] + 200f)), shadowCastingMode = level > 0 ? ShadowCastingMode.On : ShadowCastingMode.Off, receiveShadows = true, lightProbeUsage = LightProbeUsage.BlendProbes }, MeshTopology.Triangles, _lib.each[g], n);
        }
    }

    // ---- chosen by the graphics card (WorldPick.compute, PickRocks)
    public const int Groups = 2 * Kinds * Levels; const float kStep = 2f; readonly ComputeShader _choose; WorldPick<Laid> _pick; GraphicsBuffer _shapes, _order; readonly MaterialPropertyBlock[] _drawn = new MaterialPropertyBlock[Groups]; readonly Plane[] _cut = new Plane[6]; bool _planned; Vector3 _from; float _seen, _long; Light _sun; int _sought = -1000; GraphicsBuffer _laidOut; Vector4 _toSun; Func<int, int> _indices; Action<CommandBuffer, ComputeShader, int> _set; static readonly float[] kSeen = { 0.11f, 0.032f, 0.011f };
    static class Ids { public static readonly int Shapes = Shader.PropertyToID("_Shapes"), Sizes = Shader.PropertyToID("_Sizes"), ToSun = Shader.PropertyToID("_ToSun"); }
    void Drop(Tile t) { if (t.blocks == null) return; _pick.Drop(t.blocks); t.blocks = null; _planned = false; }
    // Rock i of a tile has been taken: gone in the picture of this very frame
    void Gone(Tile t, int i) { if (t.blocks != null) _pick.Change(t.blocks, i, t.rocks[i]); }
    static Vector4 Ball(Laid r) => new Vector4(r.at.x, r.at.y, r.at.z, r.size);
    // At most so many of a tile's rocks end in each group. off, far: m to the nearest and the furthest of its box; step: how far you may go until this is asked again; seen: how far you see shadows; reach: _ToSun.w
    public static void Rooms(int[] from, float largest, float off, float far, float step, float seen, float reach, Action<int, int> make)
    {
        int low = Level(0.499f * largest, far + step), high = Level(1.001f * largest, Mathf.Max(0f, off - step)); bool cast = off - step < seen + 1.001f * largest * reach; for (int k = 0; k < Kinds; k++) { int n = from[k + 1] - from[k]; if (n > 0) for (int l = low; l <= high; l++) { make(k * Levels + l, n); if (l > 0 && cast) make((Kinds + k) * Levels + l, n); } }
    }
    public static Vector2Int[] Halves(Library lib) { uint S(float v) => (uint)Mathf.Min(65535, Mathf.CeilToInt((v + 0.005f) * 8192f)); var o = new Vector2Int[Kinds * Shapes]; for (int i = 0; i < o.Length; i++) { var h = lib.widest[i]; o[i] = new Vector2Int((int)(S(h.x) | S(h.y) << 16), (int)S(h.z)); } return o; }
    void Plan(Vector3 you, float seen, float reach)
    {
        _planned = true; _from = you; _seen = seen; _long = 1.15f * reach; _pick.Begin(); Action<int, int> make = _pick.Make; foreach (var t in _tiles.Values)
        {
            if (!t.Shown || t.rocks.Length == 0) continue; t.blocks ??= _pick.Put(t.rocks, 0, t.rocks.Length, Ball); if (t.blocks == null || _pick.Full(t.blocks)) continue; Vector3 c = t.box.center - you, e = t.box.extents; c = new Vector3(Mathf.Abs(c.x), Mathf.Abs(c.y), Mathf.Abs(c.z)); float off = Vector3.Max(c - e, Vector3.zero).magnitude; _pick.Ask(t.blocks, 0u); Rooms(t.from, RockScatter.Largest(t.c), off, (c + e).magnitude, kStep, seen, _long, make);
        }
    }
    void Sunlight()
    {
        var s = RenderSettings.sun; if (s == null || !s.isActiveAndEnabled) { if ((_sun == null || !_sun.isActiveAndEnabled) && Time.frameCount - _sought >= 120) { _sought = Time.frameCount; _sun = null; foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional && l.isActiveAndEnabled && l.shadows != LightShadows.None && (_sun == null || l.intensity > _sun.intensity)) _sun = l; } s = _sun; }
        var d = s != null ? -s.transform.forward : Vector3.up; float low = Mathf.Max(0.05f, d.y / Mathf.Max(1e-3f, Mathf.Sqrt(d.x * d.x + d.z * d.z))); _toSun = new Vector4(d.x, d.y, d.z, 1f + 1f / low);
    }
    void Chosen(Camera cam)
    {
        if (_pick == null) { _pick = new WorldPick<Laid>(_choose, "PickRocks", 32, Groups); var h = Halves(_lib); _shapes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, h.Length, 8); _shapes.SetData(h); int most = 0; foreach (int n in _lib.each) most = Mathf.Max(most, n); var one = new int[most]; for (int i = 0; i < most; i++) one[i] = i; _order = new GraphicsBuffer(GraphicsBuffer.Target.Index, most, 4); _order.SetData(one); }
        Vector3 you = PlantCullFreeze.CullEye(cam, cam.transform.position); PlantCullFreeze.CullPlanes(cam, _cut); Sunlight(); float seen = GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset a ? a.shadowDistance : QualitySettings.shadowDistance; if (!_planned || (you - _from).sqrMagnitude > 0.9f * kStep * kStep || seen != _seen || _toSun.w > _long || _toSun.w < 0.6f * _long) { Plan(you, seen, _toSun.w); _laidOut = null; }
        Shown = Triangles = 0; if (!_pick.Pick(cam, you, _cut, (Use & Saves.Hide) != 0, 3f, _indices ??= g => _lib.each[g % (Kinds * Levels)], _set ??= (cmd, c, k) => { cmd.SetComputeBufferParam(c, k, Ids.Shapes, _shapes); cmd.SetComputeVectorParam(c, Ids.Sizes, new Vector4(kSeen[0], kSeen[1], kSeen[2], _seen)); cmd.SetComputeVectorParam(c, Ids.ToSun, _toSun); })) return;
        bool other = _laidOut != _pick.Out; _laidOut = _pick.Out; var all = new RenderParams(_mat) { receiveShadows = true, lightProbeUsage = LightProbeUsage.BlendProbes }; Bounds round = new Bounds(you, Vector3.one * 2f * (kReach[4] + 200f)), close = new Bounds(you, Vector3.one * 2f * (_seen + 12f * _long)); for (int g = 0; g < Groups; g++)
        {
            if (_pick.Room(g) == 0) continue; int of = g % (Kinds * Levels); bool shade = g != of; var p = _drawn[g] ??= new MaterialPropertyBlock(); if (other) { p.SetBuffer(Id.Corners, _corners); p.SetBuffer(Id.Tris, _tris); p.SetBuffer(Id.Rocks, _laidOut); p.SetInteger(Id.First, _pick.First(g)); p.SetInteger(Id.Tri0, _lib.first[of]); p.SetInteger(Id.Each, _lib.each[of]); p.SetInteger(Id.Kind, of / Levels); }
            if (!shade) { Shown += _pick.Got(g); Triangles += _pick.Got(g) * _lib.each[of] / 3; } all.matProps = p; all.worldBounds = shade ? close : round; all.shadowCastingMode = shade ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.Off; Graphics.RenderPrimitivesIndexedIndirect(all, MeshTopology.Triangles, _order, _pick.Args, 1, g);
        }
    }

    // The solid ground with the big rocks near you in it: an egg in each
    public Func<Vector3, float> With(Func<Vector3, float> solid) => p => { float d = solid(p); foreach (var t in _near) { if (t.box.SqrDistance(p) > 0.25f) continue; foreach (var b in t.big) d = Mathf.Max(d, Inside(p - b.at, b.turn, b.half)); } foreach (var b in _moved) if ((p - b.at).sqrMagnitude < b.half.sqrMagnitude) d = Mathf.Max(d, Inside(p - b.at, b.turn, b.half)); return d; };
    public static float Inside(Vector3 d, Quaternion t, Vector3 half) { var u = new Vector3(-t.x, -t.y, -t.z); var q = d + 2f * Vector3.Cross(u, Vector3.Cross(u, d) + t.w * d); float l = Mathf.Sqrt(q.x * q.x / (half.x * half.x) + q.y * q.y / (half.y * half.y) + q.z * q.z / (half.z * half.z)); return (0.95f - l) * Mathf.Min(half.x, Mathf.Min(half.y, half.z)); }

    public void Dispose() { Leave(); EndLoose(); _over = true; lock (_lock) Monitor.PulseAll(_lock); _corners?.Dispose(); _tris?.Dispose(); _rocks?.Dispose(); _pick?.Dispose(); _shapes?.Dispose(); _order?.Dispose(); UnityEngine.Object.Destroy(_mat); }
}
