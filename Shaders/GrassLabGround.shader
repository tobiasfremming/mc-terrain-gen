// The GrassLab ground: photo-scanned texture layers near the camera, the grass colour painted into the ground far away
// (Ghost of Tsushima: where the blades thin out, the terrain itself carries the grass colour, so the field still reads
// as grass).
//
// Straws/thatch/ground pass Task 3 (replaces the procedural litter / pebbles / moss and their finite-difference
// micro-normal, ~1400 instruction slots per pixel, with texture layers mixed by a baked coverage texture):
//
//   coverage  one bilinear sample of _GrassCoverageTex (GrassCoverageBake.compute: the main layer's GrassGroundCoverage
//             baked at 10 cm texels over the lab by GrassLab after every main scatter), 1 outside _GrassCoverageRect or
//             when nothing is bound. Meadow variety Task 1 (the mix traced the clump cells): read through a slow domain
//             warp (_CoverageWarp: 3 m period, 0.85 m amplitude), at least _CoverageBlur (1 m) wide (stretched
//             gradients -> coarser mip), and mixed with an independent macro noise (_CoverageNoise 0.35, ~4 m):
//             dense = smoothstep(_CoverageRange.x, _CoverageRange.y, coverage + _CoverageNoise x 2 x (macro - 0.5)) (a centred offset); the
//             under-grass darkening uses the coverage alone.
//   layers    (CC0 ambientCG sets in Textures/Ground, see SOURCES.md; each albedo sRGB + normal (OpenGL) + mask
//             R roughness G AO B height)
//               DryGrass   flattened dry grass     dense x _DryGrassMix (a slow warped noise, _DryMixSoftness wide)
//               Soil       dark soil / dirt        dense x the rest, and the bald spots outside the mud patches
//               CrackedMud dried cracked mud       bald-to-medium cover x macro patches (2-octave noise, _MudScale m)
//               Moss       on (_MossAmount 0.4)    its own patch noise (_MossScale m) x coverage above _MossMinCoverage
//                                                  (patches wherever there is grass, no height gate), taken from all
//             At most 3 layers (the smallest weight is subtracted); a layer with zero weight is not sampled ([branch]).
//             The masks are soft now, so transition bands (~0.5-2 m) read 2-3 layers.
//   height    score = weight x (1 + height x contrast), the top within a softness band survives, x the weight again
//             (classic height blend that fades out with its weight), so the borders follow cracks, clods and straws.
//   tiling    a slow noise (~4 m) picks hashed rotation/offset variants per layer; neighbouring variants blend over a
//             narrow band, so most pixels read one tap; plus a low-frequency brightness/warmth variation (_TintVariation).
//   normals   the taps' and layers' tangent normals blended by weight, whiteout onto the geometric normal (top-down
//             projection: u = world x, v = world z). DepthNormals writes the geometric normal unless the material's
//             _GROUND_DEPTHNORMALS_TEXTURED toggle is on (then the dominant layer's normal, one tap).
//   lighting  URP GGX (roughness from the masks), SH ambient x the mask AO, vertex AO, main light shadows, fog.
//   under the grass the albedo and AO are darkened by _UnderDarken x dense (the blades shade it).
//
//   albedo = lerp(textured near, GrassFarColor x _FarMul, coverage x smoothstep(thinStart x 0.6, fadeEnd, distance))
//
// GrassFarColor (Compute/GrassFarColor.hlsl) is the same colour map, base/tip mix and dryness the blades flatten to
// (Grass.shader), so blades and ground converge. Globals set by GrassLab: _GrassFarBase / _GrassFarTip (sRGB rgb),
// _GrassFarRange (x thinStart, y fadeEnd), _GrassFarMap / _GrassFarMapParams; _GrassCoverageTex / _GrassCoverageRect
// (GrassCoverageBake). Beyond fadeEnd (far weight 1) no layer is sampled at all.
// World-space sampling only: the lab's tiles carry position, normal and colour (a = AO), no UVs.
// Null texture slots fall back to grey albedo, a flat normal ("bump") and a white mask (roughness 1, AO 1, height 1).
// TODO(sandterrain): call GrassFarColor in SandTerrain.shader under grass biomes (7 min compile; user schedules).
Shader "MarchingCubes/GrassLabGround"
{
    Properties
    {
        _SoilColor ("Biome soil colour (its hue tints the layers by Biome tint amount)", Color) = (0.14, 0.19, 0.09, 1)
        _BiomeTint ("Biome tint amount", Range(0, 1)) = 0.15
        _GrassCoverage ("Grass coverage (1 in the lab)", Range(0, 1)) = 1
        _FarMul ("Far colour multiplier", Range(0.5, 1.2)) = 0.85
        _TipYellow ("Tip yellow (copied from the Grass material)", Range(0, 1)) = 0.35
        _GrassColorTex ("Colour map (sRGB, grey 0.5 = x1)", 2D) = "grey" {}
        _ColorTile ("Colour map tile (m)", Float) = 25

        [Header(Soil (dirt, bald spots and between the dry grass))]
        [NoScaleOffset] _SoilAlbedo ("Soil albedo (sRGB)", 2D) = "grey" {}
        [NoScaleOffset] _SoilNormal ("Soil normal (OpenGL)", 2D) = "bump" {}
        [NoScaleOffset] _SoilMask ("Soil mask (R rough, G AO, B height; linear)", 2D) = "white" {}
        _SoilTile ("Soil tile size (m)", Range(0.5, 6)) = 2
        _SoilTint ("Soil tint", Color) = (1, 1, 1, 1)

        [Header(Cracked mud (dried patches where the grass is thin))]
        [NoScaleOffset] _MudAlbedo ("Mud albedo (sRGB)", 2D) = "grey" {}
        [NoScaleOffset] _MudNormal ("Mud normal (OpenGL)", 2D) = "bump" {}
        [NoScaleOffset] _MudMask ("Mud mask (R rough, G AO, B height; linear)", 2D) = "white" {}
        _MudTile ("Mud tile size (m)", Range(0.5, 6)) = 3
        _MudTint ("Mud tint: the grey scan toward a warm dry earth", Color) = (0.88, 0.78, 0.64, 1)
        _MudAmount ("Mud patch amount (fraction of the thin-grass ground)", Range(0, 1)) = 0.45
        _MudScale ("Mud patch scale (m)", Range(1, 12)) = 5
        _MudSoftness ("Mud patch border softness (noise units; 0.12 = sharp, 0.3 = fades over ~1-2 m)", Range(0.02, 0.6)) = 0.3

        [Header(Dry grass (flattened straw under the dense grass))]
        [NoScaleOffset] _DryAlbedo ("Dry grass albedo (sRGB)", 2D) = "grey" {}
        [NoScaleOffset] _DryNormal ("Dry grass normal (OpenGL)", 2D) = "bump" {}
        [NoScaleOffset] _DryMask ("Dry grass mask (R rough, G AO, B height; linear)", 2D) = "white" {}
        _DryTile ("Dry grass tile size (m)", Range(0.5, 6)) = 1.5
        _DryTint ("Dry grass tint", Color) = (0.92, 0.95, 0.82, 1)
        _DryGrassMix ("Dry grass share under dense grass (area of the patches; rest is dark soil)", Range(0, 1)) = 0.7
        _DryMixSoftness ("Dry grass / soil border softness (noise units; 0.1 = sharp, 0.35 = fades over ~1 m)", Range(0.02, 0.6)) = 0.45

        [Header(Moss (patches wherever there is grass))]
        [NoScaleOffset] _MossAlbedo ("Moss albedo (sRGB)", 2D) = "grey" {}
        [NoScaleOffset] _MossNormal ("Moss normal (OpenGL)", 2D) = "bump" {}
        [NoScaleOffset] _MossMask ("Moss mask (R rough, G AO, B height; linear)", 2D) = "white" {}
        _MossTile ("Moss tile size (m)", Range(0.5, 6)) = 2
        _MossTint ("Moss tint (the scan is a bright yellow-green; this pulls it to a dark olive moss)", Color) = (0.58, 0.7, 0.56, 1)
        _MossAmount ("Moss patch amount (fraction of the grassy ground; 0 = off, never sampled)", Range(0, 1)) = 0.4
        _MossScale ("Moss patch scale (m)", Range(1, 12)) = 3.5
        _MossMinCoverage ("Moss only where the baked coverage is above this (fades over +-0.15)", Range(0, 1)) = 0.3

        [Header(Blend)]
        _CoverageRange ("Coverage range: x bald at or below, y dense at or above (blurred, warped, noise-mixed coverage)", Vector) = (0.2, 0.9, 0, 0)
        _CoverageBlur ("Coverage blur (m): the baked coverage is read at least this wide, so clump-cell edges fade", Range(0, 2)) = 1
        _CoverageWarp ("Coverage warp: x period (m), y amplitude (m) of a slow domain warp of the coverage read (amplitude < period / 3.4 never folds)", Vector) = (3, 0.85, 0, 0)
        _CoverageNoise ("Coverage noise: share of an independent macro noise mixed into the coverage (0 = coverage only)", Range(0, 1)) = 0.35
        _CoverageNoiseScale ("Coverage noise scale (m)", Range(1, 12)) = 4
        _HeightBlend ("Height-blend sharpness (0 = soft weight blend, 1 = edges follow the height maps)", Range(0, 1)) = 0.3
        _UnderDarken ("Under-grass darkening: albedo x this where the grass is dense (AO-like)", Range(0.3, 1)) = 0.6
        _NormalStrength ("Normal strength", Range(0, 2)) = 1
        _RoughnessMul ("Roughness multiplier (masks' roughness x this)", Range(0.5, 1.5)) = 1.1
        _RoughnessMin ("Roughness floor (ground is matte: the masks' roughness is remapped into floor..1)", Range(0, 1)) = 0.85
        _GroundSpecular ("Specular strength (direct highlight scale; 1 = physical f0 0.04)", Range(0, 1)) = 0.35
        [Toggle] _AntiTile ("Anti-tiling: hashed rotation/offset variants picked by a slow noise (off = one plain tap)", Float) = 1
        _TintVariation ("Low-frequency tint variation", Range(0, 0.5)) = 0.12
        [Toggle(_GROUND_DEPTHNORMALS_TEXTURED)] _DepthNormalsTextured ("DepthNormals: textured normal for SSAO (dominant layer, one tap; off = geometric)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half4 _SoilColor;
        half _BiomeTint;
        half _GrassCoverage;
        half _FarMul;
        half _TipYellow;
        float _ColorTile;
        float4 _GrassColorTex_ST;
        float _SoilTile, _MudTile, _DryTile, _MossTile;
        half4 _SoilTint, _MudTint, _DryTint, _MossTint;
        half _MudAmount, _MudSoftness;
        float _MudScale;
        half _DryGrassMix;
        half _DryMixSoftness;
        half _MossAmount;
        float _MossScale;
        half _MossMinCoverage;
        float4 _CoverageRange;
        float _CoverageBlur;
        float4 _CoverageWarp;
        half _CoverageNoise;
        float _CoverageNoiseScale;
        half _HeightBlend;
        half _UnderDarken;
        half _NormalStrength;
        half _RoughnessMul, _RoughnessMin, _GroundSpecular;
        half _AntiTile;
        half _TintVariation;
        CBUFFER_END

        #include "Compute/GrassFarColor.hlsl"
        #include "Sky/SnowDepth.hlsl"
        // the same in every pass; deep snow raises it, as the terrain (TerrainVertexFetch.hlsl)
        float3 GroundPosition(float3 positionOS)
        {
            precise float3 p = TransformObjectToWorld(positionOS);
            [branch] if (_SnowHere.w > 0.0) p.y += SnowRaise(p, _WorldSpaceCameraPos.xz);
            return p;
        }

        float4 _GrassFarBase;    // sRGB rgb
        float4 _GrassFarTip;     // sRGB rgb
        float4 _GrassFarRange;   // x far thinning start, y fade end

        // One sampler for every layer texture (they share the import settings: repeat, trilinear, aniso 4), so the
        // pass stays far below the 16-sampler limit.
        TEXTURE2D(_SoilAlbedo); SAMPLER(sampler_SoilAlbedo); TEXTURE2D(_SoilNormal); TEXTURE2D(_SoilMask);
        TEXTURE2D(_MudAlbedo);  TEXTURE2D(_MudNormal);  TEXTURE2D(_MudMask);
        TEXTURE2D(_DryAlbedo);  TEXTURE2D(_DryNormal);  TEXTURE2D(_DryMask);
        TEXTURE2D(_MossAlbedo); TEXTURE2D(_MossNormal); TEXTURE2D(_MossMask);

        // GrassCoverageBake: R = the main layer's GrassGroundCoverage at texel centres. Rect: xy world xz of the min
        // corner, zw 1 / size (m). z = 0: nothing baked, coverage 1.
        TEXTURE2D(_GrassCoverageTex); SAMPLER(sampler_GrassCoverageTex);
        float4 _GrassCoverageRect;

        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;   // a = baked AO
        };

        // The baked coverage, bilinear; 1 outside the baked rect. dxz / dyz: screen derivatives of posWS.xz (taken
        // by the caller outside any branch).
        half GroundCoverageBaked(float2 xz, float2 dxz, float2 dyz)
        {
            if (!(_GrassCoverageRect.z > 0.0)) return 1.0h;
            float2 uv = (xz - _GrassCoverageRect.xy) * _GrassCoverageRect.zw;
            if (any(uv < 0.0) || any(uv > 1.0)) return 1.0h;
            return (half)SAMPLE_TEXTURE2D_GRAD(_GrassCoverageTex, sampler_GrassCoverageTex, uv,
                                               dxz * _GrassCoverageRect.zw, dyz * _GrassCoverageRect.zw).r;
        }

        // Value noise with two independent channels from one lattice (one hash per corner, split 16/16 bits), -1..1;
        // the smoothstep interpolation of GrassValueNoise. The coverage warp's x and y.
        float2 GroundValueNoise2(float2 p, int salt)
        {
            float2 fl = floor(p);
            int x = (int)fl.x, y = (int)fl.y;
            float2 f = p - fl;
            float2 u = f * f * (3.0 - 2.0 * f);
            uint ha = GrassHashInt3(int3(x, y, salt)), hb = GrassHashInt3(int3(x + 1, y, salt));
            uint hc = GrassHashInt3(int3(x, y + 1, salt)), hd = GrassHashInt3(int3(x + 1, y + 1, salt));
            float2 a = float2(ha & 0xFFFFu, ha >> 16), b = float2(hb & 0xFFFFu, hb >> 16);
            float2 c = float2(hc & 0xFFFFu, hc >> 16), d = float2(hd & 0xFFFFu, hd >> 16);
            return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y) * (2.0 / 65535.0) - 1.0;
        }

        // A layer's taps summed: slope = the tangent normal's xy turned into world xz (each tap's rotation undone), nz its
        // z; mask = (roughness, AO, height).
        struct GroundLayer
        {
            half3 albedo;
            half2 slope;
            half nz;
            half3 mask;
        };

        // Anti-tiling (fix round 1): a slow noise picks a tile variant v (GROUND_VARIANTS per unit of noise); variant k is
        // a hashed rotation + offset (shared by the layers, each adds a fixed offset). Tap A uses floor(v), tap B floor(v) + 1, blended by b over a narrow
        // band around the middle of each step, so most pixels read one tap and the switch is never a seam (at the step
        // A takes over exactly the variant B had). _AntiTile 0: one plain tap, no variants.
        #define GROUND_VARIANTS 6.0
        void GroundVariant(float k, uint salt, out float2 rot, out float2 off)
        {
            uint h = GrassHash((uint)(int)k * 0x9E3779B9u ^ salt);
            float ang = (float)(h & 0xFFFFu) * (GRASS_TWO_PI / 65536.0);
            sincos(ang, rot.y, rot.x);
            uint h2 = GrassHash(h ^ 0x68E31DA4u);
            off = float2(h2 & 0xFFFFu, h2 >> 16) * (1.0 / 65536.0);
        }

        // uv' = R uv + off, R = (c -s; s c): the tap's tangent xy maps back to world xz by R^T (mul(v, R)).
        void GroundTap(TEXTURE2D_PARAM(albTex, samp), TEXTURE2D(nrmTex), TEXTURE2D(mskTex), float2 uv, float2 dx, float2 dy,
                       float2 rot, float2 off, half w, inout GroundLayer o)
        {
            float2x2 R = float2x2(rot.x, -rot.y, rot.y, rot.x);
            float2 u = mul(R, uv) + off, du = mul(R, dx), dv = mul(R, dy);
            half3 n = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(nrmTex, samp, u, du, dv), 1.0h);
            o.albedo += SAMPLE_TEXTURE2D_GRAD(albTex, samp, u, du, dv).rgb * w;
            o.mask += SAMPLE_TEXTURE2D_GRAD(mskTex, samp, u, du, dv).rgb * w;
            o.slope += (half2)mul((float2)n.xy, R) * w;
            o.nz += n.z * w;
        }

        // The tile coordinates of a layer and which variant pair a pixel reads.
        // Shared by every layer (one hash + sincos per tap, not per layer and tap); each layer adds its own fixed offset.
        struct GroundTiling
        {
            float variant;          // floor(v): tap A's variant, tap B = variant + 1
            half b;                 // tap B's weight
            bool on;                // _AntiTile
            float2 rotA, offA;      // variant's rotation (cos, sin) and offset; identity when off
            float2 rotB, offB;      // variant + 1
        };

        GroundLayer GroundLayerSample(TEXTURE2D_PARAM(albTex, samp), TEXTURE2D(nrmTex), TEXTURE2D(mskTex),
                                      float2 xz, float2 dxz, float2 dyz, float tile, float2 layerOff, GroundTiling t)
        {
            GroundLayer o = (GroundLayer)0;
            float inv = 1.0 / max(tile, 0.05);
            float2 uv = xz * inv, dx = dxz * inv, dy = dyz * inv;
            [branch] if (t.b < 1.0h)
                GroundTap(TEXTURE2D_ARGS(albTex, samp), nrmTex, mskTex, uv, dx, dy, t.rotA, t.offA + layerOff, 1.0h - t.b, o);
            [branch] if (t.b > 0.0h)
                GroundTap(TEXTURE2D_ARGS(albTex, samp), nrmTex, mskTex, uv, dx, dy, t.rotB, t.offB + layerOff, t.b, o);
            return o;
        }

        // One normal tap (DepthNormals' textured option): world-xz slope in xy, nz in z.
        half3 GroundTapNormal(TEXTURE2D_PARAM(nrmTex, samp), float2 xz, float2 dxz, float2 dyz, float tile, float2 rot, float2 off)
        {
            float inv = 1.0 / max(tile, 0.05);
            float2x2 R = float2x2(rot.x, -rot.y, rot.y, rot.x);
            half3 n = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(nrmTex, samp, mul(R, xz * inv) + off, mul(R, dxz * inv), mul(R, dyz * inv)), 1.0h);
            return half3((half2)mul((float2)n.xy, R), n.z);
        }

        struct GroundSurface
        {
            half3 albedo;
            float3 normalWS;
            half roughness;
            half occlusion;
        };

        #define GROUND_LAYER_EPS 1e-3h
        // Per-layer tile offsets (uv units), so the layers' variants never line up.
        #define GROUND_OFF_SOIL float2(0.00, 0.00)
        #define GROUND_OFF_MUD  float2(0.37, 0.61)
        #define GROUND_OFF_DRY  float2(0.71, 0.19)
        #define GROUND_OFF_MOSS float2(0.23, 0.83)

        // Layer weights (soil, mud, dry grass, moss), at most 3 non-zero, summing to 1; the anti-tiling pair; the tint noise.
        struct GroundWeights
        {
            half4 w;
            half dense;
            GroundTiling tiling;
            half tintN;
        };

        GroundWeights GroundWeightsAt(float3 posWS, float2 dxz, float2 dyz)
        {
            float2 xz = posWS.xz;
            // Meadow variety Task 1: the clump field is read softly. A slow domain warp moves the read point (the cell
            // shapes wander and stop lining up with the blades' clumps), the read is at least _CoverageBlur wide (the
            // gradients are stretched, so the hardware picks a coarser mip of GrassCoverageBake's chain), and an
            // independent 2-octave macro noise is mixed in (_CoverageNoise), so borders fade over ~0.5-2 m and the mix
            // still follows the grass on average.
            float2 warpN = GroundValueNoise2(xz * (1.0 / max(_CoverageWarp.x, 0.1)), 0x4B10);
            float2 xzW = xz + _CoverageWarp.y * warpN;
            float blur = max(_CoverageBlur, 1e-3);
            float lx = length(dxz), ly = length(dyz);
            float2 gx = lx > 1e-6 ? dxz * max(1.0, blur / lx) : float2(blur, 0.0);
            float2 gy = ly > 1e-6 ? dyz * max(1.0, blur / ly) : float2(0.0, blur);
            half cov = GroundCoverageBaked(xzW, gx, gy);
            float invMac = 1.0 / max(_CoverageNoiseScale, 0.1);
            // 2nd octave: the warp's x channel (free; ~2.5 m against the ~4 m first octave)
            half macro = (half)(GrassValueNoise(xz * invMac, 0x4B12) * 0.32 + warpN.x * 0.18 + 0.5);
            float2 range = float2(_CoverageRange.x, max(_CoverageRange.y, _CoverageRange.x + 1e-3));
            // centred offset: cov + _CoverageNoise x 2 x (macro - 0.5) moves the coverage both ways, so dense grass stays dense on average (no mud under it)
            half dense = (half)smoothstep(range.x, range.y, cov + _CoverageNoise * 2.0h * (macro - 0.5h));
            half shade = (half)smoothstep(range.x, range.y, cov);   // the blades' shade: the coverage alone
            half bald = 1.0h - dense;

            // Macro masks (value noise -1..1, world-keyed). Dry grass vs dark soil under dense grass: a soft patch mask
            // (_DryMixSoftness wide, read through the same warp), _DryGrassMix its area fraction. Mud keeps its own shape.
            float invMud = 1.0 / max(_MudScale, 0.1);
            float mudN = GrassValueNoise(xz * invMud, 0x4B01) * 0.65 + GrassValueNoise(xz * (invMud * 2.3), 0x4B02) * 0.35;
            float mudTh = lerp(0.6, -0.6, _MudAmount);
            half mudP = (half)smoothstep(mudTh - _MudSoftness, mudTh + _MudSoftness, mudN) * (half)step(0.001, _MudAmount);
            float dryN = GrassValueNoise(xzW * 0.45, 0x4B03);
            float dryTh = lerp(0.75, -0.75, _DryGrassMix);
            half dryMix = (half)smoothstep(dryTh - _DryMixSoftness, dryTh + _DryMixSoftness, dryN);

            half wDry = dense * dryMix;
            half wMud = bald * mudP;
            half wSoil = dense * (1.0h - dryMix) + bald * (1.0h - mudP);
            half wMoss = 0.0h;
            // Moss (user 2026-12-22: "in patches wherever there is grass"): its own 2-octave patch noise x grass presence
            // (any coverage above _MossMinCoverage), no height gate; it takes its share from every other layer.
            [branch] if (_MossAmount > 0.0h)
            {
                float invMoss = 1.0 / max(_MossScale, 0.1);
                // 2nd octave: the dry-grass mask noise, negated (moss leans to where the dry straw is sparse; no extra noise)
                float mossN = GrassValueNoise(xz * invMoss, 0x4B14) * 0.65 - dryN * 0.35;
                float mossTh = lerp(0.7, -0.7, _MossAmount);
                half mossP = (half)smoothstep(mossTh - 0.25, mossTh + 0.25, mossN);
                half present = (half)smoothstep(_MossMinCoverage - 0.15, _MossMinCoverage + 0.15, cov);
                wMoss = mossP * present * saturate(_MossAmount * 10.0h);   // continuous from 0 (no pop)
                half keep = 1.0h - wMoss;
                wSoil *= keep; wMud *= keep; wDry *= keep;
            }
            // At most 3 layers: subtract the smallest weight (continuous; 0 unless all four are present), renormalise.
            half4 w4 = half4(wSoil, wMud, wDry, wMoss);
            w4 = max(w4 - min(min(w4.x, w4.y), min(w4.z, w4.w)), 0.0h);
            w4 *= 1.0h / max(w4.x + w4.y + w4.z + w4.w, 1e-4h);

            GroundWeights o;
            o.w = w4;
            o.dense = shade;
            float v = (GrassValueNoise(xz * 0.27, 0x4B04) * 0.5 + 0.5) * GROUND_VARIANTS;
            o.tiling.variant = floor(v);
            o.tiling.on = _AntiTile > 0.5h;
            o.tiling.b = o.tiling.on ? (half)smoothstep(0.42, 0.58, frac(v)) : 0.0h;
            o.tiling.rotA = float2(1.0, 0.0); o.tiling.offA = 0.0;
            o.tiling.rotB = float2(1.0, 0.0); o.tiling.offB = 0.0;
            [branch] if (o.tiling.on)
            {
                GroundVariant(o.tiling.variant, 0x51A7u, o.tiling.rotA, o.tiling.offA);
                GroundVariant(o.tiling.variant + 1.0, 0x51A7u, o.tiling.rotB, o.tiling.offB);
            }
            o.tintN = (half)GrassValueNoise(xz * 0.07, 0x4B05);
            return o;
        }

        // The textured near ground at a world point. nGeo: the interpolated geometric normal (normalised).
        GroundSurface GroundSurfaceAt(float3 posWS, half3 nGeo, float2 dxz, float2 dyz)
        {
            float2 xz = posWS.xz;
            GroundWeights gw = GroundWeightsAt(posWS, dxz, dyz);
            half4 w4 = gw.w;

            GroundLayer ls = (GroundLayer)0, lm = (GroundLayer)0, lg = (GroundLayer)0, lk = (GroundLayer)0;
            [branch] if (w4.x > GROUND_LAYER_EPS)
                ls = GroundLayerSample(TEXTURE2D_ARGS(_SoilAlbedo, sampler_SoilAlbedo), _SoilNormal, _SoilMask, xz, dxz, dyz, _SoilTile, GROUND_OFF_SOIL, gw.tiling);
            [branch] if (w4.y > GROUND_LAYER_EPS)
                lm = GroundLayerSample(TEXTURE2D_ARGS(_MudAlbedo, sampler_SoilAlbedo), _MudNormal, _MudMask, xz, dxz, dyz, _MudTile, GROUND_OFF_MUD, gw.tiling);
            [branch] if (w4.z > GROUND_LAYER_EPS)
                lg = GroundLayerSample(TEXTURE2D_ARGS(_DryAlbedo, sampler_SoilAlbedo), _DryNormal, _DryMask, xz, dxz, dyz, _DryTile, GROUND_OFF_DRY, gw.tiling);
            [branch] if (w4.w > GROUND_LAYER_EPS)
                lk = GroundLayerSample(TEXTURE2D_ARGS(_MossAlbedo, sampler_SoilAlbedo), _MossNormal, _MossMask, xz, dxz, dyz, _MossTile, GROUND_OFF_MOSS, gw.tiling);

            // Height blend (fix round 1): score = weight x (1 + height x contrast), so a layer's score goes to 0 with its
            // weight; layers within 'depth' of the top score survive, and the survivors are weighted by their weight
            // again, so a vanishing layer fades out instead of winning the band and dropping out with a hard edge.
            half contrast = 3.0h * _HeightBlend, depth = lerp(1.0h, 0.08h, _HeightBlend);
            half4 on = (half4)(w4 > GROUND_LAYER_EPS);
            half4 s4 = w4 * on * (1.0h + half4(ls.mask.b, lm.mask.b, lg.mask.b, lk.mask.b) * contrast);
            half top = max(max(s4.x, s4.y), max(s4.z, s4.w));
            half4 bw = max(s4 - (top - depth), 0.0h) * w4 * on;
            bw *= 1.0h / max(bw.x + bw.y + bw.z + bw.w, 1e-4h);

            half3 albedo = ls.albedo * _SoilTint.rgb * bw.x + lm.albedo * _MudTint.rgb * bw.y
                         + lg.albedo * _DryTint.rgb * bw.z + lk.albedo * _MossTint.rgb * bw.w;
            half3 mask = ls.mask * bw.x + lm.mask * bw.y + lg.mask * bw.z + lk.mask * bw.w;
            half2 slope = (ls.slope * bw.x + lm.slope * bw.y + lg.slope * bw.z + lk.slope * bw.w) * _NormalStrength;
            half nz = max(ls.nz * bw.x + lm.nz * bw.y + lg.nz * bw.z + lk.nz * bw.w, 0.05h);

            // The biome's hue (luminance normalised) and the low-frequency variation.
            half3 soilLin = max(_SoilColor.rgb, 1e-4h);
            half3 hue = soilLin / max(dot(soilLin, half3(0.2126h, 0.7152h, 0.0722h)), 1e-3h);
            albedo *= lerp(1.0h, hue, _BiomeTint);
            albedo *= 1.0h + _TintVariation * gw.tintN * half3(1.0h, 0.85h, 0.6h);
            albedo *= lerp(1.0h, _UnderDarken, gw.dense);

            GroundSurface s;
            s.albedo = albedo;
            // Whiteout onto the geometric normal (top-down projection: tangent x = world x, tangent y = world z).
            s.normalWS = normalize(float3(slope.x + nGeo.x, nz * nGeo.y, slope.y + nGeo.z));
            s.roughness = lerp(_RoughnessMin, 1.0h, saturate(mask.r * _RoughnessMul));
            s.occlusion = mask.g * lerp(1.0h, 0.8h, gw.dense);
            return s;
        }

        // DepthNormals' textured option (_GROUND_DEPTHNORMALS_TEXTURED): the dominant layer's normal, one tap (the
        // heavier of the pair), no height blend; faded to the geometric normal by the far weight.
        float3 GroundNormalDominant(float3 posWS, half3 nGeo, float2 dxz, float2 dyz, half w)
        {
            float3 nOut = nGeo;
            [branch] if (w < 1.0h)
            {
                float2 xz = posWS.xz;
                GroundWeights gw = GroundWeightsAt(posWS, dxz, dyz);
                half4 w4 = gw.w;
                bool useB = gw.tiling.b > 0.5h;
                float2 rot = useB ? gw.tiling.rotB : gw.tiling.rotA, off = useB ? gw.tiling.offB : gw.tiling.offA;
                half m = max(max(w4.x, w4.y), max(w4.z, w4.w));
                half3 n;
                [branch] if (w4.x >= m)
                    n = GroundTapNormal(TEXTURE2D_ARGS(_SoilNormal, sampler_SoilAlbedo), xz, dxz, dyz, _SoilTile, rot, off + GROUND_OFF_SOIL);
                else [branch] if (w4.y >= m)
                    n = GroundTapNormal(TEXTURE2D_ARGS(_MudNormal, sampler_SoilAlbedo), xz, dxz, dyz, _MudTile, rot, off + GROUND_OFF_MUD);
                else [branch] if (w4.z >= m)
                    n = GroundTapNormal(TEXTURE2D_ARGS(_DryNormal, sampler_SoilAlbedo), xz, dxz, dyz, _DryTile, rot, off + GROUND_OFF_DRY);
                else
                    n = GroundTapNormal(TEXTURE2D_ARGS(_MossNormal, sampler_SoilAlbedo), xz, dxz, dyz, _MossTile, rot, off + GROUND_OFF_MOSS);
                half2 slope = n.xy * _NormalStrength;
                float3 nt = normalize(float3(slope.x + nGeo.x, max(n.z, 0.05h) * nGeo.y, slope.y + nGeo.z));
                nOut = normalize(lerp((float3)nGeo, nt, 1.0 - w));
            }
            return nOut;
        }

        // The far weight (the grass colour painted in): 0 near, 1 from fadeEnd on.
        half GroundFarWeight(float3 posWS)
        {
            float dist = distance(_WorldSpaceCameraPos, posWS);
            return _GrassCoverage * (half)smoothstep(_GrassFarRange.x * 0.6, max(_GrassFarRange.y, _GrassFarRange.x * 0.6 + 1.0), dist);
        }

        // Near surface faded toward the far ground (geometric normal, roughness 1, no texture AO) by the far weight;
        // nothing is sampled once the far weight is 1.
        GroundSurface GroundSurfaceFaded(float3 posWS, half3 nGeo, float2 dxz, float2 dyz, half w)
        {
            GroundSurface s;
            s.albedo = 0.0h;
            s.normalWS = nGeo;
            s.roughness = 1.0h;
            s.occlusion = 1.0h;
            [branch] if (w < 1.0h)
            {
                GroundSurface n = GroundSurfaceAt(posWS, nGeo, dxz, dyz);
                s.albedo = n.albedo;
                s.normalWS = normalize(lerp((float3)nGeo, n.normalWS, 1.0 - w));
                s.roughness = lerp(n.roughness, 1.0h, w);
                s.occlusion = lerp(n.occlusion, 1.0h, w);
            }
            return s;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Sky/SkyShadow.hlsl"
            #include "Sky/SkyWet.hlsl"
            #include "Snow/SnowField.hlsl"
            #include "Snow/SnowThin.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half2 aoFog : TEXCOORD2;
            };

            Varyings Vert(Attributes a)
            {
                Varyings o;
                o.posWS = GroundPosition(a.positionOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.normalWS = (half3)TransformObjectToWorldNormal(a.normalOS);
                o.aoFog = half2(a.color.a, ComputeFogFactor(o.positionCS.z));
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 nGeo = normalize(i.normalWS);
                float2 dxz = ddx(i.posWS.xz), dyz = ddy(i.posWS.xz);   // outside every branch
                half w = GroundFarWeight(i.posWS);
                GroundSurface s = GroundSurfaceFaded(i.posWS, nGeo, dxz, dyz, w);
                half3 albedo = s.albedo;
                [branch] if (w > 0.0h)
                    albedo = lerp(albedo, GrassFarColor(i.posWS, _GrassFarBase.rgb, _GrassFarTip.rgb) * _FarMul, w);
                half3 n = (half3)s.normalWS;
                SkyWet rain = SkyWetness(i.posWS, nGeo);
                // sand thins out over half a metre round a drift: as SnowTerrain.shader has it for the terrain
                [branch] if (_SandOn.x > 0.0 && _SnowField.w > 0.0)
                {
                    float near = SnowFieldNear(i.posWS.xz); int3 at = int3((int2)floor(i.posWS.xz / _SnowField.x) & ((int)_SnowField.y - 1), 0); float thick = _SnowThick.Load(at) - min(_SnowPress.Load(at), 0.0);
                    [branch] if (near * thick > 0.001) { rain.snow = 0.0; SnowOnGround(rain, i.posWS, nGeo, max(SkySnowDepth(i.posWS), 100.0 * near * thick)); }
                }
                SkyWetPuddles(rain, i.posWS, nGeo);
                SkySnowMeadow(rain, i.posWS, nGeo, _GrassCoverage);
                rain.puddle *= 1.0 - w;                          // far off this is the meadow's colour, wet as Grass.shader's blades
                SkyWetAlbedo(rain, lerp(0.9, 0.3, w), albedo);

                float4 shadowCoord = TransformWorldToShadowCoord(i.posWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light L = GetMainLight(shadowCoord);
            #else
                // as Grass.shader: URP returns 1.0 beyond the shadow distance only after the soft filter
                Light L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    L.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
            #endif
                L.color *= SkySunShadow(i.posWS);
                BRDFData brdf;
                half alpha = 1.0h;
                InitializeBRDFData(albedo, 0.0h, half3(0.0h, 0.0h, 0.0h), 1.0h - s.roughness, alpha, brdf);
                brdf.specular *= _GroundSpecular;   // matte soil: dim the GGX lobe
                half3 V = GetWorldSpaceNormalizeViewDir(i.posWS);
                half vertexAO = lerp(0.6h, 1.0h, i.aoFog.x);
                half3 direct = LightingPhysicallyBased(brdf, L, n, V) * lerp(1.0h, s.occlusion, 0.5h);
                half3 ambient = SampleSH(n) * brdf.diffuse * s.occlusion;
                half3 rgb = (direct + ambient) * vertexAO;
                // snow that has closed over the ground lies above its hollows and above the grass: the whole sky lights it, as it does the soft surface
                SkySnowLight(rain, rgb, i.posWS, n, nGeo, L.direction, L.color * L.shadowAttenuation, lerp(s.occlusion * vertexAO, 1.0, saturate(20.0 * rain.layer)));
                SkyWetFilm(rain, rgb, i.posWS, n, nGeo, L.direction, L.color * L.shadowAttenuation, s.occlusion * vertexAO * lerp(1.0, 0.5, w), 0.02);
                rgb = MixFog(rgb, i.aoFog.y);
                return half4(rgb, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings ShadowVert(Attributes a)
            {
                float3 posWS = GroundPosition(a.positionOS);
                float3 nWS = TransformObjectToWorldNormal(a.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, nWS, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings DepthVert(Attributes a)
            {
                Varyings o;
                o.positionCS = TransformWorldToHClip(GroundPosition(a.positionOS));
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NormVert
            #pragma fragment NormFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma shader_feature_local_fragment _ _GROUND_DEPTHNORMALS_TEXTURED
            #include "DepthNormalsOut.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
            };

            Varyings NormVert(Attributes a)
            {
                Varyings o;
                o.posWS = GroundPosition(a.positionOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.normalWS = (half3)TransformObjectToWorldNormal(a.normalOS);
                return o;
            }

            // Fix round 1 (controller ruling): the geometric normal by default (SSAO from the mesh, as before Task 3); the
            // material toggle _GROUND_DEPTHNORMALS_TEXTURED writes the dominant layer's normal (one tap, no height blend).
            half4 NormFrag(Varyings i) : SV_Target
            {
            #if defined(_GROUND_DEPTHNORMALS_TEXTURED)
                half3 nGeo = normalize(i.normalWS);
                float2 dxz = ddx(i.posWS.xz), dyz = ddy(i.posWS.xz);
                return MC_DepthNormalsOut(GroundNormalDominant(i.posWS, nGeo, dxz, dyz, GroundFarWeight(i.posWS)));
            #else
                return MC_DepthNormalsOut(i.normalWS);
            #endif
            }
            ENDHLSL
        }
    }
}
