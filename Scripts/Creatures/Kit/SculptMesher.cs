// Creature kit: SculptMesher - polygonises a Sculpt's signed-distance field by surface nets (Gibson 1998, the
// isosurface family this project's terrain uses) on a grid of `cell` metres, once per shape set:
//   1. the grid covers the solid's bounds plus two cells; it is cut into 4^3-cell blocks, and each block keeps only the
//      shapes that can change the field near it (bounds grown by the shape's blend and three cells) - a block outside
//      an Intersect shape is outside the solid. Corners are evaluated at most once, over their block's list; a corner
//      a nearby value rules the surface out of keeps only its sign until a crossed cell needs its value.
//   2. a vertex for every cell the surface crosses: the mean of its edge crossings, moved onto the surface by one Newton
//      step (the cell's trilinear gradient) and kept within a quarter cell of its cell; its normal is the field's
//      central-difference gradient there (smooth shading, no faceted glow).
//   3. a quad round every grid edge with a sign change, wound so cross(b - a, c - a) points out of the solid (the inside
//      corner's side), split along the diagonal whose triangles agree best with the vertex normals - none inverted.
// The mesh is closed (every edge in an even number of triangles). Seam: uv0.y is the angle round the long axis from
// the belly; a triangle across the belly seam gets duplicates of its low side at v + 1.
// Cached by a hash of the shapes, the cell and the teeth (the build is the cost; every later build copies the piece).
// Build-time only: it allocates; main thread.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace CreatureKit
{
    public static class SculptMesher
    {
        public const int MaxCorners = 3000000;   // the grid coarsens past this

        static readonly Dictionary<ulong, SculptPiece> cache = new Dictionary<ulong, SculptPiece>();
        public static int Builds { get; private set; }   // cache misses (tests)

        public static SculptPiece For(Sculpt s)
        {
            ulong key = Key(s);
            if (cache.TryGetValue(key, out SculptPiece p)) return p;
            p = Build(s);
            cache[key] = p;
            return p;
        }

        public static void ClearCache() => cache.Clear();

        // ------------------------------------------------------------ the key

        static ulong Mix(ulong h, float f) { h ^= (uint)BitConverter.SingleToInt32Bits(f); return h * 1099511628211UL; }
        static ulong Mix(ulong h, int i) { h ^= (uint)i; return h * 1099511628211UL; }
        static ulong Mix(ulong h, Vector3 v) => Mix(Mix(Mix(h, v.x), v.y), v.z);

        public static ulong Key(Sculpt s)
        {
            ulong h = 14695981039346656037UL;
            h = Mix(h, s.cell);
            SculptShape[] sh = s.shapes ?? new SculptShape[0];
            h = Mix(h, sh.Length);
            foreach (SculptShape q in sh)
            {
                h = Mix(Mix(Mix(h, (int)q.kind), (int)q.op), q.blend);
                h = Mix(Mix(Mix(Mix(h, q.centre), q.size), q.end), q.rotationDeg);
                h = Mix(Mix(Mix(h, q.round), q.squash), q.mirror ? 1 : 0);
            }
            SculptTeeth[] tt = s.teeth ?? new SculptTeeth[0];
            h = Mix(h, tt.Length);
            foreach (SculptTeeth t in tt)
            {
                h = Mix(Mix(Mix(Mix(h, t.from), t.to), t.bow), t.direction);
                h = Mix(Mix(Mix(Mix(h, t.count), t.length), t.radius), t.splayDeg);
                h = Mix(Mix(Mix(Mix(h, t.curveDeg), t.jitter), t.sink), t.mirror ? 1 : 0);
            }
            return h;
        }

        // ------------------------------------------------------------ the build

        public static SculptPiece Build(Sculpt s)
        {
            var sw = Stopwatch.StartNew();
            SculptField f = s.Field();
            var piece = new SculptPiece();
            var pos = new List<Vector3>(4096);
            var nrm = new List<Vector3>(4096);
            var tris = new List<int>(24576);
            Polygonise(f, s.cell, pos, nrm, tris);
            piece.Folds = SurfaceNets.Unfold(pos, nrm, tris);
            SeamUV(f, pos, nrm, tris, out float[] v);
            piece.Pos = pos.ToArray(); piece.Nrm = nrm.ToArray(); piece.Tris = tris.ToArray(); piece.V = v;
            piece.Teeth = PlaceTeeth(s, f);
            piece.BuildMs = sw.Elapsed.TotalMilliseconds;
            Builds++;
            return piece;
        }

        // Surface nets over the field; positions and normals in the field's frame (the shared core: SurfaceNets).
        public static void Polygonise(SculptField f, float cell, List<Vector3> pos, List<Vector3> nrm, List<int> tris)
            => SurfaceNets.Polygonise(f, f.Lo, f.Hi, cell, MaxCorners, pos, nrm, tris);

        // uv0.y round the long (z) axis from the belly, seam triangles given duplicates at v + 1.
        static void SeamUV(SculptField f, List<Vector3> pos, List<Vector3> nrm, List<int> tris, out float[] v)
        {
            float cy = 0.5f * (f.Lo.y + f.Hi.y);
            var vl = new List<float>(pos.Count + 256);
            for (int i = 0; i < pos.Count; i++)
            {
                Vector3 p = pos[i];
                float a = Mathf.Atan2(p.x, -(p.y - cy)) / (2f * Mathf.PI);
                vl.Add(a < 0f ? a + 1f : a);
            }
            var dup = new Dictionary<int, int>();
            for (int t = 0; t < tris.Count; t += 3)
            {
                float lo = Mathf.Min(vl[tris[t]], Mathf.Min(vl[tris[t + 1]], vl[tris[t + 2]]));
                float hi = Mathf.Max(vl[tris[t]], Mathf.Max(vl[tris[t + 1]], vl[tris[t + 2]]));
                if (hi - lo <= 0.5f) continue;
                for (int e = 0; e < 3; e++)
                {
                    int i = tris[t + e];
                    if (vl[i] >= 0.5f) continue;
                    if (!dup.TryGetValue(i, out int k))
                    {
                        k = pos.Count;
                        pos.Add(pos[i]); nrm.Add(nrm[i]); vl.Add(vl[i] + 1f);
                        dup[i] = k;
                    }
                    tris[t + e] = k;
                }
            }
            v = vl.ToArray();
        }

        // ------------------------------------------------------------ teeth

        static float Hash01(int a, int b)
        {
            uint x = (uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u;
            x ^= x >> 15; x *= 0x2C1B3C6Du; x ^= x >> 12; x *= 0x297A2D39u; x ^= x >> 15;
            return (x & 0xFFFFFF) / 16777216f;
        }

        static SculptPiece.Tooth[] PlaceTeeth(Sculpt s, SculptField f)
        {
            var teeth = new List<SculptPiece.Tooth>();
            var list = new int[f.Count];
            SculptTeeth[] rows = s.teeth ?? new SculptTeeth[0];
            float h = Mathf.Max(Sculpt.MinCell, s.cell);
            for (int r = 0; r < rows.Length; r++)
            {
                SculptTeeth row = rows[r];
                for (int side = 0; side < (row.mirror ? 2 : 1); side++)
                {
                    float mx = side == 0 ? 1f : -1f;
                    for (int i = 0; i < row.count; i++)
                    {
                        float u = row.count == 1 ? 0.5f : i / (float)(row.count - 1);
                        Vector3 g = Vector3.Lerp(row.from, row.to, u) + row.bow * (4f * u * (1f - u));
                        Vector3 D = row.direction;
                        g.x *= mx; D.x *= mx;
                        D = PartMeshEmitter.Unit(D, Vector3.down);
                        // the lip: where the guide line, going along D, leaves the solid (the crossing nearest the guide point)
                        float R = 3f * row.length + 4f * h, step = 0.5f * h;
                        int steps = Mathf.CeilToInt(2f * R / step);
                        int ln = RayList(f, g - D * R, g + D * R, h, list);
                        float best = float.NaN;
                        float prev = f.Eval(g - D * R, list, ln);
                        for (int k = 1; k <= steps; k++)
                        {
                            float sk = -R + k * step;
                            float cur = f.Eval(g + D * sk, list, ln);
                            if (prev < 0f && cur >= 0f)
                            {
                                float a = sk - step, b = sk;
                                for (int it = 0; it < 14; it++) { float m = 0.5f * (a + b); if (f.Eval(g + D * m, list, ln) < 0f) a = m; else b = m; }
                                float x = 0.5f * (a + b);
                                if (float.IsNaN(best) || Mathf.Abs(x) < Mathf.Abs(best)) best = x;
                            }
                            prev = cur;
                        }
                        Vector3 lip = float.IsNaN(best) ? g : g + D * best;
                        float ends = 0.6f + 0.4f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(0.15f + 0.7f * u));
                        if (row.count == 1) ends = 1f;
                        float len = row.length * ends * (1f + row.jitter * (2f * Hash01(r * 64 + i, side) - 1f));
                        // splayed away from the midline
                        Vector3 outw = new Vector3(Mathf.Sign(g.x == 0f ? mx : g.x), 0f, 0f);
                        outw -= D * Vector3.Dot(outw, D);
                        float sa = row.splayDeg * Mathf.Deg2Rad;
                        Vector3 dir = PartMeshEmitter.Unit(D * Mathf.Cos(sa) + PartMeshEmitter.Unit(outw, Vector3.zero) * Mathf.Sin(sa), D);
                        teeth.Add(new SculptPiece.Tooth
                        {
                            basePt = lip - dir * (row.sink * len), dir = dir, length = len,
                            radius = row.radius * Mathf.Lerp(0.75f, 1f, ends), curveDeg = row.curveDeg,
                        });
                    }
                }
            }
            return teeth.ToArray();
        }

        // The shapes that can change the field's sign along the segment a..b (its box grown by margin): the lip search
        // only asks for signs, so it sees the same crossings as over every shape at a fraction of the cost. Intersect
        // shapes always count (outside one, the whole segment is outside).
        static int RayList(SculptField f, Vector3 a, Vector3 b, float margin, int[] into)
        {
            Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
            int n = 0;
            for (int q = 0; q < f.Count; q++)
            {
                int copies = f.Op(q) == SculptOp.Intersect ? (f.Mirrored(q) ? 3 : 1) : f.Touches(q, lo, hi, margin);
                if (copies != 0) into[n++] = q << 2 | copies;
            }
            return n;
        }
    }
}
