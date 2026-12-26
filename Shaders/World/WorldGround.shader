// The ground of the World scene (WorldScene.cs): the colours of five pictures from above (WorldGroundPaint), bare rock on what is steep. Weather as in SkyLit.shader.
// Also the far land (WorldFarLand.cs), which has its snow from here; on the chunks Snow/SnowTerrain.shader lays it, so their vertices are lifted as SandTerrain's.
Shader "MarchingCubes/World Ground"
{
    Properties
    {
        [NoScaleOffset] _Near ("From above, near", 2D) = "gray" {}
        [NoScaleOffset] _Mid ("Further off", 2D) = "gray" {}
        [NoScaleOffset] _Far ("Far", 2D) = "gray" {}
        [NoScaleOffset] _Wide ("Farther", 2D) = "gray" {}
        [NoScaleOffset] _Vast ("To the horizon", 2D) = "gray" {}
        [NoScaleOffset] _Woods ("Woods (WorldWoods)", 2D) = "black" {}
        [NoScaleOffset] _WoodsWide ("Woods, wide", 2D) = "black" {}
        _WoodsRect ("Their corner, 1 / side, 1 = there", Vector) = (0, 0, 0, 0)
        _WoodsWideRect ("The same", Vector) = (0, 0, 0, 0)
        _WoodsFrom ("Metres to where the last trees stand, 0: no woods", Float) = 0
        _NearRect ("Corner (xz), 1 / side, 1 = there", Vector) = (0, 0, 0, 0)
        _MidRect ("The same", Vector) = (0, 0, 0, 0)
        _FarRect ("The same", Vector) = (0, 0, 0, 0)
        _WideRect ("The same", Vector) = (0, 0, 0, 0)
        _VastRect ("The same", Vector) = (0, 0, 0, 0)
        _Finer ("Far land: where finer ground lies over it, middle and half", Vector) = (0, 0, -1, -1)
        _FinerUp ("The same upwards: middle, half", Vector) = (0, 1000000, 0, 0)
        _Sink ("How far it is sunk there, 1: left out where the chunks are; 1: a landform by itself; w: this is far land", Vector) = (0, 0, 0, 0)
        _Rock ("Bare rock", Color) = (0.42, 0.41, 0.395, 1)
        _Steep ("Bare rock: from, all (degrees)", Vector) = (38, 54, 0, 0)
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
        #include "../TerrainGround.hlsl"      // after it: they share the snow's globals
        CBUFFER_START(UnityPerMaterial)
            float4 _NearRect, _MidRect, _FarRect, _WideRect, _VastRect, _Finer, _FinerUp, _Sink, _Rock, _Steep, _WoodsRect, _WoodsWideRect; float _WoodsFrom;
        CBUFFER_END
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; float2 under : TEXCOORD0; };     // color: ChunkMesher.VertexColorWithAO
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float2 open : TEXCOORD2; float cut : SV_ClipDistance0; };       // y: -1 ground, 0 the bare rock of a landform .. 1 what grows on it (WorldGroundField.SurfaceRidge)
        // The same in every pass, to the bit
        float3 Place(Attributes v)
        {
            precise float3 p = TransformObjectToWorld(v.positionOS.xyz);
            [branch] if (_Sink.w > 0.0) { if (all(abs(p.xz - _Finer.xy) < _Finer.zw - 0.01)) { float in01 = saturate((_FinerUp.y - abs(p.y - _FinerUp.x)) / 16.0); if (_Sink.z > 0.0) p -= (_Sink.y > 0.0 ? 1.6 : 5.0) * in01 * v.normalOS; else p.y -= (v.under.x + _Sink.x) * in01; } }
            else p.y += MC_GroundOffset(p, _WorldSpaceCameraPos.xz, saturate(1.0 - 4.0 * v.color.g));
            return p;
        }
        // Below 0: well inside the chunks, where this land is not drawn. At their edge both are, one under the other
        float Cut(float3 p)
        {
            if (_Sink.w <= 0.0 || _Sink.y <= 0.0) return 1.0; float2 d = abs(p.xz - _Finer.xy) - _Finer.zw + (_Sink.z > 0.0 ? 10.0 : 48.0); return max(max(d.x, d.y), abs(p.y - _FinerUp.x) - _FinerUp.y + 12.0);
        }
        Varyings Vert(Attributes v)
        {
            Varyings o;
            precise float3 p = Place(v); precise float4 cs = TransformWorldToHClip(p);
            o.positionWS = p;
            o.normalWS = TransformObjectToWorldNormal(v.normalOS);
            o.positionCS = cs;
            o.cut = Cut(p);
            o.open = float2(v.color.a, _Sink.w > 0.0 ? v.under.y : v.color.r);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include "../Sky/SkyShadow.hlsl"
            TEXTURE2D(_Near); TEXTURE2D(_Mid); TEXTURE2D(_Far); TEXTURE2D(_Wide); TEXTURE2D(_Vast); TEXTURE2D(_Woods); TEXTURE2D(_WoodsWide); SAMPLER(sampler_Near);

            float Hash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
            float Noise(float3 p)
            {
                float3 i = floor(p), f = p - i;
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(Hash(i), Hash(i + float3(1, 0, 0)), f.x), lerp(Hash(i + float3(0, 1, 0)), Hash(i + float3(1, 1, 0)), f.x), f.y),
                            lerp(lerp(Hash(i + float3(0, 0, 1)), Hash(i + float3(1, 0, 1)), f.x), lerp(Hash(i + float3(0, 1, 1)), Hash(i + float3(1, 1, 1)), f.x), f.y), f.z);
            }

            // blur: mip levels, for walls: a picture from above is stretched there
            void Lay(TEXTURE2D(map), float4 rect, float2 p, float2 dx, float2 dy, float blur, inout float3 c)
            {
                float2 uv = (p - rect.xy) * rect.z, off = abs(uv - 0.5);
                float on = rect.w * smoothstep(0.5, 0.44, max(off.x, off.y));
                [branch] if (on > 0.0) c = lerp(c, SAMPLE_TEXTURE2D_GRAD(map, sampler_Near, uv, dx * rect.z * blur, dy * rect.z * blur).rgb, on);
            }

            // The woods seen from afar, from where the trees themselves fade out (WorldTree.shader): the colour of the crowns, a how much of the land they cover
            float4 Woods(float3 p, float away, float2 dx, float2 dy)
            {
                float4 w = 0.0; float from = _WoodsFrom > 0.0 ? smoothstep(0.85 * _WoodsFrom, _WoodsFrom, away) : 0.0;
                [branch] if (from > 0.0)
                {
                    float2 a = (p.xz - _WoodsWideRect.xy) * _WoodsWideRect.z, b = (p.xz - _WoodsRect.xy) * _WoodsRect.z, oa = abs(a - 0.5), ob = abs(b - 0.5);
                    w = SAMPLE_TEXTURE2D_GRAD(_WoodsWide, sampler_Near, a, dx * _WoodsWideRect.z, dy * _WoodsWideRect.z); w.a *= _WoodsWideRect.w * smoothstep(0.5, 0.46, max(oa.x, oa.y));
                    w = lerp(w, SAMPLE_TEXTURE2D_GRAD(_Woods, sampler_Near, b, dx * _WoodsRect.z, dy * _WoodsRect.z), _WoodsRect.w * smoothstep(0.5, 0.44, max(ob.x, ob.y)));
                    float rough = lerp(0.5, Noise(float3(p.x, 0.0, p.z) * 0.07), saturate(2.0 - away / 3000.0));       // clumps and gaps
                    w.a = from * saturate(1.45 * w.a * (0.55 + 0.9 * rough)); w.rgb *= 0.7 + 0.6 * rough;       // 1.45: from the side the crowns hide the ground between them
                }
                return w;
            }

            // ---- the landforms of bare rock (Scripts/World/Rock), those nearest to you
            static int s_kind = -1; static float3 s_in = 0.0; static bool s_shore = false; static float s_black = 0.0;      // what FormRock found: which landform, where in it
            float4 _RockFormAt[24], _RockFormLevel[24]; float _RockFormCount;       // middle, reach, kind; level, how it leans
            // Bare rock outside all circles is dolomite, but low down it is that of the Mediterranean shores: the mountains stand higher
            int FormKind(int i, float y) { return _RockFormAt[i].z > 1e8 && y < 72.0 ? 0 : (int)(_RockFormAt[i].w + 0.5); }
            // in the order of RockForm.Kind: two colours of its beds, w: m from bed to bed; what runs down it, w: how much; what grows on it
            static const float4 kBed[12] = { float4(0.52, 0.46, 0.38, 3.2), float4(0.47, 0.44, 0.39, 9.0), float4(0.42, 0.20, 0.11, 7.0), float4(0.38, 0.30, 0.23, 4.2), float4(0.42, 0.40, 0.37, 5.0), float4(0.44, 0.39, 0.35, 30.0), float4(0.46, 0.43, 0.38, 9.0), float4(0.42, 0.20, 0.11, 11.0), float4(0.125, 0.115, 0.11, 2.0), float4(0.70, 0.69, 0.64, 2.0), float4(0.43, 0.20, 0.11, 2.3), float4(0.50, 0.45, 0.38, 3.2) };
            static const float3 kBedB[12] = { float3(0.63, 0.58, 0.50), float3(0.53, 0.50, 0.44), float3(0.54, 0.31, 0.19), float3(0.50, 0.41, 0.31), float3(0.58, 0.49, 0.38), float3(0.52, 0.44, 0.37), float3(0.50, 0.47, 0.42), float3(0.54, 0.31, 0.19), float3(0.20, 0.175, 0.155), float3(0.76, 0.75, 0.70), float3(0.54, 0.31, 0.185), float3(0.60, 0.55, 0.48) };
            static const float4 kRuns[12] = { float4(0.30, 0.28, 0.25, 0.5), float4(0.17, 0.165, 0.16, 0.75), float4(0.20, 0.10, 0.07, 0.55), float4(0.21, 0.19, 0.17, 0.55), float4(0.23, 0.23, 0.24, 0.6), float4(0.25, 0.24, 0.235, 0.6), float4(0.24, 0.23, 0.21, 0.7), float4(0.20, 0.10, 0.07, 0.5), float4(0.36, 0.36, 0.33, 0.3), float4(0.55, 0.53, 0.45, 0.4), float4(0.20, 0.10, 0.07, 0.55), float4(0.33, 0.31, 0.28, 0.5) };
            static const float4 kWarm[12] = { float4(0.56, 0.38, 0.25, 0.5), float4(0.56, 0.33, 0.17, 0.7), float4(0.0, 0.0, 0.0, 0.0), float4(0.0, 0.0, 0.0, 0.0), float4(0.60, 0.46, 0.32, 0.4), float4(0.0, 0.0, 0.0, 0.0), float4(0.0, 0.0, 0.0, 0.0), float4(0.0, 0.0, 0.0, 0.0), float4(0.30, 0.17, 0.10, 0.5), float4(0.0, 0.0, 0.0, 0.0), float4(0.0, 0.0, 0.0, 0.0), float4(0.60, 0.40, 0.27, 0.5) };
            static const float3 kGrows[12] = { float3(0.17, 0.19, 0.095), float3(0.065, 0.115, 0.03), float3(0.2, 0.2, 0.1), float3(0.085, 0.14, 0.048), float3(0.23, 0.29, 0.10), float3(0.06, 0.10, 0.04), float3(0.095, 0.155, 0.052), float3(0.13, 0.16, 0.08), float3(0.25, 0.27, 0.13), float3(0.16, 0.24, 0.07), float3(0.2, 0.2, 0.1), float3(0.10, 0.14, 0.05) };
            // Its rock at a point: a how sure that there is a landform at all
            static const float4 kCanyon[11] = { float4(290.0, 0.17, 0.145, 0.135), float4(350.0, 0.36, 0.24, 0.15), float4(385.0, 0.33, 0.32, 0.21), float4(490.0, 0.36, 0.34, 0.24), float4(560.0, 0.42, 0.33, 0.23), float4(730.0, 0.43, 0.235, 0.155), float4(930.0, 0.4, 0.205, 0.135), float4(1020.0, 0.4, 0.175, 0.11), float4(1140.0, 0.64, 0.53, 0.38), float4(1200.0, 0.5, 0.42, 0.31), float4(1290.0, 0.56, 0.49, 0.38) };      // Canyon.cs: top of each bed in metres of the real one (x 0.34), its colour
            float4 FormRock(float3 p, float3 N, float grows, float away, float isRock)
            {
                int n = (int)_RockFormCount, at = -1; [loop] for (int i = 0; i < n; i++) { float2 d = p.xz - _RockFormAt[i].xy; if (dot(d, d) < _RockFormAt[i].z * _RockFormAt[i].z) { at = i; break; } }
                [branch] if (at < 0 || (isRock <= 0.0 && _RockFormLevel[at].w > 0.5)) return 0.0;
                int k = FormKind(at, p.y); float2 q = p.xz - _RockFormAt[at].xy; float y = p.y - _RockFormLevel[at].x - dot(q, _RockFormLevel[at].yz), fine = saturate(1.5 - away / 500.0); s_kind = k; s_in = float3(q.x, y, q.y); s_shore = k == 0 && _RockFormAt[at].z > 1e8;
                float w = Noise(float3(q.x, y * 0.8, q.y) * 0.09), v = lerp(0.5, Noise(float3(q.x, y, q.y) * 0.7), fine), bed = (y + 3.0 * w + 0.4 * v) / kBed[k].w, b = floor(bed), f = bed - b;
                float t0 = Hash(float3(b, 3.7, k)), t1 = Hash(float3(b + 1.0, 3.7, k)), t = lerp(t0, t1, smoothstep(0.86, 1.0, f)); if (k == 2) t = 0.45 + 0.35 * t;      // the mesas are one thick red bed: only a breath of stripes
                float3 c = lerp(kBed[k].rgb, kBedB[k], t) * (0.72 + 0.28 * w + 0.28 * v);
                [branch] if (k == 7) { float up = y / 0.34; float3 of = kCanyon[10].yzw; [unroll] for (int n2 = 9; n2 >= 0; n2--) of = up < kCanyon[n2].x ? kCanyon[n2].yzw : of; c = of * (0.78 + 0.28 * t + 0.16 * w + 0.12 * v); }      // the great canyon: each bed has its own
                float runs = Noise(float3((q.x + q.y) * 0.22, y * 0.02, (q.x - q.y) * 0.22)), warm = Noise(float3((q.x - q.y) * 0.11, y * 0.035, (q.x + q.y) * 0.11 + 9.0)), wall = saturate(1.35 - 1.6 * N.y);
                c = lerp(c, kWarm[k].rgb * (0.75 + 0.5 * v), kWarm[k].w * wall * smoothstep(0.5, 0.78, warm)); c = lerp(c, kRuns[k].rgb, kRuns[k].w * wall * smoothstep(0.48, 0.8, runs));
                // By the sea: black with lichen and algae as far as the waves and their spray reach, uneven and in streaks up the wall; greyer some way above. Brown under water
                [branch] if ((k <= 1 || k == 9) && p.y < 24.0)
                {
                    float up = p.y - 4.2 * runs - 2.0 * w - 1.4 * v, black = 1.0 - smoothstep(-1.5, 3.6, up); c *= lerp(0.64, 1.0, smoothstep(0.0, 15.0, up)); s_black = black;
                    c = lerp(c, lerp(float3(0.13, 0.12, 0.105), float3(0.085, 0.082, 0.077) * (0.7 + 0.6 * v), smoothstep(-2.5, -0.3, p.y)), 0.68 * black); grows *= 1.0 - black;
                }
                [branch] if (k == 11) { grows = smoothstep(0.42, 0.62, grows + 0.9 * (Noise(float3(q.x, y, q.y) * 0.31) - 0.5) + 0.5 * (v - 0.5)); c = lerp(c, lerp(float3(0.33, 0.28, 0.16), float3(0.22, 0.21, 0.10), w) * (0.7 + 0.6 * v), grows); return float4(c, 1.0); }      // dry grass and earth in tufts between the rock, not a veil over it
                c = lerp(c, kGrows[k] * (0.45 + 0.7 * w + 0.4 * v), grows); return float4(c, k == 4 ? 0.99 : 1.0);      // 0.99: this one has a fine relief
            }

            // ---- fine relief of the Dolomites' rock (RockRelief.cs), seen from the side it faces: how the surface leans, w: how open it lies
            #include "../Compute/RockLayersGPU.hlsl"
            TEXTURE2D(_RockReliefNear); TEXTURE2D(_RockReliefGreat); TEXTURE2D(_RockReliefScree); SAMPLER(sampler_RockReliefNear); float4 _RockReliefOn;
            static const float2 kPlain = float2(120.0, 260.0);      // m: nearer than the first the rock has only its own shape and colours, from the second on all of the relief
            float4 ReliefAt(float3 p, float3 N, float away)
            {
                float3 w = pow(abs(N), 4.0); w /= w.x + w.y + w.z; float3 lean = 0.0; float open = 0.0, g = lerp(0.35, 1.0, smoothstep(40.0, 400.0, away));
                float2 uv[3] = { float2(p.z, p.y), float2(p.x, p.z), float2(p.x, p.y) }; float3 U[3] = { float3(0, 0, 1), float3(1, 0, 0), float3(1, 0, 0) }, V[3] = { float3(0, 1, 0), float3(0, 0, 1), float3(0, 1, 0) }; float2 dx[3], dy[3]; int k;
                [unroll] for (k = 0; k < 3; k++) { dx[k] = ddx(uv[k]); dy[k] = ddy(uv[k]); }
                [unroll] for (k = 0; k < 3; k++) [branch] if (w[k] > 0.02)
                {
                    float2 o = 37.0 * k; float4 a = SAMPLE_TEXTURE2D_GRAD(_RockReliefNear, sampler_RockReliefNear, (uv[k] + o) * _RockReliefOn.x, dx[k] * _RockReliefOn.x, dy[k] * _RockReliefOn.x), b = SAMPLE_TEXTURE2D_GRAD(_RockReliefGreat, sampler_RockReliefNear, (uv[k] + o) * _RockReliefOn.y, dx[k] * _RockReliefOn.y, dy[k] * _RockReliefOn.y);
                    float2 s = a.xy + g * b.xy; lean += w[k] * (s.x * U[k] + s.y * V[k]); open += w[k] * a.w * lerp(1.0, b.w, g);
                }
                return float4(lean, open);
            }

            bool Dolomite(float3 p) { int n = (int)_RockFormCount; [loop] for (int i = 0; i < n; i++) { float2 d = p.xz - _RockFormAt[i].xy; if (dot(d, d) < _RockFormAt[i].z * _RockFormAt[i].z) return FormKind(i, p.y) == 4; } return false; }
            // The beds of the Dolomites as they lie in the rock (RockLayers.Out with DolomiteMountains.kBeds), for walls too far off to have them in their shape: under a ledge it is dark, on it light
            float4 _WorldGroundAt; float _RockSlabs, _RockBlocks;
            float BedOut(int k) { float b = RL_U(k, 2, 5u); return RL_U(k, 1, 5u) < 0.25 ? -0.45 - 0.55 * b : 0.75 * b - 0.05; }
            float Beds(float3 p, float3 N, float away)
            {
                float wide = fwidth(p.y), on = smoothstep(120.0, 260.0, away) * saturate(1.6 - 1.8 * abs(N.y)) * saturate(1.5 - wide / 3.0); [branch] if (on <= 0.0) return 1.0;
                RockLook l = (RockLook)0; l.seed = 5; l.thick = 5.0; l.vary = 0.9; float2 q = p.xz + _WorldGroundAt.xy; float t = (p.y + 1.2 * (Noise(p * 0.07) - 0.5) - 0.05 * q.x - 0.02 * q.y) / l.thick, low, high, a, b; float own = BedOut(RL_Bed(t, l, low, high)), over = BedOut(RL_Bed(high + 0.01, l, a, b)), soft = max(1.2, wide);
                float up = (high - t) * l.thick, down = (t - low) * l.thick; return 1.0 + on * (0.22 * own - 0.55 * saturate(over - own) * saturate(1.0 - up / soft) + 0.25 * saturate(own - over) * saturate(1.0 - up / soft) - 0.12 * saturate(1.0 - down / soft));
            }

            // The slabs of the Dolomites near you, for each pixel: the same RockLayers.Out their shape is made with (kBeds), so an edge lies where the rock's own ledge is and is as sharp as it, whatever the cells of the land can hold. m that the rock stands out there
            float Slabs(float3 p, float wide)
            {
                RockLook l = (RockLook)0; l.seed = 5; l.thick = 5.0; l.vary = 0.9; l.reach = 1.3; l.soft = 0.25; l.block = 11.0; l.crack = 0.6; l.deep = 1.1; l.bend = 1.5; l.dip = float2(0.05, 0.02); l.chip = 0.8;
                return RL_Out(float3(p.x + _WorldGroundAt.x, p.y, p.z + _WorldGroundAt.y), l, clamp(wide, 0.91, 2.0));      // from 0.9 on without its grain, which is drawn out into streaks on a wall
            }
            // What the cells of the land lose of the Stonecutter's blocks: the third and fourth size of RL_Blocks(q, 42, 17, 3.2, 4, 41) as WorldRock.compute asks for them, same places and depths. The two greater sizes stand in the land itself. m that it stands out
            float Blocks(float3 p, float wide, float away)
            {
                float3 q = float3(p.x + _WorldGroundAt.x, p.y, p.z + _WorldGroundAt.y); float cell = clamp(away / 72.0, 0.25, 2.0), broken = RL_S(-0.12, 0.28, MC_Fbm3(q.x / 54.6, q.y / 75.6, q.z / 54.6, 2, 50u, 0.0)), size = 42.0 * 0.37 * 0.37, push = 17.0 * 0.42 * 0.42, tall = lerp(lerp(3.2, 1.0, 0.35), 1.0, 0.35), o = 0.0;
                [loop] for (int n = 2; n < 4; n++)
                {
                    float lost = RL_S(20.0 * cell, 5.0 * cell, size) * RL_S(size, 0.35 * size, 3.0 * wide) * lerp(0.12, 1.0, broken); [branch] if (lost > 0.0) { float c = cos(1.1 * n), v = sin(1.1 * n), warp = 0.12 * size * MC_Fbm(q.x / size + q.y / (size * tall), q.z / size, 2, 48u, 0.0); o += lost * push * RL_Cells(float3((c * q.x + v * q.z + warp) / size, q.y / (size * tall), (c * q.z - v * q.x - warp) / size), 41u + (uint)n * 101u, 0.12, 0.14); }
                    size *= 0.37; push *= 0.42; tall = lerp(tall, 1.0, 0.35);
                }
                return o;
            }
            // x: how far its whole layer stands out; y: how dark it is under the ledge over it (the same beds, bent as RL_Out bends them)
            float2 Ledge(float3 p, float wide)
            {
                RockLook l = (RockLook)0; l.seed = 5; l.thick = 5.0; l.vary = 0.9; float2 q = p.xz + _WorldGroundAt.xy; float t = (p.y + 0.9 * MC_Fbm(q.x * 0.07, q.y * 0.07, 2, 18u, 0.0) - 0.05 * q.x - 0.02 * q.y) / l.thick, low, high, a, b; float own = 1.3 * BedOut(RL_Bed(t, l, low, high)), over = 1.3 * BedOut(RL_Bed(high + 0.01, l, a, b)), up = (high - t) * l.thick;
                return float2(own, saturate(over - own) * saturate(1.0 - up / max(0.35 + 0.8 * saturate(over - own), 1.5 * wide)));
            }
            // N leaned by how much stands out from pixel to pixel
            float3 Lean(float3 p, float3 N, float o, float much)
            {
                float3 px = ddx(p), py = ddy(p), a = cross(py, N), b = cross(N, px); float d = dot(px, a); float3 g = (ddx(o) * a + ddy(o) * b) * (d < 0.0 ? -1.0 : 1.0) / max(abs(d), 1e-7); float n = length(g); return normalize(N - much * g * min(1.0, 1.6 / max(n, 1e-4)));
            }

            // The mesas' own Stonecutter for each pixel (Mesa.Rock), as Blocks for the Dolomites: upright blocks, and layers at the foot of the cliff and under its cap. far: on the land that is only a height, the cap that stands out and the hollow under it as well
            float4 _MesaAt, _MesaA[8], _MesaB[8];
            float MesaOut(float3 q, float wide, float away, bool far, out float dark)
            {
                float cell = far ? 6.0 : clamp(away / 72.0, 0.25, 2.0), broken = RL_S(-0.12, 0.28, MC_Fbm3(q.x / 65.0, q.y / 90.0, q.z / 65.0, 2, 144u, 0.0)), size = 50.0 * 0.37, push = 17.0 * 0.42, tall = lerp(5.5, 1.0, 0.35), o = 0.0; dark = 0.0;
                [loop] for (int n = 1; n < 4; n++)
                {
                    float lost = RL_S(20.0 * cell, 5.0 * cell, size) * RL_S(size, 0.35 * size, 3.0 * wide) * (n < 2 ? 1.0 : lerp(0.12, 1.0, broken)); if (far && n == 1) lost = max(lost, 0.7);
                    [branch] if (lost > 0.0) { float c = cos(1.1 * n), v = sin(1.1 * n), warp = 0.12 * size * MC_Fbm(q.x / size + q.y / (size * tall), q.z / size, 2, 142u, 0.0); o += lost * push * RL_Cells(float3((c * q.x + v * q.z + warp) / size, q.y / (size * tall), (c * q.z - v * q.x - warp) / size), 135u + (uint)n * 101u, 0.12, 0.14); }
                    size *= 0.37; push *= 0.42; tall = lerp(tall, 1.0, 0.35);
                }
                // which of its bodies this is: how far under its top, how far over its foot
                float under = 1e4, over = 1e4, least = 1e9; [loop] for (int i = 0; i < (int)_MesaAt.w; i++) { float2 d = q.xz - _MesaA[i].xy; float c = cos(_MesaB[i].x), s = sin(_MesaB[i].x); d = abs(float2(c * d.x + s * d.y, c * d.y - s * d.x)) - _MesaA[i].zw; float e = length(max(d, 0.0)) + min(0.0, max(d.x, d.y)); if (e < least) { least = e; under = _MesaB[i].y - q.y; over = q.y - _MesaB[i].z; } }
                RockLook l = (RockLook)0; l.seed = 9; l.thick = 11.0; l.vary = 0.95; l.reach = 5.0; l.soft = 0.35; l.block = 24.0; l.crack = 1.4; l.deep = 3.0; l.bend = 2.5; l.dip = float2(0.01, 0.005); l.chip = 1.6;
                float layered = lerp(0.22, 1.0, max(saturate((48.0 - under) / 14.0), saturate((46.0 - over) / 14.0))), out1 = RL_Out(q, l, clamp(wide, 0.91, 6.0)); o += (far ? 1.0 : 0.5) * layered * out1; dark = 0.5 * layered * saturate(-0.35 * out1);
                [branch] if (far) { under += 5.0 * MC_Fbm(q.x / 90.0, q.z / 90.0, 2, 77u, 0.0); float soft = max(1.0, wide); o += lerp(3.5, under < 34.0 ? -6.0 + 9.0 * saturate((under - 17.0) / 17.0) : 3.0, smoothstep(17.0 - soft, 17.0 + soft, under)); dark = max(dark, 0.75 * smoothstep(17.0 - soft, 17.0 + soft, under) * saturate((30.0 - under) / 12.0)); }
                return o;
            }

            // The Mediterranean hills' and islands' own Stonecutter for each pixel (MediHills.Rock, MediIsland.Rock): what the terrain's grid is too coarse for. far: on the land that is only a height, all of it
            float MediOut(float3 q, float wide, float away, bool far, bool isle, out float dark)
            {
                float cell = far ? 6.0 : clamp(away / 72.0, 0.25, 2.0), broken = RL_S(-0.12, 0.28, isle ? MC_Fbm3(q.x / 31.2, q.y / 43.2, q.z / 31.2, 2, 277u, 0.0) : MC_Fbm3(q.x / 28.6, q.y / 39.6, q.z / 28.6, 2, 451u, 0.0)), size = isle ? 24.0 : 22.0, push = isle ? 6.4 : 5.6, tall = isle ? 2.3 : 2.2, o = 0.0; uint seed = isle ? 268u : 442u;
                [loop] for (int n = 0; n < 4; n++)
                {
                    float lost = RL_S(20.0 * cell, 5.0 * cell, size) * RL_S(size, 0.35 * size, 3.0 * wide) * (n < 2 ? 1.0 : lerp(0.12, 1.0, broken));
                    [branch] if (lost > 0.0) { float c = cos(1.1 * n), v = sin(1.1 * n), warp = 0.12 * size * MC_Fbm(q.x / size + q.y / (size * tall), q.z / size, 2, seed + 7u, 0.0); o += lost * push * RL_Cells(float3((c * q.x + v * q.z + warp) / size, q.y / (size * tall), (c * q.z - v * q.x - warp) / size), seed + (uint)n * 101u, 0.12, n == 0 ? 0.3 : 0.14); }
                    size *= 0.37; push *= 0.42; tall = lerp(tall, 1.0, 0.35);
                }
                // no chipped edges: finer than the light can follow from pixel to pixel
                RockLook l = (RockLook)0; l.seed = 32; l.thick = 3.4; l.vary = 0.95; l.reach = 1.1; l.soft = 0.3; l.block = 9.0; l.crack = 0.45; l.deep = 1.3; l.bend = 0.8; l.dip = float2(0.26, 0.10); float3 at = q; float worn = 1.0;
                [branch] if (s_shore) { float2 m = q.xz + _WorldGroundAt.xy; l.dip = 0.0; at.y += 5.0 * MC_Fbm(m.x / 110.0, m.y / 110.0, 2, 1124u, 0.0) - 0.07 * m.x - 0.04 * m.y; worn = lerp(0.2, 1.0, RL_S(-0.16, 0.20, MC_Fbm(m.x / 34.0 + q.y / 21.0, m.y / 34.0, 2, 1125u, 0.0))); }      // MediShores.Layers
                float beds = RL_Out(at, l, clamp(wide, 0.91, 4.0)) * RL_S(2.0, 0.5, wide); beds *= beds < 0.0 ? worn : 1.0; o += beds; dark = saturate(-1.1 * beds - 0.15); return clamp(o, -4.0, 3.0);
            }
            // The orange and black of the Dolomites' walls: the warped pattern of Textures/Rocks/WarpedRockMasks.png, very large, and of two sizes that never meet the same way, so it does not repeat. Orange where the wall is fresh, most where it leans over; black in streaks where water runs down it
            TEXTURE2D(_RockStainMap); SAMPLER(sampler_RockStainMap); float _RockStain;
            float3 Warped(float2 uv, float2 dx, float2 dy, float2 size, float2 off) { return SAMPLE_TEXTURE2D_GRAD(_RockStainMap, sampler_RockStainMap, uv / size + off, dx / size, dy / size).rgb; }
            float3 Stained(float3 c, float3 p, float3 n, float sure)
            {
                float on = _RockStain * sure * smoothstep(0.62, 0.3, n.y); [branch] if (on <= 0.0) return c;
                float3 q = float3(p.x + _WorldGroundAt.x, p.y, p.z + _WorldGroundAt.y), dx = ddx(p), dy = ddy(p); float2 w = pow(abs(n.xz) + 1e-3, 4.0); w /= w.x + w.y; float orange = 0.0, black = 0.0;
                [unroll] for (int k = 0; k < 2; k++) [branch] if (w[k] > 0.02)
                {
                    float2 u = k == 0 ? q.zy : q.xy, du = k == 0 ? dx.zy : dx.xy, dv = k == 0 ? dy.zy : dy.xy; float o = 0.37 * k;
                    float3 a = Warped(u, du, dv, float2(230.0, 310.0), o), b = Warped(u, du, dv, float2(-590.0, 730.0), o + 0.21), s = Warped(u, du, dv, float2(74.0, 640.0), o + 0.55), t = Warped(u, du, dv, float2(-27.0, 330.0), o + 0.13);
                    orange += w[k] * smoothstep(0.44, 0.66, 0.5 * a.r + 0.5 * b.b + 0.16 * saturate(-2.5 * n.y) + 0.05 * (a.g - 0.75));
                    black += w[k] * smoothstep(0.5, 0.66, 0.55 * s.b + 0.45 * t.r + 0.22 * (b.r - 0.46)) * lerp(0.55, 1.0, a.b);
                }
                float bright = dot(c, float3(0.3, 0.6, 0.1)) / 0.42; c = lerp(c, lerp(float3(0.50, 0.36, 0.20), float3(0.52, 0.25, 0.10), orange) * bright, 0.8 * on * orange); return lerp(c, float3(0.075, 0.075, 0.08) * lerp(1.0, bright, 0.5), 0.8 * on * black);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 p = i.positionWS, N = normalize(i.normalWS);
                float2 dx = ddx(p.xz), dy = ddy(p.xz);
                float away = distance(p, _WorldSpaceCameraPos), fine = saturate(1.5 - away / 800.0), n = lerp(0.5, Noise(p * 0.21), saturate(1.5 - away / 5000.0)) * 0.5 + lerp(0.5, Noise(p * 0.9), fine) * 0.3 + lerp(0.5, Noise(p * 3.7), fine) * 0.2;
                float wall = smoothstep(cos(radians(_Steep.x)), cos(radians(_Steep.y)), N.y + 0.12 * (n - 0.5));
                float blur = 1.0 + 7.0 * wall;
                float3 c = _Rock.rgb * 0.8;
                Lay(_Vast, _VastRect, p.xz, dx, dy, blur, c);
                Lay(_Wide, _WideRect, p.xz, dx, dy, blur, c);
                Lay(_Far, _FarRect, p.xz, dx, dy, blur, c);
                Lay(_Mid, _MidRect, p.xz, dx, dy, blur, c);
                Lay(_Near, _NearRect, p.xz, dx, dy, blur, c);
                float isRock = saturate(4.0 / 3.0 * i.open.y + 1.0), green = saturate(8.0 * i.open.y + 7.0) * (1.0 - isRock); [branch] if (_Sink.w <= 0.0 && i.open.y > -0.95 && i.open.y < 0.0 && N.y < 0.58 && Dolomite(p)) { float foot = saturate(20.0 * i.open.y + 19.0) * smoothstep(0.58, 0.42, N.y); isRock = max(isRock, foot); green *= 1.0 - foot; } wall *= 1.0 - green;      // ground of the Dolomites that stands upright is the foot of a wall; without this the way from ground to rock goes over the mark for green
                float4 form = 0.0; [branch] if (_RockFormCount > 0.5 && (isRock > 0.0 || wall > 0.0)) { form = FormRock(p, N, saturate(i.open.y), away, isRock); [branch] if (form.a > 0.0 && form.a < 0.995) form.rgb = Stained(form.rgb, p, normalize(i.normalWS), isRock * (1.0 - saturate(i.open.y))); [branch] if (s_kind == 11 && form.a > 0.0) { float bare = smoothstep(0.75, 0.63, normalize(i.normalWS).y + 0.16 * (n - 0.5)); bare = max(bare, saturate(2.0 - 64.0 * abs(i.open.y + 0.0625))); isRock = max(isRock, saturate(2.0 - 64.0 * abs(i.open.y + 0.0625))); isRock *= bare; wall *= bare; } }      // the Mediterranean hills are rock only where they are cliffs: all else is dry grass and earth
                float layers = lerp(Noise(float3(p.x * 0.05, p.y * 1.1 + 1.5 * n, p.z * 0.05)), Noise(float3(p.x * 0.002, p.y * 0.05 + 0.5 * n, p.z * 0.002)), smoothstep(300.0, 1500.0, away));      // beds in the rock
                float3 rock = _Rock.rgb * (0.55 + 0.5 * n + 0.3 * layers);
                rock = lerp(rock, form.rgb, form.a); c = lerp(c, lerp(rock, c, 0.35 * (1.0 - form.a)), wall); c = lerp(c, form.rgb, form.a * isRock); c *= 1.0 - 0.5 * s_black * (1.0 - isRock);      // last: sand on the foot of a black wall is dark too
                c *= 1.0 + 0.22 * (Noise(p * 6.1) - 0.5) * saturate(1.0 - away / 60.0);

                float cleft = 1.0; [branch] if (form.a > 0.0 && form.a < 0.995 && _RockReliefOn.z > 0.0 && away > kPlain.x) { float on = smoothstep(kPlain.x, kPlain.y, away) * isRock * (1.0 - 0.7 * saturate(i.open.y)); float4 r = ReliefAt(p, N, away); float3 was = N; N = normalize(N - 1.2 * on * (r.xyz - N * dot(r.xyz, N))); cleft = lerp(1.0, saturate(1.25 * r.w), on); c *= lerp(1.0, lerp(0.35, 1.2, r.w) * clamp(1.0 + 0.9 * (N.y - was.y), 0.55, 1.35), on); }      // what looks up is lighter, what looks down darker, also without sun
                float close = form.a > 0.0 && form.a < 0.995 ? isRock * (1.0 - 0.7 * saturate(i.open.y)) * (1.0 - smoothstep(kPlain.x, kPlain.y, away)) : 0.0, near = 0.0, out0 = 0.0, wide0 = max(length(ddx(p)), length(ddy(p)));
                // the layers come and go along a wall
                float2 ledge = 0.0; float block = 0.0; [branch] if (close > 0.0) { near = close * _RockSlabs * lerp(0.2, 1.0, smoothstep(0.35, 0.65, Noise(p * float3(0.024, 0.05, 0.024)))); out0 = Slabs(p, wide0); ledge = Ledge(p, wide0); block = _RockBlocks * Blocks(p, wide0, away); }
                {
                    float3 leant = Lean(p, N, 0.8 * near * out0 + close * block, 1.0); N = close > 0.0 ? leant : N; float deep0 = saturate(1.1 * (ledge.x - out0 - 0.3)); deep0 = 1.0 - (1.0 - deep0) * (1.0 - 0.8 * ledge.y); c *= 1.0 + near * (0.07 * ledge.x - 0.45 * deep0); cleft *= (1.0 - 0.6 * near * deep0) * lerp(1.0, clamp(1.0 + 0.35 * block, 0.45, 1.0), close);      // only cracks and what is right under a ledge are dark, not a whole layer
                }
                [branch] if (form.a > 0.0 && form.a < 0.995) c *= lerp(1.0, Beds(p, normalize(i.normalWS), away), isRock);
                [branch] if (s_kind == 2 && form.a > 0.0 && isRock > 0.0)
                {
                    float dark, o = MesaOut(s_in, wide0, away, _Sink.w > 0.0, dark), on = isRock * (1.0 - 0.7 * saturate(i.open.y)) * smoothstep(0.75, 0.5, normalize(i.normalWS).y); float3 leant = Lean(p, N, o, 1.0); N = normalize(lerp(N, leant, on)); cleft *= lerp(1.0, clamp(1.0 + 0.09 * o, 0.45, 1.0) * (1.0 - dark), on); c *= lerp(1.0, clamp(1.0 + 0.025 * o, 0.7, 1.08) * (1.0 - 0.45 * dark), on);
                }
                [branch] if ((s_kind == 11 || s_kind == 0) && form.a > 0.0 && isRock > 0.0)
                {
                    float dark, o = MediOut(s_in, wide0, away, _Sink.w > 0.0, s_kind == 0, dark), on = isRock * (1.0 - 0.6 * saturate(i.open.y)) * smoothstep(0.93, 0.74, normalize(i.normalWS).y); float3 leant = Lean(p, N, o, 1.0); N = normalize(lerp(N, leant, on)); cleft *= lerp(1.0, clamp(1.0 + 0.2 * o, 0.35, 1.0) * (1.0 - 0.8 * dark), on); c *= lerp(1.0, clamp(0.9 + 0.09 * o, 0.6, 1.05) * (1.0 - 0.6 * dark), on);
                }
                // the scree of the Dolomites: the less green their ground is, the more of it shows
                float scree = _RockReliefOn.w > 0.0 && isRock < 1.0 && away > kPlain.x && away < 1500.0 ? smoothstep(kPlain.x, kPlain.y, away) * smoothstep(0.5, 0.72, N.y) * saturate(2.5 - away / 600.0) * (1.0 - isRock) * saturate(8.0 * i.open.y + 8.0) * smoothstep(0.42, 0.14, (c.g - 0.5 * (c.r + c.b)) / max(c.g, 0.01)) : 0.0;
                [branch] if (scree > 0.0)
                {
                    float2 u = p.xz * _RockReliefOn.w, du = dx * _RockReliefOn.w, dv = dy * _RockReliefOn.w; float4 r = SAMPLE_TEXTURE2D_GRAD(_RockReliefScree, sampler_RockReliefNear, u, du, dv), q = SAMPLE_TEXTURE2D_GRAD(_RockReliefScree, sampler_RockReliefNear, u.yx * 0.23 + 0.37, du.yx * 0.23, dv.yx * 0.23);      // again, larger, so the repeat is not seen
                    float3 lean = float3(clamp(r.x, -1.8, 1.8) + 0.5 * clamp(q.y, -1.8, 1.8), 0.0, clamp(r.y, -1.8, 1.8) + 0.5 * clamp(q.x, -1.8, 1.8)); N = normalize(N - 0.6 * scree * (lean - N * dot(lean, N))); cleft = lerp(cleft, saturate(1.25 * r.w) * lerp(1.0, saturate(1.25 * q.w), 0.5), scree); c *= lerp(1.0, lerp(0.35, 1.25, r.w) * lerp(0.7, 1.12, q.w) * (0.85 + 0.7 * saturate(r.z)), scree);
                }

                float4 woods = Woods(p, away, dx, dy); c = lerp(c, woods.rgb, woods.a);
                half3 albedo = c;
                SkyWet rain = SkyWetness(p, N);
                if (_Sink.w <= 0.0) rain.snow = 0.0;
                rain.snow *= 1.0 - 0.5 * woods.a;       // it lies under them and on top of them, and between it they stay dark
                SkyWetPuddles(rain, p, N);
                SkyWetAlbedo(rain, 0.8, albedo);
                float4 shadowCoord = TransformWorldToShadowCoord(p);
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light sun = GetMainLight(shadowCoord);
                #else
                Light sun = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
                #endif
                float open = lerp(i.open.x, 1.0, 0.6 * close) * lerp(0.45, 1.0, cleft);      // near rock has its cracks for each pixel: what the corners know of them is only a stain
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
            #pragma vertex VertShadow
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 VertShadow(Attributes v) : SV_POSITION
            {
                float4 cs = TransformWorldToHClip(ApplyShadowBias(Place(v), TransformObjectToWorldNormal(v.normalOS), _LightDirection));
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
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 Frag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
