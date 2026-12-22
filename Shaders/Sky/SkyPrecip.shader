// The drops and flakes round the camera (Scripts/Sky/SkyPrecip.cs; simulated by CSParticles in SkyPrecip.compute). No mesh: a quad per particle, stretched
// along the way it moves past the camera while a shutter is open: long streaks for rain, tumbling flakes for snow. Never thinner than a pixel; what
// is lost in size is taken off the opacity instead (renderNearSnow of the prototype), so nothing flickers. Transparent, after the sky.
Shader "MarchingCubes/SkyPrecip"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "SkyShadow.hlsl"

            struct SkyDrop { float3 pos; float age; float3 vel; uint seed; };
            StructuredBuffer<SkyDrop> _PrDrops;
            float4 _SkyFlash, _SkyExposure;
            float4 _PrDraw;     // x particles that count (the last ones fade in), y share of snow, z shutter (s), w time (s)
            float4 _PrCamera;   // xyz velocity of the camera (m/s), w opacity
            float4 _PrBox;      // xyz middle of the box, w half its width (m)
            float4 _PrUpLight, _PrSideLight;     // the ambient light from above and from the sides, without a strike's flash
            float _PrLight;     // from the light the scene's materials get to that of the sky behind the drops
            float _PrSunLight;  // the same for the sun or the moon

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation half4 color : COLOR;    // premultiplied by its own alpha
                float2 uv : TEXCOORD0;                  // -1..1
                nointerpolation half3 shape : TEXCOORD1;    // x snow, y how wide on screen (px), z turn
            };

            float Rand(uint seed, uint salt)
            {
                uint v = seed ^ (salt * 0x9E3779B9u), s = v * 747796405u + 2891336453u, w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
                return (((w >> 22u) ^ w) >> 8) * (1.0 / 16777216.0);
            }
            float HG(float mu, float g) { float q = max(0.001, 1.0 + g * g - 2.0 * g * mu); return (1.0 - g * g) / (4.0 * PI * q * sqrt(q)); }

            Varyings Vert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                SkyDrop p = _PrDrops[iid];
                uint c = vid < 3u ? vid : (vid == 3u ? 2u : (vid == 4u ? 1u : 3u));
                float2 corner = float2((c & 1u) ? 1.0 : -1.0, (c & 2u) ? 1.0 : -1.0);
                bool snow = Rand(iid, 1) < _PrDraw.y;
                float3 toCam = _WorldSpaceCameraPos - p.pos;
                float dist = max(length(toCam), 1e-3), pixel = 2.0 * dist / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
                float3 V = toCam / dist, v = p.vel - _PrCamera.xyz;
                float r = Rand(p.seed, 8), turn = _PrDraw.w * lerp(1.5, 5.0, Rand(p.seed, 9)) + 6.2831853 * Rand(p.seed, 10);
                float size = snow ? lerp(0.0038, 0.0110, r) : lerp(0.0012, 0.0024, r);      // half width, m; rain wider than it is, or it is not seen
                float flat = snow ? lerp(0.45, 1.0, abs(cos(turn))) : 1.0;                  // a flake turns its edge toward us and back
                float wide = max(size * flat, 0.7 * pixel);
                float3 across = v - V * dot(v, V);
                float speed = length(across);
                float3 A = speed > 0.05 ? across / speed : normalize(UNITY_MATRIX_V[1].xyz), S = normalize(cross(A, V));
                float along = 0.5 * speed * (snow ? 0.3 : 1.0) * _PrDraw.z + max(size, 0.7 * pixel);
                float3 at = p.pos + S * (corner.x * wide) + A * (corner.y * along);

                float alpha = snow ? 0.90 : 0.74;
                alpha *= min(1.0, size * flat / wide) * min(1.0, 3.0 * max(size, 0.7 * pixel) / along + (snow ? 0.0 : 0.55));   // light spread along the streak
                float2 off = abs(p.pos.xz - _PrBox.xz) / _PrBox.w;
                alpha *= (1.0 - smoothstep(0.70, 1.0, max(off.x, off.y))) * smoothstep(0.5, 1.6, dist) * saturate(p.age * 8.0);
                alpha *= saturate((_PrDraw.x - iid) / max(1.0, 0.06 * _PrDraw.x)) * _PrCamera.w;

                Light sun = GetMainLight();
                sun.color *= SkySunShadow(p.pos);
                float mu = dot(-V, sun.direction);
                half3 sky = (half3)_PrUpLight.rgb, side = (half3)_PrSideLight.rgb;
                half3 light = snow ? 0.75h * sky + 0.25h * side
                                   : 0.45h * sky + 0.35h * side;
                float glow = snow ? 0.12 + 1.2 * HG(mu, 0.30) : 1.6 * (0.76 * HG(mu, 0.63) + 0.24 / (4.0 * PI));
                light = light * (half)_PrLight + sun.color * (half)(_PrSunLight * glow) + (half3)(_SkyFlash.rgb * _SkyExposure.x * (snow ? 0.55 : 1.0));

                Varyings o;
                o.positionCS = alpha > 0.002 && p.age >= 0.0 ? TransformWorldToHClip(at) : float4(2.0, 2.0, 2.0, 1.0);
                o.color = half4(light * alpha, alpha);
                o.uv = corner;
                o.shape = half3(snow ? 1.0 : 0.0, wide / pixel, turn);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 q = i.uv;
                float a;
                if (i.shape.x > 0.5)
                {
                    float d = length(q), lobes = 0.80 + 0.20 * cos(6.0 * (atan2(q.y, q.x) + i.shape.z)) * saturate(0.25 * i.shape.y - 0.5);   // six arms, close up only
                    a = 1.0 - smoothstep(0.23 * lobes, lobes, d);
                }
                else a = (1.0 - q.x * q.x) * (1.0 - q.y * q.y);
                return i.color * (half)a;
            }
            ENDHLSL
        }
    }
}
