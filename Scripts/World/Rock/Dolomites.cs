using System;
using System.Collections.Generic;
using UnityEngine;

// Dolomite: towers, or a broad top that leans a little with its edge in tiers, on aprons of fallen rock whose cones begin exactly where the clefts of the wall end
public sealed class Dolomites : RockForm
{
    static readonly RockLayers.Look kBeds = new RockLayers.Look { seed = 5, thick = 5, vary = .9f, reach = 1.3f, soft = .25f, block = 11, crack = .6f, deep = 1.1f, bend = 1.5f, dip = new Vector2(.05f, .02f), chip = .8f };
    public override Kind kind => Kind.Dolomite; public override SiteGround Stone => SiteGround.Dolomite;
    readonly float ox, oz, lean, topAt; readonly bool slant; readonly Vector4[] mas, cones; const float kFoot = 620;      // masses: middle, half lengths; cones: x, z, how high they reach, their own number
    public bool Plateau => slant; public int Masses => mas.Length; float Rr(int k, float a, float b) => a + (b - a) * Rnd(k, 485);
    public Dolomites(int seed) : base(seed)
    {
        ox = 9000 * Rnd(1, 486); oz = 9000 * Rnd(2, 486); slant = Rnd(3, 486) < .45f; lean = slant ? Rr(4, .08f, .30f) : .10f; topAt = Rr(5, 225, 275); var l = new List<Vector4>(); if (slant) { l.Add(new Vector4(0, 0, Rr(6, 210, 390), Rr(7, 125, 165))); l.Add(new Vector4(l[0].z * Rr(8, .6f, .9f), Rr(9, -60, 60), Rr(10, 120, 170), Rr(11, 100, 130))); }
        else { int n = 2 + (int)Rr(6, 0, 2.99f); float x = 0; for (int i = 0; i < n; i++) { l.Add(new Vector4(x, Rr(20 + i, -45, 45), Rr(30 + i, 75, 115), Rr(40 + i, 55, 78))); x += Rr(50 + i, 140, 185); } } float mx = 0; foreach (var m in l) mx += m.x / l.Count; for (int i = 0; i < l.Count; i++) l[i] = new Vector4(l[i].x - mx, l[i].y, l[i].z, l[i].w); mas = l.ToArray();
        float far = 0; foreach (var m in mas) far = Mathf.Max(far, Mathf.Sqrt(m.x * m.x + m.y * m.y) + 1.2f * Mathf.Max(m.z, m.w)); reach = far + kFoot; high = slant ? topAt + lean * far + 25 : 165 + 270;
        var o = new List<Vector4>(); foreach (var m in mas) { float a = 0; int n = 0; while (a < 6.28f) { uint h = TerrainNoise.Hash((uint)n++, (uint)(int)(m.x + 999) + 31u * (uint)seed, 91); float u = (h & 255) / 255f, v = (h >> 8 & 255) / 255f; a += (34 + 46 * u) / Mathf.Max(m.z, m.w); float lo = .3f, hi = 2.2f; for (int b = 0; b < 14; b++) { float c = .5f * (lo + hi); if (Plan(m.x + Mathf.Cos(a) * m.z * c, m.y + Mathf.Sin(a) * m.w * c) < -5) lo = c; else hi = c; } float x = m.x + Mathf.Cos(a) * m.z * lo, z = m.y + Mathf.Sin(a) * m.w * lo; if (Plan(x, z) < -14) continue; o.Add(new Vector4(x, z, 95 + 85 * v * v + 25 * u, n)); } } cones = o.ToArray();
    }
    float Plan(float x, float z) { float d = 1e9f; foreach (var m in mas) { float ex = (x - m.x) / m.z, ez = (z - m.y) / m.w, q = Mathf.Sqrt(ex * ex + ez * ez); d = Smin(d, (q - 1) * Mathf.Min(m.z, m.w), 30); } return d + 16 * N((x + ox) * .012f, (z + oz) * .012f, 21); }
    float Top(float x) => slant ? topAt + lean * x : 999;
    float Curtain(float x, float z, float d, out float rill)
    {
        float T = Mathf.Clamp01((Top(x) - 25) / 190), A = Mathf.Max(3, 118 * T), w = 9 * N((x + ox) * .013f, (z + oz) * .013f, 30), h = d < 0 ? A - .72f * d : A * Mathf.Exp(-d * .72f / A), most = 0, at = 0, under = slant && d < 0 ? Top(x) - 10 * N((x + ox) * .009f, (z + oz) * .009f, 27) - 14 : 1e9f; if (d < -40) { rill = 0; return Mathf.Min(h, under); }
        foreach (var c in cones) { float dx = x - c.x, dz = z - c.y, r2 = dx * dx + dz * dz; if (r2 > 400 * 400) continue; float q = Mathf.Sqrt(r2 + 16), H0 = c.z * Mathf.Clamp01((Top(c.x) - 45) / 190), H = H0 < 8 ? 0 : H0 * Mathf.Exp(-q * .74f / H0) * S(Mathf.Clamp01((400 - q) / 170)); if (H < 1) continue; float e = Mathf.Exp(Mathf.Clamp((H - h) / 7, -30, 30)); if (H > most) { most = H; at = c.w * 7 + Mathf.Atan2(dz, dx) * 5; } h = h > H + 40 ? h : H > h + 40 ? H : h + 7 * Mathf.Log(1 + e) - 7 * .6931f * Mathf.Min(e, 1 / e); }
        // shallow runs that the stones have followed, from the cleft and out
        float run = TerrainNoise.Fbm(at, d * .006f + 3, 2, 31); rill = Mathf.Clamp01(.5f + run); h += w * Mathf.Clamp01(d / 80) + Mathf.Clamp01(d / 25) * Mathf.Clamp01(h / 40) * 2.2f * run + .5f * TerrainNoise.Fbm((x + ox) / 7, (z + oz) / 7, 3, 33); return Mathf.Min(under, h * S(Mathf.Clamp01((kFoot - 40 - d) / 330)));
    }
    static float Bear(float a, float b, float over) => Mathf.Lerp(.5f, 1, S(Mathf.Clamp01(-Mathf.Min(a, b) / over)));      // how much of the cuts the rock can bear: little where two faces meet in an edge
    float Towers(Vector3 p, float d, out float bulk)
    {
        float high = p.y - 165, X = p.x + ox, Z = p.z + oz, t = high / 62 + .5f * N(X * .008f, Z * .008f, 22), f = t - Mathf.Floor(t), side = d + .05f * high + 7 * (Mathf.Floor(t) + S(Mathf.Clamp01((f - .86f) / .14f)));      // set back at the great ledges, a little more for each
        // each tower its own height, pointed, with a cleft to the next
        float sx = X / 46 + .2f * N(X * .03f, Z * .03f, 23), sz = Z / 46 + .2f * N(Z * .03f, X * .03f, 24), f1 = 9, f2 = 9, H = 0; int ci = Mathf.FloorToInt(sx), cj = Mathf.FloorToInt(sz); for (int n = -1; n <= 1; n++) for (int m = -1; m <= 1; m++) { uint h = TerrainNoise.Hash((uint)(ci + m), (uint)(cj + n), 77); float dx = ci + m + .15f + .7f * (h & 255) / 255f - sx, dz = cj + n + .15f + .7f * (h >> 8 & 255) / 255f - sz, e = dx * dx + dz * dz; if (e < f1) { f2 = f1; f1 = e; H = (h >> 16 & 255) / 255f; } else if (e < f2) f2 = e; } f1 = Mathf.Sqrt(f1); f2 = Mathf.Sqrt(f2);
        float inward = Mathf.Clamp01(-d / 45), lid = high - (70 + 60 * inward + 130 * H * (.35f + .65f * inward)) + 95 * f1 * f1 + 70 * Mathf.Max(0, .16f - (f2 - f1)) / .16f; bulk = Bear(side, .55f * lid, 22); return Mathf.Max(side, .55f * lid);
    }
    // a broad top that leans, its edge in tiers with benches between, notched where blocks have gone
    float Tiers(Vector3 p, float d, out float bulk, out bool top)
    {
        float X = p.x + ox, Z = p.z + oz, high = p.y - (topAt - 168) - lean * p.x + 10 * N(X * .009f, Z * .009f, 27), t1 = S(Mathf.Clamp01((high - 62) / 14)), t2 = S(Mathf.Clamp01((high - 128) / 9)), some = N(X * .015f, Z * .015f, 28), notch = 16 * Mathf.Clamp01(3 * (N(X * .028f, Z * .028f, 29) - .12f)), side = d + .05f * high + t1 * (24 + 26 * some) + t2 * (13 + 16 * some) + notch * (.4f + .6f * t1), lid = .8f * (high - 168); top = lid > side; bulk = Bear(side, lid, 14); return Mathf.Max(side, lid);
    }
    float Inner(float x, float z) => S(Mathf.Clamp01((reach - 15 - Mathf.Sqrt(x * x + z * z)) / 280));      // all is over before its circle ends, off the ends of a long one too
    struct Column { public object of; public float x, z, d, h, rill, rib; } [ThreadStatic] static Column t_c;
    Column At(float x, float z)
    {
        if (ReferenceEquals(t_c.of, this) && t_c.x == x && t_c.z == z) return t_c; var o = new Column { of = this, x = x, z = z, d = Plan(x, z) }; if (o.d < kFoot - 40) { o.h = Mathf.Max(0, Curtain(x, z, o.d, out o.rill)) * Inner(x, z); o.rib = Mathf.Clamp01((N((x + ox) * .012f, (z + oz) * .012f, 36) - .32f) * 5) * Mathf.Clamp01((Mathf.Clamp01(1 - Mathf.Max(o.d, 0) / 300) - .35f) * 4) * Mathf.Clamp01((o.d + 4) / 14); } t_c = o; return o;
    }
    public override float Ground(float x, float z, float land) { var c = At(x, z); return Mathf.Lerp(land, 0, Mathf.Clamp01(c.h / 70)) + c.h; }
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; var c = At(p.x, p.z); float d = c.d, h = Ground(p.x, p.z, land), real = p.y - h, g = .75f * real, up = Mathf.Clamp01(1 - Mathf.Max(d, 0) / 300) * Inner(p.x, p.z), o = up > 0 ? Mathf.Max(1, 1.36f * g + .02f) : 1e6f;
        // ribs of rock stand up through the scree, stones lie in the gullies
        if (up > 0 && g < 12 && spacing < 8) { float w = (1 - .8f * c.rib) * Mathf.Clamp01(3 * up); if (g > -12) { o = Stones(p, g, 15, w * Mathf.Lerp(.55f, .06f, Mathf.Clamp01(up * 1.6f - .5f)), 61); if (spacing < 3) o = Mathf.Min(o, Stones(p, g, 5, .8f * w, 62)); if (spacing < 1.2f) o = Mathf.Min(o, Stones(p, g, 1.9f, .9f * w, 63)); } if (o > g - .01f) o = Mathf.Max(1, 1.36f * g + .02f); if (c.rib > 0 && g > -12) o = Mathf.Min(o, g + 5.5f - 8.5f * c.rib - RockLayers.Blocks(p, 17, 6.5f, 1.5f, 3, 43, spacing) - .7f * RockLayers.Out(p, kBeds, spacing)); }
        if (d > 60) return Mathf.Min(o, Mathf.Max(d - 40, 4)); float bulk; if (slant)
        {
            float rock = Tiers(p, d, out bulk, out bool top); if (rock > 16) return Mathf.Min(rock - 13, o); if (rock > -25) { var at = p; at.y -= lean * p.x; rock -= top ? Mathf.Clamp01(1.1f + d / 45) * RockLayers.Blocks(new Vector3(at.x, .3f * at.y, at.z), 26, 4.5f, 1, 3, 45, spacing) : bulk * (RockLayers.Blocks(at, 32, 12, 2.4f, 4, 44, spacing) + 1.2f * RockLayers.Out(at, kBeds, spacing)); if (top) leaf = Mathf.Clamp01(.55f + 1.6f * TerrainNoise.Fbm((p.x + ox) * .05f, (p.z + oz) * .05f, 3, 6)) * Mathf.Clamp01(1.1f + d / 45); } else rock += 14; return Mathf.Min(rock, o);
        }
        float r = Towers(p, d, out bulk); if (r > 16) return Mathf.Min(r - 13, o); if (r > -25) r -= bulk * (RockLayers.Blocks(p, 42, 17, 3.2f, 4, 41, spacing) + RockLayers.Out(p, kBeds, spacing)); else r += 14; return Mathf.Min(r, o);
    }
    public override Color Paint(float x, float z, float ground, float land)
    {
        var c = At(x, z); if (c.h <= .5f) return default; float w = TerrainNoise.Fbm((x + ox) * .09f, (z + oz) * .09f, 3, 52), y = c.h; var scree = Color.Lerp(new Color(.50f, .47f, .42f), new Color(.40f, .36f, .31f), Mathf.Clamp01(1.4f * c.rill - .4f)); float green = Mathf.Clamp01((75 + 50 * w - 60 * (c.rill - .5f) - y) / 12); scree.a = Mathf.Clamp01(y / 4) * (1 - green); return scree;      // below, the grass and the woods of the place go on
    }
}
