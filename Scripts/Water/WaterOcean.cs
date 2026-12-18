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
// CPU mirror of Shaders/Water/WaterOcean.hlsl (the ocean swell of large water bodies, Task 12c): the same
// Height01 as the shader's OceanHeight01, plus the per-body parameters both sides use. Used by the underwater
// test (WaterSystem.FindUnderwaterBody), wading contacts and future buoyancy. The modifications to the original
// are listed in WaterOcean.hlsl.
using UnityEngine;

//
// Swell of a body at a world point, in metres above its flat level, along `up`:
//   rel   = (worldPos - SurfaceCentre) on the plane (tangent, bitangent)       body-relative: no 1e5 coordinates
//   q     = rel * Scale(swellWavelength)
//   h     = Amplitude(body) * Height01(q, swellIterVertex, swellDrag, swellSpeed, time, BodyPhase(body), minLambda * Scale)
//   minLambda = the band limit in metres (0 = full detail; the vertex stage uses VertexMinLambda(distance from
//           the camera), and the SampleHeight overload with minLambdaMetres mirrors it)
// Amplitude = swellHeight * saturate(Extent / 200 m): small ponds sharing a preset stay calm. h is in
// [0, swellHeight]. WaterSystem multiplies it by the shore taper of the body's swell mask (not included here).
public static class WaterOcean
{
    public const float ReferenceFrequency = 0.9f;   // the original's first-wave frequency
    public const float FullSwellExtent = 200f;      // bodies this wide (m) or wider get the full swellHeight
    public const float NormalEpsilonQ = 0.004f;     // the original's normal epsilon, in q units

    // The one clock of the swell: WaterSystem publishes it as _WaterOceanTime every frame, and every CPU
    // sample uses it, so the CPU and the GPU never drift apart (not _Time.y).
    public static float Now => Time.timeSinceLevelLoad;

    public static bool HasSwell(in WaterBodyDesc d) => d.preset != null && d.preset.swellHeight > 0f;

    // Full width (m) of the body: the larger side of the footprint's wet bounds, else the ellipse's diameter.
    public static float Extent(in WaterBodyDesc d)
    {
        var f = d.footprint;
        if (f != null && f.wetCount > 0)
        {
            Vector2 size = f.boundsMax - f.boundsMin;
            return Mathf.Max(size.x, size.y);
        }
        return 2f * d.MaxRadius;
    }

    // Swell amplitude (m) of the body before the shore taper: 0 without swell.
    public static float Amplitude(in WaterBodyDesc d) =>
        HasSwell(d) ? d.preset.swellHeight * Mathf.Clamp01(Extent(d) / FullSwellExtent) : 0f;

    // Metres -> q: the first wave of Height01 then has a wavelength of `wavelength` metres.
    public static float Scale(float wavelength) => 2f * Mathf.PI / Mathf.Max(0.1f, wavelength) / ReferenceFrequency;

    // Constant phase per body (replaces the original's length(p) * 0.12): a hash of the rounded surface centre,
    // in [0, 2 pi). Computed here and passed to the shader, so both use the same value.
    public static float BodyPhase(in WaterBodyDesc d)
    {
        Vector3 c = d.SurfaceCentre;
        unchecked
        {
            uint h = (uint)Mathf.RoundToInt(c.x) * 73856093u ^ (uint)Mathf.RoundToInt(c.y) * 19349663u ^ (uint)Mathf.RoundToInt(c.z) * 83492791u;
            h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
            return (h & 0xFFFF) / 65536f * 2f * Mathf.PI;
        }
    }

    // Body-relative plane coordinates (m) of worldPos: along the tangent and bitangent from SurfaceCentre.
    public static Vector2 PlaneCoords(in WaterBodyDesc d, Vector3 worldPos)
    {
        Vector3 up = d.up.sqrMagnitude > 1e-8f ? d.up.normalized : Vector3.up;
        WaterSystem.TangentFrame(up, out Vector3 t, out Vector3 b);
        Vector3 r = worldPos - d.SurfaceCentre;
        return new Vector2(Vector3.Dot(r, t), Vector3.Dot(r, b));
    }

    // The swell (m above the flat level, before the shore taper) at worldPos at `time` (use WaterOcean.Now),
    // with swellIterVertex iterations - what the water's vertex stage displaces by. 0 without swell.
    public static float SampleHeight(in WaterBodyDesc d, Vector3 worldPos, float time)
    {
        float amp = Amplitude(d);
        if (amp <= 0f) return 0f;
        var p = d.preset;
        Vector2 q = PlaneCoords(d, worldPos) * Scale(p.swellWavelength);
        return amp * Height01(q, p.swellIterVertex, p.swellDrag, p.swellSpeed, time, BodyPhase(d));
    }

    // The same, band-limited to wavelengths >= minLambdaMetres (VertexMinLambda): what the vertex stage shows
    // there. Within ~12 m of the camera (default preset and grid) the limit removes nothing.
    public static float SampleHeight(in WaterBodyDesc d, Vector3 worldPos, float time, float minLambdaMetres)
    {
        float amp = Amplitude(d);
        if (amp <= 0f) return 0f;
        var p = d.preset;
        float scale = Scale(p.swellWavelength);
        Vector2 q = PlaneCoords(d, worldPos) * scale;
        return amp * Height01(q, p.swellIterVertex, p.swellDrag, p.swellSpeed, time, BodyPhase(d), Mathf.Max(0f, minLambdaMetres) * scale);
    }

    public const float WaveMean = 0.465759607f;   // mean of exp(sin(x) - 1): I0(1) / e (OCEAN_WAVE_MEAN)

    // The original's wave() + height() (OceanHeight01 in WaterOcean.hlsl, keep in step): 0..1, band-limited to
    // wavelengths >= minLambda (q units; 0 = none, the original). iterations <= 64.
    public static float Height01(Vector2 p, int iterations, float drag, float speed, float time, float phase, float minLambda = 0f)
    {
        iterations = Mathf.Clamp(iterations, 0, Dirs.Length);
        float f = ReferenceFrequency, sp = speed;
        float w = 1f, sum = 0f, wsum = 0f;
        for (int i = 0; i < iterations; i++)
        {
            float fade = minLambda > 0f ? Mathf.Clamp01(6.2831853f / (f * minLambda) - 1f) : 1f;
            if (fade <= 0f)
            {
                float rest = w * (1f - Mathf.Pow(0.82f, iterations - i)) / 0.18f;
                sum += WaveMean * rest;
                wsum += rest;
                break;
            }
            Vector2 d = Dirs[i];
            float x = (p.x * d.x + p.y * d.y) * f + time * sp + phase;
            float wave = Mathf.Exp(Mathf.Sin(x) - 1f);
            float deriv = -wave * Mathf.Cos(x);
            p.x += d.x * deriv * w * drag * fade;
            p.y += d.y * deriv * w * drag * fade;
            float v = fade >= 1f ? wave : WaveMean + (wave - WaveMean) * fade;
            sum += v * w;
            wsum += w;
            w = Mathf.Lerp(w, 0f, 0.18f);
            f *= 1.18f;
            sp *= 1.07f;
        }
        return sum / Mathf.Max(wsum, 1e-6f);
    }

    // Swell LOD (I-1): the shortest wavelength (m) the vertex stage keeps at a point `cheb` metres (Chebyshev, in
    // the plane) from the camera - 1.5 x a conservative bound on the grid spacing there. The rings double their
    // step every ring, and the grid's centre is within snapHalf of the camera, so the spacing at `cheb` is at most
    // max(step0, 2 (cheb + snapHalf) / halfCells). A pure, continuous function of position: no seams at ring edges
    // and no pops when the grid snaps. The shader mirrors it (OceanVertexMinLambda in Water.shader).
    public static float VertexMinLambda(float cheb, float step0, int halfCells, float snapHalf) =>
        1.5f * Mathf.Max(step0, 2f * (cheb + snapHalf) / Mathf.Max(1, halfCells));

    // The per-iteration directions (sin(i * 1232.399), cos(i * 1232.399)), the same literals as kOceanDirs.
    static readonly Vector2[] Dirs =
    {
        new Vector2(0.0f, 1.0f),
        new Vector2(0.780008746f, 0.625768613f),
        new Vector2(0.976209981f, -0.216827286f),
        new Vector2(0.441754386f, -0.897136033f),
        new Vector2(-0.423337922f, -0.905971856f),
        new Vector2(-0.971577555f, -0.23672147f),
        new Vector2(-0.792627556f, 0.609706124f),
        new Vector2(-0.0204253371f, 0.999791381f),
        new Vector2(0.767064486f, 0.641570007f),
        new Vector2(0.980435096f, -0.196842634f),
        new Vector2(0.459986534f, -0.887925891f),
        new Vector2(-0.404744825f, -0.914429673f),
        new Vector2(-0.96653975f, -0.256516884f),
        new Vector2(-0.804915652f, 0.593389243f),
        new Vector2(-0.0408421519f, 0.999165611f),
        new Vector2(0.753800178f, 0.657103714f),
        new Vector2(0.984251136f, -0.176775852f),
        new Vector2(0.478026758f, -0.878345273f),
        new Vector2(-0.385982854f, -0.922505955f),
        new Vector2(-0.961098667f, -0.27620527f),
        new Vector2(-0.816867906f, 0.576824777f),
        new Vector2(-0.0612419259f, 0.998122952f),
        new Vector2(0.740221356f, 0.672363253f),
        new Vector2(0.987656509f, -0.156635312f),
        new Vector2(0.495867531f, -0.868398176f),
        new Vector2(-0.367059835f, -0.930197333f),
        new Vector2(-0.955256578f, -0.295778413f),
        new Vector2(-0.828479333f, 0.560019638f),
        new Vector2(-0.0816161474f, 0.996663837f),
        new Vector2(0.726333686f, 0.687342256f),
        new Vector2(0.990649794f, -0.136429417f),
        new Vector2(0.513501409f, -0.85808875f),
        new Vector2(-0.347983665f, -0.937500597f),
        new Vector2(-0.94901592f, -0.315228146f),
        new Vector2(-0.839745086f, 0.542980838f),
        new Vector2(-0.101956316f, 0.994788877f),
        new Vector2(0.712142962f, 0.702034473f),
        new Vector2(0.993229742f, -0.1161666f),
        new Vector2(0.530921034f, -0.847421297f),
        new Vector2(-0.328762304f, -0.9444127f),
        new Vector2(-0.942379296f, -0.334546353f),
        new Vector2(-0.850660466f, 0.525715485f),
        new Vector2(-0.122253944f, 0.992498853f),
        new Vector2(0.697655105f, 0.716433776f),
        new Vector2(0.995395278f, -0.0958553128f),
        new Vector2(0.54811914f, -0.836400268f),
        new Vector2(-0.30940377f, -0.950930758f),
        new Vector2(-0.935349476f, -0.353724975f),
        new Vector2(-0.861220918f, 0.508230784f),
        new Vector2(-0.142500563f, 0.989794721f),
        new Vector2(0.682876159f, 0.730534155f),
        new Vector2(0.997145497f, -0.0755040315f),
        new Vector2(0.565088549f, -0.825030261f),
        new Vector2(-0.289916141f, -0.957052052f),
        new Vector2(-0.927929392f, -0.37275601f),
        new Vector2(-0.871422036f, 0.49053403f),
        new Vector2(-0.162687725f, 0.986677609f),
        new Vector2(0.667812292f, 0.744329727f),
        new Vector2(0.998479668f, -0.055121247f),
        new Vector2(0.581822182f, -0.81331602f),
        new Vector2(-0.270307548f, -0.962774028f),
        new Vector2(-0.920122142f, -0.391631516f),
        new Vector2(-0.881259564f, 0.472632607f),
        new Vector2(-0.182807008f, 0.983148818f)
    };
}
