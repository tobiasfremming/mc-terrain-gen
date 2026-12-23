// The one composite pass of the sky (Scripts/Sky/SkyAir.cs): air on the opaque things, clouds, optics, god rays: AirCompose in SkyAir.hlsl. Before and after it: SkyGrade.hlsl. Last the ground fog (SkyFog.hlsl), dust storms (SkyDust.hlsl), the beams between leaves (SkyLeafRays.hlsl) and the glare of the sun (SkyGlare.hlsl). Second pass: one pixel, how much of the sun is seen and where the land under it ends.
Shader "Hidden/Marching Cubes/Sky Composite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "SkyComposite"
            Cull Off ZWrite Off ZTest Always

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define SKY_COMPOSE
            #include "SkyAir.hlsl"
            #include "SkyGrade.hlsl"
            #include "SkyFog.hlsl"
            #include "SkyDust.hlsl"
            #include "SkyLeafRays.hlsl"
            #include "SkyGlare.hlsl"

            Texture2D<float4> _AirScene;

            struct V { float4 p : SV_POSITION; nointerpolation float4 at : TEXCOORD0; nointerpolation float4 sun : TEXCOORD1; nointerpolation float4 more : TEXCOORD2; };
            void Once(inout V o)
            {
                SkyGlareIn g = (SkyGlareIn)0;
                [branch] if (_SkyGlareOn.w > 0.5) { s_SkySunDrop = _SkyGlareSeen[uint2(0, 0)].z; if (_SkyGlareOn.x + _SkyGlareOn.y > 0.0) g = SkyGlareOnce(); }
                o.at = g.at; o.sun = g.sun; o.more = g.more;
            }
            V Vert(uint id : SV_VertexID) { V o; o.p = GetFullScreenTriangleVertexPosition(id); Once(o); return o; }

            float4 Frag(V i) : SV_Target
            {
                float4 p = i.p;
                int2 at = (int2)p.xy;
                float2 uv = p.xy / _AirSize.xy;
                float3 x = _AirScene[at].rgb;
                float depth = _AirDepth[at];
                [branch] if (_SkyNightEye.x + _SkyNightEye.y > 0.0 && depth != _AirDepthParams.w) x = SkyNightEye(x);
                [branch] if (_SkyNightEye.w > 0.0 && depth != _AirDepthParams.w) x = SkyDayShade(x);
                [branch] if (_SkyFogOn.x > 0.5 && depth == _AirDepthParams.w) x = AirStars(x, normalize(AirRay(uv)), SkyFogAt(uv, 1e9).a);
                [branch] if (_SkyGlareOn.w > 0.5) s_SkySunDrop = _SkyGlareSeen[uint2(0, 0)].z;
                x = AirCompose(uv, x, depth);
                [branch] if (_SkyCover.x + _SkyCoverDrift.y > 0.0)
                {
                    float3 ray = AirRay(uv), d = normalize(ray);
                    float w;
                    // only where there is cloud: past the edge of the cover the sky keeps its colour
                    [branch] if (depth == _AirDepthParams.w)
                    {
                        float2 cloud = _AirParts.x > 0.5 ? _SkyCloudData.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).xy : 0.0;
                        w = (_SkyCoverDrift.y > 0.0 && _AirParts.x > 0.5 ? SkyCoverAt(d, cloud.y) : _SkyCover.x) * (1.0 - smoothstep(0.35, 0.95, cloud.x));
                    }
                    else w = _SkyCover.x * smoothstep(0.1, 1.0, 1000.0 * AirKm(depth, ray) / max(1.0, _SkyHaze.w));
                    [branch] if (w > 0.0) x = SkyCoverBase(x, d, w);
                }
                [branch] if (_SnowVeil.x > 0.0) x = SkySnowOver(x, 1000.0 * float3(_AirEye.y, _AirEye.x, _AirEye.z), normalize(AirRay(uv)), 1000.0 * AirKm(depth, AirRay(uv)));
                // ground fog lies before all of it; from above the clouds they hide it
                [branch] if (_SkyFogOn.x > 0.5)
                {
                    float4 fog = SkyFogAt(uv, depth == _AirDepthParams.w ? 1e9 : 1.0 / max(1e-7, _AirDepthParams.x * depth + _AirDepthParams.y));
                    float low = 1e9, seen = 1.0;
                    [unroll] for (int k = 0; k < CL_LAYERS; k++) { float4 a = _SkyCloudL[k * 4]; low = min(low, a.z * a.w > 0.0 ? a.x : 1e9); }
                    [branch] if (_AirParts.x > 0.5 && _AirEye.x > low) seen = lerp(1.0, _SkyCloudData.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).x, saturate(4.0 * (_AirEye.x - low)));
                    [branch] if (_SkyFlashB.x > 0.0001) fog.rgb += (1.0 - fog.a) * 0.65 * SkyLightningGround(float3(_AirEye.y, _AirEye.x, _AirEye.z)) * _SkyExposure.x;
                    x = lerp(x, x * fog.a + fog.rgb, seen);
                }
                [branch] if (_SkyDustOn.x > 0.5) x = SkyDustOver(x, uv, depth);
                [branch] if (_SkyLeafOn.x > 0.5)
                {
                    float to = depth == _AirDepthParams.w ? 1e9 : 1.0 / max(1e-7, _AirDepthParams.x * depth + _AirDepthParams.y); float3 beams = SkyLeafRays(uv, to);
                    [branch] if (_SkyDustOn.x > 0.5) beams *= SkyDustThrough(uv, min(to, 25.0));
                    x += beams;
                }
                [branch] if (i.sun.r + i.more.y > 0.0) { SkyGlareIn g; g.at = i.at; g.sun = i.sun; g.more = i.more; x += SkyGlare(normalize(AirRay(uv)), g); }
                // the camera's picture has 6 bits a colour (blue 5): the prototype's dither, one step of it
                float n = frac(52.9829189 * frac(dot(p.xy, float2(0.06711056, 0.00583715)))) - 0.5;
                return float4(max(0.0, x * (1.0 + _AirParts.w * n * float3(1.0, 1.0, 2.0) / 96.0)), 1.0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "SkyGlareSeen"
            Cull Off ZWrite Off ZTest Always

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define SKY_COMPOSE
            #include "SkyAir.hlsl"
            #include "SkyFog.hlsl"
            #include "SkyDust.hlsl"
            #include "SkyGlare.hlsl"
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }
            float4 Frag() : SV_Target { return SkyGlareLook(); }
            ENDHLSL
        }
    }
}
