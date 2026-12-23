using System;
using UnityEngine;

// How much of the ground at a point is steep, middle and flat ground; together 1
public struct GroundShares { public float steep, middle, flat; }

// A kind of land made by a generator: dunes, a canyon, mountains. It says which ground lies where on it. The generator, the look and the plants are in the Biome of its world, and
// that biome points back here. The slopes are the terrain shader's own (SandTerrain.mat), so that what you step in is what you see; the shader also wanders its borders with noise.
[CreateAssetMenu(menuName = "Marching Cubes/Land Type", fileName = "Land")]
public class LandType : ScriptableObject
{
    public string displayName;
    [Tooltip("The world of nothing but this land, for the labs.")]
    public WorldConfig world;

    [Header("Which ground lies where")]
    public GroundType steep;
    public GroundType middle, flat;
    [Tooltip("How level the ground is (1 flat, 0.87 at 30 degrees, 0 a wall): steep ground up to x, none left from y. As in the terrain shader.")]
    public Vector2 steepUp = new Vector2(0.839f, 0.934f);
    [Tooltip("The same: flat ground begins at x, all of it from y (over 1: even level ground is partly middle ground). Middle ground is what neither takes.")]
    public Vector2 flatUp = new Vector2(-2f, -1f);
    [Tooltip("What flat ground turns into above the generator's grass line: shares of steep, middle and flat ground, together 1.")]
    public Vector3 bareShares = new Vector3(0.35f, 0.65f, 0f);
    [Tooltip("No meadow above the generator's grass line.")]
    public bool bareAboveGrassLine;
    [Tooltip("Up to the generator's sand line everything is flat ground, whatever its slope.")]
    public bool flatBelowSandLine;

    [Header("Lab")]
    [Tooltip("The generator's settings the land view has sliders for.")]
    public string[] keySettings = new string[0];

    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

    public Biome Biome { get { var f = world != null ? world.defaultDensity as BiomeDensityField : null; return f != null && f.biomes != null && f.biomes.Length > 0 ? f.biomes[0] : null; } }
    public DensityField Generator { get { var b = Biome; return b != null ? b.terrain : null; } }

    // upness: the normal's part along "up", 1 flat .. 0 a wall .. -1 a roof. The formulas of PickCanyon, PickDolomite, PickMountain and PickDesertMountain, without their noise
    public GroundShares Shares(float upness, float height)
    {
        float s = 1f - Smooth(steepUp.x, steepUp.y, upness), m = (1f - s) * (1f - Smooth(flatUp.x, flatUp.y, upness));
        var ero = bareAboveGrassLine || flatBelowSandLine ? Generator as ErodedHeightField : null;
        if (flatBelowSandLine && ero != null && ero.sandEnabled) { float line = ero.sandLevel + ero.sandAmp; float over = Smooth(line, line + Mathf.Max(1f, ero.sandBlend), height); s *= over; m *= over; }
        float f = Mathf.Max(1f - s - m, 0f); if (!bareAboveGrassLine || ero == null) return new GroundShares { steep = s, middle = m, flat = f };
        float grass = ero.baseHeight + ero.grassLine, bare = f * Smooth(grass, grass + Mathf.Max(1f, ero.grassLineBlend), height), all = Mathf.Max(bareShares.x + bareShares.y + bareShares.z, 1e-4f);
        return new GroundShares { steep = s + bare * bareShares.x / all, middle = m + bare * bareShares.y / all, flat = f - bare + bare * bareShares.z / all };
    }

    public bool Whole => steep != null && middle != null && flat != null;

    public GroundType Main(float upness, float height)
    {
        var s = Shares(upness, height); return s.steep >= s.middle && s.steep >= s.flat ? steep : s.middle >= s.flat ? middle : flat;
    }

    // A number of the grounds, mixed as they lie. False when a ground is missing: then the biome's own hardness counts
    public bool Blend(float upness, float height, Func<GroundType, float> value, out float result)
    {
        result = 0f; if (!Whole) return false; var s = Shares(upness, height); result = s.steep * value(steep) + s.middle * value(middle) + s.flat * value(flat); return true;
    }
}
