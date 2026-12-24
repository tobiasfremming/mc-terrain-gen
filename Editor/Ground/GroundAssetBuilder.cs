using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Writes the ground types and land types that are missing (Config/Ground, Config/Land) and points the biomes at their land. What is there already is the user's and is left alone.
// What each means: Scripts/Ground/GROUND.md.
public static class GroundAssetBuilder
{
    public const string kGround = "Assets/TerrainGen/Config/Ground", kLand = "Assets/TerrainGen/Config/Land", kConfig = "Assets/TerrainGen/Config/";

    public struct Ground { public string name, show, rocks; public float hard, print, wash, steepest; public Color map; }
    public struct Land { public string name, show, biome, world, steep, middle, flat; public Vector2 steepUp, flatUp; public bool bare, sand; public string[] keys; }

    static Ground G(string name, string show, float hard, string rocks, float steepest, int rgb, float print = -1f, float wash = -1f) =>
        new Ground { name = name, show = show, hard = hard, rocks = rocks, steepest = steepest, print = print, wash = wash, map = new Color((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f) };

    // First guesses, the user tunes the files
    public static readonly Ground[] Grounds =
    {
        G("Sand", "Sand", 0.05f, "WindRounded", 34f, 0xF7D27C), G("Sandstone", "Sandstone", 0.85f, "Slab", 90f, 0xE07A2E, 0f), G("Dolomite", "Dolomite", 0.9f, "Blocky", 90f, 0xF4EBDD, 0f),
        G("Granite", "Granite", 1f, "Granite", 90f, 0x6C55A8), G("DesertRock", "Desert rock", 0.9f, "Varnished", 90f, 0xA01818, 0f), G("Scree", "Scree", 0.6f, "Breakdown", 38f, 0xB8B39A, 0.15f, 0.5f),
        G("Soil", "Soil", 0.3f, "Mossy", 40f, 0x4A3520), G("Turf", "Turf", 0.5f, "Mossy", 50f, 0x4FA83A, 0.15f, 0.5f), G("Ice", "Ice", 1f, "Frost", 90f, 0x6FC8F2),
        G("PebbleRock", "Pebble rock", 0.9f, "Slab", 90f, 0xE0567A, 0f), G("Sulfur", "Sulfur", 0.4f, null, 45f, 0xE9F02A, 0f),
    };

    public static readonly Dictionary<string, SoilTraits> Soils = new Dictionary<string, SoilTraits>
    {
        { "Sand", new SoilTraits(2f, 6f, 0.15f, 0.08f) },
        { "Sandstone", new SoilTraits(0.05f, 0.4f, 0.3f, 0.12f) },
        { "Dolomite", new SoilTraits(0.05f, 0.4f, 0.25f, 0.2f) },
        { "Granite", new SoilTraits(0.04f, 0.35f, 0.3f, 0.12f) },
        { "DesertRock", new SoilTraits(0.08f, 0.5f, 0.2f, 0.1f) },
        { "Scree", new SoilTraits(0.2f, 0.8f, 0.2f, 0.2f) },
        { "Soil", new SoilTraits(0.8f, 2.5f, 0.75f, 0.65f) },
        { "Turf", new SoilTraits(0.5f, 2f, 0.85f, 0.8f) },
        { "Ice", new SoilTraits(0f, 0f, 0f, 0f) },
        { "Sulfur", new SoilTraits(0.3f, 1f, 0.4f, 0.03f) },
        { "PebbleRock", new SoilTraits(0.05f, 0.4f, 0.2f, 0.1f) },
    };

    static readonly Vector2 kAll = new Vector2(-2f, -1f), kTint = new Vector2(0.839f, 0.934f);    // flat ground on every slope; the shader's _SlopeEnd and _SlopeStart (33 and 21 degrees)

    public static readonly Land[] Lands =
    {
        new Land { name = "Dunes", show = "Dunes", biome = "Desert", world = "DesertWorldConfig", steep = "Sand", middle = "Sand", flat = "Sand", steepUp = kTint, flatUp = kAll,
                   keys = new[] { "megaHeight", "megaWavelength", "megaSinuosity", "secondaryHeight", "secondaryWavelength", "windDegrees", "plainAmplitude", "rippleHeight" } },
        new Land { name = "Canyon", show = "Canyon", biome = "Canyon", world = "CanyonWorldConfig", steep = "Sandstone", middle = "Sandstone", flat = "Sand", steepUp = kTint, flatUp = kAll,
                   keys = new[] { "thScale", "peakBase", "peakRange", "peakScale", "disAmp", "spireChance", "spireHeight", "spireRadius" } },
        // PickDolomite works on "steep" from kTint: the wall from 0.75 to 1 of it, the meadow up to 0.25 .. 0.75
        new Land { name = "Dolomites", show = "Dolomites", biome = "Dolomite", world = "DolomitesWorldConfig", steep = "Dolomite", middle = "Scree", flat = "Turf", steepUp = new Vector2(0.847f, 0.871f), flatUp = new Vector2(0.870f, 0.902f),
                   bare = true, keys = new[] { "massifScale", "wallHeight", "screeHeight", "towerAmp", "ridgeAmp", "spireAmp", "valleyAmp", "grassLine" } },
        // _MtnRockSlope 0.80, _MtnRockSlopeWidth 0.14: rock at 0.80 -+ 0.14, ground from + 0.14 to + 0.42
        new Land { name = "Mountains", show = "Mountains", biome = "Mountain", world = "MountainsWorldConfig", steep = "Granite", middle = "Scree", flat = "Turf", steepUp = new Vector2(0.66f, 0.94f), flatUp = new Vector2(0.94f, 1.22f),
                   bare = true, keys = new[] { "baseAmp", "baseScale", "erosion.strength", "erosion.scale", "erosion.gullyWeight", "grassLine", "snowLine" } },
        // _DsrtSandSlope 0.86 -+ _DsrtSandSlopeWidth 0.12
        new Land { name = "DesertMountains", show = "Desert mountains", biome = "DesertMountain", world = "DesertMountainsWorldConfig", steep = "DesertRock", middle = "DesertRock", flat = "Sand", steepUp = new Vector2(0.74f, 0.98f), flatUp = kAll,
                   sand = true, keys = new[] { "baseAmp", "baseScale", "erosion.strength", "erosion.scale", "sandLevel", "sandAmp", "sandBlend" } },
        // drawn as ice on every slope; the snow on it is the weather's
        new Land { name = "Frost", show = "Frost land", biome = "Frost", world = "FrostWorldConfig", steep = "Ice", middle = "Ice", flat = "Ice", steepUp = kTint, flatUp = kAll,
                   keys = new[] { "peakAmp", "peakScale", "plainAmplitude", "crevasseDepth", "crevasseScale", "sastrugiAmp", "polygonScale" } },
        new Land { name = "PebbleCanyon", show = "Pebble canyon", biome = "PebbleCanyon", world = "PebbleCanyonWorldConfig", steep = "PebbleRock", middle = "PebbleRock", flat = "PebbleRock", steepUp = kTint, flatUp = kAll,
                   keys = new[] { "scale", "canyonSpacing", "hillAmp", "pebbleAmp", "tunnelRadius", "pathAmpA" } },
        // its rocks are off for now (regionThreshold 2)
        new Land { name = "Sulfur", show = "Sulfur plain", biome = "Sulfur", world = "SulfurWorldConfig", steep = "Sulfur", middle = "Sulfur", flat = "Sulfur", steepUp = kTint, flatUp = kAll,
                   keys = new[] { "hillAmp", "hillScale", "bumpAmp", "springChance", "geyserChance", "terraceChance", "fumaroleChance" } },
    };

    [MenuItem("Marching Cubes/Build/Ground Assets")]
    static void Menu() => Debug.Log(Build());

    public static GroundType LoadGround(string name) => AssetDatabase.LoadAssetAtPath<GroundType>(kGround + "/" + name + ".asset");
    public static LandType LoadLand(string name) => AssetDatabase.LoadAssetAtPath<LandType>(kLand + "/" + name + ".asset");
    public static string BiomePath(Land l) => kConfig + l.biome + "Biome.asset";

    public static string Build()
    {
        var log = new List<string>(); foreach (var f in new[] { "Ground", "Land" }) if (!AssetDatabase.IsValidFolder(kConfig + f)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", f);
        foreach (var g in Grounds)
        {
            string path = kGround + "/" + g.name + ".asset"; if (System.IO.File.Exists(path)) continue;
            var o = ScriptableObject.CreateInstance<GroundType>(); o.displayName = g.show; o.hardness = g.hard; o.footprint = g.print; o.liveWater = g.wash; o.steepest = g.steepest; o.mapColour = g.map; o.soil = Soils[g.name];
            if (g.rocks != null) { o.rocks = AssetDatabase.LoadAssetAtPath<RockStyle>(kConfig + "Rocks/Styles/" + g.rocks + ".asset"); if (o.rocks == null) log.Add("no rock style " + g.rocks + " for " + g.name); }
            AssetDatabase.CreateAsset(o, path); log.Add("made " + path);
        }
        foreach (var l in Lands)
        {
            string path = kLand + "/" + l.name + ".asset"; var o = LoadLand(l.name);
            if (o == null && !System.IO.File.Exists(path))
            {
                o = ScriptableObject.CreateInstance<LandType>(); o.displayName = l.show; o.world = AssetDatabase.LoadAssetAtPath<WorldConfig>(kConfig + "Test/" + l.world + ".asset"); o.steep = LoadGround(l.steep); o.middle = LoadGround(l.middle); o.flat = LoadGround(l.flat);
                o.steepUp = l.steepUp; o.flatUp = l.flatUp; o.bareAboveGrassLine = l.bare; o.flatBelowSandLine = l.sand; o.keySettings = l.keys; if (l.name == "Dolomites") o.bareShares = new Vector3(0.5f, 0.5f, 0f);
                AssetDatabase.CreateAsset(o, path); log.Add("made " + path);
            }
            var b = AssetDatabase.LoadAssetAtPath<Biome>(BiomePath(l)); if (b == null) { log.Add("no biome " + BiomePath(l)); continue; }
            if (b.land == null && o != null) { b.land = o; EditorUtility.SetDirty(b); AssetDatabase.SaveAssetIfDirty(b); log.Add(l.biome + "Biome points at " + l.name); }
        }
        return log.Count == 0 ? "Ground assets: all there" : "Ground assets:\n  " + string.Join("\n  ", log);
    }
}
