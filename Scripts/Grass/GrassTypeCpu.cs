using UnityEngine;

// CPU mirror of the grass-type pick (look pass 1 Task 2): GrassScatter.compute's GrassTypeWeights (the 4-texel
// gather of the RGBA type map, bilinear weights, wrap repeat) and GrassCommon.hlsl's GrassPickType /
// GrassTypeDensityMul, for the tests. Same float order as the HLSL; keep the two in sync.
public static class GrassTypeCpu
{
    public const uint PickSalt = 0x7A3D1F29u;   // = GRASS_TYPE_PICK_SALT

    // The pick's random number for a blade: GrassHash01(s ^ GRASS_TYPE_PICK_SALT), s = the blade's scatter hash.
    public static float PickHash01(uint bladeHash) => GrassClumpCpu.Hash01(bladeHash ^ PickSalt);

    // = GrassTypeBilinear
    public static Vector4 Bilinear(Vector4 t00, Vector4 t10, Vector4 t01, Vector4 t11, float fx, float fy)
    {
        Vector4 a = t00 + (t10 - t00) * fx;
        Vector4 b = t01 + (t11 - t01) * fx;
        return a + (b - a) * fy;
    }

    // = GrassTypeWeights. texels: row-major (y * width + x), linear values as the shader loads them.
    public static Vector4 Weights(Vector4[] texels, int width, int height, Vector2 q, float invTile)
    {
        float sx = Mathf.Max(width, 1), sy = Mathf.Max(height, 1);
        float tx = q.x * invTile * sx - 0.5f, ty = q.y * invTile * sy - 0.5f;
        float flx = Mathf.Floor(tx), fly = Mathf.Floor(ty);
        float fx = tx - flx, fy = ty - fly;
        float ax = flx - sx * Mathf.Floor(flx / sx), ay = fly - sy * Mathf.Floor(fly / sy);
        float bx = ax + 1f, by = ay + 1f;
        if (bx >= sx) bx = 0f;
        if (by >= sy) by = 0f;
        int iax = (int)ax, iay = (int)ay, ibx = (int)bx, iby = (int)by, w = (int)sx;
        return Bilinear(texels[iay * w + iax], texels[iay * w + ibx], texels[iby * w + iax], texels[iby * w + ibx], fx, fy);
    }

    static Vector4 Mask(Vector4 w, int count) => new Vector4(
        count > 0 ? Mathf.Max(w.x, 0f) : 0f, count > 1 ? Mathf.Max(w.y, 0f) : 0f,
        count > 2 ? Mathf.Max(w.z, 0f) : 0f, count > 3 ? Mathf.Max(w.w, 0f) : 0f);

    // = GrassPickType. Always in 0 .. max(count, 1) - 1.
    public static int Pick(Vector4 w, float hash01, int count)
    {
        w = Mask(w, count);
        float total = w.x + w.y + w.z + w.w;
        if (!(total > 0f)) return 0;
        float r = hash01 * total;
        int pick = 0;
        bool done = false;
        float acc = 0f;
        for (int i = 0; i < 4; i++)
        {
            acc += w[i];
            if (!done && w[i] > 0f) { pick = i; done = r < acc; }
        }
        return pick;
    }

    // = GrassTypeDensityMul
    public static float DensityMul(Vector4 w, Vector4 density, int count)
    {
        w = Mask(w, count);
        float total = w.x + w.y + w.z + w.w;
        return total > 0f ? Vector4.Dot(w, density) / total : density.x;
    }
}
