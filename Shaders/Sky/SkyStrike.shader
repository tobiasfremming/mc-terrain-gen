// A strike close to the camera (Scripts/Sky/SkyStrike.cs, SkyStrike.hlsl). One pass, two materials: what glows, and the light on the land.
Shader "MarchingCubes/SkyStrike"
{
    Properties { [HideInInspector] _Src("", Float) = 1 [HideInInspector] _Dst("", Float) = 10 }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+20" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Strike"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_Src] [_Dst]
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "SkyShadow.hlsl"
            #include "SkyStrike.hlsl"
            struct Varyings { float4 at : SV_POSITION; float2 q : TEXCOORD0; float3 color : TEXCOORD1; float4 a : TEXCOORD2; nointerpolation int kind : TEXCOORD3; };
            Varyings Vert(uint id : SV_VertexID, uint n : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                [branch] if (_StrikePart > 0.5) { o.at = GetFullScreenTriangleVertexPosition(id); return o; }
                StrikeV v = StrikeVertex(id, n + (uint)_StrikeFirst, _WorldSpaceCameraPos, UNITY_MATRIX_V[0].xyz, UNITY_MATRIX_V[1].xyz, 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y));
                o.at = v.kind > 0 ? TransformWorldToHClip(v.at) : float4(2, 2, 2, 1); o.q = v.q; o.color = v.color; o.a = v.a; o.kind = v.kind; return o;
            }
            float4 Frag(Varyings i) : SV_Target
            {
                float raw = LoadSceneDepth((uint2)i.at.xy);
                [branch] if (_StrikePart > 0.5)
                {
                    float3 p = ComputeWorldSpacePosition(i.at.xy / _ScreenParams.xy, raw, UNITY_MATRIX_I_VP), off = p - _StrikeAt.xyz, a = ddx(p), b = ddy(p);
                    if (raw == UNITY_RAW_FAR_CLIP_VALUE || dot(off, off) > STRIKE_REACH * STRIKE_REACH) return 0.0;
                    float3 n = cross(b, a); n = dot(n, n) > 1e-12 ? normalize(n) : float3(0, 1, 0); if (dot(n, _WorldSpaceCameraPos - p) < 0.0) n = -n;
                    Light sun = GetMainLight();
                    float3 has = max(SampleSH(n), 0.0) + sun.color * (saturate(dot(n, sun.direction)) * SkySunShadow(p));
                    return float4(min(60.0, StrikeLight(p, n) / max(has, 0.002)), 0.0);
                }
                float behind = LinearEyeDepth(raw, _ZBufferParams) - i.at.w; if (behind < 0.0) discard;
                StrikeV v; v.at = 0.0; v.q = i.q; v.a = i.a; v.color = i.color; v.kind = i.kind;
                float3 around = 0.0; if (i.kind == 1) { around = max(SampleSH(float3(0, 1, 0)), 0.0) + GetMainLight().color * 0.35 + StrikeLight(_StrikeAt.xyz + float3(0, 1.5, 0), float3(0, 1, 0)); }
                return StrikePixel(v, behind, around);
            }
            ENDHLSL
        }
    }
}
