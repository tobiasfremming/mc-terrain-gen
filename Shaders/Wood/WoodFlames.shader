// The tongues of flame along burning limbs (Scripts/Wood/TreeFlames.cs): one quad each that turns to the eye, stands in the hot air and leans with the wind. No fluid: far cheaper, and seen all over a burning tree.
Shader "Wood/Flames"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Flames"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off ZWrite Off ZTest LEqual Blend One OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            struct Tongue { float3 at; float high; float3 wind; float wide; float seed, bright, back, pad; };     // TreeFlames.Tongue
            StructuredBuffer<Tongue> _Tongues;
            float4 _FlameLook;      // x 1 / the picture's exposure, y s
            struct V2F { float4 clip : SV_POSITION; float2 q : TEXCOORD0; nointerpolation float3 more : TEXCOORD1; float eyeZ : TEXCOORD2; float3 world : TEXCOORD3; };
            V2F Vert(uint id : SV_VertexID, uint n : SV_InstanceID)
            {
                static const float2 quad[6] = { float2(-1, 0), float2(1, 0), float2(1, 1), float2(-1, 0), float2(1, 1), float2(-1, 1) };
                V2F o; Tongue t = _Tongues[n]; float2 q = quad[id]; float3 to = _WorldSpaceCameraPos - t.at; to /= max(length(to), 0.05);
                // rising gas goes about 2 sqrt(height) m/s: the wind bends it by its share of that
                float3 up = normalize(float3(0, 1, 0) + t.wind * (0.35 / sqrt(max(t.high, 0.1)) / (1.0 + 0.12 * length(t.wind)))), side = cross(up, to); side /= max(length(side), 0.15);
                o.world = t.at + to * (t.back + 0.02) + up * (t.high * (1.35 * q.y - 0.12)) + side * (q.x * t.wide); o.clip = TransformWorldToHClip(o.world); o.eyeZ = o.clip.w; o.q = q; o.more = float3(t.seed, t.bright, t.high * 40.0 / max(o.eyeZ, 0.1)); return o;
            }
            float Hash(float2 p) { p = frac(p * float2(0.3183, 0.3679) + 0.1); p += dot(p, p.yx + 19.19); return frac(p.x * p.y * 95.43); }
            float Noise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f); return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y); }
            half4 Frag(V2F i) : SV_Target
            {
                float t = _FlameLook.y, y = i.q.y, seed = i.more.x; float2 p = float2(i.q.x * 1.3 + seed * 5.0, y * 1.7 - t * 2.1);
                // whirls carry the edges upwards, more at the tip; the tip splits and breaks off
                float a = Noise(p * 1.6) - 0.5, b = Noise(p * 3.7 + 7.0) - 0.5, x = i.q.x + (0.9 * a + 0.35 * b) * (0.25 + y) + 0.10 * sin(6.0 * t + seed);
                float body = (0.35 + 0.65 * smoothstep(0.0, 0.3, y)) * (1.0 - 0.9 * y) * (0.7 + 0.5 * Noise(float2(seed, t * 3.0))) + 0.5 * a * (0.3 + y), inside = body - 0.85 * abs(x) - 0.5 * y * (0.5 + b);
                // thin sheets: the middle is torn open, and it hardly begins at its foot
                float k = smoothstep(0.0, 0.30, inside) * (0.35 + 0.65 * smoothstep(0.30, 0.62, Noise(p * float2(2.6, 1.5) + 3.0))), core = smoothstep(0.15, 0.65, inside + 0.3 * b); k *= smoothstep(0.0, 0.22, y) * saturate(5.0 - 5.0 * y) * smoothstep(1.0, 0.8, abs(i.q.x));
                // it does not cut hard into the wood behind it
                float z = LinearEyeDepth(SampleSceneDepth(i.clip.xy / _ScaledScreenParams.xy), _ZBufferParams); k *= saturate((z - i.eyeZ) / 0.06 + 0.35) * i.more.y;
                clip(k - 0.004);
                float3 light = lerp(float3(1.0, 0.16, 0.015), lerp(float3(1.0, 0.42, 0.08), float3(1.0, 0.68, 0.26), core), saturate(core * 1.6 + 0.35 - 0.5 * y)) * (0.7 + 2.4 * core) * _FlameLook.x;
                return half4(light * k, 0.35 * k * (0.3 + 0.7 * core));
            }
            ENDHLSL
        }
    }
}
