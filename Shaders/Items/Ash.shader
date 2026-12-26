// What a fire leaves on the ground (Scripts/Items/AshBeds.cs): scorched earth with a soft edge, then low grey ash that breaks up into flecks and grains at its edge, with crumbs of coal and a few embers.
// Laid over whatever stands on the screen by the depth texture, as Shaders/Break/GroundCover.shader does: where the ground or a log comes through, it fades instead of ending in a line.
// Drawn by Scripts/Items/GroundLayer.cs, before the flames.
//   TEXCOORD0  x kg of char per m2, y deg C, z how scorched 0..1
Shader "MarchingCubes/Ash"
{
    Properties
    {
        _AshColor("Ash (linear)", Vector) = (0.085, 0.083, 0.081, 0)
        _ScorchColor("Scorched earth (linear)", Vector) = (0.020, 0.016, 0.013, 0)
        _AshFull("kg/m2 that covers the ground", Float) = 3.5
        _AshHigh("Highest (m)", Range(0, 0.05)) = 0.025
        _EmberLight("Light of the embers", Range(0, 4)) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-390" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "GroundLayer" }
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            Cull Back ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _AshColor, _ScorchColor; float _AshFull, _AshHigh, _EmberLight;
            CBUFFER_END
            #include "../Fire/FireNear.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "WoodLook.hlsl"

            struct A { float3 p : POSITION; float3 n : NORMAL; float3 uv : TEXCOORD0; };
            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; float3 uv : TEXCOORD2; float fog : TEXCOORD3; };
            V Vert(A i)
            {
                V o; o.ws = TransformObjectToWorld(i.p); o.ws.y += 0.002 + _AshHigh * (1.0 - exp(-i.uv.x / (2.0 * _AshFull))); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.uv = i.uv; o.fog = ComputeFogFactor(o.pos.z); return o;
            }
            // Loose bits on a plane, one to a cell of size 1, share of the cells taken: bits of all sizes, most of them small, long or blunt, with a broken outline (rough: noise 0..1).
            // x 1 in the middle .. 0 at the edge and outside, y its own number
            float2 Bits(float2 p, float share, float rough, float seed)
            {
                p += 0.22 * (float2(rough, 1.0 - rough) - 0.5); float2 c = floor(p), best = 0.0;
                [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
                {
                    float3 k = float3(c + float2(x, y), seed); float h = WoodHash(k), grow = saturate((share - WoodHash(k + float3(0, 0, 5))) * 5.0);
                    float2 d = p - k.xy - 0.5 - 0.95 * (float2(WoodHash(k + float3(0, 0, 11)), WoodHash(k + float3(0, 0, 17))) - 0.5); float a = 6.2832 * WoodHash(k + float3(0, 0, 23)), sn, cs; sincos(a, sn, cs); d = float2(d.x * cs + d.y * sn, d.y * cs - d.x * sn); d.y *= 1.1 + 1.3 * frac(h * 13.0);
                    float t = atan2(d.y, d.x + 1e-5), r = max(lerp(0.14, 0.54, h * sqrt(h)) * grow * (1.0 + 0.16 * sin(3.0 * t + 40.0 * h) + 0.10 * sin(5.0 * t + 90.0 * h)), 1e-4), v = saturate(1.0 - length(d) / r); if (v > best.x) best = float2(v, h);
                }
                return best;
            }
            half4 Frag(V i) : SV_Target
            {
                float cover = 1.0 - exp(-i.uv.x / _AshFull); clip(max(cover, i.uv.z) - 0.004); float3 at = i.ws, eye = GetWorldSpaceNormalizeViewDir(i.ws), up = normalize(i.n); float2 suv = i.pos.xy / _ScaledScreenParams.xy;
                // what is really there, seen through this point: how far it stands out of the ash, or lies under it
                float3 there = ComputeWorldSpacePosition(suv, SampleSceneDepth(suv), UNITY_MATRIX_I_VP); float out_ = dot(there - i.ws, up), slack = 1.0 + distance(i.ws, _WorldSpaceCameraPos) / 40.0, gate = (1.0 - smoothstep(0.006 * slack, 0.022 * slack, out_)) * (1.0 - smoothstep(0.05 * slack, 0.09 * slack, -out_)); clip(gate - 0.004);
                float near = saturate(1.5 - 200.0 * length(fwidth(at.xz))), far = saturate(1.5 - 40.0 * length(fwidth(at.xz)));
                float big = WoodNoise(at * 11.0 + 3.0), mid = lerp(0.5, WoodNoise(at * 37.0), far), small = lerp(0.5, WoodNoise(at * 130.0 + 7.0), near), fine = lerp(0.5, WoodNoise(at * 420.0), near), ragged = 0.55 * big + 0.24 * mid + 0.13 * small + 0.08 * fine, wide = WoodNoise(at * 4.5 + 23.0);
                // at the edge flecks and grains, inside it closes
                float ash = smoothstep(0.0, 0.30, cover * 1.30 - 0.75 * ragged - 0.30 * wide), scorch = 0.88 * smoothstep(0.05, 0.95, i.uv.z * 1.25 - 0.30 * ragged), a = 1.0 - (1.0 - 0.94 * ash) * (1.0 - scorch);
                // coal lies where char has fallen, on the ash and beside it
                // coal lies where char has fallen, on the ash and beside it: broken bits of 3 to 13 mm. Further off they run together into a darker ash
                float lies = 0.75 * smoothstep(0.01, 0.45, cover) * smoothstep(0.22, 0.68, 0.7 * big + 0.3 * mid), wideBit = saturate(100.0 * length(fwidth(at.xz))); float2 bit = Bits(at.xz * 80.0 + 1.6 * float2(big, mid), lies, small, 3.0); float coal = lerp(smoothstep(0.0, 0.12 + wideBit, bit.x), 0.16 * lies, 1.0 - far);
                float3 grey = _AshColor.rgb * (0.55 + 0.6 * big + 0.3 * mid) * (0.75 + 0.5 * small), albedo = lerp(_ScorchColor.rgb * (0.7 + 0.6 * small), grey, ash / max(ash + scorch * (1.0 - ash), 1e-3)); albedo = lerp(albedo, (0.010 + 0.016 * fine) * (0.7 + 0.8 * bit.y), coal); a = max(a, coal * 0.95);
                // embers: bits that glow from their middle outwards, soft at the edge, with a faint light on the ash round them
                float hot = saturate((i.uv.y - 330.0) / 350.0), alive = hot * smoothstep(0.05, 0.4, cover) * smoothstep(0.30, 0.65, WoodNoise(at * 15.0 + float3(0.0, 0.3 * _Time.y, 0.0))); float2 live = Bits(at.xz * 95.0 + 31.0 + 1.6 * float2(mid, big), 0.85 * alive, fine, 9.0);
                float core = live.x * (2.0 - live.x) * (0.4 + 0.8 * live.y), ember = lerp(0.05 * alive, alive * core, far) + 0.06 * alive * mid * mid;
                float3 n = normalize(up + near * 0.55 * float3(small - 0.5, 0.0, fine - 0.5) + far * 0.3 * float3(big - WoodNoise(at * 11.0 + float3(0.4, 0, 0) + 3.0), 0.0, big - WoodNoise(at * 11.0 + float3(0, 0, 0.4) + 3.0)));
                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = eye; d.shadowCoord = TransformWorldToShadowCoord(i.ws);
                d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = suv; d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData s = (SurfaceData)0; s.albedo = albedo; s.smoothness = 0.03; s.occlusion = 1.0; s.emission = _EmberLight * ember * lerp(float3(0.8, 0.04, 0.002), float3(1.6, 0.34, 0.02), saturate(ember)); s.alpha = 1.0;
                half4 c = UniversalFragmentPBR(d, s); c.rgb = MixFog(c.rgb, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(c.rgb, a * gate);
            }
            ENDHLSL
        }
    }
}
