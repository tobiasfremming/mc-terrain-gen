using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// GemsWater in a large world: the square with the maps follows you. The land ahead is read on threads of its own; then the water's own thread carries over what both squares have, running as it runs;
// then the main thread changes the one square for the other between two frames. All that is drawn asks by its place in the world, so nothing of it shows.
public sealed partial class GemsWater
{
    [Tooltip("The square follows you (Follow), instead of staying where it was built. Read when it is built.")]
    public bool moving;
    const int kLag = 128; const float kNoWater = -1000f;   // cells you may be from the middle before it moves on
    public bool Ready => _run != null && (!moving || _arrived);   // is there any water yet?
    public event Action<Rect> Moved;   // the square lies elsewhere now; what was in this part of it has been carried over
    bool _arrived; Next _next; Maps _spare0; readonly Texture2D[] _spareMaps = new Texture2D[4];

    // Everything there is one of for each cell. There are two sets, which take turns.
    sealed class Maps
    {
        public Vector2[] gd, lv; public ushort[] fl; public float[] stony, bare, rock, dug, give; public bool[] made, live, up, bed; public GemsFlow run; public GemsErosion wear;
        public Maps(int n) { int m = n * n; gd = new Vector2[m]; lv = new Vector2[m]; fl = new ushort[4 * m]; stony = new float[m]; bare = new float[m]; rock = new float[m]; dug = new float[m]; give = new float[m]; made = new bool[m]; live = new bool[m]; up = new bool[m]; bed = new bool[m]; }
        public Maps() { }
    }
    sealed class Next
    {
        public GemsMove by; public Vector4 rect; public Vector2 middle; public Maps to; public List<Thread> hands = new List<Thread>(); public int row = -1, left; public volatile bool read, quit; public volatile Exception wrong;
        public GemsShore shore; public Queue<int> pages; public bool carries, carried, newStorey; public GemsFalls edges; public GemsSight sight;
    }
    Vector2 CellAt(Vector4 rect, int i, int j) => new Vector2(rect.x + (i + 0.5f) * _cell, rect.y + (j + 0.5f) * _cell);
    bool Held(int i, int j) => moving && (i < GemsMove.Held || j < GemsMove.Held || i >= _n - GemsMove.Held || j >= _n - GemsMove.Held);

    // Every frame: where you are.
    public void Follow(Vector2 you)
    {
        if (!moving || _run == null) return; if (_next != null) { StepNext(); return; }
        Vector2 off = (you - middle) / _cell; if (_arrived && Mathf.Max(Mathf.Abs(off.x), Mathf.Abs(off.y)) < kLag) return;
        int dx = Mathf.RoundToInt(off.x / kPage) * kPage, dz = Mathf.RoundToInt(off.y / kPage) * kPage;
        // whole cells of the world, always: so that what is carried over lies where it lay
        var by = _arrived ? new GemsMove(_n, dx, dz) : new GemsMove(_n, _n * 2, 0); if (!_arrived) { dx = Mathf.RoundToInt(off.x); dz = Mathf.RoundToInt(off.y); }
        Vector4 r = _groundRect; r.x += dx * _cell; r.y += dz * _cell; var s = _next = new Next { by = by, rect = r, middle = middle + new Vector2(dx, dz) * _cell, to = _spare0 ?? new Maps(_n) }; _spare0 = null;
        int threads = by.Any ? 2 : Mathf.Clamp(Environment.ProcessorCount - 2, 1, 8); s.left = threads;
        for (int k = 0; k < threads; k++) { var t = new Thread(() => Read(s)) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Gems land ahead" }; s.hands.Add(t); t.Start(); }
    }

    // ---- 1: the land and the still water of all that is new, a row at a time
    void Read(Next s)
    {
        try
        {
            var m = s.to; int n = _n;
            for (int j; !s.quit && (j = Interlocked.Increment(ref s.row)) < n;)
                for (int i = 0; i < n; i++)
                {
                    if (s.by.Kept(i, j)) { i = s.by.x1 - 1; continue; }
                    int q = j * n + i; Vector2 p = CellAt(s.rect, i, j); float g = _height(p); var w = _still(p);
                    m.bare[q] = m.rock[q] = g; m.gd[q] = new Vector2(g, g); m.lv[q] = new Vector2(w.level, w.upper); m.stony[q] = w.steep; m.dug[q] = 0f; m.made[q] = false; m.give[q] = soft == null ? 1f : soft(p);
                    m.fl[q * 4] = Mathf.FloatToHalf(w.flow.x); m.fl[q * 4 + 1] = Mathf.FloatToHalf(w.flow.y); m.fl[q * 4 + 2] = Mathf.FloatToHalf(w.steep); m.fl[q * 4 + 3] = 0;
                    bool above = Above(p) && w.upper > g; float level = above ? w.upper : w.level; m.up[q] = above; m.live[q] = above || !Sea(w.level); m.bed[q] = level > g && !Sea(level) && !Held(i, j);
                }
            if (Interlocked.Decrement(ref s.left) > 0 || s.quit) return;
            if (seaLevel < NoSea) s.shore = ShoreAhead(s);
            s.read = true;
        }
        catch (Exception e) { s.wrong = e; }
    }
    // The beaches of the new square. What is carried over is read while it may change: a dig in these moments is looked at again afterwards (Reshore).
    GemsShore ShoreAhead(Next s)
    {
        int n = _n; var ground = new float[n * n]; var sea = new bool[n * n]; var runs = new float[n * n]; var m = s.to;
        for (int j = 0, q = 0; j < n; j++) for (int i = 0; i < n; i++, q++)
        {
            bool kept = s.by.Kept(i, j); int o = kept ? s.by.Was(q) : q; ground[q] = (kept ? _gd : m.gd)[o].x; float l = (kept ? _lv : m.lv)[o].x; var f = kept ? _fl : m.fl; sea[q] = ground[q] < seaLevel && Mathf.Abs(l - seaLevel) < 0.08f;
            runs[q] = Mathf.Abs(ground[q] - seaLevel) > 3f ? 0f : new Vector2(Mathf.HalfToFloat(f[o * 4]), Mathf.HalfToFloat(f[o * 4 + 1])).magnitude;
        }
        return new GemsShore(ground, sea, seaLevel, n, _cell, new Vector2(s.rect.x, s.rect.y), runs);
    }

    // ---- 2: what is new goes to the graphics card, a few pages a frame; then the water's own thread may carry over the rest
    void StepNext()
    {
        var s = _next; if (s.wrong != null) { Debug.LogException(s.wrong, this); Drop(); moving = false; return; } if (!s.read || s.carries) return;
        if (s.pages == null)
        {
            s.pages = new Queue<int>(); const int p = kPage;
            for (int k = 0; k < _dirty.Length; k++) { int x = k % _tiles * p, z = k / _tiles * p; if (!(s.by.Kept(x, z) && s.by.Kept(x + p - 1, z + p - 1))) s.pages.Enqueue(k); }
            for (int k = 0; k < 3; k++) if (_spareMaps[k] == null) _spareMaps[k] = new Texture2D(_n, _n, k == 2 ? TextureFormat.RGBAHalf : TextureFormat.RGFloat, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            foreach (var t in _spareMaps) if (t != null && t.isReadable) t.Apply(false, true);   // no second copy of them here
            return;
        }
        for (int k = 0; k < kStages && s.pages.Count > 0; k++) Page(s.pages.Dequeue(), s.to.gd, s.to.lv, s.to.fl, _spareMaps[0], _spareMaps[1], _spareMaps[2]); if (s.pages.Count > 0) return;
        if (s.shore != null)
        {
            if (_spareMaps[3] == null) _spareMaps[3] = new Texture2D(_n, _n, TextureFormat.RGFloat, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            _spareMaps[3].SetPixelData(s.shore.Map, 0); _spareMaps[3].Apply(false);
        }
        s.carries = true;
    }

    // ---- 3: on the water's own thread, after its last step in the old square
    void Carry()
    {
        var s = _next; if (s == null || !s.carries || s.carried) return; var m = s.to; var by = s.by; int n = _n; 
        by.Take(_gd, m.gd); by.Take(_lv, m.lv); by.Take(_fl, m.fl, 4); by.Take(_stony, m.stony); by.Take(_base, m.bare); by.Take(_rock, m.rock); by.Take(_dug, m.dug); by.Take(_new, m.made); by.Take(_live, m.live); by.Take(_up, m.up);
        bool first = m.run == null; if (first) m.run = new GemsFlow(n, _cell, new float[n * n], new float[n * n]); var g = m.run.ground; var source = m.run.source;
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
        {
            if (by.Kept(i, j)) { i = by.x1 - 1; continue; } int q = j * n + i; float level = m.up[q] ? m.lv[q].y : m.lv[q].x; g[q] = m.bare[q]; source[q] = level <= g[q] ? float.NaN : Sea(level) ? seaLevel : Held(i, j) ? level : float.NaN;
        }
        m.run.Follow(_run, by); if (first) m.wear = new GemsErosion(m.run, m.bare, m.dug, (float[])m.give.Clone(), m.bed); m.wear.Follow(_wear, by, m.give, m.bed);
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
        {
            if (by.Kept(i, j)) { i = by.x1 - 1; continue; } int q = j * n + i; if (!m.bed[q]) continue; if (rough != null) m.run.rough[q] = rough(CellAt(s.rect, i, j)); float deep = (m.up[q] ? m.lv[q].y : m.lv[q].x) - m.bare[q];
            m.run.Begin(q, deep, new Vector2(Mathf.HalfToFloat(m.fl[q * 4]), Mathf.HalfToFloat(m.fl[q * 4 + 1])));
        }
        m.run.Settle(by); if (_storey != null && !_storey.Follow(m.run, by)) s.newStorey = true;
        var corner = new Vector2(s.rect.x, s.rect.y); s.edges = new GemsFalls(m.run, corner); for (int k = 0; k < _show.Length; k++) s.edges.Look(k); s.sight = new GemsSight(n, _cell, corner, seaLevel); s.sight.LookAll(m.gd, m.lv); s.carried = true;
    }

    // ---- 4: the one square for the other. Called by Finish(), when the thread rests
    void Arrive()
    {
        var s = _next; if (s == null || !s.carried) return; _next = null; var m = s.to; var by = s.by; int n = _n;
        Worn(); Upload();
        var had = new[] { _ground, _levels, _flow };
        if (by.Any) for (int k = 0; k < 3; k++) Graphics.CopyTexture(had[k], 0, 0, by.x0 + by.dx, by.z0 + by.dz, by.x1 - by.x0, by.z1 - by.z0, _spareMaps[k], 0, 0, by.x0, by.z0);
        (_ground, _levels, _flow) = (_spareMaps[0], _spareMaps[1], _spareMaps[2]); for (int k = 0; k < 3; k++) _spareMaps[k] = had[k];
        _spare0 = new Maps { gd = _gd, lv = _lv, fl = _fl, stony = _stony, bare = _base, rock = _rock, dug = _dug, give = m.give, made = _new, live = _live, up = _up, bed = m.bed, run = _run, wear = _wear };
        _gd = m.gd; _lv = m.lv; _fl = m.fl; _stony = m.stony; _base = m.bare; _rock = m.rock; _dug = m.dug; _new = m.made; _live = m.live; _up = m.up; _run = m.run; _wear = m.wear; _edge0 = s.edges; _sight = s.sight;
        if (s.newStorey) { CloseStorey(); _storey = null; _run.shut = Array.Empty<int>(); }

        // what there is one of for each block
        int all = _show.Length; var show = new int[all]; for (int k = 0; k < all; k++) show[k] = by.KeptBlock(k) ? _show[by.WasBlock(k)] : 0; _show = show;
        void Shift(ICollection<int> set, Action<int> add) { var l = new List<int>(set); set.Clear(); foreach (int k in l) { int o = by.NowBlock(k); if (o >= 0) add(o); } }
        Shift(_worn, k => _worn.Add(k)); Shift(_bare0, _bare0.Add); var again = _reshaped.ToArray(); _reshaped.Clear(); foreach (int k in again) { int o = by.NowBlock(k); if (o >= 0) _reshaped.Enqueue(o); }
        _hits.Clear(); _unlooked.Clear(); for (int k = 0; k < all; k++) _unlooked.Add(k);

        // the pieces of surface: those left behind are laid over the new water
        var piece = new GameObject[all]; for (int k = 0; k < all; k++) { var o = _pieces[k]; if (o == null) continue; int now = by.NowBlock(k); if (now >= 0) piece[now] = o; else { o.SetActive(false); _idle.Push(o); } }
        _pieces = piece; _patched = new bool[all]; for (int k = 0; k < all; k++) _patched[k] = piece[k] != null;
        for (int k = 0; k < all; k++) if (!_patched[k] && !by.KeptBlock(k) && Inland(k, m.bed)) { _patched[k] = true; _bare0.Add(k); }

        Vector2 went = s.middle - middle; middle = s.middle; _groundRect = s.rect; _arrived = true; _fallsDue = 1e-4f; _from += new Vector3(went.x, 0f, went.y); float floor = Mathf.Max(GroundAt(middle), LevelsAt(middle, out _).x); _from.y = floor + 2f; _changed = true; _era++;
        if (s.shore != null) { _shore = s.shore; (_shoreMap, _spareMaps[3]) = (_spareMaps[3], _shoreMap); if (_shoreThread != null || _shoreDue >= 0f) { _shoreStale = _shoreThread != null; _shoreDue = 0.5f; } }
        MoveFoam(went); var whole = _meshes.Find(x => x.name == "Whole screen"); if (whole != null) whole.bounds = new Bounds(new Vector3(middle.x, 0f, middle.y), whole.bounds.size);
        for (int k = 0; k < all; k++) if (by.KeptBlock(k) && _run.Awake(k)) _showing = true;
        Moved?.Invoke(by.Any ? Rect.MinMaxRect(_groundRect.x + by.x0 * _cell, _groundRect.y + by.z0 * _cell, _groundRect.x + by.x1 * _cell, _groundRect.y + by.z1 * _cell) : new Rect());
    }
    int _era; bool _shoreStale; readonly List<int> _unlooked = new List<int>();   // blocks whose stones in the stream have not been looked for: a few hundred each time the thread runs
    void LookAhead() { for (int k = Mathf.Min(_unlooked.Count, 300); k > 0; k--) { int b = _unlooked[_unlooked.Count - 1]; _unlooked.RemoveAt(_unlooked.Count - 1); FindHits(b); } }
    bool Inland(int block, bool[] bed)
    {
        const int s = GemsFlow.Block; int x0 = block % _run.blocks * s, z0 = block / _run.blocks * s, x1 = Mathf.Min(x0 + s, _n - 1), z1 = Mathf.Min(z0 + s, _n - 1);
        for (int j = z0; j <= z1; j++) for (int i = x0; i <= x1; i++) { int q = j * _n + i; if (bed[q] || !Sea(_lv[q].x) && _lv[q].x > _gd[q].x) return true; } return false;
    }

    // The foam stays where it is on the water: whole texels of its map.
    void MoveFoam(Vector2 went)
    {
        int size = _foam[0].width; float texel = foamArea.z / size; int dx = Mathf.RoundToInt(went.x / texel), dz = Mathf.RoundToInt(went.y / texel), w = size - Mathf.Abs(dx), h = size - Mathf.Abs(dz);
        var was = RenderTexture.active; RenderTexture.active = _foam[1]; GL.Clear(false, true, Color.clear); RenderTexture.active = was;
        if (w > 0 && h > 0) Graphics.CopyTexture(_foam[0], 0, 0, Mathf.Max(dx, 0), Mathf.Max(dz, 0), w, h, _foam[1], 0, 0, Mathf.Max(-dx, 0), Mathf.Max(-dz, 0));
        (_foam[0], _foam[1]) = (_foam[1], _foam[0]); _foamRect.x += dx * texel; _foamRect.y += dz * texel; foamArea.x += dx * texel; foamArea.y += dz * texel;
    }

    // ---- pieces of inland surface: all the same mesh, one for each block with water
    GameObject[] _pieces = Array.Empty<GameObject>(); readonly Stack<GameObject> _idle = new Stack<GameObject>(); Mesh _tile;
    void Piece(int block)
    {
        const int s = GemsFlow.Block, w = s + 1; int x0 = block % _run.blocks * s, z0 = block / _run.blocks * s; if (x0 + s >= _n || z0 + s >= _n || _pieces[block] != null) return;
        if (_tile == null)
        {
            var v = new Vector3[w * w]; var uv = new Vector2[w * w]; var t = new int[s * s * 6]; for (int q = 0; q < v.Length; q++) { v[q] = new Vector3(q % w * _cell, 0f, q / w * _cell); uv[q] = new Vector2(_cell, 0f); }
            for (int j = 0, k = 0; j < s; j++) for (int i = 0; i < s; i++) { int q = j * w + i; t[k++] = q; t[k++] = q + w; t[k++] = q + 1; t[k++] = q + 1; t[k++] = q + w; t[k++] = q + w + 1; }
            _tile = new Mesh { name = "Run water", hideFlags = HideFlags.HideAndDontSave, vertices = v, uv = uv, triangles = t }; _tile.UploadMeshData(true); _meshes.Add(_tile);
        }
        var o = _idle.Count > 0 ? _idle.Pop() : null;
        if (o == null)
        {
            o = new GameObject("Run water") { layer = WaterLayer, hideFlags = HideFlags.DontSave }; o.transform.SetParent(transform, false); o.AddComponent<MeshFilter>().sharedMesh = _tile;
            var r = o.AddComponent<MeshRenderer>(); r.sharedMaterial = _patchMat; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        }
        float high = float.MinValue, low = float.MaxValue; for (int j = 0; j <= s; j++) for (int i = 0; i <= s; i++) { int q = (z0 + j) * _n + x0 + i; high = Mathf.Max(high, Mathf.Max(_base[q], _lv[q].x)); low = Mathf.Min(low, _gd[q].x); }
        float side = s * _cell; Vector2 at = Middle(x0, z0); o.transform.position = new Vector3(at.x, 0f, at.y); o.GetComponent<MeshRenderer>().localBounds = new Bounds(new Vector3(0.5f * side, 0.5f * (high + low) - 2f, 0.5f * side), new Vector3(side + 4f, high - low + 14f, side + 4f)); o.SetActive(true); _pieces[block] = o;
    }

    void StartMove() { _arrived = false; _pieces = new GameObject[_show.Length]; }
    void Drop() { var s = _next; _next = null; if (s == null) return; s.quit = true; foreach (var t in s.hands) t.Join(); }
    void EndMove() { Drop(); _spare0 = null; for (int k = 0; k < 4; k++) { Kill(_spareMaps[k]); _spareMaps[k] = null; } _pieces = Array.Empty<GameObject>(); _idle.Clear(); _tile = null; _unlooked.Clear(); _arrived = false; _shoreStale = false; _era++; }
}
