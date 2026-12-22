// Gust particles (grass-ghost Task 5): leaves / grass bits and faint ribbons that the gusts carry, so the wind is
// visible as it travels across the field (Ghost of Tsushima). Drawn by Scripts/Wind/WindGustParticles.cs with
// Graphics.RenderPrimitivesIndirect from the pool Shaders/Compute/WindParticles.compute simulates; no mesh: each
// leaf is a 6-vertex quad and each ribbon a strip of 23 quads built here.
//
//   _Kind 0  leaves (opaque cutout, AlphaTest queue): small two-sided quads, a pointed leaf or a slender grass bit,
//            tumbling about a seeded axis (rotation from seed and time) and lying flat once they come to rest; tinted
//            from the grass base/tip and the dry palette, lit with wrap + SH + a little translucency; cast and
//            receive shadows; DepthOnly / DepthNormals / MotionVectors passes so SSAO and TAA see them
//   _Kind 1  ribbons (transparent queue, a runtime copy of the material): camera-facing strips along the path flown
//            (_Trail: head at the particle, tail behind), alpha _StreakAlpha, premultiplied "additive-ish"
//            blend (One OneMinusSrcAlpha, alpha halved); URP draws no depth/motion/shadow passes for them
// The two kinds read their own region of _Alive (leaves from the front, ribbons from the back). The ShadowCaster,
// DepthOnly, DepthNormals and MotionVectors passes serve the leaves only: URP runs the depth and motion prepasses for
// opaque queues and the ribbon draw has shadows off, so they never see a ribbon (and clip exactly as Forward does).
Shader "MarchingCubes/WindParticle"
{
    Properties
    {
        _GrassBase ("Grass base (fresh bits)", Color) = (0.13, 0.30, 0.06, 1)
        _GrassTip ("Grass tip", Color) = (0.58, 0.74, 0.27, 1)
        _Dry ("Dry straw", Color) = (0.66, 0.58, 0.34, 1)
        _Brown ("Dead leaf", Color) = (0.36, 0.24, 0.12, 1)
        _Wrap ("Wrap lighting", Range(0, 1)) = 0.5
        _Translucency ("Translucency", Range(0, 2)) = 0.5
        _StreakAlpha ("Ribbon alpha", Range(0, 1)) = 0.3
        _StreakTint ("Ribbon tint", Color) = (0.85, 0.88, 0.80, 1)
        [HideInInspector] _Kind ("Kind (0 leaves, 1 ribbons)", Float) = 0
        [HideInInspector] _SrcBlend ("", Float) = 1
        [HideInInspector] _DstBlend ("", Float) = 0
        [HideInInspector] _ZWrite ("", Float) = 1
    }

    SubShader
    {
        // AlwaysRenderMotionVectors: the particles move while the draw itself never does
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" "AlwaysRenderMotionVectors" = "true" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Compute/WindParticleCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half4 _GrassBase;
        half4 _GrassTip;
        half4 _Dry;
        half4 _Brown;
        half4 _StreakTint;
        half _Wrap;
        half _Translucency;
        half _StreakAlpha;
        float _Kind;
        float _SrcBlend;
        float _DstBlend;
        float _ZWrite;
        CBUFFER_END

        StructuredBuffer<WindParticle> _Particles;
        StructuredBuffer<uint> _Alive;
        StructuredBuffer<float4> _Trail;   // ribbons: position, speed
        float4 _TrailNow;                  // x the ring's newest point, y how far on to the next step (0..1)

        float4 TrailPoint(uint slot, int k)
        {
            const int n = (int)WIND_TRAIL_POINTS;
            return _Trail[slot * WIND_TRAIL_POINTS + (uint)(((int)_TrailNow.x - clamp(k, 0, n - 1) + n) % n)];
        }

        struct ParticleVertex
        {
            float3 posWS;
            float3 normalWS;
            float2 uv;      // -1..1 across the quad; y runs base -> tip (leaves), tail -> head (ribbons)
            half3 albedo;
            half alpha;     // ribbons
            half shape;     // 0 pointed leaf, 1 grass bit, 2 ribbon (no cutout)
        };

        float3 WindRotate(float3 v, float3 axis, float a)
        {
            float s, c;
            sincos(a, s, c);
            return v * c + cross(axis, v) * s + axis * (dot(axis, v) * (1.0 - c));
        }

        // The quad corner of vertex vid (two triangles 0 1 2, 2 1 3).
        float2 ParticleCorner(uint vid)
        {
            uint c = vid < 3u ? vid : (vid == 3u ? 2u : (vid == 4u ? 1u : 3u));
            return float2((c & 1u) ? 1.0 : -1.0, (c & 2u) ? 1.0 : -1.0);
        }

        // time = _Time.y for this frame; MotionVectors also builds the previous frame's (prev: position stepped back
        // along the velocity, tumble at last frame's time).
        ParticleVertex BuildParticleAt(uint vid, uint iid, float time, bool prev)
        {
            uint index = _Kind < 0.5 ? _Alive[iid] : _Alive[WIND_PARTICLE_COUNT - 1u - iid];
            WindParticle p = _Particles[index];
            uint seed = WindParticleSeed(p);
            uint kind = WindParticleKind(p);
            float2 corner = ParticleCorner(vid % 6u);
            precise float3 pos = p.pos - (prev ? p.vel * (_Time.y - time) : float3(0.0, 0.0, 0.0));
            float speed = length(p.vel);

            ParticleVertex o;
            o.uv = corner;
            o.alpha = 1.0h;
            o.shape = 0.0h;
            if (kind == WIND_PARTICLE_LEAF)
            {
                bool bit = WindRand01(seed, 20u) < 0.45;   // 45 % grass bits, 55 % leaves
                float r0 = WindRand01(seed, 21u), r1 = WindRand01(seed, 22u);
                float len = bit ? lerp(0.08, 0.18, r0) : lerp(0.06, 0.13, r0);
                float wid = bit ? lerp(0.008, 0.015, r1) : len * lerp(0.45, 0.6, r1);
                float age = WindParticleLifetime(seed, WIND_PARTICLE_LEAF) - p.life;
                float grow = smoothstep(0.0, 0.25, age) * smoothstep(0.0, 0.6, p.life);   // no pop in or out

                // tumble about a seeded axis; the frame is tilted off it so the bit cartwheels rather than spins flat
                float3 axis = normalize(float3(WindRand01(seed, 23u), WindRand01(seed, 24u), WindRand01(seed, 25u)) * 2.0 - 1.0 + float3(1e-3, 2e-3, 0.0));
                float rate = lerp(1.5, 5.0, WindRand01(seed, 26u)) * (WindRand01(seed, 27u) < 0.5 ? -1.0 : 1.0);
                float ang = WindRand01(seed, 28u) * 6.2831853 + time * rate;
                float3 t0 = normalize(cross(axis, abs(axis.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
                float3 b0 = normalize(cross(axis, t0) + axis * 0.6);
                float3 T = WindRotate(t0, axis, ang);
                float3 B = WindRotate(b0, axis, ang);
                // at rest (on the ground, no gust) it lies flat at a seeded yaw
                float yaw = WindRand01(seed, 29u) * 6.2831853;
                float sy, cy;
                sincos(yaw, sy, cy);
                float rest = 1.0 - smoothstep(0.1, 0.6, speed);
                T = normalize(lerp(T, float3(cy, 0.0, sy), rest));
                B = lerp(B, float3(-sy, 0.0, cy), rest);
                B = normalize(B - T * dot(B, T));
                pos += (T * (corner.y * len * 0.5) + B * (corner.x * wid * 0.5)) * grow;
                o.normalWS = cross(T, B);
                o.shape = bit ? 1.0h : 0.0h;

                half3 green = lerp(_GrassBase.rgb, _GrassTip.rgb, (half)WindRand01(seed, 30u));
                half dry = (half)WindRand01(seed, 31u);
                half3 c = bit
                    ? lerp(green, _Dry.rgb, smoothstep(0.2h, 0.9h, dry))                                   // most bits are dry
                    : lerp(lerp(_Dry.rgb, _Brown.rgb, (half)WindRand01(seed, 32u)), green, step(0.8h, dry) * 0.7h);
                o.albedo = c * (half)lerp(0.85, 1.1, WindRand01(seed, 33u));
            }
            else
            {
                int k = (int)(vid / 6u) + (corner.y > 0.0 ? 0 : 1);   // point along the ribbon, 0 = the head
                float4 at = TrailPoint(index, k);
                pos = at.xyz;
                float3 A = TrailPoint(index, max(k - 1, 0)).xyz - TrailPoint(index, max(k + 1, 2)).xyz;
                float al = length(A);
                float3 toCam = _WorldSpaceCameraPos - pos;
                float dist = length(toCam);
                float3 V = toCam / max(dist, 1e-3);
                float3 S = cross(al > 1e-3 ? A / al : float3(1.0, 0.0, 0.0), V);
                float sl = length(S);
                S = sl > 1e-3 ? S / sl : float3(0.0, 1.0, 0.0);
                float back = k == 0 ? 0.0 : (k - 1 + _TrailNow.y) / (WIND_TRAIL_POINTS - 1.0);     // 0 head .. 1 tail, no jump when the ring steps
                float wid = lerp(0.025, 0.06, WindRand01(seed, 22u)) * (1.0 + dist * 0.04) * (1.0 - 0.8 * back) * smoothstep(0.0, 0.06, al);
                pos += S * (corner.x * wid * 0.5);
                o.normalWS = V;
                float total = WindParticleLifetime(seed, WIND_PARTICLE_RIBBON);
                float env = smoothstep(0.0, 0.4, total - p.life) * smoothstep(0.0, WIND_RIBBON_FADE, p.life);
                float fast = saturate((at.w - 1.0) / 3.0);                                       // only moving air shows
                float near = smoothstep(1.5, 4.0, dist) * (1.0 - smoothstep(32.0, 44.0, dist));
                o.uv.y = 1.0 - 2.0 * back;
                o.alpha = (half)(_StreakAlpha * env * fast * near * lerp(0.5, 1.0, WindRand01(seed, 21u)));
                o.shape = 2.0h;
                o.albedo = _StreakTint.rgb;
            }
            o.posWS = pos;
            return o;
        }

        ParticleVertex BuildParticle(uint vid, uint iid) { return BuildParticleAt(vid, iid, _Time.y, false); }

        // Leaf silhouettes in the quad: a leaf pointed at both ends, or a grass bit tapering to its tip; ribbons
        // (shape 2) are never cut. Every pass runs this same clip.
        void ParticleClip(float2 uv, half shape)
        {
            float v = uv.y * 0.5 + 0.5;
            float w = shape > 1.5h ? 2.0 : (shape > 0.5h ? 1.0 - 0.65 * v : pow(saturate(sin(v * PI)), 0.75));
            clip(w - abs(uv.x));
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Sky/SkyShadow.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half4 color : COLOR;      // rgb albedo, a ribbon alpha
                half2 misc : TEXCOORD3;   // x shape, y fog
            };

            Varyings Vert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                ParticleVertex b = BuildParticle(vid, iid);
                Varyings o;
                o.positionWS = b.posWS;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.normalWS = b.normalWS;
                o.uv = b.uv;
                o.color = half4(b.albedo, b.alpha);
                o.misc = half2(b.shape, ComputeFogFactor(o.positionCS.z));
                return o;
            }

            half4 Frag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                ParticleClip(i.uv, i.misc.x);
                if (_Kind > 0.5)
                {
                    // ribbon: soft across, fading toward the tail, a soft head
                    half across = 1.0h - (half)(i.uv.x * i.uv.x);
                    half along = (half)(smoothstep(-1.0, 0.5, i.uv.y) * (1.0 - smoothstep(0.88, 1.0, i.uv.y)));
                    half a = i.color.a * across * along;
                    Light Ls = GetMainLight();
                    Ls.color *= SkySunShadow(i.positionWS);
                    half3 c = i.color.rgb * (Ls.color * 0.35h + SampleSH(half3(0.0h, 1.0h, 0.0h)));
                    return half4(c * a, a * 0.5h);   // One OneMinusSrcAlpha: half additive
                }

                half3 n = normalize(i.normalWS);
                if (!isFront) n = -n;
                float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light L = GetMainLight(shadowCoord);
            #else
                Light L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    L.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
            #endif
                L.color *= SkySunShadow(i.positionWS);
                half3 V = (half3)normalize(_WorldSpaceCameraPos - i.positionWS);
                half ndl = dot(n, (half3)L.direction);
                half diffuse = saturate((ndl + _Wrap) / (1.0h + _Wrap));
                half trans = pow(saturate(dot(-V, (half3)L.direction)), 4.0h) * _Translucency;
                half3 sun = L.color * (L.shadowAttenuation * (diffuse + trans));
                half3 rgb = i.color.rgb * (sun + SampleSH(n));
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

            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half shape : TEXCOORD1; };

            Varyings ShadowVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                ParticleVertex b = BuildParticle(vid, iid);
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
                o.uv = b.uv;
                o.shape = b.shape;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target
            {
                ParticleClip(i.uv, i.shape);
                return 0;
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

            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half shape : TEXCOORD1; };

            Varyings DepthVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                ParticleVertex b = BuildParticle(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.uv = b.uv;
                o.shape = b.shape;
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target
            {
                ParticleClip(i.uv, i.shape);
                return 0;
            }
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

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                half shape : TEXCOORD2;
            };

            Varyings DepthNormalsVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                ParticleVertex b = BuildParticle(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.normalWS = b.normalWS;
                o.uv = b.uv;
                o.shape = b.shape;
                return o;
            }

            half4 DepthNormalsFrag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                ParticleClip(i.uv, i.shape);
                float3 n = isFront ? i.normalWS : -i.normalWS;
                return MC_DepthNormalsOut(n);
            }
            ENDHLSL
        }

        // The particles move every frame while the draw never does: rebuild last frame's quad (position stepped back
        // along the velocity, tumble at last frame's time) so TAA does not ghost them.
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

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 curCS : TEXCOORD0;
                float4 prevCS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half shape : TEXCOORD3;
            };

            Varyings MotionVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                ParticleVertex b = BuildParticleAt(vid, iid, _Time.y, false);
                ParticleVertex p = BuildParticleAt(vid, iid, _LastTimeParameters.x, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.curCS = mul(_NonJitteredViewProjMatrix, float4(b.posWS, 1.0));
                o.prevCS = mul(_PrevViewProjMatrix, float4(p.posWS, 1.0));
                o.uv = b.uv;
                o.shape = b.shape;
                return o;
            }

            float4 MotionFrag(Varyings i) : SV_Target
            {
                ParticleClip(i.uv, i.shape);
                return float4(MC_MotionVector(i.curCS, i.prevCS), 0.0, 0.0);
            }
            ENDHLSL
        }
    }
}
