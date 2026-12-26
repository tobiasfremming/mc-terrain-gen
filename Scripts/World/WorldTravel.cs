using System;
using System.Threading;
using UnityEngine;

// The two ways to get far in the World scene: to the spot you look at, and to one you pick on the map. WORLD.md, "Travelling".
public static class WorldAim
{
    // How far apart the points of the ground are looked at, by the distance: what the chunks and the far land have worked out already
    public static float Spacing(float away) => away < 48f ? 0.5f : Mathf.Min(256f, 0.5f * Mathf.Pow(2f, Mathf.Ceil(Mathf.Log(away / 48f, 2f))));

    // Where a look from the eye meets the ground or the sea (y 0). height: x, z, spacing
    public static bool Meets(Func<float, float, float, float> height, Vector3 eye, Vector3 way, float reach, out Vector3 spot)
    {
        way = way.normalized; float was = 0f; spot = eye; float Over(float t) { var p = eye + way * t; return p.y - Mathf.Max(0f, height(p.x, p.z, Spacing(t))); }
        if (Over(0f) <= 0f) return false;
        for (float t = 1f; t <= reach; t += Mathf.Max(0.5f, 0.012f * t))
        {
            if (way.y >= 0f && eye.y + way.y * t > 9000f) return false; if (Over(t) > 0f) { was = t; continue; }
            float a = was, b = t; for (int i = 0; i < 14; i++) { float m = 0.5f * (a + b); if (Over(m) > 0f) a = m; else b = m; } spot = eye + way * a; return true;
        }
        return false;
    }
}

// The whole world from above, to look at, to zoom into and to click on
public sealed class WorldMap : IDisposable
{
    const int kWide = 1536; readonly SiteModel _s; readonly RockForms _forms; readonly Color32[] _colours; readonly Texture2D _all, _part; Rect _partAt; bool _partThere, _allThere; Thread _work; volatile Color32[] _done; volatile bool _over; Rect _doing; bool _doingAll; readonly int _high; Vector2 _middle; float _across, _still; Vector2 _down; bool _held, _moved;
    public bool Open { get; private set; } public string Wrong; public bool Ready => _allThere;

    public WorldMap(SiteModel s, Color32[] colours, RockForms forms = null)
    {
        _s = s; _forms = forms; _colours = colours; _high = Mathf.RoundToInt((float)(kWide * s.world.SizeZ / s.world.SizeX)); _all = New("World map"); _part = New("World map, part"); Start(new Rect(0f, 0f, (float)s.world.SizeX, (float)s.world.SizeZ), true);
    }
    Texture2D New(string name) => new Texture2D(kWide, _high, TextureFormat.RGBA32, false, false) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
    void Start(Rect at, bool all) { _doing = at; _doingAll = all; _work = new Thread(() => { try { var o = Paint(_s, _colours, at, kWide, _high, () => _over, _forms); if (!_over) _done = o; } catch (Exception e) { Wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "World map", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); }

    // metres of the map; the first row is the south one, as textures lie
    public static Color32[] Paint(SiteModel s, Color32[] colours, Rect at, int wide, int high, Func<bool> stop = null, RockForms forms = null)
    {
        const int every = 4, threads = 3; int sw = wide / every + 2, sh = high / every + 2, next = -1; Exception wrong = null; var site = new Color[sw * sh]; var tall = new float[(wide + 1) * (high + 1)]; var o = new Color32[wide * high]; float cell = at.width / wide;
        void All(int rows, Action<int> row) { next = -1; void Go() { try { int j; while ((j = Interlocked.Increment(ref next)) < rows && wrong == null && (stop == null || !stop())) row(j); } catch (Exception e) { wrong = e; } } var t = new Thread[threads - 1]; for (int k = 0; k < t.Length; k++) { t[k] = new Thread(Go) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal }; t[k].Start(); } Go(); foreach (var a in t) a.Join(); if (wrong != null) throw wrong; }
        // the ground's kind every few pixels, its height on each
        All(sh, j => { for (int i = 0; i < sw; i++) site[j * sw + i] = s.At(In(at.x + (i * every + 0.5) * cell, s.world.SizeX), In(at.y + (j * every + 0.5) * cell, s.world.SizeZ)).Colour(colours); });
        All(high + 1, j => { for (int i = 0; i <= wide; i++) tall[j * (wide + 1) + i] = s.world.Height(In(at.x + (i + 0.5) * cell, s.world.SizeX), In(at.y + (j + 0.5) * cell, s.world.SizeZ), 7, cell); });
        // the landforms, which the map of the world knows nothing of: islands, mesas, canyons. Not the rifts, mostly far under the sea, and not the dolomites, which are the land's own heights
        var form = new Color[wide * high]; if (forms != null)
        {
            int step = cell > 25f ? 1 : 4, fw = (wide + step - 1) / step, fh = (high + step - 1) / step; var top = new float[fw * fh]; var kind = new RockForm[fw * fh]; for (int k = 0; k < top.Length; k++) top[k] = float.NaN;
            // one landform after the other: the large ones lay out a map of themselves, and only a few of those are kept
            var there = new System.Collections.Generic.List<RockForm>(); forms.Within(at.x, at.y, at.xMax, at.yMax, there); foreach (var f in there)
            {
                if (f.kind == RockForm.Kind.Rift || f.kind == RockForm.Kind.Dolomite) continue; double grid = step * (double)cell; int i0 = Mathf.Max(0, (int)((f.x - f.reach - at.x) / grid)), i1 = Mathf.Min(fw - 1, (int)((f.x + f.reach - at.x) / grid) + 1), j0 = Mathf.Max(0, (int)((f.z - f.reach - at.y) / grid)), j1 = Mathf.Min(fh - 1, (int)((f.z + f.reach - at.y) / grid) + 1); if (i1 < i0 || j1 < j0) continue;
                All(j1 - j0 + 1, n => { int j = j0 + n; for (int i = i0; i <= i1; i++)
                {
                    double x = at.x + (i * step + 0.5) * cell, z = at.y + (j * step + 0.5) * cell; float lx = (float)(x - f.x), lz = (float)(z - f.z); if (lx * lx + lz * lz >= f.reach * f.reach) continue; float level = f.Level(lx, lz), land = s.world.Height(x, z, 7, cell) - level, under = f.Ground(lx, lz, land); top[j * fw + i] = level + f.Top(lx, lz, under, land, 4f); kind[j * fw + i] = f;
                } });
            }
            All(high + 1, j => { for (int i = 0; i <= wide; i++)
            {
                float u = Mathf.Min(i / (float)step, fw - 1f), v = Mathf.Min(j / (float)step, fh - 1f); int a = (int)u, b = (int)v, k = b * fw + a, r = a < fw - 1 ? 1 : 0, o1 = b < fh - 1 ? fw : 0; if (kind[k] == null) continue; u -= a; v -= b; float h = Mathf.Lerp(Mathf.Lerp(top[k], top[k + r], u), Mathf.Lerp(top[k + o1], top[k + o1 + r], u), v); if (float.IsNaN(h)) h = top[k];
                int q = j * (wide + 1) + i; bool own = Mathf.Abs(h - tall[q]) > 1f; tall[q] = h; if (own && i < wide && j < high) { var c = RockForms.Above(kind[k]).gamma; c.a = h < 0f ? -1f : 1f; form[j * wide + i] = c; }
            } });
        }
        All(high, j =>
        {
            for (int i = 0; i < wide; i++)
            {
                int q = j * (wide + 1) + i; float h = tall[q]; int w = s.WaterAt(at.x + (i + 0.5) * cell, at.y + (j + 0.5) * cell); Color c;
                var own = form[j * wide + i]; if (own.a > 0f) w = 0; if (w == 1 || w == 2 || (w == 0 && h < 0f)) c = Color.Lerp(new Color(0.36f, 0.62f, 0.68f), new Color(0.04f, 0.13f, 0.28f), Mathf.Sqrt(Mathf.Clamp01(-h / 400f)));
                else if (w >= 3) c = new Color(0.16f, 0.36f, 0.55f);
                else { int a = i / every, b = j / every, k = b * sw + a; float u = i % every / (float)every, v = j % every / (float)every; c = Color.Lerp(Color.Lerp(site[k], site[k + 1], u), Color.Lerp(site[k + sw], site[k + sw + 1], u), v); if (own.a > 0f) c = own; float dx = (tall[q + 1] - h) / cell, dz = (tall[q + wide + 1] - h) / cell; c *= 0.35f + 0.95f * Mathf.Clamp01(Vector3.Dot(new Vector3(-2.2f * dx, 1f, -2.2f * dz).normalized, new Vector3(-0.5f, 0.7f, 0.5f).normalized)); }
                c.a = 1f; o[j * wide + i] = c;
            }
        }); return o;
    }
    static double In(double v, double most) => Math.Max(0.0, Math.Min(most, v));

    public void Show(double mx, double mz) { Open = true; _middle = new Vector2((float)mx, (float)mz); if (_across <= 0f) _across = (float)_s.world.SizeX; _held = false; _still = Time.unscaledTime; }
    public void Close() => Open = false;
    public void Update()
    {
        var d = _done; if (d != null) { _done = null; _work = null; var t = _doingAll ? _all : _part; t.SetPixels32(d); t.Apply(false, false); if (_doingAll) _allThere = true; else { _partAt = _doing; _partThere = true; } }
        if (!Open || _work != null || !_allThere || Wrong != null || _across > 0.6f * (float)_s.world.SizeX || Time.unscaledTime < _still + 0.25f) return;
        var want = View(); if (!_partThere || Mathf.Abs(want.width / _partAt.width - 1f) > 0.02f || (want.center - _partAt.center).magnitude > 0.02f * want.width) Start(want, false);
    }

    // What of the world is shown, in a frame of the world's own form
    public Rect View() { float w = _across, h = w * _high / kWide; return new Rect(_middle.x - 0.5f * w, _middle.y - 0.5f * h, w, h); }
    public static Vector2 At(Rect view, Rect frame, Vector2 gui) => new Vector2(view.x + (gui.x - frame.x) / frame.width * view.width, view.y + (frame.yMax - gui.y) / frame.height * view.height);
    public static Vector2 On(Rect view, Rect frame, Vector2 map) => new Vector2(frame.x + (map.x - view.x) / view.width * frame.width, frame.yMax - (map.y - view.y) / view.height * frame.height);
    // Zooming keeps the place under the pointer; the world never leaves the frame
    public static Rect Zoomed(Rect view, Vector2 about, float by, Vector2 world)
    {
        float w = Mathf.Clamp(view.width * by, 1500f, world.x), h = w * view.height / view.width; float k = w / view.width; var v = new Rect(about.x + (view.x - about.x) * k, about.y + (view.y - about.y) * k, w, h); v.x = Mathf.Clamp(v.x, 0f, Mathf.Max(0f, world.x - w)); v.y = Mathf.Clamp(v.y, 0f, Mathf.Max(0f, world.y - h)); return v;
    }

    // In OnGUI. True: go to the place
    public bool Draw(Vector2 you, float yaw, WorldScene.Place[] places, out Vector2 go)
    {
        go = you; if (!Open) return false; var e = Event.current; float sw = Screen.width - 40f, sh = Screen.height - 70f, fw = Mathf.Min(sw, sh * kWide / _high); var frame = new Rect((Screen.width - fw) / 2f, 44f, fw, fw * _high / kWide); var size = new Vector2((float)_s.world.SizeX, (float)_s.world.SizeZ); GUI.color = new Color(0f, 0f, 0f, 0.8f); GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture); GUI.color = Color.white;
        var view = Zoomed(View(), _middle, 1f, size); if (!_allThere) { GUI.Label(new Rect(frame.x, 16f, 600f, 24f), Wrong ?? "Drawing the map ..."); return false; }
        var pointer = At(view, frame, e.mousePosition); bool over = frame.Contains(e.mousePosition);
        if (e.type == EventType.ScrollWheel && over) { view = Zoomed(view, pointer, e.delta.y > 0f ? 1.25f : 0.8f, size); _still = Time.unscaledTime; e.Use(); }
        if (e.type == EventType.MouseDown && e.button == 0 && over) { _held = true; _moved = false; _down = e.mousePosition; e.Use(); }
        else if (e.type == EventType.MouseDrag && _held) { if ((e.mousePosition - _down).sqrMagnitude > 25f) _moved = true; if (_moved) { view.x -= e.delta.x / frame.width * view.width; view.y += e.delta.y / frame.height * view.height; view = Zoomed(view, view.center, 1f, size); _still = Time.unscaledTime; } e.Use(); }
        else if (e.type == EventType.MouseUp && _held) { _held = false; e.Use(); if (!_moved && over) { go = pointer; Open = false; return true; } }
        _middle = view.center; _across = view.width;
        GUI.DrawTextureWithTexCoords(frame, _all, new Rect(view.x / size.x, view.y / size.y, view.width / size.x, view.height / size.y)); if (_partThere && _across <= 0.6f * size.x) Lay(frame, view);
        foreach (var p in places) { var q = On(view, frame, new Vector2(p.at.x * size.x, p.at.y * size.y)); if (!frame.Contains(q)) continue; GUI.color = Color.black; GUI.DrawTexture(new Rect(q.x - 4f, q.y - 4f, 8f, 8f), Texture2D.whiteTexture); GUI.color = Color.yellow; GUI.DrawTexture(new Rect(q.x - 3f, q.y - 3f, 6f, 6f), Texture2D.whiteTexture); if (!p.close || _across < 0.4f * size.x) Text(new Vector2(q.x + 7f, q.y - 11f), p.name, Color.white); }
        var me = On(view, frame, you); if (frame.Contains(me)) { var was = GUI.matrix; GUIUtility.RotateAroundPivot(yaw, me); GUI.color = Color.red; GUI.DrawTexture(new Rect(me.x - 1.5f, me.y - 20f, 3f, 20f), Texture2D.whiteTexture); GUI.matrix = was; GUI.DrawTexture(new Rect(me.x - 4f, me.y - 4f, 8f, 8f), Texture2D.whiteTexture); GUI.color = Color.white; }
        string at = ""; if (over && !_held) { float h = _s.world.Height(pointer.x, pointer.y, 4); int w = _s.WaterAt(pointer.x, pointer.y); at = $"{pointer.x / 1000f:0.0} km east, {pointer.y / 1000f:0.0} km north: " + (w == 1 || w == 2 || h < 0f ? $"sea, {Mathf.Max(0f, -h):0} m deep" : $"{h:0} m high" + (w == 3 ? ", lake" : w >= 4 ? ", river" : "")) + $"; {(pointer - you).magnitude / 1000f:0.0} km from you"; }
        GUI.color = Color.white; GUI.Label(new Rect(frame.x, 16f, frame.width, 24f), "Click: go there.  Wheel: zoom.  Drag: move.  M: close.     " + at); return false;
    }
    void Lay(Rect frame, Rect view)
    {
        float x0 = Mathf.Max(view.xMin, _partAt.xMin), x1 = Mathf.Min(view.xMax, _partAt.xMax), y0 = Mathf.Max(view.yMin, _partAt.yMin), y1 = Mathf.Min(view.yMax, _partAt.yMax); if (x1 <= x0 || y1 <= y0) return; Vector2 a = On(view, frame, new Vector2(x0, y1)), b = On(view, frame, new Vector2(x1, y0));
        GUI.DrawTextureWithTexCoords(new Rect(a.x, a.y, b.x - a.x, b.y - a.y), _part, new Rect((x0 - _partAt.x) / _partAt.width, (y0 - _partAt.y) / _partAt.height, (x1 - x0) / _partAt.width, (y1 - y0) / _partAt.height));
    }
    static void Text(Vector2 at, string s, Color c) { GUI.color = Color.black; GUI.Label(new Rect(at.x + 1f, at.y + 1f, 200f, 22f), s); GUI.color = c; GUI.Label(new Rect(at.x, at.y, 200f, 22f), s); GUI.color = Color.white; }

    public void Dispose() { _over = true; UnityEngine.Object.Destroy(_all); UnityEngine.Object.Destroy(_part); }
}
