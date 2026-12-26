using System;
using UnityEngine;

// Rock in layers and blocks, after "006SDF: procedural rock generation in Houdini" (80.lv): a shape is cut into layers, each a little wider or narrower than the next, the layers into blocks,
// the cracks between are bent, the edges chipped. For any shape: Out says how many metres the rock stands out at a place (below 0: back); add it to a distance, or times the slope to a height.
// A function of the place alone: any thread, every level of detail; what is finer than `spacing` fades.
public static class RockLayers
{
    [Serializable] public struct Look
    {
        public uint seed;
        [Tooltip("Metres: the great blocks that give the rock its shape, how wide, and how far they stand out.")] public float big, push; [Tooltip("How many times taller than wide they are.")] public float tall;
        [Tooltip("Metres: a layer.")] public float thick; [Range(0f, 1f), Tooltip("How unlike they are.")] public float vary;
        [Tooltip("Metres that the widest stand out and the softest lie back.")] public float reach; [Range(0f, 1f), Tooltip("Share of soft layers, worn back.")] public float soft;
        [Tooltip("Metres: a block.")] public float block; [Tooltip("Metres: cracks between blocks, how wide and how deep.")] public float crack, deep;
        [Tooltip("Metres: how much layers and cracks bend.")] public float bend; [Tooltip("Metres the layers rise for each metre east and north.")] public Vector2 dip; [Tooltip("Metres: broken edges.")] public float chip;
        public static Look Sandstone => new Look { seed = 1, big = 5f, push = 2.2f, tall = 2.6f, thick = 1.7f, vary = 0.9f, reach = 1.3f, soft = 0.35f, block = 7f, crack = 0.5f, deep = 1.1f, bend = 1.4f, dip = new Vector2(0.03f, 0.015f), chip = 0.35f };
        public static Look Slate => new Look { seed = 3, big = 4f, push = 1.6f, tall = 1.8f, thick = 0.5f, vary = 0.9f, reach = 0.6f, soft = 0.3f, block = 4f, crack = 0.25f, deep = 0.5f, bend = 1.2f, dip = new Vector2(0.25f, 0.1f), chip = 0.2f };
    }
    static float U(int a, int b, uint c) => (TerrainNoise.Hash(unchecked((uint)a), unchecked((uint)b), c) >> 8) * (1f / 16777216f);
    static float S(float a, float b, float v) { v = Mathf.Clamp01((v - a) / (b - a)); return v * v * (3f - 2f * v); }
    // Layers come in packs of five units: one thick bed, or a few, or a band of thin ones. Which one a height (in units) lies in, and its edges
    const int kPack = 5, kMost = 8;
    static int Bed(float t, in Look l, out float low, out float high)
    {
        int g = Mathf.FloorToInt(t / kPack); float at = t - g * kPack, a = U(g, 7, l.seed); int n = a < 0.28f * l.vary ? 1 : 2 + (int)(a * a * l.vary * 5.9f); float from = 0f; for (int i = 0; ; i++) { float to = i == n - 1 ? kPack : (i + 1 + 0.75f * l.vary * (U(g * kMost + i, 8, l.seed) - 0.5f)) * kPack / n; if (at < to || i == n - 1) { low = g * kPack + from; high = g * kPack + to; return g * kMost + i; } from = to; }
    }

    // layer: which one the place lies in, for its colour. spacing: m between the points asked for
    public static float Out(Vector3 p, in Look l, float spacing, out int layer)
    {
        float bx = 0f, bz = 0f, by = 0f; if (l.bend > 0f) { float f = 0.11f; bx = l.bend * TerrainNoise.Fbm(p.y * f + 31f, p.z * f + p.x * 0.03f, 2, l.seed + 11u); bz = l.bend * TerrainNoise.Fbm(p.x * f + p.y * 0.05f, p.y * f - 17f, 2, l.seed + 12u); by = 0.6f * l.bend * TerrainNoise.Fbm(p.x * 0.07f, p.z * 0.07f, 2, l.seed + 13u); }
        float t = (p.y + by - p.x * l.dip.x - p.z * l.dip.y) / l.thick; int k = Bed(t, l, out float low, out float high); layer = k;
        float down = (t - low) * l.thick, up = (high - t) * l.thick, soften = Mathf.Max(0.12f, 0.8f * spacing), x = p.x + bx, z = p.z + bz; float own = One(k, x, p.y, z, l, spacing, out float gap), o = own;
        // over an edge one layer goes into the next within a hand's breadth, or as fast as the points can show
        if (down < up) { if (down < soften) o = Mathf.Lerp(0.5f * (own + One(Bed(low - 0.01f, l, out _, out _), x, p.y, z, l, spacing, out _)), own, down / soften); } else if (up < soften) o = Mathf.Lerp(0.5f * (own + One(Bed(high + 0.01f, l, out _, out _), x, p.y, z, l, spacing, out _)), own, up / soften);
        float edge = Mathf.Min(gap, Mathf.Min(down, up)), rough = spacing < 0.9f ? TerrainNoise.Fbm(p.x * 1.3f + p.y * 0.9f, p.z * 1.3f - p.y * 0.8f, 3, l.seed + 14u) : 0f, chip = l.chip * (1f + 1.6f * rough); if (chip > 0.05f && chip > 0.5f * spacing) o -= 0.8f * Mathf.Max(0f, chip * (1.3f + 1.4f * Cells(p / 0.8f, l.seed + 15u, 0.1f, 0f)) - edge);      // a flat cut over the edge, deep here and hardly there
        return o + 0.16f * l.chip * rough;
    }
    public static float Out(Vector3 p, in Look l, float spacing = 0f) => Out(p, l, spacing, out _);

    // A layer: how far it stands out, each block of it a little its own way, with cracks between. gap: about m to the nearest crack
    static float One(int k, float x, float y, float z, in Look l, float spacing, out float gap)
    {
        float a = U(k, 1, l.seed), b = U(k, 2, l.seed); bool soft = a < l.soft; float o = soft ? -l.reach * (0.45f + 0.55f * b) : l.reach * (0.75f * b - 0.05f), size = l.block * (0.7f + 0.7f * U(k, 3, l.seed)); float shape = 0f; if (l.push > 0f && spacing < l.big) { float sx = 0.16f * l.big * (U(k, 31, l.seed) - 0.5f), sz = 0.16f * l.big * (U(k, 32, l.seed) - 0.5f); shape = l.push * S(l.big, 0.35f * l.big, spacing) * Cells(new Vector3((x + sx) / l.big, y / (l.big * l.tall), (z + sz) / l.big), l.seed + 61u, 0.16f, 0.35f); }
        if (spacing > 3f * l.thick) { gap = 9f; return shape; }
        // blocks go through two or three layers more often than not
        int g = U(k, 4, l.seed) < 0.55f ? k - (k & 1) : k; float u = x / size + 9.7f * U(g, 5, l.seed), v = z / size + 9.7f * U(g, 6, l.seed); int i = Mathf.FloorToInt(u), j = Mathf.FloorToInt(v), bi = 0, bj = 0; int ai = 0, aj = 0; float f1 = 9f, f2 = 9f; for (int n = -1; n <= 1; n++) for (int m = -1; m <= 1; m++) { int ci = i + m, cj = j + n; uint h = TerrainNoise.Hash(unchecked((uint)ci), unchecked((uint)cj), l.seed * 31u + unchecked((uint)g)); float dx = ci + 0.12f + 0.76f * (h & 1023u) / 1023f - u, dz = cj + 0.12f + 0.76f * (h >> 10 & 1023u) / 1023f - v, d = dx * dx + dz * dz; if (d < f1) { f2 = f1; ai = bi; aj = bj; f1 = d; bi = ci; bj = cj; } else if (d < f2) { f2 = d; ai = ci; aj = cj; } }
        // half of the joints never opened, and the open ones are not alike
        float open = Mathf.Clamp01(2.2f * U(ai + bi, aj + bj, l.seed + 77u) - 0.95f); gap = 0.55f * size * (Mathf.Sqrt(f2) - Mathf.Sqrt(f1)); float near = gap; gap += 3f * (1f - Mathf.Clamp01(4f * open)); float wide = Mathf.Max(l.crack, 0.9f * spacing), fade = S(1.2f * l.block, 0.4f * l.block, spacing); return shape + o + fade * (0.28f * l.reach * (U(bi, bj, l.seed + unchecked((uint)g) * 7u) - 0.5f) * 2f * S(0f, 1.6f * wide, near) - l.deep * open * (soft ? 0.4f : 1f) * S(wide, 0f, near)); 
    }

    // What is finer than the ground's points can show, for shading and close by; metres, added to Out. layer: the one Out told
    public static float Fine(Vector3 p, in Look l, int layer, float spacing = 0f)
    {
        float leaves = S(0.12f, 0.03f, spacing), hair = S(0.05f, 0.01f, spacing);      // a pixel far off holds many of them: they fade into the mean
        float a = U(layer, 1, l.seed), kind = U(layer, 21, l.seed); bool soft = a < l.soft; float w = TerrainNoise.Fbm(p.x * 0.45f, p.z * 0.45f, 3, l.seed + 41u), w2 = TerrainNoise.Fbm(p.x * 0.9f + p.y * 0.4f, p.z * 0.9f - p.y * 0.3f, 3, l.seed + 42u);
        // thin leaves in the bed, some keen, some hardly there; in some beds they lie slanting, as the dune that it was
        float slant = kind > 0.55f ? 0.45f * (U(layer, 22, l.seed) - 0.5f) : 0f, y = p.y - p.x * (l.dip.x + slant) - p.z * (l.dip.y + 0.6f * slant) + (slant != 0f ? 0.55f : 0.16f) * w, seam = slant != 0f ? 0.12f : 1f, o = Leaves(y / 0.42f, layer, 23u, l, seam * (0.5f + 1.6f * w2)) * 0.075f * leaves + Leaves(y / 0.12f, layer, 24u, l, seam * (0.4f - 1.6f * w2)) * 0.022f * hair; o *= (soft ? 1.5f : 0.8f) * (0.15f + 1.2f * S(-0.25f, 0.3f, w2));
        // small cracks across it, few of them open
        float size = soft ? 0.7f : 1.5f, rows = (p.y + 0.35f * w + 0.12f * w2) / (0.8f * size); int row = Mathf.FloorToInt(rows); float brim = 0.8f * size * Mathf.Min(rows - row, row + 1 - rows), u = (p.x + 0.18f * w2 + 0.1f * p.y) / size, v = (p.z - 0.18f * w2) / size; int i = Mathf.FloorToInt(u), j = Mathf.FloorToInt(v), ax = 0, az = 0, bx = 0, bz = 0; float f1 = 9f, f2 = 9f; for (int n = -1; n <= 1; n++) for (int m = -1; m <= 1; m++) { uint h = TerrainNoise.Hash(unchecked((uint)(i + m)), unchecked((uint)(j + n)), unchecked((uint)row) * 17u + l.seed); float dx = i + m + (h & 1023u) / 1023f - u, dz = j + n + (h >> 10 & 1023u) / 1023f - v, d = dx * dx + dz * dz; if (d < f1) { f2 = f1; ax = bx; az = bz; f1 = d; bx = i + m; bz = j + n; } else if (d < f2) { f2 = d; ax = i + m; az = j + n; } }
        float gap = 0.5f * size * (Mathf.Sqrt(f2) - Mathf.Sqrt(f1)), open = Mathf.Clamp01(3f * U(ax + bx, az + bz, unchecked((uint)row) + 91u) - 1.7f); o += 0.05f * (U(bx, bz, unchecked((uint)row) + 92u) - 0.5f) * S(0f, 0.05f, gap) * S(0f, 0.09f, brim) - 0.10f * open * hair * S(0.035f, 0f, gap) * S(0f, 0.09f, brim);
        // holes the wind and salt have eaten, in patches of some beds
        float eaten = kind < 0.45f ? S(0.05f, 0.35f, w) : 0f; if (eaten > 0f) o -= eaten * Holes(p / 0.42f, l.seed + 51u) * 0.17f;
        // broken faces; soft beds are worn smoother
        return o + (soft ? 0.8f : 1f) * Rough(p, l.seed + 43u, spacing);
    }

    // The shape itself, from great to small: blocks `size` metres wide and `tall` times as high that stand out by about `push`, on them blocks a good third as wide, and so on
    public static float Blocks(Vector3 p, float size, float push, float tall, int levels, uint seed, float spacing = 0f)
    {
        // where the rock is sound the great faces stay whole; the finer breaks come in patches
        float broken = S(-0.12f, 0.28f, TerrainNoise.Fbm3(p.x / (1.3f * size), p.y / (1.8f * size), p.z / (1.3f * size), 2, seed + 9u)), o = 0f; for (int n = 0; n < levels; n++, size *= 0.37f, push *= 0.42f, tall = Mathf.Lerp(tall, 1f, 0.35f)) { float fade = S(size, 0.35f * size, spacing) * (n < 2 ? 1f : Mathf.Lerp(0.12f, 1f, broken)); if (fade <= 0f) break; float c = Mathf.Cos(1.1f * n), v = Mathf.Sin(1.1f * n), warp = 0.12f * size * TerrainNoise.Fbm(p.x / size + p.y / (size * tall), p.z / size, 2, seed + 7u); o += fade * push * Cells(new Vector3((c * p.x + v * p.z + warp) / size, p.y / (size * tall), (c * p.z - v * p.x - warp) / size), seed + (uint)n * 101u, 0.12f, n == 0 ? 0.3f : 0.14f); }
        return o;
    }
    // The place on the bare shape right behind (or before) p, from how far off it is and how that grows along x, y, z. Ask Blocks, Out there and not at p: what stands out is then joined to what is behind it
    public static Vector3 Foot(Vector3 p, float off, Vector3 slope) => p - slope * (off / Mathf.Max(0.25f, slope.sqrMagnitude));

    // Broken rock, for any kind: flat faces that meet in edges, at three sizes, and grain. About 0.3 m deep; p in metres
    public static float Rough(Vector3 p, uint seed, float spacing = 0f)
    {
        float worn = Mathf.Clamp(0.85f + 1.1f * TerrainNoise.Fbm(p.x * 0.33f + p.y * 0.21f, p.z * 0.33f - p.y * 0.27f, 2, seed + 5u), 0.5f, 1.25f); float o = 0.26f * Faces(p / 0.95f, seed) * (0.5f + 0.5f * worn); float mid = S(0.12f, 0.03f, spacing), small = S(0.035f, 0.008f, spacing);
        if (mid > 0f) o += 0.11f * mid * worn * Faces(new Vector3(0.8f * p.x + 0.6f * p.y, 0.8f * p.y - 0.6f * p.x, p.z) / 0.31f, seed + 1u); if (small > 0f) o += small * (0.036f * worn * Faces(new Vector3(p.x, 0.8f * p.y + 0.6f * p.z, 0.8f * p.z - 0.6f * p.y) / 0.085f, seed + 2u) + 0.022f * TerrainNoise.Fbm3(p.x * 14f, p.y * 14f, p.z * 14f, 2, seed + 3u)); return o;
    }
    static float Faces(Vector3 q, uint seed) => Cells(q, seed, 0.14f, 0.12f);
    // Worley cells (F2 - F1), each a flat face of its own height and slant, with a step of `soft` to the next and a groove between. About -0.6..0.6
    static float Cells(Vector3 q, uint seed, float soft, float groove)
    {
        int i = Mathf.FloorToInt(q.x), j = Mathf.FloorToInt(q.y), k = Mathf.FloorToInt(q.z), n = 0; float f1 = 9f, f2 = 9f; Span<float> far = stackalloc float[27], val = stackalloc float[27]; for (int c = -1; c <= 1; c++) for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++)
        {
            uint h = TerrainNoise.Hash(unchecked((uint)(i + a)), unchecked((uint)(j + b) * 7919u + (uint)(k + c)), seed); float dx = q.x - i - a - 0.1f - 0.8f * (h & 255u) / 255f, dy = q.y - j - b - 0.1f - 0.8f * (h >> 8 & 255u) / 255f, dz = q.z - k - c - 0.1f - 0.8f * (h >> 16 & 255u) / 255f, d = dx * dx + dy * dy + dz * dz; if (d < f1) { f2 = f1; f1 = d; } else if (d < f2) f2 = d; if (d > 2.5f) continue;
            uint g = h * 2654435769u; far[n] = d; val[n++] = 0.7f * ((h >> 24) / 255f - 0.5f) + 0.9f * (dx * ((g & 255u) / 255f - 0.5f) + dy * ((g >> 8 & 255u) / 255f - 0.5f) + dz * ((g >> 16 & 255u) / 255f - 0.5f));
        }
        // the nearest counts, and those as near as it, so that nothing jumps where three meet
        f1 = Mathf.Sqrt(f1); float sum = 0f, all = 0f, reach = f1 + 2f * soft; for (int a = 0; a < n; a++) if (far[a] < reach * reach) { float w = 1f - (Mathf.Sqrt(far[a]) - f1) / (2f * soft); w *= w; sum += w * val[a]; all += w; }
        float t = Mathf.Clamp01(0.5f * (Mathf.Sqrt(f2) - f1) / soft); return (all > 0f ? sum / all : 0f) - groove * (1f - t) * (1f - t);
    }
    static float Leaves(float t, int layer, uint c, in Look l, float keen) { int k = Mathf.FloorToInt(t); float f = t - k, e = 0.18f; float a = U(k, layer, c + l.seed) - 0.5f, b = U(f < 0.5f ? k - 1 : k + 1, layer, c + l.seed) - 0.5f, d = Mathf.Min(f, 1f - f); return 2f * Mathf.Lerp(0.5f * (a + b), a, S(0f, e, d)) - 0.5f * S(0.10f, 0f, d) * Mathf.Clamp01(keen) * (U(k + (f < 0.5f ? 0 : 1), layer, c + 5u) < 0.3f ? 1f : 0f)      // seams that open here and close there
        ; }
    static float Holes(Vector3 q, uint seed) { int i = Mathf.FloorToInt(q.x), j = Mathf.FloorToInt(q.y), k = Mathf.FloorToInt(q.z); float deep = 0f; for (int c = -1; c <= 1; c++) for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { uint h = TerrainNoise.Hash(unchecked((uint)(i + a)), unchecked((uint)(j + b) * 7919u + (uint)(k + c)), seed); if ((h >> 30) == 0u) continue; float r = 0.28f + 0.4f * (h & 255u) / 255f, dx = i + a + (h >> 8 & 127u) / 127f - q.x, dy = (j + b + (h >> 15 & 127u) / 127f - q.y) * 1.3f, dz = k + c + (h >> 22 & 127u) / 127f - q.z, d = (dx * dx + dy * dy + dz * dz) / (r * r); if (d < 1f) deep = Mathf.Max(deep, (1f - d) * Mathf.Min(1f, 2f * r)); } return deep; }
}
