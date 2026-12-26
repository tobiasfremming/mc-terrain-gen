// Broken wood (Scripts/Wood): bark tubes, leaves, torn ends and chips, coloured per vertex.
// _WoodMode 0: an ordinary mesh (logs that were picked up, the lab's ground)
//           1: every point rides on a segment: POSITION its arm from the centreline, TEXCOORD0 (segment, share of its length, 0 or a leaf's number)
//           2: a torn end between two segments: TEXCOORD0.x the share of the upper one's motion
// The frames are ShrubCommon.hlsl's ShrubSegFrame, filled by WoodTree.FillPose.
Shader "Wood/Wood"
{
    Properties { _Smooth ("Smoothness", Range(0, 1)) = 0.12 [NoScaleOffset] _BarkAlbedo ("Bark", 2D) = "white" {} [NoScaleOffset] _BarkNormal ("Bark normal", 2D) = "bump" {} [NoScaleOffset] _BarkMask ("Bark mask: rough, AO, height", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Cull Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "../Fire/FireNear.hlsl"      // Lighting.hlsl, and lamps with a size
        #include "../DepthNormalsOut.hlsl"
        #include "WoodBark.hlsl"
        #include "BurnShape.hlsl"
        #include "../Items/WoodLook.hlsl"

        struct WoodFrame { float4 q0, q1, pivot, q0Prev, q1Prev, pivotPrev; };
        StructuredBuffer<WoodFrame> _WoodPose;
        StructuredBuffer<float4> _WoodSegs;      // axis x length; w: drawn from this share on, above 1.5 not at all; + 4 for each hundredth of its leaves that fell
        StructuredBuffer<float4> _WoodBurn;      // two a segment, its beginning and its end; TreeFire: charred, wood gone, deg C / 1000, leaves (0 fresh .. 0.4 withered brown .. 1 burnt off)
        CBUFFER_START(UnityPerMaterial)
        float _Smooth;
        CBUFFER_END
        int _WoodMode, _WoodUpper, _WoodLower;   // of a torn end: its segments, lower -1: the ground
        float4 _WoodUpperRest, _WoodLowerRest;   // their pivots at rest
        float _WoodBrown;                        // how withered the leaves are
        float _WoodBroad;                        // 1: broad leaves
        float _WoodBare;                         // share of the leaves gone

        float3 Turn(float4 q, float3 v) { float3 t = 2.0 * cross(q.xyz, v); return v + q.w * t + cross(q.xyz, t); }

        // Fire on a point before its branch moves: bark shrinks and gets lumpy, leaves shrivel, curl and burn off. Returns _WoodBurn's row, for a leaf (its state, 1 its edge glows, heat, 1).
        float4 Burn(inout float3 p, float3 n, float3 ride, float4 skin, float4 b, inout bool gone)
        {
            float4 o = float4(b.xyz, 0.0); bool leaf = ride.z > 0.0;
            [branch] if (leaf)
            {
                float own = frac(ride.z * 37.0), size, curl, l = b.w, withered = saturate(l * 4.0 - 0.6 * frac(ride.z * 53.0)),     /* not all leaves of a twig at once */ left = l - (0.42 + 0.56 * own), far = length(p); BurnLeaf(withered, own, size, curl);
                if (l > 0.01) { p = p * size + n * (far * size * sin(curl) * 0.35); p.y -= far * 0.25 * withered; gone = gone || left > 0.0; }
                o = float4(0.7 * withered + 0.3 * saturate(l * 4.0 - 1.6), l > 0.01 ? smoothstep(-0.05, -0.005, left) * smoothstep(0.2, 0.4, b.z) : 0.0, b.z, l > 0.01 ? 1.0 : 0.0);
            }
            else
            {
                if (b.y > 0.002 && skin.w > 0.0) { float a = 6.2832 * skin.x / skin.w, seed = frac(ride.x * 0.618); p *= BurnMean(b.y) * BurnUneven(b.y, saturate(-n.y), skin.y, a, seed); }
                gone = gone || b.y > 0.97;
            }
            return o;
        }

        // snow: kg/m2 on what lies level; 0 bark, 1 a leaf, 2 a lump of snow (WoodMeshes.Pads, its middle in skin). On a limb it stands as a ridge, thicker and thinner along it, bits missing.
        float2 LumpGrow(float load, float own) { float over = load - 9.0 * own, a = saturate(over / 3.0), w = saturate(over / 16.0); a = a * a * (3.0 - 2.0 * a); return a * float2(0.4 + 0.6 * w * (2.0 - w), min(load + 1.0, 30.0) / 95.0 * (0.6 + 0.8 * frac(own * 17.0))); }     // WoodMeshes.LumpGrow: m wide, m high
        float Bank(float own) { return 1.68 * own - 0.2; }       // own: WoodMeshes.Ridge
        // Leaves and tufts of needles hang down under it, the more the more there is, each a little differently. arm: from the twig, tip: where it points, turned already.
        void Hang(inout float3 arm, inout float3 n, float3 tip, float load, float own)
        {
            float k = lerp(0.72 * (1.0 - exp(-load / 11.0)), 0.92 * (1.0 - exp(-load / 6.0)), _WoodBroad) * lerp(0.2, 1.1, frac(own * 71.0)); float3 way = normalize(tip + 0.05 * n), axis = float3(way.z, 0.0, -way.x); float flat = length(axis.xz);
            if (flat < 1e-3) return; axis = normalize(axis / flat + way * (1.6 * k * (frac(own * 113.0) - 0.5))); float a = min(k, 0.96) * atan2(flat, -way.y), s = sin(a), c = cos(a);
            arm = arm * c + cross(axis, arm) * s + axis * dot(axis, arm) * (1.0 - c); n = n * c + cross(axis, n) * s + axis * dot(axis, n) * (1.0 - c);
        }
        void Wood(inout float3 p, inout float3 n, float3 ride, float4 skin, float own, out float4 burn, out float2 snow)
        {
            burn = 0.0; snow = 0.0;
            if (_WoodMode == 1)
            {
                uint s = (uint)(ride.x + 0.5); bool off = false; burn = Burn(p, n, ride, skin, lerp(_WoodBurn[2 * s], _WoodBurn[2 * s + 1], saturate(ride.y)), off); float4 seg = _WoodSegs[s]; float fell = floor(seg.w * 0.25); seg.w -= 4.0 * fell; WoodFrame f = _WoodPose[s]; float t = max(ride.y, seg.w), u = saturate(t); float4 b = dot(f.q0, f.q1) < 0.0 ? -f.q1 : f.q1, q = normalize(lerp(f.q0, b, u));
                float load = f.pivotPrev.w; bool pad = ride.z < 0.0, leaf = ride.z > 0.0; float3 heap = 0.0; if (pad) { float2 g = LumpGrow(load * (1.0 - max(_WoodBare, 0.01 * fell)), -ride.z); float most = max(-0.8 * skin.w * g.x, 1e-5); g.y = most * (1.0 - exp(-g.y / most));     /* LumpHigh */ heap = (p - skin.xyz) * g.xyx; n = normalize(n * float3(g.y, g.x, g.y) + float3(0.0, 1e-5, 0.0)); p = skin.xyz; off = off || g.x < 0.01; }
                float thick = length(p); if (f.pivot.w > 0.0 && ride.z == 0.0) p *= lerp(1.0, f.pivot.w, t) / lerp(1.0, f.pivot.w, ride.y);     // the rings left out below a tear lie together at its edge, as thin as it is there (WoodTree.Taper); elsewhere this is 1
                if (ride.z == 0.0 && ride.y < seg.w) { float3 ax = normalize(seg.xyz + float3(0.0, 1e-6, 0.0)); p -= ax * dot(p, ax); }     // and flat in that cut: at a bend rings lean, and would stand out of it as loops
                bool gone = off || seg.w > 1.5 || (ride.z > 0.0 && (ride.z <= max(_WoodBare, 1.0 - (1.0 - _WoodBare) * (1.0 - 0.01 * fell)) || ride.y < seg.w) || pad && ride.y < seg.w); if (!pad) n = Turn(q, n);     /* a lump stays upright */ if (gone) { t = ride.y; u = saturate(t); q = normalize(lerp(f.q0, b, u)); n = float3(0.0, 1.0, 0.0); }     // a hidden ring is one point on the axis, the same bits for all its corners in every pass (the shadow's bias goes along n): no triangle of it has a size, and one that reaches to a ring that is drawn closes that one
                float3 arm = Turn(q, p); if (leaf && load > 0.05 && dot(skin.xyz, skin.xyz) > 0.5) Hang(arm, n, Turn(q, skin.xyz), load, ride.z); p = f.pivot.xyz + Turn(q, seg.xyz * t); if (!gone) p += arm + heap;
                if (load > 0.05 && !gone)
                {
                    float up = Turn(q, normalize(seg.xyz + float3(0, 1e-6, 0))).y, level = 1.0 - up * up; snow = float2(ride.z == 0.0 ? load * level : load, ride.z > 0.0 ? 1.0 : pad ? 2.0 : 0.0);
                    if (ride.z == 0.0)
                    {   // rounded over the edge of the limb when there is much
                        float r = Bank(own), high = min(load / 120.0, 1.5 * thick + 0.02) * level * max(r, 0.0); p.y += high * smoothstep(-0.05, 0.6, n.y); p.xz += n.xz * (0.45 * high * smoothstep(-0.25, 0.25, n.y)); snow.x *= smoothstep(0.02, 0.22, r + 0.35 * saturate(1.0 - load / 5.0));
                    }
                }
            }
            else if (_WoodMode == 2)
            {
                burn = float4(_WoodBurn[2 * _WoodUpper].xyz, 0.0);
                WoodFrame a = _WoodPose[_WoodUpper]; float3 p1 = a.pivot.xyz + Turn(a.q1, p - _WoodUpperRest.xyz), n1 = Turn(a.q1, n), p0 = p, n0 = n;
                if (_WoodLower >= 0) { WoodFrame b = _WoodPose[_WoodLower]; p0 = b.pivot.xyz + Turn(b.q1, p - _WoodLowerRest.xyz); n0 = Turn(b.q1, n); }
                p = lerp(p0, p1, ride.x); n = lerp(n0, n1, ride.x);
            }
        }

        struct In { float3 pos : POSITION; float3 normal : NORMAL; float4 color : COLOR; float3 ride : TEXCOORD0; float4 skin : TEXCOORD1; };
        struct V2F { float4 clip : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1; float3 color : TEXCOORD2; float fog : TEXCOORD3; float4 skin : TEXCOORD4; float4 burn : TEXCOORD5; float3 at : TEXCOORD6; float3 spot : TEXCOORD7; float2 snow : TEXCOORD8; };     // spot: tongues of flame up to here, how many the segment has, its number (-1: a leaf or a torn end)
        // How near a tongue of flame a place on the wood is, 0..1: TreeFlames.Spot, Place and Count, where the flames stand. Change both.
        float FromTongue(float3 s, float k) { float a = s.x - k - 0.5 - 0.7 * (frac(s.z * 0.381966 + k * 0.5698403) - 0.5); return (0.3 + 0.7 * frac(s.z * 0.618034 + k * 0.7548777)) * exp(-5.0 * a * a); }
        float NearFlame(float3 s)
        {
            if (s.z < 0.0) return 0.65; float k = clamp(floor(s.x), 0.0, s.y - 1.0); return max(FromTongue(s, k), max(FromTongue(s, max(k - 1.0, 0.0)), FromTongue(s, min(k + 1.0, s.y - 1.0))));
        }
        V2F Vert(In v)
        {
            V2F o; o.spot = float3(0, 1, -1); if (_WoodMode == 1 && v.ride.z <= 0.0) { float s = floor(v.ride.x + 0.5), n = clamp(floor(length(_WoodSegs[(uint)s].xyz) / 0.35 + 0.5), 1.0, 8.0); o.spot = float3(v.ride.y * n, n, s); } else if (v.ride.z > 0.0) o.spot.y = v.ride.z;
            float3 p = v.pos, n = v.normal; Wood(p, n, v.ride, v.skin, v.color.a, o.burn, o.snow); if (v.ride.z < 0.0) v.skin = 0.0;
            if (v.ride.z > 0.0) v.skin = _WoodMode == 1 && _WoodBroad < 0.5 && v.skin.w > 0.0 && dot(v.skin.xyz, v.skin.xyz) > 0.5 ? float4(dot(v.pos, cross(v.normal, v.skin.xyz)) / v.skin.w, dot(v.pos, v.skin.xyz) / v.skin.w, -1.0, 0.0) : 0.0;     /* a place on a fan of needles, in its lengths */ float turn = 6.2832 * v.skin.x / max(v.skin.w, 1e-3); o.at = _WoodMode == 1 && v.ride.z <= 0.0 && v.skin.w > 0.0 ? float3(cos(turn) * v.skin.w * 0.159, v.skin.y, sin(turn) * v.skin.w * 0.159) : v.pos;     /* metres on the wood, whatever it does */ o.world = TransformObjectToWorld(p); o.clip = TransformWorldToHClip(o.world); o.normal = TransformObjectToWorldNormal(n); o.color = v.color.rgb; if (_WoodMode == 1 && v.ride.z > 0.0) o.color = lerp(o.color, float3(0.17, 0.09, 0.04) * (0.6 + 0.8 * frac(v.ride.z * 37.0)), _WoodBrown); if (_WoodMode == 1 && v.ride.z > 0.0 && o.burn.w > 0.5) { float own = frac(v.ride.z * 91.0); o.color = lerp(o.color, float3(0.15, 0.075, 0.03) * (0.5 + own), saturate(o.burn.x * 1.6)); o.color = lerp(o.color, 0.012, smoothstep(0.75, 1.0, o.burn.x) * (0.35 + 0.65 * own)); } o.skin = v.skin; o.fog = ComputeFogFactor(o.clip.z); return o;
        }
        // Eleven needles in a fan, each a little out of line and of its own length; never thinner than a pixel, so that from afar they close.
        void Needles(V2F i)
        {
            [branch] if (i.skin.z < -0.5)
            {
                float half_ = 0.05 + 0.37 * i.skin.y, c = (i.skin.x / half_ * 0.5 + 0.5) * 11.0, k = floor(c), h = frac(sin(dot(float3(k, i.spot.y, 1.0), float3(12.99, 78.23, 3.1))) * 4375.5), px = length(fwidth(i.skin.xy));
                clip(min(max(0.018 * (1.15 - i.skin.y), 0.7 * px) - abs(c - k - 0.3 - 0.4 * h) * half_ * 0.1818, 0.72 + 0.28 * frac(h * 57.0) - i.skin.y));
            }
        }
        // Snow from below: what comes through it from the sun and the sky above, bluish; the ground's own light alone would leave it brown.
        float3 Through(Light sun, float thin, float ao) { return float3(0.72, 0.90, 1.12) * (sun.color * (saturate(sun.direction.y) * sun.shadowAttenuation * thin) + max(SampleSH(float3(0, 1, 0)), 0.0) * (0.6 * ao)); }
        // How white it is there: the upper side, with a ragged edge; the tips of needles and all of them from below stay green, broad leaves hold more and let some show.
        float Snowy(V2F i, float3 face)
        {
            if (i.snow.x < 0.05) return 0.0; if (i.snow.y > 1.5) return 1.0; float3 n = normalize(i.normal); float rough = WoodNoise(i.at * 34.0) - 0.5, white;
            if (i.snow.y < 0.5) { float edge = lerp(0.25, -0.05, saturate(i.snow.x / 20.0)); white = smoothstep(edge, edge + 0.2, n.y + 0.35 * rough) * saturate(0.6 * i.snow.x); }
            else if (_WoodBroad > 0.5) white = smoothstep(0.25, 0.6, abs(n.y) + 0.5 * rough) * saturate(i.snow.x / 7.0) * (face.y > 0.0 ? 0.95 : 0.5 * smoothstep(-0.1, 0.15, rough));
            else white = smoothstep(0.3, 0.7, abs(n.y) + 0.3 * rough) * saturate(i.snow.x / 7.0) * (face.y > 0.0 ? 0.9 : 0.05) * (1.0 - smoothstep(0.5, 0.85, i.skin.y));
            return white * saturate(1.0 - 3.0 * i.burn.x);
        }
        float3 Facing(V2F i) { float3 n = normalize(i.normal); return i.snow.y < 1.5 && dot(n, GetWorldSpaceViewDir(i.world)) < 0.0 ? -n : n; }   // slabs and leaves have no thickness, lumps have
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog
            half4 Frag(V2F i) : SV_Target
            {
                Needles(i);
                float3 n = Facing(i), view = normalize(GetWorldSpaceViewDir(i.world)), face = n; bool pad = i.snow.y > 1.5; float below = pad ? smoothstep(0.15, -0.5, face.y) : i.snow.y > 0.5 && face.y < 0.0 ? 1.0 : 0.0; float3 from = i.world + (0.35 * below) * _MainLightPosition.xyz;     /* the shadow above the snow, not its own */ Light sun = GetMainLight(TransformWorldToShadowCoord(from), from, half4(1, 1, 1, 1)); float ao = 1.0, wet = _Smooth, hole = 1.0; float3 c = i.color; WoodBark(i.skin, i.world, c, n, hole, wet); float3 glow = 0.0; float white = Snowy(i, face); if (white > 0.0) { c = lerp(c, float3(0.86, 0.88, 0.90), white); n = normalize(lerp(n, face, white)); wet = lerp(wet, 0.2, white); hole = lerp(hole, 1.0, white); }
                [branch] if (pad && below > 0.05) { float green = smoothstep(0.48, 0.64, WoodNoise(i.at * 24.0)) * smoothstep(0.03, 0.01, length(fwidth(i.world))); c = lerp(c, lerp(float3(0.09, 0.17, 0.07), float3(0.13, 0.22, 0.05), _WoodBroad), 0.75 * green * below); }     /* what it lies on shows through from below */
                [branch] if (i.burn.w > 0.5) glow = i.burn.y * float3(1.3, 0.30, 0.03);     // the edge that eats a leaf
                else if (i.burn.x > 0.004)
                {   // hottest where a tongue of flame stands, and below it
                    WoodBurn w; w.charred = i.burn.x; float hot = NearFlame(i.spot), px = length(fwidth(i.world)), afar = smoothstep(0.0015, 0.006, px); w.heat = i.burn.z * 1000.0 - 260.0 * (1.0 - hot); w.burnt = i.burn.y; w.air = 0.0; w.time = _Time.y; w.away = saturate(0.55 - 0.45 * hot + 0.25 * n.y - 0.15 * afar * hot); float r = i.skin.w * 0.159; w.split = i.skin.w > 0.0 ? BurnSplit(w.charred, r, i.skin.y, i.skin.x / max(r, 1e-4), 0.3, 0.10) : 0.0;
                    glow = WoodChar(i.skin, i.at, i.world, n, w, px, c, wet) * (1.0 + 1.5 * afar * hot);     // from some metres off the cracks are thinner than a pixel, but their light is not lost
                }
                #if defined(_SCREEN_SPACE_OCCLUSION)
                ao = SampleAmbientOcclusion(GetNormalizedScreenSpaceUV(i.clip));
                #endif
                float3 h = normalize(sun.direction + view); float lit = saturate(dot(n, sun.direction)) * sun.shadowAttenuation;
                float3 col = c * (sun.color * lit + SampleSH(n) * (ao * hole)) + sun.color * lit * wet * 0.3 * pow(saturate(dot(n, h)), 24.0) + glow;
                [branch] if (below * white > 0.02) col += c * Through(sun, pad ? 0.26 : 0.35, ao) * (below * white);
                #if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
                InputData inputData = (InputData)0; inputData.positionWS = i.world; inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.clip); uint pixelLightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light lamp = GetAdditionalLight(lightIndex, i.world); col += c * lamp.color * (saturate(dot(n, lamp.direction)) * lamp.distanceAttenuation * ao);
                LIGHT_LOOP_END
                #endif
                return half4(MixFog(col, i.fog), 1.0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 ShadowVert(In v) : SV_POSITION
            {
                float3 p = v.pos, n = v.normal; float4 burn; float2 snow; Wood(p, n, v.ride, v.skin, v.color.a, burn, snow); float3 w = TransformObjectToWorld(p), wn = TransformObjectToWorldNormal(n); wn = dot(wn, _LightDirection) < 0.0 ? -wn : wn;
                float4 c = TransformWorldToHClip(ApplyShadowBias(w, wn, _LightDirection));
                #if UNITY_REVERSED_Z
                c.z = min(c.z, UNITY_NEAR_CLIP_VALUE);
                #else
                c.z = max(c.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return c;
            }
            half4 ShadowFrag() : SV_Target { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment DepthFrag
            half4 DepthFrag(V2F i) : SV_Target { Needles(i); return i.clip.z; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment NormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 NormalsFrag(V2F i) : SV_Target { Needles(i); return MC_DepthNormalsOut(Facing(i)); }
            ENDHLSL
        }
    }
}
