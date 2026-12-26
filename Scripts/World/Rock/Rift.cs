using System;
using UnityEngine;

// Where two plates part (Thingvellir): the land has split into long slabs that sank between the sides, with open clefts among them, old lava, moss, rubble in the clefts. It runs along local z and closes at its ends
public sealed class Rift : RockForm
{
    static readonly RockLayers.Look kLava = new RockLayers.Look { seed = 41, thick = 5.2f, vary = .9f, reach = .9f, soft = .3f, block = 2.6f, crack = .30f, deep = .8f, bend = 1.2f, dip = new Vector2(.03f, .01f), chip = .3f };
    public override Kind kind => Kind.Rift; const int n = 8; public const float Half = 430, Wide = 250; readonly float o, turnC, turnS; readonly float[] at = new float[n], wide = new float[n], fill = new float[n], top = new float[n + 1], tilt = new float[n + 1];      // clefts: where, half width, how high the rubble in them reaches; slabs between them: height, tilt
    float Rr(int k, float a, float b) => a + (b - a) * Rnd(k, 495);
    readonly float mossy;
    // turn: which way the clefts run, radians from north; mossy 0..1: too cold for it at 0
    public Rift(int seed, float turn, float mossy = 1f) : base(seed)
    {
        this.mossy = mossy; o = 600 * Rnd(1, 496); turnC = Mathf.Cos(turn); turnS = Mathf.Sin(turn); int great = Rnd(2, 495) < .5f ? 0 : n - 1, second = 3 + (int)Rr(3, 0, 1.99f); float x = -150; for (int i = 0; i < n; i++) { x += Rr(10 + i, 24, 50); at[i] = x; wide[i] = i == great ? Rr(4, 6, 8.5f) : i == second ? Rr(5, 2.8f, 4) : Rr(20 + i, .8f, 2.1f); fill[i] = i == great ? 1.5f : i == second ? -17 : -Rr(30 + i, 4, 13); }
        float mid = .5f * (at[0] + at[n - 1]); for (int i = 0; i < n; i++) at[i] -= mid; for (int i = 0; i <= n; i++) { int e = Mathf.Min(i, n - i); top[i] = e == 0 ? Rr(40 + i, 22, 31) : e == 1 ? Rr(40 + i, 9, 16) : e == 2 ? Rr(40 + i, 0, 7) : Rr(40 + i, -2, 1); tilt[i] = Rr(50 + i, -.03f, .05f); if (great == 0 && i == 1) tilt[i] = .14f; if (great == n - 1 && i == n - 1) tilt[i] = -.14f; if (i == 0 || i == n) tilt[i] = 0; }
        reach = 500; high = 48;
    }
    public Rift(int seed) : this(seed, 0) { }
    public override bool Stand(out Vector2 at, out Vector2 to) { at = Floor(-150f, out _); to = Floor(-90f, out _); return true; }
    // On the floor of the great cleft, b m along it: somewhere to stand, and the way it runs
    public Vector2 Floor(float b, out Vector2 way) { int g = 0; for (int i = 1; i < n; i++) if (wide[i] > wide[g]) g = i; float a = Mid(b, g); way = new Vector2(turnS, turnC); return new Vector2(turnC * a + turnS * b, turnC * b - turnS * a); }
    float Whole(float z) => S(Mathf.Clamp01((Half - Mathf.Abs(z)) / 190));      // 1: open; 0: it has closed
    float Mid(float z, int i) => at[i] * Mathf.Lerp(.55f, 1, Whole(z)) + 13 * N(z / 130 + o, 1, 300) + 4 * N(z / 34 + o, i * 3, 301) + 1.8f * N(z / 9 + o, i * 5, 302);
    float HalfWide(float z, int i, float whole) => Mathf.Max(-.4f, wide[i] * (1 + (wide[i] > 5 ? .6f : 1.5f) * N(z / 60 + o, i * 7 + 2, 303)) - (wide[i] < 2 ? .5f * wide[i] : 0) - 9 * (1 - whole));
    // Both outer sides are slopes down to the land there
    float Side(float x, float up) => up * S(Mathf.Clamp01((Wide - Mathf.Abs(x)) / 105));
    struct Column { public object of; public float x, z, a, b, low; public int k; public float left, right, up, cleft, clefts, fill; } [ThreadStatic] static Column t_c;
    Column At(float x, float z)
    {
        if (ReferenceEquals(t_c.of, this) && t_c.x == x && t_c.z == z) return t_c; var c = new Column { of = this, x = x, z = z }; c.a = turnC * x - turnS * z; c.b = turnS * x + turnC * z; float whole = Whole(c.b); c.left = -1e6f; c.right = 1e6f; c.cleft = 1e6f; int k = 0;
        for (int i = 0; i < n; i++) { float m = Mid(c.b, i), h = HalfWide(c.b, i, whole); if (Mathf.Abs(c.a - m) < Mathf.Abs(c.cleft)) { c.cleft = c.a - m; c.clefts = h; c.fill = fill[i] + 1.6f * N(c.b / 18, i + o, 308) + .035f * (c.a - m) * (c.a - m) / Mathf.Max(1, wide[i]); c.fill = Mathf.Min(c.fill, fill[i] + 6); } if (c.a > m) { k = i + 1; c.left = h > -.35f ? m + h : -1e6f; } else { c.right = h > -.35f ? m - h : 1e6f; break; } }
        float mid = k == 0 ? Mid(c.b, 0) : k == n ? Mid(c.b, n - 1) : .5f * (Mid(c.b, k - 1) + Mid(c.b, k)); c.k = k; c.up = whole * Side(c.a, top[k] * (1 + .35f * N(c.b / 150 + o, k * 3, 307)) + tilt[k] * (c.a - mid)) + whole * Mathf.Clamp01((Wide - Mathf.Abs(c.a)) / 60) * (2.2f * N(x / 60 + o, z / 60, 304) + .9f * Mathf.Abs(N(x / 5 + o, z / 5, 306))); t_c = c; return c;
    }
    // Rock everywhere but in the clefts: the ground is the floor of a cleft, and under a slab it lies some metres down, so that its top and sides are rock
    public override float Ground(float x, float z, float land)
    {
        var c = At(x, z); float whole = Whole(c.b) * Mathf.Clamp01((Wide - 20 - Mathf.Abs(c.a)) / 30); if (whole <= 0) return land + c.up; float open = Mathf.Abs(c.cleft) - c.clefts, down = c.clefts < -.3f ? 0 : S(Mathf.Clamp01((9 - open) / 5)); return Mathf.Lerp(land + c.up - 1.6f * S(Mathf.Clamp01(2.5f * whole)), Mathf.Min(land + c.up, land + c.fill), whole * down);
    }
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; var c = At(p.x, p.z); if (Mathf.Abs(c.a) > Wide || Mathf.Abs(c.b) > Half) return 6; float y = p.y - land, whole = Whole(c.b) * Mathf.Clamp01((Wide - 20 - Mathf.Abs(c.a)) / 30), lean = .05f * (c.up - y), side = Mathf.Max(c.left - lean - c.a, c.a - c.right - lean), lid = .85f * (y - c.up), d = side < -1e5f ? lid : Smax(side, lid, .5f), from = side; if (whole < .4f) d = Mathf.Max(d, lid + 8 * (.4f - whole));
        if (d > 5) d -= 2.5f; else if (d > -6) { bool above = lid > side; float flat = above ? .22f : 1, cut = above && from < -4 ? 0 : .75f * RockLayers.Blocks(p, 8, 2.6f, 2.6f, 3, 311, spacing) + RockLayers.Out(p, kLava, spacing) + .35f * RockLayers.Rough(p, 312, spacing); if (above && from < -4) { if (d < 1) d -= .35f * TerrainNoise.Fbm(p.x / 3.4f, p.z / 3.4f, 3, 313); } else { d -= flat * Mathf.Clamp(cut, -2, 1.6f); if (above) d -= .35f * TerrainNoise.Fbm(p.x / 3.4f, p.z / 3.4f, 3, 313); } if (above) leaf = Mathf.Clamp01(.55f + 2.2f * TerrainNoise.Fbm(p.x / 7, p.z / 7, 4, 314)) * Mathf.Clamp01(-from / 1.5f + .2f) * mossy; }
        if (Mathf.Abs(c.cleft) < 20 && spacing < 2.5f && whole > .3f) { float g = p.y - Ground(p.x, p.z, land); if (g < 3) { float s = Mathf.Min(Stones(p, g, 2.4f, .45f, 309), Stones(p, g, .9f, .4f, 310)); if (s < g - .01f && s < d) { d = s; leaf = .35f * mossy; } } } return d;
    }
    public override Color Paint(float x, float z, float ground, float land)
    {
        var c = At(x, z); float w = TerrainNoise.Fbm(x / 7, z / 7, 4, 314), w2 = TerrainNoise.Fbm(x / 45, z / 45, 3, 315); var moss = Color.Lerp(new Color(.21f, .25f, .10f), new Color(.36f, .37f, .19f), .5f + 1.4f * w); var heath = Color.Lerp(new Color(.17f, .20f, .08f), new Color(.30f, .22f, .11f), .5f + 2 * w2); var o1 = Color.Lerp(new Color(.19f, .175f, .16f) * (1 + .5f * w), Color.Lerp(moss, heath, Mathf.Clamp01(.5f + 3 * w2)), mossy); if (ground < land + c.up - 3) o1 = Color.Lerp(new Color(.15f, .14f, .13f), o1, .3f); o1.a = Whole(c.b) * Mathf.Clamp01((Wide - Mathf.Abs(c.a)) / 60); return o1;
    }
}
