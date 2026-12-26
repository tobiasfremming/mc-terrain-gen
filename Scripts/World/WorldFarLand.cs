using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The land beyond the terrain's chunks, to 49 km: seven square rings of a grid, each twice as wide and coarse as the one inside it, with the heights of the same WorldGround the chunks are made
// from. Only to look at. First all of it comes roughly, then each ring as it should be, from near to far. A ring is worked out anew on a thread when you have moved on; where something finer lies over it, it is sunk (WorldGround.shader), so nothing pokes through. WORLD.md
public sealed class WorldFarLand : IDisposable
{
    public const int Rings = 7, Half = 192; const float kFinest = 4f; const int kSide = 2 * Half + 1, kGrain = 32, kHole = 56;       // Half, kGrain, kHole in cells: from the middle to the edge, how its middle moves, the hole's half
    public static float Cell(int ring) => kFinest * (1 << ring);
    public static float Reach => Cell(Rings - 1) * Half;

    struct Point { public Vector3 at, up; public float under, rock; }      // rock: WorldGround.Cover. under: m down to the lowest point beside it. Sunk by that too, or beside a high wall it would hang outside the rock like a skin
    sealed class Done { public bool rough; public int ring; public Vector2 middle; public Point[] points; }
    readonly WorldGround _ground; readonly Material _mat; readonly Mesh[] _mesh = new Mesh[Rings]; readonly Vector2[] _middle = new Vector2[Rings]; readonly bool[] _there = new bool[Rings], _fine = new bool[Rings]; readonly MaterialPropertyBlock[] _block = new MaterialPropertyBlock[Rings];
    volatile Done _done; volatile bool _over; volatile string _wrong; bool _rough; Thread _work; static int[] s_whole, s_holed;
    static readonly int kFiner = Shader.PropertyToID("_Finer"), kSink = Shader.PropertyToID("_Sink"), kFinerUp = Shader.PropertyToID("_FinerUp"); const int kRough = 4; const float kMap = 64f;      // m between rough points: from there on the first look is the map alone
    public string Wrong => _wrong; public bool Ready { get { foreach (bool t in _fine) if (!t) return false; return true; } } public bool Rough { get { foreach (bool t in _there) if (!t) return false; return true; } }

    public WorldFarLand(WorldGround ground, Material mat) { _ground = ground; _mat = mat; for (int i = 0; i < Rings; i++) _block[i] = new MaterialPropertyBlock(); }

    const int kApart = 3;       // up to this ring the landforms with meshes of their own are left out; further off they are heights like all else
    public bool LeavesOut(Vector3 at) { float half = Half * Cell(kApart) - 100f; return _there[kApart] && Mathf.Abs(at.x - _middle[kApart].x) < half && Mathf.Abs(at.z - _middle[kApart].y) < half; }
    public static Vector2 Middle(int ring, Vector2 you) { float s = Cell(ring) * kGrain; return new Vector2(Mathf.Round(you.x / s) * s, Mathf.Round(you.y / s) * s); }
    public static bool Moved(int ring, Vector2 middle, Vector2 you) => Mathf.Max(Mathf.Abs(you.x - middle.x), Mathf.Abs(you.y - middle.y)) > 0.75f * Cell(ring) * kGrain;

    // Where MCChunkManager's outermost ring of chunks lies round you: middle and half. As its ComputeBoxes
    public static Vector4 Chunks(Vector3 you, int levels, int extent, float size)
    {
        Vector2Int c = new Vector2Int(Mathf.FloorToInt(you.x / (2f * size) + 0.5f), Mathf.FloorToInt(you.z / (2f * size) + 0.5f)), m = 2 * c - Vector2Int.one * (2 * (extent / 4)); for (int k = 1; k < levels; k++) { m = new Vector2Int(Parent(m.x, extent), Parent(m.y, extent)); size *= 2f; }
        float half = 0.5f * extent * size; return new Vector4(m.x * size + half, m.y * size + half, half, half);
    }
    static int Parent(int child, int extent) { int c = child >> 1, lo = c - extent / 2 + 1, hi = c - 1, m = Mathf.Clamp(c - extent / 4, lo, hi); return (m & 1) == 0 ? m : m + 1 <= hi ? m + 1 : m - 1; }

    // The ring to work out next, -1: none. First every one roughly, then the nearest as it should be, and the others when the chunks round you are done (they need the same processor) or you have moved
    public static int Next(bool[] there, bool[] fine, Func<int, bool> moved, bool chunksDone, out bool rough)
    {
        rough = true; for (int i = 0; i < Rings; i++) if (!there[i]) return i; rough = false; for (int i = 0; i < Rings; i++) if (!fine[i] && (i == 0 || chunksDone) || moved(i)) return i; return -1;
    }
    // The chunks' place: Chunks; up: its middle and half the other way. there: they are made, so where they are this land is left out
    public void Draw(Vector3 you, Vector4 chunks, Vector2 up, bool there)
    {
        var d = _done; if (d != null) { _done = null; _work = null; Put(d); }
        var p = new Vector2(you.x, you.z); int next = _work == null && _wrong == null ? Next(_there, _fine, i => Moved(i, _middle[i], p), there, out _rough) : -1; if (next >= 0)
        {
            int ring = next; bool rough = _rough; var m = Middle(ring, p); _work = new Thread(() => { try { var o = Make(_ground, ring, m, rough ? kRough : 1, () => _over); if (!_over) _done = new Done { rough = rough, ring = ring, middle = m, points = o }; } catch (Exception e) { _wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "World far land", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
        }
        for (int i = 0; i < Rings; i++)
        {
            if (!_there[i]) continue; float half = i > 0 ? Cell(i - 1) * Half : 0f; bool finer = i == 0 || _there[i - 1]; var b = _block[i]; b.SetVector(kFiner, i == 0 ? chunks : finer ? new Vector4(_middle[i - 1].x, _middle[i - 1].y, half, half) : new Vector4(0f, 0f, -1f, -1f));
            b.SetVector(kSink, new Vector4(1.5f * Cell(i), i == 0 && there ? 1f : 0f, 0f, 1f)); b.SetVector(kFinerUp, i == 0 ? new Vector4(up.x, up.y, 0f, 0f) : new Vector4(0f, 1e6f, 0f, 0f));      // x: how far, y: left out where the chunks are, w: far land
            Graphics.RenderMesh(new RenderParams(_mat) { matProps = b, worldBounds = new Bounds(new Vector3(_middle[i].x, 0f, _middle[i].y), new Vector3(2f * Half * Cell(i), 24000f, 2f * Half * Cell(i))), receiveShadows = true, shadowCastingMode = ShadowCastingMode.Off }, _mesh[i], 0, Matrix4x4.Translate(new Vector3(_middle[i].x, 0f, _middle[i].y)));
        }
    }

    // The points of a ring, row by row from the south-west, then its edge once more, lower: a skirt over the cracks to the next ring
    // rough: only every so many points are looked for, the others lie between them
    static Point[] Make(WorldGround g, int ring, Vector2 middle, int rough = 1, Func<bool> stop = null)
    {
        float cell = Cell(ring); int n = kSide + 2; var h = new float[n * n]; var r = new float[n * n]; if (rough == 1) g.Raise(middle.x - (Half + 1) * cell, middle.y - (Half + 1) * cell, middle.x + (Half + 1) * cell, middle.y + (Half + 1) * cell, cell, stop); if (rough > 1) Roughly(g, middle, cell, n, rough, h, r, stop, ring <= kApart); else Rows(n, j => { if (stop != null && stop()) return; for (int i = 0, k = j * n; i < n; i++, k++) { float x = middle.x + (i - 1 - Half) * cell, z = middle.y + (j - 1 - Half) * cell; h[k] = g.Shown(x, z, cell, ring <= kApart, out r[k]); } });
        // a wall is bare from its foot to its edge, whatever grows over and under it
        float Bare(int c, float under) { if (r[c] >= 0f) return under > 1.5f * cell ? 0f : r[c]; for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { int q = c + b * n + a; if (r[q] >= 0f && h[q] > h[c] + 1.5f * cell) return 0f; } return r[c]; }
        var o = new Point[kSide * kSide + 4 * kSide]; for (int j = 0, k = 0; j < kSide; j++) for (int i = 0; i < kSide; i++, k++) { int c = (j + 1) * n + i + 1; o[k] = new Point { at = new Vector3((i - Half) * cell, h[c], (j - Half) * cell), up = new Vector3(h[c - 1] - h[c + 1], 2f * cell, h[c - n] - h[c + n]).normalized, under = h[c] - Mathf.Min(Mathf.Min(Mathf.Min(h[c - n - 1], h[c - n]), Mathf.Min(h[c - n + 1], h[c - 1])), Mathf.Min(Mathf.Min(h[c], h[c + 1]), Mathf.Min(h[c + n - 1], Mathf.Min(h[c + n], h[c + n + 1])))) }; o[k].rock = Bare(c, o[k].under); }
        for (int s = 0, k = kSide * kSide; s < 4; s++) for (int i = 0; i < kSide; i++, k++) { o[k] = o[Edge(s, i)]; o[k].at.y -= 2f * cell; } return o;
    }
    static void Roughly(WorldGround g, Vector2 middle, float cell, int n, int by, float[] h, float[] r, Func<bool> stop, bool apart)
    {
        int half = (Half + 1 + by - 1) / by, m = 2 * half + 2; float step = by * cell; bool map = step >= kMap; if (!map) g.Raise(middle.x - half * step, middle.y - half * step, middle.x + (half + 1) * step, middle.y + (half + 1) * step, step, stop); var a = new float[m * m]; var b = new float[m * m]; Rows(m, j => { if (stop != null && stop()) return; for (int i = 0, k = j * m; i < m; i++, k++) { float x = middle.x + (i - half) * step, z = middle.y + (j - half) * step; b[k] = -1f; a[k] = map ? g.Map(x, z, step) : g.Shown(x, z, step, apart, out b[k]); } });
        for (int j = 0, k = 0; j < n; j++) for (int i = 0; i < n; i++, k++) { int u = i - 1 - Half + half * by, v = j - 1 - Half + half * by, q = v / by * m + u / by; float fu = u % by / (float)by, fv = v % by / (float)by; h[k] = Mathf.Lerp(Mathf.Lerp(a[q], a[q + 1], fu), Mathf.Lerp(a[q + m], a[q + m + 1], fu), fv); r[k] = b[q + (fu > 0.5f ? 1 : 0) + (fv > 0.5f ? m : 0)]; }
    }
    // Row by row on a few threads of our own, in blocks as wide as a tile of the ground
    static void Rows(int n, Action<int> row)
    {
        int next = 0; Exception wrong = null; void Work() { try { for (int b; (b = Interlocked.Increment(ref next) - 1) * 32 < n;) for (int j = b * 32; j < Mathf.Min(n, b * 32 + 32); j++) row(j); } catch (Exception e) { wrong = e; } }
        var more = new Thread[Mathf.Clamp(Environment.ProcessorCount / 4, 0, 4)]; for (int i = 0; i < more.Length; i++) { more[i] = new Thread(Work) { IsBackground = true, Name = "World far land", Priority = System.Threading.ThreadPriority.BelowNormal }; more[i].Start(); } Work(); foreach (var t in more) t.Join(); if (wrong != null) throw new Exception("far land", wrong);
    }
    public static float[] Rock(WorldGround g, int ring, Vector2 middle) => Array.ConvertAll(Make(g, ring, middle), p => p.rock);
    public static Vector3[] Points(WorldGround g, int ring, Vector2 middle, bool rough = false) => Array.ConvertAll(Make(g, ring, middle, rough ? kRough : 1), p => p.at);
    public static float[] Under(WorldGround g, int ring, Vector2 middle) => Array.ConvertAll(Make(g, ring, middle), p => p.under);
    static int Edge(int side, int i) => side == 0 ? i : side == 1 ? (kSide - 1) * kSide + i : side == 2 ? i * kSide : i * kSide + kSide - 1;

    static int[] Triangles(bool hole)
    {
        var t = new System.Collections.Generic.List<int>(6 * (kSide - 1) * (kSide - 1) + 48 * kSide);
        for (int j = 0; j < kSide - 1; j++) for (int i = 0; i < kSide - 1; i++) { if (hole && i >= Half - kHole && i < Half + kHole && j >= Half - kHole && j < Half + kHole) continue; int a = j * kSide + i; t.Add(a); t.Add(a + kSide); t.Add(a + 1); t.Add(a + 1); t.Add(a + kSide); t.Add(a + kSide + 1); }
        for (int s = 0; s < 4; s++) for (int i = 0; i < kSide - 1; i++) { int a = Edge(s, i), b = Edge(s, i + 1), c = kSide * kSide + s * kSide + i, d = c + 1; foreach (int k in new[] { a, b, c, b, d, c, a, c, b, b, c, d }) t.Add(k); } return t.ToArray();      // seen from both sides
    }

    void Put(Done d)
    {
        int r = d.ring; var m = _mesh[r]; bool made = m == null; if (made)
        {
            var t = r == 0 ? s_whole ??= Triangles(false) : s_holed ??= Triangles(true); m = _mesh[r] = new Mesh { name = "World far land " + r, hideFlags = HideFlags.HideAndDontSave }; m.MarkDynamic(); m.SetVertexBufferParams(d.points.Length, new VertexAttributeDescriptor(VertexAttribute.Position), new VertexAttributeDescriptor(VertexAttribute.Normal), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2)); m.SetIndexBufferParams(t.Length, IndexFormat.UInt32);
            m.SetIndexBufferData(t, 0, 0, t.Length, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices); m.subMeshCount = 1; m.SetSubMesh(0, new SubMeshDescriptor(0, t.Length), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        }
        m.SetVertexBufferData(d.points, 0, 0, d.points.Length, 0, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices); float w = Half * Cell(r); m.bounds = new Bounds(Vector3.zero, new Vector3(2f * w, 24000f, 2f * w)); _middle[r] = d.middle; _there[r] = true; _fine[r] = !d.rough;
    }

    public void Dispose() { _over = true; foreach (var m in _mesh) if (m != null) UnityEngine.Object.Destroy(m); }
}

// The same ground for the wind: it adds to the heights of the weather's map
public sealed class WorldGroundWind : IWindTerrain
{
    readonly WorldGround _g; readonly WindModel _map; public WorldGroundWind(WorldGround g, WindModel map) { _g = g; _map = map; }
    public float Height(double mx, double mz, float filter) => _g.Height((float)(mx - _g.x), (float)(mz - _g.z), Mathf.Max(filter, 4f)) - _map.MapElevation(mx, mz);
}
