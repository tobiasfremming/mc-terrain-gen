// Creature fur: the undercoat as shells (URP). Drawn by CreatureFur.cs with ONE Graphics.RenderMeshPrimitives
// call per species: the furry triangles of the body (FurData's shell mesh, the body's own vertex streams, so they
// skin exactly like the body: Creature/CreatureSkin.hlsl) instanced count x shells times. Instance i is shell
// i / count of individual i % count, pushed out along the skinned normal to its height (outer shells sag with
// gravity), and cut by a hair mask: hairs are points of a jittered 3D cell grid in the REST position (they stay on
// the body as it bends, straight through the shells), round, tapering, each with its own length. The first
// shell is closed (the coat's floor hides the skin). Distance LOD: the shells thin to 3 by _FurShellFade.x and
// vanish by twice it (sizeScale x). No shadow pass: the body casts. DepthOnly and DepthNormals passes (depth
// priming: the Forward pass draws with ZTest Equal against the DepthNormals prepass) place the shell and cut the
// hair mask with the very same code (FurShellPlace, FurShellClip), so the prepass holds exactly the pixels Forward
// keeps; Tools~/ShaderParity checks it.
// Anti-aliasing (AntiAliasing.hlsl): once the hair cells are smaller than a pixel the hair mask turns into a closed
// coat at the hairs' mean length (no per-pixel hair noise on far animals), and the Kajiya-Kay lobes widen with the
// hair direction's variance.
Shader "MarchingCubes/CreatureFurShell"
{
    Properties
    {
        _HairTaper ("Hair taper to the tip", Range(0, 1)) = 0.75
        _ShellBias ("First shell offset (fraction of a shell)", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Cull Back

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "../../Shaders/Creature/CreatureSkin.hlsl"
        #include "../../Shaders/Creature/CreaturePattern.hlsl"
        #include "FurCommon.hlsl"
        #include "../../Shaders/AntiAliasing.hlsl"

        CBUFFER_START(UnityPerMaterial)
        float _HairTaper;
        float _ShellBias;
        CBUFFER_END

        uint _FurCreatureCount;
        uint _FurShells;
        float4 _FurShellFade;     // x = distance (x sizeScale) where the shells have thinned to 3

        struct FurShellIn
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv0 : TEXCOORD0;
            float2 uv1 : TEXCOORD1;
            float4 uv2 : TEXCOORD2;
            float4 uv3 : TEXCOORD3;    // shell height m (scale 1), hair radius m, hairs per metre, droop
            float4 uv4 : TEXCOORD4;    // root rgb (linear), bodyTint
            float4 uv5 : TEXCOORD5;    // tip rgb (linear), 0
        };

        // NaN clip position: the vertex (and its triangles) are dropped
        float4 FurShellCullPosition()
        {
            return float4(asfloat(0x7FC00000u), asfloat(0x7FC00000u), asfloat(0x7FC00000u), asfloat(0x7FC00000u));
        }

        // The shell vertex, every pass: skinned like the body, pushed out to shell iid / count's height. False when the
        // distance LOD drops this shell. pos and active (which shells draw) are precise: bit-identical across the passes.
        bool FurShellPlace(FurShellIn v, uint iid, out CreatureSkinned s, out float3 pos, out float3 dir, out float h,
                           out uint shell)
        {
            uint count = max(_FurCreatureCount, 1u);
            uint creature = iid % count;
            shell = iid / count;
            CreatureVertexIn cv;
            cv.positionOS = v.positionOS; cv.normalOS = v.normalOS; cv.uv0 = v.uv0; cv.uv1 = v.uv1; cv.uv2 = v.uv2;
            s = CreatureSkin(cv, creature);
            float scale = max(s.inst.sizeScale, 1e-3);

            // distance LOD: N shells near, 3 at the fade distance, none past twice it
            float far = max(_FurShellFade.x * scale, 1e-3);
            float d = distance(_WorldSpaceCameraPos, s.posWS);
            float n = (float)max(_FurShells, 1u);
            precise float active = d > 2.0 * far ? 0.0 : floor(lerp(n, min(3.0, n), saturate(d / far)) + 0.5);
            pos = 0.0; dir = 0.0; h = 0.0;
            if ((float)shell >= active) return false;
            h = ((float)shell + _ShellBias) / active;     // 0 at the skin .. 1 at the outer shell
            float len = v.uv3.x * scale;
            // pushed out along the normal; outer shells sag with gravity (but never back into the skin)
            dir = s.normalWS + float3(0.0, -1.0, 0.0) * (v.uv3.w * h * 0.6);
            float rise = dot(dir, s.normalWS);
            if (rise < 0.5) dir += s.normalWS * (0.5 - rise);
            precise float3 p = s.posWS + dir * (len * h);
            pos = p;
            return true;
        }

        // The hair mask, every pass: discards the pixels between the hairs (above the closed first shell) and the coat's
        // thin edge. Derivatives first, before any discard. Returns nothing: Forward keeps what it keeps.
        //   restPos  the rest position (hair cells live there)   hair  shell height m, hair radius m, hairs/m, h (0..1)
        //   floorShell  1 on the first shell                      seed  the individual's seed (Varyings inst.x)
        void FurShellClip(float3 restPos, float4 hair, float floorShell, float seed)
        {
            float h = hair.w;
            float lenRest = hair.x;
            float hairR = hair.y, perM = max(hair.z, 1.0);
            // hair cells per pixel (derivatives at the top level)
            float3 q = restPos * perM;
            float solid = smoothstep(0.35, 1.0, MC_Footprint(q));
            // thin coat at the region's edges: the shell is within a fraction of a hair of the skin
            if (lenRest * h < 0.3 * hairR) discard;
            // the coat's floor (the first shell) is closed; above it, hairs
            uint seedU = asuint(seed);
            if (floorShell < 0.5)
            {
                float3 cellBase = floor(q - 0.5);
                float best = 1e9, len01 = 1.0;
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float3 cell = cellBase + float3(k & 1, (k >> 1) & 1, (k >> 2) & 1);
                    int3 ci = (int3)cell;
                    uint hx = FurHash(asuint(ci.x) * 0x8DA6B343u ^ asuint(ci.y) * 0xD8163841u ^ asuint(ci.z) * 0xCB1AB31Fu ^ seedU);
                    float3 jit = float3(hx & 0x3FFu, (hx >> 10) & 0x3FFu, (hx >> 20) & 0x3FFu) * (1.0 / 1023.0);
                    float3 fp = cell + 0.25 + 0.5 * jit;
                    float3 dq = q - fp;
                    float d2 = dot(dq, dq);
                    if (d2 < best) { best = d2; len01 = 0.55 + 0.45 * FurHash01(hx); }
                }
                float r = hairR * perM * (1.0 - _HairTaper * h);
                // sub-pixel hairs: the mask closes into a coat at the hairs' mean length (0.55 + 0.45 / 2)
                r = lerp(r, 0.9, solid);
                if (h > lerp(len01, 0.775, solid) || best > r * r) discard;
            }
        }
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
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "FurLighting.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 restPos : TEXCOORD2;
                float4 uv : TEXCOORD3;                     // uv0, uv1
                float4 hair : TEXCOORD4;                   // shell height m, hair radius m, hairs per metre, h (0..1)
                float4 rootC : TEXCOORD5;                  // rgb, bodyTint
                float4 tipC : TEXCOORD6;                   // rgb, rest radius
                nointerpolation float4 inst : TEXCOORD7;   // seed, hueShift, valueShift, fog
                float3 hairDir : TEXCOORD8;
                nointerpolation float floorShell : TEXCOORD9; // 1 on the first shell (closed: the coat's floor)
            };

            Varyings Vert(FurShellIn v, uint iid : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                CreatureSkinned s; float3 pos, dir; float h; uint shell;
                if (!FurShellPlace(v, iid, s, pos, dir, h, shell)) { o.positionCS = FurShellCullPosition(); return o; }
                precise float4 pcs = TransformWorldToHClip(pos);
                o.positionCS = pcs;
                o.positionWS = pos;
                o.normalWS = s.normalWS;
                o.hairDir = normalize(dir);
                o.floorShell = shell == 0u ? 1.0 : 0.0;
                o.restPos = v.positionOS.xyz;
                o.uv = float4(v.uv0, v.uv1);
                o.hair = float4(v.uv3.x, v.uv3.y, v.uv3.z, h);
                o.rootC = v.uv4;
                o.tipC = float4(v.uv5.xyz, s.radius);
                o.inst = float4(s.inst.seed, s.inst.hueShift, s.inst.valueShift, ComputeFogFactor(o.positionCS.z));
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float h = i.hair.w;
                // derivatives first, before any discard: the hair direction's variance (the mask takes its own)
                float3 hairT = normalize(i.hairDir);
                float specVar = MC_NormalVariance(hairT);
                FurShellClip(i.restPos, i.hair, i.floorShell, i.inst.x);

                float2 uv0 = i.uv.xy, uv1 = i.uv.zw;
                CreatureInstance inst = (CreatureInstance)0;
                inst.seed = i.inst.x; inst.hueShift = i.inst.y; inst.valueShift = i.inst.z;
                FurRegionRow g;
                g.root = i.rootC; g.tip = float4(i.tipC.xyz, 0.0); g.dyn = 0.0;
                float3 rootC, tipC;
                FurColours(g, uv0, uv1, i.tipC.w, inst, 1.0, rootC, tipC);
                half3 albedo = (half3)lerp(rootC, tipC, smoothstep(0.1, 1.0, h));
                float3 N = normalize(i.normalWS);
                half3 rgb = FurShade(i.positionWS, hairT, N, albedo, (half)h, GetNormalizedScreenSpaceUV(i.positionCS), specVar);
                rgb = MixFog(rgb, (half)i.inst.w);
                return half4(rgb, 1.0h);
            }
            ENDHLSL
        }

        // Depth priming (PC_Renderer): URP draws every opaque object into this prepass first (SSAO's depth + normals),
        // then runs Forward with ZTest Equal. The same shell placement and the same hair mask as Forward.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../../Shaders/DepthNormalsOut.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 restPos : TEXCOORD1;
                float4 hair : TEXCOORD2;                       // shell height m, hair radius m, hairs per metre, h
                nointerpolation float seed : TEXCOORD3;
                nointerpolation float floorShell : TEXCOORD4;
            };

            Varyings DepthNormalsVert(FurShellIn v, uint iid : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                CreatureSkinned s; float3 pos, dir; float h; uint shell;
                if (!FurShellPlace(v, iid, s, pos, dir, h, shell)) { o.positionCS = FurShellCullPosition(); return o; }
                precise float4 pcs = TransformWorldToHClip(pos);
                o.positionCS = pcs;
                o.normalWS = s.normalWS;
                o.restPos = v.positionOS.xyz;
                o.hair = float4(v.uv3.x, v.uv3.y, v.uv3.z, h);
                o.seed = s.inst.seed;
                o.floorShell = shell == 0u ? 1.0 : 0.0;
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target
            {
                FurShellClip(i.restPos, i.hair, i.floorShell, i.seed);
                return MC_DepthNormalsOut(i.normalWS);
            }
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

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 restPos : TEXCOORD0;
                float4 hair : TEXCOORD1;
                nointerpolation float seed : TEXCOORD2;
                nointerpolation float floorShell : TEXCOORD3;
            };

            Varyings DepthVert(FurShellIn v, uint iid : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                CreatureSkinned s; float3 pos, dir; float h; uint shell;
                if (!FurShellPlace(v, iid, s, pos, dir, h, shell)) { o.positionCS = FurShellCullPosition(); return o; }
                precise float4 pcs = TransformWorldToHClip(pos);
                o.positionCS = pcs;
                o.restPos = v.positionOS.xyz;
                o.hair = float4(v.uv3.x, v.uv3.y, v.uv3.z, h);
                o.seed = s.inst.seed;
                o.floorShell = shell == 0u ? 1.0 : 0.0;
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target
            {
                FurShellClip(i.restPos, i.hair, i.floorShell, i.seed);
                return 0;
            }
            ENDHLSL
        }
    }
}
