// The light on woven cloth, as thin cylinders that run two ways. After Sadeghi, Bisker, De Deken, Jensen 2013, "A practical microcylinder appearance model for cloth rendering": each way has a surface reflection on
// a cone around the thread and a coloured part from inside it (their eq. 2 to 4), hides itself at a low angle (7 to 9) and counts for as much as is seen of it (11 to 15).
// Each thread is taken at two places, where it climbs over its neighbour and where it goes down again: the four are the four parts of the vectors below, warp up and down, weft up and down. Light from the far side is not in the paper: see ClothGlow and "side".
// It gives back no more than it gets for any dye up to 0.75 with ClothRoom. Plain statements only: Tools read this file and run it outside Unity (energy, no NaN)
#ifndef MC_CLOTH_THREADS_INCLUDED
#define MC_CLOTH_THREADS_INCLUDED

// Lobe widths and bend in degrees. Linen: the paper's table II (a); silk: its (b), the lobes a little wider, for a mesh as coarse as ours; wool: ours, a rough twisted thread
#define CLOTH_WAY(surface, inside, everyway, bend) float4(1641.4 / ((surface) * (surface)), 1641.4 / ((inside) * (inside)), everyway, sin((bend) * 0.0174533))
#define CLOTH_LINEN 0
#define CLOTH_WOOL 1
#define CLOTH_SILK 2
static const float4 kClothFibres[18] =
{
    // warp                       weft                             covered by warp, weft; dye let through; open   surface, gains: other side, inside, surface   threads to the metre; fuzz; slubs; -; flat
    CLOTH_WAY(12, 24, 0.3, 25), CLOTH_WAY(12, 24, 0.3, 25), float4(0.45, 0.45, 0.42, 0.030), float4(0.035, 2.45, 3.15, 1.3), float4(400, 0.08, 1.0, 0), float4(0.5, 0.5, 0.7, 0),
    CLOTH_WAY(30, 50, 0.7, 20), CLOTH_WAY(30, 50, 0.7, 20), float4(0.48, 0.48, 0.24, 0.006), float4(0.046, 2.20, 2.75, 1.2), float4(260, 0.34, 0.8, 0), float4(0.45, 0.45, 0.45, 0),
    CLOTH_WAY(7, 12, 0.2, 32),  CLOTH_WAY(18, 32, 0.3, 0),  float4(0.74, 0.25, 0.50, 0.015), float4(0.045, 1.95, 2.90, 1.4), float4(900, 0.00, 0.3, 0), float4(1.5, 0.5, 1.3, 0),
};

// l, e: to the sun, to the eye, along (warp, weft, normal); e.z > 0, l.z < 0 where the sun is on the other side of the cloth. cover: how much of the cloth each way covers. lean: how much of each way climbs here, 0.5 for all of it.
// warp, weft: 1 / (2 width^2) of the surface lobe and of the lobe from inside, how much of the inside goes every way, sine of how steep it climbs. fibre: surface at right angles; gains, so that the mean is a plain matt cloth's: other side, inside, surface.
// flat (ours): takes back what theirs sends out too much of when the sun is low, more than falls on it.
// x: from inside, 1 on the average for sun.z, to be multiplied by the dye; y: off the surface, white. Both with the cosine at the sun, for a light colour as URP gives it
float2 ClothThreads(float3 l, float3 e, float4 warp, float4 weft, float2 cover, float2 lean, float4 fibre, float3 flat)
{
    float same = step(0.0, l.z);
    float side = 2.0 * same - 1.0;
    float ez = max(e.z, 0.02);
    float4 s = float4(warp.w, -warp.w, weft.w, -weft.w);
    float4 c = sqrt(1.0 - s * s);
    // sines of the angles off the normal plane of the thread, and how far along its own normal
    float4 si = l.xxyy * c + l.z * s;
    float4 sr = e.xxyy * c + ez * s;
    float4 mi = max(side * (l.z * c - l.xxyy * s), 0.0);
    // ours: threads that climb to a low sun would get more than falls on the cloth; as much for all of them as there is
    float caught = 0.5 * dot(mi, float4(cover.xx, cover.yy)) / (cover.x + cover.y);
    mi = mi * abs(l.z) / max(caught, 0.7 * abs(l.z) + 0.0001);
    float4 mr = max(ez * c - e.xxyy * s, 0.0);
    float4 ci = max(1.0 - si * si, 0.0025);
    float4 cr = max(1.0 - sr * sr, 0.0025);
    float4 overi = rsqrt(ci);
    float4 overr = rsqrt(cr);
    ci = ci * overi;
    cr = cr * overr;
    float4 turn = saturate(0.5 + 0.5 * (l.yyxx * e.yyxx + side * mi * mr) * overi * overr);
    float4 wide = sqrt(turn);
    float4 cd = max(0.5 + 0.5 * (ci * cr + si * sr), 0.15);
    float4 overd = rsqrt(cd);
    cd = cd * overd;
    float4 mid = 0.5 * (si + sr) * overd;
    mid = mid * mid;
    float4 bs = float4(warp.xx, weft.xx);
    float4 bv = float4(warp.yy, weft.yy);
    float4 kd = float4(warp.zz, weft.zz);
    float4 surface = sqrt(bs * 0.31831) * exp(-bs * mid);
    float4 inside = sqrt(bv * 0.31831) * exp(-bv * mid);
    // hidden by the next thread, for the sun and for the eye; the same ones are hidden from both when they look the same way
    // (a sixteenth power for their Gaussian of 20 degrees)
    float4 alike = turn * turn;
    alike = alike * alike;
    alike = alike * alike;
    alike = alike * alike;
    mr = mr * overr;
    float4 mask = lerp(mi * mr, min(mi, mr * ci), same * alike);
    mr = mr * cr;
    float4 qi = rsqrt(mi * mi + si * si + 0.0001);
    float4 qr = rsqrt(mr * mr + sr * sr + 0.0001);
    float4 pi = mi * qi;
    float4 pr = mr * qr;
    // (theirs takes the smaller one where the two look the same way, as above: it makes next to no difference to a share)
    float4 seen = pi * pr;
    seen = seen * float4(cover.xx, cover.yy) * float4(lean.x, 1.0 - lean.x, lean.y, 1.0 - lean.y);
    float4 part = seen * mask * overd * overd / (dot(seen, float4(1.0, 1.0, 1.0, 1.0)) + saturate(1.0 - cover.x - cover.y) * ez + 0.0001);
    float4 low = 1.0 - cd * wide;
    float4 fresnel = fibre.x + (1.0 - fibre.x) * low * low * low * low * low;
    float2 enter = float2(1.0 - abs(l.z), 1.0 - ez);
    enter = 1.0 - enter * enter * enter * enter * enter;
    float2 steep = l.xy * l.xy;
    float both = 4.0 * steep.x * steep.y;
    float back = 1.0 + dot(flat, float3(steep, both * both));
    float body = dot(part, (kd + (1.0 - kd) * inside) / (ci + cr)) * enter.x * enter.y * lerp(fibre.y, fibre.z / back, same);
    float shine = dot(part, fresnel * wide * surface) * same * fibre.w;
    return float2(body, shine);
}

// Not in the paper: what comes straight through between the threads, spread a little by them. ahead: cosine from the eye's own line on to the sun; 1: looking right at it. Times how open the cloth is and the cosine at the sun
float ClothGlow(float ahead)
{
    return 0.8 * 14.0 * exp(28.0 * ahead - 28.0) + 0.2 * 3.0 * exp(6.0 * ahead - 6.0);
}

// What may come through at most, for what the dye sends back
float3 ClothRoom(float3 dye, float open)
{
    return max(0.92 - 1.06 * dye - open, 0.0) * 0.85;
}
#endif
