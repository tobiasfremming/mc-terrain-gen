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
    public void ByHand_OneChoiceSetsAllAndNothingFights()
    {
        // a storm shows whatever cover was set beside it, and rain keeps its cloud
        var s = new SkyWeatherSettings { overrideCoverage = 0f, overrideStorm = 1f };
        var g = Grid(s, Place(60f, 172f)); InRange(g);
        Assert.AreEqual(1f, g.Stormiest); Assert.Greater(g.Cloud[0].x, 0.02f, "a storm under a cover of 0");
        s = new SkyWeatherSettings { overrideCoverage = 0.1f, overrideRain = 1f };
        Assert.Greater(Grid(s, Place(60f, 172f)).Cloud[0].x, 1.2f, "rain under a cover of 0.1");
        SkyWeatherGrid.Point At(SkyWeatherSettings.Choice c) { var h = Grid(new SkyWeatherSettings { choice = c }, Place(60f, 172f)); InRange(h); return h.At(Vector2.zero); }
        var p = At(SkyWeatherSettings.Choice.Clear); Assert.Less(p.saturation, 0.1f); Assert.AreEqual(0f, p.rain); Assert.AreEqual(0f, p.storm);
        p = At(SkyWeatherSettings.Choice.Storm); Assert.AreEqual(1f, p.storm); Assert.Greater(p.rain, 0.8f); Assert.Greater(p.saturation, 0.7f);
        p = At(SkyWeatherSettings.Choice.Snow); Assert.AreEqual(1f, SkyWeatherGrid.SnowShare(p.temperature, 0f), "snow in June"); Assert.AreEqual(0f, p.storm);
        p = At(SkyWeatherSettings.Choice.Rain); Assert.AreEqual(0f, SkyWeatherGrid.SnowShare(p.temperature, 0f)); Assert.AreEqual(0f, p.storm);
        Assert.AreEqual(1f, At(SkyWeatherSettings.Choice.Fog).fog);
        Assert.IsFalse(SkyHandWeather.Of(new SkyWeatherSettings()).Any, "the world decides");
    }

    [Test]
    public void TheWorldsWeather_IsTheSkys()
    {
        const int w = 160, h = 90; float[] Of(float v) { var a = new float[w * h]; Array.Fill(a, v); return a; }
        var map = new WindMapData { width = w, height = h, seaLevel = 0.67f, worldScale = 1.75f, maxCoastDistance = 0.35f, settingsHash = 7,
            elevation = Of(0.69f), coast = Of(1f), pressure = Of(0.5f), temperature = Of(0.5f), precipitation = Of(0.4f), vapour = Of(0.5f) };
        var m = new WindModel(map, new WindParams()); var st = m.NewState(); st.time = 0.5 * m.p.DaySeconds; var o = st.weather = new WeatherMap(st.w, st.h);
        SkyWeatherGrid At(float cover, float rain, float thunder)
        {
            Array.Fill(o.cover, cover); Array.Fill(o.rain, rain); Array.Fill(o.thunder, thunder); Array.Fill(o.temperature, 14f); Array.Fill(o.humidity, 0.8f); Array.Fill(o.fog, 0.5f); Array.Fill(o.snow, 7f);
            var g = Grid(new SkyWeatherSettings(), new SkyWeatherGrid.Input { model = m, state = st, originX = 0.5 * m.frame.WidthM, originZ = 0.75 * m.frame.HeightM, latitude = 45f, day = 79.6f, hour = 12f }); InRange(g); return g;
        }
        var clear = At(0.03f, 0f, 0f); Assert.AreEqual(0f, clear.Wettest); Assert.AreEqual(0f, clear.Stormiest); Assert.Less(clear.Cloud[0].x, 0.1f);
        Assert.AreEqual(0.5f, clear.GroundAt(Vector2.zero).x, 1e-3f); Assert.AreEqual(7f, clear.GroundAt(Vector2.zero).z, 1e-3f);
        Assert.AreEqual(14f, clear.At(Vector2.zero).temperature, 1f);
        Assert.AreEqual(0.3f, At(0.85f, 0.3f, 0f).At(Vector2.zero).rain, 1e-3f, "its own rain, not a guess from the cover");
        Assert.AreEqual(0.9f, At(0.7f, 0.6f, 0.9f).Stormiest, 1e-3f);
    }

    // SkyLab holds the sky at 20 June while the world's clock stands in March: the air got June's warmth and March's snow stayed. The numbers are those of the World scene,
    // north of Mild wood (61 deg N): cm lying, World Domain's temperature there, the height of the ground in World Domain's units over the sea (1 is 10 km).
    [Test]
    public void ASkyInJune_HasNoneOfMarchsSnow_WhereItIsWarm()
    {
        const int w = 160, h = 90; float[] Of(float v) { var a = new float[w * h]; Array.Fill(a, v); return a; }
        float Left(float cm, float place, float up, float day)
        {
            float tall = up / 0.25f;     // the map's temperature has the mountains' cold in it
            var map = new WindMapData { width = w, height = h, seaLevel = 0.67f, worldScale = 1.75f, maxCoastDistance = 0.35f, settingsHash = 7,
                elevation = Of(0.67f + up), coast = Of(1f), pressure = Of(0.5f), temperature = Of(place - 0.85f * tall * tall * tall), precipitation = Of(0.2f), vapour = Of(0.5f) };
            var m = new WindModel(map, new WindParams()); var st = m.NewState(); st.time = 0.5 * m.p.DaySeconds; var o = st.weather = new WeatherMap(st.w, st.h);
            Array.Fill(o.snow, cm); Array.Fill(o.temperature, 0f); Array.Fill(o.humidity, 0.6f);
            return Grid(new SkyWeatherSettings(), new SkyWeatherGrid.Input { model = m, state = st, originX = 0.5 * m.frame.WidthM, originZ = 0.84 * m.frame.HeightM, latitude = 61.2f, day = day, hour = 12f }).GroundAt(Vector2.zero).z;
        }
        Assert.Less(Left(8.2f, 0.449f, 0.0062f, 171f), 0.05f, "3 km north, 16 deg C"); Assert.Less(Left(14.5f, 0.421f, 0.0085f, 171f), 0.1f, "3.5 km, 14 deg C"); Assert.Less(Left(22f, 0.391f, 0.0111f, 171f), 0.3f, "4 km, 12 deg C");
        // on the world's own day it is as the world has it, and a colder sky brings none
        Assert.AreEqual(22f, Left(22f, 0.391f, 0.0111f, 83.4f), 1e-3f); Assert.AreEqual(22f, Left(22f, 0.391f, 0.0111f, 15f), 1e-3f);
        // up a mountain more and more of it lies, without a jump
        float last = 0f; for (float up = 0.0111f; up < 0.25f; up += 0.01f) { float cm = Left(22f, 0.391f, up, 171f); Assert.GreaterOrEqual(cm, last - 0.01f); Assert.Less(cm - last, 3f); last = cm; }
        Assert.Greater(last, 12f);
        // later in the spring there is less from day to day, not all of it gone at once
        last = 22f; for (float day = 95f; day <= 171f; day += 4f) { float cm = Left(22f, 0.391f, 0.0111f, day); Assert.LessOrEqual(cm, last + 0.01f); Assert.Less(last - cm, 5f, "day " + day); last = cm; }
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
    public void AHandOnTheWeather_ComesInSlowly()
    {
        var s = new SkyWeatherSettings { cloudiness = 0f };
        var g = Grid(s, Place(60f, 172f));
        s.choice = SkyWeatherSettings.Choice.Rain; g.Share = 0.1f;
        void Sweep(Vector2 at) { while (!g.Step(Place(60f, 172f), s, at, 8, false)) { } }
        Sweep(Vector2.zero); Assert.AreEqual(0.1f, g.Rain[660].x, 1e-4f); Assert.AreEqual(0.2f, g.Cloud[660].x, 1e-4f);
        Sweep(new Vector2(20f, 0f)); Assert.AreEqual(0.2f, g.Rain[660].x, 1e-4f, "carried on while the map moves with the camera");
        for (int i = 0; i < 20; i++) Sweep(new Vector2(20f, 0f));
        Assert.AreEqual(0.7f, g.Rain[660].x, 1e-4f); Assert.AreEqual(1f, g.Shows(0), 1e-4f);
    }

    // Every place has clouds of the kinds the weather's rules want there, and going from one weather to another nothing jumps.
    [Test]
    public void CloudKindsByPlace_AreTheRulesAndHaveNoBorders()
    {
        float P(int k, float r, float c, float t, float own = 0f) => SkyWeatherGrid.Place(k, r, c, t, 0.62f, own);
        foreach (var (r, c, t) in new[] { (0f, 0.06f, 0f), (0f, 0.35f, 0f), (0f, 0.75f, 0f), (0.7f, 0.95f, 0f), (0.9f, 0.72f, 1f) })
        {
            int low = WeatherRules.Cloud(0, r, c, t, 10f, 10f), high = WeatherRules.Cloud(1, r, c, t, 10f, 10f), middle = WeatherRules.Cloud(2, r, c, t, 10f, 10f);
            Assert.AreEqual(low == 10 ? 1f : 0f, P(0, r, c, t), 1e-4f); Assert.AreEqual(low == 2 ? 1f : 0f, P(1, r, c, t), 1e-4f); Assert.AreEqual(low == 1 ? 1f : 0f, P(2, r, c, t), 1e-4f);
            Assert.AreEqual(middle == 4 ? 1f : 0f, P(3, r, c, t), 1e-4f); Assert.AreEqual(middle == 7 ? 1f : 0f, P(4, r, c, t), 1e-4f);
            Assert.AreEqual(high == 5 ? 1f : 0f, P(6, r, c, t), 1e-4f); Assert.AreEqual(high == 9 ? 1f : 0f, P(7, r, c, t), 1e-4f);
        }
        for (float x = 0f; x < 1f; x += 0.005f)
            for (int k = 0; k < 8; k++)
            {
                Assert.Less(Mathf.Abs(P(k, x + 0.005f, 0.9f, 0f) - P(k, x, 0.9f, 0f)), 0.12f); Assert.Less(Mathf.Abs(P(k, 0f, x + 0.005f, 0f) - P(k, 0f, x, 0f)), 0.2f);
                Assert.GreaterOrEqual(Mathf.Max(P(0, x, 0.9f, 0f), Mathf.Max(P(1, x, 0.9f, 0f), P(2, x, 0.9f, 0f))), 0.75f, "no gap between two kinds");
            }
        Assert.AreEqual(0f, P(0, 0.85f, 0.9f, 1f, 1f), 1e-4f, "a tower of its own brings its own rain cloud");
    }

    static Vector4[] Storms(params Vector3[] at)     // km, how strong
    {
        const int N = SkyWeatherGrid.N; var a = new Vector4[N * N];
        for (int c = 0; c < a.Length; c++)
            foreach (var s in at) a[c].z = Mathf.Max(a[c].z, s.z * Mathf.Clamp01(1.6f - (new Vector2((c % N + 0.5f) * 3.125f - 100f, (c / N + 0.5f) * 3.125f - 100f) - new Vector2(s.x, s.y)).magnitude / 7f));
        return a;
    }
    [Test]
    public void Towers_StandWhereTheStormsAre_GrowAndFollow()
    {
        var corner = new Vector2(-100f, -100f); var t = new SkyTowers();
        void Read(bool now, params Vector3[] s) { float most = 0f; foreach (var q in s) most = Mathf.Max(most, q.z); t.Read(Storms(s), corner, 200f, most, now); }
        Read(true, new Vector3(40f, 10f, 1f), new Vector3(-30f, -50f, 0.7f), new Vector3(0f, 80f, 0.1f));
        Assert.AreEqual(2, t.Count); Assert.AreEqual(1f, t[0].grown); Assert.Less((t[0].at - new Vector2(40f, 10f)).magnitude, 1.5f); Assert.Less((t[1].at - new Vector2(-30f, -50f)).magnitude, 1.5f);

        // the first moves on, the second dies, a third comes
        Vector2 last = t[0].at; float x = 40f, grown = 1f;
        for (int i = 0; i < 60 * 240; i++)
        {
            if (i % 64 == 0) Read(false, new Vector3(x, 10f, 1f), new Vector3(-10f, 70f, 0.8f));
            x += 0.015f / 60f; t.Tick(new Vector2(0.01f, 0f), 1f / 60f, 1f / 60f);
            Assert.Less((t[0].at - last).magnitude, 0.02f, "no jumps"); last = t[0].at;
            float g = 0f; for (int k = 0; k < t.Count; k++) if (t[k].at.y < -30f) g = t[k].grown;
            Assert.LessOrEqual(Mathf.Abs(g - (i == 0 ? 1f : grown)), 0.001f); grown = g;
        }
        Assert.AreEqual(2, t.Count); Assert.Less((t[0].at - new Vector2(x, 10f)).magnitude, 1.5f); Assert.AreEqual(1f, t[1].grown, 1e-3f); Assert.Greater(t[1].at.y, 60f);
        Assert.AreEqual(0.0075f, t.Velocity.x, 0.002f, "the mean of one that moves and one that stands");
        // a whole land of thunder: many, apart from each other
        var all = new Vector4[SkyWeatherGrid.N * SkyWeatherGrid.N]; Array.Fill(all, new Vector4(0f, 0f, 1f, 0f));
        t.Read(all, corner, 200f, 1f, true); Assert.AreEqual(SkyTowers.Most, t.Count);
        for (int i = 0; i < t.Count; i++) for (int k = 0; k < i; k++) Assert.Greater((t[i].at - t[k].at).magnitude, 18f);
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
    public void Lightning_IsSeenForAWhile_AndNeverStrobes()
    {
        const float dt = 1f / 240f, gap = 1.5f;      // SkyLightning.kGap
        for (int n = 0; n < 200; n++)
        {
            float id = 91f + 13f * n, last = 9f, low = 0f, before = 0f, top = 0f, first = 0f, end = 0f, seen = 0f, leader = 0f; int flashes = 0; bool up = false;
            for (float t = -0.3f; t < 1.4f; t += dt)
            {
                var l = SkyLightning.At(t, dt, 0.045f, false, 0.55f, id);
                if (l.bolt > 0.01f) seen += dt;
                if (t < 0f && l.bolt > 0f) { Assert.GreaterOrEqual(l.progress, leader, "the leader never goes back"); leader = l.progress; }
                if (l.power > before) { if (!up) { low = before; up = true; } top = l.power; }
                else if (up && l.power < before)
                {
                    up = false;
                    if (top - low > 0.1f) { flashes++; Assert.Less(top, last, "each weaker than the one before"); last = top; end = t; if (flashes == 1) first = t; }
                }
                before = l.power;
            }
            Assert.That(flashes, Is.InRange(2, 3)); Assert.Less(end - first, gap - 1f, "the next strike's first flash is more than a second after this one's last");
            Assert.That(seen, Is.InRange(0.4f, 0.75f));
        }
    }

    // The light of a strike close by on the ground: seen at 30 pictures a second, a first flash and two weaker ones, gone after half a second.
    [Test]
    public void ANearStrike_LightsTheLandLongEnoughToBeSeen()
    {
        for (int n = 0; n < 200; n++)
        {
            float id = 91f + 13f * n, before = 0f, last = 9f; int seen = 0, flashes = 0;
            for (float t = -0.2f + 0.0001f * n; t < 1f; t += 1f / 30f)
            {
                float land = SkyLightning.At(t, 1f / 30f, 0.045f, false, 0.55f, id, true).land; if (t < 0f || t > 0.55f) Assert.AreEqual(0f, land); if (land > 0.1f) seen++;
                if (land > before + 0.05f) { flashes++; Assert.Less(land, last, "each weaker than the one before"); last = land; }
                before = land;
            }
            Assert.AreEqual(3, flashes, "never more: no strobe"); Assert.That(seen, Is.InRange(8, 15));
            Assert.AreEqual(0f, SkyLightning.At(0.02f, 1f / 30f, 0.045f, true, 0.55f, id, true).land, "reducedFlashes");
        }
    }

    [Test]
    public void NearStrikes_AreTheirIdsAlone_AndKeepTheirDistance()
    {
        int near = 0, close = 0, inView = 0; const int all = 4096;
        for (int i = 0; i < all; i++)
        {
            float id = SkyLightning.IdOf(i); if (SkyStrike.IsNear(id, 0.125f)) near++;
            Vector2 a = SkyStrike.Away(id, 0, 1.1f, 0.7f); Assert.AreEqual(a, SkyStrike.Away(id, 0, 1.1f, 0.7f));
            Assert.That(a.magnitude, Is.InRange(14.99f, 150.01f)); if (a.magnitude < 30f) close++;
            if (Mathf.Abs(Mathf.Repeat(Mathf.Atan2(a.x, a.y) - 1.1f + Mathf.PI, 2f * Mathf.PI) - Mathf.PI) < 0.7f) inView++;
        }
        Assert.That(near / (float)all, Is.InRange(0.1f, 0.15f)); Assert.Less(close / (float)all, 0.11f); Assert.Greater(inView / (float)all, 0.75f);
        var path = new Vector4[SkyStrike.Points]; var again = new Vector4[SkyStrike.Points];
        for (int n = 0; n < 50; n++)
        {
            SkyStrike.Path(91f + 7f * n, 900f, path); SkyStrike.Path(91f + 7f * n, 900f, again); CollectionAssert.AreEqual(path, again);
            Assert.Less(((Vector3)path[SkyStrike.Main]).magnitude, 1e-3f, "at the foot");
            for (int i = 0; i < path.Length; i++) Assert.IsTrue(path[i].y >= -1e-3f && !float.IsNaN(path[i].x), "never under the ground");
            for (int i = 1; i <= SkyStrike.Main; i++) if (path[i].y < 20f) Assert.Less(Vector3.Distance(path[i], path[i - 1]), 3f, "fine near the ground");
        }
    }

    // It has no buffers, only arrays of constants: they must be as long in the shaders as here, and the two must count the same quads.
    [Test]
    public void StrikeShaders_CountAsTheScriptsDo()
    {
        string near = System.IO.File.ReadAllText(Application.dataPath + "/TerrainGen/Shaders/Sky/SkyStrike.hlsl"), far = System.IO.File.ReadAllText(Application.dataPath + "/TerrainGen/Shaders/Sky/SkyLightning.hlsl");
        int Of(string text, string pattern) => int.Parse(System.Text.RegularExpressions.Regex.Match(text, pattern).Groups[1].Value);
        Assert.AreEqual(SkyStrike.Points, Of(near, @"_StrikePath\[(\d+)\]")); Assert.AreEqual(SkyLightning.Points, Of(far, @"#define SKY_BOLT_POINTS (\d+)"));
        int main = Of(near, @"#define STRIKE_MAIN (\d+)"), branches = Of(near, @"#define STRIKE_BRANCHES (\d+)"), twigs = Of(near, @"#define STRIKE_TWIGS (\d+)"), glows = Of(near, @"#define STRIKE_GLOWS (\d+)");
        Assert.AreEqual(SkyStrike.Main, main); Assert.AreEqual(SkyStrike.Branches, branches); Assert.AreEqual(SkyStrike.Twigs, twigs); Assert.AreEqual(main / 4, glows);
        Assert.AreEqual(main + branches * twigs, Of(near, @"#define STRIKE_LINES (\d+)")); Assert.AreEqual(SkyStrike.Puffs, Of(near, @"#define STRIKE_PUFFS (\d+)"));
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

    [Test]
    public void AFarStormDoesNotLightTheWholeSky()
    {
        Assert.AreEqual(1f, SkyLightning.Around(12f)); Assert.AreEqual(0f, SkyLightning.Around(60f));
        Assert.That(SkyLightning.Around(32f), Is.InRange(0.3f, 0.7f));
    }

    [Test]
    public void TheCoversDrift_NeverJumps([Values(0.1f, 3f, 7f, 30f, -5f)] float wind, [Values(0.0, 4095.9999, -4096.0)] double start)
    {
        double at = start; float last = (float)start;
        for (int i = 0; i < 2000; i++)
        {
            at = SkyAir.Carried(at, wind, 1f / 60f);
            Assert.Less(Mathf.Abs((float)at - last), 0.002f, "frame " + i); last = (float)at;
        }
        Assert.AreEqual(-wind * 0.001 * 2000 / 60.0, at - start, 1e-4, "carried as far as the wind blew");
    }
}
