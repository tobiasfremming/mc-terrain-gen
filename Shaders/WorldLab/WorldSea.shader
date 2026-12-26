// The sea of WorldLab: one level sheet to the horizon, coloured by the depth of the world's own map. A stand-in until the water system draws it (Water.bytes).
Shader "MarchingCubes/World Sea"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+10" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        float4 _WorldOrigin; float4 _SeaAt;     // xz the middle of the sheet, w how far it reaches (m)
        float3 SeaPosition(float3 v) { float2 s = v.xz * v.xz; s *= s; return float3(_SeaAt.x + sign(v.x) * s.x * _SeaAt.w, -_WorldOrigin.z, _SeaAt.z + sign(v.z) * s.y * _SeaAt.w); }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../Sky/SkyShadow.hlsl"
            #include "../Sky/SkyWet.hlsl"
            Texture2D<float> _WorldHeight; float4 _WorldSize, _WorldRange;
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };
            Varyings Vert(float4 v : POSITION) { Varyings o; precise float3 p = SeaPosition(v.xyz); precise float4 cs = TransformWorldToHClip(p); o.positionWS = p; o.positionCS = cs; return o; }

            float2 Ripple(float2 p, float away)
            {
                float2 s = 0.0; float k = 0.06, size = 0.34, t = _Time.y;
                [loop] for (int i = 0; i < 5; i++)
                {
                    float seen = saturate(2.2 - away * k * 0.012); float2 q = p * k + float2(0.6, 0.35) * t * (0.25 + 0.12 * i) * (i % 2 ? -1.0 : 1.0); float e = 0.15, h = SkyWetNoise(float3(q.x, 0.23 * t + i * 7.0, q.y));
                    s += seen * size * float2(SkyWetNoise(float3(q.x + e, 0.23 * t + i * 7.0, q.y)) - h, SkyWetNoise(float3(q.x, 0.23 * t + i * 7.0, q.y + e)) - h);
                    k *= 2.6; p = float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y);
                }
                return s;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 p = i.positionWS; float2 m = p.xz + _WorldOrigin.xy, uv = m / (_WorldSize.xy * _WorldSize.z); float away = distance(_WorldSpaceCameraPos, p);
                float deep = max(-lerp(_WorldRange.x, _WorldRange.y, _WorldHeight.SampleLevel(sampler_LinearClamp, uv, 0)), 0.0); if (any(uv != saturate(uv))) deep = 900.0;
                float2 s = Ripple(p.xz, away); float3 n = normalize(float3(-s.x, 1.0, -s.y)), v = normalize(_WorldSpaceCameraPos - p);
                Light sun = GetMainLight(); float3 light = sun.color * SkySunShadow(p), sky = SampleSH(float3(0, 1, 0));
                float3 body = lerp(float3(0.10, 0.30, 0.28), float3(0.012, 0.075, 0.105), 1.0 - exp(-deep / 9.0)); body = lerp(body, float3(0.004, 0.020, 0.042), 1.0 - exp(-deep / 140.0));
                float3 color = body * (light * saturate(sun.direction.y) + sky);
                float3 r = reflect(-v, n), h = normalize(v + sun.direction); r.y = abs(r.y);
                float f = 0.02 + 0.98 * pow(1.0 - saturate(dot(n, v)), 5.0); f = min(f, lerp(0.95, 0.55, saturate(away / 20000.0)));      // far off one sees the faces of waves, not a mirror
                float a2 = lerp(0.004, 0.03, saturate(away / 6000.0)), nh = saturate(dot(n, h)), d = nh * nh * (a2 - 1.0) + 1.0;
                color = color * (1.0 - f) + SkyWetSky(r) * f + light * min(a2 / (d * d) * 0.045, 5.0) * saturate(sun.direction.y * 10.0);
                float surf = saturate(1.0 - deep / 2.2) * smoothstep(0.45, 0.75, SkyWetNoise(float3(p.x * 0.35, 0.35 * _Time.y, p.z * 0.35))) * saturate(1.0 - away / 5000.0);
                color = lerp(color, 0.75 * (light * saturate(sun.direction.y) + sky), 0.75 * surf);
                // floes towards the poles
                float lat = abs(2.0 * uv.y - 1.0), pack = smoothstep(0.84, 0.94, lat + 0.05 * (SkyWetNoise(float3(m.x * 0.0003, 0.0, m.y * 0.0003)) - 0.5));
                [branch] if (pack > 0.0)
                {
                    float g = 0.55 * SkyWetNoise(float3(m.x * 0.004, 1.0, m.y * 0.004)) + 0.3 * SkyWetNoise(float3(m.x * 0.017, 2.0, m.y * 0.017)) + 0.15 * SkyWetNoise(float3(m.x * 0.09, 3.0, m.y * 0.09)), floe = smoothstep(0.0, 0.03, g - lerp(0.8, 0.28, pack));
                    color = lerp(color, float3(0.72, 0.77, 0.82) * (0.85 + 0.3 * g) * (light * saturate(sun.direction.y) + sky), floe);
                }
                return half4(color, 1.0);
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
            float4 Vert(float4 v : POSITION) : SV_POSITION { precise float3 p = SeaPosition(v.xyz); precise float4 cs = TransformWorldToHClip(p); return cs; }
            half Frag(float4 p : SV_POSITION) : SV_Target { return p.z; }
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
            float4 Vert(float4 v : POSITION) : SV_POSITION { precise float3 p = SeaPosition(v.xyz); precise float4 cs = TransformWorldToHClip(p); return cs; }
            half4 Frag() : SV_Target { return MC_DepthNormalsOut(float3(0, 1, 0)); }
            ENDHLSL
        }
    }
    FallBack Off
}
