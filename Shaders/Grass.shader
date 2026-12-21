// Procedural grass blades (URP). Drawn with Graphics.RenderPrimitivesIndexedIndirect
// by GrassSystem: there is no blade mesh. Each instance is one blade whose
// 32-byte record (root, up, facing/tilt/bend, height/width/side curve, seed,
// colours; GrassCommon.hlsl) the vertex shader turns into
// a tapered strip of 1/3/5 segments (by LOD) along a cubic Bezier whose control points the wind
// moves (GrassBlade.hlsl), with a rounded normal and a glancing-angle widen (Ghost of Tsushima).
//
//   _Blades        the pool GrassScatter.compute filled
//   _VisibleBlades indices into it that survived this frame's CSCull, one
//                  region per LOD; _LodOffset selects the region
//   _Segments      strip segments for this draw (index buffer must match)
//
// Lighting follows Plant.shader (hand-lit: main light, SH ambient, wrap) plus
// main-light shadow reception, a root-to-tip AO gradient, tip translucency
// and a small specular sheen -- the four things that make blades read as
// grass rather than green triangles.
//
// Anti-aliasing (2026-12-17, the per-pixel sparkle on camera motion; AntiAliasing.hlsl):
//   pixel floor   a blade is never narrower than _PixelFloor.y pixels: it widens, and GrassScatter.compute's
//                 CSCull keeps 1 / widen of the blades, so the covered area stays the same (fewer, wider blades)
//   far flatten   with the distance fade the colour goes to the blade's mean (no root/tip or per-blade tint
//                 contrast) and the sheen and tip translucency fade out (_FarFlatten)
//   specular AA   the sheen's exponent widens with the normal's change across the pixel
//   motion        a MotionVectors pass rebuilds the blade at last frame's time (wind), so TAA does not ghost
Shader "MarchingCubes/Grass"
{
    Properties
    {
        _Wrap ("Wrap lighting", Range(0, 1)) = 0.45
        _AmbientFloor ("Ambient floor", Range(0, 1)) = 0.12
        _Translucency ("Tip translucency", Range(0, 2)) = 0.6
        _Specular ("Specular sheen", Range(0, 1)) = 0.18
        _RootDarken ("Root darkening", Range(0, 1)) = 0.55
        _FarWiden ("Widen faded blades", Range(0, 4)) = 1.6
        _FarFlatten ("Flatten colour and shine with the distance fade", Range(0, 1)) = 0.8
    }

    SubShader
    {
        // AlwaysRenderMotionVectors: the blades move in the wind while the draw itself never moves
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" "AlwaysRenderMotionVectors" = "true" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Compute/GrassCommon.hlsl"
        #include "Compute/GrassBlade.hlsl"
        #include "Compute/WindCommon.hlsl"
        #include "SrgbColor.hlsl"
        #include "AntiAliasing.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half _Wrap;
        half _AmbientFloor;
        half _Translucency;
        half _Specular;
        half _RootDarken;
        half _FarWiden;
        half _FarFlatten;
        CBUFFER_END

        // Per-draw / per-frame, from GrassSystem's property blocks.
        StructuredBuffer<Blade> _Blades;
        StructuredBuffer<uint> _VisibleBlades;
        uint _LodOffset;
        uint _Segments;
        float4 _BladeSize;    // y mean width (decodes the record's width byte); x height, z/w variations are baked into the record
        float _GrassLean;     // static lean (blade heights at full tilt)
        float4 _FadeParams;   // x fade start, y fade end
        float4 _PlanetCenter; // w = 1 on a globe
        float4 _PixelFloor;   // x 2 tan(fov/2) / pixel height, y min blade pixels, z max widen, w blade width (0 = off)

        struct BladeVertex
        {
            float3 posWS;
            float3 normalWS;
            half3 albedo;
            half t;        // 0 root .. 1 tip
            half ao;
            half3 meanAlbedo;  // the blade's colour without root/tip and tint contrast (far flatten)
            half far;          // the distance fade, 0 near .. 1 gone
        };

        // windTime: _Time.y for this frame, _LastTimeParameters.x for the motion-vector pass' previous position;
        // prevWind picks WindSamplePrev for that pass.
        BladeVertex BuildBladeAt(uint vid, uint iid, float windTime, bool prevWind)
        {
            Blade b = _Blades[_VisibleBlades[_LodOffset + iid]];

            uint segs = max(_Segments, 1u);
            bool tip = vid >= segs * 2u;
            uint row = tip ? segs : (vid >> 1);
            float side = tip ? 0.0 : ((vid & 1u) ? 1.0 : -1.0);
            float t = (float)row / (float)segs;

            float ao = GrassBladeAO(b);

            float3 up = GrassUnpackOct(b.upOct);
            float3 refAxis = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
            float3 ta = normalize(cross(up, refAxis));
            float3 tb = cross(up, ta);
            float ang = GrassBladeFacing(b);
            float3 sideDir = cos(ang) * ta + sin(ang) * tb;   // across the blade
            float3 facingDir = cross(sideDir, up);             // blade face normal at rest, the way it leans

            // Record (Task 2): facing, height, width, tilt, bend and side curve come from the scatter (clumps + map).
            GrassBladeParams bp;
            bp.root = b.pos;
            bp.up = up;
            bp.facingDir = facingDir;
            bp.sideDir = sideDir;
            bp.height = GrassBladeHeight(b);
            bp.tilt = asin(saturate(_GrassLean * GrassBladeTilt(b)));   // static lean: sin(tilt) = lean x tilt01 blade heights
            bp.bend = GrassBladeBend(b);
            bp.sideCurve = GrassBladeSideCurve(b);
            float width = GrassBladeWidth(b, _BladeSize.y);

            // --- wind (WindCommon.hlsl, the WindField): m/s -> tip push in blade heights = wind / globalSpeed made
            // horizontal to the blade's up and HZD soft-clamped (x (a + 1) / (x + a), a = 1.5). The MotionVectors pass'
            // previous position reads last frame's textures (the Prev variants).
            precise float4 ws = prevWind ? WindSamplePrev(b.pos) : WindSample(b.pos);
            precise float3 wind = WindGrassLean(ws.xyz, up);
            float windMag = length(wind);

            // --- interaction (trample, impulses): the WindField's spring displacement, blade heights, added unclamped
            // (GrassControlPoints puts it on p3 fully and p2 half, like the wind).
            precise float3 disp = prevWind ? WindInteractSamplePrev(b.pos) : WindInteractSample(b.pos);
            wind += disp - up * dot(disp, up);

            float hash01 = GrassHash01(GrassBladeHash(b) ^ 0x2C1B3C6Du);
            float bob = GrassBob(windTime, hash01, t, windMag);

            // precise on the values the position reads as well as posWS: some (B, faceN) also feed the normal, which
            // only some passes output. FXC already marks them through posWS today; this keeps it explicit.
            precise float3 p0, p1, p2, p3;
            GrassControlPoints(bp, wind, bob, p0, p1, p2, p3);
            precise float3 curvePos, tangent;
            GrassBezier(p0, p1, p2, p3, t, curvePos, tangent);
            precise float3 T, B, faceN;
            GrassBladeFrame(tangent, sideDir, up, T, B, faceN);

            // precise (depth priming): every pass must rebuild the blade bit for bit, or the Forward pass' ZTest Equal
            // against the DepthNormals prepass speckles. Without it FXC reassociates the curve maths (which feeds
            // the frame -> the widen -> the position) differently per pass (Tools~/ShaderParity).
            precise float3 posWS = curvePos;
            precise float3 V = normalize(_WorldSpaceCameraPos - posWS);

            // Faded (distant) blades widen so the ground keeps its coverage while the count drops.
            float camDist = distance(_WorldSpaceCameraPos, b.pos);
            float fade = smoothstep(_FadeParams.x, _FadeParams.y, camDist);
            // pixel floor: CSCull kept 1 / this of the blades at this distance (same width and pixel angle)
            float pixelWiden = MC_PixelWidenFactor(_PixelFloor.w, camDist, _PixelFloor.x, _PixelFloor.y, _PixelFloor.z);
            float taper = 1.0 - t * (0.4 + 0.6 * t);   // slender: 0.86 at a quarter, 0.65 halfway, 0 at the tip
            // side multiplies last: as (side x 0.5) FXC folds the constant into side's select in passes that use side for
            // nothing else (DepthOnly), and the parity check reads that as a different position.
            precise float halfW = side * (0.5 * width * taper * (1.0 + _FarWiden * fade) * pixelWiden);
            // Glancing fix: edge-on blades get the extra width across the blade as the camera sees it (view space),
            // so a blade seen side-on keeps a sliver instead of collapsing to a line.
            precise float glance = GrassGlancingWiden(V, faceN);
            posWS += B * halfW + GrassGlancingDir(V, T, B) * (halfW * (glance - 1.0));

            // Colours were biome-blended when the blade was scattered. The
            // record holds them in sRGB, as authored (Biome.grassColorBase/Tip
            // reach the compute through SetVectorArray, which never converts):
            // decoded here, once. Not on the C# side: 5/6/5-bit LINEAR colour
            // would crush dark greens (sRGB 0.06 -> linear 0.005 -> 0 of 31).
            half3 base = (half3)MC_SrgbToLinear(GrassUnpack565(b.colors & 0xFFFFu));
            half3 tipC = (half3)MC_SrgbToLinear(GrassUnpack565(b.colors >> 16));
            half tint = (half)lerp(0.8, 1.2, GrassHash01(GrassBladeHash(b) ^ 0x51ED270Bu));

            BladeVertex o;
            o.posWS = posWS;
            o.normalWS = GrassRoundedNormal(faceN, B, side);
            o.albedo = lerp(base, tipC, (half)t) * tint;
            o.t = (half)t;
            o.ao = (half)ao;
            o.meanAlbedo = lerp(base, tipC, 0.6h);
            o.far = (half)fade;
            return o;
        }

        BladeVertex BuildBlade(uint vid, uint iid) { return BuildBladeAt(vid, iid, _Time.y, false); }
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
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                half4 color : COLOR;      // rgb albedo, a = t
                half3 misc : TEXCOORD2;   // x ao, y fog, z far flatten (0..1)
            };

            Varyings Vert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                o.positionWS = b.posWS;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.normalWS = b.normalWS;
                half farFlat = b.far * _FarFlatten;
                o.color = half4(lerp(b.albedo, b.meanAlbedo, farFlat), b.t);
                o.misc = half3(b.ao, ComputeFogFactor(o.positionCS.z), farFlat);
                return o;
            }

            half4 Frag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                float specVar = MC_NormalVariance(i.normalWS);   // before any branch: derivatives
                half3 n = normalize(i.normalWS);
                if (!isFront) n = -n;
                half farFlat = i.misc.z;
                half t = i.color.a;
                half tShade = lerp(t, 0.6h, farFlat);   // far: the root-to-tip shading flattens to its mean
                half3 albedo = i.color.rgb;

                float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light L = GetMainLight(shadowCoord);
            #else
                // URP returns 1.0 beyond the shadow distance only after the soft filter (BEYOND_SHADOW_FAR,
                // same coord): test first, identical output (as SandTerrain.shader)
                Light L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    L.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);   // = GetMainLight(shadowCoord)
            #endif
                half3 V = (half3)normalize(_WorldSpaceCameraPos - i.positionWS);

                half ndl = dot(n, (half3)L.direction);
                half diffuse = saturate((ndl + _Wrap) / (1.0h + _Wrap));
                diffuse = max(diffuse, _AmbientFloor);
                half3 sun = L.color * (L.shadowAttenuation * diffuse);

                // Thin blades glow when the sun is behind them.
                half shine = 1.0h - farFlat;   // sub-pixel blades far away: no glints
                half trans = pow(saturate(dot(-V, (half3)L.direction)), 4.0h) * _Translucency * tShade * L.shadowAttenuation * shine;
                sun += L.color * trans;

                half3 h = normalize((half3)L.direction + V);
                float peak;
                float specExp = MC_SpecAAExponent(32.0, specVar, peak);
                half spec = (half)(pow(saturate((float)dot(n, h)), specExp) * peak) * _Specular * tShade * L.shadowAttenuation * shine;

                // Baked terrain AO plus a root-to-tip gradient: the base of a
                // clump is buried in its neighbours.
                half occ = lerp(1.0h - _RootDarken, 1.0h, tShade) * lerp(0.6h, 1.0h, i.misc.x);
                half3 ambient = SampleSH(n) * occ;

                half3 rgb = albedo * (sun * lerp(0.75h, 1.0h, occ) + ambient) + L.color * spec;
                rgb = MixFog(rgb, i.misc.y);
                return half4(rgb, 1.0h);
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

            float3 _LightDirection;
            float3 _LightPosition;

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings ShadowVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - b.posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(b.posWS, b.normalWS, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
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
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        // SSAO runs from depth + normals: URP fills _CameraDepthTexture from this pass (DepthNormalsOut.hlsl).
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
            #include "DepthNormalsOut.hlsl"

            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; };

            Varyings DepthNormalsVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.normalWS = b.normalWS;
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }

        // TAA motion: the blade this frame and at last frame's wind time, both through the non-jittered matrices.
        // GrassSystem draws with motionVectorMode Object and the SubShader's AlwaysRenderMotionVectors tag, so URP
        // runs this pass every frame (the draw's own matrix never moves). Last frame's camera-dependent widening and
        // trample are approximated by this frame's (sub-centimetre).
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex MotionVert
            #pragma fragment MotionFrag

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 curCS : TEXCOORD0;
                float4 prevCS : TEXCOORD1;
            };

            Varyings MotionVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBladeAt(vid, iid, _Time.y, false);
                BladeVertex p = BuildBladeAt(vid, iid, _LastTimeParameters.x, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.curCS = mul(_NonJitteredViewProjMatrix, float4(b.posWS, 1.0));
                o.prevCS = mul(_PrevViewProjMatrix, float4(p.posWS, 1.0));
                return o;
            }

            float4 MotionFrag(Varyings i) : SV_Target { return float4(MC_MotionVector(i.curCS, i.prevCS), 0.0, 0.0); }
            ENDHLSL
        }

        // Unlit albedo, for TerrainGrassColourSpaceTests only. The LightMode
        // tag is one no URP renderer draws, so it never runs in a frame; the
        // test selects it by name and reads back BuildBlade's linear albedo.
        Pass
        {
            Name "AlbedoDebug"
            Tags { "LightMode" = "MarchingCubesAlbedoDebug" }
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex AlbedoVert
            #pragma fragment AlbedoFrag

            struct Varyings { float4 positionCS : SV_POSITION; float3 albedo : TEXCOORD0; };

            Varyings AlbedoVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.albedo = b.albedo;
                return o;
            }

            float4 AlbedoFrag(Varyings i) : SV_Target { return float4(i.albedo, 1.0); }
            ENDHLSL
        }
    }
}
