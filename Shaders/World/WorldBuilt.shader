// Houses of wood, straw and clay, laid by WorldHouses.cs: pieces of the shared shapes of BuiltSet.cs, 32 bytes each, drawn by WorldBuilt.cs; with _CLAY the plaster of a clay house, a mesh (ClaySkin.cs). What they look like: Built.hlsl. Weather and light as WorldStone.shader
Shader "MarchingCubes/World Built"
{
    Properties
    {
        [Toggle(_CLAY)] _ClayOn ("Plaster of a clay house, a mesh", Float) = 0
        _Clay ("Its colour", Color) = (0.33, 0.23, 0.14, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../DepthNormalsOut.hlsl"
        #include "../Sky/SkyWet.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Clay; float _ClayOn;
        CBUFFER_END
        #include "Built.hlsl"
        // The same place in every pass, to the bit
        #if defined(_CLAY)
        struct Attributes { float3 positionOS : POSITION; float4 normalOS : NORMAL; float4 how : COLOR; };
        float3 Place(Attributes v) { precise float3 p = TransformObjectToWorld(v.positionOS); return p; }
        float3 Facing(Attributes v) { return TransformObjectToWorldNormal(v.normalOS.xyz); }
        #else
        struct Attributes { uint corner : SV_VertexID; uint piece : SV_InstanceID; };
        float3 Place(Attributes v) { precise float3 p = BuiltFetch(v.corner, v.piece).p; return p; }
        float3 Facing(Attributes v) { return BuiltFetch(v.corner, v.piece).n; }
        #endif
        struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; };
        Varyings Vert(Attributes v) { Varyings o; precise float3 p = Place(v); precise float4 cs = TransformWorldToHClip(p); o.positionCS = cs; o.normalWS = Facing(v); return o; }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma multi_compile_local _ _CLAY
            #pragma vertex VertLit
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include "../Sky/SkyShadow.hlsl"
            struct VaryingsLit
            {
                float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float3 own : TEXCOORD2; float3 facing : TEXCOORD3; float4 tint : TEXCOORD4;
                #if !defined(_CLAY)
                nointerpolation float4 turn : TEXCOORD5; nointerpolation float4 what : TEXCOORD6; nointerpolation float4 part : TEXCOORD7;
                #endif
            };
            VaryingsLit VertLit(Attributes v)
            {
                VaryingsLit o; precise float3 p = Place(v); precise float4 cs = TransformWorldToHClip(p); o.positionWS = p; o.positionCS = cs; o.normalWS = Facing(v);
                #if defined(_CLAY)
                o.own = v.positionOS; o.facing = v.normalOS.xyz; o.tint = v.how;
                #else
                Built b = BuiltFetch(v.corner, v.piece); o.own = b.own; o.facing = b.facing; o.tint = b.tint; o.turn = b.turn; o.what = b.what; o.part = b.part;
                #endif
                return o;
            }
            half4 Frag(VaryingsLit i) : SV_Target
            {
                float3 p = i.positionWS; float pixel = max(length(ddx(i.own)), length(ddy(i.own)));
                #if defined(_CLAY)
                BuiltSkin s = BuiltPlaster(i.own, normalize(i.facing), i.tint, _Clay.rgb, pixel); float3 N = TransformObjectToWorldNormal(s.n);
                #else
                BuiltSkin s = BuiltLook(i.own, normalize(i.facing), i.tint, i.what, i.part, pixel); float3 N = normalize(BuiltTurn(normalize(i.turn), s.n));
                #endif
                half3 albedo = s.albedo; float open = s.open; SkyWet rain = SkyWetness(p, normalize(i.normalWS), open * SkyWetOpen(p)); SkyWetAlbedo(rain, s.wet, albedo);
                float4 shadowCoord = TransformWorldToShadowCoord(p);
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light sun = GetMainLight(shadowCoord);
                #else
                Light sun = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
                #endif
                #if defined(_SCREEN_SPACE_OCCLUSION)
                open = min(open, SampleAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS)));
                #endif
                half3 light = sun.color * (half)(sun.shadowAttenuation * SkySunShadow(p));
                half3 rgb = albedo * (SampleSH(N) * open + light * saturate(dot(N, sun.direction)));
                SkyWetFilm(rain, rgb, p, N, N, sun.direction, light, open, 0.02);
                return half4(rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma multi_compile_local _ _CLAY
            #pragma vertex VertShadow
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 VertShadow(Attributes v) : SV_POSITION
            {
                float4 cs = TransformWorldToHClip(ApplyShadowBias(Place(v), Facing(v), _LightDirection));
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
            #pragma multi_compile_local _ _CLAY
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
            #pragma multi_compile_local _ _CLAY
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 Frag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
