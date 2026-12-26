// The far trees of the World scene: one card each with the nearest of its pictures (WorldTreePictures.cs), wet, snowy and lit like the leaves of the real ones
Shader "MarchingCubes/World Tree"
{
    Properties
    {
        [NoScaleOffset] _Pictures ("Pictures", 2DArray) = "" {}
        _Bright ("Brightness", Range(0.3, 2)) = 1
        _Wrap ("Light round the crown", Range(0, 1)) = 0.35
        _Through ("Light through the crown", Range(0, 1)) = 0.25
        _Cut ("Cut", Range(0.05, 0.9)) = 0.35
    }
    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../DepthNormalsOut.hlsl"
        #include "../Sky/SkyWet.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _Bright, _Wrap, _Through, _Cut, _Reach;
        CBUFFER_END
        struct Spot { float3 at; float scale; uint what; };
        StructuredBuffer<Spot> _Spots; float4 _Frame[64];      // radius, middle, height of each grown tree
        TEXTURE2D_ARRAY(_Pictures); SAMPLER(sampler_Pictures);
        static const float2 kCorner[6] = { float2(-1, -1), float2(-1, 1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(1, -1) };
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 uv : TEXCOORD1; float3 normalWS : TEXCOORD2; float2 info : TEXCOORD3; };       // info: how high on the tree, how far it has faded

        // The same in every pass, to the bit
        Varyings Vert(uint id : SV_VertexID, uint n : SV_InstanceID)
        {
            Varyings o = (Varyings)0; Spot s = _Spots[n]; o.positionCS = float4(0.0, 0.0, -2.0, 1.0);
            if (s.scale <= 0.0 || (s.what >> 31) != 0) return o;
            uint layer = s.what & 0xffff; float yaw = ((s.what >> 16) & 255) * (TWO_PI / 256.0); float4 f = _Frame[layer]; float3 middle = s.at + float3(0.0, f.y * s.scale, 0.0), eye = _WorldSpaceCameraPos - middle; float flat01 = max(length(eye.xz), 0.001), away = length(eye);
            if (away > _Reach) return o;
            float a = atan2(eye.x, eye.z), row = eye.y > 0.4245 * flat01 ? 1.0 : 0.0, pitch = radians(row > 0.5 ? 40.0 : 6.0), sp = sin(pitch), cp = cos(pitch); float view = round((a - yaw) * (8.0 / TWO_PI)); view -= 8.0 * floor(view / 8.0);
            float3 to = float3(cp * sin(a), sp, cp * cos(a)), right = float3(-cos(a), 0.0, sin(a)), up = float3(-sp * sin(a), cp, -sp * cos(a)); float2 half2 = 1.05 * float2(f.x, 0.5 * f.z * cp + f.x * sp) * s.scale, c = kCorner[id];
            precise float3 p = middle + right * (c.x * half2.x) + up * (c.y * half2.y); precise float4 cs = TransformWorldToHClip(p); o.positionCS = cs; o.positionWS = p;
            float2 q = 0.5 * c + 0.5; o.uv = float3((view + q.x) / 8.0, (row + q.y) / 2.0, layer); o.normalWS = right * (0.85 * c.x) + up * (0.75 * c.y + 0.15) + to * 0.6; o.info = float2(q.y, smoothstep(0.85 * _Reach, _Reach, away)); return o;
        }
        float4 Picture(Varyings i)
        {
            float4 t = SAMPLE_TEXTURE2D_ARRAY(_Pictures, sampler_Pictures, i.uv.xy, i.uv.z); clip(t.a - _Cut - i.info.y * (0.02 + InterleavedGradientNoise(i.positionCS.xy, 0))); t.rgb /= max(t.a, 0.01); return t;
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
            #include "../Sky/SkyShadow.hlsl"
            // How much of the snow stays where: on what has the sky over it in the picture and on its lighter leaves; little on bark and on what hangs under
            float Holds(Varyings i, float3 c)
            {
                float top = (floor(i.uv.y * 2.0) + 1.0) * 0.5 - 0.004, open = 0.0;
                [unroll] for (int k = 1; k <= 3; k++) open += (1.0 - SAMPLE_TEXTURE2D_ARRAY_LOD(_Pictures, sampler_Pictures, float2(i.uv.x, min(i.uv.y + 0.012 * k, top)), i.uv.z, 1.0).a) / 3.0;
                float4 m = SAMPLE_TEXTURE2D_ARRAY_LOD(_Pictures, sampler_Pictures, i.uv.xy, i.uv.z, 3.5); float3 grey = float3(0.2126, 0.7152, 0.0722);
                float light = dot(c, grey) / max(dot(m.rgb, grey) / max(m.a, 0.05), 0.004) - 1.0, leaf = smoothstep(1.02, 1.25, c.g / max(c.r, 0.004));
                return saturate(0.22 + 0.75 * open + 0.55 * light + (i.uv.y > 0.5 ? 0.18 : 0.0)) * lerp(0.35, 1.0, leaf) * 0.92;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                float4 t = Picture(i); float3 p = i.positionWS, N = normalize(i.normalWS), V = normalize(_WorldSpaceCameraPos - p); half3 albedo = (half3)(t.rgb * _Bright);
                SkyWet rain = SkyWetEven(p, normalize(N + float3(0.0, 0.6, 0.0))); [branch] if (rain.snow > 0.0) rain.snow *= Holds(i, t.rgb); SkyWetAlbedo(rain, 0.25, albedo);
                float4 shadowCoord = TransformWorldToShadowCoord(p);
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light sun = GetMainLight();
                #else
                Light sun = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
                #endif
                float deep = lerp(0.55, 1.0, smoothstep(0.0, 0.75, i.info.x));       // the wood shades its own feet
                half3 light = sun.color * (half)(sun.shadowAttenuation * SkySunShadow(p) * deep); float nl = dot(N, sun.direction);
                half3 rgb = albedo * (light * (half)saturate((nl + _Wrap) / (1.0 + _Wrap)) + SampleSH((half3)N) * (half)deep);
                rgb += light * saturate(albedo * half3(1.5, 1.75, 0.6)) * (half)(_Through * (0.4 * saturate(-nl) + 0.6 * pow(saturate(dot(V, -sun.direction)), 4.0)));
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
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(Varyings i) : SV_Target { Picture(i); return i.positionCS.z; }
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
            half4 Frag(Varyings i) : SV_Target { Picture(i); return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
