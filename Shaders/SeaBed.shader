// The ground of GpuFloraLab's shore (GpuFloraLab.Sea.cs): beach and sea floor (sand with small ripples under water), the
// pond's mud, the dry grass of the dunes, and the boulders (_Stone 1: triplanar stone with weed and pale crust). Light is
// what GemsWater leaves of it: its caustics and its colour going down, taken as GemsGround.shader takes them.
//   vertex colour  r mud (else sand), g dry grass, a how much of this ground there is
//   _Edge 1        laid over the garden's own ground where a triangle is only partly beach: alpha blended, its edge broken
//                  up by the sand's own bumps (materials: _SrcBlend, _DstBlend, _ZWrite, _Offset)
Shader "MarchingCubes/SeaBed"
{
    Properties
    {
        _SandTex ("Sand", 2D) = "white" {}
        [Normal] _SandNormal ("Sand normal", 2D) = "bump" {}
        _MudTex ("Mud", 2D) = "gray" {}
        [Normal] _MudNormal ("Mud normal", 2D) = "bump" {}
        _DryTex ("Dry grass", 2D) = "gray" {}
        [Normal] _DryNormal ("Dry grass normal", 2D) = "bump" {}
        _StoneTex ("Stone", 2D) = "gray" {}
        [Normal] _StoneNormal ("Stone normal", 2D) = "bump" {}
        _SandTint ("Sand tint", Color) = (0.93, 0.89, 0.80, 1)
        _MudTint ("Mud tint", Color) = (0.62, 0.56, 0.46, 1)
        _DryTint ("Dry grass tint", Color) = (0.74, 0.80, 0.50, 1)
        _StoneTint ("Stone tint", Color) = (0.72, 0.70, 0.67, 1)
        _WeedTint ("Weed on stone", Color) = (0.20, 0.25, 0.11, 1)
        _Stone ("Stone (0 / 1)", Float) = 0
        _Edge ("Soft edge (0 / 1)", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst", Float) = 0
        _ZWrite ("ZWrite", Float) = 1
        _Offset ("Depth offset", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "WaterPlantCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _SandTint, _MudTint, _DryTint, _StoneTint, _WeedTint;
            float _Stone, _Edge, _SrcBlend, _DstBlend, _ZWrite, _Offset;
        CBUFFER_END

        struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; };
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Offset [_Offset], [_Offset]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Water/Gems/GemsCausticLight.hlsl"
            #include "Sky/SkyShadow.hlsl"

            TEXTURE2D(_SandTex); TEXTURE2D(_SandNormal); TEXTURE2D(_MudTex); TEXTURE2D(_MudNormal);
            TEXTURE2D(_DryTex); TEXTURE2D(_DryNormal); TEXTURE2D(_StoneTex); TEXTURE2D(_StoneNormal);
            SAMPLER(sampler_SandTex);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 color : TEXCOORD2;
                float fog : TEXCOORD3;
            };

            Varyings Vert(Attributes a)
            {
                Varyings o;
                o.posWS = TransformObjectToWorld(a.positionOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.normalWS = TransformObjectToWorldNormal(a.normalOS);
                o.color = a.color;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            float Slow(float2 p) { return GemsNoise(p + 9.0); }

            // One layer seen from above at two turned scales, mixed by a slow noise: no repeat to see. xy of the normal: slopes.
            void Layer(TEXTURE2D_PARAM(tex, s), TEXTURE2D(nrm), float2 p, float tile, float mixer, float bump, out half3 c, out float2 slope)
            {
                float2 u = p / tile, q = float2(0.7986 * p.x - 0.6018 * p.y, 0.6018 * p.x + 0.7986 * p.y) / (tile * 1.37) + 0.37;
                half3 a = SAMPLE_TEXTURE2D(tex, s, u).rgb, b = SAMPLE_TEXTURE2D(tex, s, q).rgb;
                float2 na = UnpackNormal(SAMPLE_TEXTURE2D(nrm, s, u)).xy, nb = UnpackNormal(SAMPLE_TEXTURE2D(nrm, s, q)).xy;
                nb = float2(0.7986 * nb.x + 0.6018 * nb.y, -0.6018 * nb.x + 0.7986 * nb.y);
                c = lerp(a, b, mixer);
                slope = lerp(na, nb, mixer) * bump;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 P = i.posWS, nG = normalize(i.normalWS), n;
                half3 c;
                half alpha = 1.0;
                float rough = 0.9, wave = 0.0;
                float3 ext, glow;
                float deep = SeaDepth(P, ext, glow);
                float mixer = smoothstep(0.3, 0.7, Slow(P.xz * 0.45)), big = Slow(P.xz * 0.07 + 5.0);
                [branch] if (_Stone > 0.5)
                {
                    float3 w = pow(abs(nG), 4.0);
                    w /= w.x + w.y + w.z;
                    const float k = 0.42;
                    c = SAMPLE_TEXTURE2D(_StoneTex, sampler_SandTex, P.zy * k).rgb * w.x + SAMPLE_TEXTURE2D(_StoneTex, sampler_SandTex, P.xz * k).rgb * w.y
                      + SAMPLE_TEXTURE2D(_StoneTex, sampler_SandTex, P.xy * k).rgb * w.z;
                    float2 nx = UnpackNormal(SAMPLE_TEXTURE2D(_StoneNormal, sampler_SandTex, P.zy * k)).xy, ny = UnpackNormal(SAMPLE_TEXTURE2D(_StoneNormal, sampler_SandTex, P.xz * k)).xy,
                           nz = UnpackNormal(SAMPLE_TEXTURE2D(_StoneNormal, sampler_SandTex, P.xy * k)).xy;
                    n = normalize(nG + float3(0, nx.y, nx.x) * w.x + float3(ny.x, 0, ny.y) * w.y + float3(nz.x, nz.y, 0) * w.z);
                    c *= _StoneTint.rgb * lerp(0.8, 1.15, big);
                    // thin weed where light falls, pink and pale crust in spots, both only where it is wet
                    float wetZone = smoothstep(-0.35, 0.25, _SeaLevels.x - P.y);
                    float m = Slow(P.xz * 2.1 + P.y * 1.3) * 0.6 + Slow(P.zx * 6.3 - P.y * 3.1) * 0.4;
                    c = lerp(c, _WeedTint.rgb * (0.6 + 0.8 * m), wetZone * smoothstep(0.42, 0.62, m + 0.22 * (n.y - 0.6)) * 0.8);
                    float crust = Slow(P.xy * 4.3 + P.z * 2.7) * Slow(P.zy * 9.1 + 3.0);
                    c = lerp(c, half3(0.42, 0.20, 0.22) * (0.7 + 0.6 * m), wetZone * smoothstep(0.42, 0.52, crust) * 0.6);
                    rough = 0.75;
                }
                else
                {
                    half3 cs, cm, cd;
                    float2 ss, sm, sd;
                    Layer(TEXTURE2D_ARGS(_SandTex, sampler_SandTex), _SandNormal, P.xz, 2.6, mixer, 0.8, cs, ss);
                    Layer(TEXTURE2D_ARGS(_MudTex, sampler_SandTex), _MudNormal, P.xz, 1.9, mixer, 0.9, cm, sm);
                    Layer(TEXTURE2D_ARGS(_DryTex, sampler_SandTex), _DryNormal, P.xz, 2.2, mixer, 0.9, cd, sd);
                    float bump = dot(cs, half3(0.3, 0.5, 0.2));
                    cs *= _SandTint.rgb * lerp(0.86, 1.10, big);
                    // ripples of the waves in the sand: ridges along the shore, wandering, in patches, small
                    float2 rp = P.xz + 0.55 * float2(Slow(P.xz * 0.8), Slow(P.zx * 0.8 + 11.0));
                    float phase = rp.y * 34.0 + 2.2 * sin(rp.x * 1.7) + 1.1 * sin(rp.x * 4.3), soft = saturate(1.6 - fwidth(phase));
                    float rip = smoothstep(0.15, 0.7, deep) * (1.0 - 0.6 * smoothstep(5.0, 11.0, deep)) * smoothstep(0.3, 0.6, Slow(P.xz * 0.21 + 3.0)) * soft * (1.0 - i.color.r);
                    wave = cos(phase) * rip;
                    ss.y += 0.34 * wave;
                    cs *= 1.0 + 0.09 * sin(phase) * rip;
                    // darker crumbs of weed and shell lie in the hollows
                    float crumbs = smoothstep(0.62, 0.8, Slow(P.xz * 5.1) * 0.55 + Slow(P.xz * 0.6 + 7.0) * 0.55) * smoothstep(-0.6, 0.3, deep);
                    cs = lerp(cs, half3(0.10, 0.085, 0.05), crumbs * 0.45);
                    cm *= _MudTint.rgb;
                    cd *= _DryTint.rgb * lerp(0.8, 1.1, big);
                    float g = smoothstep(bump * 0.6, bump * 0.6 + 0.4, i.color.g), m = i.color.r;
                    c = lerp(lerp(cs, cm, m), cd, g);
                    float2 slope = lerp(lerp(ss, sm, m), sd, g);
                    n = normalize(nG + float3(slope.x, 0, slope.y));
                    if (_Edge > 0.5) alpha = (half)smoothstep(bump * 0.6, bump * 0.6 + 0.4, i.color.a);
                }

                // dark where the waves reach (as GemsGround.shader), and by the pond
                float damp = 0.08 * Slow(P.xz * 1.3), wet = 0.0;
                [branch] if (_SeaLevels.z > 0.0)
                {
                    wet = 1.0 - smoothstep(0.15, 0.55, P.y - _SeaLevels.x + 2.5 * damp - 0.35 * _Stone * smoothstep(0.3, 0.7, Slow(P.xz * 0.9 + P.y)));
                    [flatten] if (_GemsGroundRect.z > 0.0) wet = max(wet, 1.0 - smoothstep(0.02, 0.22, P.y - GemsLevels(P.xz).x + damp));
                }
                c *= lerp(1.0, 0.5, wet);
                Light L;
                float4 sc = TransformWorldToShadowCoord(P);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                sc = ComputeScreenPos(TransformWorldToHClip(P));
                L = GetMainLight(sc);
            #else
                L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(sc))) L.shadowAttenuation = MainLightRealtimeShadow(sc);
            #endif
                float3 left, own;
                SeaLightAt(P, left, own);
                float3 sun = L.color * (L.shadowAttenuation * SkySunShadow(P)) * left * GemsCausticLight(P, nG, L.direction, -1.0);
                float3 V = GetWorldSpaceNormalizeViewDir(P), H = normalize(L.direction + V);
                float film = wet * (deep > 0.0 ? 0.0 : 1.0);        // wet sand shines in the air, not under water
                float spec = pow(saturate(dot(n, H)), lerp(20.0, 90.0, film)) * lerp(0.03, 0.35, film) * (1.0 - 0.5 * rough);
                float3 amb = max(SampleSH(n), 0.0) * left + own * (max(SampleSH(float3(0, 1, 0)), 0.0) + L.color * 0.35 * saturate(L.direction.y));
                float3 rgb = c * (sun * saturate(dot(n, L.direction)) + amb) + sun * spec * saturate(dot(n, L.direction) * 4.0);
                return half4(MixFog(rgb, i.fog), alpha);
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
            float3 _LightDirection, _LightPosition;
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings ShadowVert(Attributes a)
            {
                float3 p = TransformObjectToWorld(a.positionOS), n = TransformObjectToWorldNormal(a.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 d = normalize(_LightPosition - p);
            #else
                float3 d = _LightDirection;
            #endif
                Varyings o;
                o.positionCS = TransformWorldToHClip(ApplyShadowBias(p, n, d));
            #if UNITY_REVERSED_Z
                o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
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
            Varyings DepthVert(Attributes a) { Varyings o; o.positionCS = TransformWorldToHClip(TransformObjectToWorld(a.positionOS)); return o; }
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
            #include "DepthNormalsOut.hlsl"
            struct Varyings { float4 positionCS : SV_POSITION; half3 normalWS : TEXCOORD0; };
            Varyings NormVert(Attributes a)
            {
                Varyings o;
                o.positionCS = TransformWorldToHClip(TransformObjectToWorld(a.positionOS));
                o.normalWS = (half3)TransformObjectToWorldNormal(a.normalOS);
                return o;
            }
            half4 NormFrag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
    FallBack Off
}
