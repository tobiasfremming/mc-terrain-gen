// What the fire's fluid (FireFluid3D.compute) and its picture (FireMarch.compute) share. Scripts/Fire/FIRE.md explains the model.
//   _Vel    RGBAHalf  xyz m/s, world axes                                       grid _N, cells _Cell (m, may be taller than wide)
//   _Gas    RGBAHalf  x fuel 1 (fresh) .. 0 (burnt or air), y heat (1 = 1200 K above the air), z smoke, w unused      grid _N * _Fine
//   _Rest0, _Rest1    xyz where this bit of gas was when the phase last began (m from the box's corner): the fine detail is looked up there,
//                     so it is carried, stretched and folded by the flow
// All positions are metres from the box's lower corner.
#ifndef MC_FIRE_COMMON_INCLUDED
#define MC_FIRE_COMMON_INCLUDED

int3 _N;
int _Fine;
float3 _Cell, _Box;      // cell of the velocity grid (m), size of the box (m)
SamplerState fire_linear_clamp_sampler;
SamplerState fire_linear_repeat_sampler;

float3 BoxUv(float3 p) { return p / _Box; }

float4 _Look;        // x brightness, y how much the flame hides what is behind it (1/m), z smoke (1/m), w blue at the base
float4 _Colours;     // x K of the coolest glow, y K of the hottest, z first fuel value that glows, w how thin the bright band is 0..1

// ---- the band of light
// Light of a black body at T against one at 1800 K, for red, green and blue (Wien; 610, 550, 465 nm), balanced for a camera set to 5200 K
float3 Hot(float T)
{
    const float3 c = 14388.0 / float3(0.610, 0.550, 0.465);
    float3 at = exp(-c * (1.0 / T - 1.0 / 1800.0)), white = exp(-c * (1.0 / 5200.0 - 1.0 / 1800.0));
    return at / white * white.r;
}
void Glow(float f, float heat, out float3 light, out float soot)
{
    float f0 = _Colours.z, wide = lerp(0.75, 0.16, _Colours.w);
    // in from the air: at once full (the soot burns away there), then less and less towards the raw fuel, which hardly glows
    float edge = smoothstep(f0, f0 + 0.05, f), band = edge * (0.10 * (1.0 - smoothstep(0.55, 0.95, f)) + 0.90 * exp(-max(0.0, f - f0 - 0.05) / wide));
    soot = band;
    light = band * Hot(lerp(_Colours.x, _Colours.y, heat * lerp(0.55, 1.0, smoothstep(f0, 0.45, f))));     // the thin parts have lost more of their heat
    // blue: thin, where the gas has just left the wood
    light += _Look.w * float3(0.010, 0.035, 0.12) * smoothstep(0.70, 0.86, f) * (1.0 - smoothstep(0.90, 1.0, f));
}
#endif
