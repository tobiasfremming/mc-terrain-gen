using UnityEngine;

// The four rock size classes of the rocks design. SizeRange is the rock's DIAMETER in metres. The rock mesh
// has radius 1 about its centre, so the scale applied to it is half the size: use ScaleRange for
// PlantSpecies.scaleRange (scale == radius in metres).
public enum RockSizeClass { Pebble, Stone, Boulder, Block }

public static class RockSizeClassInfo
{
    public static Vector2 SizeRange(RockSizeClass c)
    {
        switch (c)
        {
            case RockSizeClass.Pebble:  return new Vector2(0.05f, 0.25f);
            case RockSizeClass.Stone:   return new Vector2(0.25f, 0.6f);
            case RockSizeClass.Boulder: return new Vector2(0.6f, 4f);
            default:                    return new Vector2(4f, 12f);
        }
    }

    // The scale (== radius in metres) range of a class: SizeRange is a diameter, the unit mesh has radius 1.
    public static Vector2 ScaleRange(RockSizeClass c) => 0.5f * SizeRange(c);

    public static float DrawDistance(RockSizeClass c)
    {
        switch (c)
        {
            case RockSizeClass.Pebble:  return 22f;
            case RockSizeClass.Stone:   return 45f;
            case RockSizeClass.Boulder: return 250f;
            default:                    return 600f;
        }
    }
    // Pebbles and stones fade out over the last FadeBand of their draw distance (a dithered clip in Rock.shader,
    // driven by Rock.mat's _RockFadeEnd, which PlantScatter sets per draw from the prototype set's FadeEnd);
    // boulders and blocks are seen from so far that they just cull.
    public const float FadeBand = 0.15f;
    public static bool HasFade(RockSizeClass c) => c < RockSizeClass.Boulder;

    // The class's mean diameter in metres.
    public static float MeanDiameter(RockSizeClass c) { Vector2 r = SizeRange(c); return 0.5f * (r.x + r.y); }

    // Distances at which a rock of the class's mean diameter drops below LodSwitch1 / LodSwitch2 of the screen
    // height (a 60 degree vertical field of view: screen fraction = diameter / (2 d tan 30)).
    public const float LodSwitch1 = 0.06f, LodSwitch2 = 0.02f;
    public static void LodDistances(RockSizeClass c, out float lod1, out float lod2)
    {
        float k = MeanDiameter(c) / (2f * Mathf.Tan(30f * Mathf.Deg2Rad));
        lod1 = k / LodSwitch1;
        lod2 = k / LodSwitch2;
    }
}
