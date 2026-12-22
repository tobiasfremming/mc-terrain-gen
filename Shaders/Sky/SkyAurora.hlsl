// The aurora for whoever draws the sky or the ground (made by Scripts/Sky/SkyAurora.cs). Black while there is none, so never test for it.
#ifndef MC_SKY_AURORA_INCLUDED
#define MC_SKY_AURORA_INCLUDED
#include "SkyShared.hlsl"

Texture2D<float4> _SkyAuroraTex;   // per camera, half resolution: radiance before exposure, the air in front of it included
float4 _SkyAuroraGlow;             // rgb its light on the ground: radiance of a white surface, before exposure

// Behind the clouds, on sky pixels only. uv: normalized screen position.
float3 SkyAurora(float2 uv) { return _SkyAuroraTex.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).rgb; }

// The prototype's aurGround: green light on the land, from the horizon down. d: view ray, y up.
float3 SkyAuroraGround(float3 d, float3 albedo) { return _SkyAuroraGlow.rgb * albedo * (1.0 - smoothstep(-0.025, 0.13, d.y)); }
#endif
