using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 1 of the per-chunk biome materials plan: BiomeStyleMask, the
    // per-chunk style mask. The proof that matters: a style left out of a
    // chunk's mask has shading weight <= ShadeThreshold at every point of the
    // chunk. Truth is dense sampling of the real weights
    // (BiomeDensityField.ComputeWeights / ComputeWeights3D, then the shading
    // step of BiomeSelectGlobals.hlsl MC_BiomeShadeWeights). One seed per test.
    public class BiomeStyleMaskTests
    {
        const int kSeed = 20261219;
        const string kFlatWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kPlanet = "Assets/TerrainGen/Config/PlanetField.asset";
        const string kRockLab = "Assets/TerrainGen/Config/RockLab/RockLabWorld.asset";
        const string kSulfurWorld = "Assets/TerrainGen/Config/Test/SulfurWorld.asset";
        const string kGolden = "Assets/TerrainGen/Tests/EditMode/Data/biome_style_mask_golden.json";
        const int kLevels = 6;          // S = 16 * 2^k m, the clipmap's chunk sizes
        const int kPerLevel = 60;       // half where Compute gives >= 2 bits
        const int kMaxCandidates = 400; // per level, while looking for the two halves
        const float kFlatSpan = 40000f; // flat worlds: chunks in [-span, span)^2
        const float kTileArea = 1600f;  // RockLab tiles: x, z in [0, 1600]

        enum Kind { Flat, Planet, Tiles }

        static void Log(string s)
        {
            TestContext.WriteLine(s);
#if UNITY_5_3_OR_NEWER
            Debug.Log(s);
#endif
        }

        static BiomeDensityField LoadWorld(string path)
        {
            var w = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(path);
            Assert.IsNotNull(w, path);
            return w;
        }

        static PlanetField LoadPlanet(out BiomeDensityField surface)
        {
            var pf = AssetDatabase.LoadAssetAtPath<PlanetField>(kPlanet);
            Assert.IsNotNull(pf, kPlanet);
            surface = pf.surface as BiomeDensityField;
            Assert.IsNotNull(surface, kPlanet + ": surface is not a BiomeDensityField");
            return pf;
        }

        // ------------------------------------------------------------ truth

        // Styles shaded at one point, from the partition-of-unity weights w:
        // pow(max(w, 1e-4), 1 / max(blendSharpness, 0.01)) renormalised by
        // max(sum, 1e-4) (BiomeSelectGlobals.hlsl:57), then > ShadeThreshold.
        // Styles and exponents come from the Biome assets, not from the params.
        // An empty slot shades as Sand with exponent 1, as the shader does
        // (PublishBiomeShadingGlobals writes it as _BiomeShadeA = (0, 1, ..)).
        static uint ShadedStyles(BiomeDensityField world, Span<float> w, int n)
        {
            Span<float> sw = stackalloc float[BiomeDensityField.MaxBiomes];
            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                var b = world.biomes[i];
                float k = 1f / Mathf.Max(b != null ? b.blendSharpness : 1f, 0.01f);
                sw[i] = Mathf.Pow(Mathf.Max(w[i], 1e-4f), k);
                sum += sw[i];
            }
            sum = Mathf.Max(sum, 1e-4f);
            uint m = 0u;
            for (int i = 0; i < n; i++)
                if (sw[i] / sum > BiomeStyleMask.ShadeThreshold)
                    m |= 1u << (world.biomes[i] != null ? (int)world.biomes[i].surfaceStyle : 0);
            return m;
        }

        // OR over a 33 x 33 grid over the (x, z) footprint + 128 random points.
        static uint TruthFlat(BiomeDensityField world, Vector3 min, Vector3 max, System.Random rng)
        {
            int n = world.BiomeCount;
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            uint m = 0u;
            const int D = 33;
            for (int i = 0; i < D; i++)
                for (int j = 0; j < D; j++)
                {
                    float x = min.x + (max.x - min.x) * (i / (float)(D - 1));
                    float z = min.z + (max.z - min.z) * (j / (float)(D - 1));
                    world.ComputeWeights(x, z, w, n);
                    m |= ShadedStyles(world, w, n);
                }
            for (int e = 0; e < 128; e++)
            {
                float x = min.x + (max.x - min.x) * (float)rng.NextDouble();
                float z = min.z + (max.z - min.z) * (float)rng.NextDouble();
                world.ComputeWeights(x, z, w, n);
                m |= ShadedStyles(world, w, n);
            }
            return m;
        }

        // OR over a 9^3 grid in the box + 128 random points; selection at
        // normalize(p - center) * radius, as PlanetField does.
        static uint TruthPlanet(PlanetField pf, BiomeDensityField world, Vector3 min, Vector3 max, System.Random rng)
        {
            int n = world.BiomeCount;
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            uint m = 0u;
            const int D = 9;
            for (int i = 0; i < D; i++)
                for (int j = 0; j < D; j++)
                    for (int l = 0; l < D; l++)
                    {
                        var p = new Vector3(min.x + (max.x - min.x) * (i / (float)(D - 1)),
                                            min.y + (max.y - min.y) * (j / (float)(D - 1)),
                                            min.z + (max.z - min.z) * (l / (float)(D - 1)));
                        world.ComputeWeights3D((p - pf.center).normalized * pf.radius, w, n);
                        m |= ShadedStyles(world, w, n);
                    }
            for (int e = 0; e < 128; e++)
            {
                var p = new Vector3(min.x + (max.x - min.x) * (float)rng.NextDouble(),
                                    min.y + (max.y - min.y) * (float)rng.NextDouble(),
                                    min.z + (max.z - min.z) * (float)rng.NextDouble());
                world.ComputeWeights3D((p - pf.center).normalized * pf.radius, w, n);
                m |= ShadedStyles(world, w, n);
            }
            return m;
        }

        // ------------------------------------------------------------ boxes

        static void RandomBox(Kind kind, PlanetField pf, float S, System.Random rng, out Vector3 min, out Vector3 max)
        {
            switch (kind)
            {
                case Kind.Planet:
                {
                    Vector3 d;
                    while (true)
                    {
                        d = new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f);
                        float l = d.magnitude;
                        if (l > 0.1f && l <= 1f) { d /= l; break; }
                    }
                    // near the surface, like the model's planet_chunks: R + [-50, 150] m
                    Vector3 p = pf.center + d * (pf.radius + (float)(rng.NextDouble() * 200.0 - 50.0));
                    min = new Vector3(Mathf.Floor(p.x / S) * S, Mathf.Floor(p.y / S) * S, Mathf.Floor(p.z / S) * S);
                    max = min + new Vector3(S, S, S);
                    return;
                }
                case Kind.Tiles:
                {
                    int cells = Mathf.Max(1, (int)(kTileArea / S));
                    float x0 = rng.Next(0, cells) * S, z0 = rng.Next(0, cells) * S;
                    min = new Vector3(x0, -20f, z0);
                    max = new Vector3(x0 + S, -20f + S, z0 + S);
                    return;
                }
                default:
                {
                    int cells = (int)(kFlatSpan / S);
                    float x0 = rng.Next(-cells, cells) * S, z0 = rng.Next(-cells, cells) * S;
                    min = new Vector3(x0, -20f, z0);
                    max = new Vector3(x0 + S, -20f + S, z0 + S);
                    return;
                }
            }
        }

        struct Box { public Vector3 min, max; public uint mask; }

        // kPerLevel boxes of level k: half where Compute gives >= 2 bits (the
        // boundary chunks), half where it gives one, topped up from either
        // side when a level has too few of one kind (level 5 has almost no
        // single-style chunks).
        static List<Box> PickBoxes(Kind kind, in BiomeStyleMaskParams p, PlanetField pf, int level, System.Random rng)
        {
            float S = 16f * (1 << level);
            var multi = new List<Box>();
            var single = new List<Box>();
            for (int c = 0; c < kMaxCandidates && (multi.Count < kPerLevel / 2 || single.Count < kPerLevel / 2); c++)
            {
                RandomBox(kind, pf, S, rng, out Vector3 min, out Vector3 max);
                uint m = BiomeStyleMask.Compute(p, min, max);
                var b = new Box { min = min, max = max, mask = m };
                (BiomeStyleMask.BitCount(m) >= 2 ? multi : single).Add(b);
            }
            var picked = new List<Box>();
            int half = kPerLevel / 2;
            for (int i = 0; i < Math.Min(half, multi.Count); i++) picked.Add(multi[i]);
            for (int i = 0; i < Math.Min(half, single.Count); i++) picked.Add(single[i]);
            for (int i = half; i < multi.Count && picked.Count < kPerLevel; i++) picked.Add(multi[i]);
            for (int i = half; i < single.Count && picked.Count < kPerLevel; i++) picked.Add(single[i]);
            return picked;
        }

        struct LevelStats { public int chunks, multi, overChunks, extraBits, maskBits, truthBits; }

        // Every level: no box may exclude a style the truth shades.
        static LevelStats[] RunExclusion(Kind kind, BiomeDensityField world, PlanetField pf, bool assert)
        {
            var p = BiomeStyleMaskParams.From(world, kind == Kind.Planet ? pf : null);
            Assert.IsTrue(p.valid, "params invalid");
            Assert.AreEqual(kind == Kind.Tiles, p.tiles, "lab tiles flag");
            var rng = new System.Random(kSeed);
            var stats = new LevelStats[kLevels];
            for (int k = 0; k < kLevels; k++)
            {
                var boxes = PickBoxes(kind, p, pf, k, rng);
                Assert.AreEqual(kPerLevel, boxes.Count, $"level {k}: boxes");
                foreach (var b in boxes)
                {
                    uint truth = kind == Kind.Planet ? TruthPlanet(pf, world, b.min, b.max, rng) : TruthFlat(world, b.min, b.max, rng);
                    if (assert)
                        Assert.AreEqual(0u, truth & ~b.mask, $"level {k} box {b.min}..{b.max}: excluded {truth & ~b.mask:X} (mask {b.mask:X}, truth {truth:X})");
                    ref var s = ref stats[k];
                    s.chunks++;
                    if (BiomeStyleMask.BitCount(b.mask) >= 2) s.multi++;
                    if ((b.mask & ~truth) != 0u) s.overChunks++;
                    s.extraBits += BiomeStyleMask.BitCount(b.mask & ~truth);
                    s.maskBits += BiomeStyleMask.BitCount(b.mask);
                    s.truthBits += BiomeStyleMask.BitCount(truth);
                }
            }
            return stats;
        }

        [Test]
        public void Mask_NeverExcludesAShadedStyle_Flat()
        {
            RunExclusion(Kind.Flat, LoadWorld(kFlatWorld), null, true);
        }

        [Test]
        public void Mask_NeverExcludesAShadedStyle_Planet()
        {
            var pf = LoadPlanet(out var surface);
            RunExclusion(Kind.Planet, surface, pf, true);
        }

        [Test]
        public void Mask_NeverExcludesAShadedStyle_LabTiles()
        {
            RunExclusion(Kind.Tiles, LoadWorld(kRockLab), null, true);
        }

        // ------------------------------------------------------------ golden

        [Serializable] public class GoldenBox { public int level; public float[] min; public float[] max; public int mask; public int truth; }
        [Serializable] public class GoldenWorld { public string asset; public bool planet; public GoldenBox[] boxes; }
        [Serializable] public class Golden { public int nodesPerAxis; public GoldenWorld[] worlds; }

        internal static Golden LoadGolden()
        {
            Assert.IsTrue(File.Exists(kGolden), kGolden);
            var g = JsonUtility.FromJson<Golden>(File.ReadAllText(kGolden));
            Assert.IsNotNull(g, kGolden);
            Assert.IsNotNull(g.worlds, kGolden + ": worlds");
            return g;
        }

        internal static BiomeStyleMaskParams GoldenParams(GoldenWorld gw)
        {
            if (gw.planet)
            {
                var pf = AssetDatabase.LoadAssetAtPath<PlanetField>(gw.asset);
                Assert.IsNotNull(pf, gw.asset);
                return BiomeStyleMaskParams.From(pf.surface as BiomeDensityField, pf);
            }
            return BiomeStyleMaskParams.From(LoadWorld(gw.asset), null);
        }

        // The Python model's masks (G = 32, float64) for 173 boxes. float32 vs
        // float64 at the threshold, and LipschitzFbm2 6.0 vs the model's 5.984,
        // may flip a bit or three; no box may exclude a style the model's
        // dense truth shades.
        [Test]
        public void Mask_MatchesPythonGolden()
        {
            var g = LoadGolden();
            Assert.AreEqual(BiomeStyleMask.NodesPerAxis, g.nodesPerAxis, "nodesPerAxis");
            int total = 0, same = 0;
            var diffs = new List<string>();
            foreach (var gw in g.worlds)
            {
                var p = GoldenParams(gw);
                Assert.IsTrue(p.valid, gw.asset);
                foreach (var b in gw.boxes)
                {
                    var min = new Vector3(b.min[0], b.min[1], b.min[2]);
                    var max = new Vector3(b.max[0], b.max[1], b.max[2]);
                    uint m = BiomeStyleMask.Compute(p, min, max);
                    uint truth = (uint)b.truth;
                    total++;
                    // never below the model's proven mask: this is what sees a
                    // weakened Lipschitz margin, which sparse truth cannot
                    Assert.AreEqual(0u, (uint)b.mask & ~m, $"{gw.asset} level {b.level} box {min}..{max}: C# {m:X} drops model bits {(uint)b.mask & ~m:X}");
                    if (m == (uint)b.mask) same++;
                    else diffs.Add($"{gw.asset} level {b.level} {min}..{max}: C# {m:X} model {b.mask:X}");
                    Assert.AreEqual(0u, truth & ~m, $"{gw.asset} level {b.level} box {min}..{max}: excluded {truth & ~m:X} (mask {m:X}, truth {truth:X})");
                }
            }
            foreach (var d in diffs) Log("[BiomeStyleMask golden] " + d);
            Assert.AreEqual(173, total, "golden boxes");
            Assert.GreaterOrEqual(same, 170, $"masks equal to the model: {same} of {total}");
        }

        // ------------------------------------------------------------ small cases

        [Test]
        public void Mask_SingleBiomeWorld_IsItsStyle()
        {
            var p = BiomeStyleMaskParams.From(LoadWorld(kSulfurWorld), null);
            Assert.IsTrue(p.valid);
            var rng = new System.Random(kSeed);
            for (int k = 0; k < kLevels; k++)
                for (int c = 0; c < 10; c++)
                {
                    RandomBox(Kind.Flat, null, 16f * (1 << k), rng, out Vector3 min, out Vector3 max);
                    Assert.AreEqual(1u << 8, BiomeStyleMask.Compute(p, min, max), $"level {k} box {min}..{max}");
                }
        }

        // An empty slot shades as Sand at its floor weight 1e-4 / sum(sw): at a
        // junction of three real biomes with blendSharpness 0.2 (exponent 5)
        // that is 1e-4 / (3 * 3^-5) = 0.008 > 0.003. The mask must say Sand
        // there even though no real biome is Sand. Flat world, seed 99,
        // regionScale 1000, sharpness 150 (BiomeWorld's), slots Canyon, Frost,
        // Mountain, empty. Weights below mirror BiomeDensityField.ComputeWeights
        // (softmax of Fbm + bias, -10 for the empty slot); built from raw
        // values so no assets are needed.
        [Test]
        public void Mask_EmptySlotAtSharpJunction_IncludesSand()
        {
            const uint seed = 99u; const float region = 1000f, sharp = 150f;
            int[] styles = { (int)Biome.SurfaceStyle.Canyon, (int)Biome.SurfaceStyle.Frost, (int)Biome.SurfaceStyle.Mountain, -1 };
            float[] bias = { 0.4f, 0.3f, 0.35f, -10f };
            float[] ex = { 5f, 5f, 5f, 1f };
            var p = new BiomeStyleMaskParams(4, seed, region, sharp, false, Vector3.zero, 0f, false, default, styles, bias, ex);
            Assert.IsTrue(p.valid);
            Assert.AreEqual(1u, BiomeStyleMask.UnionMask(p) & 1u, "union has Sand");

            // spread of the three real scores; 0 at a triple junction
            float Spread(float x, float z)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = 0; i < 3; i++)
                {
                    float a = TerrainNoise.Fbm(x / region + i * 13.7f, z / region - i * 7.3f, 2, seed + (uint)(i * 191)) + bias[i];
                    lo = Mathf.Min(lo, a); hi = Mathf.Max(hi, a);
                }
                return hi - lo;
            }
            // coarse search over 20 km, then shrink the grid round the best point
            float bx = 0f, bz = 0f, best = float.MaxValue;
            for (float x = -10000f; x <= 10000f; x += 100f)
                for (float z = -10000f; z <= 10000f; z += 100f)
                {
                    float d = Spread(x, z);
                    if (d < best) { best = d; bx = x; bz = z; }
                }
            for (float step = 10f; step >= 0.01f; step *= 0.1f)
            {
                float cx = bx, cz = bz;
                for (int i = -15; i <= 15; i++)
                    for (int j = -15; j <= 15; j++)
                    {
                        float x = cx + i * step, z = cz + j * step, d = Spread(x, z);
                        if (d < best) { best = d; bx = x; bz = z; }
                    }
            }
            Assert.Less(best, 1e-3f, $"no triple junction found (spread {best} at {bx}, {bz})");

            // truth at the junction: the empty slot really is shaded
            Span<float> w = stackalloc float[4];
            float maxA = float.MinValue, sum = 0f;
            for (int i = 0; i < 4; i++)
            {
                w[i] = TerrainNoise.Fbm(bx / region + i * 13.7f, bz / region - i * 7.3f, 2, seed + (uint)(i * 191)) + bias[i];
                maxA = Mathf.Max(maxA, w[i]);
            }
            for (int i = 0; i < 4; i++) { w[i] = Mathf.Exp(sharp * (w[i] - maxA)); sum += w[i]; }
            float swSum = 0f;
            for (int i = 0; i < 4; i++) { w[i] = Mathf.Pow(Mathf.Max(w[i] / sum, 1e-4f), ex[i]); swSum += w[i]; }
            float sand = w[3] / Mathf.Max(swSum, 1e-4f);
            Log($"[BiomeStyleMask] junction ({bx}, {bz}), spread {best:E2}: empty-slot shading weight {sand:F4}");
            Assert.Greater(sand, BiomeStyleMask.ShadeThreshold, "the scenario shades the empty slot");

            var min = new Vector3(Mathf.Floor(bx / 16f) * 16f, -20f, Mathf.Floor(bz / 16f) * 16f);
            uint m = BiomeStyleMask.Compute(p, min, min + new Vector3(16f, 16f, 16f));
            Assert.AreEqual(1u, m & 1u, $"chunk {min}: mask {m:X} lacks Sand");
        }

        // Finite differences, h = 1e-3 in noise units (x / regionScale).
        [Test]
        public void Lipschitz_ConstantsBoundTheNoise()
        {
            var rng = new System.Random(kSeed);
            const int N = 200000;
            const float h = 1e-3f;
            uint seed = unchecked((uint)kSeed);
            float max2 = 0f, max3 = 0f;
            for (int i = 0; i < N; i++)
            {
                float x = (float)(rng.NextDouble() * 1000.0 - 500.0), y = (float)(rng.NextDouble() * 1000.0 - 500.0);
                float ang = (float)(rng.NextDouble() * 2.0 * Math.PI);
                float d2 = Mathf.Abs(TerrainNoise.Fbm(x + h * Mathf.Cos(ang), y + h * Mathf.Sin(ang), 2, seed) - TerrainNoise.Fbm(x, y, 2, seed)) / h;
                max2 = Mathf.Max(max2, d2);

                float z = (float)(rng.NextDouble() * 1000.0 - 500.0);
                var dir = new Vector3((float)(rng.NextDouble() * 2.0 - 1.0), (float)(rng.NextDouble() * 2.0 - 1.0), (float)(rng.NextDouble() * 2.0 - 1.0));
                if (dir.sqrMagnitude < 1e-6f) dir = Vector3.up;
                dir.Normalize();
                float d3 = Mathf.Abs(TerrainNoise.Fbm3(x + h * dir.x, y + h * dir.y, z + h * dir.z, 2, seed) - TerrainNoise.Fbm3(x, y, z, 2, seed)) / h;
                max3 = Mathf.Max(max3, d3);
            }
            Log($"[BiomeStyleMask] Lipschitz: max |dFbm/dh| {max2:F3} (bound {BiomeStyleMask.LipschitzFbm2}), max |dFbm3/dh| {max3:F3} (bound {BiomeStyleMask.LipschitzFbm3})");
            Assert.Less(max2, BiomeStyleMask.LipschitzFbm2, "Fbm");
            Assert.Less(max3, BiomeStyleMask.LipschitzFbm3, "Fbm3");
        }

        [Test]
        public void ShippedMask_RoundsUpAboveK()
        {
            const uint U = 0b1111011u; // six styles
            Assert.AreEqual(0x01u, BiomeStyleMask.ShippedMask(0x01u, U));
            Assert.AreEqual(0x03u, BiomeStyleMask.ShippedMask(0x03u, U));
            Assert.AreEqual(U, BiomeStyleMask.ShippedMask(0x0Bu, U));
            Assert.AreEqual(U, BiomeStyleMask.ShippedMask(0u, U));
            Assert.AreEqual(U, BiomeStyleMask.ShippedMask(0x100u, U));
        }

        [Test]
        public void ShippedMasks_SixStyles_Are22()
        {
            const uint U = 0b1111011u;
            var list = BiomeStyleMask.ShippedMasks(U);
            Assert.AreEqual(22, list.Count);
            Assert.IsTrue(list.Contains(U), "contains U");
            for (int i = 0; i < list.Count; i++)
            {
                uint m = list[i];
                int bits = BiomeStyleMask.BitCount(m);
                Assert.IsTrue(m == U || (bits >= 1 && bits <= BiomeStyleMask.MaxShippedStyles && (m & ~U) == 0u), $"element {m:X}");
                if (i > 0) Assert.Less(list[i - 1], m, "sorted, no duplicates");
            }
        }

        [Test, Explicit("reports rates")]
        public void Mask_OverInclusion_Report()
        {
            var pf = LoadPlanet(out var surface);
            var runs = new (string name, Kind kind, BiomeDensityField world, PlanetField pf)[]
            {
                ("flat (BiomeWorld)", Kind.Flat, LoadWorld(kFlatWorld), null),
                ("planet (PlanetField)", Kind.Planet, surface, pf),
                ("lab tiles (RockLabWorld)", Kind.Tiles, LoadWorld(kRockLab), null),
            };
            foreach (var r in runs)
            {
                var stats = RunExclusion(r.kind, r.world, r.pf, false);
                Log($"[BiomeStyleMask] over-inclusion, {r.name}: level chunk_m chunks multi over_incl_frac mean_extra_bits mean_bits(mask) mean_bits(truth)");
                for (int k = 0; k < kLevels; k++)
                {
                    var s = stats[k];
                    float c = Mathf.Max(1, s.chunks);
                    Log($"[BiomeStyleMask]   {k} {16 << k} {s.chunks} {s.multi} {s.overChunks / c:F3} {s.extraBits / c:F3} {s.maskBits / c:F3} {s.truthBits / c:F3}");
                }
            }
        }
    }
}
