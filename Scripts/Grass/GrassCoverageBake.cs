using UnityEngine;
using UnityEngine.Rendering;

// Straws/thatch/ground pass Task 3: the main grass layer's expected ground cover (GrassGroundCoverage) baked into a
// world-space R8 texture, so a ground shader (GrassLabGround.shader) reads one bilinear sample per pixel instead of
// evaluating the clump field (a 3x3 Voronoi search + the type map) itself.
//
//   texel (i, j) = GrassGroundCoverage at its centre min + (i + 0.5, j + 0.5) x texel (m), up = +Y (flat world)
//   _GrassCoverageTex   the texture (R8 or R16, bilinear + mips, clamp)
//   _GrassCoverageRect  x, y world xz of the min corner, z = 1 / (width x texel), w = 1 / (height x texel); 0 = none
//
// Texel size: 0.1 m by default. The coverage's finest feature is the clump border band (GRASS_CLUMP_PULL_BAND 0.35 x
// the 1.8 m cell = 0.63 m, plus the outskirts band 0.5 x 1.8 = 0.9 m), so 0.1 m puts 6-9 texels across it and the
// bilinear error stays well under 0.05 (GrassClumpTests.Ground_BakedCoverageMatchesAnalytic). The lab's 144 m field is
// 1440 x 1440 texels = 2 MB (2.8 MB with mips), baked in one dispatch after each main scatter. Sides are capped at
// MaxSize: a larger area gets coarser texels.
// The CPU side of the layout and the sampling (TexelCentre, ShaderRect, SampleBilinear) mirror the compute kernel and
// GrassLabGround.shader's GroundCoverageBaked for the tests.
public sealed class GrassCoverageBake : System.IDisposable
{
    public const float DefaultTexel = 0.1f;
    public const int MaxSize = 2048;

    public static readonly int
        kCoverageTex = Shader.PropertyToID("_GrassCoverageTex"),
        kCoverageRect = Shader.PropertyToID("_GrassCoverageRect");
    static readonly int
        kBakeRect = Shader.PropertyToID("_GrassCoverageBakeRect"),
        kBakeSize = Shader.PropertyToID("_GrassCoverageBakeSize"),
        kBakeOut = Shader.PropertyToID("_GrassCoverageOut");

    RenderTexture _rt;
    public RenderTexture Texture => _rt;
    public Vector4 Rect { get; private set; }

    // Texels per side for a world size and a requested texel size (at least 1, at most MaxSize), and the texel size
    // actually used (square texels; the larger side decides).
    public static void Layout(Vector2 size, float texel, out int width, out int height, out float texelUsed)
    {
        texelUsed = Mathf.Max(1e-3f, texel);
        float longest = Mathf.Max(size.x, size.y);
        if (longest / texelUsed > MaxSize) texelUsed = longest / MaxSize;
        width = Mathf.Clamp(Mathf.CeilToInt(size.x / texelUsed - 1e-4f), 1, MaxSize);
        height = Mathf.Clamp(Mathf.CeilToInt(size.y / texelUsed - 1e-4f), 1, MaxSize);
    }

    // = CSBakeCoverage's sample point for texel (i, j).
    public static Vector2 TexelCentre(Vector2 min, float texel, int i, int j) =>
        new Vector2(min.x + (i + 0.5f) * texel, min.y + (j + 0.5f) * texel);

    // _GrassCoverageRect for a baked texture.
    public static Vector4 ShaderRect(Vector2 min, int width, int height, float texel) =>
        new Vector4(min.x, min.y, 1f / (width * texel), 1f / (height * texel));

    // = GroundCoverageBaked (GrassLabGround.shader) at mip 0: bilinear between texel centres, clamped to the edge
    // texels, 1 outside the rect or with no rect. texels: row-major (j x width + i).
    public static float SampleBilinear(float[] texels, int width, int height, Vector4 rect, Vector2 xz)
    {
        if (!(rect.z > 0f)) return 1f;
        float u = (xz.x - rect.x) * rect.z, v = (xz.y - rect.y) * rect.w;
        if (u < 0f || v < 0f || u > 1f || v > 1f) return 1f;
        float tx = u * width - 0.5f, ty = v * height - 0.5f;
        int x0 = Mathf.FloorToInt(tx), y0 = Mathf.FloorToInt(ty);
        float fx = tx - x0, fy = ty - y0;
        int xa = Mathf.Clamp(x0, 0, width - 1), xb = Mathf.Clamp(x0 + 1, 0, width - 1);
        int ya = Mathf.Clamp(y0, 0, height - 1), yb = Mathf.Clamp(y0 + 1, 0, height - 1);
        float a = Mathf.Lerp(texels[ya * width + xa], texels[ya * width + xb], fx);
        float b = Mathf.Lerp(texels[yb * width + xa], texels[yb * width + xb], fx);
        return Mathf.Lerp(a, b, fy);
    }

    // What an R8 texel stores.
    public static float QuantizeR8(float v) => Mathf.Round(Mathf.Clamp01(v) * 255f) / 255f;

    // Bakes sys's coverage over [min, min + size] (world xz, m) and binds it as the global _GrassCoverageTex /
    // _GrassCoverageRect. False (globals cleared: coverage 1 everywhere) without compute support or a kernel.
    public bool Bake(GrassSystem sys, ComputeShader cs, Vector2 min, Vector2 size, float texel)
    {
        if (sys == null || cs == null || !SystemInfo.supportsComputeShaders || !cs.HasKernel("CSBakeCoverage"))
        {
            ClearGlobals();
            return false;
        }
        Layout(size, texel, out int w, out int h, out float t);
        if (_rt == null || !_rt.IsCreated() || _rt.width != w || _rt.height != h)
        {
            Release();
            var fmt = SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.R8) ? RenderTextureFormat.R8 : RenderTextureFormat.RHalf;
            _rt = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear)
            {
                name = "GrassCoverage",
                enableRandomWrite = true,
                useMipMap = true,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _rt.Create();
        }
        int k = cs.FindKernel("CSBakeCoverage");
        sys.BindGroundCoverage(cs, k);
        cs.SetVector(kBakeRect, new Vector4(min.x, min.y, t, 0f));
        cs.SetInts(kBakeSize, w, h, 0, 0);
        cs.SetTexture(k, kBakeOut, _rt, 0);
        cs.Dispatch(k, (w + 7) / 8, (h + 7) / 8, 1);
        _rt.GenerateMips();
        Rect = ShaderRect(min, w, h, t);
        Shader.SetGlobalTexture(kCoverageTex, _rt);
        Shader.SetGlobalVector(kCoverageRect, Rect);
        return true;
    }

    // No baked coverage: GroundCoverageBaked returns 1 (dense) everywhere.
    public static void ClearGlobals()
    {
        Shader.SetGlobalVector(kCoverageRect, Vector4.zero);
        Shader.SetGlobalTexture(kCoverageTex, Texture2D.whiteTexture);
    }

    void Release()
    {
        if (_rt == null) return;
        _rt.Release();
        if (Application.isPlaying) Object.Destroy(_rt); else Object.DestroyImmediate(_rt);
        _rt = null;
    }

    public void Dispose()
    {
        Release();
        ClearGlobals();
    }
}
