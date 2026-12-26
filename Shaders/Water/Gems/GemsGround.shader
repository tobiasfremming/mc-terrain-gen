// The ground of GemsWaterLab: sand by the water, grass above, rock where it is steep (or everywhere, _Rock = 1), wet stone along the streams. No textures.
// Under water the sun comes through the caustics of GemsCaustics.shader (GPU Gems 1, chapter 2): set 0 the sea, set 1 the pool, set 2 the plunge pool.
Shader "MarchingCubes/GemsGround"
{
    Properties
    {
        _Rock ("Rock only", Range(0, 1)) = 0
        _Paint ("A colour of its own (a = how much)", Color) = (1, 1, 1, 0)
        [NoScaleOffset] _LandMap ("The land seen from above: stone, height of the nearest water, height before digging", 2D) = "black" {}
        _LandRect ("Its corner (xz), 1 / its side, 1 = use it", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../../DepthNormalsOut.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _Rock;
            float4 _Paint;
            float4 _LandRect;
        CBUFFER_END
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; float2 dug : TEXCOORD1; };   // uv.x stone, uv.y height of the nearest stream or pool; dug.x 0..1. The terrain's chunks have neither: for them it is in _LandMap
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float fog : TEXCOORD2; float3 wet : TEXCOORD3; };
        Varyings Vert(Attributes v)
        {
            Varyings o;
            o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(v.normalOS);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.wet = float3(v.uv, v.dug.x);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "GemsWaves.hlsl"
            #include "GemsStill.hlsl"
            #include "GemsCausticLight.hlsl"

            TEXTURE2D(_LandMap); SAMPLER(sampler_LandMap);

            #define Noise GemsNoise

            float3 Caustics(float3 p, float3 N, float3 sunDir) { return GemsCausticLight(p, N, sunDir, -1.0); }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 p = i.positionWS, N = normalize(i.normalWS);
                float n = Noise(p.xz * 0.35) * 0.5 + Noise(p.xz * 1.3) * 0.3 + Noise(p.xz * 5.0 + p.y * 3.0) * 0.2;
                [branch] if (_LandRect.w > 0.5) { float3 land = SAMPLE_TEXTURE2D_LOD(_LandMap, sampler_LandMap, (p.xz - _LandRect.xy) * _LandRect.z, 0).xyz; i.wet = float3(land.xy, saturate((land.z - p.y - 0.12) * 4.0)); }
                float3 sand = lerp(float3(0.42, 0.33, 0.21), float3(0.55, 0.45, 0.30), n);
                float3 grass = lerp(float3(0.07, 0.11, 0.03), float3(0.14, 0.18, 0.05), n);
                float3 rock = lerp(float3(0.10, 0.095, 0.09), float3(0.26, 0.24, 0.22), n);
                float3 c = lerp(sand, grass, smoothstep(1.6, 2.6, p.y + n));
                c = lerp(c, rock, max(max(_Rock, smoothstep(0.80, 0.65, N.y)), smoothstep(0.35, 0.65, i.wet.x + 0.5 * (n - 0.5))));
                float dug = i.wet.z * (1.0 - smoothstep(0.35, 0.65, i.wet.x)); c = lerp(c, lerp(float3(0.13, 0.085, 0.05), float3(0.27, 0.19, 0.12), n), dug * step(_Rock, 0.5) * smoothstep(1.2, 2.2, p.y + 1.5 * dug + n)); c *= 1.0 - 0.28 * dug * step(_Rock, 0.5) * smoothstep(2.2, 1.2, p.y + 1.5 * dug + n); c = lerp(c, _Paint.rgb, _Paint.a);   // sand dug or washed open is darker
                float dry = min(smoothstep(0.15, 0.55, p.y + 0.2 * n - 0.35 * _Rock * smoothstep(0.3, 0.7, Noise(p.xz * 0.9 + p.y))), lerp(1.0, smoothstep(0.05, 0.4, p.y - i.wet.y + 0.2 * n), smoothstep(0.05, 0.6, i.wet.x)));
                float wets, share_; float2 run_; bool above_ = GemsUnderAbove(p, wets, run_, share_); float dug_ = smoothstep(0.02, 0.22, p.y - GemsLevels(p.xz).x + 0.08 * n); if (above_) dug_ = lerp(dug_, smoothstep(0.02, 0.22, p.y - wets + 0.08 * n), smoothstep(0.0, 0.8, share_)); dry = min(dry, dug_);   // and where dug ground has let it in
                c *= lerp(0.5, 1.0, dry);   // wet where the waves and the streams reach
                Light sun = GetMainLight(TransformWorldToShadowCoord(p));
                c *= SampleSH(N) + sun.color * (sun.shadowAttenuation * saturate(dot(N, sun.direction)) * Caustics(p, N, sun.direction));
                return half4(MixFog(c, i.fog), 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex VertShadow
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 VertShadow(Attributes v) : SV_POSITION
            {
                float4 cs = TransformWorldToHClip(ApplyShadowBias(TransformObjectToWorld(v.positionOS.xyz), TransformObjectToWorldNormal(v.normalOS), _LightDirection));
                return ApplyShadowClamping(cs);
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 Frag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
