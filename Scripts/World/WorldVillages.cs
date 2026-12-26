using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// Draws the settlements near you and says where their walls are for your feet. Each hut and wall is a pile of its own, made on a thread: every stone round close by, simpler and at last fewer and bigger ones further off
public sealed class WorldVillages : IDisposable
{
    public const float Reach = 2600f; const float kCoarse = 260f;      // beyond: fewer, bigger stones
    public const float Tile = 12f, LaneReach = 140f;
    // One corner of the mesh, 32 bytes. n: normal. lay: the turn from the stone's own frame (y across its layers) to the mesh. at: metres from the stone's middle, half floats; the last: its kind, and behind the point a number of its own that moves the textures on
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct Corner { public Vector3 p; public sbyte nx, ny, nz, nw; public Color32 colour; public ushort x, y, z, kind; public sbyte qx, qy, qz, qw; }
    static readonly VertexAttributeDescriptor[] kCorner = { new VertexAttributeDescriptor(VertexAttribute.Position), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 4), new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.SNorm8, 4) };
    public sealed class Data { public Corner[] corners; public int[] triangles; public int stones; public Bounds box; }
    public sealed class Part { public int house = -1, wall = -1; public bool lane; public Vector2 corner; public int level = -1, asked = -1; public Vector3 middle; public float radius; public Mesh mesh; public int stones; public WorldMasonry.Pile pile, donePile; public Data done; public int doneLevel; }
    public sealed class Standing      // a settlement on its ground; positions from the scene's origin
    {
        public Villages.Village v; public Vector3 at; public float[] floor; public Part[] parts; readonly WorldGround _g;
        public Standing(Villages.Village v, WorldGround g)
        {
            this.v = v; _g = g; float x = (float)(v.x - g.x), z = (float)(v.z - g.z); at = new Vector3(x, g.Height(x, z), z); floor = new float[v.plan.houses.Count];
            for (int i = 0; i < floor.Length; i++) { var h = v.plan.houses[i]; float a = h.turn * Mathf.Deg2Rad, r = h.hut.room + h.hut.wall; floor[i] = Mathf.Max(g.Height(x + h.at.x, z + h.at.y), g.Height(x + h.at.x + r * Mathf.Sin(a), z + h.at.y + r * Mathf.Cos(a))) - at.y; }
        }
        public float Ground(float px, float pz) => _g.Height(at.x + px, at.z + pz) - at.y;      // from 'at'
        public static Vector3 Into(in StoneVillage.House h, float floor, Vector3 p) { float a = h.turn * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a), x = p.x - h.at.x, z = p.z - h.at.y; return new Vector3(x * c - z * s, p.y - floor, x * s + z * c); }
        public static Vector3 Turn(float turn, Vector3 p) { float a = turn * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a); return new Vector3(p.x * c + p.z * s, p.y, -p.x * s + p.z * c); }
        // Above 0 in a wall; about metres. p from the scene's origin
        public float Solid(Vector3 p)
        {
            p -= at; float o = -8f; if (p.x * p.x + p.z * p.z > (v.plan.yard + 24f) * (v.plan.yard + 24f)) return o; for (int i = 0; i < floor.Length; i++) { if (v.built?[i] != null) continue; var h = v.plan.houses[i]; float r = h.hut.room + h.hut.wall + 1f, x = p.x - h.at.x, z = p.z - h.at.y; if (x * x + z * z < r * r) o = Mathf.Max(o, h.hut.Inside(Into(h, floor[i], p))); }
            float y = float.NaN; foreach (var w in v.plan.walls) { var d = w.b - w.a; var q = new Vector2(p.x, p.z) - w.a; float t = Mathf.Clamp01(Vector2.Dot(q, d) / d.sqrMagnitude); if ((q - t * d).sqrMagnitude > 2f) continue; if (float.IsNaN(y)) y = p.y - Ground(p.x, p.z); o = Mathf.Max(o, StoneVillage.Inside(w, new Vector2(p.x, p.z), y)); } return o;
        }
    }

    readonly Material _mat; readonly WorldMasonry _masonry; readonly List<Villages.Village> _all; readonly List<Standing> _near = new List<Standing>(); volatile Standing[] _solid = new Standing[0]; WorldGround _ground; readonly object _lock = new object(); readonly List<(Standing s, Part p, int level)> _todo = new List<(Standing, Part, int)>(); Thread _work; volatile bool _over; volatile string _wrong; Vector3 _you;
    public string Wrong => _wrong; public int Stones { get; private set; } public int Waiting { get { lock (_lock) return _todo.Count; } }

    public WorldVillages(Villages all, Shader stone, WorldMasonry masonry, Texture2DArray relief = null) { _all = all.all; _masonry = masonry; _mat = new Material(stone) { name = "World stone", hideFlags = HideFlags.HideAndDontSave }; if (relief != null) _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", relief != null ? 1f : 0f); }
    public void Stand(WorldGround g) { Leave(); _ground = g; }
    public void Leave() { lock (_lock) _todo.Clear(); foreach (var s in _near) Drop(s); _near.Clear(); _solid = new Standing[0]; _ground = null; }
    static void Drop(Standing s) { foreach (var p in s.parts) if (p.mesh != null) UnityEngine.Object.Destroy(p.mesh); }

    // Ground and walls together
    public Func<Vector3, float> With(Func<Vector3, float> rock) => p => { float d = rock(p); foreach (var s in _solid) d = Mathf.Max(d, s.Solid(p)); return d; };

    public void Draw(Camera cam)
    {
        Vector3 you = cam.transform.position;
        if (_ground == null || _wrong != null) return; _you = you;
        if (Time.frameCount % 15 == 0 || _near.Count == 0 && Time.frameCount % 5 == 0)
        {
            bool other = false; for (int i = _near.Count - 1; i >= 0; i--) if (Flat(_near[i].at - you) > Reach + 300f) { Drop(_near[i]); _near.RemoveAt(i); other = true; }
            foreach (var v in _all) { float dx = (float)(v.x - _ground.x) - you.x, dz = (float)(v.z - _ground.z) - you.z; if (dx * dx + dz * dz > Reach * Reach || _near.Exists(q => q.v == v)) continue; _near.Add(Parts(new Standing(v, _ground))); other = true; } if (other) _solid = _near.ToArray();
        }
        Stones = 0; foreach (var s in _near) foreach (var p in s.parts)
        {
            Data d; WorldMasonry.Pile q; int l; lock (_lock) { q = p.donePile; d = p.done; l = p.doneLevel; p.done = null; p.donePile = null; } if (q != null) { p.pile = q; p.level = l; if (d != null) Lay(p, d); }
            float away = Mathf.Max(0f, (s.at + p.middle - you).magnitude - p.radius); int want = p.lane || away < kCoarse * (p.level == 0 ? 1.12f : 1f) ? 0 : 1; if (p.lane && away > LaneReach) want = p.asked; if (want != p.asked) { lock (_lock) { _todo.RemoveAll(t => t.p == p); _todo.Add((s, p, want)); p.asked = want; if (_work == null) { _work = new Thread(Work) { IsBackground = true, Name = "World villages", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); } Monitor.PulseAll(_lock); } }
            if (p.pile == null || away > (p.lane ? LaneReach : Reach)) continue; Stones += p.pile.Count; _masonry.Add(cam, p.pile, away, away < 200f);
            if (p.mesh != null) Graphics.RenderMesh(new RenderParams(_mat) { worldBounds = new Bounds(s.at + p.middle, Vector3.one * 2f * p.radius), receiveShadows = true, shadowCastingMode = away < 200f ? ShadowCastingMode.On : ShadowCastingMode.Off }, p.mesh, 0, Matrix4x4.Translate(s.at));
        }
    }
    static float Flat(Vector3 d) => Mathf.Sqrt(d.x * d.x + d.z * d.z);
    static Standing Parts(Standing s)
    {
        var o = new List<Part>(); for (int i = 0; i < s.floor.Length; i++) { if (s.v.built?[i] != null) continue; var h = s.v.plan.houses[i]; o.Add(new Part { house = i, middle = new Vector3(h.at.x, s.floor[i] + 0.4f * h.hut.high, h.at.y), radius = 0.75f * h.hut.high + 0.6f }); }
        for (int i = 0; i < s.v.plan.walls.Count; i++) { var w = s.v.plan.walls[i]; var m = 0.5f * (w.a + w.b); o.Add(new Part { wall = i, middle = new Vector3(m.x, s.Ground(m.x, m.y) + 0.5f, m.y), radius = 0.5f * (w.b - w.a).magnitude + 1.5f }); }
        // the lanes and the hearth, in squares
        var plan = s.v.plan; if (!s.v.lone) { int n = Mathf.CeilToInt((plan.yard + 4f) / Tile); for (int j = -n; j < n; j++) for (int i = -n; i < n; i++) { var c = new Vector2(i, j) * Tile; var m = c + 0.5f * Tile * Vector2.one; bool any = Mathf.Abs(plan.hearth.x - m.x) < 0.5f * Tile + 1f && Mathf.Abs(plan.hearth.y - m.y) < 0.5f * Tile + 1f; for (int k = 0; k < 169 && !any; k++) any = plan.Street(c + new Vector2(k % 13, k / 13)) < 0.6f; if (any) o.Add(new Part { lane = true, corner = c, middle = new Vector3(m.x, s.Ground(m.x, m.y), m.y), radius = 0.72f * Tile + 1.5f }); } }
        s.parts = o.ToArray(); return s;
    }
    static void Lay(Part p, Data d) { Lay(ref p.mesh, d); p.stones = d.stones; }
    public static void Lay(ref Mesh mesh, Data d)
    {
        if (mesh == null) mesh = new Mesh { name = "Stones", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 }; else mesh.Clear(); mesh.SetVertexBufferParams(d.corners.Length, kCorner); mesh.SetVertexBufferData(d.corners, 0, 0, d.corners.Length); mesh.SetIndexBufferParams(d.triangles.Length, IndexFormat.UInt32); mesh.SetIndexBufferData(d.triangles, 0, 0, d.triangles.Length); mesh.subMeshCount = 1; mesh.SetSubMesh(0, new SubMeshDescriptor(0, d.triangles.Length), MeshUpdateFlags.DontRecalculateBounds); mesh.bounds = d.box; mesh.UploadMeshData(false);
    }

    // ---- the thread: the nearest first
    void Work()
    {
        try
        {
            while (!_over)
            {
                (Standing s, Part p, int level) job; lock (_lock) { while (!_over && _todo.Count == 0) Monitor.Wait(_lock, 500); if (_over) return; int best = 0; float least = 1e30f; for (int i = 0; i < _todo.Count; i++) { float a = (_todo[i].s.at + _todo[i].p.middle - _you).sqrMagnitude; if (a < least) { least = a; best = i; } } job = _todo[best]; _todo.RemoveAt(best); }
                Data d = null; bool big = job.level == 1; var q = job.p.house >= 0 ? House(job.s, job.p.house, big, out d) : job.p.lane ? Lanes(job.s, job.p.corner) : Wall(job.s, job.p.wall, big); lock (_lock) if (job.p.asked == job.level) { job.p.done = d; job.p.donePile = q; job.p.doneLevel = job.level; }
            }
        }
        catch (Exception e) { _wrong = "stone huts: " + e.Message; Debug.LogException(e); }
    }

    // What the place gives to build with: granite and hard sandstone split into slabs in every other village, the rest is broken field stone
    public static StoneForm Kind(SiteGround rock, uint seed) => (rock == SiteGround.Granite || rock == SiteGround.Sandstone) && TerrainNoise.Hash(seed, 3u, 17u) % 2u == 0u ? StoneForm.Slab : StoneForm.Fieldstone;
    static StoneSet.Of Mason(Standing s) => Kind(s.v.rock, s.v.seed) == StoneForm.Slab ? StoneSet.Of.Slab : StoneSet.Of.Field;
    // Its stones, and the slabs over door and window as a mesh of their own. big: for far off
    public static WorldMasonry.Pile House(Standing s, int i, bool big, out Data slabs)
    {
        var h = s.v.plan.houses[i]; float floor = s.floor[i]; float Ground(Vector3 p) { var q = Standing.Turn(h.turn, p); return s.Ground(q.x + h.at.x, q.z + h.at.y) - floor; } var with = Mason(s); var l = new List<StoneSet.Stone>(); var mid = s.at + new Vector3(h.at.x, floor, h.at.y);
        StoneSet.Get(with).Fill(l, p => { float d = h.hut.Inside(p); return p.y > 0.4f || d < 0f ? d : Mathf.Min(d, p.y - Ground(p) + 0.3f); }, h.hut.Box, big ? 1 : 0, h.seed, s.v.rock, big ? 0.5f : 0.6f, big ? 0.6f : 0.34f, null, p => mid + Standing.Turn(h.turn, p), h.turn, p => Room(h.hut, p)); if (!big) StoneSight.Mark(l, StoneSet.Get(with), h.hut, p => mid + Standing.Turn(h.turn, p)); var pile = new WorldMasonry.Pile(); pile.Add(with, l);
        var o = new Pile(s.v.rock); uint k = h.seed; foreach (var (at, turn, half) in h.hut.Slabs()) o.Add(RockTiles.Slab(at, turn, half, k++, big ? 1 : 3), h, floor); slabs = o.Done(); return pile;
    }
    public static WorldMasonry.Pile Wall(Standing s, int i, bool big)
    {
        var w = s.v.plan.walls[i]; Vector2 m = 0.5f * (w.a + w.b), half = 0.5f * new Vector2(Mathf.Abs(w.b.x - w.a.x), Mathf.Abs(w.b.y - w.a.y)), d = w.b - w.a; float low = 1e9f, high = -1e9f; for (int k = 0; k <= 8; k++) { var q = Vector2.Lerp(w.a, w.b, k / 8f); float g = s.Ground(q.x, q.y); low = Mathf.Min(low, g); high = Mathf.Max(high, g); } float Off(Vector2 q) { float t = Mathf.Clamp01(Vector2.Dot(q - w.a, d) / d.sqrMagnitude); return (q - w.a - t * d).magnitude; }
        var with = Mason(s); var l = new List<StoneSet.Stone>(); StoneSet.Get(with).Fill(l, p => { var q = new Vector2(p.x, p.z); float off = Off(q); return off > w.thick + 0.3f ? w.thick - off : StoneVillage.Inside(w, q, p.y - s.Ground(p.x, p.z)); }, new Bounds(new Vector3(m.x, 0.5f * (low + high + w.high), m.y), new Vector3(2f * half.x + 1f, high - low + 1.6f * w.high + 0.6f, 2f * half.y + 1f)), big ? 1 : 0, s.v.seed + (uint)i, s.v.rock, big ? 0.4f : 0.55f, big ? 0.6f : 0.3f,
            (x, z) => { if (Off(new Vector2(x, z)) > 0.6f * w.thick + (big ? 0.7f : 0.4f)) return default; float g = s.Ground(x, z); return new Vector2(g - 0.5f, g + 1.6f * w.high); }, p => s.at + p); var o = new WorldMasonry.Pile(); o.Add(with, l); return o;
    }
    // How light it is there: dark in the room, but for what comes in at the door
    static float Room(StoneHut h, Vector3 p) { float room = SiteRules.Smooth(-0.05f, 0.3f, h.Room(p) + 0.1f), door = SiteRules.Smooth(3.2f, 0.8f, (p - new Vector3(0f, 0.9f, h.room + 0.4f)).magnitude); return Mathf.Lerp(1f, 0.16f + 0.5f * door, room); }
    // Flat stones side by side, laid level first and then each let down on its own bit of ground; and the ring round the fire. Each belongs to the square its middle is in
    public static WorldMasonry.Pile Lanes(Standing s, Vector2 c)
    {
        var plan = s.v.plan; var o = new WorldMasonry.Pile(); bool Mine(Vector3 p) => p.x >= c.x && p.x < c.x + Tile && p.z >= c.y && p.z < c.y + Tile; var box = new Bounds(new Vector3(c.x + 0.5f * Tile, 0.075f, c.y + 0.5f * Tile), new Vector3(Tile, 0.4f, Tile)); var l = new List<StoneSet.Stone>();
        StoneSet.Get(StoneSet.Of.Paving).Fill(l, plan.Laid, box, 0, s.v.seed % 991u * 2u, s.v.rock, 0.46f, 0.35f, null, p => s.at + new Vector3(p.x, p.y + s.Ground(p.x, p.z) - 0.09f, p.z), 0f, null, Mine); o.Add(StoneSet.Of.Paving, l); if (Mathf.Abs(plan.hearth.x - c.x - 0.5f * Tile) > 0.5f * Tile + 1f || Mathf.Abs(plan.hearth.y - c.y - 0.5f * Tile) > 0.5f * Tile + 1f) return o;
        l.Clear(); StoneSet.Get(StoneSet.Of.Field).Fill(l, plan.Ring, box, 2, s.v.seed % 983u, s.v.rock, 0.46f, 0.35f, null, p => s.at + new Vector3(p.x, p.y + s.Ground(p.x, p.z) - 0.04f, p.z), 0f, null, Mine); o.Add(StoneSet.Of.Field, l); return o;
    }

    public static ushort Half(float v) => Pile.Half(v);
    public static Color Tint(SiteGround rock, uint id) => Pile.Tint(rock, id);
    // Rocks as they lie; deep: metres under the top of the heap
    public static Data Heaped(List<RockTiles.Rock> rocks, SiteGround of, Func<Vector3, float> deep) { var o = new Pile(of); foreach (var r in rocks) o.Add(r, deep); return o.Done(); }
    // Stones into one mesh. Colour: the stone's own (its square root), alpha how much sky it sees
    sealed class Pile
    {
        readonly List<Corner> _c = new List<Corner>(); int _stones; Vector3 _low = Vector3.one * 1e9f, _high = Vector3.one * -1e9f; readonly List<int> _t = new List<int>(); readonly SiteGround _rock; public Pile(SiteGround rock) { _rock = rock; }
        static float U(uint a, uint b) => (TerrainNoise.Hash(a, b, 1u) >> 8) * (1f / 16777216f);
        static readonly Vector3 kPale = new Vector3(0.46f, 0.42f, 0.345f), kWarm = new Vector3(0.40f, 0.30f, 0.19f), kGrey = new Vector3(0.29f, 0.29f, 0.28f), kDark = new Vector3(0.17f, 0.165f, 0.16f), kRed = new Vector3(0.42f, 0.22f, 0.13f), kOchre = new Vector3(0.47f, 0.33f, 0.18f), kRose = new Vector3(0.36f, 0.29f, 0.26f);
        // The rock of the place, its kinds mixed
        public static Color Tint(SiteGround rock, uint id)
        {
            float t = U(id, 1), u = U(id, 2); t *= t; Vector3 a, b; switch (rock) { case SiteGround.Dolomite: a = kPale; b = u < 0.25f ? kWarm : kGrey; break; case SiteGround.Sandstone: a = kOchre; b = u < 0.6f ? kRed : kPale; break; case SiteGround.DesertRock: a = kWarm; b = u < 0.5f ? kRed : kDark; break; default: a = kGrey; b = u < 0.35f ? kRose : u < 0.7f ? kDark : kPale; break; }
            var c = Vector3.Lerp(a, b, t) * (0.8f + 0.4f * U(id, 3)); return new Color(c.x, c.y, c.z);
        }
        // 16 bit float, rounded; by hand, as this runs on a thread
        public static ushort Half(float v) { int b = BitConverter.SingleToInt32Bits(v), sign = b >> 16 & 0x8000, e = (b >> 23 & 255) - 112; if (e <= 0) return (ushort)sign; int h = (e << 10 | b >> 13 & 1023) + (b >> 12 & 1); return (ushort)(sign | Math.Min(h, 0x7bff)); }
        static sbyte S(float v) => (sbyte)Mathf.RoundToInt(127f * Mathf.Clamp(v, -1f, 1f)); static float D(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        // The turn whose columns are x, y and x cross y
        static Vector4 Lay(Vector3 x, Vector3 y)
        {
            var z = Vector3.Cross(x, y); float t = x.x + y.y + z.z; Vector4 q; if (t > 0f) q = new Vector4(y.z - z.y, z.x - x.z, x.y - y.x, t + 1f); else if (x.x > y.y && x.x > z.z) q = new Vector4(1f + x.x - y.y - z.z, y.x + x.y, z.x + x.z, y.z - z.y); else if (y.y > z.z) q = new Vector4(y.x + x.y, 1f + y.y - x.x - z.z, z.y + y.z, z.x - x.z); else q = new Vector4(z.x + x.z, z.y + y.z, 1f + z.z - x.x - y.y, x.y - y.x); return q.normalized;
        }
        void One(RockTiles.Rock r, Vector3 at, float turn, Func<Vector3, float> open)
        {
            int from = _c.Count; _stones++; var c = Tint(_rock, r.id); byte B(float v) => (byte)(255f * Mathf.Sqrt(Mathf.Clamp01(v)) + 0.5f); var q = Lay(Standing.Turn(turn, r.bedX), Standing.Turn(turn, r.bedY)); var bz = Vector3.Cross(r.bedX, r.bedY);
            var k = new Corner { colour = new Color32(B(c.r), B(c.g), B(c.b), 255), kind = Half((int)r.kind + 0.03f + 0.9f * U(r.id, 7)), qx = S(q.x), qy = S(q.y), qz = S(q.z), qw = S(q.w) };
            for (int i = 0; i < r.points.Length; i++) { var o = r.points[i]; var p = r.at + o; var n = Standing.Turn(turn, r.normals[i]); k.colour.a = (byte)(255f * Mathf.Clamp01(open(p))); k.p = at + Standing.Turn(turn, p); k.nx = S(n.x); k.ny = S(n.y); k.nz = S(n.z); k.x = Half(D(o, r.bedX)); k.y = Half(D(o, r.bedY)); k.z = Half(D(o, bz)); _low = Vector3.Min(_low, k.p); _high = Vector3.Max(_high, k.p); _c.Add(k); } foreach (int t in r.triangles) _t.Add(from + t);
        }
        static float Gap(float deep) => Mathf.Lerp(1f, 0.25f, SiteRules.Smooth(-0.02f, 0.2f, deep));
        public void Add(RockTiles.Rock r, StoneVillage.House h, float floor) => One(r, new Vector3(h.at.x, floor, h.at.y), h.turn, p => Gap(h.hut.Inside(p)) * Room(h.hut, p));
        public void Add(RockTiles.Rock r, Func<Vector3, float> deep) => One(r, Vector3.zero, 0f, p => Gap(deep(p)));
        public Data Done() => new Data { corners = _c.ToArray(), triangles = _t.ToArray(), stones = _stones, box = _c.Count > 0 ? new Bounds(0.5f * (_low + _high), _high - _low) : default };
    }

    public void Dispose() { Leave(); _over = true; lock (_lock) Monitor.PulseAll(_lock); UnityEngine.Object.Destroy(_mat); }
}
