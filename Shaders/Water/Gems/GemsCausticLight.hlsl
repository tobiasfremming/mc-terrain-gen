// The sunlight that comes through the water, as the ground gets it (GemsGround.shader) and as the surface mirrors that ground from below (GemsWater.shader). After GemsWaves.hlsl and GemsStill.hlsl.
#ifndef MC_GEMS_CAUSTIC_LIGHT_INCLUDED
#define MC_GEMS_CAUSTIC_LIGHT_INCLUDED
TEXTURE2D_ARRAY(_GemsCaustics); SAMPLER(sampler_GemsCaustics);   // sunlight in colour, at three depths of water
float _GemsCausticTint;      // 1 = the colours as traced, more = stronger
float4 _GemsCausticLook;     // x 1 / metres per repeat, y strength, z share of the second sample, w seconds

// lod: which size of the map, below 0 = the pixel's own.
// Slices: 0.5, 1.5 and 4 m deep. The light between them is blended.
float3 GemsAtDepth(float2 uv, float depth, float lod)
{
    float k = depth < 1.5 ? 0.0 : 1.0;
    float3 a, b;
    if (lod < 0.0) { a = SAMPLE_TEXTURE2D_ARRAY(_GemsCaustics, sampler_GemsCaustics, uv, k).rgb; b = SAMPLE_TEXTURE2D_ARRAY(_GemsCaustics, sampler_GemsCaustics, uv, k + 1.0).rgb; }
    else { a = SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv, k, lod).rgb; b = SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv, k + 1.0, lod).rgb; }
    if (depth < 0.5) return lerp(1.0, a, saturate((depth - 0.15) / 0.35));
    return lerp(a, b, saturate(depth < 1.5 ? depth - 0.5 : (depth - 1.5) / 2.5));
}

// How much sunlight of each colour the water over p sends here: 1 = as much as without water.
float3 GemsCausticLight(float3 p, float3 N, float3 sunDir, float lod)
{
    float2 levels = GemsLevels(p.xz);
    float level = dot(p.xz - _GemsLip.xy, _GemsLip.zw) > 0.0 && levels.y > levels.x && levels.y > p.y - 0.5 && levels.y < p.y + 6.0 ? levels.y : levels.x, high; float2 run; bool above = GemsUnderAbove(p, high, run); if (above) level = high; float depth = level - p.y;
    float3 light = 1.0;
    [branch] if (depth > 0.0 && _GemsCausticLook.y > 0.0)
    {
        float open = GemsOpen(level);
        float3 down = refract(-sunDir, float3(0, 1, 0), 1.0 / 1.33);
        float2 q = p.xz - down.xz / -down.y * depth;   // back along the bent sunray to where it went in
        float3 c = 0.0;
        [branch] if (open > 0.001)
        {
            float2 s = q + 0.35 * depth * (float2(GemsNoise(q * 0.21), GemsNoise(q * 0.21 + 40.0)) - 0.5);   // the big waves lean the light to and fro
            float2 uv = s * _GemsCausticLook.x; const float2 cs = float2(0.92050485, 0.39073113);   // as the water's own two samples
            c = GemsAtDepth(uv, depth, lod) * lerp(1.0, GemsAtDepth(float2(dot(uv, cs), dot(uv, float2(-cs.y, cs.x))) / 2.7 + 0.37, depth / 2.7, lod), _GemsCausticLook.z) * open;
        }
        [branch] if (open < 0.999)
        {
            // Inland the ripples are the same at a third of the size, so their light at this depth is the map's at three times the depth.
            float2 a, b; float mixing; GemsCarry(q, above ? run : GemsFlow(q).xy, _GemsCausticLook.w, a, b, mixing);
            c += lerp(GemsAtDepth(a * 3.0 * _GemsCausticLook.x, depth * 3.0, lod), GemsAtDepth(b * 3.0 * _GemsCausticLook.x, depth * 3.0, lod), mixing) * (1.0 - open);
        }
        // rings on the water: a crest gathers the light below it, a hollow spreads it
        const float d = 0.10; float2 s0 = float2(d, 0.0);
        float curve = (GemsStirred(q + s0).x + GemsStirred(q - s0).x + GemsStirred(q + s0.yx).x + GemsStirred(q - s0.yx).x - 4.0 * GemsStirred(q).x) / (d * d);
        c *= clamp(1.0 / max(1.0 + 0.25 * min(depth, 1.5) * curve, 0.25), 0.3, 3.5);
        c = min(c, 5.0); c = max(lerp(dot(c, float3(0.3, 0.5, 0.2)), c, _GemsCausticTint), 0.0);   // the parting of the colours, made plainer
        light = lerp(1.0, c, _GemsCausticLook.y * exp(-0.13 * depth) * smoothstep(0.35, 0.7, N.y));   // not down a cliff
    }
    return light;
}
#endif
