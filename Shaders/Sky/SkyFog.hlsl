// Ground fog between the camera and things (Scripts/Sky/SkyFog.cs, SKY.md): SkyFog.compute works it out for the whole view once a camera, a lookup says what of
// it lies in front of a point. For a transparent shader, on its final colour, after SkyApplyAir if it has that (needs URP's Core.hlsl before it):
//     #include "Assets/TerrainGen/Shaders/Sky/SkyFog.hlsl"
//     col.rgb = SkyApplyFog(col.rgb, positionWS);          // alpha blended: the alpha stays as it is
//     col.rgb *= SkyFogTransmittance(positionWS);          // additive
// Without fog it is one test.
#ifndef MC_SKY_FOG_INCLUDED
#define MC_SKY_FOG_INCLUDED

Texture3D<float4> _SkyFogVolume;     // rgb light of the fog from the camera to the end of the slice (scene brightness), a what is left of the light from behind
float4 _SkyFogOn;                    // x 1 = there is fog, y 1 / how far the volume reaches (m along the camera's axis), z its slices, w 1 / z
SamplerState skyfog_linear_clamp_sampler;

// uv: 0..1 of the camera's picture; metres: along the camera's axis. Slices end at (k / n)^3.
float4 SkyFogAt(float2 uv, float metres)
{
    float s = pow(saturate(metres * _SkyFogOn.y), 1.0 / 3.0) * _SkyFogOn.z;
    float4 fog = _SkyFogVolume.SampleLevel(skyfog_linear_clamp_sampler, float3(uv, (s - 0.5) * _SkyFogOn.w), 0.0);
    return lerp(float4(0.0, 0.0, 0.0, 1.0), fog, saturate(s));     // before the end of the first slice
}
#ifdef UNITY_SHADER_VARIABLES_FUNCTIONS_INCLUDED
float4 SkyFogBefore(float3 positionWS) { return SkyFogAt(ComputeNormalizedDeviceCoordinates(positionWS, UNITY_MATRIX_VP), -mul(UNITY_MATRIX_V, float4(positionWS, 1.0)).z); }
float3 SkyApplyFog(float3 colour, float3 positionWS)
{
    [branch] if (_SkyFogOn.x > 0.5) { float4 fog = SkyFogBefore(positionWS); colour = colour * fog.a + fog.rgb; }
    return colour;
}
float SkyFogTransmittance(float3 positionWS)
{
    float T = 1.0;
    [branch] if (_SkyFogOn.x > 0.5) T = SkyFogBefore(positionWS).a;
    return T;
}
#endif
#endif
