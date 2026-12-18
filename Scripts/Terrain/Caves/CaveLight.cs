using System;
using UnityEngine;

// Caves Task 7A: sky visibility V in [0, 1] (1: open sky, 0: deep in a cave),
// stored by the mesher as darkness 1 - V in vertex colour G, so a mesh without
// it (G = 0) renders lit. The terrain, rock and plant shaders scale
// the sun, the ambient and the fog colour by it (Shaders/CaveLight.hlsl).
//
// No search: the density sample the mesher already takes for the baked AO
// (the probe 2.5 steps off the surface) leaves two side values here, and V is
// a function of them:
//   depth    - the UNCARVED density at the probe over the roof scale (density
//              per metre): metres of rock the cave cut through; <= 0 in open air
//   twilight - near openings: 1 inside a cliff mouth's first metres, fading
//              to 0 over its first 35 m of arc; 1 inside a skylight shaft,
//              fading over 20 m from it
//   V = max(1 - smoothstep(1, 6, depth), twilight)
// Mirrored by DensityCaves.hlsl (g_MCCaveDepth, g_MCCaveTwilight,
// MC_CaveSkyVisibility), set inside EvaluateWorldDensity.
public static class CaveLight
{
    public const float DepthLo = 1f, DepthHi = 6f;            // metres of rock overhead
    public const float MouthLo = 4f, MouthHi = 35f;           // arc into a mouth
    public const float SkyHi = 20f;                           // distance from a skylight's air
    public const float MouthNear = 2f;                        // a mouth counts within this distance of its air

    [ThreadStatic] static float t_depth, t_twilight;

    // Before the sample whose side values are wanted: open sky.
    public static void Begin() { t_depth = -1e4f; t_twilight = 0f; }

    internal static void SetBase(float dBase, float roofScale) => t_depth = dBase / Mathf.Max(roofScale, 1e-6f);
    internal static void SetTwilight(float twilight) => t_twilight = twilight;

    // V of the last sample since Begin.
    public static float Visibility() => Visibility(t_depth, t_twilight);

    public static float Visibility(float depth, float twilight)
        => Mathf.Max(1f - TerrainNoise.Smoothstep(DepthLo, DepthHi, depth), twilight);
}
