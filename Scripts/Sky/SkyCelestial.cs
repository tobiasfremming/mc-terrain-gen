using System;
using UnityEngine;

// Where the sun, the moon and the stars are, and how bright the eye lets it look: Common.glsl of the prototype as pure functions.
// Local directions: x east, y up, z north.
public static class SkyCelestial
{
    public const double SolarYear = 365.2425;
    const double kSpring = 79.615;     // day of the year (1 = 1 January 2026) of the spring equinox: the world's clock starts there (WindWorldLayer.Season)
    const double kDeg = Math.PI / 180.0;

    // A moment at a place.
    public struct Moment
    {
        public double days;                 // days since 2000-01-01 12:00 UTC
        public double utcHour;
        public double latitude, longitude;  // degrees
    }

    // day: 1 = 1 January 2026, as DAY of the prototype; hour: local civil time.
    public static Moment At(double day, double hour, double latitude, double longitude = 0.0, double utcOffset = 0.0)
    {
        double utc = hour - utcOffset;
        return new Moment { days = 9496.5 + Math.Floor(day) - 1.0 + utc / 24.0, utcHour = utc, latitude = latitude, longitude = longitude };
    }

    // The same from the world's clock. A world year is a whole solar year however few days it has, so the sun, the seasons and the wind agree;
    // the moon keeps its 12.4 months a year.
    public static Moment FromClock(double clock, double daySeconds, double yearDays, double latitude, double longitude = 0.0, double utcOffset = 0.0)
    {
        double worldDays = clock / Math.Max(1.0, daySeconds), hour = (worldDays - Math.Floor(worldDays)) * 24.0;
        return new Moment { days = 9496.5 + kSpring - 1.0 + worldDays / Math.Max(1.0, yearDays) * SolarYear, utcHour = hour - utcOffset, latitude = latitude, longitude = longitude };
    }

    public static double HourOf(double clock, double daySeconds) { double d = clock / Math.Max(1.0, daySeconds); return (d - Math.Floor(d)) * 24.0; }

    // Days of the world, whole at local midnight. byHand: hour is not the clock's own.
    public static double WorldDays(double clock, double daySeconds, double hour, bool byHand)
    {
        double d = clock / Math.Max(1.0, daySeconds);
        return byHand ? Math.Floor(d) + hour / 24.0 : d;
    }

    // 1 .. 366.24
    public static double DayOfYear(in Moment m) => 1.0 + Mod(m.days - 9496.5, SolarYear);

    // Angle of the stars' frame, radians.
    public static double Sidereal(in Moment m) => kDeg * Mod(280.4606 + 0.98564737 * m.days + 15.0 * (m.utcHour - 12.0) + m.longitude, 360.0);

    static Vector3 Ecliptic(in Moment m, double lon, double lat, double parallax)
    {
        double e = kDeg * (23.439 - 0.00000036 * m.days);
        double ux = Math.Cos(lon) * Math.Cos(lat), uy = Math.Sin(lon) * Math.Cos(lat), uz = Math.Sin(lat);
        double x = ux, y = uy * Math.Cos(e) - uz * Math.Sin(e), z = uy * Math.Sin(e) + uz * Math.Cos(e);
        double a = Sidereal(m), b = kDeg * m.latitude, sa = Math.Sin(a), ca = Math.Cos(a), sb = Math.Sin(b), cb = Math.Cos(b);
        double lx = -sa * x + ca * y, ly = cb * ca * x + cb * sa * y + sb * z - parallax, lz = -sb * ca * x - sb * sa * y + cb * z;
        double k = 1.0 / Math.Sqrt(lx * lx + ly * ly + lz * lz);
        return new Vector3((float)(lx * k), (float)(ly * k), (float)(lz * k));
    }

    public static Vector3 ToSun(in Moment m)
    {
        double t = m.days, g = kDeg * Mod(357.529 + 0.98560028 * t, 360.0);
        return Ecliptic(m, kDeg * Mod(280.459 + 0.98564736 * t + 1.915 * Math.Sin(g) + 0.020 * Math.Sin(2.0 * g), 360.0), 0.0, 0.0);
    }

    public static Vector3 ToMoon(in Moment m)
    {
        double t = m.days, a = kDeg * Mod(134.963 + 13.064993 * t, 360.0), f = kDeg * Mod(93.272 + 13.22935 * t, 360.0);
        double l = kDeg * Mod(218.316 + 13.176396 * t + 6.289 * Math.Sin(a), 360.0);
        return Ecliptic(m, l, kDeg * 5.128 * Math.Sin(f), 0.0166);
    }

    // Lit part of the moon's disc, 0 new .. 1 full.
    public static float MoonLit(Vector3 toSun, Vector3 toMoon) => Mathf.Clamp01(0.5f * (1f - Vector3.Dot(toSun, toMoon)));

    // The celestial north pole: a steady "up" for the sun's light, never near the sun or the moon.
    public static Vector3 Pole(double latitude) => new Vector3(0f, (float)Math.Sin(kDeg * latitude), (float)Math.Cos(kDeg * latitude));

    // How the prototype sets its exposure from the sun's height (sine).
    public static float Meter(float sy, Vector3 gain) =>
        gain.x + gain.y * (1f - Smooth(-0.08f, 0.22f, sy)) + gain.z * (1f - Smooth(-0.23f, -0.04f, sy));

    public static float Adapt(float now, float target, float dt, float speed) => Mathf.Lerp(now, target, 1f - Mathf.Exp(-Mathf.Min(dt, 0.2f) * speed));

    // Refraction over the lowest few degrees. dip: how much lower the horizon lies than at 2 m (<= 0).
    public static float Apparent(float y, float dip = 0f)
    {
        y -= dip;
        return y + 0.0095f * Mathf.Exp(-Mathf.Max(y, -0.012f) * 23f) * Smooth(-0.055f, -0.018f, y) + dip;
    }

    // The clock was set rather than ran: backward, or more than 1 % of a day (3.6 degrees of sun) in one frame.
    // Only the first of many leaps in a row is a jump: a clock that leaps in every frame is a fast clock, and starting everything afresh each time would slow it for good.
    // since: frames since the last leap.
    public static bool Leap(bool leap, ref int since) { bool first = leap && since > 30; since = leap ? 0 : Math.Min(since + 1, 1000); return first; }
    public static bool ClockJumped(double step, double daySeconds) => step < 0.0 || step > 0.01 * daySeconds;

    // Which body the one directional light is. The sun until its disc is gone (its light is 0 by then), later the moon, growing from 0.
    // Both are linear light, before exposure.
    public static bool PickLight(Vector3 sun, Vector3 moon, float sunHeight, out Vector3 light)
    {
        bool useSun = sunHeight > -0.02f;
        light = useSun ? sun : moon * (1f - Smooth(-0.09f, -0.02f, sunHeight));
        return useSun;
    }

    public static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
    public static double Mod(double x, double y) => x - y * Math.Floor(x / y);
}
