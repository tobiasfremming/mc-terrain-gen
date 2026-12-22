// World Domain: the large-scale world map, ported from the user's Shadertoy "worlddomain" (Common tab).
// Faithful port: every constant that was a GLSL const is a global here (set by WorldDomainSimulator from
// WorldDomainSettings) with the Shadertoy value as its default; the formulas are unchanged.
// Channel meanings: Scripts/WorldDomain/WORLD_DOMAIN.md.
#ifndef WORLD_DOMAIN_COMMON_INCLUDED
#define WORLD_DOMAIN_COMMON_INCLUDED

#define WD_PI 3.14159265359

// ---- globals (Shadertoy consts / uniforms) ----
float2 _WD_Resolution;      // iResolution.xy
int2   _WD_HydroSize;       // hydroSize(iResolution.xy)
float  _WD_SeaLevel;        // SEA_LEVEL 0.67
float  _WD_WorldScale;      // WORLD_SCALE 1.75
float2 _WD_TerrainOffset;   // Shadertoy iMouse offset m; (-0.1,-0.1) = mouse never clicked
int    _WD_Reset;           // iFrame == 0

// Buffer A
float  _WD_VolcanicRegionScale;  // 1.8
float  _WD_VolcanicRegionMin;    // 0.55
float  _WD_VolcanicRegionMax;    // 0.88
// Buffer B
float  _WD_SlopeRadius;          // 0.012
float  _WD_ReliefRadius;         // 0.08
float  _WD_MaxCoastDistance;     // 0.35
float  _WD_PressureRadius;       // 0.20
// Buffer C
float  _WD_GradientRadius;       // 0.04
float  _WD_CoriolisStrength;     // 2.0
float  _WD_PressureForce;        // 0.4
float  _WD_HydroEps;             // 0.00002
// Buffer D
float  _WD_TransportStep;        // 0.065
float  _WD_TransportBlend;       // 0.72
float  _WD_UpliftStrength;       // 0.16
float  _WD_RainVisualScale;      // 15
// Image
float  _WD_MajorRiverFlow;       // 0.00018
float  _WD_LakeMinDepth;         // 0.012
float  _WD_DepositThreshold;     // 0.00002

#define HYDRO_UNREACHED 2.0

SamplerState sampler_linear_clamp;

// ---- noise ----
float2 wdHash2D(float2 p)
{
    p = float2(dot(p, float2(128.1, 351.7)),
               dot(p, float2(269.5, 183.3)));
    return -1.0 + 2.0 * frac(sin(p) * 43758.5453);
}

float wdPerlin(float2 uv)
{
    float2 fuv = floor(uv);
    float2 cuv = ceil(uv);

    float2 c0 = float2(fuv.x, cuv.y);
    float2 c1 = float2(cuv.x, cuv.y);
    float2 c2 = float2(fuv.x, fuv.y);
    float2 c3 = float2(cuv.x, fuv.y);

    float g0 = dot(wdHash2D(c0), uv - c0);
    float g1 = dot(wdHash2D(c1), uv - c1);
    float g2 = dot(wdHash2D(c2), uv - c2);
    float g3 = dot(wdHash2D(c3), uv - c3);

    float2 t = uv - fuv;
    return lerp(lerp(g2, g3, t.x), lerp(g0, g1, t.x), t.y);
}

float wdPerlinOctave(float2 uv, int oct, float freq, float amp, float persistance)
{
    float total = 0.0;
    float maxv = 0.0;
    [loop] for (int i = 0; i < oct; i++)
    {
        total += wdPerlin(uv * freq) * amp;
        maxv += amp;
        amp *= persistance;
        freq *= 2.25;
    }
    return total / maxv + 0.63;
}

float wdFbm(float2 uv) { return wdPerlinOctave(uv, 6, 2.0, 1.0, 0.5); }

float2 wdWorldUVScale(float2 resolution)
{
    return float2(resolution.y / resolution.x, 1.0) / _WD_WorldScale;
}

bool wdOutsideMap(float2 uv) { return any(uv < 0.0) || any(uv > 1.0); }

// ---- baseline precipitation ----
float wdBasePrecipitation(float2 uv, float2 p, float height, float coastDistance)
{
    float lat = abs(uv.y * 2.0 - 1.0);
    float coastal = height < _WD_SeaLevel ? 1.0 : exp(-coastDistance * 3.5);

    float tropical  = exp(-pow(lat / 0.24, 2.0));               // equatorial rain belt
    float dryBelt   = exp(-pow(abs(lat - 0.34) / 0.14, 2.0));   // subtropical dry belt
    float temperate = exp(-pow(abs(lat - 0.65) / 0.20, 2.0));   // temperate rain belt
    float variation = wdFbm(p * 0.65 + float2(61.2, 19.7)) - 0.63;

    float rain = 0.28 + tropical * 0.27 - dryBelt * 0.18 + temperate * 0.10
               + coastal * 0.30 + variation * 1.25;
    rain *= lerp(1.0, 0.65, smoothstep(0.75, 1.0, lat));        // drier poles
    return saturate(rain);
}

// ---- temperature ----
float wdTemperature(float2 uv, float2 p, float height)
{
    float lat = abs(uv.y * 2.0 - 1.0);
    float landHeight = max(height - _WD_SeaLevel, 0.0);
    float oceanDepth = max(_WD_SeaLevel - height, 0.0);

    float baseTemperature = lerp(1.0, 0.20, pow(lat, 1.2));
    float mountainHeight = saturate(landHeight / 0.25);
    float elevationCooling = pow(mountainHeight, 3.0) * 0.85;

    float depth = saturate(oceanDepth / 0.30);
    float oceanMask = 1.0 - step(_WD_SeaLevel, height);
    float oceanCooling = oceanMask * 0.30 + depth * depth * 0.60;

    float variation = wdFbm(p * 0.45 + float2(17.2, 83.1)) - 0.63;
    float temperature = baseTemperature - elevationCooling - oceanCooling + variation * 0.45;
    return saturate(temperature);
}

float wdMoistureAvailability(float precipitation, float temperature)
{
    float evaporationDemand = lerp(0.20, 0.6, temperature);
    return precipitation / (precipitation + evaporationDemand);
}

// ---- hydrology grid ----
static const int2 D8[8] = {
    int2( 1,  0), int2( 1,  1), int2( 0,  1), int2(-1,  1),
    int2(-1,  0), int2(-1, -1), int2( 0, -1), int2( 1, -1)
};

bool  wdHydroInside(int2 c, int2 g) { return all(c >= 0) && all(c < g); }
float2 wdHydroUV(int2 c, int2 g)    { return (float2(c) + 0.5) / float2(g); }

#endif
