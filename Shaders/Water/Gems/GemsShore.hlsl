// Waves that come in on a beach. C# mirror and notes: Scripts/Water/Gems/GemsShore.cs (keep in step). After GemsWaves.hlsl and GemsStill.hlsl.
#ifndef MC_GEMS_SHORE_INCLUDED
#define MC_GEMS_SHORE_INCLUDED

Texture2D _GemsShore;        // R seconds to the shore (on land, below 0: metres from it), G 0..1 how much of a beach it is
float4 _GemsSurf;            // x height of the waves at sea (m), y waves a second, z how many have come by now

float2 GemsShoreAt(float2 p) { return _GemsShore.SampleLevel(gems_linear_clamp_sampler, GemsUv(p), 0).rg; }
float GemsHush(float2 shore, float deep) { return 1.0 - 0.9 * shore.y * smoothstep(1.6, 0.2, deep); }

// How far up the sand the sheet is at this moment of a wave, 0..1: up fast, back slowly.
float GemsRun(float w) { float q = pow(saturate(w / 0.88), 0.65); return 4.0 * q * (1.0 - q); }
// The water that runs up the sand and slides back: which way inland is, how far up it is (0..1), and pace: (m/s) per metre from where it starts, below 0 on the way back.
float2 GemsWash(float2 p, float2 shore, out float run, out float pace)
{
    const float e = 1.5; float2 up = float2(GemsShoreAt(p - float2(e, 0)).x - GemsShoreAt(p + float2(e, 0)).x, GemsShoreAt(p - float2(0, e)).x - GemsShoreAt(p + float2(0, e)).x);
    float u = _GemsSurf.z + max(shore.x, 0.0) * _GemsSurf.y + 0.9 * GemsNoise(p * 0.03), w = clamp(u - floor(u), 0.02, 0.88), q = pow(w / 0.88, 0.65);
    run = GemsRun(u - floor(u)); pace = 0.65 * (1.0 - 2.0 * q) / (max(1.0 - q, 0.05) * w) * _GemsSurf.y; float l = length(up);
    return up / max(l, 1e-3) * smoothstep(0.3, 0.75, l / (2.0 * e));   // nothing where the shores of a stream's mouth face each other: there is no one way inland
}

float GemsSurf(float2 p, float deep, float2 shore, out float white)
{
    white = 0.0; float there = shore.y * smoothstep(13.0, 8.0, shore.x), rise = 0.0;
    [branch] if (there > 0.001 && _GemsSurf.x > 0.0 && deep >= -1.0)
    {
        float u = _GemsSurf.z + max(shore.x, 0.0) * _GemsSurf.y + 0.9 * GemsNoise(p * 0.03), wave = floor(u), w = u - wave, big = 0.45 + 0.75 * GemsNoise(p * 0.07 + wave * float2(5.3, 9.1)), h = max(deep, 0.0);
        float free = _GemsSurf.x * big * pow(3.0 / clamp(h, 0.3, 3.0), 0.25), most = 0.55 * h, high = min(free, most), broken = smoothstep(0.7, 1.3, free / max(most, 0.01)), front = lerp(0.42, 0.10, broken);
        float s = w < front ? smoothstep(0.0, front, w) : pow(max(1.0 - (w - front) / (1.0 - front), 0.0), lerp(1.6, 2.6, broken));   // it comes up fast and sinks slowly
        float run = GemsRun(w), film = max(run, 0.6 * smoothstep(0.0, 0.2, run)), top = min(1.6 * _GemsSurf.x * big, 0.5), line_ = top * run, sheet = 0.30 * top, land = max(-deep, 0.0);
        if (deep >= 0.0) { rise = high * s + sheet * film * exp(-h / 0.12); white = broken * smoothstep(0.0, 0.6 * front, w) * smoothstep(front + 0.20, front, w); }
        else { rise = line_ > land ? land + sheet * film * sqrt(1.0 - land / max(line_, 1e-4)) : line_ - 0.02;   // sliding back it stays a sheet: its edge draws back, it does not thin out all over
            float in_ = (line_ - land) / max(top, 1e-3); white = step(land, line_) * max(0.8 * smoothstep(0.45, 0.1, in_) * smoothstep(0.55, 0.3, w), 0.45 * smoothstep(0.22, 0.03, in_) * smoothstep(0.88, 0.7, w)); }
        white *= there; rise = rise * there - (deep < 0.0 ? (1.0 - there) * 0.1 : 0.0);
    }
    return rise;
}
#endif
