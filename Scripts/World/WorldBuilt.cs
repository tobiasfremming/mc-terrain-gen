using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// Draws all pieces of wood, straw and clay of a frame, as WorldMasonry draws the laid stones: at most one draw for a kind of piece at a level of detail. Whoever has pieces adds them (Add), then Draw
public sealed class WorldBuilt : IDisposable
{
    // Pieces that stand together: a house
    public sealed class Pile
    {
        public readonly BuiltSet.Piece[][] kinds = new BuiltSet.Piece[BuiltSet.Kinds][]; public Bounds box; internal WorldBuiltLists.Parted parted; public int Count { get { int n = 0; foreach (var k in kinds) n += k.Length; return n; } }
        public Pile(BuiltWork w) { for (int k = 0; k < kinds.Length; k++) kinds[k] = w.pieces[k].ToArray(); box = w.box; }
    }
    public const int Most = 262144; const int kGroups = BuiltSet.Kinds * BuiltSet.Details * 2; internal const float kFine = 6.5f, kPlain = 26f, kStraw = 0.55f, kReach = 3000f; sealed class Buffers { public GraphicsBuffer corners, tris; public int each, count; }
    // To turn off and on while you look. On: the shadows a house for itself and in simpler shapes, houses out of the view not drawn, nothing sorted or sent while you stand still (WorldBuiltLists). Off: as before 27 December 2026
    public static bool Lists = true; readonly WorldBuiltLists _lists = new WorldBuiltLists(); readonly List<MaterialPropertyBlock> _blocks = new List<MaterialPropertyBlock>(); public int Draws { get; private set; } public int Shades { get; private set; } public int Sent { get; private set; } bool _by;
    readonly Material _mat; readonly List<BuiltSet.Piece[]>[] _add = new List<BuiltSet.Piece[]>[kGroups]; readonly List<BuiltSet.Piece>[] _own = new List<BuiltSet.Piece>[kGroups]; readonly MaterialPropertyBlock[] _props = new MaterialPropertyBlock[kGroups]; readonly Buffers[] _looks = new Buffers[BuiltSet.Kinds * BuiltSet.Details]; readonly Plane[] _view = new Plane[6]; GraphicsBuffer _pieces; BuiltSet.Piece[] _all = new BuiltSet.Piece[8192]; Thread _work; volatile string _wrong; int _n; bool _began;
    public string Wrong => _wrong; public int Pieces { get; private set; } public int Triangles { get; private set; }
    static class Id { public static readonly int Corners = Shader.PropertyToID("_Corners"), Pieces = Shader.PropertyToID("_Pieces"), First = Shader.PropertyToID("_First"), Each = Shader.PropertyToID("_Each"), Kind = Shader.PropertyToID("_Kind"); }

    public WorldBuilt(Shader built)
    {
        _mat = new Material(built) { name = "Built pieces", hideFlags = HideFlags.HideAndDontSave }; for (int g = 0; g < kGroups; g++) { _add[g] = new List<BuiltSet.Piece[]>(); _own[g] = new List<BuiltSet.Piece>(); _props[g] = new MaterialPropertyBlock(); }
        // far off first: the rest follows while you are on your way
        _work = new Thread(() => { try { for (int d = 0; d < BuiltSet.Details; d++) for (int k = 0; k < BuiltSet.Kinds; k++) BuiltSet.At((BuiltSet.Of)k, d); } catch (Exception e) { _wrong = "built: " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "Built pieces", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
    }
    // Which detail a piece gets this far off; long ones count from their nearer end
    // near: straw has by far the most triangles and shows it least
    public static int Level(in BuiltSet.Piece s, Vector3 you, float near = 1f) { float x = s.at.x - you.x, y = s.at.y - you.y, z = s.at.z - you.z, d = Mathf.Sqrt(x * x + y * y + z * z) - 0.0008f * (s.size & 4095u); return d < near * kFine ? 2 : d < near * kPlain ? 1 : 0; }
    // away: metres from you, to the nearest of them
    public void Add(Camera cam, Pile p, float away, bool shadow)
    {
        if (p == null) return; if (!_began && Lists) Begin(cam); if (_by) { _lists.Add(p, cam.transform.position, away, shadow); return; } if (!_began) { _began = true; GeometryUtility.CalculateFrustumPlanes(cam, _view); } if (away > 30f && !GeometryUtility.TestPlanesAABB(_view, p.box)) return;      // what is just behind you still throws its shadow
        var you = cam.transform.position; int side = shadow ? 1 : 0; for (int k = 0; k < p.kinds.Length; k++)
        {
            var s = p.kinds[k]; if (s.Length == 0) continue; if (_n + s.Length > Most) return; int a = Best(k, 0); if (a < 0) continue; _n += s.Length; if (away > kPlain + 2f) { _add[a * 2 + side].Add(s); continue; }
            int b = Best(k, 1), c = Best(k, 2); for (int i = 0; i < s.Length; i++) { int l = Level(s[i], you, k == (int)BuiltSet.Of.Straw ? kStraw : 1f); _own[(l == 2 ? c : l == 1 ? b : a) * 2 + side].Add(s[i]); }
        }
    }
    // The finest there is by now, up to this
    int Best(int kind, int d) { for (; d >= 0; d--) if (_looks[kind * BuiltSet.Details + d] != null || Ready(kind, d)) return kind * BuiltSet.Details + d; return -1; }
    bool Ready(int kind, int d)
    {
        if (_wrong != null || !BuiltSet.Has((BuiltSet.Of)kind, d)) return false; var l = BuiltSet.At((BuiltSet.Of)kind, d); var b = new Buffers { each = l.each, count = l.tris.Length, corners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, l.corners.Length, 16), tris = new GraphicsBuffer(GraphicsBuffer.Target.Index, l.tris.Length, 4) }; b.corners.SetData(l.corners); b.tris.SetData(l.tris);
        _looks[kind * BuiltSet.Details + d] = b; return true;
    }

    void Begin(Camera cam) { _began = _by = true; _lists.Begin(cam); for (int k = 0; k < BuiltSet.Kinds; k++) while (_lists.finest[k] < BuiltSet.Details - 1 && Ready(k, _lists.finest[k] + 1)) _lists.finest[k]++; }
    void DrawLists(Camera cam)
    {
        _began = _by = false; bool other = _lists.Done(); int count = _lists.count; Pieces = _lists.seen; Triangles = Draws = Shades = Sent = 0; if (count == 0) return;
        if (_pieces == null || _pieces.count < count) { _pieces?.Dispose(); _pieces = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lists.all.Length, 32); other = true; } if (other || !_mine) { _pieces.SetData(_lists.all, 0, 0, count); Sent = 32 * count; _mine = true; }
        var round = new Bounds(cam.transform.position, Vector3.one * 2f * kReach); foreach (var d in _lists.draws)
        {
            if (Draws == _blocks.Count) _blocks.Add(new MaterialPropertyBlock()); var l = _looks[d.look]; var p = _blocks[Draws++]; p.SetBuffer(Id.Corners, l.corners); p.SetBuffer(Id.Pieces, _pieces); p.SetInteger(Id.First, d.first); p.SetInteger(Id.Each, l.each); p.SetInteger(Id.Kind, d.look / BuiltSet.Details); if (d.shade) Shades++; else Triangles += d.n * (l.count / 3);
            Graphics.RenderPrimitivesIndexed(new RenderParams(_mat) { matProps = p, worldBounds = d.shade ? d.box : round, receiveShadows = true, shadowCastingMode = d.shade ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes }, MeshTopology.Triangles, l.tris, l.count, 0, d.n);
        }
    }
    bool _mine;      // what is on the card is from the lists

    public void Draw(Camera cam)
    {
        if (!_began && Lists) Begin(cam); if (_by) { DrawLists(cam); return; } _mine = false; _began = false; Pieces = _n; Triangles = 0; if (_n == 0) return; if (_all.Length < _n) _all = new BuiltSet.Piece[Mathf.Min(Most, 2 * _n)]; if (_pieces == null || _pieces.count < _n) { _pieces?.Dispose(); _pieces = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _all.Length, 32); }
        int at = 0; for (int g = 0; g < kGroups; g++) { foreach (var s in _add[g]) { Array.Copy(s, 0, _all, at, s.Length); at += s.Length; } _own[g].CopyTo(_all, at); at += _own[g].Count; } _pieces.SetData(_all, 0, 0, at); int first = 0; var box = new Bounds(cam.transform.position, Vector3.one * 2f * kReach);
        for (int g = 0; g < kGroups; g++)
        {
            int n = _own[g].Count; foreach (var s in _add[g]) n += s.Length; _add[g].Clear(); _own[g].Clear(); if (n == 0) continue; var l = _looks[g / 2]; var p = _props[g]; p.SetBuffer(Id.Corners, l.corners); p.SetBuffer(Id.Pieces, _pieces); p.SetInteger(Id.First, first); p.SetInteger(Id.Each, l.each); p.SetInteger(Id.Kind, g / 2 / BuiltSet.Details); first += n; Triangles += n * (l.count / 3);
            Graphics.RenderPrimitivesIndexed(new RenderParams(_mat) { matProps = p, worldBounds = box, receiveShadows = true, shadowCastingMode = (g & 1) == 1 ? ShadowCastingMode.On : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes }, MeshTopology.Triangles, l.tris, l.count, 0, n);
        }
        _n = 0;
    }
    public void Dispose() { foreach (var l in _looks) { l?.corners.Dispose(); l?.tris.Dispose(); } _pieces?.Dispose(); UnityEngine.Object.Destroy(_mat); }
}
