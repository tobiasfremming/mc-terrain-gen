// The soft snow round the viewer (Scripts/Snow/SnowField.cs draws it): a flat mesh of rings, coarser outwards, raised to the snow's height in the vertex shader.
// At its rim it goes over into the ground, which from there on is raised by the snow itself (SnowRaise in Sky/SnowDepth.hlsl), and it sinks into it wherever the
// snow is thin; there the ground's own snow (SkyWet.hlsl), in the same light, goes on.
Shader "MarchingCubes/Snow Surface"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Cull Back

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../Sky/SkyWet.hlsl"
        #include "../Sky/SkyShadow.hlsl"
        #include "SnowSurface.hlsl"
        #include "SandCover.hlsl"
        float4 _SnowMesh;       // xy the world xz its middle stands on

        // The same in every pass: the depth passes must meet the lit one exactly.
        void SnowVertex(float3 at, out precise float4 positionCS, out float3 positionWS)
        {
            // at.xy: metres from the middle; at.z: the spacing of its ring. Towards the ring's outer edge every other vertex slides onto its neighbour, so the
            // next ring, twice as coarse, meets it without a crack and nothing pops as one walks.
            precise float2 xz = at.xy + _SnowMesh.xy; float cell = at.z, half0 = 96.0 * cell;
            float2 from = abs(xz - _SnowFieldAt.xz); float t = saturate((max(from.x, from.y) - 0.65 * half0) / (0.35 * half0 - 0.45 - cell));
            float2 k = round(at.xy / cell), odd = k - 2.0 * floor(k * 0.5);
            xz -= odd * (cell * t);
            float near = SnowFieldNear(xz), top = SnowTopFar(xz);
            // the innermost ring is fine enough for a print's own shape; its outer edge is not, for the next one is not
            [branch] if (cell < 0.03) top = lerp(top, SnowTopAt(xz), 1.0 - t);
            // towards the rim down to the height of the raised ground and just under it
            [branch] if (near < 1.0)
            {
                float thick = SnowThickAt(xz), layer = SnowLayer(SkySnowDepth(float3(xz.x, top - thick, xz.y)));
                top -= (1.0 - near) * (max(thick - layer, 0.0) + 0.06);
            }
            precise float3 p = float3(xz.x, top, xz.y);
            positionWS = p; positionCS = TransformWorldToHClip(p);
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
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2

            struct V { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float fog : TEXCOORD1; };
            V Vert(float3 at : POSITION)
            {
                V o; SnowVertex(at, o.positionCS, o.positionWS); o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }
            half4 Frag(V i) : SV_Target
            {
                float3 p = i.positionWS; clip(SnowKeep(p));
                float3 v = GetWorldSpaceNormalizeViewDir(p); float away = distance(_WorldSpaceCameraPos, p);
                SnowShape s = SnowShapeAt(p, away);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 at = float4(GetNormalizedScreenSpaceUV(i.positionCS), 0.0, 1.0);
            #else
                // further off the raised ground, which casts, comes up to the surface, and the shadow's texels are wide: a low sun drew stripes
                float4 at = TransformWorldToShadowCoord(p + s.normalWS * lerp(0.02, 0.14, saturate((away - 6.0) / 12.0)));
            #endif
                Light sun = GetMainLight(at, p, half4(1.0h, 1.0h, 1.0h, 1.0h));
                float ao = s.occlusion, direct = 1.0;
            #if defined(_SCREEN_SPACE_OCCLUSION)
                AmbientOcclusionFactor f = GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
                ao = min(ao, lerp(1.0, f.indirectAmbientOcclusion, 0.7)); direct = f.directAmbientOcclusion;
            #endif
                float3 light = sun.color * (sun.shadowAttenuation * direct * SkySunShadow(p));
                [branch] if (dot(light, 1.0) > 1e-4) light *= SnowOwnShade(p, sun.direction, away);
                float sand = SkySandShare(p); s.normalWS = SandRipples(s.normalWS, p, away, sand * SnowBody(p.xz) * (1.0 - s.pressed)); float3 c = SkySnowColor(p, s.normalWS, sun.direction, light, ao, s.pressed, sand);
            #if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
                InputData inputData = (InputData)0;       // the name LIGHT_LOOP_BEGIN reads
                inputData.positionWS = p; inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light l = GetAdditionalLight(lightIndex, p, half4(1.0h, 1.0h, 1.0h, 1.0h));
                    c += SkyCover(sand) * l.color * (l.distanceAttenuation * l.shadowAttenuation * saturate((dot(s.normalWS, l.direction) + 0.3) / 1.3));
                LIGHT_LOOP_END
            #endif
                return half4(MixFog((half3)c, i.fog), 1.0h);
            }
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
            struct V { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };
            V Vert(float3 at : POSITION) { V o; SnowVertex(at, o.positionCS, o.positionWS); return o; }
            half Frag(V i) : SV_Target { clip(SnowKeep(i.positionWS)); return i.positionCS.z; }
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
            #include "../DepthNormalsOut.hlsl"
            struct V { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };
            V Vert(float3 at : POSITION) { V o; SnowVertex(at, o.positionCS, o.positionWS); return o; }
            half4 Frag(V i) : SV_Target
            {
                float3 p = i.positionWS; clip(SnowKeep(p));
                float e = max(_SnowField.x, 0.0025 * distance(_WorldSpaceCameraPos, p));
                return MC_DepthNormalsOut(float3(SnowTopAt(p.xz - float2(e, 0.0)) - SnowTopAt(p.xz + float2(e, 0.0)), 2.0 * e, SnowTopAt(p.xz - float2(0.0, e)) - SnowTopAt(p.xz + float2(0.0, e))));
            }
            ENDHLSL
        }
    }
}
