// Wind input for the grass (and later trees). PLACEHOLDER (grass-ghost Task 3): Task 4 rewrites this file with the
// real wind field (a camera-centred texture, _WindTex, sampled in world space, with gusts and a previous-frame copy).
//
//   float4 WindSample(float3 worldPos)      xyz wind in world space (horizontal), w gust 0..1
//   float4 WindSamplePrev(float3 worldPos)  the same at last frame's time (the MotionVectors pass)
//
// The placeholder is the old uniform wind: _WindDir.xyz (unit) x _WindDir.w (strength, in blade heights of tip push),
// no gusts. GrassSystem binds a 1x1 placeholder _WindTex already so Task 4 only swaps the texture.
// TODO(world-domain): the global wind comes from the World Domain once it is integrated.
#ifndef MC_WIND_COMMON_INCLUDED
#define MC_WIND_COMMON_INCLUDED

float4 _WindDir;      // xyz world direction (unit), w strength (dimensionless lean)

float4 WindSample(float3 worldPos)
{
    return float4(_WindDir.xyz * _WindDir.w, 0.0);
}

float4 WindSamplePrev(float3 worldPos)
{
    return float4(_WindDir.xyz * _WindDir.w, 0.0);
}

#endif
