using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// What people have made of the Mediterranean hills (MediHills): the dry stone walls of their fields and terraces, laid of the same stones as the huts (RockTiles), and the wheat and barley that stands in the fields.
// Squares of 16 m near you, each with its stones and its stems; further off a square of 64 m has the field walls as plain ridges, and the terraces are steps of the land itself. Worked out on a thread, the nearest first
public sealed class WorldFields : IDisposable
{
    public const float Small = 16f, Large = 64f, Near = 150f, Reach = 850f, Stems = 62f; const int kSide = 4; const float kCoarse = 75f;      // beyond: fewer, bigger stones
   
    public enum Sort { Wheat, Barley, Young, None }
    [StructLayout(LayoutKind.Sequential)] public struct Vert { public Vector3 pos, normal; public Vector4 color; }
    public sealed class Sown { public Vert[] corners; public uint[][] cells; public Bounds box; }
    sealed class Tile { public Block b; public float x, z; public Vector3 middle; public WorldMasonry.Pile pile, done; public int level = -1, asked = -1, doneLevel; public Mesh[] stand; public GrassSystem.Slot[] slots; public bool wantsStems, hasStems; public Sown sown; }
    sealed class Block { public MediHills f; public int i, j; public Vector3 middle, at; public Mesh far; public WorldVillages.Data done; public bool asked, ready; public Tile[] tiles; }
    struct Job { public Block b; public Tile t; public int what; public Vector3 at; }      // what: -2 the ridges of a block, -1 the stems of a tile, else its stones, 1: the coarse ones
    sealed class Crop { public GrassSettings copy; public GrassSystem sys; public readonly List<GrassSystem.Slot> slots = new List<GrassSystem.Slot>(); }

    readonly Material _mat; readonly WorldMasonry _masonry; readonly GrassSettings _stand, _awn; readonly Crop[] _crops = new Crop[(int)Sort.None]; readonly Dictionary<(MediHills, int, int), Block> _blocks = new Dictionary<(MediHills, int, int), Block>(); readonly List<Job> _todo = new List<Job>(); readonly object _lock = new object(); readonly List<(Vector3 at, float r)> _dug = new List<(Vector3, float)>(); Thread[] _work; volatile bool _over; volatile string _wrong; WorldGround _ground; Vector3 _you; int _frame;
    public string Wrong => _wrong; public int Stones { get; private set; } public int Triangles { get; private set; } public int Waiting { get { lock (_lock) return _todo.Count; } }

    public WorldFields(Shader stone, WorldMasonry masonry, Texture2DArray relief, GrassSettings stand, GrassSettings awn) { _masonry = masonry; _stand = stand; _awn = awn; _mat = new Material(stone) { name = "Field walls", hideFlags = HideFlags.HideAndDontSave }; if (relief != null) _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", relief != null ? 1f : 0f); }
    public void Stand(WorldGround g) { Leave(); _ground = g; }
    public void Leave() { lock (_lock) { _todo.Clear(); _dug.Clear(); } foreach (var b in _blocks.Values) Drop(b); _blocks.Clear(); _ground = null; _frame = 0; }
    static void Gone(ref Mesh m) { if (m != null) UnityEngine.Object.Destroy(m); m = null; }
    void Drop(Block b) { lock (_lock) _todo.RemoveAll(q => q.b == b); Gone(ref b.far); if (b.tiles != null) foreach (var t in b.tiles) Drop(t); b.tiles = null; }
    void Drop(Tile t) { t.pile = null; Mow(t); }
    void Mow(Tile t) { if (t.slots != null) for (int k = 0; k < t.slots.Length; k++) if (t.slots[k] != null) { _crops[k].slots.Remove(t.slots[k]); _crops[k].sys.Release(t.slots[k]); } if (t.stand != null) for (int k = 0; k < t.stand.Length; k++) Gone(ref t.stand[k]); t.slots = null; t.stand = null; t.hasStems = t.wantsStems = false; lock (_lock) t.sown = null; }

    void Ask(Job j) { lock (_lock) { _todo.RemoveAll(q => q.b == j.b && q.t == j.t && (q.what < 0) == (j.what < 0) && (j.what >= 0 || q.what == j.what)); _todo.Add(j); if (_work == null) { _work = new Thread[2]; for (int i = 0; i < _work.Length; i++) { _work[i] = new Thread(Work) { IsBackground = true, Name = "Fields and walls", Priority = System.Threading.ThreadPriority.BelowNormal }; _work[i].Start(); } } Monitor.PulseAll(_lock); } }
    static float Box(Vector3 middle, float half, Vector3 you) { float x = Mathf.Max(0f, Mathf.Abs(middle.x - you.x) - half), z = Mathf.Max(0f, Mathf.Abs(middle.z - you.z) - half), y = Mathf.Max(0f, Mathf.Abs(middle.y - you.y) - 25f); return Mathf.Sqrt(x * x + y * y + z * z); }

    // Which blocks there are round you
    void Look()
    {
        var gone = new List<(MediHills, int, int)>(); foreach (var p in _blocks) if (Box(p.Value.middle, 0.5f * Large, _you) > Reach + 100f) gone.Add(p.Key); foreach (var k in gone) { Drop(_blocks[k]); _blocks.Remove(k); }
        foreach (var any in _ground.forms.all) if (any is MediHills f && f.Hamlets.Length > 0)
        {
            float ox = (float)(f.x - _ground.x), oz = (float)(f.z - _ground.z), lx = _you.x - ox, lz = _you.z - oz; if (lx * lx + lz * lz > (f.reach + Reach) * (f.reach + Reach)) continue; int r = Mathf.CeilToInt(Reach / Large), ci = Mathf.FloorToInt(lx / Large), cj = Mathf.FloorToInt(lz / Large);
            for (int j = cj - r; j <= cj + r; j++) for (int i = ci - r; i <= ci + r; i++)
            {
                float x = (i + 0.5f) * Large, z = (j + 0.5f) * Large; if ((x - lx) * (x - lx) + (z - lz) * (z - lz) > Reach * Reach || _blocks.ContainsKey((f, i, j)) || !Worked(f, x, z)) continue;
                _blocks[(f, i, j)] = new Block { f = f, i = i, j = j, at = new Vector3(ox, f.level, oz), middle = new Vector3(ox + x, f.Level(x, z) + f.Foot(x, z), oz + z) };
            }
        }
    }
    static bool Worked(MediHills f, float x, float z) { foreach (var h in f.Hamlets) if ((new Vector2(x, z) - h.at).magnitude < 1.5f * h.reach + Large) return true; return false; }

    public void Draw(Camera cam)
    {
        if (_ground?.forms == null || _wrong != null) return; _you = cam.transform.position; if (_frame++ % 30 == 0) Look(); Stones = Triangles = 0;
        foreach (var b in _blocks.Values)
        {
            float away = Box(b.middle, 0.5f * Large, _you); if (away > Reach) continue; if (!b.asked) { b.asked = true; Ask(new Job { b = b, what = -2, at = b.middle }); }
            WorldVillages.Data d; lock (_lock) { d = b.done; b.done = null; } if (d != null) { if (d.stones > 0) WorldVillages.Lay(ref b.far, d); b.ready = true; }
            if (b.tiles == null && away < Near) { b.tiles = new Tile[kSide * kSide]; for (int k = 0; k < b.tiles.Length; k++) { float x = b.i * Large + k % kSide * Small, z = b.j * Large + k / kSide * Small; b.tiles[k] = new Tile { b = b, x = x, z = z, middle = b.at + new Vector3(x + 0.5f * Small, Lean(b.f, x + 0.5f * Small, z + 0.5f * Small) + b.f.Foot(x + 0.5f * Small, z + 0.5f * Small), z + 0.5f * Small) }; } }
            else if (b.tiles != null && away > Near + 40f) { foreach (var t in b.tiles) { lock (_lock) _todo.RemoveAll(q => q.t == t); Drop(t); } b.tiles = null; }
            bool whole = b.tiles != null; if (b.tiles != null) foreach (var t in b.tiles) { Step(t); whole &= t.level >= 0; }
            if (!whole) { if (b.far != null) Show(b.far, b.at, ShadowCastingMode.Off); continue; }
            foreach (var t in b.tiles) if (t.pile != null) { float off = Box(t.middle, 0.5f * Small, _you); Stones += t.pile.Count; _masonry.Add(cam, t.pile, off, off < 90f); }
        }
        var biome = GrassSystem.BiomeParams.Uniform(60f, new Color(0.13f, 0.30f, 0.06f), new Color(0.58f, 0.74f, 0.27f)); foreach (var c in _crops) if (c != null && c.slots.Count > 0) c.sys.Render(cam, _you, Vector4.zero, biome, c.slots);
    }
    void Show(Mesh m, Vector3 at, ShadowCastingMode shadow) { Triangles += (int)m.GetIndexCount(0) / 3; var box = m.bounds; box.center += at; Graphics.RenderMesh(new RenderParams(_mat) { worldBounds = box, receiveShadows = true, shadowCastingMode = shadow }, m, 0, Matrix4x4.Translate(at)); }

    void Step(Tile t)
    {
        WorldMasonry.Pile d; int l; Sown s; lock (_lock) { d = t.done; l = t.doneLevel; t.done = null; s = t.sown; t.sown = null; } if (d != null) { t.pile = d.kinds.Count > 0 ? d : null; t.level = l; }
        float away = Box(t.middle, 0.5f * Small, _you); int want = away < kCoarse * (t.level == 0 ? 1.15f : 1f) ? 0 : 1; if (t.level >= 0 && t.pile == null) want = t.asked; if (want != t.asked) { t.asked = want; Ask(new Job { b = t.b, t = t, what = want, at = t.middle }); }
        if (_stand == null) return; if (s != null && t.wantsStems) Sow(t, s); if (!t.wantsStems && away < Stems) { t.wantsStems = true; Ask(new Job { b = t.b, t = t, what = -1, at = t.middle }); } else if (t.wantsStems && away > Stems + 12f) { lock (_lock) _todo.RemoveAll(q => q.t == t && q.what == -1); Mow(t); }
    }
    // Digging leaves a gap in the corn
    public void Dug(Vector3 at, float r) { if (_ground == null) return; lock (_lock) _dug.Add((at, r)); foreach (var b in _blocks.Values) if (b.tiles != null) foreach (var t in b.tiles) if (t.wantsStems && Mathf.Abs(t.middle.x - at.x) < 0.5f * Small + r && Mathf.Abs(t.middle.z - at.z) < 0.5f * Small + r) Ask(new Job { b = b, t = t, what = -1, at = t.middle }); }

    // ---- the stems: the plant lab's own beds of wheat and barley, close enough together to cover a field
    static readonly VertexAttributeDescriptor[] kLayout = { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4) };
    Crop Of(Sort k)
    {
        if (_crops[(int)k] != null) return _crops[(int)k]; var from = k == Sort.Barley && _awn != null ? _awn : _stand; int type = Mathf.Max(0, Array.FindIndex(from.types, q => q.name == (k == Sort.Barley ? "barley" : "wheat"))); var fill = GpuFloraLab.FillFor(from == _awn ? GpuFloraLayout.Layer.StandAwn : GpuFloraLayout.Layer.Stand); fill.perM2 = 30f; fill.ragged = 0.15f; fill.capacity = 12288; var c = GpuFloraLab.BedCopy(from, type, fill, 58f);
        c.thinStart = 30f; c.clusterEdgeHeight = 1f; c.maxSlots = 64; c.maxVisiblePerLod = 65536; if (k == Sort.Young) { var t = c.types[0]; t.heightScale *= 0.62f; t.strawColor = new Color(0.36f, 0.50f, 0.17f); t.headColor = new Color(0.42f, 0.55f, 0.22f); t.flowerPetalColor2 = new Color(0.50f, 0.58f, 0.26f); } return _crops[(int)k] = new Crop { copy = c, sys = new GrassSystem(c) };
    }
    void Sow(Tile t, Sown s)
    {
        Mow(t); t.wantsStems = t.hasStems = true; t.stand = new Mesh[(int)Sort.None]; t.slots = new GrassSystem.Slot[(int)Sort.None]; var biome = GrassSystem.BiomeParams.Uniform(60f, new Color(0.13f, 0.30f, 0.06f), new Color(0.58f, 0.74f, 0.27f)); for (int k = 0; k < (int)Sort.None; k++)
        {
            var idx = s.cells[k]; if (idx.Length == 0) continue; var c = Of((Sort)k); var slot = c.sys.Acquire(); if (slot == null) continue; var m = new Mesh { name = "Field", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 }; m.vertexBufferTarget |= GraphicsBuffer.Target.Raw; m.indexBufferTarget |= GraphicsBuffer.Target.Raw; m.SetVertexBufferParams(s.corners.Length, kLayout); m.SetVertexBufferData(s.corners, 0, 0, s.corners.Length); m.SetIndexBufferParams(idx.Length, IndexFormat.UInt32); m.SetIndexBufferData(idx, 0, 0, idx.Length);
            m.subMeshCount = 1; m.SetSubMesh(0, new SubMeshDescriptor(0, idx.Length) { bounds = s.box, vertexCount = s.corners.Length }, MeshUpdateFlags.DontRecalculateBounds); m.bounds = s.box; var at = new Vector3(t.b.at.x + t.x, 0f, t.b.at.z + t.z); var box = s.box; box.center += at; slot.bounds = box; slot.visible = true; c.sys.Scatter(slot, m, Matrix4x4.Translate(at), 0, biome, Vector4.zero); slot.version = 1; c.slots.Add(slot); t.stand[k] = m; t.slots[k] = slot;
        }
    }

    // ---- the thread
    void Work()
    {
        try
        {
            while (!_over)
            {
                Job j; WorldGround g; lock (_lock) { while (!_over && _todo.Count == 0) Monitor.Wait(_lock, 500); if (_over) return; int best = 0; float least = 1e30f; for (int i = 0; i < _todo.Count; i++) { float a = (_todo[i].at - _you).sqrMagnitude * (_todo[i].what == -2 ? 0.004f : _todo[i].what == -1 ? 0.3f : 1f); if (a < least) { least = a; best = i; } } j = _todo[best]; _todo.RemoveAt(best); g = _ground; } if (g == null) continue;
                if (j.what == -2) { var o = Ridges(j.b.f, j.b.i, j.b.j); lock (_lock) j.b.done = o; }
                else if (j.what == -1) { (Vector3, float)[] dug; lock (_lock) dug = _dug.ToArray(); var o = Cells(g, j.b.f, j.t.x, j.t.z, dug); lock (_lock) if (g == _ground) j.t.sown = o; }
                else { var o = Stonework(j.b.f, j.t.x, j.t.z, j.what == 1, j.b.at); lock (_lock) if (j.t.asked == j.what) { j.t.done = o; j.t.doneLevel = j.what; } }
            }
        }
        catch (ThreadAbortException) { }      // the Editor reloads the scripts
        catch (Exception e) { _wrong = "fields: " + e.Message; Debug.LogException(e); }
    }

    // A landform stands on a plane that may lean; its own heights are from that plane
    static float Lean(MediHills f, float x, float z) => f.leanX * x + f.leanZ * z;
    // The stones of the walls in a square, places from the middle of the landform and its level. Each stone belongs to the square its middle is in
    public static WorldMasonry.Pile Stonework(MediHills f, float x0, float z0, bool big, Vector3 to)
    {
        const float step = 0.25f; const int rim = 3, n = (int)(Small / step) + 1 + 2 * rim; var off = new float[n * n]; var foot = new float[n * n]; var top = new float[n * n]; float low = 1e9f, high = -1e9f, a0 = x0 - rim * step, b0 = z0 - rim * step; bool any = false;
        const int by = 5; int c = (n - 1) / by + 2; var near = new bool[c * c]; for (int k = 0; k < near.Length; k++) near[k] = f.Wall(a0 + k % c * step * by, b0 + k / c * step * by, out float o, out _, out _) && o < 2.2f;      // finely only where a coarse point has one near
        for (int k = 0; k < off.Length; k++) { off[k] = 9f; int e = k / n / by * c + k % n / by; if (!near[e] && !near[e + 1] && !near[e + c] && !near[e + c + 1]) continue; any |= f.Wall(a0 + k % n * step, b0 + k / n * step, out float o, out float p, out float q) && o < 0.7f; if (o > 3f) continue; off[k] = o; foot[k] = p; top[k] = q; if (o < 0.9f && q > p) { low = Mathf.Min(low, p); high = Mathf.Max(high, q); } } if (!any || high <= low) return new WorldMasonry.Pile();
        float In(Vector3 p)
        {
            float u = Mathf.Clamp((p.x - a0) / step, 0f, n - 1.001f), v = Mathf.Clamp((p.z - b0) / step, 0f, n - 1.001f); int i = (int)u, j = (int)v, k = j * n + i; u -= i; v -= j; int m = off[k] < off[k + 1] ? k : k + 1, w = off[k + n] < off[k + n + 1] ? k + n : k + n + 1; if (off[w] < off[m]) m = w; if (off[m] > 2f) return -2f;      // heights from the corner nearest the wall: beside it the next terrace has others
            float o = Mathf.Lerp(Mathf.Lerp(off[k], off[k + 1], u), Mathf.Lerp(off[k + n], off[k + n + 1], u), v); return MediHills.InWall(o, foot[m], top[m], p.y);
        }
        // only up and down along a wall, not through all the air of the square
        Vector2 Between(float x, float z) { int i = Mathf.RoundToInt((x - a0) / step), j = Mathf.RoundToInt((z - b0) / step), r = big ? 3 : 2; float from = 1e9f, until = -1e9f; for (int v = Mathf.Max(0, j - r); v <= Mathf.Min(n - 1, j + r); v++) for (int u = Mathf.Max(0, i - r); u <= Mathf.Min(n - 1, i + r); u++) { int k = v * n + u; if (off[k] > 0.6f) continue; from = Mathf.Min(from, foot[k]); until = Mathf.Max(until, top[k]); } return new Vector2(from - 0.3f, until + 0.1f); }
        var l = new List<StoneSet.Stone>(); StoneSet.Get(StoneSet.Of.Field).Fill(l, In, new Bounds(new Vector3(x0 + 0.5f * Small, 0.5f * (low + high), z0 + 0.5f * Small), new Vector3(Small, high - low + 0.6f, Small)), big ? 1 : 0, unchecked((uint)f.seed) % 9973u, f.Stone, big ? 0.4f : 0.55f, big ? 0.6f : 0.3f, Between, p => to + new Vector3(p.x, p.y + Lean(f, p.x, p.z), p.z), 0f, null, p => p.x >= x0 && p.x < x0 + Small && p.z >= z0 && p.z < z0 + Small); var pile = new WorldMasonry.Pile(); pile.Add(StoneSet.Of.Field, l); return pile;
    }
    // The field walls of a large square from afar: ridges, a piece for every 2 m, each with the colour of a stone
    public static WorldVillages.Data Ridges(MediHills f, int bi, int bj)
    {
        float x0 = bi * Large, z0 = bj * Large, i0 = 1e9f, i1 = -1e9f, j0 = 1e9f, j1 = -1e9f; for (int k = 0; k < 9; k++) { f.GridAt(x0 + k % 3 * 0.5f * Large, z0 + k / 3 * 0.5f * Large, out float a, out float b); i0 = Mathf.Min(i0, a); i1 = Mathf.Max(i1, a); j0 = Mathf.Min(j0, b); j1 = Mathf.Max(j1, b); }
        var o = new List<RockTiles.Rock>(); for (int j = Mathf.FloorToInt(j0) - 1; j <= Mathf.FloorToInt(j1) + 1; j++) for (int i = Mathf.FloorToInt(i0) - 1; i <= Mathf.FloorToInt(i1) + 1; i++) for (int side = 0; side < 2; side++)
        {
            bool up = side == 0; if (!f.Border(i, j, up, out float gap)) continue; float len = up ? MediHills.kWide : MediHills.kLong; int n = Mathf.RoundToInt(len / 2f); Vector2 At(float t) => up ? f.Place(i, j + t) : f.Place(i + t, j); var last = At(0f); for (int k = 0; k < n; k++)
            {
                var next = At((k + 1f) / n); var a = last; var b = next; last = next; var m = 0.5f * (a + b); if (Mathf.Abs((k + 0.5f) / n - gap) * len < 1.6f || m.x < x0 || m.x >= x0 + Large || m.y < z0 || m.y >= z0 + Large || !f.PlotAt(m.x, m.y, out var q) || q.share < 0.35f) continue;
                float high = MediHills.kTall * Mathf.Clamp01((q.share - 0.3f) / 0.3f); if (f.Wall(m.x, m.y, out float off, out float foot, out float top) && off < 0.5f) high = top - foot; if (high > 0.25f) o.Add(Ridge(a, b, f.Foot(a.x, a.y) + Lean(f, a.x, a.y), f.Foot(b.x, b.y) + Lean(f, b.x, b.y), high, unchecked((uint)(i * 7919 + j * 104729 + k * 2 + side)) * 2654435761u));
            }
        }
        return WorldVillages.Heaped(o, f.Stone, _ => -1f);
    }
    static RockTiles.Rock Ridge(Vector2 a, Vector2 b, float ya, float yb, float high, uint id)
    {
        var d = (b - a).normalized; var side = new Vector3(d.y, 0f, -d.x); var A = new Vector3(a.x, ya, a.y); var B = new Vector3(b.x, yb, b.y); var at = 0.5f * (A + B); A -= at; B -= at; var h = Vector3.up * high; const float w = 0.42f, t = 0.27f; var p = new List<Vector3>(); var n = new List<Vector3>(); var tr = new List<int>();
        void Face(Vector3 q, Vector3 r, Vector3 s, Vector3 u, Vector3 m) { int k = p.Count; p.Add(q); p.Add(r); p.Add(s); p.Add(u); for (int i = 0; i < 4; i++) n.Add(m); bool turn = Vector3.Dot(Vector3.Cross(r - q, s - q), m) < 0f; tr.AddRange(turn ? new[] { k, k + 2, k + 1, k, k + 3, k + 2 } : new[] { k, k + 1, k + 2, k, k + 2, k + 3 }); }
        var low = Vector3.down * 0.3f; Face(A + side * w + low, B + side * w + low, B + side * t + h, A + side * t + h, (side + 0.2f * Vector3.up).normalized); Face(A - side * w + low, B - side * w + low, B - side * t + h, A - side * t + h, (-side + 0.2f * Vector3.up).normalized); Face(A + side * t + h, B + side * t + h, B - side * t + h, A - side * t + h, Vector3.up);
        return new RockTiles.Rock { at = at, points = p.ToArray(), normals = n.ToArray(), triangles = tr.ToArray(), id = id, reach = 1.2f, kind = StoneForm.Fieldstone, bedX = new Vector3(d.x, 0f, d.y) };
    }
    public static Sort Grows(in MediHills.Plot p) => p.crop == MediHills.Crop.Wheat ? Sort.Wheat : p.crop == MediHills.Crop.Barley ? Sort.Barley : p.crop == MediHills.Crop.Young ? Sort.Young : Sort.None;
    // Where a square is sown and with what, points each half metre on the ground as it is
    public static Sown Cells(WorldGround g, MediHills f, float x0, float z0, (Vector3 at, float r)[] dug)
    {
        const int n = 33; const float step = Small / (n - 1); float ox = (float)(f.x - g.x) + x0, oz = (float)(f.z - g.z) + z0; var kind = new Sort[n * n]; bool any = false; for (int k = 0; k < kind.Length; k++) { float x = k % n * step, z = k / n * step; kind[k] = f.PlotAt(x0 + x, z0 + z, out var p) && p.share > 0.55f && p.edge > 0.95f ? Grows(p) : Sort.None; if (kind[k] != Sort.None) foreach (var (at, r) in dug) if (new Vector2(at.x - ox - x, at.z - oz - z).sqrMagnitude < (r + 0.3f) * (r + 0.3f)) kind[k] = Sort.None; if (kind[k] != Sort.None && g.villages != null && g.villages.Cleared(g.x + ox + x, g.z + oz + z)) kind[k] = Sort.None; any |= kind[k] != Sort.None; }
        var o = new Sown { corners = new Vert[0], cells = new uint[(int)Sort.None][] }; var idx = new List<uint>[(int)Sort.None]; for (int k = 0; k < idx.Length; k++) idx[k] = new List<uint>(); if (any)
        {
            for (int j = 0; j < n - 1; j++) for (int i = 0; i < n - 1; i++) { uint a = (uint)(j * n + i), b = a + 1, c = a + n, d = c + 1; var s = kind[a]; if (s == Sort.None || kind[b] != s || kind[c] != s || kind[d] != s) continue; var l = idx[(int)s]; l.Add(a); l.Add(c); l.Add(b); l.Add(b); l.Add(c); l.Add(d); }
            var h = new float[n * n]; float low = 1e9f, high = -1e9f; for (int k = 0; k < h.Length; k++) { h[k] = g.Under(ox + k % n * step, oz + k / n * step, 0.5f); low = Mathf.Min(low, h[k]); high = Mathf.Max(high, h[k]); } o.corners = new Vert[n * n]; for (int k = 0; k < h.Length; k++) { int i = k % n, j = k / n; float dx = h[j * n + Math.Min(i + 1, n - 1)] - h[j * n + Math.Max(i - 1, 0)], dz = h[Math.Min(j + 1, n - 1) * n + i] - h[Math.Max(j - 1, 0) * n + i]; o.corners[k] = new Vert { pos = new Vector3(i * step, h[k], j * step), normal = new Vector3(-dx, 2f * step, -dz).normalized, color = new Vector4(0f, 0f, 0f, 1f) }; }
            o.box = new Bounds(new Vector3(0.5f * Small, 0.5f * (low + high), 0.5f * Small), new Vector3(Small, high - low + 0.1f, Small));
        }
        for (int k = 0; k < idx.Length; k++) o.cells[k] = idx[k].ToArray(); return o;
    }

    // Ground and walls together, for your feet
    public Func<Vector3, float> With(Func<Vector3, float> rock) { var g = _ground; return p => { float d = rock(p); if (g?.forms == null || d > 0f || !(g.forms.At(g.x + p.x, g.z + p.z, out float x, out float z) is MediHills f) || !f.Wall(x, z, out float off, out float foot, out float top)) return d; return Mathf.Max(d, MediHills.InWall(off, foot, top, p.y - f.Level(x, z))); }; }
    public void Dispose() { Leave(); _over = true; lock (_lock) Monitor.PulseAll(_lock); foreach (var c in _crops) if (c != null) { c.sys.Dispose(); UnityEngine.Object.Destroy(c.copy); } UnityEngine.Object.Destroy(_mat); }
}
