// Rain and snow on any lit surface, without a keyword or a sampler (Scripts/Sky/SkyWeather.cs and Scripts/Snow/SnowSystem.cs set the globals once a frame).
// Needs URP's Core.hlsl, own names only.
//     #include "Assets/TerrainGen/Shaders/Sky/SkyWet.hlsl"
//     SkyWet rain = SkyWetness(positionWS, normalWS);        // the smooth normal; with a third argument where the shader knows how open the sky is (caves)
//     SkyWetPuddles(rain, positionWS, normalWS);             // ground only
//     SkyWetAlbedo(rain, 0.8, albedo);                       // before the light: how porous it is (soil 1, stone 0.7, skin 0.3, leaf 0.25)
//     SkyWetFilm(rain, color, ...);                          // after the light, before the fog: water over it, which mirrors the sky
// Dry (or no sky): _SkyWet.x and _SkyWetArea.w are 0 and nothing changes. The same with _SnowHere.w and snow.
// Snow comes with the same calls: SkyWetAlbedo whitens, SkyWetFilm lights it as snow. Thin things (SkyWetEven) keep their own light. A shader that hands
// SkyWetFilm no sun calls SkySnowLight with it first. For what carries none (warm bodies, water): rain.snow = 0. Scripts/Snow/SNOW.md.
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

#include "SnowDepth.hlsl"       // how much lies where
Texture2D<float2> _SnowGrain;   // the pattern it falls and melts in, 512 x 512 over 24 m, repeats: x for ground, y for leaves
Texture2D<float2> _SnowDrifts;  // slopes of drifts, 256 x 256, repeats
Texture2D<float4> _SnowMeadow;  // of a meadow under 0.0126 i i cm of snow (CSMeadow of SnowField.compute), 64 x 1: x how much of the blades a level look meets, y how white they are, z their tips
float4 _SnowMeadowAt;           // where the ground stands in for the blades: x from (m), y to, w 0: no grass known
// Sand a storm has laid (Scripts/Snow/SandCover.cs) is the same layer with another top: _SnowHere.x is snow and sand together.
float4 _SandOn;      // x how much of the top is sand at the camera, 0..1; y how that is far off: 0 none, 1 by place, in _SnowMap right of the weather's (columns 64 to 127), -1 as at the camera; z how much darker it is when wet; w 0 = no sand far and wide
float4 _SandTint;    // rgb its albedo
#ifdef SKY_SNOW_NO_MIPS
#define SKY_SNOW_MIP 0.0
#define SKY_DRIFT_MIP 0.0
#else
#define SKY_SNOW_MIP 9.0
#define SKY_DRIFT_MIP 8.0
#endif

struct SkyWet
{
    float soak;      // water in the pores: comes first, goes last
    float film;      // water on the surface
    float puddle;    // standing water
    float snow;      // how much of it snow covers
    float lit;       // 1: SkyWetFilm gives the snow its light, 0: the shader's own light on the whitened albedo
    float layer;     // m: it lies as a closed layer with drifts and trails in it
    float sand;      // how much of that snow is sand
    float3 still;    // where it glitters, for what sways: xz its root, y m along it, so that the crystals sway with it. 0: the position itself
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

// ---- snow: how much lies where ------------------------------------------------------------------------------------------

float SkySnowDepth(float3 positionWS) { return SkySnowDepth(positionWS, _WorldSpaceCameraPos.xz); }

// Four loads instead of noise, which cost ten times as much; a coarser mip further off, so it does not flicker. fine: the same again eight times smaller, near.
float2 SkySnowGrainAt(float2 q, int mip)
{
    int size = 512 >> mip, last = size - 1;
    q = frac(q) * size; float2 f = frac(q); f = f * f * (3.0 - 2.0 * f);
    int2 a = (int2)q, b = (a + 1) & last;
    return lerp(lerp(_SnowGrain.Load(int3(a, mip)), _SnowGrain.Load(int3(b.x, a.y, mip)), f.x), lerp(_SnowGrain.Load(int3(a.x, b.y, mip)), _SnowGrain.Load(int3(b, mip)), f.x), f.y);
}
float2 SkySnowGrain(float3 p, float away)
{
    float2 q = (p.xz + 0.37 * p.y) / 24.0;
    float2 g = SkySnowGrainAt(q, (int)clamp(log2(max(away, 1.0) * (0.0016 / 0.047)), 0.0, SKY_SNOW_MIP));
    // far off its repeats would show as a grid: another one across it
    [branch] if (away > 25.0) g = lerp(g, SkySnowGrainAt(mul(float2x2(0.788, 0.616, -0.616, 0.788), q) * 0.23, (int)clamp(log2(away * (0.0016 * 0.23 / 0.047)), 0.0, SKY_SNOW_MIP)).x, 0.55 * smoothstep(25.0, 110.0, away));
    [branch] if (away < 14.0) g += (SkySnowGrainAt(q * 8.0 + 0.31, 0) - 0.5) * (0.30 * saturate(1.4 - 0.1 * away));
    return g;
}

// How much of the top is sand at a place, 0..1. It comes over the snow in patches and as a powder, first where the wind lays most.
float SkySandShare(float3 p)
{
    float s = 0.0;
    [branch] if (_SandOn.w > 0.0)
    {
        s = _SandOn.x; float far = _SandOn.y < 0.0 ? 0.0 : smoothstep(500.0, 3000.0, distance(_WorldSpaceCameraPos.xz, p.xz)), there = 0.0;
        [branch] if (far > 0.0)
        {
            [branch] if (_SandOn.y > 0.0 && _SnowArea.w > 0.0)
            {
                float2 q = clamp(p.xz * _SnowArea.z + _SnowArea.xy, 0.0, 62.999), f = frac(q); int3 i = int3((int2)q + int2(64, 0), 0);
                there = lerp(lerp(_SnowMap.Load(i).x, _SnowMap.Load(i, int2(1, 0)).x, f.x), lerp(_SnowMap.Load(i, int2(0, 1)).x, _SnowMap.Load(i, int2(1, 1)).x, f.x), f.y);
            }
            s = lerp(s, there, far);
        }
        [branch] if (s > 0.001 && s < 0.999)
        {
            float g = saturate(1.7 * SkySnowGrain(p, distance(_WorldSpaceCameraPos, p)).x - 0.35);
            s = pow(s, 1.0 / clamp(SnowLand(p.xz), 0.4, 2.5)); s = lerp(smoothstep(0.0, 0.4, 1.4 * s - g), s, 0.35);
        }
    }
    return s;
}
float SkySlides(float up, float sand) { return smoothstep(lerp(0.26, 0.52, sand), lerp(0.74, 0.86, sand), up); }     // how much stays on a side: sand slides off earlier. SnowThin.hlsl uses it too

// Sand lies on the side away from the wind that brought it, and is blown off the other
float4 _SandWind;    // xy the way it blew, z 1: known
float SkySandLee(float3 n, float sand) { return 1.0 + sand * _SandWind.z * clamp(2.4 * dot(n.xz, _SandWind.xy), -1.0, 1.0); }

// Soil, stone, bark: patches first, in the grain of the ground; then closed. Little on steep sides, none on walls.
void SkySnowSolid(inout SkyWet w, float3 p, float3 n, float open)
{
    [branch] if (_SnowHere.w > 0.0 && n.y > 0.1)
    {
        float d = SkySnowDepth(p) * open;
        float s = SkySandShare(p), melts = (1.0 - s) * _SnowLook.z * _SnowLook.w * 0.8 * saturate(dot(n, _SnowSun.xyz) - 0.25); w.sand = s;
        [branch] if (n.y > 0.93 && d - melts > 1.25 * _SnowLook.w)      // closed: whatever the pattern holds here, it comes to this; its loads are most of the cost
        {
            w.snow = 1.0; w.lit = 1.0;
            w.layer = min(0.01 * (d - melts - 1.25 * _SnowLook.w), _SnowFar.x) * smoothstep(0.93, 0.97, n.y);
        }
        else [branch] if (d > 0.01)
        {
            float g = SkySnowGrain(p, distance(_WorldSpaceCameraPos, p)).x;
            float hold = SkySlides(n.y + 0.42 * (0.5 - g), s) * SkySandLee(n, s);
            d = d * hold - melts;
            float x = max(d, 0.0) / max(_SnowLook.w, 0.1);
            // patches that close, a powder between them, and never a line where the side gets too steep
            w.snow = max(smoothstep(0.0, 0.55, 1.3 * x - g + 0.12) * saturate(7.0 * x), 0.42 * saturate(3.0 * x) * smoothstep(0.62, 0.30, g)) * smoothstep(0.0, 0.55, hold);
            // it leaves wet ground behind, and wets the edge of what is left
            w.soak = max(w.soak, (1.0 - s) * _SnowLook.z * saturate(3.0 * x) * (1.0 - w.snow));
            w.lit = 1.0;
        }
    }
}
// Blades, leaves, cards: on what faces up, a little uneven from one to the next.
void SkySnowThin(inout SkyWet w, float3 p, float3 n, float open)
{
    [branch] if (_SnowHere.w > 0.0 && n.y > 0.05)
    {
        float d = SkySnowDepth(p) * open;
        [branch] if (d > 0.01)
        {
            float g = SkySnowGrain(p, distance(_WorldSpaceCameraPos, p)).y;
            w.snow = saturate(SkySnowThinShare(d, g) * smoothstep(0.05, 0.60, n.y + 0.25 * (g - 0.5)));
            [branch] if (_SandOn.w > 0.0) { w.sand = SkySandShare(p); w.snow *= 1.0 - 0.55 * w.sand; }      // it runs off a leaf, snow clings to it
        }
    }
}

// Meadow beyond its last blades. In a little snow they still stand out of it, so the land must not be white before they are buried. grass: how much of it grows
// here, 0..1. The albedo under the snow has to be the grass's (GrassLabGround: GrassFarColor; the terrain's own meadow). Ground only, after SkyWetness.
void SkySnowMeadow(inout SkyWet w, float3 p, float3 n, float grass)
{
    [branch] if (_SnowHere.w > 0.0 && _SnowMeadowAt.w > 0.0 && grass > 0.0)
    {
        float3 v = _WorldSpaceCameraPos - p; float away = length(v);
        grass *= smoothstep(_SnowMeadowAt.x, _SnowMeadowAt.y, away) * (1.0 - SnowFieldNear(p.xz));
        float cm = SkySnowDepth(p);
        [branch] if (grass > 0.0 && cm > 0.01)
        {
            float x = min(sqrt(cm / 0.0126), 62.999); int i = (int)x;
            float3 m = lerp(_SnowMeadow.Load(int3(i, 0, 0)).xyz, _SnowMeadow.Load(int3(i + 1, 0, 0)).xyz, x - i);
            [branch] if (m.x > 0.0)
            {
                // from the side one sees grass, from above the snow between it
                float up = max(dot(n, v) / away, 0.01);
                float mip = clamp(log2(max(away, 1.0) * (0.0016 / 0.047) / sqrt(up)), 0.0, SKY_SNOW_MIP);
                float2 g = SkySnowGrainAt(p.xz / 24.0, (int)mip);
                float seen = grass * (1.0 - exp(-m.x * (0.35 + 1.5 * sqrt(1.0 - min(up * up, 1.0)) / up) * (0.4 + 1.2 * g.x)));
                float white = lerp(m.z, m.y, sqrt(saturate(v.y / away)));      // blades stand upright on a slope too
                // the speckle of tufts and gaps; the pattern's mips take it back as it grows too small to see. And where somebody went: green, and in deep snow white
                white += min(white, 1.0 - white) * (3.6 * (g.y - 0.5) + 1.4 * (g.x - 0.5)) * (1.0 - 0.35 * frac(mip)) * saturate(6.0 * m.x);
                white += SnowTrailOnce(p.xz, _WorldSpaceCameraPos.xz) * lerp(-0.75, 0.40, saturate(0.125 * cm - 0.25)) * white;
                w.snow = lerp(w.snow, saturate(white) * (1.0 - 0.55 * w.sand), seen); w.layer *= 1.0 - seen; w.lit *= 1.0 - seen;     // it is in the albedo: lit as well it would count twice
            }
        }
    }
}

// ---- the calls ------------------------------------------------------------------------------------------------------------

// The even wetness of thin and small things (blades, leaves, hair): no patches.
SkyWet SkyWetOnly(float3 positionWS, float3 normalWS, float open)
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
SkyWet SkyWetEven(float3 positionWS, float3 normalWS, float open)
{
    SkyWet w = SkyWetOnly(positionWS, normalWS, open);
    SkySnowThin(w, positionWS, normalWS, open);
    w.film *= 1.0 - w.snow;
    return w;
}
SkyWet SkyWetEven(float3 positionWS, float3 normalWS) { return SkyWetEven(positionWS, normalWS, SkyWetOpen(positionWS)); }

// open: 0 under rock .. 1 under the sky
SkyWet SkyWetness(float3 positionWS, float3 normalWS, float open)
{
    SkyWet w = SkyWetOnly(positionWS, normalWS, open);
    [branch] if (w.soak > 0.0)
    {
        // patches on flat ground, runs down a wall: water never lies evenly, and an even film looks like plastic
        // far off, where they are smaller than a pixel, their mean
        float n = lerp(SkyWetNoise(positionWS * float3(1.7, 0.22, 1.7)), 0.5, saturate(0.008 * distance(_WorldSpaceCameraPos, positionWS) - 0.2));
        w.soak *= 0.7 + 0.3 * n;
        w.film *= 0.35 + 0.65 * smoothstep(0.15, 0.75, n);
    }
    SkySnowSolid(w, positionWS, normalWS, open);
    w.film *= 1.0 - w.snow;
    return w;
}
SkyWet SkyWetness(float3 positionWS, float3 normalWS) { return SkyWetness(positionWS, normalWS, SkyWetOpen(positionWS)); }

// Shallow standing water on flat ground, more of it the longer it rains.
void SkyWetPuddles(inout SkyWet w, float3 positionWS, float3 normalWS)
{
    float flat01 = smoothstep(0.965, 0.995, normalWS.y) * _SkyWet.w * saturate(2.5 * w.soak - 1.25) * saturate(1.4 - 0.016 * distance(_WorldSpaceCameraPos, positionWS)) * (1.0 - w.snow);
    [branch] if (flat01 > 0.0)
    {
        float2 p = positionWS.xz;
        float n = 0.72 * SkyWetNoise(float3(p.x * 0.31, 7.0, p.y * 0.31)) + 0.28 * SkyWetNoise(float3(p.x * 1.3, 3.0, p.y * 1.3));
        float edge = 0.78 - 0.30 * flat01;
        w.puddle = smoothstep(edge, edge + 0.07, n) * saturate(4.0 * flat01);
    }
}

static const float3 kSkySnow = float3(0.76, 0.79, 0.83);     // fresh snow gives back 0.9; a little less keeps its shapes under the film curve

float3 SkySandTint() { return _SandTint.rgb * (1.0 - _SandOn.z * saturate(1.4 * _SkyWet.x)); }
float3 SkyCover(float sand) { return lerp(kSkySnow, SkySandTint(), sand); }      // the albedo of what lies there

// What is left of the light a wet surface gives back.
float SkyWetDarken(SkyWet w, float porous) { return 1.0 - saturate(0.6 * _SkyWet.y * max(w.soak * porous, 0.8 * w.puddle)); }

void SkyWetAlbedo(SkyWet w, float porous, inout half3 albedo)
{
    [branch] if (w.soak + w.puddle > 0.0)
    {
        float k = max(w.soak * porous, 0.8 * w.puddle) * _SkyWet.y, grey = dot(albedo, half3(0.2126h, 0.7152h, 0.0722h));
        albedo = (half3)(max(lerp(grey.xxx, (float3)albedo, 1.0 + 0.3 * k), 0.0) * SkyWetDarken(w, porous));    // darker, and its colour stronger
    }
    [branch] if (w.snow > 0.0) albedo = lerp(albedo, (half3)SkyCover(w.sand), (half)(w.snow * saturate(20.0 * porous)));    // porous 0: what glows, metal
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

// ---- snow: its light ------------------------------------------------------------------------------------------------------

// Glitter: flat crystals that mirror the sun, each for a narrow angle, so it stands still while eye and sun do and lives as one walks. They lie in cells of the
// ground, at any place in them; a dot is a pixel or so, a few are bigger. Cells grow with the distance: two layers a step apart, turned against each other, of which
// one is always gone when its cells change. Only a few cells in a hundred hold one that shines, and they lie in clusters, so no row is ever seen.
// All that decides it comes from Snow.asset, so none of it needs a compile.
float4 _SnowGlint;    // x how many, y how big (1: a pixel or so), z how wide round the way of the sun, w m up to which there are single ones
float4 _SnowGlintB;   // x how coloured 0..1, y how bright the small ones between are 0..1, z how much darker the sun is on the snow between them 0..1, w how many more when it is low
float SkySnowTwo(float2 v) { return dot(v, v); }
// One layer: one point in every cell, and only on it is there anything to do. some: share of the crystals that are there
float3 SkySnowGlints(float2 p, float2 along, float2 tilt, float pixel, float up, float each, float some, int k)
{
    float2 turn; sincos(1.9 * k + 0.6, turn.x, turn.y); float2x2 m = float2x2(turn.y, turn.x, -turn.x, turn.y);
    float size = exp2(0.5 * k) / 512.0; float2 q = mul(m, p), cell = floor(q / size); along = mul(m, along);
    uint r = (uint)(int)cell.x * 0x8da6b343u ^ (uint)(int)cell.y * 0xd8163841u ^ (uint)k * 0xcb1ab31fu; r ^= r >> 15; r *= 0x2c1b3c6du; r ^= r >> 13; r *= 0x297a2d39u; r ^= r >> 16;
    float star = step((r >> 16 & 1023u) / 1023.0, 0.07);        // room for a big one: away from the cell's edge
    float2 e = q - (cell + 0.5 + (float2(r & 255u, r >> 8 & 255u) / 255.0 - 0.5) * lerp(0.96, 0.40, star)) * size;
    float far = SkySnowTwo(float2(dot(e, along) * up, e.x * along.y - e.y * along.x) / pixel); float3 c = 0.0;
    [branch] if (far < lerp(1.7, 6.0, star))
    {
        float2 at = tilt / each + float2(r >> 24, r >> 4 & 255u) * (7.0 / 255.0), which = round(at);
        r = (r ^ (uint)((int)which.x * 73 + (int)which.y * 1291 + 65536)) * 0x297a2d39u; r ^= r >> 14; r *= 0x8da6b343u; r ^= r >> 15;
        float3 b = float3(r & 1023u, r >> 10 & 1023u, r >> 20 & 1023u) / 1023.0;
        float held = _SnowGrain.Load(int3(((int2)cell >> 1) & 511, 0)).x; held = saturate(3.2 * held - 0.9); held *= held;      // clusters and gaps
        float big = b.y * b.y; big *= big; float bright = lerp(_SnowGlintB.y * (0.12 + 0.5 * b.y * b.y) + 1.5 * big * b.y * b.y, 0.5 + 2.5 * big, star), wide = lerp(0.95 + 0.75 * big, 1.3 + 4.7 * big, star);
        float spot = saturate(1.0 - far / wide), shine = smoothstep(0.050, 0.015, length(at - which) * each) * saturate(8.0 * (some * (0.15 + 1.7 * held) - b.x));
        float3 hue = saturate(abs(frac(b.z * 7.3 + float3(0.0, 0.667, 0.333)) * 6.0 - 3.0) - 1.0);     // hints of the rainbow
        c = lerp(1.0, 0.25 + 1.5 * hue, _SnowGlintB.x * smoothstep(0.35, 0.65, b.z)) * (spot * spot * shine * bright * 30.0);
    }
    return c;
}
// x 0..1 how much glitters in that direction, yz the slope of a crystal that shines now
float3 SkySnowMany(float3 v, float3 n, float3 light)
{
    float3 h = light + v; float2 tilt = h.xz / max(h.y, 0.05);
    float off = 1.0 + 1.6 / max(_SnowGlint.z * _SnowGlint.z, 0.01) * SkySnowTwo(tilt - n.xz / max(n.y, 0.2)), graze = 1.0 - 0.25 * dot(h, h);
    return float3(max((0.6 + 1.4 * graze * graze * graze) / (off * off) - 0.05, 0.0), tilt);
}
// stands 1: blades and twigs. Height counts there, a place on the ground would be a line down them, and they face the eye, so nothing is foreshortened
float3 SkySnowGlitter(float3 p, float3 at, float3 n, float3 light, float3 sun, float pressed, float stands)
{
    float3 v = _WorldSpaceCameraPos - p; float away = max(length(v), 0.1); v /= away;
    float3 m = SkySnowMany(v, n, light); float many = m.x, up = max(dot(n, v), stands > 0.0 ? 1.0 : 0.03); float2 tilt = m.yz; float3 c = 0.0;
    [branch] if (many > 0.0)
    {
        c = (0.22 * many * smoothstep(0.2, 0.9, away / _SnowGlint.w)).xxx;
        float dots = 1.0 - smoothstep(0.5, 1.0, away / _SnowGlint.w);
        [branch] if (dots > 0.0)
        {
            float pixel = away * (_SnowFar.y > 0.0 ? _SnowFar.y : 0.0011) * _SnowGlint.y, level = 2.0 * max(log2(pixel * 6.0 * 512.0 / up), 1.0), k = floor(level), next = level - k;
            float2 q = at.xz + stands * at.y * float2(0.83, 0.56), along = v.xz / max(length(v.xz), 1e-3);
            float each = lerp(0.26, 0.13, saturate(0.03 * away));     // how far apart the crystals of one cell are turned: far off, where there are fewer cells, more shine
            float some = 0.66 * many * _SnowGlint.x * (each * each / 0.0169) * (1.0 + _SnowGlintB.w * smoothstep(0.50, 0.15, light.y)) * lerp(0.35, 1.3, saturate(12.0 * sun.g)) * (1.0 - 0.7 * pressed);
            c += SkySnowGlints(q, along, tilt, pixel, up, each, some * (1.0 - next), (int)k) * dots;
            c += SkySnowGlints(q, along, tilt, pixel, up, each, some * next, (int)k + 1) * dots;
        }
    }
    return c * sun;
}

// The drifts the wind has laid, as a slope to lay on the normal; layer: m of snow. Two sizes, across each other so that neither is seen to repeat.
float2 SkySnowDriftAt(float2 q, float mip)
{
    int m = (int)mip, size = 256 >> m, last = size - 1; q = frac(q) * size - 0.5; float2 c = floor(q), f = q - c; f = f * f * (3.0 - 2.0 * f);
    int2 a = (int2)c & last, b = (a + 1) & last;
    return lerp(lerp(_SnowDrifts.Load(int3(a, m)), _SnowDrifts.Load(int3(b.x, a.y, m)), f.x), lerp(_SnowDrifts.Load(int3(a.x, b.y, m)), _SnowDrifts.Load(int3(b, m)), f.x), f.y);
}
float2 SkySnowDrift(float2 xz, float away, float layer)
{
    float2 g = 0.0;
    [branch] if (layer > 0.002)
    {
        const float2x2 turn = float2x2(0.788, 0.616, -0.616, 0.788);
        // flat snow far off is seen at a grazing angle: a pixel spans many metres of it
        float fine = log2(max(away, 1.0) * 0.022), wide = fine - 2.2;
        [branch] if (fine < SKY_DRIFT_MIP) g += SkySnowDriftAt(xz / 43.0, clamp(fine, 0.0, SKY_DRIFT_MIP)) * saturate(0.5 * (6.0 - fine));
        g += mul(SkySnowDriftAt(mul(turn, xz) / 197.0, clamp(wide, 0.0, SKY_DRIFT_MIP)), turn) * saturate(0.5 * (7.0 - wide));
        g *= saturate(5.0 * layer);
    }
    return g;
}

// Light on snow: it goes in and comes out somewhere else, so the edge of the shade is wide and a little blue. pressed: 0 loose .. 1 trodden.
// sand: how much of it is that. Sand is matte: no glitter, no blue in its shade, but a little light from the sand beside it.
float3 SkySnowColor(float3 positionWS, float3 n, float3 light, float3 sun, float occlusion, float pressed, float sand)
{
    float soft = 0.55 * _SnowLook.x, nl = dot(n, light), lam = saturate(nl);
    float wrapped = saturate((nl + soft) / (1.0 + soft));
    wrapped *= lerp(1.0, wrapped, soft);
    float4 a = float4(n, 1.0), b = n.xyzz * n.yzzx;
    float3 sky = max(float3(dot(unity_SHAr, a) + dot(unity_SHBr, b), dot(unity_SHAg, a) + dot(unity_SHBg, b), dot(unity_SHAb, a) + dot(unity_SHBb, b))
                     + unity_SHC.rgb * (n.x * n.x - n.y * n.y), 0.0);
    float glitter = (1.0 - sand) * _SnowLook.y * saturate(4.0 * lam) * (1.0 - 0.85 * _SnowLook.z);     // wet snow has none
    // what the crystals throw to the eye is missing between them: on snow that is nearly white already they would not be seen otherwise. The sun's part only, or the edge of a shadow gets a dark rim
    float left = 1.0 - _SnowGlintB.z * saturate(glitter) * (1.0 - pressed) * smoothstep(0.15, 0.55, light.y);
    float3 lit = sun * (left * wrapped * lerp(float3(0.80, 0.91, 1.0), 1.0, saturate(lam / max(wrapped, 1e-3)))) + sky * (occlusion * float3(0.96, 1.0, 1.04));
    float3 c = kSkySnow * lerp(1.0, float3(0.80, 0.85, 0.90), pressed) * lit;
    [branch] if (sand > 0.0)
    {
        float3 tint = SkySandTint(), from = 0.18 * tint * sun * saturate(light.y) * (1.0 - 0.6 * lam);
        c = lerp(c, tint * lerp(1.0, 0.86, pressed) * (sun * lerp(lam, wrapped, 0.25) + occlusion * (sky + from)), sand);
    }
    [branch] if (glitter * sun.g > 1e-4) c += glitter * SkySnowGlitter(positionWS, positionWS, n, light, sun, pressed, 0.0);
    return c;
}
float3 SkySnowColor(float3 positionWS, float3 n, float3 light, float3 sun, float occlusion, float pressed) { return SkySnowColor(positionWS, n, light, sun, occlusion, pressed, 0.0); }

// The snow over the lit colour; the arguments as for SkyWetFilm, which calls it.
void SkySnowLight(inout SkyWet w, inout half3 color, float3 positionWS, float3 bumpWS, float3 normalWS, float3 light, float3 sun, float occlusion)
{
    float k = w.snow * w.lit, thin = w.snow - k;
    // white in the albedo only: blades, twigs, the meadow far off. It glitters all the same, where the sun meets it
    thin = saturate(2.0 * thin - 0.5) * (1.0 - w.sand) * _SnowSun.w * _SnowLook.y * (1.0 - 0.85 * _SnowLook.z) * saturate(4.0 * dot(normalWS, light));
    [branch] if (thin * sun.g > 1e-4)
    {
        color += (half3)(thin * (w.lit > 0.0 ? 1.0 : 2.5) * SkySnowGlitter(positionWS, dot(w.still, w.still) > 0.0 ? w.still : positionWS, float3(0.0, 1.0, 0.0), light, sun, 0.0, w.lit > 0.0 ? 0.0 : 1.0));     // ground is lit, if only a little
        if (k <= 0.0) w.snow = 0.0;       // once only: the film calls this again
    }
    [branch] if (k > 0.0)
    {
        k = saturate(k + 5.0 * k * (1.0 - k) * (bumpWS.y - normalWS.y));       // what stands out of the ground comes through last
        float3 n = normalize(lerp(bumpWS, normalWS, 0.35 + 0.55 * k));         // it levels what it lies on
        float trodden = 0.0;
        [branch] if (w.layer > 0.0)
        {
            n.xz -= SkySnowDrift(positionWS.xz, distance(_WorldSpaceCameraPos, positionWS), w.layer) * n.y; n = normalize(n);
            float beyond = 1.0 - SnowFieldNear(positionWS.xz);       // nearer they have their own shape
            [branch] if (beyond > 0.0) trodden = beyond * SnowTrail(positionWS.xz, _WorldSpaceCameraPos.xz);
        }
        float3 c = SkySnowColor(positionWS, n, light, sun, lerp(1.0, occlusion, 0.8) * (1.0 - 0.22 * trodden), 0.65 * trodden, w.sand);
        color = (half3)lerp((float3)color, max(c, 0.7 * color), k);            // max: lamps, which only the shader knows
        w.snow = 0.0;
    }
}

// The film over the lit colour. bumpWS: the normal with detail, normalWS: the smooth one (water levels the detail out). light: the way to the main light, sun:
// its colour here, shadows in it (0 where the shader has a wet highlight of its own). occlusion: of the sky. variance: MC_NormalVariance(bumpWS), or 0.
void SkyWetFilm(SkyWet w, inout half3 color, float3 positionWS, float3 bumpWS, float3 normalWS, float3 light, float3 sun, float occlusion, float variance)
{
    SkySnowLight(w, color, positionWS, bumpWS, normalWS, light, sun, occlusion);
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
