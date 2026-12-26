using System;
using UnityEngine;

// What a species asks of a place. Four numbers: none below x, content from y to z, none above w. Two numbers: the first and the last of the slope between none and content.
[Serializable]
public struct PlantAsks
{
    [Tooltip("Deg C, its warmest season. The first number makes the tree line.")] public Vector4 summer;
    [Tooltip("Deg C, its coldest season. The first is the frost that kills it, the last a winter too warm to rest in.")] public Vector4 winter;
    [Tooltip("Soil moisture, 0 dry .. 1 waterlogged. The first two are how it stands drought, the last two how it stands wet feet.")] public Vector4 moisture;
    [Tooltip("Metres of soil: none at the first, enough at the second.")] public Vector2 depth;
    [Tooltip("Rich soil 0..1: none at the first, enough at the second.")] public Vector2 rich;
    [Tooltip("Salt 0..1: content up to the first, none from the second.")] public Vector2 salt;
    [Tooltip("Degrees of slope: content up to the first, none from the second.")] public Vector2 slope;
    [Range(0f, 1f), Tooltip("How well it crowds out others where both would grow.")] public float crowds;
}

// What holds a plant back most at a place
public enum PlantLimit { Nothing, Water, SummerCold, SummerHeat, Frost, WarmWinter, Drought, WetGround, ThinSoil, PoorSoil, Wind, Salt, Slope, HotGround }

// How well a species suits a place. Pure arithmetic, any thread. One thing it cannot stand rules it out, however good the rest is.
public static class PlantFit
{
    static float Up(float a, float b, float x) => b > a ? SiteRules.Smooth(a, b, x) : x >= b ? 1f : 0f;

    // stands: the plant's own hardiness against wind, see Stands
    public static float Of(in PlantAsks a, float stands, in SiteConditions s, out PlantLimit limit)
    {
        float least = Rest(a, s, out float sum, out limit); if (InWind(stands, s.wind.strong) < least) limit = PlantLimit.Wind; return Of(least, sum, stands, s.wind.strong);
    }
    // The same in two halves, for who knows the wind better than the site does: behind other trees it is less
    public static float Of(float least, float sum, float stands, float strong) { float w = InWind(stands, strong); return Mathf.Min(least, w) * (0.5f + 0.5f * (sum + w) / kThings); }
    static float InWind(float stands, float strong) => 1f - Up(0.22f * stands, 0.45f * stands, strong);
    const float kThings = 9f;

    public static float Rest(in PlantAsks a, in SiteConditions s, out float all, out PlantLimit limit)
    {
        all = 0f; limit = PlantLimit.Water; if (s.water) return 0f; limit = PlantLimit.Nothing; float least = 1f, sum = 0f;
        void Take(float v, PlantLimit why, ref PlantLimit l) { sum += v; if (v < least) { least = v; l = why; } }
        void Range(in Vector4 r, float x, PlantLimit low, PlantLimit high, ref PlantLimit l) { float u = Up(r.x, r.y, x), d = 1f - Up(r.z, r.w, x); Take(Mathf.Min(u, d), u < d ? low : high, ref l); }
        Range(a.summer, s.summer, PlantLimit.SummerCold, PlantLimit.SummerHeat, ref limit); Range(a.winter, s.winter, PlantLimit.Frost, PlantLimit.WarmWinter, ref limit); Range(a.moisture, s.moisture, PlantLimit.Drought, PlantLimit.WetGround, ref limit);
        Take(Up(a.depth.x, a.depth.y, s.soilDepth), PlantLimit.ThinSoil, ref limit); Take(Up(a.rich.x, a.rich.y, s.richness), PlantLimit.PoorSoil, ref limit); Take(1f - Up(a.salt.x, a.salt.y, s.salt), PlantLimit.Salt, ref limit); Take(1f - Up(a.slope.x, a.slope.y, s.degrees), PlantLimit.Slope, ref limit);
        Take(1f - Up(0.2f, 0.7f, s.boils), PlantLimit.HotGround, ref limit); all = sum; return least;
    }

    // From the storm that turns it out or strips it (m/s, PlantWind) to what it stands year in, year out. Far beyond any storm it makes no difference
    public static float Stands(float roots, float limbs) => Mathf.Min(roots, limbs, 70f);

    // 0 dead .. 1 full crown, for the plant that stands there
    public static float Health(float fit) => Mathf.Sqrt(Mathf.Clamp01(fit));

    // Who leads where several would grow: the best fit, and among equals the one that crowds the others out. -1: none
    public static int Leads(PlantAsks[] all, float[] stands, in SiteConditions s, out float fit)
    {
        int best = -1; float most = 0f; fit = 0f; for (int i = 0; i < all.Length; i++) { float f = Of(all[i], stands[i], s, out _), k = f * (0.6f + 0.4f * all[i].crowds); if (f < kGrows || k <= most) continue; most = k; best = i; fit = f; } return best;
    }
    public const float kGrows = 0.08f;      // under this none come up
}
