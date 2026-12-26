using System.Collections.Generic;
using UnityEngine;

// A coarse body, round outwards (convex), for a stone's collider. PhysX takes at most 255 faces and corners and makes do with a part of the stone beyond that.
// Its corners are corners of the visible stone: the six outermost ones, then again and again the one that sticks out farthest, until none does by more than `close`.
public static class ItemHull
{
    public const int MostCorners = 48;          // so at most 2 * 48 - 4 = 92 triangles
    struct Face { public int a, b, c; public double x, y, z, d; public bool gone; }

    // corners, tris: cleared and filled; closed, faces outwards. False: the points have no room in them.
    public static bool Build(List<Vector3> p, List<Vector3> corners, List<int> tris, float close = 0.01f)
    {
        corners.Clear(); tris.Clear(); if (p.Count < 4) return false; var first = new int[6]; for (int i = 1; i < p.Count; i++) for (int k = 0; k < 3; k++) { if (p[i][k] < p[first[2 * k]][k]) first[2 * k] = i; if (p[i][k] > p[first[2 * k + 1]][k]) first[2 * k + 1] = i; }
        float size = 0f; for (int k = 0; k < 3; k++) size = Mathf.Max(size, 0.5f * (p[first[2 * k + 1]][k] - p[first[2 * k]][k])); if (size <= 0f) return false;
        // a first body of four
        int a = first[0], b = a, c = a, d = a; float most = 0f; foreach (int i in first) { float f = (p[i] - p[a]).magnitude; if (f > most) { most = f; b = i; } }
        most = 0f; for (int i = 0; i < p.Count; i++) { float f = Vector3.Cross(p[b] - p[a], p[i] - p[a]).magnitude; if (f > most) { most = f; c = i; } }
        Vector3 n = Vector3.Cross(p[b] - p[a], p[c] - p[a]).normalized; most = 1e-3f * size; for (int i = 0; i < p.Count; i++) { float f = Mathf.Abs(Vector3.Dot(n, p[i] - p[a])); if (f > most) { most = f; d = i; } } if (d == a) return false;
        if (Vector3.Dot(n, p[d] - p[a]) > 0f) { int s = b; b = c; c = s; } var faces = new List<Face> { Make(p, a, b, c), Make(p, a, d, b), Make(p, b, d, c), Make(p, c, d, a) };
        var on = new int[p.Count]; var far = new double[p.Count]; for (int i = 0; i < on.Length; i++) Look(p, faces, 0, i, on, far); int used = 4; var rim = new List<(int, int)>();
        for (int k = 0; used < MostCorners; k++)
        {
            int next = -1; if (k < 6) next = far[first[k]] > 1e-5 * size ? first[k] : -1; else { double best = close * size; for (int i = 0; i < on.Length; i++) if (far[i] > best) { best = far[i]; next = i; } if (next < 0) break; } if (next < 0) continue;
            // the faces it sees, spread from the one it sticks out of, so that they are one patch; their rim is joined to it
            rim.Clear(); Vector3 at = p[next]; Open(faces, on[next], rim); for (bool more = true; more;) { more = false; for (int i = 0; i < faces.Count && !more; i++) { var f = faces[i]; if (f.gone || Out(f, at) <= 1e-7 * size || !(rim.Contains((f.b, f.a)) || rim.Contains((f.c, f.b)) || rim.Contains((f.a, f.c)))) continue; Open(faces, i, rim); more = true; } }
            int from = faces.Count; foreach (var (x, y) in rim) faces.Add(Make(p, x, y, next)); used++; for (int i = 0; i < on.Length; i++) if (on[i] >= 0 && faces[on[i]].gone) Look(p, faces, from, i, on, far); far[next] = 0; on[next] = -1;
        }
        var to = new int[p.Count]; foreach (var f in faces) if (!f.gone) { Corner(f.a); Corner(f.b); Corner(f.c); } return true;
        void Corner(int i) { if (to[i] == 0) { corners.Add(p[i]); to[i] = corners.Count; } tris.Add(to[i] - 1); }
    }
    static Face Make(List<Vector3> p, int a, int b, int c)
    {
        double ux = (double)p[b].x - p[a].x, uy = (double)p[b].y - p[a].y, uz = (double)p[b].z - p[a].z, vx = (double)p[c].x - p[a].x, vy = (double)p[c].y - p[a].y, vz = (double)p[c].z - p[a].z, x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx, l = System.Math.Sqrt(x * x + y * y + z * z); if (l > 0) { x /= l; y /= l; z /= l; }
        return new Face { a = a, b = b, c = c, x = x, y = y, z = z, d = x * p[a].x + y * p[a].y + z * p[a].z };
    }
    static double Out(in Face f, Vector3 q) => f.x * q.x + f.y * q.y + f.z * q.z - f.d;
    // The face a point sticks out of most, among those from `from` on; -1: inside.
    static void Look(List<Vector3> p, List<Face> faces, int from, int i, int[] on, double[] far) { on[i] = -1; far[i] = 0; for (int k = from; k < faces.Count; k++) { if (faces[k].gone) continue; double f = Out(faces[k], p[i]); if (f > far[i]) { far[i] = f; on[i] = k; } } }
    static void Open(List<Face> faces, int i, List<(int, int)> rim) { var f = faces[i]; f.gone = true; faces[i] = f; Edge(rim, f.a, f.b); Edge(rim, f.b, f.c); Edge(rim, f.c, f.a); }
    static void Edge(List<(int, int)> rim, int x, int y) { if (!rim.Remove((y, x))) rim.Add((x, y)); }
}
