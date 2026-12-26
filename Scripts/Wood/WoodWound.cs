using System;
using UnityEngine;

// A trunk a blast has torn open on one side and that still stands: whole bark round the back, on the near side a ragged hole in it, and under that the split wood, lying in the trunk.
// All of it geometry and colours of its own, one draw as before. What breaks right through is Torn's.
public static partial class WoodMeshes
{
    const int kBack = 14, kBarkRows = 4, kWoodRows = 13;
    static Vector3[] s_open = Array.Empty<Vector3>(), s_openN = Array.Empty<Vector3>(); static float[] s_openH = Array.Empty<float>(), s_openIn = Array.Empty<float>();

    // The torn zone of a break, whatever sort it is.
    public static void Open(WoodSkin m, WoodTree t, WoodBreak b) { if (b.side != Vector2.zero) HalfFoot(m, t, b); else if (b.Hole && b.rod < t.shape.count) Wound(m, t, b); else Torn(m, t, b); }

    // Freshly torn wood in daylight: the kinds' colours are of dry sawn wood, and look white in the sun.
    static Color Split(Color c) => new Color(c.r * 0.62f, c.g * 0.47f, c.b * 0.31f);
    static float Wave(float x, uint seed) { float i = Mathf.Floor(x), f = x - i; f = f * f * (3f - 2f * f); return Mathf.Lerp(WoodMath.Hash01(seed, (uint)(int)i), WoodMath.Hash01(seed, (uint)((int)i + 1)), f); }

    static void Wound(WoodSkin m, WoodTree t, WoodBreak b)
    {
        var sh = t.shape; var segs = sh.segments; int over = b.rod, seg = sh.segmentOf[over]; float inv = 1f / t.scale;
        int links = 0; float reached = 0f; for (int q = over, last = segs[seg].parent >= 0 && segs[seg].axisStart != seg ? segs[seg].parent : seg; q >= 0 && links < s_links.Length && reached * t.scale <= b.cut + b.half + b.radius; ) { int g = sh.segmentOf[q], f = t.Next(q); s_links[links++] = new Link { segment = g, start = reached, before = segs[last].Axis, after = f >= 0 ? segs[sh.segmentOf[f]].Axis : segs[g].Axis }; reached += segs[g].Length; last = g; q = f; }
        Round Line(float h) => LineAt(segs, links, h, b.rim);
        float low = Mathf.Min(0f, b.cut - b.half) - (sh.fork[over] ? 0f : 0.35f * b.radius), high = b.cut + b.half + 0.2f * b.radius, r = b.radius, burnt = t.burnt[over], gray = Mathf.Max(t.condition.dead, sh.deadRod[over] ? 0.8f : 0f);
        float gone = 1f - b.left / (float)WoodBreak.Fibres, wide = Mathf.Min(Mathf.Lerp(0.5f, 1.5f, gone), 1.9f * b.half / r), deep = Mathf.Min(r * Mathf.Lerp(0.05f, 0.3f, gone), 0.4f * b.half), skin = Mathf.Clamp(0.07f * r, 0.004f, 0.028f), strand = Mathf.Clamp(0.07f * r, 0.002f, 0.024f), tall = b.half * Mathf.Lerp(0.65f, 0.95f, gone);
        Color bark = Bark(sh.kind, segs[seg].level), black = new Color(0.022f, 0.019f, 0.017f), wood = sh.kind.wood, heart = sh.kind.heart; wood = Split(wood); heart = Split(heart);
        if (gray > 0f) { wood = Color.Lerp(wood, DryWood, 0.8f * gray); heart = Color.Lerp(heart, DryHeart, 0.8f * gray); } if (burnt > 0f) { bark = Color.Lerp(bark, black, Mathf.Clamp01(5f * burnt)); wood = Color.Lerp(wood, black, Mathf.Clamp01(3f * burnt)); }
        uint seed = b.seed; float U(float h) { float u = Mathf.Clamp01((h - low) / (high - low)); return u * u * (3f - 2f * u); }     // each end rides on its own side of the joint
        // columns: about a centimetre apart in the hole, few round the back
        int front = Mathf.Clamp(Mathf.RoundToInt(2f * wide * r / 0.010f), 28, 110), cols = front + kBack, rows = kWoodRows; float X(int c) => c <= front ? -wide + 2f * wide * c / front : wide + (2f * Mathf.PI - 2f * wide) * (c - front) / kBack;
        if (s_open.Length < (cols + 1) * rows) { int n = 131 * rows; s_open = new Vector3[n]; s_openN = new Vector3[n]; s_openH = new float[n]; s_openIn = new float[n]; }
        float turned = 99f; float Turned(in Round o) { float w = o.Angle(b.e1); if (turned > 90f) turned = w; return w + 2f * Mathf.PI * Mathf.Round((turned - w) / (2f * Mathf.PI)); }
        Turned(Line(b.cut * inv)); float hand = Vector3.Dot(Vector3.Cross(b.e1, b.e2), b.axis) < 0f ? -1f : 1f;
        Vector3 On(float h, float x, float inward, out Vector3 way, out Vector4 uv) { Round o = Line(h * inv); float w = Turned(o) + hand * x; way = o.Way(w); w = Mathf.Repeat(w, 2f * Mathf.PI); uv = o.Skin(w, t.scale); return o.at + way * (o.Out(w) * (1f - burnt) * 1.004f - inward * inv); }
        // the edge of the bark: a lens, torn into tongues. up: +1 its top, -1 its foot
        float Edge(int c, float up)
        {
            float x = X(c); if (c <= 0 || c >= front) return b.cut; float l = Mathf.Sqrt(Mathf.Max(0f, 1f - x * x / (wide * wide))); uint own = up > 0f ? 501u : 502u;
            float h = tall * Mathf.Pow(l, 0.7f) * (0.5f + 0.42f * Wave(x * r / 0.07f + 50f, seed + own) + 0.34f * (Wave(c * 0.45f, seed + own * 3u) - 0.5f)); return Mathf.Clamp(b.cut + up * h, Mathf.Min(low + 0.06f * r, b.cut), Mathf.Max(high - 0.06f * r, b.cut));
        }
        // soot, thickest round the middle of the hole and on the bark beside it, in streaks
        float Soot(float x, float h, int c) { float d = new Vector2(x / wide, (h - b.cut) / Mathf.Max(tall, 0.01f)).magnitude; return Mathf.Clamp01(1.25f - 0.75f * d) * Mathf.Clamp01(0.15f + 1.1f * Wave(c * 0.21f + h * 3f, seed + 510u) * Wave(h * 9f + 20f + 0.11f * c, seed + 511u) + (d > 0.75f ? 0.35f : 0f)); }

        // the split wood: strands along the grain, each torn off somewhere so that the next layer shows
        for (int c = 0; c <= front; c++)
        {
            float x = X(c), z0 = Edge(c, -1f), z1 = Edge(c, 1f), bowl = Mathf.Max(0f, 1f - x * x / (wide * wide)); uint s = (uint)((c + (int)(3f * Wave(c * 0.2f, seed + 519u))) / 3); float cutAt = Mathf.Lerp(0.15f, 0.85f, WoodMath.Hash01(seed + s, 520u)), a0 = WoodMath.Hash01(seed + s, 521u), a1 = WoodMath.Hash01(seed + s, 522u);
            for (int j = 0; j < rows; j++)
            {
                float v = j / (rows - 1f), h = Mathf.Lerp(z0, z1, v), e = 4f * v * (1f - v), layer = Mathf.Lerp(a0, a1, Mathf.Clamp01((v - cutAt) * 14f + 0.5f)) + 0.5f * Wave(h / 0.09f + 7f * s, seed + 523u), crack = (c & 1) == 1 ? 0.55f : 0f;
                float inward = bowl <= 0f ? 0f : skin * Mathf.Min(1f, 6f * bowl) + (deep * bowl * e * (0.75f + 0.5f * Wave(x * 4f + 9f, seed + 524u)) + strand * (1.4f * layer + crack)) * Mathf.Min(1f, 4f * e); int i = c * rows + j; s_open[i] = On(h, x, inward, out _, out _); s_openH[i] = h; s_openIn[i] = inward;
            }
        }
        for (int c = 0; c <= front; c++) for (int j = 0; j < rows; j++) { On(s_openH[c * rows + j], X(c), 0f, out var way, out _); Vector3 side = s_open[Mathf.Min(c + 1, front) * rows + j] - s_open[Mathf.Max(c - 1, 0) * rows + j], up = s_open[c * rows + Mathf.Min(j + 1, rows - 1)] - s_open[c * rows + Mathf.Max(j - 1, 0)], n = Vector3.Cross(side, up); if (n.sqrMagnitude < 1e-14f) n = way; n = n.normalized; s_openN[c * rows + j] = Vector3.Dot(n, way) < 0f ? -n : n; }
        int first = m.points;
        for (int c = 0; c <= front; c++)
        {
            uint s = (uint)((c + (int)(3f * Wave(c * 0.2f, seed + 519u))) / 3); float x = X(c), tone = 0.72f + 0.5f * WoodMath.Hash01(seed + s, 530u);
            for (int j = 0; j < rows; j++) { int i = c * rows + j; float h = s_openH[i], v = j / (rows - 1f), rim = Mathf.Clamp01(5f * Mathf.Min(v, 1f - v) + 0.25f); Color q = Dark(Color.Lerp(wood, heart, Mathf.Clamp01(1.6f * s_openIn[i] / r)), tone * rim * ((c & 1) == 1 ? 0.62f : 1f) * (0.85f + 0.3f * Wave(h / 0.05f + 3f * s, seed + 531u))); m.Point(s_open[i], s_openN[i], U(h), 0f, Color.Lerp(q, black, 0.7f * Soot(x, h, c))); }
        }
        for (int c = 0; c < front; c++) for (int j = 0; j + 1 < rows; j++) { int a = first + c * rows + j; m.Quad(a, a + rows, a + rows + 1, a + 1); }

        // the bark, strip by strip, so that its picture runs on from the tube above and below; its edge is dark and curls away a little
        for (int c = 0; c < cols; c++) for (int up = -1; up <= 1; up += 2)
        {
            int f = m.points; for (int d = 0; d < 2; d++)
            {
                int k = c + d; float x = X(k), edge = Edge(k == cols ? 0 : k, up), end = up > 0 ? high : low, curl = k > 0 && k < front ? skin * (0.1f + 1.5f * WoodMath.Hash01(seed + (uint)(k / 3), 540u + (uint)(up + 1))) : 0f;
                for (int j = 0; j <= kBarkRows; j++)
                {
                    float v = 1f - j / (float)kBarkRows; v *= v; float h = Mathf.Lerp(edge, end, v); Vector3 p = On(h, x, -curl * Mathf.Clamp01(1f - 5f * v), out var way, out var uv); if (d == 1 && uv.x < m.skin[f + j].x - 0.5f * uv.w) uv.x += uv.w; else if (d == 1 && uv.x > m.skin[f + j].x + 0.5f * uv.w) uv.x -= uv.w;
                    Color q = Color.Lerp(bark, black, 0.85f * Soot(x > Mathf.PI ? x - 2f * Mathf.PI : x, h, k)); if (j == kBarkRows && curl > 0f) q = Dark(q, 0.35f); int at = m.Point(p, way, U(h), 0f, q); m.skin[at] = uv;
                }
                Vector3 inner = On(edge, x, k > 0 && k < front ? skin * Mathf.Min(1f, 6f * (1f - x * x / (wide * wide))) : 0f, out _, out _); m.Point(inner, b.axis * -up, U(edge), 0f, Dark(bark, 0.25f)); int lip = m.points - 2; m.Point(m.arm[lip], b.axis * -up, U(edge), 0f, Dark(bark, 0.3f));
            }
            int n = kBarkRows + 3; for (int j = 0; j < kBarkRows; j++) m.Quad(f + j, f + n + j, f + n + j + 1, f + j + 1); if (c < front) m.Quad(f + n - 1, f + 2 * n - 1, f + 2 * n - 2, f + n - 2);
        }

        // a few splinters that stand out, rooted in the wood
        int many = 8 + Mathf.RoundToInt(16f * gone); for (int k = 0; k < many; k++)
        {
            float R(uint q) => WoodMath.Hash01(seed + (uint)k * 31u, 550u + q); int c = Mathf.Clamp((int)(front * Mathf.Lerp(0.12f, 0.88f, R(0u))), 1, front - 1); bool up = R(1u) < 0.6f; int j0 = up ? 1 + (int)(R(2u) * 5f) : rows - 2 - (int)(R(2u) * 5f); int i = c * rows + j0; float x = X(c), h0 = s_openH[i], len = Mathf.Lerp(0.35f, 1.1f, R(3u)) * tall * (up ? 1f : -1f), thick = Mathf.Lerp(0.006f, 0.018f, R(4u) * R(4u)) * Mathf.Clamp(r / 0.2f, 0.3f, 1.3f), lift = Mathf.Lerp(0.2f, 0.75f, R(5u) * R(5u)); h0 = Mathf.Clamp(h0, low + 0.1f * r, high - 0.1f * r); On(h0, x, 0f, out var way, out _); Vector3 side = Vector3.Cross(b.axis, way).normalized, root = s_open[i] - way * (0.6f * thick * inv); float lean = (R(6u) - 0.5f) * 0.35f; Color q0 = Dark(wood, 0.9f + 0.4f * R(7u));
            int f = m.points; for (int j = 0; j < 4; j++) for (int e = 0; e < 3; e++)
            {
                float v = j / 3f, a = 2.0944f * e + 0.5f, w = thick * (1f - 0.93f * v); Vector3 o = side * Mathf.Cos(a) * 1.3f + way * Mathf.Sin(a) * 0.6f; Vector3 p = root + (b.axis * (len * v) + way * (Mathf.Abs(len) * lift * v * v + skin * v) + side * (len * lean * v) + o * w) * inv;
                m.Point(p, o.normalized, U(h0), 0f, Color.Lerp(Dark(q0, 0.75f + 0.3f * v), black, v > 0.9f ? 0.35f : 0.5f * Soot(x, h0, c)));
            }
            for (int j = 0; j < 3; j++) for (int e = 0; e < 3; e++) { int a = f + 3 * j + e, a1 = f + 3 * j + (e + 1) % 3; m.Quad(a, a1, a1 + 3, a + 3); }
        }
    }
}
