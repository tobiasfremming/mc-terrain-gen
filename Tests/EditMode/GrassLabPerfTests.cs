using NUnit.Framework;

namespace TerrainGen.Tests
{
    // GrassLabPerf's HUD statistics (the GPU / CPU numbers themselves come from FrameTimingManager and Recorders, which
    // only report in play mode: those are read on the HUD, not tested here).
    public class GrassLabPerfTests
    {
        // The 2 s median drops NaN (frames without a timing) and averages the middle pair of an even count, so one
        // spike never moves it; empty is NaN, one value is itself.
        [Test]
        public void Perf_MedianIgnoresSpikesAndNaN()
        {
            Assert.That(GrassLabPerf.Median(new[] { 1f, 2f, 100f, 3f, float.NaN }, 5), Is.EqualTo(2.5f));
            Assert.That(float.IsNaN(GrassLabPerf.Median(new float[0], 0)), Is.True);
            Assert.That(GrassLabPerf.Median(new[] { 4f }, 1), Is.EqualTo(4f));
        }

        // The F4 sweep visits the configs round robin (drift spreads over every config, not onto the last one), and a
        // delta inside the +-0.05 ms noise band prints "~", outside it a signed two-decimal number.
        [Test]
        public void Sweep_RoundRobinAndNoiseBand()
        {
            Assert.That(GrassLabPerf.SweepOrder(3, 3), Is.EqualTo(new[] { 0, 1, 2, 0, 1, 2, 0, 1, 2 }));
            Assert.That(GrassLabPerf.DeltaCell(1.04f, 1.00f), Is.EqualTo("~"));
            Assert.That(GrassLabPerf.DeltaCell(1.20f, 1.00f), Is.EqualTo("+0.20"));
            Assert.That(GrassLabPerf.DeltaCell(0.90f, 1.00f), Is.EqualTo("-0.10"));
        }
    }
}
