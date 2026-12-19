using System.Collections.Generic;
using UnityEngine;

// Shane's "Desert Canyon" (Shadertoy Xs33Df, 2016, CC BY-NC-SA 4.0) as a
// density leaf. Its map() is evaluated EXACTLY, in the shader's own units, at
// u = p / scale, and the result is multiplied by scale -- a uniform scaling,
// so every proportion of the original survives (the old Alien port scaled the
// hills but not the tunnel terms and lost the shape):
//
//   tx  = pebbles(u.xz/16 + u.xy/80)                       (the pebble texture, channel 0)
//   q   = u*.25;  h = dot(sin(q)*cos(q.yzx), .222) + dot(sin(1.5q)*cos(1.5q.yzx), .111)
//   d   = u.y + 6h                                         (ground with rocky hills)
//   q   = sin(u*.5 + h);  h2 = q.x*q.y*q.z                 (undulating wall layer)
//   tnl = 1.5 - length((u.xy - path(u.z)) * (.33, .66)) + h2 + (1 - tx)*.25
//   map = smax(d, tnl, 2) - tx*.5 + tnl*.8                 (positive = air)
//
// density = -map * scale (ours: positive = solid). The real pebble texture is
// sampled (Assets/TerrainGen/Textures/PebbleCanyon/pebbles.bytes: the 512x512
// red channel), through a box-filtered mip chain picked from the sample
// spacing, so coarse LOD rings see the pebbles' average instead of aliasing
// (noise-terrain rule 3). CPU and GPU sample the same float array the same
// way (DensityPebbleCanyon.hlsl), so they agree.
//
// The one change for a world instead of a camera flight: the original has a
// single tunnel whose walls rise forever away from it. Here the canyon repeats
// every canyonSpacing units along x, each with its own phase along z, and the
// tunnel term uses the smooth-min distance to the two nearest canyons, so the
// valleys meet at ridges. canyonSpacing 0 = the single original canyon.
[CreateAssetMenu(fileName = "PebbleCanyonField", menuName = "Marching Cubes/Volume (Pebble Canyon)")]
public class PebbleCanyonField : DensityField
{
    [Header("World")]
    public int seed = 7;
    [Tooltip("Metres per shader unit. 3: the tunnel is ~27 m wide and ~14 m tall, the pebbles 1.5-6 m.")]
    public float scale = 3f;
    [Tooltip("Shader units between neighbouring canyons along x (0 = one canyon along z through x = 0, as in the shader). Keep > 2 x pathAmpA + 30.")]
    public float canyonSpacing = 90f;

    [Header("Pebble texture (Shadertoy iChannel0)")]
    [Tooltip("512 x 512 bytes, row 0 = top of the image (Tools: the red channel of pebbles.png).")]
    public TextAsset pebbleData;
    [Tooltip("Added to the mip level picked from the sample spacing. + = smoother, - = crisper (aliases sooner).")]
    public float pebbleLodBias = 0f;
    [Tooltip("tx * this is subtracted from map (shader: .5).")]
    public float pebbleAmp = 0.5f;
    [Tooltip("(1 - tx) * this widens the tunnel (shader: .25).")]
    public float pebbleTunnel = 0.25f;

    [Header("Surface shading (Shane's normals and crevices, per pixel)")]
    [Tooltip("pebbles.png as a texture (linear): the full-resolution pebbles the mesh is too coarse for.")]
    public Texture2D pebbleTexture;
    [Tooltip("pebbles_deriv.png: d(pebbles)/du, dv per texel x 8 + 0.5 (linear).")]
    public Texture2D pebbleDerivTexture;
    [Tooltip("organic_deriv.png: d(grey organic)/du, dv per texel + 0.5 (linear): Shane's doBumpMap.")]
    public Texture2D organicDerivTexture;
    [Tooltip("How strongly the full-resolution pebbles bend the normal (0 = mesh normals only).")]
    public float pebbleNormal = 0.65f;
    [Tooltip("Shane's organic bump (bumpfactor .007 = 1).")]
    public float organicBump = 1f;
    [Tooltip("Crevice darkening between pebbles (Shane's curve()).")]
    public float crevice = 1f;

    [Header("Hills and walls (shader units)")]
    public float hillAmp = 6f;
    public float wallDetail = 1f;

    [Header("Tunnel (shader units)")]
    public float tunnelRadius = 1.5f;
    public Vector2 tunnelSquash = new Vector2(0.33f, 0.66f);
    public float tunnelBlend = 2f;
    public float tunnelReinforce = 0.8f;
    public float pathAmpA = 20f;
    public float pathFreqA = 0.04f;
    public float pathAmpB = 4f;
    public float pathFreqB = 0.09090909f;
    public float pathDrift = 3f;
    public float pathDriftFreq = 0.025f;

    public const int TexSize = 512;
    public const int TexLevels = 10;   // 512 .. 1

    // ---- pebble texture (shared CPU data; the GPU gets the same array) ----

    static readonly Dictionary<int, float[]> s_mips = new Dictionary<int, float[]>();
    [System.NonSerialized] float[] _mips;

    // The whole mip chain, level 0 first (level L is (512 >> L)^2 floats, row
    // 0 = the image's top row). Null without valid pebbleData.
    public float[] MipData
    {
        get
        {
            var m = _mips;
            if (m != null) return m;
            if (pebbleData == null) return null;
            var bytes = pebbleData.bytes;
            if (bytes == null || bytes.Length != TexSize * TexSize) return null;
            lock (s_mips)
            {
                int key = pebbleData.GetInstanceID();
                if (!s_mips.TryGetValue(key, out m))
                {
                    m = BuildMips(bytes);
                    s_mips[key] = m;
                }
            }
            _mips = m;
            return m;
        }
    }

    static float[] BuildMips(byte[] bytes)
    {
        int total = 0;
        for (int l = 0; l < TexLevels; l++) total += (TexSize >> l) * (TexSize >> l);
        var m = new float[total];
        for (int i = 0; i < TexSize * TexSize; i++) m[i] = bytes[i] * (1f / 255f);
        int src = 0, dst = TexSize * TexSize;
        for (int l = 1; l < TexLevels; l++)
        {
            int n = TexSize >> l, ns = n * 2;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int a = src + (2 * y) * ns + 2 * x;
                    m[dst + y * n + x] = 0.25f * (m[a] + m[a + 1] + m[a + ns] + m[a + ns + 1]);
                }
            src = dst;
            dst += n * n;
        }
        return m;
    }

    // sum of (512 >> i)^2 for i < l
    static int LevelOffset(int l) => (1048576 - (1048576 >> (2 * l))) / 3;

    // Bilinear, wrapping, GL texel centres, v = 0 at the image's BOTTOM row
    // (Shadertoy flips textures on upload). Mirrors MC_PCanSampleLevel.
    static float SampleLevel(float[] m, int l, float u, float v)
    {
        int n = TexSize >> l, o = LevelOffset(l);
        u -= Mathf.Floor(u);
        v -= Mathf.Floor(v);
        float x = u * n - 0.5f, y = v * n - 0.5f;
        float fx0 = Mathf.Floor(x), fy0 = Mathf.Floor(y);
        float fx = x - fx0, fy = y - fy0;
        int x0 = ((int)fx0 % n + n) % n, y0 = ((int)fy0 % n + n) % n;
        int x1 = (x0 + 1) % n, y1 = (y0 + 1) % n;
        int r0 = o + (n - 1 - y0) * n, r1 = o + (n - 1 - y1) * n;
        float a = m[r0 + x0] + (m[r0 + x1] - m[r0 + x0]) * fx;
        float b = m[r1 + x0] + (m[r1 + x1] - m[r1 + x0]) * fx;
        return a + (b - a) * fy;
    }

    // Trilinear between the two mip levels around lod. Mirrors MC_PCanTex.
    static float SampleTex(float[] m, float u, float v, float lod)
    {
        lod = Mathf.Clamp(lod, 0f, TexLevels - 1);
        float fl = Mathf.Floor(lod);
        int l0 = (int)fl;
        float t = lod - fl;
        float a = SampleLevel(m, l0, u, v);
        if (t <= 0f || l0 >= TexLevels - 1) return a;
        return a + (SampleLevel(m, l0 + 1, u, v) - a) * t;
    }

    // ---- the field ----

    static float SMax(float a, float b, float s)
    {
        float h = Mathf.Clamp01(0.5f + 0.5f * (a - b) / s);
        return b + (a - b) * h + h * (1f - h) * s;
    }

    static float SMin(float a, float b, float s)
    {
        float h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / s);
        return b + (a - b) * h - h * (1f - h) * s;
    }

    // Canyon k's phase along z (shader units).
    float Phase(float k)
        => canyonSpacing > 0f ? TerrainNoise.Hash(unchecked((uint)(int)k), 0x5EEDu, unchecked((uint)seed)) * (1000f / 4294967296f) : 0f;

    // Elliptical distance from the tunnel axis of canyon k (shader units).
    float TunnelDist(float x, float y, float z, float k)
    {
        float zz = z + Phase(k);
        float px = k * canyonSpacing + pathAmpA * Mathf.Sin(zz * pathFreqA);
        float py = pathAmpB * Mathf.Cos(zz * pathFreqB) + pathDrift * (Mathf.Sin(zz * pathDriftFreq) - 1f);
        float dx = (x - px) * tunnelSquash.x, dy = (y - py) * tunnelSquash.y;
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    // Shader-unit map() (positive = air) at u, sample spacing fwU (shader units).
    float MapU(float x, float y, float z, float fwU)
    {
        // pebbles: texel = 16 / 512 units along z, the finest axis it varies on
        float tx = 0.5f;
        var m = MipData;
        if (m != null)
        {
            float lod = fwU > 0f ? Mathf.Log(fwU * (TexSize / 16f), 2f) + pebbleLodBias : pebbleLodBias;
            tx = SampleTex(m, x * 0.0625f + x * 0.0125f, z * 0.0625f + y * 0.0125f, lod);
        }

        const float kTau = 6.2831853f;
        float f1 = TerrainNoise.DetailFade(fwU, kTau / 0.25f);
        float f2 = TerrainNoise.DetailFade(fwU, kTau / 0.375f);
        float qx = x * 0.25f, qy = y * 0.25f, qz = z * 0.25f;
        float h = 0.222f * f1 * (Mathf.Sin(qx) * Mathf.Cos(qy) + Mathf.Sin(qy) * Mathf.Cos(qz) + Mathf.Sin(qz) * Mathf.Cos(qx))
                + 0.111f * f2 * (Mathf.Sin(qx * 1.5f) * Mathf.Cos(qy * 1.5f) + Mathf.Sin(qy * 1.5f) * Mathf.Cos(qz * 1.5f) + Mathf.Sin(qz * 1.5f) * Mathf.Cos(qx * 1.5f));
        float d = y + h * hillAmp;

        float fw2 = TerrainNoise.DetailFade(fwU, kTau / 0.5f) * wallDetail;
        float h2 = fw2 * Mathf.Sin(x * 0.5f + h) * Mathf.Sin(y * 0.5f + h) * Mathf.Sin(z * 0.5f + h);

        float L;
        if (canyonSpacing > 0f)
        {
            float k = Mathf.Floor(x / canyonSpacing + 0.5f);
            float k2 = x - k * canyonSpacing >= 0f ? k + 1f : k - 1f;
            // the neighbour is skipped (exactly: SMin is min once |La - Lb| >= 2)
            // when even its nearest possible axis is 2 further than La
            float La = TunnelDist(x, y, z, k);
            float lbB = tunnelSquash.x * Mathf.Max(0f, canyonSpacing - Mathf.Abs(x - k * canyonSpacing) - Mathf.Abs(pathAmpA));
            L = lbB >= La + 2f ? La : SMin(La, TunnelDist(x, y, z, k2), 2f);
        }
        else L = TunnelDist(x, y, z, 0f);
        float tnl = tunnelRadius - L + h2 + (1f - tx) * pebbleTunnel;
        return SMax(d, tnl, tunnelBlend) - tx * pebbleAmp + tnl * tunnelReinforce;
    }

    float DensityAt(float wx, float wy, float wz, float fw)
    {
        float s = Mathf.Max(0.01f, scale), inv = 1f / s;
        return -MapU(wx * inv, wy * inv, wz * inv, fw * inv) * s;
    }

    public override float Sample(Vector3 p, float fw) => DensityAt(p.x, p.y, p.z, fw);

    public override void AddDensityColumn(float wx, float wz, float yStart, float yStep, int count,
                                          float weight, float[] dest, int destIndex, int destStride, float fw)
    {
        for (int i = 0; i < count; i++)
        {
            dest[destIndex] += weight * DensityAt(wx, yStart + i * yStep, wz, fw);
            destIndex += destStride;
        }
    }

    // From the prototype's column scans (spacing 90, x across a whole canyon
    // cell, 4 km of z: solid tops <= 25 units, air never below -12.75) plus ~2
    // units of margin; scaled with the path and spacing. Tight on purpose: a
    // volumetric field cannot skip chunks any other way, so every metre of
    // band is meshed across the whole view.
    public override bool TryGetHeightBounds(out float minH, out float maxH)
    {
        float s = Mathf.Max(0.01f, scale);
        if (canyonSpacing <= 0f) { minH = maxH = 0f; return false; }   // walls rise without bound
        float lo = -(Mathf.Abs(pathAmpB) + 2f * Mathf.Abs(pathDrift) + 4.5f);
        float hi = 0.29f * (0.5f * canyonSpacing + Mathf.Abs(pathAmpA)) + Mathf.Abs(hillAmp) * 0.5f + 6f;
        minH = lo * s;
        maxH = hi * s;
        return true;
    }

    public override GpuFieldType GpuType => MipData != null ? GpuFieldType.PebbleCanyon : GpuFieldType.None;

    public override LeafGpuParams ToGpuLeafParams()
    {
        var p = new LeafGpuParams();
        p.pebbleCanyon = new PebbleCanyonGpuParams
        {
            seed = unchecked((uint)seed),
            scale = Mathf.Max(0.01f, scale),
            canyonSpacing = canyonSpacing,
            pebbleLodBias = pebbleLodBias,
            pebbleAmp = pebbleAmp,
            pebbleTunnel = pebbleTunnel,
            hillAmp = hillAmp,
            wallDetail = wallDetail,
            tunnelRadius = tunnelRadius,
            squashX = tunnelSquash.x,
            squashY = tunnelSquash.y,
            tunnelBlend = tunnelBlend,
            tunnelReinforce = tunnelReinforce,
            pathAmpA = pathAmpA,
            pathFreqA = pathFreqA,
            pathAmpB = pathAmpB,
            pathFreqB = pathFreqB,
            pathDrift = pathDrift,
            pathDriftFreq = pathDriftFreq,
        };
        return p;
    }

    protected override void OnValidate()
    {
        _mips = null;
        base.OnValidate();
    }
}
