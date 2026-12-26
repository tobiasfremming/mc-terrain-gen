// Clods, stones and grains thrown out of a hole (GroundClod in Scripts/Break/GroundCrater.cs). Where each one is follows from the time alone, so they cost no work from frame to
// frame: an arc, a hop and a roll, and then they lie. One draw for a hole's big ones, one for the small.
Shader "MarchingCubes/Ground Clods"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "GroundLook.hlsl"
        struct GroundClod { float3 from; float start; float3 speed; float size; float3 rest; float land; float4 turn; float3 colour; float stay; };     // 80 bytes
        StructuredBuffer<GroundClod> _Clods; uint _ClodsFrom, _ClodsStep; float4 _ClodsWhen;        // born, 0, 0, dents (0 stones: sharp mesh)
        float4 _ClodsDown;                                                              // gravity, m/s2

        float4 _ClodsGreen;                                                             // w 1: this draw is the grass and roots on the clods; rgb the grass
        // The first dirt of a blast (Scripts/Break/GroundSpray.cs): _Clods is for a hole of 1 m under a gravity of 1; w: radius, s a unit of time. Radius 0: not that
        float4 _SprayFoot, _SprayU, _SprayV, _SprayN, _SprayDamp, _SprayDry;

        float3 GroundTurn(float4 q, float3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
        struct A { float3 p : POSITION; float3 n : NORMAL; };
        void GroundClodAt(A a, uint id, out float3 ws, out float3 n, out float3 colour, out float3 os)
        {
            id = id * max(_ClodsStep, 1u) + _ClodsFrom; GroundClod c = _Clods[id]; float age = _Time.y - _ClodsWhen.x;
            if (_SprayFoot.w > 0.0)
            {
                float R = _SprayFoot.w, T = _SprayU.w; float3x3 m = float3x3(_SprayU.xyz, _SprayV.xyz, _SprayN.xyz); c.from = _SprayFoot.xyz + R * mul(c.from, m); c.speed = R / T * mul(c.speed, m); c.rest = _SprayFoot.xyz + R * mul(c.rest, m); c.start *= T; c.land *= T;
                c.size *= R * (1.0 - 0.85 * smoothstep(0.35, 1.0, age / c.land)); c.colour = lerp(_SprayDamp.xyz, _SprayDry.xyz, c.colour.x) * c.colour.y;      // it falls apart on its way
            } float4 h = float4(GroundHash(float2(id, 1)), GroundHash(float2(id, 2)), GroundHash(float2(id, 3)), GroundHash(float2(id, 4)));
            float3 wide = lerp(0.72, 1.18, h.xyz); os = a.p * wide * c.size; float3 hit = c.from + c.speed * (c.land - c.start) + 0.5 * _ClodsDown.xyz * (c.land - c.start) * (c.land - c.start), at = c.rest; float roll = max(0.3, 0.35 * distance(hit, c.rest)) * (0.7 + 0.6 * h.w), left = 0.0; bool there = true;
            if (c.land >= 0.0)
            {
                if (age < c.start) there = false;
                else if (age < c.land) { float t = age - c.start; at = c.from + c.speed * t + 0.5 * _ClodsDown.xyz * t * t; left = c.land - age + 0.5 * roll; }
                else if (frac(c.stay * 0.5) < 0.25) there = false;                                                                      // gone where it lands
                else if (age < c.land + roll) { float x = (age - c.land) / roll, y = 1.0 - x; at = lerp(hit, c.rest, 1.0 - y * y) - normalize(_ClodsDown.xyz) * (abs(sin(4.7 * x)) * y * y * min(0.6 * c.size + 0.05, 0.3)); left = 0.5 * roll * y * y; }
            }
            float3 axis = normalize(h.xyz - 0.5 + 1e-3); float w = left * lerp(4.0, 14.0, h.w), sn, cs; sincos(0.5 * w, sn, cs); float4 spin = float4(axis * sn, cs);
            float3 q = GroundTurn(spin, GroundTurn(c.turn, os)); n = GroundTurn(spin, GroundTurn(c.turn, normalize(a.n / wide))); if (_ClodsGreen.w > 0.0) { if (c.stay > 1.5 || c.size < 0.05) there = false; colour = os.y > 0.0 ? _ClodsGreen.rgb * lerp(0.45, 1.3, saturate(a.p.y * 2.4 - 0.4)) * lerp(0.8, 1.2, h.x) : c.colour * 1.5; } else colour = c.colour;
            ws = there ? at + q : asfloat(0x7fc00000).xxx;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; float3 c : TEXCOORD2; float3 os : TEXCOORD3; float fog : TEXCOORD4; };
            V Vert(A a, uint id : SV_InstanceID) { V o; GroundClodAt(a, id, o.ws, o.n, o.c, o.os); o.pos = TransformWorldToHClip(o.ws); o.fog = ComputeFogFactor(o.pos.z); return o; }
            half4 Frag(V i) : SV_Target
            {
                float3 n = normalize(i.n); float g = GroundNoise(i.os.xy * 40.0 + i.os.z * 31.0), k = GroundNoise(i.os.zy * 95.0 + i.os.x * 71.0);
                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws); d.shadowCoord = TransformWorldToShadowCoord(i.ws); d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.pos); d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData s = (SurfaceData)0; s.albedo = i.c * lerp(0.62, 1.25, 0.6 * g + 0.4 * k) * lerp(0.78, 1.18, GroundNoise(i.os.xz * 6.0 + i.os.y * 5.0)); s.smoothness = 0.08; s.occlusion = 1.0; s.alpha = 1.0;
                half4 c = UniversalFragmentPBR(d, s); c.rgb = MixFog(c.rgb, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(c.rgb, 1.0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            float3 _LightDirection, _LightPosition;
            float4 Vert(A a, uint id : SV_InstanceID) : SV_POSITION
            {
                float3 ws, n, c, os; GroundClodAt(a, id, ws, n, c, os);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 l = normalize(_LightPosition - ws);
            #else
                float3 l = _LightDirection;
            #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(ws, n, l)));
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Vert(A a, uint id : SV_InstanceID) : SV_POSITION { float3 ws, n, c, os; GroundClodAt(a, id, ws, n, c, os); return TransformWorldToHClip(ws); }
            half Frag(float4 pos : SV_POSITION) : SV_Target { return pos.z; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../DepthNormalsOut.hlsl"
            struct V { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            V Vert(A a, uint id : SV_InstanceID) { V o; float3 ws, c, os; GroundClodAt(a, id, ws, o.n, c, os); o.pos = TransformWorldToHClip(ws); return o; }
            half4 Frag(V i) : SV_Target { return MC_DepthNormalsOut(i.n); }
            ENDHLSL
        }
    }
    FallBack Off
}
