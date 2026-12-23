// Under water: what the water between you and a thing does to its light. Used by the fog (GemsUnder.shader) and the surface seen from below (GemsWater.shader).
#ifndef MC_GEMS_UNDER_INCLUDED
#define MC_GEMS_UNDER_INCLUDED

// Daylight, as much of it as gets here. All of the water asks these two, not URP itself.
float _GemsDark;     // 1 = none, as in a cave
Light GemsSun() { Light l = GetMainLight(); l.color *= 1.0 - _GemsDark; return l; }
float3 GemsSkyLight(float3 N) { return SampleSH(N) * (1.0 - _GemsDark); }

float4 _GemsEye;     // the surface over the eye as a plane: xyz its normal, w = dot(normal, p) for p on it
float4 _GemsDim;     // rgb how fast light goes with distance (1/m), w the still level there
float3 _GemsDeep;    // the water's own colour in full light (linear)

float3 GemsSunDown() { return refract(-GemsSun().direction, float3(0, 1, 0), 1.0 / 1.33); }   // the way the sunlight runs under water
// The colour of endless water, looking along dir from height y.
float3 GemsDeepColour(float y, float3 dir)
{
    Light sun = GemsSun();
    float ahead = pow(saturate(dot(dir, -GemsSunDown()) * 0.5 + 0.5), 6.0);
    float3 light = GemsSkyLight(float3(0, 1, 0)) * 0.6 + sun.color * saturate(sun.direction.y) * (0.45 + 0.9 * ahead);
    return _GemsDeep * light * (0.75 + 0.35 * dir.y) * exp(-_GemsDim.rgb * 0.7 * max(_GemsDim.w - y, 0.0));
}
float3 GemsThrough(float metres) { return exp(-_GemsDim.rgb * metres); }

// Lamps: the light that the water along a ray throws back from them. Dimmed on its way from the lamp to the water and from there to the eye.
float3 GemsLamps(float3 from, float3 dir, float path, float jitter, float2 suv)
{
    float3 sum = 0.0;
#if defined(_ADDITIONAL_LIGHTS) || defined(_CLUSTER_LIGHT_LOOP)
    const int steps = 8; float reach = min(path, 14.0); InputData inputData = (InputData)0; inputData.normalizedScreenSpaceUV = suv; uint count = GetAdditionalLightsCount();
    [loop] for (int i = 0; i < steps; i++)
    {
        float s = (i + jitter) / steps, t = reach * s * s, dt = reach / steps * 2.0 * s; float3 x = from + dir * t; inputData.positionWS = x;
        LIGHT_LOOP_BEGIN(count)
            Light l = GetAdditionalLight(lightIndex, x); float near = l.distanceAttenuation, d = rsqrt(max(near, 1e-4));   // it falls off with the square: how far the lamp is. Close by it is kept down, or a lamp at the eye blinds
            sum += l.color * (near / (1.0 + 3.0 * near) * l.shadowAttenuation * dt) * GemsThrough(t + d * 0.7);
        LIGHT_LOOP_END
    }
#endif
    return sum * 0.035 * lerp(_GemsDeep * 3.0, 1.0, 0.15) * min(_GemsDim.g / 0.15, 2.0);   // clear water has little in it that throws light back
}

float _GemsShafts;                 // strength of the sun's shafts
Texture2D _GemsShaftMap;           // how much sun comes in through the surface at each place round the camera (GemsWaterNormals.shader, pass 2)
float4 _GemsShaftRect;             // xy its lowest corner (world x, z), z 1 / its size, w seconds
SamplerState gems_shaft_linear_clamp_sampler;
// The shafts of sunlight along a ray under water. Every point is lit by the piece of surface the sun reaches it through. Seen from there the shafts stand still
// along the light, so they are sharp and break off where something stands in the light. In the water they are parallel; that they fan out from the sun is perspective.
// The big waves lean the surface to and fro, and the shafts swing with it, more the deeper down.
// turn: where the ray meets the surface from below. Past it `mirror` of it goes on, folded down again: the shafts seen in the surface's mirror.
float3 GemsShafts(float3 from, float3 dir, float path, float jitter, float turn = 1e6, float mirror = 0.0)
{
    Light sun = GemsSun(); if (_GemsShafts <= 0.0 || sun.direction.y < 0.05) return 0.0;
    const int steps = 20; float3 down = GemsSunDown(); float reach = min(mirror > 0.0 ? 18.0 : path, 18.0), level = _GemsDim.w; float3 sum = 0.0;
    [loop] for (int i = 0; i < steps; i++)
    {
        float s = (i + jitter) / steps, t = reach * s * (0.35 + 0.65 * s), dt = reach / steps * (0.35 + 1.3 * s); float3 x = from + dir * t; if (t > turn) x.y -= 2.0 * dir.y * (t - turn); float deep = max(level - x.y, 0.0), tm = _GemsShaftRect.w;
        if (t > turn) tm += 1.3;   // the waves shake the mirror picture
        float2 swing = float2(sin(tm * 0.9 + dot(x.xz, float2(0.13, 0.08))), sin(tm * 0.67 + 1.7 + dot(x.xz, float2(-0.07, 0.12)))) * 0.11;
        float lit = _GemsShaftMap.SampleLevel(gems_shaft_linear_clamp_sampler, (x.xz - (down.xz / -down.y + swing) * deep - _GemsShaftRect.xy) * _GemsShaftRect.z, 0).r * MainLightRealtimeShadow(TransformWorldToShadowCoord(x));
        sum += lit * dt * GemsThrough(t + deep * 0.5) * (t > turn ? mirror : 1.0) * smoothstep(1.0, 0.45, s);
    }
    float c = dot(dir, -down), g = 0.72, phase = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * c, 1e-3), 1.5);   // water scatters light mostly onwards: brightest towards the sun
    return sum * (0.05 + 0.105 * min(phase, 9.0)) * _GemsShafts * sun.color * lerp(_GemsDeep * 3.0, 1.0, 0.25);
}

#endif
