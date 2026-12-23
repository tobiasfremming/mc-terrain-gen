// The snow surface round the viewer, for whoever wants to know it (made by SnowField.compute, set by Scripts/Snow/SnowField.cs). No sampler, own names only.
// The textures repeat over the world: texel = world texel modulo their size, so nothing moves when the window does.
#ifndef MC_SNOW_FIELD_INCLUDED
#define MC_SNOW_FIELD_INCLUDED

#include "../Sky/SnowDepth.hlsl"       // _SnowField, _SnowFieldAt, SnowFieldNear
Texture2D<float> _SnowTop;      // world y of the surface
Texture2D<float> _SnowThick;    // m of snow that is left there, prints taken off
Texture2D<float> _SnowPress;    // m the surface has been pressed down (negative), or squeezed up

// The same close to the viewer, four times as fine: here a print has its shape. Repeats over the world as well.
float4 _SnowFine;           // x texel (m), y texels a side, z 1 / (x * y), w m from the viewer where it ends (0: none)
Texture2D<float> _SnowFineTop, _SnowFinePress;
float SnowFineNear(float2 xz) { return saturate((_SnowFine.w - distance(xz, _SnowFieldAt.xz)) * 0.5); }
#endif
