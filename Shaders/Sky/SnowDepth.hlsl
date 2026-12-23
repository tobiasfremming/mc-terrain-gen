// How deep the snow lies at a place, for whoever only needs to know that: vertex shaders, the grass's compute. SkyWet.hlsl (its look) includes this.
// No sampler, own names only; everything set by Scripts/Snow. Without snow _SnowHere.w is 0: ask that first.
// SandTerrain and the rocks compile this file: a change here costs minutes.
#ifndef MC_SNOW_DEPTH_INCLUDED
#define MC_SNOW_DEPTH_INCLUDED

float4 _SnowHere;    // at the camera: x snow on the ground (cm), y world y it is meant for, z how much more of it a metre higher (share), w 0 = no snow far and wide
float4 _SnowLook;    // x softness of its light 0..1, y sparkle, z how much it melts 0..1, w depth (cm) at which it has closed over soil and stone
float4 _SnowSun;     // xyz where the sun stands at noon: that side melts first; w how much grass and shrubs glitter 0..1
float4 _SnowArea;    // of _SnowMap: texel = world xz * z + xy, w 0 = as at the camera everywhere
#ifdef SNOW_TERRAIN_LEAN
Texture2D<float2> _SnowMap;     // x cm, y world y it is meant for; 64 x 64
#else
Texture2D<float2> _SnowMap;     // x cm, y world y it is meant for; 64 x 64. Under it, from row 64 on, the snow the wind has laid (_SnowLandAt)
float4 _SnowLandAt;  // 256 x 256 of them, x how much of the snow lies there (1: as it fell): texel = world xz * z + xy, w 0 = none. Then 256 x 256 of four times the size round the same middle
#endif

float4 _SnowField;   // the soft surface round the viewer (Shaders/Snow/SnowField.hlsl): x texel (m), y texels a side, z 1 / (x * y), w 1 = there is one
float4 _SnowFieldAt; // xz the viewer, y how far that surface reaches (m), w over how many of them it goes over into the ground
float4 _SnowFar;     // further off the ground itself is raised by the snow: x at most (m; 0: not at all); y the angle of a pixel (0: not known)

float4 _SnowTrailAt; // trails further off than the soft surface: x texels a metre, y texels a side, z what is left of them 0..1, w how far they are kept (m; 0: none)
Texture2D<float> _SnowTrail;    // how much of the snow there is trodden; repeats over the world
#ifndef SNOW_TERRAIN_LEAN

float SnowLandAt(float2 q, int row)
{
    q = clamp(q, 0.0, 254.999); float2 f = frac(q); int3 i = int3((int2)q + int2(0, row), 0);
    return lerp(lerp(_SnowMap.Load(i).x, _SnowMap.Load(i, int2(1, 0)).x, f.x), lerp(_SnowMap.Load(i, int2(0, 1)).x, _SnowMap.Load(i, int2(1, 1)).x, f.x), f.y);
}
// How much of the snow the wind has left at a place, or brought there; 1 where nobody knows
float SnowLand(float2 xz)
{
    float share = 1.0;
    [branch] if (_SnowLandAt.w > 0.0)
    {
        float2 q = xz * _SnowLandAt.z + _SnowLandAt.xy, m = q - 127.5; float at = max(abs(m.x), abs(m.y)), far = smoothstep(100.0, 124.0, at), gone = smoothstep(400.0, 500.0, at);
        [branch] if (far < 1.0) share = SnowLandAt(q, 64);
        [branch] if (far > 0.0 && gone < 1.0) share = lerp(share, SnowLandAt(m * 0.25 + 127.5, 320), far);
        share = lerp(share, 1.0, gone);
    }
    return share;
}
#endif

// cm on level ground, seen from the eye the globals are meant for
float SkySnowDepth(float3 positionWS, float2 eye)
{
    float2 s = _SnowHere.xy;
    [branch] if (_SnowArea.w > 0.0)
    {
        float far = smoothstep(500.0, 3000.0, distance(eye, positionWS.xz)) * _SnowArea.w;
        [branch] if (far > 0.0)
        {
            float2 q = clamp(positionWS.xz * _SnowArea.z + _SnowArea.xy, 0.0, 62.999), f = frac(q);
            int3 i = int3((int2)q, 0);
            s = lerp(s, lerp(lerp(_SnowMap.Load(i), _SnowMap.Load(i, int2(1, 0)), f.x), lerp(_SnowMap.Load(i, int2(0, 1)), _SnowMap.Load(i, int2(1, 1)), f.x), f.y), far);
        }
    }
#ifdef SNOW_TERRAIN_LEAN
    return s.x * clamp(1.0 + (positionWS.y - s.y) * _SnowHere.z, 0.0, 2.5);     // the valley floor is green while the slope above is white
#else
    return s.x * clamp(1.0 + (positionWS.y - s.y) * _SnowHere.z, 0.0, 2.5) * SnowLand(positionWS.xz);     // the valley floor is green while the slope above is white
#endif
}

// 1 round the viewer, where the soft surface is, 0 further off
float SnowFieldNear(float2 xz)
{
    float near = 0.0;
    [branch] if (_SnowField.w > 0.0) near = smoothstep(_SnowFieldAt.y, _SnowFieldAt.y - _SnowFieldAt.w, distance(xz, _SnowFieldAt.xz));
    return near;
}

// The snow as a layer with a height (m), for a depth in cm: from where it has closed over the ground.
float SnowLayer(float cm) { return min(0.01 * cm, _SnowFar.x) * smoothstep(0.6, 1.6, cm / max(_SnowLook.w, 0.1)); }
// How far the ground is raised (m), straight up. Of the place alone, so chunks and LODs that share a vertex still do. Round the viewer nothing: there the soft surface lies on it.
float SnowRaise(float3 positionWS, float2 eye)
{
    float up = 0.0;
    [branch] if (_SnowHere.w > 0.0 && _SnowFar.x > 0.0) up = SnowLayer(SkySnowDepth(positionWS, eye)) * (1.0 - SnowFieldNear(positionWS.xz));
    return up;
}
#ifndef SNOW_TERRAIN_LEAN

// How white a thin thing is that lies level, g the pattern 0..1
float SkySnowThinShare(float cm, float g) { float x = cm / (cm + 0.7 * _SnowLook.w); return x * (1.0 + 0.004 * cm) * (1.0 + (1.0 - x) * (1.1 - 2.6 * g)) - _SnowLook.z * 0.4 * g; }
#endif

int2 SnowWrap(int2 t, int n) { return (int2)((uint2)(t + n * 4096) % (uint)n); }     // world texel -> texel

// 0..1 trodden; one load
float SnowTrailOnce(float2 xz, float2 eye)
{
    float v = 0.0;
    [branch] if (_SnowTrailAt.w > 0.0) v = _SnowTrail.Load(int3(SnowWrap((int2)floor(xz * _SnowTrailAt.x), (int)_SnowTrailAt.y), 0)) * _SnowTrailAt.z * saturate(5.0 - 5.0 * distance(xz, eye) / _SnowTrailAt.w);
    return v;
}
// smooth: four
float SnowTrail(float2 xz, float2 eye)
{
    float v = 0.0;
    [branch] if (_SnowTrailAt.w > 0.0)
    {
        float k = saturate(5.0 - 5.0 * distance(xz, eye) / _SnowTrailAt.w);
        [branch] if (k > 0.0)
        {
            int n = (int)_SnowTrailAt.y; float2 q = xz * _SnowTrailAt.x - 0.5, c = floor(q), f = q - c;
            int2 a = SnowWrap((int2)c, n), b = a + 1; b -= n * (b >= n);
            v = lerp(lerp(_SnowTrail.Load(int3(a, 0)), _SnowTrail.Load(int3(b.x, a.y, 0)), f.x), lerp(_SnowTrail.Load(int3(a.x, b.y, 0)), _SnowTrail.Load(int3(b, 0)), f.x), f.y) * _SnowTrailAt.z * k;
        }
    }
    return v;
}
#endif
