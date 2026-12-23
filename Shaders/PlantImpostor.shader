// Far-LOD plant card (URP, instanced).
//
// A plant beyond its impostorDistance is one quad. The quad rotates about the
// plant's own local Y (which the scatter aligned to the ground normal, so it
// stays upright on a globe), faces the camera, and shows the atlas frame
// baked from the nearest of N horizontal view angles -- blended with the next
// frame so turning around a tree does not snap between pictures.
//
// The mesh is a per-variant quad from PlantPrototypeBaker: x in [-r, r], y in
// [ymin, ymax] in the plant's own metres, uv.x in [0, 1/N] and uv.y spanning
// that variant's atlas row. Only the frame offset along u is decided here.
//
// No shadow caster pass on purpose: PlantScatter draws impostors with shadows
// off. They live beyond any sane shadow distance anyway.
//
// The atlas: colour in the lower two thirds of its height; above it on the left the same frames at half size, how much of
// each texel carries snow (the bake's Snow pass, or Tools~/PlantSnow without the Editor). Cards know one normal only.
//
// Instanced (RenderMeshInstanced) or procedural (RenderMeshIndirect from the
// GPU-driven flora path: FloraSetup in FloraIndirect.hlsl sets UNITY_MATRIX_M and
// UNITY_MATRIX_I_M from the flora pool), in every pass.
//
// Anti-aliasing: alpha-tested leaves lose coverage in the atlas' smaller mips (averaged alpha drops under the cutoff),
// so a far card thins out and its leaves blink pixel by pixel as it moves. SampleCard scales alpha up with the mip
// level (Golus, "Anti-aliased alpha test", _MipCoverage), in every pass, so depth, normals and colour clip alike.
Shader "MarchingCubes/Plant Impostor"
{
    Properties
    {
        _MainTex ("Impostor atlas", 2D) = "white" {}
        _Frames ("Frames around Y", Float) = 12
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.4
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Ambient ("Sun floor (how lit the shadow side is)", Range(0, 1)) = 0.3
        _MipCoverage ("Keep leaf coverage in small mips (alpha x 1 + mip x this)", Range(0, 1)) = 0.25
        [HideInInspector] _FloraIndirect ("Has the GPU-driven flora path (FloraIndirect.hlsl); PlantScatter checks for it", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite On

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "FloraIndirect.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);

        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        float _Frames;
        float _Cutoff;
        half4 _Tint;
        float _Ambient;
        float4 _MainTex_TexelSize;
        float _MipCoverage;
        CBUFFER_END

        struct Attributes
        {
            float3 positionOS : POSITION;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // Turns the flat quad into a card facing the camera and picks the two
        // atlas frames that bracket the view angle. Shared by every pass.
        //   frame.xy = u offsets of the two frames, frame.z = blend
        void CardVertex(float3 positionOS, out float3 posWS, out float3 upWS, out float3 frame)
        {
            // Camera in the plant's own space, flattened to its ground plane.
            // UNITY_MATRIX_I_M is per-instance under instancing, which is
            // what makes one draw call of a thousand cards each face the eye.
            float3 camOS = mul(UNITY_MATRIX_I_M, float4(_WorldSpaceCameraPos, 1.0)).xyz;
            float3 vd = float3(camOS.x, 0.0, camOS.z);
            float len = length(vd);
            vd = len > 1e-5 ? vd / len : float3(0.0, 0.0, 1.0);

            // Same convention as the bake camera: image u runs along
            // cross(viewDir, up), the camera's right when it looks down -vd.
            float3 right = normalize(cross(vd, float3(0.0, 1.0, 0.0)));
            float3 cardOS = right * positionOS.x + float3(0.0, positionOS.y, 0.0);
            posWS = TransformObjectToWorld(cardOS);
            upWS = normalize(mul((float3x3)UNITY_MATRIX_M, float3(0.0, 1.0, 0.0)));

            // Bake frame i looked at the plant from angle 2*pi*i/N measured as
            // atan2(x, z), so the same measure of the live view direction is
            // the fractional frame index.
            float n = max(1.0, _Frames);
            float f = atan2(vd.x, vd.z) / (2.0 * PI) * n;
            f = f - n * floor(f / n);
            float i0 = floor(f);
            float i1 = i0 + 1.0;
            i1 = i1 >= n ? 0.0 : i1;
            frame = float3(i0 / n, i1 / n, f - i0);
        }

        // Share of snow, from the upper part of the atlas. That is half as fine as the colour: near, where one sees it, patches with an edge, as on the
        // leaves themselves (blurred, green and white make grey); far off the mean it is. The two ends keep that mean.
        half SampleSnow(float2 uv, float3 frame, float2 dx, float2 dy)
        {
            float2 at = uv * float2(0.5, 1.0 / 3.0) + float2(0.0, 2.0 / 3.0);
            half2 s = half2(SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, at + float2(0.5 * frame.x, 0.0), dx, dy).g, SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, at + float2(0.5 * frame.y, 0.0), dx, dy).g);
            float2 px = dx * _MainTex_TexelSize.zw, py = dy * _MainTex_TexelSize.zw;
            half near = (half)saturate(1.5 - max(length(px), length(py)));
            s = lerp(s, smoothstep(0.18h, 0.60h, s), 0.65h * near);
            return lerp(s.x, s.y, lerp((half)frame.z, smoothstep(0.3h, 0.7h, (half)frame.z), near));
        }

        half4 SampleCard(float2 uv, float3 frame)
        {
            uv.y *= 2.0 / 3.0;
            half4 a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(frame.x, 0.0));
            half4 b = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(frame.y, 0.0));
            half4 c = lerp(a, b, (half)frame.z);
            // the mip the sampler picked (from the same derivatives), alpha scaled up with it to keep the coverage
            float2 texel = uv * _MainTex_TexelSize.zw;
            float2 dx = ddx(texel), dy = ddy(texel);
            float mip = max(0.0, 0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-8)));
            c.a *= (half)(1.0 + mip * _MipCoverage);
            return c;
        }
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
            // Deliberately NOT Lighting.hlsl. Pulling the full URP lighting
            // stack into this two-triangle shader made the d3d11 compiler
            // fail with "out of memory while parsing" inside Shadows.hlsl on
            // the FOG_EXP2 INSTANCING_ON fragment variant, and a card wants
            // none of it: the sun's direction and colour and the ambient SH
            // coefficients are already in Core.hlsl's UnityInput.
            #include "Sky/SkyShadow.hlsl"
            #include "Sky/SkyWet.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 frame : TEXCOORD1;
                half4 light : TEXCOORD2;      // w snow
                float fog : TEXCOORD3;
                half sand : TEXCOORD4;        // how much of the snow is sand
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);

                float3 posWS, upWS, frame;
                CardVertex(input.positionOS, posWS, upWS, frame);
                o.positionCS = TransformWorldToHClip(posWS);
                o.uv = input.uv;
                o.frame = frame;

                // The atlas already carries the plant's own form shading, so
                // light the whole card as one surface facing up: sun by
                // elevation with a floor for the shadow side, plus ambient
                // from the L0+L1 spherical harmonics. Close to what URP Lit
                // gives the real mesh's canopy, without any of its includes.
                half3 sunDir = (half3)_MainLightPosition.xyz;
                half ndl = saturate(dot((half3)upWS, sunDir));
                half4 n4 = half4((half3)upWS, 1.0);
                half3 sh = half3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4));
                // and more of it on the side the sun stands on: with the sun in one's back one sees the lit sides of the leaves
                half facing = saturate((half)dot(normalize(_WorldSpaceCameraPos - posWS), (float3)sunDir));
                o.light.rgb = _MainLightColor.rgb * ((lerp(ndl, (half)1.0, (half)_Ambient) + 0.45h * facing) * (half)SkySunShadow(posWS)) + max(sh, (half3)0.0);
                SkyWet rain = SkyWetEven(posWS, upWS);
                o.light.rgb *= (half)SkyWetDarken(rain, 0.5);   // as Plant.shader
                o.light.w = (half)rain.snow; o.sand = (half)rain.sand;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                FLORA_SETUP_FRAGMENT_INSTANCE_ID(i);
                half4 c = SampleCard(i.uv, i.frame);
                clip(c.a - (half)_Cutoff);
                float2 dx = ddx(i.uv) * float2(0.5, 1.0 / 3.0), dy = ddy(i.uv) * float2(0.5, 1.0 / 3.0);
                half3 rgb = c.rgb * _Tint.rgb;
                [branch] if (i.light.w > 0.0h) rgb = lerp(rgb, (half3)SkyCover(i.sand), i.light.w * SampleSnow(i.uv, i.frame, dx, dy));
                rgb *= i.light.rgb;
                rgb = MixFog(rgb, i.fog);
                return half4(rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            // the GPU-driven variant reads StructuredBuffers (FloraIndirect.hlsl); the CPU variants stay 3.5
            #pragma target 4.5 PROCEDURAL_INSTANCING_ON
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 frame : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 posWS, upWS, frame;
                CardVertex(input.positionOS, posWS, upWS, frame);
                o.positionCS = TransformWorldToHClip(posWS);
                o.uv = input.uv;
                o.frame = frame;
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target
            {
                FLORA_SETUP_FRAGMENT_INSTANCE_ID(i);
                clip(SampleCard(i.uv, i.frame).a - (half)_Cutoff);
                return 0;
            }
            ENDHLSL
        }

        // SSAO runs from depth + normals: URP fills _CameraDepthTexture from this pass (DepthNormalsOut.hlsl).
        // The card faces the camera, so its normal is the direction back to the camera.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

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

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 frame : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings DepthNormalsVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 posWS, upWS, frame;
                CardVertex(input.positionOS, posWS, upWS, frame);
                o.positionCS = TransformWorldToHClip(posWS);
                o.uv = input.uv;
                o.frame = frame;
                o.normalWS = normalize(_WorldSpaceCameraPos - posWS);
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target
            {
                FLORA_SETUP_FRAGMENT_INSTANCE_ID(i);
                clip(SampleCard(i.uv, i.frame).a - (half)_Cutoff);
                return MC_DepthNormalsOut(i.normalWS);
            }
            ENDHLSL
        }
    }
}
