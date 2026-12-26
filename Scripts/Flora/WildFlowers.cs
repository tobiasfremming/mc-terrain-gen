using System;
using UnityEngine;

// More flowers of the ground, each made from one of the eight flower heads of Config/GrassFlowerSettings: its own size, petals and colours.
// The site needs are Config/Site/Grasses/<name>.asset. To add one: a line here, and that file.
public static class WildFlowers
{
    struct Row { public string name, from; public Action<GrassType> make; }
    static Color C(float r, float g, float b) => new Color(r, g, b, 1f);

    // from: the kind whose head it has. height in metres; radius of the head before GrassSettings.flowerSizeScale; petal and second petal colour, centre
    static Row R(string name, string from, float height, float radius, Color petal, Color second, Color centre, Action<GrassType> more = null) => new Row
    {
        name = name, from = from, make = t =>
        {
            t.name = name; t.heightScale = height / 0.59f; t.flowerHeadRadius = radius; t.headColor = t.flowerAccentColor = petal; t.flowerPetalColor2 = second; t.flowerCentreColor = centre; t.flowerAccentChance = 0f; more?.Invoke(t);
        }
    };
    static readonly Color kGold = C(0.96f, 0.74f, 0.12f);

    static readonly Row[] kRows =
    {
        // woods and their edges
        R("Bluebell", "violet cluster", 0.34f, 0.011f, C(0.34f, 0.36f, 0.88f), C(0.48f, 0.42f, 0.90f), C(0.30f, 0.28f, 0.66f), t => t.bendScale = 0.9f),
        R("Primrose", "buttercup", 0.20f, 0.019f, C(0.96f, 0.92f, 0.56f), C(0.97f, 0.94f, 0.68f), C(0.94f, 0.72f, 0.14f), t => { t.flowerCupDeg = 12f; t.headSmoothness = 0.3f; }),
        R("WoodAnemone", "daisy", 0.20f, 0.020f, C(0.96f, 0.96f, 0.95f), C(0.95f, 0.90f, 0.94f), C(0.90f, 0.84f, 0.36f), t => { t.flowerPetals = 6; t.flowerPetalWidth = 0.34f; t.flowerCupDeg = 22f; t.flowerCentreSize = 0.2f; }),
        // meadows
        R("OxeyeDaisy", "daisy", 0.62f, 0.030f, C(0.96f, 0.96f, 0.94f), C(0.97f, 0.96f, 0.90f), kGold, t => t.flowerPetalWidth = 0.17f),
        R("CornMarigold", "daisy", 0.48f, 0.026f, C(0.98f, 0.72f, 0.05f), C(0.98f, 0.80f, 0.12f), C(0.90f, 0.58f, 0.05f), t => t.flowerPetalWidth = 0.2f),
        R("RedClover", "clover", 0.40f, 0.015f, C(0.80f, 0.24f, 0.50f), C(0.88f, 0.42f, 0.64f), C(0.94f, 0.78f, 0.84f)),
        R("Thistle", "cornflower", 1.05f, 0.024f, C(0.66f, 0.22f, 0.62f), C(0.74f, 0.32f, 0.70f), C(0.42f, 0.12f, 0.40f), t => { t.flowerCupDeg = 55f; t.widthScale = 1.4f; t.strawColor = C(0.40f, 0.48f, 0.32f); }),
        R("Chicory", "daisy", 0.85f, 0.022f, C(0.42f, 0.55f, 0.94f), C(0.52f, 0.62f, 0.95f), C(0.30f, 0.36f, 0.78f), t => t.flowerPetalWidth = 0.19f),
        R("Scabious", "clover", 0.52f, 0.017f, C(0.60f, 0.54f, 0.88f), C(0.70f, 0.64f, 0.92f), C(0.84f, 0.80f, 0.94f), t => t.flowerBallBulge = 0.55f),
        R("Cosmos", "daisy", 0.80f, 0.036f, C(0.92f, 0.42f, 0.70f), C(0.94f, 0.58f, 0.78f), C(0.94f, 0.74f, 0.14f), t => { t.flowerPetals = 8; t.flowerPetalWidth = 0.34f; t.flowerCentreSize = 0.2f; t.flowerAccentColor = C(0.96f, 0.92f, 0.94f); t.flowerAccentChance = 0.3f; }),
        R("Flax", "buttercup", 0.48f, 0.017f, C(0.46f, 0.60f, 0.95f), C(0.56f, 0.68f, 0.96f), C(0.88f, 0.88f, 0.72f), t => { t.flowerCupDeg = 25f; t.headSmoothness = 0.25f; t.widthScale = 0.7f; }),
        // dry and warm
        R("GoldenPoppy", "poppy", 0.36f, 0.027f, C(0.98f, 0.46f, 0.03f), C(0.99f, 0.62f, 0.06f), C(0.90f, 0.40f, 0.03f), t => t.strawColor = C(0.42f, 0.52f, 0.34f)),
        R("Tulip", "buttercup", 0.36f, 0.026f, C(0.86f, 0.10f, 0.07f), C(0.94f, 0.34f, 0.08f), C(0.12f, 0.08f, 0.06f), t => { t.flowerPetals = 6; t.flowerCupDeg = 72f; t.widthScale = 1.3f; t.flowerAccentColor = C(0.97f, 0.78f, 0.12f); t.flowerAccentChance = 0.35f; t.flowerHeadTiltDeg = 6f; }),
        R("DesertMarigold", "daisy", 0.36f, 0.024f, C(0.98f, 0.82f, 0.10f), C(0.98f, 0.76f, 0.08f), C(0.86f, 0.58f, 0.06f), t => { t.flowerPetalWidth = 0.22f; t.strawColor = C(0.56f, 0.60f, 0.48f); }),
        R("IcePlant", "daisy", 0.13f, 0.030f, C(0.90f, 0.13f, 0.56f), C(0.94f, 0.30f, 0.66f), C(0.96f, 0.86f, 0.40f), t => { t.flowerPetalWidth = 0.12f; t.widthScale = 1.5f; t.flowerAccentColor = C(0.97f, 0.88f, 0.34f); t.flowerAccentChance = 0.2f; }),
        R("Thrift", "clover", 0.19f, 0.014f, C(0.92f, 0.48f, 0.68f), C(0.95f, 0.62f, 0.78f), C(0.96f, 0.80f, 0.88f), t => t.widthScale = 0.8f),
        // mountains
        R("Gentian", "buttercup", 0.13f, 0.021f, C(0.10f, 0.15f, 0.82f), C(0.16f, 0.24f, 0.90f), C(0.80f, 0.84f, 0.95f), t => { t.flowerCupDeg = 48f; t.headSmoothness = 0.3f; }),
        R("MountainAvens", "daisy", 0.11f, 0.021f, C(0.97f, 0.96f, 0.92f), C(0.97f, 0.95f, 0.86f), C(0.94f, 0.78f, 0.20f), t => { t.flowerPetals = 8; t.flowerPetalWidth = 0.32f; t.flowerCupDeg = 18f; }),
        R("Arnica", "daisy", 0.42f, 0.031f, C(0.98f, 0.64f, 0.06f), C(0.98f, 0.72f, 0.10f), C(0.80f, 0.42f, 0.04f), t => t.flowerPetalWidth = 0.18f),
        R("Globeflower", "clover", 0.50f, 0.019f, C(0.97f, 0.86f, 0.14f), C(0.98f, 0.92f, 0.34f), C(0.90f, 0.76f, 0.10f), t => t.flowerBallBulge = 1f),
        // wet
        R("Meadowsweet", "yarrow", 1.0f, 0.034f, C(0.95f, 0.93f, 0.82f), C(0.96f, 0.94f, 0.86f), C(0.90f, 0.86f, 0.62f)),
        R("Loosestrife", "violet cluster", 1.1f, 0.016f, C(0.76f, 0.20f, 0.56f), C(0.84f, 0.34f, 0.66f), C(0.50f, 0.10f, 0.36f), t => t.widthScale = 1.1f),
        // gardens, woods in spring, high meadows
        R("Foxglove", "violet cluster", 1.15f, 0.022f, C(0.74f, 0.30f, 0.62f), C(0.84f, 0.50f, 0.74f), C(0.94f, 0.80f, 0.88f), t => t.widthScale = 1.3f),
        R("Lupin", "violet cluster", 0.85f, 0.019f, C(0.34f, 0.28f, 0.80f), C(0.62f, 0.40f, 0.84f), C(0.90f, 0.86f, 0.94f), t => { t.widthScale = 1.2f; t.flowerAccentColor = C(0.90f, 0.46f, 0.66f); t.flowerAccentChance = 0.35f; }),
        R("ForgetMeNot", "buttercup", 0.21f, 0.010f, C(0.46f, 0.66f, 0.95f), C(0.58f, 0.74f, 0.97f), C(0.95f, 0.84f, 0.30f), t => { t.flowerCupDeg = 6f; t.headSmoothness = 0.2f; t.widthScale = 0.8f; }),
        R("RedCampion", "buttercup", 0.62f, 0.018f, C(0.88f, 0.28f, 0.54f), C(0.92f, 0.42f, 0.64f), C(0.95f, 0.78f, 0.86f), t => { t.flowerCupDeg = 8f; t.headSmoothness = 0.2f; }),
        R("Snowdrop", "buttercup", 0.14f, 0.016f, C(0.96f, 0.97f, 0.95f), C(0.94f, 0.97f, 0.92f), C(0.60f, 0.76f, 0.40f), t => { t.flowerCupDeg = 62f; t.flowerHeadTiltDeg = 60f; t.headSmoothness = 0.25f; }),
        R("Crocus", "buttercup", 0.12f, 0.022f, C(0.52f, 0.30f, 0.82f), C(0.66f, 0.46f, 0.88f), C(0.97f, 0.58f, 0.08f), t => { t.flowerPetals = 6; t.flowerCupDeg = 64f; t.headSmoothness = 0.25f; t.flowerAccentColor = C(0.97f, 0.80f, 0.20f); t.flowerAccentChance = 0.25f; }),
        R("Daffodil", "buttercup", 0.36f, 0.030f, C(0.98f, 0.88f, 0.20f), C(0.98f, 0.92f, 0.42f), C(0.97f, 0.56f, 0.05f), t => { t.flowerPetals = 6; t.flowerCupDeg = 14f; t.flowerCentreSize = 0.42f; t.headSmoothness = 0.3f; }),
        R("Sunflower", "daisy", 1.5f, 0.058f, C(0.98f, 0.72f, 0.05f), C(0.98f, 0.80f, 0.12f), C(0.24f, 0.13f, 0.05f), t => { t.flowerPetalWidth = 0.22f; t.flowerCentreSize = 0.45f; t.widthScale = 1.6f; }),
        R("Aster", "daisy", 0.60f, 0.022f, C(0.58f, 0.46f, 0.88f), C(0.68f, 0.56f, 0.92f), kGold, t => t.flowerPetalWidth = 0.13f),
        R("Coneflower", "daisy", 0.80f, 0.036f, C(0.82f, 0.32f, 0.56f), C(0.88f, 0.46f, 0.66f), C(0.70f, 0.28f, 0.06f), t => { t.flowerPetalWidth = 0.24f; t.flowerCupDeg = -22f; t.flowerCentreSize = 0.4f; }),
        R("Edelweiss", "daisy", 0.12f, 0.024f, C(0.93f, 0.94f, 0.88f), C(0.90f, 0.92f, 0.84f), C(0.86f, 0.80f, 0.46f), t => { t.flowerPetals = 7; t.flowerPetalWidth = 0.28f; t.strawColor = C(0.62f, 0.66f, 0.56f); }),
        R("Fireweed", "violet cluster", 1.25f, 0.018f, C(0.84f, 0.24f, 0.60f), C(0.90f, 0.42f, 0.72f), C(0.56f, 0.12f, 0.40f)),
    };
    public static readonly string[] Names = Array.ConvertAll(kRows, r => r.name);

    // A copy of the flower settings with this one kind in it; the caller destroys it. Null: no such flower, or its head is missing
    public static GrassSettings Settings(GrassSettings flowers, string name)
    {
        int i = Array.IndexOf(Names, name); if (i < 0 || flowers == null || flowers.types == null) return null; int k = Array.FindIndex(flowers.types, t => t != null && t.name == kRows[i].from); if (k < 0) return null;
        var c = UnityEngine.Object.Instantiate(flowers); c.hideFlags = HideFlags.HideAndDontSave; c.name = name; c.types = new[] { c.types[k] }; kRows[i].make(c.types[0]); return c;
    }
}
