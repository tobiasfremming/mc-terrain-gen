// Plant mesh shader (URP, instanced): colour from the vertices, so one mesh
// carries bark, leaves, flowers and glowing parts in any mix.
//
//   vertex.rgb  albedo of the part this vertex belongs to (PlantMeshBuilder),
//               in sRGB as authored; decoded by PlantVertexAlbedo (PlantColor.hlsl)
//   vertex.a    NON-emission mask: 1 = ordinary lit surface, 0 = fully
//               self-lit. Alpha rather than a separate stream because a mesh
//               with no colour stream reads as (1,1,1,1) -- white and unlit,
//               which is what Unity's primitives in the lab's Primitives view
//               should be.
//   uv2.x       wind stiffness, 1 at the trunk, 0 at the tips (unused here,
//               reserved for a sway pass).
//
// Lighting is done by hand from Core.hlsl's inputs (main light, ambient SH)
// rather than Lighting.hlsl: leaf cards are two-sided and wrap-lit, which the
// Lit template cannot express, and pulling the full lighting stack into the
// impostor shader once blew up the d3d11 compiler (see PlantImpostor.shader).
// Shadows are cast (ShadowCaster pass) but not received.
//
// Two instanced paths in every pass: INSTANCING_ON (RenderMeshInstanced, the CPU
// fallback) and PROCEDURAL_INSTANCING_ON (RenderMeshIndirect, the GPU-driven
// path; FloraSetup in FloraIndirect.hlsl loads the matrix from the flora pool).
//
// Anti-aliasing: once a pixel covers about a leaf (_FlattenSize) the per-leaf normal, which flips light/dark from one
// pixel to the next as the camera moves, eases toward the plant's up, so the far crown is lit as one canopy
// (_FarFlatten). Near plants are unchanged.
Shader "MarchingCubes/Plant"
{
    Properties
    {
        _BaseColor ("Tint", Color) = (1, 1, 1, 1)
        _EmissionStrength ("Emission strength", Range(0, 8)) = 1.6
        _Wrap ("Wrap lighting (leaves)", Range(0, 1)) = 0.35
        _Ambient ("Ambient floor", Range(0, 1)) = 0.25
        _FarFlatten ("Flatten leaf lighting once leaves are sub-pixel", Range(0, 1)) = 0.7
        _FlattenSize ("Leaf size for the flattening (m)", Float) = 0.15
        [HideInInspector] _FloraIndirect ("Has the GPU-driven flora path (FloraIndirect.hlsl); PlantScatter checks for it", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "FloraIndirect.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half4 _BaseColor;
        half _EmissionStrength;
        half _Wrap;
        half _Ambient;
        half _FarFlatten;
        float _FlattenSize;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            // the GPU-driven variant reads StructuredBuffers (FloraIndirect.hlsl); the CPU variants stay 3.5
            #pragma target 4.5 PROCEDURAL_INSTANCING_ON
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "PlantColor.hlsl"
            #include "AntiAliasing.hlsl"
            #include "Sky/SkyShadow.hlsl"
            #include "Sky/SkyWet.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                half4 color : COLOR;
                float fog : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float3 upWS : TEXCOORD3;      // the plant's own up (the scatter aligns it to the ground)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                // precise: the same clip position bit for bit in every pass (depth priming, Tools~/ShaderParity)
                precise float3 posWS = TransformObjectToWorld(input.positionOS);
                precise float4 pcs = TransformWorldToHClip(posWS);
                o.positionCS = pcs;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.color = input.color;
                o.fog = ComputeFogFactor(o.positionCS.z);
                o.positionWS = posWS;
                o.upWS = normalize(mul((float3x3)UNITY_MATRIX_M, float3(0.0, 1.0, 0.0)));
                return o;
            }

            half4 Frag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                FLORA_SETUP_FRAGMENT_INSTANCE_ID(i);
                float footprint = MC_Footprint(i.positionWS);   // metres per pixel, before any branch
                half3 n = normalize(i.normalWS);
                if (!isFront) n = -n;
                half farFlat = (half)(_FarFlatten * smoothstep(0.25, 1.0, footprint / max(_FlattenSize, 1e-3)));
                half3 leaf = n;
                n = (half3)SafeNormalize(lerp((float3)n, normalize(i.upWS), (float)farFlat));   // never NaN (n opposite up)

                half3 albedo = (half3)PlantVertexAlbedo(i.color.rgb) * _BaseColor.rgb;
                // snow lies on the leaves themselves: on the flattened normal, which looks up, the whole tree went white
                float open = SkyWetOpen(i.positionWS);
                SkyWet rain = SkyWetOnly(i.positionWS, n, open);
                SkySnowThin(rain, i.positionWS, leaf, open);
                [branch] if (farFlat > 0.0h && _SnowHere.w > 0.0)
                {
                    // leaves smaller than a pixel: towards their mean, so they do not blink. A quarter of a plant's sight carries snow (Tools~/PlantSnow)
                    SkyWet even = (SkyWet)0;
                    SkySnowThin(even, i.positionWS, float3(0.0, 1.0, 0.0), open);
                    rain.snow = lerp(rain.snow, 0.25 * even.snow, 0.6 * farFlat);
                }
                rain.film *= 1.0 - rain.snow;
                SkyWetAlbedo(rain, 0.5 * i.color.a, albedo);     // what glows stays as it is
                rain.film *= 1.0 - 0.6 * farFlat;
                half3 sunDir = (half3)_MainLightPosition.xyz;
                // wrap lighting: thin leaves let light through, so the shadow
                // side is not black
                half ndl = dot(n, sunDir);
                half diffuse = saturate((ndl + _Wrap) / (1.0h + _Wrap));
                diffuse = max(diffuse, _Ambient);
                half4 n4 = half4(n, 1.0h);
                half3 sh = max(half3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)), 0.0h);
                half clouds = (half)SkySunShadow(i.positionWS);
                half3 lit = albedo * (_MainLightColor.rgb * (diffuse * clouds) + sh);
                rain.snow = 0.0;      // it is in the albedo; it would glitter in the shade, which this shader does not know
                SkyWetFilm(rain, lit, i.positionWS, n, n, sunDir, _MainLightColor.rgb * (0.4h * clouds), 0.7, 0.05);   // no shadows here: a weak sun

                half emissive = 1.0h - i.color.a;
                // emissive parts show their albedo unlit and brightened, but
                // never past 1 per channel: without tonemapping anything
                // above clips to white and the colour is lost
                half3 glow = albedo * _EmissionStrength;
                glow /= max(1.0h, max(glow.r, max(glow.g, glow.b)));
                half3 rgb = lerp(lit, glow, emissive);
                rgb = MixFog(rgb, i.fog);
                return half4(rgb, 1.0h);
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
            #pragma target 3.5
            // the GPU-driven variant reads StructuredBuffers (FloraIndirect.hlsl); the CPU variants stay 3.5
            #pragma target 4.5 PROCEDURAL_INSTANCING_ON
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = TransformObjectToWorld(input.positionOS);
                float3 nWS = TransformObjectToWorldNormal(input.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, nWS, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                o.positionCS = positionCS;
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
            #pragma target 3.5
            // the GPU-driven variant reads StructuredBuffers (FloraIndirect.hlsl); the CPU variants stay 3.5
            #pragma target 4.5 PROCEDURAL_INSTANCING_ON
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                precise float3 pws = TransformObjectToWorld(input.positionOS);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionCS = pcs;
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        // SSAO runs from depth + normals: URP fills _CameraDepthTexture from this pass (DepthNormalsOut.hlsl).
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            // the GPU-driven variant reads StructuredBuffers (FloraIndirect.hlsl); the CPU variants stay 3.5
            #pragma target 4.5 PROCEDURAL_INSTANCING_ON
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "DepthNormalsOut.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
            };

            Varyings DepthNormalsVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                precise float3 pws = TransformObjectToWorld(input.positionOS);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionCS = pcs;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
