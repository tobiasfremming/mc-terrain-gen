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
    public sealed class Pile { public readonly List<(StoneSet.Of of, StoneSet.Stone[] stones)> kinds = new List<(StoneSet.Of, StoneSet.Stone[])>(); internal Parted parted; public Bounds box; public int Count { get { int n = 0; foreach (var k in kinds) n += k.stones.Length; return n; } } public void Add(StoneSet.Of of, List<StoneSet.Stone> s) { if (s.Count == 0) return; bool first = kinds.Count == 0; kinds.Add((of, s.ToArray())); foreach (var q in s) { var b = new Bounds(q.at, Vector3.one * 1.6f); if (first) { box = b; first = false; } else box.Encapsulate(b); } } }
    public const int Most = 262144; const int kOf = 3;
    // What is saved, to turn off and on while you look (None: all as it was before 26 December 2026). Strips: corners used again (StoneStrips). Shade: simpler stones in the shadow pictures, in boxes that a cascade or a lamp can leave out. View: no piles behind you, but for their shadows. Keep: nothing sorted or sent again while you stand still
    [Flags] public enum Saves { None = 0, Strips = 1, Shade = 2, View = 4, Keep = 8, All = 15 } public static Saves On = Saves.All;

    // ---- which stones are drawn how; plain maths, without the graphics card
    // Which detail a stone gets this far off, m; how directly its outer side looks away from you before it is left out: the wall hides it. kShade: from here on a stone's shadow is thrown by its simplest shape, nearer by the plain one. kBeside: piles nearer than this throw shadows from behind you too
    const float kFine = 6f, kPlain = 24f, kBehind = 0.45f, kShade = 6f, kBeside = 30f;
    static float Byte(uint v) => (sbyte)(byte)v * (1f / 127f);
    public static int Level(in StoneSet.Stone s, Vector3 you, out bool hidden)
    {
        float x = s.at.x - you.x, y = s.at.y - you.y, z = s.at.z - you.z, d = Mathf.Sqrt(x * x + y * y + z * z); hidden = d > 1.5f && x * Byte(s.lean) + y * Byte(s.lean >> 8) + z * Byte(s.lean >> 16) < -kBehind * d; return d < kFine ? 2 : d < kPlain ? 1 : 0;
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

        const float kSquare = 12f; static int Square(float d) => Mathf.Clamp(Mathf.FloorToInt(d / kSquare) + 2, 0, 3);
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

    // ---- the graphics card
    sealed class Buffers { public GraphicsBuffer corners, tris, strips; public int each; public float mean; public int[] runs; }
    readonly Material _mat; readonly Lists _lists = new Lists(); readonly List<MaterialPropertyBlock> _props = new List<MaterialPropertyBlock>(); readonly Buffers[] _looks = new Buffers[kOf * StoneSet.Details]; GraphicsBuffer _stones, _none, _pattern; Thread _work; volatile string _wrong; bool _began; Light _sun; int _sought = -1000;
    public string Wrong => _wrong; public int Stones { get; private set; } public int Triangles { get; private set; }
    // Of the last frame: draws; corners worked out for one picture of what you see, and for one that all shadows are in; piles sorted, bytes sent
    public int Draws { get; private set; } public int CornersSeen { get; private set; } public int CornersShade { get; private set; } public int Sorted { get; private set; } public int Sent { get; private set; }
    static class Id { public static readonly int Corners = Shader.PropertyToID("_Corners"), Tris = Shader.PropertyToID("_Tris"), Rocks = Shader.PropertyToID("_Rocks"), First = Shader.PropertyToID("_First"), Tri0 = Shader.PropertyToID("_Tri0"), Each = Shader.PropertyToID("_TriEach"), Kind = Shader.PropertyToID("_Kind"); }

    public WorldMasonry(Shader stone, Texture relief)
    {
        _mat = new Material(stone) { name = "Laid stones", hideFlags = HideFlags.HideAndDontSave }; _mat.EnableKeyword("_LAID"); if (relief != null) _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", relief != null ? 1f : 0f);
        // far off first: the rest follows while you are on your way
        _work = new Thread(() => { try { for (int d = 0; d < StoneSet.Details; d++) for (int k = 0; k < kOf; k++) StoneSet.Get((StoneSet.Of)k).At(d); } catch (Exception e) { _wrong = "stones: " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "Stones", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
    }
    // away: metres from you, to the nearest of them
    public void Add(Camera cam, Pile p, float away, bool shadow) { if (!_began) Begin(cam); _lists.Add(p, cam.transform.position, away, shadow); }
    void Begin(Camera cam)
    {
        _began = true; _lists.on = On; _lists.sorted = 0; GeometryUtility.CalculateFrustumPlanes(cam, _lists.view); for (int k = 0; k < kOf; k++) while (_lists.finest[k] < StoneSet.Details - 1 && Ready((StoneSet.Of)k, _lists.finest[k] + 1)) _lists.finest[k]++;
        _lists.sun = 0.01f; if (Sun() is Light l) { var d = -l.transform.forward; _lists.sun = d.y / Mathf.Max(1e-3f, Mathf.Sqrt(d.x * d.x + d.z * d.z)); } _lists.shadeSeen = GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset a ? a.shadowDistance : QualitySettings.shadowDistance;
    }
    // The light with the shadows. None found: any pile may throw one to where you see it
    Light Sun()
    {
        var s = RenderSettings.sun; if (s != null && s.isActiveAndEnabled) return s; if (_sun != null && _sun.isActiveAndEnabled) return _sun; if (Time.frameCount - _sought < 120) return null; _sought = Time.frameCount; _sun = null; foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional && l.isActiveAndEnabled && l.shadows != LightShadows.None && (_sun == null || l.intensity > _sun.intensity)) _sun = l; return _sun;
    }
    bool Ready(StoneSet.Of of, int d)
    {
        if (_wrong != null || !Made(of, d)) return false; int at = (int)of * StoneSet.Details + d; var l = StoneSet.Get(of).At(d); var b = new Buffers { each = l.each, mean = l.mean, runs = l.runs, corners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.corners.Length, 16) }; b.corners.SetData(l.corners);
        if (d == 0) { b.tris = new GraphicsBuffer(GraphicsBuffer.Target.Index, l.each, 4); b.tris.SetData(l.tris, 0, 0, l.each); }      // the simplest are balls of 12 points, all with the same triangles
        else { b.strips = new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.strips.Length, 4); b.strips.SetData(l.strips); int most = l.runs[StoneStrips.Sorts - 1], had = _pattern != null ? _pattern.count / 3 + 2 : 0; if (had < most) { _pattern?.Dispose(); var o = StoneStrips.Pattern(most); _pattern = new GraphicsBuffer(GraphicsBuffer.Target.Index, o.Length, 4); _pattern.SetData(o); } }
        _lists.sorts[at] = l.sort; _looks[at] = b; return true;
    }
    static bool Made(StoneSet.Of of, int d) { var s = StoneSet.Known(of); return s != null && s.Has(d); }

    public void Draw(Camera cam)
    {
        if (!_began) Begin(cam); _began = false; _none ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4); bool other = _lists.Done(); int count = _lists.count; Stones = _lists.seen; Sorted = _lists.sorted; Triangles = Draws = CornersSeen = CornersShade = Sent = 0; if (count == 0) return;
        if (_stones == null || _stones.count < count) { _stones?.Dispose(); _stones = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lists.all.Length, 32); other = true; } if (other) { _stones.SetData(_lists.all, 0, 0, count); Sent = 32 * count; }
        var round = new Bounds(cam.transform.position, Vector3.one * 2f * (WorldVillages.Reach + 200f)); bool strips = (On & Saves.Strips) != 0, shades = (On & Saves.Shade) != 0; foreach (var d in _lists.draws)
        {
            bool shade = d.group >= Seen; int of = d.group % Seen / Looks, look = d.group % Looks, detail = Detail(look); var l = _looks[of * StoneSet.Details + detail]; if (Draws == _props.Count) _props.Add(new MaterialPropertyBlock()); var p = _props[Draws++]; bool plain = detail == 0, strip = !plain && strips; if (!plain && !strips && l.tris == null) { var t = StoneSet.Get((StoneSet.Of)of).At(detail).tris; l.tris = new GraphicsBuffer(GraphicsBuffer.Target.Structured, t.Length, 4); l.tris.SetData(t); }
            int run = plain ? 12 : strip ? l.runs[(look - 1) % StoneStrips.Sorts] : l.each; if (shade) CornersShade += d.n * run; else { CornersSeen += d.n * run; Triangles += (int)(d.n * l.mean / 3f); }
            p.SetBuffer(Id.Corners, l.corners); p.SetBuffer(Id.Tris, plain ? _none : strip ? l.strips : l.tris); p.SetBuffer(Id.Rocks, _stones); p.SetInteger(Id.First, d.first); p.SetInteger(Id.Tri0, plain ? 12 : 0); p.SetInteger(Id.Each, plain ? 0 : strip ? l.runs[StoneStrips.Sorts - 1] : l.each); p.SetInteger(Id.Kind, (int)(of == 0 ? StoneForm.Fieldstone : StoneForm.Slab));
            var with = new RenderParams(_mat) { matProps = p, worldBounds = shade && shades ? d.box : round, receiveShadows = true, shadowCastingMode = shade ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes };
            if (plain) Graphics.RenderPrimitivesIndexed(with, MeshTopology.Triangles, l.tris, l.each, 0, d.n); else if (strip) Graphics.RenderPrimitivesIndexed(with, MeshTopology.Triangles, _pattern, 3 * (run - 2), 0, d.n); else Graphics.RenderPrimitives(with, MeshTopology.Triangles, l.each, d.n);
        }
    }
    public void Dispose() { foreach (var l in _looks) { l?.corners.Dispose(); l?.tris?.Dispose(); l?.strips?.Dispose(); } _stones?.Dispose(); _none?.Dispose(); _pattern?.Dispose(); UnityEngine.Object.Destroy(_mat); }
}
