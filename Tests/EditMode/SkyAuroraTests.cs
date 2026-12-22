using NUnit.Framework;
using UnityEngine;

// The aurora's gating and its calendar (SkyAurora.cs). The look is checked against the prototype offline (Tools~/SkyHarness).
public class SkyAuroraTests
{
    static readonly Vector3 Midnight = new Vector3(0f, -0.65f, -0.76f), Noon = new Vector3(0f, 0.3f, -0.954f);

    static float Strength(float latitude, Vector3 sun, float activity = 0.2f) =>
        SkyAurora.Solve(new SkyAuroraSettings(), latitude, sun, 0.002f, activity, 2, 0f).strength;

    [Test]
    public void SeenAtNightNearTheOvalOnly()
    {
        foreach (float lat in new[] { 65f, 70f, 72f, -65f, -70f, -72f }) Assert.Greater(Strength(lat, Midnight), 0.3f, "lat " + lat);
        foreach (float lat in new[] { -30f, 0f, 30f }) Assert.AreEqual(0f, Strength(lat, Midnight), "lat " + lat);
        Assert.AreEqual(0f, Strength(70f, Noon));
        Assert.AreEqual(0f, Strength(70f, Midnight, 0f));
    }

    [Test]
    public void GroundGlowPeaksBetween65And72InBothHemispheres()
    {
        foreach (int side in new[] { 1, -1 })
        {
            float best = 0f, at = 0f;
            for (float lat = 40f; lat <= 90f; lat += 1f)
            {
                float g = SkyAurora.Solve(new SkyAuroraSettings(), side * lat, Midnight, 0.002f, 0.4f, 2, 0f).glow.y;
                if (g > best) { best = g; at = lat; }
            }
            Assert.That(at, Is.InRange(65f, 72f), "side " + side);
        }
    }

    [Test]
    public void ActivityIsAFunctionOfTheDateInRangeAndMostlyQuiet()
    {
        int quiet = 0, storms = 0;
        for (int n = 0; n < 365; n++)
        {
            float a = SkyAurora.Activity(n, 7);
            Assert.That(a, Is.InRange(0f, 1f));
            Assert.AreEqual(a, SkyAurora.Activity(n, 7));
            Assert.That(SkyAurora.NightForm(n, 7), Is.InRange(0, 5));
            Assert.AreEqual(SkyAurora.NightForm(n, 7), SkyAurora.NightForm(n - 0.4, 7));   // one form all night
            if (a < 0.3f) quiet++;
            if (SkyAurora.NightForm(n, 7) == 4) storms++;
        }
        Assert.Greater(quiet, 200);
        Assert.That(storms, Is.InRange(5, 80));
        for (double t = 100.0; t < 102.0; t += 0.01)
            Assert.Less(Mathf.Abs(SkyAurora.Activity(t + 0.01, 7) - SkyAurora.Activity(t, 7)), 0.12f);   // slow, no jumps
    }

    [Test]
    public void NightsTurnOnTheWorldClock()
    {
        Assert.AreEqual(3.25, SkyCelestial.WorldDays(3.25 * 1200.0, 1200.0, 6.0, false), 1e-6);
        Assert.AreEqual(3.75, SkyCelestial.WorldDays(3.25 * 1200.0, 1200.0, 18.0, true), 1e-6);   // the hour set by hand
        Assert.AreEqual(4.0, SkyCelestial.WorldDays(4.0 * 1200.0, 1200.0, 0.0, false), 1e-6);
    }

    [Test]
    public void SwitchedOffIsBlackAndInvisible()
    {
        var aurora = new SkyAurora(null);
        aurora.Dispose();
        Assert.IsFalse(aurora.Visible);
        Assert.AreEqual(Vector4.zero, Shader.GetGlobalVector("_SkyAuroraGlow"));
    }
}
