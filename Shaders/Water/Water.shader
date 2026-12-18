// Flat water (URP). Drawn by WaterSystem with Graphics.RenderMesh, one unit disc per body scaled to its ellipse;
// the per-body look comes from the WaterPreset through a MaterialPropertyBlock.
//
//   refraction   _CameraOpaqueTexture, offset by the detail normal (not where the offset lands on something in
//                front of the water)
//   absorption   Beer-Lambert per channel over the view ray's path through the water, from _CameraDepthTexture
//                (the renderer asset must have Depth + Opaque textures on; PC_RPAsset does)
//   scatter      light scattered back out of thick water, lit by the main light and the ambient probe
//   reflection   planar (_WaterReflectionTex, screen-space, mipmapped) for the body WaterSystem picked, else the
//                reflection probe or sky; mixed by a roughness-aware Fresnel (WaterEnvFresnel), plus a sun glint
//   distance     normal LOD: the detail normal and the ripples fade out once a pixel covers more than half their
//                wavelength (fwidth of the plane uv, as the swell does), and the slope variance they lose becomes
//                roughness (Toksvig-style: alpha^2 = alpha0^2 + 2 sigma_lost^2). Roughness picks the probe mip and
//                the planar reflection's mip, and lowers the grazing Fresnel (environment BRDF, Lazarov / Karis),
//                which is evaluated on the macro normal plus a quarter of the detail. So far water reflects a blurred,
//                horizon-coloured sky at ~0.5-0.6 and its deep colour shows through, instead of a mirror of the zenith
//                at ~1. The reflected ray never dips below the horizon. _WaterDebugView (global, WaterSystem.debugView):
//                1 Fresnel, 2 roughness, 3 reflection only.
//   shoreline    alpha fades in over _ShoreFade metres of water depth; the disc rim also fades (uv.x = radius)
//   from below   Cull Off; back faces are the surface seen from under the water: normals flipped, the Snell
//                window (the scene above, refracted, inside 48.6 deg; Fresnel from inside) and total internal
//                reflection (the water's scatter colour) outside it; no planar reflection. The path from the
//                camera up to the surface is absorbed by the underwater fog (WaterUnderwater.shader) when it is
//                active (_UnderwaterActive), else here.
//   ripples      the WaterRipples sources (32 world-anchored analytic wave trains, Fly's RippleGradient) bend
//                the normal by their summed slope (globals _WaterRipple*; Shape.w = 0 means none: unchanged)
//   swell        MC_WATER_SWELL (a second material, only for bodies whose preset has swellHeight > 0; Task 12c):
//                the ocean swell of WaterOcean.hlsl. The mesh is WaterSystem's camera-centred LOD grid in
//                body-local metres; the vertex stage lifts it along up by _OceanParams.x * taper * height
//                (swellIterVertex), the fragment takes the swell normal from central differences
//                (swellIterNormal, band-limited to the pixel footprint), the detail normal and the ripples add on top. The
//                body's swell mask (_OceanMask: R coverage of the footprint, G shore taper) clips the grid to
//                the footprint and calms the swell towards the shore. Without the keyword nothing changes.
//                A displaced surface overlaps itself, so the swell is drawn with real occlusion: a depth-only draw of
//                the grid first (queue Transparent-11, _WaterZWrite 1, _WaterColorMask 0, _WaterDepthOnly 1: same
//                pass and variant, so identical positions), then the colour draw (ZTest LEqual, no depth write) keeps
//                only the nearest layer. Above or below is the CPU camera state (_OceanView.z), not VFACE, with
//                Cull Back above and Cull Front below (_WaterCull): a crest's lee side seen from above is a back face
//                but not the underside of the water. The depth write cannot corrupt refraction: _CameraDepthTexture
//                and _CameraOpaqueTexture are captured before the transparent queue.
//
// The properties are plain uniforms, not a UnityPerMaterial cbuffer: every body sets them per draw.
Shader "MarchingCubes/Water"
{
    Properties
    {
        _Absorption ("Absorption per metre (RGB)", Vector) = (0.35, 0.08, 0.05, 0)
        _ScatterColor ("Scatter colour", Color) = (0.04, 0.16, 0.18, 1)
        _Turbidity ("Turbidity (rgb particle colour, w per metre)", Vector) = (0.1, 0.2, 0.14, 0)
        _Foam ("Foam (x strength, y width m)", Vector) = (0, 0.15, 0, 0)
        _ShallowTint ("Shallow tint (linear multiplier)", Color) = (1, 1, 1, 1)
        _NormalStrength ("Normal strength", Range(0, 2)) = 0.35
        _ReflectionStrength ("Reflection strength", Range(0, 1.5)) = 1
        _RefractionStrength ("Refraction strength", Range(0, 0.1)) = 0.025
        _ShoreFade ("Shore fade (m)", Range(0.01, 5)) = 0.6
        _NormalTiling ("Normal tiling (m)", Range(0.5, 50)) = 6
        _FlowSpeed ("Flow speed (m/s)", Range(0, 2)) = 0.15
        _PlanarWeight ("Planar reflection weight", Range(0, 1)) = 0
        _RimFade ("Rim fade (fraction of radius)", Range(0.001, 0.5)) = 0.08
        _TirEdgeGlow ("TIR edge glow (from below)", Range(0, 1)) = 0.25
        _BaseRoughness ("Base perceptual roughness", Range(0.01, 0.5)) = 0.08
        _ReflectionDistort ("Planar reflection distortion by the normal (screen uv per unit slope)", Range(0, 0.2)) = 0.06
        _DetailSlopeRms ("RMS slope of the detail normal per unit strength (its variance turns into roughness when unresolved)", Range(0, 0.5)) = 0.075
        _WaterDetailNormal ("Detail normal (RGB = n*0.5+0.5, linear)", 2D) = "bump" {}
        // render state (the flat water keeps the defaults: Cull Off, ZWrite Off, all colour channels)
        [Enum(UnityEngine.Rendering.CullMode)] _WaterCull ("Cull", Float) = 0
        [Enum(Off, 0, On, 1)] _WaterZWrite ("ZWrite", Float) = 0
        _WaterColorMask ("Colour mask", Float) = 15
        _WaterDepthOnly ("Depth-only draw (swell)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_WaterZWrite]
            Cull [_WaterCull]
            ColorMask [_WaterColorMask]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_local _ MC_WATER_SWELL
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "WaterCommon.hlsl"
            #include "WaterLight.hlsl"

            float4 _Absorption;
            float4 _ScatterColor;
            float4 _Turbidity;   // rgb particle in-scatter colour (linear), w extinction per metre (0 = clear)
            float4 _Foam;        // x strength, y the depth (m) the foam line reaches
            float4 _ShallowTint; // linear multiplier on the water colour in the shallows (fades out by 1.2 m)
            float _NormalStrength;
            float _ReflectionStrength;
            float _RefractionStrength;
            float _ShoreFade;
            float _NormalTiling;
            float _FlowSpeed;
            float _PlanarWeight;
            float _RimFade;
            float _TirEdgeGlow;   // faint brightening of the TIR reflection near the critical angle (from below)
            float _BaseRoughness;     // perceptual roughness of the resolved surface (0.08: not a perfect mirror)
            float _ReflectionDistort; // screen-uv offset of the planar reflection per unit normal slope (swell included)
            float _DetailSlopeRms;    // RMS slope of the detail normal per unit _NormalStrength
            float _WaterDebugView;    // global: 0 off, 1 Fresnel, 2 roughness, 3 reflection only
            float4 _LanternScatter;
            // WaterImpacts.cs: where waterfalls land (xyz the foot, w the foam patch's radius; w = 0: none) and how hard
            #define MC_WATER_IMPACTS 8
            float4 _WaterImpacts[MC_WATER_IMPACTS];
            float  _WaterImpactStrength[MC_WATER_IMPACTS];   // the preset's scatter colour, unscaled: what point lights (a lantern) light inside the water
            float _CaveDark;          // caves Task 7 (WaterBodyDesc.darkness): 1 = no sky (probe, glint, foam, fog fade)
            SAMPLER(sampler_WaterTrilinearClamp);

            // How much of a normal-perturbing pattern of wavelength `lambda` (m) survives at `fw` metres per pixel:
            // all of it at four pixels per wavelength or more, none at two (the swell's rule).
            float WaterNormalKeep(float lambda, float fw) { return saturate((lambda / max(fw, 1e-5) - 2.0) * 0.5); }

            // Environment BRDF for a dielectric (Karis' mobile approximation of the split-sum integral, after
            // Lazarov 2013): the reflectance of a surface of perceptual roughness `rough` under an environment, F0
            // = 0.02 for water. Smooth: Schlick-like, ~1 at grazing; rough: the grazing peak falls (~0.55 at 0.2).
            float WaterEnvFresnel(float NoV, float rough)
            {
                const float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
                const float4 c1 = float4(1.0, 0.0425, 1.04, -0.04);
                float4 r = rough * c0 + c1;
                float a004 = min(r.x * r.x, exp2(-9.28 * NoV)) * r.x + r.y;
                float2 AB = float2(-1.04, 1.04) * a004 + r.zw;
                return saturate(0.02 * AB.x + AB.y);
            }

            float _UnderwaterActive;   // WaterSystem: 1 while the camera is under a body (its fog absorbs the path)

            TEXTURE2D(_WaterDetailNormal);
            TEXTURE2D(_WaterReflectionTex);

        #ifdef MC_WATER_SWELL
            #include "WaterOcean.hlsl"
            // per body (WaterSystem.WriteSwellProps); positions are body-relative plane metres (no 1e5 coords)
            float4 _OceanParams;     // x amplitude (m), y scale (q per metre), z drag, w speed
            float4 _OceanParams2;    // x vertex iterations, y normal iterations, z body phase
            float4 _OceanGrid;       // xy plane coords of the grid mesh's origin (per frame: it follows the camera)
            float4 _OceanView;       // xy the camera's plane coords, z 1 = the camera is under the swelled surface
            float _WaterDepthOnly;   // material: 1 on the depth-only draw (clip, then nothing else)
            float4 _OceanLod;        // x finest grid step (m), y 2 / half the cells per side, z half the snap (m)
            float4 _OceanMaskRect;   // xy plane coords of the mask's min corner, zw 1 / its size (m)
            TEXTURE2D(_OceanMask);   // R coverage (footprint, dilated one cell), G shore taper
            float _WaterOceanTime;   // global: WaterOcean.Now (the CPU's SampleHeight uses the same clock)

            // (coverage, taper) at body-relative plane coords; 0 outside the mask.
            float2 OceanMaskAt(float2 rel)
            {
                float2 uv = (rel - _OceanMaskRect.xy) * _OceanMaskRect.zw;
                if (any(uv < 0.0) || any(uv > 1.0)) return float2(0.0, 0.0);
                return SAMPLE_TEXTURE2D_LOD(_OceanMask, sampler_LinearClamp, uv, 0).rg;
            }

            // Vertex band limit (mirrors WaterOcean.VertexMinLambda): the shortest wavelength (m) kept at rel, from a
            // conservative bound on the LOD grid's spacing there. Continuous in position: no seams at ring edges, no
            // pops when the grid snaps; nothing is removed within ~12 m of the camera (default grid and preset).
            float OceanVertexMinLambda(float2 rel)
            {
                float2 dc = abs(rel - _OceanView.xy);
                float cheb = max(dc.x, dc.y);
                return 1.5 * max(_OceanLod.x, (cheb + _OceanLod.z) * _OceanLod.y);
            }

            // The swell (m above the level) at rel, with the shore taper, band-limited for the vertex grid.
            float OceanSwellAt(float2 rel, int iterations)
            {
                float taper = OceanMaskAt(rel).y;
                if (taper <= 0.0) return 0.0;
                float s = _OceanParams.y;
                return _OceanParams.x * taper * OceanHeight01(rel * s, iterations, _OceanParams.z, _OceanParams.w,
                                                             _WaterOceanTime, _OceanParams2.z, OceanVertexMinLambda(rel) * s);
            }

            // Swell normal by central differences, band-limited to the pixel footprint: components shorter than
            // two pixels (fwRel = metres per pixel in the plane, from fwidth) fade out, and the difference step is
            // half a pixel (never under the original's 0.004 in q units). Far away and at grazing angles the normal
            // smooths instead of sparkling.
            float3 OceanSwellNormal(float2 rel, float fwRel, int iterations, float3 up, float3 t, float3 b)
            {
                float amp = _OceanParams.x * OceanMaskAt(rel).y;
                if (amp <= 0.0) return up;
                float s = _OceanParams.y;
                float minLambda = 2.0 * fwRel * s;
                float e = max(0.004, 0.5 * fwRel * s);
                float2 q = rel * s;
                float hx = OceanHeight01(q + float2(e, 0), iterations, _OceanParams.z, _OceanParams.w, _WaterOceanTime, _OceanParams2.z, minLambda)
                         - OceanHeight01(q - float2(e, 0), iterations, _OceanParams.z, _OceanParams.w, _WaterOceanTime, _OceanParams2.z, minLambda);
                float hz = OceanHeight01(q + float2(0, e), iterations, _OceanParams.z, _OceanParams.w, _WaterOceanTime, _OceanParams2.z, minLambda)
                         - OceanHeight01(q - float2(0, e), iterations, _OceanParams.z, _OceanParams.w, _WaterOceanTime, _OceanParams2.z, minLambda);
                float k = amp * s / (2.0 * e);   // d(amp * h(rel * s)) / d rel
                return normalize(up - t * (hx * k) - b * (hz * k));
            }
        #endif

            // WaterRipples globals (WaterRipples.cs): 32 world-anchored sources, positions relative to
            // _WaterRippleOrigin; each an analytic travelling wave train (Fly's RippleGradient, in metres).
            #define MC_WATER_RIPPLES 32
            float4 _WaterRipples[MC_WATER_RIPPLES];      // xyz = source - origin, w = birth time
            float  _WaterRippleGain[MC_WATER_RIPPLES];   // 0 = empty or expired
            float  _WaterRippleNow;
            float4 _WaterRippleOrigin;
            float4 _WaterRippleWave;    // x wavelength, y speed, z reach, w core
            float4 _WaterRippleShape;   // x life, y height, z normal strength, w 1 = alive
            float4 _WaterRippleShort;   // x wavelength scale, y speed scale, z amplitude scale

            // Slope (dh/dr) of one train: A k cos(k (r - front)), faded in behind its front.
            float RippleTrainSlope(float r, float age, float lambda, float speed, float amp)
            {
                float k = 6.2831853 / lambda;
                float front = age * speed;
                float lead = saturate((front - r) / lambda);
                return amp * lead * k * cos(k * (r - front));
            }

            // The summed ripple gradient (in the surface plane) bends N. rel = pixel - origin.
            float3 ApplyRipples(float3 N, float3 nGeo, float3 posWS, float keep)
            {
                if (_WaterRippleShape.w <= 0.0 || keep <= 0.0) return N;
                float3 rel = posWS - _WaterRippleOrigin.xyz;
                float lambda = max(_WaterRippleWave.x, 0.01);
                float speed = _WaterRippleWave.y;
                float reachR = max(_WaterRippleWave.z, 0.01);
                float coreR = max(_WaterRippleWave.w, 0.001);
                float lifeT = max(_WaterRippleShape.x, 0.01);
                float3 grad = 0.0;
                [loop] for (int i = 0; i < MC_WATER_RIPPLES; i++)
                {
                    float gain = _WaterRippleGain[i];
                    if (gain <= 0.0) continue;
                    float age = _WaterRippleNow - _WaterRipples[i].w;
                    if (age < 0.0 || age > lifeT) continue;
                    float3 d = rel - _WaterRipples[i].xyz;
                    d -= nGeo * dot(d, nGeo);                  // in the surface plane
                    float r = length(d);
                    if (r >= reachR) continue;
                    float reach = 1.0 - r / reachR;
                    float env = gain * _WaterRippleShape.y * smoothstep(0.0, coreR, r) * reach * reach * (1.0 - age / lifeT);
                    float slope = RippleTrainSlope(r, age, lambda, speed, env)
                                + RippleTrainSlope(r, age, lambda * _WaterRippleShort.x, speed * _WaterRippleShort.y, env * _WaterRippleShort.z);
                    grad += slope * (d / max(r, 1e-4));
                }
                return normalize(N - grad * (_WaterRippleShape.z * keep));
            }

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            #ifdef MC_WATER_SWELL
                float2 morph : TEXCOORD1;   // grid: half-span to the coarse neighbours on a LOD ring edge (0: none)
            #endif
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float eyeDepth : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            #ifdef MC_WATER_SWELL
                float2 planeRel : TEXCOORD5;   // body-relative plane metres
            #endif
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            #ifdef MC_WATER_SWELL
                // grid local X/Z = the body's tangent/bitangent (unit scale), so local xz + the grid's offset is the
                // body-relative plane position. A vertex on the fine side of a LOD ring edge takes the mean of its two
                // coarse neighbours (what the coarse triangle interpolates there): no cracks.
                float2 rel = input.positionOS.xz + _OceanGrid.xy;
                int itV = (int)_OceanParams2.x;
                float swell;
                if (any(input.morph != 0.0))
                    swell = 0.5 * (OceanSwellAt(rel + input.morph, itV) + OceanSwellAt(rel - input.morph, itV));
                else
                    swell = OceanSwellAt(rel, itV);
                o.positionWS += normalize(o.normalWS) * swell;
                o.planeRel = rel;
            #endif
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = input.uv;
                o.eyeDepth = -TransformWorldToView(o.positionWS).z;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            // The surface seen from below. nUp / Nup are the upward geometric and detail normals.
            half4 FragBelow(Varyings i, float3 nUp, float3 Nup, float3 t, float3 b, float cover)
            {
                float3 N = -Nup;
                float3 toCam = _WorldSpaceCameraPos - i.positionWS;
                float viewDist = length(toCam);
                float3 V = toCam / max(viewDist, 1e-4);
                float cosI = saturate(dot(V, N));
                float F = WaterFresnelFromBelow(cosI);

                // inside the Snell window: the scene above, bent by the normal (not where the offset lands on
                // something in front of the surface)
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float2 ruv = suv + float2(dot(Nup, t), dot(Nup, b)) * _RefractionStrength;
                if (LinearEyeDepth(SampleSceneDepth(ruv), _ZBufferParams) < i.eyeDepth) ruv = suv;
                float3 above = SampleSceneColor(ruv);

                // outside it (total internal reflection) the surface mirrors the water body, which seen far
                // enough is exactly the colour the underwater fog converges to at infinity (WaterDeepColor, the
                // same function, scatter colour and SH as WaterUnderwater.shader): the underside then blends
                // seamlessly into the distant water. Near the critical angle (cos 0.661 = 48.6 deg) the
                // reflection brightens a little, as real TIR does at the window's edge.
                float3 inWater = WaterInscatterColor(_ScatterColor.rgb, _Absorption.rgb, _Turbidity, nUp);
                float edge = saturate(1.0 - abs(cosI - 0.6614) / 0.12);
                float3 tir = inWater * (1.0 + _TirEdgeGlow * edge * edge);
                float3 col = lerp(above, tir, F);

                // the water between the camera and the surface: the fog quad does it when active
                if (_UnderwaterActive < 0.5)
                {
                    float3 T = WaterTransmittance(WaterExtinction(_Absorption.rgb, _Turbidity), viewDist);
                    col = col * T + inWater * (1.0 - T);
                }
                float rim = saturate((1.0 - i.uv.x) / _RimFade);
                return half4(col, rim * cover);
            }

            half4 Frag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float3 nGeo = normalize(i.normalWS);
                float3 t, b;
                WaterTangentFrame(nGeo, t, b);
                float2 planeUV = float2(dot(i.positionWS, t), dot(i.positionWS, b));
                // metres per pixel on the plane (before any clip), for the normal LOD
                float2 fwUV = fwidth(planeUV);
                float fwPx = max(fwUV.x, fwUV.y);
                float keepD = WaterNormalKeep(_NormalTiling * 0.25, fwPx);                // detail map: ~4 features per tile
                float keepR = WaterNormalKeep(max(_WaterRippleWave.x, 0.01), fwPx);       // ripples
                float cover = 1.0;
                float3 nSurf = nGeo;   // the surface the detail normal bends: flat, or the swell
            #ifdef MC_WATER_SWELL
                // the grid covers more than the body: clip it to the footprint first (before the costly normal)
                float2 fw2 = fwidth(i.planeRel);   // before the clip: metres per pixel on the plane
                float fwRel = max(fw2.x, fw2.y);
                float coverage = OceanMaskAt(i.planeRel).x;
                clip(coverage - 0.004);
                if (_WaterDepthOnly > 0.5) return half4(0, 0, 0, 0);   // ColorMask 0: depth only
                cover = saturate(coverage * 2.0);
                nSurf = OceanSwellNormal(i.planeRel, fwRel, (int)_OceanParams2.y, nGeo, t, b);   // stops at the footprint's limit
            #endif
                float3 N = WaterDetailNormal(TEXTURE2D_ARGS(_WaterDetailNormal, sampler_LinearRepeat), planeUV,
                                             _NormalTiling, _FlowSpeed, _NormalStrength * keepD, _Time.y, nSurf, t, b);
                N = ApplyRipples(N, nGeo, i.positionWS, keepR);
                // the slope variance the detail normal lost becomes roughness (alpha = perceptual^2)
                float sigmaLost2 = (_DetailSlopeRms * _NormalStrength) * (_DetailSlopeRms * _NormalStrength) * (1.0 - keepD * keepD);
                float alpha0 = _BaseRoughness * _BaseRoughness;
                float rough = sqrt(sqrt(alpha0 * alpha0 + 2.0 * sigmaLost2));   // perceptual
            #ifdef MC_WATER_SWELL
                bool below = _OceanView.z > 0.5;   // the CPU's camera side (Cull Front below, Back above)
            #else
                bool below = IS_FRONT_VFACE(face, false, true);   // flat: a back face is the surface from below
            #endif
                if (below) return FragBelow(i, nGeo, N, t, b, cover);

                float3 toCam = _WorldSpaceCameraPos - i.positionWS;
                float viewDist = length(toCam);
                float3 V = toCam / max(viewDist, 1e-4);
                float rayPerEye = viewDist / max(i.eyeDepth, 1e-4);   // metres of ray per metre of eye depth
                float cosView = saturate(dot(V, nGeo));

                // thickness under the unrefracted pixel: the shoreline
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float path0 = max(sceneEye - i.eyeDepth, 0.0) * rayPerEye;
                float shore = WaterShore(path0 * cosView, _ShoreFade);

                // refraction: offset by the normal, scaled down in thin water; rejected if it lands in front
                float2 offs = float2(dot(N, t), dot(N, b)) * _RefractionStrength * saturate(path0);
                float2 ruv = suv + offs;
                float refrEye = LinearEyeDepth(SampleSceneDepth(ruv), _ZBufferParams);
                if (refrEye < i.eyeDepth) { ruv = suv; refrEye = sceneEye; }
                float path = max(refrEye - i.eyeDepth, 0.0) * rayPerEye;
                float3 refracted = SampleSceneColor(ruv);

                // absorption + scatter. `path` is the ray's length BELOW the surface only (scene depth minus the
                // surface's eye depth), so clear water stays clear at the shore; no other opacity term. The
                // scatter light is not scaled down: with the clearer presets (1 - T) is small in the shallows,
                // so the noon sun does not wash the bed out.
                Light sun = GetMainLight();
                float3 T = WaterTransmittance(WaterExtinction(_Absorption.rgb, _Turbidity), path);
                float3 water = refracted * T + WaterInscatterColor(_ScatterColor.rgb, _Absorption.rgb, _Turbidity, nGeo) * (1.0 - T);
                // the shallow edge reads from a distance: a tint that fades out by 1.2 m of depth
                float depthV = path0 * cosView;   // the water's vertical thickness under this pixel
                water *= lerp(_ShallowTint.rgb, 1.0, smoothstep(0.0, 1.2, depthV));

                // point lights (a lantern underground): their highlight on the moving surface and the water they light
                float3 plSpec = 0.0, plIn = 0.0;
            #if defined(_ADDITIONAL_LIGHTS) || defined(_CLUSTER_LIGHT_LOOP)
                WaterPointLights(i.positionWS, N, nGeo, V, suv, max(rough, 0.03), plSpec, plIn);
                water += _LanternScatter.rgb * plIn * (1.0 - T);
            #endif

                // reflection: never below the horizon (a bent normal can tip the ray into the ground or flip it)
                float3 R = reflect(-V, N);
                float rUp = dot(R, nGeo);
                if (rUp < 0.02) R = normalize(R + nGeo * (0.02 - rUp));
                float3 probe = GlossyEnvironmentReflection(R, i.positionWS, rough, 1.0, suv) * (1.0 - _CaveDark);
                // the planar image blurred as much as the roughness spreads the lobe (its mips; mip 0 when smooth)
                // plus a slight blur with distance (~1 mip at 60 m): far reflections are never razor-sharp
                float planarLod = max(0.0, (rough - _BaseRoughness) * 16.0) + 0.5 + log2(1.0 + viewDist / 60.0);
                // distorted by the full surface normal (detail, ripples and swell), not scaled down by thin water
                float2 reflOffs = float2(dot(N - nGeo, t), dot(N - nGeo, b)) * _ReflectionDistort;
                float3 planar = SAMPLE_TEXTURE2D_LOD(_WaterReflectionTex, sampler_WaterTrilinearClamp, suv + reflOffs, planarLod).rgb;
                float3 refl = lerp(probe, planar, _PlanarWeight) * _ReflectionStrength;
                // Fresnel on the macro surface (flat or swell) plus a quarter of the detail, with roughness
                float3 nF = normalize(lerp(nSurf, N, 0.25));
                float F = WaterEnvFresnel(saturate(dot(nF, V)), rough);
                float3 H = normalize(sun.direction + V);
                float3 glint = (1.0 - _CaveDark) * sun.color * pow(saturate(dot(N, H)), 400.0) * 3.0 * _ReflectionStrength * step(0.0, dot(nGeo, sun.direction));

                float3 col = lerp(water, refl, F) + glint * shore;
                col += plSpec * shore;   // the lantern's glints (no Fresnel lerp: they are light, not the reflection)

                // foam line where the water is shallower than _Foam.y: two drifting noises, lapping in and out
                float foam = 0.0;
                if (_Foam.x > 0.0)
                {
                    float edge = 1.0 - smoothstep(0.01, _Foam.y, depthV);
                    float n1 = WaterValueNoise(planeUV * 2.3 + _Time.y * float2(0.13, 0.07));
                    float n2 = WaterValueNoise(planeUV * 5.7 - _Time.y * float2(0.05, 0.11));
                    float lap = 0.5 + 0.5 * sin(_Time.y * 1.3 + depthV * 30.0 + n1 * 3.0);
                    foam = edge * smoothstep(0.45, 0.8, n1 * 0.6 + n2 * 0.4 + lap * 0.35 * edge) * _Foam.x;
                    foam = saturate(foam);
                    float3 foamCol = 0.85 * WaterInscatterLight(nGeo) * (1.0 - _CaveDark) * (1.0 - _CaveDark);   // white, lit like the water's surface
                    col = lerp(col, foamCol, foam);
                }
                // waterfall impacts: aerated foam spreading out over the pool from where a fall lands - noise advected
                // outward (two phases half a cycle apart, cross-faded: no reset visible), dense at the foot, breaking up
                // with distance; lit by the sky (not underground) and by point lights (a lantern)
                float impact = 0.0;
                [loop] for (int k = 0; k < MC_WATER_IMPACTS; k++)
                {
                    float4 im = _WaterImpacts[k];
                    if (im.w <= 0.0) continue;
                    float2 dd = i.positionWS.xz - im.xz;
                    float rr = length(dd);
                    float r = rr / im.w;
                    if (r >= 1.0 || abs(i.positionWS.y - im.y) > 3.0) continue;
                    float str = _WaterImpactStrength[k];
                    float2 vdir = dd / max(rr, 1e-3);
                    const float T = 1.6;
                    float spd = 0.9 + 0.6 * str;
                    float ph0 = frac(_Time.y / T + k * 0.37), ph1 = frac(ph0 + 0.5);
                    float2 q0 = i.positionWS.xz - vdir * (spd * T * ph0) + k * 17.0;
                    float2 q1 = i.positionWS.xz - vdir * (spd * T * ph1) + k * 17.0 + 5.3;
                    float n0 = 0.6 * WaterValueNoise(q0 * 1.6) + 0.4 * WaterValueNoise(q0 * 4.3);
                    float n1 = 0.6 * WaterValueNoise(q1 * 1.6) + 0.4 * WaterValueNoise(q1 * 4.3);
                    float w0 = 1.0 - abs(1.0 - 2.0 * ph0);
                    float nz = lerp(n1, n0, w0);
                    float dens = pow(1.0 - r, 1.5) * saturate(str);
                    float patch = smoothstep(0.5 - 0.45 * dens, 0.95 - 0.3 * dens, nz) * saturate(dens * 2.0);   // wide ramps: soft
                    impact = max(impact, saturate(patch + saturate(1.0 - r * 4.0) * saturate(str)));
                }
                if (impact > 0.0 && !below)
                {
                    // soft white-grey, fine bubbles, never a hard black-and-white map: capped coverage, a grey floor
                    float bub = 0.8 + 0.2 * WaterValueNoise(i.positionWS.xz * 9.0 + _Time.y * 0.7);
                    impact = 0.85 * smoothstep(0.0, 1.0, impact) * bub;
                    float3 impactCol = (0.8 * WaterInscatterLight(nGeo) * (1.0 - _CaveDark) + 0.45 * plIn) * bub + 0.03;
                    col = lerp(col, impactCol, impact);
                    foam = max(foam, impact);
                }
                if (_WaterDebugView > 0.5)
                {
                    float3 dbg = _WaterDebugView < 1.5 ? F.xxx : _WaterDebugView < 2.5 ? rough.xxx : refl;
                    return half4(dbg, 1.0);
                }
                col = MixFogColor(col, unity_FogColor.rgb * (1.0 - _CaveDark), i.fogFactor);

                float rim = saturate((1.0 - i.uv.x) / _RimFade);
                return half4(col, max(shore, foam) * rim * cover);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
