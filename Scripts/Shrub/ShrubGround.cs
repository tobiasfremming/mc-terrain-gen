using System;
using UnityEngine;

// Seating a wide, ground-touching shrub (the bramble: canes that root at their tips up to ~1.5 m from the crown) on
// uneven ground. A variant is built once in object space with its ground at y = 0, and ShrubSystem shares it between
// instances, so the tips cannot be probed per instance at build time. Instead the instance is placed on the
// least-squares plane of the ground under its footprint: origin on the plane above the crown, object up = the plane
// normal. On a planar slope every buried tip then meets the ground exactly as on flat ground; on a curved one the
// error is the ground's departure from that plane at the tip (tipBuryDepth absorbs a few centimetres; residual()).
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
