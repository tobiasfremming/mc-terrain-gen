// The water plants (Scripts/Flora/WaterPlantSystem.cs): one small mesh per kind (WaterPlantMeshes) drawn per GPU record, as
// Grass.shader draws blades: no mesh, no object; the vertex reads the record and how the water has the plant this
// frame (its pose: CSPose in WaterPlant.compute, WaterPlantCommon.hlsl) and every pass gets the same position. Colours come per kind from the settings, light is
// what GemsWater leaves of it (its caustics, its colour going down). Five passes, as every opaque plant here (DepthNormals: see DepthNormalsOut.hlsl).
Shader "MarchingCubes/WaterPlant"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+20" "RenderPipeline" = "UniversalPipeline" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "WaterPlantCommon.hlsl"

        StructuredBuffer<WPPlant> _Plants;
        StructuredBuffer<WPVertex> _Verts;
        StructuredBuffer<uint> _Visible;
        StructuredBuffer<uint4> _Pose;
        uint _VisibleBase;
        float4 _Sway;         // x metres a strong surge moves the plant at the reference height, y that height, z seconds the top lags per metre, w leaf flutter (x its flex)
        float4 _Shape;        // x 1 = floats (rooted at at -1), y the water's flat level, z steps along a leaf near the surface, w the root's shade
        float4 _Look;         // x tip colour's share, y light through the leaf, z gloss, w grain (1 / plant size)
        float4 _Look2;        // x grain strength, y 1 = one palette colour per plant (else a blend of the first two), z midrib, w unused
        float4 _Palette[4];   // linear
        float4 _TipColor, _StemColor;

        struct WPOut { float3 posWS; float3 normalWS; float3 local; float2 uv; float part, up01; uint seed; };

        // The place (from the root) and direction at f (0..1) along the points of the strand whose first one is word n.
        float3 WPStrand(uint n, float f, out float3 dir)
        {
            uint many = (uint)_PoseHow.w;
            float x = saturate(f) * (many - 1u);
            uint i = min((uint)x, many - 2u);
            float t = x - i;
            bool first = i == 0u, last = i == many - 2u;
            uint4 b = _Pose[n + i], c = _Pose[n + i + 1u];
            precise float3 p0 = asfloat(_Pose[n + (first ? 2u : i - 1u)].xyz), p1 = asfloat(b.xyz), p2 = asfloat(c.xyz), p3 = asfloat(_Pose[n + (last ? i - 1u : i + 2u)].xyz);
            float3 m1 = first ? 4.0 * p2 - 3.0 * p1 - p0 : p2 - p0, m2 = last ? 3.0 * p2 - 4.0 * p1 + p3 : p3 - p1;
            dir = normalize(lerp(WPOct(b.w), WPOct(c.w), t));
            float t2 = t * t, t3 = t2 * t;
            return p1 * (2.0 * t3 - 3.0 * t2 + 1.0) + p2 * (3.0 * t2 - 2.0 * t3) + 0.5 * (m1 * (t3 - 2.0 * t2 + t) + m2 * (t3 - t2));
        }

        WPOut WPBuild(uint vid, uint iid, bool prev, bool widen)
        {
            uint vis = _Visible[_VisibleBase + iid];
            uint id = vis & 0xFFFFFFu, pose = (2u * id + (prev ? 1u : 0u)) * (uint)_PoseHow.z;
            WPPlant p = _Plants[id];
            float4 w0 = asfloat(_Pose[pose]), w1 = asfloat(_Pose[pose + 1u]);
            WPVertex v = _Verts[vid];
            float grow = (vis >> 24) / 255.0, size = (p.yawSize >> 16) / 65535.0 * 4.0 * grow, H = p.height;
            float yaw = (p.yawSize & 0xFFFFu) / 65536.0 * 6.2831853, sy, cy;
            sincos(yaw, sy, cy);
            float3 U = WPOct(p.up);
            float3 R = normalize(float3(cy, 0, -sy) - U * dot(float3(cy, 0, -sy), U)), F = cross(R, U);

            float3 l = v.pos * size, side = v.side * size;
            float3 mid = R * l.x + U * l.y + F * l.z;
            float3 sw = R * side.x + U * side.y + F * side.z;
            float3 n = R * v.normal.x + U * v.normal.y + F * v.normal.z;
            bool floats = _Shape.x > 0.5;
            float stalk = v.at * H * (floats ? 1.0 : grow);
            float h = floats ? H + stalk : max(stalk + l.y, 0.0);         // over the root
            precise float3 at = p.pos;
            float flowing = 0.0, own = v.phase, along = v.uv.y;
            float3 beat = 0.0;
            [branch] if (floats)
            {
                // on the water: it lies on the pond's own waves and leans with them; the stalk goes over from there to the mud, which stays
                precise float3 on = w0.xyz;
                float2 slope = float2(w0.w, w1.x);
                float share = saturate(h / max(H, 0.05));
                share *= share;
                at += mid + float3(0, stalk, 0) + float3(on.x, on.y + dot(slope, mid.xz + sw.xz), on.z) * share;
                float2 tilt = on.xz * share / max(h, 0.05);
                n = normalize(n - float3(0, dot(tilt, n.xz), 0) + float3(tilt.x, 0, tilt.y) * n.y);
            }
            else
            {
                // the whole plant goes with the water: every stalk and frond bends as a bow from its foot on, the top a little behind,
                // and keeps its length (SeaWalk); a body that swims through pushes it aside
                bool tall = _PoseHow.y == 1.0, ribbon = _PoseHow.y == 2.0;
                float len = tall ? H * grow : size;
                uint strand = pose + 3u + (uint)v.stem * ((uint)_PoseHow.w + 1u);
                flowing = min(length(lerp(w0.xy, w0.zw, saturate(h / max(len, 0.01)))), 1.8);
                float3 dir;
                [branch] if (ribbon)
                {
                    // a forked frond: one ribbon along its axis
                    uint4 head = _Pose[strand];
                    float3 e = WPOct(head.x), level = WPOct(head.y), lf = cross(v.axis, v.foot);
                    float s = max(dot(l, v.axis), 0.0);
                    at += WPStrand(strand + 1u, s / asfloat(head.z), dir);
                    level = SeaTurn(e, dir, level);
                    float3 face = cross(dir, level);
                    at += level * dot(l, v.foot) + face * dot(l, lf);
                    sw = level * dot(side, v.foot) + face * dot(side, lf) + dir * dot(side, v.axis);
                    n = level * dot(v.normal, v.foot) + face * dot(v.normal, lf) + dir * dot(v.normal, v.axis);
                    beat = face; own = frac(dot(v.axis, float3(3.7, 5.3, 4.1)) + 8.0); along = 1.5 * s / size;   // it flutters as one, or its forks would part
                }
                else
                {
                    // from its foot on every point along its own line; on a tall plant the foot is a place on the stem
                    float r = WPHash(p.seed + 5u);
                    float4 w2 = asfloat(_Pose[pose + 2u]);
                    float water = w2.z - at.y;
                    float2 lie = 0.0;
                    SeaStalk k = (SeaStalk)0;
                    k.len = size; k.k0 = w1.xy; k.k1 = w1.zw;
                    [branch] if (tall)
                    {
                        uint4 head = _Pose[strand];
                        float3 up;
                        at += WPStrand(strand + 1u, SeaStemOf(v.at / asfloat(head.z)), up);
                        water = SeaSurface(at.xz, _Shape.y, prev) - at.y;
                        float3 f = v.foot * size;
                        mid -= R * f.x + U * f.y + F * f.z;
                        lie = mid.xz / max(length(mid), 1e-4);
                        mid = SeaTurn(float3(0, 1, 0), up, mid); sw = SeaTurn(float3(0, 1, 0), up, sw); n = SeaTurn(float3(0, 1, 0), up, n);
                        k.way = asfloat(head.xy);
                        k.k0 = k.k1 = lerp(w0.xy, w0.zw, v.at) * (0.35 * _Sway.w / size);
                    }
                    float s = length(mid);
                    float3 e = s > 1e-4 ? mid / s : U;
                    float some = 0.5 + 0.5 * sin(dot(e, float3(3.1, 4.3, 5.2) + 5.0 * r)), out01 = dot(e, U);
                    k.under = 0.05 + (tall ? 0.06 : 0.14 * size) * some;
                    k.turn = (tall ? 0.3 : 0.35) * size;
                    // over at the surface it goes on the way it grows, a leaf mostly along with its stem: a side that never changes
                    k.way = tall ? k.way / max(length(k.way), 1e-3) + 0.8 * lie : w2.xy * 0.3 + e.xz * 2.0;
                    k.way /= max(length(k.way), 0.3);
                    if (!tall)
                    {
                        float free = saturate(1.5 * out01);        // what lies along the bed stays there
                        k.k0 *= free; k.k1 *= free;
                        k.bed = U * step(1e-3, out01);
                    }
                    SeaWalk(at, e, s, k, (uint)_Shape.z, SeaNear(e, s, k, water), _Shape.y, prev, dir);
                    sw = SeaTurn(e, dir, sw); n = SeaTurn(e, dir, n); beat = n;
                }
            }
            // leaves give way each in its own time, slowly
            float t = prev ? _SeaTime.y : _SeaTime.x, a = t * (0.8 + 0.4 * own) + 6.2831853 * (own + 0.37 * WPHash(p.seed)) - 2.0 * along;
            precise float3 pos = at + beat * (sin(a) * v.flex * size * _Sway.w * (0.2 + 0.35 * flowing));

            if (widen)
            {
                // a strip never under about a pixel: it stays a line far away instead of breaking up
                float w = length(sw), px = distance(pos, _WorldSpaceCameraPos) * 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
                if (w > 1e-6) sw *= clamp(0.55 * px / w, 1.0, 5.0);
            }
            WPOut o;
            precise float3 q = pos + sw;
            // nothing of it in the air, whatever the waves do
            if (!floats) q.y = min(q.y, SeaSurface(q.xz, _Shape.y, prev) - 0.03);
            o.posWS = q;
            o.normalWS = normalize(n);
            o.local = v.pos + v.side + float3(0, v.at * 7.0, 0);
            o.uv = v.uv;
            o.part = v.part;
            o.up01 = saturate(h / max(floats ? H : (H > 0.0 ? H * 0.5 : size * 0.6), 0.01));
            o.seed = p.seed;
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Water/Gems/GemsCausticLight.hlsl"
            #include "Sky/SkyShadow.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 uvPartUp : TEXCOORD2;
                float4 localFog : TEXCOORD3;
                nointerpolation half4 tint : TEXCOORD4;   // rgb this plant's colour, a brightness
            };

            Varyings Vert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                WPOut b = WPBuild(vid, iid, false, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.posWS = b.posWS;
                o.normalWS = b.normalWS;
                o.uvPartUp = float4(b.uv, b.part, b.up01);
                o.localFog = float4(b.local, ComputeFogFactor(o.positionCS.z));
                float r0 = WPHash(b.seed + 11u), r1 = WPHash(b.seed + 23u);
                float3 c = _Look2.y > 0.5 ? _Palette[min((uint)(r0 * 4.0), 3u)].rgb
                                          : lerp(lerp(_Palette[0].rgb, _Palette[1].rgb, r0), lerp(_Palette[2].rgb, _Palette[3].rgb, r0), r1 * r1 * 0.8);
                o.tint = half4(c, lerp(0.8, 1.15, r1));
                return o;
            }

            float Cell3(float3 i) { return frac(sin(dot(i, float3(127.1, 311.7, 74.7))) * 43758.5453); }
            float Grain(float3 p)
            {
                float3 i = floor(p), f = p - i;
                f = f * f * (3.0 - 2.0 * f);
                float4 a = float4(Cell3(i), Cell3(i + float3(1, 0, 0)), Cell3(i + float3(0, 1, 0)), Cell3(i + float3(1, 1, 0)));
                float4 b = float4(Cell3(i + float3(0, 0, 1)), Cell3(i + float3(1, 0, 1)), Cell3(i + float3(0, 1, 1)), Cell3(i + float3(1, 1, 1)));
                a = lerp(a, b, f.z);
                a.xy = lerp(a.xy, a.zw, f.y);
                return lerp(a.x, a.y, f.x);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 V = GetWorldSpaceNormalizeViewDir(i.posWS), n = normalize(i.normalWS);
                if (dot(n, V) < 0.0) n = -n;                  // both sides of a leaf
                float part = i.uvPartUp.z, along = saturate(i.uvPartUp.y), up01 = i.uvPartUp.w;
                bool stem = part > 0.5 && part < 1.5, bulb = part > 1.5 && part < 2.5, tip = part > 2.5 && part < 3.5, inside = part > 3.5;

                half3 c = i.tint.rgb;
                c = lerp(c, _TipColor.rgb, _Look.x * (tip ? 1.0 : bulb ? 0.6 : along * along));
                if (stem) c = lerp(_StemColor.rgb, c, 0.15);
                if (inside) c *= 0.22;
                float3 gp = i.localFog.xyz * _Look.w;
                float fade = saturate(1.4 - 2.5 * max(length(ddx(gp)), length(ddy(gp))));   // gone before it shimmers
                float g = (Grain(gp) - 0.5) * fade;
                c *= (1.0 + _Look2.x * 1.6 * g) * i.tint.a;
                if (_Look2.z > 0.0 && !stem) c *= 1.0 + _Look2.z * (exp(-40.0 * i.uvPartUp.x * i.uvPartUp.x) - 0.25);   // a midrib
                float shade = lerp(1.0 - _Shape.w, 1.0, smoothstep(0.0, 0.75, up01)) * (inside ? 0.5 : 1.0);

                Light L;
                float4 sc = TransformWorldToShadowCoord(i.posWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                sc = ComputeScreenPos(TransformWorldToHClip(i.posWS));
                L = GetMainLight(sc);
            #else
                L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(sc))) L.shadowAttenuation = MainLightRealtimeShadow(sc);
            #endif
                float3 left, own;
                SeaLightAt(i.posWS, left, own);
                // the moving light net, as on the ground beside it. Leaves turn every way: it is asked for as on level ground
                float3 sun = L.color * (L.shadowAttenuation * SkySunShadow(i.posWS)) * left * GemsCausticLight(i.posWS, float3(0, 1, 0), L.direction, -1.0);

                float nl = dot(n, L.direction);
                float3 diff = saturate(nl * 0.75 + 0.25) * (stem || bulb || _Look.y < 0.2 ? 1.0 : 0.9);
                float3 through = saturate(-nl * 0.8 + 0.2) * _Look.y * lerp(c, half3(1, 1, 1), 0.12) * 1.5;
                float3 H = normalize(L.direction + V);
                float gloss = _Look.z * (bulb ? 1.6 : 1.0), spec = pow(saturate(dot(n, H)), lerp(12.0, 70.0, saturate(gloss))) * gloss * 0.55 * saturate(nl * 4.0);
                float3 amb = max(SampleSH(n), 0.0) * left + own * (max(SampleSH(float3(0, 1, 0)), 0.0) + L.color * 0.35 * saturate(L.direction.y));
                float3 rgb = c * (sun * diff + amb) * shade + c * sun * through * lerp(0.6, 1.0, shade) + sun * spec * shade;
                rgb = MixFog(rgb, i.localFog.w);
                return half4(rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection, _LightPosition;
            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings ShadowVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                WPOut b = WPBuild(vid, iid, false, false);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 d = normalize(_LightPosition - b.posWS);
            #else
                float3 d = _LightDirection;
            #endif
                float3 n = dot(b.normalWS, d) < 0.0 ? -b.normalWS : b.normalWS;
                float4 p = TransformWorldToHClip(ApplyShadowBias(b.posWS, n, d));
            #if UNITY_REVERSED_Z
                p.z = min(p.z, UNITY_NEAR_CLIP_VALUE);
            #else
                p.z = max(p.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = p;
                return o;
            }
            half4 ShadowFrag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings DepthVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                WPOut b = WPBuild(vid, iid, false, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                return o;
            }
            half DepthFrag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NormVert
            #pragma fragment NormFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "DepthNormalsOut.hlsl"
            struct Varyings { float4 positionCS : SV_POSITION; float3 posWS : TEXCOORD0; float3 normalWS : TEXCOORD1; };
            Varyings NormVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                WPOut b = WPBuild(vid, iid, false, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.posWS = b.posWS;
                o.normalWS = b.normalWS;
                return o;
            }
            half4 NormFrag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                return MC_DepthNormalsOut(dot(n, GetWorldSpaceNormalizeViewDir(i.posWS)) < 0.0 ? -n : n);
            }
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex MotionVert
            #pragma fragment MotionFrag
            #include "AntiAliasing.hlsl"
            struct Varyings { float4 positionCS : SV_POSITION; float4 curCS : TEXCOORD0; float4 prevCS : TEXCOORD1; };
            Varyings MotionVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                WPOut b = WPBuild(vid, iid, false, true), p = WPBuild(vid, iid, true, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.curCS = mul(_NonJitteredViewProjMatrix, float4(b.posWS, 1.0));
                o.prevCS = mul(_PrevViewProjMatrix, float4(p.posWS, 1.0));
                return o;
            }
            float4 MotionFrag(Varyings i) : SV_Target { return float4(MC_MotionVector(i.curCS, i.prevCS), 0.0, 0.0); }
            ENDHLSL
        }
    }
    FallBack Off
}
