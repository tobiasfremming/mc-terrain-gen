using System;
using System.Collections.Generic;
using UnityEngine;

// What WoodShrubs needs of ShrubSystem (its driven trees hook, Scripts/Shrub/ShrubDriven.cs). ShrubDrivenTrees passes these on to the real one, DrivenShrubsStub only keeps count.
public interface IDrivenShrubs
{
    bool SetDriven(int instance);                                       // pins a slot whose pose is ours; false: none free
    bool ReserveCut(int instance);                                      // a place in the pool of cut trees; false: none free
    void UploadPose(int instance, ShrubSegFrame[] pose, int segments, ShrubVolState[] clusters, int volumes, Bounds world);   // world: round every part this instance shows
    void SetSegRange(int instance, uint[] range, int segments);         // WoodParts.Pack
    void ReleaseDriven(int instance, bool keepCut);                     // back to the wind; keepCut: without its lost limbs
    void ClearCut(int instance);
    int AddPiece(int instance);                                         // AddInstance of the same variant at the same place, for a part that came off; -1: no room
    void RemovePiece(int piece);                                        // RemoveInstance
    GraphicsBuffer Frames(int instance, out int first);                 // the frames it is drawn with now and where its own begin: a stub's torn end sways with them. Null: it has none
    bool Waits(int instance);                                           // driven, but the pose is gone (its pools were built anew): upload it again
}

// The pools without the drawing.
public sealed class DrivenShrubsStub : IDrivenShrubs
{
    public readonly int mostDriven, mostCut; public readonly HashSet<int> driven = new HashSet<int>(), cut = new HashSet<int>(), pieces = new HashSet<int>(); public readonly Dictionary<int, uint[]> ranges = new Dictionary<int, uint[]>(); public readonly Dictionary<int, Bounds> bounds = new Dictionary<int, Bounds>(); public int uploads; int _next = 1000;
    public DrivenShrubsStub(int mostDriven = 16, int mostCut = 64) { this.mostDriven = mostDriven; this.mostCut = mostCut; }
    public bool SetDriven(int i) { if (driven.Contains(i)) return true; if (driven.Count >= mostDriven) return false; driven.Add(i); return true; }
    public bool ReserveCut(int i) { if (cut.Contains(i)) return true; if (cut.Count >= mostCut) return false; cut.Add(i); return true; }
    public void UploadPose(int i, ShrubSegFrame[] pose, int segments, ShrubVolState[] clusters, int volumes, Bounds world) { if (!driven.Contains(i)) throw new InvalidOperationException("pose of a tree that is not driven"); uploads++; lost.Remove(i); bounds[i] = world; }
    public void SetSegRange(int i, uint[] range, int segments) { if (!cut.Contains(i)) throw new InvalidOperationException("range of a tree without a place"); if (!ranges.TryGetValue(i, out var r)) ranges[i] = r = new uint[segments]; Array.Copy(range, r, segments); }
    public void ReleaseDriven(int i, bool keepCut) { driven.Remove(i); if (!keepCut) ClearCut(i); }
    public void ClearCut(int i) { cut.Remove(i); ranges.Remove(i); }
    public int AddPiece(int i) { pieces.Add(_next); return _next++; }
    public void RemovePiece(int i) { pieces.Remove(i); driven.Remove(i); ClearCut(i); }
    public GraphicsBuffer Frames(int i, out int first) { first = 0; return null; }
    public readonly HashSet<int> lost = new HashSet<int>(); public bool Waits(int i) => lost.Contains(i);
}

// Lets a WoodWorld move and cut the trees that ShrubSystem draws. A tree is woken only when a slot is free and broken only when a place for its cut is. What broke off is shown by a second instance of the same build, so the standing tree goes back to the wind without it. One takes all the pieces of a tree, for no two show the same segment, but for a piece that broke off a piece: it goes to a third.
// No room: the oldest piece or broken tree at rest out of sight goes; if there is none, the break waits.
public sealed class WoodShrubs
{
    public readonly WoodWorld world; readonly IDrivenShrubs _shrubs;
    public Func<Bounds, bool> inSight = b => true;      // the owner's view test. Until it is set nothing is ever cleared
    public Action<int, float> setSnow;                  // (instance, kg/m2) ShrubSystem.SetSnow: what lies on a tree while the wind moves it, so that it hangs the same when its rods take over
    public event Action<int, int> Fell;                 // (instance, tree) a fallen tree was cleared away: take its instance out of the ShrubSystem
    public bool tornEnds;                               // somebody draws the torn ends and clears WoodBreak.pending (WoodStage)

    sealed class Piece { public int instance, still; public bool used; public uint order; public Bounds bounds; }
    sealed class View
    {
        public int instance, tree, version = -1, pending, still, wait, twigs; public float snow = -1f; public uint order; public bool driven, cut, fresh, tipped, crowded; public WoodShape shape; public ShrubSegFrame[] poses; public ShrubVolState[] clusters; public Bounds bounds;
        public readonly Piece[] pieces = new Piece[2]; public bool Pieces => pieces[0] != null || pieces[1] != null; public readonly WoodParts parts = new WoodParts(); public int[] house;
    }
    readonly List<View> _views = new List<View>(); readonly Dictionary<int, View> _of = new Dictionary<int, View>(); uint _order; uint[] _range = Array.Empty<uint>();

    public WoodShrubs(WoodWorld world, IDrivenShrubs shrubs) { this.world = world; _shrubs = shrubs; world.evens = true; world.mayWake = MayWake; world.mayBreak = MayBreak; world.OnCleared += Cleared; }

    // An instance of the ShrubSystem that can break. Returns its number for the world's calls.
    public int Add(int instance, WoodShape shape, Vector3 foot, Quaternion turn, float scale, uint seed, WoodCondition condition = default, PlantWind? plant = null, PlantSnow? snow = null)
    {
        int n = WoodTree.Rows(shape); var v = new View { instance = instance, shape = shape, tree = world.Add(shape, foot, turn, scale, seed, condition, plant, snow), poses = new ShrubSegFrame[n], clusters = new ShrubVolState[shape.volumes.Length], house = new int[shape.count + WoodTree.Spare] };
        if (_range.Length < shape.segments.Length) _range = new uint[shape.segments.Length]; _views.Add(v); _of[v.tree] = v; return v.tree;
    }
    public void Remove(int tree) { if (!_of.TryGetValue(tree, out var v)) return; world.Remove(tree); Forget(v); }
    void Forget(View v) { Let(v, false); _of.Remove(v.tree); _views.Remove(v); }
    void Cleared(int tree) { if (!_of.TryGetValue(tree, out var v)) return; Forget(v); Fell?.Invoke(v.instance, tree); }
    public ShrubSegFrame[] Poses(int tree) => _of[tree].poses;

    // The frames that the two sides of a break are drawn with, if the tree sways on its own: null while the pose is ours.
    public GraphicsBuffer Frames(int tree, WoodBreak b, out int over, out int under)
    {
        over = under = 0; if (!_of.TryGetValue(tree, out var v) || v.driven) return null; var t = world.Tree(tree); var buffer = _shrubs.Frames(v.instance, out int own); if (buffer == null) return null;
        int Of(int rod) { if (rod < 0 || t.rods[rod].mass <= 0f) return own; int h = v.house[t.Root(rod)]; if (h < 0) return own; return _shrubs.Frames(v.pieces[h].instance, out int first) == buffer ? first : -1; }
        over = Of(b.rod); under = Of(b.stub); return over < 0 || under < 0 ? null : buffer;
    }

    void Let(View v, bool keepCut)
    {
        if (v.driven) _shrubs.ReleaseDriven(v.instance, keepCut); v.driven = false; if (keepCut) return;
        if (v.cut) _shrubs.ClearCut(v.instance); v.cut = false; v.version = -1; for (int i = 0; i < 2; i++) if (v.pieces[i] != null) { _shrubs.RemovePiece(v.pieces[i].instance); v.pieces[i] = null; }
    }

    bool Drive(int instance) { while (!_shrubs.SetDriven(instance)) if (!MakeRoom(instance, false)) return false; return true; }
    bool Reserve(int instance) { while (!_shrubs.ReserveCut(instance)) if (!MakeRoom(instance, true)) return false; return true; }

    bool MayWake(int tree) { if (!_of.TryGetValue(tree, out var v) || v.driven) return true; if (!Drive(v.instance)) return false; v.driven = v.fresh = true; v.still = 0; return true; }
    bool MayBreak(int tree) { if (!_of.TryGetValue(tree, out var v) ) return true; if (!v.cut && !Reserve(v.instance)) return false; v.cut = true; v.version = -1; v.order = ++_order; return true; }

    // The oldest that lies still where nobody looks. A piece vanishes; a fallen tree goes; one that lost limbs, and they are gone too, is whole again.
    bool MakeRoom(int wants, bool cut)
    {
        if (cut) foreach (var v in _views) if (v.cut && v.instance != wants && world.Tree(v.tree) == null && !v.tipped) { _shrubs.ClearCut(v.instance); v.cut = false; return true; }   // it only missed a few twigs
        View old = null; int piece = -1; uint first = uint.MaxValue;
        foreach (var v in _views)
        {
            for (int i = 0; i < 2; i++) { var p = v.pieces[i]; if (p != null && p.instance != wants && p.still > 2 && p.order < first && !inSight(p.bounds)) { first = p.order; old = v; piece = i; } }
            if (v.instance == wants || v.Pieces || !(cut ? v.cut : v.driven) || v.order >= first) continue; var t = world.Tree(v.tree); if ((t != null ? t.awake == 0 && t.harmed : v.tipped && !world.Tipping(v.tree)) && !inSight(v.bounds)) { first = v.order; old = v; piece = -1; }
        }
        if (old == null) return false;
        if (piece >= 0) { _shrubs.RemovePiece(old.pieces[piece].instance); old.pieces[piece] = null; var o = world.Tree(old.tree); for (int i = 0; i < o.count; i++) if (o.rods[i].free != 0 && o.rods[i].mass > 0f && old.house[i] == piece) { old.house[i] = WoodParts.Standing; world.Vanish(old.tree, i); } return true; }
        var w = world.Tree(old.tree); if (old.tipped || w != null && w.fallen) { int gone = old.tree; Remove(gone); Fell?.Invoke(old.instance, gone); } else { world.Sleep(old.tree); Let(old, false); } return true;
    }

    // Once a frame, after world.Step.
    int _turn;
    public void Step(float dt)
    {
        _turn++; for (int k = _views.Count - 1; k >= 0; k--)
        {
            if (k >= _views.Count) continue; var v = _views[k]; var t = world.Tree(v.tree);
            if (setSnow != null && (k + _turn) % 16 == 0) { float lies = world.SnowOn(v.tree); if (Mathf.Abs(lies - v.snow) > 0.05f || lies == 0f && v.snow > 0f) setSnow(v.instance, v.snow = lies); }
            int twigs = world.Lost(v.tree).Count; bool shed = twigs != v.twigs; v.twigs = twigs; if (shed && !v.cut && _shrubs.ReserveCut(v.instance)) { v.cut = true; v.version = -1; }   // no place: it keeps the few twigs
            if (t == null) { if (world.Tipped(v.tree, out var tip)) Tip(v, tip); else if (v.driven || v.Pieces) { Let(v, v.cut && twigs > 0 && !v.Pieces); shed = v.cut; } if (shed && v.cut) Shed(v); continue; }
            int pending = 0; foreach (var b in t.breaks) if (b.pending) { if (tornEnds) pending++; else b.pending = false; } if (!tornEnds) t.whole = false;
            bool changed = v.version != t.version || v.pending != pending || v.crowded && --v.wait < 0;   // no instance was to be had: again in a while
            if (changed && v.cut) House(v, t); v.version = t.version; v.pending = pending;
            // who moves
            bool own = t.rods[0].free == 0 && t.rods[0].mass > 0f && t.quiet[0] >= 0f && (t.awake > 0 || t.sags) || t.sags && t.rods[0].free == 0 && t.rods[0].mass > 0f, loose = false; for (int i = 0; i < t.count; i++) if (t.rods[i].free != 0 && t.rods[i].mass > 0f && v.house[i] == WoodParts.Standing) { loose = true; if (t.quiet[i] >= 0f) own = true; }
            if (changed && t.sunk > 0f) own = true; if (own && !v.driven && !MayWake(v.tree)) own = false; v.still = own || changed || v.driven && _shrubs.Waits(v.instance) ? 0 : v.still + 1; bool any = v.driven && v.still <= 2;
            foreach (var p in v.pieces) { if (p == null) continue; p.still = changed || _shrubs.Waits(p.instance) ? 0 : p.still + 1; for (int i = 0; i < t.count; i++) if (t.rods[i].free != 0 && t.rods[i].mass > 0f && t.quiet[i] >= 0f && v.pieces[Mathf.Max(0, v.house[i])] == p) p.still = 0; any |= p.still <= 2; }   // two frames more, so that the last motion is nought
            if (any)
            {
                t.FillPose(v.poses, v.clusters, dt, v.fresh); v.fresh = false;
                if (v.driven && v.still <= 2) { v.bounds = Round(v, t, WoodParts.Standing); Upload(v, t, v.instance, WoodParts.Standing, v.bounds); }
                for (int i = 0; i < 2; i++) { var p = v.pieces[i]; if (p == null || p.still > 2) continue; p.bounds = Round(v, t, i); Upload(v, t, p.instance, i, p.bounds); }
            }
            if (v.driven && v.still > 2 && !loose && t.harmed && Whole(v, t)) Let(v, true);
        }
    }
    void Upload(View v, WoodTree t, int instance, int owner, Bounds box)
    {
        bool stubs = v.cut && v.parts.Stubs(owner, t, v.poses); _shrubs.UploadPose(instance, v.poses, v.shape.segments.Length, v.clusters, v.clusters.Length, box); if (stubs) v.parts.Restore(v.poses);
    }

    // Gives what came off to the two spare instances, neighbours across a break to different ones, and tells every instance what it shows.
    void House(View v, WoodTree t)
    {
        foreach (var p in v.pieces) if (p != null) p.used = false; for (int i = 0; i < t.count; i++) v.house[i] = WoodParts.None; v.crowded = false;
        for (int i = 0; i < t.count; i++) if (t.rods[i].free != 0 && t.rods[i].mass > 0f) Side(i, 0);
        for (int i = 0; i < t.count; i++)
        {
            int h = v.house[i]; if (h < 0) { v.house[i] = WoodParts.Standing; continue; }
            if (v.pieces[h] == null) { int id = _shrubs.AddPiece(v.instance); if (id < 0 && MakeRoom(v.instance, true)) id = _shrubs.AddPiece(v.instance); if (id < 0 || !Drive(id) || !Reserve(id)) { if (id >= 0) _shrubs.RemovePiece(id); v.crowded = true; v.house[i] = WoodParts.Standing; continue; } v.pieces[h] = new Piece { instance = id }; }
            if (!v.pieces[h].used) { v.pieces[h].used = true; v.pieces[h].order = ++_order; }
        }
        for (int i = 0; i < 2; i++) if (v.pieces[i] != null && !v.pieces[i].used) { _shrubs.RemovePiece(v.pieces[i].instance); v.pieces[i] = null; }
        if (v.crowded) v.wait = 30; v.parts.Read(t, v.house); int n = v.shape.segments.Length; v.parts.Ranges(WoodParts.Standing, _range); _shrubs.SetSegRange(v.instance, _range, n); for (int i = 0; i < 2; i++) if (v.pieces[i] != null) { v.parts.Ranges(i, _range); _shrubs.SetSegRange(v.pieces[i].instance, _range, n); }

        int Side(int root, int depth)   // breaks never close a ring, so two are enough
        {
            if (v.house[root] >= 0) return v.house[root]; int h = 0; if (depth < 64) foreach (var b in t.breaks) { if (b.rod != root || b.stub < 0 || b.stubGone || t.rods[b.stub].mass <= 0f) continue; int r = t.Root(b.stub); if (t.rods[r].free != 0) h = 1 - Side(r, depth + 1); } return v.house[root] = h;
        }
    }

    // A whole tree without the twigs the wind took.
    float[] _gone = Array.Empty<float>();
    void Shed(View v)
    {
        int n = v.shape.segments.Length; if (_gone.Length < n) _gone = new float[n]; Array.Clear(_gone, 0, n); foreach (int j in world.Lost(v.tree)) v.shape.Drop(j, _gone);
        for (int j = 0; j < n; j++) _range[j] = _gone[j] > 1f ? WoodParts.Hidden : WoodParts.All; _shrubs.SetSegRange(v.instance, _range, n);
    }

    // Nothing hangs from what stands, and it stands straight: the wind may have it back. A crack that hardly opened does not count.
    static bool Whole(View v, WoodTree t)
    {
        if (t.count > t.shape.count || Lifted(t)) return false; foreach (var b in t.breaks) if (!b.done && t.Root(b.rod) == 0 && t.rods[0].free == 0) { int p = t.rods[b.rod].parent; if (b.left < 24 && !b.wound || WoodMath.RotVec(WoodMath.Conj(p >= 0 ? t.state[p].turn : t.turn) * t.state[b.rod].turn).magnitude > 0.12f) return false; } return true;
    }

    static bool Lifted(WoodTree t) => t.sunk > 0f || t.roots.moved && t.roots.most >= WoodRoots.Harm;

    static Bounds Round(View v, WoodTree t, int owner)
    {
        Vector3 lo = t.foot - Vector3.one * (1.5f * t.scale), hi = t.foot + Vector3.one * (1.5f * t.scale); if (owner != WoodParts.Standing) { lo = Vector3.one * 1e9f; hi = -lo; }
        for (int i = 0; i < t.count; i++)
        {
            if (t.rods[i].mass <= 0f) continue; int r = t.Root(i); if ((r == 0 && t.rods[0].free == 0 ? WoodParts.Standing : v.house[r]) != owner) continue;
            float q = Mathf.Max(t.rods[i].pad * 1.4f, t.rods[i].radius) + t.scale; Vector3 a = t.ShownAt(i, 0f), b = t.ShownAt(i, 1f), p = Vector3.one * q; lo = Vector3.Min(lo, Vector3.Min(a, b) - p); hi = Vector3.Max(hi, Vector3.Max(a, b) + p);
        }
        return new Bounds((lo + hi) * 0.5f, hi - lo);
    }

    // A far tree that only tips over: every segment turns as one.
    void Tip(View v, Quaternion tip)
    {
        if (world.Tipping(v.tree)) v.still = 0; if (!v.driven || v.tipped && !world.Tipping(v.tree) && ++v.still > 2 && !_shrubs.Waits(v.instance)) return; if (!v.tipped) { v.tipped = true; v.order = ++_order; } world.Place(v.tree, out var foot, out var turn, out float scale); Quaternion q = WoodMath.Conj(turn) * tip * turn; Vector4 one = new Vector4(q.x, q.y, q.z, q.w); Vector3 down = WoodMath.Conj(turn) * (Vector3.down * (world.Sunk(v.tree) / scale)), lo = Vector3.one * 1e9f, hi = -lo;
        for (int i = 0; i < v.shape.segments.Length; i++) { ref var f = ref v.poses[i]; f.q0Prev = v.fresh ? one : f.q0; f.q1Prev = f.q0Prev; Vector3 p = q * v.shape.segments[i].Pivot + down, w = foot + turn * (p * scale); Vector4 was = f.pivot; f.pivot = p; f.pivotPrev = v.fresh ? f.pivot : was; f.q0 = f.q1 = one; lo = Vector3.Min(lo, w); hi = Vector3.Max(hi, w); }
        for (int i = 0; i < v.clusters.Length; i++) { var c = new ShrubVolState(); Vector3 a = q * v.shape.volumes[i].AttachPoint + down; c.attach = new Vector4(a.x, a.y, a.z, 1f); v.clusters[i] = c; }
        v.fresh = false; v.bounds = new Bounds((lo + hi) * 0.5f, hi - lo + Vector3.one * (4f * scale)); _shrubs.UploadPose(v.instance, v.poses, v.shape.segments.Length, v.clusters, v.clusters.Length, v.bounds);
    }
}
