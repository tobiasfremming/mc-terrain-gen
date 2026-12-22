// Rain on any lit surface, without a keyword or a sampler (Scripts/Sky/SkyWeather.cs sets the globals once a frame). Needs URP's Core.hlsl, own names only.
//     #include "Assets/TerrainGen/Shaders/Sky/SkyWet.hlsl"
//     SkyWet rain = SkyWetness(positionWS, normalWS);        // the smooth normal; with a third argument where the shader knows how open the sky is (caves)
//     SkyWetPuddles(rain, positionWS, normalWS);             // ground only
//     SkyWetAlbedo(rain, 0.8, albedo);                       // before the light: how porous it is (soil 1, stone 0.7, skin 0.3, leaf 0.25)
//     SkyWetFilm(rain, color, ...);                          // after the light, before the fog: water over it, which mirrors the sky
// Dry (or no sky): _SkyWet.x and _SkyWetArea.w are 0 and nothing changes.
// Near the camera it is as wet as the rain there made it; from some km on as the weather has it at the place: a valley without rain stays dry.
// The sky in the film is the ambient probe, not the reflection cubemap: that one has no clouds, so rain would mirror a blue sky, and SandTerrain has no
// sampler left for it.
// Every terrain and rock variant compiles this file: a change here costs minutes.
#ifndef MC_SKY_WET_INCLUDED
#define MC_SKY_WET_INCLUDED

float4 _SkyWet;      // x wetness, 0 dry .. 1 soaked; y darkening, z gloss, w puddles
float4 _SkyWetAt;    // x world y where it freezes, y how open the sky is over the camera (0 in a cave), z x of _SkyWet for ground that is soaked, w how far that roof reaches (m)
float4 _SkyWetArea;  // of _SkyWetMap: texel = world xz * z + xy, w 0..1 how much it counts (0: the camera's wetness everywhere)
Texture2D<float4> _SkyWetMap;   // w wetness of the ground 0..1

struct SkyWet
{
    float soak;      // water in the pores: comes first, goes last
    float film;      // water on the surface
    float puddle;    // standing water
};

float SkyWetNoise(float3 p)
{
    float3 i = floor(p), f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    float4 x = frac(float4(i.x, i.x + 1.0, i.x, i.x + 1.0) * 0.1031), y = frac(float4(i.y, i.y, i.y + 1.0, i.y + 1.0) * 0.1030);
    float2 z = frac(float2(i.z, i.z + 1.0) * 0.0973);
    float4 a = x * (y + 33.33) + y * (z.x + 33.33) + z.x * (x + 33.33), b = x * (y + 33.33) + y * (z.y + 33.33) + z.y * (x + 33.33);
    float4 h = lerp(frac((x + y + 2.0 * a) * (z.x + a)), frac((x + y + 2.0 * b) * (z.y + b)), f.z);
    h.xy = lerp(h.xz, h.yw, f.x);
    return lerp(h.x, h.y, f.y);
}

float SkyWetHow(float3 positionWS)
{
    float wet = _SkyWet.x;
    [branch] if (_SkyWetArea.w > 0.0)
    {
        float far = smoothstep(1000.0, 5000.0, distance(_WorldSpaceCameraPos.xz, positionWS.xz)) * _SkyWetArea.w;
        [branch] if (far > 0.0)
        {
            // four loads and no sampler, as in SkyShadow.hlsl; the map has 64 x 64
            float2 q = clamp(positionWS.xz * _SkyWetArea.z + _SkyWetArea.xy, 0.0, 62.999), f = frac(q);
            int3 i = int3((int2)q, 0);
            wet = lerp(wet, _SkyWetAt.z * lerp(lerp(_SkyWetMap.Load(i).w, _SkyWetMap.Load(i, int2(1, 0)).w, f.x),
                                               lerp(_SkyWetMap.Load(i, int2(0, 1)).w, _SkyWetMap.Load(i, int2(1, 1)).w, f.x), f.y), far);
        }
    }
    return wet;
}
// For shaders that do not know what is over a place: the camera's roof, as far as it reaches.
float SkyWetOpen(float3 positionWS)
{
    return lerp(_SkyWetAt.y, 1.0, smoothstep(_SkyWetAt.w, 1.4 * _SkyWetAt.w + 1.0, distance(_WorldSpaceCameraPos.xz, positionWS.xz)));
}

// The even wetness of thin and small things (blades, leaves, hair): no patches.
SkyWet SkyWetEven(float3 positionWS, float3 normalWS, float open)
{
    SkyWet w = (SkyWet)0;
    [branch] if (_SkyWet.x + _SkyWetArea.w > 0.0)
    {
        float side = smoothstep(-0.7, 0.6, normalWS.y);     // sides about half, undersides dry
        float x = SkyWetHow(positionWS) * open * side * saturate((_SkyWetAt.x - positionWS.y) * 0.01);
        w.soak = saturate(1.4 * x);
        w.film = x * x;
    }
    return w;
}
SkyWet SkyWetEven(float3 positionWS, float3 normalWS) { return SkyWetEven(positionWS, normalWS, SkyWetOpen(positionWS)); }

// open: 0 under rock .. 1 under the sky
SkyWet SkyWetness(float3 positionWS, float3 normalWS, float open)
{
    SkyWet w = SkyWetEven(positionWS, normalWS, open);
    [branch] if (w.soak > 0.0)
    {
        // patches on flat ground, runs down a wall: water never lies evenly, and an even film looks like plastic
        // far off, where they are smaller than a pixel, their mean
        float n = lerp(SkyWetNoise(positionWS * float3(1.7, 0.22, 1.7)), 0.5, saturate(0.008 * distance(_WorldSpaceCameraPos, positionWS) - 0.2));
        w.soak *= 0.7 + 0.3 * n;
        w.film *= 0.35 + 0.65 * smoothstep(0.15, 0.75, n);
    }
    return w;
}
SkyWet SkyWetness(float3 positionWS, float3 normalWS) { return SkyWetness(positionWS, normalWS, SkyWetOpen(positionWS)); }

// Shallow standing water on flat ground, more of it the longer it rains.
void SkyWetPuddles(inout SkyWet w, float3 positionWS, float3 normalWS)
{
    float flat01 = smoothstep(0.965, 0.995, normalWS.y) * _SkyWet.w * saturate(2.5 * w.soak - 1.25) * saturate(1.4 - 0.016 * distance(_WorldSpaceCameraPos, positionWS));
    [branch] if (flat01 > 0.0)
    {
        float2 p = positionWS.xz;
        float n = 0.72 * SkyWetNoise(float3(p.x * 0.31, 7.0, p.y * 0.31)) + 0.28 * SkyWetNoise(float3(p.x * 1.3, 3.0, p.y * 1.3));
        float edge = 0.78 - 0.30 * flat01;
        w.puddle = smoothstep(edge, edge + 0.07, n) * saturate(4.0 * flat01);
    }
}

// What is left of the light a wet surface gives back.
float SkyWetDarken(SkyWet w, float porous) { return 1.0 - saturate(0.6 * _SkyWet.y * max(w.soak * porous, 0.8 * w.puddle)); }

void SkyWetAlbedo(SkyWet w, float porous, inout half3 albedo)
{
    [branch] if (w.soak + w.puddle > 0.0)
    {
        float k = max(w.soak * porous, 0.8 * w.puddle) * _SkyWet.y, grey = dot(albedo, half3(0.2126h, 0.7152h, 0.0722h));
        albedo = (half3)(max(lerp(grey.xxx, (float3)albedo, 1.0 + 0.3 * k), 0.0) * SkyWetDarken(w, porous));    // darker, and its colour stronger
    }
}

// The sky's light from a direction: the ambient probe with the blur of its first band taken back.
float3 SkyWetSky(float3 r)
{
    float4 a = float4(r, 1.0), b = r.xyzz * r.yzzx;
    float c = r.x * r.x - r.y * r.y;
    float3 s = float3(dot(unity_SHAr, a) + 0.5 * dot(unity_SHAr.xyz, r) + dot(unity_SHBr, b), dot(unity_SHAg, a) + 0.5 * dot(unity_SHAg.xyz, r) + dot(unity_SHBg, b),
                      dot(unity_SHAb, a) + 0.5 * dot(unity_SHAb.xyz, r) + dot(unity_SHBb, b)) + unity_SHC.rgb * c;
    return max(s, 0.0);
}

// The film over the lit colour. bumpWS: the normal with detail, normalWS: the smooth one (water levels the detail out). light: the way to the main light, sun:
// its colour here, shadows in it (0 where the shader has a wet highlight of its own). occlusion: of the sky. variance: MC_NormalVariance(bumpWS), or 0.
void SkyWetFilm(SkyWet w, inout half3 color, float3 positionWS, float3 bumpWS, float3 normalWS, float3 light, float3 sun, float occlusion, float variance)
{
    float share = saturate(max(w.film, w.puddle) * _SkyWet.z);
    [branch] if (share > 0.0)
    {
        float3 v = _WorldSpaceCameraPos - positionWS;
        float away = length(v), far = 1.0 - exp(-0.006 * away);
        v /= max(away, 1e-4);
        float3 n = normalize(lerp(lerp(bumpWS, normalWS, 0.35), float3(0.0, 1.0, 0.0), w.puddle));
        float nv = saturate(dot(n, v)), g = 1.0 - nv, g2 = g * g;
        float3 r = reflect(-v, n);
        // a rough film mirrors less at a grazing angle, and far off, where every stone and blade that stands up turns a dry side or another way, next to nothing:
        // a wet plain is dark to the horizon and no lake
        float mirror = 0.022 + g2 * g2 * g * lerp(lerp(0.60, 0.045, far), 0.90, w.puddle);
        float3 sky = SkyWetSky(r) * (occlusion * saturate(1.0 + 1.6 * r.y));     // below the horizon stands dark land
        color = (half3)lerp((float3)color, sky, mirror * share);

        float3 h = normalize(light + v + 1e-5);
        float nh = saturate(dot(n, h)), lh = saturate(dot(light, h)), f = 1.0 - lh, f2 = f * f;
        float a2 = saturate(lerp(0.04, 0.001, w.puddle) + min(2.0 * variance, 0.18) + 0.22 * far);
        float d = nh * nh * (a2 - 1.0) + 1.00001;
        float glint = a2 / (d * d * max(0.1, lh * lh) * (sqrt(a2) * 4.0 + 2.0)) * (0.02 + 0.98 * f2 * f2 * f) * saturate(dot(n, light));
        color += (half3)(sun * (min(glint, 1.6) * share));
    }
}
#endif
