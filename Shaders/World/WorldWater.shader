// The sea of the World scene until the water system draws it: a level sheet to the horizon. How deep it is and what lies on its floor come from the pictures of the ground (WorldGroundPaint: alpha).
Shader "MarchingCubes/World Water"
{
    Properties
    {
        [NoScaleOffset] _Near ("From above, near", 2D) = "gray" {}
        [NoScaleOffset] _Mid ("Further off", 2D) = "gray" {}
        [NoScaleOffset] _Far ("Far", 2D) = "gray" {}
        [NoScaleOffset] _Wide ("Farther", 2D) = "gray" {}
        [NoScaleOffset] _Vast ("To the horizon", 2D) = "gray" {}
        _NearRect ("Corner (xz), 1 / side, 1 = there", Vector) = (0, 0, 0, 0)
        _MidRect ("The same", Vector) = (0, 0, 0, 0)
        _FarRect ("The same", Vector) = (0, 0, 0, 0)
        _WideRect ("The same", Vector) = (0, 0, 0, 0)
        _VastRect ("The same", Vector) = (0, 0, 0, 0)
        _SeaAt ("Middle (xz), height (y), how far it reaches (w)", Vector) = (0, 0, 0, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+10" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _NearRect, _MidRect, _FarRect, _WideRect, _VastRect, _SeaAt;
        CBUFFER_END
        float3 SeaPosition(float3 v) { float2 s = v.xz * v.xz; s *= s; return float3(_SeaAt.x + sign(v.x) * s.x * _SeaAt.w, _SeaAt.y, _SeaAt.z + sign(v.z) * s.y * _SeaAt.w); }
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
            TEXTURE2D(_Near); TEXTURE2D(_Mid); TEXTURE2D(_Far); TEXTURE2D(_Wide); TEXTURE2D(_Vast); SAMPLER(sampler_Near);
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };
            Varyings Vert(float4 v : POSITION) { Varyings o; precise float3 p = SeaPosition(v.xyz); precise float4 cs = TransformWorldToHClip(p); o.positionWS = p; o.positionCS = cs; return o; }

            void Lay(TEXTURE2D(map), float4 rect, float2 p, float2 dx, float2 dy, inout float4 c)
            {
                float2 uv = (p - rect.xy) * rect.z, off = abs(uv - 0.5); float on = rect.w * smoothstep(0.5, 0.44, max(off.x, off.y));
                [branch] if (on > 0.0) c = lerp(c, SAMPLE_TEXTURE2D_GRAD(map, sampler_Near, uv, dx * rect.z, dy * rect.z), on);
            }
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
                float3 p = i.positionWS; float away = distance(_WorldSpaceCameraPos, p);
                float2 s = Ripple(p.xz, away) * (_SeaAt.w < 1000.0 ? 0.3 : 1.0); float3 n = normalize(float3(-s.x, 1.0, -s.y)), v = normalize(_WorldSpaceCameraPos - p);
                float2 dx = ddx(p.xz), dy = ddy(p.xz); float4 bed = float4(0.02, 0.05, 0.07, 1.0);
                Lay(_Vast, _VastRect, p.xz, dx, dy, bed); Lay(_Wide, _WideRect, p.xz, dx, dy, bed); Lay(_Far, _FarRect, p.xz, dx, dy, bed); Lay(_Mid, _MidRect, p.xz, dx, dy, bed); Lay(_Near, _NearRect, p.xz, dx, dy, bed);
                float deep = 64.0 * bed.a * bed.a, way = deep * (1.0 + 1.0 / max(sqrt(1.0 - (1.0 - v.y * v.y) / 1.78), 0.3));      // down with the sun, up to the eye
                Light sun = GetMainLight(); float3 light = sun.color * SkySunShadow(p), sky = SampleSH(float3(0, 1, 0)), day = light * saturate(sun.direction.y) + sky;
                float3 body = lerp(float3(0.012, 0.075, 0.105), float3(0.004, 0.020, 0.042), 1.0 - exp(-deep / 60.0));
                float3 color = day * (bed.rgb * exp(-way * float3(0.32, 0.075, 0.055)) + body * (1.0 - exp(-way * 0.11)));
                float3 r = reflect(-v, n), h = normalize(v + sun.direction); r = normalize(float3(r.x, abs(r.y) + 0.22, r.z));      // the faces of the waves one sees lean towards the eye and mirror a higher sky
                float f = 0.02 + 0.98 * pow(1.0 - saturate(dot(n, v)), 5.0); f = min(f, lerp(0.42, 0.5, saturate(away / 20000.0)));      // for the same reason never a mirror
                float a2 = lerp(0.004, 0.03, saturate(away / 6000.0)), nh = saturate(dot(n, h)), d = nh * nh * (a2 - 1.0) + 1.0;
                color = color * (1.0 - f) + SkyWetSky(r) * f + light * min(a2 / (d * d) * 0.045, 5.0) * saturate(sun.direction.y * 10.0);
                float surf = saturate(1.0 - deep / 0.45) * smoothstep(0.5, 0.75, SkyWetNoise(float3(p.x * 0.35, 0.35 * _Time.y, p.z * 0.35))) * saturate(1.0 - away / 5000.0) * step(1000.0, _SeaAt.w);      // no surf in a pond
                return half4(lerp(color, 0.75 * day, 0.6 * surf), 1.0);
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
