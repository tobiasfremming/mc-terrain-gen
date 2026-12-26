using System;
using System.Collections.Generic;
using UnityEngine;

// Red sandstone standing in a desert: a table, buttes, and pillars that share a cone with the butte they broke from. The cones are of the rock itself, gullied, and one breach in the table's wall is a way up
public sealed class Mesa : RockForm
{
    static readonly RockLayers.Look kRed = new RockLayers.Look { seed = 9, thick = 11, vary = .95f, reach = 5, soft = .35f, block = 24, crack = 1.4f, deep = 3, bend = 2.5f, dip = new Vector2(.01f, .005f), chip = 1.6f };
    public override Kind kind => Kind.Mesa; public override SiteGround Stone => SiteGround.Sandstone;
    readonly float ox, oz; float[][] mes; float[] way;       // middle, half length and width, turn, height, how much of it is cliff; head of the way up x, z, where it runs, how wide
    public int Bodies => mes.Length; public Vector4 WayUp => new Vector4(way[0], way[1], way[2], way[3]);
    // For WorldGround.shader: middle x, z, half length, half width; turn, top, foot of the cliff. How many
    public int Show(Vector4[] a, Vector4[] b) { int n = Mathf.Min(mes.Length, a.Length); for (int i = 0; i < n; i++) { var m = mes[i]; a[i] = new Vector4(m[0], m[1], m[2], m[3]); b[i] = new Vector4(m[4], m[5], m[5] * (1f - .40f - .42f * m[6]), 0f); } return n; }
    float Rr(int k, float a, float b) => a + (b - a) * Rnd(k, 470);
    public Mesa(int seed) : base(seed)
    {
        ox = 9000 * Rnd(1, 471); oz = 9000 * Rnd(2, 471); var l = new List<float[]>(); float turn = Rr(3, 0, 3.14f), size = Rr(4, .55f, 1), H = Rr(5, 210, 330); l.Add(new[] { 0f, 0, 420 * size, 170 * Rr(6, .8f, 1.2f) * size, turn, H, Rr(7, .52f, .60f) });
        // buttes off the ends of the table, where it once went on; by each a pillar, near enough to stand on the same cone
        int want = 1 + (int)Rr(8, 0, 2.99f); for (int k = 20; k < 200 && l.Count < 1 + 2 * want; k += 10)
        {
            float side = Rnd(k, 470) < .5f ? 0 : 3.1416f, a = turn + side + Rr(k + 1, -.6f, .6f), q = 420 * size + Rr(k + 2, 190, 420), x = q * Mathf.Cos(a), z = q * Mathf.Sin(a), rx = Rr(k + 3, 62, 125), rz = rx * Rr(k + 4, .55f, .85f), h = H * Rr(k + 5, .78f, .97f); bool free = true; foreach (var m in l) free &= l.IndexOf(m) == 0 || (m[0] - x) * (m[0] - x) + (m[1] - z) * (m[1] - z) > 330 * 330; if (!free) continue;
            l.Add(new[] { x, z, rx, rz, Rr(k + 6, 0, 3.14f), h, Rr(k + 7, .55f, .62f) }); float b = Rr(k + 8, 0, 6.28f), r = Rr(k + 9, 14, 23), off = rx + Rr(k + 9, 38, 52); l.Add(new[] { x + off * Mathf.Cos(b), z + off * Mathf.Sin(b), r, r * .82f, b, h * Rr(k + 7, .80f, .95f), .59f });
        }
        mes = l.ToArray(); float far = 0; foreach (var m in mes) { far = Mathf.Max(far, Mathf.Sqrt(m[0] * m[0] + m[1] * m[1]) + Mathf.Max(m[2], m[3]) + 30 + 1.9f * m[5] * (1 - .40f - .42f * m[6])); high = Mathf.Max(high, m[5] + 22); }
        // the way up: from the brink on a long side, straight out
        way = new[] { 0f, 0, 1, 0, 13 }; float best = -1e9f; for (int i = 0; i < 14; i++) { float s = Rnd(300 + i, 470) < .5f ? 1 : -1, a = turn + s * 1.5708f, along = Rr(320 + i, -.6f, .6f) * mes[0][2], c = Mathf.Cos(a), v = Mathf.Sin(a), bx = along * Mathf.Cos(turn), bz = along * Mathf.Sin(turn), t = 0; while (t < 500) { Shape(bx + t * c, bz + t * v, out float e, out _, out _); if (e > -9) break; t += 3; } float open = 1e9f; for (int n = 1; n < mes.Length; n++) open = Mathf.Min(open, Mathf.Abs((mes[n][0] - bx) * v - (mes[n][1] - bz) * c) + ((mes[n][0] - bx) * c + (mes[n][1] - bz) * v < 0 ? 900 : 0)); if (open > best) { best = open; way = new[] { bx + t * c, bz + t * v, c, v, 13 }; } }
        far = Mathf.Max(far, Mathf.Sqrt(way[0] * way[0] + way[1] * way[1]) + 620); reach = far + 20;
    }
    // e: m outside the walls of the nearest body, T: how high it is, drop: how much of that is cliff
    void Shape(float x, float z, out float e, out float T, out float drop)
    {
        e = 1e9f; T = 0; drop = 0; float w = TerrainNoise.Fbm((x + ox) / 130, (z + oz) / 130, 3, 132); foreach (var m in mes) { float c = Mathf.Cos(m[4]), s = Mathf.Sin(m[4]), dx = x - m[0], dz = z - m[1], a = Mathf.Abs(c * dx + s * dz), b = Mathf.Abs(c * dz - s * dx), r = .55f * m[3]; a -= m[2] - r; b -= m[3] - r; float d = Mathf.Sqrt(Mathf.Max(a, 0) * Mathf.Max(a, 0) + Mathf.Max(b, 0) * Mathf.Max(b, 0)) + Mathf.Min(0, Mathf.Max(a, b)) - r; d += Mathf.Min(55, .45f * m[3]) * w * Mathf.Exp(-Mathf.Max(0, d) / 45); if (d < e) { e = d; T = m[5] + 9 * TerrainNoise.Fbm((x + ox) / 160, (z + oz) / 160, 2, 133); drop = m[5] * (.40f + .42f * m[6]); } }
    }
    float Steps(float up, float x, float z, float thick) { if (up < .05f * thick) return up; float t = up / thick + .35f * N((x + ox) / (thick * 14), (z + oz) / (thick * 14), 138); int k = Mathf.FloorToInt(t); float f = t - k, hard = (TerrainNoise.Hash((uint)(k + 50), 8, 139) & 255) / 255f, some = Mathf.Clamp01(.75f + 1.5f * TerrainNoise.Fbm(x / (thick * 3), z / (thick * 3), 2, 140)) * (.25f + .75f * hard) * Mathf.Clamp01(up / thick), c = .72f, g = f < c ? f * (.40f / c) : .40f + .60f * Mathf.SmoothStep(0, 1, (f - c) / (1 - c)); return up + some * (g - f) * thick; }
    // the cliff has fallen in along a cleft, and what fell lies as a fan from the brink to the desert
    float Way(float x, float z, float T, out float cleft)
    {
        cleft = 1e6f; float dx = x - way[0], dz = z - way[1], s = dx * way[2] + dz * way[3]; if (s < -60 || s > 760) return -1e6f; float l = dx * way[3] - dz * way[2] + 26 * Mathf.Sin(s * .012f) * Mathf.Clamp01(s / 80) + 10 * N(s / 60, 3 + ox, 290), al = Mathf.Abs(l); cleft = Mathf.Max(al - (way[4] + .30f * Mathf.Max(0, s) + 9 * N(s / 38, (l > 0 ? 1 : 5) + ox, 291)), -(s + 5));
        float wide = way[4] + .13f * Mathf.Max(0, s); return Mathf.Lerp(T, HeadT, Mathf.Clamp01((s - 20) / 60)) - 1 - .72f * Mathf.Max(0, s) + .00030f * s * Mathf.Max(0, s) - .60f * Mathf.Max(0, al - wide) - 3.5f * Mathf.Clamp01(s / 90) * (Ridge(l / (14 + .10f * Mathf.Max(0, s)), 7, 292) - .3f) * Mathf.Clamp01(al / 14);
    }
    float _headT = float.NaN; float HeadT { get { if (float.IsNaN(_headT)) { Shape(way[0], way[1], out _, out float t, out _); _headT = t; } return _headT; } }

    // What a column has in common from bottom to top
    struct Column { public object of; public float x, z, e, T, D, up, cleft; } [ThreadStatic] static Column t_c;
    Column At(float x, float z)
    {
        if (ReferenceEquals(t_c.of, this) && t_c.x == x && t_c.z == z) return t_c; var o = new Column { of = this, x = x, z = z }; Shape(x, z, out float e, out float T, out float D); float R = Mathf.Max(1, T - D), h;
        if (e < 0) h = Mathf.Min(T - Mathf.Min(D, 6 + .5f * D), R - .6f * e * Mathf.Clamp01(D / 30));
        else
        {
            R = Mathf.Max(1, R * (1 - .22f * Mathf.Clamp01(D / 60))); h = R * Mathf.Pow(Mathf.Max(0, 1 - .56f * e / R), 1.28f); if (h > .5f)
            {   // each gully comes straight down from its place on the cliff, and widens on its way
                float fx = x, fz = z; for (int n = 0; n < 4; n++) { Shape(fx, fz, out float e0, out _, out _); if (e0 < 2) break; Shape(fx + 3, fz, out float ea, out _, out _); Shape(fx, fz + 3, out float eb, out _, out _); float gx = (ea - e0) / 3, gz = (eb - e0) / 3, l = Mathf.Max(.4f, gx * gx + gz * gz); fx -= .9f * e0 * gx / l; fz -= .9f * e0 * gz / l; }
                float up = Mathf.Clamp01(h / R), big = Ridge((fx + ox) / 48, (fz + oz) / 48, 134), fine = Ridge((fx + ox) / 17, (fz + oz) / 17, 144); h += 4 * up * (1 - up) * Mathf.Min(1, R / 80) * (11 * (big - .55f) + 4 * (fine - .5f)); h += 3 * TerrainNoise.Fbm((x + ox) / 60, (z + oz) / 60, 3, 119) * Mathf.Clamp01(h / 8);
            }
        }
        h = Steps(Mathf.Max(0, h), x, z, 9); float up2 = Way(x, z, T, out o.cleft); float diff = up2 - h; h = diff > 300 ? up2 : h + 6 * Mathf.Log(1 + Mathf.Exp(Mathf.Clamp(diff / 6, -20, 60))); if (e < 0) h = Mathf.Min(h, T); if (h < .02f) h = 0; o.e = e; o.T = T; o.D = D; o.up = h; t_c = o; return o;
    }
    public override float Ground(float x, float z, float land) { var c = At(x, z); return Mathf.Max(land, Mathf.Lerp(land, 0, Mathf.Clamp01(c.up / 60)) + c.up); }
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; var c = At(p.x, p.z); float H = Ground(p.x, p.z, land), real = p.y - H, o = 1e6f; if (c.up > .5f && spacing < 6) { float much = Mathf.Clamp01(c.up / 45); if (real < 20) o = Mathf.Min(.6f * Stones(p, real, 30, .22f * much, 141), spacing < 2 ? .6f * Stones(p, real, 10, .5f * much, 142) : 1e6f); if (o > .6f * real - .01f) o = Mathf.Max(1, real > 16 ? .6f * real - 7 : .3f * real); }
        float lid = .8f * (p.y - c.T), under = c.T - p.y, much2 = Mathf.Clamp01(c.D / 70), side = c.e + .07f * (p.y - c.T); side = Mathf.Max(side, -.9f * c.cleft) + (under < 17 ? -3.5f : under < 34 ? 6 - 9 * Mathf.Clamp01((under - 17) / 17) : -3); float rock = Mathf.Max(side, lid);
        if (rock > 45) rock -= 38; else if (rock > -60) { float edge = Mathf.Lerp(.35f, 1, Mathf.Clamp01(-Mathf.Min(side, lid) / 30)); if (side > lid) rock -= edge * (RockLayers.Blocks(p, 50, 17, 5.5f, 3, 135, spacing) + Mathf.Lerp(.22f, 1, Mathf.Max(Mathf.Clamp01((48 - under) / 14), Mathf.Clamp01((H + 46 - p.y) / 14))) * RockLayers.Out(p, kRed, spacing)); else rock -= much2 * .10f * RockLayers.Blocks(p, 60, 20, 1, 3, 122, spacing) * Mathf.Clamp01(1 + c.e / 70); } else rock += 40;
        return Mathf.Min(rock, o);
    }
    public override Color Paint(float x, float z, float ground, float land)
    {
        float up = At(x, z).up, w = TerrainNoise.Fbm((x + ox) / 70, (z + oz) / 70, 4, 125), band = TerrainNoise.Fbm(3.7f, ground / 7 + .3f * w, 2, 136) * 1.6f; var c = Color.Lerp(new Color(.56f, .38f, .24f), new Color(.45f, .215f, .12f) * (1 + .25f * band), S(Mathf.Clamp01((up - 1.5f + 5 * w) / 7))) * (1 + .3f * w); c.a = Mathf.Clamp01(up / 2); return c;
    }
}
