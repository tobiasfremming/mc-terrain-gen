using System;
using UnityEngine;

// The root plate of a tree the wind turned out of the ground, and the bare patch it leaves. Both in the tree's own space, points as in a torn end: the plate rides on the trunk (ride 1), the patch on the ground (ride 0).
public static partial class WoodMeshes
{
    static readonly Color Soil = new Color(0.085f, 0.056f, 0.034f), Turf = new Color(0.12f, 0.15f, 0.055f), Clay = new Color(0.20f, 0.13f, 0.075f);

    // ground: height above the foot at x, z of the tree's space.
    public static void Plate(WoodSkin plate, WoodSkin patch, uint seed, float radius, float stem, in WoodKind kind, Func<float, float, float> ground)
    {
        plate.Clear(); patch.Clear(); uint n = 0; float R01() => WoodMath.Hash01(seed + 97u, 5000u + n++); const int N = 64, Top = 7, Low = 18; float deep = 0.42f * radius; Color root = Dark(Color.Lerp(kind.bark, new Color(0.42f, 0.27f, 0.17f), 0.6f), 0.68f), torn = Dark(kind.wood, 0.85f);
        float p1 = R01() * 6.28f, p2 = R01() * 6.28f, p3 = R01() * 6.28f;
        float Rim(float w) => radius * (0.92f + 0.09f * Mathf.Sin(2f * w + p1) + 0.07f * Mathf.Sin(5f * w + p2) + 0.045f * Mathf.Sin(11f * w + p3));
        float Lump(float x, float z) => 0.5f + 0.25f * Mathf.Sin(7.1f * x / radius + p1 + 2f * Mathf.Sin(3.3f * z / radius)) + 0.25f * Mathf.Sin(8.7f * z / radius + p2 + 2f * Mathf.Sin(4.1f * x / radius));
        // clods: bumps of two sizes
        float Bump(float x, float z, float size, uint k) { x = x / size + 500f; z = z / size + 500f; int a = (int)x, b = (int)z; float u = x - a, v = z - b; u *= u * (3f - 2f * u); v *= v * (3f - 2f * v); float H(int i, int j) => WoodMath.Hash01(seed + k, (uint)(i * 1031 + j)); return Mathf.Lerp(Mathf.Lerp(H(a, b), H(a + 1, b), u), Mathf.Lerp(H(a, b + 1), H(a + 1, b + 1), u), v); }
        float Under(float x, float z, float u) => ground(x, z) * u - 0.04f - deep * Mathf.Sqrt(Mathf.Max(0f, 1f - u * u)) * (0.65f + 0.45f * Lump(x, z)) - radius * (0.12f * Bump(x, z, 0.22f * radius, 1u) + 0.07f * Bump(x, z, 0.09f * radius, 2u)) * Mathf.Clamp01(4f - 4f * u);
        // turf above, a lumpy bowl of earth below; corners shared round, so that the light runs over it
        int first = plate.points, ring = N + 1;
        for (int j = 0; j <= Top + Low; j++) for (int i = 0; i <= N; i++)
        {
            float w = i % N * 2f * Mathf.PI / N, u = j <= Top ? j / (float)Top : (float)Math.Pow(1f - (j - Top) / (float)Low, 0.75), r = Rim(w) * u, x = Mathf.Cos(w) * r, z = Mathf.Sin(w) * r, l = Lump(x, z), y;
            if (j <= Top) y = ground(x, z) - 0.03f + 0.05f * radius * (1f - u) * (1f - u); else y = Under(x, z, u);
            Color c = j < Top ? Color.Lerp(Turf, Soil, 0.55f * l * u) : Color.Lerp(Soil, Clay, l * Bump(x, z, 0.3f * radius, 3u)) * (0.55f + 0.9f * Bump(x, z, 0.06f * radius, 4u)); plate.Point(new Vector3(x, y, z), Vector3.up, 1f, 0f, c);
        }
        for (int j = 0; j < Top + Low; j++) for (int i = 0; i < N; i++) { int a = first + j * ring + i; plate.Quad(a, a + 1, a + ring + 1, a + ring); }
        Smooth(plate, first, plate.points, ring, new Vector3(0f, -0.4f * deep, 0f));
        // stout roots run out from the stem and end torn at the rim; more stand out of the earth, and a beard of thin ones
        int stout = 6 + (int)(R01() * 3f); for (int k = 0; k < stout; k++) { float w = (k + 0.6f * R01()) * 6.28f / stout; var o = new Vector3(Mathf.Cos(w), 0f, Mathf.Sin(w)); Root(o * (0.7f * stem) + Vector3.up * (0.12f * stem), (o - Vector3.up * 0.12f).normalized, Rim(w) * (0.95f + 0.45f * R01()) - 0.7f * stem, stem * (0.26f + 0.12f * R01()), 0.35f, 8, 0.10f, true); }
        for (int k = 0; k < 7; k++)
        {   // the great ones, half bare along the underside
            float w = (k + 0.7f * R01()) * 6.28f / 7f, q = stem * (0.16f + 0.14f * R01()); Vector3 last = Vector3.zero; int parts = 5; for (int j = 0; j <= parts; j++) { float u = Mathf.Lerp(0.12f, 1.08f, j / (float)parts), a = w + 0.35f * Mathf.Sin(3f * u + k), x = Mathf.Cos(a) * Rim(a) * u, z = Mathf.Sin(a) * Rim(a) * u; var now = new Vector3(x, Under(x, z, Mathf.Min(u, 1f)) - 0.1f * q, z); if (j > 0) { Vector3 d = now - last; Root(last - d * 0.06f, d.normalized, d.magnitude * 1.12f, q * (1f - 0.6f * (j - 1) / parts), 1f - 0.6f / parts, 2, 0f, j == parts); } last = now; }
        }
        for (int k = 0; k < 26; k++) { Out(0.55f + 0.45f * Mathf.Sqrt(R01()), out var at, out var way); float r = Mathf.Lerp(0.02f, 0.10f, R01() * R01()) * Mathf.Min(1f, stem / 0.4f); Root(at - way * 0.1f, way, radius * Mathf.Lerp(0.18f, 0.62f, R01()), r, 0.45f, 6, 0.28f, true); }
        for (int k = 0; k < 130; k++) { Out(Mathf.Sqrt(R01()), out var at, out var way); Root(at - way * 0.04f, way, radius * Mathf.Lerp(0.08f, 0.28f, R01()), Mathf.Lerp(0.003f, 0.010f, R01()), 0.3f, 4, 0.5f, false); }

        void Out(float u, out Vector3 at, out Vector3 way) { float w = R01() * 6.28f, r = Rim(w) * u, x = Mathf.Cos(w) * r, z = Mathf.Sin(w) * r; at = new Vector3(x, Under(x, z, u), z); way = new Vector3(x / radius + 0.7f * (R01() - 0.5f), -0.25f - 0.9f * (1f - u) - 0.4f * R01(), z / radius + 0.7f * (R01() - 0.5f)).normalized; }
        void Root(Vector3 at, Vector3 way, float length, float r, float thin, int pieces, float crook, bool ends)
        {
            const int M = 5; int f = plate.points; Vector3 side = WoodMath.Side(way);
            for (int j = 0; j <= pieces; j++)
            {
                float u = j / (float)pieces, q = r * Mathf.Lerp(1f, thin, u) * (0.88f + 0.24f * R01()); side = (side - way * Vector3.Dot(side, way)).normalized; Vector3 other = Vector3.Cross(way, side); Color c = Color.Lerp(root, Soil, 0.45f * R01());
                for (int i = 0; i <= M; i++) { float w = i * 2f * Mathf.PI / M; Vector3 o = side * Mathf.Cos(w) + other * Mathf.Sin(w); plate.Point(at + o * q, o, 1f, 0f, c); } if (j == pieces) break;
                at += way * (length / pieces); way = (way + new Vector3(R01() - 0.5f, R01() - 0.5f, R01() - 0.5f) * (2f * crook)).normalized;
            }
            for (int j = 0; j < pieces; j++) for (int i = 0; i < M; i++) { int a = f + j * (M + 1) + i; plate.Quad(a, a + M + 1, a + M + 2, a + 1); }
            if (!ends) return; float e = r * thin; for (int i = 0; i < M; i++) { float w = i * 2f * Mathf.PI / M, v = (i + 1) * 2f * Mathf.PI / M; Vector3 a = side * Mathf.Cos(w) + Vector3.Cross(way, side) * Mathf.Sin(w), b = side * Mathf.Cos(v) + Vector3.Cross(way, side) * Mathf.Sin(v), tip = at + way * (e * (1f + 3f * R01())) + a * (0.6f * e); int g = plate.Point(at + a * e, a, 1f, 0f, torn); plate.Point(at + b * e, b, 1f, 0f, torn); plate.Point(tip, a, 1f, 0f, torn); plate.Point(at, way, 1f, 0f, torn); plate.Tri(g, g + 1, g + 2); plate.Tri(g, g + 1, g + 3); }   // splinters
        }

        // the patch: dark loose earth in the shade of the plate, crumbs heaped along its rim, stubs of the roots that stayed
        const int Rings = 9; int start = patch.points;
        for (int j = 0; j <= Rings; j++) for (int i = 0; i <= N; i++)
        {
            float w = i % N * 2f * Mathf.PI / N, u = j / (float)Rings, r = Rim(w) * u * 1.10f, x = Mathf.Cos(w) * r, z = Mathf.Sin(w) * r, h = Bump(x, z, 0.10f * radius, 5u), y = ground(x, z) + (j == Rings ? -0.04f : j == Rings - 1 ? 0.03f + 0.10f * h : 0.02f + 0.035f * h);
            patch.Point(new Vector3(x, y, z), Vector3.up, 0f, 0f, Color.Lerp(Soil, Clay, 0.4f * h) * (j >= Rings - 1 ? 0.95f : 0.45f + 0.3f * u + 0.4f * Bump(x, z, 0.05f * radius, 6u)));
        }
        for (int j = 0; j < Rings; j++) for (int i = 0; i < N; i++) { int a = start + j * ring + i; patch.Quad(a, a + 1, a + ring + 1, a + ring); }
        Smooth(patch, start, patch.points, ring, Vector3.down * 100f);
        for (int k = 0; k < 14; k++)
        {
            float w = R01() * 6.28f, r = Rim(w) * (0.6f + 0.42f * R01()), x = Mathf.Cos(w) * r, z = Mathf.Sin(w) * r, q = 0.008f + 0.025f * R01() * R01(), l = 0.10f + 0.22f * R01(); Vector3 a = new Vector3(x, ground(x, z) - 0.02f, z), d = (new Vector3(R01() - 0.5f, 0.6f + 0.4f * R01(), R01() - 0.5f)).normalized, s = WoodMath.Side(d), o = Vector3.Cross(d, s); int f = patch.points;
            for (int j = 0; j < 2; j++) for (int i = 0; i <= 4; i++) { float v = i * 0.5f * Mathf.PI; Vector3 e = s * Mathf.Cos(v) + o * Mathf.Sin(v); patch.Point(a + d * (j * l * (0.8f + 0.4f * R01())) + e * (q * (1f - 0.3f * j)), e, 0f, 0f, j == 0 ? root : torn); } for (int i = 0; i < 4; i++) patch.Quad(f + i, f + i + 5, f + i + 6, f + i + 1);
        }
    }

    // Normals from the faces, away from inside; the first and last corner of a ring are one.
    static void Smooth(WoodSkin s, int from, int to, int ring, Vector3 inside)
    {
        for (int i = from; i < to; i++) s.normal[i] = Vector3.zero;
        for (int t = 0; t < s.corners; t += 3) { int a = s.tri[t], b = s.tri[t + 1], c = s.tri[t + 2]; if (a < from || a >= to) continue; Vector3 n = Vector3.Cross(s.arm[b] - s.arm[a], s.arm[c] - s.arm[a]); if (Vector3.Dot(n, (s.arm[a] + s.arm[b] + s.arm[c]) / 3f - inside) < 0f) n = -n; s.normal[a] += n; s.normal[b] += n; s.normal[c] += n; }
        for (int i = from; i + ring <= to; i += ring) { Vector3 n = s.normal[i] + s.normal[i + ring - 1]; s.normal[i] = s.normal[i + ring - 1] = n; }
        for (int i = from; i < to; i++) s.normal[i] = s.normal[i].sqrMagnitude > 1e-20f ? s.normal[i].normalized : Vector3.up;
    }
}
