#ifndef MC_CAVE_CAVERNIC_INCLUDED
#define MC_CAVE_CAVERNIC_INCLUDED

// GPU twin of CavernicMath (Scripts/Terrain/Caves/CavernicMath.cs), same op
// order: Leon Denise's "Cavernic" (shadertoy 2023) as a cave hall under a
// fault rift. See the C# for what differs from his map().

float MC_CavGyr(float x, float y, float z) { return sin(x) * cos(y) + sin(y) * cos(z) + sin(z) * cos(x); }

float MC_CavSs(float e0, float e1, float v)
{
    float t = saturate((v - e0) / (e1 - e0));
    return t * t * (3.0 - 2.0 * t);
}

float MC_CavFd(float fwU, float lam)
{
    float t = saturate((fwU / lam - 0.0625) / 0.1875);
    return 1.0 - t * t * (3.0 - 2.0 * t);
}

float MC_CavMod(float x, float m) { return x - m * floor(x / m); }

#define MC_CAV_GYR_ABS_MEAN 0.7546   // E|gyroid|: where a faded abs() octave goes
#define MC_CAV_MIN_FEATURE 1.0      // floor (m) on the band-limit width: CavernicMath.MinFeature

float MC_CavLeon(float x, float y, float z, float fwU)
{
    const float tau = 6.2831853;
    x += 0.7;
    float qy = y, qz = z;
    float dist = 0.0, a = 0.5;
    [unroll] for (int i = 0; i < 3; i++) { dist += MC_CavGyr(x / a, y / a, z * 0.5 / a) * a * MC_CavFd(fwU, tau * a); a *= 0.5; }
    float g = 0.5;
    float rx = MC_CavMod(x, g) - 0.5 * g, ry = MC_CavMod(y, g) - 0.5 * g, rz = MC_CavMod(z * 0.5, g) - 0.5 * g;
    float shape = sqrt(rx * rx + ry * ry + rz * rz) - g / 1.5;
    shape = max(dist, abs(shape) - 0.1);
    dist = max(dist, -abs(shape) * 0.5);
    float n = 0.0;
    a = 0.5;
    [unroll] for (int i1 = 0; i1 < 3; i1++) { n += MC_CavGyr(5.0 * x / a, 1.5 * y / a, 5.0 * z / a) * a * MC_CavFd(fwU, tau * a / 5.0); a *= 0.5; }
    dist += abs(n) * 0.2;
    n = 0.0;
    a = 0.5;
    [unroll] for (int i2 = 0; i2 < 3; i2++) { n += MC_CavGyr(10.0 * x / a, 2.0 * y / a, 10.0 * z / a) * a * MC_CavFd(fwU, tau * a / 10.0); a *= 0.5; }
    float n2 = n * n;
    dist += n2 * n2 * 0.1;
    float px = 3.0 * x, py = 10.0 * (y + cos(z * 2.0) * 0.05), pz = 3.0 * z;
    float r = 0.0;
    a = 0.5;
    [unroll] for (int i3 = 0; i3 < 3; i3++) { py += r * 0.5; float f = MC_CavFd(fwU, tau * a / 10.0); r += abs(MC_CavGyr(px / a, py / a, pz / a) * a) * f + (1.0 - f) * MC_CAV_GYR_ABS_MEAN * a; a *= 0.5; }
    float r2 = r * r;
    dist -= r2 * r2 * 0.03;
    px = 10.0 * x; py = 10.0 * y; pz = 20.0 * z;
    r = 0.0;
    a = 0.5;
    [unroll] for (int i4 = 0; i4 < 6; i4++) { pz += r * 0.5; float f4 = MC_CavFd(fwU, tau * a / 20.0); r += abs(MC_CavGyr(px / a, py / a, pz / a) * a) * f4 + (1.0 - f4) * MC_CAV_GYR_ABS_MEAN * a; a *= 0.5; }
    dist -= r * 0.05;
    dist -= 0.1 + 0.1 * sin(qz);
    dist -= max(0.0, qy * 10.0) * 0.02;
    return dist;
}

float MC_CavOuter(float lx, float ly, float lz, float S, float hx, float top, float hz, float W)
{
    float ox = abs(lx) - (hx + W), oz = abs(lz) - (hz + W);
    float oy = max(ly - (top + W), -(ly + S * 0.36));
    float mx = max(ox, 0.0), my = max(oy, 0.0), mz = max(oz, 0.0);
    return sqrt(mx * mx + my * my + mz * mz) + min(max(ox, max(oz, oy)), 0.0);
}

float MC_CavHallAir(float lx, float ly, float lz, float fw, float S, float hx, float top, float hz, float W, float z0)
{
    float inv = 1.0 / S;
    float sx = lz * inv, sy = -1.0 + ly * inv, sz = z0 + lx * inv;
    float d = MC_CavLeon(sx, sy, sz, max(fw, MC_CAV_MIN_FEATURE) * inv);   // the mesh carries nothing under 1 m (CavernicMath.MinFeature)
    float ex = max(abs(lx) - hx, 0.0), ez = max(abs(lz) - hz, 0.0), et = max(ly - top, 0.0);
    d -= 2.0 * MC_CavSs(0.0, 1.0, sqrt(ex * ex + ez * ez + et * et) / W);
    float air = -S * d;
    float depth = S * (0.2 + 0.1 * (sin(sx * 1.7) * cos(sz * 0.6) + 0.5 * sin(sz * 1.1 + 1.0)));
    air = max(air, -depth - ly);
    air = max(air, MC_CavOuter(lx, ly, lz, S, hx, top, hz, W));
    return max(air, -45.0);
}

#endif
