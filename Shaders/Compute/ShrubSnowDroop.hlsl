#ifndef SHRUB_SNOW_DROOP_INCLUDED
#define SHRUB_SNOW_DROOP_INCLUDED
// Snow droop, HLSL twin of Scripts/Shrub/ShrubSnowDroop.cs (GPU trees plan Task 7k; agreed with the weather / wood
// session). Keep both twins identical: same constants, same rules (relative to parent, restDir before droop, clamp at
// straight down). Pure; springing is the caller's job. Units: kg/m2, 0..1, metres, radians.

#define SNOW_DROOP_K            1.5e-6
#define SNOW_DROOP_FLOOR_RADIUS 0.035
#define SNOW_DROOP_MAX_ANGLE    1.2

float ShrubSnowDroopAngle(float loadKgPerM2, float bends, float radiusM, float lengthM, uint level, float3 restDir)
{
    if (level == 0u) return 0.0;
    float load = max(0.0, loadKgPerM2), b = saturate(bends), len = max(0.0, lengthM);
    float r = max(0.0, radiusM), f = SNOW_DROOP_FLOOR_RADIUS;
    float m = dot(restDir, restDir);
    if (m < 1e-12) return 0.0;
    float y = restDir.y * rsqrt(m);
    float flat = sqrt(max(0.0, 1.0 - y * y));
    float a = SNOW_DROOP_K * load * b * len * flat / (r * r * r + f * f * f);
    return min(SNOW_DROOP_MAX_ANGLE, a);
}

float3 ShrubSnowDroopTurn(float3 dirAfterParent, float3 restDir, float angle)
{
    float m = dot(dirAfterParent, dirAfterParent);
    if (m < 1e-12) return dirAfterParent;
    float3 d = dirAfterParent * rsqrt(m);
    float2 h = d.xz;
    if (dot(h, h) < 1e-10) h = restDir.xz;
    if (dot(h, h) < 1e-10 || angle <= 0.0) return d;
    h = normalize(h);
    float e = asin(clamp(d.y, -1.0, 1.0));
    float e2 = max(e - angle, -1.57079632679);
    float c = cos(e2), s = sin(e2);
    return float3(h.x * c, s, h.y * c);
}

#endif
