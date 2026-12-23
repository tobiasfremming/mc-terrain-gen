using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// The prints in the sand round the viewer as maps of heights (Shaders/Snow/SandField.compute): 16 m of 8 mm texels and 64 m of 3 cm ones. Texels belong to places. What comes into a
// window is pressed again from memory (SnowPrints), tile by tile (SnowTiles), and shown only then. Each print is worked out from the sand as it lies there, in the order they were
// made, so what comes back is what was there. Steep places slide 30 texels far, so what is shown is made with as much round it. SandSystem owns it.
public sealed class SandField
{
    public const int N = 2048, Step = 128, Slides = 30, Slide = 320;       // texels a side of both windows, of a tile; steps the sand slides, texels a side of where it does
    public const float Texel = 1f / 128f, WideTexel = 1f / 32f, CellSize = 0.25f, NodeSize = 2f;       // m
    const int MaxList = 8192, MaxTiles = 40, MaxPresses = 1200, Cells = 256, Blocks = 64, Nodes = 32, MaxLanding = 32, Lands = 2, Every = 3;       // Lands: feet a frame whose sand is worked out; Every: frames between two times for a trail
    const float kLands = 0.06f;      // s from half of what a foot moves to all of it
    const float Origin = 1024f;      // m: places are reckoned from the nearest multiple, so that small lengths stay exact far out

    struct Foot { public Vector4 at, to, shape, when; }
    readonly ComputeShader _cs; readonly int _kPrint, _kPrintWide, _kAge, _kAgeShown, _kLift, _kSettle, _kLay;
    readonly RenderTexture _raw, _shown, _wide, _slideA, _slideB;
    readonly Texture2D _wears; readonly float[] _node = new float[Nodes * Nodes]; readonly ushort[] _nodeHalf = new ushort[Nodes * Nodes]; readonly Vector2Int[] _nodeAt = new Vector2Int[Nodes * Nodes]; bool _nodesNew;
    readonly GraphicsBuffer _cellBuffer; readonly float[] _cells = new float[Cells * Cells + Blocks * Blocks]; int _dirtyFrom = 0, _dirtyTo = Cells; readonly bool[] _block = new bool[Blocks * Blocks];
    readonly SnowTiles _near = new SnowTiles(N, Step, Texel), _far = new SnowTiles(N, Step, WideTexel);
    readonly bool[] _has;       // tiles of the wide window that have prints
    readonly SnowPrints _prints; readonly Func<float, float, float> _wearsAt;
    readonly Foot[] _feet = new Foot[MaxList]; int _list; ComputeBuffer _feetBuffer;
    readonly int[] _new = new int[256], _found = new int[32768], _ints4 = new int[4]; int _newCount;
    struct Landing { public RectInt rect; public float age; public bool half; }
    readonly Landing[] _landing = new Landing[MaxLanding]; int _landings;
    readonly RectInt[] _slid = new RectInt[64]; int _slides, _waited;
    Vector2 _origin; Vector2Int _at, _farAt; bool _hasPlace; double _own; float _nearReach, _farReach; Vector3 _viewer;

    public int Waiting => _near.Open + _far.Open;
    public float Reach => _farReach;
    public int Pressed { get; private set; }

    // wearsAt: how fast the wind wears a place (world xz), 1 as on level ground
    public SandField(ComputeShader cs, SnowPrints prints, Func<float, float, float> wearsAt)
    {
        _cs = cs; _prints = prints; _wearsAt = wearsAt; _has = new bool[_far.Count];
        _kPrint = cs.FindKernel("CSPrint"); _kPrintWide = cs.FindKernel("CSPrintWide"); _kAge = cs.FindKernel("CSAge"); _kAgeShown = cs.FindKernel("CSAgeShown"); _kLift = cs.FindKernel("CSLift"); _kSettle = cs.FindKernel("CSSettle"); _kLay = cs.FindKernel("CSLay");
        _raw = Make("Sand, as pressed", N, GraphicsFormat.R32_UInt); _shown = Make("Sand, as it lies", N, GraphicsFormat.R32_SFloat); _wide = Make("Sand, further off", N, GraphicsFormat.R32_SFloat);
        _slideA = Make("Sand, sliding", Slide, GraphicsFormat.R32G32_SFloat); _slideB = Make("Sand, sliding 2", Slide, GraphicsFormat.R32G32_SFloat);
        _wears = new Texture2D(Nodes, Nodes, TextureFormat.RHalf, false, true) { name = "Sand, how fast it wears", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        for (int i = 0; i < _node.Length; i++) { _node[i] = 1f; _nodeHalf[i] = Mathf.FloatToHalf(1f); _nodeAt[i] = new Vector2Int(int.MinValue, 0); }
        _wears.SetPixelData(_nodeHalf, 0); _wears.Apply(false);
        _cellBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _cells.Length, 4); Array.Fill(_cells, None, 0, Cells * Cells);
        _feetBuffer = new ComputeBuffer(MaxList, 64); _own = prints.Fill;
    }
    const float None = -1e9f;
    static RenderTexture Make(string name, int n, GraphicsFormat f)
    {
        var t = new RenderTexture(n, n, 0, f) { name = name, enableRandomWrite = true, filterMode = f == GraphicsFormat.R32_UInt ? FilterMode.Point : FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        t.Create(); return t;
    }
    public void Dispose()
    {
        Shader.SetGlobalVector(kWideAt, new Vector4(WideTexel, N, 0f, 1f));       // nothing is seen any more
        foreach (var t in new[] { _raw, _shown, _wide, _slideA, _slideB }) { t.Release(); Gone(t); }
        Gone(_wears); _cellBuffer.Release(); _feetBuffer.Release(); _feetBuffer = null;
    }

    static void Gone(Object o) { if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o); }

    // A print that has just been added to the memory
    public bool Room => _newCount < _new.Length;
    public void Add(int number) { if (Room) _new[_newCount++] = number; }

    // Does something in there have prints near enough to be seen? For the chunks to be drawn once more.
    public bool Near(Bounds b) => Near(b, 0f);
    public bool Near(Bounds b, float more)
    {
        if (Mathf.Abs(b.center.x - _viewer.x) > b.extents.x + _farReach + more || Mathf.Abs(b.center.z - _viewer.z) > b.extents.z + _farReach + more) return false;
        const float size = Step * WideTexel; int side = _far.Side;
        int x0 = Mathf.Max(_farAt.x / Step, Mathf.FloorToInt((b.min.x - _origin.x) / size)), x1 = Mathf.Min(_farAt.x / Step + side - 1, Mathf.FloorToInt((b.max.x - _origin.x) / size));
        int z0 = Mathf.Max(_farAt.y / Step, Mathf.FloorToInt((b.min.z - _origin.y) / size)), z1 = Mathf.Min(_farAt.y / Step + side - 1, Mathf.FloorToInt((b.max.z - _origin.y) / size));
        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) if (_has[(z & side - 1) * side + (x & side - 1)]) return true;
        return false;
    }

    public int Places { get; private set; }         // another number whenever Near may say something else of a place
    public float FarReach => _farReach;

    // Once a frame, after the feet. cmd: executed by the caller right after. reach: how far prints are to be seen (m)
    public void Tick(CommandBuffer cmd, Vector3 viewer, float reach, bool walls, float dt)
    {
        _viewer = viewer;
        if (!_hasPlace || Mathf.Abs(viewer.x - _origin.x) > 0.6f * Origin || Mathf.Abs(viewer.z - _origin.y) > 0.6f * Origin)
        {
            _origin = new Vector2(Mathf.Round(viewer.x / Origin), Mathf.Round(viewer.z / Origin)) * Origin; _hasPlace = false; Lost();
        }
        if (!_shown.IsCreated() || !_wide.IsCreated() || !_raw.IsCreated()) { foreach (var t in new[] { _raw, _shown, _wide, _slideA, _slideB }) t.Create(); Lost(); }
        var v = new Vector2(viewer.x - _origin.x, viewer.z - _origin.y);
        _at = new Vector2Int(Corner(v.x, _at.x, Texel), Corner(v.y, _at.y, Texel)); _farAt = new Vector2Int(Corner(v.x, _farAt.x, WideTexel), Corner(v.y, _farAt.y, WideTexel)); _hasPlace = true;
        _near.MoveTo(_at); _far.MoveTo(_farAt);

        _list = 0; Bind(cmd);
        if (3.0 * (_prints.Fill - _own) > 1.4) Age(cmd);
        if (_prints.Count == 0 && Waiting > 0) Empty(cmd);

        // feet of this frame
        Pressed = 0;
        for (int i = 0; i < _newCount; i++)
        {
            if (!_prints.Get(_new[i], out var p) || !List(p)) continue;
            Pressed++; float r = SnowPrints.SandReach(p); Vector2 c = Rel(p), a = c - new Vector2(r, r), b = c + new Vector2(r, r);
            if (Clip(a, b, _farAt, WideTexel, out var wide)) { Press(cmd, _kPrintWide, wide, _list - 1, 1, false, WideTexel); Mark(p, wide, true); }
            if (!Clip(a, b, _at, Texel, out var near)) continue;
            Press(cmd, _kPrint, near, _list - 1, 1, false, Texel);
            bool foot = p.shape == (int)SnowShape.Boot || p.shape == (int)SnowShape.Paw;
            if (foot && _landings < MaxLanding) _landing[_landings++] = new Landing { rect = near }; else Slid(near);
        }
        _newCount = 0;
        // thirty steps of sliding are the dear part: a foot's sand comes in two goes, a trail's every few frames. The foot or the belly is still over it
        for (int i = 0, laid = 0; i < _landings; i++)
        {
            ref var l = ref _landing[i]; l.age += dt; if (laid >= Lands || l.half && l.age < kLands) continue;
            laid++; Lay(cmd, l.rect, l.half ? 1f : 0.5f); if (!l.half) { l.half = true; l.age = 0f; } else { _landings--; Array.Copy(_landing, i + 1, _landing, i, _landings - i); i--; }
        }
        if (_slides > 0 && ++_waited >= Every) { for (int i = 0; i < _slides; i++) Lay(cmd, _slid[i], 1f); _slides = _waited = 0; }
        Remember(cmd, v); Sweep();
        if (_list > 0) _feetBuffer.SetData(_feet, 0, 0, _list);
        if (_dirtyTo > _dirtyFrom) { Block(); _cellBuffer.SetData(_cells, _dirtyFrom * Cells, _dirtyFrom * Cells, (_dirtyTo - _dirtyFrom) * Cells); _dirtyFrom = Cells; _dirtyTo = 0; }
        if (_nodesNew) { _nodesNew = false; _wears.SetPixelData(_nodeHalf, 0); _wears.Apply(false); }

        const float margin = 0.3f;      // m: at the edge of a window the sand has slid over texels of the other side
        _farDone = Mathf.Max(0f, _far.Clear(v) - margin); _farReach = Mathf.Max(0f, Mathf.Min(Mathf.Min(reach, _far.Clear(v) - margin), _farReach + 40f * dt)); _nearReach = Mathf.Max(0f, Mathf.Min(Mathf.Min(7f, _near.Clear(v) - margin), _nearReach + 12f * dt));
        Shader.SetGlobalVector(kViewer, new Vector4(v.x, (float)(_prints.Fill - _own), v.y, walls ? 1f : 0f));
        Shader.SetGlobalVector(kNearAt, new Vector4(Texel, N, _nearReach, 2f)); Shader.SetGlobalVector(kWideAt, new Vector4(WideTexel, N, _farReach, Mathf.Max(2f, 0.36f * _farReach)));
        Shader.SetGlobalTexture(kNear, _shown); Shader.SetGlobalTexture(kWide, _wide); Shader.SetGlobalTexture(kRaw, _raw); Shader.SetGlobalTexture(kWears, _wears); Shader.SetGlobalBuffer(kCells, _cellBuffer);
    }
    // primed: the camera lays the depth first and then draws only onto what fits it
    public void See(bool primed) => Shader.SetGlobalVector(kOrigin, new Vector4(_origin.x, 0f, _origin.y, primed ? 1f : 0f));

    // For the snow that lies on it (SandUnderSnow.hlsl), as of the last frame: the snow comes first
    public void Under(CommandBuffer cmd, ComputeShader cs, int kernel)
    {
        cmd.SetComputeTextureParam(cs, kernel, kWide, _wide); cmd.SetComputeTextureParam(cs, kernel, kWears, _wears); cmd.SetComputeVectorParam(cs, kOrigin, new Vector4(_origin.x, 0f, _origin.y, 0f));
        cmd.SetComputeVectorParam(cs, kViewer, new Vector4(_viewer.x - _origin.x, (float)(_prints.Fill - _own), _viewer.z - _origin.y, 0f)); cmd.SetComputeVectorParam(cs, kWideAt, new Vector4(WideTexel, N, _hasPlace ? _farDone : 0f, 1f));
    }
    public static void Bare(CommandBuffer cmd, ComputeShader cs, int kernel)
    {
        cmd.SetComputeTextureParam(cs, kernel, kWide, Texture2D.blackTexture); cmd.SetComputeTextureParam(cs, kernel, kWears, Texture2D.blackTexture); cmd.SetComputeVectorParam(cs, kWideAt, Vector4.zero);
    }
    float _farDone;

    int Corner(float x, int now, float texel) => _hasPlace && Mathf.Abs(x / texel - (now + N / 2)) < 0.625f * Step ? now : SnowField.Axis(x, texel, Step, N);
    Vector2 Rel(in SnowPrint p) => new Vector2(p.under.x - _origin.x, p.under.z - _origin.y);
    void Lost() { _near.Lost(); _far.Lost(); _landings = _slides = 0; Array.Clear(_has, 0, _has.Length); Places++; Array.Fill(_cells, None, 0, Cells * Cells); _dirtyFrom = 0; _dirtyTo = Cells; _own = _prints.Fill; _nearReach = _farReach = 0f; }

    static bool Clip(Vector2 from, Vector2 to, Vector2Int at, float texel, out RectInt r)
    {
        int x0 = Mathf.Max(at.x, Mathf.FloorToInt(from.x / texel)), x1 = Mathf.Min(at.x + N, Mathf.CeilToInt(to.x / texel)), z0 = Mathf.Max(at.y, Mathf.FloorToInt(from.y / texel)), z1 = Mathf.Min(at.y + N, Mathf.CeilToInt(to.y / texel));
        r = new RectInt(x0, z0, x1 - x0, z1 - z0); return x1 > x0 && z1 > z0;
    }

    // Puts a print on the list. The number that makes it unlike the others comes from its place, so memory need not hold it.
    bool List(in SnowPrint p)
    {
        if (_list >= MaxList) return false; var c = Rel(p); Known(p);
        _feet[_list++] = new Foot
        {
            at = new Vector4(c.x, p.leave - p.depth, c.y, p.radius), to = new Vector4(p.along.x, p.along.y, p.rim, p.leave),
            shape = new Vector4(p.shape, p.side, p.toes, (uint)(Mathf.FloorToInt(p.under.x * 64f) * 73856093 ^ Mathf.FloorToInt(p.under.z * 64f) * 19349663) % 61), when = new Vector4((float)(p.fill - _own), p.own / 255f, 0f, 0f),
        };
        return true;
    }
    void Press(CommandBuffer cmd, int kernel, RectInt r, int first, int count, bool fresh, float texel)
    {
        Rect(cmd, r); List4(cmd, first, count, fresh ? 1 : 0); cmd.SetComputeVectorParam(_cs, kAt, new Vector4(texel, N, 0f, 1f)); cmd.DispatchCompute(_cs, kernel, (r.width + 7) / 8, (r.height + 7) / 8, 1);
    }

    // What this frame has changed close by, as few rectangles as it takes
    void Slid(RectInt r)
    {
        for (int i = 0; i < _slides; i++)
        {
            var o = _slid[i]; int x0 = Mathf.Min(o.xMin, r.xMin), z0 = Mathf.Min(o.yMin, r.yMin), x1 = Mathf.Max(o.xMax, r.xMax), z1 = Mathf.Max(o.yMax, r.yMax);
            if (Mathf.Max(x1 - x0, z1 - z0) > Slide - 4 * Slides && (x1 - x0) * (z1 - z0) > o.width * o.height + r.width * r.height) continue;
            _slid[i] = new RectInt(x0, z0, x1 - x0, z1 - z0); return;
        }
        if (_slides < _slid.Length) _slid[_slides++] = r; else _slid[0] = Union(_slid[0], r);
    }
    static RectInt Union(RectInt a, RectInt b) { int x = Mathf.Min(a.xMin, b.xMin), y = Mathf.Min(a.yMin, b.yMin); return new RectInt(x, y, Mathf.Max(a.xMax, b.xMax) - x, Mathf.Max(a.yMax, b.yMax) - y); }
    // Lets slide what has been pressed there and lays it into what is shown, and as far round it as that reaches
    void Lay(CommandBuffer cmd, RectInt r, float share)
    {
        int x0 = Mathf.Max(_at.x, r.xMin - Slides), x1 = Mathf.Min(_at.x + N, r.xMax + Slides), z0 = Mathf.Max(_at.y, r.yMin - Slides), z1 = Mathf.Min(_at.y + N, r.yMax + Slides); const int most = Slide - 2 * Slides;
        for (int z = z0; z < z1; z += most) for (int x = x0; x < x1; x += most)
        {
            int w = Mathf.Min(most, x1 - x), h = Mathf.Min(most, z1 - z), gx = (w + 2 * Slides + 7) / 8, gz = (h + 2 * Slides + 7) / 8;
            Rect(cmd, new RectInt(x - Slides, z - Slides, w + 2 * Slides, h + 2 * Slides)); cmd.SetComputeVectorParam(_cs, kAt, new Vector4(Texel, N, (float)(_prints.Fill - _own), share));
            cmd.SetComputeTextureParam(_cs, _kLift, kSlideOut, _slideA); cmd.DispatchCompute(_cs, _kLift, gx, gz, 1);
            var a = _slideA; var b = _slideB;
            for (int i = 0; i < Slides; i++) { cmd.SetComputeTextureParam(_cs, _kSettle, kSlide, a); cmd.SetComputeTextureParam(_cs, _kSettle, kSlideOut, b); cmd.DispatchCompute(_cs, _kSettle, gx, gz, 1); (a, b) = (b, a); }
            Rect(cmd, new RectInt(x, z, w, h)); List4(cmd, Slides, Slides, 0); cmd.SetComputeTextureParam(_cs, _kLay, kSlide, a); cmd.DispatchCompute(_cs, _kLay, (w + 7) / 8, (h + 7) / 8, 1);
        }
    }

    // Tiles that have come in: every print that is remembered there, in one go. The nearest first.
    void Remember(CommandBuffer cmd, Vector2 v)
    {
        for (int tiles = 0, presses = 0; tiles < MaxTiles && presses < MaxPresses && _list < MaxList / 2; tiles++)
        {
            int a = _near.Next(v, out float awayNear), b = _far.Next(v, out float awayFar);
            if (a < 0 && b < 0) return;
            bool near = b < 0 || a >= 0 && awayNear <= awayFar; var t = near ? _near : _far; int i = near ? a : b; var c = t.Corner(i);
            var r = new RectInt(c.x, c.y, Step, Step); int first = _list, found = Gather(r, t.Texel, near ? 0f : 0.3f);
            if (!near) { Wipe(i, c); for (int k = 0; k < found; k++) if (_prints.Get(_found[k], out var p)) Mark(p, r, false); }
            for (int k = Mathf.Max(0, found - (MaxList - _list)); k < found; k++) if (_prints.Get(_found[k], out var p)) List(p);
            Press(cmd, near ? _kPrint : _kPrintWide, r, first, _list - first, true, t.Texel); t.Done(i, 0f, _prints.Fill); presses += found;
            if (!near) continue;
            // also when nothing is in it: what its neighbours have slid into it
            if (found > 0 || Gather(new RectInt(c.x - Slides, c.y - Slides, Step + 2 * Slides, Step + 2 * Slides), Texel, 0f) > 0) Lay(cmd, r, 1f);
            else { cmd.SetComputeTextureParam(_cs, _kPrintWide, kWideOut, _shown); Press(cmd, _kPrintWide, r, 0, 0, true, Texel); cmd.SetComputeTextureParam(_cs, _kPrintWide, kWideOut, _wide); }
        }
    }
    int Gather(RectInt r, float texel, float more) => _prints.Gather(_origin + new Vector2(r.xMin * texel - more, r.yMin * texel - more), _origin + new Vector2(r.xMax * texel + more, r.yMax * texel + more), _found);
    // No print anywhere: both windows are level at once
    void Empty(CommandBuffer cmd)
    {
        Press(cmd, _kPrintWide, new RectInt(_farAt.x, _farAt.y, N, N), 0, 0, true, WideTexel); Press(cmd, _kPrint, new RectInt(_at.x, _at.y, N, N), 0, 0, true, Texel);
        cmd.SetComputeTextureParam(_cs, _kPrintWide, kWideOut, _shown); Press(cmd, _kPrintWide, new RectInt(_at.x, _at.y, N, N), 0, 0, true, Texel); cmd.SetComputeTextureParam(_cs, _kPrintWide, kWideOut, _wide);
        for (int i = 0; i < _near.Count; i++) if (!_near.Ready(i)) _near.Done(i, 0f, _prints.Fill);
        for (int i = 0; i < _far.Count; i++) if (!_far.Ready(i)) { Wipe(i, _far.Corner(i)); _far.Done(i, 0f, _prints.Fill); }
    }
    // The maps' own time becomes now, before 16 bits get too coarse for what is left
    void Age(CommandBuffer cmd)
    {
        float since = (float)(_prints.Fill - _own); cmd.SetComputeVectorParam(_cs, kAt, new Vector4(Texel, N, since, 1f));
        Rect(cmd, new RectInt(_at.x, _at.y, N, N)); cmd.DispatchCompute(_cs, _kAge, N / 8, N / 8, 1); cmd.SetComputeTextureParam(_cs, _kAgeShown, kWideOut, _shown); cmd.DispatchCompute(_cs, _kAgeShown, N / 8, N / 8, 1);
        cmd.SetComputeVectorParam(_cs, kAt, new Vector4(WideTexel, N, since, 1f)); Rect(cmd, new RectInt(_farAt.x, _farAt.y, N, N)); cmd.SetComputeTextureParam(_cs, _kAgeShown, kWideOut, _wide); cmd.DispatchCompute(_cs, _kAgeShown, N / 8, N / 8, 1);
        _own = _prints.Fill;
    }

    // ---- where there are any: cells of 25 cm with the height of the ground they are in, so that a cave under them shows none ----

    void Mark(in SnowPrint p, RectInt wide, bool all)
    {
        const int per = (int)(CellSize / WideTexel); float r = p.along.magnitude + p.radius + 0.28f; var c = Rel(p);       // measured: it moves nothing further off
        int x0 = Mathf.FloorToInt((c.x - r) / CellSize), x1 = Mathf.FloorToInt((c.x + r) / CellSize), z0 = Mathf.FloorToInt((c.y - r) / CellSize), z1 = Mathf.FloorToInt((c.y + r) / CellSize);
        if (all) { x0 = Mathf.Max(x0, _farAt.x / per); x1 = Mathf.Min(x1, (_farAt.x + N) / per - 1); z0 = Mathf.Max(z0, _farAt.y / per); z1 = Mathf.Min(z1, (_farAt.y + N) / per - 1); }
        else { x0 = Mathf.Max(x0, wide.xMin / per); x1 = Mathf.Min(x1, wide.xMax / per - 1); z0 = Mathf.Max(z0, wide.yMin / per); z1 = Mathf.Min(z1, wide.yMax / per - 1); }
        for (int z = z0; z <= z1; z++)
        {
            int row = z & Cells - 1; for (int x = x0; x <= x1; x++) { _cells[row * Cells + (x & Cells - 1)] = p.under.y; int h = (z >> 4 & 15) * 16 + (x >> 4 & 15); if (!_has[h]) { _has[h] = true; Places++; } }
            if (x1 >= x0) { _dirtyFrom = Mathf.Min(_dirtyFrom, row); _dirtyTo = Mathf.Max(_dirtyTo, row + 1); }
        }
    }
    void Wipe(int tile, Vector2Int corner)
    {
        if (!_has[tile]) return; _has[tile] = false; Places++; int x0 = corner.x / 8 & Cells - 1, z0 = corner.y / 8 & Cells - 1;
        for (int z = z0; z < z0 + 16; z++) Array.Fill(_cells, None, z * Cells + x0, 16);
        _dirtyFrom = Mathf.Min(_dirtyFrom, z0); _dirtyTo = Mathf.Max(_dirtyTo, z0 + 16);
    }
    // Cells of 1 m that have prints in them or beside them: the ground's triangles are no longer than that where prints are seen, so the others need not be drawn
    void Block()
    {
        for (int z = _dirtyFrom / 4; z < (_dirtyTo + 3) / 4; z++) for (int x = 0; x < Blocks; x++)
        {
            bool any = false; for (int j = 0; j < 4 && !any; j++) for (int i = 0, k = (z * 4 + j) * Cells + x * 4; i < 4; i++) any |= _cells[k + i] > None; _block[z * Blocks + x] = any;
        }
        for (int z = 0; z < Blocks; z++) for (int x = 0; x < Blocks; x++)
        {
            bool any = false; for (int j = -1; j <= 1 && !any; j++) for (int i = -1; i <= 1; i++) any |= _block[(z + j & Blocks - 1) * Blocks + (x + i & Blocks - 1)]; _cells[Cells * Cells + z * Blocks + x] = any ? 1f : 0f;
        }
        _cellBuffer.SetData(_cells, Cells * Cells, Cells * Cells, Blocks * Blocks);
    }
    // Where the wind has taken the last of them, the ground is not drawn twice any more. A tile now and then.
    void Sweep()
    {
        if ((Time.frameCount & 7) != 0) return; int i = _far.Turn(); if (!_has[i] || !_far.Ready(i)) return;
        var c = _far.Corner(i); if (Gather(new RectInt(c.x, c.y, Step, Step), WideTexel, 0.3f) == 0) Wipe(i, c);
    }

    // ---- how fast the wind wears it: a value every 2 m, asked for where there are prints ----

    void Known(in SnowPrint p)
    {
        int x0 = Mathf.FloorToInt(p.under.x / NodeSize), z0 = Mathf.FloorToInt(p.under.z / NodeSize);
        for (int z = z0; z <= z0 + 1; z++) for (int x = x0; x <= x0 + 1; x++)
        {
            int i = (z & Nodes - 1) * Nodes + (x & Nodes - 1); if (_nodeAt[i].x == x && _nodeAt[i].y == z) continue;
            _nodeAt[i] = new Vector2Int(x, z); float w = Mathf.Clamp(_wearsAt(x * NodeSize, z * NodeSize), 0.4f, 3f); if (Mathf.Abs(w - _node[i]) < 0.02f) continue;
            _node[i] = w; _nodeHalf[i] = Mathf.FloatToHalf(w); _nodesNew = true;
        }
    }

    void Rect(CommandBuffer cmd, RectInt r) { _ints4[0] = r.x; _ints4[1] = r.y; _ints4[2] = r.width; _ints4[3] = r.height; cmd.SetComputeIntParams(_cs, kRect, _ints4); }
    void List4(CommandBuffer cmd, int a, int b, int c) { _ints4[0] = a; _ints4[1] = b; _ints4[2] = c; _ints4[3] = 0; cmd.SetComputeIntParams(_cs, kList, _ints4); }
    void Bind(CommandBuffer cmd)
    {
        foreach (int k in _placed ??= new[] { _kPrint, _kPrintWide, _kAge, _kAgeShown, _kLift }) cmd.SetComputeTextureParam(_cs, k, kWears, _wears);
        cmd.SetComputeTextureParam(_cs, _kPrint, kRawOut, _raw); cmd.SetComputeTextureParam(_cs, _kAge, kRawOut, _raw); cmd.SetComputeTextureParam(_cs, _kPrintWide, kWideOut, _wide);
        cmd.SetComputeTextureParam(_cs, _kLift, kRaw, _raw); cmd.SetComputeTextureParam(_cs, _kLay, kNearOut, _shown); cmd.SetComputeBufferParam(_cs, _kPrint, kFeet, _feetBuffer); cmd.SetComputeBufferParam(_cs, _kPrintWide, kFeet, _feetBuffer);
    }
    int[] _placed;
    static readonly int kRawOut = Shader.PropertyToID("_SandRawOut"), kRaw = Shader.PropertyToID("_SandRaw"), kWideOut = Shader.PropertyToID("_SandWideOut"), kNearOut = Shader.PropertyToID("_SandNearOut"), kNear = Shader.PropertyToID("_SandNear"),
        kWide = Shader.PropertyToID("_SandWide"), kSlideOut = Shader.PropertyToID("_SandSlideOut"), kSlide = Shader.PropertyToID("_SandSlide"), kWears = Shader.PropertyToID("_SandWears"), kFeet = Shader.PropertyToID("_SandFeet"), kRect = Shader.PropertyToID("_SandRect"),
        kList = Shader.PropertyToID("_SandList"), kAt = Shader.PropertyToID("_SandAt"), kCells = Shader.PropertyToID("_SandCells"), kOrigin = Shader.PropertyToID("_SandOrigin"), kViewer = Shader.PropertyToID("_SandViewer"),
        kNearAt = Shader.PropertyToID("_SandNearAt"), kWideAt = Shader.PropertyToID("_SandWideAt");
}
