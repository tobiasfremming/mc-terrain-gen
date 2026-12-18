using NUnit.Framework;

namespace TerrainGen.Tests
{
    // Mist scales with the fall: a small cascade gets a wisp, a big fall a cloud (sqrt(drop x width)).
    public class WaterFallMistTests
    {
        [Test]
        public void MistScale_GrowsWithDropAndWidth()
        {
            float cascade = WaterRivers.MistScale(3f, 2f), big = WaterRivers.MistScale(40f, 4f);
            Assert.Less(cascade, 0.25f, "a 3 m cascade: a wisp");
            Assert.That(big, Is.EqualTo(1f).Within(0.02f), "a 40 m x 4 m fall: the full cloud");
            Assert.Greater(WaterRivers.MistScale(80f, 4f), big);
            Assert.Greater(big, WaterRivers.MistScale(40f, 2f));
        }
    }
}
