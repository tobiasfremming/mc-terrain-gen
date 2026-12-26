using System;
using System.Collections.Generic;
using UnityEngine;

// Panes and pots go to pieces in the frame they are hit, so the pieces are cut beforehand, on a thread: one kind of pot or pane in a dozen ways, each for a blow at another place.
// The one that fits best is turned round to the blow and its lines are moved the last centimetres, so that the cracks start exactly where it was struck.
public sealed class BreakCut
{
    public BreakPlate of; public Vector2 hit; public int many; public BreakLook[] look; public BreakHull[] hull; public Vector3 start;     // hit: on the flat sheet; many: how many sherds were asked for; start: hit, on the pot
}
public sealed class BreakCuts
{
    public volatile BreakCut[] ready = Array.Empty<BreakCut>(); public readonly bool round; public readonly List<(Vector2 at, int many)> want = new List<(Vector2, int)>(); public readonly BreakPlate one;
    static readonly Dictionary<string, BreakCuts> s_all = new Dictionary<string, BreakCuts>(); public static readonly Queue<BreakCuts> New = new Queue<BreakCuts>();      // New: nobody has cut them yet; lock it

    public static BreakCuts For(BreakPlate p, string key) { lock (New) { if (!s_all.TryGetValue(key, out var c)) { s_all[key] = c = new BreakCuts(p); New.Enqueue(c); } return c; } }
    // One that nobody else shares.
    public static BreakCuts Own(BreakPlate p) => new BreakCuts(p);
    public static void Forget() { lock (New) { s_all.Clear(); New.Clear(); } }
    BreakCuts(BreakPlate p)
    {
        one = p; round = p.Potted; if (round) { int n = Mathf.Clamp(Mathf.CeilToInt(2f * p.half.y / 0.03f), 3, 14); foreach (int many in new[] { 34, 14 }) { int k = many > 20 ? n : (n + 1) / 2, step = k % 5 == 0 ? 3 : 5; for (int i = 0; i < k; i++) want.Add((new Vector2(0f, p.half.y * (2f * (i * step % k) + 1f - k) / k), many)); } }
        else foreach (int many in p.Glass ? new[] { 34 } : new[] { 34, 14 }) foreach (float y in new[] { 0.63f, 0.88f }) foreach (float x in new[] { 0.37f, 0.63f, 0.12f, 0.88f }) want.Add((new Vector2((2f * x - 1f) * p.half.x, (2f * y - 1f) * p.half.y), many));       // the lower half is the same, turned upside down
    }
    public void Add(BreakCut c) { lock (this) { var a = new BreakCut[ready.Length + 1]; ready.CopyTo(a, 0); a[a.Length - 1] = c; ready = a; } }
    // flip: half a turn round the middle of the sheet.
    public BreakCut Best(Vector2 hit, int many, Vector2 half, out bool flip)
    {
        flip = false; BreakCut best = null; float least = float.MaxValue; foreach (var c in ready) for (int f = 0; f < (round ? 1 : 2); f++) { Vector2 h = f == 0 ? c.hit : -c.hit; float d = round ? Mathf.Abs(h.y - hit.y) / 0.03f : new Vector2((h.x - hit.x) / half.x, (h.y - hit.y) / half.y).magnitude / 0.36f; if (d > 1.05f && round || d > 1.6f) continue; d += 0.08f * Mathf.Abs(c.many - many); if (d < least) { least = d; best = c; flip = f == 1; } } return best;
    }
}

public sealed partial class BreakPlate
{
    public bool Potted => _profile != null; public bool Glass => _profile == null && stuff.tough < 15f; 
    public BreakCuts cuts; BreakCut _of; Vector2 _hit; Quaternion _spin; Vector3 _shift; float _reach; bool _whole;      // of a piece: what it was cut from, where the blow truly was, how the pattern is turned; near the blow (_reach) it is moved by _shift

    // Whole ones ask for their patterns as soon as they are made.
    public void Want()
    {
        if (!whole || cuts != null) return; var k = new System.Text.StringBuilder().Append(half.x).Append('|').Append(half.y).Append('|').Append(half.z).Append('|').Append(Glass).Append('|').Append(_rough); if (_profile != null) foreach (var p in _profile) k.Append('|').Append(p.x).Append(',').Append(p.y);
        cuts = BreakCuts.For(this, k.ToString());
    }
    // On the thread: one pattern, all its shapes. shrink: what is done to every flying piece's collider.
    public BreakCut Pattern(Vector2 hit, int many, Action<BreakHull> shrink)
    {
        var c = new BreakCut { hit = hit, many = many }; var b = Sherds(hit, many); b.at = Vector3.zero; b.turn = new Quaternion(0f, 0f, 0f, 1f); for (int i = 0; i < b.count; i++) b.mid[i] = BreakMath.Back(turn) * (b.mid[i] - at); c.of = b; c.start = b.Map(new Vector3(hit.x, hit.y, 0f)); c.look = new BreakLook[b.count]; c.hull = new BreakHull[b.count]; var own = new bool[b.count]; var l = new List<BreakHull>();
        for (int i = 0; i < b.count; i++) { if (b.vol[i] < 1e-8f) continue; own[i] = true; b.Look(own, null, null, false, c.look[i] = new BreakLook()); l.Clear(); b.Hulls(own, 1, l); own[i] = false; if (l.Count > 0) { shrink?.Invoke(l[0]); l[0].tight = true; c.hull[i] = l[0]; } } return c;
    }
    // The pieces after a blow at this place of the flat sheet, out of a pattern. Null: there is none that fits yet.
    BreakPlate Ready(Vector2 hit, int many)
    {
        if (cuts == null) return null; hit = new Vector2(Potted ? hit.x : Mathf.Clamp(hit.x, 0.004f - half.x, half.x - 0.004f), Mathf.Clamp(hit.y, 0.004f - half.y, half.y - 0.004f)); var c = cuts.Best(hit, many, half, out bool flip); if (c == null) return null; var b = (BreakPlate)c.of.MemberwiseClone(); b._of = c; b._spin = Potted ? BreakMath.Turn(360f * hit.x / _round) : flip ? new Quaternion(0f, 0f, 1f, 0f) : new Quaternion(0f, 0f, 0f, 1f); b._hit = flip ? -hit : Potted ? new Vector2(0f, hit.y) : hit;
        if (Potted) { b._shift = Map(new Vector3(0f, hit.y, 0f)) - c.start; b._reach = Mathf.Max(5f * b._shift.magnitude, 0.03f); }
        b.at = at; b.turn = turn * b._spin; b.name = name; b.stuff = stuff; b.material = material; b.durable = durable; b.seed = seed; b.seen = seen; b.laid = laid; b.cuts = null; b.mid = new Vector3[b.count]; b.vol = new float[b.count]; b.mass = new float[b.count]; float all = 0f, was = 0f;
        for (int i = 0; i < b.count; i++) { Vector3 m = c.of.mid[i]; b.mid[i] = b.at + b.turn * b.Moved(m); b.vol[i] = c.of.vol[i]; if (!Potted) { b.Stretch(m, out float x, out float y); b.vol[i] *= x * y; } all += b.vol[i]; } for (int i = 0; i < count; i++) was += mass[i]; for (int i = 0; i < b.count; i++) b.mass[i] = was * b.vol[i] / Mathf.Max(all, 1e-12f); return b;
    }
    // How a flat sheet is stretched on this side of the blow.
    void Stretch(Vector3 p, out float x, out float y) { Vector2 h = _of.hit; x = p.x < h.x ? (_hit.x + half.x) / (h.x + half.x) : (half.x - _hit.x) / (half.x - h.x); y = p.y < h.y ? (_hit.y + half.y) / (h.y + half.y) : (half.y - _hit.y) / (half.y - h.y); }
    Vector3 Moved(Vector3 p)
    {
        if (Potted) { float f = 1f - (p - _of.start).magnitude / _reach; return f > 0f ? p + _shift * (f * f * (3f - 2f * f)) : p; }
        Stretch(p, out float x, out float y); Vector2 h = _of.hit; return new Vector3(_hit.x + (p.x - h.x) * x, _hit.y + (p.y - h.y) * y, p.z);
    }
    static int Only(bool[] own) => Array.IndexOf(own, true);
    void LookReady(bool[] own, BreakLook to)
    {
        int c = Only(own); if (c < 0 || _of.look[c] == null) return; var l = _of.look[c]; int n = l.at.Count; bool sheet = !Potted; if (to.at.Capacity < n) { to.at.Capacity = to.dir.Capacity = to.rest.Capacity = to.paint.Capacity = n; }
        for (int i = 0; i < n; i++) { Vector3 q = Moved(l.at[i]), d = l.dir[i], r = _spin * q; if (sheet && (d.x != 0f || d.y != 0f)) { Stretch(l.at[i], out float x, out float y); d = new Vector3(d.x / x, d.y / y, d.z).normalized; } to.at.Add(q); to.dir.Add(d); to.rest.Add(new Vector4(r.x, r.y, r.z, l.rest[i].w)); }
        to.paint.AddRange(l.paint); to.tri.AddRange(l.tri);
    }
    void HullsReady(bool[] own, List<BreakHull> to)
    {
        int c = Only(own); if (c < 0 || _of.hull[c] == null) return; var h = _of.hull[c]; if (Potted && h.made != null) { bool near = false; foreach (var p in h.at) near |= (p - _of.start).sqrMagnitude < _reach * _reach; if (!near || _shift.sqrMagnitude < 1e-6f) { to.Add(h); return; } }
        var o = new BreakHull { tight = true }; foreach (var p in h.at) o.at.Add(Moved(p)); o.tri.AddRange(h.tri); to.Add(o);
    }
}
