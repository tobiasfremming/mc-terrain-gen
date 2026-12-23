using NUnit.Framework;

// How much haze SkyLeafRays gives the air. How it looks: Tools~/SkyHarness/leaf_picture.py.
public class SkyLeafRaysTests
{
    [Test]
    public void DampAirAndALowSunGiveMore()
    {
        float dryNoon = SkyLeafRays.Haze(0.3f, 0f, 0f, 1f, 0.9f);
        Assert.Greater(dryNoon, 0f);
        Assert.Greater(SkyLeafRays.Haze(0.3f, 0f, 0f, 1f, 0.2f), dryNoon);       // low sun
        Assert.Greater(SkyLeafRays.Haze(0.9f, 0f, 0f, 1f, 0.9f), dryNoon);       // humid
        Assert.Greater(SkyLeafRays.Haze(0.3f, 1f, 0f, 1f, 0.9f), dryNoon);       // after rain
        Assert.Greater(SkyLeafRays.Haze(0.3f, 0f, 0.3f, 1f, 0.9f), dryNoon);     // light fog
        Assert.AreEqual(dryNoon, SkyLeafRays.Haze(0.9f, 1f, 1f, 0f, 0.9f), 1e-6f);   // leafDamp 0
    }
}
