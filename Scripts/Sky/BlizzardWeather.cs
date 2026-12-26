using UnityEngine;

// When the world's own weather makes a snowstorm (WEATHER.md): where it is cold, snows hard and blows, and then only by chance. SkyDust asks for it along the wind.
// Plain numbers, no scene.
public static class BlizzardWeather
{
    // 0..1, as thick as the dust of a sandstorm of that strength. falls: rain or snow 0..1; ground: deg C there; speed: the wind aloft, m/s; chance: Chance
    public static float Much(float falls, float ground, float speed, float chance) =>
        chance <= 0f ? 0f : chance * (0.55f + 0.45f * WeatherRules.Smooth(12f, 22f, speed)) * WeatherRules.Smooth(0.22f, 0.50f, falls) * WeatherRules.Smooth(9f, 14f, speed) * (1f - WeatherRules.Smooth(-3f, 0f, ground));

    // 0..1 for a region of some 60 km and half a day: most of the time 0. The same place and hour always give the same, so nothing has to be kept. days: the world's clock; x, z: m of the world map
    public static float Chance(double days, double x, double z)
    {
        double t = days * 2.0, a = x / 60000.0, b = z / 60000.0; long it = Floor(t), ia = Floor(a), ib = Floor(b); float ft = Fade(t - it), fa = Fade(a - ia), fb = Fade(b - ib), v = 0f;
        for (int k = 0; k < 8; k++) v += Roll(it + (k & 1), ia + (k >> 1 & 1), ib + (k >> 2)) * ((k & 1) != 0 ? ft : 1f - ft) * ((k >> 1 & 1) != 0 ? fa : 1f - fa) * (k >> 2 != 0 ? fb : 1f - fb);
        return WeatherRules.Smooth(kFrom, kFrom + 0.10f, v);
    }
    const float kFrom = 0.71f;
    static long Floor(double v) => (long)System.Math.Floor(v);
    static float Fade(double f) => (float)(f * f * (3.0 - 2.0 * f));
    static float Roll(long t, long x, long z)
    {
        unchecked { ulong h = (ulong)t * 0x9E3779B97F4A7C15UL ^ (ulong)x * 0xC2B2AE3D27D4EB4FUL ^ (ulong)z * 0x165667B19E3779F9UL; h ^= h >> 31; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 29; h *= 0x94D049BB133111EBUL; h ^= h >> 32; return (h >> 40) * (1f / 16777216f); }
    }
}
