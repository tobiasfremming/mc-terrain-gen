using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The ripple ring buffer (WaterRippleEmitters): the intent of Fly's FloorRipplesTests, in metres.
    public class WaterRippleTests
    {
        [Test]
        public void TryEmit_StandingStill_EmitsByInterval()
        {
            var e = new WaterRippleEmitters();
            int emitted = 0;
            for (int i = 0; i <= 8; i++)   // every 0.25 s for 2 s, not moving
                if (e.TryEmit(new Vector3(3f, 1f, -2f), i * 0.25f, 1f, 0.6f, 0.35f)) emitted++;
            Assert.That(emitted, Is.EqualTo(3), "born at 0, 0.75 and 1.5 s - not every frame");
        }

        [Test]
        public void TryEmit_Walking_EmitsByDistance()
        {
            var e = new WaterRippleEmitters();
            int emitted = 0;
            for (int i = 0; i < 20; i++)   // 0.1 m per 0.01 s frame: well inside the interval
                if (e.TryEmit(new Vector3(i * 0.1f, 0f, 0f), i * 0.01f, 1f, 0.6f, 0.35f)) emitted++;
            Assert.That(emitted, Is.EqualTo(5), "a ripple every 0.4 m walked (0, 0.4, 0.8, 1.2, 1.6)");

            Assert.That(e.TryEmit(new Vector3(5f, 0f, 0f), 1f, 0f, 0.6f, 0.35f), Is.False, "no contact (gain 0): no ripple");
        }

        [Test]
        public void Emit_RoundRobin_ReplacesOldest()
        {
            var e = new WaterRippleEmitters();
            for (int i = 0; i <= e.SlotCount; i++) e.Emit(new Vector3(i, 0f, -i), i, 1f);   // one more than fits
            Vector4 first = e.Slot(0);
            Assert.That(first.w, Is.EqualTo((float)e.SlotCount), "the oldest slot took the newest ripple");
            Assert.That(first.x, Is.EqualTo((float)e.SlotCount));
            Assert.That(first.z, Is.EqualTo(-(float)e.SlotCount));
            Assert.That(e.Slot(1).w, Is.EqualTo(1f), "the rest are untouched");
            Assert.That(e.Gain(0), Is.EqualTo(1f));
        }

        [Test]
        public void ContactGain_FadesWithHeight()
        {
            Assert.That(WaterRippleEmitters.ContactGain(0f, 0.5f, 1.5f), Is.EqualTo(1f).Within(1e-5f), "at the surface");
            Assert.That(WaterRippleEmitters.ContactGain(0.25f, 0.5f, 1.5f), Is.EqualTo(0.5f).Within(1e-5f), "half the fade up");
            Assert.That(WaterRippleEmitters.ContactGain(0.6f, 0.5f, 1.5f), Is.EqualTo(0f), "out of the water");
            Assert.That(WaterRippleEmitters.ContactGain(-0.75f, 0.5f, 1.5f), Is.EqualTo(0.5f).Within(1e-5f), "wading half the fade deep");
            Assert.That(WaterRippleEmitters.ContactGain(-2f, 0.5f, 1.5f), Is.EqualTo(0f), "deep under");
        }
    }
}
