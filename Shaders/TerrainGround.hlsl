// How far a vertex of the generated terrain is lifted or sunk, straight up, by what lies on it: the one file of the snow, the sand and whatever comes after them that
// SandTerrain compiles. LEAVE IT ALONE: one changed byte here (a comment too) and Unity compiles SandTerrain for ten minutes. What it does is decided by what C# puts
// into its globals. Vertex programs only; every pass of SandTerrain, and Shaders/Snow/SnowTerrain.shader, which has to hit the same positions to the bit.
#ifndef MC_TERRAIN_GROUND_INCLUDED
#define MC_TERRAIN_GROUND_INCLUDED

// Anything that lies there: round the viewer, from a map C# fills (Shader.SetGlobalTexture / SetGlobalVector, not set: nothing happens)
Texture2D<float2> _GroundMap;   // x m up (+) or down (-), y the world y of the ground it is meant for: nothing happens more than 2 m above or under it. Its outermost texels hold 0
float4 _GroundMapAt;            // texel = world xz * z + xy, whole numbers at the centres; w its last texel, 0 = there is none

#ifndef MC_SNOW_DEPTH_INCLUDED  // Sky/SnowDepth.hlsl says what they are. The same formulas as there: a change there has to be made here too
float4 _SnowHere, _SnowLook, _SnowArea, _SnowLandAt, _SnowField, _SnowFieldAt, _SnowFar;
Texture2D<float2> _SnowMap;
#endif

float MC_GroundMapped(float3 p)
{
    float up = 0.0;
    [branch] if (_GroundMapAt.w > 0.0)
    {
        float2 q = p.xz * _GroundMapAt.z + _GroundMapAt.xy;
        [branch] if (all(q >= 0.0) && all(q < _GroundMapAt.w))
        {
            float2 f = frac(q); int3 i = int3((int2)q, 0);
            float2 m = lerp(lerp(_GroundMap.Load(i), _GroundMap.Load(i, int2(1, 0)), f.x), lerp(_GroundMap.Load(i, int2(0, 1)), _GroundMap.Load(i, int2(1, 1)), f.x), f.y);
            up = m.x * saturate(2.0 - abs(p.y - m.y));
        }
    }
    return up;
}

float MC_GroundLandAt(float2 q, int row)
{
    q = clamp(q, 0.0, 254.999); float2 f = frac(q); int3 i = int3((int2)q + int2(0, row), 0);
    return lerp(lerp(_SnowMap.Load(i).x, _SnowMap.Load(i, int2(1, 0)).x, f.x), lerp(_SnowMap.Load(i, int2(0, 1)).x, _SnowMap.Load(i, int2(1, 1)).x, f.x), f.y);
}
float MC_GroundLand(float2 xz)
{
    float share = 1.0;
    [branch] if (_SnowLandAt.w > 0.0)
    {
        float2 q = xz * _SnowLandAt.z + _SnowLandAt.xy, m = q - 127.5; float at = max(abs(m.x), abs(m.y)), far = smoothstep(100.0, 124.0, at), gone = smoothstep(400.0, 500.0, at);
        [branch] if (far < 1.0) share = MC_GroundLandAt(q, 64);
        [branch] if (far > 0.0 && gone < 1.0) share = lerp(share, MC_GroundLandAt(m * 0.25 + 127.5, 320), far);
        share = lerp(share, 1.0, gone);
    }
    return share;
}
// Deep snow is a layer
float MC_GroundSnow(float3 p, float2 eye)
{
    float up = 0.0;
    [branch] if (_SnowHere.w > 0.0 && _SnowFar.x > 0.0)
    {
        float2 s = _SnowHere.xy;
        [branch] if (_SnowArea.w > 0.0)
        {
            float far = smoothstep(500.0, 3000.0, distance(eye, p.xz)) * _SnowArea.w;
            [branch] if (far > 0.0)
            {
                float2 q = clamp(p.xz * _SnowArea.z + _SnowArea.xy, 0.0, 62.999), f = frac(q); int3 i = int3((int2)q, 0);
                s = lerp(s, lerp(lerp(_SnowMap.Load(i), _SnowMap.Load(i, int2(1, 0)), f.x), lerp(_SnowMap.Load(i, int2(0, 1)), _SnowMap.Load(i, int2(1, 1)), f.x), f.y), far);
            }
        }
        float cm = s.x * clamp(1.0 + (p.y - s.y) * _SnowHere.z, 0.0, 2.5) * MC_GroundLand(p.xz), near = 0.0;
        [branch] if (_SnowField.w > 0.0) near = smoothstep(_SnowFieldAt.y, _SnowFieldAt.y - _SnowFieldAt.w, distance(p.xz, _SnowFieldAt.xz));
        up = min(0.01 * cm, _SnowFar.x) * smoothstep(0.6, 1.6, cm / max(_SnowLook.w, 0.1)) * (1.0 - near);
    }
    return up;
}

// open: 0 under rock .. 1 under the sky. Of the place alone, so chunks and LODs that share a vertex still do.
float MC_GroundOffset(float3 p, float2 eye, float open) { return MC_GroundSnow(p, eye) * open + MC_GroundMapped(p); }
#endif
