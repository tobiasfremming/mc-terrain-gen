using System;
using UnityEngine;

// Seating a wide, ground-touching shrub (the bramble: canes that root at their tips up to ~1.5 m from the crown) on
// uneven ground. A variant is built once in object space with its ground at y = 0, and ShrubSystem shares it between
// instances, so the tips cannot be probed per instance at build time. Instead the instance is placed on the
// least-squares plane of the ground under its footprint: origin on the plane above the crown, object up = the plane
// normal. On a planar slope every buried tip then meets the ground exactly as on flat ground; on a curved one the
// error is the ground's departure from that plane at the tip (tipBuryDepth absorbs a few centimetres; residual()).
// With tipClearance > 0 (ground-aware tips) the variant is instead built for its instance's ground (ObjectGround ->
// ShrubBuild.Build's groundAt: tips end tipClearance above it) and the wind step clamps against a 4 x 4 Grid of it.
// Managed maths only (no Quaternion natives), so EditMode tests and offline harnesses can run it.
public static class ShrubGround
{
    // Samples: the centre plus `perRing` points on each of two rings (radius / 2, radius). Symmetric rings make the
    // normal equations of y = a + b x + c z diagonal, so the fit is three sums.
    public static void FitPlane(Func<float, float, float> ground, float cx, float cz, float radius, int perRing,
                                out float y0, out Vector3 normal)
    {
        perRing = Math.Max(3, perRing);
        float sy = ground(cx, cz), sxy = 0f, szy = 0f, sxx = 0f, szz = 0f;
        int n = 1;
        for (int ring = 1; ring <= 2; ring++)
        {
            float r = radius * ring * 0.5f;
            for (int k = 0; k < perRing; k++)
            {
                float a = (k + 0.5f * ring) * (2f * Mathf.PI / perRing);
                float dx = r * Mathf.Cos(a), dz = r * Mathf.Sin(a);
                float h = ground(cx + dx, cz + dz);
                sy += h; sxy += dx * h; szy += dz * h; sxx += dx * dx; szz += dz * dz;
                n++;
            }
        }
        // the ring offsets sum to zero (and so do their cross terms), so the slopes and the mean decouple; the mean of
        // the samples is the plane's height above the centre
        float b = sxx > 1e-9f ? sxy / sxx : 0f, c = szz > 1e-9f ? szy / szz : 0f;
        y0 = sy / n;
        normal = new Vector3(-b, 1f, -c).normalized;
    }

    // The smallest rotation taking +Y to the (unit) normal.
    public static Quaternion TiltTo(Vector3 normal)
    {
        Vector3 nrm = normal.sqrMagnitude > 1e-12f ? normal.normalized : Vector3.up;
        float d = Mathf.Clamp(nrm.y, -1f, 1f);
        if (d > 0.999999f) return new Quaternion(0f, 0f, 0f, 1f);
        Vector3 axis = new Vector3(nrm.z, 0f, -nrm.x).normalized;   // = cross(up, nrm), normalised
        float half = 0.5f * Mathf.Acos(d), s = Mathf.Sin(half);
        return new Quaternion(axis.x * s, axis.y * s, axis.z * s, Mathf.Cos(half));
    }

    // Rotate v by a unit quaternion (Quaternion * Vector3 without the native call).
    public static Vector3 Rotate(Quaternion q, Vector3 v)
    {
        var u = new Vector3(q.x, q.y, q.z);
        Vector3 t = 2f * Vector3.Cross(u, v);
        return v + q.w * t + Vector3.Cross(u, t);
    }

    // Where a rooted cane enters the ground at rest: walk up from its buried tip segment to the segment that crosses the
    // object's y = 0 (the cut segment may already start below it). seg / t on that segment.
    public static void EntryPoint(ShrubData d, int tip, out int seg, out float t)
    {
        seg = tip;
        while (d.Segments[seg].Pivot.y < 0f && d.Segments[seg].parent >= 0 && d.Segments[d.Segments[seg].parent].level == 0)
            seg = d.Segments[seg].parent;
        Vector3 a = d.Segments[seg].Pivot, b = d.Segments[seg].End;
        t = a.y > b.y ? Mathf.Clamp01(a.y / (a.y - b.y)) : 1f;
    }

    // ---- ground-aware tips (tipClearance > 0; bramble plan 2026-12-22 Task 2) ------------------------------------------
    // The ground in an instance's OBJECT space: object (x, z) -> the object y at which the point lies on the world ground
    // (worldGround(x, z) = height). Newton steps along the object's up axis (the tilt is a gentle slope, so a handful
    // converge to float precision; fixed count, deterministic). Feeds ShrubBuild.Build's groundAt and Grid.Build.
    public static Func<float, float, float> ObjectGround(Func<float, float, float> worldGround, Vector3 pos, Quaternion rot, float scale)
    {
        if (worldGround == null) return null;
        float sc = Mathf.Max(1e-6f, scale);
        Vector3 upW = Rotate(rot, Vector3.up);
        float dy = Mathf.Max(0.2f, upW.y) * sc;   // d(world y)/d(object y); tilts past ~78 degrees are not a shrub's ground
        return (x, z) =>
        {
            float y = 0f;
            for (int k = 0; k < 6; k++)
            {
                Vector3 w = pos + Rotate(rot, new Vector3(x, y, z) * sc);
                y -= (w.y - worldGround(w.x, w.z)) / dy;
            }
            return y;
        };
    }

    // The ground the wind step clamps against (ShrubCommon.hlsl ShrubGroundGrid / ShrubGroundAt mirror): 4 x 4 object-
    // space heights over the variant's footprint, interpolated by the tensor-product cubic through all 16 nodes (Lagrange;
    // exact for any cubic, so a smooth hill is matched to millimetres where bilinear cells of ~1.2 m miss by centimetres;
    // outside the rect u, v clamp to its edge). Uploaded as 5 float4: rect (x0, z0, 1 / dx, 1 / dz), then a row of 4
    // heights per z. One per instance (ShrubSystem _InstanceGround) or per ShrubRenderer (_ShrubGround uniforms).
    public sealed class Grid
    {
        public const int N = 4, Float4s = 5;
        public Vector4 rect;
        public readonly Vector4[] rows = new Vector4[N];

        public static Grid Flat()
        {
            var g = new Grid();
            g.rect = new Vector4(-1f, -1f, 1f, 1f);
            return g;
        }

        // groundObj null: the object's y = 0 plane. Footprint: the object-space xz box [min, max] (grow it by the wind's
        // reach: outside it the edge heights hold).
        public static Grid Build(Func<float, float, float> groundObj, Vector2 min, Vector2 max)
        {
            var g = new Grid();
            float dx = Mathf.Max(1e-3f, (max.x - min.x) / (N - 1)), dz = Mathf.Max(1e-3f, (max.y - min.y) / (N - 1));
            g.rect = new Vector4(min.x, min.y, 1f / dx, 1f / dz);
            for (int j = 0; j < N; j++)
            {
                var r = new Vector4();
                for (int i = 0; i < N; i++) r[i] = groundObj != null ? groundObj(min.x + i * dx, min.y + j * dz) : 0f;
                g.rows[j] = r;
            }
            return g;
        }

        // = ShrubGroundAt: the tensor-product cubic (Lagrange) through the 16 nodes, u, v clamped to the rect.
        public float At(float x, float z)
        {
            float u = Mathf.Clamp((x - rect.x) * rect.z, 0f, N - 1), v = Mathf.Clamp((z - rect.y) * rect.w, 0f, N - 1);
            Vector4 wu = Weights(u), wv = Weights(v);
            return wv.x * Vector4.Dot(rows[0], wu) + wv.y * Vector4.Dot(rows[1], wu) + wv.z * Vector4.Dot(rows[2], wu) + wv.w * Vector4.Dot(rows[3], wu);
        }

        // Lagrange basis of the nodes 0, 1, 2, 3 at u (sums to 1; exact for cubics).
        public static Vector4 Weights(float u)
        {
            float a = u, b = u - 1f, c = u - 2f, d = u - 3f;
            return new Vector4(-b * c * d / 6f, a * c * d * 0.5f, -a * b * d * 0.5f, a * b * c / 6f);
        }

        public void CopyTo(Vector4[] dst, int at)
        {
            dst[at] = rect;
            for (int j = 0; j < N; j++) dst[at + 1 + j] = rows[j];
        }
    }

    // The variant's footprint for Grid.Build: the xz box of its segments and volumes, grown by margin (the wind's lateral
    // reach at the tips; 0.5 m).
    public static void Footprint(ShrubData d, float margin, out Vector2 min, out Vector2 max)
    {
        var lo = new Vector2(float.MaxValue, float.MaxValue);
        var hi = new Vector2(float.MinValue, float.MinValue);
        void Add(Vector3 p) { lo = Vector2.Min(lo, new Vector2(p.x, p.z)); hi = Vector2.Max(hi, new Vector2(p.x, p.z)); }
        if (d?.Segments != null) foreach (var sg in d.Segments) { Add(sg.Pivot); Add(sg.End); }
        if (d?.Volumes != null) foreach (var v in d.Volumes) { Add(v.Centre + Vector3.one * v.centreRadius.w); Add(v.Centre - Vector3.one * v.centreRadius.w); }
        if (lo.x > hi.x) { lo = Vector2.zero; hi = Vector2.zero; }
        min = lo - Vector2.one * margin; max = hi + Vector2.one * margin;
    }

    // The instance's wind-clamp ground: the world ground seen from its transform, gridded over the variant's footprint.
    public static Grid InstanceGrid(ShrubData d, Func<float, float, float> worldGround, Vector3 pos, Quaternion rot, float scale)
    {
        Footprint(d, 0.5f, out Vector2 min, out Vector2 max);
        return Grid.Build(ObjectGround(worldGround, pos, rot, scale), min, max);
    }

    // How far each grounded tip end (its centreline) is above the real ground, world vertical, metres: lowest and highest.
    public static void TipGaps(ShrubData d, Func<float, float, float> worldGround, Vector3 pos, Quaternion rot, float scale,
                               out float lowest, out float highest)
    {
        lowest = float.MaxValue; highest = float.MinValue;
        if (d?.GroundedTips == null || d.GroundedTips.Length == 0) { lowest = highest = 0f; return; }
        foreach (int gi in d.GroundedTips)
        {
            Vector3 w = pos + Rotate(rot, d.Segments[gi].End * scale);
            float gap = w.y - worldGround(w.x, w.z);
            lowest = Mathf.Min(lowest, gap); highest = Mathf.Max(highest, gap);
        }
    }

    // Height of each grounded cane's ground entry (its rest y = 0 point) above (+) or below (-) the real ground, for an
    // instance at (pos, rot, scale). Largest magnitude, metres.
    public static float WorstEntryError(ShrubData d, Func<float, float, float> ground, Vector3 pos, Quaternion rot, float scale)
    {
        float worst = 0f;
        if (d?.GroundedTips == null) return 0f;
        foreach (int gi in d.GroundedTips)
        {
            EntryPoint(d, gi, out int seg, out float t);
            Vector3 w = pos + Rotate(rot, d.Segments[seg].PointAt(t) * scale);
            float e = w.y - ground(w.x, w.z);
            if (Mathf.Abs(e) > Mathf.Abs(worst)) worst = e;
        }
        return worst;
    }
}
