using System;
using System.Collections.Generic;
using UnityEngine;

// A Mediterranean island, of two kinds: a tableland with cliffs round it and one or two slopes that run down through them to the shore, or (Tipped) the whole of it leaning, one side cliffs and the other low. And the small ones (Small): low, no cliffs to speak of, boulders round them. Pale limestone, stacks and arches off its cliffs, now and then a sea cave
public sealed class MediIsland : SeaRock, IPlanted
{
    public static readonly RockLayers.Look Beds = new RockLayers.Look { seed = 32, thick = 3.4f, vary = .95f, reach = 1.1f, soft = .3f, block = 9, crack = .45f, deep = 1.3f, bend = .8f, dip = new Vector2(.26f, .10f), chip = .5f };
    public override Kind kind => Kind.MediIsland;
    readonly int seedAt; float hiX, hiZ, isR; float[][] ramps = new float[0][],  medT, medR; float[][] holes = new float[0][];
    public const int kSmall = 1 << 20; public bool Small => seed >= kSmall;       // a mark in the seed: those of the world are below it
    public bool Tipped => !Small && ramps.Length == 0; public float Radius => isR; public int Caves => holes.Length; public int Stacks => medT.Length;
    // the greatest cave's mouth and the way in; false: none
    public bool Cave(out Vector2 mouth, out Vector2 way, out float wide) { mouth = way = default; wide = 0; foreach (var o in holes) if (o[4] > wide) { wide = o[4]; mouth = new Vector2(o[0], o[1]); way = new Vector2(o[2], o[3]); } return wide > 0; }
    public MediIsland(int seed) : base(seed) { seedAt = seed >= 0 && seed < 1000 ? seed : (int)(TerrainNoise.Hash(unchecked((uint)seed), 5u, 417u) % 1000u);      /* small: it is added to places in the noises, and a float has no room for both */ kMedi = true; Place(); PlaceGiants(); high = 0; foreach (var o in giants) high = Mathf.Max(high, o[1] + o[3]); float far = 0; foreach (var t in medT) { high = Mathf.Max(high, t[4]); far = Mathf.Max(far, Mathf.Sqrt(t[0] * t[0] + t[1] * t[1]) + 40); }
        for (int k = 0; k < 24; k++) { float a = k * .2618f, c = Mathf.Cos(a), v = Mathf.Sin(a), l = 0; for (float r = 0; r < 3 * isR; r += 8) { float e = IsleIn(r * c, r * v); if (e > 0) { l = r; high = Mathf.Max(high, IsleTop(r * c, r * v, e, High(r * c, r * v))); } } far = Mathf.Max(far, l); } reach = far + Shelf + 30; high += 12; }
    float Shelf => Small ? 65 : 110;     // m over which its foot goes down into the bed of the sea
    // Its low shore: 1 fallen rock, 0 sand; mostly rock
    float Rocky(float x, float z) => Mathf.Clamp01(.75f + 4 * TerrainNoise.Fbm(x / 95 + seedAt, z / 95, 2, 416));
    float IsleIn(float x, float z) => Small ? isR - Mathf.Sqrt(x * x + z * z) + .9f * isR * TerrainNoise.Fbm(x / isR + seedAt * 7, z / isR, 3, 410) + 9 * TerrainNoise.Fbm(x / 22 + seedAt * 5, z / 22, 3, 411) : isR - Mathf.Sqrt(x * x + z * z) + .42f * isR * 2 * TerrainNoise.Fbm(x / 170 + seedAt * 7, z / 170, 3, 410) + 20 * TerrainNoise.Fbm(x / 38 + seedAt * 5, z / 38, 3, 411);
    // 1 where it ends in cliffs, 0 on a slope down to the shore (ramps: which way x, z, half width; wider towards the sea)
    float High(float x, float z)
    {
        if (Small) return S(Mathf.Clamp01(.35f + 2.2f * TerrainNoise.Fbm(x / 60 + seedAt * 3, z / 60, 2, 412)));
        if (Tipped) return S(Mathf.Clamp01(.66f + .8f * (x * hiX + z * hiZ) / isR + .6f * TerrainNoise.Fbm(x / 120 + seedAt * 3, z / 120, 2, 412)));
        float w = 0, n = 0; bool any = false; foreach (var o in ramps) { float along = x * o[0] + z * o[1], across = Mathf.Abs(x * o[1] - z * o[0]); if (along < -20 || across > o[2] + .22f * along + 70) continue; if (!any) { n = 60 * TerrainNoise.Fbm(x / 75 + seedAt * 3, z / 75, 3, 412); any = true; }
            w = Mathf.Max(w, S(Mathf.Clamp01((o[2] + .22f * along - across + n) / 22 + .5f)) * S(Mathf.Clamp01((along + 20) / 60))); } return 1 - w;
    }
    float IsleTop(float x, float z, float e, float hi) 
    {
        if (Small) { float dome = .5f + isR * (.13f + .10f * Rnd(10, 400)) * (1 - Mathf.Exp(-Mathf.Max(0, e - 6) / (.42f * isR))) + 3.5f * TerrainNoise.Fbm(x / 26 + seedAt, z / 26, 3, 414) * Mathf.Clamp01((e - 6) / 14); return Mathf.Max(.4f, dome) + 3 * hi * Mathf.Clamp01((e + 2) / 5); }      /* where hi: a low step of rock at the water */
        float table = isR * ((Tipped ? .10f : .21f) + (Tipped ? .48f : .37f) * Mathf.Clamp(.5f + .5f * (x * hiX + z * hiZ) / isR, 0, 1.1f) + .16f * TerrainNoise.Fbm(x / 90 + seedAt, z / 90, 3, 414)) + .09f * Mathf.Max(0, e); if (hi >= 1) return table;
        if (Tipped) return Mathf.Lerp(.5f + .20f * Mathf.Max(0, e - 15) + 5 * TerrainNoise.Fbm(x / 40, z / 40, 3, 413) * Mathf.Clamp01((e - 15) / 30), table, hi);
        return Mathf.Lerp(Smin(.5f + .34f * Mathf.Max(0, e - 15) + 5 * TerrainNoise.Fbm(x / 40, z / 40, 3, 413) * Mathf.Clamp01((e - 15) / 30), table, 8), table, hi);
    }
    // 0..1: how much of a wall the side of a slope is there, where it cuts through the tableland
    float Wall(float x, float z) { if (ramps.Length == 0) return 0; float hi = High(x, z); if (hi < .04f || hi > .96f) return 0; float T(float X, float Z) => IsleTop(X, Z, IsleIn(X, Z), High(X, Z)); float t = T(x, z), a = (T(x + 3, z) - t) / 3, b = (T(x, z + 3) - t) / 3; return S(Mathf.Clamp01((Mathf.Sqrt(a * a + b * b) - .8f) / .4f)); }
    void Place() { if (Small) { isR = 34 + 40 * Rnd(1, 400) * Rnd(2, 400) + 6 * Rnd(3, 400); medT = medR = new float[0][]; return; } isR = Rr(1, 135, 200); float an = Rr(2, 0, 6.283f); hiX = Mathf.Cos(an); hiZ = Mathf.Sin(an); float down = an + 3.1416f + Rr(3, -.8f, .8f), other = down + (Rnd(4, 400) < .5f ? -1 : 1) * Rr(5, 1.3f, 1.9f); ramps = Rnd(9, 400) < .4f ? new float[0][] : Rnd(6, 400) < .55f ? new[] { new[] { Mathf.Cos(down), Mathf.Sin(down), Rr(7, .20f, .36f) * isR }, new[] { Mathf.Cos(other), Mathf.Sin(other), Rr(8, .10f, .20f) * isR } } : new[] { new[] { Mathf.Cos(down), Mathf.Sin(down), Rr(7, .22f, .42f) * isR } }; var t = new List<float[]>(); var arcs = new List<float[]>(); for (int k = 20; k < 900 && t.Count < 6; k += 4) { float a = an + Rr(k, -1.35f, 1.35f), q = Rr(k + 1, 7, 15), l = Rr(k + 2, .7f, 1.7f) * isR, x = l * Mathf.Cos(a), z = l * Mathf.Sin(a), e = -IsleIn(x, z); if (e < q + 11 || e > q + 40 || High(x, z) < .55f) continue; bool free = true; foreach (var o in t) free &= (o[0] - x) * (o[0] - x) + (o[1] - z) * (o[1] - z) > 48 * 48; if (!free) continue; float ix = x, iz = z, gone = 0; while (IsleIn(ix, iz) < 9 && gone < 90) { ix -= Mathf.Cos(a); iz -= Mathf.Sin(a); gone++; } float T = IsleTop(ix, iz, 9, High(ix, iz)), H = T * Rr(k + 3, .45f, .85f); t.Add(new[]{ x, z, q, q * Rr(k + 3, .8f, 1.3f), H });
   if (gone < q + 38 && arcs.Count < 2) { float h = H * .72f, th = Mathf.Clamp(.13f * h, 3.6f, 6.5f); arcs.Add(new[]{ ix, h * 1.15f, iz, (ix + x) / 2 - Mathf.Sin(a) * Rr(k + 1, -6, 6), h * 1.25f, (iz + z) / 2 + Mathf.Cos(a) * Rr(k + 1, -6, 6), x, h * .9f, z, th, th }); } } medT = t.ToArray(); medR = arcs.ToArray();  PlaceHoles(); }
    // Sea caves in the high side: mouth x, z, way in x, z, half width, height, length, which. The sea runs straight in; the floor rises to a little beach or stays under
    void PlaceHoles() { holes = new float[0][]; var l = new List<float[]>(); float an = Mathf.Atan2(hiZ, hiX); int want = (int)Rr(900, 0, 3.99f); 
   for (int k = 904; k < 1700 && l.Count < want; k += 8) { float a = an + Rr(k, -1.3f, 1.3f), c = Mathf.Cos(a), v = Mathf.Sin(a), at = 2.2f * isR; while (at > 20 && IsleIn(at * c, at * v) < 0) at -= 1; float x = at * c, z = at * v, big = Rnd(k + 1, 400); big *= big; if (l.Count == 0 && k < 1300) big = Mathf.Max(big, .75f); float w = 4 + 8 * big + 1.5f * Rnd(k + 2, 400), h = Mathf.Min(w * Rr(k + 3, 1.2f, 2.3f), 24), len = w * Rr(k + 4, 2.6f, 4.2f) + 8; 
   float gx = IsleIn(x + 6, z) - IsleIn(x - 6, z), gz = IsleIn(x, z + 6) - IsleIn(x, z - 6), g = Mathf.Sqrt(gx * gx + gz * gz) + 1e-4f; gx /= g; gz /= g; float t = Rr(k + 5, -.45f, .45f), dx = gx * Mathf.Cos(t) - gz * Mathf.Sin(t), dz = gx * Mathf.Sin(t) + gz * Mathf.Cos(t);
   bool ok = High(x, z) > .62f; for (int i = 1; i <= 4 && ok; i++) { float X = x + dx * len * i / 4, Z = z + dz * len * i / 4, e = IsleIn(X, Z); ok = e > .5f * len * i / 4 && IsleTop(X, Z, e, High(X, Z)) > h + 12; } 
   foreach (var o in medT) ok &= (o[0] - x) * (o[0] - x) + (o[1] - z) * (o[1] - z) > (o[2] + w + 12) * (o[2] + w + 12); foreach (var o in l) ok &= (o[0] - x) * (o[0] - x) + (o[1] - z) * (o[1] - z) > 55 * 55; if (!ok) continue; var one = new[]{ x, z, dx, dz, w, h, len, k }; if (HoleFits(one)) { l.Add(one); holes = l.ToArray(); } } holes = l.ToArray(); }
    // Great boulders in the shallows off its low shores, lying on the bed with their heads out of the water: middle x, y, z, half length, turn, tilt
    float[][] giants = new float[0][]; public IReadOnlyList<float[]> Giants => giants;
    void PlaceGiants()
    {
        var l = new List<float[]>(); int want = Small ? (int)Rr(1800, 7, 17) : (int)Rr(1800, 5, 13); for (int k = 1804; k < 3400 && l.Count < want; k += 8)
        {
            float a = Rr(k, 0, 6.2832f), c = Mathf.Cos(a), v = Mathf.Sin(a), at = 2.4f * isR; while (at > 10 && IsleIn(at * c, at * v) < 0) at -= 1; if (!Small && High(at * c, at * v) > .5f) continue;
            float big = Rnd(k + 1, 400), r = 4 + 8.5f * Mathf.Pow(big, 1.6f), off = at + r * .5f + 26 * Mathf.Pow(Rnd(k + 2, 400), 1.4f), x = off * c, z = off * v, e = IsleIn(x, z); if (e > -1 || e < -24) continue; float bed = Ground(x, z, -60), top = Mathf.Min(r * Rr(k + 3, .45f, 1.1f), bed + 1.25f * r); if (top < 1.2f + .25f * r) continue;
            bool free = true; foreach (var o in l) free &= (o[0] - x) * (o[0] - x) + (o[2] - z) * (o[2] - z) > (o[3] + r) * (o[3] + r) * .8f; if (free) l.Add(new[] { x, top - .72f * r, z, r, Rr(k + 4, 0, 6.2832f), Rr(k + 5, -.45f, .45f) });
        }
        giants = l.ToArray();
    }
    float Giant(Vector3 p)
    {
        float best = 1e6f; foreach (var o in giants)
        {
            float dx = p.x - o[0], dy = p.y - o[1], dz = p.z - o[2], r = o[3], far = Mathf.Sqrt(dx * dx + dy * dy + dz * dz) - 1.45f * r; if (far > 3) { best = Mathf.Min(best, far); continue; }
            float c = Mathf.Cos(o[4]), v = Mathf.Sin(o[4]), x = c * dx + v * dz, z = c * dz - v * dx, y = dy - o[5] * x; x += o[5] * dy; float k = .22f * r, q = Smax(Smax(Mathf.Abs(x) - r, Mathf.Abs(y) - .74f * r, k), Smax(Mathf.Abs(z) - .8f * r, (Mathf.Abs(x) + Mathf.Abs(y) + Mathf.Abs(z)) * .6f - r * .95f, k), k);
            best = Mathf.Min(best, .75f * (q + .30f * r * TerrainNoise.Fbm3(p.x / r, p.y / r, p.z / r, 3, 284)));
        }
        return best;
    }
    float IsleBody(Vector3 p, float e, float hi, float top) => Smax(-.62f * (e - .10f * p.y - 7 * S((p.y / Mathf.Max(12, top) - .55f) / .06f)), .62f * (p.y - top), Mathf.Lerp(1.5f, 6, hi));
    float IsleBody(Vector3 p) { float e = IsleIn(p.x, p.z), hi = High(p.x, p.z); return IsleBody(p, e, hi, IsleTop(p.x, p.z, e, hi)); }
    float Others(Vector3 p) { float d = 1e6f; foreach (var t in medT) d = Mathf.Min(d, Tower(p, t[0], t[1], t[2], t[3], t[4], t[0] * .13f, out _)); for (int i = 0; i < medR.Length; i++) d = Mathf.Min(d, Reach(p, medR[i], i + 5, out _)); return d; }
    float Mid(float[] o, float s, float y) { float u = Mathf.Clamp01(s / o[6]); int k = (int)o[7]; return -.28f * o[4] * Mathf.Sin(3.1f * u + o[7]) * u * 2 - ((k & 8) == 0 ? .22f : -.22f) * y; }
    Vector3 In(float[] o, float s, float c, float y) => new Vector3(o[0] + o[2] * s - o[3] * c, y, o[1] + o[3] * s + o[2] * c);
    // May this cave be here? Asked of the bare shapes with room to spare for the rock's detail: open water before it, nothing in its mouth, rock round it and over it
    bool HoleFits(float[] o) { var keep = holes; holes = new[] { o }; bool ok = true; float w = o[4], L = o[6]; var air = new List<Vector3>();
  for (int i = 0; i <= 5 && ok; i++) for (int j = -2; j <= 2 && ok; j++) { float s = -6 - 5 * i; var p = In(o, s, j * .5f * w * (1 + .1f * i), 2); ok = Others(p) > 5 && (s > -9 || IsleBody(p) > 1.5f); }                       
  float fine = Mathf.Clamp(.25f * w, 1.2f, 2.2f), top = 1.7f * o[5] * 1.3f + 9; int side = (int)((2.2f * w + 8) / fine);
  for (int j = -side; j <= side && ok; j++) for (float y = 0; y < top && ok; y += 2) { var p = In(o, -8, Mid(o, -8, y) + j * fine, y); if (Hole(p, out _, out _) < 1.5f) ok = IsleBody(p) > 5.4f; }      
  for (float s = 7; s < L + 12 && ok; s += 2.2f) for (int j = -side; j <= side && ok; j++) for (float y = 0; y < top && ok; y += 2) { var p = In(o, s, Mid(o, s, y) + j * fine, y); float h = Hole(p, out _, out _); if (h > 6.5f) continue; if (h < 1) air.Add(p); ok = IsleBody(p) < -Mathf.Min(h < 3 ? 8.6f : 5.4f, .5f * (s - 1)); /* the detail eats up to 6.6 of it */ }   
  for (int i = 0; i <= 6 && ok; i++) { float s = -12 + (.5f * L + 12) * i / 6f; ok = s < 0 || IsleIn(In(o, s, 0, 0).x, In(o, s, 0, 0).z) > 0; } holes = keep; foreach (var p in air) if (ok && keep.Length > 0) ok = Hole(p, out _, out _) > 7; /* and whole rock to the next cave */ return ok; }
    // metres from the wall of a cave, below 0 in its air; floor: how high its bottom is, deep: 0..1 how far under the roof
    float Hole(Vector3 p, out float floor, out float deep) { float best = 1e6f; floor = 99; deep = 0; foreach (var o in holes) { float X = p.x - o[0], Z = p.z - o[1], s = X * o[2] + Z * o[3], c = Z * o[2] - X * o[3], w = o[4], L = o[6]; if (s < -w - 16 || s > L + 20 || Mathf.Abs(c) > 3 * w + 14) { best = Mathf.Min(best, 8); continue; }
   float u = Mathf.Clamp01(s / L), k = o[7], y = Mathf.Max(0, p.y); c += .28f * w * Mathf.Sin(3.1f * u + k) * u * 2 + (((int)k & 8) == 0 ? .22f : -.22f) * y; float room = Mathf.Exp(-(u - .62f) * (u - .62f) / .035f) * ((((int)k >> 4) & 1) == 0 ? .45f : .1f), open = Mathf.Exp(-Mathf.Max(0, s) / (.5f * w)) * .25f;
   float W = w * (1 - .5f * u * u + room + open) * (1 + .5f * Mathf.Clamp(N(s / (1.6f * w), k, 290), -.5f, .5f)), H = o[5] * (1 - .55f * u + .5f * room + open) * (1 + Mathf.Clamp(.45f * N(s / (1.3f * w), k + 3, 291) + .3f * N(c / w, s / w + k, 292), -.35f, .35f)); 
   float a = Mathf.Abs(c) / W, b = y / H, q = Mathf.Pow(Mathf.Pow(a, 2.3f) + Mathf.Pow(b, 1.7f), .5f), d = Smax((q - 1) * Mathf.Min(W, H) * .75f, s - L, .3f * w); d = Mathf.Max(d, -s - 9); 
   if (d < best) { best = d; float m = Mathf.Clamp01((W + 8 - Mathf.Abs(c)) / 3) * Mathf.Clamp01((L + 8 - s) / 3) * S((s + 10) / 10); if (m > 0) { floor = Mathf.Lerp(3, Mathf.Lerp(-3.4f - .25f * w, (((int)k >> 5) & 1) == 0 ? 1.1f : -1.2f, Mathf.Pow(u, 1.6f)), m); deep = u; } } } return best; }
    public override float Ground(float x, float z, float land)
    {
        float e = IsleIn(x, z); if (e < -Shelf) return land; float hi = High(x, z), low = 99; if (holes.Length > 0) Hole(new Vector3(x, 0, z), out low, out _);
        float bed = Mathf.Min(low, e > 0 ? Mathf.Min(2.3f, .11f * e) : Mathf.Max(-32, Mathf.Lerp(.055f, .38f, hi) * e - 2.5f * hi) + .3f * N(x / 9, z / 9, 258) * hi); return Mathf.Lerp(land, bed, S(Mathf.Clamp01((e + Shelf) / (Shelf - 25))));
    }
    float Bare(Vector3 p, out float lid)
    {
        lid = -99; float best = 1e6f, l0; foreach (var t in medT) { float rr = Mathf.Max(t[2], t[3]) * 1.5f + 26, dx = p.x - t[0], dz = p.z - t[1], q = Mathf.Sqrt(dx * dx + dz * dz); if (q > rr) { best = Mathf.Min(best, q - rr + 14); continue; } float d = Tower(p, t[0], t[1], t[2], t[3], t[4], t[0] * .13f, out l0); if (d < best) { best = d; lid = l0; } }
        { float e = IsleIn(p.x, p.z), hi = High(p.x, p.z), top = IsleTop(p.x, p.z, e, hi); l0 = p.y - top; if (l0 > 30) best = Mathf.Min(best, .55f * l0); else { float d = IsleBody(p, e, hi, top); if (holes.Length > 0 && d < 6) d = Smax(d, -Hole(p, out _, out _), 1.2f); /* a cave cuts the island alone, never a stack or an arch */ if (d < best) { best = d; lid = l0; } } }
        for (int i = 0; i < medR.Length; i++) { float d = Reach(p, medR[i], i + 5, out l0); if (d > best + 8 && d > 12) continue; if (d < best) lid = Mathf.Max(lid, l0); best = Smin(best, d, 7); } return best;
    }
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; float rock = Bare(Dry(p), out float lid) - Foot(p.y), giant = giants.Length > 0 && p.y < 16 ? Giant(p) : 1e6f, lone = S(Mathf.Clamp01(.5f + (rock - giant) / 3)); if (giant < rock) { rock = giant; lid = -99; } if (rock >= 13) return rock - 9; if (rock < -14 - 2 * spacing) return rock + 8; float y = p.y - 1.3f, notch = 1.3f * Mathf.Exp(-y * y / 3);      // the sea eats a notch just above the water
        float cut = .8f * RockLayers.Blocks(p, 24, 8, 2.3f, 4, 268, spacing) + RockLayers.Out(p, Beds, spacing), calm = holes.Length > 0 ? Mathf.Lerp(.38f, 1, Mathf.Max(Mathf.Clamp01(Hole(p, out _, out _) / 7), Mathf.Clamp01((IsleBody(p) - 2) / 4))) : Small ? .5f : 1;      // stacks near a mouth keep their own detail
        calm *= 1 - .7f * lone; rock += notch * (1 - .5f * lone) - calm * Mathf.Clamp(cut, -5, 4) - (spacing < 1.2f ? .4f * RockLayers.Rough(p, 270, spacing) : 0); float lf = TerrainNoise.Fbm3(p.x / 8, p.y / 6, p.z / 8, 3, 271); leaf = Mathf.Clamp01((lf - .06f - .60f * Mathf.Clamp01(-lid / 7 - .3f)) * 8); if (leaf > 0) leaf *= 1 - Wall(p.x, p.z); rock -= 1.4f * leaf; float body = rock;
        if (Small)
        {
            if (spacing < 3 && p.y < high) { float e = IsleIn(p.x, p.z); if (e > -30) { float g = p.y - (e > 0 ? Mathf.Max(IsleTop(p.x, p.z, e, High(p.x, p.z)) - .6f, 0) : Ground(p.x, p.z, land)), shore = Mathf.Clamp01((e + 30) / 12) * Mathf.Clamp01((22 - e) / 12), rocky = .35f + .65f * Rocky(p.x, p.z); if (g < 9) { rock = Mathf.Min(rock, Stones(p, g, 9.5f, .40f * shore * rocky, 283)); rock = Mathf.Min(rock, Stones(p, g, 5.2f, (.10f + .40f * shore) * rocky, 281)); if (g < 3) rock = Mathf.Min(rock, Stones(p, g, 2.1f, (.06f + .6f * shore) * rocky, 282)); } } } if (rock < body) leaf = 0; return rock;
        }
        if (p.y < 7 && spacing < 3) { float e = IsleIn(p.x, p.z), hi = High(p.x, p.z); if (e > -16 && e < 30 && hi < .7f) { float share = Rocky(p.x, p.z) * Mathf.Clamp01((.7f - hi) * 6), g = p.y - Ground(p.x, p.z, land); if (share > .02f) rock = Mathf.Min(rock, Mathf.Min(Stones(p, g, 5.2f, .42f * share, 281), Stones(p, g, 2.1f, .6f * share, 282))); } } if (rock < body) leaf = 0; return rock;
    }
    // Dense scrub and small oaks wherever the rock is overgrown, down to the beach, none on its walls
    public bool Self(float x, float z) => true;
    public float Foot(float x, float z) { float e = IsleIn(x, z); return e < 6 ? 0 : Top(x, z, Ground(x, z, -60), -60, 2, IsleTop(x, z, e, High(x, z)) + 7); }
    bool Green(float x, float z, out float y)
    {
        y = 0; float e = IsleIn(x, z); if (e < 9) return false; y = Foot(x, z); if (y < 2.5f) return false; for (int i = 0; i < 4; i++) if (Mathf.Abs(Foot(x + (i == 0 ? 2.5f : i == 1 ? -2.5f : 0), z + (i == 2 ? 2.5f : i == 3 ? -2.5f : 0)) - y) > 3.2f) return false; return true;
    }
    public MediHills.Plant Tree(float x, float z, float u, float v, out float tall) { tall = 5 + 3.5f * v; return u < .3f && Green(x, z, out _) ? MediHills.Plant.Oak : MediHills.Plant.None; }
    public bool Bush(float x, float z, float u, float v, out float tall) { tall = 1.8f + 2.4f * v; return u < .9f * Mathf.Clamp01(.8f + 1.6f * TerrainNoise.Fbm(x / 45, z / 45, 2, 415)) && Green(x, z, out _); }
    public override Color Paint(float x, float z, float ground, float land) => (Color)Vector4.Lerp(new Vector4(.66f, .57f, .41f), new Vector4(.47f, .44f, .38f), Rocky(x, z)) + new Color(0, 0, 0, Mathf.Clamp01((ground + 6) / 4) * Mathf.Clamp01((IsleIn(x, z) + 60) / 30));
}
