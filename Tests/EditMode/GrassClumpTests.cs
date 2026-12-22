using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 2 (grass-ghost): Voronoi clumps and the 32-byte blade record.
    // GrassClumpCpu mirrors GrassCommon.hlsl's GrassClumpAt. Written offline: UNRUN in Unity so far.
    public class GrassClumpTests
    {
        const float kCell = 1.8f;

        // Two chunks meeting at a tile edge evaluate the clump on either side of
        // it: the id must not change across the edge unless the point is on a
        // Voronoi border. x = 16 is a chunk edge (not a cell line); x = 16.2 is a
        // cell line of the 1.8 m grid, where the 3x3 neighbourhood switches cells.
        [Test]
        public void Clump_IsContinuousAcrossTileEdge()
        {
            var rng = new System.Random(1234);
            var dx = new Vector3(1e-4f, 0f, 0f);
            int checkedCount = 0;
            foreach (float x in new[] { 16f, 9f * kCell })
            {
                for (int i = 0; i < 200; i++)
                {
                    var p = new Vector3(x, (float)rng.NextDouble() * 20f, (float)(rng.NextDouble() * 400.0 - 200.0));
                    var a = GrassClumpCpu.At(p - dx, Vector3.up, kCell);
                    var b = GrassClumpCpu.At(p + dx, Vector3.up, kCell);
                    if (GrassClumpCpu.At(p, Vector3.up, kCell).gap < 1e-3f) continue;   // on a Voronoi border
                    checkedCount++;
                    Assert.AreEqual(a.id, b.id, "clump id across the edge at " + p);
                    Assert.AreEqual(a.centre, b.centre, "clump centre at " + p);
                    Assert.AreEqual(a.heightScale, b.heightScale, "clump height at " + p);
                }
            }
            Assert.Greater(checkedCount, 300, "most points are off a border");
        }

        [Test]
        public void Clump_DeterministicFromSeed()
        {
            var p = new Vector3(37.25f, 4.5f, -112.75f);
            var a = GrassClumpCpu.At(p, Vector3.up, kCell);
            var b = GrassClumpCpu.At(p, Vector3.up, kCell);
            Assert.AreEqual(a, b);
        }

        // Look pass 1 Task 1 (Review Focus 2): with the domain-warped, border-aware pull the density across a clump
        // border is never a zero line. 20k uniform roots over 6 x 6 cells, pulled like CSScatter (clumpPull 0.3, warp
        // 0.35); for every border (clump pair) the 0.1 m strip F2-F1 < 0.1 m (half-width 0.05 m) must hold at least 30%
        // of the mean density, averaged over the strip's length (its area from a 2.5 cm reference grid). Only the inner
        // 4 x 4 cells are judged (roots from outside can pull in), and only strips expecting >= 12 roots (Poisson noise; offline mirror of this exact seed: 40 judged, worst 0.52).
        [Test]
        public void Clump_BorderDensityNotZeroLine()
        {
            const float warp = 0.35f, pull = 0.3f, strip = 0.1f, gridStep = 0.025f;
            var up = Vector3.up;
            var origin = new Vector2(37.3f, -12.1f);
            float size = 6f * kCell, lo = kCell, hi = 5f * kCell;
            var rng = new System.Random(20261221);

            var pulledIn = new System.Collections.Generic.Dictionary<ulong, int>();
            int innerCount = 0;
            for (int i = 0; i < 20000; i++)
            {
                var p = new Vector3(origin.x + (float)rng.NextDouble() * size, 0f, origin.y + (float)rng.NextDouble() * size);
                Vector2 q = GrassClumpCpu.PulledPlane(p, up, kCell, warp, pull);
                if (q.x < origin.x + lo || q.x > origin.x + hi || q.y < origin.y + lo || q.y > origin.y + hi) continue;
                innerCount++;
                var c = GrassClumpCpu.At(new Vector3(q.x, 0f, q.y), up, kCell, warp);
                if (c.gap >= strip) continue;
                ulong key = Key(c.id, c.secondId);
                pulledIn.TryGetValue(key, out int n);
                pulledIn[key] = n + 1;
            }
            float innerArea = (hi - lo) * (hi - lo);
            float meanDensity = innerCount / innerArea;

            var cellsIn = new System.Collections.Generic.Dictionary<ulong, int>();
            int steps = Mathf.RoundToInt((hi - lo) / gridStep);
            for (int y = 0; y < steps; y++)
            for (int x = 0; x < steps; x++)
            {
                var p = new Vector3(origin.x + lo + (x + 0.5f) * gridStep, 0f, origin.y + lo + (y + 0.5f) * gridStep);
                var c = GrassClumpCpu.At(p, up, kCell, warp);
                if (c.gap >= strip) continue;
                ulong key = Key(c.id, c.secondId);
                cellsIn.TryGetValue(key, out int n);
                cellsIn[key] = n + 1;
            }

            int judged = 0;
            float worst = float.MaxValue;
            foreach (var kv in cellsIn)
            {
                float expected = kv.Value * gridStep * gridStep * meanDensity;
                if (expected < 12f) continue;
                judged++;
                pulledIn.TryGetValue(kv.Key, out int got);
                float ratio = got / expected;
                worst = Mathf.Min(worst, ratio);
                Assert.GreaterOrEqual(ratio, 0.3f, $"border strip {kv.Key:X16}: {got} roots, {expected:F1} expected at the mean density");
            }
            Debug.Log($"[GrassClumpTests] {judged} border strips judged, worst {worst:F2} of the mean density");
            Assert.Greater(judged, 15, "enough borders judged");
        }

        // Look pass 1 Task 2 (Task 1 review fix): the clump height feather is continuous everywhere, also where three
        // clumps meet. Points 1 mm apart may differ by at most 0.03 in unit height. Offline mirror (other RNG, 50k
        // points): the new gap-weighted 3x3 mean peaks at 0.0105 per mm; the old "mean with the second-nearest" had 18
        // steps over 0.03 (up to 0.38) along the bisectors inside a cell.
        [Test]
        public void Clump_HeightFeatherHasNoStep()
        {
            var rng = new System.Random(20261221);
            float worst = 0f;
            for (int i = 0; i < 50000; i++)
            {
                var p = new Vector3((float)rng.NextDouble() * 200f - 100f, 0f, (float)rng.NextDouble() * 200f - 100f);
                float a = (float)rng.NextDouble() * 6.2831853f;
                var p2 = p + 0.001f * new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                float d = Mathf.Abs(GrassClumpCpu.HeightUnit(GrassClumpCpu.At(p, Vector3.up, kCell, 0.35f))
                                  - GrassClumpCpu.HeightUnit(GrassClumpCpu.At(p2, Vector3.up, kCell, 0.35f)));
                worst = Mathf.Max(worst, d);
                Assert.Less(d, 0.03f, "height step at " + p);
            }
            Debug.Log($"[GrassClumpTests] worst feather change over 1 mm: {worst:F4}");
        }

        // Grass ground pass Task 1 (Review Focus 1): the ground's coverage (GrassGroundCoverage, mirror
        // GrassClumpCpu.GroundCoverage) is low where CSScatter's pulled roots are actually missing. 40k uniform roots over
        // 6 x 6 cells, pulled like CSScatter (the asset's clump settings, meadow only), binned into 10 cm cells over the
        // inner 4 x 4 clump cells: the mean coverage of the cells with no root must be below the mean of the dense cells
        // (count above the 75th percentile). Offline JS mirror (other RNG): ~225 empty cells at 0.66 vs ~800 dense at 0.83.
        [Test]
        public void Ground_CoverageMatchesScatter()
        {
            const float warp = 0.35f, pull = 0.3f, bin = 0.1f;
            var clumpParams = new Vector4(kCell, 0.25f, pull, 0.25f);
            var clumpParams2 = new Vector4(warp, 0.55f, 0.5f, 0.5f);
            var typeW = new Vector4(1f, 0f, 0f, 0f);
            var typeDensity = new Vector4(1f, 1.2f, 1f, 1f);
            var typeCell = Vector4.one;
            var up = Vector3.up;
            var origin = new Vector2(37.3f, -12.1f);
            float size = 6f * kCell, lo = kCell, hi = 5f * kCell;
            int nb = Mathf.RoundToInt((hi - lo) / bin);
            var counts = new int[nb * nb];
            var rng = new System.Random(20261222);
            for (int i = 0; i < 40000; i++)
            {
                var p = new Vector3(origin.x + (float)rng.NextDouble() * size, 0f, origin.y + (float)rng.NextDouble() * size);
                Vector2 q = GrassClumpCpu.PulledPlane(p, up, kCell, warp, pull);
                int bx = Mathf.FloorToInt((q.x - origin.x - lo) / bin), bz = Mathf.FloorToInt((q.y - origin.y - lo) / bin);
                if (bx < 0 || bz < 0 || bx >= nb || bz >= nb) continue;
                counts[bz * nb + bx]++;
            }
            var sorted = (int[])counts.Clone();
            System.Array.Sort(sorted);
            int q75 = sorted[sorted.Length * 3 / 4];

            double zeroSum = 0.0, denseSum = 0.0;
            int zeroN = 0, denseN = 0;
            for (int bz = 0; bz < nb; bz++)
            for (int bx = 0; bx < nb; bx++)
            {
                int n = counts[bz * nb + bx];
                if (n != 0 && n <= q75) continue;
                var c = new Vector3(origin.x + lo + (bx + 0.5f) * bin, 0f, origin.y + lo + (bz + 0.5f) * bin);
                float cov = GrassClumpCpu.GroundCoverage(c, up, clumpParams, clumpParams2, typeW, typeDensity, typeCell, 1);
                Assert.That(cov, Is.InRange(0f, 1f), "coverage is 0..1");
                if (n == 0) { zeroSum += cov; zeroN++; } else { denseSum += cov; denseN++; }
            }
            Assert.Greater(zeroN, 20, "enough empty cells");
            Assert.Greater(denseN, 100, "enough dense cells");
            double zeroMean = zeroSum / zeroN, denseMean = denseSum / denseN;
            Debug.Log($"[GrassClumpTests] ground coverage: {zeroN} empty cells mean {zeroMean:F3}, {denseN} dense cells mean {denseMean:F3}");
            Assert.Less(zeroMean, denseMean, "empty cells read as less covered than dense ones");
            Assert.Greater(denseMean - zeroMean, 0.1, "by a clear margin (JS mirror: 0.83 - 0.66)");
        }

        // Straws/thatch/ground pass Task 3 (Review Focus 4): the ground's baked coverage (GrassCoverageBake.compute writes
        // GrassGroundCoverage at texel centres into an R8 texture; GrassLabGround.shader samples it bilinearly) matches
        // the analytic coverage. CPU mirror: GrassCoverageBake.Layout / TexelCentre / QuantizeR8 / SampleBilinear over
        // GrassClumpCpu.GroundCoverage, the asset's clump settings, meadow only, 0.1 m texels over 4 x 4 clump cells.
        // GrassGroundCoverage itself jumps (up to ~0.35 within 1 mm) where the second-nearest clump point switches inside
        // the pull band, and is steep near its det clamp, so no bilinear bake is within 0.05 everywhere. Checked:
        //   texel centres reproduce the function (R8 quantisation only);
        //   where the bilinear footprint stays in one (nearest, second-nearest) pair (the function is continuous there):
        //     at least 97% of points within 0.05, mean error below 0.012 (offline .NET run: 98.3%, 0.0071);
        //   everywhere: mean error below 0.02 (offline: 0.011, 95th percentile 0.046);
        //   outside the rect, or with nothing baked: 1.
        [Test]
        public void Ground_BakedCoverageMatchesAnalytic()
        {
            var clumpParams = new Vector4(kCell, 0.25f, 0.3f, 0.25f);
            var clumpParams2 = new Vector4(0.35f, 0.55f, 0.5f, 0.5f);
            var typeW = new Vector4(1f, 0f, 0f, 0f);
            var typeDensity = new Vector4(1f, 1.2f, 1f, 1f);
            var typeCell = Vector4.one;
            var min = new Vector2(37.3f, -12.1f);
            var size = new Vector2(4f * kCell, 4f * kCell);
            GrassCoverageBake.Layout(size, GrassCoverageBake.DefaultTexel, out int w, out int h, out float t);
            Assert.AreEqual(72, w, "7.2 m at 0.1 m texels");
            Assert.AreEqual(72, h);
            Assert.AreEqual(0.1f, t, 1e-6f);

            float Analytic(Vector2 p) => GrassClumpCpu.GroundCoverage(new Vector3(p.x, 0f, p.y), Vector3.up, clumpParams, clumpParams2,
                                                                       typeW, typeDensity, typeCell, 1);
            ulong Pair(Vector2 p)
            {
                var c = GrassClumpCpu.At(new Vector3(p.x, 0f, p.y), Vector3.up, kCell, clumpParams2.x);
                return ((ulong)c.id << 32) | c.secondId;
            }
            var tex = new float[w * h];
            var pair = new ulong[w * h];
            for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                var c = GrassCoverageBake.TexelCentre(min, t, i, j);
                tex[j * w + i] = GrassCoverageBake.QuantizeR8(Analytic(c));
                pair[j * w + i] = Pair(c);
            }
            var rect = GrassCoverageBake.ShaderRect(min, w, h, t);

            var rng = new System.Random(20261222);
            for (int k = 0; k < 200; k++)
            {
                int i = rng.Next(w), j = rng.Next(h);
                var c = GrassCoverageBake.TexelCentre(min, t, i, j);
                Assert.AreEqual(Analytic(c), GrassCoverageBake.SampleBilinear(tex, w, h, rect, c), 0.5f / 255f + 1e-4f, "texel centre " + c);
            }

            const int n = 20000;
            int smoothN = 0, smoothOk = 0;
            double smoothSum = 0.0, allSum = 0.0;
            for (int k = 0; k < n; k++)
            {
                // inside the texel-centre hull: the outer half texel clamps to the edge texels (the lab ground ends there)
                var p = new Vector2(min.x + 0.5f * t + (float)rng.NextDouble() * (size.x - t), min.y + 0.5f * t + (float)rng.NextDouble() * (size.y - t));
                float d = Mathf.Abs(GrassCoverageBake.SampleBilinear(tex, w, h, rect, p) - Analytic(p));
                allSum += d;
                int i0 = Mathf.FloorToInt((p.x - min.x) / t - 0.5f), j0 = Mathf.FloorToInt((p.y - min.y) / t - 0.5f);
                ulong k0 = pair[j0 * w + i0];
                if (pair[j0 * w + i0 + 1] != k0 || pair[(j0 + 1) * w + i0] != k0 || pair[(j0 + 1) * w + i0 + 1] != k0) continue;
                smoothN++;
                smoothSum += d;
                if (d <= 0.05f) smoothOk++;
            }
            double okFrac = smoothOk / (double)smoothN, smoothMean = smoothSum / smoothN, allMean = allSum / n;
            Debug.Log($"[GrassClumpTests] baked coverage: {smoothN} continuous footprints, {okFrac:P1} within 0.05, mean {smoothMean:F4}; all {n}: mean {allMean:F4}");
            Assert.Greater(smoothN, n / 2, "most footprints lie in one clump pair");
            Assert.Greater(okFrac, 0.97, "continuous region: within 0.05");
            Assert.Less(smoothMean, 0.012, "continuous region: mean error");
            Assert.Less(allMean, 0.02, "overall mean error");

            Assert.AreEqual(1f, GrassCoverageBake.SampleBilinear(tex, w, h, rect, min - Vector2.one), "outside the rect: 1");
            Assert.AreEqual(1f, GrassCoverageBake.SampleBilinear(tex, w, h, Vector4.zero, min + 0.5f * size), "nothing baked: 1");
        }

        static ulong Key(uint a, uint b) => a < b ? ((ulong)a << 32) | b : ((ulong)b << 32) | a;

        // Look pass 1 Task 1: the facing / tilt-azimuth / tilt / bend word packs and reads back (9 + 7 + 8 + 8 bits).
        [Test]
        public void Record_FacingTiltRoundTrip()
        {
            float facing = 4.1f, az = 1.3f, tiltSin = 0.27f, bend = 0.8f;
            uint w = GrassBladeCpu.PackFacingTilt(facing, az, tiltSin, bend);
            Assert.AreEqual(facing, GrassBladeCpu.Facing(w), 6.2831853f / 512f, "facing");
            Assert.AreEqual(az, GrassBladeCpu.TiltAzimuth(w), 6.2831853f / 128f, "azimuth");
            Assert.AreEqual(tiltSin, GrassBladeCpu.TiltSin(w), 1f / 255f, "tilt");
            Assert.AreEqual(0u, GrassBladeCpu.PackFacingTilt(6.2831853f - 1e-5f, 0f, 0f, 0f) & GrassBladeCpu.FacingMask, "2 pi wraps to 0");
        }

        [Test]
        public void Blade_StrideIs32()
        {
            Assert.AreEqual(32, Marshal.SizeOf<GrassSystem.Blade>());
            Assert.AreEqual(GrassSystem.BladeStride, Marshal.SizeOf<GrassSystem.Blade>());
        }
    }
}
