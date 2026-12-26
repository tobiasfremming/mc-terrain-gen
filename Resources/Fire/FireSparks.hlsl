// Sparks as short streaks along their way, and far flames (FAR_FLAME). For FireSmoke.shader only.
struct FireSpark { float3 at; float size; float3 go; float heat; };     // FireSparks.Spark
StructuredBuffer<FireSpark> _Sparks; float4 _SparkLook;                  // x 1 / the picture's exposure, y s
struct V { float4 pos : SV_POSITION; float2 q : Q; nointerpolation float3 light : L; nointerpolation float2 more : M; float z : Z; };
float3 HotColour(float h) { return lerp(float3(1.0, 0.10, 0.012), float3(1.0, 0.52, 0.16), saturate(h)); }
V Vert(uint id : SV_VertexID, uint n : SV_InstanceID)
{
    static const float2 quad[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    V o; FireSpark s = _Sparks[_First + n]; float2 q = quad[id % 6u]; float3 to = s.at - _SmokeEye.xyz; float away = max(length(to), 0.05); to /= away; float px = away * _SmokeEye.w;
#ifdef FAR_FLAME
    float3 up = normalize(float3(0, 1, 0) + 0.22 * s.go * saturate(3.0 / (1.0 + length(s.go))) * (1.0 + 0.3 * max(0.0, length(s.go) - 8.0))), side = normalize(cross(up, to)); float high = max(s.size, 1.1 * px), wide = max((s.size > 6.0 * px ? 0.60 : 0.42) * s.size, 1.1 * px);
    o.light = float3(1.0, 0.42, 0.10) * (7.0 * _SparkLook.x * (s.size * 0.42 * s.size) / (high * wide)); float3 p = s.at + (up - float3(0, 1, 0)) * (0.82 * s.size) + up * (q.y * high) + side * (q.x * wide); o.more = float2(s.heat * 43.0, s.size / px);
#else
    // as long as it goes in a sixtieth of a second and a bit; never thinner than a pixel, but then dimmer
    float3 go = s.go * 0.020; go -= to * dot(go, to); float len = length(go); float3 along = len > 1e-5 ? go / len : normalize(cross(to, float3(0.1, 1, 0))), side = cross(along, to); float r = max(s.size, 0.75 * px), half_ = r + 0.5 * len;
    o.light = HotColour(s.heat) * (45.0 * s.heat * s.heat * _SparkLook.x * min(1.0, s.size * s.size * 8.0 / (r * r)) * r / (r + 0.35 * len)); float3 p = s.at + along * (q.y * half_) + side * (q.x * r); o.more = float2(half_ / r, 0.0);
#endif
    o.q = q; o.pos = Clip(p); o.z = mul(_SmokeViewProj, float4(p, 1.0)).w; o.light *= SkyApplyAirFrom(1.0, _SmokeEye.xyz, s.at) - SkyApplyAirFrom(0.0, _SmokeEye.xyz, s.at); return o;
}
#ifdef FAR_FLAME
float FlameHash(float2 p) { p = frac(p * float2(0.3183, 0.3679) + 0.1); p += dot(p, p.yx + 19.19); return frac(p.x * p.y * 95.43); }
float FlameNoise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f); return lerp(lerp(FlameHash(i), FlameHash(i + float2(1, 0)), f.x), lerp(FlameHash(i + float2(0, 1)), FlameHash(i + float2(1, 1)), f.x), f.y); }
#endif
float4 Frag(V i) : SV_Target
{
    float z = EyeDepth((int2)i.pos.xy); float k = saturate((z - i.z) / (0.02 * i.z + 0.01) + 0.5); float2 q = i.q;
#ifdef FAR_FLAME
    // Tongues as on burning trees (Shaders/Wood/WoodFlames.shader; the same colours): whirls carry the edges upwards, the tip splits, the middle is torn open. At a few pixels only their flicker is left.
    float t = _SparkLook.y, y = 0.5 + 0.5 * q.y, seed = i.more.x; float2 p = float2(q.x * 1.3 + seed * 5.0, y * 1.7 - t * 2.1);
    float a = FlameNoise(p * 1.6) - 0.5, b = FlameNoise(p * 3.7 + 7.0) - 0.5, x = q.x + (0.9 * a + 0.35 * b) * (0.25 + y) + 0.10 * sin(6.0 * t + seed);
    float body = (0.35 + 0.65 * smoothstep(0.0, 0.3, y)) * (1.0 - 0.9 * y) * (0.7 + 0.5 * FlameNoise(float2(seed, t * 3.0))) + 0.5 * a * (0.3 + y), inside = body - 0.85 * abs(x) - 0.5 * y * (0.5 + b);
    float all = smoothstep(0.0, 0.30, inside) * (0.35 + 0.65 * smoothstep(0.30, 0.62, FlameNoise(p * float2(2.6, 1.5) + 3.0))), core = smoothstep(0.15, 0.65, inside + 0.3 * b); all *= smoothstep(0.0, 0.22, y) * saturate(5.0 - 5.0 * y) * smoothstep(1.0, 0.8, abs(q.x));
    float3 light = lerp(float3(1.0, 0.13, 0.010), lerp(float3(1.0, 0.27, 0.035), float3(1.0, 0.42, 0.085), core), saturate(core * 1.6 + 0.35 - 0.5 * y)) * (0.8 + 2.7 * core); float near = saturate(i.more.y * 0.35 - 0.6);
    i.light *= lerp(exp(-2.2 * dot(q, q)) * (0.7 + 0.4 * FlameNoise(float2(seed, t * 5.0))), all * light / 7.0 * float3(1.0, 1.0 / 0.42, 10.0), near); float hides = 0.9 * k * near * all * (0.4 + 0.6 * core);
#else
    float past = max(0.0, abs(q.y) * i.more.x - (i.more.x - 1.0)); float d = q.x * q.x + past * past; k *= exp(-2.5 * d) * saturate(4.0 - 4.0 * d);
#endif
    [branch] if (_SkyFogOn.x > 0.5) k *= SkyFogAt(i.pos.xy / _SmokeScreen.xy, i.z).a;
#ifdef FAR_FLAME
    return float4(i.light * k, hides);
#else
    return float4(i.light * k, 0.0);
#endif
}
