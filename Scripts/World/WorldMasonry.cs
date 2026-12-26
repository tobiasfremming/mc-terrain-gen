using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Draws all laid stones of a frame, those of huts, walls, terraces and paths alike: a few draws for a kind of stone at a level of detail. Whoever has stones adds them (Add), then Draw
public sealed class WorldMasonry : IDisposable
{
    // Stones that stand together, and all kinds in them
    public sealed class Pile { public readonly List<(StoneSet.Of of, StoneSet.Stone[] stones)> kinds = new List<(StoneSet.Of, StoneSet.Stone[])>(); internal Parted parted; internal Held held; public Bounds box; public int Count { get { int n = 0; foreach (var k in kinds) n += k.stones.Length; return n; } } public void Add(StoneSet.Of of, List<StoneSet.Stone> s) { if (s.Count == 0) return; bool first = kinds.Count == 0; kinds.Add((of, s.ToArray())); foreach (var q in s) { var b = new Bounds(q.at, Vector3.one * 1.6f); if (first) { box = b; first = false; } else box.Encapsulate(b); } } }
    public const int Most = 262144; const int kOf = 3;
    // What is saved, to turn off and on while you look (None: all as it was before 26 December 2026). Strips: corners used again (StoneStrips). Shade: simpler stones in the shadow pictures, in boxes that a cascade or a lamp can leave out. View: no piles behind you, but for their shadows. Keep: nothing sorted or sent again while you stand still.
    // Card: the stones stay on the graphics card, which chooses them each frame (WorldPick); has the four above in it. Hide: with Card, no stones behind something else; their shadows stay
    [Flags] public enum Saves { None = 0, Strips = 1, Shade = 2, View = 4, Keep = 8, Card = 16, Hide = 32, All = 63 } public static Saves On = Saves.All;

    // ---- which stones are drawn how; plain maths, without the graphics card
    // Which detail a stone gets this far off, m; how directly its outer side looks away from you before it is left out: the wall hides it. kShade: from here on a stone's shadow is thrown by its simplest shape, nearer by the plain one. kBeside: piles nearer than this throw shadows from behind you too
    const float kFine = 6f, kPlain = 24f, kBehind = 0.45f, kShade = 6f, kBeside = 30f;
    static float Byte(uint v) => (sbyte)(byte)v * (1f / 127f);
    public static int Level(in StoneSet.Stone s, Vector3 you, out bool hidden)
    {
        float x = s.at.x - you.x, y = s.at.y - you.y, z = s.at.z - you.z, d = Mathf.Sqrt(x * x + y * y + z * z); hidden = d > 1.5f && ((s.what & StoneSight.Through) == 0u || d > StoneSight.Far) && x * Byte(s.lean) + y * Byte(s.lean >> 8) + z * Byte(s.lean >> 16) < -kBehind * d; return d < kFine ? 2 : d < kPlain ? 1 : 0;
    }
    // A look: a detail, and of the finer ones how long their strips are. A group: what is drawn at once; first those you see, then those that only throw a shadow, these by the square round you they stand in: 4 by 4, the outer ones without end
    public const int Looks = 1 + 2 * StoneStrips.Sorts, Squares = 16, Seen = kOf * Looks, Groups = Seen * (1 + Squares);
    public static int Look(int detail, int sort) => detail == 0 ? 0 : 1 + (detail - 1) * StoneStrips.Sorts + sort; public static int Detail(int look) => look == 0 ? 0 : 1 + (look - 1) / StoneStrips.Sorts;
    public struct Drawn { public int group, first, n; public Bounds box; }
    struct Run { public StoneSet.Stone[] of; public int n, group, made; public Bounds box; }
    // A pile's stones sorted for where you stood
    internal sealed class Parted { public Vector3 from; public Saves on; public int have, made; public readonly StoneSet.Stone[][] of = new StoneSet.Stone[2 * Seen][]; public readonly int[] n = new int[2 * Seen]; }

    public sealed class Lists
    {
        public StoneSet.Stone[] all = new StoneSet.Stone[8192]; public int count, seen, sorted; public readonly List<Drawn> draws = new List<Drawn>(); public Saves on = Saves.All;      // seen: the first of all, those you see; sorted: piles sorted anew this frame
        // Of each kind: the finest detail there is by now, -1 none; which sort of strip a shape is, for details 1 and 2
        public readonly int[] finest = { -1, -1, -1 }; public readonly byte[][] sorts = new byte[kOf * StoneSet.Details][]; public readonly Plane[] view = new Plane[6];
        // How far off you see shadows, m, and how high the sun stands: height over distance. Only a low sun carries the shadow of a hut from further off to where you see it
        public float shadeSeen = 1e9f, sun = 0.01f;
        List<Run> _now = new List<Run>(), _was = new List<Run>(); int _n, _made; readonly int[] _at = new int[Groups], _of = new int[Groups]; readonly Bounds[] _box = new Bounds[Groups];
        bool Is(Saves s) => (on & s) != 0;

        public static bool Sees(Plane[] view, Bounds b) { Vector3 c = b.center, e = b.extents; foreach (var p in view) { var m = p.normal; if (m.x * c.x + m.y * c.y + m.z * c.z + p.distance < -(Mathf.Abs(m.x) * e.x + Mathf.Abs(m.y) * e.y + Mathf.Abs(m.z) * e.z)) return false; } return true; }
        public bool Shades(Bounds b, Vector3 you, float away) { float under = Mathf.Min(you.y, b.min.y) - 10f; return away < shadeSeen + (b.max.y - under) / Mathf.Max(sun, 0.01f); }

        const float kSquare = 12f; internal static int Square(float d) => Mathf.Clamp(Mathf.FloorToInt(d / kSquare) + 2, 0, 3);
        // away: metres from you, to the nearest of them
        public void Add(Pile p, Vector3 you, float away, bool shadow)
        {
            if (p == null || p.kinds.Count == 0) return; var box = p.box; box.Expand(2f); bool see = Sees(view, box); if (away > kBeside && !see) return; if (!Is(Saves.View)) see = true; if (shadow && Is(Saves.Shade)) shadow = Shades(p.box, you, away);
            if (!see && !shadow || _n + 2 * p.Count > 2 * Most) return; bool near = away <= kPlain; int square = Seen * (1 + (Is(Saves.Shade) ? Square(p.box.center.x - you.x) + 4 * Square(p.box.center.z - you.z) : 0)); if (!near) { if (see) Whole(p, 0); if (shadow) Whole(p, square); return; }
            var q = p.parted ??= new Parted { have = -1 }; int have = finest[0] + 1 + 4 * (finest[1] + 1) + 16 * (finest[2] + 1); float keep = 0.1f + 0.01f * away; if (!Is(Saves.Keep) || q.have != have || q.on != on || (q.from - you).sqrMagnitude > keep * keep) { q.have = have; q.on = on; q.from = you; Part(p, q); q.made = ++_made; sorted++; }
            for (int g = 0; g < Seen; g++) { if (see && q.n[g] > 0) Put(q.of[g], q.n[g], g, q.made, p.box); if (shadow && q.n[Seen + g] > 0) Put(q.of[Seen + g], q.n[Seen + g], square + g, q.made, p.box); }
        }
        void Whole(Pile p, int from) { foreach (var (of, s) in p.kinds) if (finest[(int)of] >= 0) Put(s, s.Length, from + (int)of * Looks, 0, p.box); }
        void Put(StoneSet.Stone[] s, int n, int g, int made, Bounds box) { _now.Add(new Run { of = s, n = n, group = g, made = made, box = box }); _n += n; }
        void Part(Pile p, Parted q)
        {
            Array.Clear(q.n, 0, q.n.Length); foreach (var (of, s) in p.kinds)
            {
                int k = (int)of, best = finest[k], row = k * Looks; if (best < 0) continue; for (int i = 0; i < s.Length; i++)
                {
                    int l = Level(s[i], q.from, out bool hidden); if (hidden) continue; l = Mathf.Min(l, best); int look = Look(l, l == 0 ? 0 : sorts[k * StoneSet.Details + l][s[i].what & 1023u]); Into(q, row + look, s[i]);
                    if (Is(Saves.Shade)) { l = l > 0 && (s[i].at - q.from).sqrMagnitude < kShade * kShade ? 1 : 0; look = Look(l, l == 0 ? 0 : StoneStrips.Sorts - 1); } Into(q, Seen + row + look, s[i]);
                }
            }
        }
        static void Into(Parted q, int g, in StoneSet.Stone s) { var o = q.of[g]; int n = q.n[g]++; if (o == null) q.of[g] = o = new StoneSet.Stone[256]; else if (o.Length == n) { Array.Resize(ref o, 2 * n); q.of[g] = o; } o[n] = s; }

        // All that was added, one group after another. False: the very same as last time
        public bool Done()
        {
            bool same = Is(Saves.Keep) && _now.Count == _was.Count; for (int i = 0; i < _now.Count && same; i++) { var a = _now[i]; var b = _was[i]; same = a.of == b.of && a.n == b.n && a.group == b.group && a.made == b.made; } if (!same)
            {
                Array.Clear(_of, 0, Groups); foreach (var r in _now) { if (_of[r.group] == 0) _box[r.group] = r.box; else _box[r.group].Encapsulate(r.box); _of[r.group] += r.n; } draws.Clear(); int at = 0; seen = 0; for (int g = 0; g < Groups; g++) { _at[g] = at; if (_of[g] > 0) draws.Add(new Drawn { group = g, first = at, n = _of[g], box = _box[g] }); at += _of[g]; if (g < Seen) seen = at; }
                count = at; if (all.Length < at) all = new StoneSet.Stone[at + at / 2]; foreach (var r in _now) { Array.Copy(r.of, 0, all, _at[r.group], r.n); _at[r.group] += r.n; }
            }
            (_now, _was) = (_was, _now); _now.Clear(); _n = 0; return !same;
        }
    }

    // ---- chosen by the graphics card
    // A pile's stones there: blocks of each kind, and how many of its stones have which sort of strip in details 1 and 2 (have: counted up to this detail)
    internal sealed class Held { public int[][] blocks; public int[][] sorts; public int[] have; public int used; public WorldMasonry by; }
    const uint kNear = 4, kSee = 8, kCast = 16, kEach = 32, kWhole = 64; readonly Vector2Int[][] _made = new Vector2Int[kOf * StoneSet.Details][]; readonly Vector2Int[] _shapes = new Vector2Int[kOf * 1024]; GraphicsBuffer _shapesOn; WorldPick<StoneSet.Stone> _pick; readonly ComputeShader _choose; readonly List<Pile> _held = new List<Pile>(); readonly Bounds[] _groupBox = new Bounds[Groups]; readonly Plane[] _view = new Plane[6]; Vector3 _eye, _toSun; bool _card;
    static Vector4 Ball(StoneSet.Stone s) => new Vector4(s.at.x, s.at.y, s.at.z, 0.8f);
    static float Off(in Bounds b, Vector3 p) { Vector3 c = b.center, e = b.extents; float x = Mathf.Max(0f, Mathf.Abs(p.x - c.x) - e.x), y = Mathf.Max(0f, Mathf.Abs(p.y - c.y) - e.y), z = Mathf.Max(0f, Mathf.Abs(p.z - c.z) - e.z); return Mathf.Sqrt(x * x + y * y + z * z); }
    // Can its shadow fall into the view? Along the light as far as you see shadows; no light found: yes
    public static bool Throws(Plane[] view, Bounds b, Vector3 toSun, float far) { Vector3 c = b.center, e = b.extents; foreach (var p in view) { var m = p.normal; float d = m.x * c.x + m.y * c.y + m.z * c.z + p.distance, along = -far * (m.x * toSun.x + m.y * toSun.y + m.z * toSun.z); if (d + Mathf.Max(0f, along) < -(Mathf.Abs(m.x) * e.x + Mathf.Abs(m.y) * e.y + Mathf.Abs(m.z) * e.z)) return false; } return true; }
    // How a pile is asked for: which stones can be seen, throw shadows, be hidden. 0: not at all. The same as Lists.Add, but a pile far behind you throws its shadow too if it can reach what you see
    public static uint How(Bounds box, Plane[] view, Vector3 you, float away, bool shadow, bool hide, Lists sums, Vector3 toSun)
    {
        var wide = box; wide.Expand(2f); bool see = Lists.Sees(view, wide); shadow = shadow && sums.Shades(box, you, away) && (see || away <= kBeside || Throws(view, wide, toSun, away + sums.shadeSeen)); if (!see && !shadow) return 0u;
        return (away <= kPlain ? kNear : 0u) | (see ? kSee : 0u) | (shadow ? kCast : 0u) | (see && hide ? away <= kBeside ? kEach : kWhole : 0u) | (uint)(Lists.Square(box.center.x - you.x) + 4 * Lists.Square(box.center.z - you.z)) << 8;
    }
    // At most so many of a kind's stones end in each group: what is counted in a pile, for those near enough to have that detail
    public static void Rooms(uint how, int kind, int best, int n, int[] sorts, float off, Action<int, int> make)
    {
        bool near = (how & kNear) != 0 && best > 0; int at = kind * Looks; if ((how & kSee) != 0) { make(at, n); for (int d = 1; near && d <= best; d++) if (d == 1 || off < kFine + 0.01f) for (int k = 0; k < StoneStrips.Sorts; k++) { int m = sorts[(d - 1) * StoneStrips.Sorts + k]; if (m > 0) make(at + Look(d, k), m); } }
        if ((how & kCast) != 0) { at += Seen * (1 + (int)(how >> 8 & 15u)); make(at, n); if (near && off < kShade + 0.01f) make(at + Look(1, StoneStrips.Sorts - 1), n); }
    }
    public static int[] Counted(StoneSet.Stone[] s, byte[] one, byte[] two) { var o = new int[2 * StoneStrips.Sorts]; foreach (var q in s) { uint i = q.what & 1023u; if (one != null) o[one[i]]++; if (two != null) o[StoneStrips.Sorts + two[i]]++; } return o; }
    // Half a shape's size along its own axes, over all details there are, and its sorts: as _Shapes in WorldPick.compute
    public static Vector2Int[] Shapes(StoneSet of, int best)
    {
        var to = new Vector2Int[StoneSet.Count]; var half = new Vector3[StoneSet.Count]; for (int d = 0; d <= best; d++) { var l = of.At(d); int each = d == 0 ? 12 : l.each; for (int i = 0; i < half.Length; i++) for (int k = 0; k < each; k++) { var p = l.corners[d == 0 ? i * 12 + k : (int)l.tris[i * each + k]].p; half[i] = Vector3.Max(half[i], new Vector3(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z))); } }
        uint S(float v) => (uint)Mathf.Min(65535, Mathf.CeilToInt((v + 0.005f) * 8192f)); byte[] one = best > 0 ? of.At(1).sort : null, two = best > 1 ? of.At(2).sort : null; for (int i = 0; i < half.Length; i++) to[i] = new Vector2Int((int)(S(half[i].x) | S(half[i].y) << 16), (int)(S(half[i].z) | (one != null ? (uint)one[i] : 0u) << 16 | (two != null ? (uint)two[i] : 0u) << 18)); return to;
    }
    void Ask(Pile p, float away, bool shadow)
    {
        if (p == null || p.kinds.Count == 0) return; var h = p.held; if (h == null || h.by != this) { h = new Held { by = this, blocks = new int[p.kinds.Count][], sorts = new int[p.kinds.Count][], have = new int[p.kinds.Count] }; for (int i = 0; i < p.kinds.Count; i++) { h.blocks[i] = _pick.Put(p.kinds[i].stones, 0, p.kinds[i].stones.Length, Ball); if (h.blocks[i] == null) { foreach (var b in h.blocks) _pick.Drop(b); return; } } p.held = h; _held.Add(p); } h.used = Time.frameCount;
        uint how = How(p.box, _view, _eye, away, shadow, (On & Saves.Hide) != 0, _lists, _toSun); if (how == 0u) return; float off = Off(p.box, _eye); for (int i = 0; i < h.blocks.Length; i++)
        {
            int k = (int)p.kinds[i].of, best = _lists.finest[k]; if (best < 0 || _pick.Full(h.blocks[i])) continue; var stones = p.kinds[i].stones; if ((how & kNear) != 0 && best > 0 && (h.sorts[i] == null || h.have[i] != best)) { h.have[i] = best; h.sorts[i] = Counted(stones, _lists.sorts[k * StoneSet.Details + 1], best > 1 ? _lists.sorts[k * StoneSet.Details + 2] : null); }
            _pick.Ask(h.blocks[i], how | (uint)k); _box = p.box; Rooms(how, k, best, stones.Length, h.sorts[i], off, _make ??= Make);
        }
    }
    Bounds _box; Action<int, int> _make; void Make(int g, int n) { if (_pick.Room(g) == 0) _groupBox[g] = _box; else _groupBox[g].Encapsulate(_box); _pick.Make(g, n); }
    // Piles nobody has asked for in ten seconds or so are gone
    void Sweep() { for (int i = _held.Count - 1; i >= 0; i--) { var p = _held[i]; if (Time.frameCount - p.held.used < 600) continue; foreach (var b in p.held.blocks) _pick.Drop(b); p.held = null; _held[i] = _held[_held.Count - 1]; _held.RemoveAt(_held.Count - 1); } }
    bool Choose(Camera cam)
    {
        if (_shapesOn == null) { _shapesOn = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _shapes.Length, 8); _shapesOn.SetData(_shapes); }
        return _pick.Pick(cam, _eye, _view, (On & Saves.Hide) != 0, kAlways, _indices ??= g => { int look = g % Looks; return look == 0 ? _looks[g % Seen / Looks * StoneSet.Details].each : 3 * (Corners(g) - 2); }, _set ??= (cmd, c, k) => { cmd.SetComputeBufferParam(c, k, Id.Shapes, _shapesOn); cmd.SetComputeIntParams(c, Id.Finest, _lists.finest[0], _lists.finest[1], _lists.finest[2], 0); cmd.SetComputeVectorParam(c, Id.Details, new Vector4(kFine, kPlain, kBehind, kShade)); });
    }
    Func<int, int> _indices; Action<CommandBuffer, ComputeShader, int> _set; int Corners(int g) { int look = g % Looks; return look == 0 ? 12 : _looks[g % Seen / Looks * StoneSet.Details + Detail(look)].runs[(look - 1) % StoneStrips.Sorts]; }
    const float kAlways = 3f;      // nearer stones are never taken for hidden
    // Behind something, and out of the view though their pile is not: of the frame a few before this
    public int Hidden => _card ? _pick.Hidden : 0; public int Outside => _card ? _pick.Outside : 0;

    // ---- the graphics card
    sealed class Buffers { public GraphicsBuffer corners, tris, strips; public int each; public float mean; public int[] runs; }
    readonly Material _mat; readonly Lists _lists = new Lists(); readonly List<MaterialPropertyBlock> _props = new List<MaterialPropertyBlock>(); readonly Buffers[] _looks = new Buffers[kOf * StoneSet.Details]; GraphicsBuffer _stones, _none, _pattern; Thread _work; volatile string _wrong; bool _began; Light _sun; int _sought = -1000;
    public string Wrong => _wrong; public int Stones { get; private set; } public int Triangles { get; private set; }
    // Of the last frame: draws; corners worked out for one picture of what you see, and for one that all shadows are in; piles sorted, bytes sent
    public int Draws { get; private set; } public int CornersSeen { get; private set; } public int CornersShade { get; private set; } public int Sorted { get; private set; } public int Sent { get; private set; }
    static class Id { public static readonly int Corners = Shader.PropertyToID("_Corners"), Tris = Shader.PropertyToID("_Tris"), Rocks = Shader.PropertyToID("_Rocks"), First = Shader.PropertyToID("_First"), Tri0 = Shader.PropertyToID("_Tri0"), Each = Shader.PropertyToID("_TriEach"), Kind = Shader.PropertyToID("_Kind"), Shapes = Shader.PropertyToID("_Shapes"), Finest = Shader.PropertyToID("_Finest"), Details = Shader.PropertyToID("_Details"); }

    // choose: WorldPick.compute; none: the processor sorts the stones
    public WorldMasonry(Shader stone, Texture relief, ComputeShader choose = null)
    {
        _choose = WorldPick<StoneSet.Stone>.Can(choose, "PickStones") ? choose : null; _mat = new Material(stone) { name = "Laid stones", hideFlags = HideFlags.HideAndDontSave }; _mat.EnableKeyword("_LAID"); if (relief != null) _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", relief != null ? 1f : 0f);
        // far off first: the rest follows while you are on your way
        _work = new Thread(() => { try { for (int d = 0; d < StoneSet.Details; d++) for (int k = 0; k < kOf; k++) { var s = StoneSet.Get((StoneSet.Of)k); s.At(d); if (_choose != null) Volatile.Write(ref _made[k * StoneSet.Details + d], Shapes(s, d)); } } catch (Exception e) { _wrong = "stones: " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "Stones", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
    }
    // away: metres from you, to the nearest of them
    public void Add(Camera cam, Pile p, float away, bool shadow) { if (!_began) Begin(cam); if (_card) Ask(p, away, shadow); else _lists.Add(p, cam.transform.position, away, shadow); }
    void Begin(Camera cam)
    {
        _began = true; _lists.on = On; _lists.sorted = 0; GeometryUtility.CalculateFrustumPlanes(cam, _lists.view); for (int k = 0; k < kOf; k++) while (_lists.finest[k] < StoneSet.Details - 1 && Ready((StoneSet.Of)k, _lists.finest[k] + 1)) _lists.finest[k]++;
        _lists.sun = 0.01f; if (Sun() is Light l) { var d = -l.transform.forward; _lists.sun = d.y / Mathf.Max(1e-3f, Mathf.Sqrt(d.x * d.x + d.z * d.z)); } _lists.shadeSeen = GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset a ? a.shadowDistance : QualitySettings.shadowDistance;
        _card = _choose != null && (On & Saves.Card) != 0; if (!_card) return; _pick ??= new WorldPick<StoneSet.Stone>(_choose, "PickStones", 32, Groups); if (Time.frameCount % 120 == 0) Sweep(); _pick.Begin(); _eye = PlantCullFreeze.CullEye(cam, cam.transform.position); PlantCullFreeze.CullPlanes(cam, _view); var sun = Sun(); _toSun = sun != null ? -sun.transform.forward : Vector3.zero;
    }
    // The light with the shadows. None found: any pile may throw one to where you see it
    Light Sun()
    {
        var s = RenderSettings.sun; if (s != null && s.isActiveAndEnabled) return s; if (_sun != null && _sun.isActiveAndEnabled) return _sun; if (Time.frameCount - _sought < 120) return null; _sought = Time.frameCount; _sun = null; foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional && l.isActiveAndEnabled && l.shadows != LightShadows.None && (_sun == null || l.intensity > _sun.intensity)) _sun = l; return _sun;
    }
    bool Ready(StoneSet.Of of, int d)
    {
        int at = (int)of * StoneSet.Details + d; if (_wrong != null || !Made(of, d) || _choose != null && Volatile.Read(ref _made[at]) == null) return false; var l = StoneSet.Get(of).At(d); var b = new Buffers { each = l.each, mean = l.mean, runs = l.runs, corners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.corners.Length, 16) }; b.corners.SetData(l.corners);
        if (d == 0) { b.tris = new GraphicsBuffer(GraphicsBuffer.Target.Index, l.each, 4); b.tris.SetData(l.tris, 0, 0, l.each); }      // the simplest are balls of 12 points, all with the same triangles
        else { b.strips = new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.strips.Length, 4); b.strips.SetData(l.strips); int most = l.runs[StoneStrips.Sorts - 1], had = _pattern != null ? _pattern.count / 3 + 2 : 0; if (had < most) { _pattern?.Dispose(); var o = StoneStrips.Pattern(most); _pattern = new GraphicsBuffer(GraphicsBuffer.Target.Index, o.Length, 4); _pattern.SetData(o); } }
        _lists.sorts[at] = l.sort; _looks[at] = b; if (_choose != null) { _made[at].CopyTo(_shapes, (int)of * 1024); _shapesOn?.SetData(_shapes); } return true;
    }
    static bool Made(StoneSet.Of of, int d) { var s = StoneSet.Known(of); return s != null && s.Has(d); }

    public void Draw(Camera cam)
    {
        if (!_began) Begin(cam); _began = false; _none ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4); Stones = Sorted = Triangles = Draws = CornersSeen = CornersShade = Sent = 0; var round = new Bounds(cam.transform.position, Vector3.one * 2f * (WorldVillages.Reach + 200f)); if (_card)
        {
            bool any = Choose(cam); Sent = _pick.Sent; if (any) for (int g = 0; g < Groups; g++) if (_pick.Room(g) > 0) { if (g < Seen) Stones += _pick.Got(g); Show(new Drawn { group = g, first = _pick.First(g), n = _pick.Got(g), box = _groupBox[g] }, round, _pick.Out, _pick.Args); } return;
        }
        bool other = _lists.Done(); int count = _lists.count; Stones = _lists.seen; Sorted = _lists.sorted; if (count == 0) return;
        if (_stones == null || _stones.count < count) { _stones?.Dispose(); _stones = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lists.all.Length, 32); other = true; } if (other) { _stones.SetData(_lists.all, 0, 0, count); Sent = 32 * count; }
        foreach (var d in _lists.draws) Show(d, round, _stones, null);
    }
    // args: how many, counted by the card; none: d.n
    void Show(in Drawn d, Bounds round, GraphicsBuffer stones, GraphicsBuffer args)
    {
        bool strips = args != null || (On & Saves.Strips) != 0, shades = args != null || (On & Saves.Shade) != 0;
        bool shade = d.group >= Seen; int of = d.group % Seen / Looks, look = d.group % Looks, detail = Detail(look); var l = _looks[of * StoneSet.Details + detail]; if (Draws == _props.Count) _props.Add(new MaterialPropertyBlock()); var p = _props[Draws++]; bool plain = detail == 0, strip = !plain && strips; if (!plain && !strips && l.tris == null) { var t = StoneSet.Get((StoneSet.Of)of).At(detail).tris; l.tris = new GraphicsBuffer(GraphicsBuffer.Target.Structured, t.Length, 4); l.tris.SetData(t); }
        int run = plain ? 12 : strip ? l.runs[(look - 1) % StoneStrips.Sorts] : l.each; if (shade) CornersShade += d.n * run; else { CornersSeen += d.n * run; Triangles += (int)(d.n * l.mean / 3f); }
        p.SetBuffer(Id.Corners, l.corners); p.SetBuffer(Id.Tris, plain ? _none : strip ? l.strips : l.tris); p.SetBuffer(Id.Rocks, stones); p.SetInteger(Id.First, d.first); p.SetInteger(Id.Tri0, plain ? 12 : 0); p.SetInteger(Id.Each, plain ? 0 : strip ? l.runs[StoneStrips.Sorts - 1] : l.each); p.SetInteger(Id.Kind, (int)(of == 0 ? StoneForm.Fieldstone : StoneForm.Slab));
        var with = new RenderParams(_mat) { matProps = p, worldBounds = shade && shades ? d.box : round, receiveShadows = true, shadowCastingMode = shade ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes };
        if (args != null) Graphics.RenderPrimitivesIndexedIndirect(with, MeshTopology.Triangles, plain ? l.tris : _pattern, args, 1, d.group); else if (plain) Graphics.RenderPrimitivesIndexed(with, MeshTopology.Triangles, l.tris, l.each, 0, d.n); else if (strip) Graphics.RenderPrimitivesIndexed(with, MeshTopology.Triangles, _pattern, 3 * (run - 2), 0, d.n); else Graphics.RenderPrimitives(with, MeshTopology.Triangles, l.each, d.n);
    }
    public void Dispose() { foreach (var l in _looks) { l?.corners.Dispose(); l?.tris?.Dispose(); l?.strips?.Dispose(); } _stones?.Dispose(); _none?.Dispose(); _pattern?.Dispose(); _pick?.Dispose(); _shapesOn?.Dispose(); UnityEngine.Object.Destroy(_mat); }
}
