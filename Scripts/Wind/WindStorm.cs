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

    // ---- set by hand, eased: a button's storm takes some seconds to get up and to lie down
    struct Hand { public float value, share; }
    static Hand s_thunder, s_rain, s_snow, s_cover, s_guess; static bool s_known;
    public static bool ByHand => s_thunder.share > 0f || s_rain.share > 0f || s_snow.share > 0f || s_guess.share > 0f;
    static readonly SkyHandWeather s_none = new SkyHandWeather { cover = -1f, storm = -1f, rain = -1f, snow = -1f, fog = -1f, dust = -1f };

    public static void Ease(float dt)
    {
        var sky = SkySystem.Active; bool any = sky != null && sky.settings != null && sky.settings.weather != null;
        Take(any ? SkyHandWeather.Of(sky.settings.weather) : s_none, dt);
    }
    // As SkyWeatherGrid.AirRow shows it: rain by hand means no snow and the other way round; cover or thunder by hand without either, and it rains as those say, not as the world does.
    public static void Take(in SkyHandWeather h, float dt)
    {
        bool falls = h.Falls >= 0f;
        float step = s_known ? dt / 5f : 1f; s_known = true;
        To(ref s_thunder, h.storm, step); To(ref s_cover, h.cover, step);
        To(ref s_rain, falls ? Mathf.Max(0f, h.rain) : -1f, step); To(ref s_snow, falls ? Mathf.Max(0f, h.snow) : -1f, step);
        To(ref s_guess, !falls && (h.cover >= 0f || h.storm >= 0f) ? 0f : -1f, step);
    }
    static void To(ref Hand h, float want, float step)
    {
        if (want >= 0f) { h.value = h.share <= 0f ? want : Mathf.MoveTowards(h.value, want, step); h.share = Mathf.MoveTowards(h.share, 1f, step); }
        else h.share = Mathf.MoveTowards(h.share, 0f, step);
    }

    // Sand at a place, 0..1: there when the storm's front is, as strong as the storm is.
    public static float SandAt(Vector3 at)
    {
        float strong = SkyDust.Strength; if (strong <= 0f) return 0f;
        return (1f - SkyDust.RainLeft(at)) * StormAt.Smooth(0.08f, 0.7f, strong);
    }

    public static StormAt Of(WeatherMap map, in WeatherMap.Spot spot, float temperatureDrop, Vector3 at, WindStormSettings s)
    {
        float thunder = 0f, rain = 0f, snow = 0f, falls = 0f, cover = 0f, warm = 15f;
        if (map != null) { thunder = map.Read(map.thunder, spot); falls = map.Read(map.rain, spot); cover = map.Read(map.cover, spot); warm = map.Read(map.temperature, spot); }
        thunder = Mathf.Lerp(thunder, s_thunder.value, s_thunder.share);
        if (s_guess.share > 0f)
        {
            cover = Mathf.Lerp(Mathf.Max(cover, 0.6f * thunder * s_thunder.share), s_cover.value, s_cover.share);
            SkyWeatherGrid.Clouds(cover, thunder, StormAt.Smooth(-2f, 16f, warm), out _, out float shown); falls = Mathf.Lerp(falls, shown, s_guess.share);
        }
        if (falls > 0.3f) { float share = WeatherRules.SnowShare(warm - temperatureDrop); snow = falls * share; rain = falls - snow; }
        rain = Mathf.Lerp(rain, s_rain.value, s_rain.share); snow = Mathf.Lerp(snow, s_snow.value, s_snow.share);
        return StormAt.Of(thunder, rain, snow, SandAt(at), s);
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
        s_known = false; s_thunder = s_rain = s_snow = s_cover = s_guess = default;
        Array.Clear(s_devils, 0, s_devils.Length); Now = Vector4.zero; s_set = true;
        Shader.SetGlobalVector(kNow, Vector4.zero); Shader.SetGlobalVectorArray(kDevils, s_devils);
    }
}
