// The drops, flakes and, in a dust storm, the sand round the camera (Scripts/Sky/SkyPrecip.cs; simulated by CSParticles in SkyPrecip.compute). No mesh: a quad per particle, stretched
// along the way it moves past the camera while a shutter is open: long streaks for rain, tumbling flakes for snow. Never thinner than a pixel; what
// is lost in size is taken off the opacity instead (renderNearSnow of the prototype), so nothing flickers. Transparent, after the sky.
Shader "MarchingCubes/SkyPrecip"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" }
            HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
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

            float4 _PrNear;         // xyz the camera, w 0..1 how open the sky is over it
            float4 _PrAhead;        // xz, w as in SkyPrecip.compute
            #define SNOW_BIG 0.0175
            #define SNOW_ONE 0.41
            #define SNOW_SHEET 0.22 // half its width, m

            float4 _PrSand;         // x share of sand, z of that the share of puffs, w size of the grains
            float4 _PrSandLight;    // rgb what the dust round the camera sends to the eye, w what it takes of a grain's light (1 / m)
            float4 _PrSandRun;      // xy the way the sand goes, z how far it has gone (m), w how fast it goes on the whole (m/s)
            float4 _SnowVeil;       // w how much it snows
            float4 _PrWhite;        // in a snowstorm: x 0..1 how thick it is here, y what it takes of a flake (1 / m); _PrSandLight is then the light of the blown snow

            static float s_grow = 0.0;     // px a quad reaches beyond the thing it shows, for FragMark
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation half4 color : COLOR;    // premultiplied by its own alpha
                float2 uv : TEXCOORD0;                  // -1..1
                nointerpolation half3 shape : TEXCOORD1;    // x 1 snow, 2 a grain of sand, 3 a puff, 4 a sheet of fine grains, 5 a sheet of flakes, 6 a flake too close to be sharp, y how wide on screen (px), z turn
            };

            float Rand(uint seed, uint salt)
            {
                uint v = seed ^ (salt * 0x9E3779B9u), s = v * 747796405u + 2891336453u, w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
                return (((w >> 22u) ^ w) >> 8) * (1.0 / 16777216.0);
            }
            float HG(float mu, float g) { float q = max(0.001, 1.0 + g * g - 2.0 * g * mu); return (1.0 - g * g) / (4.0 * PI * q * sqrt(q)); }

            float LastOf(SkyDrop p) { return saturate(4.0 * (lerp(3.0, 7.0, Rand(p.seed, 28)) - p.age)); }      // PrLife of SkyPrecip.compute: they go softly

            // Sand has the light of the dust it flies in: a little lighter or darker than what is behind it, and bright only towards the sun. Most of it is too fine to be seen one by
            // one: a fifth of the particles are sheets of some twenty grains each (Grains). It comes in gusts that race by. A grain is a few times as long as it is wide: never a line
            #define SHEET 0.105
            Varyings Sand(SkyDrop p, uint iid, float2 corner)
            {
                bool puff = Rand(iid, 12) < _PrSand.z; float kind = Rand(iid, 14); bool sheet = !puff && kind < 0.26, big = !puff && kind > 0.955;
                float3 toCam = _WorldSpaceCameraPos - p.pos, v = p.vel - _PrCamera.xyz; float dist = max(length(toCam), 1e-3), pixel = 2.0 * dist / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y); float3 V = toCam / dist;
                float r = Rand(iid, 13), size = puff ? lerp(0.35, 1.10, r) : sheet ? SHEET : _PrSand.w * (big ? lerp(0.006, 0.012, r) : lerp(0.0016, 0.0056, r * r)), wide = max(size, 0.7 * pixel);
                float3 across = v - V * dot(v, V); float speed = length(across); float3 A = speed > 0.05 ? across / speed : normalize(UNITY_MATRIX_V[1].xyz), S = normalize(cross(A, V));
                float along = puff ? size * (1.0 + min(0.6, 0.06 * speed)) : sheet ? 1.5 * wide : wide + min(0.0025 * speed, 3.5 * wide), age = p.age / lerp(1.2, 2.8, Rand(p.seed, 5));
                float2 off = abs(p.pos.xz - _PrBox.xz) / _PrBox.w; float alpha = (1.0 - smoothstep(0.70, 1.0, max(off.x, off.y))) * exp(-_PrSandLight.w * dist) * saturate((_PrDraw.x - iid) / max(1.0, 0.06 * _PrDraw.x));
                // gusts: long sheets of thicker and thinner sand, about as fast as the grains
                float2 bent = p.pos.xz - clamp(0.45 * (p.vel.xz - _PrSandRun.xy * _PrSandRun.w), -7.0, 7.0);      // the bands bend where the wind does
                float2 g = float2(dot(bent, _PrSandRun.xy) - _PrSandRun.z, dot(bent, float2(-_PrSandRun.y, _PrSandRun.x))); float h = p.pos.y;
                float gust = sin(0.31 * g.x + 1.3 * sin(0.23 * g.y + 0.4 * h)) + sin(0.83 * g.y + 1.7 * h + 1.5 * sin(0.17 * g.x)) + 0.7 * sin(0.67 * g.x - 0.59 * g.y + 1.1 * h); gust = 1.15 * smoothstep(-0.5, 1.5, gust);      // in clumps, with thin air between them
                alpha *= puff ? 0.12 * smoothstep(0.0, 0.25, age) * (1.0 - smoothstep(0.5, 1.0, age)) * smoothstep(2.5, 6.0, dist) : gust * saturate(p.age * 10.0) * LastOf(p) * (sheet ? 0.95 * smoothstep(1.0, 2.6, dist) : big ? 0.35 * smoothstep(0.5, 1.4, dist) : 0.95 * min(1.0, size / wide) * smoothstep(0.4, 1.0, dist));
                float sun = pow(saturate(dot(-V, GetMainLight().direction)), 8.0), light = (puff ? 1.0 : sheet ? 1.1 : Rand(iid, 15) < 0.3 ? 0.5 : lerp(1.1, 1.9, Rand(iid, 16))) * (1.0 + 0.9 * sun);
                corner *= 1.0 + s_grow * pixel / float2(wide, along); Varyings o; float3 at = p.pos + S * (corner.x * wide) + A * (corner.y * along);
                o.positionCS = alpha > (sheet ? 0.05 : 0.002) ? TransformWorldToHClip(at) : float4(2.0, 2.0, 2.0, 1.0); o.color = half4(_PrSandLight.rgb * light * alpha, alpha);
                o.uv = corner; o.shape = half3(puff ? 3.0 : sheet ? 4.0 : 2.0, wide / pixel, 6.2831853 * Rand(p.seed, 10)); return o;
            }
            // Fine grains on a sheet, one in each of 5 x 4 cells: x how much of the pixel they cover, y how light they are. px: half its width in pixels
            float2 Grains(float2 q, float px, float seed, float grow)
            {
                float2 c = (q * 0.5 + 0.5) * float2(5.0, 4.0), id = floor(c); float4 h = frac(sin(dot(id, float2(12.9898, 78.233)) + seed * 7.13 + float4(0.0, 1.7, 3.1, 4.9)) * 43758.5453);
                float2 f = (c - id - 0.5 - 0.75 * (h.xy - 0.5)) * float2(0.4, 0.75) * px; 
                float grain = _PrSand.w * lerp(0.0016, 0.0048, h.z * h.z) / SHEET * px, wide = max(grain, 0.7);
                float2 size = float2(wide, 3.0 * wide) + grow; float a = saturate(1.0 - dot(f / size, f / size)); return float2(a * a * min(1.0, grain / wide) * (h.w < 0.85), frac(h.w * 7.0) < 0.3 ? 0.5 : lerp(1.0, 1.7, frac(h.w * 13.0)));
            }

            // Snow. Beyond some 10 m a flake is less than a pixel, so there each particle is a sheet of up to twelve; a few big soft ones pass close to the eye. They are nearly twice as light as
            // the veil behind them (SkySnowOver), before the sky as before land and trees: in the grey of the sky dark ones are not seen
            Varyings Snow(SkyDrop p, uint iid, float2 corner)
            {
                float kind = Rand(iid, 17); bool near = kind < _PrAhead.w; kind = (kind - _PrAhead.w) / max(1e-3, 1.0 - _PrAhead.w); bool sheet = !near && kind > SNOW_ONE, big = !near && kind < SNOW_BIG; float half_ = near ? 9.0 : sheet ? 30.0 : big ? 4.5 : _PrBox.w;
                float3 toCam = _WorldSpaceCameraPos - p.pos, v = p.vel - _PrCamera.xyz; float dist = max(length(toCam), 1e-3), pixel = 2.0 * dist / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y); float3 V = toCam / dist;
                float r = Rand(p.seed, 8), turn = _PrDraw.w * lerp(1.5, 5.0, Rand(p.seed, 9)) + 6.2831853 * Rand(p.seed, 10), flat = lerp(0.45, 1.0, abs(cos(turn)));
                float size = sheet ? SNOW_SHEET : big ? lerp(0.014, 0.026, r) : (near ? lerp(0.0045, 0.0240, r * r) : lerp(0.0065, 0.0190, r * r)) * flat; if (!sheet) size = min(size, (big ? 22.0 : 13.0) * pixel); float wide = max(size, 0.9 * pixel);      // none is a plate before the eye
                float3 across = v - V * dot(v, V); float speed = length(across), blur = 0.15 * speed * _PrDraw.z;      // m a flake moves while the shutter is open
                float3 A = speed > 0.05 ? across / speed : normalize(UNITY_MATRIX_V[1].xyz), S = normalize(cross(A, V)); float along = sheet ? wide : wide + min(blur, 4.0 * wide);
                float2 centre = _PrNear.xz + _PrAhead.xz * half_, off = abs(p.pos.xz - centre) / half_;
                float alpha = (1.0 - smoothstep(0.70, 1.0, max(off.x, off.y))) * saturate(p.age * (sheet ? 2.0 : 8.0)) * LastOf(p) * saturate((_PrDraw.x - iid) / max(1.0, 0.06 * _PrDraw.x)) * _PrCamera.w;
                alpha *= sheet ? 0.9 * smoothstep(8.0, 13.0, dist) * _PrNear.w : big ? 0.38 * smoothstep(0.7, 1.6, dist) : 0.92 * min(1.0, size / wide) * lerp(1.0, wide / along, 0.6) * smoothstep(0.5, 1.6, dist);
                Light sun = GetMainLight(); sun.color *= SkySunShadow(p.pos);
                half3 light = (half3)((0.6 * _PrUpLight.rgb + 0.4 * _PrSideLight.rgb) * _PrLight) + sun.color * (half)(_PrSunLight * (0.12 + 1.2 * HG(dot(-V, sun.direction), 0.30))) + (half3)(_SkyFlash.rgb * _SkyExposure.x * 0.55);
                light = lerp(light, dot(light, half3(0.2126, 0.7152, 0.0722)), 0.6h) * 1.85h;      // snow is white, not the blue of the sky
                [branch] if (_PrWhite.x > 0.0) { alpha *= lerp(1.0, exp(-_PrWhite.y * dist), _PrWhite.x); light = lerp(light, (half3)_PrSandLight.rgb * (half)lerp(1.25, 1.75, Rand(p.seed, 26)), (half)_PrWhite.x); }      // with the snow it flies in, only lighter
                corner *= 1.0 + s_grow * pixel / float2(wide, along); Varyings o; o.positionCS = alpha > 0.002 && p.age >= 0.0 ? TransformWorldToHClip(p.pos + S * (corner.x * wide) + A * (corner.y * along)) : float4(2.0, 2.0, 2.0, 1.0);
                o.color = half4(light * alpha, alpha); o.uv = corner;
                o.shape = half3(sheet ? 5.0 : big ? 6.0 : 1.0, wide / pixel, sheet ? floor(200.0 * Rand(p.seed, 10)) + 0.99 * saturate(blur / 0.12) : turn); return o;
            }
            // How much of the pixel the flakes of a sheet cover: in light snow in some, in heavy snow in most of 4 x 3 cells. px: half its width in pixels; z: which sheet, and behind the point how far they moved (0.12 m)
            float Flakes(float2 q, float px, float z, float grow)
            {
                float2 c = (q * 0.5 + 0.5) * float2(4.0, 3.0), id = floor(c); float4 h = frac(sin(dot(id, float2(12.9898, 78.233)) + floor(z) * 7.13 + float4(0.0, 1.7, 3.1, 4.9)) * 43758.5453);
                float2 f = (c - id - 0.5 - 0.6 * (h.xy - 0.5)) * float2(0.5, 0.6667) * px; float r = lerp(0.011, 0.028, h.z * h.z) / SNOW_SHEET * px, wide = max(r, 0.8), along = wide + min(frac(z) * 0.12 / SNOW_SHEET * px, 2.0 * wide);
                float b = dot(f / (float2(wide, along) + grow), f / (float2(wide, along) + grow)); return saturate(1.4 - 1.4 * b) * min(1.0, r / wide) * lerp(1.0, wide / along, 0.6) * (h.w < lerp(0.25, 0.85, smoothstep(0.1, 0.7, _SnowVeil.w)));
            }

            Varyings Vert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                SkyDrop p = _PrDrops[iid];
                uint c = vid < 3u ? vid : (vid == 3u ? 2u : (vid == 4u ? 1u : 3u));
                float2 corner = float2((c & 1u) ? 1.0 : -1.0, (c & 2u) ? 1.0 : -1.0);
                [branch] if (Rand(iid, 11) < _PrSand.x) return Sand(p, iid, corner);
                [branch] if (Rand(iid, 1) < _PrDraw.y) return Snow(p, iid, corner);
                float3 toCam = _WorldSpaceCameraPos - p.pos;
                float dist = max(length(toCam), 1e-3), pixel = 2.0 * dist / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
                float3 V = toCam / dist, v = p.vel - _PrCamera.xyz;
                float r = Rand(p.seed, 8), size = lerp(0.0012, 0.0024, r);      // half width, m; wider than it is, or it is not seen
                float wide = max(size, 0.7 * pixel);
                float3 across = v - V * dot(v, V);
                float speed = length(across);
                float3 A = speed > 0.05 ? across / speed : normalize(UNITY_MATRIX_V[1].xyz), S = normalize(cross(A, V));
                float along = 0.5 * speed * _PrDraw.z + max(size, 0.7 * pixel);
                corner *= 1.0 + s_grow * pixel / float2(wide, along);
                float3 at = p.pos + S * (corner.x * wide) + A * (corner.y * along);

                float alpha = 0.74;
                alpha *= min(1.0, size / wide) * min(1.0, 3.0 * max(size, 0.7 * pixel) / along + 0.55);   // light spread along the streak
                float2 off = abs(p.pos.xz - _PrBox.xz) / _PrBox.w;
                alpha *= (1.0 - smoothstep(0.70, 1.0, max(off.x, off.y))) * smoothstep(0.5, 1.6, dist) * saturate(p.age * 8.0);
                alpha *= saturate((_PrDraw.x - iid) / max(1.0, 0.06 * _PrDraw.x)) * _PrCamera.w;

                Light sun = GetMainLight();
                sun.color *= SkySunShadow(p.pos);
                float mu = dot(-V, sun.direction);
                half3 sky = (half3)_PrUpLight.rgb, side = (half3)_PrSideLight.rgb;
                half3 light = 0.45h * sky + 0.35h * side;
                float glow = 1.6 * (0.76 * HG(mu, 0.63) + 0.24 / (4.0 * PI));
                light = light * (half)_PrLight + sun.color * (half)(_PrSunLight * glow) + (half3)(_SkyFlash.rgb * _SkyExposure.x);

                Varyings o;
                o.positionCS = alpha > 0.002 && p.age >= 0.0 ? TransformWorldToHClip(at) : float4(2.0, 2.0, 2.0, 1.0);
                o.color = half4(light * alpha, alpha);
                o.uv = corner;
                o.shape = half3(0.0, wide / pixel, Rand(iid, 18));
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 q = i.uv;
                float a;
                [branch] if (i.shape.x > 4.5)
                {
                    [branch] if (i.shape.x < 5.5) return i.color * (half)Flakes(q, i.shape.y, i.shape.z, 0.0);
                    a = saturate(1.0 - dot(q, q)); return i.color * (half)(a * a);
                }
                [branch] if (i.shape.x > 1.5)
                {
                    [branch] if (i.shape.x > 3.5) { float2 g = Grains(q, i.shape.y, i.shape.z, 0.0); return half4(i.color.rgb * (half)(g.x * g.y), i.color.a * (half)g.x); }
                    float b = dot(q, q), soft = 1.0;
                    [branch] if (i.shape.x > 2.5)
                    {
                        b += 0.35 * (sin(5.0 * q.x + i.shape.z) * sin(4.0 * q.y + 1.7 * i.shape.z) + 0.6 * sin(9.0 * q.x - 6.0 * q.y + 2.3 * i.shape.z)) * saturate(2.0 * dot(q, q));       // ragged
                        soft = saturate((LinearEyeDepth(LoadSceneDepth((uint2)i.positionCS.xy), _ZBufferParams) - i.positionCS.w) / 0.5) * saturate(4.0 - 4.0 * dot(q, q));      // no edge where it touches the ground
                    }
                    a = saturate(1.0 - b); return i.color * (half)(a * a * soft);
                }
                if (i.shape.x > 0.5)
                {
                    float d = length(q), lobes = 0.80 + 0.20 * cos(6.0 * (atan2(q.y, q.x) + i.shape.z)) * saturate(0.25 * i.shape.y - 0.5);   // six arms, close up only
                    a = 1.0 - smoothstep(0.23 * lobes, lobes, d);
                }
                else a = (1.0 - q.x * q.x) * (1.0 - q.y * q.y);
                return i.color * (half)a;
            }

            // Temporal anti-aliasing blends a new picture in at a tenth. What moves by itself and has no motion vector keeps that tenth: a flake, grain or drop of a pixel or two is as
            // good as gone. So where one is seen this writes a motion vector that points out of the picture (forward, in screen widths): there URP's TAA (Medium and better) takes the new
            // picture whole, and the next one, without the flake, clamps it away again. In a snowstorm only some of the flakes: else half the picture would be without anti-aliasing, and trees and grass would shimmer. The others blur into the driven snow. One pixel wider, for TAA takes the vector of the nearest of nine. SkyPrecip.Mark draws it.
            Varyings VertMark(uint vid : SV_VertexID, uint iid : SV_InstanceID) 
            {
                s_grow = 1.2; Varyings o = Vert(vid, iid);
                [branch] if (_PrWhite.x > 0.0) { float keep = o.shape.x > 4.5 && o.shape.x < 5.5 ? 0.12 : 0.5; if (Rand(iid, 27) > lerp(1.0, keep, _PrWhite.x)) o.positionCS = float4(2.0, 2.0, 2.0, 1.0); }
                return o;
            }
            float4 FragMark(Varyings i) : SV_Target
            {
                bool flake = i.shape.x > 0.5 && i.shape.x < 1.5 || i.shape.x > 5.5; clip(i.color.a - (flake ? lerp(0.10, 0.30, _PrWhite.x) : lerp(0.04, 0.30, _PrWhite.x))); float px = i.shape.y, on;
                [branch] if (i.shape.x > 4.5 && i.shape.x < 5.5) { on = Flakes(i.uv, px, i.shape.z, 1.2); on = min(on, on * i.color.a - 0.30 * (1.0 - _PrWhite.x)); }      // only flakes one sees well: with the faint ones half the picture would be marked in heavy snow
                else if (i.shape.x > 3.5 && i.shape.x < 4.5) on = Grains(i.uv, px, i.shape.z, 1.2).x;
                else if (i.shape.x > 2.5 && i.shape.x < 3.5) on = 0.0;                     // puffs are soft: they need no help
                else if (i.shape.x < 0.5) on = i.shape.z < 0.5 ? 1.0 : 0.0;                // half the drops: whole rain would be far heavier than it was
                else on = 0.85 + 1.2 / max(px, 0.5) - length(i.uv);
                clip(on - 1e-4);
                clip(LinearEyeDepth(LoadSceneDepth((uint2)i.positionCS.xy), _ZBufferParams) - i.positionCS.w);
                return float4(8.0, 8.0, 0.0, 1.0);
            }
            ENDHLSL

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
            ENDHLSL
        }
        Pass
        {
            Name "Mark"
            Tags { "LightMode" = "SkyPrecipMark" }
            Blend Off
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertMark
            #pragma fragment FragMark
            ENDHLSL
        }
    }
}
