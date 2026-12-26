using UnityEngine;

public enum GroundKind { Soil, Sand, Gravel, Clay, Rock }

// How a kind of ground breaks: what GroundType (Scripts/Ground) does not say. Hardness and the steepest slope still come from there.
public struct GroundStuff
{
    public GroundKind kind; public string name;
    public float wide;          // width of the hole against packed soil
    public float flat, flatDeep;// width against depth: a charge on the ground, a charge at the best depth
    public float rest;          // degrees: the steepest it lies at
    public float swell;         // room it takes when it lies loose, against before
    public float lumps;         // share of what is thrown out that lands as lumps you can see one by one
    public float lump;          // the biggest lump against the hole's radius
    public float strength;      // Pa: what a heavy thing has to overcome to press a dent
    public float rough;         // how uneven the hole and its rim are
    public Color dry, damp, scorched;     // sRGB: thrown out and lying, fresh in the hole, burnt

    static Color C(float r, float g, float b) => new Color(r, g, b, 1f);

    static readonly GroundStuff s_soil = new GroundStuff { kind = GroundKind.Soil, name = "Soil", wide = 1f, flat = 4.5f, flatDeep = 3.4f, rest = 40f, swell = 1.2f, lumps = 0.22f, lump = 0.13f, strength = 0.35e6f, rough = 0.6f, dry = C(0.385f, 0.315f, 0.23f), damp = C(0.305f, 0.24f, 0.17f), scorched = C(0.17f, 0.145f, 0.125f) };
    static readonly GroundStuff s_sand = new GroundStuff { kind = GroundKind.Sand, name = "Sand", wide = 1.15f, flat = 5f, flatDeep = 4f, rest = 34f, swell = 1.06f, lumps = 0.02f, lump = 0.05f, strength = 0.2e6f, rough = 0.25f, dry = C(0.80f, 0.66f, 0.45f), damp = C(0.69f, 0.55f, 0.36f), scorched = C(0.42f, 0.35f, 0.27f) };
    static readonly GroundStuff s_gravel = new GroundStuff { kind = GroundKind.Gravel, name = "Gravel", wide = 0.9f, flat = 5f, flatDeep = 4f, rest = 38f, swell = 1.1f, lumps = 0.3f, lump = 0.08f, strength = 1.2e6f, rough = 0.5f, dry = C(0.50f, 0.48f, 0.44f), damp = C(0.30f, 0.275f, 0.235f), scorched = C(0.17f, 0.16f, 0.145f) };
    static readonly GroundStuff s_clay = new GroundStuff { kind = GroundKind.Clay, name = "Clay", wide = 1.1f, flat = 4f, flatDeep = 3f, rest = 58f, swell = 1.25f, lumps = 0.4f, lump = 0.16f, strength = 0.25e6f, rough = 0.8f, dry = C(0.56f, 0.40f, 0.29f), damp = C(0.46f, 0.31f, 0.215f), scorched = C(0.24f, 0.175f, 0.14f) };
    static readonly GroundStuff s_rock = new GroundStuff { kind = GroundKind.Rock, name = "Rock", wide = 0.6f, flat = 8f, flatDeep = 6f, rest = 80f, swell = 1.4f, lumps = 0.75f, lump = 0.22f, strength = 60e6f, rough = 1f, dry = C(0.62f, 0.60f, 0.57f), damp = C(0.70f, 0.68f, 0.64f), scorched = C(0.20f, 0.20f, 0.20f) };

    public static GroundStuff Of(GroundKind k) => k == GroundKind.Sand ? s_sand : k == GroundKind.Gravel ? s_gravel : k == GroundKind.Clay ? s_clay : k == GroundKind.Rock ? s_rock : s_soil;

    // From the project's ground; hardness: used when nobody has said which ground lies there; 0 (a field that says nothing at all, as in GemsWaterLab) is soil, our sands have 0.05. Main thread (it reads assets' names).
    public static GroundStuff Of(GroundType g, float hardness)
    {
        string n = g != null ? g.displayName : null; if (g != null) hardness = g.hardness; else if (hardness == 0f) hardness = 0.3f; var s = Of(hardness < 0.15f ? GroundKind.Sand : hardness < 0.55f ? GroundKind.Soil : hardness < 0.75f ? GroundKind.Gravel : GroundKind.Rock);
        if (n == "Clay") s = s_clay; else if (n == "Gravel" || n == "Scree") s = s_gravel;
        if (g != null) { s.name = n; s.rest = Mathf.Min(s.kind == GroundKind.Rock ? 80f : g.steepest, 80f); }
        // fresh faces of the rocks and soils we have
        if (n == "Granite") { s.dry = C(0.60f, 0.58f, 0.57f); s.damp = C(0.70f, 0.67f, 0.65f); }
        else if (n == "Dolomite") { s.dry = C(0.80f, 0.76f, 0.69f); s.damp = C(0.88f, 0.84f, 0.77f); }
        else if (n == "Desert rock") { s.dry = C(0.66f, 0.42f, 0.28f); s.damp = C(0.76f, 0.50f, 0.34f); }
        else if (n == "Sandstone" || n == "Pebble rock") { s.dry = C(0.74f, 0.52f, 0.34f); s.damp = C(0.82f, 0.60f, 0.41f); }
        else if (n == "Ice") { s.dry = C(0.86f, 0.92f, 0.95f); s.damp = C(0.70f, 0.85f, 0.92f); s.scorched = C(0.45f, 0.48f, 0.50f); }
        else if (n == "Sulfur") { s.dry = C(0.80f, 0.74f, 0.32f); s.damp = C(0.62f, 0.52f, 0.18f); }
        return s;
    }
}

// How big a hole a charge makes. W: kilograms of TNT; everything is per cube root of W.
//  - on the ground the hole is 0.8 m x W^(1/3) wide (Kinney and Graham, Explosive Shocks in Air, 1985: 200 blasts, +-30 %)
//  - it grows with burial up to 10 feet for 256 pounds, that is 0.62 m x W^(1/3), and is then about a quarter as deep as wide; on the ground a sixth to an eighth
//    (Nordyke, J. Geophys. Res. 66, 1961: desert alluvium). Packed soil stands steeper than that, so its numbers here are a little deeper
//  - much deeper than that nothing comes out any more
//  - what is thrown out lies thinner with the cube of the distance (McGetchin, Settle, Head, Earth Planet. Sci. Lett. 20, 1973)
public static class GroundSize
{
    public const float Tnt = 4.6e6f, BestDepth = 0.62f;       // J a kilogram
    public static float CubeRoot(float energy) => Mathf.Pow(Mathf.Max(energy, 0f) / Tnt, 1f / 3f);

    // buried: metres under the ground, below 0 above it. Radius and depth of the hole in metres; 0 when nothing opens
    public static void Hole(float energy, float buried, in GroundStuff s, out float radius, out float depth)
    {
        float w = CubeRoot(energy), k = w > 0f ? buried / w : 0f, r;
        if (k < 0f) r = 0.40f * Mathf.Clamp01(1f + k / 0.7f); else if (k < BestDepth) { float t = k / BestDepth; r = Mathf.Lerp(0.40f, 0.75f, t * (2f - t)); } else r = 0.75f * Mathf.Sqrt(Mathf.Clamp01((1.15f - k) / (1.15f - BestDepth)));
        radius = r * w * s.wide; depth = 2f * radius / Mathf.Lerp(s.flat, s.flatDeep, Mathf.Clamp01(k / BestDepth));
    }
}
