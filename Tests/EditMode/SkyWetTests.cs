using NUnit.Framework;

// How fast the world gets wet and dries. The look: Tools~/SkyHarness.
public class SkyWetTests
{
    static float After(float wet, float falls, float seconds, float clock)
    {
        const float dt = 1f / 60f;
        for (float t = 0f; t < seconds; t += dt) wet = SkyWeather.Wet(wet, falls, dt, dt * clock);
        return wet;
    }

    [Test]
    public void HalfAMinuteToGetWetMinutesToDry()
    {
        Assert.Greater(After(0f, 0.7f, 32f, 1f), 0.95f);
        Assert.Less(After(0f, 0.7f, 10f, 1f), 0.45f);
        Assert.Greater(After(1f, 0f, 60f, 1f), 0.7f);
        Assert.AreEqual(0f, After(1f, 0f, 245f, 1f), 1e-3f);
    }

    [Test]
    public void DrizzleNeverSoaks() => Assert.Less(After(0f, 0.1f, 300f, 1f), 0.6f);

    [Test]
    public void ClockThatStandsOrRacesStaysSane()
    {
        Assert.Greater(After(0f, 1f, 32f, 0f), 0.95f);         // the lab's clock stands, rain still wets
        Assert.Greater(After(1f, 0f, 10f, 10000f), 0.5f);      // never dry in a blink
    }
}
