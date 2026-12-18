// Creature kit (Vesper skin, task 1): SkinMesher - polygonises a SkinField once at the bind pose with the surface-nets core
// SculptMesher uses (SurfaceNets: per-block primitive lists, one vertex per crossed cell moved onto the surface, normals
// from the field's gradient, quads round every crossed edge wound outward), then turns any folded triangle to face its
// normals (SurfaceNets.Unfold) and records each vertex's dominant primitive (its part and bones: the skin weights, task 2).
// Cached by a hash of the field's inputs, the bounds and the cell: a rebuild with the same inputs is the cached mesh (the
// tuner's rebake changes an input, so the old mesh is never reused). Build-time only: it allocates; main thread.
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace CreatureKit
{
    // A meshed skin in the bind frame at scale 1 (shared by every build with the same inputs).
    public sealed class SkinMesh
    {
        public Vector3[] Pos, Nrm;
        public int[] Tris;               // wound so cross(b - a, c - a) points out of the solid
        public int[] dominantPrim;       // per vertex: the SkinField primitive whose surface it is on
        public float Cell;               // the grid cell it was meshed at (the mesher may coarsen past MaxCorners)
        public ulong Key;                // the cache key it was built for
        public double BuildMs;           // the build's time (the cached copies cost nothing)
        public int Folds;                // triangles turned to face their normals
        public int Flips;                // grid corners turned inside to close saddle faces (slits finer than a cell)
        public int VertexCount => Pos != null ? Pos.Length : 0;
    }

    public static class SkinMesher
    {
        // A whole body at a 1 cm cell is several million corners (Vesper, scale 1: a ~5 m chain, wings spread at the
        // bind): the grid coarsens past this, by 1.25 x per try (SurfaceNets). Corner arrays: ~10 bytes per corner.
        public const int MaxCorners = 24000000;

        static readonly Dictionary<ulong, SkinMesh> cache = new Dictionary<ulong, SkinMesh>();
        public const int CacheSize = 4;
        public static int Builds { get; private set; }   // cache misses (tests)
        public static void ClearCache() => cache.Clear();

        static ulong Mix(ulong h, float f) { h ^= (uint)System.BitConverter.SingleToInt32Bits(f); return h * 1099511628211UL; }

        public static ulong Key(SkinField f, Bounds b, float cell)
        {
            ulong h = f.Key();
            h = Mix(Mix(Mix(h, b.center.x), b.center.y), b.center.z);
            h = Mix(Mix(Mix(h, b.size.x), b.size.y), b.size.z);
            return Mix(h, cell);
        }

        // The mesh of f inside b at `cell` metres (cached by Key).
        public static SkinMesh Build(SkinField f, Bounds b, float cell)
        {
            ulong key = Key(f, b, cell);
            if (cache.TryGetValue(key, out SkinMesh m)) return m;
            // bounded: a tuner's rebakes would otherwise keep every old mesh (~10 MB each); a miss with CacheSize held
            // drops them all (the live species rebuild theirs on demand)
            if (cache.Count >= CacheSize) cache.Clear();
            m = BuildFresh(f, b, cell);
            m.Key = key;
            cache[key] = m;
            return m;
        }

        // A real build (no cache).
        public static SkinMesh BuildFresh(SkinField f, Bounds b, float cell)
        {
            var sw = Stopwatch.StartNew();
            var pos = new List<Vector3>(65536);
            var nrm = new List<Vector3>(65536);
            var tris = new List<int>(393216);
            float h = Mathf.Max(Sculpt.MinCell, cell);
            SurfaceNets.Polygonise(f, b.min, b.max, h, MaxCorners, pos, nrm, tris, out float used, true);
            int flips = SurfaceNets.Flips;
            var m = new SkinMesh { Cell = used, Flips = flips };
            m.Folds = SurfaceNets.Unfold(pos, nrm, tris);
            m.Pos = pos.ToArray(); m.Nrm = nrm.ToArray(); m.Tris = tris.ToArray();
            // a non-finite vertex (a crossed cell's surface step that ran off: seen once in ~95k on Vesper's stance skin, no
            // triangle on it) takes its neighbour's place, so the bounds and the skinning stay finite (none elsewhere: as before)
            for (int i = 0; i < m.Pos.Length; i++)
            {
                Vector3 q = m.Pos[i];
                if (q.x - q.x == 0f && q.y - q.y == 0f && q.z - q.z == 0f) continue;
                m.Pos[i] = i > 0 ? m.Pos[i - 1] : (m.Pos.Length > 1 ? m.Pos[1] : Vector3.zero);
                m.Nrm[i] = i > 0 ? m.Nrm[i - 1] : Vector3.up;
            }
            m.dominantPrim = new int[m.Pos.Length];
            for (int i = 0; i < m.Pos.Length; i++) m.dominantPrim[i] = f.Dominant(m.Pos[i]);
            m.BuildMs = sw.Elapsed.TotalMilliseconds;
            Builds++;
            return m;
        }
    }
}
