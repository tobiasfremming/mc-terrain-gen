#ifndef MC_DENSITY_PEBBLE_CANYON_INCLUDED
#define MC_DENSITY_PEBBLE_CANYON_INCLUDED

#include "TerrainNoiseGPU.hlsl"

// GPU twin of Scripts/Terrain/PebbleCanyonField.cs (Shane's "Desert Canyon",
// Shadertoy Xs33Df, CC BY-NC-SA 4.0): map() evaluated in shader units at
// p / scale, times scale. Keep in lockstep with the C# (same op order).

// Mirrors PebbleCanyonGpuParams.
struct PebbleCanyonParams
{
    uint seed;
    float scale, canyonSpacing;
    float pebbleLodBias, pebbleAmp, pebbleTunnel;
    float hillAmp, wallDetail;
    float tunnelRadius, squashX, squashY, tunnelBlend, tunnelReinforce;
    float pathAmpA, pathFreqA, pathAmpB, pathFreqB, pathDrift, pathDriftFreq;
};

// PebbleCanyonField.MipData: 512^2 + 256^2 + ... + 1 floats, row 0 = top.
StructuredBuffer<float> _PebbleCanyonTex;

#define MC_PCAN_SIZE 512
#define MC_PCAN_LEVELS 10

float MC_PCanSampleLevel(int l, float u, float v)
{
    int n = MC_PCAN_SIZE >> l;
    int o = (1048576 - (1048576 >> (2 * l))) / 3;   // sum of (512 >> i)^2, i < l
    u -= floor(u);
    v -= floor(v);
    float x = u * n - 0.5, y = v * n - 0.5;
    float fx0 = floor(x), fy0 = floor(y);
    float fx = x - fx0, fy = y - fy0;
    int x0 = ((int)fx0 % n + n) % n, y0 = ((int)fy0 % n + n) % n;
    int x1 = (x0 + 1) % n, y1 = (y0 + 1) % n;
    int r0 = o + (n - 1 - y0) * n, r1 = o + (n - 1 - y1) * n;
    float a00 = _PebbleCanyonTex[r0 + x0], a10 = _PebbleCanyonTex[r0 + x1];
    float a01 = _PebbleCanyonTex[r1 + x0], a11 = _PebbleCanyonTex[r1 + x1];
    float a = a00 + (a10 - a00) * fx;
    float b = a01 + (a11 - a01) * fx;
    return a + (b - a) * fy;
}

float MC_PCanTex(float u, float v, float lod)
{
    lod = clamp(lod, 0.0, MC_PCAN_LEVELS - 1);
    float fl = floor(lod);
    int l0 = (int)fl;
    float t = lod - fl;
    // one inlined sampler: [loop] over the (at most two) levels
    float r = 0.0, first = 0.0;
    int cnt = (t <= 0.0 || l0 >= MC_PCAN_LEVELS - 1) ? 1 : 2;
    [loop] for (int k = 0; k < cnt; k++)
    {
        float s = MC_PCanSampleLevel(l0 + k, u, v);
        if (k == 0) first = s; else r = s;
    }
    return cnt == 1 ? first : first + (r - first) * t;
}

float MC_PCanSMax(float a, float b, float s)
{
    float h = saturate(0.5 + 0.5 * (a - b) / s);
    return b + (a - b) * h + h * (1.0 - h) * s;
}

float MC_PCanSMin(float a, float b, float s)
{
    float h = saturate(0.5 + 0.5 * (b - a) / s);
    return b + (a - b) * h - h * (1.0 - h) * s;
}

float MC_PCanTunnelDist(float x, float y, float z, float k, PebbleCanyonParams p)
{
    float ph = p.canyonSpacing > 0.0 ? (float)MC_Hash((uint)(int)k, 0x5EEDu, p.seed) * (1000.0 / 4294967296.0) : 0.0;
    float zz = z + ph;
    float px = k * p.canyonSpacing + p.pathAmpA * sin(zz * p.pathFreqA);
    float py = p.pathAmpB * cos(zz * p.pathFreqB) + p.pathDrift * (sin(zz * p.pathDriftFreq) - 1.0);
    float dx = (x - px) * p.squashX, dy = (y - py) * p.squashY;
    return sqrt(dx * dx + dy * dy);
}

float EvaluatePebbleCanyonDensity(float3 worldPos, PebbleCanyonParams p, float fw)
{
    float s = max(0.01, p.scale), inv = 1.0 / s;
    float x = worldPos.x * inv, y = worldPos.y * inv, z = worldPos.z * inv, fwU = fw * inv;

    float lod = fwU > 0.0 ? log2(fwU * (MC_PCAN_SIZE / 16.0)) + p.pebbleLodBias : p.pebbleLodBias;
    float tx = MC_PCanTex(x * 0.0625 + x * 0.0125, z * 0.0625 + y * 0.0125, lod);

    const float kTau = 6.2831853;
    float f1 = MC_DetailFade(fwU, kTau / 0.25);
    float f2 = MC_DetailFade(fwU, kTau / 0.375);
    float qx = x * 0.25, qy = y * 0.25, qz = z * 0.25;
    float h = 0.222 * f1 * (sin(qx) * cos(qy) + sin(qy) * cos(qz) + sin(qz) * cos(qx))
            + 0.111 * f2 * (sin(qx * 1.5) * cos(qy * 1.5) + sin(qy * 1.5) * cos(qz * 1.5) + sin(qz * 1.5) * cos(qx * 1.5));
    float d = y + h * p.hillAmp;

    float fw2 = MC_DetailFade(fwU, kTau / 0.5) * p.wallDetail;
    float h2 = fw2 * sin(x * 0.5 + h) * sin(y * 0.5 + h) * sin(z * 0.5 + h);

    float L;
    if (p.canyonSpacing > 0.0)
    {
        float k = floor(x / p.canyonSpacing + 0.5);
        float k2 = x - k * p.canyonSpacing >= 0.0 ? k + 1.0 : k - 1.0;
        // [loop]: one inlined MC_PCanTunnelDist. The neighbour canyon is skipped
        // (exactly: SMin is min once |La - Lb| >= 2) when even its nearest
        // possible axis is 2 further than La -- everywhere but near the ridge.
        float La = 0.0, Lb = 0.0;
        float lbB = p.squashX * max(0.0, p.canyonSpacing - abs(x - k * p.canyonSpacing) - abs(p.pathAmpA));
        int cnt = 2;
        [loop] for (int j = 0; j < cnt; j++)
        {
            float Lj = MC_PCanTunnelDist(x, y, z, j == 0 ? k : k2, p);
            if (j == 0) { La = Lj; if (lbB >= La + 2.0) cnt = 1; }
            else Lb = Lj;
        }
        L = cnt == 1 ? La : MC_PCanSMin(La, Lb, 2.0);
    }
    else L = MC_PCanTunnelDist(x, y, z, 0.0, p);
    float tnl = p.tunnelRadius - L + h2 + (1.0 - tx) * p.pebbleTunnel;
    float map = MC_PCanSMax(d, tnl, p.tunnelBlend) - tx * p.pebbleAmp + tnl * p.tunnelReinforce;
    return -map * s;
}

#endif
