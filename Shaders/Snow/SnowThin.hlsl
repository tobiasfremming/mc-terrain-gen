// Where a little snow lies and where the ground shows, one pattern for the ground's own snow (SnowTerrain.shader) and the soft surface over it (SnowSurface.hlsl): the surface is there only
// where the ground is as good as white. So it ends in holes in its own grain, over ground that is just as white there, never in the line where the two cut each other.
// The formula is that of SkySnowSolid (Sky/SkyWet.hlsl, compiled with every rock): change both. Include after SkyWet.hlsl.
#ifndef MC_SNOW_THIN_INCLUDED
#define MC_SNOW_THIN_INCLUDED

// cm: how much lies there, g: SkySnowGrain(..).x. Its share of white
float SnowCovers(float cm, float g) { float x = max(cm, 0.0) / max(_SnowLook.w, 0.1); return max(smoothstep(0.0, 0.55, 1.3 * x - g + 0.12) * saturate(7.0 * x), 0.42 * saturate(3.0 * x) * smoothstep(0.62, 0.30, g)); }
float SnowMelts(float3 n) { return _SnowLook.z * _SnowLook.w * 0.8 * saturate(dot(n, _SnowSun.xyz) - 0.25); }

// SkySnowSolid for a depth that is known already
void SnowOnGround(inout SkyWet w, float3 p, float3 n, float cm)
{
    float melts = SnowMelts(n), most = 1.25 * _SnowLook.w;
    [branch] if (n.y > 0.93 && cm - melts > most) { w.snow = 1.0; w.lit = 1.0; w.layer = min(0.01 * (cm - melts - most), _SnowFar.x) * smoothstep(0.93, 0.97, n.y); }
    else [branch] if (cm > 0.01)
    {
        float g = SkySnowGrain(p, distance(_WorldSpaceCameraPos, p)).x, hold = smoothstep(0.26, 0.74, n.y + 0.42 * (0.5 - g)); cm = cm * hold - melts;
        w.snow = SnowCovers(cm, g) * smoothstep(0.0, 0.55, hold); w.soak = max(w.soak, _SnowLook.z * saturate(3.0 * max(cm, 0.0) / max(_SnowLook.w, 0.1)) * (1.0 - w.snow)); w.lit = 1.0;
    }
}
#endif
