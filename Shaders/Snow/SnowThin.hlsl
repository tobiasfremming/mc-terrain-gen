// Where a little snow lies and where the ground shows, one pattern for the ground's own snow (SnowTerrain.shader) and the soft surface over it (SnowSurface.hlsl): the surface is there only
// where the ground is as good as white. So it ends in holes in its own grain, over ground that is just as white there, never in the line where the two cut each other.
// The formula is that of SkySnowSolid (Sky/SkyWet.hlsl, compiled with every rock): change both. Include after SkyWet.hlsl.
#ifndef MC_SNOW_THIN_INCLUDED
#define MC_SNOW_THIN_INCLUDED

// cm: how much lies there, g: SkySnowGrain(..).x. Its share of white
float SnowCovers(float cm, float g) { float x = max(cm, 0.0) / max(_SnowLook.w, 0.1); return max(smoothstep(0.0, 0.55, 1.3 * x - g + 0.12) * saturate(7.0 * x), 0.42 * saturate(3.0 * x) * smoothstep(0.62, 0.30, g)); }
// The grain it thins out in: x as SkySnowGrain, y how much of it is too small to be seen. Sand has a finer one: single grains between the blades, no patches
float2 SnowGrainOf(float3 p, float away, float sand)
{
    float2 g = float2(SkySnowGrain(p, away).x, 0.0);
    [branch] if (sand > 0.0 && away < 40.0)
    {
        // a texel is 9 mm. Smaller than a pixel it would shimmer: there it goes over into its mean
        float pixel = max(away, 1.0) * (_SnowFar.y > 0.0 ? _SnowFar.y : 0.0016) / 0.0094, flat = max(abs(_WorldSpaceCameraPos.y - p.y) / max(away, 0.1), 0.03), lost = smoothstep(0.7, 2.6, log2(max(pixel / flat, 1.0)));
        float fine = saturate(0.5 + 1.5 * (SkySnowGrainAt(p.xz * (5.0 / 24.0) + 0.37 * p.y, (int)clamp(log2(max(pixel, 1.0)), 0.0, 5.0)).y - 0.5)), much = 0.75 * sand * saturate(2.0 - 0.05 * away);
        g = float2(lerp(g.x, lerp(fine, 0.5, lost), much), much * lost);
    }
    return g;
}
// What all the grains together cover: the same steps, as much wider as the grain is lost
float SnowCovers(float cm, float2 g)
{
    float x = max(cm, 0.0) / max(_SnowLook.w, 0.1), w = 0.22 * g.y;
    return max(smoothstep(-w, 0.55 + w, 1.3 * x - g.x + 0.12) * saturate(7.0 * x), 0.42 * saturate(3.0 * x) * smoothstep(0.62 + w, 0.30 - w, g.x));
}
float SnowMelts(float3 n, float sand) { return (1.0 - sand) * _SnowLook.z * _SnowLook.w * 0.8 * saturate(dot(n, _SnowSun.xyz) - 0.25); }

// SkySnowSolid for a depth that is known already
void SnowOnGround(inout SkyWet w, float3 p, float3 n, float cm)
{
    float s = SkySandShare(p), melts = SnowMelts(n, s), most = 1.25 * _SnowLook.w; w.sand = s;
    [branch] if (n.y > 0.93 && cm - melts > most) { w.snow = 1.0; w.lit = 1.0; w.layer = min(0.01 * (cm - melts - most), _SnowFar.x) * smoothstep(0.93, 0.97, n.y); }
    else [branch] if (cm > 0.01)
    {
        float hold; float2 g = SnowGrainOf(p, distance(_WorldSpaceCameraPos, p), s); hold = SkySlides(n.y + 0.42 * (0.5 - g.x), s) * SkySandLee(n, s); cm = cm * hold - melts;
        w.snow = SnowCovers(cm, g) * smoothstep(0.0, 0.55, hold); w.soak = max(w.soak, (1.0 - s) * _SnowLook.z * saturate(3.0 * max(cm, 0.0) / max(_SnowLook.w, 0.1)) * (1.0 - w.snow)); w.lit = 1.0;
    }
}
#endif
