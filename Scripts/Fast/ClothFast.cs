using System;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

// The loops of Scripts/Cloth: ClothBody.cs moves a cloth with Step, DrapedCloth.cs makes of it what is seen. All lengths in metres, positions from the cloth's own origin.

// A round-ended pole the cloth lies on; a ball when both ends are one point.
public struct ClothPole { public Vector3 a, b; public float ra, rb; }
public struct ClothLink { public int a, b; public float rest, give; }                           // give: m/N, 0 does not stretch
// Two triangles with the side a-b in common, c and d across from it. k: how much each counts in the bend, give: 1 / stiffness
public struct ClothFold { public int a, b, c, d; public float ka, kb, kc, kd, give; }
public struct ClothTether { public int point, pin; public float most; }                         // a point never gets further from a pin than the cloth is long
public struct ClothTri { public int a, b, c; }
public struct ClothCorner { public Vector3 p, n; }
public struct ClothBary { public int a, b, c; public float x, y, z; }                           // a point of one sheet in a triangle of another

public struct ClothStep
{
    public int steps; public float dt;           // so many steps of so many seconds
    public Vector3 gravity;
    public float thick, grip;                    // m from the bark to the cloth's middle; friction
    public float air, damping, rub, fastest;     // half the air's density x drag, kg/m^3; 1/s: all of it, and points against their neighbours; m/s
    public Vector3 w00, w10, w01, w11;           // the wind at the corners of the box: low x low z, high x low z, low x high z, high x high z
    public Vector4 box;                          // low x, low z, 1 / size x, 1 / size z
    public Vector3 went; public float ripple, rippleSize;   // m the small whirls have gone with the wind; share of the wind's speed; m
    public Vector4 land; public int landWide;    // of the ground's heights: low x, low z, 1 / cell; how many in a row, 0: no ground
}

[BurstCompile]
public static unsafe class ClothFast
{
    // Moves the cloth on. x, v, before: positions, speeds, scratch; w: 1 / kg, 0 a point that is held. near: scratch, pairs of a link and a pole. Returns how many of those were near each other
    public static int Step(Vector3[] x, Vector3[] v, Vector3[] before, Vector3[] wind, float[] w, ClothLink[] links, ClothFold[] folds, ClothTether[] tethers, ClothTri[] tris, ClothPole[] poles, float[] land, int[] near, ClothStep step)
    {
        int n = x.Length; Need(v.Length >= n && before.Length >= n && wind.Length >= n && w.Length >= n && near.Length >= 2 && step.dt > 0f && (step.landWide == 0 || step.landWide >= 2 && land.Length >= 4 && land.Length % step.landWide == 0));
        if (n == 0 || step.steps <= 0) return 0; int high = step.landWide > 0 ? land.Length / step.landWide : 0;
        fixed (Vector3* px = x, pv = v, pb = before, pu = wind) fixed (float* pw = w, pl = land) fixed (ClothLink* li = links) fixed (ClothFold* fo = folds) fixed (ClothTether* te = tethers) fixed (ClothTri* tr = tris) fixed (ClothPole* po = poles) fixed (int* ne = near)
            return StepAll(px, pv, pb, pu, pw, n, li, links.Length, fo, folds.Length, te, tethers.Length, tr, tris.Length, po, poles.Length, pl, high, ne, near.Length / 2, ref step);
    }
    [BurstCompile] static int StepAll([NoAlias] Vector3* xs, [NoAlias] Vector3* vs, [NoAlias] Vector3* bs, [NoAlias] Vector3* us, [NoAlias] float* w, int n, [NoAlias] ClothLink* links, int linkCount, [NoAlias] ClothFold* folds, int foldCount, [NoAlias] ClothTether* tethers, int tetherCount, [NoAlias] ClothTri* tris, int triCount, [NoAlias] ClothPole* poles, int poleCount, [NoAlias] float* land, int landHigh, [NoAlias] int* near, int nearMost, ref ClothStep s)
    {
        float3* x = (float3*)xs, v = (float3*)vs, before = (float3*)bs, wind = (float3*)us; float dt = s.dt, inv = 1f / dt, soft = inv * inv, keep = math.max(0f, 1f - s.damping * dt), rub = math.min(0.4f, s.rub * dt); float3 g = s.gravity; int pairs = 0;
        // the wind at each point, once a call
        for (int i = 0; i < n; i++)
        {
            float2 q = math.saturate((x[i].xz - new float2(s.box.x, s.box.y)) * new float2(s.box.z, s.box.w)); float3 u = math.lerp(math.lerp(s.w00, s.w10, q.x), math.lerp(s.w01, s.w11, q.x), q.y);
            float speed = math.length(u); if (speed < 0.01f) { wind[i] = float3.zero; continue; }
            float3 p = (x[i] - (float3)s.went) / s.rippleSize; float3 whirl = new float3(Noise(p), 1.3f * Noise(p + 31.7f), Noise(p + 77.1f)) + 0.6f * new float3(Noise(p * 2.3f + 11.3f), 1.3f * Noise(p * 2.3f + 53.9f), Noise(p * 2.3f + 5.1f)); wind[i] = u + whirl * (speed * s.ripple);
        }
        for (int k = 0; k < s.steps; k++)
        {
            if (k % 8 == 0) pairs = Near(x, v, n, links, linkCount, poles, poleCount, near, nearMost, s.thick, 8f * dt);
            // the wind pushes on each triangle as squarely as it meets it; a storm stops at 20 m/s, or it would draw the threads out
            for (int i = 0; i < triCount; i++)
            {
                ClothTri t = tris[i]; float3 across = math.cross(x[t.b] - x[t.a], x[t.c] - x[t.a]); float twice = math.length(across); if (twice < 1e-9f) continue; float3 m = across / twice, u = (wind[t.a] + wind[t.b] + wind[t.c] - v[t.a] - v[t.b] - v[t.c]) * (1f / 3f); float speed = math.length(u); if (speed > 20f) { u *= 20f / speed; speed = 20f; } float c = s.air * speed * 0.5f * twice;
                float3 f = (m * math.dot(u, m) + 0.03f * u) * (c * dt * (1f / 3f)); float all = c * dt * (1f / 3f); v[t.a] += f * (w[t.a] / (1f + 3f * all * w[t.a])); v[t.b] += f * (w[t.b] / (1f + 3f * all * w[t.b])); v[t.c] += f * (w[t.c] / (1f + 3f * all * w[t.c]));
            }
            for (int i = 0; i < n; i++)
            {
                before[i] = x[i]; if (w[i] <= 0f) { v[i] = float3.zero; continue; }
                float3 u = (v[i] + g * dt) * keep; float far = math.length(u); if (far > s.fastest) u *= s.fastest / far; x[i] += u * dt;
            }
            // threads, always in the same order: turned round every other step, the cloth would never come to rest
            for (int j = 0; j < linkCount; j++)
            {
                ClothLink l = links[j]; float wa = w[l.a], wb = w[l.b], sum = wa + wb; if (sum <= 0f) continue; float3 d = x[l.b] - x[l.a]; float len = math.length(d); if (len < 1e-7f) continue;
                d *= (len - l.rest) / (len * (sum + l.give * soft)); x[l.a] += d * wa; x[l.b] -= d * wb;
            }
            for (int j = 0; j < foldCount; j++)
            {
                ClothFold f = folds[j]; float wa = w[f.a] * f.ka, wb = w[f.b] * f.kb, wc = w[f.c] * f.kc, wd = w[f.d] * f.kd, sum = wa * f.ka + wb * f.kb + wc * f.kc + wd * f.kd; if (sum <= 0f) continue;
                float3 d = (x[f.a] * f.ka + x[f.b] * f.kb + x[f.c] * f.kc + x[f.d] * f.kd) / (sum + f.give * soft); x[f.a] -= d * wa; x[f.b] -= d * wb; x[f.c] -= d * wc; x[f.d] -= d * wd;
            }
            for (int j = 0; j < tetherCount; j++) { ClothTether t = tethers[j]; float3 d = x[t.point] - x[t.pin]; float len = math.lengthsq(d); if (len > t.most * t.most) x[t.point] = x[t.pin] + d * (t.most / math.sqrt(len)); }
            for (int j = 0; j < pairs; j++)
            {
                ClothLink l = links[near[2 * j]]; ref ClothPole o = ref poles[near[2 * j + 1]]; float wa = w[l.a], wb = w[l.b]; if (wa + wb <= 0f) continue; float3 p = x[l.a], e = x[l.b] - p, a = o.a, along = (float3)o.b - a;
                Closest(p, e, a, along, out float t, out float u); float3 gap = p + e * t - (a + along * u); float far = math.length(gap), deep = math.lerp(o.ra, o.rb, u) + s.thick - far; if (deep <= 0f || far < 1e-6f) continue;
                float ta = 1f - t, tb = t, share = wa * ta * ta + wb * tb * tb; if (share < 1e-9f) continue; float3 m = gap / far, push = m * (deep / share); x[l.a] += push * (wa * ta); x[l.b] += push * (wb * tb);
                float3 slid = (x[l.a] - before[l.a]) * ta + (x[l.b] - before[l.b]) * tb; slid -= m * math.dot(slid, m); float way = math.length(slid); if (way < 1e-7f) continue; slid *= math.min(1f, s.grip * deep / way) / share; x[l.a] -= slid * (wa * ta); x[l.b] -= slid * (wb * tb);
            }
            if (landHigh > 0) for (int i = 0; i < n; i++)
            {
                if (w[i] <= 0f) continue; float2 q = math.clamp((x[i].xz - new float2(s.land.x, s.land.y)) * s.land.z, 0f, new float2(s.landWide - 1.001f, landHigh - 1.001f)); int2 c = (int2)q; float2 f = q - c; float* h = land + c.y * s.landWide + c.x;
                float floor = math.lerp(math.lerp(h[0], h[1], f.x), math.lerp(h[s.landWide], h[s.landWide + 1], f.x), f.y) + s.thick, deep = floor - x[i].y; if (deep <= 0f) continue; x[i].y = floor; float2 slid = x[i].xz - before[i].xz; float way = math.length(slid); if (way > 1e-7f) x[i].xz -= slid * math.min(1f, s.grip * deep / way);
            }
            for (int i = 0; i < n; i++) v[i] = (x[i] - before[i]) * inv;
            // threads rub on each other: this takes the trembling out and leaves the swing
            for (int j = 0; j < linkCount; j++) { ClothLink l = links[j]; float wa = w[l.a], wb = w[l.b], sum = wa + wb; if (sum <= 0f) continue; float3 d = (v[l.b] - v[l.a]) * (rub / sum); v[l.a] += d * wa; v[l.b] -= d * wb; }
        }
        return pairs;
    }

    // Links that a pole could come to touch within the next 'time' seconds
    static int Near([NoAlias] float3* x, [NoAlias] float3* v, int n, [NoAlias] ClothLink* links, int linkCount, [NoAlias] ClothPole* poles, int poleCount, [NoAlias] int* near, int most, float thick, float time)
    {
        float fast = 0f; float3 low = 1e9f, high = -1e9f; for (int i = 0; i < n; i++) { fast = math.max(fast, math.lengthsq(v[i])); low = math.min(low, x[i]); high = math.max(high, x[i]); }
        float reach = 0.02f + thick + (math.sqrt(fast) + 0.4f) * time; int o = 0;
        for (int j = 0; j < poleCount; j++)
        {
            float3 a = poles[j].a, b = poles[j].b; float r = math.max(poles[j].ra, poles[j].rb) + reach; float3 lo = math.min(a, b) - r, hi = math.max(a, b) + r; if (math.any(lo > high) || math.any(hi < low)) continue; float3 d = b - a; float per = 1f / math.max(math.dot(d, d), 1e-9f);
            for (int i = 0; i < linkCount; i++)
            {
                float3 p = x[links[i].a], q = x[links[i].b], m = 0.5f * (p + q), to = m - a; float half = 0.55f * links[i].rest + r; to -= d * math.saturate(math.dot(to, d) * per); if (math.lengthsq(to) > half * half) continue; Closest(p, q - p, a, d, out float t, out float u); if (math.lengthsq(p + (q - p) * t - a - d * u) > r * r) continue;
                if (o >= most) return o; near[2 * o] = i; near[2 * o + 1] = j; o++;
            }
        }
        return o;
    }

    // Where two sticks come nearest: p + d t and q + e u, t and u in 0 .. 1.
    static void Closest(float3 p, float3 d, float3 q, float3 e, out float t, out float u)
    {
        float3 r = p - q; float a = math.dot(d, d) + 1e-12f, c = math.dot(e, e) + 1e-12f, b = math.dot(d, e), dr = math.dot(d, r), er = math.dot(e, r), den = a * c - b * b;
        t = den > 1e-6f * a * c ? math.saturate((b * er - c * dr) / den) : 0.5f; u = math.saturate((b * t + er) / c); t = math.saturate((b * u - dr) / a);
    }

    // ---- what is seen: rest + how far the coarse sheet now is from its own rest, at the points of the fine one
    public static void Lift(Vector3[] rest, ClothBary[] on, Vector3[] x, Vector3[] v, float ahead, Vector3[] coarseRest, Vector3[] to)
    {
        int n = rest.Length, m = x.Length; Need(on.Length >= n && to.Length >= n && v.Length >= m && coarseRest.Length >= m); if (n == 0) return; fixed (Vector3* r = rest, px = x, pv = v, c = coarseRest, o = to) fixed (ClothBary* b = on) LiftAll((float3*)r, b, (float3*)px, (float3*)pv, ahead, (float3*)c, (float3*)o, n);
    }
    [BurstCompile] static void LiftAll([NoAlias] float3* rest, [NoAlias] ClothBary* on, [NoAlias] float3* x, [NoAlias] float3* v, float ahead, [NoAlias] float3* old, [NoAlias] float3* to, int n)
    {
        for (int i = 0; i < n; i++) { ClothBary b = on[i]; to[i] = rest[i] + (x[b.a] + ahead * v[b.a] - old[b.a]) * b.x + (x[b.b] + ahead * v[b.b] - old[b.b]) * b.y + (x[b.c] + ahead * v[b.c] - old[b.c]) * b.z; }
    }
    // p + left x share, with normals, and the box round it
    public static void Look(Vector3[] p, Vector3[] left, float share, ClothTri[] tris, ClothCorner[] to, out Vector3 low, out Vector3 high)
    {
        int n = p.Length; Need(left.Length >= n && to.Length >= n); low = high = default; if (n == 0) return; Vector3 a = default, b = default; fixed (Vector3* q = p, l = left) fixed (ClothTri* t = tris) fixed (ClothCorner* c = to) LookAll((float3*)q, (float3*)l, share, t, tris.Length, (float3*)c, n, ref a, ref b); low = a; high = b;
    }
    [BurstCompile] static void LookAll([NoAlias] float3* p, [NoAlias] float3* left, float share, [NoAlias] ClothTri* tris, int triCount, [NoAlias] float3* to, int n, ref Vector3 low, ref Vector3 high)
    {
        float3 a = 1e9f, b = -1e9f; for (int i = 0; i < n; i++) { float3 q = p[i] + left[i] * share; to[2 * i] = q; to[2 * i + 1] = float3.zero; a = math.min(a, q); b = math.max(b, q); } low = a; high = b;
        for (int i = 0; i < triCount; i++) { ClothTri t = tris[i]; float3 q = to[2 * t.a], m = math.cross(to[2 * t.b] - q, to[2 * t.c] - q); to[2 * t.a + 1] += m; to[2 * t.b + 1] += m; to[2 * t.c + 1] += m; }
        for (int i = 0; i < n; i++) to[2 * i + 1] = math.normalizesafe(to[2 * i + 1], new float3(0f, 1f, 0f));
    }

    static float Hash(int3 p) { uint3 q = (uint3)p * new uint3(0x8DA6B343u, 0xD8163841u, 0xCB1AB31Fu); uint h = q.x ^ q.y ^ q.z; h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15; return (h >> 8) * (2f / 16777216f) - 1f; }
    // -1 .. 1
    static float Noise(float3 p)
    {
        float3 c = math.floor(p), f = p - c; f = f * f * (3f - 2f * f); int3 i = (int3)c;
        return math.lerp(math.lerp(math.lerp(Hash(i), Hash(i + new int3(1, 0, 0)), f.x), math.lerp(Hash(i + new int3(0, 1, 0)), Hash(i + new int3(1, 1, 0)), f.x), f.y), math.lerp(math.lerp(Hash(i + new int3(0, 0, 1)), Hash(i + new int3(1, 0, 1)), f.x), math.lerp(Hash(i + new int3(0, 1, 1)), Hash(i + new int3(1, 1, 1)), f.x), f.y), f.z);
    }
    static void Need(bool ok) { if (!ok) throw new ArgumentException("ClothFast: an array is too short"); }
}
