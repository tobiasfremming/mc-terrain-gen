// Debug look of the unified water field (WaterFieldDebugRenderer), drawn procedurally from the sim's buffers (no
// mesh). Port of the spike's renderer (Shaders/Water/Spike/WaterSimSpike.shader), over a square of columns around
// the viewer (_I0, _J0, _W):
// _Mode 0, surface: one quad per cell-layer between its centre and its +x / +z neighbours' (along the layer links), at
//   floor + depth clamped to the layer's ceiling (the stored depth above a ceiling is pressure head, not water);
//   dry corners sink just under the floor and are clipped by the interpolated wetness, so the terrain cuts the water
//   at the contact line. Quads spanning a drop > _FallDrop are skipped (the curtains draw those).
// _Mode 1, curtains: for each cell-layer face where water leaves over a drop > _FallDrop, a vertical sheet from the
//   upper surface down to the surface (or floor) below, streaked by time of flight.
// Light: layers open to the sky get sun + ambient; cave layers get none of it, only the additional (point / spot)
// lights - the lantern - through WaterPointLights, plus a faint floor so the water is never pure black.
// The DepthNormals pass is the project rule (DepthNormalsOut.hlsl). This shader is transparent, so URP's opaque
// DepthNormals prepass never draws it: the water does not occlude SSAO or the depth texture.
Shader "MarchingCubes/Water/FieldDebug"
{
    Properties
    {
        _Mode ("Mode", Float) = 0
        _Shallow ("Shallow", Color) = (0.25, 0.45, 0.42, 1)
        _Deep ("Deep", Color) = (0.03, 0.12, 0.16, 1)
        _FallDrop ("Fall drop (m)", Float) = 1.5
        _WetDepth ("Drawn from depth (m)", Float) = 0.01
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        #define WF_NONE 0xffffffffu

        StructuredBuffer<float> _Floor;
        StructuredBuffer<float> _Ceil;
        StructuredBuffer<uint> _Flags;      // 1 valid, 2 drain, 4 open sky
        StructuredBuffer<uint> _Links;      // per direction (+x, -x, +z, -z) the neighbour column's layer, 8 bits; 255 none
        StructuredBuffer<float> _Depth;
        StructuredBuffer<float4> _Flux;     // outflow m^3/s per direction
        StructuredBuffer<float2> _Vel;
        uint _N, _L, _I0, _J0, _W;
        float _Cell, _Mode, _FallDrop, _WetDepth;
        float3 _Origin;
        float4 _Shallow, _Deep;

        static const int2 WF_OFF[4] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };

        uint WFNb(uint idx, uint dir)
        {
            if (idx == WF_NONE) return WF_NONE;
            uint l = (_Links[idx] >> (dir * 8)) & 255u;
            if (l == 255u) return WF_NONE;
            uint col = idx / _L;
            int2 p = int2(col % _N, col / _N) + WF_OFF[dir];
            if (p.x < 0 || p.y < 0 || p.x >= (int)_N || p.y >= (int)_N) return WF_NONE;
            return ((uint)p.y * _N + (uint)p.x) * _L + l;
        }
        float2 WFCellXZ(uint idx) { uint col = idx / _L; return (float2(col % _N, col / _N) + 0.5) * _Cell + _Origin.xz; }
        // drawn depth: stored depth clamped to the layer's height (floor..ceiling)
        float WFDepth(uint idx) { return clamp(_Depth[idx], 0, max(_Ceil[idx] - _Floor[idx], 0)); }
        float WFSurface(uint idx) { return _Floor[idx] + WFDepth(idx); }
        float WFRand(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

        // Cell-layer q of the drawn square (q = local column * _L + layer), or WF_NONE off the grid.
        uint WFCellOf(uint q)
        {
            uint c = q / _L, l = q % _L;
            uint i = _I0 + c % _W, j = _J0 + c / _W;
            if (i >= _N || j >= _N) return WF_NONE;
            return (j * _N + i) * _L + l;
        }

        struct WFVertex
        {
            bool live;
            float3 positionWS;
            float4 data;   // wet, depth, speed, sky
            float2 fall;   // curtain: along-edge u, fallen distance
        };

        WFVertex WFBuild(uint vid)
        {
            WFVertex o = (WFVertex)0;
            uint q = vid / 6, c = vid % 6;
            static const uint CORNER[6] = { 0, 1, 2, 2, 1, 3 };
            uint corner = CORNER[c];
            if (_Mode < 0.5)
            {
                uint id = WFCellOf(q);
                if (id == WF_NONE || (_Flags[id] & 1u) == 0) return o;
                uint c1 = WFNb(id, 0), c2 = WFNb(id, 2);
                uint c3 = c1 != WF_NONE ? WFNb(c1, 2) : WFNb(c2, 0);
                uint cs[4] = { id, c1, c2, c3 };
                float hmin = 1e9, hmax = -1e9; int wet = 0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    if (cs[k] == WF_NONE) return o;
                    float d = WFDepth(cs[k]);
                    if (d > _WetDepth) { float h = _Floor[cs[k]] + d; hmin = min(hmin, h); hmax = max(hmax, h); wet++; }
                }
                if (wet == 0 || hmax - hmin > _FallDrop) return o;
                uint me = cs[corner];
                float dm = WFDepth(me);
                float2 xz = WFCellXZ(me);
                float y = dm > _WetDepth ? _Floor[me] + dm : min(_Floor[me] - 0.05, hmin);
                o.positionWS = float3(xz.x, y, xz.y);
                o.data = float4(dm > _WetDepth ? 1 : 0, dm, length(_Vel[me]), (_Flags[me] & 4u) ? 1 : 0);
            }
            else
            {
                uint id = WFCellOf(q >> 2), dir = q & 3;
                if (id == WF_NONE || (_Flags[id] & 1u) == 0) return o;
                float4 fx = _Flux[id];
                float f = dir == 0 ? fx.x : dir == 1 ? fx.y : dir == 2 ? fx.z : fx.w;
                if (f < 0.002) return o;
                uint n = WFNb(id, dir);
                if (n == WF_NONE) return o;
                float top = WFSurface(id);
                float bot = WFSurface(n);
                if (top - bot < _FallDrop) return o;
                float2 xz = WFCellXZ(id) + float2(WF_OFF[dir]) * 0.5 * _Cell;
                float2 side = float2(-WF_OFF[dir].y, WF_OFF[dir].x) * 0.5 * _Cell;
                float u = (corner & 1) ? 1 : -1;
                bool lo = corner >= 2;
                // the sheet leans out a little with the flow speed (a cheap nod to the ballistic arc)
                float v0 = f / max(_Cell * max(WFDepth(id), 0.03), 1e-3);
                float drop = top - bot;
                float tFall = sqrt(2 * drop / 9.81);
                float2 lean = lo ? float2(WF_OFF[dir]) * min(v0 * tFall, 0.45 * _Cell) : 0;
                float2 p = xz + side * u + lean;
                o.positionWS = float3(p.x, lo ? bot : top, p.y);
                o.data = float4(1, saturate(f / (_Cell * 0.3)), v0, (_Flags[id] & 4u) ? 1 : 0);
                o.fall = float2(u * 0.5 + 0.5 + dot(xz, 0.37), lo ? drop : 0);
            }
            o.live = true;
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WaterLight.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 data : TEXCOORD1;
                float2 fall : TEXCOORD2;
            };

            Varyings Vert(uint vid : SV_VertexID)
            {
                Varyings o = (Varyings)0;
                WFVertex v = WFBuild(vid);
                if (!v.live) { o.positionCS = float4(0, 0, -2, 1); return o; }
                o.positionWS = v.positionWS;
                o.data = v.data;
                o.fall = v.fall;
                o.positionCS = TransformWorldToHClip(v.positionWS);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float sky = i.data.w > 0.5 ? 1 : 0;
                float3 V = normalize(GetCameraPositionWS() - i.positionWS);
                float2 suv = i.positionCS.xy / _ScaledScreenParams.xy;
                float3 col; float alpha;
                Light sun = WaterSun(i.positionWS);
                if (_Mode < 0.5)
                {
                    clip(i.data.x - 0.5);
                    float3 N = normalize(cross(ddy(i.positionWS), ddx(i.positionWS)));
                    if (N.y < 0) N = -N;
                    float depth = i.data.y, speed = i.data.z;
                    float3 water = lerp(_Shallow.rgb, _Deep.rgb, saturate(depth / 2.5));
                    float foam = saturate((speed - 1.2) / 2.5) * (0.6 + 0.4 * WFRand(floor(i.positionWS.xz * 3)));
                    float3 lit = sky * (sun.color * saturate(dot(N, sun.direction)) * 0.6 + SampleSH(N) * 0.8);
                    float3 spec = 0, ins = 0;
                    WaterPointLights(i.positionWS, N, float3(0, 1, 0), V, suv, 0.15, spec, ins);
                    float3 H = normalize(sun.direction + V);
                    spec += sky * sun.color * pow(saturate(dot(N, H)), 200) * 2;
                    float3 baseLit = lit + ins * 0.6 + (1 - sky) * 0.02;
                    col = lerp(water, 0.9, foam) * baseLit + spec;
                    alpha = lerp(0.45, 0.92, saturate(depth / 1.5));
                    alpha = max(alpha, foam);
                }
                else
                {
                    float streak = WFRand(float2(floor(i.fall.x * 9), 0));
                    float t = i.fall.y;
                    float s = frac(sqrt(max(t, 0) * 0.6) * 1.5 - _Time.y * 1.7 + streak);
                    float band = smoothstep(0.0, 0.25, s) * smoothstep(1.0, 0.6, s);
                    float white = saturate(0.45 + 0.35 * band + 0.15 * t / 10);
                    float3 spec = 0, ins = 0;
                    WaterPointLights(i.positionWS, V, V, V, suv, 0.4, spec, ins);
                    float3 lit = sky * (sun.color * 0.5 + SampleSH(float3(0, 1, 0)) * 0.8) + ins * 0.7 + (1 - sky) * 0.02;
                    col = lerp(_Shallow.rgb, 1, white) * lit;
                    alpha = saturate(i.data.y * (0.35 + 0.5 * band) + 0.15);
                }
                return half4(col, alpha);
            }
            ENDHLSL
        }

        // Project rule: every shader has a DepthNormals pass (see DepthNormalsOut.hlsl). Transparent queue: URP's
        // opaque prepass skips it, so in practice it never draws.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../../DepthNormalsOut.hlsl"

            struct DNVaryings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float wet : TEXCOORD1; };

            DNVaryings DNVert(uint vid : SV_VertexID)
            {
                DNVaryings o = (DNVaryings)0;
                WFVertex v = WFBuild(vid);
                if (!v.live) { o.positionCS = float4(0, 0, -2, 1); return o; }
                o.positionWS = v.positionWS;
                o.wet = v.data.x;
                o.positionCS = TransformWorldToHClip(v.positionWS);
                return o;
            }

            half4 DNFrag(DNVaryings i) : SV_Target
            {
                clip(i.wet - 0.5);
                float3 N = normalize(cross(ddy(i.positionWS), ddx(i.positionWS)));
                if (N.y < 0) N = -N;
                return MC_DepthNormalsOut(N);
            }
            ENDHLSL
        }
    }
}
