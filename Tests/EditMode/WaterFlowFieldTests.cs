using System.Collections.Generic;
using NUnit.Framework;

namespace TerrainGen.Tests
{
    // Falls spike piece 4: a ribbon's flow field - slow at the banks, split around a rock, an eddy in its lee, foam at
    // the rock and where the flow speeds up. One rock (1 m) mid-stream at 10 m along a 6 m wide ribbon.
    public class WaterFlowFieldTests
    {
        [Test]
        public void FlowField_Banks_Rock_Eddy_Foam()
        {
            var none = new List<(float, float, float)>();
            var rock = new List<(float, float, float)> { (10f, 0f, 1f) };
            WaterRivers.FlowSample(0f, 2f, 6f, none, out _, out float mid, out _);
            WaterRivers.FlowSample(2.9f, 2f, 6f, none, out _, out float bank, out _);
            Assert.That(mid, Is.EqualTo(1f).Within(0.01f), "open water mid-stream");
            Assert.Less(bank, 0.35f, "slow at the bank");

            WaterRivers.FlowSample(0f, 10.8f, 6f, rock, out _, out float lee, out float leeFoam);
            Assert.Less(lee, 0f, "the eddy: the flow reverses just behind the rock");
            WaterRivers.FlowSample(0.6f, 10f, 6f, rock, out _, out float side, out float sideFoam);
            Assert.Greater(side, 1.2f, "faster past the rock's side");
            Assert.Greater(sideFoam, 0.3f, "foam where it converges");
            WaterRivers.FlowSample(0f, 9.4f, 6f, rock, out _, out _, out float pillow);
            Assert.Greater(pillow, 0.3f, "a pillow upstream of the rock");
            WaterRivers.FlowSample(0f, 16f, 6f, rock, out _, out float recovered, out _);
            Assert.Greater(recovered, 0.5f, "recovered downstream");
        }
    }
}
