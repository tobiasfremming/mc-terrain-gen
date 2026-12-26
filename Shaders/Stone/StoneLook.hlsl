// What a stone looks like at a place of it: old skin outside, the inside where it is broken, a rind of the old skin along the edge of a break. StoneWork, RockKind.
#ifndef STONE_LOOK_INCLUDED
#define STONE_LOOK_INCLUDED

float StoneHash(float3 p) { p = frac(p * 0.1031); p += dot(p, p.yzx + 33.33); return frac((p.x + p.y) * p.z); }
float StoneNoise(float3 x)
{
    float3 i = floor(x), f = x - i; f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(StoneHash(i), StoneHash(i + float3(1, 0, 0)), f.x), lerp(StoneHash(i + float3(0, 1, 0)), StoneHash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(StoneHash(i + float3(0, 0, 1)), StoneHash(i + float3(1, 0, 1)), f.x), lerp(StoneHash(i + float3(0, 1, 1)), StoneHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
// at: xyz place in the stone (m), w how deep under the old skin (m); fresh 0..1 a broken face; pixel: m of stone under one pixel
// grain: 1 / grain size, how much it shows, 1 / layer thickness, m the skin goes in
float3 StoneAlbedo(float4 at, float fresh, float pixel, float3 skinA, float3 skinB, float3 insideA, float3 insideB, float4 grain, out float inside)
{
    float3 p = at.xyz; float depth = at.w + (StoneNoise(p * 220.0) - 0.5) * grain.w * 0.9; inside = fresh * smoothstep(0.55 * grain.w, 1.1 * grain.w, depth);
    float big = StoneNoise(p * 38.0 + 3.0), mid = StoneNoise(p * 140.0 + 9.0), spots = smoothstep(0.45, 0.75, 0.6 * big + 0.4 * mid);
    float3 c = lerp(lerp(skinA, skinB, spots), lerp(insideA, insideB, smoothstep(0.5, 0.8, 0.75 * big + 0.25 * mid)), inside);
    float sharp = saturate(1.5 - 2.0 * pixel * grain.x);        // grains smaller than a pixel would flicker
    if (grain.x > 0.0 && sharp > 0.0) { float dark = smoothstep(0.58, 0.66, StoneNoise(p * grain.x)), pale = smoothstep(0.62, 0.70, StoneNoise(p * grain.x * 0.47 + 17.0)); c *= 1.0 + sharp * grain.y * (1.1 * pale - 0.8 * dark) * (0.55 + 0.45 * inside); }
    if (grain.z > 0.0) c *= 1.0 + 0.7 * saturate(1.5 - 2.0 * pixel * grain.z) * (StoneNoise(float3(3.0, (p.y + 0.004 * (big - 0.5)) * grain.z, 7.0)) - 0.5);
    return c;
}
#endif
