using System;
using System.Collections.Generic;
using UnityEngine;

// A wall of desert sandstone that has worn into columns, with what is left of it still spanning from one to the next, and now and then a small thin arch that stands alone
public sealed class Arches : RockForm
{
    static readonly RockLayers.Look kFin = new RockLayers.Look { seed = 12, thick = 2.3f, vary = .95f, reach = .75f, soft = .3f, block = 13, crack = .22f, deep = .5f, bend = .6f, dip = new Vector2(.02f, .01f), chip = .25f }, kOld = new RockLayers.Look { seed = 12, thick = 2.3f, vary = .95f, reach = .75f, soft = .3f, block = 8, crack = .3f, deep = .6f, bend = .9f, dip = new Vector2(.05f, .03f), chip = .3f };
    public override Kind kind => Kind.Arches; public override SiteGround Stone => SiteGround.Sandstone;
    readonly float o; float[][] column, between; Vector3 lone; bool lones;      // x, z, radius, height; from, to, roof of the opening, thickness over it; x, z, turn
    public int Spans => between.Length; float Rr(int k, float a, float b) => a + (b - a) * Rnd(k, 480);
    public Arches(int seed) : base(seed)
    {
        o = 900 * Rnd(1, 481); int n = 5 + (int)Rr(2, 0, 3.99f); float turn = Rr(3, 0, 6.28f), way = turn, x = 0, z = 0; var l = new List<float[]>(); for (int i = 0; i < n; i++) { float r = Rr(10 + i, 3.4f, 5.4f); l.Add(new[] { x, z, r, Rr(30 + i, 22, 34) }); way = turn + Rr(50 + i, -.5f, .5f); float step = Rr(70 + i, 18, 26); x += step * Mathf.Cos(way); z += step * Mathf.Sin(way); }
        for (int i = 0; i < 2; i++) { int k = (int)Rr(90 + i, 0, n - .01f); float a = turn + (i == 0 ? 1.57f : -1.57f) + Rr(92 + i, -.4f, .4f), q = Rr(94 + i, 25, 46); l.Add(new[] { l[k][0] + q * Mathf.Cos(a), l[k][1] + q * Mathf.Sin(a), Rr(96 + i, 4, 6), Rr(98 + i, 24, 33) }); }
        float mx = 0, mz = 0; foreach (var c in l) { mx += c[0] / l.Count; mz += c[1] / l.Count; } foreach (var c in l) { c[0] -= mx; c[1] -= mz; } column = l.ToArray();
        // what still spans: between neighbours that are near enough, never all of them
        var b = new List<float[]>(); for (int i = 0; i < column.Length; i++) for (int j = i + 1; j < column.Length; j++) { float[] p = column[i], q = column[j]; float L = Mathf.Sqrt((p[0] - q[0]) * (p[0] - q[0]) + (p[1] - q[1]) * (p[1] - q[1])); if (L > 27.5f || j != i + 1 || j >= n || Rnd(110 + i, 480) < .2f && b.Count > 0) continue; float low = Mathf.Min(p[3], q[3]); b.Add(new[] { (float)i, j, low * Rr(120 + i, .46f, .62f), Rr(130 + i, 3.2f, 5.2f) }); } between = b.ToArray();
        lones = Rnd(4, 480) < .5f; float la = turn + 1.57f, lq = Rr(5, 58, 72); lone = new Vector3(lq * Mathf.Cos(la), Rr(6, 0, 6.28f), lq * Mathf.Sin(la)); foreach (var c in column) if ((c[0] - lone.x) * (c[0] - lone.x) + (c[1] - lone.z) * (c[1] - lone.z) < 32 * 32) lones = false;
        foreach (var c in column) reach = Mathf.Max(reach, Mathf.Sqrt(c[0] * c[0] + c[1] * c[1]) + 30); if (lones) reach = Mathf.Max(reach, lq + 26); high = 40;
    }
    float Skirt(float x, float z)
    {
        float h = 0; foreach (var c in column) { float q = Mathf.Sqrt((x - c[0]) * (x - c[0]) + (z - c[1]) * (z - c[1])), H = .95f * c[2] + .8f, up = Mathf.Max(0, 1 - (q - c[2] * .8f) / (2.1f * H)); if (up > 0) { float a = Mathf.Atan2(z - c[1], x - c[0]); h = Mathf.Max(h, H * Mathf.Min(1, Mathf.Pow(up, 1.3f)) + .5f * up * (1 - Mathf.Min(1, up)) * H * (Ridge(Mathf.Cos(a) * 1.6f + c[0], Mathf.Sin(a) * 1.6f, 145) - .55f)); } } return h;
    }
    // one that stands alone: legs unlike each other, thinnest near the top
    void Lone(Vector3 p, ref float best, ref float may, ref float calm)
    {
        float c = Mathf.Cos(lone.y), s = Mathf.Sin(lone.y), dx = p.x - lone.x, dz = p.z - lone.z, x = c * dx + s * dz, z = c * dz - s * dx, y = p.y - 1.2f; if (x * x + z * z > 600) { best = Mathf.Min(best, Mathf.Sqrt(x * x + z * z) - 14); return; }
        float a = Mathf.Atan2(y, x), R = 7 + .9f * N(a, 2 + o, 156), r = Mathf.Sqrt(x * x + y * y * .40f), thick = 1.05f + .35f * Mathf.Clamp01(y / 11) + 1.05f * Mathf.Pow(1 - Mathf.Clamp01(y / 11), 1.5f) * (x < 0 ? 1.35f : .7f) + .35f * N(a * 2.5f, 3 + o, 157), slope = r < 1e-3f ? 1 : Mathf.Max(.6f, Mathf.Sqrt(x * x + .16f * y * y) / r), d = Mathf.Sqrt((r - R) / slope * (r - R) / slope + z * z * .85f) - thick; if (y < 0) d = Mathf.Sqrt((Mathf.Abs(x) - R) * (Mathf.Abs(x) - R) + z * z * .85f) - thick; if (d < best) { best = d; may = .28f * thick; calm = -1; }
    }
    // how far outside the bare rock, and how deep a cut may go there
    float Bare(Vector3 p, out float may, out float calm)
    {
        may = 1.3f; calm = 1; float best = 1e6f; for (int i = 0; i < column.Length; i++)
        {
            var c = column[i]; float wx = 1.1f * N(p.y * .09f, i * 7 + o, 230), wz = 1.1f * N(p.y * .09f, i * 7 + o, 231), dx = p.x - c[0] - wx, dz = p.z - c[1] - wz, far = dx * dx + dz * dz; if (far > 400) { best = Mathf.Min(best, Mathf.Sqrt(far) - 9); continue; } float a = Mathf.Atan2(dz, dx), t = p.y / c[3];       // hard beds stand out as wide drums, soft ones are worn to necks; the head is wide
            float r = c[2] * (1.12f - .30f * t + .30f * S(Mathf.Clamp01((t - .84f) / .05f)) + .22f * N(p.y * .28f, i * 13 + 3 + o, 232)) * (1 + .16f * N(Mathf.Cos(a) * 1.4f + i * 5 + o, Mathf.Sin(a) * 1.4f, 233)); best = Mathf.Min(best, Smax(Mathf.Sqrt(far) - r, p.y - c[3] - .8f * N(p.x * .3f, p.z * .3f, 234), 1));
        }
        for (int i = 0; i < between.Length; i++)
        {
            var b = between[i]; float[] m = column[(int)b[0]], n = column[(int)b[1]]; float ex = n[0] - m[0], ez = n[1] - m[1], L = Mathf.Sqrt(ex * ex + ez * ez); ex /= L; ez /= L; float t = (p.x - m[0]) * ex + (p.z - m[1]) * ez, z = (p.z - m[1]) * ex - (p.x - m[0]) * ez; if (t < -12 || t > L + 12 || Mathf.Abs(z) > 14) continue; float free = L - .75f * (m[2] + n[2]), mid = L / 2 + .5f * .75f * (m[2] - n[2]), u = (t - mid) / (free / 2);
            // lopsided: the top of the opening lies toward one side, steep there and a long ramp on the other; the back slopes down with it, in broken steps
            float I = i + o, sk = (((int)I & 1) == 0 ? 1 : -1) * (.34f + .2f * N(I * 3.7f, 5, 245)), v0 = u - .012f * sk * (p.y - 8) * 4 + .10f * N(p.y * .16f, I * 5, 246), side = (v0 - sk) * Mathf.Sign(sk), steep = Mathf.Clamp01(.5f + side * 2.2f), au = Mathf.Abs(v0 - sk) / (v0 > sk ? 1 - sk : 1 + sk);
            float ex2 = Mathf.Lerp(1.55f, 2.9f, steep), roof = b[2] + 1.1f * N(t * .16f, I, 235) + .4f * N(t * .5f, I, 247), hole = roof * Mathf.Pow(Mathf.Max(0, 1 - Mathf.Pow(Mathf.Min(1, au), ex2)), 1 / 2.1f), q = (t + 40) / 4.3f + .5f * N(I * 9, 2, 248), jag = Mathf.Floor(q) + S(Mathf.Clamp01((q - Mathf.Floor(q) - .78f) / .2f));
            float back = Mathf.Lerp(hole, roof, Mathf.Lerp(.42f, 1.12f, steep)) + b[3] * (.85f + .35f * steep) + .825f * N(jag * 1.7f, I * 3, 236) + .5f * N(t * .3f, I + 9, 249), l = Mathf.Pow(Mathf.Pow(au, ex2) + Mathf.Pow(Mathf.Max(0, p.y) / roof, 2.1f), 1 / Mathf.Lerp(1.8f, 2.5f, steep)), half = Mathf.Min(4.6f, Mathf.Min(m[2], n[2])) * (.48f + .30f * u * u + .16f * N(t * .13f, I * 7, 250)) + .3f * N(t * .2f, p.y * .2f, 237);
            float d = Smax(Smax(.85f * (p.y - back), Mathf.Abs(z) - half, 1.1f), Mathf.Max(-t, t - L), .5f); d = Smax(d, -(l - 1) * .45f * Mathf.Min(free * .5f, roof) - .12f * Mathf.Abs(z), .7f); if (d < best + 3) best = Smin(best, d, 1.8f); float by = Mathf.Clamp01((d - .5f) / 4); may = Mathf.Min(may, Mathf.Lerp(.30f * half, 1.3f, by)); calm = Mathf.Min(calm, Mathf.Lerp(.6f, 1, by));
        }
        if (lones) Lone(p, ref best, ref may, ref calm); return best;
    }
    public override float Ground(float x, float z, float land) => land + Skirt(x, z);
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; float bare = Bare(p, out float may, out float calm), o1 = 1e6f; if (bare < 14 && spacing < 1.5f) { float real = p.y - Ground(p.x, p.z, land), g = .85f * real, up = Mathf.Clamp01(1 - bare / 11); if (g < 2) { o1 = Mathf.Min(Stones(p, g, 3.6f, .04f + .4f * up, 158), Stones(p, g, 1.1f, .05f + .45f * up, 159)); if (o1 > g - .01f) o1 = Mathf.Max(.5f, g + .5f); } } if (bare > 3.5f) return Mathf.Min(bare - 2.6f, o1); if (bare < -6) return bare + 2;
        float low = Mathf.Clamp01((7 - p.y) / 4), beds = Mathf.Lerp(.55f, Mathf.Lerp(.30f, .85f, low), Mathf.Clamp01((may - .8f) / .4f)), most = 0; if (calm < 0) most = (.5f * RockLayers.Blocks(p, 9, 3.2f, 1.3f, 3, 160, spacing) + RockLayers.Out(p, kOld, spacing) + .5f * RockLayers.Rough(p, 161, spacing)) * Mathf.Min(1, may / 1.2f); else most = (calm * .42f * RockLayers.Blocks(p, 15, 3.6f, 1.7f, 2, 160, spacing) + beds * Mathf.Lerp(.4f, 1, calm) * RockLayers.Out(p, kFin, spacing) + .28f * RockLayers.Rough(p, 161, spacing)) * Mathf.Lerp(.6f, 1, Mathf.Clamp01((may - .8f) / .4f));      // never deeper than the rock can bear: the heart stays
        return Mathf.Min(Mathf.Max(bare - Mathf.Max(most, -may), bare - 1.1f), o1);
    }
    public override Color Paint(float x, float z, float ground, float land) { float up = Skirt(x, z), w = TerrainNoise.Fbm(x * .25f, z * .25f, 4, 162); var c = Color.Lerp(new Color(.52f, .33f, .20f), new Color(.44f, .235f, .135f), Mathf.Clamp01(.35f + 1.3f * w + .3f * up)); c.a = Mathf.Clamp01(.3f + up) * Mathf.Clamp01((reach - Mathf.Sqrt(x * x + z * z)) / 25); return c; }
}
