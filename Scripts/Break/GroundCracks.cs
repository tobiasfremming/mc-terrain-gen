using UnityEngine;

// Cracks a blast leaves in rock, drawn once on a worker into a small map: how far a place is inside a crack, and how dark that crack is. No two alike: two or three strong ones that
// split, thin ones that begin anywhere, and pieces of rings where the edge of the scar has come loose.
public static class GroundCracks
{
    public const int N = 512; public const float Around = 3.4f, Range = 0.08f;       // the map goes this many radii out; the first number runs from -Range to Range radii

    // Two bytes a texel: 0.5 + inside / (2 Range), darkness. Lengths in radii of the hole
    public static byte[] Map(int seed)
    {
        uint r = (uint)seed * 747796405u | 1u; float Rnd() { r ^= r << 13; r ^= r >> 17; r ^= r << 5; return (r & 0xFFFFFF) / 16777216f; } float In(float a, float b) => a + (b - a) * Rnd(); for (int i = 0; i < 4; i++) Rnd();
        var best = new float[N * N]; var dark = new float[N * N]; for (int i = 0; i < best.Length; i++) best[i] = -Range;
        void Line(Vector2 a, Vector2 b, float wa, float wb, float da, float db)
        {
            float k = N / (2f * Around), reach = Mathf.Max(wa, wb) + Range; int x0 = Mathf.Max(1, (int)((Mathf.Min(a.x, b.x) - reach + Around) * k)), x1 = Mathf.Min(N - 2, (int)((Mathf.Max(a.x, b.x) + reach + Around) * k)), y0 = Mathf.Max(1, (int)((Mathf.Min(a.y, b.y) - reach + Around) * k)), y1 = Mathf.Min(N - 2, (int)((Mathf.Max(a.y, b.y) + reach + Around) * k));
            Vector2 d = b - a; float l2 = Mathf.Max(d.x * d.x + d.y * d.y, 1e-8f);
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                float px = (x + 0.5f) / k - Around - a.x, py = (y + 0.5f) / k - Around - a.y, t = Mathf.Clamp01((px * d.x + py * d.y) / l2), ex = px - d.x * t, ey = py - d.y * t, v = wa + (wb - wa) * t - Mathf.Sqrt(ex * ex + ey * ey); int i = y * N + x;
                if (v > best[i]) { best[i] = v; dark[i] = da + (db - da) * t; }
            }
        }
        // a walk that keeps its way on the whole but breaks at every step; turn: radians a radius, for rings
        void Crack(Vector2 p, float way, float length, float wide, float black, float turn, int splits)
        {
            float gone = 0f, w = wide, kink = 0f, was = black; while (gone < length)
            {
                float step = In(0.05f, 0.17f); way += turn * step; kink = 0.35f * kink + In(-0.55f, 0.55f); float to = way + kink; var q = p + new Vector2(Mathf.Cos(to), Mathf.Sin(to)) * step; gone += step; float left = Mathf.Clamp01(1f - gone / length), next = Mathf.Max(wide * Mathf.Sqrt(left) * In(0.55f, 1.25f), 0.0065f), now = black * Mathf.Clamp01(4f * left);
                Line(p, q, w, next, was, now); p = q; w = next; was = now; if (p.sqrMagnitude > (Around - 0.2f) * (Around - 0.2f)) break;
                if (splits > 0 && left > 0.15f && Rnd() < 0.24f) { splits--; Crack(p, way + (Rnd() < 0.5f ? 1f : -1f) * In(0.45f, 1.15f), In(0.2f, 0.55f) * (0.3f + left) * length, w * In(0.35f, 0.7f), black * In(0.55f, 0.9f), 0f, splits > 2 ? 1 : 0); }
            }
        }
        float at = 6.2831853f * Rnd(); int strong = 2 + (int)(1.99f * Rnd());
        for (int i = 0; i < strong; i++) { float s = In(0.1f, 0.45f); Crack(new Vector2(Mathf.Cos(at), Mathf.Sin(at)) * s, at + In(-0.3f, 0.3f), In(1.2f, 2.8f), In(0.022f, 0.040f), 0.95f, 0f, 4); at += In(1.2f, 2.9f); }
        int thin = 7 + (int)(5f * Rnd()); for (int i = 0; i < thin; i++) { float a = 6.2831853f * Rnd(), s = In(0.3f, 1.7f); Crack(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * s, a + In(-0.8f, 0.8f), In(0.3f, 1.3f), In(0.005f, 0.010f), In(0.3f, 0.65f), 0f, 1); }
        int rings = 3 + (int)(2f * Rnd()); for (int i = 0; i < rings; i++) { float a = 6.2831853f * Rnd(), s = In(0.85f, 1.5f); Crack(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * s, a + 1.5708f, In(0.5f, 1.5f), In(0.008f, 0.024f), In(0.5f, 0.85f), 1f / s, 1); }
        var px2 = new byte[N * N * 2]; for (int i = 0; i < best.Length; i++) { px2[2 * i] = (byte)(255f * Mathf.Clamp01(0.5f + 0.5f * best[i] / Range) + 0.5f); px2[2 * i + 1] = (byte)(255f * dark[i] + 0.5f); } return px2;
    }
}
