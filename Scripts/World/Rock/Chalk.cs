using System;
using System.Collections.Generic;
using UnityEngine;

// White chalk by a cool sea (Seven Sisters, Etretat): an island whose one side the sea has cut off, so that its dry valleys end in the air as dips of the edge; its grassy back runs gently down into the water.
// Soft, even rock: it falls in whole upright faces, with hardly any beds, and lies as white fans on the shingle
public sealed class Chalk : RockForm
{
    static readonly RockLayers.Look kBeds = new RockLayers.Look { seed = 81, thick = 6, vary = .9f, reach = .22f, soft = .2f, block = 17, crack = .25f, deep = .5f, bend = 1.8f, dip = new Vector2(.012f, .01f), chip = .14f };
    public override Kind kind => Kind.Chalk; public override SiteGround Stone => SiteGround.Dolomite; const float kLong = 520, kBack = 430, kMid = 170; const int kDips = 16; readonly float[] dipX = new float[kDips], dipH = new float[kDips], topH = new float[kDips]; readonly List<float[]> falls = new List<float[]>(); readonly float turnC, turnS, off;
    float Rr(int k, float a, float b) => a + (b - a) * Rnd(k, 480);
    public Chalk(int seed) : base(seed)
    {
        float turn = Rr(5, -1.1f, 1.1f); turnC = Mathf.Cos(turn); turnS = Mathf.Sin(turn); off = 500 * Rnd(6, 480); float x = -620 + Rr(1, 0, 120), big = Rr(2, 72, 100); for (int i = 0; i < kDips; i++) { dipX[i] = x; x += Rr(10 + i, 120, 270); topH[i] = big * Rr(40 + i, .72f, 1.18f); }
        int gap = 2 + (int)Rr(3, 0, 2.99f); for (int i = 0; i < kDips; i++) dipH[i] = i == gap ? Rr(4, 5, 9) : Mathf.Min(topH[i], topH[Mathf.Max(0, i - 1)]) * Rr(70 + i, .38f, .74f);      // one valley comes down to the beach: the way to the sea
        for (int i = 0; i < 12; i++) { float fx = -kLong + 85 * (i + Rr(100 + i, .1f, .9f)), T = Crest(fx, Front(fx)); if (Rr(140 + i, 0, 1) > .5f || T < 38 || Mathf.Abs(fx) > kLong - 130) continue; float H = Mathf.Min(21, T * Rr(180 + i, .16f, .36f)); falls.Add(new[] { fx, H, H * Rr(220 + i, 1.5f, 1.9f) }); }
        reach = 740; high = big * 1.18f + 34;
    }
    void Turn(float x, float z, out float a, out float b) { a = turnC * x + turnS * z; b = turnC * z - turnS * x + kMid; }       // along the cliff, and inland from its line
    // the line of the cliff; at its ends it bends back into the land
    float Front(float x) { float end = Mathf.Max(0, Mathf.Abs(x) - .62f * kLong); return 34 * N(x / 420 + off * 3, 1, 481) + 15 * N(x / 95 + off, 2, 482) - 3.5f * Ridge(x / 46, off, 483) + .0052f * end * end; }
    // m inside the shore at the back and the ends
    float Back(float x, float z) { float u = x / kLong, v = Mathf.Max(0, z - 60) / kBack; return (1 - Mathf.Sqrt(u * u + v * v)) * 330 + 45 * N(x / 130, z / 130, 507); }
    float Crest(float x, float z)
    {
        float e = Mathf.Max(0, z), u = x + 40 * N(z / 210, off, 484) + .12f * e; int i = 0; while (i < dipX.Length - 2 && u > dipX[i + 1]) i++; float t = Mathf.Clamp01((u - dipX[i]) / (dipX[i + 1] - dipX[i])), s = 1 - Mathf.Pow(.5f + .5f * Mathf.Cos(6.2832f * t), 1.5f), low = Mathf.Lerp(dipH[i], dipH[i + 1], S(t));
        float h = Mathf.Lerp(low + .07f * e, topH[i] + .03f * e, s) + 2.5f * N(x / 60, z / 60, 485), b = Back(x, z); return b < 0 ? Mathf.Max(-34, .16f * b) : Mathf.Min(h, 1.5f + .05f * b) * (1 - S(Mathf.Clamp01(b / 210))) + h * S(Mathf.Clamp01(b / 210));
    }
    float Foot(float x, float z, float front, out float fan)
    {
        float e = Mathf.Max(0, front - z), hi = 3.4f + 2.2f * N(x / 130, 3, 486), h = Mathf.Max(hi - .13f * e, -1.2f - .035f * e) + .25f * N(x / 14, z / 5, 487); fan = 0; foreach (var f in falls) { float dx = x - f[0]; if (Mathf.Abs(dx) > f[2]) continue; float dz = z - Front(f[0]), q = Mathf.Sqrt(dx * dx + dz * dz), u = 1 - q / f[2]; if (u <= 0) continue; float an = Mathf.Atan2(dx, -dz); fan = Mathf.Max(fan, f[1] * (Mathf.Pow(u, 1.35f) + .5f * u * (1 - u) * (Ridge(an * 2.2f, f[0], 488) - .5f))); }
        float end = Mathf.Max(0, Mathf.Abs(x) - kLong + 60); return h + fan - .12f * end - .06f * Mathf.Max(0, e - 90);
    }
    public override float Ground(float x, float z, float land)
    {
        Turn(x, z, out float a, out float b); float front = Front(a), crest = Crest(a, b), foot = Foot(a, b, front, out _), inside = b - front, h = inside > 6 ? Mathf.Min(crest, foot + 1.2f * (inside - 6)) : foot; if (crest < foot) h = Mathf.Min(h, crest); if (inside > 6) h = Mathf.Lerp(h, crest, S(Mathf.Clamp01((inside - 25) / 50)));      // under the meadow the ground is the top itself; the cliff before it is rock
        return Mathf.Lerp(h, land, S(Mathf.Clamp01((Mathf.Sqrt(x * x + z * z) - 560) / 170)));
    }
    public override float Rock(Vector3 q, float land, float spacing, out float leaf)
    {
        leaf = 0; Turn(q.x, q.z, out float a, out float b); var p = new Vector3(a, q.y, b); float front = Front(a), side0 = .85f * (front - b + .10f * p.y); if (side0 < -110 || side0 > 70) return side0 > 0 ? 50 : 20; float crest = Crest(a, b), top = .75f * (p.y - crest), side = side0, rock = Mathf.Max(side, top);
        if (rock > 18) rock -= 11; else { if (side > -14) side -= RockLayers.Blocks(p, 30, 6.5f, 5.5f, 3, 489, spacing) + RockLayers.Out(p, kBeds, spacing) + .5f * RockLayers.Rough(p, 490, spacing) - .9f * Mathf.Exp(-(p.y - 4.5f) * (p.y - 4.5f) / 3); rock = Smax(side, top, 1.6f); leaf = top > side - .6f ? 1 : 0; }
        if (crest < 4) rock = Mathf.Max(rock, 4 - crest);      // no cliff where the land is no higher than the beach
        if (side0 > 0 && spacing < 3) { float foot = Foot(a, b, front, out float fan), g = .8f * (p.y - foot); if (g < 8 && foot > -4) { float up = Mathf.Clamp01(fan / 4), near = Mathf.Clamp01(1 - (front - b) / 40), s = Mathf.Min(Mathf.Min(Stones(p, g, 7.5f, .05f + .10f * near + .35f * up, 491), Stones(p, g, 3.5f, .06f + .15f * near + .45f * up, 492)), Stones(p, g, 1.3f, .02f + .7f * up, 501)); if (s < g - .01f && s < rock) { rock = s; leaf = 0; } } else if (g < 14) rock = Mathf.Min(rock, Mathf.Max(1, g - 5)); }
        return rock;
    }
    public override Color Paint(float x, float z, float ground, float land)
    {
        Turn(x, z, out float a, out float b); float front = Front(a), inside = b - front, w = TerrainNoise.Fbm(a / 11, b / 11, 4, 493), far = Mathf.Clamp01((640 - Mathf.Sqrt(x * x + z * z)) / 60); Color c;
        if (inside > 4 && ground > 2.2f) c = Color.Lerp(new Color(.09f, .145f, .035f), new Color(.20f, .23f, .08f), Mathf.Clamp01(.5f + 1.1f * TerrainNoise.Fbm(a / 70, b / 70, 4, 496) + .5f * w)); else { Foot(a, b, front, out float fan); c = Color.Lerp(Color.Lerp(new Color(.30f, .26f, .205f), new Color(.42f, .38f, .32f), .5f + 1.3f * w), new Color(.53f, .52f, .47f), Mathf.Clamp01(fan / 2)); } c.a = far; return c;
    }
}
