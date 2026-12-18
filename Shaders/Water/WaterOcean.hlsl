/* * "Procedural Ocean Study" by Raffa Hitipeuw
 * Copyright © 2026
 * * Licensed under a Creative Commons Attribution-NonCommercial-ShareAlike 3.0 Unported License.
 * * You are free to:
 * - Share: copy and redistribute the material in any medium or format.
 * - Adapt: remix, transform, and build upon the material.
 * * Under the following terms:
 * - Attribution: You must give appropriate credit and provide a link to the license.
 * - NonCommercial: You may not use the material for commercial purposes.
 * - ShareAlike: If you remix, transform, or build upon the material, you must
 * distribute your contributions under the same license as the original.
 * * Link: https://www.shadertoy.com/view/wX3BRf
 */
// Adapted for Unity/HLSL; modified.
//
// The ocean swell of large water bodies (Task 12c): the original's wave() and height() only. Its camera, sky,
// raymarch, GGX block, ACES/gamma, fog and microWaves are not used (the water shader does the shading and the
// ripples replace the micro waves). Modifications:
//   - the length(p) * 0.12 phase is replaced by a constant per-body phase (WaterOcean.BodyPhase on the CPU):
//     length() of world coordinates breaks on the 100 km planet and centres the pattern on the world origin;
//   - p is in body-relative plane coordinates scaled so the first wave has the body's swellWavelength
//     (q = rel * scale, scale = (2 pi / wavelength) / 0.9: the original's f = 0.9 then IS that wavelength), and
//     drag, speed, iteration count and time are parameters;
//   - [loop] over a runtime iteration count;
//   - the per-iteration directions (sin(iter), cos(iter)), iter = i * 1232.399, come from a 64-entry table
//     (computed in double precision, the same literals on the CPU): no large-argument sin per iteration, and the
//     CPU and the GPU agree exactly on them;
//   - band limit: components shorter than `minLambda` (q units) fade out between 2 x and 1 x minLambda and are
//     replaced by their mean (OCEAN_WAVE_MEAN, so the mean level does not move), and the loop stops at the first
//     one fully faded (the rest are added as their means in closed form). minLambda = 0: no limit, the original.
// C# mirror (keep in step): Scripts/Water/WaterOcean.cs (Height01).
#ifndef MC_WATER_OCEAN_INCLUDED
#define MC_WATER_OCEAN_INCLUDED

// The original's wave(): exp(sin(x) - 1) (sharp crests, broad troughs) and its derivative term.
float2 OceanWave(float2 p, float2 dir, float f, float t)
{
    float x = dot(p, dir) * f + t;
    float w = exp(sin(x) - 1.0);
    return float2(w, -w * cos(x));
}

#define OCEAN_WAVE_MEAN 0.465759607   // mean of exp(sin(x) - 1) over x: I0(1) / e

static const float2 kOceanDirs[64] = {
    float2(0.0, 1.0),
    float2(0.780008746, 0.625768613),
    float2(0.976209981, -0.216827286),
    float2(0.441754386, -0.897136033),
    float2(-0.423337922, -0.905971856),
    float2(-0.971577555, -0.23672147),
    float2(-0.792627556, 0.609706124),
    float2(-0.0204253371, 0.999791381),
    float2(0.767064486, 0.641570007),
    float2(0.980435096, -0.196842634),
    float2(0.459986534, -0.887925891),
    float2(-0.404744825, -0.914429673),
    float2(-0.96653975, -0.256516884),
    float2(-0.804915652, 0.593389243),
    float2(-0.0408421519, 0.999165611),
    float2(0.753800178, 0.657103714),
    float2(0.984251136, -0.176775852),
    float2(0.478026758, -0.878345273),
    float2(-0.385982854, -0.922505955),
    float2(-0.961098667, -0.27620527),
    float2(-0.816867906, 0.576824777),
    float2(-0.0612419259, 0.998122952),
    float2(0.740221356, 0.672363253),
    float2(0.987656509, -0.156635312),
    float2(0.495867531, -0.868398176),
    float2(-0.367059835, -0.930197333),
    float2(-0.955256578, -0.295778413),
    float2(-0.828479333, 0.560019638),
    float2(-0.0816161474, 0.996663837),
    float2(0.726333686, 0.687342256),
    float2(0.990649794, -0.136429417),
    float2(0.513501409, -0.85808875),
    float2(-0.347983665, -0.937500597),
    float2(-0.94901592, -0.315228146),
    float2(-0.839745086, 0.542980838),
    float2(-0.101956316, 0.994788877),
    float2(0.712142962, 0.702034473),
    float2(0.993229742, -0.1161666),
    float2(0.530921034, -0.847421297),
    float2(-0.328762304, -0.9444127),
    float2(-0.942379296, -0.334546353),
    float2(-0.850660466, 0.525715485),
    float2(-0.122253944, 0.992498853),
    float2(0.697655105, 0.716433776),
    float2(0.995395278, -0.0958553128),
    float2(0.54811914, -0.836400268),
    float2(-0.30940377, -0.950930758),
    float2(-0.935349476, -0.353724975),
    float2(-0.861220918, 0.508230784),
    float2(-0.142500563, 0.989794721),
    float2(0.682876159, 0.730534155),
    float2(0.997145497, -0.0755040315),
    float2(0.565088549, -0.825030261),
    float2(-0.289916141, -0.957052052),
    float2(-0.927929392, -0.37275601),
    float2(-0.871422036, 0.49053403),
    float2(-0.162687725, 0.986677609),
    float2(0.667812292, 0.744329727),
    float2(0.998479668, -0.055121247),
    float2(0.581822182, -0.81331602),
    float2(-0.270307548, -0.962774028),
    float2(-0.920122142, -0.391631516),
    float2(-0.881259564, 0.472632607),
    float2(-0.182807008, 0.983148818)
};

// The original's height(): 0..1 (the weighted mean of exp(sin - 1) terms, so in [e^-2, 1]), band-limited to
// wavelengths >= minLambda (q units; 0 = none). iterations <= 64.
float OceanHeight01(float2 p, int iterations, float drag, float speed, float time, float phase, float minLambda)
{
    float f = 0.9;
    float sp = speed;
    float w = 1.0, sum = 0.0, wsum = 0.0;
    [loop] for (int i = 0; i < iterations; i++)
    {
        float fade = minLambda > 0.0 ? saturate(6.2831853 / (f * minLambda) - 1.0) : 1.0;
        if (fade <= 0.0)
        {
            float rest = w * (1.0 - pow(0.82, (float)(iterations - i))) / 0.18;   // the remaining weights
            sum += OCEAN_WAVE_MEAN * rest;
            wsum += rest;
            break;
        }
        float2 d = kOceanDirs[i];
        float2 r = OceanWave(p, d, f, time * sp + phase);
        p += d * r.y * w * drag * fade;
        float v = fade >= 1.0 ? r.x : OCEAN_WAVE_MEAN + (r.x - OCEAN_WAVE_MEAN) * fade;
        sum += v * w;
        wsum += w;
        w = lerp(w, 0.0, 0.18);
        f *= 1.18;
        sp *= 1.07;
    }
    return sum / max(wsum, 1e-6);
}

#endif
