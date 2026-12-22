using NUnit.Framework;
using UnityEngine;

// The parts of SkyAir that need no GPU. How it looks: Tools~/SkyHarness.
public class SkyAirTests
{
    [Test]
    public void DepthParamsGiveTheDistance([Values(true, false)] bool reversed)
    {
        const float near = 0.3f, far = 2500f;
        Vector4 p = SkyAir.DepthParams(near, far, reversed);
        foreach (float z in new[] { near, 1f, 40f, 900f, far })
        {
            float depth = (1f / z - 1f / far) / (1f / near - 1f / far);      // reversed: 1 at the near plane
            if (!reversed) depth = 1f - depth;
            Assert.AreEqual(1f / z, p.x * depth + p.y, 1e-3f / z + 1e-6f);
        }
        Assert.AreEqual(reversed ? 0f : 1f, p.w);
    }

    [Test]
    public void WorldEndIsInsideTheRings()
    {
        Assert.AreEqual(1280f, SkyAir.WorldEnd(16f, 6, 6), 0.01f);
        Assert.AreEqual(40f, SkyAir.WorldEnd(16f, 1, 6), 0.01f);
    }

    [Test]
    public void MoonbeamsOnlyAtNight()
    {
        Assert.AreEqual(0f, SkyAir.MoonPower(0.3f, 0.5f, 1f, 1f));
        Assert.AreEqual(0f, SkyAir.MoonPower(-0.3f, -0.1f, 1f, 1f));
        Assert.AreEqual(0f, SkyAir.MoonPower(-0.3f, 0.5f, 1f, 0f));
        Assert.AreEqual(0.0012f, SkyAir.MoonPower(-0.3f, 0.5f, 1f, 1f), 1e-6f);
        Assert.Less(SkyAir.MoonPower(-0.3f, 0.5f, 0.5f, 1f), 0.0004f);
    }
}
