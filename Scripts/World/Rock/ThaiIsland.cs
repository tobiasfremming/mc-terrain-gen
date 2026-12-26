using System;
using System.Collections.Generic;
using UnityEngine;

// An island of the Andaman Sea: two headlands and a wall of limestone round a white beach, drowned towers before it with a notch at the waterline, arches between them, woods on their heads
public sealed class ThaiIsland : SeaRock
{
    static readonly RockLayers.Look kKarst = new RockLayers.Look { seed = 31, thick = 9, vary = .95f, reach = .7f, soft = .2f, block = 14, crack = .35f, deep = 1.2f, bend = 1.4f, dip = new Vector2(.06f, .04f), chip = .5f };
    public override Kind kind => Kind.ThaiIsland; float[][] thaiT, thaiR; const float kOut = 560;
    public int Towers => thaiT.Length; public int Arches => thaiR.Length;
    public ThaiIsland(int seed) : base(seed) { Place(); reach = kOut + 100; high = 215; }
    void Place() { var t = new List<float[]>(); t.Add(new[]{ -Rr(1, 96, 122), Rr(2, 48, 78), Rr(3, 44, 60), Rr(4, 48, 66), Rr(5, 90, 150) }); t.Add(new[]{ Rr(6, 96, 122), Rr(7, 48, 84), Rr(8, 44, 58), Rr(9, 48, 66), Rr(10, 90, 150) }); t.Add(new[]{ Rr(11, -50, 50), Rr(12, 195, 215), Rr(13, 110, 160), Rr(14, 38, 50), Rr(15, 110, 165) });
  float Gap(float[] a, float x, float z, float q) { float dx = (x - a[0]), dz = (z - a[1]), l = Mathf.Sqrt(dx * dx + dz * dz) + 1e-3f, c = dx / l, v = dz / l; return l - q - 1 / Mathf.Sqrt(c * c / (a[2] * a[2]) + v * v / (a[3] * a[3])); }
  for (int k = 20, made = 0; k < 400 && made < 5; k += 5) { float q = Rr(k, 7, 17), x = Rr(k + 1, -85, 95), z = Rr(k + 2, -75, 12), near = 1e6f; foreach (var a in t) near = Mathf.Min(near, Gap(a, x, z, q)); if (near < (made < 2 ? 13 : 24) || made < 2 && near > 24 || Mathf.Abs(x + 5) < 12 && z < -45) continue; t.Add(new[]{ x, z, q, q * Rr(k + 3, .8f, 1.25f), q * Rr(k + 4, 2.9f, 4.6f) }); made++; }
  var arcs = new List<float[]>(); for (int j = 3; j < t.Count && arcs.Count < 2; j++) { int b = -1; float g = 27; for (int i = 0; i < j; i++) { if (i == 2) continue; float e = Gap(t[i], t[j][0], t[j][1], .5f * (t[j][2] + t[j][3])); if (e < g) { g = e; b = i; } } if (b < 0) continue; float[] A = t[b], B = t[j]; float dx = B[0] - A[0], dz = B[1] - A[1], l = Mathf.Sqrt(dx * dx + dz * dz), c = dx / l, v = dz / l, ra = 1 / Mathf.Sqrt(c * c / (A[2] * A[2]) + v * v / (A[3] * A[3])) - 7, h = Mathf.Min(A[4] * .62f, B[4] * .74f), th = Mathf.Clamp(.12f * h, 3.6f, 7);
   arcs.Add(new[]{ A[0] + c * ra, h * Rr(500 + j, .9f, 1.15f), A[1] + v * ra, (A[0] + c * ra + B[0]) / 2 - v * Rr(510 + j, -7, 7), h * Rr(520 + j, 1.0f, 1.25f), (A[1] + v * ra + B[1]) / 2 + c * Rr(510 + j, -7, 7), B[0], h * Rr(530 + j, .75f, .95f), B[1], th, th }); } thaiT = t.ToArray(); thaiR = arcs.ToArray();  }
    float Shore(float x) => 48 + 9 * N(x / 60, 3, 257);
    // m up the beach, below 0 in the sea
    float Up(float x, float z) { float back = thaiT[2][1] + 1.05f * thaiT[2][3] + 12 * N(x / 50, 8, 258) - z, side = 1.12f * Mathf.Max(thaiT[1][0] + thaiT[1][2], -thaiT[0][0] + thaiT[0][2]) + 12 * N(9, z / 50, 259) - Mathf.Abs(x); return Mathf.Min(z - Shore(x), Mathf.Min(back, side)); }
    public override float Ground(float x, float z, float land)
    {
        float d = Up(x, z); if (d < -190) return land; float bed = d > 0 ? Mathf.Min(3, .085f * d) : Mathf.Max(-16, Mathf.Max(-2.2f, .045f * d) + .09f * Mathf.Min(0, d + 50)), back = d - 34 - 6 * N(x / 13, 6, 265); if (back > 0) bed += Mathf.Min(1, back / 4) * (7 + 9 * TerrainNoise.Fbm(x / 9, z / 9, 3, 266)); return Mathf.Lerp(land, bed, S(Mathf.Clamp01((d + 190) / 130)));
    }
    float Bare(Vector3 p, out float lid)
    {
        lid = -99; float best = 1e6f, l0; foreach (var t in thaiT) { float rr = Mathf.Max(t[2], t[3]) * 1.5f + 26, dx = p.x - t[0], dz = p.z - t[1], q = Mathf.Sqrt(dx * dx + dz * dz); if (q > rr) { best = Mathf.Min(best, q - rr + 14); continue; } float d = Tower(p, t[0], t[1], t[2], t[3], t[4], t[0] * .13f, out l0); if (d < best) { best = d; lid = l0; } }
        if (p.z < -110) { const float W = 170; int I = Mathf.FloorToInt(p.x / W), J = Mathf.FloorToInt(p.z / W); for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { uint h = TerrainNoise.Hash((uint)(I + a + 500), (uint)(J + b + 500), 264u + 977u * (uint)seed); if ((h & 255) > 150 || J + b > -2) continue; float cx = (I + a + .3f + .4f * (h >> 8 & 255) / 255f) * W, cz = (J + b + .3f + .4f * (h >> 16 & 255) / 255f) * W, H = 45 + 120 * (h >> 24) / 255f, rx = 20 + 32 * (h >> 4 & 255) / 255f, rz = 20 + 26 * (h >> 12 & 255) / 255f; if (cx * cx + cz * cz > (kOut - 60) * (kOut - 60)) continue; float dx = p.x - cx, dz = p.z - cz, q = Mathf.Sqrt(dx * dx + dz * dz), rr = Mathf.Max(rx, rz) * 1.5f + 20; if (q > rr) { best = Mathf.Min(best, q - rr + 14); continue; } float d = Tower(p, cx, cz, rx, rz, H, h & 63, out l0); if (d < best) { best = d; lid = l0; } } best = Mathf.Min(best, 90); }
        for (int i = 0; i < thaiR.Length; i++) { float d = Reach(p, thaiR[i], i + 1, out l0); if (d > best + 8 && d > 12) continue; if (d < best) lid = Mathf.Max(lid, l0); best = Smin(best, d, 7); } return best;
    }
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; float rock = Bare(Dry(p), out float lid) - Foot(p.y); if (rock >= 13) return rock - 9; if (rock < -14 - 2 * spacing) return rock + 8; float y = p.y - 1.3f, notch = 4.2f * Mathf.Exp(-y * y / 4.5f), hang = spacing > 4 ? 0 : 2.3f * Mathf.Clamp01(-lid / 14) * (Ridge(p.x / 3.1f + p.y / 80, p.z / 3.1f, 267) - .5f) * Mathf.Clamp01((p.y - 3.2f - 3 * N(p.x / 2.6f, p.z / 2.6f, 279)) / 3);
        float cut = RockLayers.Blocks(p, 30, 9, 3.2f, 4, 269, spacing) + .8f * RockLayers.Out(p, kKarst, spacing) + hang; rock += notch - Mathf.Clamp(cut, -5, 4) - (spacing < 1.2f ? .4f * RockLayers.Rough(p, 270, spacing) : 0);
        float lf = TerrainNoise.Fbm3(p.x / 8, p.y / 6, p.z / 8, 3, 271); leaf = Mathf.Clamp01((lf + .75f * Mathf.Clamp01(1 + lid / 17) - .50f) * 7) * Mathf.Clamp01((p.y - 8) / 6); float crown = leaf <= 0 ? 0 : 2.2f * TerrainNoise.Fbm3(p.x / 2.6f, p.y / 2.2f, p.z / 2.6f, 2, 281) + 1.6f * TerrainNoise.Fbm3(p.x / 6, p.y / 5, p.z / 6, 2, 282); return rock - (2.3f + crown) * leaf;
    }
    public override Color Paint(float x, float z, float ground, float land)
    {
        float d = Up(x, z), w = TerrainNoise.Fbm(x / 12 + ground / 17, z / 12, 3, 274); if (d > 34 + 6 * N(x / 13, 6, 265)) return new Color(.075f + .06f * w, .125f + .06f * w, .035f + .02f * w, 1); var s = Color.Lerp(new Color(.76f, .69f, .55f), new Color(.50f, .43f, .33f), Mathf.Clamp01(1.2f - ground * 2.2f)) * (1 + .15f * w); s.a = Mathf.Clamp01((d + 60) / 30); return s;
    }
}
