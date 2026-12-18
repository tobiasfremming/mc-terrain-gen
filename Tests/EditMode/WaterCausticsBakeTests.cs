using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The caustics flipbook bake (WaterCausticsBake): energy conserved, real filaments, seamless loop. One seed.
    public class WaterCausticsBakeTests
    {
        static WaterCausticsBake.Settings Small()
        {
            var s = WaterCausticsBake.Settings.Default;
            s.resolution = 64; s.frames = 8; s.oversample = 3;
            return s;
        }

        [Test]
        public void Bake_EnergyConserved_HasFilaments()
        {
            var s = Small();
            var planes = WaterCausticsBake.BakeFrame(s, WaterCausticsBake.MakeWaves(s), 0);
            Assert.That(planes.Length, Is.EqualTo(s.depths.Length));
            foreach (var p in planes)
            {
                double sum = 0; float max = 0f; int dark = 0;
                foreach (float v in p) { sum += v; max = Mathf.Max(max, v); if (v < 0.5f) dark++; }
                Assert.That(sum / p.Length, Is.EqualTo(1.0).Within(1e-3), "every photon lands somewhere (wrapped)");
                Assert.That(max, Is.GreaterThan(4f), "bright focused filaments");
                Assert.That(dark, Is.GreaterThan(p.Length / 10), "dark gaps pay for them");
            }
        }

        [Test]
        public void Bake_LoopsSeamlessly()
        {
            var s = Small();
            var w = WaterCausticsBake.MakeWaves(s);
            var a = WaterCausticsBake.BakeFrame(s, w, 0);
            var b = WaterCausticsBake.BakeFrame(s, w, s.frames);   // one whole loop later
            for (int d = 0; d < a.Length; d++)
            {
                float worst = 0f;
                for (int i = 0; i < a[d].Length; i++) worst = Mathf.Max(worst, Mathf.Abs(a[d][i] - b[d][i]));
                Assert.That(worst, Is.LessThan(0.05f), "frame `frames` equals frame 0");
            }
        }
    }
}
