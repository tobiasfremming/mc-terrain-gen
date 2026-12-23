// Prints in sand and other loose ground: how one changes the heights round it. Lengths in m, heights from the ground as it lay. Sand is not porous: what a foot pushes away
// lies round it as a wall. Every print is worked out for a place from the height there alone, so prints made again from memory in their order give the same ground, and tiles meet.
#ifndef MC_SAND_FIELD_INCLUDED
#define MC_SAND_FIELD_INCLUDED

struct SandFoot
{
    float4 at;       // x, how deep it stands (m, from the ground as it lay), z; w radius
    float4 to;       // xy from the middle to an end (dragged: the way since the last one), z how high its wall is (m), w how high the ground round it lay before
    float4 shape;    // x 0 round (balls, bodies), 1 boot, 2 dragged (bellies, tails), 3 paw; y side, z toes, w a number of its own
    float4 when;     // x wear since the map's own time (SandField.compute), y 0 dry .. 1 wet, which breaks into clods
};
// Of dry and of wet sand: x slope it stands at (tangent), y how broad the heap round a print is (m), z how round the edges are (m). SandShape.cs has the same
float3 SandHow(float wet) { return lerp(float3(0.62, 0.13, 0.014), float3(1.15, 0.10, 0.009), wet); }

float SdHash(int2 c, int seed) { uint h = (uint)c.x * 0x8da6b343u ^ (uint)c.y * 0xd8163841u ^ (uint)seed * 0xcb1ab31fu; h ^= h >> 15; h *= 0x2c1b3c6du; h ^= h >> 12; h *= 0x297a2d39u; h ^= h >> 15; return (h & 0xffffffu) * (1.0 / 16777215.0); }
float SdNoise(float2 p, int seed)
{
    int2 i = (int2)floor(p); float2 f = p - i; f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(SdHash(i, seed), SdHash(i + int2(1, 0), seed), f.x), lerp(SdHash(i + int2(0, 1), seed), SdHash(i + 1, seed), f.x), f.y);
}
float SdMin(float a, float b, float k) { float h = max(k - abs(a - b), 0.0) / k; return min(a, b) - 0.25 * h * h * k; }
float SdCone(float2 q, float3 a, float3 b) { float2 d = b.xy - a.xy; float t = saturate(dot(q - a.xy, d) / dot(d, d)); return length(q - a.xy - d * t) - lerp(a.z, b.z, t); }

// How far outside a boot a place is (m, inside < 0). l: seen from its middle, x ahead, y outwards
float SandBoot(float2 l, float size)
{
    float2 m = l / size;
    return SdMin(SdMin(SdCone(m, float3(-0.103, 0.000, 0.036), float3(-0.084, 0.000, 0.036)), SdCone(m, float3(-0.022, 0.005, 0.030), float3(0.055, 0.006, 0.047)), 0.03), SdCone(m, float3(0.055, 0.006, 0.047), float3(0.106, -0.006, 0.034)), 0.02) * size;
}
// Pad and toes, each a hole of its own: the lowest of them, as a height over its deepest place; s how deep the pad goes
float SandPaw(float2 l, float r, float toes, float s, float in_, out float d)
{
    float k = length(l * float2(1.25, 1.0) + float2(0.30 * r, 0.0)) - 0.52 * r, cut = 0.25 * s * saturate(1.0 + k / (0.5 * r)) + max(k, 0.0) * in_; d = k; int n = min((int)toes, 6);
    [loop] for (int i = 0; i < n; i++)
    {
        float a = (n > 1 ? i / (n - 1.0) - 0.5 : 0.0) * 1.9; float2 q = float2(cos(a), sin(a));
        float toe = SdCone(l, float3(0.72 * r * q, 0.15 * r), float3(1.25 * r * q, 0.12 * r)), claw = SdCone(l, float3(1.42 * r * q, 0.07 * r), float3(1.75 * r * q, 0.03 * r));
        cut = min(cut, min(0.50 * s + max(toe, 0.0) * in_, 0.62 * s + max(claw, 0.0) * in_)); d = min(d, min(toe, claw));
    }
    return cut;
}

// The height that comes out of the height h that was; worked: how much the place has been dug over, 0..1
void SandPrint(float2 p, SandFoot f, inout float h, inout float worked)
{
    float2 q = p - f.at.xz, l; float len = length(f.to.xy), r = f.at.w, own = 7.3 * f.shape.w, wet = f.when.y, s = max(f.to.w - f.at.y, 0.0); float3 how = SandHow(wet); float wide = how.y, d, cut, heap, k;
    float2 way = len > 1e-4 ? f.to.xy / len : float2(0.0, 1.0); l = float2(dot(q, way), dot(q, float2(way.y, -way.x)) * f.shape.y);
    if (max(abs(l.x), abs(l.y)) > len + 1.8 * r + 2.2 * wide + 0.05) return;
    // slides: here it is steeper, there it has run in; none of it ends in a line
    float in_ = how.x * (0.62 + 0.38 * SdNoise(p * 16.0 + own, 31)), coarse = SdNoise(p * 9.0 + own, 25) - 0.5, middle = SdNoise(p * 27.0 + own, 26) - 0.5, fine = SdNoise(p * 75.0, 27) - 0.5;
    [branch] if (f.shape.x == 2.0)
    {
        // a stretch of a trail, as long as the way since the last one: they overlap by half and add up to one without a seam. Nothing of its own in any of them, so nothing repeats
        coarse = SdNoise(p * 4.3, 25) - 0.5; middle = SdNoise(p * 15.0, 26) - 0.5;
        float along = saturate(1.0 - abs(l.x) / max(len, 1e-3)), left = l.y < 0.0 ? 17.0 : 0.0, big = SdNoise(p * 1.7 + left, 32) - 0.5, side = abs(l.y + r * (0.30 * coarse + 0.10 * middle)), u;
        if (along <= 0.0) return;
        r *= 1.0 + 0.35 * big; u = side / r; d = side - r;
        // hollow like a dish, streaked by what is uneven under it; here and there it hardly touched
        float streak = SdNoise(float2(side * 60.0, dot(p, way) * 2.2 + left), 33) - 0.5, deep = s * (1.0 + 0.5 * big);
        cut = f.to.w - deep * (1.0 - min(u * u, 1.0) * 1.0) * (1.0 + 0.35 * coarse) + 0.16 * s * streak + 0.22 * s * middle + 0.004 * fine + max(d, 0.0) * in_;
        float broad = min(wide, 3.0 * r) * (1.25 + 1.3 * coarse + 0.9 * big), x = d / broad; heap = smoothstep(-0.30, 0.28, x) * smoothstep(1.15, 0.15, x) * along * f.to.z;
        heap *= 1.0 + 0.9 * big + 0.9 * coarse + 1.0 * middle + (0.4 + 0.4 * wet) * fine; k = 0.0008;
    }
    else
    {
        float2 dir = l / max(length(l), 1e-4); float ring = smoothstep(-0.015, 0.025, max(abs(l.x) - len, abs(l.y)) - 0.5 * r), more;
        [branch] if (f.shape.x == 3.0)
        {
            l += 0.10 * r * float2(middle, SdNoise(p * 27.0 + own + 40.0, 26) - 0.5); cut = f.at.y + SandPaw(l, r, f.shape.z, s, in_, d);
            more = smoothstep(0.35, -0.8, dir.x) + 0.12; wide *= 0.55; d = max(d, length(l + float2(0.3 * r, 0.0)) - 0.62 * r);
        }
        else
        {
            d = f.shape.x == 1.0 ? SandBoot(l, (len + r) / 0.14) : length(float2(l.x - clamp(l.x, -len, len), l.y)) - r;
            d += (0.022 * coarse + (0.009 + 0.007 * wet) * middle + (0.002 + 0.004 * wet) * fine) * smoothstep(-0.03, 0.02, d);
            float inside = saturate(1.0 + d / max(min(r, 0.07), 0.01)); cut = f.at.y + s * (f.shape.x == 1.0 ? 0.18 : 0.45) * inside * inside + max(d, 0.0) * in_;
            if (f.shape.x == 1.0) cut += 0.22 * s * smoothstep(-0.07, -0.045, l.x) * smoothstep(0.0, -0.025, l.x) - 0.10 * s * smoothstep(0.03, 0.11, l.x);
            more = 1.0 + (f.shape.x == 1.0 ? -0.35 * dir.x + 0.30 * dir.y : -0.35 * dir.x);       // behind the push-off and outside
        }
        // what has run back in lies in lumps at the foot of the slope
        cut += 0.30 * s * smoothstep(0.50, 0.85, SdNoise(p * 31.0 + own, 28)) * smoothstep(-0.040, -0.008, d) + 0.003 * middle + 0.002 * fine;
        // everything round it is shaken: old edges sink, old hollows fill
        h = lerp(h, f.to.w, 0.45 * smoothstep(0.16, 0.0, d) * worked);
        // a broad heap in tongues, highest just outside, running out to nothing
        float broad = wide * (1.0 + 1.1 * coarse + 0.4 * middle), x = (d - 0.6 * s / in_) / broad; heap = smoothstep(-0.35, 0.22, x) * smoothstep(1.25, 0.10, x) * max(more, 0.0) * f.to.z;
        heap *= 1.0 + 1.1 * coarse + (0.6 + 0.3 * wet) * middle + (0.25 + 0.75 * wet) * fine + wet * 0.5 * smoothstep(0.55, 0.8, SdNoise(p * 48.0, 23)); k = min(how.z, 0.25 * s + 0.001);
    }
    heap = max(heap, 0.0); float was = h; h = SdMin(h + heap, cut, k); worked = max(worked, saturate(max(saturate((was - cut) / 0.004), heap / 0.008)) * (f.shape.x == 2.0 ? 0.65 : 1.0));
}
#endif
