// Dry stone, laid by WorldVillages.cs: each stone has its own colour in its vertices, alpha says how much sky it sees. Fine relief from RockDetail.png, laid from three sides in the stone's own frame, so it sticks to the stone and no two show the same piece. Weather and light as WorldGround.shader
Shader "MarchingCubes/World Stone"
{
    Properties
    {
        _Lichen ("Lichen", Color) = (0.36, 0.37, 0.24, 1)
        _LichenOn ("How much of it", Range(0, 1)) = 0.35
        [Toggle(_LOOSE)] _Loose ("Loose rocks of WorldRocks.cs, not a mesh", Float) = 0
        [NoScaleOffset] _Relief ("Fine relief (RockDetail)", 2DArray) = "" {}
        _ReliefOn ("Relief there (0 or 1)", Float) = 0
        _ReliefDeep ("How deep it looks", Range(0, 2)) = 1.25
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../DepthNormalsOut.hlsl"
        #include "../Sky/SkyWet.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Lichen; float _LichenOn, _ReliefOn, _ReliefDeep;
        CBUFFER_END
        #if defined(_LOOSE) || defined(_LAID)
        // Loose rocks: a stone of the library (_Corners, _Tris: every shape of a kind at a level the same number of corners, the rest of them on one spot) stood up where a rock lies. WorldRocks.cs
        struct RockCorner { float3 p; uint n; };
        struct LooseRock { float3 at;
        #if defined(_LAID)
        uint lean;
        #else
        float size;
        #endif
        uint2 turn; uint tint, what; };      // turn: 4 x snorm 16; what: shape, 8 bits its own number
        StructuredBuffer<RockCorner> _Corners; StructuredBuffer<uint> _Tris; StructuredBuffer<LooseRock> _Rocks; uint _First, _Tri0, _TriEach, _Kind;
        float Snorm(uint v) { return max((float)((int)(v << 16) >> 16) / 32767.0, -1.0); }
        float3 RockTurn(float4 q, float3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
        struct Attributes { uint corner : SV_VertexID; uint rock : SV_InstanceID; };
        struct Stone { float3 p, n, own; float4 turn, color; float kind, number; };
        #if defined(_LAID)
        // Laid stones of WorldMasonry.cs: huts, walls, paths. StoneSet.Pack says what is in the 32 bytes. Deeper between its neighbours a stone sees less sky
        float Byte(uint v) { return max((float)((int)(v << 24) >> 24) / 127.0, -1.0); }
        Stone Fetch(Attributes v)
        {
            LooseRock r = _Rocks[_First + v.rock]; uint shape = r.what & 1023u; RockCorner c; [branch] if (_TriEach == 0u) c = _Corners[shape * _Tri0 + v.corner]; else c = _Corners[_Tris[_Tri0 + shape * _TriEach + v.corner]]; Stone o; uint size = r.what >> 18 & 3u; float s = size == 1u ? 2.0 : size == 2u ? 0.75 : 1.0;
            o.turn = normalize(float4(Snorm(r.turn.x), Snorm(r.turn.x >> 16), Snorm(r.turn.y), Snorm(r.turn.y >> 16))); o.own = c.p * s; precise float3 at = RockTurn(o.turn, o.own); precise float3 p = r.at + at; o.p = p; o.n = normalize(RockTurn(o.turn, float3(c.n & 1023u, c.n >> 10 & 1023u, c.n >> 20 & 1023u) / 511.5 - 1.0));
            float deep = (float)(r.tint >> 24) / 255.0 * 0.8 - 0.2 + dot(float3(Byte(r.lean), Byte(r.lean >> 8), Byte(r.lean >> 16)), at), open = lerp(1.0, 0.25, smoothstep(-0.02, 0.2, deep)) * (float)(r.lean >> 24) / 255.0;
            o.color = float4(float3(r.tint & 255u, r.tint >> 8 & 255u, r.tint >> 16 & 255u) / 255.0, open); o.kind = _Kind; o.number = (r.what >> 10 & 255u) / 256.0; return o;
        }
        #else
        Stone Fetch(Attributes v)
        {
            LooseRock r = _Rocks[_First + v.rock]; RockCorner c = _Corners[_Tris[_Tri0 + (r.what & 255u) * _TriEach + v.corner]]; Stone o;
            o.turn = normalize(float4(Snorm(r.turn.x), Snorm(r.turn.x >> 16), Snorm(r.turn.y), Snorm(r.turn.y >> 16))); o.own = c.p * r.size; precise float3 at = RockTurn(o.turn, o.own); precise float3 p = r.at + at;
            // snow lies on it as a cap: the upper half is lifted, as the ground is
            float top = smoothstep(0.0, 0.10, at.y / r.size); precise float cap = 0.0; [branch] if (_SnowHere.w > 0.0 && _SnowFar.x > 0.0) cap = min(SnowLayer(SkySnowDepth(r.at, _WorldSpaceCameraPos.xz)), 0.3 * r.size) * top; p.y += cap; o.p = p;
            float3 n = float3(c.n & 1023u, c.n >> 10 & 1023u, c.n >> 20 & 1023u) / 511.5 - 1.0; o.n = RockTurn(o.turn, n); o.n.y += 2.0 * top * saturate(cap / 0.06); o.n = normalize(o.n);
            float open = lerp(0.42, 1.0, saturate(0.55 + 1.6 * at.y / r.size + 0.25 * o.n.y)); o.color = float4(float3(r.tint & 255u, r.tint >> 8 & 255u, r.tint >> 16 & 255u) / 255.0, open); o.kind = _Kind; o.number = (r.what >> 8 & 255u) / 256.0; return o;
        }
        #endif
        float3 Place(Attributes v) { return Fetch(v).p; }
        float3 Facing(Attributes v) { return Fetch(v).n; }
        float4 Tint(Attributes v) { return Fetch(v).color; }
        float3 ToStone(float3 d) { return d; }
        float3 FromStone(float3 d) { return normalize(d); }
        #else
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; };
        float3 Facing(Attributes v) { return TransformObjectToWorldNormal(v.normalOS); }
        float4 Tint(Attributes v) { return v.color; }
        float3 ToStone(float3 d) { return TransformWorldToObjectDir(d); }
        float3 FromStone(float3 d) { return TransformObjectToWorldDir(d); }
        #endif
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float4 stone : TEXCOORD2; };
        // The same in every pass, to the bit
        #if !defined(_LOOSE) && !defined(_LAID)
        float3 Place(Attributes v) { precise float3 p = TransformObjectToWorld(v.positionOS.xyz); return p; }
        #endif
        Varyings Vert(Attributes v)
        {
            Varyings o;
            #if defined(_LOOSE) || defined(_LAID)
            Stone s = Fetch(v); precise float3 q = s.p; precise float4 at = TransformWorldToHClip(q); o.positionWS = q; o.normalWS = s.n; o.positionCS = at; o.stone = s.color; return o;      // fetched once for all of it
            #else
            precise float3 p = Place(v); precise float4 cs = TransformWorldToHClip(p);
            o.positionWS = p;
            o.normalWS = Facing(v);
            o.positionCS = cs;
            o.stone = Tint(v);
            return o;
            #endif
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma shader_feature_local _ _LOOSE _LAID
            #pragma vertex VertLit
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include "../Sky/SkyShadow.hlsl"
            float Hash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
            float Noise(float3 p)
            {
                float3 i = floor(p), f = p - i;
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(Hash(i), Hash(i + float3(1, 0, 0)), f.x), lerp(Hash(i + float3(0, 1, 0)), Hash(i + float3(1, 1, 0)), f.x), f.y),
                            lerp(lerp(Hash(i + float3(0, 0, 1)), Hash(i + float3(1, 0, 1)), f.x), lerp(Hash(i + float3(0, 1, 1)), Hash(i + float3(1, 1, 1)), f.x), f.y), f.z);
            }

            TEXTURE2D_ARRAY(_Relief); SAMPLER(sampler_Relief);
            #if defined(_LOOSE) || defined(_LAID)
            #define AttributesLit Attributes
            #else
            struct AttributesLit { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; float4 own : TEXCOORD0; float4 lay : TEXCOORD1; };
            #endif
            struct VaryingsLit { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float4 stone : TEXCOORD2; float3 own : TEXCOORD3; nointerpolation float4 lay : TEXCOORD4; nointerpolation float2 kind : TEXCOORD5; };
            VaryingsLit VertLit(AttributesLit v)
            {
                #if defined(_LOOSE) || defined(_LAID)
                Stone s = Fetch(v); precise float3 p = s.p; precise float4 cs = TransformWorldToHClip(p); VaryingsLit o; o.own = s.own; o.lay = s.turn; o.kind = float2(s.kind, s.number); o.positionCS = cs; o.positionWS = p; o.normalWS = s.n; o.stone = s.color; return o;
                #else
                Attributes a; a.positionOS = v.positionOS; a.normalOS = v.normalOS; a.color = v.color; Varyings b = Vert(a);
                VaryingsLit o; o.positionCS = b.positionCS; o.positionWS = b.positionWS; o.normalWS = b.normalWS; o.stone = b.stone; o.own = v.own.xyz; o.lay = v.lay; o.kind = float2(floor(v.own.w), frac(v.own.w)); return o;
                #endif
            }
            float3 Turn(float4 q, float3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
            // Relief: x, y how the surface leans along u and v, z height against what is round it, w tone. A side seen at a slant is skipped: 1 sample on a flat side, 2 or 3 where it turns
            float4 Side(float weight, float2 uv, float2 dx, float2 dy, float slice)
            {
                [branch] if (weight < 0.02) return 0.0;
                float4 t = SAMPLE_TEXTURE2D_ARRAY_GRAD(_Relief, sampler_Relief, uv, slice, dx, dy); return float4(t.xy * 2.0 - 1.0, t.zw) * weight;
            }

            half4 Frag(VaryingsLit i) : SV_Target
            {
                float3 p = i.positionWS, N = normalize(i.normalWS);
                float away = distance(p, _WorldSpaceCameraPos), near = saturate(1.6 - away / 45.0), open = i.stone.a;
                float a = lerp(0.5, Noise(p * 7.3), near); float2 fur = float2(0.62, 0.5);      // height and tone: means of the maps, all that is left of them far off
                float seen = _ReliefOn * saturate(1.5 - away / 30.0); float4 lay = normalize(i.lay); float kind = i.kind.x, tile = 1.0 / (kind > 3.5 ? 0.96 : 0.6);      // metres of a tile; the grain of boulders is coarser
                float3 q = (i.own + frac(i.kind.y * float3(17.0, 41.0, 71.0)) * 0.96) * tile, dx = ddx(i.own) * tile, dy = ddy(i.own) * tile;
                [branch] if (seen > 0.0)
                {
                    float3 own = Turn(float4(-lay.xyz, lay.w), ToStone(N)), w = own * own; w = w * w * w; w /= w.x + w.y + w.z;
                    float4 x = Side(w.x, q.zy, dx.zy, dy.zy, kind), y = Side(w.y, q.xz, dx.xz, dy.xz, kind == 1.0 ? 5.0 : kind), z = Side(w.z, q.xy, dx.xy, dy.xy, kind);      // slabs have lines on their edges, none on the flat
                    float kept = (w.x < 0.02 ? 0.0 : w.x) + (w.y < 0.02 ? 0.0 : w.y) + (w.z < 0.02 ? 0.0 : w.z); fur = lerp(fur, (x.zw + y.zw + z.zw) / kept, seen);
                    own += _ReliefDeep * seen * float3(y.x + z.x, x.y + z.y, x.x + y.y); N = FromStone(Turn(lay, own));
                }
                half3 albedo = i.stone.rgb * i.stone.rgb * (0.80 + 0.40 * a) * (0.45 + 0.85 * fur.x) * (0.62 + 0.76 * fur.y);
                float lichen = smoothstep(0.60, 0.72, lerp(0.5, Noise(p * 3.1 + 17.0), near) * 0.7 + 0.3 * fur.x) * saturate(0.5 + N.y) * open * _LichenOn; albedo = lerp(albedo, _Lichen.rgb * (0.4 + 0.9 * fur.x), lichen);
                open *= lerp(1.0, saturate(0.55 + 0.75 * fur.x), seen);      // hollows see less sky
                SkyWet rain = SkyWetness(p, N, open * SkyWetOpen(p));
                SkyWetAlbedo(rain, 0.8, albedo);
                float4 shadowCoord = TransformWorldToShadowCoord(p);
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light sun = GetMainLight(shadowCoord);
                #else
                Light sun = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
                #endif
                #if defined(_SCREEN_SPACE_OCCLUSION)
                open = min(open, SampleAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS)));
                #endif
                half3 light = sun.color * (half)(sun.shadowAttenuation * SkySunShadow(p));
                half3 rgb = albedo * (SampleSH(N) * open + light * saturate(dot(N, sun.direction)));
                SkyWetFilm(rain, rgb, p, N, N, sun.direction, light, open, 0.02);
                return half4(rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma shader_feature_local _ _LOOSE _LAID
            #pragma vertex VertShadow
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 VertShadow(Attributes v) : SV_POSITION
            {
                #if defined(_LOOSE) || defined(_LAID)
                Stone s = Fetch(v); float4 cs = TransformWorldToHClip(ApplyShadowBias(s.p, s.n, _LightDirection));
                #else
                float4 cs = TransformWorldToHClip(ApplyShadowBias(Place(v), Facing(v), _LightDirection));
                #endif
                return ApplyShadowClamping(cs);
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma shader_feature_local _ _LOOSE _LAID
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma shader_feature_local _ _LOOSE _LAID
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 Frag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
