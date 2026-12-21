using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Look pass 1 Task 2 (Review Focus 4): the grass-type pick from the RGBA type map. GrassTypeCpu mirrors
    // GrassScatter.compute's GrassTypeWeights and GrassCommon.hlsl's GrassPickType / GrassTypeDensityMul.
    // Written offline: UNRUN in Unity so far.
    public class GrassTypeTests
    {
        // 2 x 1 map, tile 2 m: texel 0 = type 0 (meadow), texel 1 = type 1 (short dry). Texel centres sit at x = 0.5
        // and 1.5 m, so x = 1.0 m (and x = 0 through the wrap) is a 50/50 border.
        static readonly Vector4[] kMap = { new Vector4(1f, 0f, 0f, 0f), new Vector4(0f, 1f, 0f, 0f) };
        const float kInvTile = 0.5f;

        static uint BladeHash(int i) => GrassClumpCpu.Hash(unchecked((uint)i * 0x9E3779B9u + 20261221u));

        static float TypeOneFraction(float x, Vector4 density, int n)
        {
            int ones = 0;
            for (int i = 0; i < n; i++)
            {
                var w = GrassTypeCpu.Weights(kMap, 2, 1, new Vector2(x, i * 0.37f), kInvTile);
                w = Vector4.Scale(w, density);
                int t = GrassTypeCpu.Pick(w, GrassTypeCpu.PickHash01(BladeHash(i)), 2);
                Assert.That(t == 0 || t == 1, "type in range");
                ones += t;
            }
            return ones / (float)n;
        }

        [Test]
        public void TypeMap_DitherIsDeterministic()
        {
            var one = Vector4.one;
            // the gather: bilinear 50/50 on the border, also across the wrap; pure texels at their centres
            var wb = GrassTypeCpu.Weights(kMap, 2, 1, new Vector2(1f, 3f), kInvTile);
            Assert.AreEqual(0.5f, wb.x, 1e-6f, "border weight, type 0");
            Assert.AreEqual(0.5f, wb.y, 1e-6f, "border weight, type 1");
            var ww = GrassTypeCpu.Weights(kMap, 2, 1, new Vector2(-4f, 3f), kInvTile);
            Assert.AreEqual(0.5f, ww.x, 1e-6f, "wrap border weight");
            Assert.AreEqual(1f, GrassTypeCpu.Weights(kMap, 2, 1, new Vector2(0.5f, 0f), kInvTile).x, 1e-6f, "texel 0 centre");
            Assert.AreEqual(1f, GrassTypeCpu.Weights(kMap, 2, 1, new Vector2(1.5f, 0f), kInvTile).y, 1e-6f, "texel 1 centre");

            // across a 50/50 border the kept fractions are 0.5 +- 0.05 (offline mirror of this exact sequence: 0.495)
            float f = TypeOneFraction(1f, one, 4000);
            Assert.AreEqual(0.5f, f, 0.05f, "type 1 fraction on a 50/50 border");
            // with the short dry density 1.2 the pick follows weight x density: 1.2 / 2.2 (mirror: 0.542)
            float fd = TypeOneFraction(1f, new Vector4(1f, 1.2f, 1f, 1f), 4000);
            Assert.AreEqual(1.2f / 2.2f, fd, 0.05f, "type 1 fraction, density-weighted");
            Assert.AreEqual(0f, TypeOneFraction(0.5f, one, 500), "pure meadow");
            Assert.AreEqual(1f, TypeOneFraction(1.5f, one, 500), "pure short dry");
            Assert.AreEqual(1.1f, GrassTypeCpu.DensityMul(wb, new Vector4(1f, 1.2f, 1f, 1f), 2), 1e-5f, "border density x1.1");

            // same inputs, same type; always below the type count (never 255), for any weights and hashes
            var rng = new System.Random(20261221);
            for (int i = 0; i < 20000; i++)
            {
                var w = new Vector4((float)rng.NextDouble() * 2f - 0.5f, (float)rng.NextDouble() * 2f - 0.5f,
                                    (float)rng.NextDouble() * 2f - 0.5f, (float)rng.NextDouble() * 2f - 0.5f);
                if (i % 7 == 0) w = Vector4.zero;
                int count = 1 + (i % 4);
                float h = i % 11 == 0 ? 0.99999994f : (i % 13 == 0 ? 0f : GrassTypeCpu.PickHash01(BladeHash(i)));
                int a = GrassTypeCpu.Pick(w, h, count);
                int b = GrassTypeCpu.Pick(w, h, count);
                Assert.AreEqual(a, b, "deterministic");
                Assert.That(a >= 0 && a < count, $"type {a} out of range for count {count}, weights {w}, hash {h}");
                if (a > 0) Assert.Greater(w[a], 0f, "a picked type has positive weight");
            }
            Assert.AreEqual(0, GrassTypeCpu.Pick(Vector4.zero, 0.5f, 4), "no weight: type 0");
            Assert.AreEqual(0, GrassTypeCpu.Pick(Vector4.one, 0.5f, 0), "no types: type 0");
        }

        [Test]
        public void Settings_TypeParamsFillAllSlots()
        {
            var s = ScriptableObject.CreateInstance<GrassSettings>();
            try
            {
                var a = new Vector4[GrassSettings.MaxTypes];
                var b = new Vector4[GrassSettings.MaxTypes];
                Assert.AreEqual(2, s.FillTypeParams(a, b), "meadow + short dry on the map");
                Assert.AreEqual(0.55f, a[1].x, 1e-6f, "short dry height");
                Assert.AreEqual(0.3f, b[1].x, 1e-6f, "short dry tip yellow");
                Assert.AreEqual(1.2f, b[1].z, 1e-6f, "short dry density");
                Assert.AreEqual(a[0], a[7], "unused slots repeat type 0");
                s.types = new GrassType[0];
                Assert.AreEqual(1, s.FillTypeParams(a, b), "empty: one default meadow");
                Assert.AreEqual(1f, a[0].x, 1e-6f);
            }
            finally { Object.DestroyImmediate(s); }
        }
    }
}
