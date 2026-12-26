// Bark on broken wood: the mesh says where on the branch a pixel is, the species (WoodMeshes.Dress) gives Shrub.shader's own textures. No tangents: the frame comes from the screen derivatives.
// skin: x metres round, y metres along, z 1 bark / 0 bare wood, w girth in metres.
#ifndef WOOD_BARK_INCLUDED
#define WOOD_BARK_INCLUDED
TEXTURE2D(_BarkAlbedo); SAMPLER(sampler_BarkAlbedo); TEXTURE2D(_BarkNormal); SAMPLER(sampler_BarkNormal); TEXTURE2D(_BarkMask);
float _BarkTile, _WoodBark;

// albedo comes in as the bark's mean colour here (the vertex colour) and goes out with the texture's detail.
void WoodBark(float4 skin, float3 world, inout float3 albedo, inout float3 n, inout float hole, inout float shine)
{
    float tile = max(_BarkTile, 0.01), girth = max(skin.w, 1e-4), band = min(0.25 * girth, 0.03); float2 uv = skin.xy / tile, back = float2(girth / tile, 0.0), dx = ddx(uv), dy = ddy(uv); float3 px = ddx(world), py = ddy(world);
    [branch] if (_WoodBark > 0.5 && skin.z > 0.5)
    {
        float seam = smoothstep(girth - band, girth, skin.x);   // the last of the round fades into where it began
        float3 a = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkAlbedo, sampler_BarkAlbedo, uv, dx, dy).rgb, SAMPLE_TEXTURE2D_GRAD(_BarkAlbedo, sampler_BarkAlbedo, uv - back, dx, dy).rgb, seam), mean = SAMPLE_TEXTURE2D_LOD(_BarkAlbedo, sampler_BarkAlbedo, float2(0.5, 0.5), 12.0).rgb;
        float3 t = normalize(lerp(UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BarkNormal, sampler_BarkNormal, uv, dx, dy)), UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BarkNormal, sampler_BarkNormal, uv - back, dx, dy)), seam));
        float3 m = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkNormal, uv, dx, dy).rgb, SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkNormal, uv - back, dx, dy).rgb, seam);
        albedo *= a / max(mean, 0.01); hole = m.g; shine = 0.35 * (1.0 - m.r);
        // which way u and v grow on the surface
        float3 cy = cross(py, n), cx = cross(n, px); float s = dot(px, cy) < 0.0 ? -1.0 : 1.0; float3 T = (cy * dx.x + cx * dy.x) * s, B = (cy * dx.y + cx * dy.y) * s; float l = max(dot(T, T), dot(B, B));
        if (l > 0.0) { l = rsqrt(l); n = normalize(T * (l * t.x) + B * (l * t.y) + n * t.z); }
    }
}
#endif
