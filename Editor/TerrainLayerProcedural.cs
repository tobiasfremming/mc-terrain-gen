using UnityEngine;

// Procedural terrain layer textures (terrain material stack plan, Task 2):
// the fallback for every layer that has no imported source, and the source of
// the Granite/Limestone/Turf/Snow/Soil rows until CC0 sets are approved.
// Pure and deterministic: integer-hash lattice noise, no UnityEngine.Random.
// Every noise is PERIODIC over the tile (the lattice wraps at an integer
// period), so each texture tiles without a seam.
//
// Output: albedoHeight RGBA32, rgb = albedo (sRGB), a = height 0..1;
// normal RGBA32, rgb = tangent-space normal (OpenGL, +Y up, (0.5, 0.5, 1) =
// flat), from the height by wrapped central differences.
public static class TerrainLayerProcedural
{
    // ---- periodic noise over the unit tile ----

    static int Wrap(int i, int p) => ((i % p) + p) % p;

    static float H01(int x, int y, uint seed) => (TerrainNoise.Hash((uint)x, (uint)y, seed) & 0xFFFFFFu) / 16777216f;

    // value noise with `p` cells across the tile, in [0, 1]
    static float VNoise(float u, float v, int p, uint seed)
    {
        float x = u * p, y = v * p;
        int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        int x0 = Wrap(ix, p), x1 = Wrap(ix + 1, p), y0 = Wrap(iy, p), y1 = Wrap(iy + 1, p);
        float a = H01(x0, y0, seed), b = H01(x1, y0, seed), c = H01(x0, y1, seed), d = H01(x1, y1, seed);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
    }

    // fbm in [0, 1]: period p0 doubling per octave, amplitude halving
    static float Fbm(float u, float v, int p0, int octaves, uint seed)
    {
        float s = 0f, amp = 0.5f, norm = 0f;
        int p = p0;
        for (int o = 0; o < octaves; o++)
        {
            s += amp * VNoise(u, v, p, seed + (uint)(o * 131));
            norm += amp;
            amp *= 0.5f;
            p *= 2;
        }
        return s / norm;
    }

    // periodic Worley: distances (in cell units) to the nearest and second
    // nearest jittered point, and the nearest cell's hash
    static void Cell(float u, float v, int p, uint seed, out float f1, out float f2, out uint id)
    {
        float x = u * p, y = v * p;
        int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
        f1 = f2 = float.MaxValue;
        id = 0;
        for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int cx = ix + ox, cy = iy + oy;
                int wx = Wrap(cx, p), wy = Wrap(cy, p);
                uint h = TerrainNoise.Hash((uint)wx, (uint)wy, seed);
                float px = cx + (h & 0xFFFFu) / 65536f, py = cy + ((h >> 16) & 0xFFFFu) / 65536f;
                float d = Mathf.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                if (d < f1) { f2 = f1; f1 = d; id = h; }
                else if (d < f2) f2 = d;
            }
    }

    static Color Mix(Color a, Color b, float t) => Color.LerpUnclamped(a, b, Mathf.Clamp01(t));

    // ---- recipes: albedo (sRGB) and height 0..1 at tile coordinate (u, v) ----

    static void Recipe(TerrainLayerId id, float u, float v, uint s, out Color c, out float h)
    {
        switch (id)
        {
            case TerrainLayerId.Granite:
            {
                // speckled grey: three grain tones by cell, broad fbm variation
                Cell(u, v, 48, s, out float f1, out float f2, out uint cid);
                Color[] tones = { new Color(0.40f, 0.39f, 0.38f), new Color(0.60f, 0.59f, 0.57f), new Color(0.76f, 0.71f, 0.68f) };
                Color grain = tones[cid % 3u];
                float broad = Fbm(u, v, 4, 5, s + 7u);
                float edge = TerrainNoise.Smoothstep(0f, 0.08f, f2 - f1);       // dark grain boundaries
                c = grain * (0.82f + 0.3f * broad) * (0.85f + 0.15f * edge);
                h = 0.6f * broad + 0.25f * edge + 0.15f * H01((int)(cid & 0xFFFF), 3, s);
                break;
            }
            case TerrainLayerId.Limestone:
            {
                // pale warm grey, faint warped horizontal laminae, pits
                float broad = Fbm(u, v, 4, 5, s + 11u);
                float lam = Mathf.Sin(2f * Mathf.PI * (v * 12f + 0.6f * Fbm(u, v, 3, 3, s + 13u)));
                Cell(u, v, 40, s + 17u, out float f1, out _, out _);
                float pit = 1f - TerrainNoise.Smoothstep(0.05f, 0.18f, f1);
                c = new Color(0.80f, 0.77f, 0.71f) * (0.9f + 0.15f * broad + 0.04f * lam) * (1f - 0.18f * pit);
                h = Mathf.Clamp01(0.55f * broad + 0.12f * lam + 0.25f - 0.3f * pit);
                break;
            }
            case TerrainLayerId.Sandstone:
            {
                // fallback when the project rock texture is missing: warm banded
                float broad = Fbm(u, v, 4, 5, s + 19u);
                float band = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (v * 6f + 0.8f * Fbm(u, v, 2, 3, s + 23u)));
                c = Mix(new Color(0.70f, 0.46f, 0.30f), new Color(0.84f, 0.62f, 0.42f), band * 0.7f + 0.3f * broad);
                h = 0.65f * broad + 0.35f * band;
                break;
            }
            case TerrainLayerId.Scree:
            {
                // fallback: pebbles -- domed cells in three greys, dark crevices
                Cell(u, v, 10, s + 29u, out float f1, out float f2, out uint cid);
                Color[] tones = { new Color(0.48f, 0.46f, 0.43f), new Color(0.58f, 0.55f, 0.51f), new Color(0.40f, 0.38f, 0.36f) };
                float crev = TerrainNoise.Smoothstep(0f, 0.12f, f2 - f1);
                c = tones[cid % 3u] * (0.6f + 0.4f * crev) * (0.9f + 0.2f * Fbm(u, v, 8, 3, s + 31u));
                h = Mathf.Clamp01(1f - 1.4f * f1) * (0.4f + 0.6f * crev);
                break;
            }
            case TerrainLayerId.Turf:
            {
                // green-brown mottling; blades only in the height
                float mott = Fbm(u, v, 4, 4, s + 37u);
                float fine = Fbm(u, v, 16, 2, s + 41u);
                c = Mix(new Color(0.29f, 0.38f, 0.15f), new Color(0.38f, 0.32f, 0.18f), TerrainNoise.Smoothstep(0.35f, 0.7f, mott)) * (0.9f + 0.2f * fine);
                h = 0.45f * VNoise(u, v, 64, s + 43u) + 0.25f * VNoise(u, v, 128, s + 47u) + 0.3f * mott;
                break;
            }
            case TerrainLayerId.Snow:
            {
                // near-white, faint cool in the hollows, soft drifts
                float drift = Fbm(u, v, 3, 4, s + 53u);
                c = Mix(new Color(0.86f, 0.89f, 0.95f), new Color(0.95f, 0.96f, 0.98f), drift);
                h = drift;
                break;
            }
            default: // Soil
            {
                // brown with small clods, darker crevices
                Cell(u, v, 24, s + 59u, out float f1, out float f2, out uint cid);
                float crev = TerrainNoise.Smoothstep(0f, 0.1f, f2 - f1);
                float broad = Fbm(u, v, 4, 4, s + 61u);
                c = new Color(0.38f, 0.27f, 0.18f) * (0.75f + 0.25f * crev) * (0.88f + 0.24f * broad) * (0.95f + 0.1f * ((cid >> 8) & 0xFF) / 255f);
                h = Mathf.Clamp01(0.6f * Mathf.Clamp01(1f - 1.6f * f1) * crev + 0.4f * broad);
                break;
            }
        }
        c.a = 1f;
    }

    // Bump of the normal derived from the height, per layer, in tile units
    // (resolution-independent).
    static float Bump(TerrainLayerId id)
    {
        switch (id)
        {
            case TerrainLayerId.Scree: return 6f;
            case TerrainLayerId.Soil: return 4f;
            case TerrainLayerId.Turf: return 2f;
            case TerrainLayerId.Snow: return 1.5f;
            default: return 3f;
        }
    }

    public static void Generate(TerrainLayerId id, int res, int seed, Color32[] albedoHeight, Color32[] normal)
    {
        uint s = unchecked((uint)seed);
        var h = new float[res * res];
        // rows are independent and the recipes pure: parallel, same bytes
        System.Threading.Tasks.Parallel.For(0, res, y =>
        {
            for (int x = 0; x < res; x++)
            {
                float u = (x + 0.5f) / res, v = (y + 0.5f) / res;
                Recipe(id, u, v, s, out Color c, out float hh);
                hh = Mathf.Clamp01(hh);
                h[y * res + x] = hh;
                albedoHeight[y * res + x] = new Color32(To8(c.r), To8(c.g), To8(c.b), To8(hh));
            }
        });
        NormalsFromHeight(h, res, Bump(id), normal);
    }

    // Tangent-space normals from a height map by wrapped central differences;
    // `bump` is the height-to-slope factor in tile units.
    public static void NormalsFromHeight(float[] h, int res, float bump, Color32[] normal)
    {
        float k = bump * res / 64f;
        for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
            {
                float dx = (h[y * res + Wrap(x + 1, res)] - h[y * res + Wrap(x - 1, res)]) * 0.5f * k;
                float dy = (h[Wrap(y + 1, res) * res + x] - h[Wrap(y - 1, res) * res + x]) * 0.5f * k;
                var n = new Vector3(-dx, -dy, 1f).normalized;
                normal[y * res + x] = new Color32(To8(n.x * 0.5f + 0.5f), To8(n.y * 0.5f + 0.5f), To8(n.z * 0.5f + 0.5f), 255);
            }
    }

    static byte To8(float f) => (byte)Mathf.Clamp(Mathf.RoundToInt(f * 255f), 0, 255);
}
