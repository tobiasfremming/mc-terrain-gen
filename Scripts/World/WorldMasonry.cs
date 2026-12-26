using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// Draws all laid stones of a frame, those of huts, walls, terraces and paths alike: at most one draw for a kind of stone at a level of detail. Whoever has stones adds them (Add), then Draw
public sealed class WorldMasonry : IDisposable
{
    // Stones that stand together, and all kinds in them
    public sealed class Pile { public readonly List<(StoneSet.Of of, StoneSet.Stone[] stones)> kinds = new List<(StoneSet.Of, StoneSet.Stone[])>(); public Bounds box; public int Count { get { int n = 0; foreach (var k in kinds) n += k.stones.Length; return n; } } public void Add(StoneSet.Of of, List<StoneSet.Stone> s) { if (s.Count == 0) return; bool first = kinds.Count == 0; kinds.Add((of, s.ToArray())); foreach (var q in s) { var b = new Bounds(q.at, Vector3.one * 1.6f); if (first) { box = b; first = false; } else box.Encapsulate(b); } } }
    public const int Most = 262144; const int kOf = 3, kGroups = kOf * StoneSet.Details * 2; sealed class Buffers { public GraphicsBuffer corners, tris; public int each; public float mean; }
    readonly Material _mat; readonly List<StoneSet.Stone[]>[] _add = new List<StoneSet.Stone[]>[kGroups]; readonly MaterialPropertyBlock[] _props = new MaterialPropertyBlock[kGroups]; readonly Buffers[] _looks = new Buffers[kOf * StoneSet.Details]; readonly Plane[] _view = new Plane[6]; GraphicsBuffer _stones, _none; StoneSet.Stone[] _all = new StoneSet.Stone[8192]; Thread _work; volatile string _wrong; int _n; bool _began;
    public string Wrong => _wrong; public int Stones { get; private set; } public int Triangles { get; private set; }
    static class Id { public static readonly int Corners = Shader.PropertyToID("_Corners"), Tris = Shader.PropertyToID("_Tris"), Rocks = Shader.PropertyToID("_Rocks"), First = Shader.PropertyToID("_First"), Tri0 = Shader.PropertyToID("_Tri0"), Each = Shader.PropertyToID("_TriEach"), Kind = Shader.PropertyToID("_Kind"); }

    public WorldMasonry(Shader stone, Texture relief)
    {
        _mat = new Material(stone) { name = "Laid stones", hideFlags = HideFlags.HideAndDontSave }; _mat.EnableKeyword("_LAID"); if (relief != null) _mat.SetTexture("_Relief", relief); _mat.SetFloat("_ReliefOn", relief != null ? 1f : 0f); for (int g = 0; g < kGroups; g++) { _add[g] = new List<StoneSet.Stone[]>(); _props[g] = new MaterialPropertyBlock(); }
        // far off first: the rest follows while you are on your way
        _work = new Thread(() => { try { for (int d = 0; d < StoneSet.Details; d++) for (int k = 0; k < kOf; k++) StoneSet.Get((StoneSet.Of)k).At(d); } catch (Exception e) { _wrong = "stones: " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "Stones", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
    }
    // Which detail a stone gets this far off, m; how directly its outer side looks away from you before it is left out: the wall hides it
    const float kFine = 6f, kPlain = 24f, kBehind = 0.45f; readonly List<StoneSet.Stone>[] _own = new List<StoneSet.Stone>[kGroups];
    static float Byte(uint v) => (sbyte)(byte)v * (1f / 127f);
    public static int Level(in StoneSet.Stone s, Vector3 you, out bool hidden)
    {
        float x = s.at.x - you.x, y = s.at.y - you.y, z = s.at.z - you.z, d = Mathf.Sqrt(x * x + y * y + z * z); hidden = d > 1.5f && x * Byte(s.lean) + y * Byte(s.lean >> 8) + z * Byte(s.lean >> 16) < -kBehind * d; return d < kFine ? 2 : d < kPlain ? 1 : 0;
    }
    // away: metres from you, to the nearest of them
    public void Add(Camera cam, Pile p, float away, bool shadow)
    {
        if (p == null || p.kinds.Count == 0) return; if (!_began) { _began = true; GeometryUtility.CalculateFrustumPlanes(cam, _view); } if (away > 30f && !GeometryUtility.TestPlanesAABB(_view, p.box)) return;      // what is just behind you still throws its shadow
        var you = cam.transform.position; foreach (var (of, s) in p.kinds)
        {
            if (_n + s.Length > Most) return; int a = Best(of, 0); if (a < 0) continue; int side = shadow ? 1 : 0; if (away > kPlain) { _add[a * 2 + side].Add(s); _n += s.Length; continue; }
            int b = Best(of, 1), c = Best(of, 2); for (int i = 0; i < s.Length; i++) { int l = Level(s[i], you, out bool hidden); if (hidden) continue; var o = _own[(l == 2 ? c : l == 1 ? b : a) * 2 + side] ??= new List<StoneSet.Stone>(1024); o.Add(s[i]); _n++; }
        }
    }
    // The finest there is by now, up to this
    int Best(StoneSet.Of of, int d) { for (; d >= 0; d--) if (_looks[(int)of * StoneSet.Details + d] != null || Ready(of, d)) return (int)of * StoneSet.Details + d; return -1; }
    bool Ready(StoneSet.Of of, int d)
    {
        if (_wrong != null || !Made(of, d)) return false; var l = StoneSet.Get(of).At(d); var b = new Buffers { each = l.each, mean = l.mean, corners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.corners.Length, 16), tris = d == 0 ? new GraphicsBuffer(GraphicsBuffer.Target.Index, l.each, 4) : new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.tris.Length, 4) }; b.corners.SetData(l.corners); if (d == 0) b.tris.SetData(l.tris, 0, 0, l.each); else b.tris.SetData(l.tris);      // the simplest are balls of 12 points, all with the same triangles
        _looks[(int)of * StoneSet.Details + d] = b; return true;
    }
    static bool Made(StoneSet.Of of, int d) { var s = StoneSet.Known(of); return s != null && s.Has(d); }

    public void Draw(Camera cam)
    {
        _began = false; _none ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4); Stones = _n; Triangles = 0; if (_n == 0) return; if (_all.Length < _n) _all = new StoneSet.Stone[Mathf.Min(Most, 2 * _n)]; if (_stones == null || _stones.count < _n) { _stones?.Dispose(); _stones = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _all.Length, 32); }
        int at = 0; for (int g = 0; g < kGroups; g++) { foreach (var s in _add[g]) { Array.Copy(s, 0, _all, at, s.Length); at += s.Length; } if (_own[g] != null) { _own[g].CopyTo(_all, at); at += _own[g].Count; } } _stones.SetData(_all, 0, 0, at); int first = 0; var box = new Bounds(cam.transform.position, Vector3.one * 2f * (WorldVillages.Reach + 200f));
        for (int g = 0; g < kGroups; g++)
        {
            int n = 0; foreach (var s in _add[g]) n += s.Length; _add[g].Clear(); if (_own[g] != null) { n += _own[g].Count; _own[g].Clear(); } if (n == 0) continue; var l = _looks[g / 2]; var p = _props[g]; p.SetBuffer(Id.Corners, l.corners); bool plain = g / 2 % StoneSet.Details == 0; p.SetBuffer(Id.Tris, plain ? _none : l.tris); p.SetBuffer(Id.Rocks, _stones); p.SetInteger(Id.First, first); p.SetInteger(Id.Tri0, plain ? 12 : 0); p.SetInteger(Id.Each, plain ? 0 : l.each); p.SetInteger(Id.Kind, (int)(g / 2 / StoneSet.Details == 0 ? StoneForm.Fieldstone : StoneForm.Slab)); first += n; Triangles += (int)(n * l.mean / 3f);
            var with = new RenderParams(_mat) { matProps = p, worldBounds = box, receiveShadows = true, shadowCastingMode = (g & 1) == 1 ? ShadowCastingMode.On : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes }; if (plain) Graphics.RenderPrimitivesIndexed(with, MeshTopology.Triangles, l.tris, l.each, 0, n); else Graphics.RenderPrimitives(with, MeshTopology.Triangles, l.each, n);
        }
        _n = 0;
    }
    public void Dispose() { foreach (var l in _looks) { l?.corners.Dispose(); l?.tris.Dispose(); } _stones?.Dispose(); _none?.Dispose(); UnityEngine.Object.Destroy(_mat); }
}
