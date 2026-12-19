// Interactive ripples (WaterRipples.cs, the Fly way): analytic, world-anchored wave trains that bend the water normal.
// Shared by Water.shader (the WaterSystem bodies) and WaterFieldSurface.shader (the live water field).
//
//   transient  the 32 WaterRipples sources (a click, a drip, a wader's wake, a dig): each an expanding wave train
//              born at a point, fading with distance and age (globals _WaterRipple*, WaterRipples.Publish).
//   steady     the water field's continuous sources (WaterFieldRipples.cs): where a stream enters standing water and
//              where a fall lands in a pool. The limit of a source re-emitting forever: an outgoing wave train
//              A k cos(k r - w t) with the same wavelength, speed, reach, core and short leading train as the
//              transient ones, its amplitude pulsed in the retarded time t - r / speed (the pulses travel out with
//              the waves): a trickle sends out a ring now and then, a real stream a dense, restless train. The pulse
//              clock is integrated on the CPU (info.w), so a source's rate can change without its phase jumping.
//              (globals _WaterFieldRipple*, WaterFieldRipples.Publish)
//
// MC_RIPPLE_LAYER_DY (define it before the include): a source further than this from the pixel along the surface
// normal is skipped. The field has several layers (a lake over a cave pool, a ledge pool over a lake): a ripple belongs
// to the surface it was born on. Water.shader leaves it undefined (its bodies are single planes: no test at all).
#ifndef MC_WATER_RIPPLES_INCLUDED
#define MC_WATER_RIPPLES_INCLUDED

#define MC_WATER_RIPPLES 32         // = WaterRipples.Slots
#define MC_FIELD_RIPPLE_SOURCES 16  // = WaterFieldRipples.MaxSources

float4 _WaterRipples[MC_WATER_RIPPLES];      // xyz = source - origin, w = birth time
float  _WaterRippleGain[MC_WATER_RIPPLES];   // 0 = empty or expired
float  _WaterRippleNow;
float4 _WaterRippleOrigin;
float4 _WaterRippleWave;    // x wavelength, y speed, z reach, w core
float4 _WaterRippleShape;   // x life, y height, z normal strength, w 1 = alive
float4 _WaterRippleShort;   // x wavelength scale, y speed scale, z amplitude scale

float4 _WaterFieldRipples[MC_FIELD_RIPPLE_SOURCES];     // xyz = source - _WaterFieldRippleOrigin (on its surface), w = gain 0..1
float4 _WaterFieldRippleInfo[MC_FIELD_RIPPLE_SOURCES];  // x half width (m: a mouth or a fall's foot is a line, not a point), y seed 0..1, z amplitude scale, w pulse clock 0..1 (pulses at the source so far, wrapped)
float  _WaterFieldRippleCount;                          // sources in use
float4 _WaterFieldRippleOrigin;

// Slope (dh/dr) of one train: A k cos(k (r - front)), faded in behind its front.
float RippleTrainSlope(float r, float age, float lambda, float speed, float amp)
{
    float k = 6.2831853 / lambda;
    float front = age * speed;
    float lead = saturate((front - r) / lambda);
    return amp * lead * k * cos(k * (r - front));
}

// The summed gradient (in the surface plane) of the transient sources. rel = pixel - origin.
float3 WaterRippleGrad(float3 posWS, float3 nGeo)
{
    float3 grad = 0.0;
    if (_WaterRippleShape.w <= 0.0) return grad;
    float3 rel = posWS - _WaterRippleOrigin.xyz;
    float lambda = max(_WaterRippleWave.x, 0.01);
    float speed = _WaterRippleWave.y;
    float reachR = max(_WaterRippleWave.z, 0.01);
    float coreR = max(_WaterRippleWave.w, 0.001);
    float lifeT = max(_WaterRippleShape.x, 0.01);
    [loop] for (int i = 0; i < MC_WATER_RIPPLES; i++)
    {
        float gain = _WaterRippleGain[i];
        if (gain <= 0.0) continue;
        float age = _WaterRippleNow - _WaterRipples[i].w;
        if (age < 0.0 || age > lifeT) continue;
        float3 d = rel - _WaterRipples[i].xyz;
        float dn = dot(d, nGeo);
    #ifdef MC_RIPPLE_LAYER_DY
        if (abs(dn) > MC_RIPPLE_LAYER_DY) continue;   // another layer's surface
    #endif
        d -= nGeo * dn;                             // in the surface plane
        float r = length(d);
        if (r >= reachR) continue;
        float reach = 1.0 - r / reachR;
        float env = gain * _WaterRippleShape.y * smoothstep(0.0, coreR, r) * reach * reach * (1.0 - age / lifeT);
        float slope = RippleTrainSlope(r, age, lambda, speed, env)
                    + RippleTrainSlope(r, age, lambda * _WaterRippleShort.x, speed * _WaterRippleShort.y, env * _WaterRippleShort.z);
        grad += slope * (d / max(r, 1e-4));
    }
    return grad;
}

// The summed gradient (xz) of the field's steady sources on a near-horizontal surface. CPU mirror of the envelope and
// pulse: WaterFieldRipples.SteadyEnvelope (keep the two identical).
float3 WaterSteadyRippleGrad(float3 posWS)
{
    float3 grad = 0.0;
    int count = min((int)_WaterFieldRippleCount, MC_FIELD_RIPPLE_SOURCES);
    if (count <= 0 || _WaterRippleShape.w <= 0.0) return grad;
    float3 rel = posWS - _WaterFieldRippleOrigin.xyz;
    float lambda = max(_WaterRippleWave.x, 0.01);
    float speed = max(_WaterRippleWave.y, 0.01);
    float reachR = max(_WaterRippleWave.z, 0.01);
    float coreR = max(_WaterRippleWave.w, 0.001);
    float now = _WaterRippleNow;
    float lambdaS = lambda * _WaterRippleShort.x, speedS = speed * _WaterRippleShort.y;
    // the trains' phases, wrapped per cycle (hours of play keep their precision)
    float cyc = frac(now * speed / lambda), cycS = frac(now * speedS / max(lambdaS, 1e-3));
    float k = 6.2831853 / lambda, kS = 6.2831853 / max(lambdaS, 1e-3);
    [loop] for (int i = 0; i < count; i++)
    {
        float4 s = _WaterFieldRipples[i];
        float3 d = rel - s.xyz;
    #ifdef MC_RIPPLE_LAYER_DY
        if (abs(d.y) > MC_RIPPLE_LAYER_DY) continue;  // another layer's surface
    #endif
        float rc = length(d.xz);
        float4 inf = _WaterFieldRippleInfo[i];
        float r = max(rc - inf.x, 0.0);             // from the mouth's line, not its centre
        float g = s.w;
        float reachS = reachR * (0.6 + 0.9 * g);    // a real stream's rings run further than a trickle's
        if (r >= reachS) continue;
        float reach = 1.0 - r / reachS;
        float ph = frac(inf.w - (r / speed) * (0.5 + 2.5 * g) + inf.y);   // the pulse the waves here left with (retarded time)
        float pulse = pow(saturate(sin(3.14159265 * ph)), 8.0 - 7.0 * g);   // a ring now and then .. a dense train
        float env = g * inf.z * _WaterRippleShape.y * smoothstep(0.0, coreR, r) * reach * reach * pulse;
        float slope = env * (k * cos(k * r - 6.2831853 * cyc) + _WaterRippleShort.z * kS * cos(kS * r - 6.2831853 * cycS));
        grad.xz += slope * (d.xz / max(rc, 1e-4));
    }
    return grad;
}

#endif
