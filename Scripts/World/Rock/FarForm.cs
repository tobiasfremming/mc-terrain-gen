using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The rock of a landform as one mesh for afar, where the land is only a height: its arches stay open, its stacks and overhangs keep their form. WorldFarForms.cs draws it.
// Marching cubes over blocks of cells; only blocks the surface can pass through are worked out, by the distance the landform itself gives.
public static class FarForm
{
    public struct Point { public Vector3 at, up; public float under, rock; }      // as the vertices of WorldFarLand; rock: 0 bare .. 1 overgrown
    public sealed class Shape { public Point[] points; public int[] triangles; }
    public static bool Apart(RockForm.Kind k) => RockForms.IsSea(k) || k == RockForm.Kind.Arches;      // those left out of the far land's heights
    const int kBlock = 8, kSide = kBlock + 1;
    static readonly int[] kEnd = { 0, 1, 1, 2, 3, 2, 0, 3, 4, 5, 5, 6, 7, 6, 4, 7, 0, 4, 1, 5, 2, 6, 3, 7 };      // the corners of each edge of a cell, the lower one first
    static readonly int[] kAxis = { 0, 1, 0, 1, 0, 1, 0, 1, 2, 2, 2, 2 };
    static int Dx(int c) => (c & 3) == 1 || (c & 3) == 2 ? 1 : 0; static int Dy(int c) => (c & 3) >= 2 ? 1 : 0; static int Dz(int c) => c >> 2;

    // Metres from its middle, y from its level. land: m over the level the ground would be without it
    public static Shape Make(RockForm f, float cell, Func<float, float, float> land, Func<bool> stop = null, int threads = 3)
    {
        float size = kBlock * cell, low = RockForms.IsSea(f.kind) ? -8f : -16f; int n = Mathf.CeilToInt(f.reach / size), tall = Mathf.CeilToInt((f.high + 4f - low) / size), wide = 2 * n, next = -1; var parts = new Shape[wide * wide]; Exception wrong = null;
        void Work() { try { int c; while ((c = Interlocked.Increment(ref next)) < parts.Length && wrong == null && (stop == null || !stop())) parts[c] = Column(f, cell, land, (c % wide - n) * size, (c / wide - n) * size, low, tall); } catch (Exception e) { wrong = e; } }
        var t = new Thread[threads - 1]; for (int i = 0; i < t.Length; i++) { t[i] = new Thread(Work) { IsBackground = true, Name = "World far form", Priority = System.Threading.ThreadPriority.BelowNormal }; t[i].Start(); } Work(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("far form " + f.kind, wrong); if (stop != null && stop()) return null;
        int points = 0, corners = 0; foreach (var p in parts) if (p != null) { points += p.points.Length; corners += p.triangles.Length; } var o = new Shape { points = new Point[points], triangles = new int[corners] }; points = corners = 0; foreach (var p in parts) if (p != null) { p.points.CopyTo(o.points, points); for (int i = 0; i < p.triangles.Length; i++) o.triangles[corners++] = p.triangles[i] + points; points += p.points.Length; } return o;
    }
    static Shape Column(RockForm f, float cell, Func<float, float, float> land, float x0, float z0, float low, int tall)
    {
        float size = kBlock * cell, half = 0.5f * size, near = 0.87f * size + 1f, ground = land(x0 + half, z0 + half); List<Point> points = null; List<int> tris = null; float[] d = null; int[] at = null; float R(Vector3 p, out float leaf) => p.x * p.x + p.z * p.z < f.reach * f.reach ? f.Rock(p, ground, cell, out leaf) : Out(out leaf);
        for (int b = 0; b < tall; b++)
        {
            var from = new Vector3(x0, low + b * size, z0); if (Mathf.Abs(R(from + new Vector3(half, half, half), out _)) > near) continue; if (d == null) { points = new List<Point>(); tris = new List<int>(); d = new float[kSide * kSide * kSide]; at = new int[3 * kSide * kSide * kSide]; } Array.Clear(at, 0, at.Length);
            for (int k = 0, q = 0; k < kSide; k++) for (int j = 0; j < kSide; j++) for (int i = 0; i < kSide; i++, q++) { float v = R(from + new Vector3(i, j, k) * cell, out _); d[q] = v == 0f ? 1e-4f : v; }
            for (int k = 0; k < kBlock; k++) for (int j = 0; j < kBlock; j++) for (int i = 0; i < kBlock; i++)
            {
                int code = 0; for (int c = 0; c < 8; c++) if (d[((k + Dz(c)) * kSide + j + Dy(c)) * kSide + i + Dx(c)] < 0f) code |= 1 << c; if (code == 0 || code == 255) continue;
                int Corner(int e)
                {
                    int c = kEnd[2 * e], x = i + Dx(c), y = j + Dy(c), z = k + Dz(c), q = (z * kSide + y) * kSide + x, axis = kAxis[e]; ref int id = ref at[3 * q + axis]; if (id > 0) return id - 1; float a = d[q], v = d[q + (axis == 0 ? 1 : axis == 1 ? kSide : kSide * kSide)], u = a / (a - v);
                    var p = from + new Vector3(x + (axis == 0 ? u : 0f), y + (axis == 1 ? u : 0f), z + (axis == 2 ? u : 0f)) * cell; float s = 0.6f * cell, o = R(p, out float leaf); var g = new Vector3(R(p + new Vector3(s, 0f, 0f), out _) - o, R(p + new Vector3(0f, s, 0f), out _) - o, R(p + new Vector3(0f, 0f, s), out _) - o);
                    points.Add(new Point { at = p, up = g.sqrMagnitude > 1e-9f ? g.normalized : Vector3.up, rock = Mathf.Clamp01(leaf) }); id = points.Count; return id - 1;
                }
                for (int t = 0; t < 15 && MarchingCubesTables.triTable[code, t] >= 0; t += 3)
                {
                    int a = Corner(MarchingCubesTables.triTable[code, t]), c = Corner(MarchingCubesTables.triTable[code, t + 1]), e = Corner(MarchingCubesTables.triTable[code, t + 2]); var cross = Vector3.Cross(points[c].at - points[a].at, points[e].at - points[a].at); if (cross.sqrMagnitude < 1e-12f) continue; bool turn = Vector3.Dot(cross, points[a].up + points[c].up + points[e].up) < 0f; tris.Add(a); tris.Add(turn ? e : c); tris.Add(turn ? c : e);
                }
            }
        }
        return points == null || points.Count == 0 ? null : new Shape { points = points.ToArray(), triangles = tris.ToArray() };
    }
    static float Out(out float leaf) { leaf = 0f; return 8f; }
}
