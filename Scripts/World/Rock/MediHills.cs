using System;
using System.Collections.Generic;
using UnityEngine;

// The land behind a Mediterranean coast: pale limestone hills with a hard bed standing out as cliffs, terraces people built, red earth below, a gorge cut through. What grows on it comes from the plants
public sealed class MediHills : Tabled, IPlanted
{
    static readonly RockLayers.Look kPale = MediIsland.Beds; public override Kind kind => Kind.MediHills; public override SiteGround Stone => SiteGround.Dolomite; const float R = 1500, kFloor = 34, kBroad = 88, kOver = 48; readonly float ox, oz;
    public MediHills(int seed) : base(seed) { ox = 900 * Rnd(1, 530); oz = -900 * Rnd(2, 530); reach = R; high = 330; }
    float F2(float x, float z, float wave, int oct, int k) => TerrainNoise.Fbm(x / wave + ox, z / wave + oz, oct, (uint)k);
    float Cut(float x) => 330 * F2(x, 0, 700, 2, 420) + 60 * F2(x, 9, 190, 2, 421);        // where the gorge runs
    // Over the floor of its valleys
    float Hills(float x, float z, out float vale)
    {
        float wx = x + 90 * F2(x, z, 420, 2, 422), wz = z + 90 * F2(x, z, 420, 2, 423), a = .5f + 1.25f * F2(wx, wz, 640, 2, 424), broad = 250 * (a - .24f), up = Mathf.Clamp01((a - .28f) / .5f), within = S(Mathf.Clamp01((R - 130 - Mathf.Sqrt(x * x + z * z)) / 400)); for (int o = 0; o < 4; o++) { float r = 1 - 2.4f * Mathf.Abs(F2(wx, wz, 270 * Mathf.Pow(.5f, o), 1, 426 + o)); a += .15f * Mathf.Pow(.5f, o) * up * r; }
        float h = 250 * (a - .30f), floor = kFloor + 14 * F2(x, z, 600, 2, 431); h = Mathf.Lerp(floor - 30, h, within); vale = Mathf.Clamp01(1 - (h - floor) / 24); h = floor + 15 * Mathf.Log(1 + Mathf.Exp(Mathf.Clamp((h - floor) / 15, -20, 30))) + 6; if (h > kBroad) h = kBroad + kOver * (1 - Mathf.Exp((kBroad - h) / kOver));      // broad backs, no peaks: these are hills
        // hard beds: the slope runs up to their foot and goes on above them
        float bed = h + .07f * x + 26 * F2(x, z, 500, 2, 432); for (int k = 0; k < 3; k++) { float at = 98 + 52 * k, J = Mathf.Clamp((k == 1 ? 30 : 17) * (.35f + 3.2f * F2(x, z, 260, 3, 433 + k)), 0, 28); h += within * J * S(Mathf.Clamp01((bed - at) / 3.2f)) * S(Mathf.Clamp01((broad - at + 62) / 24)); }      // only where the hill itself is broad there: a small summit would become a tower
        // rolling land under the great hills: long gentle slopes with small broken cliffs along them. Part of the valley floor stays flat, for the fields
        float low = within * (1 - S(Mathf.Clamp01((h - 62) / 40))) * S(Mathf.Clamp01(.85f + 2.6f * F2(x, z, 560, 2, 470))), roll = 58 * low * S(Mathf.Clamp01(.5f + 1.9f * F2(wx, wz, 290, 2, 471))); h += roll; vale *= 1 - .9f * Mathf.Clamp01(roll / 9); float ledge = h + .04f * z + 7 * F2(x, z, 130, 2, 472);
        for (int k = 0; k < 5; k++) h += low * Mathf.Clamp(8 * (.4f + 3.2f * F2(x, z, 150, 3, 473 + k)), 0, 9) * S(Mathf.Clamp01((ledge - 50 - 10 * k) / 1.1f));
        // the gorge: walls in two flights with a ledge between; it widens and narrows, and closes where the hills end
        float q = Mathf.Abs(z - Cut(x)) + 16 * F2(x, z, 95, 3, 437), deep = Mathf.Clamp(h + 8, 0, 420), wd = 1 + .5f * F2(x, 5, 300, 2, 461), q1 = 24 * wd, q2 = (74 + 60 * F2(x, z, 210, 2, 438)) * wd, q3 = q2 + 34 + 60 * Mathf.Max(0, F2(x, z, 170, 2, 462)), lip = Mathf.Clamp(.34f + .35f * F2(x, z, 230, 2, 463), .16f, .5f), wall = lip * S(Mathf.Clamp01((q - q1) / 9)) + .24f * Mathf.Pow(Mathf.Clamp01((q - q1 - 6) / Mathf.Max(12, q2 - q1)), 1.5f) + (.50f - lip * .5f) * S(Mathf.Clamp01((q - q2) / 9)) + (.26f - lip * .5f) * S(Mathf.Clamp01((q - q3) / 9)); if (q < q3 + 12) { h = Mathf.Lerp(h, Mathf.Min(h, -8 + deep * wall), within); vale *= Mathf.Lerp(1, Mathf.Clamp01((q - q3) / 12), within); }
        return h - kFloor;
    }
    protected override Map Lay() { var m = new Map { n = 1200, cell = 2 * R / 1199f, from = -R }; int n = m.n; m.a = new float[n * n]; m.b = new float[n * n]; m.c = new float[n * n]; Rows(n, j => { for (int i = 0; i < n; i++) m.a[j * n + i] = Hills(m.from + i * m.cell, m.from + j * m.cell, out m.c[j * n + i]); }); Slopes(m, m.a, m.b, 0); return m; }
    // On a slope half way up, with the most cliffs and terraces in sight
    public override bool Stand(out Vector2 at, out Vector2 to)
    {
        var m = Laid(); at = to = default; float best = -1; for (int i = 0; i < 400; i++)
        {
            float x = -900 + 1800 * (i * .7548777f % 1), z = -900 + 1800 * (i * .5698403f % 1), y = m.At(m.a, x, z) + 10; if (y < 60 || y > 170 || m.At(m.b, x, z) > .5f) continue; for (int k = 0; k < 8; k++) { float an = k * .785f, c = Mathf.Cos(an), s = Mathf.Sin(an), sc = 0, up = -9; for (float d = 30; d < 800; d += 25) { float h = m.At(m.a, x + d * c, z + d * s), sl = (h - y) / d; if (sl <= up) continue; up = sl; sc += (m.At(m.b, x + d * c, z + d * s) > 1 ? 2.5f : 1) + 2 * Farm(x + d * c, z + d * s, out _); } sc -= 40 * Mathf.Abs(up - .05f); if (sc > best) { best = sc; at = new Vector2(x, z); to = at + new Vector2(c, s) * 200; } }
        }
        return best > 0;
    }
    // ---- where people live. All they have made lies round their hamlets: olives on terraces, and round most of them fields. Some of this land has none and is wild
    public struct Hamlet { public Vector2 at; public float reach, yard; public bool fields; public uint seed; public int huts; }
    readonly object _settling = new object(); Hamlet[] _hamlets; public Hamlet[] Hamlets { get { var o = _hamlets; if (o != null) return o; lock (_settling) return _hamlets ??= Settle(); } }
    static float Lot(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);
    // On gentle ground, where valley floor for the fields and slopes for the olives are both near
    Hamlet[] Settle()
    {
        uint own = TerrainNoise.Hash(unchecked((uint)seed), 77u, 12u); float r = Lot(own, 1, 1); int want = r < .25f ? 0 : r < .62f ? 1 : 2; var o = new List<Hamlet>(); if (want == 0) return o.ToArray(); var tries = new List<(float fit, Vector2 at)>();
        for (uint k = 0; k < 160; k++)
        {
            float a = 6.2832f * Lot(own, k, 2), d = 980 * Mathf.Sqrt(Lot(own, k, 3)), x = d * Mathf.Cos(a), z = d * Mathf.Sin(a), h = Hills(x, z, out _); if (h + kFloor < 12) continue; float low = h, high = h; for (int i = 0; i < 8; i++) { float q = Hills(x + 38 * Mathf.Cos(i * .7854f), z + 38 * Mathf.Sin(i * .7854f), out _); low = Mathf.Min(low, q); high = Mathf.Max(high, q); } if (high - low > 13) continue;
            int flat = 0, slope = 0; for (int i = 0; i < 20; i++) { float b = i * 2.4f, e = 90 + 17 * i, u = x + e * Mathf.Cos(b), v = z + e * Mathf.Sin(b), y = Hills(u, v, out float vale), g = new Vector2(Hills(u + 5, v, out _) - y, Hills(u, v + 5, out _) - y).magnitude / 5; if (g < .2f && vale > .25f) flat++; else if (g > .12f && g < .58f) slope++; } tries.Add((Mathf.Min(flat, 7) + Mathf.Min(slope, 7) - .4f * (high - low), new Vector2(x, z)));
        }
        tries.Sort((a, b) => a.fit != b.fit ? b.fit.CompareTo(a.fit) : a.at.x.CompareTo(b.at.x)); foreach (var (_, at) in tries) { if (o.Count == want) break; if (o.Exists(p => (p.at - at).sqrMagnitude < 850f * 850f)) continue; uint s = TerrainNoise.Hash(own, (uint)o.Count, 5u); int huts = 11 + (int)(12 * Lot(s, 1, 6)); o.Add(new Hamlet { at = at, seed = s, huts = huts, yard = StoneVillage.Wide(huts), reach = 330 + 230 * Lot(s, 2, 6), fields = Lot(s, 3, 6) < .7f }); } return o.ToArray();
    }
    // How much people have made of a place: olives and terraces; fields
    float Farm(float x, float z, out float fields)
    {
        float o = 0; fields = 0; foreach (var q in Hamlets) { float dx = x - q.at.x, dz = z - q.at.y, d = Mathf.Sqrt(dx * dx + dz * dz); if (d > 1.5f * q.reach) continue; float a = S(Mathf.Clamp01((q.reach * (1 + 1.1f * F2(x, z, 330, 2, 481)) - d) / 70)) * S(Mathf.Clamp01((d - q.yard - 4) / 12)); o = Mathf.Max(o, a); if (q.fields) fields = Mathf.Max(fields, a); } return o;
    }
    // The flat floor of a valley; where nobody works it scrub has come back over half of it
    float Vale(Map m, float x, float z) { float v = m.At(m.c, x, z); return v <= 0 ? 0 : v * Mathf.Lerp(.45f, 1, Farm(x, z, out _)); }

    public enum Crop { Wheat, Barley, Ploughed, Young, Stubble }
    public struct Plot { public float share, edge, fx, fz; public Crop crop; public uint key; public bool walled; }      // edge: m to its border; fx, fz: where in it, 0..1; walled: the border next to here has a wall, not a hedge
    public const float kLong = 62, kWide = 41, kThick = .62f, kTall = 1.02f; const float kStep = 2.3f, kTurnC = .92106f, kTurnS = .38942f;
    void Grid(float x, float z, out float fx, out float fz) { fx = (x * kTurnC + z * kTurnS) / kLong + .3f * F2(x, z, 200, 1, 458); fz = (z * kTurnC - x * kTurnS) / kWide + .3f * F2(x, z, 200, 1, 459); }
    // The place where the fields' own grid has a point
    public Vector2 Place(float fx, float fz) { float x = 0, z = 0; for (int i = 0; i < 7; i++) { float a = kLong * (fx - .3f * F2(x, z, 200, 1, 458)), b = kWide * (fz - .3f * F2(x, z, 200, 1, 459)); x = a * kTurnC - b * kTurnS; z = a * kTurnS + b * kTurnC; } return new Vector2(x, z); }
    public void GridAt(float x, float z, out float fx, out float fz) => Grid(x, z, out fx, out fz);
    // A border: the one before field i, j along (up: across) the grid. Four of five have a wall, with a gap to go through somewhere, a share of its length
    public bool Border(int i, int j, bool up, out float gap) { uint k = TerrainNoise.Hash(unchecked((uint)(i + 900)), unchecked((uint)(j + 900)), unchecked((uint)((up ? 482 : 483) + seed))); gap = .2f + .6f * ((k >> 8 & 255) / 255f); return (k & 255) < 205; }
    bool Field(float x, float z, Map m, float h, float g, float v, float ten, out Plot o)
    {
        o = default; Farm(x, z, out float on); if (on <= 0) return false; o.share = Mathf.Clamp01((v - .12f) * 6) * Mathf.Clamp01((.24f - g) / .06f) * Mathf.Clamp01((h + kFloor - 4) / 3) * Mathf.Clamp01((R - 380 - Mathf.Sqrt(x * x + z * z)) / 160) * (1 - ten) * on; if (o.share <= 0) return false;
        Grid(x, z, out float fx, out float fz); int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fz); fx -= i; fz -= j; o.fx = fx; o.fz = fz; o.key = TerrainNoise.Hash(unchecked((uint)(i + 900)), unchecked((uint)(j + 900)), unchecked((uint)(460 + seed))); float r = (o.key & 255) / 255f; o.crop = r < .34f ? ((o.key >> 10 & 3) == 0 ? Crop.Barley : Crop.Wheat) : r < .55f ? Crop.Ploughed : r < .80f ? Crop.Young : Crop.Stubble;
        float a = Mathf.Min(fx, 1 - fx) * kLong, b = Mathf.Min(fz, 1 - fz) * kWide; o.edge = Mathf.Min(a, b); o.walled = a < b ? Border(fx < .5f ? i : i + 1, j, true, out _) : Border(i, fz < .5f ? j : j + 1, false, out _); return true;
    }
    // Where people have cleared the stones away: in their fields and groves, or else they would be in the plough's way
    public bool Cleared(float x, float z) => Farm(x, z, out _) > .35f;
    public bool PlotAt(float x, float z, out Plot o) { var m = Laid(); float h = m.At(m.a, x, z), g = m.At(m.b, x, z); return Field(x, z, m, h, g, Vale(m, x, z), Tended(x, z, g, h), out o); }
    // The dry stone walls of the fields and the terraces: m from the middle of the nearest one and from where to where it stands there (over the level). False: none near
    public bool Wall(float x, float z, out float off, out float foot, out float top)
    {
        off = 99; foot = top = 0; if (Farm(x, z, out _) <= .02f) return false; var m = Laid(); float h = m.At(m.a, x, z), g = m.At(m.b, x, z), t = Tended(x, z, g, h), rag = TerrainNoise.Fbm(x * .35f, z * .35f, 3, 77);
        if (t > .55f && g > .11f)      // what holds a terrace: its face stands before the step of the ground
        {
            float far = S(t) * Path(x, z), f = (h + 1.2f * F2(x, z, 60, 2, 441)) / kStep; int k = Mathf.FloorToInt(f); f -= k; if (far < .7f || f < .5f) return false; float now = h + 1.2f * F2(x, z, 60, 2, 441), rise = new Vector2(m.At(m.a, x + 2.5f, z) + 1.2f * F2(x + 2.5f, z, 60, 2, 441) - now, m.At(m.a, x, z + 2.5f) + 1.2f * F2(x, z + 2.5f, 60, 2, 441) - now).magnitude / 2.5f; if (rise < .1f) return false; off = Mathf.Abs(f - .89f) * kStep / rise; float full = k * kStep - 1.2f * F2(x, z, 60, 2, 441); foot = full + .63f; top = full + 2.36f + .25f * rag; float dig = (1 - far) * 1.6f; foot += dig * .5f; top -= dig * .5f; return off < 3;
        }
        if (!Field(x, z, m, h, g, Vale(m, x, z), t, out var o) || o.share < .3f) return false; Grid(x, z, out float fx, out float fz); int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fz); fx -= i; fz -= j;
        for (int k = 0; k < 4; k++) { bool up = k < 2; float a = (up ? (k == 0 ? fx : 1 - fx) * kLong : (k == 2 ? fz : 1 - fz) * kWide); if (a > 3 || !Border(up ? i + k : i, up ? j : j + k - 2, up, out float gap)) continue; float along = Mathf.Abs((up ? fz : fx) - gap) * (up ? kWide : kLong) - 1.5f; if (along < 0) a = Mathf.Sqrt(a * a + along * along) + kThick; off = Mathf.Min(off, a); } if (off > 3) return false; foot = Ground(x, z, 0); top = foot + kTall * (1 + .35f * rag) * Mathf.Clamp01((o.share - .3f) / .3f); return true;
    }
    // Whether a hut can stand there: worked land, not steep, clear of the walls
    public bool Room(float x, float z) { if (x * x + z * z > (R - 300) * (R - 300)) return false; float h = Hills(x, z, out _), g = new Vector2(Hills(x + 4, z, out _) - h, Hills(x, z + 4, out _) - h).magnitude / 4; if (g > .3f || h + kFloor < 6 || Farm(x, z, out _) < .6f) return false; Grid(x, z, out float fx, out float fz); fx -= Mathf.Floor(fx); fz -= Mathf.Floor(fz); return Mathf.Min(fx, 1 - fx) * kLong > 5 && Mathf.Min(fz, 1 - fz) * kWide > 5; }
    // Metres into the stone, about; y: over the level
    public static float InWall(float off, float foot, float top, float y) => Mathf.Min(.5f * kThick * (1.25f - .4f * Mathf.Clamp01((y - foot) / Mathf.Max(.3f, top - foot))) - off, Mathf.Min(top - y, y - foot + .25f));
    // Every 40 m or so the terraces break off for a way up
    float Path(float x, float z) => S(Mathf.Clamp01((Mathf.Abs(F2(x, z, 90, 1, 480)) - .02f) / .04f));
    float Tended(float x, float z, float g, float h) { float o = Slope(x, z, g, h); return o <= 0 ? 0 : o * Farm(x, z, out _); }
    float Slope(float x, float z, float g, float h) => Mathf.Clamp01((g - .10f) / .05f) * Mathf.Clamp01((.60f - g) / .08f) * Mathf.Clamp01(5 * F2(x, z, 260, 2, 440) + .85f) * Mathf.Clamp01((h + kFloor - 8) / 8);
    float Terraced(float x, float z, float h, float g, float t) { const float step = kStep; t *= Path(x, z); float u = (h + 1.2f * F2(x, z, 60, 2, 441)) / step; int k = Mathf.FloorToInt(u); float f = u - k, up = Mathf.Clamp01((f - .86f) / Mathf.Clamp(.35f * g, .03f, .12f)); return Mathf.Lerp(h, h + (up - f + .28f * f * (1 - up)) * step * .9f, t); }
    public enum Plant { None, Olive, Oak }
    // Whether its own plants stand here, instead of those the world's old ground would have. Its ground is wholly its own there
    public static bool Plants(float x, float z) => x * x + z * z < (R - 280f) * (R - 280f);
    public bool Self(float x, float z) => Plants(x, z); public float Foot(float x, float z) => Ground(x, z, 0f);
    // The tree at a place, if any: olives in groves on the terraces, small evergreen oaks in clumps on the wild land and alone between the fields, nothing on rock. u, v: chance, 0..1
    public Plant Tree(float x, float z, float u, float v, out float tall)
    {
        var m = Laid(); float h = m.At(m.a, x, z), g = m.At(m.b, x, z), t = Tended(x, z, g, h); tall = 4.4f + 2 * v; if (h + kFloor < 3 || g > .7f) return Plant.None; if (t > .6f) { float f = (h + 1.2f * F2(x, z, 60, 2, 441)) / kStep; return u < .84f && f - Mathf.Floor(f) < .74f ? Plant.Olive : Plant.None; }      // not in the wall if (t >= .5f) return Plant.None;
        tall = 6 + 5 * v; float vale = Vale(m, x, z); if (vale > .12f && Field(x, z, m, h, g, vale, t, out var q) && q.share > .15f) return u < .012f && q.edge < 5 && q.edge > 1.5f ? Plant.Oak : Plant.None; if (u < .035f && vale > .15f) return Plant.Oak; float wood = F2(x, z, 170, 3, 450) + .18f; return wood > .12f && u < 2.2f * wood ? Plant.Oak : Plant.None;
    }
    // The low scrub on everything wild, waist to twice as high: without it the hills read as mountains
    public bool Bush(float x, float z, float u, float v, out float tall)
    {
        tall = 1.1f + 1.6f * v; var m = Laid(); float h = m.At(m.a, x, z), g = m.At(m.b, x, z); return h + kFloor >= 3 && g < 1.1f && u < .85f * Mathf.Clamp01(.75f + 1.8f * F2(x, z, 75, 3, 452)) * (1 - Vale(m, x, z)) && Tended(x, z, g, h) < .4f;
    }
    static float Own(float x, float z) => S(Mathf.Clamp01((R - 15 - Mathf.Sqrt(x * x + z * z)) / 260));
    static float Steep(float g) => Mathf.Clamp01((g - .75f) / .7f);
    // Where it is steep the ground lies some way in, and the rock before it is the wall
    public override float Ground(float x, float z, float land)
    {
        float own = Own(x, z); if (own <= 0) return land; var m = Laid(); float h = m.At(m.a, x, z), g = m.At(m.b, x, z), t = Tended(x, z, g, h); if (t > .02f) h = Terraced(x, z, h, g, S(t)); h = Mathf.Max(h - 3.5f * Steep(g) * Mathf.Sqrt(1 + g * g) * S(own), 1.5f - level); return Mathf.Lerp(land, h, own);
    }
    const float kStone = -0.0625f;      // for the shader: a boulder, bare on top as well. The cliffs have grass where they are flat
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; float own = Own(p.x, p.z); if (own < .3f) return 8; var m = Laid(); float h = m.At(m.a, p.x, p.z), g = m.At(m.b, p.x, p.z), top = Mathf.Lerp(land, h, own); if (p.y - top > 40) return .5f * (p.y - top - 14); float lie = Mathf.Min(g, 2.5f), o = (p.y - top) / Mathf.Sqrt(1 + lie * lie) * .85f, steep = Steep(g); if (steep <= 0) o = Mathf.Max(o + 1.5f, .3f) + 4 * Mathf.Clamp01(.75f - g); else if (o < 9 && o > -9) o -= steep * Mathf.Clamp(.7f * RockLayers.Blocks(p, 22, 8, 2.2f, 4, 442, spacing) + RockLayers.Out(p, kPale, spacing) + .4f * RockLayers.Rough(p, 443, spacing), -2.5f, 2.2f) - 1.5f * (1 - steep);      // the slope is taken as no steeper than it is: more, and its roughness would hang in the air over the cliff
        leaf = steep > 0 && o < 3 ? Mathf.Clamp01(1.15f - 1.7f * steep + 1.6f * F2(p.x, p.z, 40, 3, 452)) : 0;
        if (spacing < 3 && p.y - top < 5 && g < 1) { float rub = Mathf.Clamp01(3 * F2(p.x, p.z, 45, 3, 444) + .3f) * (1 - Vale(m, p.x, p.z)) * (1 - Mathf.Clamp01(3 * Farm(p.x, p.z, out _))) * (1 - Mathf.Clamp01(2 * Tended(p.x, p.z, g, h))); if (rub > 0) { float s = Mathf.Min(Stones(p, p.y - top, 4.6f, .30f * rub, 445), Stones(p, p.y - top, 1.7f, .5f * rub, 446)); if (s < o) { o = s; leaf = kStone; } } } return o;
    }
    // Darker than the rock and with the plants' own shade in it: they are only drawn near by, and from afar the hills must not go bald where they end
    public override Color Paint(float x, float z, float ground, float land)
    {
        float own = Own(x, z); if (own <= 0) return default; var m = Laid(); float h = m.At(m.a, x, z), g = m.At(m.b, x, z), v = Vale(m, x, z), w = TerrainNoise.Fbm(x / 7, z / 7, 4, 454), w2 = F2(x, z, 60, 3, 455), ten = Tended(x, z, g, h), wild = (1 - v) * (1 - ten);
        var dry = Color.Lerp(new Color(.29f, .235f, .125f), new Color(.19f, .18f, .08f), .5f + 2 * w2 + w); var red = new Color(.27f, .125f, .06f) * (1 + .5f * w); var c = Color.Lerp(dry, new Color(.33f, .30f, .245f), Mathf.Clamp01(-.05f + 2.4f * w + 1.2f * (g - .3f)) * (1 - v));
        c = Color.Lerp(c, new Color(.075f, .092f, .036f), .8f * Mathf.Clamp01(.45f + 1.8f * F2(x, z, 75, 3, 452) + 1.2f * w) * wild * Mathf.Clamp01((1.3f - g) / .4f)); float wood = F2(x, z, 170, 3, 450) + .18f; c = Color.Lerp(c, new Color(.045f, .062f, .022f), .75f * Mathf.Clamp01((wood - .10f) * 8) * wild * Mathf.Clamp01((.8f - g) / .2f));
        if (ten > 0)      // red earth and grey-green olives, with the dry walls of the terraces across the slope
        {
            var grove = Color.Lerp(Color.Lerp(red, dry, .4f + w2), new Color(.115f, .13f, .075f), Mathf.Clamp01(.42f + 1.5f * w)); float u = (h + 1.2f * F2(x, z, 60, 2, 441)) / 2.3f, up = u - Mathf.Floor(u), wall = Mathf.Clamp01((up - .78f) / .06f) * Mathf.Clamp01((g - .10f) / .05f) * Mathf.Clamp01((.62f - g) / .15f); c = Color.Lerp(c, Color.Lerp(grove, new Color(.36f, .325f, .26f), .7f * wall), .92f * ten);
        }
        if (Field(x, z, m, h, g, v, ten, out var q))      // fields on the valley floor, each its own crop, ploughed its own way, a dry wall or a green hedge between
        {
            var f = q.crop == Crop.Wheat || q.crop == Crop.Barley ? new Color(.43f, .31f, .11f) : q.crop == Crop.Ploughed ? red * 1.15f : q.crop == Crop.Young ? new Color(.13f, .20f, .045f) : new Color(.24f, .23f, .085f);
            float row = (q.key & 256) == 0 ? q.fx * kLong : q.fz * kWide; row = Mathf.Abs(row / 3.2f - Mathf.Floor(row / 3.2f) - .5f) * 2; f *= 1 + .25f * w + .22f * (row - .5f); f = Color.Lerp(q.walled ? new Color(.30f, .27f, .20f) : new Color(.07f, .09f, .03f), f, Mathf.Clamp01((q.edge - .5f + (q.walled ? 1 : 3) * w) / (q.walled ? .5f : 1.2f))); c = Color.Lerp(c, f, .95f * q.share);
        }
        c.a = own; return c;
    }
}
