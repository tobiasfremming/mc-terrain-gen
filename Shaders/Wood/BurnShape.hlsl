// How burning wood changes its shape: the same sums as Scripts/Fire/BurnShape.cs, where they are explained. Change both. No resources, no constants.
#ifndef BURN_SHAPE_HLSL
#define BURN_SHAPE_HLSL

float BurnMean(float gone) { return sqrt(saturate(1.0 - gone)); }
float BurnLumps(float s, float a, float seed) { return 0.45 * sin(s * 23.0 + a + seed * 6.3) + 0.33 * sin(s * 41.0 - 2.0 * a + seed * 11.0) + 0.22 * sin(s * 67.0 + 3.0 * a + seed * 17.0); }
float BurnUneven(float gone, float facing, float s, float a, float seed) { float g = saturate(gone); return 1.0 - g * (2.0 - g) * (0.28 * max(facing, 0.0) + 0.15 * (1.0 + BurnLumps(s, a, seed))); }
float BurnEnd(float gone, float toEnd, float radius) { float x = 1.0 - saturate(toEnd / (1.3 * max(radius, 1e-4))); return 1.0 - saturate(1.6 * gone) * (1.0 - sqrt(max(0.0, 1.0 - x * x))); }
float BurnSplit(float charred, float radius, float s, float a, float seed, float wide)
{
    float most = 0.0;
    [unroll] for (int k = 0; k < 3; k++)
    {
        float d = a - (2.1 * k + seed * 6.2832 + 0.35 * sin(s * 9.0 + 2.0 * k)); d -= 6.2832 * floor(d / 6.2832 + 0.5);
        most = max(most, saturate(1.0 - abs(d) / wide) * saturate(0.3 + 1.5 * sin(s * 7.0 + 3.0 * k + seed * 9.0)));
    }
    return most * smoothstep(0.35, 1.0, charred) * smoothstep(0.015, 0.035, radius);
}
float BurnSupple(float radius) { float r = radius / 0.011; return 1.0 / (1.0 + r * r); }
float3 BurnBend(float charred, float3 side, float radius, float s, float seed)
{
    float c = saturate(charred), k = 0.045 / max(radius, 0.002) * BurnSupple(radius) * c * sqrt(c);
    return float3(0.8 * side.x + 0.45 * sin(s * 9.0 + seed * 13.0), 0.0, 0.8 * side.z + 0.45 * sin(s * 7.0 + 2.0 + seed * 21.0)) * k;
}
float BurnTwist(float charred, float radius, float s, float seed) { return 7.0 * saturate(charred) * BurnSupple(radius) * sin(s * 5.0 + seed * 29.0); }
float BurnSag(float gone) { return 1.2 * smoothstep(0.35, 0.9, gone); }
void BurnLeaf(float charred, float seed, out float size, out float curl) { float c = saturate(1.5 * charred - 0.5 * seed); c = c * c * (3.0 - 2.0 * c); size = 1.0 - 0.45 * c; curl = c * (1.6 + 1.8 * seed); }
#endif
