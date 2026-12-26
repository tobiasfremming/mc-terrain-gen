// Things one can pick up: logs, sticks, grass, stones (Scripts/Items). Colour from the vertices (linear), grain in object space, bark and char from WoodLook.hlsl.
// TEXCOORD1 (wood only, else 0): x metres round, y metres along, z 1 bark, w girth in metres
//   _ItemState   x charred 0..1, y heat (deg C, glows from about 520), z wet 0..1, w looked at 0..1, below 0: a ghost (-w = how much of it is there)
//   _ItemAir     xyz the air round it, m/s; w share of the wood that is gone
Shader "MarchingCubes/Item"
{
    Properties
    {
        _ItemState("charred, heat, wet, looked at", Vector) = (0, 15, 0, 0)
        _ItemTint("Tint", Color) = (1, 1, 1, 1)
        _ItemAir("air m/s, wood gone", Vector) = (0, 0, 0, 0)
        _ItemAlong("burns unevenly: pieces, from y, to y, slip", Vector) = (0, 0, 0, 0)
        _ItemSkin("has a burnt shape, seed, half length, radius", Vector) = (0, 0, 0, 0)
        _EmberLight("Light of glowing wood", Range(0, 4)) = 1
        [NoScaleOffset] _BarkAlbedo("Bark (sRGB)", 2D) = "white" {}
        [NoScaleOffset] [Normal] _BarkNormal("Bark normal", 2D) = "bump" {}
        [NoScaleOffset] _BarkMask("Bark mask (R rough, G AO)", 2D) = "white" {}
        _BarkTile("Bark tile (m)", Float) = 1
        _BarkMean("Bark's mean (linear)", Vector) = (1, 1, 1, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Cull Off    // torn ends are open

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _ItemState, _ItemTint, _ItemAir, _BarkMean, _ItemAlong, _ItemSkin; float _BarkTile, _EmberLight;
        CBUFFER_END
        // BurnSkin.cs: the middle line before and after (w radius / twist), charred + heat + gone + hot.y, the side that burnt most (x, z) + hot.xz; hot: where the heat comes from now, length 0..1
        float4 _ItemRest[9], _ItemNow[9], _ItemBurn[8], _ItemSides[8];
        #include "../Wood/BurnShape.hlsl"

        // charred, heat, share gone, here; and the side that burnt most
        float3 ItemHere(float y, out float2 side, out float3 hot)
        {
            side = 0.0; hot = 0.0; if (_ItemSkin.x < 0.5) return float3(_ItemState.x, _ItemState.y, _ItemAir.w);
            float t = clamp((y - _ItemAlong.y) / max(_ItemAlong.z - _ItemAlong.y, 1e-4) * _ItemAlong.x - 0.5, 0.0, _ItemAlong.x - 1.0); uint i = (uint)t, k = min(i + 1, 7u); float f = t - i; f = f * f * (3.0 - 2.0 * f);
            float4 s = lerp(_ItemSides[i], _ItemSides[k], f), b = lerp(_ItemBurn[i], _ItemBurn[k], f); side = s.xy; hot = float3(s.z, b.w, s.w); return b.xyz;
        }
        float3 ItemHere(float y, out float2 side) { float3 hot; return ItemHere(y, side, hot); }
        void ItemLine(float3 a, float3 b, float3 c, float3 d, float f, out float3 p, out float3 way)
        {
            float3 u = 0.5 * (c - a), v = 0.5 * (d - b), e = c - b; p = b + f * (u + f * (3.0 * e - 2.0 * u - v + f * (u + v - 2.0 * e))); way = u + f * (2.0 * (3.0 * e - 2.0 * u - v) + f * 3.0 * (u + v - 2.0 * e));
        }
        // Burnt wood: eaten, split, round at the ends, and bent along its new middle line.
        // The last of a stick does not stay as a wire: it falls apart along its length, thin places first.
        float ItemHolds(float gone, float s) { return 1.0 - smoothstep(0.84, 0.95, gone + 0.07 * BurnLumps(s * 2.3, 0.0, _ItemSkin.y)); }
        float3 ItemBent(float3 p)
        {
            float n = _ItemAlong.x, y = clamp(p.y, _ItemAlong.y, _ItemAlong.z), t = (y - _ItemAlong.y) / max(_ItemAlong.z - _ItemAlong.y, 1e-4) * n; int i = (int)min(t, n - 1.0), m = (int)n, a = max(i - 1, 0), d = min(i + 2, m); float f = t - i; float3 c0, w0, c1, w1;
            float3 r0 = _ItemRest[i].xyz, r1 = _ItemRest[i + 1].xyz, q0 = _ItemNow[i].xyz, q1 = _ItemNow[i + 1].xyz;
            ItemLine(i > 0 ? _ItemRest[a].xyz : 2.0 * r0 - r1, r0, r1, i + 1 < m ? _ItemRest[d].xyz : 2.0 * r1 - r0, f, c0, w0); ItemLine(i > 0 ? _ItemNow[a].xyz : 2.0 * q0 - q1, q0, q1, i + 1 < m ? _ItemNow[d].xyz : 2.0 * q1 - q0, f, c1, w1);
            float2 side; float3 burn = ItemHere(p.y, side); float3 o = p - c0; float r = max(_ItemRest[i].w + (_ItemRest[i + 1].w - _ItemRest[i].w) * f, 1e-4), ang = dot(o.xz, o.xz) > 1e-12 ? atan2(o.z, o.x) : 0.0, s = p.y + _ItemAlong.w, facing = dot(o.xz, side) / max(length(o.xz), 1e-5);
            o.xz *= max(BurnMean(burn.z) * BurnUneven(burn.z, facing, s, ang, _ItemSkin.y), 0.06) * BurnEnd(burn.z, _ItemSkin.z - abs(p.y), r * BurnMean(burn.z)) * (1.0 - 0.2 * BurnSplit(burn.x, r, s, ang, _ItemSkin.y, 0.34)) * ItemHolds(burn.z, s);
            float tw = lerp(_ItemNow[i].w, _ItemNow[i + 1].w, f), sn, cs; sincos(tw, sn, cs); o.xz = float2(o.x * cs + o.z * sn, o.z * cs - o.x * sn);
            // from the old way of the wood to the new one
            w0 = normalize(w0); w1 = normalize(w1); float3 x = cross(w0, w1); float g = 1.0 + max(dot(w0, w1), -0.98); return c1 + o + cross(x, o) + cross(x, cross(x, o)) / g;
        }
        // A twig or a blade of grass: rolls up, shrinks to a thread.
        void ItemCurl(inout float3 p, inout float3 n, float4 mid, float3 way)
        {
            float l = length(way), size, curl; BurnLeaf(_ItemState.x, mid.w, size, curl); if (l < 1e-5 || curl < 1e-4) return; float3 d = way / l, o = p - mid.xyz; float t = dot(o, d); o -= d * t;
            float3 to = normalize(cross(d, float3(mid.w - 0.5, frac(mid.w * 7.3) - 0.5, frac(mid.w * 17.1) - 0.5) + 0.01)); float a = curl * t / l, sn, cs, big = l * size / curl; sincos(a, sn, cs); float3 along = d * cs + to * sn, over = to * cs - d * sn;
            float up = dot(o, to); p = lerp(mid.xyz, float3(0, 0, 0), 0.25 * _ItemAir.w) + big * (d * sn + to * (1.0 - cs)) + (o - to * up + over * up) * (1.0 - 0.6 * saturate(0.5 * _ItemState.x + _ItemAir.w)); n = n + to * dot(n, to) * (cs - 1.0) - d * dot(n, to) * sn + (along - d) * dot(n, d);
        }
        struct A { float3 p : POSITION; float3 n : NORMAL; half4 c : COLOR; float4 uv : TEXCOORD1; float4 mid : TEXCOORD2; float3 way : TEXCOORD3; UNITY_VERTEX_INPUT_INSTANCE_ID };
        float3 ItemShape(A i) { float3 n = i.n; if (_ItemSkin.x > 0.5) return ItemBent(i.p); ItemCurl(i.p, n, i.mid, i.way); return i.p; }
        float3 ItemShape(A i, out float3 n)
        {
            n = i.n; if (_ItemSkin.x < 0.5) { ItemCurl(i.p, n, i.mid, i.way); return i.p; }
            float3 u = normalize(cross(n, abs(n.y) < 0.8 ? float3(0, 1, 0) : float3(1, 0, 0))), v = cross(n, u), p = ItemBent(i.p); const float h = 0.005; float3 m = cross(ItemBent(i.p + u * h) - ItemBent(i.p - u * h), ItemBent(i.p + v * h) - ItemBent(i.p - v * h)); float l = length(m); if (l > 1e-10) n = m / l; return p;
        }
        // a ghost is a fine screen-door, the same in every pass that draws it
        void ItemGhost(float2 pixel) { if (_ItemState.w < 0.0) clip(-_ItemState.w - frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))))); }

        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "../Fire/FireNear.hlsl"      // Lighting.hlsl, and lamps with a size: a flame close by does not bleach the wood
            #define WOOD_BARK
            #include "WoodLook.hlsl"

            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; half4 c : TEXCOORD2; float3 os : TEXCOORD3; float3 no : TEXCOORD7; float fog : TEXCOORD4; float4 uv : TEXCOORD5; };
            V Vert(A i)
            {
                V o; float3 n, p = ItemShape(i, n); o.ws = TransformObjectToWorld(p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(n); o.c = i.c; o.os = i.p; o.no = i.n; o.fog = ComputeFogFactor(o.pos.z); o.uv = i.uv; return o;
            }
            half4 Frag(V i, bool front : SV_IsFrontFace) : SV_Target
            {
                ItemGhost(i.pos.xy); float3 n = normalize(i.n); if (!front) n = -n;
                float pixel = length(fwidth(i.os)), fine = WoodNoise(i.os * float3(210, 34, 210)), rough = WoodNoise(i.os * float3(46, 17, 46) + 7.0), px = saturate(1.6 - 260.0 * pixel) * (1.0 - 0.8 * i.uv.z);
                float3 albedo = i.c.rgb * _ItemTint.rgb * lerp(1.0, 0.62 + 0.76 * lerp(rough, fine, 0.5), px); float smooth = 0.12, occlusion = 1.0;
                WoodBark(i.uv, _BarkTile, _BarkMean.rgb, i.ws, albedo, n, smooth, occlusion);
                WoodBurn burn; float piece = (_ItemAlong.z - _ItemAlong.y) / max(_ItemAlong.x, 1.0); float2 side; float3 hot, here = ItemHere(i.os.y + piece * (1.1 * (WoodNoise(i.os * 17.0 + 5.0) - 0.5) + 0.5 * (rough - 0.5)), side, hot);      // no straight edge between two pieces
                float2 round = normalize(i.no.xz + 1e-5); 
                // a cut end is hot only on the edge that faces the fire
                burn.away = _ItemSkin.x * saturate(0.5 * (length(hot) - dot(normalize(i.no + (abs(i.no.y) > 0.8 ? 0.7 * float3(i.os.x, 0, i.os.z) / max(_ItemSkin.w, 1e-3) : 0.0)), hot))); burn.split = _ItemSkin.x > 0.5 && abs(i.no.y) < 0.8 ? BurnSplit(here.x, _ItemSkin.w, i.os.y + _ItemAlong.w, atan2(round.y, round.x), _ItemSkin.y, 0.13) : 0.0; i.os.y += _ItemAlong.w; burn.charred = here.x; burn.heat = here.y; burn.burnt = here.z; burn.air = _ItemAir.xyz; burn.time = _Time.y;
                float3 ember = _EmberLight * WoodChar(i.uv, i.os, i.ws, n, burn, pixel, albedo, smooth);
                albedo *= lerp(1.0, 0.55, _ItemState.z); smooth = lerp(smooth, 0.62, _ItemState.z);

                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws); d.shadowCoord = TransformWorldToShadowCoord(i.ws);
                d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.pos); d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData s = (SurfaceData)0; s.albedo = albedo; s.smoothness = smooth; s.occlusion = occlusion; s.emission = ember; s.alpha = 1.0;
                float look = max(_ItemState.w, 0.0), rim = 1.0 - saturate(dot(n, d.viewDirectionWS)); s.emission += look * (0.035 + 0.16 * rim * rim) * float3(1.0, 0.86, 0.62);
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
            float4 Vert(A i) : SV_POSITION
            {
                float3 ws = TransformObjectToWorld(ItemShape(i)), n = TransformObjectToWorldNormal(i.n);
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
            float4 Vert(A i) : SV_POSITION { return TransformObjectToHClip(ItemShape(i)); }
            half Frag(float4 pos : SV_POSITION) : SV_Target { ItemGhost(pos.xy); return pos.z; }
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
            V Vert(A i) { V o; float3 n; o.pos = TransformObjectToHClip(ItemShape(i, n)); o.n = TransformObjectToWorldNormal(n); return o; }
            half4 Frag(V i, bool front : SV_IsFrontFace) : SV_Target { ItemGhost(i.pos.xy); return MC_DepthNormalsOut(front ? i.n : -i.n); }
            ENDHLSL
        }
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            HLSLPROGRAM
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }
}
