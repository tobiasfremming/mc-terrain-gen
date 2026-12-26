// The rock of the Mediterranean shores (MediShores.Square.Rock) for many points at once: line by line the same as there, change both. A kernel of WorldRock.compute.
// What is the same all the way up a column is worked out before (MediShores.Square.Column), so it needs no maps
struct Shore { float X, Z, ground, top, wall, edge, great, many, roof; };       // X, Z: metres of the map; ground: how high the ground lies; top: the land over the cliff, wall: how high that stands over the land before it; edge: m inside the edge of the cliff; great, many: how much of the ground has great boulders, others; roof: no rock above
StructuredBuffer<Shore> _Shores;

float WS_S(float t) { t = saturate(t); return t * t * (3.0 - 2.0 * t); }
float WS_Smax(float a, float b, float k) { float h = saturate(0.5 + 0.5 * (a - b) / k); return lerp(b, a, h) + k * h * (1.0 - h); }
// RockLayers.Rough, from chunks' spacing up: its finest grain (0.035 m and less) is left out
float WS_Rough(float3 p, uint seed, float spacing)
{
    float worn = clamp(0.85 + 1.1 * MC_Fbm(p.x * 0.33 + p.y * 0.21, p.z * 0.33 - p.y * 0.27, 2, seed + 5u, 0.0), 0.5, 1.25), o = 0.26 * RL_Cells(p / 0.95, seed, 0.14, 0.12) * (0.5 + 0.5 * worn), mid = RL_S(0.12, 0.03, spacing);
    [branch] if (mid > 0.0) o += 0.11 * mid * worn * RL_Cells(float3(0.8 * p.x + 0.6 * p.y, 0.8 * p.y - 0.6 * p.x, p.z) / 0.31, seed + 1u, 0.14, 0.12); return o;
}
float WS_Layers(float3 q, float spacing)
{
    RockLook k; k.seed = 32u; k.big = 0.0; k.push = 0.0; k.tall = 0.0; k.thick = 3.4; k.vary = 0.95; k.reach = 1.1; k.soft = 0.3; k.block = 9.0; k.crack = 0.45; k.deep = 1.3; k.bend = 0.8; k.dip = 0.0; k.chip = 0.5;
    float o = RL_Out(float3(q.x, q.y + 5.0 * MC_Fbm(q.x / 110.0, q.z / 110.0, 2, 1124u, 0.0) - 0.07 * q.x - 0.04 * q.z, q.z), k, spacing); return o < 0.0 ? o * lerp(0.2, 1.0, WS_S((MC_Fbm(q.x / 34.0 + q.y / 21.0, q.z / 34.0, 2, 1125u, 0.0) + 0.16) / 0.36)) : o;
}
float ShoreRock(Shore s, float y, float spacing, out float leaf)
{
    leaf = 0.0; float rock = 8.0, g = y - s.ground, e = s.edge; if (g > 60.0 + s.wall) return rock; float3 q = float3(s.X, y, s.Z);
    [branch] if (s.wall > 3.0 && e > -24.0 && e < 44.0)
    {
        float head = y - s.top - 0.7 + 6.0 * WS_S((e - 20.0) / 14.0), body = WS_Smax(-0.62 * (e - 0.10 * y - 5.0 * WS_S((y / max(12.0, s.top) - 0.55) / 0.06)), 0.62 * head, 4.5); rock = body;
        [branch] if (body < 13.0 && body > -14.0 - 2.0 * spacing)
        {
            float w = y - 1.3, some = WS_S((s.wall - 3.0) / 9.0), cut = 0.8 * RL_Blocks(q, 24.0, 8.0, 2.3, 4, 268u, spacing) + WS_Layers(q, spacing); rock += 1.3 * exp(-w * w / 3.0) - some * clamp(cut, -5.0, 4.0);
            [branch] if (spacing < 1.2) rock -= 0.4 * WS_Rough(q, 270u, spacing);
            leaf = saturate((MC_Fbm3(q.x / 8.0, q.y / 6.0, q.z / 8.0, 3, 271u, 0.0) - 0.06 - 0.60 * saturate(-(y - s.top) / 7.0 - 0.3)) * 8.0); rock -= 1.4 * leaf;
        }
    }
    [branch] if (g < 16.0 && s.many > 0.01)
    {
        float cliff = rock; rock = min(rock, RL_Stones(q, g, 27.0, s.great, 1120u)); rock = min(rock, RL_Stones(q, g, 13.0, 0.62 * s.many, 1121u));
        [branch] if (rock < cliff && rock < 3.0 && rock > -4.0) { rock -= clamp(0.7 * RL_Blocks(q, 6.0, 1.7, 1.3, 3, 1126u, spacing), -0.9, 0.8); [branch] if (spacing < 1.2) rock -= 0.35 * WS_Rough(q, 1127u, spacing); }
        if (spacing < 3.0) rock = min(rock, RL_Stones(q, g, 6.5, 0.70 * s.many, 1122u)); if (spacing < 1.5) rock = min(rock, RL_Stones(q, g, 2.6, 0.75 * s.many, 1123u)); if (rock < cliff) leaf = 0.0;
    }
    return rock;
}

// Chunks of the terrain, as Grid
[numthreads(64, 1, 1)] void Shores(uint3 id : SV_GroupThreadID, uint3 grp : SV_GroupID)
{
    uint n = (grp.y * 1024u + grp.x) * 64u + id.x, one = (uint)(_Many.x * _Many.y * _Many.z), of = n / one; if (of >= (uint)_Many.w) return; uint k = n - of * one; int ix = k % (uint)_Many.x, iy = (k / (uint)_Many.x) % (uint)_Many.y, iz = k / (uint)(_Many.x * _Many.y); float4 at = _Step[of]; float y = at.y + iy * at.w;
    Shore s = _Shores[of * _Many.x * _Many.z + iz * _Many.x + ix]; float r = 6e4, leaf = 0.0; [branch] if (y <= s.roof + 2.0) r = ShoreRock(s, y, at.w, leaf); _Rock[n] = f32tof16(clamp(r, -6e4, 6e4)) | f32tof16(leaf) << 16;
}
