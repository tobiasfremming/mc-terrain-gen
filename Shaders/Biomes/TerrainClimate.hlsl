#ifndef MC_TERRAIN_CLIMATE_INCLUDED
#define MC_TERRAIN_CLIMATE_INCLUDED

#include "BiomeSelectGlobals.hlsl"
#include "TerrainLayers.hlsl" // _BiomeShadeClimate

// Terrain material climate (terrain material stack plan, Task 5): temperature
// and humidity per pixel. Material code consumes these, never biome identity,
// for snow, moss and dust. MC_ClimateAt is the ONE GPU place the future world
// climate map plugs into (its CPU twin: Scripts/Terrain/TerrainClimate.cs).

float4 _TerrainClimate;      // x sea-level local height, y lapse rate (C/m), z latitude range (C), w snow softness (C)
float4 _TerrainClimateAxis;  // xyz planet spin axis, w 0 = biome-weighted climate (1 reserved for the climate map)
float4 _TerrainMossColor;    // linear (TerrainClimateSettings.mossColor)
#define MC_DUST_COLOR half3(0.32h, 0.22h, 0.13h) // linear crease dust, times the Soil layer's tint

struct MC_Climate
{
    float temperature; // C
    float humidity;    // 0..1
};

// bw: the pixel's biome weights (MC_BiomeShadeWeights), count biomes.
MC_Climate MC_ClimateAt(float3 positionWS, float3 up, float localHeight, float bw[MC_MAX_BIOMES], int count)
{
    MC_Climate c;
    // w == 1 (future): sample _ClimateMap here instead. Not implemented.
    float t = 0.0, h = 0.0;
    [loop] for (int b = 0; b < count; b++)
    {
        t += bw[b] * _BiomeShadeClimate[b].x;
        h += bw[b] * _BiomeShadeClimate[b].y;
    }
    t -= _TerrainClimate.y * (localHeight - _TerrainClimate.x);
    if (_BiomeSelFlags.x > 0.5) // planets: colder toward the poles
        t -= _TerrainClimate.z * abs(dot(up, normalize(_TerrainClimateAxis.xyz + float3(0, 1e-6, 0))));
    c.temperature = t;
    c.humidity = saturate(h);
    return c;
}

// Snow cover 0..1 from temperature: full below -softness/2, none above +softness/2.
half MC_SnowFromTemperature(float t)
{
    float s = max(_TerrainClimate.w, 0.01);
    return (half)smoothstep(0.5 * s, -0.5 * s, t);
}

// ---- exposure covers (Task 9). u = upness, ridge from vertex colour R. ----

// Snow: freezing and flat enough; scoured from crests where marginal,
// filling creases where it is deep cold.
half MC_SnowCover(MC_Climate c, half u, half ridge, float softness)
{
    half crease = saturate(-ridge), crest = saturate(ridge);
    half cold = (half)saturate(-c.temperature / 10.0);
    float s = max(softness, 0.01);
    return (half)smoothstep(s, -s, c.temperature) * (half)smoothstep(0.55, 0.8, u)
         * saturate(1.0h - 0.6h * crest * (1.0h - cold) + 0.4h * crease * cold);
}

// Moss: humid, mild, shaded (poleward-facing, occluded), not on crests or
// flat tops; plus wet gully bottoms.
half MC_MossCover(MC_Climate c, half u, half ridge, half ao, float3 n, float3 poleward)
{
    half crease = saturate(-ridge), crest = saturate(ridge);
    half h = (half)c.humidity;
    half m = (half)smoothstep(0.35, 0.8, h) * (half)smoothstep(0.0, 4.0, c.temperature) * (1.0h - (half)smoothstep(22.0, 30.0, c.temperature))
           * (1.0h - crest) * lerp(0.6h, 1.0h, 1.0h - ao) * (half)saturate(0.5 + 0.5 * dot(n, poleward))
           * (1.0h - (half)smoothstep(0.85, 0.95, u));
    return saturate(m + 0.5h * crease * (half)smoothstep(0.4, 0.9, h));
}

// Dust: dry climates collect it in creases.
half MC_DustCover(MC_Climate c, half ridge)
{
    return (1.0h - (half)smoothstep(0.15, 0.5, c.humidity)) * saturate(-ridge);
}

// The direction toward the colder pole along the ground: planets from the
// spin axis, flat worlds +Z.
float3 MC_Poleward(float3 up)
{
    if (_BiomeSelFlags.x > 0.5)
    {
        float3 a = _TerrainClimateAxis.xyz;
        float3 t = a - dot(a, up) * up;
        return dot(t, t) > 1e-8 ? normalize(t) : float3(0, 0, 1);
    }
    return float3(0, 0, 1);
}

// Moss and dust applied to a style's colour (snow goes through the layers).
half3 MC_ApplyMossDust(half3 col, MC_Climate c, half u, half ridge, half ao, float3 n, float3 up, int soilLayer, bool moss, bool dust)
{
    if (moss) col = lerp(col, (half3)_TerrainMossColor.rgb, 0.8h * MC_MossCover(c, u, ridge, ao, n, MC_Poleward(up)));
    if (dust) col = lerp(col, MC_DUST_COLOR * (half3)_TerrainLayerTint[soilLayer].rgb, 0.6h * MC_DustCover(c, ridge));
    return col;
}

#endif
