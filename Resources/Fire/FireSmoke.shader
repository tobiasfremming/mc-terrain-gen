// The smoke columns, sparks and far flames (Scripts/Fire/FireSmokeDraw.cs). 0: the columns into a small picture, all pieces a ray meets at once, and the fluids' picture among them. 1: that picture laid over the
// scene, keeping to the edges in depth. 2: sparks. 3: flames too far off for a fluid. 4: the smoke fluid of a near fire. 5: an explosion's fluid. 6, 7: its shock, over a copy of the picture. 8: the dust that covers its crater. 9: dust that its shock throws up, before all smoke.
Shader "Hidden/Marching Cubes/Fire Smoke"
{
    HLSLINCLUDE
    #pragma target 5.0
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "../../Shaders/Sky/SkyAir.hlsl"
    #include "../../Shaders/Sky/SkyFog.hlsl"
    #include "FireSmoke.hlsl"
    Texture2D<float> _FireDepth; float4 _DepthParams, _RayO, _RayX, _RayY, _SmokeEye, _SmokeScreen; float4x4 _SmokeViewProj; uint _First;     // eye: xyz, w one pixel at 1 m; screen: size, pixels a ray
    float4 Clip(float3 p)
    {
        float4 c = mul(_SmokeViewProj, float4(p, 1.0)); 
    #if UNITY_UV_STARTS_AT_TOP
        c.y = -c.y;
    #endif
        c.z = 0.5 * c.w; return c;       // cut off by neither plane, only at the eye itself; depth is looked up by hand. (Not max(w, 0): a face that reaches behind the eye would then end 3 m before it, in a straight line.)
    }
    // What the fluids draw first, in a picture of their own: light, what is left behind it; and how far off it is, by how much it hides.
    struct Layer { float4 c : SV_Target0; float4 at : SV_Target1; };
    Layer Lay(float4 c, float where) { Layer o; o.c = c; o.at = float4(min(where, 4000.0) * (1.0 - c.a), 0.0, 0.0, c.a); return o; }
    float EyeDepth(int2 at) { float d = _FireDepth[clamp(at, 0, (int2)_SmokeScreen.xy - 1)]; return d == _DepthParams.w ? 1e6 : 1.0 / max(1e-7, _DepthParams.x * d + _DepthParams.y); }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Smoke" Cull Off ZWrite Off ZTest Always Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            // One square of the small picture at a time, with the pieces of columns that may be seen in it, whatever their order (SmokeAll). Tiles: x | y << 16, first in _Order << 8 | how many.
            StructuredBuffer<uint2> _Tiles; Texture2D<float4> _SmokeLayer; Texture2D<float> _SmokeLayerAt; float4 _SmokeTile;       // a square in rays, 1 when there are fluids in this picture, m from and to where
            struct V { float4 pos : SV_POSITION; nointerpolation uint2 list : P; };
            V Vert(uint id : SV_VertexID, uint n : SV_InstanceID)
            {
                static const float2 quad[6] = { float2(0, 0), float2(1, 0), float2(1, 1), float2(0, 0), float2(1, 1), float2(0, 1) };
                V o; uint2 tile = _Tiles[_First + n]; float2 size = ceil(_SmokeScreen.xy / _SmokeScreen.z), p = min((float2(tile.x & 0xFFFFu, tile.x >> 16) + quad[id]) * _SmokeTile.x, size) / size; o.pos = float4(p.x * 2.0 - 1.0, 1.0 - 2.0 * p.y, 0.5, 1.0); o.list = uint2(tile.y >> 8, tile.y & 255u); return o;
            }
            float4 Frag(V i) : SV_Target
            {
                int2 id = (int2)i.pos.xy; float4 layer = float4(0.0, 0.0, 0.0, 1.0); float layerAt = 1e6; [branch] if (_SmokeTile.y > 0.0) { layer = _SmokeLayer[id]; float w = 1.0 - layer.a; if (w > 1e-3) layerAt = _SmokeLayerAt[id] / w; } if (i.list.y == 0u) return layer;
                float2 full = min(id * _SmokeScreen.z + floor(_SmokeScreen.z * 0.5), _SmokeScreen.xy - 1.0); float3 v = _RayO.xyz + _RayX.xyz * (full.x + 0.5) + _RayY.xyz * (full.y + 0.5), laid; float speed = length(v), where, hides;
                float4 c = SmokeAll(_SmokeEye.xyz, v, _SmokeTile.z / speed, min(EyeDepth((int2)full), _SmokeTile.w / speed), SmokeStart(id), _SmokeEye.w, i.list.x, i.list.y, layer, layerAt, laid, hides, where); if (c.a >= 1.0 && c.r <= 0.0 && laid.r <= 0.0) discard;
                [branch] if (hides > 0.0) { float3 p = _SmokeEye.xyz + v * where, haze = SkyApplyAirFrom(0.0, _SmokeEye.xyz, p), T = SkyApplyAirFrom(1.0, _SmokeEye.xyz, p) - haze; c.rgb = c.rgb * T + haze * hides; [branch] if (_SkyFogOn.x > 0.5) { float4 fog = SkyFogAt((full + 0.5) / _SmokeScreen.xy, where); c.rgb = c.rgb * fog.a + fog.rgb * hides; } }
                return float4(c.rgb + laid, c.a);
            }
            ENDHLSL
        }
        Pass
        {
            Name "Smoke, laid over" Cull Off ZWrite Off ZTest Always Blend One SrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D<float4> _SmokeTex;
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.5, 1.0); }
            float4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                // sixteen rays with smooth weights: those of every second ray add up to a half wherever the pixel lies, so the four starts of SmokeStart even out
                int2 at = (int2)pos.xy, size = (int2)ceil(_SmokeScreen.xy / _SmokeScreen.z); float s = _SmokeScreen.z; float2 q = (at - floor(s * 0.5)) / s; int2 b = (int2)floor(q); float2 f = q - b, g = 1.0 - f; float4 got[16]; float least = 1.0;
                float2 w[4] = { 0.25 * g * g, 0.25 + 0.25 * g * g + 0.5 * f * g, 0.25 + 0.25 * f * f + 0.5 * f * g, 0.25 * f * f };
                [unroll] for (int j = 0; j < 16; j++) { got[j] = _SmokeTex[clamp(b + int2(j % 4, j / 4) - 1, 0, size - 1)]; least = min(least, got[j].a); } [branch] if (least > 0.9995) discard;
                float z = EyeDepth(at), all = 0.0; float4 sum = 0.0;
                [unroll] for (int i = 0; i < 16; i++)
                {
                    int2 c = int2(i % 4, i / 4), k = clamp(b + c - 1, 0, size - 1); float to = EyeDepth((int2)min(k * s + floor(s * 0.5), _SmokeScreen.xy - 1.0)), share = w[c.x].x * w[c.y].y;
                    // rays that ended elsewhere in depth do not count
                    share *= exp(-12.0 * abs(to - z) / (min(z, to) + 0.05)) + 1e-3; sum += share * got[i]; all += share;
                }
                sum /= max(all, 1e-6); if (sum.a > 0.9995) discard; return sum;
            }
            ENDHLSL
        }
        Pass
        {
            Name "Sparks" Cull Off ZWrite Off ZTest Always Blend One One, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "FireSparks.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "Far flames" Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #define FAR_FLAME
            #include "FireSparks.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "Smoke fluid" Cull Off ZWrite Off ZTest Always Blend One SrcAlpha, Zero SrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "FireRiseLook.hlsl"
            struct V { float4 pos : SV_POSITION; float3 T : T; float3 haze : H; };
            V Vert(uint id : SV_VertexID)
            {
                static const float2 quad[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
                V o; uint f = id / 6u, axis = f >> 1u; float2 q = quad[id % 6u]; float w = f & 1u ? 1.0 : -1.0; float3 c = axis == 0u ? float3(q, w) : axis == 1u ? float3(w, q) : float3(q.x, w, q.y), h = 0.5 * _RiseBox.xyz, mid = _RiseAt.xyz + _RiseX.xyz * h.x + _RiseY.xyz * h.y + _RiseZ.xyz * h.z;
                float3 p = mid + _RiseX.xyz * (c.x * h.x) + _RiseY.xyz * (c.y * h.y) + _RiseZ.xyz * (c.z * h.z), normal = (axis == 0u ? _RiseZ.xyz : axis == 1u ? _RiseX.xyz : _RiseY.xyz) * w; float far_ = axis == 0u ? h.z : axis == 1u ? h.x : h.y;
                // only the far side of the box: every ray once, also from inside
                o.pos = dot(normal, mid + normal * far_ - _SmokeEye.xyz) <= 0.0 ? float4(2.0, 2.0, 0.5, 1.0) : Clip(p); o.haze = SkyApplyAirFrom(0.0, _SmokeEye.xyz, mid); o.T = SkyApplyAirFrom(1.0, _SmokeEye.xyz, mid) - o.haze; return o;
            }
            Layer Frag(V i)
            {
                int2 id = (int2)i.pos.xy; float2 full = min(id * _SmokeScreen.z + floor(_SmokeScreen.z * 0.5), _SmokeScreen.xy - 1.0); float3 v = _RayO.xyz + _RayX.xyz * (full.x + 0.5) + _RayY.xyz * (full.y + 0.5); float jitter = SmokeStart(id), where;
                float4 c = RiseMarch(_SmokeEye.xyz, v, EyeDepth((int2)full), jitter, _SmokeEye.w, where); float hides = 1.0 - c.a; if (hides <= 0.0) discard; c.rgb = c.rgb * i.T + i.haze * hides;
                [branch] if (_SkyFogOn.x > 0.5) { float4 fog = SkyFogAt((full + 0.5) / _SmokeScreen.xy, where); c.rgb = c.rgb * fog.a + fog.rgb * hides; }
                return Lay(c, where);
            }
            ENDHLSL
        }
        Pass
        {
            Name "Explosion" Cull Off ZWrite Off ZTest Always Blend One SrcAlpha, Zero SrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "BlastLook.hlsl"
            struct V { float4 pos : SV_POSITION; float3 T : T; float3 haze : H; };
            V Vert(uint id : SV_VertexID)
            {
                static const float2 quad[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
                V o; uint f = id / 6u, axis = f >> 1u; float2 q = quad[id % 6u]; float w = f & 1u ? 1.0 : -1.0; float3 c = axis == 0u ? float3(q, w) : axis == 1u ? float3(w, q) : float3(q.x, w, q.y), h = 0.5 * _BSize.xyz * _BWorld.w, mid = _BWorld.xyz + _BCorner.xyz * _BWorld.w + BlastToAir(h);
                float3 p = mid + BlastToAir(c * h), normal = BlastToAir((axis == 0u ? float3(0, 0, 1) : axis == 1u ? float3(1, 0, 0) : float3(0, 1, 0)) * w); float far_ = axis == 0u ? h.z : axis == 1u ? h.x : h.y;
                // only the far side of the box: every ray once, also from inside
                o.pos = dot(normal, mid + normal * far_ - _SmokeEye.xyz) <= 0.0 ? float4(2.0, 2.0, 0.5, 1.0) : Clip(p); o.haze = SkyApplyAirFrom(0.0, _SmokeEye.xyz, mid); o.T = SkyApplyAirFrom(1.0, _SmokeEye.xyz, mid) - o.haze; return o;
            }
            Layer Frag(V i)
            {
                int2 id = (int2)i.pos.xy; float2 full = min(id * _SmokeScreen.z + floor(_SmokeScreen.z * 0.5), _SmokeScreen.xy - 1.0); float3 v = _RayO.xyz + _RayX.xyz * (full.x + 0.5) + _RayY.xyz * (full.y + 0.5); float jitter = SmokeStart(id), where;
                float4 c = BlastMarch(_SmokeEye.xyz, v, EyeDepth((int2)full), jitter, _SmokeEye.w, where); float hides = 1.0 - c.a; if (hides <= 0.0 && c.r <= 0.0) discard; c.rgb = c.rgb * i.T + i.haze * hides;
                [branch] if (_SkyFogOn.x > 0.5) { float4 fog = SkyFogAt((full + 0.5) / _SmokeScreen.xy, where); c.rgb = c.rgb * fog.a + fog.rgb * hides; }
                return Lay(c, where);
            }
            ENDHLSL
        }
        Pass
        {
            Name "Shock, copy" Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D<float4> _ShockScene;
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.5, 1.0); }
            float4 Frag(float4 pos : SV_POSITION) : SV_Target { return _ShockScene[(int2)pos.xy]; }
            ENDHLSL
        }
        Pass
        {
            Name "Shock" Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D<float4> _ShockScene; SamplerState shock_linear_clamp_sampler; int _Shocks;
            float4 _Shock[6], _Shock2[6];       // middle, radius (m) | the blast's L, ripple 0..1, height of the ground, s since the bang
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.5, 1.0); }
            float4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                float3 v = _RayO.xyz + _RayX.xyz * pos.x + _RayY.xyz * pos.y; float z = EyeDepth((int2)pos.xy), speed = length(v); float2 aside = 0.0; float rim = 0.0;
                [loop] for (int i = 0; i < _Shocks; i++)
                {
                    // the shell shows where one looks along it
                    float3 to = _Shock[i].xyz - _SmokeEye.xyz; float r = _Shock[i].w, L = _Shock2[i].x, near = dot(to, v) / (speed * speed); float3 off = to - v * near; float b = length(off), wide = 0.30 * L + 0.035 * r, x = (b - r) / wide;
                    [branch] if (_Shock2[i].y > 0.0 && near > 0.0 && near < z && x > -4.0 && x < 1.5)
                    {
                        float bump = (x < 0.0 ? exp(1.1 * x) : exp(-6.0 * x * x)) * _Shock2[i].y; float2 way = -float2(dot(off, _RayX.xyz) / dot(_RayX.xyz, _RayX.xyz), dot(off, _RayY.xyz) / dot(_RayY.xyz, _RayY.xyz)); way *= rsqrt(max(dot(way, way), 1e-8));
                        aside += way * (bump * min(0.10 * wide / (near * _SmokeEye.w), 0.025 * _SmokeScreen.y)); rim += bump * exp(-14.0 * x * x);
                    }
                }
                float2 at = (pos.xy + aside) / _SmokeScreen.xy; float4 c = _ShockScene.SampleLevel(shock_linear_clamp_sampler, at, 0.0); c.rgb *= 1.0 + 0.10 * min(rim, 1.0); return c;
            }
            ENDHLSL
        }
        Pass
        {
            // Thick at once: the ground under a blast stands for some frames before its hole is there. A flat heap, lying along the slope, thick in the middle and nothing at its rim; how much of it a ray meets is
            // worked out, not marched, so it cannot show steps.
            Name "Explosion, dust over the hole" Cull Off ZWrite Off ZTest Always Blend One SrcAlpha, Zero SrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 _VeilAt, _VeilUp, _VeilHow, _VeilDust;       // middle on the ground, radius | the ground's normal, height | thickness, fire's light, size of the lumps (1/m), s since the bang | colour
            struct V { float4 pos : SV_POSITION; float3 T : T; float3 haze : H; };
            V Vert(uint id : SV_VertexID)
            {
                static const float2 quad[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
                V o; uint f = id / 6u, axis = f >> 1u; float2 q = quad[id % 6u]; float w = f & 1u ? 1.0 : -1.0; float3 c = axis == 0u ? float3(q, w) : axis == 1u ? float3(w, q) : float3(q.x, w, q.y), normal = (axis == 0u ? float3(0, 0, 1) : axis == 1u ? float3(1, 0, 0) : float3(0, 1, 0)) * w;
                // only the far side of the box: every ray once, also from inside
                o.pos = dot(normal, _VeilAt.xyz + normal * _VeilAt.w - _SmokeEye.xyz) <= 0.0 ? float4(2.0, 2.0, 0.5, 1.0) : Clip(_VeilAt.xyz + c * _VeilAt.w); o.haze = SkyApplyAirFrom(0.0, _SmokeEye.xyz, _VeilAt.xyz); o.T = SkyApplyAirFrom(1.0, _SmokeEye.xyz, _VeilAt.xyz) - o.haze; return o;
            }
            float3 Round(float3 p) { float h = dot(p, _VeilUp.xyz); return (p - h * _VeilUp.xyz) / _VeilAt.w + h / _VeilUp.w * _VeilUp.xyz; }
            Layer Frag(V i)
            {
                int2 id = (int2)i.pos.xy; float2 full = min(id * _SmokeScreen.z + floor(_SmokeScreen.z * 0.5), _SmokeScreen.xy - 1.0); float3 v = _RayO.xyz + _RayX.xyz * (full.x + 0.5) + _RayY.xyz * (full.y + 0.5), o = Round(_SmokeEye.xyz - _VeilAt.xyz), d = Round(v);
                float A = max(dot(d, d), 1e-12), mid = -dot(o, d) / A; float3 near = o + mid * d; float q = 1.0 - dot(near, near); if (q <= 0.0) discard; float half_ = sqrt(q / A), x0 = max(-half_, -mid), x1 = min(half_, EyeDepth((int2)full) - mid); if (x1 <= x0) discard;
                float met = (q * (x1 - x0) - A * (x1 * x1 * x1 - x0 * x0 * x0) / 3.0) * sqrt(A), where = mid + x0 + 0.3 * (x1 - x0); float3 u = o + d * where, p = _SmokeEye.xyz + v * where; float size = _VeilHow.z, up = _VeilHow.w * 0.9;
                float n = 0.62 * _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, p * size - float3(0.0, up * 0.35, 0.0), 0.0).x + 0.42 * _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, p * size * 2.9 - float3(0.0, up * 0.6, 0.0), 0.0).x, rim = dot(u, u);
                // ragged towards the rim only
                met *= lerp(1.0, saturate(3.2 * n - 0.9), smoothstep(0.45, 0.95, max(rim, 1.0 - q))); float hides = 1.0 - exp(-max(0.0, met) * _VeilHow.x); if (hides <= 0.002) discard; float fold = saturate(0.25 + 1.3 * n);
                float3 E = _SmokeSun.rgb * (0.55 * saturate(_SmokeSunTo.y + 0.2) * fold) + lerp(_SmokeGround.rgb, _SmokeSky.rgb, 0.7) * (0.35 + 0.55 * fold) + float3(1.0, 0.36, 0.09) * (_VeilHow.y * exp(-2.0 * dot(u, u)) * (0.4 + 0.6 * fold));
                float4 c = float4(_VeilDust.rgb * E * hides * i.T + i.haze * hides, 1.0 - hides); [branch] if (_SkyFogOn.x > 0.5) { float4 fog = SkyFogAt((full + 0.5) / _SmokeScreen.xy, where); c.rgb = c.rgb * fog.a + fog.rgb * hides; }
                return Lay(c, where);
            }
            ENDHLSL
        }
        Pass
        {
            // Before all smoke, which then lies over it: laid over the finished picture it would leave out whatever stands behind the smoke and does not face up, as a pale patch.
            Name "Shock, dust on the ground" Cull Off ZWrite Off ZTest Always Blend One SrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            int _Shocks; float4 _Shock[6], _Shock2[6], _Shock3[6];       // as above; the third: dust's colour, how much
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.5, 1.0); }
            float4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                float3 v = _RayO.xyz + _RayX.xyz * pos.x + _RayY.xyz * pos.y; float z = EyeDepth((int2)pos.xy); float3 p = _SmokeEye.xyz + v * z, up = cross(ddy(p), ddx(p)); up = abs(normalize(up + 1e-12)); float3 dust = 0.0; float veil = 0.0;
                [loop] for (int i = 0; i < _Shocks; i++)
                {
                    float L = _Shock2[i].x;
                    // by when the wave came past
                    float3 g = p - _Shock[i].xyz; float far_ = length(g.xz), since = _Shock2[i].w - max(0.0, far_ - 0.8 * L) / 170.0;
                    [branch] if (_Shock3[i].w > 0.0 && since > 0.0 && z < 1e5 && far_ < 10.0 * L && abs(p.y - _Shock2[i].z) < 2.5 * L)
                    {
                        float a = _Shock3[i].w * min(1.0, since * 30.0) * exp(-since * 3.0) * exp(-far_ / (4.0 * L)) * smoothstep(0.5, 0.8, up.y), n = _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, float3(p.x, since * 0.6 * L, p.z) * (0.55 / max(L, 0.7)), 0.0).x * 0.6 + _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, float3(p.x, since, p.z) * (1.9 / max(L, 0.7)), 0.0).x * 0.5;
                        a = saturate(a * (0.3 + 1.3 * n)); dust += (1.0 - veil) * a * _Shock3[i].rgb; veil += (1.0 - veil) * a;
                    }
                }
                if (veil < 0.002) discard; return float4(dust * (_SmokeSun.rgb * (0.55 * saturate(_SmokeSunTo.y + 0.2)) + 0.8 * _SmokeSky.rgb), 1.0 - veil);
            }
            ENDHLSL
        }
    }
}