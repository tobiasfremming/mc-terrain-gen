// Stones one can hold, whole or chipped (Scripts/Stone). One material for each RockKind, which sets the colours.
// COLOR: r 1 a broken face, g shade in hollows. TEXCOORD1: xyz place in the stone it came from (m), so that the pattern goes on through every flake; w m below the old skin
//   _ItemState   z wet 0..1, w looked at 0..1, below 0: a ghost (as Item.shader)
Shader "MarchingCubes/Stone"
{
    Properties
    {
        _ItemState("-, -, wet, looked at", Vector) = (0, 15, 0, 0)
        _ItemTint("Tint", Color) = (1, 1, 1, 1)
        _Skin("Old skin", Color) = (0.5, 0.48, 0.45, 1) _SkinSpots("Spots on it", Color) = (0.4, 0.38, 0.36, 1)
        _Inside("Broken face", Color) = (0.3, 0.3, 0.32, 1) _InsideSpots("Spots in it", Color) = (0.4, 0.4, 0.4, 1)
        _StoneGrain("1 / grain, shows, 1 / layer, skin (m)", Vector) = (0, 0, 0, 0.001)
        _StoneSmooth("Smooth: skin, broken face", Vector) = (0.15, 0.3, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _ItemState, _ItemTint, _Skin, _SkinSpots, _Inside, _InsideSpots, _StoneGrain, _StoneSmooth;
        CBUFFER_END
        // a ghost is a fine screen-door, the same in every pass that draws it
        void ItemGhost(float2 pixel) { if (_ItemState.w < 0.0) clip(-_ItemState.w - frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))))); }
        struct A { float3 p : POSITION; float3 n : NORMAL; half4 c : COLOR; float4 at : TEXCOORD1; };
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "StoneLook.hlsl"

            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; half4 c : TEXCOORD2; float4 at : TEXCOORD3; float fog : TEXCOORD4; };
            V Vert(A i) { V o; o.ws = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.c = i.c; o.at = i.at; o.fog = ComputeFogFactor(o.pos.z); return o; }
            half4 Frag(V i) : SV_Target
            {
                ItemGhost(i.pos.xy); float3 n = normalize(i.n); float inside; float pixel = length(fwidth(i.at.xyz));
                float3 albedo = StoneAlbedo(i.at, i.c.r, pixel, _Skin.rgb, _SkinSpots.rgb, _Inside.rgb, _InsideSpots.rgb, _StoneGrain, inside) * _ItemTint.rgb * lerp(0.6, 1.0, i.c.g); float smooth = lerp(_StoneSmooth.x, _StoneSmooth.y, inside);
                albedo *= lerp(1.0, 0.6, _ItemState.z); smooth = lerp(smooth, 0.7, _ItemState.z);

                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws); d.shadowCoord = TransformWorldToShadowCoord(i.ws);
                d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.pos); d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData s = (SurfaceData)0; s.albedo = saturate(albedo); s.smoothness = smooth; s.occlusion = i.c.g; s.alpha = 1.0;
                float look = max(_ItemState.w, 0.0), rim = 1.0 - saturate(dot(n, d.viewDirectionWS)); s.emission += look * (0.035 + 0.16 * rim * rim) * float3(1.0, 0.86, 0.62);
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
            half Frag(float4 pos : SV_POSITION) : SV_Target { ItemGhost(pos.xy); return pos.z; }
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
            half4 Frag(V i) : SV_Target { ItemGhost(i.pos.xy); return MC_DepthNormalsOut(i.n); }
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
