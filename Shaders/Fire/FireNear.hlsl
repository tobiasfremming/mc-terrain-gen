// Instead of URP's Lighting.hlsl in the forward pass of whatever lies in or close to a fire: lamps get a size. A flame is a light as large as itself; its lamp is a point,
// and by 1/r^2 a point a few decimetres off lights its own wood ten times too strongly (burnt logs looked like fresh ones). With this it is 1/(r^2 + FIRE_NEAR):
// the same some metres off, soft within the flame. The rest is as in Lighting.hlsl, for every point and spot light.
#ifndef MC_FIRE_NEAR_INCLUDED
#define MC_FIRE_NEAR_INCLUDED
#ifndef FIRE_NEAR
#define FIRE_NEAR 1.2      // m^2
#endif
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Debug/Debugging3D.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"
Light FireNearSoft(Light l) { l.distanceAttenuation /= 1.0 + FIRE_NEAR * l.distanceAttenuation; return l; }
Light FireNearLight(uint i, float3 ws) { return FireNearSoft(GetAdditionalLight(i, ws)); }
Light FireNearLight(uint i, float3 ws, half4 mask) { return FireNearSoft(GetAdditionalLight(i, ws, mask)); }
Light FireNearLight(uint i, InputData d, half4 mask, AmbientOcclusionFactor ao) { return FireNearSoft(GetAdditionalLight(i, d, mask, ao)); }
#define GetAdditionalLight FireNearLight
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#endif
