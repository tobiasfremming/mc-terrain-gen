using System;
using UnityEngine;

// The storms of the wind's square, 4 km round the viewer: what the weather map says, or what was set by hand, on a coarse grid. Main thread.
public static class WindStorm
{
    // In a full storm the noise of WindField.compute is this much weaker, or it would blow against the wind; with its gusts and ceiling the texture's mean is then
    // 1.08 x its base (measured on a copy of the shader's maths).
    public const float TextureMean = 1.08f, NoiseKept = 0.5f;
    public const float Run = 12f;      // m/s: the gust pattern goes no faster in a storm, or grass and trees only shake

    static readonly WindStormSettings s_default = new WindStormSettings();
    public static WindStormSettings Settings { get { var f = WindField.Instance; return f != null && f.settings != null && f.settings.storm != null ? f.settings.storm : s_default; } }

    // ---- set by hand. A button's storm takes some seconds to get up and to lie down: WindSystem goes there from the storm it shows when Turns changes.
    public const float Seconds = 5f;
    static SkyHandWeather s_hand = s_none; static bool s_known;
    public static int Turns { get; private set; }       // goes up when the weather is set to something else by hand, or let go
    // since: s after that. Even, so that blends of a second each give the same line.
    public static StormAt Turning(in StormAt from, in StormAt to, float since) => StormAt.Lerp(from, to, Mathf.Clamp01(since / Seconds));
    static SkyHandWeather s_none => new SkyHandWeather { cover = -1f, storm = -1f, rain = -1f, snow = -1f, fog = -1f, dust = -1f };

    public static void Look()
    {
        var sky = SkySystem.Active; bool any = sky != null && sky.settings != null && sky.settings.weather != null;
        Take(any ? SkyHandWeather.Of(sky.settings.weather) : s_none);
    }
    // As SkyWeatherGrid.AirRow shows it: rain by hand means no snow and the other way round; cover or thunder by hand without either, and it rains as those say, not as the world does.
    public static void Take(in SkyHandWeather h)
    {
        if (s_known && (h.storm != s_hand.storm || h.cover != s_hand.cover || h.rain != s_hand.rain || h.snow != s_hand.snow)) Turns++;
        s_hand = h; s_known = true;
    }

    // The storm that stands on the ground, sand or snow, at a place, 0..1: there when its front is, as strong as it is.
    public static float SandAt(Vector3 at)
    {
        float strong = SkyDust.AnyStrength; if (strong <= 0f) return 0f;
        return SkyDust.BlowsAt(at) * StormAt.Smooth(0.08f, 0.7f, strong);
    }

    public static StormAt Of(WeatherMap map, in WeatherMap.Spot spot, float temperatureDrop, Vector3 at, WindStormSettings s) => Of(map, spot, temperatureDrop, SandAt(at), SkyDust.Strength > 0f ? 0f : 1f, s);      // Strength is sand alone, and the two never stand at once
    // sand: as SandAt; white: 0..1, that storm is one of snow
    public static StormAt Of(WeatherMap map, in WeatherMap.Spot spot, float temperatureDrop, float sand, float white, WindStormSettings s)
    {
        float thunder = 0f, rain = 0f, snow = 0f, falls = 0f, cover = 0f, warm = 15f;
        if (map != null) { thunder = map.Read(map.thunder, spot); falls = map.Read(map.rain, spot); cover = map.Read(map.cover, spot); warm = map.Read(map.temperature, spot); }
        var h = s_hand; bool byHand = h.Falls >= 0f;
        if (h.storm >= 0f) { thunder = h.storm; cover = Mathf.Max(cover, 0.6f * thunder); }
        if (!byHand && (h.cover >= 0f || h.storm >= 0f)) SkyWeatherGrid.Clouds(h.cover >= 0f ? h.cover : cover, thunder, StormAt.Smooth(-2f, 16f, warm), out _, out falls);
        if (falls > 0.3f) { float share = WeatherRules.SnowShare(warm - temperatureDrop); snow = falls * share; rain = falls - snow; }
        if (byHand) { rain = Mathf.Max(0f, h.rain); snow = Mathf.Max(0f, h.snow); }
        return StormAt.Of(thunder, rain, snow, sand, s, white);
    }

    // ---- for shaders (WindDevils.hlsl)
    static readonly int kNow = Shader.PropertyToID("_WindStorm"), kDevils = Shader.PropertyToID("_WindDevils");
    static readonly Vector4[] s_devils = new Vector4[3 * WindDevils.Max];
    static bool s_set;
    public static Vector4 Now { get; private set; }               // _WindStorm
    public static Vector4[] Devils => s_devils;                   // _WindDevils: read it, do not write to it

    public static void Publish(in StormAt at, WindDevils devils)
    {
        int n = devils != null ? devils.Write(s_devils) : 0; var now = new Vector4(n, at.share, at.sand, 0f);
        if (s_set && now == Vector4.zero && Now == Vector4.zero) return;
        Now = now; s_set = true;
        Shader.SetGlobalVector(kNow, now); Shader.SetGlobalVectorArray(kDevils, s_devils);
    }

    // Shader globals outlive scripts: after a reload they would still hold the last storm.
#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
#endif
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void Clear()
    {
        s_known = false; s_hand = s_none;
        Array.Clear(s_devils, 0, s_devils.Length); Now = Vector4.zero; s_set = true;
        Shader.SetGlobalVector(kNow, Vector4.zero); Shader.SetGlobalVectorArray(kDevils, s_devils);
    }
}
