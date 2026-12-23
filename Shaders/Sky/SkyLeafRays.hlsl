// Beams between leaves in the composite (SkyLeafRays.compute). After the ground fog.
#ifndef MC_SKY_LEAF_RAYS_INCLUDED
#define MC_SKY_LEAF_RAYS_INCLUDED

SamplerState skyleaf_linear_clamp_sampler;
Texture2D<float4> _SkyLeafTex;       // rg light of the haze up to a near and a far depth, ba those depths, m along the camera's axis
Texture2D<float2> _SkyLeafLost;      // what the shade takes from the ground fog's sunlight, near and far
Texture2D<float> _SkyLeafAny;        // one pixel, 0 = nothing here throws a shadow with air under it: the other two hold nothing then
float4 _SkyLeafOn;                   // x 1 = on, y 1 = in ground fog, zw size of the textures
float4 _SkyLeafSun;                  // light of the haze, scene brightness
float4 _SkyLeafFogSun;               // the ground fog's sunlight (SkyFog._FogSun)

// Four rays of the coarse picture, each at this pixel's own depth.
float3 SkyLeafRays(float2 uv, float metres)
{
    [branch] if (_SkyLeafAny[uint2(0, 0)] <= 0.0) return 0.0;
    float2 p = uv * _SkyLeafOn.zw - 0.5, f = frac(p), at = floor(p), g = (at + 1.0) / _SkyLeafOn.zw; float z = min(metres, 1000.0);
    float4 y = _SkyLeafTex.GatherGreen(skyleaf_linear_clamp_sampler, g).wzxy;           // (0, 0) (1, 0) (0, 1) (1, 1)
    [branch] if (_SkyLeafOn.y < 0.5 && !any(y > 0.0)) return 0.0;                        // open land, or no light
    float4 x = _SkyLeafTex.GatherRed(skyleaf_linear_clamp_sampler, g).wzxy, near = _SkyLeafTex.GatherBlue(skyleaf_linear_clamp_sampler, g).wzxy, far = _SkyLeafTex.GatherAlpha(skyleaf_linear_clamp_sampler, g).wzxy;
    float4 off = max(0.0, max(near - z, z - far)) / (far + 0.1), w = (float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y) + 0.001) / (1.0 + 400.0 * off * off);
    float4 t = saturate((z - near) / max(0.01, far - near)); w /= dot(w, 1.0);
    float2 sum = float2(dot(w, lerp(x, y, t)), 0.0);
    [branch] if (_SkyLeafOn.y > 0.5)
    {
        sum.y = dot(w, lerp(_SkyLeafLost.GatherRed(skyleaf_linear_clamp_sampler, g).wzxy, _SkyLeafLost.GatherGreen(skyleaf_linear_clamp_sampler, g).wzxy, t));
    }
    return _SkyLeafSun.rgb * sum.x - _SkyLeafFogSun.rgb * sum.y;
}
#endif
