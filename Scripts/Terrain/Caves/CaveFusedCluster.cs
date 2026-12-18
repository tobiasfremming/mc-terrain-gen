using System.Collections.Generic;
using UnityEngine;

// Caves feedback C5: a stalagmite cluster that is ONE fused rock - slender stalagmites growing out of a shared
// flowstone mound and coalescing - not separate cones. Built on CaveDripstones' worker: the cluster's own small
// SDF (a smooth union of tapered spikes and a flattened dome), polygonized by marching cubes
// (MarchingCubesTables) on a local grid, normals from the grid gradient. World-space triangles out.
public static class CaveFusedCluster
{
    public struct Spike { public Vector3 basePos; public float height, radius; }

    // The cluster: spikes (base on the floor, up), a mound (centre on the floor, plan radius, height). Negative inside.
    public static float Sdf(Vector3 p, List<Spike> spikes, Vector3 moundC, float moundR, float moundH, float k)
    {
        // the mound: a flattened ellipsoid, a distance bound (scaled by its smallest radius)
        Vector3 d = p - moundC;
        float e = Mathf.Sqrt((d.x * d.x + d.z * d.z) / (moundR * moundR) + d.y * d.y / (moundH * moundH));
        float v = (e - 1f) * Mathf.Min(moundR, moundH);
        for (int i = 0; i < spikes.Count; i++)
        {
            var s = spikes[i];
            float y = p.y - s.basePos.y;
            float dx = p.x - s.basePos.x, dz = p.z - s.basePos.z;
            float rad = Mathf.Sqrt(dx * dx + dz * dz);
            if (rad > s.radius + k + 1f || y < -1f || y > s.height + 1f) { continue; }
            float t = Mathf.Clamp01(y / s.height);
            // slender taper: a slightly concave profile with a small rounded tip
            float r = s.radius * Mathf.Pow(1f - t, 0.85f) + 0.04f;
            float slope = s.radius / s.height;
            float c = (rad - r) / Mathf.Sqrt(1f + slope * slope);
            c = Mathf.Max(c, Mathf.Max(-0.5f - y, y - s.height));
            v = SmoothMin(v, c, k);
        }
        return v;
    }

    static float SmoothMin(float a, float b, float k)
    {
        float h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
        return Mathf.Lerp(b, a, h) - k * h * (1f - h);
    }

    // Marching cubes of f over the box [lo, lo + n * cell] (f < 0 inside); world-space triangles appended to V/N/I.
    public static void Polygonize(System.Func<Vector3, float> f, Vector3 lo, Vector3Int n, float cell,
                                  List<Vector3> V, List<Vector3> N, List<int> I)
    {
        int nx = n.x + 1, ny = n.y + 1, nz = n.z + 1;
        var g = new float[nx * ny * nz];
        for (int z = 0; z < nz; z++)
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                    g[(z * ny + y) * nx + x] = f(lo + new Vector3(x, y, z) * cell);
        float G(int x, int y, int z) => g[(Mathf.Clamp(z, 0, nz - 1) * ny + Mathf.Clamp(y, 0, ny - 1)) * nx + Mathf.Clamp(x, 0, nx - 1)];
        Vector3 Grad(int x, int y, int z) => new Vector3(G(x + 1, y, z) - G(x - 1, y, z), G(x, y + 1, z) - G(x, y - 1, z), G(x, y, z + 1) - G(x, y, z - 1));
        var corner = MarchingCubesTables.Corner;
        var cv = new float[8];
        var cp = new Vector3Int[8];
        var ev = new Vector3[12];
        var en = new Vector3[12];
        var ei = new int[12];
        var shared = new Dictionary<long, int>();   // one vertex per grid edge (indexed mesh: ~6x fewer vertices)
        int baseV = V.Count;
        for (int z = 0; z < n.z; z++)
            for (int y = 0; y < n.y; y++)
                for (int x = 0; x < n.x; x++)
                {
                    int idx = 0;
                    for (int c = 0; c < 8; c++)
                    {
                        cp[c] = new Vector3Int(x, y, z) + corner[c];
                        cv[c] = G(cp[c].x, cp[c].y, cp[c].z);
                        if (cv[c] < 0f) idx |= 1 << c;
                    }
                    int edges = MarchingCubesTables.edgeTable[idx];
                    if (edges == 0) continue;
                    for (int e = 0; e < 12; e++)
                    {
                        if ((edges & (1 << e)) == 0) continue;
                        int a = MarchingCubesTables.EdgeToCorners[e, 0], b = MarchingCubesTables.EdgeToCorners[e, 1];
                        Vector3Int pa = cp[a], pb = cp[b];
                        long ia = ((long)pa.z * ny + pa.y) * nx + pa.x, ib = ((long)pb.z * ny + pb.y) * nx + pb.x;
                        long key = System.Math.Min(ia, ib) * 4 + (pa.x != pb.x ? 0 : pa.y != pb.y ? 1 : 2);
                        if (shared.TryGetValue(key, out int vi)) { ei[e] = vi; ev[e] = V[vi]; en[e] = N[vi]; continue; }
                        float t = cv[a] / (cv[a] - cv[b]);
                        if (float.IsNaN(t) || float.IsInfinity(t)) t = 0.5f;
                        ev[e] = lo + Vector3.Lerp(pa, pb, t) * cell;
                        en[e] = Vector3.Lerp(Grad(pa.x, pa.y, pa.z), Grad(pb.x, pb.y, pb.z), t).normalized;
                        ei[e] = V.Count;
                        V.Add(ev[e]); N.Add(en[e]);
                        shared[key] = ei[e];
                    }
                    for (int i = 0; MarchingCubesTables.triTable[idx, i] != -1; i += 3)
                    {
                        int e0 = MarchingCubesTables.triTable[idx, i], e1 = MarchingCubesTables.triTable[idx, i + 1], e2 = MarchingCubesTables.triTable[idx, i + 2];
                        Vector3 p0 = ev[e0], p1 = ev[e1], p2 = ev[e2];
                        Vector3 nAvg = en[e0] + en[e1] + en[e2];
                        // wind so the face normal agrees with the outward gradient (SandTerrain flips back faces)
                        bool flip = Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), nAvg) < 0f;
                        I.Add(ei[e0]);
                        if (flip) { I.Add(ei[e2]); I.Add(ei[e1]); } else { I.Add(ei[e1]); I.Add(ei[e2]); }
                    }
                }
    }
}
