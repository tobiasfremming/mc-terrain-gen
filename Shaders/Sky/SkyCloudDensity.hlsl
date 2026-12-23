// Cloud shapes of the V10 sky: the eleven kinds of ShadertoyV9_9/Image.glsl (535-1020) as a run-time switch, their lifecycle and regional
// weather, the cached cloud map and the sun-depth volume. Set by Scripts/Sky/SkyClouds.cs. Include after SkyShared.hlsl or alone.
// Positions: rel = km east / north of the main camera (_SkyWorld.xy), h = altitude in km. The noise is fixed to the world and carried by each
// layer's displacement; the CPU folds camera, displacement and seed into one phase per noise read (_SkyCloudN), so nothing loses precision.
#ifndef MC_SKY_CLOUD_DENSITY_INCLUDED
#define MC_SKY_CLOUD_DENSITY_INCLUDED
#include "SkyShared.hlsl"

// Every kind of cloud that places can have is a layer of its own ("deck") with its own shell, caches and drift; how much of it stands where follows from the
// weather map (ClPlace). 0 Ns, 1 Sc or St, 2 Cu, 3 Ac, 4 As, 5 Cb, 6 Ci or Cc, 7 Cs; without a weather map 0 low, 6 high and 3 the third of the settings.
#define CL_LAYERS 8
#define CL_TOWERS 8
#define CL_STORM 5
#define CL_AZIMUTHS 128
#define CL_VOL_D 16.0        // slices of one layer in _SkyCloudSunDepth
#define CL_LOBE 0.84         // the noise's own extremes: no lobe is higher, no fine read above 0.88 (measured on the volume, with room)
#define CL_FINE 0.88
// (new names: the Editor keeps the size a global array once had)
#define _SkyCloudL _SkyDeckL
#define _SkyCloudN _SkyDeckN
#define _SkyCloudMapUV _SkyDeckUV
#define _SkyCloudLifeT _SkyDeckLifeT
float4 _SkyCloudL[4 * CL_LAYERS];   // per layer 4: (base, thickness, coverage, density) (scale, feature size, ice, range) (axis xy, seed y, kind) (storm offset xy, erosion, weather class)
float4 _SkyCloudN[6 * CL_LAYERS];   // per layer 6: scale xy and phase xy of a noise read: 0 region, 1..4 the kind's own, 5 life
float4 _SkyCloudMapUV[CL_LAYERS];   // per layer: 1 / extent, phase xy, its place in _SkyCloudSunDepth
float4 _SkyCloudShape;       // billow, detail, turbulence, top variation
float4 _SkyCloudLife;        // amount (0 = off), growth, erosion, unused
float4 _SkyCloudLifeT[CL_LAYERS];   // x clock phase of each layer
float4 _SkyCloudWeather;     // mode 0..4, strength, humidity, instability
float4 _SkyCloudWeatherUV;   // 1 / map size, phase xy, front strength
float4 _SkyCloudFront;       // axis xy, distance (km) of the front at rel = 0, width
float4 _SkyCloudInputArea;   // world km origin xy, size, 1 = on
float4 _SkyCloudPlace;       // x 1 = the decks stand by place, y the cover above which the low clouds close to a sheet, z places in _SkyCloudSunDepth
float4 _SkyTowers[CL_TOWERS];   // the weather's thunder towers: xy km from the main camera, z grown 0..1
float4 _SkyTowerCount;       // x how many, y 1 = these are all there are; else one in every 80 km tile (weather set by hand, settings); z the same, eased
float4 _SkyCloudLight;       // xyz toward the light the sun-depth volume was made for (sun, or moon at night), w 1 while clouds are on
float4 _SkyCloudOrigin;      // xy: this camera minus the main camera, km (march only; 0 for everyone else)

Texture3D<float4> _SkyCloudNoise;          // Buffer D: r shape, g erosion, b weather; texel i holds the value at i / 64
Texture2D<float4> _SkyCloudWeatherTex;     // the four periodic weather fields
Texture2D<float4> _SkyCloudAir;            // over the same area: x rain 0..1, z cover 0..1
Texture2D<float4> _SkyCloudInput;          // r coverage x, g density x, b storm 0..1, a top x
Texture2DArray<float4> _SkyCloudMap;       // per layer 2 slices: (cover, region r, region g, density / 3 of the layer's) (top factor, erosion / 2, 1 where the shape can reach, unused)
Texture3D<float3> _SkyCloudSunDepth;       // the layers stacked in z: optical depth to the light, r own layer beyond the two near samples, g other layers, b own layer whole
SamplerState sky_linear_repeat_sampler;

struct ClLayer { int id, kind; float base, thick, coverage, density, scale, feature, ice, range, seedY, erosion; float2 axis; };
struct ClColumn { float cover; float2 region; float density, top, erosion, reach; };

ClLayer ClGet(int k)
{
    float4 a = _SkyCloudL[k * 4], b = _SkyCloudL[k * 4 + 1], c = _SkyCloudL[k * 4 + 2], e = _SkyCloudL[k * 4 + 3];
    ClLayer l;
    l.id = k; l.kind = (int)(c.w + 0.5);
    l.base = a.x; l.thick = a.y; l.coverage = a.z; l.density = a.w;
    l.scale = b.x; l.feature = b.y; l.ice = b.z; l.range = b.w;
    l.axis = c.xy; l.seedY = c.z; l.erosion = e.z;
    return l;
}
bool ClActive(ClLayer l) { return l.coverage > 0.0 && l.density > 0.0; }
float ClFade(ClLayer l, float t) { return 1.0 - smoothstep(l.range * (49.0 / 115.0), l.range, t); }

float3 ClNoise(float3 c) { return _SkyCloudNoise.SampleLevel(sky_linear_repeat_sampler, c + 0.5 / 64.0, 0.0).rgb; }
// read i of layer k at xz (world axes, or along the layer's axis) and noise height y
float3 ClRead(int k, int i, float2 xz, float y)
{
    float4 n = _SkyCloudN[k * 6 + i];
    float2 u = xz * n.xy + n.zw;
    return ClNoise(float3(u.x, y, u.y));
}
float2 ClFlow(float2 x, ClLayer l) { return float2(dot(x, l.axis), dot(x, float2(-l.axis.y, l.axis.x))); }

// ---- regional weather and lifecycle: slow fields of a column ----
float ClFrontEnvelope(float2 rel, float perturb, int level, bool warm)
{
    float width = max(5.0, _SkyCloudFront.w);
    float dist = dot(rel, _SkyCloudFront.xy) + _SkyCloudFront.z + (perturb - 0.5) * width * 1.10;
    float lead, spread, tail;
    if (warm)
    {
        lead = level == 2 ? 1.05 : level == 1 ? 0.42 : -0.18;
        spread = level == 2 ? 0.98 : level == 1 ? 0.80 : 0.67;
        tail = level == 0 ? 0.34 : 0.0;
    }
    else
    {
        lead = level == 2 ? 0.75 : level == 1 ? 0.26 : level == 3 ? 0.06 : -0.10;
        spread = level == 2 ? 0.68 : level == 1 ? 0.45 : level == 3 ? 0.26 : 0.37;
        tail = level == 0 ? 0.22 : 0.0;
    }
    float x = (dist / width - lead) / spread;
    float wake = tail * smoothstep(-2.1, -0.85, dist / width) * (1.0 - smoothstep(-0.65, 0.0, dist / width));
    return saturate(exp(-1.35 * x * x) + wake) * _SkyCloudWeatherUV.w;
}
void ClWeather(float2 rel, int level, inout float coverage, inout float density)
{
    int mode = (int)(_SkyCloudWeather.x + 0.5);
    if (mode == 0 || _SkyCloudWeather.y <= 0.0) return;
    float4 fields = _SkyCloudWeatherTex.SampleLevel(sky_linear_repeat_sampler, rel * _SkyCloudWeatherUV.x + _SkyCloudWeatherUV.yz, 0.0);
    float regional = fields[level], pressure = fields.w;
    float humidity = saturate(regional + (_SkyCloudWeather.z - 0.50) * 1.12);
    float unstable = saturate(pressure + (_SkyCloudWeather.w - 0.50) * 1.2);
    bool fronts = mode == 2 || mode == 3;
    float front = fronts ? ClFrontEnvelope(rel, pressure, level, mode == 2) : 0.0;
    float moist = saturate(humidity + front * 0.42);
    float potential = smoothstep(0.24, 0.70, moist);
    if (mode == 4 || level == 3) potential *= smoothstep(0.26, 0.76, unstable);
    if (fronts) potential = max(potential * 0.50, front * 0.91);
    float cover = saturate(coverage * lerp(0.08, 1.78, potential) + front * 0.31);
    float factor = smoothstep(0.015, 0.26, potential) * lerp(0.56, 1.27, moist);
    float amount = saturate(_SkyCloudWeather.y);
    coverage = lerp(coverage, cover, amount);
    density *= lerp(1.0, factor, amount);
}
// How much of deck k (0..1) stands where the weather has this much rain, cover, thunder. Two neighbours overlap: between them there is no gap. The middles
// are WeatherRules.Cloud's limits; SkyDecks.Place in SkyWeather.cs is the same.
float ClPlace(int k, float rain, float cover, float thunder)
{
    // round a tower the rain is the tower's own, and its anvil the veil: only what falls beside that makes rain clouds
    rain = lerp(rain, saturate(1.0 - (1.0 - rain) / max(0.05, 1.0 - 0.95 * thunder)), _SkyTowerCount.z);
    cover *= 1.0 - 0.50 * smoothstep(0.0, 0.25, thunder) * _SkyTowerCount.z;      // and the cover the tower itself: no sheet round its foot
    float high0 = smoothstep(0.20, 0.40, thunder) * (1.0 - _SkyTowerCount.z);
    float wet = smoothstep(0.28, 0.42, rain), sheet = smoothstep(_SkyCloudPlace.y - 0.03, _SkyCloudPlace.y + 0.04, cover), veil = smoothstep(0.51, 0.575, cover);
    float free = 1.0 - smoothstep(0.04, 0.12, thunder), high = max(smoothstep(0.14, 0.26, rain), high0), w = 1.0;
    if (k == 0) w = 1.6 * wet;
    else if (k == 1) w = min(1.0, 1.6 * sheet) * min(1.0, 1.6 * (1.0 - wet));
    else if (k == 2) w = min(1.0, 1.6 * (1.0 - sheet)) * min(1.0, 1.6 * (1.0 - wet));
    else if (k == 3) w = min(1.0, 1.6 * (1.0 - veil)) * free;
    else if (k == 4) w = min(1.0, 1.6 * veil) * free;
    else if (k == 6) w = 1.6 * (1.0 - high);
    else if (k == 7) w = 1.6 * high;
    return saturate(w);
}
float ClPlaceAt(float2 rel, int k)
{
    float2 uv = (rel + _SkyWorld.xy - _SkyCloudInputArea.xy) / _SkyCloudInputArea.z;
    float4 a = _SkyCloudAir.SampleLevel(sky_linear_clamp_sampler, uv, 0.0);
    float w = ClPlace(k, a.x, a.z, _SkyCloudInput.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).b);
    // the air sinks round a tower: few puffs at its foot, no flecks before it. It stands free, and is its own rain cloud
    if (k == 0 || k == 2 || k == 3) [loop] for (int i = 0; i < (int)_SkyTowerCount.x; i++)
    {
        float r = length(rel - _SkyTowers[i].xy);
        w *= 1.0 - (k == 2 ? 0.75 * (1.0 - smoothstep(12.0, 22.0, r)) : k == 0 ? 1.0 - smoothstep(11.0, 24.0, r) : 1.0 - smoothstep(18.0, 45.0, r)) * _SkyTowers[i].z * _SkyTowerCount.z;
    }
    return w;
}
// How much of the land round a place, 4, 8 and 12 km off, has the rain cloud too.
float ClRainWide(float2 rel)
{
    float sum = 0.0;
    [unroll] for (int i = 0; i < 18; i++)
    {
        float2 way; sincos((i + (i / 6) / 3.0) * SKY_PI / 3.0, way.x, way.y);
        sum += ClPlaceAt(rel + way * 4.0 * (i / 6 + 1), 0);
    }
    return sum / 18.0;
}
// Everything about a column that does not depend on height, straight from the noise.
ClColumn ClColumnDirect(float2 rel, ClLayer l)
{
    ClColumn c;
    float coverage = l.coverage, density = l.density;
    c.top = 1.0; c.erosion = l.erosion; c.reach = 1.0;
    if (_SkyCloudInputArea.w > 0.5)
    {
        float2 uv = (rel + _SkyWorld.xy - _SkyCloudInputArea.xy) / _SkyCloudInputArea.z;
        float4 w = _SkyCloudInput.SampleLevel(sky_linear_clamp_sampler, uv, 0.0);
        coverage = saturate(coverage * w.r); density *= w.g; c.top *= saturate(w.a);
        if (_SkyCloudPlace.x > 0.5) { float here = ClPlaceAt(rel, l.id); coverage *= here; density *= min(1.0, 2.0 * here);
            // the rain cloud is as high as it is wide: a few wet cells of the weather would stand there as a smooth block 4 km high
            [branch] if (l.id == 0) c.top *= here > 0.0 ? lerp(0.16, 1.0, smoothstep(0.10, 0.85, ClRainWide(rel))) : 0.16;
        }
        if (l.kind == 6 && _SkyTowerCount.y < 0.5) density *= smoothstep(0.05, 0.45, w.b);      // towers stand only where the weather has a storm
        if (l.kind == 6 && _SkyTowerCount.y > 0.5) { coverage = 0.8 * l.coverage; c.top = 1.0; }     // the tower itself says how big it is
    }
    ClWeather(rel, (int)(_SkyCloudL[l.id * 4 + 3].w + 0.5), coverage, density);
    float amount = saturate(_SkyCloudLife.x);
    if (amount > 0.0)
    {
        float3 age = ClRead(l.id, 5, rel, 0.27 + l.seedY * 0.021);
        float phase = frac(_SkyCloudLifeT[l.id].x + age.r * 0.91 + age.g * 0.22);
        float decay = smoothstep(0.57, 0.96, phase);
        float activity = smoothstep(0.035, 0.35, phase) * (1.0 - decay);
        float height = smoothstep(0.08, 0.51, phase) * (1.0 - smoothstep(0.72, 1.0, phase));
        coverage *= lerp(1.0, lerp(0.08, 1.06, activity), amount);
        density *= lerp(1.0, lerp(0.025, 1.08, activity), amount);
        c.top *= lerp(1.0, lerp(0.26, 1.0, height), amount * saturate(_SkyCloudLife.y));
        c.erosion = clamp(c.erosion + amount * _SkyCloudLife.z * decay * (1.0 - smoothstep(0.90, 1.0, phase)) * 0.73, 0.0, 1.65);
    }
    c.density = density; c.region = 0.5; c.cover = coverage;
    if (l.kind != 6)
    {
        float3 region = ClRead(l.id, 0, rel, 0.37);
        c.region = region.rg;
        c.cover = saturate(coverage + (region.b - 0.5) * (l.kind == 0 ? 0.9 : 0.88));
    }
    if (coverage < 0.0001 || density < 0.0001) c.cover = 0.0;
    return c;
}
ClColumn ClColumnMap(float2 rel, int k)
{
    float2 uv = rel * _SkyCloudMapUV[k].x + _SkyCloudMapUV[k].yz;
    float4 a = _SkyCloudMap.SampleLevel(sky_linear_repeat_sampler, float3(uv, k * 2), 0.0);
    float4 b = _SkyCloudMap.SampleLevel(sky_linear_repeat_sampler, float3(uv, k * 2 + 1), 0.0);
    ClColumn c;
    c.cover = a.x; c.region = a.yz; c.density = a.w * 3.0 * _SkyCloudL[k * 4].w; c.top = b.x; c.erosion = b.y * 2.0; c.reach = b.z;
    return c;
}

// ---- shapes: x extinction / km, y how deep inside (0..1, a proxy, not a distance) ----
// f 0..1 through the layer, detail 0..1 how much of the fine shape is wanted
float2 ClCustom(float2 rel, float h, float f, float detail, ClLayer l, ClColumn c)
{
    float2 result = 0.0;
    float top = lerp(0.91, lerp(0.57, 1.0, smoothstep(0.22, 0.68, lerp(c.region.x, c.region.y, 0.24))), _SkyCloudShape.w);
    float profile = smoothstep(0.0, 0.08, f) * (1.0 - smoothstep(top * 0.60, top, f));
    [branch] if (profile >= 0.001)
    {
        rel += _SkyCloudShape.z * l.scale * (c.region - 0.5) * 3.4 * f;
        float y = (h + l.seedY) * 1.18;
        float d = ClRead(l.id, 1, rel, y * _SkyCloudN[l.id * 6 + 1].x).r - lerp(0.72, 0.26, c.cover) - 0.39 * (1.0 - profile);
        float amount = 0.32 * _SkyCloudShape.x * detail, fineBound = 0.15 * (CL_FINE - 0.5) * _SkyCloudShape.y * detail;
        [branch] if (d + amount * (2.0 * CL_LOBE - 1.0) + fineBound > 0.0)
        {
            [branch] if (amount > 0.001)
            {
                float3 cell = ClRead(l.id, 2, rel, y * _SkyCloudN[l.id * 6 + 2].x + 0.81);
                d += amount * (2.0 * lerp(cell.r, cell.g, 0.72) - 1.0);
            }
            [branch] if (d + fineBound > 0.0)
            {
                float fringe = 1.0 - smoothstep(0.02, 0.24, d);
                [branch] if (detail > 0.001 && fringe > 0.001)
                {
                    float fine = ClRead(l.id, 3, rel, y * _SkyCloudN[l.id * 6 + 3].x + 0.23).g;
                    d += 0.15 * _SkyCloudShape.y * detail * fringe * (fine - 0.5);
                    d -= 0.14 * c.erosion * detail * fringe * (1.0 - fine) * (1.0 - fine);
                }
                result.x = smoothstep(0.0, lerp(0.34, 0.15, detail), d) * profile * c.density * 6.4;
                result.y = smoothstep(0.005, 0.22, d) * sqrt(profile);
            }
        }
    }
    return result;
}
float2 ClPuffy(float2 rel, float f, float detail, ClLayer l, ClColumn c)
{
    float2 result = 0.0;
    bool cu = l.kind == 1, sc = l.kind == 2, ac = l.kind == 4;
    float2 flow = ClFlow(rel, l);
    float y = f * (cu ? 0.65 : sc ? 0.52 : ac ? 0.59 : 0.47) + 0.28;
    float3 n = ClRead(l.id, 1, flow, y);
    float topBase = cu ? lerp(0.48, 0.99, smoothstep(0.27, 0.72, n.r)) : lerp(0.78, 0.99, smoothstep(0.24, 0.72, c.region.x));
    float top = lerp(0.94, topBase, _SkyCloudShape.w);
    float profile = smoothstep(0.0, cu ? 0.095 : 0.17, f) * (1.0 - smoothstep(top * (cu ? 0.65 : 0.78), top, f));
    float field = lerp(n.r, n.g, cu ? 0.22 : sc ? 0.36 : 0.52) - lerp(0.74, 0.25, c.cover) - 0.32 * (1.0 - profile);
    float maxLobe = (0.38 * (CL_LOBE - 0.5) * _SkyCloudShape.x + 0.15 * (CL_FINE - 0.5) * _SkyCloudShape.y) * detail;
    [branch] if (profile >= 0.001 && field + maxLobe > 0.0)
    {
        [branch] if (detail > 0.001)
        {
            float3 cell = ClRead(l.id, 2, flow, y * 2.75 + 0.71);
            field += 0.38 * _SkyCloudShape.x * detail * (lerp(cell.r, cell.g, 0.72) - 0.5);
            float fringe = 1.0 - smoothstep(0.02, 0.23, field);
            [branch] if (fringe > 0.001)
            {
                float erosion = ClRead(l.id, 3, flow, y * 8.0 + 0.41).g;
                field += 0.15 * _SkyCloudShape.y * detail * fringe * (erosion - 0.5);
                field -= 0.14 * c.erosion * detail * fringe * (1.0 - erosion) * (1.0 - erosion);
            }
        }
        result.x = smoothstep(0.0, lerp(0.31, 0.14, detail), field) * profile * c.density * (cu ? 6.8 : sc ? 5.1 : ac ? 4.0 : 2.35);
        result.y = smoothstep(0.005, 0.23, field) * sqrt(profile);
    }
    return result;
}
float2 ClSheet(float2 rel, float f, float detail, ClLayer l, ClColumn c)
{
    float2 result = 0.0;
    float rainy = l.kind == 10 ? 1.0 : 0.0, low = l.kind == 3 ? 1.0 : 0.0;
    float ceiling = lerp(0.92, 0.76 + 0.24 * c.region.x, _SkyCloudShape.w);
    float profile = smoothstep(0.0, lerp(0.13, 0.22, rainy), f) * (1.0 - smoothstep(ceiling * 0.72, ceiling, f));
    [branch] if (profile >= 0.001)
    {
        float2 wind = ClFlow(rel, l);
        float field = lerp(c.region.x, ClRead(l.id, 1, wind, f * 0.36 + 0.24).r, 0.65) - lerp(0.70, 0.15, c.cover) - 0.21 * (1.0 - profile);
        [branch] if (detail > 0.001 && low > 0.5 && abs(field) < 0.22)
            field += (ClRead(l.id, 2, wind, f * 0.6 + 0.17).g - 0.50) * 0.12 * detail * _SkyCloudShape.y;
        result.x = smoothstep(0.0, lerp(0.26, 0.17, detail), field) * profile * c.density * (rainy > 0.5 ? 9.2 : low > 0.5 ? 6.9 : 2.2);
        result.y = smoothstep(0.005, 0.27, field) * sqrt(profile);
    }
    return result;
}
float2 ClIce(float2 rel, float f, float detail, ClLayer l, ClColumn c)
{
    float2 uv = ClFlow(rel, l);
    float veil = l.kind == 9 ? 1.0 : 0.0;
    float broad = ClRead(l.id, 1, uv, 0.38).r;
    uv.y += (broad - 0.5) * 5.2 * l.scale + 3.5 * l.scale * f * f * _SkyCloudShape.z;
    float fibers = ClRead(l.id, 2, uv, f * 0.58 + 0.26).r;
    float field = lerp(fibers, broad, veil * 0.82 + (1.0 - veil) * 0.15) - lerp(0.73, 0.26, c.cover);
    [branch] if (detail > 0.001 && veil < 0.5)
    {
        float thread = ClRead(l.id, 3, uv, f * 0.82 + 0.41).g;
        field += (thread - 0.48) * 0.24 * detail * _SkyCloudShape.y - 0.085 * c.erosion * (1.0 - thread) * detail;
    }
    float profile = smoothstep(0.0, 0.24, f) * (1.0 - smoothstep(0.65, 1.0, f));
    float sigma = smoothstep(0.0, lerp(0.32, 0.19, detail), field) * profile;
    return float2(sigma * c.density * lerp(1.45, 0.94, veil), smoothstep(0.02, 0.30, field) * profile * 0.65);
}
// The thunder towers: a trunk with its anvil, shoulders and a feeder; all of them in one noise. The storm's shape round one place, flow = km from it along the
// layer's axis. grown 0..1: a young one is lower and thinner, its anvil comes last. x the envelope, y how much of it is anvil.
float ClTowerCircle(float scale) { return 10.0 + 17.0 * scale; }      // the whole cell lies inside
// Of a tower of the weather: a place as seen from the middle of the ellipse that holds all of it, its rim at length 1.
float2 ClTowerRim(float2 flow, float grown, float scale) { return (flow - float2(7.0 * scale, 0.0) * lerp(0.4, 1.0, grown)) / (float2(21.0, 13.5) * scale * lerp(0.5, 1.0, grown)); }
float2 ClTower(float2 flow, float f, float grown, float3 shapeW, float scale, ClColumn c)
{
    f /= lerp(0.22, 1.0, grown);
    float2 result = 0.0;
    [branch] if (f < 1.0)
    {
        float radius = scale * lerp(3.8, 7.8, saturate(c.cover)) * lerp(0.40, 1.0, grown);
        float trunkR = radius * lerp(0.76, 1.20, smoothstep(0.05, 0.66, f));
        float trunk = (1.0 - smoothstep(0.55, 1.23, length((flow - float2(3.6 * f * f, 0.0)) / float2(trunkR, trunkR * 0.85)))) *
            smoothstep(0.0, 0.05, f) * (1.0 - smoothstep(0.81, 0.97, f));
        float anvilHeight = smoothstep(0.65, 0.79, f) * (1.0 - smoothstep(0.89, 1.0, f)), spread = lerp(0.35, 1.0, smoothstep(0.55, 1.0, grown));
        float anvil = (1.0 - smoothstep(0.52, 1.05, length((flow - float2(7.0 + 2.5 * f, 0.1) * spread) / (float2(15.5, 6.7) * scale * spread)))) * anvilHeight;
        float2 shift = (shapeW.rg - 0.5) * radius * 0.26;
        float2 sideA = flow - float2(-radius * 0.89, -radius * 0.40) - shift, sideB = flow - float2(-radius * 0.32, radius * 0.71) + shift;
        float shoulder = (1.0 - smoothstep(0.40, 1.12, length(sideA / (radius * float2(0.75, 0.60))))) * smoothstep(0.0, 0.09, f) * (1.0 - smoothstep(0.48, 0.73, f));
        float feeder = (1.0 - smoothstep(0.37, 1.10, length(sideB / (radius * float2(0.63, 0.68))))) * smoothstep(0.0, 0.07, f) * (1.0 - smoothstep(0.30, 0.58, f));
        result = float2(max(max(trunk, anvil), max(shoulder * 0.93, feeder * 0.89)) * lerp(0.76, 1.18, shapeW.g) * smoothstep(0.0, 0.25, grown), anvilHeight);
    }
    return result;
}
// The same for the towers of the weather, that are seen from far off: a cluster of bulging cells that lean and widen as they rise, on a flat base, and an anvil that
// leaves the top and thins out downwind. seed 0..1 turns and scales the cells, so that no two towers are alike.
static const float4 CL_CELLS[8] = { float4(0.00, 0.00, 0.24, 1.00), float4(0.16, 0.06, 0.52, 0.86), float4(0.40, -0.02, 0.76, 0.74), float4(-0.80, -0.36, 0.13, 0.62),
    float4(-0.30, 0.76, 0.19, 0.66), float4(0.62, -0.60, 0.24, 0.58), float4(-0.52, -0.02, 0.44, 0.56), float4(0.58, 0.46, 0.43, 0.54) };     // along and across the wind, height, size
float2 ClTowerCells(float2 flow, float f, float grown, float seed, float3 shapeW, float scale)
{
    f /= lerp(0.22, 1.0, grown);
    float2 result = 0.0;
    [branch] if (f < 1.0)
    {
        float R = 6.6 * scale * lerp(0.40, 1.0, grown), body = 0.0;
        float2 q = flow / R + (shapeW.rg - 0.5) * 0.35;
        float2 turn; sincos((seed - 0.5) * 2.4, turn.x, turn.y);
        [unroll] for (int i = 0; i < 8; i++)
        {
            float4 c = CL_CELLS[i];
            float size = c.w * (i < 3 ? 1.0 : 0.82 + 0.36 * frac(seed * 7.31 + i * 0.381));
            float2 at = i < 3 ? c.xy : float2(c.x * turn.y - c.y * turn.x, c.x * turn.x + c.y * turn.y);
            float up = (f - c.z) / (0.36 * size);
            float3 d = float3((q - at) / size, up < 0.0 && i != 1 && i != 2 ? 0.35 * up : up);
            body = max(body, 1.0 - smoothstep(0.50, 1.16, length(d)));
        }
        body *= smoothstep(0.0, 0.03, f);
        float spread = lerp(0.35, 1.0, smoothstep(0.55, 1.0, grown)), away = saturate((flow.x + 2.0) / (24.0 * scale * spread));
        float anvilHeight = smoothstep(lerp(0.66, 0.84, away), lerp(0.80, 0.90, away), f) * (1.0 - smoothstep(0.90, 1.0, f));
        float anvil = (1.0 - smoothstep(0.30, 1.05, length((flow - float2(8.5, 0.1) * spread) / (float2(16.5, 7.6) * scale * spread)))) * anvilHeight * smoothstep(0.45, 0.75, grown);
        result = float2(max(body, anvil) * lerp(0.86, 1.14, shapeW.g) * smoothstep(0.0, 0.25, grown), anvil > body ? 1.0 : anvil / max(1e-3, body));
    }
    return result;
}
static uint s_clTowers = 255u;      // a bit for each tower that has to be looked at; the march leaves out those its ray does not come near
float2 ClStorm(float2 rel, float h, float f, float detail, ClLayer l, ClColumn c)
{
    float2 result = 0.0;
    float scale = min(l.scale, 1.75), y = h + l.seedY, edge = ClTowerCircle(scale);
    int count = (int)_SkyTowerCount.x;
    bool list = _SkyTowerCount.y > 0.5;
    float2 tile = list ? 0.0 : SkyMod(rel + _SkyCloudL[l.id * 4 + 3].xy, float2(80.0, 80.0)) - 40.0;
    bool near = !list && dot(tile, tile) < edge * edge;
    uint found = 0;
    [branch] if (list)
    {
        [loop] for (uint m = s_clTowers & ((1u << count) - 1u); m != 0; m &= m - 1)
        {
            uint i = firstbitlow(m); float2 q = ClTowerRim(ClFlow(rel - _SkyTowers[i].xy, l), _SkyTowers[i].z, scale);
            if (dot(q, q) < 1.0) found |= 1u << i;
        }
        near = found != 0;
    }
    else [loop] for (int i = 0; i < count && !near; i++) { float2 q = rel - _SkyTowers[i].xy; near = dot(q, q) < edge * edge; }
    [branch] if (near)      // without the test the reads below cost the whole sky
    {
        float3 shapeW = ClRead(l.id, 1, rel, y * _SkyCloudN[l.id * 6 + 1].x + 0.61);
        float2 env = 0.0;
        if (!list) env = ClTower(ClFlow(tile, l), f, 1.0, shapeW, scale, c);
        else [loop] for (uint m = found; m != 0; m &= m - 1)
        {
            uint j = firstbitlow(m);
            float2 e = ClTowerCells(ClFlow(rel - _SkyTowers[j].xy, l), f, _SkyTowers[j].z, _SkyTowers[j].w, shapeW, scale); if (e.x > env.x) env = e;
        }
        [branch] if (env.x >= 0.005)
        {
            float field = env.x * 0.75 + (ClRead(l.id, 2, rel, y / (12.0 * scale)).r - 0.50) * (list ? 0.62 : 0.90) - 0.29;
            [branch] if (field >= -0.15)
            {
                [branch] if (detail > 0.001)
                {
                    field += (ClRead(l.id, 3, rel, y * _SkyCloudN[l.id * 6 + 3].x + 0.71).g - 0.50) * 0.68 * _SkyCloudShape.x * detail;
                    if (list) field += (ClRead(l.id, 4, rel, y * _SkyCloudN[l.id * 6 + 4].x + 0.53).g - 0.5) * 0.30 * _SkyCloudShape.x * detail;
                    [branch] if (abs(field) < 0.24 && !list)
                        field -= 0.13 * c.erosion * detail * (1.0 - ClRead(l.id, 4, rel, y * _SkyCloudN[l.id * 6 + 4].x + 0.53).g);
                }
                result.x = smoothstep(0.0, lerp(0.25, 0.11, detail), field) * env.x * c.density * lerp(8.2, 2.5, env.y);
                result.y = smoothstep(0.02, 0.34, field) * sqrt(env.x);
            }
        }
    }
    return result;
}
// Density of layer l in a known column.
float2 ClFieldIn(float2 rel, float h, float detail, ClLayer l, ClColumn c)
{
    float2 result = 0.0;
    float f = (h - l.base) / max(0.1, l.thick * c.top);
    [branch] if (f > 0.0 && f < 1.0 && c.cover > 0.01)
    {
        [branch] if (l.kind == 0) result = ClCustom(rel, h, f, detail, l, c);
        else [branch] if (l.kind == 6) result = ClStorm(rel, h, f, detail, l, c);
        else
        {
            float2 bent = rel + _SkyCloudShape.z * l.scale * (c.region - 0.5) * 3.5 * f;
            [branch] if (l.kind == 5 || l.kind == 9) result = ClIce(bent, f, detail, l, c);
            else [branch] if (l.kind == 3 || l.kind == 7 || l.kind == 10) result = ClSheet(bent, f, detail, l, c);
            else result = ClPuffy(bent, f, detail, l, c);
        }
    }
    return result;
}
float2 ClField(float2 rel, float h, float detail, ClLayer l)
{
    float2 result = 0.0;
    [branch] if (h > l.base && h < l.base + l.thick)
    {
#ifdef SKY_CLOUD_REFERENCE
        ClColumn c = ClColumnDirect(rel, l);
        result = ClFieldIn(rel, h, detail, l, c);
#else
        ClColumn c = ClColumnMap(rel, l.id);
        [branch] if (c.reach > 0.0) result = ClFieldIn(rel, h, detail, l, c);
#endif
    }
    return result;
}

// ---- shells ----
// Both crossings of the sphere at altitude `target` from altitude h; (1, -1) when the ray misses it. Stable for thin high shells.
float2 ClRoots(float h, float mu, float target)
{
    float b = (SKY_R + h) * mu, k = (target - h) * (2.0 * SKY_R + target + h), disc = b * b + k;
    float r = sqrt(max(disc, 0.0));
    float2 roots = b >= 0.0 ? float2(-b - r, k / max(1e-7, b + r)) : float2(-k / max(1e-7, r - b), r - b);
    return disc < 0.0 ? float2(1.0, -1.0) : roots;
}
// First stretch of the ray inside the shell base..top, from below, inside or above; ends at the ground and at `cap`. x >= y: none.
float2 ClInterval(float h, float mu, float base, float top, float cap)
{
    float2 outer = ClRoots(h, mu, top);
    float a = max(0.0, outer.x), b = min(cap, outer.y);
    float2 inner = ClRoots(h, mu, base);
    if (inner.y > inner.x)
    {
        if (inner.x <= a && inner.y > a) a = inner.y;
        else if (inner.x > a) b = min(b, inner.x);
    }
    float2 earth = ClRoots(h, mu, 0.0);
    if (earth.x >= 0.0 && earth.y > earth.x) b = min(b, earth.x);
    return b > a ? float2(a, b) : 0.0;
}

// ---- light through the clouds, for everyone else ----
float3 ClSunDepth(float2 rel, float h, int k)
{
    float f = saturate((h - _SkyCloudL[k * 4].x) / _SkyCloudL[k * 4].y);
    float2 uv = rel * _SkyCloudMapUV[k].x + _SkyCloudMapUV[k].yz;
    return _SkyCloudSunDepth.SampleLevel(sky_linear_repeat_sampler, float3(uv, (_SkyCloudMapUV[k].w + (f * (CL_VOL_D - 1.0) + 0.5) / CL_VOL_D) / max(1.0, _SkyCloudPlace.z)), 0.0);
}
// Part of the sun's (at night the moon's) light that the clouds let through to a point: xz world km, y altitude km. 1 when clouds are off.
// One filtered read per layer above the point.
float SkyCloudSunT(float3 pWorldKm)
{
    float tau = 0.0;
    [branch] if (_SkyCloudLight.w > 0.5)
    {
        float2 rel = pWorldKm.xz - _SkyWorld.xy;
        float h = max(pWorldKm.y, 0.0), mu = dot(normalize(float3(rel.x, SKY_R, rel.y)), _SkyCloudLight.xyz);
        [unroll] for (int k = 0; k < CL_LAYERS; k++)
        {
            float4 a = _SkyCloudL[k * 4];
            float t = h >= a.x ? 0.0 : ClRoots(h, mu, a.x).y;
            float2 q = rel + _SkyCloudLight.xz * t;
            [branch] if (a.z * a.w > 0.0 && h < a.x + a.y && t >= 0.0 && t < 160.0)
                tau += ClSunDepth(q, max(h, a.x), k).z * (1.0 - smoothstep(110.0, 160.0, t));
        }
    }
    return exp(-tau);
}
#endif
