// The lab's ground in stripes (Scripts/Break/GroundPatch.cs): soil, clay, gravel, sand, rock. Only for the lab; the world has SandTerrain.
Shader "MarchingCubes/Ground Patch"
{
    Properties { _PatchAt("middle x, stripe width, how many", Vector) = (0, 16, 5, 0) }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "GroundLook.hlsl"
        CBUFFER_START(UnityPerMaterial) float4 _PatchAt; CBUFFER_END
        struct A { float3 p : POSITION; float3 n : NORMAL; half4 c : COLOR; };
        ENDHLSL
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; float ao : TEXCOORD2; float fog : TEXCOORD3; };
            V Vert(A i) { V o; o.ws = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.ao = i.c.a; o.fog = ComputeFogFactor(o.pos.z); return o; }

            void Kind(int k, float2 p, float pixel, out float3 albedo, out float2 lean)
            {
                float3 cr = GroundCrumbs(p, pixel); float broad = GroundNoise(p * 0.45), mid = GroundNoise(p * 3.1 + 5.0), fine = GroundNoise(p * 37.0), v; lean = cr.yz * 0.4;
                if (k == 0) { albedo = lerp(float3(0.105, 0.072, 0.042), float3(0.165, 0.118, 0.070), mid) * lerp(0.75, 1.15, saturate(cr.x / 0.036)); albedo = lerp(albedo, float3(0.075, 0.105, 0.030), 0.55 * smoothstep(0.45, 0.75, broad) * smoothstep(0.35, 0.6, fine)); }
                else if (k == 1) { float4 c = GroundPebbles(p + 0.1 * mid, 0.5); albedo = lerp(float3(0.28, 0.150, 0.085), float3(0.34, 0.195, 0.115), mid); lean *= 0.5; albedo *= lerp(0.9, 1.05, fine) * lerp(0.93, 1.0, c.x); }
                else if (k == 2) { float4 c = GroundPebbles(p, 0.09), b = GroundPebbles(p + 3.3, 0.21); float show = saturate(0.045 / max(pixel, 1e-5) - 0.4); c = b.x * step(0.55, b.y) > 0.5 ? b : c; albedo = float3(0.17, 0.16, 0.14) * lerp(1.0, lerp(0.45, 0.65 + 0.8 * c.y, c.x), show); lean = -c.zw * 0.7 * c.x * show; }
                else if (k == 3) { float2 q = p + 0.25 * mid; v = sin(dot(q, float2(24.0, 9.0)) + 3.0 * mid); float show = saturate(0.12 / max(pixel, 1e-5) - 1.0); albedo = float3(0.60, 0.41, 0.20) * lerp(0.93, 1.05, fine) * lerp(0.95, 1.04, broad); lean = float2(24.0, 9.0) * 0.004 * cos(dot(q, float2(24.0, 9.0)) + 3.0 * mid) * show; }
                else { float2 q = float2(0.8 * p.x + 0.6 * p.y, 0.8 * p.y - 0.6 * p.x); v = GroundNoise(q * float2(1.1, 4.0)); albedo = lerp(float3(0.17, 0.165, 0.16), float3(0.29, 0.28, 0.265), v) * lerp(0.85, 1.1, fine); float crack = abs(GroundNoise(q * 0.8 + 0.3 * mid) - 0.5); albedo *= lerp(0.45, 1.0, saturate(crack / 0.012)); lean = cr.yz * 0.6; }
            }
            half4 Frag(V i) : SV_Target
            {
                float3 n = normalize(i.n); float2 p = i.ws.xz; float pixel = max(length(ddx(i.ws)), length(ddy(i.ws))), x = (i.ws.x - _PatchAt.x) / _PatchAt.y + 0.5 * _PatchAt.z; int k = clamp((int)floor(x + 0.03 * (GroundNoise(p * 1.3) - 0.5)), 0, (int)_PatchAt.z - 1);
                float3 albedo; float2 lean; Kind(k, p, pixel, albedo, lean); n = normalize(n - float3(lean.x, 0, lean.y));
                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws); d.shadowCoord = TransformWorldToShadowCoord(i.ws); d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.pos); d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData s = (SurfaceData)0; s.albedo = albedo; s.smoothness = 0.08; s.occlusion = i.ao; s.alpha = 1.0;
                half4 c = UniversalFragmentPBR(d, s); c.rgb = MixFog(c.rgb, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(c.rgb, 1.0);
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
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            float3 _LightDirection, _LightPosition;
            float4 Vert(A i) : SV_POSITION
            {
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
            float4 Vert(A i) : SV_POSITION { return TransformObjectToHClip(i.p); }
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
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../DepthNormalsOut.hlsl"
            struct V { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            V Vert(A i) { V o; o.pos = TransformObjectToHClip(i.p); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 Frag(V i) : SV_Target { return MC_DepthNormalsOut(i.n); }
            ENDHLSL
        }
    }
    FallBack Off
}
