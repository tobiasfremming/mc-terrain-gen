using System;
using System.Collections.Generic;
using UnityEngine;

// Procedural rock meshes, pure C# over math types. Pipeline: lumpy ellipsoid -> plane cuts (flat fracture
// faces) -> chips on the convex edges -> strata -> Laplacian rounding -> value-noise -> flat base -> fit.
// Every step moves vertices but never changes the triangle list, so the mesh stays closed; cuts and the
// base are rejected (the plane moves outward, finally the cut is skipped) if they would fold a triangle.
// Output: unit size (fits a sphere of radius 1 about the bbox centre), pivot at the base centre, +Y up.
// Vertex colour: R cavity (0 deep), G edge wear (1 sharp convex edge), B top-facing,
// A height above the base, normalised (0 at the lowest vertex, 1 at the highest; Rock.shader's ground blend).
// Deterministic per (style, seed); the cuts, chips and strata are the same at every LOD.
public static class RockMeshBuilder
{
    const float MinTwiceArea = 2e-8f;

    public static Mesh BuildMesh(RockStyle style, uint seed, int lod) => BuildMesh(style, seed, lod, RockSizeClass.Boulder);

    // Subdivision level (triangles = 8 * 4^level) of a class's LOD: 2048 / 512 / 128 triangles for every class.
    // Below level 2 the cuts and chips of PlanFeatures start to be rejected as folding triangles, so the realised
    // shape would differ from LOD 0; the floor is 2 for every class. The per-class parameter keeps the ladder
    // (and the LOD-stability test of it) per class should a class ever need its own.
    public static int LodSubdivisions(RockSizeClass c, int lod)
    {
        return 4 - Mathf.Clamp(lod, 0, 2);
    }

    public static Mesh BuildMesh(RockStyle style, uint seed, int lod, RockSizeClass sizeClass)
    {
        int sub = LodSubdivisions(sizeClass, lod);
        var v = new List<Vector3>(); var n = new List<Vector3>(); var c = new List<Color>(); var t = new List<int>();
        Build(style, seed, sub, v, n, c, t);
        var m = new Mesh { name = "Rock_" + (((object)style != null) ? style.name : "") + "_" + seed + "_LOD" + lod };
        m.SetVertices(v); m.SetNormals(n); m.SetColors(c); m.SetTriangles(t, 0);
        m.RecalculateBounds();
        return m;
    }

    // The inward step of each strata band (fraction of the radius); empty when the style has no strata.
    public static float[] StrataInsets(RockStyle style, uint seed)
    {
        if ((object)style == null || style.strataSteps <= 0 || style.strataInset <= 0f) return new float[0];
        uint h = Seed(seed ^ 0x51A7A001u);
        int max = Mathf.Max(style.strataSteps, style.strataStepsMax);
        int n = style.strataSteps + (int)(Hash(ref h) * (max - style.strataSteps + 1));
        n = Mathf.Min(n, max);
        var r = new float[n];
        for (int i = 0; i < n; i++) r[i] = style.strataInset * (0.35f + 0.65f * Hash(ref h));
        return r;
    }

    // Everything the shape is cut by, from (style, seed) alone: no vertex set is consulted, so every LOD
    // gets identical planes and bands. Planes are n.p = d in the pre-fit space of the lumpy ellipsoid.
    public struct Features
    {
        public Vector3[] cutN; public float[] cutD;
        public Vector3[] chipN; public float[] chipD;
        public float[] strataInsets;   // inward step of each band, bottom to top
        public float strataYMin, strataYMax; // the bands divide this analytic height range
        // the ellipsoid itself
        public float ry, rz, stretch, flat; public Vector3 axis, lumpOffset;
    }

    public static Features PlanFeatures(RockStyle style, uint seed)
    {
        var f = new Features();
        uint h = Seed(seed);
        f.ry = Mathf.Lerp(0.6f, 0.9f, Hash(ref h)); f.rz = Mathf.Lerp(0.7f, 1f, Hash(ref h));
        f.lumpOffset = new Vector3(Hash(ref h), Hash(ref h), Hash(ref h)) * 100f;
        float ang = Hash(ref h) * Mathf.PI;
        f.axis = style.elongationAxisHashed ? new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) : Vector3.right;
        f.stretch = Mathf.Max(1f, style.elongation) - 1f;
        f.flat = 1f - style.upFlatten;

        int cuts = style.cutsMin + (int)(Hash(ref h) * (Mathf.Max(style.cutsMax, style.cutsMin) - style.cutsMin + 1));
        f.cutN = new Vector3[cuts]; f.cutD = new float[cuts];
        for (int i = 0; i < cuts; i++)
        {
            Vector3 n = style.orthogonalCuts ? OrthoDir(ref h, style.orthoJitterDeg) : RandomDir(ref h);
            f.cutN[i] = n;
            f.cutD[i] = Mathf.Lerp(0.55f, 0.85f, Hash(ref h)) * Support(f, n);
        }

        // chips: across the edge two cut planes make (the bisector of their normals)
        int chips = style.chipsMin + (int)(Hash(ref h) * (Mathf.Max(style.chipsMax, style.chipsMin) - style.chipsMin + 1));
        f.chipN = new Vector3[chips]; f.chipD = new float[chips];
        for (int i = 0; i < chips; i++)
        {
            Vector3 b = Vector3.zero; float edgeT = float.MaxValue;
            if (cuts >= 2)
            {
                for (int tries = 0; tries < 8; tries++)
                {
                    int ia = (int)(Hash(ref h) * cuts) % cuts, ib = (int)(Hash(ref h) * cuts) % cuts;
                    if (ia == ib) continue;
                    Vector3 s2 = f.cutN[ia] + f.cutN[ib];
                    if (Vector3.Dot(f.cutN[ia], f.cutN[ib]) < 0.2f || s2.sqrMagnitude < 1e-6f) continue;
                    b = s2.normalized;
                    edgeT = Mathf.Min(f.cutD[ia] / Vector3.Dot(f.cutN[ia], b), f.cutD[ib] / Vector3.Dot(f.cutN[ib], b));
                    break;
                }
            }
            if (b == Vector3.zero) b = RandomDir(ref h);
            float k = Mathf.Lerp(0.85f, 0.95f, Hash(ref h));
            f.chipN[i] = b; f.chipD[i] = k * Mathf.Min(edgeT, Support(f, b));
        }

        f.strataInsets = StrataInsets(style, seed);
        float top = Support(f, Vector3.up);
        f.strataYMin = -top; f.strataYMax = top;
        return f;
    }

    // Support of the (lump-free) ellipsoid in direction n: |M^T n| for the linear map M of the shape.
    static float Support(Features f, Vector3 n)
    {
        Vector3 mx = Shape(f, new Vector3(1, 0, 0)), my = Shape(f, new Vector3(0, 1, 0)), mz = Shape(f, new Vector3(0, 0, 1));
        return new Vector3(Vector3.Dot(n, mx), Vector3.Dot(n, my), Vector3.Dot(n, mz)).magnitude;
    }

    static Vector3 Shape(Features f, Vector3 d)
    {
        Vector3 q = new Vector3(d.x, d.y * f.ry, d.z * f.rz);
        q += f.stretch * Vector3.Dot(q, f.axis) * f.axis;
        q.y *= f.flat;
        return q;
    }

    public static void Build(RockStyle style, uint seed, int subdivisions,
        List<Vector3> verts, List<Vector3> normals, List<Color> colors, List<int> tris)
    {
        BuildCore(style, seed, subdivisions, true, verts, normals, colors, tris);
    }

    // As Build but without the final fit to unit size (the pre-fit space the Features planes live in).
    public static void BuildUnfitted(RockStyle style, uint seed, int subdivisions,
        List<Vector3> verts, List<Vector3> normals, List<Color> colors, List<int> tris)
    {
        BuildCore(style, seed, subdivisions, false, verts, normals, colors, tris);
    }

    static void BuildCore(RockStyle style, uint seed, int subdivisions, bool fit,
        List<Vector3> verts, List<Vector3> normals, List<Color> colors, List<int> tris)
    {
        verts.Clear(); normals.Clear(); colors.Clear(); tris.Clear();
        uint h = Seed(seed ^ 0x6E01E5EDu);
        Features feat = PlanFeatures(style, seed);

        // 1. sphere -> lumpy ellipsoid, elongated, flattened
        Topo topo = GetTopo(Mathf.Clamp(subdivisions, 0, 6));
        Vector3[] pos = topo.verts;
        int[] tri = topo.tris;
        int nv = pos.Length;
        var p = new Vector3[nv];
        for (int i = 0; i < nv; i++)
        {
            Vector3 d = pos[i];
            float lump = 1f + 0.10f * (Noise(d * 1.4f + feat.lumpOffset) - 0.5f) * 2f;
            p[i] = Shape(feat, d * lump);
        }
        var scratch = new Vector3[nv];
        var moved = new bool[nv];

        // 2/3. plane cuts, then chips (planes fixed by PlanFeatures; Cut only nudges one that would fold)
        for (int i = 0; i < feat.cutN.Length; i++) Cut(p, tri, scratch, moved, feat.cutN[i], feat.cutD[i], 0.05f * feat.cutD[i]);
        for (int i = 0; i < feat.chipN.Length; i++) Cut(p, tri, scratch, moved, feat.chipN[i], feat.chipD[i], 0.02f * feat.chipD[i]);

        // 4. strata: bands of the analytic height range, inset toward the axis
        float[] insets = feat.strataInsets;
        if (insets.Length > 0)
        {
            float height = Mathf.Max(1e-5f, feat.strataYMax - feat.strataYMin);
            for (int i = 0; i < nv; i++)
            {
                int band = Mathf.Clamp((int)((p[i].y - feat.strataYMin) / height * insets.Length), 0, insets.Length - 1);
                float k = 1f - insets[band];
                p[i].x *= k; p[i].z *= k;
            }
        }

        // 5. rounding
        int[] nStart = topo.nStart, nList = topo.nList;
        for (int pass = 0; pass < style.roundingPasses; pass++)
        {
            for (int i = 0; i < nv; i++) scratch[i] = p[i] + 0.5f * (Average(p, nStart, nList, i) - p[i]);
            Array.Copy(scratch, p, nv);
        }

        // 6. noise along the normal
        if (style.noiseAmp != 0f)
        {
            var nrm = new Vector3[nv];
            NormalsFast(p, tri, nrm);
            Vector3 noff = new Vector3(Hash(ref h), Hash(ref h), Hash(ref h)) * 100f;
            for (int i = 0; i < nv; i++)
                scratch[i] = p[i] + nrm[i] * (style.noiseAmp * (Noise(p[i] * style.noiseFreq + noff) - 0.5f) * 2f);
            Array.Copy(scratch, p, nv);
        }

        // 7. flat base
        if (style.baseFlatten > 0f)
        {
            Bounds(p, out Vector3 lo, out Vector3 hi);
            float height = hi.y - lo.y;
            Cut(p, tri, scratch, moved, Vector3.down, -(lo.y + style.baseFlatten * height), 0.02f * height);
        }

        // fit: sphere of radius 1 about the bbox centre, pivot at the base centre
        if (fit)
        {
            Bounds(p, out Vector3 lo, out Vector3 hi);
            Vector3 c = 0.5f * (lo + hi);
            float maxD = 1e-6f;
            for (int i = 0; i < nv; i++) maxD = Mathf.Max(maxD, (p[i] - c).magnitude);
            float s = 1f / maxD;
            for (int i = 0; i < nv; i++) p[i] = new Vector3((p[i].x - c.x) * s, (p[i].y - lo.y) * s, (p[i].z - c.z) * s);
        }

        // 8/9. normals and masks
        var nr = new Vector3[nv];
        Normals(p, tri, nr);
        var wear = new float[nv];
        EdgeAnalysis(topo, p, wear, null);
        Bounds(p, out Vector3 yLo, out Vector3 yHi);
        float yInv = 1f / Mathf.Max(1e-6f, yHi.y - yLo.y);
        for (int i = 0; i < nv; i++)
        {
            Vector3 avg = Average(p, nStart, nList, i);
            float edgeLen = 0f;
            for (int k = nStart[i]; k < nStart[i + 1]; k++) edgeLen += (p[nList[k]] - p[i]).magnitude;
            edgeLen = Mathf.Max(1e-5f, edgeLen / Mathf.Max(1, nStart[i + 1] - nStart[i]));
            float concave = Vector3.Dot(avg - p[i], nr[i]) / edgeLen;
            verts.Add(p[i]); normals.Add(nr[i]);
            colors.Add(new Color(Mathf.Clamp01(1f - concave * 4f), Mathf.Clamp01(wear[i]), Mathf.Clamp01(nr[i].y), Mathf.Clamp01((p[i].y - yLo.y) * yInv)));
        }
        tris.AddRange(tri);
    }

    // ---- cuts -------------------------------------------------------------------------------------

    // Project every vertex beyond n.p = d onto the plane. If that folds or collapses a triangle, move the
    // plane outward by `step` and retry; after 6 tries the cut is skipped.
    static void Cut(Vector3[] p, int[] tri, Vector3[] scratch, bool[] moved, Vector3 n, float d, float step)
    {
        for (int attempt = 0; attempt < 6; attempt++, d += step)
        {
            bool any = false;
            for (int i = 0; i < p.Length; i++)
            {
                float over = Vector3.Dot(n, p[i]) - d;
                if (over > 0f) { scratch[i] = p[i] - over * n; moved[i] = true; any = true; } else { scratch[i] = p[i]; moved[i] = false; }
            }
            if (!any) return;
            bool ok = true;
            for (int t = 0; t < tri.Length && ok; t += 3)
            {
                int a = tri[t], b = tri[t + 1], c = tri[t + 2];
                if (!(moved[a] || moved[b] || moved[c])) continue;
                Vector3 before = Vector3.Cross(p[b] - p[a], p[c] - p[a]);
                Vector3 after = Vector3.Cross(scratch[b] - scratch[a], scratch[c] - scratch[a]);
                if (after.sqrMagnitude < MinTwiceArea * MinTwiceArea || Vector3.Dot(before, after) <= 0f) ok = false;
            }
            if (ok) { Array.Copy(scratch, p, p.Length); return; }
        }
    }

    static void Bounds(Vector3[] p, out Vector3 lo, out Vector3 hi)
    {
        lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); hi = -lo;
        for (int i = 0; i < p.Length; i++) { lo = Vector3.Min(lo, p[i]); hi = Vector3.Max(hi, p[i]); }
    }

    static Vector3 RandomDir(ref uint h)
    {
        float z = Hash(ref h) * 2f - 1f, a = Hash(ref h) * Mathf.PI * 2f, r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
        return new Vector3(r * Mathf.Cos(a), z, r * Mathf.Sin(a));
    }

    static Vector3 OrthoDir(ref uint h, float jitterDeg)
    {
        int k = (int)(Hash(ref h) * 6f) % 6;
        Vector3 axis = k switch { 0 => Vector3.right, 1 => Vector3.left, 2 => Vector3.up, 3 => Vector3.down, 4 => Vector3.forward, _ => Vector3.back };
        Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) > 0.5f ? Vector3.right : Vector3.up).normalized, w = Vector3.Cross(axis, u);
        float a = Hash(ref h) * Mathf.PI * 2f, m = Mathf.Tan(jitterDeg * Mathf.Deg2Rad) * Mathf.Sqrt(Hash(ref h));
        return (axis + (u * Mathf.Cos(a) + w * Mathf.Sin(a)) * m).normalized;
    }

    // ---- mesh helpers ------------------------------------------------------------------------------

    // A subdivided octahedron on the unit sphere; faces wind so Cross(b - a, c - a) points outward.
    static void Octasphere(int levels, List<Vector3> v, List<int> t)
    {
        v.AddRange(new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back });
        t.AddRange(new[] { 0, 4, 3, 0, 3, 5, 0, 5, 2, 0, 2, 4, 1, 3, 4, 1, 5, 3, 1, 2, 5, 1, 4, 2 });
        for (int level = 0; level < levels; level++)
        {
            var mid = new Dictionary<long, int>();
            var next = new List<int>(t.Count * 4);
            for (int i = 0; i < t.Count; i += 3)
            {
                int a = t[i], b = t[i + 1], c = t[i + 2];
                int ab = Mid(a, b, v, mid), bc = Mid(b, c, v, mid), ca = Mid(c, a, v, mid);
                next.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }
            t.Clear(); t.AddRange(next);
        }
    }

    static int Mid(int a, int b, List<Vector3> v, Dictionary<long, int> cache)
    {
        long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        if (cache.TryGetValue(key, out int i)) return i;
        v.Add(((v[a] + v[b]) * 0.5f).normalized);
        cache[key] = v.Count - 1;
        return v.Count - 1;
    }

    // Topology that depends only on the subdivision level, built once and shared.
    sealed class Topo
    {
        public Vector3[] verts; public int[] tris; public int[] nStart, nList;
        public int[] edgeA, edgeB, edgeT, edgeOther, edgeOpp; // one entry per undirected edge
    }

    static readonly Topo[] topoCache = new Topo[7];

    static Topo GetTopo(int level)
    {
        lock (topoCache)
        {
            if (topoCache[level] != null) return topoCache[level];
            var v = new List<Vector3>(); var t = new List<int>();
            Octasphere(level, v, t);
            var topo = new Topo { verts = v.ToArray(), tris = t.ToArray() };
            int nv = v.Count;
            var sets = new List<int>[nv];
            for (int i = 0; i < nv; i++) sets[i] = new List<int>(6);
            var ea = new List<int>(); var eb = new List<int>(); var et = new List<int>(); var eo = new List<int>(); var eopp = new List<int>();
            var seen = new Dictionary<long, int>(t.Count * 2);
            for (int tt = 0; tt < t.Count; tt += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = t[tt + e], b = t[tt + (e + 1) % 3];
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (!seen.TryGetValue(key, out int first)) { seen[key] = tt / 3; continue; }
                    sets[a].Add(b); sets[b].Add(a);
                    int opp = -1;
                    for (int k = 0; k < 3; k++) { int w = t[tt + k]; if (w != a && w != b) opp = w; }
                    // `first` owns the edge; `opp` is the vertex of the second face (tt/3) not on it
                    ea.Add(a); eb.Add(b); et.Add(first); eo.Add(tt / 3); eopp.Add(opp);
                }
            topo.nStart = new int[nv + 1];
            var l = new List<int>(nv * 6);
            for (int i = 0; i < nv; i++) { topo.nStart[i] = l.Count; l.AddRange(sets[i]); }
            topo.nStart[nv] = l.Count; topo.nList = l.ToArray();
            topo.edgeA = ea.ToArray(); topo.edgeB = eb.ToArray(); topo.edgeT = et.ToArray(); topo.edgeOther = eo.ToArray(); topo.edgeOpp = eopp.ToArray();
            topoCache[level] = topo;
            return topo;
        }
    }

    static Vector3 Average(Vector3[] p, int[] start, int[] list, int i)
    {
        int n = start[i + 1] - start[i];
        if (n == 0) return p[i];
        Vector3 s = Vector3.zero;
        for (int k = start[i]; k < start[i + 1]; k++) s += p[list[k]];
        return s / n;
    }

    // Cheap normals (area-weighted) for the noise displacement direction.
    static void NormalsFast(Vector3[] p, int[] tri, Vector3[] n)
    {
        Array.Clear(n, 0, n.Length);
        for (int t = 0; t < tri.Length; t += 3)
        {
            int a = tri[t], b = tri[t + 1], c = tri[t + 2];
            Vector3 fn = Vector3.Cross(p[b] - p[a], p[c] - p[a]);
            n[a] += fn; n[b] += fn; n[c] += fn;
        }
        for (int i = 0; i < n.Length; i++) n[i] = n[i].sqrMagnitude > 1e-20f ? n[i].normalized : Vector3.up;
    }

    // Angle-weighted vertex normals (floats inline: this is the hot loop).
    static void Normals(Vector3[] p, int[] tri, Vector3[] n)
    {
        Array.Clear(n, 0, n.Length);
        for (int t = 0; t < tri.Length; t += 3)
        {
            int ia = tri[t], ib = tri[t + 1], ic = tri[t + 2];
            Vector3 a = p[ia], b = p[ib], c = p[ic];
            float abx = b.x - a.x, aby = b.y - a.y, abz = b.z - a.z;
            float acx = c.x - a.x, acy = c.y - a.y, acz = c.z - a.z;
            float bcx = c.x - b.x, bcy = c.y - b.y, bcz = c.z - b.z;
            float fx = aby * acz - abz * acy, fy = abz * acx - abx * acz, fz = abx * acy - aby * acx;
            float fl = fx * fx + fy * fy + fz * fz;
            if (fl < 1e-20f) continue;
            float inv = 1f / Mathf.Sqrt(fl); fx *= inv; fy *= inv; fz *= inv;
            float lab = Mathf.Sqrt(abx * abx + aby * aby + abz * abz), lac = Mathf.Sqrt(acx * acx + acy * acy + acz * acz), lbc = Mathf.Sqrt(bcx * bcx + bcy * bcy + bcz * bcz);
            if (lab < 1e-9f || lac < 1e-9f || lbc < 1e-9f) continue;
            float wa = FastAcos((abx * acx + aby * acy + abz * acz) / (lab * lac));
            float wb = FastAcos(-(abx * bcx + aby * bcy + abz * bcz) / (lab * lbc));
            float wc = Mathf.PI - wa - wb;
            n[ia] += new Vector3(fx * wa, fy * wa, fz * wa);
            n[ib] += new Vector3(fx * wb, fy * wb, fz * wb);
            n[ic] += new Vector3(fx * wc, fy * wc, fz * wc);
        }
        for (int i = 0; i < n.Length; i++) n[i] = n[i].sqrMagnitude > 1e-20f ? n[i].normalized : Vector3.up;
    }

    // acos to ~1e-4 rad (Abramowitz & Stegun 4.4.45); the angle weights and edge tests do not need more.
    static float FastAcos(float x)
    {
        float ax = Mathf.Min(1f, Mathf.Abs(x));
        float r = Mathf.Sqrt(1f - ax) * (1.5707288f + ax * (-0.2121144f + ax * (0.0742610f - 0.0187293f * ax)));
        return x < 0f ? Mathf.PI - r : r;
    }

    // Per-vertex edge wear (max over incident convex edges of the dihedral angle, 0..1) and/or the
    // bisector normals of the convex edges sharper than ~20 degrees.
    static void EdgeAnalysis(Topo topo, Vector3[] p, float[] wear, List<Vector3> sharpNormals)
    {
        int[] tri = topo.tris;
        int nt = tri.Length / 3;
        var fn = new Vector3[nt];
        for (int t = 0; t < nt; t++)
        {
            Vector3 c = Vector3.Cross(p[tri[3 * t + 1]] - p[tri[3 * t]], p[tri[3 * t + 2]] - p[tri[3 * t]]);
            fn[t] = c.sqrMagnitude > 1e-20f ? c.normalized : Vector3.up;
        }
        for (int e = 0; e < topo.edgeA.Length; e++)
        {
            int a = topo.edgeA[e], b = topo.edgeB[e];
            Vector3 n1 = fn[topo.edgeT[e]], n2 = fn[topo.edgeOther[e]];
            // convex: the vertex opposite the edge in the second face lies behind the first face's plane
            if (Vector3.Dot(n1, p[topo.edgeOpp[e]] - p[a]) >= 0f) continue;
            float angle = FastAcos(Vector3.Dot(n1, n2));
            if (wear != null)
            {
                float w = Mathf.Clamp01(angle / 0.8f);
                if (w > wear[a]) wear[a] = w;
                if (w > wear[b]) wear[b] = w;
            }
            if (sharpNormals != null && angle > 0.35f)
            {
                Vector3 bis = n1 + n2;
                if (bis.sqrMagnitude > 1e-8f) sharpNormals.Add(bis.normalized);
            }
        }
    }

    // ---- hashing / noise ---------------------------------------------------------------------------

    static uint Seed(uint s) { return s * 2654435761u + 0x9E3779B9u; }

    static float Hash(ref uint s)
    {
        s ^= s >> 16; s *= 0x7FEB352Du; s ^= s >> 15; s *= 0x846CA68Bu; s ^= s >> 16;
        s += 0x9E3779B9u;
        return (s & 0xFFFFFFu) / 16777216f;
    }

    // smooth value noise in 0..1
    static float Noise(Vector3 p)
    {
        int ix = (int)Mathf.Floor(p.x), iy = (int)Mathf.Floor(p.y), iz = (int)Mathf.Floor(p.z);
        float fx = p.x - ix, fy = p.y - iy, fz = p.z - iz;
        fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy); fz = fz * fz * (3f - 2f * fz);
        float x00 = Lattice(ix, iy, iz), x10 = Lattice(ix, iy + 1, iz), x01 = Lattice(ix, iy, iz + 1), x11 = Lattice(ix, iy + 1, iz + 1);
        x00 += (Lattice(ix + 1, iy, iz) - x00) * fx; x10 += (Lattice(ix + 1, iy + 1, iz) - x10) * fx;
        x01 += (Lattice(ix + 1, iy, iz + 1) - x01) * fx; x11 += (Lattice(ix + 1, iy + 1, iz + 1) - x11) * fx;
        x00 += (x10 - x00) * fy; x01 += (x11 - x01) * fy;
        return x00 + (x01 - x00) * fz;
    }

    static float Lattice(int x, int y, int z)
    {
        uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(z * 83492791);
        return Hash(ref h);
    }
}
