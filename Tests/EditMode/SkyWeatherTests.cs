using System;
using NUnit.Framework;
using UnityEngine;

public class SkyWeatherTests
{
    static SkyWeatherGrid Grid(SkyWeatherSettings s, SkyWeatherGrid.Input w)
    {
        var g = new SkyWeatherGrid();
        Assert.IsTrue(g.Step(w, s, Vector2.zero, 1, true));
        return g;
    }
    static SkyWeatherGrid.Input Place(float latitude, float day) => new SkyWeatherGrid.Input { latitude = latitude, day = day, hour = 12f };

    static void InRange(SkyWeatherGrid g)
    {
        foreach (var c in g.Cloud)
        {
            Assert.IsTrue(c.x >= 0f && c.x <= 2f && c.y >= 0f && c.y <= 2f, "coverage and density " + c);
            Assert.IsTrue(c.z >= 0f && c.z <= 1f && c.w > 0.3f && c.w <= 1f, "storm and top " + c);
        }
        foreach (var r in g.Rain) Assert.IsTrue(r.x >= 0f && r.x <= 1f && r.y > -90f && r.y < 60f, "rain and temperature " + r);
    }

    [Test]
    public void SnowOrRain_FollowsClimateSeasonAndHeight()
    {
        float winter = SkyWeatherGrid.Temperature(0f, 60f, 1f, 15f, 12f), summer = SkyWeatherGrid.Temperature(0f, 60f, 1f, 196f, 12f);
        Assert.AreEqual(1f, SkyWeatherGrid.SnowShare(winter, 0f), "a northern winter snows");
        Assert.AreEqual(0f, SkyWeatherGrid.SnowShare(summer, 0f), "its summer rains");
        Assert.AreEqual(1f, SkyWeatherGrid.SnowShare(summer, 4f), "on a high mountain it snows in summer too");
        Assert.AreEqual(0f, SkyWeatherGrid.SnowShare(SkyWeatherGrid.Temperature(0f, 0f, 1f, 15f, 12f), 0f), "never at the equator's coast");
        Assert.Greater(SkyWeatherGrid.Temperature(0f, -60f, 1f, 15f, 12f), SkyWeatherGrid.Temperature(0f, -60f, 1f, 196f, 12f), "the south has its summer in January");
        float sleet = SkyWeatherGrid.SnowShare(0.5f, 0f);
        Assert.IsTrue(sleet > 0.1f && sleet < 0.9f, "sleet between");
    }

    [Test]
    public void Mountains_CloudOverInTheWindAndClearBehind()
    {
        float flat = SkyWeatherGrid.Saturation(0.75f, 0.5f, 0f, 0f, 0f, 1f);
        Assert.Greater(SkyWeatherGrid.Saturation(0.75f, 0.5f, 0f, 1f, 0f, 1f), flat + 0.1f);
        Assert.Less(SkyWeatherGrid.Saturation(0.75f, 0.5f, 0f, -1f, 1200f, 1f), flat - 0.3f);
        Assert.Greater(SkyWeatherGrid.Saturation(0.75f, 0.35f, 0.8f, 0f, 0f, 1f), SkyWeatherGrid.Saturation(0.75f, 0.70f, 0f, 0f, 0f, 1f) + 0.5f, "lows and highs");
    }

    [Test]
    public void WithoutAWindSystem_TheSettingsWeatherEverywhere()
    {
        var s = new SkyWeatherSettings { cloudiness = 0.9f };
        var g = Grid(s, Place(60f, 172f));
        InRange(g);
        Assert.Greater(g.Cloud[0].x, 1.8f);
        Assert.AreEqual(g.Cloud[0], g.Cloud[g.Cloud.Length - 1]);
        s.cloudiness = 0f; s.storminess = 0f;
        Assert.AreEqual(0f, Grid(s, Place(60f, 172f)).Wettest, "a clear sky costs nothing");
    }

    [Test]
    public void ByHand_RainSnowStormAndCover()
    {
        var s = new SkyWeatherSettings { cloudiness = 0f, overrideRain = 1f };
        var g = Grid(s, Place(80f, 15f)); InRange(g);
        Assert.AreEqual(1f, g.Wettest);
        Assert.AreEqual(0f, SkyWeatherGrid.SnowShare(g.At(Vector2.zero).temperature, 0f), "rain where it would snow");
        s.overrideRain = -1f; s.overrideSnow = 1f;
        Assert.AreEqual(1f, SkyWeatherGrid.SnowShare(Grid(s, Place(0f, 15f)).At(Vector2.zero).temperature, 0f), "snow at the equator");
        s.overrideSnow = -1f; s.overrideStorm = 1f;
        g = Grid(s, Place(60f, 15f)); InRange(g);
        Assert.AreEqual(1f, g.Stormiest);
        Assert.AreEqual(6, SkyDeck.Choose(2, g.At(Vector2.zero), g.StormNear(Vector2.zero, 90f), 5f), "a tower");
        s.overrideStorm = -1f; s.overrideCoverage = 1f; s.overrideRain = 0f;
        g = Grid(s, Place(60f, 172f));
        Assert.AreEqual(0f, g.Wettest); Assert.AreEqual(2f, g.Cloud[5].x, 1e-4f);
    }

    [Test]
    public void AnUnfinishedSweep_ShowsNothingNew()
    {
        var s = new SkyWeatherSettings { cloudiness = 0f };
        var g = Grid(s, Place(60f, 172f));
        s.cloudiness = 1f;
        int steps = 1;
        while (!g.Step(Place(60f, 172f), s, Vector2.zero, 2, false)) { Assert.AreEqual(0f, g.Cloud[0].x); steps++; }
        Assert.AreEqual(SkyWeatherGrid.N / 2, steps);
        Assert.Greater(g.Cloud[0].x, 1.9f);
    }

    [Test]
    public void CloudKinds_ChangeOnlyWhileFadedOut()
    {
        var d = new SkyDeck();
        d.Follow(1, 0.1f, 5f, true);
        Assert.AreEqual(1f, d.shown);
        float last = d.shown; int kind = d.kind, changes = 0;
        for (int i = 0; i < 400; i++)
        {
            d.Follow(10, 0.1f, 5f, false);
            Assert.LessOrEqual(Mathf.Abs(d.shown - last), 0.021f);
            if (d.kind != kind) { Assert.AreEqual(0f, d.shown); kind = d.kind; changes++; }
            last = d.shown;
        }
        Assert.AreEqual(1, changes); Assert.AreEqual(10, d.kind); Assert.AreEqual(1f, d.shown);
        for (int i = 0; i < 50; i++) d.Follow(1, 0.1f, 5f, false);    // a short whim of the weather
        for (int i = 0; i < 50; i++) d.Follow(10, 0.1f, 5f, false);
        Assert.AreEqual(1f, d.shown);
    }

    [Test]
    public void Lightning_IsTheClocksAlone()
    {
        const float every = 9f;
        double start = 1000000.0;
        // one strike in every interval, whatever the steps of the clock
        var fine = new System.Collections.Generic.List<float>(); var coarse = new System.Collections.Generic.List<float>();
        for (int i = 0; i < 60 * 90; i++) if (SkyLightning.Due(start + i / 60.0, start + (i + 1) / 60.0, every, out float id)) fine.Add(id);
        for (int i = 0; i < 90 * 4; i++) if (SkyLightning.Due(start + i / 4.0, start + (i + 1) / 4.0, every, out float id)) coarse.Add(id);
        Assert.AreEqual(string.Join(" ", fine), string.Join(" ", coarse));
        Assert.AreEqual(10, fine.Count);
        // a clock that was set there gives the same strike in the same place
        var tower = new SkyLightning.Tower { at = new Vector2(12f, -7f), baseKm = 0.95f, thickKm = 9f, scale = 1f, strength = 1f };
        SkyLightning.Strike a = SkyLightning.Make(fine[3], tower), b = SkyLightning.Make(coarse[3], tower);
        Assert.AreEqual(a.at, b.at); Assert.AreEqual(a.ground, b.ground);
        Assert.IsFalse(SkyLightning.Due(start + 5.0, start, every, out _), "backwards");
    }

    [Test]
    public void Lightning_FlashIsShort_AndSoftWhenReduced()
    {
        const float dt = 1f / 60f;
        float Peak(bool soft, out float steepest, out float lasts)
        {
            float top = 0f, before = 0f; steepest = lasts = 0f;
            for (float t = -0.1f; t < 3f; t += dt)
            {
                float p = SkyLightning.At(t, dt, 0.045f, soft).power;
                steepest = Mathf.Max(steepest, Mathf.Abs(p - before)); before = p; top = Mathf.Max(top, p);
                if (p > 0.0015f) lasts += dt;
            }
            return top;
        }
        Assert.Greater(Peak(false, out _, out float hard), 0.3f); Assert.Less(hard, 0.2f);
        Assert.Less(Peak(true, out float slope, out float slow), 0.25f); Assert.Less(slope, 0.012f); Assert.Greater(slow, 1f);
        var path = new Vector4[SkyLightning.Points];
        SkyLightning.Path(SkyLightning.Make(91f, new SkyLightning.Tower { baseKm = 1f, thickKm = 9f, scale = 1f, strength = 1f }), path);
        Assert.Less(path[SkyLightning.Main].y, 0.01f, "down to the ground");
        foreach (var p in path) Assert.IsTrue(p.y >= 0f && p.y <= 1f && !float.IsNaN(p.x));
    }

    [Test]
    public void WithoutCloudsOrAMap_ItIsDryAndMild()
    {
        var p = new SkyPrecip(null, null);
        Assert.AreEqual(Vector2.zero, p.At(Vector3.zero, Grid(new SkyWeatherSettings { overrideRain = 1f }, Place(60f, 172f))), "no rain out of a clear sky");
        p.Dispose();
        var w = new SkyWeather(null, null);
        try { Assert.AreEqual(15f, SkyWeather.TemperatureAt(Vector3.zero)); Assert.AreEqual(0f, SkyWeather.RainAt(Vector3.zero)); }
        finally { w.Dispose(); }
    }

    [Test]
    public void WindAloft_GrowsAndTurnsRightInTheNorth()
    {
        var s = new SkyWeatherSettings(); var v = new Vector2(0f, 10f);
        Assert.AreEqual(v, SkyWeather.Aloft(v, 1f, 60f, s));
        Vector2 n = SkyWeather.Aloft(v, 8f, 60f, s), o = SkyWeather.Aloft(v, 8f, -60f, s);
        Assert.Greater(n.magnitude, 14f); Assert.Greater(n.x, 1f); Assert.Less(o.x, -1f);
    }
}
