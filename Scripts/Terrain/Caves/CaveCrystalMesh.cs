using System.Collections.Generic;
using UnityEngine;

// Crystal cave Task 3 (docs/superpowers/specs/2026-12-19-crystal-cave-design.md): one quartz crystal as an irregular
// hexagonal prism with a six-faced pyramid tip, baked per crystal into a site's lists (one mesh and one draw per
// site, as CaveDripstones.Bake). Flat shading: every face has its own vertices.
//
// Geometry (CaveCrystalPlacer's contract): the hexagon frame is HexFrame (corner i of the regular hexagon at
// twist + i * 60 deg, circumradius `radius`). Face i (between corners i and i+1) lies at angle twist + (i + 0.5) * 60
// with apothem a_i = 0.866 r * (1 - 0.15 u_i), u_i hashed from `faces`: the jitter only NARROWS, so the crystal never
// leaves the `radius` bound the placer's keep-outs were proven against (a corner is the intersection of two
// neighbouring face lines; with a1, a2 <= 0.866 r it lies within r of the axis). Rings: Base (buried), then
// Apex - axis * TipHeight, then Apex.
//
// Vertex data (CaveCrystal.shader): uv.x thickness through the crystal (2 x mean apothem; 0 at the apex), uv.y
// along-axis fraction from `surface` (buried clamped to 0) to Apex (1), color.rgb = milk (grey), color.a = a per-crystal
// random for the glint phase.
internal static class CaveCrystalMesh
{
    internal const string ShaderName = "MarchingCubes/Cave Crystal";
    internal const int kVertsPerCrystal = 42, kTrisPerCrystal = 18;   // 6 side quads (flat), 6 tip triangles (flat), no base cap
    internal const float kApothemJitter = 0.15f;                       // faces only narrow, by up to 15 %

    internal sealed class Buffers
    {
        public readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
        public readonly List<Color> c = new List<Color>();
        public readonly List<Vector2> uv = new List<Vector2>();
        public readonly List<int> t = new List<int>();
        public void Clear() { v.Clear(); n.Clear(); c.Clear(); uv.Clear(); t.Clear(); }
    }

    static uint Mix(uint h)
    {
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return h;
    }
    static float U(uint seed, uint k) => (Mix(seed * 0x9E3779B1u + k * 0x85EBCA6Bu + 0x165667B1u) >> 8) * (1f / 16777216f);

    // The six face apothems (m) of a crystal: 0.866 r narrowed by up to 15 %.
    internal static void Apothems(in CaveCrystal c, float[] six)
    {
        for (int i = 0; i < 6; i++) six[i] = 0.8660254f * c.radius * (1f - kApothemJitter * U(c.faces, (uint)i));
    }

    // The corner between face i-1 and face i, in the (b1, b2) plane: the intersection of two lines n.p = a.
    internal static Vector2 Corner(float[] a, int i)
    {
        const float step = Mathf.PI / 3f;
        int p = (i + 5) % 6;
        float t0 = (p + 0.5f) * step, t1 = (i + 0.5f) * step;
        float n0x = Mathf.Cos(t0), n0y = Mathf.Sin(t0), n1x = Mathf.Cos(t1), n1y = Mathf.Sin(t1);
        float det = n0x * n1y - n0y * n1x;   // sin 60 deg
        return new Vector2((a[p] * n1y - a[i] * n0y) / det, (n0x * a[i] - n1x * a[p]) / det);
    }

    // per thread (the worker bakes, and so does the main thread's re-bake after a dig): no allocation per crystal
    [System.ThreadStatic] static float[] _ap;
    [System.ThreadStatic] static Vector3[] _lo, _hi;

    // Worker-safe: lists only. Positions are relative to `origin` (the site's).
    internal static void Append(in CaveCrystal c, Vector3 origin, Buffers b)
    {
        float[] ap = _ap ?? (_ap = new float[6]);
        Apothems(c, ap);
        CaveCrystalPlacer.HexFrame(c, out Vector3 b1, out Vector3 b2);
        float mean = 0f;
        for (int i = 0; i < 6; i++) mean += ap[i];
        float thick = 2f * mean / 6f;
        float rnd = U(c.faces, 77u);
        var col = new Color(c.milk, c.milk, c.milk, rnd);

        Vector3 bas = c.Base - origin, apex = c.Apex - origin, top = apex - c.axis * c.TipHeight;
        float len = Mathf.Max(c.length, 1e-4f);
        float vBase = 0f;   // buried vertices clamp to 0
        float vTop = Mathf.Clamp01((c.length - c.TipHeight) / len);

        Vector3[] lo = _lo ?? (_lo = new Vector3[6]);
        Vector3[] hi = _hi ?? (_hi = new Vector3[6]);
        for (int i = 0; i < 6; i++)
        {
            Vector2 q = Corner(ap, i);
            Vector3 off = b1 * q.x + b2 * q.y;
            lo[i] = bas + off;
            hi[i] = top + off;
        }

        // side quads: corners i and i+1; tip triangles: top corners to the apex
        for (int i = 0; i < 6; i++)
        {
            int j = (i + 1) % 6;
            Vector3 mid = 0.5f * (lo[i] + lo[j]) + 0.5f * (hi[i] + hi[j]);
            mid *= 0.5f;
            Vector3 onAxis = bas + c.axis * Vector3.Dot(mid - bas, c.axis);
            Vector3 outward = mid - onAxis;
            Quad(b, lo[i], lo[j], hi[j], hi[i], outward, thick, thick, vBase, vTop, col);
            Tri(b, hi[i], hi[j], apex, outward, thick, thick, 0f, vTop, vTop, 1f, col);
        }
    }

    static void Quad(Buffers b, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 outward, float tLo, float tHi,
                     float vLo, float vHi, Color col)
    {
        int s = b.v.Count;
        Vector3 nrm = Vector3.Cross(p1 - p0, p3 - p0);
        bool flip = Vector3.Dot(nrm, outward) < 0f;
        if (flip) nrm = -nrm;
        nrm.Normalize();
        b.v.Add(p0); b.v.Add(p1); b.v.Add(p2); b.v.Add(p3);
        for (int k = 0; k < 4; k++) { b.n.Add(nrm); b.c.Add(col); }
        b.uv.Add(new Vector2(tLo, vLo)); b.uv.Add(new Vector2(tLo, vLo)); b.uv.Add(new Vector2(tHi, vHi)); b.uv.Add(new Vector2(tHi, vHi));
        // Unity front faces are clockwise: the winding normal cross(b - a, c - a) is the outward normal
        if (!flip) { b.t.Add(s); b.t.Add(s + 1); b.t.Add(s + 3); b.t.Add(s + 1); b.t.Add(s + 2); b.t.Add(s + 3); }
        else { b.t.Add(s); b.t.Add(s + 3); b.t.Add(s + 1); b.t.Add(s + 1); b.t.Add(s + 3); b.t.Add(s + 2); }
    }

    static void Tri(Buffers b, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 outward, float t0, float t1, float t2,
                    float v0, float v1, float v2, Color col)
    {
        int s = b.v.Count;
        Vector3 nrm = Vector3.Cross(p1 - p0, p2 - p0);
        bool flip = Vector3.Dot(nrm, outward) < 0f;
        if (flip) nrm = -nrm;
        nrm.Normalize();
        b.v.Add(p0); b.v.Add(p1); b.v.Add(p2);
        for (int k = 0; k < 3; k++) { b.n.Add(nrm); b.c.Add(col); }
        b.uv.Add(new Vector2(t0, v0)); b.uv.Add(new Vector2(t1, v1)); b.uv.Add(new Vector2(t2, v2));
        if (!flip) { b.t.Add(s); b.t.Add(s + 1); b.t.Add(s + 2); }
        else { b.t.Add(s); b.t.Add(s + 2); b.t.Add(s + 1); }
    }

    internal static Mesh ToMesh(Buffers b, string name)
    {
        var m = new Mesh { name = name, hideFlags = HideFlags.DontSave };
        if (b.v.Count > 65535) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.SetVertices(b.v);
        m.SetNormals(b.n);
        m.SetColors(b.c);
        m.SetUVs(0, b.uv);
        m.SetTriangles(b.t, 0);
        m.RecalculateBounds();
        return m;
    }
}
