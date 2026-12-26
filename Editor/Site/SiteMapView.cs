using UnityEngine;

// The colours and words of the site maps
public static class SiteMapView
{
    public enum Layer { Ground, Moisture, SoilDepth, Richness, Summer, Winter, Rain, StrongWind, Sun, Salt, Hollow, Slope, Warmth, Washed }

    public static string Name(Layer l) => l switch { Layer.SoilDepth => "Soil depth", Layer.Richness => "Rich soil", Layer.StrongWind => "Strong wind", Layer.Hollow => "Ridges and hollows", Layer.Warmth => "Warm oases", Layer.Washed => "Bare washed rock", _ => l.ToString() };
    public static (string low, string high) Ends(Layer l) => l switch
    {
        Layer.Moisture => ("dry", "waterlogged"), Layer.SoilDepth => ("bare", "3 m"), Layer.Richness => ("poor", "rich"), Layer.Summer => ("-10 C", "30 C"), Layer.Winter => ("-30 C", "25 C"), Layer.Rain => ("0", "2500 mm a year"), Layer.StrongWind => ("0", "18 m/s"),
        Layer.Sun => ("shady slope", "sunny slope"), Layer.Salt => ("none", "at the sea"), Layer.Hollow => ("ridge", "hollow"), Layer.Slope => ("level", "60 degrees"), Layer.Warmth => ("none", "mild, then boiling"), Layer.Washed => ("none", "all rock"), _ => ("", ""),
    };

    static Color32 C(int rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
    static readonly Color32[] kWet = { C(0xD6B878), C(0xE1D78C), C(0x5AAA5A), C(0x1E6E96), C(0x142878) }, kDeep = { C(0xEBEBEB), C(0xC8AA78), C(0x784B28), C(0x2D190A) }, kRich = { C(0xE6D7B4), C(0xAAAA5A), C(0x3C7828), C(0x0F3214) },
        kWarm = { C(0x3C50C8), C(0xAAD7F0), C(0xFAF0AA), C(0xD23C1E) }, kWind = { C(0xF0F5F0), C(0x78BEC8), C(0x3C50AA), C(0x5A145A) }, kTwo = { C(0x325A96), C(0xF0F0EB), C(0xD28C28) }, kOne = { C(0xF5F5F0), C(0x8C3278) }, kHot = { C(0xF0F2F5), C(0x78B464), C(0xD23C1E) };
    static readonly Color32 kWater = C(0x192D46);

    public static Color32 Ramp(Layer l, float t)
    {
        var a = l switch { Layer.Moisture => kWet, Layer.Rain => kWet, Layer.SoilDepth => kDeep, Layer.Richness => kRich, Layer.Summer => kWarm, Layer.Winter => kWarm, Layer.Warmth => kHot, Layer.StrongWind => kWind, Layer.Sun => kTwo, Layer.Hollow => kTwo, _ => kOne };
        t = Mathf.Clamp01(t) * (a.Length - 1); int i = Mathf.Min((int)t, a.Length - 2); return Color32.Lerp(a[i], a[i + 1], t - i);
    }
    static float Share(Layer l, in SiteConditions s) => l switch
    {
        Layer.Moisture => s.moisture, Layer.SoilDepth => Mathf.Sqrt(s.soilDepth / 3f), Layer.Richness => s.richness, Layer.Summer => (s.summer + 10f) / 40f, Layer.Winter => (s.winter + 30f) / 55f, Layer.Rain => s.rain / 2500f, Layer.StrongWind => s.wind.strong / 18f,
        Layer.Sun => s.sun * 0.5f, Layer.Salt => s.salt, Layer.Hollow => 0.5f + 0.5f * s.hollow, Layer.Warmth => 0.5f * (s.warm + s.boils), Layer.Washed => s.raised.bare, _ => s.degrees / 60f,
    };

    // light: hillshade from the north-west
    public static Color32 Colour(Layer l, in SiteConditions s, Color32[] grounds, float relief)
    {
        return s.water ? kWater : Lit(l == Layer.Ground ? grounds[(int)s.ground] : Ramp(l, Share(l, s)), s, relief);
    }
    static Color32 Lit(Color32 c, in SiteConditions s, float relief)
    {
        float k = Mathf.Clamp(1f + relief * (s.rise.x - s.rise.y), 0.55f, 1.3f);
        return new Color32((byte)Mathf.Min(255f, c.r * k), (byte)Mathf.Min(255f, c.g * k), (byte)Mathf.Min(255f, c.b * k), 255);
    }

    // Plants: one species (its fit), or which tree leads (its colour, paler where it hardly grows)
    public static readonly Color32 kBare = C(0xDDD8CC);
    public static Color32 Plant(Color32 colour, float fit, in SiteConditions s, float relief) => s.water ? kWater : Lit(fit < PlantFit.kGrows ? kBare : Color32.Lerp(kBare, colour, 0.3f + 0.7f * fit), s, relief);

    public static string Why(PlantLimit l) => l switch
    {
        PlantLimit.Nothing => "nothing holds it back", PlantLimit.Water => "water", PlantLimit.SummerCold => "summer too cold", PlantLimit.SummerHeat => "summer too hot", PlantLimit.WarmWinter => "winter too warm", PlantLimit.WetGround => "ground too wet",
        PlantLimit.ThinSoil => "soil too thin", PlantLimit.PoorSoil => "soil too poor", PlantLimit.Slope => "too steep", PlantLimit.HotGround => "ground too hot", _ => l.ToString().ToLowerInvariant(),
    };

    static readonly string[] kTo = { "east", "north-east", "north", "north-west", "west", "south-west", "south", "south-east" };
    public static string Words(in SiteConditions s)
    {
        if (s.water) return $"water\nbed {s.height:0} m"; int to = Mathf.RoundToInt(Mathf.Atan2(s.wind.toward.y, s.wind.toward.x) / (Mathf.PI / 4f)) & 7; string far(float m) => m > 5000f ? $"{m / 1000f:0} km" : $"{m:0} m";
        return $"{s.ground} ({100f * s.grounds[s.ground]:0} %), {s.height:0} m high, {s.degrees:0} degrees steep\nsummer {s.summer:0} C, winter {s.winter:0} C, rain {s.rain:0} mm\nsoil: moisture {s.moisture:0.00}, {s.soilDepth:0.0} m deep, rich {s.richness:0.00}\n" +
            $"wind: strong {s.wind.strong:0} m/s toward the {kTo[to]}, steady {s.wind.Steady:0.0}\nriver or lake {far(s.toFresh)}, sea {far(s.toSea)}, salt {s.salt:0.00}" + (s.boils > 0.3f ? "\nboiling ground" : s.warm > 0.05f ? "\nwarmed from below" : "");
    }
}
