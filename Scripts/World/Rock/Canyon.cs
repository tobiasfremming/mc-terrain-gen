using System;
using UnityEngine;

// The great canyon: beds that lie level for miles, hard ones as cliffs and soft ones as slopes, opened by a river and its side canyons. It is cut through a table land of the same beds, which falls away in the same steps all round it.
// Shape worked out in metres of the real one (p / kSize)
public sealed class Canyon : Tabled
{
    public const float kSize = .34f, kEdge = 7250f, kTop = 1290f; public override Kind kind => Kind.Canyon; public override SiteGround Stone => SiteGround.Sandstone; readonly float o;
    // from the river up: top of the bed, how far it lies back over its height, colour, how strongly it is cut. The colours again in WorldGround.shader: kCanyon
    static readonly float[][] col = { new[] { 290f, 270, .17f, .145f, .135f, .7f }, new[] { 350f, 8, .36f, .24f, .15f, 1 }, new[] { 385f, 760, .33f, .32f, .21f, .1f }, new[] { 490f, 210, .36f, .34f, .24f, .3f }, new[] { 560f, 75, .42f, .33f, .23f, .7f }, new[] { 730f, 12, .43f, .235f, .155f, 1 }, new[] { 930f, 250, .40f, .205f, .135f, .8f }, new[] { 1020f, 175, .40f, .175f, .11f, .25f }, new[] { 1140f, 12, .64f, .53f, .38f, 1 }, new[] { 1200f, 85, .50f, .42f, .31f, .4f }, new[] { 1290f, 18, .56f, .49f, .38f, 1 } };
    static readonly RockLayers.Look kBeds = new RockLayers.Look { seed = 15, thick = 17, vary = .95f, reach = 8, soft = .35f, block = 42, crack = 2.5f, deep = 5, bend = 3, chip = 3 };
    readonly float turnC, turnS, w1, w2, p1, p2;
    public Canyon(int seed) : base(seed) { o = seed == 0 ? 0 : 7000 * Rnd(1, 520); float turn = seed == 0 ? 0 : 6.2832f * Rnd(2, 520); turnC = Mathf.Cos(turn); turnS = Mathf.Sin(turn); w1 = 620 * (seed == 0 ? 1 : .75f + .5f * Rnd(3, 520)); w2 = 260 * (seed == 0 ? 1 : .6f + .8f * Rnd(4, 520)); p1 = seed == 0 ? 0 : 6.28f * Rnd(5, 520); p2 = seed == 0 ? 1 : 6.28f * Rnd(6, 520); reach = kSize * (kEdge + 900); high = kSize * (kTop + 40); }
    static float Back(float y, out int bed) { float low = 0, s = 0; for (bed = 0; bed < col.Length; bed++) { if (y < col[bed][0]) return s + col[bed][1] * Mathf.Max(0, y - low) / (col[bed][0] - low) + Mathf.Min(0, y - low); s += col[bed][1]; low = col[bed][0]; } bed--; return s; }
    float River(float x) => w1 * Mathf.Sin(x * .00095f + p1) + w2 * Mathf.Sin(x * .0023f + p2);
    // How far a place lies back from the river and its side canyons, and from the edge of the table land
    float Open(float x, float z)
    {
        float wx = 420 * TerrainNoise.Fbm(x / 2300 + o, z / 2300, 3, 181), wz = 420 * TerrainNoise.Fbm(x / 2300 + o, z / 2300, 3, 182), d = 1e9f; for (int n = -4; n <= 4; n++) { float a = x + n * 170, b = River(a) - z - .4f * wz; d = Mathf.Min(d, Mathf.Sqrt(b * b + n * n * 170f * 170)); } d = Mathf.Max(0, d - 35);
        // side canyons where a noise goes through nothing, smaller ones into them; near the river they are as deep as it is
        float a1 = Mathf.Abs(TerrainNoise.Fbm((x + wx) / 1500 + o, (z + wz) / 2600, 2, 183)) * 3.4f, a2 = Mathf.Abs(TerrainNoise.Fbm((x + wz) / 620 + o, (z + wx) / 760, 2, 184)) * 3f, a3 = Mathf.Abs(TerrainNoise.Fbm(x / 230 + o, z / 230, 2, 185)) * 2.6f, m = Mathf.Min(.95f, .10f + .8f * a1) * (.62f + .38f * Mathf.Min(1, a2)), rough = 120 * (Mathf.Min(1, a3) - .5f), s = Mathf.Min(d, 4800) * m + rough * Mathf.Clamp01(d / 500) + Mathf.Max(0, d - 3900) * 1.1f;
        float q = Mathf.Sqrt(x * x + z * z), e = kEdge - 420 - 700 * Mathf.Clamp01(.5f - .6f * (a1 - .5f)) + .5f * wx - q; e = e < 0 ? e : 1.9f * e * (.72f + .28f * Mathf.Min(1, a2)) + rough * Mathf.Clamp01(e / 500); return Mathf.Min(s, e);
    }
    protected override Map Lay() { var m = new Map { n = 1300, cell = 2 * (kEdge + 300) / 1299f, from = -(kEdge + 300) }; m.a = new float[m.n * m.n]; m.b = new float[m.n * m.n]; Rows(m.n, j => { for (int i = 0; i < m.n; i++) m.a[j * m.n + i] = Open(m.from + i * m.cell, m.from + j * m.cell); }); Slopes(m, m.a, m.b, 1); return m; }
    // On the rim, where most of it lies open before you
    public override bool Stand(out Vector2 at, out Vector2 to)
    {
        var m = Laid(); at = to = default; float best = -1; for (int k = 0; k < 2; k++) for (float x = -3400; x <= 3400; x += 100)
        {
            float way = k == 0 ? 1 : -1, z = -5400 * way; while (z * way < -900 && m.At(m.a, x, z) > 1935) z += 20 * way; if (m.At(m.a, x, z - 40 * way) < 1900) continue; float open = 0; for (int n = 1; n < 24; n++) for (int e = -1; e < 2; e += 2) open += Mathf.Max(0, 1500 - m.At(m.a, x + e * n * 25, z + way * n * 130)); if (open <= best) continue; best = open; Vector2 Back2(float a, float b) => new Vector2(turnC * a - turnS * b, turnC * b + turnS * a) * kSize; at = Back2(x, z - 45 * way); to = Back2(x + 300, z + 3400 * way);
        }
        return best > 0;
    }
    // The floor lies at its level; how much of the place is the canyon's: 1 inside the edge
    static float Own(float q) => S(Mathf.Clamp01((kEdge + 800 - q) / 1200));
    public override float Ground(float x, float z, float land) { x /= kSize; z /= kSize; float q = Mathf.Sqrt(x * x + z * z), own = Own(q); if (own <= 0) return land; return Mathf.Lerp(land, 2f + 2.5f * N(x / 300, z / 300, 521), own); }
    public override float Rock(Vector3 q, float land, float spacing, out float leaf)
    {
        leaf = 0; var r = new Vector3(q.x / kSize, q.y / kSize, q.z / kSize); float far = Mathf.Sqrt(r.x * r.x + r.z * r.z); if (far > kEdge) return Mathf.Max(2, kSize * .5f * (far - kEdge)); spacing /= kSize; var p = new Vector3(turnC * r.x + turnS * r.z, r.y, turnC * r.z - turnS * r.x); var m = Laid(); float y = p.y, s = m.At(m.a, p.x, p.z), steep = m.At(m.b, p.x, p.z), rock = (Back(y, out int bed) - s) / steep, lid = .8f * (y - kTop - 26 * N(p.x / 900 + o, p.z / 900, 187));
        if (rock < 75 && rock > -110 && lid < 40) { float cut = col[bed][5]; rock -= cut * (RockLayers.Blocks(p, 130, 48, 1.7f, 4, 188, spacing) + RockLayers.Out(p, kBeds, spacing)) + (1 - cut) * 9 * (Ridge(p.x / 70, p.z / 70, 189) - .5f); } else if (rock > 0) rock -= 55;
        if (lid > rock - 30) leaf = Mathf.Clamp01(.55f + 5 * TerrainNoise.Fbm(p.x / 13, p.z / 13, 2, 192) + 2 * TerrainNoise.Fbm(p.x / 160, p.z / 160, 2, 194)) * .8f; else if (bed > 0 && cutSoft(bed)) leaf = .4f * Mathf.Clamp01(3 * TerrainNoise.Fbm(p.x / 26, p.z / 26, 2, 193) - .1f); return Mathf.Max(rock, lid) * kSize;
    }
    // The colour of the bed a height over the level lies in
    public static Color Bed(float y) { Back(y / kSize, out int b); return new Color(col[b][2], col[b][3], col[b][4]); }
    static bool cutSoft(int bed) => col[bed][5] < .5f;
    public override Color Paint(float x, float z, float ground, float land) { x /= kSize; z /= kSize; float own = Own(Mathf.Sqrt(x * x + z * z)), w = TerrainNoise.Fbm(x / 60, z / 60, 3, 190); var c = Color.Lerp(new Color(.34f, .235f, .16f), new Color(.40f, .29f, .20f), .5f + 1.4f * w); c.a = own; return c; }
}
