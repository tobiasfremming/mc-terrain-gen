// What a sandstorm brings to the ground and what takes it away again: the same for the weather of the world (WeatherSim, a thread of its own) and for the ground round the viewer (SandCover).
// cm in an hour of the day, which is a minute at the usual 24-minute day.
public static class WeatherSand
{
    public const float Haze = 0.1f, Hides = 0.5f;       // dust that brings nothing; cm of the one that hide the other
    public static volatile float Falls = 2.4f, Most = 12f, Blown = 0.5f, Washed = 1f, Fades = 0.33f;     // Snow.asset

    // cm, top: how much of the top is sand 0..1. dust and rain 0..1, wind m/s, snow: cm there now, fell: how much of that is new
    public static void Step(ref float cm, ref float top, float dust, float wind, float rain, float snow, float fell, float hours)
    {
        float was = cm, storm = dust * Smooth(Haze, 0.35f, dust), most = Most > 0.1f ? Most : 0.1f;
        if (storm > 0f && cm < most) cm += (most - cm) * (1f - (float)System.Math.Exp(-Falls * storm * hours / most));
        cm -= (Clamp(1f - 4f * storm) * (Fades + Blown * Clamp((wind - 5f) / 8f)) + Washed * rain) * hours;
        if (cm <= 0f) { cm = top = 0f; return; }
        if (cm > was) top += (cm - was) / Hides; if (fell > 0f) top -= fell / Hides; top = Clamp(top);
        // never more than there is of it, never less than shows through the last of the snow
        float deep = Clamp(snow / Hides), less = 1f + (Clamp(cm / Hides) - 1f) * deep, least = cm / (cm + snow) * (1f - deep);
        if (top > less) top = less; if (top < least) top = least;
    }
    static float Clamp(float x) => x < 0f ? 0f : x > 1f ? 1f : x;
    static float Smooth(float a, float b, float x) { x = Clamp((x - a) / (b - a)); return x * x * (3f - 2f * x); }
}
