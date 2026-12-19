// The water field's surface (WaterFieldSurfaceRenderer): one quad per cell-layer of the drawn square, drawn
// procedurally (Graphics.RenderPrimitives, no mesh, no readback). Its corners come from the corner pass
// (WaterFieldCorners.compute: mean surface of the linked wet cells around each grid vertex; dry corners sink under the
// floor), so neighbouring quads share their corners: a smooth, continuous sheet, not tiles.
//   shore     a dry corner sinks just under the terrain and the terrain cuts the water at the contact line; inside a
//             quad the dry corner is clamped to [lowest wet corner - 5 cm, lowest wet corner] (CSCorners), so the sheet
//             never climbs a bank nor skirts down to a low floor; alpha also fades by wet/dry coverage (the plate ends
//             halfway between a wet and a dry cell) and over the last 16 m of the draw square.
//             Alpha by depth (interpolated from the corners): 0 under 1 cm, 1 from 3 cm; times Water.shader's
//             shoreline fade on the view ray's thickness (depth texture) for a soft contact line.
//   look      Water.shader's, through its includes (WaterCommon.hlsl, WaterLight.hlsl): Beer-Lambert absorption over
//             the ray's path below the surface (_CameraDepthTexture), refraction (_CameraOpaqueTexture), scatter,
//             shallow tint, the reflection probe mixed by the roughness-aware Fresnel (WaterEnvFresnel), sun glint.
//   flow      two-phase flow-map normals: the detail normal advected by the field velocity (interpolated from the
//             corners), two phases half a cycle apart cross-faded, the phase offset by noise so no global pulse.
//             Roughness rises with speed; foam / whitewater from the Froude number Fr = |v| / sqrt(g d): calm below
//             0.5, rapids above 1.
//   standing  every flow term (the thin-stream lift, film, minimum path and bed darkening; the advection, normal
//             strength, roughness, glint and whitewater) uses the velocity times WFFlowing: a sloped surface AND moving
//             water. Standing water (a lake, a pool, its through-flow jet) has a flat surface, so it never takes the
//             stream look; only the calm drift (_FlowSpeed) moves its normals (2026-12-19 stream-look diagnosis 1.1-1.2).
//   ripples   WaterRipples.hlsl, the bodies' ripples (Water.shader): the 32 transient WaterRipples sources (a wader, a drip,
//             a dig) and the field's steady sources (WaterFieldRipples: where a stream enters standing water, where a
//             fall lands in a pool) bend the normal, in caves and under the sky, from above and below; each source only
//             on the layer it was born on (within MC_RIPPLE_LAYER_DY of its surface), faded out with the pixel footprint.
//   caves     layers without the Sky flag get no sky, probe, sun or glint: only WaterPointLights (the lantern) and a
//             dim ambient (_CaveAmbient).
//   from below Cull Off; the quads wind clockwise seen from BELOW (corner 0 -> 1 -> 2 is +x then +z: the front face is the
//             underside), so a front face whose normal points away from the camera is the surface seen from under the
//             water: Water.shader's FragBelow - normal flipped, the Snell window (the scene above, refracted, inside
//             48.6 deg; Fresnel from inside) and total internal reflection (the water's in-scattered colour, a faint
//             glow near the critical angle) outside it. The water between the camera and the surface is the underwater
//             fog's (WaterUnderwater, fed by WaterFieldUnderwater) when it is active, else absorbed here.
// The DepthNormals pass is the project rule (DepthNormalsOut.hlsl); the shader is transparent, so URP's opaque
// DepthNormals prepass never draws it: the water does not occlude SSAO or the depth texture.
Shader "MarchingCubes/Water/FieldSurface"
{
    Properties
    {
        _Absorption ("Absorption per metre (RGB)", Vector) = (0.35, 0.08, 0.05, 0)
        _ScatterColor ("Scatter colour", Color) = (0.04, 0.16, 0.18, 1)
        _Turbidity ("Turbidity (rgb particle colour, w per metre)", Vector) = (0.1, 0.2, 0.14, 0.05)
        _ShallowTint ("Shallow tint (linear multiplier)", Color) = (1, 1, 1, 1)
        _NormalStrength ("Normal strength", Range(0, 2)) = 0.35
        _NormalTiling ("Normal tiling (m)", Range(0.5, 50)) = 4
        _FlowSpeed ("Calm drift (m/s)", Range(0, 2)) = 0.1
        _FlowCycle ("Flow-map cycle (s)", Range(0.2, 5)) = 1.2
        _ReflectionStrength ("Reflection strength", Range(0, 1.5)) = 1
        _RefractionStrength ("Refraction strength", Range(0, 0.1)) = 0.025
        _ShoreFade ("Shore fade (m of ray thickness)", Range(0.005, 2)) = 0.15
        _BaseRoughness ("Base perceptual roughness", Range(0.01, 0.5)) = 0.08
        _SpeedRoughness ("Roughness added at 3 m/s", Range(0, 0.5)) = 0.15
        _DetailSlopeRms ("RMS slope of the detail normal per unit strength", Range(0, 0.5)) = 0.075
        _Foam ("Whitewater strength", Range(0, 1)) = 0.9
        _CaveAmbient ("Cave ambient (no sky)", Range(0, 0.2)) = 0.02
        _TirEdgeGlow ("TIR edge glow (from below)", Range(0, 1)) = 0.25
        _LanternScatter ("Point-light scatter colour", Color) = (0.04, 0.16, 0.18, 1)
        _WaterDetailNormal ("Detail normal (RGB = n*0.5+0.5, linear)", 2D) = "bump" {}
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        struct WFCorner { float height; float depth; uint vel; uint grad; };

        StructuredBuffer<uint> _Flags;          // 1 valid, 2 drain, 4 open sky
        StructuredBuffer<WFCorner> _Corners;    // WaterFieldCorners: 4 per local cell-layer
        uint _N, _L, _I0, _J0, _W;
        float _Cell, _WetDepth;
        float3 _Origin;

        float _ThinMinPath, _ThinBed, _ThinSpeedFull;   // thin-water look (tunables on WaterFieldSurfaceRenderer; the lift is the corner pass's)
        float _ThinSlopeLo, _ThinSlopeHi;                          // the surface slope over which water counts as flowing

        float2 WFUnpack(uint u) { return float2(f16tof32(u & 0xffffu), f16tof32(u >> 16)); }

        // "Flowing": a sloped surface AND moving water, 0..1 (mirror: WaterFieldSurfaceRenderer.ThinFlow). Standing water
        // (lakes, pools, the through-flow jet across them) has |grad| ~ 0, so it gets none of the stream look.
        float WFFlowing(float2 grad, float speed)
        {
            return smoothstep(_ThinSlopeLo, max(_ThinSlopeHi, _ThinSlopeLo + 1e-4), length(grad)) * saturate(speed / max(_ThinSpeedFull, 1e-4));
        }

        struct WFVertex
        {
            bool live;
            float3 positionWS;
            float4 data;   // depth, sky, velocity xz
            float2 grad;   // surface dh/dx, dh/dz
            float cover;   // 1 at a wet corner, 0 at a dry one (interpolated: wet/dry coverage of the quad)
        };

        // Vertex vid of the procedural grid: quad q = vid / 6 (local cell-layer). The quad's diagonal is chosen per quad:
        // corners (0,1,2) (2,1,3), or (0,1,3) (0,3,2) when the wet corners lie on the 0-3 diagonal, so a stream running
        // along x = z keeps a continuous edge instead of cutting off two corner triangles (same winding both ways).
        WFVertex WFBuild(uint vid)
        {
            WFVertex o = (WFVertex)0;
            uint q = vid / 6;
            static const uint CORNER_A[6] = { 0, 1, 2, 2, 1, 3 };
            static const uint CORNER_B[6] = { 0, 1, 3, 0, 3, 2 };
            uint c = q / _L, l = q % _L;
            uint i = _I0 + c % _W, j = _J0 + c / _W;
            if (i >= _N || j >= _N) return o;
            uint id = (j * _N + i) * _L + l;
            uint flags = _Flags[id];
            if ((flags & 1u) == 0) return o;
            WFCorner cs[4] = { _Corners[q * 4], _Corners[q * 4 + 1], _Corners[q * 4 + 2], _Corners[q * 4 + 3] };
            float dMax = -1e30;
            [unroll] for (int m = 0; m < 4; m++) dMax = max(dMax, cs[m].depth);
            if (dMax <= _WetDepth) return o;   // nothing of this quad is drawn as water
            float w03 = (cs[0].depth > 0.0 ? 1.0 : 0.0) + (cs[3].depth > 0.0 ? 1.0 : 0.0);
            float w12 = (cs[1].depth > 0.0 ? 1.0 : 0.0) + (cs[2].depth > 0.0 ? 1.0 : 0.0);
            uint k = w03 > w12 ? CORNER_B[vid % 6] : CORNER_A[vid % 6];
            WFCorner me = cs[k];
            // the corner pass did it all: the thin lift (flowing thin water, before the clamp), the dry clamp, and one
            // shared height per dry vertex (CSShareDry)
            float y = me.height;
            float2 g = WFUnpack(me.grad);
            float2 xz = (float2(i + (k & 1u), j + (k >> 1)) * _Cell) + _Origin.xz;
            o.positionWS = float3(xz.x, y, xz.y);
            o.data = float4(me.depth, (flags & 4u) ? 1.0 : 0.0, WFUnpack(me.vel));
            o.grad = g;
            o.cover = me.depth > 0.0 ? 1.0 : 0.0;
            o.live = true;
            return o;
        }

        // 0 under 1 cm of water, 1 from 3 cm.
        float WFDepthAlpha(float depth) { return saturate((depth - _WetDepth) / 0.02); }

        // Thin-water opacity: a film of 1-4 cm is drawn from its sim depth, not from the gap to the mesh; fades out for
        // deep water, where the shore fade governs (mirror: WaterFieldSurfaceRenderer.ThinAlpha).
        float WFThinAlpha(float depth)
        {
            return saturate((depth - 0.01) / 0.03) * (1.0 - smoothstep(0.15, 0.35, depth));
        }
        // Alpha factors (one function each; Task 4's thin-water opacity multiplies in beside them).
        // Wet/dry coverage: the plate ends softly halfway between a wet and a dry cell centre (mirror: WaterFieldSurfaceRenderer.CoverAlpha).
        float WFCoverAlpha(float cover) { return smoothstep(0.35, 0.65, cover); }
        // Draw-square edge: fades over the last 16 m (mirror: WaterFieldSurfaceRenderer.EdgeFade), centred on the camera
        // (not on the cell grid: the band would jump a cell as the camera crosses one).
        float4 _DrawSquare;   // centre xz (the camera), half side (one cell inside the drawn square), fade width
        float WFEdgeFade(float2 xz)
        {
            float d = max(abs(xz.x - _DrawSquare.x), abs(xz.y - _DrawSquare.y));
            return 1.0 - smoothstep(_DrawSquare.z - _DrawSquare.w, _DrawSquare.z, d);
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "../WaterCommon.hlsl"
            #include "../WaterLight.hlsl"
            #define MC_RIPPLE_LAYER_DY 0.75   // a ripple source this far above / below the pixel is on another layer
            #include "../WaterRipples.hlsl"

            float4 _Absorption, _ScatterColor, _Turbidity, _ShallowTint, _LanternScatter;
            float _NormalStrength, _NormalTiling, _FlowSpeed, _FlowCycle, _ReflectionStrength, _RefractionStrength;
            float _ShoreFade, _BaseRoughness, _SpeedRoughness, _DetailSlopeRms, _Foam, _CaveAmbient, _TirEdgeGlow;
            float _UnderwaterActive;   // global (WaterSystem / WaterFieldUnderwater): 1 while the camera is under water, its fog absorbs the path
            TEXTURE2D(_WaterDetailNormal);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 data : TEXCOORD1;       // depth, sky, velocity xz
                float2 grad : TEXCOORD2;
                float eyeDepth : TEXCOORD3;
                float fogFactor : TEXCOORD4;
                float cover : TEXCOORD5;
            };

            Varyings Vert(uint vid : SV_VertexID)
            {
                Varyings o = (Varyings)0;
                WFVertex v = WFBuild(vid);
                if (!v.live) { o.positionCS = float4(0, 0, -2, 1); return o; }
                o.positionWS = v.positionWS;
                o.data = v.data;
                o.grad = v.grad;
                o.cover = v.cover;
                o.positionCS = TransformWorldToHClip(v.positionWS);
                o.eyeDepth = -TransformWorldToView(v.positionWS).z;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            // Two-phase flow map: the detail normal advected by vel (m/s), phases half a cycle apart, cross-faded so
            // the reset of one is hidden by the other; the phase is offset by noise (no pulse over the whole lake).
            // Also returns the advected noise of the same phases (whitewater pattern).
            float3 FlowNormal(float2 xz, float2 vel, float strength, float3 n, float3 t, float3 b, out float foamNoise)
            {
                float jitter = WaterValueNoise(xz * 0.21);
                float ph0 = frac(_Time.y / _FlowCycle + jitter), ph1 = frac(ph0 + 0.5);
                float w0 = 1.0 - abs(1.0 - 2.0 * ph0);   // ph0's weight: 0 where it resets
                float2 adv0 = vel * (ph0 * _FlowCycle), adv1 = vel * (ph1 * _FlowCycle);
                float3 n0 = WaterDetailNormal(TEXTURE2D_ARGS(_WaterDetailNormal, sampler_LinearRepeat), xz - adv0,
                                              _NormalTiling, _FlowSpeed, strength, _Time.y, n, t, b);
                float3 n1 = WaterDetailNormal(TEXTURE2D_ARGS(_WaterDetailNormal, sampler_LinearRepeat), xz - adv1 + _NormalTiling * 0.5,
                                              _NormalTiling, _FlowSpeed, strength, _Time.y, n, t, b);
                float f0 = 0.6 * WaterValueNoise((xz - adv0) * 1.7) + 0.4 * WaterValueNoise((xz - adv0) * 4.1);
                float f1 = 0.6 * WaterValueNoise((xz - adv1) * 1.7 + 7.3) + 0.4 * WaterValueNoise((xz - adv1) * 4.1 + 3.1);
                foamNoise = lerp(f1, f0, w0);
                return normalize(lerp(n1, n0, w0));
            }

            // The surface seen from below (Water.shader FragBelow). nUp / Nup: the upward geometric and detail normals.
            half4 FragBelow(Varyings i, float3 nUp, float3 Nup, float3 t, float3 b, float sky, float wetA)
            {
                float3 N = -Nup;
                float3 toCam = _WorldSpaceCameraPos - i.positionWS;
                float viewDist = length(toCam);
                float3 V = toCam / max(viewDist, 1e-4);
                float cosI = saturate(dot(V, N));
                float F = WaterFresnelFromBelow(cosI);

                // inside the Snell window: the scene above, bent by the normal (not where the offset lands in front)
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float2 ruv = suv + float2(dot(Nup, t), dot(Nup, b)) * _RefractionStrength;
                if (LinearEyeDepth(SampleSceneDepth(ruv), _ZBufferParams) < i.eyeDepth) ruv = suv;
                float3 above = SampleSceneColor(ruv);

                // outside it: total internal reflection mirrors the water body, i.e. its in-scattered colour (the colour
                // the underwater fog converges to), a little brighter near the critical angle (cos 0.661 = 48.6 deg)
                float3 share = _Turbidity.w / max(_Absorption.rgb + _Turbidity.w, 1e-4);
                float3 scatterCol = lerp(_ScatterColor.rgb, _Turbidity.rgb, share);
                float3 inWater = scatterCol * (sky > 0.5 ? WaterInscatterLight(nUp) : _CaveAmbient.xxx);
                float edge = saturate(1.0 - abs(cosI - 0.6614) / 0.12);
                float3 tir = inWater * (1.0 + _TirEdgeGlow * edge * edge);
                float3 col = lerp(above, tir, F);

                // the water between the camera and the surface: the fog quad does it when active
                if (_UnderwaterActive < 0.5)
                {
                    float3 T = WaterTransmittance(WaterExtinction(_Absorption.rgb, _Turbidity), viewDist);
                    col = col * T + inWater * (1.0 - T);
                }
                return half4(col, wetA);
            }

            half4 Frag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float depth = i.data.x;
                float wetA = WFDepthAlpha(depth) * WFCoverAlpha(i.cover) * WFEdgeFade(i.positionWS.xz);
                clip(wetA - 0.002);
                float sky = i.data.y > 0.5 ? 1.0 : 0.0;
                // the flow look only where the water flows (a sloped surface): standing water keeps the calm drift
                float flowing = WFFlowing(i.grad, length(i.data.zw));
                float2 vel = i.data.zw * flowing;
                float speed = length(vel);

                float3 nGeo = normalize(float3(-i.grad.x, 1.0, -i.grad.y));
                float3 t, b;
                WaterTangentFrame(nGeo, t, b);
                float2 xz = i.positionWS.xz;
                float2 fwUV = fwidth(xz);
                float fwPx = max(fwUV.x, fwUV.y);
                float keepD = WaterNormalKeep(_NormalTiling * 0.25, fwPx);
                float strength = _NormalStrength * (1.0 + 0.6 * saturate(speed / 2.0));
                float foamNoise;
                float3 N = FlowNormal(xz, vel, strength * keepD, nGeo, t, b, foamNoise);
                // ripples: the transient sources and the field's inflows / fall feet (none once a crest is under ~2 pixels)
                float keepR = WaterNormalKeep(max(_WaterRippleWave.x, 0.01), fwPx);
                if (_WaterRippleShape.w > 0.0 && keepR > 0.0)
                {
                    float3 rg = WaterRippleGrad(i.positionWS, nGeo) + WaterSteadyRippleGrad(i.positionWS);
                    N = normalize(N - rg * (_WaterRippleShape.z * keepR));
                }
                // from below: the front face (the underside), with the camera on the normal's far side (the guard keeps
                // the surface's own look if the winding were ever flipped)
                if (IS_FRONT_VFACE(face, true, false) && dot(_WorldSpaceCameraPos - i.positionWS, nGeo) < 0.0)
                    return FragBelow(i, nGeo, N, t, b, sky, wetA);
                float sigmaLost2 = (_DetailSlopeRms * strength) * (_DetailSlopeRms * strength) * (1.0 - keepD * keepD);
                float alpha0 = _BaseRoughness * _BaseRoughness;
                float rough = sqrt(sqrt(alpha0 * alpha0 + 2.0 * sigmaLost2));
                rough = saturate(rough + _SpeedRoughness * saturate(speed / 3.0));

                float3 toCam = _WorldSpaceCameraPos - i.positionWS;
                float viewDist = length(toCam);
                float3 V = toCam / max(viewDist, 1e-4);
                float rayPerEye = viewDist / max(i.eyeDepth, 1e-4);
                float cosView = saturate(abs(dot(V, nGeo)));

                // the ray's thickness under the unrefracted pixel: the soft contact line
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float path0 = max(sceneEye - i.eyeDepth, 0.0) * rayPerEye;
                float thinA = WFThinAlpha(depth) * flowing;   // streams only (mirror: ThinAlpha / ThinFlow)
                float shore = max(WaterShore(path0 * cosView, _ShoreFade), thinA);

                // refraction: offset by the normal, scaled down in thin water; rejected if it lands in front
                float2 offs = float2(dot(N, t), dot(N, b)) * _RefractionStrength * saturate(path0);
                float2 ruv = suv + offs;
                float refrEye = LinearEyeDepth(SampleSceneDepth(ruv), _ZBufferParams);
                if (refrEye < i.eyeDepth) { ruv = suv; refrEye = sceneEye; }
                float path = max(max(refrEye - i.eyeDepth, 0.0) * rayPerEye, _ThinMinPath * thinA);   // thin water: a minimum light path
                float3 refracted = SampleSceneColor(ruv) * lerp(1.0, _ThinBed, thinA);   // thin water darkens its bed like a lake

                // absorption + scatter (open sky: sun + ambient; a cave: the dim ambient only, plus the lantern below)
                Light sun = GetMainLight();
                float3 ext = WaterExtinction(_Absorption.rgb, _Turbidity);
                float3 T = WaterTransmittance(ext, path);
                float3 share = _Turbidity.w / max(_Absorption.rgb + _Turbidity.w, 1e-4);
                float3 scatterCol = lerp(_ScatterColor.rgb, _Turbidity.rgb, share);
                float3 inLight = sky > 0.5 ? WaterInscatterLight(nGeo) : _CaveAmbient.xxx;
                float3 water = refracted * T + scatterCol * inLight * (1.0 - T);
                float depthV = path0 * cosView;
                water *= lerp(_ShallowTint.rgb, 1.0, smoothstep(0.0, 1.2, depthV));

                float3 plSpec = 0.0, plIn = 0.0;
            #if defined(_ADDITIONAL_LIGHTS) || defined(_CLUSTER_LIGHT_LOOP)
                WaterPointLights(i.positionWS, N, nGeo, V, suv, max(rough, 0.03), plSpec, plIn);
                water += _LanternScatter.rgb * plIn * (1.0 - T);
            #endif

                // reflection: the probe under open sky (never below the horizon), the dim cave otherwise
                float3 R = reflect(-V, N);
                float rUp = dot(R, nGeo);
                if (rUp < 0.02) R = normalize(R + nGeo * (0.02 - rUp));
                float3 refl = sky > 0.5 ? GlossyEnvironmentReflection(R, i.positionWS, rough, 1.0, suv) * _ReflectionStrength
                                        : _CaveAmbient.xxx * scatterCol;
                float3 nF = normalize(lerp(nGeo, N, 0.25));
                float F = WaterEnvFresnel(saturate(dot(nF, V)), rough);
                float3 H = normalize(sun.direction + V);
                float glintPow = lerp(400.0, 60.0, saturate(speed / 3.0));
                float3 glint = sky * sun.color * pow(saturate(dot(N, H)), glintPow) * 3.0 * _ReflectionStrength * step(0.0, dot(nGeo, sun.direction));

                float3 col = lerp(water, refl, F) + (glint + plSpec) * shore;

                // whitewater from the Froude number: calm below 0.5, rapids above 1 (and denser with speed)
                float Fr = speed / sqrt(9.81 * max(depth, 0.01));
                float rapids = smoothstep(0.5, 1.0, Fr) * saturate(0.35 + speed / 2.0);
                float foam = _Foam * rapids * smoothstep(0.55 - 0.3 * rapids, 0.9 - 0.25 * rapids, foamNoise);
                float3 foamCol = 0.85 * (sky > 0.5 ? WaterInscatterLight(nGeo) : _CaveAmbient.xxx) + 0.5 * plIn;
                col = lerp(col, foamCol, foam);

                col = MixFogColor(col, unity_FogColor.rgb * sky, i.fogFactor);
                return half4(col, max(shore, foam) * wetA);
            }
            ENDHLSL
        }

        // Project rule: every shader has a DepthNormals pass (see DepthNormalsOut.hlsl). Transparent queue: URP's
        // opaque prepass skips it, so in practice it never draws.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../../DepthNormalsOut.hlsl"

            struct DNVaryings { float4 positionCS : SV_POSITION; float depth : TEXCOORD0; float2 grad : TEXCOORD1; };

            DNVaryings DNVert(uint vid : SV_VertexID)
            {
                DNVaryings o = (DNVaryings)0;
                WFVertex v = WFBuild(vid);
                if (!v.live) { o.positionCS = float4(0, 0, -2, 1); return o; }
                o.depth = v.data.x;
                o.grad = v.grad;
                o.positionCS = TransformWorldToHClip(v.positionWS);
                return o;
            }

            half4 DNFrag(DNVaryings i) : SV_Target
            {
                clip(WFDepthAlpha(i.depth) - 0.5);
                return MC_DepthNormalsOut(normalize(float3(-i.grad.x, 1.0, -i.grad.y)));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
