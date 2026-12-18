using System.Collections.Generic;
using UnityEngine;

// The wet area of a water body: a square grid of cells on its surface plane, flood-filled from the body's
// centre through the air just under the surface. Replaces the authored ellipse as the body's shape - the
// water fills its basin, whatever shape that is. Built once per body by WaterFlood.Fill (WaterLab,
// WaterBodyAuthoring); WaterSystem draws it with BuildFootprintMesh. A body without one keeps the ellipse.
public struct FootprintVertex { public Vector3 position; public Vector3 normal; public Vector2 uv; }

// Shared pools for the water's worker-side buffers (cave lake lattices, footprint meshes): big arrays allocated per
// lake made the (non-incremental) GC stop every thread.
public static class WaterPools
{
    public static readonly System.Buffers.ArrayPool<byte> Bytes = System.Buffers.ArrayPool<byte>.Create(1 << 25, 16);
    public static readonly System.Buffers.ArrayPool<int> Ints = System.Buffers.ArrayPool<int>.Create(1 << 25, 16);
    public static readonly System.Buffers.ArrayPool<FootprintVertex> Vertices = System.Buffers.ArrayPool<FootprintVertex>.Create(1 << 22, 8);
}

public sealed class WaterFootprint
{
    public Vector3 origin;                    // surface point of cell (0,0)'s min corner, on the plane
    public Vector3 centre;                    // the body's SurfaceCentre when the fill ran (the grid's centre)
    public Vector3 tangent, bitangent, up;    // WaterSystem.TangentFrame(up)
    public float cellSize;
    public int width, height;                 // grid cells
    public bool[] wet;                        // width * height, row-major (x fastest)
    public bool leaked;                       // the fill reached the grid border (the max extent)
    public Vector2 boundsMin, boundsMax;      // wet extent in plane coords (m) relative to `centre`
    public int wetCount;
    // The footprint mesh, precomputed off the main thread (WaterSystem.PrecomputeFootprintMesh; pooled arrays
    // until uploaded) and uploaded in steps into `prebuilt` (UploadFootprintMeshStep), which the body then takes.
    public FootprintVertex[] meshVertexData;
    public int[] meshIndices;
    public int meshVertexCount, meshIndexCount;
    public Bounds meshBounds;
    public Mesh prebuilt;
    public int uploadVerts, uploadIndices;

    public bool Wet(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && wet[y * width + x];

    // Whether worldPos, projected along `up` onto the plane, lies in a wet cell. False outside the grid.
    public bool Contains(Vector3 worldPos)
    {
        if (wet == null || cellSize <= 0f) return false;
        Vector3 r = worldPos - origin;
        float u = Vector3.Dot(r, tangent) / cellSize, v = Vector3.Dot(r, bitangent) / cellSize;
        if (u < 0f || v < 0f) return false;
        int x = (int)u, y = (int)v;
        return Wet(x, y);
    }

    // The grid's origin in plane coords relative to `centre`.
    public Vector2 OriginPlane
    {
        get { Vector3 r = origin - centre; return new Vector2(Vector3.Dot(r, tangent), Vector3.Dot(r, bitangent)); }
    }

    // Plane coords (relative to `centre`) -> world.
    public Vector3 PlaneToWorld(float u, float v) => centre + tangent * u + bitangent * v;

    // The outline of the wet cells (edges between a wet cell and a dry or outside one), as gizmo lines.
    public void DrawGizmoOutline()
    {
        if (wet == null) return;
        Vector2 o = OriginPlane;
        float c = cellSize;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (!wet[y * width + x]) continue;
                float u0 = o.x + x * c, v0 = o.y + y * c, u1 = u0 + c, v1 = v0 + c;
                if (!Wet(x - 1, y)) Gizmos.DrawLine(PlaneToWorld(u0, v0), PlaneToWorld(u0, v1));
                if (!Wet(x + 1, y)) Gizmos.DrawLine(PlaneToWorld(u1, v0), PlaneToWorld(u1, v1));
                if (!Wet(x, y - 1)) Gizmos.DrawLine(PlaneToWorld(u0, v0), PlaneToWorld(u1, v0));
                if (!Wet(x, y + 1)) Gizmos.DrawLine(PlaneToWorld(u0, v1), PlaneToWorld(u1, v1));
            }
    }
}

public static class WaterFlood
{
    public const float DefaultCellSize = 0.75f;
    public const float DefaultExtentPerRadius = 3f;   // maxExtent = 3 * body.MaxRadius: the radii are only a bound
    const float kProbeBelow = 0.05f;                  // a cell is open when the field is air this far under the surface

    // maxExtent for a body when the caller has no better bound.
    public static float DefaultMaxExtent(in WaterBodyDesc body) => DefaultExtentPerRadius * body.MaxRadius;

    // The wet footprint of `body` on `field`: a square grid centred on body.SurfaceCentre, half-size `maxExtent`
    // (rounded up to whole cells, odd cell count so the centre cell holds SurfaceCentre), 4-connected BFS from
    // that seed cell through open cells (air 5 cm under the surface; positive density = solid). A solid seed
    // tries its 3x3 neighbours; with none open the footprint has no wet cells (one warning). Deterministic: a
    // pure function of its arguments; cells are sampled lazily, only when the fill reaches them.
    public static WaterFootprint Fill(DensityField field, in WaterBodyDesc body, float cellSize, float maxExtent, string bodyName = null)
    {
        Vector3 up = body.up.sqrMagnitude > 1e-8f ? body.up.normalized : Vector3.up;
        WaterSystem.TangentFrame(up, out Vector3 t, out Vector3 b);
        Vector3 centre = body.SurfaceCentre;
        cellSize = Mathf.Max(0.01f, cellSize);
        int half = Mathf.Max(0, Mathf.CeilToInt(Mathf.Max(0f, maxExtent) / cellSize - 0.5f));
        int n = 2 * half + 1;
        float halfSize = 0.5f * n * cellSize;

        var f = new WaterFootprint
        {
            centre = centre, up = up, tangent = t, bitangent = b, cellSize = cellSize, width = n, height = n,
            origin = centre - (t + b) * halfSize,
            wet = new bool[n * n],
        };
        if (field == null) return f;

        // 0 = not sampled, 1 = open, 2 = solid
        var state = new byte[n * n];
        bool Open(int x, int y)
        {
            int i = y * n + x;
            if (state[i] == 0)
            {
                Vector3 p = f.origin + t * ((x + 0.5f) * cellSize) + b * ((y + 0.5f) * cellSize) - up * kProbeBelow;
                state[i] = field.Sample(p, 0f) < 0f ? (byte)1 : (byte)2;
            }
            return state[i] == 1;
        }

        int seed = -1;
        if (Open(half, half)) seed = half * n + half;
        else
        {
            for (int dy = -1; dy <= 1 && seed < 0; dy++)
                for (int dx = -1; dx <= 1 && seed < 0; dx++)
                {
                    int x = half + dx, y = half + dy;
                    if (x < 0 || y < 0 || x >= n || y >= n) continue;
                    if (Open(x, y)) seed = y * n + x;
                }
        }
        if (seed < 0)
        {
            Debug.LogWarning($"[WaterFlood] Water body {(bodyName ?? "at " + centre)}: the surface centre is inside solid ground; no wet cells.");
            return f;
        }

        var queue = new Queue<int>();
        f.wet[seed] = true;
        queue.Enqueue(seed);
        int minX = n, minY = n, maxX = -1, maxY = -1;
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % n, y = i / n;
            f.wetCount++;
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (x == 0 || y == 0 || x == n - 1 || y == n - 1) f.leaked = true;
            Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
        }

        void Visit(int x, int y)
        {
            if (x < 0 || y < 0 || x >= n || y >= n) return;
            int i = y * n + x;
            if (f.wet[i] || !Open(x, y)) return;
            f.wet[i] = true;
            queue.Enqueue(i);
        }

        Vector2 o = f.OriginPlane;
        f.boundsMin = new Vector2(o.x + minX * cellSize, o.y + minY * cellSize);
        f.boundsMax = new Vector2(o.x + (maxX + 1) * cellSize, o.y + (maxY + 1) * cellSize);
        return f;
    }

    // Whether the fill of `body` (at body.level) would leak - reach the border of its grid - with the same grid,
    // probe and seed rule as Fill, but stopping at the first border cell (a leaking fill need not sample the whole
    // grid). A seed in solid ground holds no water: not leaking.
    public static bool Leaks(DensityField field, in WaterBodyDesc body, float cellSize, float maxExtent)
    {
        if (field == null) return false;
        Vector3 up = body.up.sqrMagnitude > 1e-8f ? body.up.normalized : Vector3.up;
        WaterSystem.TangentFrame(up, out Vector3 t, out Vector3 b);
        Vector3 centre = body.SurfaceCentre;
        cellSize = Mathf.Max(0.01f, cellSize);
        int half = Mathf.Max(0, Mathf.CeilToInt(Mathf.Max(0f, maxExtent) / cellSize - 0.5f));
        int n = 2 * half + 1;
        Vector3 origin = centre - (t + b) * (0.5f * n * cellSize);
        var state = new byte[n * n];   // 0 unsampled, 1 open, 2 solid, 3 queued
        bool Open(int x, int y)
        {
            int i = y * n + x;
            if (state[i] == 0)
            {
                Vector3 p = origin + t * ((x + 0.5f) * cellSize) + b * ((y + 0.5f) * cellSize) - up * kProbeBelow;
                state[i] = field.Sample(p, 0f) < 0f ? (byte)1 : (byte)2;
            }
            return state[i] == 1;
        }
        int seed = -1;
        for (int k = 0; k < 9 && seed < 0; k++)   // the centre first, then its 3x3, in Fill's order
        {
            int dx = k == 0 ? 0 : (k - 1) % 3 - 1, dy = k == 0 ? 0 : (k - 1) / 3 - 1;
            int x = half + dx, y = half + dy;
            if (x >= 0 && y >= 0 && x < n && y < n && Open(x, y)) seed = y * n + x;
        }
        if (seed < 0) return false;
        var queue = new Queue<int>();
        state[seed] = 3; queue.Enqueue(seed);
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % n, y = i / n;
            if (x == 0 || y == 0 || x == n - 1 || y == n - 1) return true;
            Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
        }
        return false;

        void Visit(int x, int y)
        {
            int i = y * n + x;
            if (state[i] == 3 || !Open(x, y)) return;
            state[i] = 3; queue.Enqueue(i);
        }
    }

    // The spill level of the basin under body.SurfaceCentre: the lowest level in (lo, hi] whose fill leaks, found
    // by bisection to within `tolerance` (levels just under it hold water without leaking). +Infinity when even
    // `hi` holds; `lo` itself when `lo` already leaks (no basin). `fills` counts the Leaks calls (the cost).
    // Deterministic. Fill(level) is monotone in the level for the fields we use (a cell open at a level is open
    // at every higher one), which the bisection relies on. On a non-heightfield (overhangs) the result is still safe
    // - WaterLab.TryFillBasin checks the final fill and lowers the level until it holds - but not always optimal.
    public static float FindSpillLevel(DensityField field, WaterBodyDesc body, float lo, float hi, float cellSize, float maxExtent,
                                       float tolerance, out int fills)
    {
        fills = 0;
        body.level = hi; fills++;
        if (!Leaks(field, body, cellSize, maxExtent)) return float.PositiveInfinity;
        body.level = lo; fills++;
        if (Leaks(field, body, cellSize, maxExtent)) return lo;
        tolerance = Mathf.Max(1e-3f, tolerance);
        while (hi - lo > tolerance)
        {
            float mid = 0.5f * (lo + hi);
            body.level = mid; fills++;
            if (Leaks(field, body, cellSize, maxExtent)) hi = mid; else lo = mid;
        }
        return hi;
    }

    // Fill with the defaults callers use (0.75 m cells, 3 x the authored max radius).
    public static WaterFootprint Fill(DensityField field, in WaterBodyDesc body, string bodyName = null) =>
        Fill(field, body, DefaultCellSize, DefaultMaxExtent(body), bodyName);
}
