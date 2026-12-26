// Poles and beams cut from trees, and the cord round them: meshes of Branches.cs. Bark worked out from where a spot is on the branch, so no two look alike
Shader "MarchingCubes/Cut Branch"
{
    Properties
    {
        _Bark ("Bark, linear", Vector) = (0.135, 0.098, 0.070, 0)
        _Bare ("Where the bark is gone, linear", Vector) = (0.30, 0.245, 0.18, 0)
        _Cut ("Cut wood, linear", Vector) = (0.40, 0.29, 0.165, 0)
        _Cord ("Cord, linear", Vector) = (0.36, 0.285, 0.17, 0)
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
            float4 _Bark, _Bare, _Cut, _Cord;
        CBUFFER_END
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 skin : TEXCOORD0; };      // Branches.Shape.skin
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float3 skin : TEXCOORD2; nointerpolation float what : TEXCOORD3; };
        // The same in every pass, to the bit
        float3 Place(Attributes v) { precise float3 p = TransformObjectToWorld(v.positionOS.xyz); return p; }
        Varyings Vert(Attributes v)
        {
            Varyings o; precise float3 p = Place(v); precise float4 cs = TransformWorldToHClip(p); o.positionWS = p; o.positionCS = cs; o.normalWS = TransformObjectToWorldNormal(v.normalOS); o.skin = v.skin.xyz; o.what = v.skin.w; return o;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include "../Sky/SkyShadow.hlsl"
            #include "ClothCommon.hlsl"

            half4 Frag(Varyings i) : SV_Target
            {
                float3 p = i.positionWS, N = normalize(i.normalWS); float kind = floor(i.what), own = frac(i.what) * 100.0, r = max(i.skin.z, 1e-3), near = saturate(1.5 - distance(p, _WorldSpaceCameraPos) / 14.0), high = 0.0; half3 albedo;
                [branch] if (kind < 0.5)
                {
                    // round the branch and not along its seam: a point on a ring
                    float a = i.skin.x / r; float3 q = float3(cos(a) * r, i.skin.y, sin(a) * r); float ridge = lerp(0.5, ClothNoise(q * float3(150.0, 16.0, 150.0) + own), near), crack = lerp(0.5, ClothNoise(q * float3(300.0, 34.0, 300.0) + own + 9.0), near), patch = ClothNoise(q * float3(21.0, 3.1, 21.0) + own + 19.0);
                    float bare = smoothstep(0.60, 0.68, patch + 0.12 * (ridge - 0.5)); albedo = _Bark.rgb * (0.55 + 0.9 * ridge) * (0.8 + 0.4 * crack); albedo = lerp(albedo, half3(0.17, 0.16, 0.145), 0.35 * saturate(0.3 + 0.7 * N.y)); albedo = lerp(albedo, _Bare.rgb * (0.8 + 0.4 * crack), bare);
                    float knot = smoothstep(0.80, 0.86, ClothNoise(q * float3(34.0, 11.0, 34.0) + own + 37.0)); albedo *= 1.0 - 0.45 * knot; high = 0.0035 * (ridge + 0.4 * crack) * (1.0 - 0.8 * bare) * near + 0.002 * knot;
                }
                else if (kind < 1.5) { float ring = lerp(0.5, frac(i.skin.x * 260.0 + 0.8 * ClothNoise(p * 60.0)), near); albedo = _Cut.rgb * (0.72 + 0.4 * ring) * lerp(0.8, 1.05, ClothHash(float3(own, 1.0, 2.0))); albedo = lerp(albedo, half3(0.22, 0.2, 0.175), 0.45); }
                else { float turn = lerp(0.5, 0.5 + 0.5 * sin(i.skin.y * 1100.0 + 2.0 * i.skin.x / r), saturate(2.0 * near - 0.6)); albedo = _Cord.rgb * (0.55 + 0.6 * turn); high = 0.0012 * turn; }
                N = ClothBump(p, N, high); float open = 1.0; SkyWet rain = SkyWetness(p, N, SkyWetOpen(p)); SkyWetAlbedo(rain, 0.6, albedo); Light sun = ClothSun(p);
                #if defined(_SCREEN_SPACE_OCCLUSION)
                open = SampleAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
                #endif
                half3 rgb = albedo * (SampleSH(N) * open + sun.color * saturate(dot(N, sun.direction))); SkyWetFilm(rain, rgb, p, N, N, sun.direction, sun.color, open, 0.02); return half4(rgb, 1.0);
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
            float4 VertShadow(Attributes v) : SV_POSITION { return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(Place(v), TransformObjectToWorldNormal(v.normalOS), _LightDirection))); }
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
