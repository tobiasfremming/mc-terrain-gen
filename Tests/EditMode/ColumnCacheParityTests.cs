using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // R2 of the 2026-12-16 terrain research report: the column cache must not
    // change the density. Heightfield leaves now compute their 2D height once
    // per grid line (Shaders/Compute/DensityColumnCache.hlsl on the GPU,
    // PlanetField.SampleGrid on the CPU) instead of once per voxel; these
    // compare the cached fill against the uncached reference, voxel for voxel,
    // at one site inside every biome of Config/BiomeWorld (flat) and of
    // Config/PlanetField (planet), plus a biome border and, on the planet, a
    // cube corner where all three triplanar faces blend.
    //
    //  CPU (planet): PlanetField.SampleGrid against Sample per point -- the
    //    same functions in the same order, so bit-identical (asserted == 0).
    //  GPU (flat and planet): TerrainGpuSampler with UseColumnCache on against
    //    off (CSMain evaluating every voxel itself): EXACTLY equal.
    //
    // History: 7756ceb differed by 1.1e-3 (flat Mountain, x ~ -7600) because the
    // cave carve's `precise` made part of CSMain IEEE-strict while CSColumns
    // fused `origin + idx * step` into a mad. With the cached heights precise in
    // both kernels (f77623f) the Unity run measured 0 everywhere, flat and
    // planet, out to ~99 km coordinates -- so any difference now is a
    // regression. Gpu_CacheDiff_ScalesWithCoordinateUlp stays as the
    // diagnostic: it logs |cached - uncached| against ulp(|x|) * (1 + slope).
    // Seams are unaffected: every grid sample a vertex position comes from
    // (regular grids, transition faces, collision grids) is filled through the
    // cache, so two chunks sharing a point use the same kernel's rounding;
    // TerrainMesh.compute evaluates inline only for normals and AO.
    public class ColumnCacheParityTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kPlanetPath = "Assets/TerrainGen/Config/PlanetField.asset";
        const string kComputePath = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const int N = 17;          // grid per side
        const float Step = 2f;     // LOD0-like spacing
        const float GpuTol = 1e-4f;        // diagnostic: near-origin bound
        const float UlpFactor = 8f;        // diagnostic: allowed input-coordinate error, in ulps of |coordinate|

        // ulp of a float of magnitude m
        static float Ulp(float m)
        {
            m = Mathf.Max(Mathf.Abs(m), 1f);
            return Mathf.Pow(2f, Mathf.Floor(Mathf.Log(m, 2f)) - 23f);
        }


        // Horizontal slope of a density grid at voxel i (central differences in
        // x and z, one-sided at the edges); density = h - y there, so this is |grad h|.
        static float GridSlope(float[] g, int nx, int ny, int nz, int i, float step)
        {
            int x = i % nx, y = (i / nx) % ny, z = i / (nx * ny);
            float Gx = 0f, Gz = 0f;
            if (nx > 1) { int x0 = Mathf.Max(0, x - 1), x1 = Mathf.Min(nx - 1, x + 1); Gx = (g[(z * ny + y) * nx + x1] - g[(z * ny + y) * nx + x0]) / ((x1 - x0) * step); }
            if (nz > 1) { int z0 = Mathf.Max(0, z - 1), z1 = Mathf.Min(nz - 1, z + 1); Gz = (g[(z1 * ny + y) * nx + x] - g[(z0 * ny + y) * nx + x]) / ((z1 - z0) * step); }
            return Mathf.Sqrt(Gx * Gx + Gz * Gz);
        }

        // ---- sites ---------------------------------------------------------

        struct Site { public string name; public Vector3 centre; }

        // Surface height at a flat column by bisection on the uncarved field.
        static float FlatSurface(BiomeDensityField world, float x, float z)
        {
            world.TryGetHeightBounds(out float lo, out float hi);
            lo -= 2f; hi += 2f;
            for (int it = 0; it < 40; it++)
            {
                float m = 0.5f * (lo + hi);
                if (world.SampleUncarved(new Vector3(x, m, z), 0f) > 0f) lo = m; else hi = m;
            }
            return 0.5f * (lo + hi);
        }

        // One column deep inside each biome (weight > 0.99, full relief) and one
        // on a border (two biomes each above 0.25), nearest the origin on a
        // 125 m lattice within 8 km.
        static List<Site> FlatSites(BiomeDensityField world)
        {
            int n = world.BiomeCount;
            var sites = new List<Site>();
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> r = stackalloc float[BiomeDensityField.MaxBiomes];
            var found = new bool[n];
            bool border = false;
            for (int ring = 0; ring <= 64 && (!border || Array.IndexOf(found, false) >= 0); ring++)
                for (int ix = -ring; ix <= ring; ix++)
                    for (int iz = -ring; iz <= ring; iz++)
                    {
                        if (Mathf.Max(Mathf.Abs(ix), Mathf.Abs(iz)) != ring) continue;
                        float x = ix * 125f, z = iz * 125f;
                        world.ComputeWeights(x, z, w, r, n);
                        int top = 0, second = -1;
                        for (int i = 1; i < n; i++)
                            if (w[i] > w[top]) { second = top; top = i; }
                            else if (second < 0 || w[i] > w[second]) second = i;
                        if (!found[top] && w[top] > 0.99f && r[top] >= 1f)
                        {
                            found[top] = true;
                            sites.Add(new Site { name = world.biomes[top].name, centre = new Vector3(x, FlatSurface(world, x, z), z) });
                        }
                        if (!border && second >= 0 && w[second] > 0.25f)
                        {
                            border = true;
                            sites.Add(new Site { name = $"border {world.biomes[top].name}/{world.biomes[second].name}",
                                                 centre = new Vector3(x, FlatSurface(world, x, z), z) });
                        }
                    }
            for (int i = 0; i < n; i++) Assert.IsTrue(found[i], $"no interior site for {world.biomes[i].name} within 8 km");
            Assert.IsTrue(border, "no biome border within 8 km");
            return sites;
        }

        // The planet's surface along a direction, by bisection on the radius.
        static Vector3 PlanetSurface(PlanetField planet, Vector3 dir)
        {
            Assert.IsTrue(planet.TryGetSurfaceBand(out float lo, out float hi), "planet surface band");
            lo -= 2f; hi += 2f;
            for (int it = 0; it < 40; it++)
            {
                float m = 0.5f * (lo + hi);
                if (planet.SampleUncarved(planet.center + dir * m, 0f) > 0f) lo = m; else hi = m;
            }
            return planet.center + dir * (0.5f * (lo + hi));
        }

        // One direction deep inside each biome (sphere selection, as the planet
        // uses it), a border, and the (1, 1, 1) cube corner.
        static List<Site> PlanetSites(PlanetField planet)
        {
            var world = (BiomeDensityField)planet.surface;
            int n = world.BiomeCount;
            var sites = new List<Site>();
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> r = stackalloc float[BiomeDensityField.MaxBiomes];
            var found = new bool[n];
            bool border = false;
            const int kDirs = 20000; // Fibonacci sphere, ~2.5 km apart at radius 100 km
            for (int k = 0; k < kDirs && (!border || Array.IndexOf(found, false) >= 0); k++)
            {
                float yy = 1f - 2f * (k + 0.5f) / kDirs, rr = Mathf.Sqrt(1f - yy * yy), phi = k * 2.39996323f;
                var dir = new Vector3(rr * Mathf.Cos(phi), yy, rr * Mathf.Sin(phi));
                world.ComputeWeights3D(dir * planet.radius, w, r, n);
                int top = 0, second = -1;
                for (int i = 1; i < n; i++)
                    if (w[i] > w[top]) { second = top; top = i; }
                    else if (second < 0 || w[i] > w[second]) second = i;
                if (!found[top] && w[top] > 0.99f && r[top] >= 1f)
                {
                    found[top] = true;
                    sites.Add(new Site { name = "planet " + world.biomes[top].name, centre = PlanetSurface(planet, dir) });
                }
                if (!border && second >= 0 && w[second] > 0.25f)
                {
                    border = true;
                    sites.Add(new Site { name = $"planet border {world.biomes[top].name}/{world.biomes[second].name}",
                                         centre = PlanetSurface(planet, dir) });
                }
            }
            for (int i = 0; i < n; i++) Assert.IsTrue(found[i], $"no planet site for {world.biomes[i].name}");
            Assert.IsTrue(border, "no biome border on the planet");
            sites.Add(new Site { name = "planet cube corner", centre = PlanetSurface(planet, new Vector3(1f, 1f, 1f).normalized) });
            return sites;
        }

        static Vector3 Origin(Site s) => s.centre - Vector3.one * (Step * (N - 1) * 0.5f);

        // ---- CPU -----------------------------------------------------------

        [Test]
        public void Cpu_PlanetSampleGrid_BitIdenticalToSample()
        {
            var planet = AssetDatabase.LoadAssetAtPath<PlanetField>(kPlanetPath);
            Assert.IsNotNull(planet, kPlanetPath);
            Assert.IsInstanceOf<BiomeDensityField>(planet.surface, "the planet should wrap the biome world");
            var grid = new float[N * N * N];
            foreach (var site in PlanetSites(planet))
            {
                Vector3 origin = Origin(site);
                planet.SampleGrid(origin, N, N, N, Step, grid);
                int i = 0, diff = 0;
                float maxDiff = 0f;
                for (int z = 0; z < N; z++)
                    for (int y = 0; y < N; y++)
                        for (int x = 0; x < N; x++, i++)
                        {
                            float reference = planet.Sample(origin + new Vector3(x, y, z) * Step, Step);
                            float d = Mathf.Abs(reference - grid[i]);
                            if (d > 0f) diff++;
                            maxDiff = Mathf.Max(maxDiff, d);
                        }
                Debug.Log($"[ColumnCacheParityTests] CPU {site.name} at {site.centre}: {diff} of {grid.Length} differ, max {maxDiff:E2}");
                Assert.AreEqual(0, diff, $"{site.name}: cached grid differs from Sample (max {maxDiff:E2})");
            }
        }

        // ---- GPU -----------------------------------------------------------

        // One batch of requests filled with the cache on or off.
        static float[][] FillGrids(DensityField field, List<(Vector3 origin, int nx, int ny, int nz)> shapes, bool cache,
                                   string label, out int cachedHeights)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            Assert.IsNotNull(cs, kComputePath);
            var outs = new float[shapes.Count][];
            var reqs = new TerrainGpuSampler.Request[shapes.Count];
            for (int i = 0; i < shapes.Count; i++)
            {
                var (o, nx, ny, nz) = shapes[i];
                outs[i] = new float[nx * ny * nz];
                reqs[i] = new TerrainGpuSampler.Request { origin = o, step = Step, countX = nx, countY = ny, countZ = nz, dest = outs[i] };
            }
            using (var sampler = new TerrainGpuSampler(cs))
            {
                sampler.RefreshWorldParams(field);
                Assert.IsTrue(sampler.IsWorldGpuCapable, $"{label}: the world did not resolve to GPU leaves");
                Assert.IsTrue(sampler.ColumnCacheAvailable, "TerrainDensity.compute has no column-cache kernels (did it compile?)");
                sampler.UseColumnCache = cache;
                Assert.IsTrue(sampler.SubmitBatchSync(reqs), $"{label}: GPU dispatch failed");
                cachedHeights = cache ? sampler.CountCachedHeights() : 0;
            }
            return outs;
        }

        // The magnitude of the coordinates a heightfield leaf sees for a grid:
        // flat, |x| and |z|; planet, the face-local components of p - center.
        static float CoordMagnitude(DensityField field, Vector3 origin, int nx, int ny, int nz)
        {
            Vector3 c = field is PlanetField pf ? pf.center : Vector3.zero;
            Vector3 far = origin + new Vector3(nx - 1, ny - 1, nz - 1) * Step;
            float m = 0f;
            foreach (Vector3 p in new[] { origin - c, far - c })
                m = field is PlanetField
                    ? Mathf.Max(m, Mathf.Max(Mathf.Abs(p.x), Mathf.Max(Mathf.Abs(p.y), Mathf.Abs(p.z))))
                    : Mathf.Max(m, Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.z)));
            return m;
        }

        // Fills every site's grid (one batch, plus a 1x1x1 and a thin 9x2x5
        // request so cell offsets of odd shapes are exercised) with the cache
        // on and off; every voxel exactly equal.
        static void GpuCompare(DensityField field, List<Site> sites, string label)
        {
            var shapes = new List<(Vector3 origin, int nx, int ny, int nz)>();
            foreach (var s in sites) shapes.Add((Origin(s), N, N, N));
            shapes.Add((sites[0].centre, 1, 1, 1));
            shapes.Add((sites[sites.Count - 1].centre - new Vector3(8f, 1f, 4f), 9, 2, 5));

            var reference = FillGrids(field, shapes, false, label, out _);
            var cached = FillGrids(field, shapes, true, label, out int heights);
            Assert.Greater(heights, 0, $"{label}: the cache held no heights, so the comparison proves nothing");

            int k = 0;
            foreach (var (o, nx, ny, nz) in shapes)
            {
                string name = k < sites.Count ? sites[k].name : $"{nx}x{ny}x{nz} at {o}";
                float mag = CoordMagnitude(field, o, nx, ny, nz);
                float maxDiff = 0f;
                int worst = 0, differ = 0;
                for (int i = 0; i < reference[k].Length; i++)
                {
                    float d = Mathf.Abs(reference[k][i] - cached[k][i]);
                    if (!(d == 0f)) differ++;                    // NaN counts
                    if (d > maxDiff || float.IsNaN(d)) { maxDiff = d; worst = i; }
                }
                Debug.Log($"[ColumnCacheParityTests] GPU {label} {name}: max |cached - uncached| = {maxDiff:E2} over {reference[k].Length} voxels " +
                          $"({differ} differ; coordinates ~{mag:F0} m, ulp {Ulp(mag):E1})");
                Assert.AreEqual(0, differ, $"{label} {name}: {differ} voxels differ, worst voxel {worst} ({reference[k][worst]} vs {cached[k][worst]})");
                k++;
            }
            Debug.Log($"[ColumnCacheParityTests] GPU {label}: {heights} heights cached for {shapes.Count} requests");
        }

        // Root cause of the cached/uncached difference: one Mountain-only world
        // (weight 1, relief 1, so density = h - y), the same 17^3 grid shape at
        // growing distance from the origin. If the difference is float rounding
        // of the leaf's input coordinate (the two kernels contracting
        // origin + i * step, x / scale or p * freq differently), it is
        // proportional to ulp(|x|) * (1 + slope) and below 1e-4 near the origin;
        // a logic difference (wrong coordinate, filter width, cell) would not
        // scale like that. Also logs CPU Sample against both, for the CPU/GPU
        // impact.
        [Test, Category("GPU")]
        public void Gpu_CacheDiff_ScalesWithCoordinateUlp()
        {
            var mountain = AssetDatabase.LoadAssetAtPath<Biome>("Assets/TerrainGen/Config/MountainBiome.asset");
            Assert.IsNotNull(mountain);
            var world = ScriptableObject.CreateInstance<BiomeDensityField>();
            try
            {
                world.biomes = new[] { mountain };
                world.caves = null;
                var centres = new[] { new Vector2(37f, -21f), new Vector2(600f, 450f), new Vector2(-7600f, 6600f), new Vector2(60000f, -45000f) };
                var shapes = new List<(Vector3 origin, int nx, int ny, int nz)>();
                foreach (var c in centres)
                    shapes.Add((Origin(new Site { centre = new Vector3(c.x, FlatSurface(world, c.x, c.y), c.y) }), N, N, N));
                var u = FillGrids(world, shapes, false, "mountain-only", out _);
                var cc = FillGrids(world, shapes, true, "mountain-only", out int heights);
                Assert.Greater(heights, 0, "the cache held no heights");
                float nearMax = 0f;
                for (int k = 0; k < shapes.Count; k++)
                {
                    var (o, nx, ny, nz) = shapes[k];
                    float mag = CoordMagnitude(world, o, nx, ny, nz), ulp = Ulp(mag);
                    float maxDiff = 0f, maxRatio = 0f, cpuU = 0f, cpuC = 0f, slopeAtMax = 0f;
                    for (int i = 0; i < u[k].Length; i++)
                    {
                        float d = Mathf.Abs(u[k][i] - cc[k][i]);
                        float slope = GridSlope(u[k], nx, ny, nz, i, Step);
                        if (d > maxDiff) { maxDiff = d; slopeAtMax = slope; }
                        maxRatio = Mathf.Max(maxRatio, d / (ulp * (1f + slope)));
                        if (i % 97 == 0) // CPU on a sparse subset (CPU Sample is slow)
                        {
                            Vector3 p = o + new Vector3(i % nx, (i / nx) % ny, i / (nx * ny)) * Step;
                            float cpu = world.Sample(p, Step);
                            cpuU = Mathf.Max(cpuU, Mathf.Abs(cpu - u[k][i]));
                            cpuC = Mathf.Max(cpuC, Mathf.Abs(cpu - cc[k][i]));
                        }
                    }
                    if (k == 0) nearMax = maxDiff;
                    Debug.Log($"[ColumnCacheParityTests] ulp scaling: |x| ~{mag:F0} m (ulp {ulp:E2}): max |cached - uncached| {maxDiff:E2} " +
                              $"(slope there {slopeAtMax:F2}), max diff / (ulp * (1 + slope)) {maxRatio:F2}; " +
                              $"CPU vs GPU uncached {cpuU:E2}, CPU vs GPU cached {cpuC:E2}");
                    Assert.LessOrEqual(maxRatio, UlpFactor, $"|x| ~{mag:F0}: the difference is larger than coordinate rounding explains");
                }
                Assert.LessOrEqual(nearMax, GpuTol, "near the origin the cached and uncached heights should agree to 1e-4");
            }
            finally { UnityEngine.Object.DestroyImmediate(world); }
        }

        [Test, Category("GPU")]
        public void Gpu_Flat_CachedMatchesUncached()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(world, kWorldPath);
            GpuCompare(world, FlatSites(world), "flat");
        }

        [Test, Category("GPU")]
        public void Gpu_Planet_CachedMatchesUncached()
        {
            var planet = AssetDatabase.LoadAssetAtPath<PlanetField>(kPlanetPath);
            Assert.IsNotNull(planet, kPlanetPath);
            GpuCompare(planet, PlanetSites(planet), "planet");
        }
    }
}
