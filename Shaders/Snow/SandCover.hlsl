// Ripples in the sand a storm has laid, for the ground only (SnowSurface.shader, SnowTerrain.shader). After Sky/SkyWet.hlsl. No sampler.
#ifndef MC_SAND_COVER_INCLUDED
#define MC_SAND_COVER_INCLUDED

float4 _SandRipples;    // xy the way of the wind that laid them, z how strong, 0: none

// About 10 cm apart, steeper on the side away from the wind; they wander, fork and fade in patches. much: 0..1 how much of it is loose sand
float3 SandRipples(float3 n, float3 p, float away, float much)
{
    much *= _SandRipples.z * smoothstep(30.0, 9.0, away) * smoothstep(0.80, 0.95, n.y);
    [branch] if (much > 0.01)
    {
        float2 g = SkySnowGrainAt(p.xz / 24.0, 0), h = SkySnowGrainAt(p.xz * (3.0 / 24.0) + 0.43, 0);
        float across = dot(p.xz, _SandRipples.xy) + 0.55 * (g.x - 0.5) + 0.07 * (h.x - 0.5), a = across * 62.8;
        float slope = cos(a) + 0.35 * cos(2.0 * a + 0.9);      // of a wave that leans with the wind
        n.xz -= _SandRipples.xy * (0.17 * much * lerp(0.35, 1.0, smoothstep(0.35, 0.6, h.x)) * slope); n = normalize(n);
    }
    return n;
}
#endif
