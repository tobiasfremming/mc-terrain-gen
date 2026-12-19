#ifndef MC_DENSITY_SULFUR_INCLUDED
#define MC_DENSITY_SULFUR_INCLUDED

// Sulfur leaf: Scripts/Terrain/SulfurField.cs. The whole field lives in
// SulfurCommon.hlsl, shared with the terrain shader.
#include "SulfurCommon.hlsl"

float EvaluateSulfurDensity(float3 worldPos, SulfurParams p, float fw)
{
    return MC_SulDensity(worldPos, p, fw);
}

#endif
