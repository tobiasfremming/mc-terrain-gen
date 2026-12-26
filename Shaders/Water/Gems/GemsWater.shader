// The water of GPU Gems 1, chapter 1 (Mark Finch, "Effective Water Simulation from Physical Models"), for URP. Driven by GemsWater.cs.
// ONE surface for the sea, the pools and the streams: all of it comes from the place (x, z) and the map of still water (GemsStill.hlsl), so there are no
// seams between them. Its meshes (tiles of the sea round the camera, a patch over the inland water) only decide where the vertices are, and may overlap.
//
//   falls     where a stream goes over an edge the same surface bends down (storey 3, GemsFall.cs) and is torn to white on its way: one piece of water, no sheet in front of it
//   vertex    the still level, 12 Gerstner waves (GemsWaves.hlsl) on open water faded by the depth and the mesh's edge length (uv.x), rings round a fall
//   normal    the waves' basis B, T, N per pixel, with the small waves' slopes from the tiling map on top; inland a finer take of the same map rides the current
//   colour    the ground behind, bent by the surface and tinted by the depth, under the water's own colour; the reflection added by angle
//   mirror    the captured surroundings, with the eye vector corrected for a sphere of finite size (section 1.4.1); near a pool, its own capture
//   foam      GemsFoam.shader's map says where and how fresh, its web of bubbles says how it breaks up
//
// _GemsView: 0 water, 1 big waves only, 2 small waves only, 3 normals, 4 cover by depth, 5 reflection only, 6 foam only.
Shader "MarchingCubes/GemsWater"
{
    Properties { [HideInInspector] _GemsCull ("Cull", Float) = 2 }   // 0 for a fall: it is seen from behind too
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #pragma target 3.5
        #define _SURFACE_TYPE_TRANSPARENT 1   // its shadows come from the shadow map: the screen's only know what is behind the water
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
        #include "GemsWaves.hlsl"
        #include "GemsStill.hlsl"
        #include "GemsUnder.hlsl"
        #include "GemsShore.hlsl"
        #include "GemsCausticLight.hlsl"

        float4 _GemsDepths;        // x depth where the waves are still (below 0: they lap up the shore), y where they reach full height,
                                   // z depth of full cover (sea), w depth of full reflection
        float4 _GemsTile;          // x 1 / metres per repeat of the small waves, y share of the second, larger sample, z small-wave strength, w wind patches 0..1
        float _GemsRestless;       // the small waves of water that does not run
        float4 _GemsWind;          // xy the wind's direction (world x, z), z seconds
        float4 _GemsLocal[2];      // captures of their own near pools: xyz where, w radius (0 = none)
        float4 _GemsProbe;         // xyz where the surroundings were captured, w the sphere's radius (0 = no correction)
        float4 _GemsProbeInfo;     // x the sphere's radius (also without correction), yz the roughest mip of the surroundings and of the sky
        float4 _GemsFoamLook;      // x strength, y 1 / metres per repeat of the web, z crest speed (m/s), w drift with the wind (m/s)
        float4 _GemsFoamRect;      // as _GemsGroundRect, for the foam map
        float4 _GemsFoamAt;        // xy where a fall lands (world x, z), z its radius (0 = none)
        float3 _GemsWaterColour, _GemsFreshColour;   // linear: the sea, and inland water
        float _GemsLongest;        // the longest big wave now (m): where the mesh's edges are over half of it, all of them are flat
        float _GemsFreshCover;     // inland: depth of full cover
        float _GemsStill;          // 0: this mesh is the sea's tiles, 1: the patch over the inland water, 2: the fine square round the camera
        float _GemsOver;           // 1: the upper of two waters over each other (GemsWaterStorey.cs)
        float4 _WorldWaterHole;    // in a large world: past this square lies another sea, and along its edge this one fades out (GemsWorld.cs)
        float InWorld(float2 xz) { if (_WorldWaterHole.z <= 0.0) return 1.0; float2 d = abs(xz - _WorldWaterHole.xy); return (_WorldWaterHole.z - max(d.x, d.y)) / _WorldWaterHole.w; }
        float4 _GemsNear;          // that square: xy its middle, z half its size (m), 0 = none
        float3 _GemsAbsorb;        // how fast each colour of the ground goes with depth
        float _GemsReflect, _GemsView, _GemsCrest, _GemsGlare;
        TEXTURE2D(_GemsGround); SAMPLER(sampler_GemsGround);
        TEXTURE2D(_GemsSlopes); SAMPLER(sampler_GemsSlopes);
        TEXTURE2D(_GemsFoam); SAMPLER(sampler_GemsFoam);
        TEXTURE2D(_GemsWeb); SAMPLER(sampler_GemsWeb);
        TEXTURECUBE(_GemsEnv); SAMPLER(sampler_GemsEnv);
        TEXTURECUBE(_GemsSky); TEXTURECUBE(_GemsEnv1); TEXTURECUBE(_GemsEnv2);

        // uv: longest edge at the vertex, storey (0 lower, 1 upper). A fall (GemsFall.cs) has storey 3, or 4 where it comes from the upper one: there uv.x = metres out from the lip (below 0: before it),
        // fall0 = metres across, seconds since the lip, share of the most water, share of the way down; fall1 = the way out (xy), speed at the lip (m/s), how strong it is; fall2 = height of the lip, half the width
        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; float4 fall0 : TEXCOORD1; float4 fall1 : TEXCOORD2; float2 fall2 : TEXCOORD3; };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float4 rest : TEXCOORD1;    // xy rest position (world x, z), z fog, w length of the waves the wind has raised here on inland water (m)
            float4 more : TEXCOORD2;    // x depth fade, y edge length, z storey, w still level; of a fall: x strength, y how steep, z 3, w the lip's height
            float4 fall0 : TEXCOORD3; float4 fall1 : TEXCOORD4; float fall2 : TEXCOORD5;   // half its width (m); of a surface: how much nearer it counts than it is (m). The others as above, but fall1.w = metres out from the lip
        };

        float GemsFine(float edge) { return saturate(2.0 - edge / 1.2); }   // the beach's waves only where the mesh can show them

        // Beside a hole into a cave the big map's level goes down to the cave's within a cell or two, on the canal's own bed too. The upper water's map has the canal there as it is.
        float Joined(float2 p, float level, float ground)
        {
            [branch] if (_GemsOver < 0.5 && _GemsAbove.w > 0.5)
            {
                float2 uv = (p - _GemsAbove.xy) * _GemsAbove.z, off = abs(uv - 0.5);
                [branch] if (max(off.x, off.y) < 0.49) { float s = _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv, 0).r, bed = _GemsAboveGround.SampleLevel(gems_linear_clamp_sampler, uv, 0).r; if (s > bed - 0.3 && ground > bed - 0.6 && s > level && s < level + 2.5) level = s; }
            }
            return level;
        }

        // How long the waves are that the wind raises on inland water here: it looks upwind for the shore. As GemsWater.LakePeak.
        float LakePeak(float2 p, float level, float ground, bool upper)
        {
            float deep = level - ground, share = 1.0 - GemsOpen(level); if (_GemsBlow.z <= 0.0 || deep <= 0.02 || share <= 0.0) return 0.0;
            const float at[7] = { 1.0, 2.5, 5.0, 10.0, 20.0, 40.0, 80.0 }; float fetch = 0.0, wet = 1.0, was = 0.0;
            [loop] for (int i = 0; i < 7 && wet > 0.01; i++)
            {
                float2 o = p - _GemsBlow.xy * at[i], l = GemsLevels(o); float there = upper ? l.y : l.x;
                wet *= smoothstep(0.02, 0.4, there - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(o), 0).r) * smoothstep(0.5, 0.2, abs(there - level)); fetch += wet * (at[i] - was); was = at[i];
            }
            return min(_GemsBlow.z * sqrt(fetch), deep * 5.0) * share * (1.0 - smoothstep(0.3, 1.2, length(GemsFlow(p).xy)));   // in the shallows they break, and a fast stream carries none
        }

        Varyings Vert(Attributes v)
        {
            Varyings o; o.rest = 0; o.fall0 = 0; o.fall1 = 0; o.fall2 = 0;
            float2 p = TransformObjectToWorld(v.positionOS.xyz).xz, levels = GemsLevels(p);
            [branch] if (v.uv.y > 2.5)
            {
                // it begins on the stream's own surface, a little before the lip, and leaves it at the lip
                float s = v.uv.x, y = s < 0.0 ? lerp(v.uv.y > 3.5 ? levels.y : levels.x, v.positionOS.y, smoothstep(-0.6, -0.1, s)) : v.positionOS.y;
                o.positionWS = float3(p.x, y + 0.012, p.y); o.rest.xy = p; o.more = float4(v.fall1.w, 9.81 * v.fall0.y / max(v.fall1.z, 0.1), 3.0, v.fall2.x);
                o.fall0 = v.fall0; o.fall2 = v.fall2.y; o.fall1 = float4(v.fall1.xyz, s); o.positionCS = TransformWorldToHClip(o.positionWS); o.rest.z = ComputeFogFactor(o.positionCS.z);
                return o;
            }
            float level = v.uv.y > 0.5 ? levels.y : levels.x;
            float ground = SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(p), 0).r; if (v.uv.y < 0.5) level = Joined(p, level, ground);
            float calm = saturate((GemsWaveDepth(p, level, ground) - _GemsDepths.x) / max(_GemsDepths.y - _GemsDepths.x, 1e-4)) * GemsOpen(level);
            // on a beach the waves that run in along the shore take over (GemsShore.hlsl)
            float2 shore = v.uv.y > 0.5 ? 0.0 : GemsShoreAt(p) * float2(1.0, GemsOpen(level)); float surf = 0.0, froth; calm *= GemsHush(shore, level - ground);
            if (_GemsView == 2.0) calm = 0.0; else surf = GemsSurf(p, level - ground, shore, froth) * GemsFine(v.uv.x);
            float3 B, T, at = float3(p.x, 0, p.y);
            [branch] if (calm > 0.001 && v.uv.x * 2.0 < _GemsLongest) at = GemsDisplace(p, calm, v.uv.x, B, T);
            o.rest.w = _GemsStill > 0.5 && _GemsView != 2.0 ? LakePeak(p, level, ground, v.uv.y > 0.5) : 0.0;
            [branch] if (o.rest.w > 0.3) { float3 bl, tl; at += GemsDisplaceLake(p, o.rest.w, 0.3, bl, tl) - float3(p.x, 0.0, p.y); }
            // the fine square has room for what bodies stir up; towards its edge it becomes like the coarser water round it
            if (_GemsStill > 1.5) { float2 rim = abs(p - _GemsNear.xy); at.y += GemsStirred(p).x * smoothstep(_GemsNear.z - 0.3, _GemsNear.z - 2.0, max(rim.x, rim.y)); }
            at.y += surf + level + (v.uv.y > 0.5 ? 0.0 : GemsRings(p, _GemsFoamAt.xyz, _GemsWind.z).x);
            o.positionWS = at; o.rest.xy = p; o.more = float4(calm, v.uv.x, v.uv.y, level);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.rest.z = ComputeFogFactor(o.positionCS.z);
            // Running down a step it is a straight line from cell to cell, and the rock between them is round: there the water counts as a little nearer than it is, or the rock would show through
            [branch] if (_GemsStill > 0.5 && level > ground + 0.004 && level - _GemsSea > 0.1)
            {
                float2 e = float2(0.3, 0.0); bool top = v.uv.y > 0.5; float2 l = GemsLevels(p - e.xy), r = GemsLevels(p + e.xy), d = GemsLevels(p - e.yx), u = GemsLevels(p + e.yx);
                float steep = length(top ? float2(r.y - l.y, u.y - d.y) : float2(r.x - l.x, u.x - d.x)) / 0.6, pull = max(0.3 * smoothstep(0.4, 1.4, steep), 0.12 * smoothstep(0.1, 0.4, steep)) * (1.0 - smoothstep(6.0, 9.0, steep)) * smoothstep(0.2, 0.7, length(GemsFlow(p).xy));   // a brook that has run for a while has worn its steps flat, and is a hand deep there or less
                // the lower of two waters over each other never where the upper one is: that one is to be seen
                [branch] if (_GemsOver < 0.5 && _GemsAbove.w > 0.5) { float2 uv = (p - _GemsAbove.xy) * _GemsAbove.z, off = abs(uv - 0.5); [branch] if (max(off.x, off.y) < 0.5 && _GemsAboveOwn.SampleLevel(gems_linear_clamp_sampler, uv, 0).r > 0.0 && _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv, 0).r > _GemsAboveGround.SampleLevel(gems_linear_clamp_sampler, uv, 0).r) pull = 0.0; }
                o.fall2 = pull; [branch] if (pull > 0.0) { float3 eye = _WorldSpaceCameraPos - at; float far = length(eye); float4 near = TransformWorldToHClip(at + eye * (min(pull, 0.3 * far) / max(far, 1e-3))); o.positionCS.z = near.z / near.w * o.positionCS.w; }
            }
            // where the two of two waters over each other share a bed both show it: this one is seen
            [branch] if (_GemsOver > 0.5) { float3 to = _WorldSpaceCameraPos - at; float4 near = TransformWorldToHClip(at + to * ((o.fall2 + 0.03) / max(length(to), 0.4))); float z = near.z / near.w * o.positionCS.w; o.positionCS.z = UNITY_NEAR_CLIP_VALUE > 0.0 ? max(o.positionCS.z, z) : min(o.positionCS.z, z); }
            return o;
        }

        // The upper storey ends at the lip. The sea's tiles leave the inland water to its finer patch; where the two meet they are the same surface.
        void Cut(Varyings i)
        {
            clip(InWorld(i.rest.xy)); if (i.more.z > 1.5) return;
            // counted nearer than it is, it must not show through the bank beside it
            [branch] if (i.fall2 > 0.01) clip(i.more.w + 0.08 - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(i.rest.xy), 0).r);
            // Beside its water the surface goes on under the ground. At a cliff there is no ground to hide it: where it lies deep under its bed it is not drawn
            [branch] if (_GemsOver > 0.5) clip(GemsLevels(i.rest.xy).x + 0.35 - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(i.rest.xy), 0).r);
            // Where the lower one goes down from the shared bed to its own height it hangs in the upper one's water: not drawn there
            else [branch] if (_GemsAbove.w > 0.5 && i.more.z < 0.5)
            {
                float2 uv = (i.rest.xy - _GemsAbove.xy) * _GemsAbove.z, off = abs(uv - 0.5), own = _GemsAboveOwn.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg;
                [branch] if (max(off.x, off.y) < 0.5 && own.r > 0.0 && own.g > 0.9)   // (where the upper one fades out this one has to be under it) only where the upper one is drawn: its maps go on a little further, and there a hole would be left
                {
                    float top = _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv, 0).r, bed = _GemsAboveGround.SampleLevel(gems_linear_clamp_sampler, uv, 0).r;
                    clip(top > bed && i.more.w < top - 0.02 && i.more.w > bed - 0.3 ? -1.0 : 1.0);
                }
                // Beside a hole its map has the canal in one cell and the cave's water metres below in the next: the surface between them is no water
                float c = 1.0 / (256.0 * _GemsAbove.z), a = GemsLevels(i.rest.xy + float2(c, 0)).x, b = GemsLevels(i.rest.xy - float2(c, 0)).x, u = GemsLevels(i.rest.xy + float2(0, c)).x, v = GemsLevels(i.rest.xy - float2(0, c)).x, high = max(max(a, b), max(u, v)), low = min(min(a, b), min(u, v));
                [branch] if (max(off.x, off.y) < 0.49 && high - low > 2.0 && i.more.w < high - 0.15 && i.more.w > low + 0.15)
                {
                    float by = 0.0; const float2 o[4] = { float2(1, 1), float2(-1, 1), float2(1, -1), float2(-1, -1) };
                    [unroll] for (int k = 0; k < 4; k++) { float2 at = uv + o[k] * 1.5 / 256.0; by = max(by, dot(_GemsAboveOwn.SampleLevel(gems_linear_clamp_sampler, at, 0).rg, 1.0)); if (_GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, at, 0).r > low + 1.5) by = 1.0; }   // (past its edge too, and wherever its map has the canal)
                    // but the canal's own water, running down over its last rock, is water
                    float s = _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv, 0).r, bed = _GemsAboveGround.SampleLevel(gems_linear_clamp_sampler, uv, 0).r, rock = SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(i.rest.xy), 0).r;
                    clip(by > 0.0 && !(abs(i.more.w - s) < 0.15 && s > bed - 0.02 && abs(rock - bed) < 0.6) ? -1.0 : 1.0);
                }
            }
            if (i.more.z > 0.5) clip(dot(i.rest.xy - _GemsLip.xy, _GemsLip.zw));
            else if (_GemsStill < 1.5) { float over_ = i.more.w - _GemsSea; clip(_GemsStill > 0.5 ? max(over_ - 0.01, -0.02 - over_) : 0.06 - abs(over_)); }
            float2 rim = abs(i.rest.xy - _GemsNear.xy); float out_ = max(rim.x, rim.y) - _GemsNear.z;
            clip(_GemsStill > 1.5 ? -out_ : out_ + 0.1);
        }

        // Mean slopes (xy) and the variance the pixel does not resolve (z).
        float3 Slopes(float2 xz)   // xz: metres
        {
            float2 uv = xz * _GemsTile.x;
            float4 a = SAMPLE_TEXTURE2D(_GemsSlopes, sampler_GemsSlopes, uv);
            // The same waves turned by 23 degrees and 2.7 times as large: hides the repeat of the tile.
            const float2 cs = float2(0.92050485, 0.39073113);
            float2 q = float2(dot(uv, cs), dot(uv, float2(-cs.y, cs.x)));
            float4 b = SAMPLE_TEXTURE2D(_GemsSlopes, sampler_GemsSlopes, q / 2.7 + 0.37);
            float w = _GemsTile.y;
            float2 slope = a.xy + w * (cs * b.x + float2(-cs.y, cs.x) * b.y);
            float lost = max(dot(a.zw - a.xy * a.xy, 1.0), 0.0) + w * w * max(dot(b.zw - b.xy * b.xy, 1.0), 0.0);
            return float3(slope * _GemsTile.z, lost * _GemsTile.z * _GemsTile.z);
        }

        // Gusts press the small waves up in patches that drift with the wind.
        float Patches(float2 xz)
        {
            float2 w = _GemsWind.xy, p = float2(dot(xz, w) - 2.2 * _GemsWind.z, dot(xz, float2(-w.y, w.x)));
            float n = GemsNoise(p * float2(0.030, 0.045)) * 0.6 + GemsNoise(p * float2(0.09, 0.15) + 31.0) * 0.4;
            return lerp(1.0, lerp(0.25, 1.6, smoothstep(0.25, 0.75, n)), _GemsTile.w);
        }

        float Web(float2 uv)
        {
            float a = SAMPLE_TEXTURE2D(_GemsWeb, sampler_GemsWeb, uv).r;
            float b = SAMPLE_TEXTURE2D(_GemsWeb, sampler_GemsWeb, float2(uv.y, -uv.x) * 0.43 + 0.21).r;
            return saturate(0.62 * a + 0.55 * b);
        }

        // The two takes of a pattern that rides the current. Averaging them would calm the water between takes: `keep` gives that back.
        float3 SlopesInland(float2 a, float2 b, float mixing, float speed)
        {
            float3 s = lerp(Slopes(a * 3.0), Slopes(b * 3.0), mixing);
            float keep = lerp(_GemsRestless, 1.0, smoothstep(0.04, 0.5, speed)) * (0.5 + 0.45 * speed) / sqrt(mixing * mixing + (1.0 - mixing) * (1.0 - mixing));
            return s * float3(keep, keep, keep * keep);
        }
        // The web drawn out along the current.
        float WebInland(float2 q, float2 flow)
        {
            float2 s = flow * 0.13 * _GemsFoamLook.y; q *= _GemsFoamLook.y;
            return saturate(0.55 * Web(q) + 0.3 * (SAMPLE_TEXTURE2D(_GemsWeb, sampler_GemsWeb, q + s).r + SAMPLE_TEXTURE2D(_GemsWeb, sampler_GemsWeb, q - s).r));
        }

        float3 EyeOnSphere(float3 eye, float4 probe)   // section 1.4.1: D the eye ray, F from the capture's centre to the eye; A - C = F + t D
        {
            float3 F = _WorldSpaceCameraPos - probe.xyz;
            float df = dot(eye, F), disc = df * df - (dot(F, F) - probe.w * probe.w);
            return probe.w > 0.0 && disc > 0.0 ? F + eye * (sqrt(disc) - df) : eye;
        }
        float3 Bounce(float3 eye, float3 N) { float3 d = normalize(reflect(eye, N)); d.y = max(abs(d.y), 0.01); return d; }   // a ripple that leans away would mirror what is under the water; there the next wave is, and that mirrors the sky: held at the horizon it showed slivers of the shore
        float LocalShare(float3 p, float4 probe) { return probe.w > 0.0 ? 1.0 - smoothstep(0.45, 0.8, distance(p, probe.xyz) / probe.w) : 0.0; }

        float3 Surroundings(float3 at, float3 eye, float3 N, float rough)
        {
            float outside = smoothstep(0.55, 0.95, distance(at.xz, _GemsProbe.xz) / _GemsProbeInfo.x), lod = rough * _GemsProbeInfo.y;
            uint wide, high, mips; _GemsEnv.GetDimensions(0, wide, high, mips); lod = max(lod, log2(max(length(fwidth(N)) * wide * 1.3, 1.0)));   // where one pixel sees a wide piece of the shore it sees its mean, no specks
            float3 env = lerp(SAMPLE_TEXTURECUBE_LOD(_GemsEnv, sampler_GemsEnv, Bounce(EyeOnSphere(eye, _GemsProbe), N), lod).rgb,
                              SAMPLE_TEXTURECUBE_LOD(_GemsSky, sampler_GemsEnv, Bounce(eye, N), rough * _GemsProbeInfo.z).rgb, outside);
            float a = LocalShare(at, _GemsLocal[0]), b = LocalShare(at, _GemsLocal[1]);
            [branch] if (a > 0.0) env = lerp(env, SAMPLE_TEXTURECUBE_LOD(_GemsEnv1, sampler_GemsEnv, Bounce(EyeOnSphere(eye, _GemsLocal[0]), N), lod).rgb, a);
            [branch] if (b > 0.0) env = lerp(env, SAMPLE_TEXTURECUBE_LOD(_GemsEnv2, sampler_GemsEnv, Bounce(EyeOnSphere(eye, _GemsLocal[1]), N), lod).rgb, b);
            return env;
        }

        // The rock round inland water as it is on the screen, found along the mirrored ray: the probes stand in the open, and in a cave they show the sky. a: 0..1 how sure. Past the edge of the screen
        // what was last seen there goes on, if it is rock: the roof over your head.
        float4 Mirrored(float3 at, float3 way)
        {
            const int kSteps = 14; float was = 0.0, gap = 0.05, sure = 0.0; float2 hit = 0.0;
            [loop] for (int k = 1; k <= kSteps; k++)
            {
                float go = 24.0 * pow(k / (float)kSteps, 1.8); float4 c = TransformWorldToHClip(at + way * go); if (c.w < 0.05) break;
                float2 uv = c.xy / c.w * 0.5 + 0.5; if (_ProjectionParams.x < 0.0) uv.y = 1.0 - uv.y; float2 on = clamp(uv, 0.004, 0.996); bool off = any(on != uv);
                float raw = SampleSceneDepth(on), there = LinearEyeDepth(raw, _ZBufferParams), now = there - c.w;
                if (off) { float rock = smoothstep(45.0, 30.0, there) * smoothstep(0.1, 0.6, ComputeWorldSpacePosition(on, raw, UNITY_MATRIX_I_VP).y - at.y); if (rock > sure) { sure = rock; hit = on; } if (sure > 0.95) break; was = go; gap = max(now, 0.0); continue; }   // out at the side: on up along the edge of the screen, until there is rock over the water
                if (now < 0.0 && now > was - go - 1.0)
                {
                    float4 h = TransformWorldToHClip(at + way * lerp(was, go, saturate(gap / max(gap - now, 1e-3)))); hit = h.xy / max(h.w, 1e-3) * 0.5 + 0.5; if (_ProjectionParams.x < 0.0) hit.y = 1.0 - hit.y;
                    sure = 1.0; break;
                }
                was = go; gap = max(now, 0.0);
            }
            return float4(SampleSceneColor(saturate(hit)), sure);
        }

        // Foam of this thickness shows this much of its web: thin foam is a lace, not nothing.
        float Froth(float foam, float web)
        {
            float much = 1.0 - (1.0 - foam) * (1.0 - foam);
            return smoothstep(1.0 - 0.9 * much, 1.35 - 0.9 * much, web + 0.12 * much) * saturate(foam * 6.0);
        }

        // Of the two storeys at a place, the one that carries on from here: dug channels join a pool on the upper storey from the lower one.
        float Nearer(float2 levels, float level) { return abs(levels.x - level) < abs(levels.y - level) ? levels.x : levels.y; }

        // The surface at a pixel, whichever side it is seen from.
        struct Face { float3 toEye, V, N0, N, slope; float far, level, open, lift, web, webFresh, foam, fresh, NoV, thick; bool over; };
        Face Surface(Varyings i)
        {
            float3 toEye = _WorldSpaceCameraPos - i.positionWS;
            float far = length(toEye);
            float3 V = toEye / max(far, 1e-4);
            Cut(i);
            float2 p = i.rest.xy; bool over = i.more.z > 2.5;
            float2 on = over ? p - i.fall1.xy * (max(i.fall1.w, 0.0) + 0.1) : p, levels = GemsLevels(on);   // the maps know nothing of what is past the lip
            float storey = i.more.z, level = over ? i.more.w : storey > 0.5 ? levels.y : Joined(p, levels.x, SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(p), 0).r), open = GemsOpen(level);
            float4 current = GemsFlow(on); float gone = over ? smoothstep(-0.6, 0.0, i.fall1.w) : 0.0;   // 0 still the stream, 1 off the lip
            if (over) current.xy = lerp(current.xy, i.fall1.xy * i.fall1.z, gone);
            float3 B = float3(1, 0, 0), T = float3(0, 0, 1);
            [branch] if (!over && i.more.x > 0.001 && i.more.y * 2.0 < _GemsLongest) GemsDisplace(p, i.more.x, i.more.y, B, T);
            [branch] if (!over && storey < 0.5 && open > 0.001 && i.more.y < 2.4 && far < 160.0 && _GemsView != 2.0)
            {
                // how the beach's waves lean
                const float d = 0.12; float2 shore = GemsShoreAt(p); shore.y *= open;
                [branch] if (shore.y > 0.001 && shore.x < 13.0)
                {
                    float4 s; float froth; const float2 o[4] = { float2(d, 0), float2(-d, 0), float2(0, d), float2(0, -d) };
                    [unroll] for (int k = 0; k < 4; k++) { float2 a = p + o[k], sh = GemsShoreAt(a); sh.y *= open; s[k] = GemsSurf(a, level - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(a), 0).r, sh, froth); }
                    float2 lean = clamp(float2(s.x - s.y, s.z - s.w) / (2.0 * d), -1.5, 1.5) * (GemsFine(i.more.y) * smoothstep(160.0, 110.0, far)); B.y += lean.x; T.y += lean.y;
                }
            }
            [branch] if (!over && i.rest.w > 0.3) { float3 bl, tl; GemsDisplaceLake(p, i.rest.w, 0.008 * far, bl, tl); B += bl - float3(1, 0, 0); T += tl - float3(0, 0, 1); }
            float bunch = 1.0 - (B.x * T.z - B.z * T.x), lift = i.positionWS.y - level;
            float thick = 0.0;   // on a steep place: the metres of water on it, which a look straight at it would not find
            [branch] if (open < 0.999)
            {
                // the still surface itself leans where a stream runs down
                const float d = 0.5;
                float4 e = float4(GemsLevels(p + float2(d, 0)), GemsLevels(p - float2(d, 0))), f = float4(GemsLevels(p + float2(0, d)), GemsLevels(p - float2(0, d)));
                float2 lean = float2(Nearer(e.xy, level) - Nearer(e.zw, level), Nearer(f.xy, level) - Nearer(f.zw, level));
                [branch] if (_GemsOver < 0.5 && _GemsAbove.w > 0.5 && !over)
                {
                    // where two waters meet, along the one this is
                    float2 uv = (p - _GemsAbove.xy) * _GemsAbove.z, off = abs(uv - 0.5); float g = d * _GemsAbove.z;
                    [branch] if (max(off.x, off.y) < 0.48)
                    {
                        float4 s = float4(_GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv + float2(g, 0), 0).r, _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv - float2(g, 0), 0).r, _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv + float2(0, g), 0).r, _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv - float2(0, g), 0).r);
                        float4 b = float4(Nearer(e.xy, level), Nearer(e.zw, level), Nearer(f.xy, level), Nearer(f.zw, level)); b = abs(s - level) < abs(b - level) ? s : b; lean = float2(b.x - b.y, b.z - b.w);
                    }
                }
                if (storey < 0.5)
                {
                    float steep = smoothstep(0.6, 1.5, length(float2(e.x - e.z, f.x - f.z)) / (2.0 * d)), deep = level - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(p), 0).r;
                    float runs = smoothstep(0.1, 0.4, length(float2(e.x - e.z, f.x - f.z)) / (2.0 * d)) * smoothstep(0.2, 0.7, length(current.xy));   // the rock is drawn a centimetre or two higher or lower than the map has it: thin running water would come and go
                    thick = max(steep, runs) * clamp(deep, 0.0, 0.15) * 3.0;   // (beside a hole into a cave the map's ground goes down to the cave's floor: that is no deep water)
                    current.z = max(current.z, 0.85 * steep * smoothstep(0.01, 0.05, deep));   // down there it is white
                }
                lean = clamp(lean / (2.0 * d), -0.6, 0.6) * (1.0 - open);
                if (storey > 0.5 && !over) lean *= smoothstep(0.0, 0.6, dot(p - _GemsLip.xy, _GemsLip.zw));   // level at the lip: the fall begins flat
                if (over) lean = lerp(lean, -i.fall1.xy * min(i.more.y, 8.0), gone);
                if (storey < 0.5) lean += GemsRings(p, _GemsFoamAt.xyz, _GemsWind.z).yz;
                B.y += lean.x; T.y += lean.y;
            }
            [branch] if (!over && far < 30.0) { float3 stir = GemsStirred(p); B.y += stir.y; T.y += stir.z; }
            float3 N0 = normalize(cross(T, B)); B = normalize(B); T = normalize(T);

            float2 qa, qb; float mixing, speed = length(current.xy); GemsCarry(p, current.xy, _GemsWind.z, qa, qb, mixing);
            // Near the camera the wind that really blows there, elsewhere patches that look like it.
            float3 wind = GemsWindAt(p); float ruffled = smoothstep(0.8, 9.0, length(wind.xy));
            float gust = lerp(lerp(Patches(p), 1.0, saturate(far / 500.0 - 0.2)), lerp(0.22, 1.65, ruffled), wind.z), gustIn = lerp(1.0, lerp(0.25, 2.0, ruffled), wind.z);
            float2 ride = _GemsWind.xy * _GemsWind.z;   // m per m/s: what drifts with the wind has come this far
            float4 map = SAMPLE_TEXTURE2D(_GemsFoam, sampler_GemsFoam, (on - _GemsFoamRect.xy) * _GemsFoamRect.z);
            float2 rim = abs((p - _GemsFoamRect.xy) * _GemsFoamRect.z - 0.5);
            map *= smoothstep(0.495, 0.44, max(rim.x, rim.y));   // the map ends out at sea
            float3 slope = 0.0; float web = 0.0, webFresh = 0.0;
            [branch] if (open > 0.001)
            {
                slope = Slopes(p) * float3(gust, gust, gust * gust) * open;
                float2 stir = slope.xy * 0.35;   // the ripples tug at the foam
                // on a beach the foam goes up the sand with the sheet and slides back with it
                float2 stay = 0.0, beach = storey < 0.5 && !over && far < 90.0 ? GemsShoreAt(p) : 0.0;
                [branch] if (beach.y > 0.01 && beach.x < 1.5) { float run, pace; float2 inland = GemsWash(p, beach, run, pace); stay = inland * (2.2 * run * beach.y * smoothstep(1.5, 0.2, beach.x)); }
                web = Web((p + stir - stay - ride * _GemsFoamLook.w) * _GemsFoamLook.y * 0.45) * open;
                webFresh = Web((p + stir - stay - ride * _GemsFoamLook.z) * _GemsFoamLook.y * 0.6);   // fresh foam runs with its crest
            }
            [branch] if (open < 0.999)
            {
                float3 s = SlopesInland(qa, qb, mixing, speed) * float3(gustIn, gustIn, gustIn * gustIn);
                slope += s * (1.0 - open);
                web += lerp(WebInland(qa + s.xy * 0.12, current.xy), WebInland(qb + s.xy * 0.12, current.xy), mixing) * (1.0 - open);
            }
            float squeeze = 1.0 + clamp(bunch * 1.2, -0.45, 0.8);   // the waves press the foam together on the crests and pull it apart in the troughs
            float foam = saturate(map.r * _GemsFoamLook.x * squeeze), fresh = saturate(map.g * _GemsFoamLook.x);
            [branch] if (!over && far < 30.0)
            {
                float churn = GemsChurned(p) * _GemsFoamLook.x;   // foam just beaten up: finer than what drifts about
                if (churn > fresh) { fresh = churn * 0.8; webFresh = Web((p + slope.xy * 0.2) * _GemsFoamLook.y * 1.15); }
            }
            if (_GemsView == 1.0) slope = 0.0;
            float3 N = normalize(N0 - B * slope.x - T * slope.y);
            if (over && dot(N0, V) < 0.0) { N0 = -N0; N = -N; }
            Face f; f.toEye = toEye; f.V = V; f.N0 = N0; f.N = N; f.slope = slope; f.far = far; f.level = level; f.open = open; f.lift = lift; f.web = web; f.webFresh = webFresh;
            f.foam = foam; f.fresh = fresh; f.NoV = saturate(dot(N, V)); f.over = over; f.thick = thick; return f;
        }

        ENDHLSL

        // The surface folds behind itself: its depth first, so that only the nearest crest is coloured.
        Pass
        {
            Name "Prime"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On ColorMask 0 Cull Back
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings i) : SV_Target { clip(2.5 - i.more.z); Cut(i); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off ZTest LEqual Cull [_GemsCull]
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN

            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP

            // Lamps: what they put into the water (from all sides, it scatters), and their own glint on it.
            void Lamps(float3 at, float3 N, float3 N0, float3 V, float2 suv, float sharp2, inout float3 into, inout float3 shine)
            {
            #if defined(_ADDITIONAL_LIGHTS) || defined(_CLUSTER_LIGHT_LOOP)
                InputData inputData = (InputData)0; inputData.positionWS = at; inputData.normalizedScreenSpaceUV = suv; uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light l = GetAdditionalLight(lightIndex, at); float3 c = l.color * (l.distanceAttenuation * l.shadowAttenuation), H = normalize(l.direction + V);
                    float NoH = saturate(dot(N, H)), g = NoH * NoH * (sharp2 - 1.0) + 1.0;
                    into += c * (0.5 + 0.5 * dot(N0, l.direction));
                    shine += c * (min(sharp2 / (PI * g * g), 60.0) * 0.6 * (0.02 + 0.98 * pow(1.0 - saturate(dot(H, V)), 5.0)) * saturate(dot(N, l.direction)));
                LIGHT_LOOP_END
            #endif
            }

            // How much of the sun gets to the water here, 0..1: asked at four places, further apart where it is rough, so that the waves smear the edge of a shadow.
            float Sunny(float3 at, float3 N)
            {
                float sum = 0.0;
                [unroll] for (int j = 0; j < 4; j++)
                {
                    float2 o = 0.16 * sqrt(j + 0.5) * float2(cos(2.4 * j), sin(2.4 * j)) + N.xz * 0.5;
                    sum += MainLightRealtimeShadow(TransformWorldToShadowCoord(at + float3(o.x, 0.03, o.y)));
                }
                return lerp(sum * 0.25, 1.0, GetMainLightShadowFade(at));
            }

            half4 Frag(Varyings i) : SV_Target
            {
                Face f = Surface(i); float3 toEye = f.toEye, V = f.V, N0 = f.N0, N = f.N, slope = f.slope; float far = f.far, level = f.level, open = f.open, lift = f.lift, web = f.web, webFresh = f.webFresh, foam = f.foam, fresh = f.fresh, NoV = f.NoV; bool over = f.over;

                // What lies behind: straight on for the edges, bent for the colour (not where the bent ray lands on something in front of the water).
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float here = -TransformWorldToView(i.positionWS).z, eyeZ = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float drop = max(toEye.y, min(0.12 * far, 0.5));   // a crest at eye height or above it is looked at level or from below: there it is the way through that counts
                float sheet = 0.3;   // a fall is as thick as the stream is before the lip, a hand at the most: a brook of a few centimetres is clear, not green
                [branch] if (over)
                {
                    float2 up = i.rest.xy - i.fall1.xy * (max(i.fall1.w, 0.0) + 0.4), up2 = up - i.fall1.xy * 0.4;
                    float a = Nearer(GemsLevels(up), i.more.w) - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(up), 0).r, b = Nearer(GemsLevels(up2), i.more.w) - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(up2), 0).r; sheet = clamp(max(a, b), 0.04, 0.3);
                }
                float depth = over ? 0.3 : (eyeZ / here - 1.0) * drop;   // metres of water over the point behind
                float2 bent = suv + mul((float3x3)UNITY_MATRIX_V, float3(N.x - N0.x * 0.5, 0, N.z - N0.z * 0.5)).xy * float2(1, 1) * 0.35 * saturate(depth) / (1.0 + here * 0.25)
                            * saturate(8.0 * min(min(suv.x, 1.0 - suv.x), min(suv.y, 1.0 - suv.y)));   // nothing to bend in from past the screen
                float bentZ = LinearEyeDepth(SampleSceneDepth(bent), _ZBufferParams);
                // nor on something that stands up out of it: nothing above the water is seen through the water
                if (bentZ < here || ComputeWorldSpacePosition(bent, SampleSceneDepth(bent), UNITY_MATRIX_I_VP).y > i.positionWS.y + 0.03) { bent = suv; bentZ = eyeZ; }
                depth = max(depth, f.thick);
                float seen = (over ? sheet : max(bentZ / here - 1.0, 0.0) * lerp(drop, max(drop, far), 0.3 * open)) * (1.0 + 0.8 * (1.0 - NoV)); seen = max(seen, f.thick);
                // Over the edge of a hole you look through a hand of water at the cave's floor metres below: only what the water itself is deep counts
                [branch] if (_GemsOver < 0.5 && _GemsAbove.w > 0.5 && !over)
                {
                    // the canal's own surface too reaches a little past the lip
                    float2 uv = (i.rest.xy - _GemsAbove.xy) * _GemsAbove.z, off = abs(uv - 0.5);
                    [branch] if (max(off.x, off.y) < 0.49) { float s = _GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv, 0).r, bed = _GemsAboveGround.SampleLevel(gems_linear_clamp_sampler, uv, 0).r; float own = clamp(s - bed, 0.02, 20.0); if (abs(level - s) < 0.5 && depth > own + 0.8) { float most = 1.5 * own; seen = min(seen, most); depth = min(depth, most); } }
                }
                [branch] if (_GemsOver > 0.5 && !over) { float most = 3.0 * clamp(level - SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(i.rest.xy), 0).r, 0.03, 20.0); seen = min(seen, most); depth = min(depth, most); }
                float past = 0.0, sunny = Sunny(i.positionWS, N);
                if (i.more.z > 0.5 && !over)
                {
                    float sill = lerp(0.3, 6.0, smoothstep(0.0, 1.6, dot(i.rest.xy - _GemsLip.xy, _GemsLip.zw)));
                    past = smoothstep(sill + 0.15, sill + 0.7, seen); depth = min(depth, sill); seen = min(seen, sill);
                }
                float cover = seen / lerp(_GemsFreshCover, _GemsDepths.z, open); cover = lerp(smoothstep(0.0, 1.0, saturate(cover)), 1.0 - exp(-3.0 * cover), 0.7 * open);   // at sea it takes colour from the first decimetres on
                float3 behind = SampleSceneColor(bent) * pow(max(1.0 - cover, 1e-3), _GemsAbsorb);
                if (past > 0.0) behind = lerp(behind, float3(0.075, 0.07, 0.065) * (GemsSkyLight(N0) + GemsSun().color * 0.6 * sunny), past);   // the rock of the edge, not the valley beyond it
                float edge = smoothstep(0.0, 0.06, depth) * smoothstep(0.0, 1.0, saturate(InWorld(i.rest.xy)));
                [branch] if (_GemsOver > 0.5 && !over) edge *= smoothstep(0.0, 1.0, _GemsAboveOwn.SampleLevel(gems_linear_clamp_sampler, GemsUv(i.rest.xy), 0).g);   // the same water lies under it there, drawn from the big map
                float torn = 0.0, thread = 0.0, curd = 0.0;
                [branch] if (over)
                {
                    // On its way down the water is torn to threads and turns white. The threads run in SECONDS: so they speed up and stretch as the water does.
                    float u = i.fall0.x, t = i.fall0.y - _GemsWind.z, share = i.fall0.w, fallen = 4.905 * i.fall0.y * i.fall0.y, strong = sqrt(saturate(i.more.x)); float2 seed = i.fall1.xy * 17.0;
                    float sway = (GemsNoise(float2(u * 1.7, t * 1.6) + seed) - 0.5) * 0.5 * share; thread = GemsNoise(float2((u + sway) * 9.0, t * 6.0) + seed * 1.7);
                    float fine = GemsNoise(float2((u + sway) * 27.0, t * 15.0) + seed * 2.3), n = GemsNoise(float2((u + sway) * 2.6, t * 3.5) + seed) * 0.42 + thread * 0.36 + fine * 0.22;
                    float apart = smoothstep(0.3, 4.0, fallen), full = lerp(1.25, 0.62, apart) * lerp(0.6, 1.0, strong) * lerp(0.6, 1.0, saturate(i.fall0.z * 2.0));
                    torn = saturate(1.5 * smoothstep(0.05, 1.5, fallen) * (0.3 + 1.1 * n) + 0.5 * smoothstep(0.5, 0.75, fine) * smoothstep(0.02, 0.4, fallen)); torn = max(torn, 0.85 * smoothstep(0.6, 2.6, fallen));   // further down none of it is clear any more
                    curd = smoothstep(0.42, 0.66, GemsNoise(float2((u + sway) * 13.0, t * 34.0) + seed * 3.1) * 0.6 + n * 0.4);   // clumps of foam that fall with it
                    float half_ = i.fall2, rim = half_ * (0.90 + 0.14 * GemsNoise(float2(t * 2.0, sign(u) * 5.0) + seed)) - abs(u);
                    edge = smoothstep(-0.55, -0.1, i.fall1.w) * smoothstep(1.0 - full - 0.22, 1.0 - full + 0.22, n) * lerp(1.0, smoothstep(0.0, 0.22, rim), saturate(fallen * 2.0)) * smoothstep(0.01, 0.15, i.fall0.z)
                         * lerp(1.0, saturate((eyeZ - here) / 0.12), saturate(fallen * 3.0)) * smoothstep(1.0, 0.88, share + 0.1 * (thread - 0.5)) * smoothstep(0.0, 0.12, i.more.x);
                }

                // The unresolved slopes make far water rough: a blurred mirror, and a weaker one along the surface (after Karis).
                float alpha2 = 0.0016 + 2.0 * slope.z, rough = saturate(sqrt(sqrt(alpha2)));
                float fresnel = 0.02 + (max(1.0 - rough, 0.02) - 0.02) * pow(1.0 - NoV, 5.0);
                float mirror = saturate(fresnel * _GemsReflect * saturate(depth / _GemsDepths.w));

                float3 env = Surroundings(i.positionWS, -V, N, max(rough, 0.3 * open));   // at sea the shore is mirrored softly: sharp, it lay on the ripples as brown scraps
                [branch] if (open < 0.999 && far < 60.0 && !over) { float4 m = Mirrored(i.positionWS, Bounce(-V, normalize(lerp(N0, N, 0.6)))); env = lerp(env, m.rgb, m.a * (1.0 - open) * smoothstep(60.0, 45.0, far)); }

                Light sun = GemsSun(); float3 full_ = sun.color; sun.color *= sunny;
                float3 light = GemsSkyLight(N) + lerp(full_, sun.color, 0.7)   // clear water is lit from the side too: its own colour is never quite in the shade
                              * saturate(dot(N, sun.direction));
                float3 H = normalize(sun.direction + V);
                float NoH = saturate(dot(N, H));
                float sunF = 0.02 + 0.98 * pow(1.0 - saturate(dot(H, V)), 5.0), sharp2 = alpha2 * 1.6, gs = NoH * NoH * (sharp2 - 1.0) + 1.0, wide2 = alpha2 * 10.0, gw = NoH * NoH * (wide2 - 1.0) + 1.0;
                // the sun in the water: a hard core that blinds, and a softer glow round it
                float glint = (min(sharp2 / (PI * gs * gs), 1200.0) + 1.2 * wide2 / (PI * gw * gw)) * 0.6 * sunF * saturate(dot(N, sun.direction)) * _GemsGlare;

                float3 lamps = 0.0, shine = 0.0; Lamps(i.positionWS, N, N0, V, suv, sharp2, lamps, shine); light += lamps;

                // Raised water is thin: the sun shines through it, most when looking towards the sun.
                float through = _GemsCrest * open * saturate(lift * 1.4) * (0.35 + 0.65 * pow(saturate(dot(-V, sun.direction) * 0.5 + 0.5), 3.0));
                float3 body = lerp(_GemsFreshColour, _GemsWaterColour, open) * (light + sun.color * through * float3(0.9, 1.5, 1.3));

                float3 col = (body * cover + behind) * (1.0 - mirror) + env * mirror + shine * saturate(depth / _GemsDepths.w) + sun.color * min(glint * (1.0 + 9.0 * saturate(glint * 1.5)), 90.0) * saturate(depth / _GemsDepths.w) * (over ? 0.4 : 1.0);

                float froth = max(Froth(foam, web), Froth(fresh, webFresh));
                foam = max(foam, fresh); web = max(web, webFresh * fresh);
                froth = lerp(froth, foam * (2.0 - foam) * 0.6, saturate(far / 220.0 - 0.3));   // far away the web is finer than a pixel
                float3 white = 0.82 * (lamps + GemsSkyLight(N0) + sun.color * (0.25 + 0.75 * saturate(dot(normalize(N0 + 0.5 * (N - N0)), sun.direction)))) * (0.78 + 0.22 * web);
                if (_GemsView != 1.0 && _GemsView != 2.0) col = lerp(col, white, froth * 0.93);
                if (over) col = lerp(col, white * (0.55 + 0.3 * thread + 0.45 * curd), torn);

                if (_GemsView == 3.0) return half4(N.xzy * 0.5 + 0.5, 1.0) * edge;
                if (_GemsView == 4.0) return half4(cover.xxx, 1.0) * edge;
                if (_GemsView == 5.0) return half4(env, 1.0) * edge;
                if (_GemsView == 6.0) return half4(froth.xxx, 1.0) * edge;
            #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                col = lerp(unity_FogColor.rgb, col, ComputeFogIntensity(i.rest.z));
            #endif
                return half4(col * edge, edge);
            }
            ENDHLSL
        }

        // The surface from below, only while the camera is near it or under it (GemsWaterLive.cs turns this pass on). Within about 49 degrees of straight up you see out, the
        // whole sky pressed into that window; beyond it the surface is a mirror of the water below.
        Pass
        {
            Name "Under"
            Tags { "LightMode" = "UniversalForwardOnly" }
            ZWrite On ZTest LEqual Cull Front
            HLSLPROGRAM
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma vertex Vert
            #pragma fragment Frag

            float2 OnScreen(float3 p, out float z) { float4 c = TransformWorldToHClip(p); z = c.w; float2 uv = c.xy / max(c.w, 1e-3) * 0.5 + 0.5; if (_ProjectionParams.x < 0.0) uv.y = 1.0 - uv.y; return uv; }
            float Inside(float2 uv) { float2 d = min(uv, 1.0 - uv); return saturate(min(d.x, d.y) * 12.0); }

            float3 _GemsBed;           // the colour of the ground under the water (linear): only for the mirror, where the ground itself is not on the screen
            float Ground(float2 p) { return SAMPLE_TEXTURE2D_LOD(_GemsGround, sampler_GemsGround, GemsUv(p), 0).g; }
            // The ground at p as the light through the water shows it. far: how far the eye's ray has come (m).
            float3 BedLit(float3 p, float far)
            {
                const float d = 0.35; float n = GemsNoise(p.xz * 0.35) * 0.5 + GemsNoise(p.xz * 1.3) * 0.3 + GemsNoise(p.xz * 5.0 + p.y * 3.0) * 0.2;
                float3 N = normalize(float3(Ground(p.xz - float2(d, 0)) - Ground(p.xz + float2(d, 0)), 2.0 * d, Ground(p.xz - float2(0, d)) - Ground(p.xz + float2(0, d))));
                float3 colour = lerp(_GemsBed * (0.87 + 0.26 * n), 0.5 * lerp(float3(0.10, 0.095, 0.09), float3(0.26, 0.24, 0.22), n), smoothstep(0.80, 0.65, N.y)); Light sun = GemsSun();
                return colour * (GemsSkyLight(N) + sun.color * (saturate(dot(N, sun.direction)) * MainLightRealtimeShadow(TransformWorldToShadowCoord(p + N * 0.05))) * GemsCausticLight(p, N, sun.direction, 0.5 + log2(1.0 + 0.15 * far)));
            }

            half4 Frag(Varyings i) : SV_Target
            {
                clip(2.5 - i.more.z); Face f = Surface(i); float3 eye = -f.V, N = normalize(f.N0 * 0.35 + f.N * 0.65), at = i.positionWS;
                if (dot(eye, N) < 0.02) N = normalize(N + eye * (0.02 - dot(eye, N)));
                float3 out_ = refract(eye, -N, 1.33); bool leaves = dot(out_, out_) > 0.5;
                float mirror = leaves ? 0.02 + 0.98 * pow(1.0 - saturate(dot(out_, N)), 5.0) : 1.0;

                float3 sky = 0.0;
                [branch] if (leaves)
                {
                    out_.y = max(out_.y, 0.02); float outside = smoothstep(0.55, 0.95, distance(at.xz, _GemsProbe.xz) / _GemsProbeInfo.x);
                    sky = lerp(SAMPLE_TEXTURECUBE_LOD(_GemsEnv, sampler_GemsEnv, out_, 0).rgb, SAMPLE_TEXTURECUBE_LOD(_GemsSky, sampler_GemsEnv, out_, 0).rgb, outside);
                    float a = LocalShare(at, _GemsLocal[0]), b = LocalShare(at, _GemsLocal[1]);
                    [branch] if (a > 0.0) sky = lerp(sky, SAMPLE_TEXTURECUBE_LOD(_GemsEnv1, sampler_GemsEnv, out_, 0).rgb, a);
                    [branch] if (b > 0.0) sky = lerp(sky, SAMPLE_TEXTURECUBE_LOD(_GemsEnv2, sampler_GemsEnv, out_, 0).rgb, b);
                    // what stands over the water and is on the screen: the thing itself
                    float z; float2 uv = OnScreen(at + out_ * 3.0, z); float there = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                    float3 p = ComputeWorldSpacePosition(uv, SampleSceneDepth(uv), UNITY_MATRIX_I_VP);
                    float shown = Inside(uv) * step(0.0, z) * step(-TransformWorldToView(at).z, there) * smoothstep(0.0, 0.3, p.y - f.level) * step(there, 300.0);
                    sky = lerp(sky, SampleSceneColor(uv), shown);
                    Light sun = GemsSun(); float s = saturate(dot(out_, sun.direction));
                    sky += sun.color * (12.0 * pow(s, 1500.0) + 1.2 * pow(s, 90.0) + 0.25 * pow(s, 12.0)) * (1.0 - shown);
                }
                // the mirror: down the mirrored ray to the ground. What of that ground is on the screen is taken from there; the rest is lit here, with the same caustics, and the
                // one goes over into the other well inside the screen. Past kReach there is only water.
                const float kReach = 18.0; float3 back = reflect(eye, -N); back.y = min(back.y, -0.02); float3 deep = GemsDeepColour(at.y, back), below = deep;
                float go = 0.0, was = 0.0, over = max(at.y - Ground(at.xz), 1e-3), met = 0.0;
                [loop] for (int k = 1; k <= 14; k++)
                {
                    float next = kReach * pow(k / 14.0, 1.5); float3 x = at + back * next; float gap = x.y - Ground(x.xz);
                    if (gap < 0.0) { go = lerp(was, next, over / max(over - gap, 1e-3)); met = 1.0; break; }
                    was = next; over = gap;
                }
                [branch] if (met > 0.0)
                {
                    float3 bed = at + back * go; float bz; float2 buv = OnScreen(bed, bz), rim = min(buv, 1.0 - buv);
                    float hit = LinearEyeDepth(SampleSceneDepth(buv), _ZBufferParams), seen = smoothstep(0.0, 0.22, min(rim.x, rim.y)) * step(0.1, bz) * smoothstep(1.5, 0.3, abs(hit - bz));
                    float3 lit = 0.0; [branch] if (seen < 0.995) lit = BedLit(bed, f.far + go);
                    float3 through = GemsThrough(go); below = lerp(deep, lerp(lit, SampleSceneColor(buv), seen) * through + deep * (1.0 - through), smoothstep(kReach, 0.65 * kReach, go));
                }

                float3 col = lerp(sky, below, mirror);
                float froth = max(Froth(f.foam, f.web), Froth(f.fresh, f.webFresh));
                float3 light = GemsSkyLight(float3(0, 1, 0)) + GemsSun().color;
                col = lerp(col, light * (0.16 + 0.5 * _GemsDeep), froth * 0.8);   // foam from below: the light comes through it, dimmed
                float3 T = GemsThrough(f.far);
                return half4(col * T + GemsLamps(_WorldSpaceCameraPos, eye, f.far, InterleavedGradientNoise(i.positionCS.xy, 0), GetNormalizedScreenSpaceUV(i.positionCS)) + GemsDeepColour(at.y - eye.y * min(f.far, 6.0) * 0.5, eye) * (1.0 - T) + GemsShafts(_WorldSpaceCameraPos, eye, f.far, InterleavedGradientNoise(i.positionCS.xy, 0), f.far, 0.4 * smoothstep(0.72, 0.5, eye.y)), 1);
            }
            ENDHLSL
        }
    }
}
