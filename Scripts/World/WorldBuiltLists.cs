using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Which pieces of wood and straw WorldBuilt draws how: those you see together, one draw for a kind at a level of detail; those that throw a shadow a house for itself, so that a cascade or a lamp can leave out the houses it does not reach. Nothing is sorted or sent again while you stand still. Plain maths, but for Begin
public sealed class WorldBuiltLists
{
    const int kLooks = BuiltSet.Kinds * BuiltSet.Details;
    // Logs and boards nearer than this throw their shadow by the middle detail, m, further off by the simplest: no difference to be seen
    const float kShade = 12.5f;
    public struct Drawn { public int look, first, n; public bool shade; public Bounds box; }
    struct Run { public BuiltSet.Piece[] of; public int n, look, made; public bool shade; public Bounds box; }
    // A house's pieces sorted for where you stood
    internal sealed class Parted { public Vector3 from; public int have = -1, made; public readonly BuiltSet.Piece[][] of = new BuiltSet.Piece[2 * kLooks][]; public readonly int[] n = new int[2 * kLooks]; }

    public BuiltSet.Piece[] all = new BuiltSet.Piece[8192]; public int count, seen, sorted; public readonly List<Drawn> draws = new List<Drawn>();       // seen: the first of all, those you see; sorted: houses sorted anew this frame
    // Of each kind: the finest detail there is by now, -1 none. How far off you see shadows, m, and how high the sun stands: height over distance
    public readonly int[] finest = { -1, -1, -1, -1 }; public readonly Plane[] view = new Plane[6]; public float shadeSeen = 1e9f, sun = 0.01f;
    List<Run> _now = new List<Run>(), _was = new List<Run>(); int _n, _made; readonly int[] _at = new int[kLooks], _of = new int[kLooks]; Light _sun; int _sought = -1000;

    public void Begin(Camera cam)
    {
        sorted = 0; GeometryUtility.CalculateFrustumPlanes(cam, view); sun = 0.01f; if (Sun() is Light l) { var d = -l.transform.forward; sun = d.y / Mathf.Max(1e-3f, Mathf.Sqrt(d.x * d.x + d.z * d.z)); } shadeSeen = GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset a ? a.shadowDistance : QualitySettings.shadowDistance;
    }
    // The light with the shadows, as WorldMasonry looks for it. None found: any house may throw one to where you see it
    Light Sun()
    {
        var s = RenderSettings.sun; if (s != null && s.isActiveAndEnabled) return s; if (_sun != null && _sun.isActiveAndEnabled) return _sun; if (Time.frameCount - _sought < 120) return null; _sought = Time.frameCount; _sun = null; foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional && l.isActiveAndEnabled && l.shadows != LightShadows.None && (_sun == null || l.intensity > _sun.intensity)) _sun = l; return _sun;
    }
    static bool Sees(Plane[] view, Bounds b) { Vector3 c = b.center, e = b.extents; foreach (var p in view) { var m = p.normal; if (m.x * c.x + m.y * c.y + m.z * c.z + p.distance < -(Mathf.Abs(m.x) * e.x + Mathf.Abs(m.y) * e.y + Mathf.Abs(m.z) * e.z)) return false; } return true; }
    bool Shades(Bounds b, Vector3 you, float away) { float under = Mathf.Min(you.y, b.min.y) - 10f; return away < shadeSeen + (b.max.y - under) / Mathf.Max(sun, 0.01f); }

    // away: metres from you, to the nearest of them
    public void Add(WorldBuilt.Pile p, Vector3 you, float away, bool shadow)
    {
        int all = p.Count; if (all == 0) return; bool see = Sees(view, p.box); if (away > 30f && !see) return; shadow = shadow && Shades(p.box, you, away); if (!see && !shadow || _n + all > WorldBuilt.Most) return; _n += all;
        if (away > WorldBuilt.kPlain + 2f) { p.parted = null; for (int k = 0; k < BuiltSet.Kinds; k++) if (p.kinds[k].Length > 0 && finest[k] >= 0) { if (see) Put(p.kinds[k], p.kinds[k].Length, k * BuiltSet.Details, 0, false, p.box); if (shadow) Put(p.kinds[k], p.kinds[k].Length, k * BuiltSet.Details, 0, true, p.box); } return; }
        var q = p.parted ??= new Parted(); int have = 0; foreach (int f in finest) have = 4 * have + f + 1; float keep = 0.1f + 0.01f * away; if (q.have != have || (q.from - you).sqrMagnitude > keep * keep) { q.have = have; q.from = you; Part(p, q); q.made = ++_made; sorted++; }
        for (int l = 0; l < kLooks; l++) { if (see && q.n[l] > 0) Put(q.of[l], q.n[l], l, q.made, false, p.box); if (shadow && q.n[kLooks + l] > 0) Put(q.of[kLooks + l], q.n[kLooks + l], l, q.made, true, p.box); }
    }
    void Put(BuiltSet.Piece[] s, int n, int look, int made, bool shade, Bounds box) => _now.Add(new Run { of = s, n = n, look = look, made = made, shade = shade, box = box });
    void Part(WorldBuilt.Pile p, Parted q)
    {
        Array.Clear(q.n, 0, q.n.Length); for (int k = 0; k < BuiltSet.Kinds; k++)
        {
            var s = p.kinds[k]; if (finest[k] < 0) continue; float near = k == (int)BuiltSet.Of.Straw ? WorldBuilt.kStraw : 1f; for (int i = 0; i < s.Length; i++)
            {
                int l = Mathf.Min(finest[k], WorldBuilt.Level(s[i], q.from, near)); Into(q, k * BuiltSet.Details + l, s[i]); Into(q, kLooks + k * BuiltSet.Details + Shade(k, l, (s[i].at - q.from).magnitude), s[i]);
            }
        }
    }
    // The detail of a piece's shadow. l: that of the piece. Straw throws the shadow of what you see: with simpler bundles the light of a fire changed on every eleventh pixel close by
    public static int Shade(int kind, int l, float d) => kind == (int)BuiltSet.Of.Straw ? l : kind == (int)BuiltSet.Of.Brick || d < kShade ? Mathf.Min(l, 1) : 0;
    static void Into(Parted q, int g, in BuiltSet.Piece s) { var o = q.of[g]; int n = q.n[g]++; if (o == null) q.of[g] = o = new BuiltSet.Piece[256]; else if (o.Length == n) { Array.Resize(ref o, 2 * n); q.of[g] = o; } o[n] = s; }

    // All that was added: those you see look by look, then the shadows. False: the very same as last time
    public bool Done()
    {
        bool same = _now.Count == _was.Count; for (int i = 0; i < _now.Count && same; i++) { var a = _now[i]; var b = _was[i]; same = a.of == b.of && a.n == b.n && a.look == b.look && a.made == b.made && a.shade == b.shade; } if (!same)
        {
            draws.Clear(); Array.Clear(_of, 0, kLooks); int at = 0; foreach (var r in _now) { at += r.n; if (!r.shade) _of[r.look] += r.n; } count = at; if (all.Length < at) all = new BuiltSet.Piece[at + at / 2];
            at = 0; for (int l = 0; l < kLooks; l++) { _at[l] = at; if (_of[l] > 0) draws.Add(new Drawn { look = l, first = at, n = _of[l] }); at += _of[l]; } seen = at;
            foreach (var r in _now) if (r.shade) { draws.Add(new Drawn { look = r.look, first = at, n = r.n, shade = true, box = r.box }); Array.Copy(r.of, 0, all, at, r.n); at += r.n; } else { Array.Copy(r.of, 0, all, _at[r.look], r.n); _at[r.look] += r.n; }
        }
        (_now, _was) = (_was, _now); _now.Clear(); _n = 0; return !same;
    }
}
