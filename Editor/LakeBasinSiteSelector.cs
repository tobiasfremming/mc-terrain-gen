using System;
using System.Collections.Generic;
using UnityEngine;

// Deterministic lake basin site selection on a flat world (caves Task 4c, fix
// round 1): samples the UNCARVED ground around a spawn into a height grid and
// places basins of given size classes where the bowl will be closed.
//
// A site is accepted when, over the bowl's footprint (rho <= 1, the yawed
// ellipse exactly as CaveNetwork.MakeBasin builds it):
//   - the ground slope never exceeds maxSlopeDeg, and
//   - drop = rim - lowest ground over the rim band is small enough: margin =
//     depth - drop >= floorNoise + 0.5 m. The rim is the ground at the centre
//     (what the carve uses); the band runs from rho = 1 - w / rmin to
//     1 + w / rmin (3 rings x 48 points), w = rimWobble, the basin warp's
//     reach, because the warp moves the cut rim sideways and the bed noise
//     moves it up and down. Water then stands up to `margin` in the bowl.
// The grid test picks candidates; each one is then re-checked with direct
// column searches of the ground (the centre and the same 3 x 48 band, top
// down, as the carve's FindGround), and only that direct margin decides.
// Sites with a margin >= preferredMargin * depth are taken first, nearest to
// the spawn; else the nearest that passes. Basins (out to their bank's outer
// edge) never overlap each other or the spawn.
//
// Same terrain in, same sites out: fixed scan orders, no randomness. Uses
// UnityEngine only (no UnityEditor), so it can be exercised outside Unity.
public static class LakeBasinSiteSelector
{
    public struct SizeClass
    {
        public string name;
        public Vector2 radii;         // semi-axes (m)
        public float depth, flatFloor, floorNoise;
        public float maxDistance;     // from the spawn (m)
        public int count;
    }

    public struct Site
    {
        public string name;
        public LakeBasinDesc desc;
        public float groundY, maxSlopeDeg, drop, margin, distance;
        public float gridDrop;      // the drop as the height grid saw it (drop/margin are the direct check's)
    }

    // The ground heights on a square grid (NaN where no surface was found).
    public sealed class HeightGrid
    {
        public Vector2 min;
        public float cell;
        public int n;
        public float[] h;
        // For the direct re-check (set by SampleGround) and the closure band.
        public Func<Vector3, float> ground;
        public float lo, hi;
        public float rimWobble;      // the basin warp's sideways reach (m); the caller sets it

        public float At(int i, int j) => h[j * n + i];

        // Bilinear; NaN outside the grid or next to a missing column.
        public float Sample(float x, float z)
        {
            float u = (x - min.x) / cell, v = (z - min.y) / cell;
            int i = Mathf.FloorToInt(u), j = Mathf.FloorToInt(v);
            if (i < 0 || j < 0 || i >= n - 1 || j >= n - 1) return float.NaN;
            float fu = u - i, fv = v - j;
            float a = At(i, j), b = At(i + 1, j), c = At(i, j + 1), d = At(i + 1, j + 1);
            return Mathf.Lerp(Mathf.Lerp(a, b, fu), Mathf.Lerp(c, d, fu), fv);
        }

        // Gradient magnitude (central differences; one-sided at the edge).
        public float Slope(int i, int j)
        {
            int i0 = Math.Max(i - 1, 0), i1 = Math.Min(i + 1, n - 1), j0 = Math.Max(j - 1, 0), j1 = Math.Min(j + 1, n - 1);
            float gx = (At(i1, j) - At(i0, j)) / ((i1 - i0) * cell);
            float gz = (At(i, j1) - At(i, j0)) / ((j1 - j0) * cell);
            return Mathf.Sqrt(gx * gx + gz * gz);
        }
    }

    // The topmost ground of the uncarved field over a (2 halfSize)^2 square
    // round `centre`, every `cell` metres. Each column starts from its
    // neighbour's height (a few samples), checks that the column above is
    // open, and falls back to a top-down search over [lo, hi] otherwise.
    public static HeightGrid SampleGround(Func<Vector3, float> uncarved, Vector2 centre, float halfSize, float cell, float lo, float hi,
                                          Action<float> progress = null)
    {
        var g = new HeightGrid { cell = cell, n = Mathf.CeilToInt(2f * halfSize / cell) + 1 };
        g.min = centre - Vector2.one * halfSize;
        g.h = new float[g.n * g.n];
        g.ground = uncarved;
        g.lo = lo;
        g.hi = hi;
        float prevRowStart = float.NaN;
        for (int j = 0; j < g.n; j++)
        {
            progress?.Invoke(j / (float)g.n);
            float guess = prevRowStart;
            for (int i = 0; i < g.n; i++)
            {
                float x = g.min.x + i * cell, z = g.min.y + j * cell;
                float y = float.NaN;
                if (!float.IsNaN(guess)) y = March(uncarved, x, z, guess, lo, hi);
                if (float.IsNaN(y)) y = TopDown(uncarved, x, z, lo, hi);
                g.h[j * g.n + i] = y;
                if (!float.IsNaN(y)) guess = y;
                if (i == 0) prevRowStart = y;
            }
        }
        progress?.Invoke(1f);
        return g;
    }

    // From a guess: step 1 m up while solid (or down while air), bisect, then
    // check the column is open above (else NaN: the caller searches from the top).
    static float March(Func<Vector3, float> f, float x, float z, float guess, float lo, float hi)
    {
        float a = Mathf.Clamp(guess, lo, hi);
        bool solid = f(new Vector3(x, a, z)) > 0f;
        float air, sol;
        int steps = 0;
        if (solid)
        {
            float b = a;
            while (true)
            {
                b += 1f;
                if (b > hi || ++steps > 64) return float.NaN;
                if (f(new Vector3(x, b, z)) <= 0f) break;
                a = b;
            }
            sol = a; air = b;
        }
        else
        {
            float b = a;
            while (true)
            {
                b -= 1f;
                if (b < lo || ++steps > 64) return float.NaN;
                if (f(new Vector3(x, b, z)) > 0f) break;
                a = b;
            }
            sol = b; air = a;
        }
        float y = Bisect(f, x, z, sol, air);
        if (f(new Vector3(x, y + 8f, z)) > 0f || f(new Vector3(x, y + 40f, z)) > 0f) return float.NaN;   // under an overhang
        return y;
    }

    static float TopDown(Func<Vector3, float> f, float x, float z, float lo, float hi)
    {
        float a = hi;
        if (f(new Vector3(x, a, z)) > 0f) return float.NaN;
        while (a > lo)
        {
            float b = Mathf.Max(lo, a - 2f);
            if (f(new Vector3(x, b, z)) > 0f) return Bisect(f, x, z, b, a);
            a = b;
        }
        return float.NaN;
    }

    static float Bisect(Func<Vector3, float> f, float x, float z, float solid, float air)
    {
        for (int k = 0; k < 8; k++)   // from a 1-2 m bracket: 4-8 mm
        {
            float m = 0.5f * (solid + air);
            if (f(new Vector3(x, m, z)) > 0f) solid = m; else air = m;
        }
        return 0.5f * (solid + air);
    }

    // The bank's outer edge (CaveNetwork.MakeBasin: rhoMax = 1 + (depth + 4)
    // / (min r tan 30)) times the long semi-axis: how far a basin reaches.
    public static float OuterRadius(Vector2 radii, float depth)
    {
        float rmin = Mathf.Min(radii.x, radii.y), rmax = Mathf.Max(radii.x, radii.y);
        return rmax * (1f + (depth + 4f) / (rmin * 0.57735027f));
    }

    static readonly float[] kYaws = { 0f, 45f, 90f, 135f };

    // Places every class (in the given order, each `count` times). The log
    // gets one line per site and a warning per class that found too few.
    public static List<Site> Select(HeightGrid g, Vector2 spawn, IList<SizeClass> classes, float maxSlopeDeg,
                                    float preferredMargin, List<string> log)
    {
        var sites = new List<Site>();
        float maxSlope = Mathf.Tan(maxSlopeDeg * Mathf.Deg2Rad);
        foreach (var sc in classes)
        {
            for (int k = 0; k < sc.count; k++)
            {
                if (TryPlace(g, spawn, sc, maxSlope, preferredMargin, sites, out Site s))
                {
                    s.name = sc.count > 1 ? $"{sc.name} {k + 1}" : sc.name;
                    sites.Add(s);
                    log?.Add($"{s.name}: centre ({s.desc.position.x:F0}, {s.desc.position.z:F0}), ground y {s.groundY:F1}, " +
                             $"semi-axes {s.desc.radii.x:F1} x {s.desc.radii.y:F1}, depth {s.desc.depth:F1}, yaw {s.desc.yaw:F0}, " +
                             $"{s.distance:F0} m from spawn; max slope {s.maxSlopeDeg:F1} deg, rim drop {s.drop:F2} m direct " +
                             $"({s.gridDrop:F2} m on the grid), closure margin {s.margin:F2} m");
                }
                else
                {
                    log?.Add($"WARNING: no site for {sc.name} ({k + 1} of {sc.count}): semi-axes {sc.radii}, depth {sc.depth}, " +
                             $"within {sc.maxDistance} m of the spawn, slope <= {maxSlopeDeg} deg, closure margin >= {MinMargin(sc):F2} m");
                    break;
                }
            }
        }
        return sites;
    }

    // The first (largest) of `descending` that finds a site, added to
    // `sites` under `name`. Logs the chosen size, or one warning if none fits.
    public static bool SelectLargest(HeightGrid g, Vector2 spawn, IList<SizeClass> descending, string name, float maxSlopeDeg,
                                     float preferredMargin, List<Site> sites, List<string> log)
    {
        float maxSlope = Mathf.Tan(maxSlopeDeg * Mathf.Deg2Rad);
        foreach (var sc in descending)
        {
            if (!TryPlace(g, spawn, sc, maxSlope, preferredMargin, sites, out Site s)) continue;
            s.name = name;
            sites.Add(s);
            log?.Add($"{name}: centre ({s.desc.position.x:F0}, {s.desc.position.z:F0}), ground y {s.groundY:F1}, " +
                     $"semi-axes {s.desc.radii.x:F1} x {s.desc.radii.y:F1} ({2f * Mathf.Max(s.desc.radii.x, s.desc.radii.y):F0} m wide), " +
                     $"depth {s.desc.depth:F1}, yaw {s.desc.yaw:F0}, {s.distance:F0} m from spawn; max slope {s.maxSlopeDeg:F1} deg, " +
                     $"rim drop {s.drop:F2} m direct ({s.gridDrop:F2} m on the grid), closure margin {s.margin:F2} m");
            return true;
        }
        log?.Add($"WARNING: no site for {name} at any size down to semi-axes {descending[descending.Count - 1].radii}");
        return false;
    }

    // The least water a chosen bowl must hold: the bed noise can lower the
    // rim by floorNoise, plus 0.5 m.
    public static float MinMargin(in SizeClass sc) => sc.floorNoise + 0.5f;

    // Nearest-to-spawn site for one class: first among sites with a margin of
    // at least preferredMargin * depth, else the nearest that holds MinMargin.
    // Both by the direct re-check.
    static bool TryPlace(HeightGrid g, Vector2 spawn, SizeClass sc, float maxSlope, float preferredMargin, List<Site> taken, out Site best)
    {
        best = default;
        float outer = OuterRadius(sc.radii, sc.depth);
        int stride = Mathf.Max(1, Mathf.RoundToInt(Mathf.Clamp(Mathf.Min(sc.radii.x, sc.radii.y) * 0.25f, 4f, 24f) / g.cell));
        var cands = new List<(float d, int i, int j)>();
        for (int j = 0; j < g.n; j += stride)
            for (int i = 0; i < g.n; i += stride)
            {
                float x = g.min.x + i * g.cell, z = g.min.y + j * g.cell;
                float d = Vector2.Distance(new Vector2(x, z), spawn);
                if (d > sc.maxDistance || d < outer + 15f) continue;   // the spawn stays dry
                // Task 5c: natural depressions first. The ground round a ring
                // at 1.3 x the long radius standing above the centre counts
                // as distance saved (up to 5 m of hollow = 200 m nearer), so
                // the selector deepens hollows instead of stamping a bowl into
                // a plain.
                cands.Add((d - 40f * Mathf.Clamp(Hollow(g, i, j, 1.3f * Mathf.Max(sc.radii.x, sc.radii.y)), 0f, 5f), i, j));
            }
        cands.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : (a.j != b.j ? a.j.CompareTo(b.j) : a.i.CompareTo(b.i)));

        bool haveAny = false;
        Site fallback = default;
        foreach (var c in cands)
        {
            float cx = g.min.x + c.i * g.cell, cz = g.min.y + c.j * g.cell;
            bool clear = true;
            foreach (var t in taken)
            {
                float need = outer + OuterRadius(t.desc.radii, t.desc.depth) + 15f;
                if (Vector2.Distance(new Vector2(cx, cz), new Vector2(t.desc.position.x, t.desc.position.z)) < need) { clear = false; break; }
            }
            if (!clear) continue;
            int yawsTried = sc.radii.x == sc.radii.y ? 1 : kYaws.Length;
            for (int y = 0; y < yawsTried; y++)
            {
                if (!Evaluate(g, c.i, c.j, sc, kYaws[y], maxSlope, out Site s)) continue;
                bool preferred = s.margin >= preferredMargin * sc.depth;
                if (!preferred && haveAny) continue;              // a fallback is already held
                if (!DirectCheck(g, sc, ref s)) continue;          // the grid was wrong here
                s.distance = c.d;
                if (s.margin >= preferredMargin * sc.depth) { best = s; return true; }
                if (!haveAny) { fallback = s; haveAny = true; }
            }
        }
        if (haveAny) best = fallback;
        return haveAny;
    }

    // How far the mean ground on a ring of radius r stands above the centre.
    static float Hollow(HeightGrid g, int ci, int cj, float r)
    {
        float sum = 0f;
        int n = 0;
        for (int k = 0; k < 8; k++)
        {
            int i = ci + Mathf.RoundToInt(Mathf.Cos(k * 0.785398f) * r / g.cell), j = cj + Mathf.RoundToInt(Mathf.Sin(k * 0.785398f) * r / g.cell);
            if (i < 0 || j < 0 || i >= g.n || j >= g.n || float.IsNaN(g.At(i, j))) continue;   // review m2
            sum += g.At(i, j);
            n++;
        }
        float c = g.At(ci, cj);
        return n > 0 && !float.IsNaN(c) ? sum / n - c : 0f;
    }

    static bool Evaluate(HeightGrid g, int ci, int cj, SizeClass sc, float yawDeg, float maxSlope, out Site s)
    {
        s = default;
        float rim = g.At(ci, cj);
        if (float.IsNaN(rim)) return false;
        float cx = g.min.x + ci * g.cell, cz = g.min.y + cj * g.cell;
        // the yawed axes exactly as CaveNetwork.MakeBasin builds them (flat: up = +Y)
        CaveSdf.Basis(Vector3.up, out Vector3 t1, out Vector3 t2);
        float yaw = yawDeg * Mathf.Deg2Rad, co = Mathf.Cos(yaw), sn = Mathf.Sin(yaw);
        Vector3 e1 = t1 * co + t2 * sn, e2 = t2 * co - t1 * sn;

        // closure: the lowest ground over the rim band (3 rings x 48 points)
        float lowest = float.MaxValue;
        foreach (Vector3 q in RimBand(g, sc, e1, e2))
        {
            float h = g.Sample(cx + q.x, cz + q.z);
            if (float.IsNaN(h)) return false;
            lowest = Mathf.Min(lowest, h);
        }
        float drop = Mathf.Max(0f, rim - lowest);
        if (sc.depth - drop < MinMargin(sc)) return false;

        // gentleness: the slope at every grid node of the footprint (rho <= 1)
        float rmax = Mathf.Max(sc.radii.x, sc.radii.y);
        int span = Mathf.CeilToInt(rmax / g.cell);
        float worst = 0f;
        for (int dj = -span; dj <= span; dj++)
            for (int di = -span; di <= span; di++)
            {
                int i = ci + di, j = cj + dj;
                if (i < 0 || j < 0 || i >= g.n || j >= g.n) return false;
                var d = new Vector3(di * g.cell, 0f, dj * g.cell);
                float ux = Vector3.Dot(d, e1) / sc.radii.x, uz = Vector3.Dot(d, e2) / sc.radii.y;
                if (ux * ux + uz * uz > 1f) continue;
                if (float.IsNaN(g.At(i, j))) return false;
                float sl = g.Slope(i, j);
                if (float.IsNaN(sl) || sl > maxSlope) return false;
                worst = Mathf.Max(worst, sl);
            }

        s.desc = new LakeBasinDesc
        {
            position = new Vector3(cx, 0f, cz), radii = sc.radii, depth = sc.depth, yaw = yawDeg,
            flatFloor = sc.flatFloor, floorNoise = sc.floorNoise,
        };
        s.groundY = rim;
        s.maxSlopeDeg = Mathf.Atan(worst) * Mathf.Rad2Deg;
        s.drop = s.gridDrop = drop;
        s.margin = sc.depth - drop;
        return true;
    }

    // Offsets from the centre of the rim band: rings at rho = 1 - w / rmin
    // (not below 0.5), 1 and 1 + w / rmin, 48 points each.
    static IEnumerable<Vector3> RimBand(HeightGrid g, SizeClass sc, Vector3 e1, Vector3 e2)
    {
        float rmin = Mathf.Min(sc.radii.x, sc.radii.y);
        float dw = Mathf.Max(0f, g.rimWobble) / rmin;
        float r0 = Mathf.Max(0.5f, 1f - dw), r2 = 1f + dw;
        for (int ring = 0; ring < 3; ring++)
        {
            float rho = ring == 0 ? r0 : ring == 1 ? 1f : r2;
            for (int k = 0; k < 48; k++)
            {
                float a = k * (2f * Mathf.PI / 48f);
                yield return (e1 * (Mathf.Cos(a) * sc.radii.x) + e2 * (Mathf.Sin(a) * sc.radii.y)) * rho;
            }
        }
    }

    // The re-check (review N3, N5): the rim and the band from direct
    // top-down column searches of the ground, as the carve's FindGround finds
    // them. Updates drop and margin; false if the margin falls short.
    static bool DirectCheck(HeightGrid g, SizeClass sc, ref Site s)
    {
        if (g.ground == null) return true;
        float cx = s.desc.position.x, cz = s.desc.position.z;
        float rim = TopDown(g.ground, cx, cz, g.lo, g.hi);
        if (float.IsNaN(rim)) return false;
        CaveSdf.Basis(Vector3.up, out Vector3 t1, out Vector3 t2);
        float yaw = s.desc.yaw * Mathf.Deg2Rad, co = Mathf.Cos(yaw), sn = Mathf.Sin(yaw);
        Vector3 e1 = t1 * co + t2 * sn, e2 = t2 * co - t1 * sn;
        float lowest = float.MaxValue;
        foreach (Vector3 q in RimBand(g, sc, e1, e2))
        {
            float h = TopDown(g.ground, cx + q.x, cz + q.z, g.lo, g.hi);
            if (float.IsNaN(h)) return false;
            lowest = Mathf.Min(lowest, h);
        }
        s.groundY = rim;
        s.drop = Mathf.Max(0f, rim - lowest);
        s.margin = sc.depth - s.drop;
        return s.margin >= MinMargin(sc);
    }
}
