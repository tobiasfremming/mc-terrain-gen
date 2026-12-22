// The layered wind's grid (Scripts/WindSystem/WindSystem.cs, 128^2 over 4 km round the viewer), two moments blended:
//   _WindBasePrev / _WindBaseNext              rg horizontal wind 2 m up (m/s, world x / z), b up, a turbulence 0..1
//   _WindBaseOriginPrev / _WindBaseOriginNext  xy world x/z of the min corner, z texel (m), w extent (m)
//   _WindBaseParams                            x 1 = in use (0: no WindSystem), y strengthScale, z blend, w noise floor (m/s)
// Set by WindField.cs. WIND_BASE_SAMPLER: a linear clamp sampler of the including file.
#ifndef MC_WIND_BASE_INCLUDED
#define MC_WIND_BASE_INCLUDED

Texture2D<float4> _WindBasePrev;
Texture2D<float4> _WindBaseNext;
float4 _WindBaseOriginPrev;
float4 _WindBaseOriginNext;
float4 _WindBaseParams;

// rg in m/s x strengthScale, clamped to the grid.
float4 WindBaseSample(float2 xz)
{
    float4 a = _WindBasePrev.SampleLevel(WIND_BASE_SAMPLER, (xz - _WindBaseOriginPrev.xy) / max(_WindBaseOriginPrev.w, 1e-3), 0.0);
    float4 b = _WindBaseNext.SampleLevel(WIND_BASE_SAMPLER, (xz - _WindBaseOriginNext.xy) / max(_WindBaseOriginNext.w, 1e-3), 0.0);
    float4 w = lerp(a, b, _WindBaseParams.z);
    w.xyz *= _WindBaseParams.y;
    return w;
}

#endif
