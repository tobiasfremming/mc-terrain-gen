// The smoke's noise (FireSmokeNoise.compute): x heaps, yzw a whirling flow, all 0..1. Repeats.
#ifndef MC_FIRE_SMOKE_FLOW_INCLUDED
#define MC_FIRE_SMOKE_FLOW_INCLUDED
Texture3D<float4> _SmokeNoise; SamplerState flow_linear_repeat_sampler;
#define SAMPLE_FLOW(p) _SmokeNoise.SampleLevel(flow_linear_repeat_sampler, p, 0.0)
#endif
