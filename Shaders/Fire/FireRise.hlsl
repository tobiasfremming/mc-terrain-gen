// The second fluid over a near fire (Scripts/Fire/FireRise.cs): only smoke and warmth, in coarse cells, some 11 m along the way the smoke goes. Part of FireFluid3D.compute.
//   Where it overlaps the flames' box it has that one's speed and warmth, and gets exactly the smoke that fades there (SmokeLeaves). So a curl goes on from one box into the other.
//   The box turns with the wind. All speeds are the world's, and each step looks the gas up where it was in the last box: the gas does not turn with it.
#ifndef MC_FIRE_RISE_INCLUDED
#define MC_FIRE_RISE_INCLUDED

Texture3D<float4> _RiseVel, _RiseCurl, _RiseRest;
Texture3D<float2> _RiseGas, _RiseNew;       // x smoke (as in the flames' box), y heat
Texture3D<float> _RiseP, _RiseDiv, _RiseSeen;
int3 _RiseN; int _RiseFine; float4 _RiseCell;       // cells; gas cells in one; x cell (m)
float4 _RiseAt, _RiseX, _RiseY, _RiseZ;             // the box's corner in the world, its axes (y the way the smoke goes)
float4 _RiseAtWas, _RiseXWas, _RiseYWas, _RiseZWas; // at the last step
float4 _RiseHow;        // x lift of heat 1 (m/s^2), y swirl given back, z heat lost /s, w share of the smoke that comes in, 0..1
float4 _RiseHow2;       // x stirring (m/s^2), y smoke lost /s, z size of the stirring (1/m)
float4 _RiseEmit, _RiseEmit2;       // hot wood that smokes: place, radius (m); smoke /s, heat
float4 _RiseSun;        // xyz to the sun, w smoke's hiding, 1/m

float3 RiseBox() { return _RiseN * _RiseCell.x; }
float3 RiseWorld(float3 p) { return _RiseAt.xyz + _RiseX.xyz * p.x + _RiseY.xyz * p.y + _RiseZ.xyz * p.z; }
float3 RiseTurn(float3 v) { return float3(dot(v, _RiseX.xyz), dot(v, _RiseY.xyz), dot(v, _RiseZ.xyz)); }
float3 RiseIn(float3 w) { return RiseTurn(w - _RiseAt.xyz) / RiseBox(); }
float3 RiseWas(float3 w) { w -= _RiseAtWas.xyz; return float3(dot(w, _RiseXWas.xyz), dot(w, _RiseYWas.xyz), dot(w, _RiseZWas.xyz)) / RiseBox(); }
bool RiseOut(float3 u) { return any(u < 0.0) || any(u > 1.0); }
float3 RiseBack(float3 w)       // where the air at a place was one step ago
{
    float3 v = _RiseVel.SampleLevel(fire_linear_clamp_sampler, RiseWas(w), 0.0).xyz; return w - _Dt * _RiseVel.SampleLevel(fire_linear_clamp_sampler, RiseWas(w - 0.5 * _Dt * v), 0.0).xyz;
}
// How much a place belongs to the flames' box: 0 outside .. 1 well inside
float RiseShared(float3 w, out float3 p) { p = w - _BoxAt.xyz; float3 e = min(p, _Box - p) / float3(0.25, 0.35, 0.25); return any(p <= 0.0) || any(p >= _Box) ? 0.0 : saturate(min(e.x, min(e.y, e.z))); }
// It thins out along the last part of the box and near its sides, into the column of puffs. Per second.
float RiseLeaves(float3 u, float3 w, float speed)
{
    float n = NoiseAt((w - _Blown.xyz) * 0.09 - float3(0.0, 0.05 * _FireTime, 0.0)); float side = min(min(u.x, 1.0 - u.x), min(u.z, 1.0 - u.z)), up = smoothstep(0.66, 0.96, u.y + 0.10 * n), out_ = smoothstep(0.15, 0.02, side + 0.05 * n);
    return (0.4 + speed) * (3.2 * up / (0.3 * _RiseN.y * _RiseCell.x) * 2.0 + 5.0 * out_);
}

[numthreads(4, 4, 4)]
void CSRiseStart(uint3 id : SV_DispatchThreadID)
{
    if (any((int3)id >= _RiseN)) return; float3 w = RiseWorld((id + 0.5) * _RiseCell.x); _Out4[id] = _ShiftFill == 1 ? float4(WindAt(w - _BoxAt.xyz), 0.0) : float4(w - _RiseAt.xyz, 0.0);
}
[numthreads(4, 4, 4)]
void CSRiseAdvect(uint3 id : SV_DispatchThreadID)
{
    if (any((int3)id >= _RiseN)) return; float3 w = RiseWorld((id + 0.5) * _RiseCell.x), q = RiseBack(w), u = RiseWas(q);
    if (RiseOut(u)) { _Out4[id] = float4(WindAt(q - _BoxAt.xyz), 0.0); return; }
    // keeps small whirls that a linear read wears down (Catmull-Rom from few reads), held near the plain value
    float3 x = u * _RiseN - 0.5, i = floor(x), f = x - i, w0 = f * (-0.5 + f * (1.0 - 0.5 * f)), w1 = 1.0 + f * f * (-2.5 + 1.5 * f), w2 = f * (0.5 + f * (2.0 - 1.5 * f)), w3 = f * f * (-0.5 + 0.5 * f), m = w1 + w2, s = 1.0 / _RiseN, a = (i - 0.5) * s, b = (i + 0.5 + w2 / m) * s, c = (i + 2.5) * s;
    #define AT(x, y, z) _RiseVel.SampleLevel(fire_linear_clamp_sampler, float3(x, y, z), 0.0).xyz
    float all = m.x * m.y * m.z, k; float3 sum = AT(b.x, b.y, b.z) * all;
    k = w0.x * m.y * m.z; sum += k * AT(a.x, b.y, b.z); all += k; k = w3.x * m.y * m.z; sum += k * AT(c.x, b.y, b.z); all += k; k = m.x * w0.y * m.z; sum += k * AT(b.x, a.y, b.z); all += k;
    k = m.x * w3.y * m.z; sum += k * AT(b.x, c.y, b.z); all += k; k = m.x * m.y * w0.z; sum += k * AT(b.x, b.y, a.z); all += k; k = m.x * m.y * w3.z; sum += k * AT(b.x, b.y, c.z); all += k;
    float3 plain = AT(u.x, u.y, u.z), v = sum / all, room = 0.35 * abs(plain) + 0.12; 
    #undef AT
    _Out4[id] = float4(clamp(v, plain - room, plain + room), 0.0);
}
float3 RiseV(int3 p) { return _RiseVel[clamp(p, 0, _RiseN - 1)].xyz; }
[numthreads(4, 4, 4)]
void CSRiseCurl(uint3 tid : SV_DispatchThreadID)
{
    int3 id = tid; if (any(id >= _RiseN)) return; float g = 0.5 / _RiseCell.x;
    float3 dx = RiseTurn(RiseV(id + int3(1, 0, 0)) - RiseV(id - int3(1, 0, 0))) * g, dy = RiseTurn(RiseV(id + int3(0, 1, 0)) - RiseV(id - int3(0, 1, 0))) * g, dz = RiseTurn(RiseV(id + int3(0, 0, 1)) - RiseV(id - int3(0, 0, 1))) * g;
    float3 c = float3(dy.z - dz.y, dz.x - dx.z, dx.y - dy.x); _Out4[id] = float4(c, length(c));        // in the box's axes
}
float RiseSpin(int3 p) { return _RiseCurl[clamp(p, 0, _RiseN - 1)].w; }
[numthreads(4, 4, 4)]
void CSRiseForces(uint3 tid : SV_DispatchThreadID)
{
    int3 id = tid; if (any(id >= _RiseN)) return; float3 at = (id + 0.5) * _RiseCell.x, u = at / RiseBox(), w = RiseWorld(at), v = _RiseVel[id].xyz; float4 c = _RiseCurl[id]; float2 gas = _RiseGas.SampleLevel(fire_linear_clamp_sampler, RiseWas(w), 0.0);
    float3 n = float3(RiseSpin(id + int3(1, 0, 0)) - RiseSpin(id - int3(1, 0, 0)), RiseSpin(id + int3(0, 1, 0)) - RiseSpin(id - int3(0, 1, 0)), RiseSpin(id + int3(0, 0, 1)) - RiseSpin(id - int3(0, 0, 1))); n *= rsqrt(max(dot(n, n), 1e-6));
    float there = saturate(8.0 * gas.x + 20.0 * gas.y); float3 a = cross(n, c.xyz) * (_RiseHow.y * _RiseCell.x * (0.2 + 0.8 * there)); a = _RiseX.xyz * a.x + _RiseY.xyz * a.y + _RiseZ.xyz * a.z;
    a.y += _RiseHow.x * gas.y; float3 q = (w - _Blown.xyz) * _RiseHow2.z; q.y -= 0.35 * _FireTime; a += _RiseHow2.x * there * float3(NoiseAt(q), NoiseAt(q.yzx + 0.31), NoiseAt(q.zxy + 0.67)); v += _Dt * a;
    float3 p; float k = RiseShared(w, p); [branch] if (k > 0.0) v = lerp(v, _Vel.SampleLevel(fire_linear_clamp_sampler, BoxUv(p), 0.0).xyz, k);
    float side = min(min(u.x, 1.0 - u.x), min(u.z, 1.0 - u.z)) * _RiseN.x / 3.0; side = min(side, u.y * _RiseN.y / 2.0); [branch] if (side < 1.0) v = lerp(v, WindAt(p), saturate(1.0 - side) * min(1.0, 4.0 * _Dt) * (1.0 - k));
    float s2 = dot(v, v) / 100.0; _Out4[id] = (asuint(s2) & 0x7F800000u) == 0x7F800000u ? 0.0 : float4(v * rsqrt(sqrt(1.0 + s2 * s2)), 0.0);
}
[numthreads(4, 4, 4)]
void CSRiseDivergence(uint3 tid : SV_DispatchThreadID)
{
    int3 id = tid; if (any(id >= _RiseN)) return;
    _Out1[id] = (dot(RiseV(id + int3(1, 0, 0)) - RiseV(id - int3(1, 0, 0)), _RiseX.xyz) + dot(RiseV(id + int3(0, 1, 0)) - RiseV(id - int3(0, 1, 0)), _RiseY.xyz) + dot(RiseV(id + int3(0, 0, 1)) - RiseV(id - int3(0, 0, 1)), _RiseZ.xyz)) * 0.5 * _RiseCell.x;
}
[numthreads(4, 4, 4)]
void CSRisePressure(uint3 tid : SV_DispatchThreadID)
{
    int3 id = int3(tid.x * 2 + ((tid.y + tid.z + (uint)_Colour) & 1u), tid.yz); if (any(id >= _RiseN)) return; float sum = 0.0;      // open on all sides: 0 outside
    [unroll] for (int a = 0; a < 3; a++) [unroll] for (int s = -1; s <= 1; s += 2) { int3 q = id; q[a] += s; if (all(q >= 0) && all(q < _RiseN)) sum += _Out1[q]; }
    _Out1[id] = lerp(_Out1[id], (sum - _RiseDiv[id]) / 6.0, _Over);
}
float RisePr(int3 p) { return any(p < 0) || any(p >= _RiseN) ? 0.0 : _RiseP[p]; }
[numthreads(4, 4, 4)]
void CSRiseProject(uint3 tid : SV_DispatchThreadID)
{
    int3 id = tid; if (any(id >= _RiseN)) return;
    float3 g = float3(RisePr(id + int3(1, 0, 0)) - RisePr(id - int3(1, 0, 0)), RisePr(id + int3(0, 1, 0)) - RisePr(id - int3(0, 1, 0)), RisePr(id + int3(0, 0, 1)) - RisePr(id - int3(0, 0, 1))) * (0.5 / _RiseCell.x);
    _Out4[id] = float4(_RiseVel[id].xyz - (_RiseX.xyz * g.x + _RiseY.xyz * g.y + _RiseZ.xyz * g.z), 0.0);
}

// ---- from here on _RiseVel is of the new box; the gas is still of the last one
float3 RiseBackNow(float3 w) { float3 v = _RiseVel.SampleLevel(fire_linear_clamp_sampler, RiseIn(w), 0.0).xyz; return w - _Dt * _RiseVel.SampleLevel(fire_linear_clamp_sampler, RiseIn(w - 0.5 * _Dt * v), 0.0).xyz; }
// Places the detail is looked up at, carried by the air; w how far they are pulled apart
[numthreads(4, 4, 4)]
void CSRiseRest(uint3 tid : SV_DispatchThreadID)
{
    int3 id = tid; if (any(id >= _RiseN)) return; float3 w = RiseWorld((id + 0.5) * _RiseCell.x), q = RiseBackNow(w), u = RiseWas(q), c = clamp(u, 0.5 / _RiseN, 1.0 - 0.5 / _RiseN);
    int3 lo = max(id - 1, 0), hi = min(id + 1, _RiseN - 1); float g = 1.0 / _RiseCell.x;
    float3 x = (_RiseRest[int3(hi.x, id.yz)].xyz - _RiseRest[int3(lo.x, id.yz)].xyz) * g / (hi.x - lo.x), y = (_RiseRest[int3(id.x, hi.y, id.z)].xyz - _RiseRest[int3(id.x, lo.y, id.z)].xyz) * g / (hi.y - lo.y), z = (_RiseRest[int3(id.xy, hi.z)].xyz - _RiseRest[int3(id.xy, lo.z)].xyz) * g / (hi.z - lo.z);
    float3 off = (u - c) * RiseBox(); _Out4[id] = float4(_RiseRest.SampleLevel(fire_linear_clamp_sampler, c, 0.0).xyz + _RiseXWas.xyz * off.x + _RiseYWas.xyz * off.y + _RiseZWas.xyz * off.z, smoothstep(2.5, 6.0, sqrt(max(dot(x, x), max(dot(y, y), dot(z, z))))));
}
int3 RiseGasN() { return _RiseN * _RiseFine; }
// Blocks of 4 gas cells with nothing near: skipped. _RiseSeen holds the most smoke of a block and of those round it, one step old.
bool RiseEmpty(float3 w) { float3 p; return _RiseSeen.SampleLevel(fire_linear_clamp_sampler, RiseWas(w), 0.0) < 1e-4 && RiseShared(w, p) <= 0.0 && (_RiseEmit2.x <= 0.0 || distance(w, _RiseEmit.xyz) > 3.0 * _RiseEmit.w); }
[numthreads(4, 4, 4)]
void CSRisePredict(uint3 id : SV_DispatchThreadID)
{
    int3 n = RiseGasN(); if (any((int3)id >= n)) return; float3 w = RiseWorld((id + 0.5) * _RiseCell.x / _RiseFine); [branch] if (RiseEmpty(w)) { _Out2[id] = 0.0; return; }
    float3 u = RiseWas(RiseBackNow(w)); _Out2[id] = RiseOut(u) ? 0.0 : _RiseGas.SampleLevel(fire_linear_clamp_sampler, u, 0.0);
}
[numthreads(4, 4, 4)]
void CSRiseCorrect(uint3 id : SV_DispatchThreadID)
{
    int3 n = RiseGasN(); if (any((int3)id >= n)) return; float h = _RiseCell.x / _RiseFine; float3 w = RiseWorld((id + 0.5) * h); [branch] if (RiseEmpty(w)) { _Out2[id] = 0.0; return; }
    float2 g = _RiseNew[id]; float3 q = RiseBackNow(w), u = RiseWas(q), there = RiseIn(w + (w - q));
    [branch] if (g.x + g.y > 1e-5 && !RiseOut(u) && !RiseOut(there))
    {
        // there and back again: the error of a linear read, taken off
        float2 back = _RiseNew.SampleLevel(fire_linear_clamp_sampler, there, 0.0), lo = 1e9, hi = -1e9; int3 b = (int3)floor(u * n - 0.5);
        [unroll] for (int i = 0; i < 8; i++) { float2 s = _RiseGas[clamp(b + int3(i & 1, i >> 1 & 1, i >> 2), 0, n - 1)]; lo = min(lo, s); hi = max(hi, s); }
        g = clamp(g + 0.5 * (_RiseGas.SampleLevel(fire_linear_clamp_sampler, RiseWas(w), 0.0) - back), lo, hi);
    }
    float3 v = _RiseVel.SampleLevel(fire_linear_clamp_sampler, RiseIn(w), 0.0).xyz; g.x *= exp(-_Dt * (_RiseHow2.y + RiseLeaves((id + 0.5) / n, w, length(v)))); g.y *= exp(-_Dt * _RiseHow.z);
    float3 p; float k = RiseShared(w, p); [branch] if (k > 0.0)
    {
        // what fades there comes in here; the finer cells, averaged
        float2 sum = 0.0; [unroll] for (int j = 0; j < 4; j++) { float3 o = float3(j & 1, j >> 1, (j ^ (j >> 1)) & 1) - 0.5; o = (_RiseX.xyz * o.x + _RiseY.xyz * o.y + _RiseZ.xyz * o.z) * (0.5 * h); float4 s = _Gas.SampleLevel(fire_linear_clamp_sampler, BoxUv(p + o), 0.0); sum += float2(s.z, s.y); }
        sum *= 0.25; g.x += _RiseHow.w * _Dt * sum.x * SmokeLeaves(p, VelocityAt(p)); g.y = lerp(g.y, min(sum.y, 0.25), k);
    }
    [branch] if (_RiseEmit2.x > 0.0) { float3 e = (w - _RiseEmit.xyz) / _RiseEmit.w; float near = exp(-dot(e, e)); g.x += _Dt * _RiseEmit2.x * near * (1.0 + 0.8 * NoiseAt(w * 0.9 - float3(0.0, 0.5 * _FireTime, 0.0))); g.y = max(g.y, _RiseEmit2.y * near); }
    _Out2[id] = g;
}
[numthreads(4, 4, 4)]
void CSRiseSeen(uint3 id : SV_DispatchThreadID)
{
    int3 n = RiseGasN(); if (any((int3)id * 4 >= n)) return; float most = 0.0; [loop] for (int z = -1; z < 3; z++) [loop] for (int y = -1; y < 3; y++) [loop] for (int x = -1; x < 3; x++) most = max(most, _RiseGas.SampleLevel(fire_linear_clamp_sampler, (id * 4.0 + 2.0 * float3(x, y, z) + 1.0) / n, 0.0).x);
    _Out1[id] = most;
}
// x what is left of the sun's light, y of the sky's
[numthreads(4, 4, 4)]
void CSRiseLight(uint3 id : SV_DispatchThreadID)
{
    if (any((int3)id >= _RiseN)) return; float3 box = RiseBox(), p = (id + 0.5) * _RiseCell.x, s = RiseTurn(_RiseSun.xyz), up = RiseTurn(float3(0.0, 1.0, 0.0)); float a = 0.0, b = 0.0, d = 0.6 * _RiseCell.x, t = 0.0;
    for (int i = 0; i < 7; i++) { float3 u = (p + s * (t + 0.5 * d)) / box; if (RiseOut(u)) break; a += d * _RiseGas.SampleLevel(fire_linear_clamp_sampler, u, 0.0).x; t += d; d *= 1.45; }
    d = 0.8 * _RiseCell.x; t = 0.0; for (int j = 0; j < 4; j++) { float3 u = (p + up * (t + 0.5 * d)) / box; if (RiseOut(u)) break; b += d * _RiseGas.SampleLevel(fire_linear_clamp_sampler, u, 0.0).x; t += d; d *= 1.8; }
    _Out2[id] = float2(exp(-_RiseSun.w * a), exp(-0.6 * _RiseSun.w * b));
}
// As CSMeasure's [8-13] for the smoke that leaves here: amount x 256, place (box uvw), distance squared from the box's middle line, along it squared
[numthreads(4, 4, 4)]
void CSRiseMeasure(uint3 id : SV_DispatchThreadID)
{
    if (all(id == 0)) return; if (any((int3)id >= _RiseN)) return; float3 u = (id + 0.5) / _RiseN, p = u * RiseBox(), w = RiseWorld(p); float g = _RiseGas.SampleLevel(fire_linear_clamp_sampler, u, 0.0).x; if (g < 1e-4) return;
    float gone = min(200.0, 1024.0 * g * RiseLeaves(u, w, length(_RiseVel[id].xyz))); uint4 q = (uint4)(gone * float4(1.0, u) + 0.5); float2 off = p.xz - 0.5 * RiseBox().xz; uint o;
    InterlockedAdd(_Measure[0], q.x, o); InterlockedAdd(_Measure[1], q.y, o); InterlockedAdd(_Measure[2], q.z, o); InterlockedAdd(_Measure[3], q.w, o); InterlockedAdd(_Measure[4], (uint)(gone * dot(off, off) + 0.5), o); InterlockedAdd(_Measure[5], (uint)(gone * u.y * u.y + 0.5), o);
}
[numthreads(1, 1, 1)]
void CSRiseMeasureClear(uint3 id : SV_DispatchThreadID) { for (uint i = 0; i < 6; i++) _Measure[i] = 0; }
#endif
