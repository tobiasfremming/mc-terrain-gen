// How wood looks, for every shader that draws some (Item.shader; also meant for the fire's own logs): bark from the shrubs' textures, and burning wood. The trees' Shaders/Wood/WoodBark.hlsl follows the same rule for bark.
// Include after Core.hlsl. No resources of its own except the three bark textures (WOOD_BARK defined before the include), no constants.
//   uv   x metres round, y metres along from the root end, z 1 bark / 0 bare wood, w girth in metres (0: a cut face, no seam)
#ifndef WOOD_LOOK_HLSL
#define WOOD_LOOK_HLSL

float WoodHash(float3 p) { p = frac(p * 0.3183099 + float3(0.71, 0.113, 0.419)); p *= 17.0; return frac(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float WoodNoise(float3 x)
{
    float3 i = floor(x), f = frac(x); f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(WoodHash(i), WoodHash(i + float3(1, 0, 0)), f.x), lerp(WoodHash(i + float3(0, 1, 0)), WoodHash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(WoodHash(i + float3(0, 0, 1)), WoodHash(i + float3(1, 0, 1)), f.x), lerp(WoodHash(i + float3(0, 1, 1)), WoodHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}

#ifdef WOOD_BARK
TEXTURE2D(_BarkAlbedo); SAMPLER(sampler_BarkAlbedo);
TEXTURE2D(_BarkNormal); SAMPLER(sampler_BarkNormal);
TEXTURE2D(_BarkMask);
// Bark over a colour that is its mean: the scan is divided by its own mean, so the mesh's colour stays the colour of the tree. The girth's seam as in Shrub.shader. ws: world position, n: unit normal.
void WoodBark(float4 uv, float tile, float3 mean, float3 ws, inout float3 albedo, inout float3 n, inout float smooth, inout float occlusion)
{
    float2 a = uv.xy / tile, b = a - float2(uv.w / tile, 0.0), gx = ddx(a), gy = ddy(a); float3 px = ddx(ws), py = ddy(ws);
    [branch] if (uv.z > 0.01)
    {
        float band = min(0.25 * uv.w, 0.03), s = uv.w > 1e-4 ? smoothstep(uv.w - band, uv.w, uv.x) : 0.0;
        float3 c = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkAlbedo, sampler_BarkAlbedo, a, gx, gy).rgb, SAMPLE_TEXTURE2D_GRAD(_BarkAlbedo, sampler_BarkAlbedo, b, gx, gy).rgb, s);
        float4 m = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkAlbedo, a, gx, gy), SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkAlbedo, b, gx, gy), s);
        float3 t = lerp(UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BarkNormal, sampler_BarkNormal, a, gx, gy), 1.0), UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BarkNormal, sampler_BarkNormal, b, gx, gy), 1.0), s);
        // tangents from the picture itself: no mesh has to carry them
        float3 q0 = cross(py, n), q1 = cross(n, px), T = q0 * gx.x + q1 * gy.x, B = q0 * gx.y + q1 * gy.y; float d = dot(px, q0), k = max(dot(T, T), dot(B, B)); k = k > 0.0 ? (d < 0.0 ? -rsqrt(k) : rsqrt(k)) : 0.0;
        n = normalize(lerp(n, normalize(T * (k * t.x) + B * (k * t.y) + n * t.z), uv.z)); albedo *= lerp(1.0, c / mean, uv.z); smooth = lerp(smooth, 1.0 - max(0.6, m.r), uv.z); occlusion *= lerp(1.0, m.g, uv.z);
    }
}
#endif

// Char splits into blocks: long cracks along the grain, no two strips equally wide, and shorter ones across, here and there. deep: 1 down in the cracks, 0 on the blocks; block: a number of its own for each.
// p: metres round and along; wave: 0..1, slowly changing, bends the long cracks.
void WoodBlocks(float2 p, float girth, float wave, out float deep, out float block)
{
    float wide = girth > 0.0 ? clamp(0.085 * girth, 0.007, 0.028) : 0.014, n = 0.0; if (girth > 0.0) { n = max(3.0, round(girth / wide)); wide = girth / n; }
    float x = p.x / wide + 1.3 * (wave - 0.5), c = floor(x), f = x - c, k = n > 0.0 ? c - n * floor(c / n) : c, k1 = n > 0.0 ? c + 1.0 - n * floor((c + 1.0) / n) : c + 1.0;
    // the border between strip c and the next stands anywhere in the middle half of its place
    float lo = 0.6 * (WoodHash(float3(k, 3.1, 1.7)) - 0.5), hi = 1.0 + 0.6 * (WoodHash(float3(k1, 3.1, 1.7)) - 0.5); if (f < lo) { hi = lo; c -= 1.0; k = n > 0.0 ? c - n * floor(c / n) : c; lo = -1.0 + 0.6 * (WoodHash(float3(k, 3.1, 1.7)) - 0.5); } else if (f > hi) { lo = hi; c += 1.0; k = k1; k1 = n > 0.0 ? c + 1.0 - n * floor((c + 1.0) / n) : c + 1.0; hi = 2.0 + 0.6 * (WoodHash(float3(k1, 3.1, 1.7)) - 0.5); }
    float across = min(f - lo, hi - f) * wide, tall = wide * lerp(1.3, 3.2, WoodHash(float3(k, 7.7, 2.3))), y = p.y / tall + 7.0 * WoodHash(float3(k, 1.9, 4.1)) + 0.25 * (f - 0.5) * (WoodHash(float3(k, 5.3, 8.8)) - 0.5), r = floor(y), g = y - r;
    float a = 0.7 * (WoodHash(float3(k, r, 6.1)) - 0.5), b = 1.0 + 0.7 * (WoodHash(float3(k, r + 1.0, 6.1)) - 0.5), id = r; if (g < a) { id = r - 1.0; b = a; a = -1.0 + 0.7 * (WoodHash(float3(k, id, 6.1)) - 0.5); } else if (g > b) { id = r + 1.0; a = b; b = 1.0 + id - r + 0.7 * (WoodHash(float3(k, id + 1.0, 6.1)) - 0.5); }
    // some cracks across are hair-thin, some not there
    float below = saturate(1.6 * WoodHash(float3(k, id, 2.9)) - 0.35), above = saturate(1.6 * WoodHash(float3(k, id + 1.0, 2.9)) - 0.35);
    float gap = 0.16 * wide, cut = max(below * (1.0 - smoothstep(0.0, gap, (g - a) * tall)), above * (1.0 - smoothstep(0.0, gap, (b - g) * tall)));
    deep = max(1.0 - smoothstep(0.02 * wide, 0.2 * wide, across), 0.8 * cut); block = WoodHash(float3(k, id, 9.1));
}

struct WoodBurn { float charred; float heat; float burnt; float3 air; float time; float away; float split; };   // 0..1; deg C; share of the wood gone; m/s, world; s; 0 on the side towards the heat .. 1 on the other; 0..1 how deep in a long split

// Burning and burnt wood: black blocks, dull red to orange in the cracks and in patches that breathe with the wind, grey ash on top. at: metres on or in the thing (it moves with it); pixel: metres a pixel covers.
// Returns the light it gives (linear). At the very hottest, 2.0 / 0.55 / 0.07 deep in a crack: well below a flame.
float3 WoodChar(float4 uv, float3 at, float3 ws, float3 n, WoodBurn w, float pixel, inout float3 albedo, inout float smooth)
{
    if (w.charred < 0.004) return 0.0;
    float rough = WoodNoise(at * float3(46, 17, 46) + 7.0), fine = WoodNoise(at * 230.0), some = WoodNoise(at * 62.0 + 11.0), deep, block; float2 p = uv.w > 0.0 ? uv.xy : float2(at.x + 0.37 * at.y, at.z + 0.61 * at.y);
    WoodBlocks(p + float2(0.004, 0.009) * (float2(some, rough) - 0.5) + 0.0016 * (fine - 0.5), uv.w, WoodNoise(at * float3(21, 6, 21) + 13.0), deep, block); float near = saturate(1.5 - pixel * 260.0); deep = lerp(0.35, deep * lerp(0.35, 1.0, smoothstep(0.15, 0.6, some)), near);     // not every crack is as deep
    deep = max(deep, w.split);
    // it begins in the rough places; the wood ahead of it is scorched brown
    float front = w.charred * 1.3 - rough * 0.9, black = smoothstep(0.0, 0.18, front); albedo *= lerp(float3(1, 1, 1), float3(0.42, 0.33, 0.27), smoothstep(-0.35, 0.05, front) * saturate(w.charred * 8.0));
    // heat: where the fire is (w.heat along the wood, w.away round it), with a ragged edge; there deepest in the cracks; fanned where the air meets it
    float speed = length(w.air); float3 way = speed > 0.01 ? w.air / speed : float3(0, 0, 0); float gust = saturate(speed / 7.0), meets = saturate(0.55 - 0.55 * dot(n, way));
    float spot = smoothstep(0.25, 0.80, WoodNoise(at * 19.0 + 3.0)), breath = WoodNoise(ws * 7.0 - way * (w.time * min(speed, 4.0) * 2.2) + float3(0, w.time * 0.35, 0));
    // the core: hot enough for some whole blocks to glow, not only the cracks
    float zone = min(w.heat, 850.0) - 420.0 * w.away + 130.0 * (rough - 0.5) + 60.0 * (some - 0.5), heat = zone - lerp(240.0, 95.0, smoothstep(700.0, 860.0, zone)) * (1.0 - deep) - 150.0 * (1.0 - spot) - 55.0 * block - 40.0 * (1.0 - fine) + (170.0 * gust * meets + 60.0) * (2.0 * breath - 0.7), glow = saturate((heat - 470.0) / 420.0) * black;
    // ash: grey, on what faces up and on sawn ends, more as the wood goes; the wind takes some, the heat shines through
    float ash = black * saturate((w.burnt - 0.25) * 1.6) * smoothstep(-0.1, 0.7, n.y + (uv.w > 0.0 ? 0.0 : 0.45)) * smoothstep(0.34, 0.72, 0.25 * fine + 0.35 * some + 0.4 * WoodNoise(at * 24.0) + 0.22 * w.burnt) * (1.0 - 0.75 * deep) * (1.0 - 0.45 * gust) * (1.0 - 0.8 * glow);
    float3 coal = (0.010 + 0.022 * fine + 0.014 * block) * (1.0 - 0.75 * deep); albedo = lerp(lerp(albedo, coal, black), 0.15 + 0.10 * fine, 0.85 * ash); smooth = lerp(smooth, lerp(0.34, 0.05, max(deep, ash)), black);
    // dull red at the edge, orange in it, yellow only where flames or wind feed it
    return glow * sqrt(glow) * (glow < 0.55 ? lerp(float3(0.55, 0.022, 0.001), float3(1.25, 0.21, 0.012), glow / 0.55) : lerp(float3(1.25, 0.21, 0.012), float3(2.1, 0.72, 0.11), (glow - 0.55) / 0.45));
}
#endif
