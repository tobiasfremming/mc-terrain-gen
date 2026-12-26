// Things that break (Scripts/Break): a look out of the place in the whole part, so that pieces carry on the pattern of what they came from.
// TEXCOORD0: xyz the place in the part (m), w 1 a fresh broken face. COLOR: r 1 on a crack, g how near to breaking.
Shader "MarchingCubes/Break"
{
    Properties
    {
        _Tint("Tint", Color) = (0.46, 0.45, 0.43, 1)
        _Kind("Kind (BreakLookKind)", Float) = 0
        [NoScaleOffset] _Map("Stone or wood (sRGB)", 2D) = "grey" {}
        [NoScaleOffset] [Normal] _MapNormal("Normal", 2D) = "bump" {}
        _MapTile("Tile (m)", Float) = 1.3
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Tint; float _Kind, _MapTile; float4 _Hit[6], _HitWay[6], _HitPlan[6]; float _HitCount;
        CBUFFER_END
        float _BreakShowLoad;
        struct A { float3 p : POSITION; float3 n : NORMAL; half4 c : COLOR; float4 rest : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "BreakLook.hlsl"
            TEXTURE2D(_Map); SAMPLER(sampler_Map); TEXTURE2D(_MapNormal); SAMPLER(sampler_MapNormal);

            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; half4 c : TEXCOORD2; float4 rest : TEXCOORD3; float3 no : TEXCOORD4; float fog : TEXCOORD5; };
            V Vert(A i) { UNITY_SETUP_INSTANCE_ID(i); V o; o.ws = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.no = i.n; o.c = i.c; o.rest = i.rest; o.fog = ComputeFogFactor(o.pos.z); return o; }

            half4 Frag(V i) : SV_Target
            {
                float3 n = normalize(i.n), no = normalize(i.no), p = i.rest.xyz, a = abs(no); int kind = (int)(_Kind + 0.5); bool wood = kind == 4; float3 w = pow(a, 6.0); w /= w.x + w.y + w.z;
                // wood: the picture's grain is upright, the part's is x
                float2 ux = (wood ? p.zy : p.zy) / _MapTile, uy = (wood ? p.zx : p.xz) / _MapTile, uz = (wood ? p.yx : p.xy) / _MapTile; float3 tex = SAMPLE_TEXTURE2D(_Map, sampler_Map, ux).rgb * w.x + SAMPLE_TEXTURE2D(_Map, sampler_Map, uy).rgb * w.y + SAMPLE_TEXTURE2D(_Map, sampler_Map, uz).rgb * w.z;
                BreakSkin s = BreakLook(kind, p, no, saturate(i.rest.w), _Tint.rgb, tex, wood ? 0.13 : 0.075);
                // the height of joints and grain, and the picture's normal, tilt the light
                float3 dx = ddx(i.ws), dy = ddy(i.ws), r1 = cross(dy, n), r2 = cross(n, dx); float det = dot(dx, r1), pixel = length(fwidth(p)); float fade = saturate(1.5 - 120.0 * pixel); float hx = ddx(s.height), hy = ddy(s.height); n = normalize(abs(det) * n - fade * 0.8 * sign(det) * (hx * r1 + hy * r2) + 1e-12);
                if (kind == 0 || kind == 1 || wood && i.rest.w < 0.5) { float3 tn = UnpackNormalScale(SAMPLE_TEXTURE2D(_MapNormal, sampler_MapNormal, a.z > max(a.x, a.y) ? uz : a.x > a.y ? ux : uy), 0.7); float3 e = a.z > max(a.x, a.y) ? float3(1, 0, 0) : float3(0, 0, 1), t = TransformObjectToWorldDir(e), b = cross(n, t); n = normalize(n * tn.z + t * tn.x + b * tn.y); }
                float crack = smoothstep(0.86, 0.955, i.c.r + 0.06 * (BreakNoise(p * 60.0) - 0.5)) * step(0.02, i.c.r); float2 struck = BreakStruck(p, pixel) * (1.0 - smoothstep(0.2, 0.6, i.rest.w));      // not on what was inside until now
                crack = max(crack, struck.y); s.albedo = lerp(s.albedo, wood ? s.albedo * 0.45 : saturate(lerp(s.albedo, dot(s.albedo, 0.333), 0.6) * 1.7 + 0.06) * lerp(0.75, 1.1, BreakNoise(p * 160.0)), 0.85 * struck.x); s.albedo *= 1.0 - 0.88 * crack; s.smooth *= 1.0 - crack;

                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws); d.shadowCoord = TransformWorldToShadowCoord(i.ws);
                d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.pos); d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData o = (SurfaceData)0; o.albedo = lerp(saturate(s.albedo), 0.55 * BreakHeat(saturate(i.c.g)), 0.85 * _BreakShowLoad); o.smoothness = s.smooth; o.metallic = s.metal * (1.0 - _BreakShowLoad); o.occlusion = 1.0 - 0.6 * crack; o.alpha = 1.0;
                half4 c = UniversalFragmentPBR(d, o); c.rgb = MixFog(c.rgb, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(c.rgb, 1.0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            float3 _LightDirection, _LightPosition;
            float4 Vert(A i) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float3 ws = TransformObjectToWorld(i.p), n = TransformObjectToWorldNormal(i.n);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 l = normalize(_LightPosition - ws);
            #else
                float3 l = _LightDirection;
            #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(ws, n, l)));
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            float4 Vert(A i) : SV_POSITION { UNITY_SETUP_INSTANCE_ID(i); return TransformObjectToHClip(i.p); }
            half Frag(float4 pos : SV_POSITION) : SV_Target { return pos.z; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../DepthNormalsOut.hlsl"
            struct V { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            V Vert(A i) { UNITY_SETUP_INSTANCE_ID(i); V o; o.pos = TransformObjectToHClip(i.p); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 Frag(V i, bool front : SV_IsFrontFace) : SV_Target { return MC_DepthNormalsOut(front ? i.n : -i.n); }
            ENDHLSL
        }
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            HLSLPROGRAM
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }
}
