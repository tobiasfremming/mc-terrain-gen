using System;
using UnityEngine;

// Two mountains of the ink paintings. Granite (Huangshan): split upright into steep bare peaks, green on the ledges. Karst (Guilin): steep green cones of limestone out of level ground
public sealed class Peaks : RockForm
{
    static readonly RockLayers.Look kKarst = new RockLayers.Look { seed = 31, thick = 9, vary = .95f, reach = .7f, soft = .2f, block = 14, crack = .35f, deep = 1.2f, bend = 1.4f, dip = new Vector2(.06f, .04f), chip = .5f };
    public override Kind kind => karst ? Kind.Karst : Kind.Granite; readonly bool karst; readonly float ox, oz, R, C; const int AC = 32, AF = 60; readonly float[] cell;
    public Peaks(int seed) : this(seed, false) { }
    public Peaks(int seed, bool karst) : base(seed)
    {
        this.karst = karst; ox = 9000 * Rnd(1, 490); oz = 9000 * Rnd(2, 490); C = karst ? 165 : 88; R = (karst ? 1050 : 620) + 250 * Rnd(3, 490); reach = R + (karst ? 160 : 110); high = karst ? 285 : 345;
        // what each cell holds: middle, height, girth, then four splinters with five faces each
        cell = new float[AC * AC * AF]; for (int J = 0; J < AC; J++) for (int I = 0; I < AC; I++)
        {
            int o = (J * AC + I) * AF; uint h = TerrainNoise.Hash((uint)(I - AC / 2 + 900), (uint)(J - AC / 2 + 900), 333u + 1009u * (uint)seed), h2 = TerrainNoise.Hash(h, 5, 334); float r0 = (h & 255) / 255f, r1 = (h >> 8 & 255) / 255f, r2 = (h >> 16 & 255) / 255f, r3 = (h >> 24) / 255f, cx = (I - AC / 2 + .2f + .6f * r0) * C, cz = (J - AC / 2 + .2f + .6f * r1) * C, H, G;
            float whole = Mathf.Clamp01((R - Mathf.Sqrt(cx * cx + cz * cz)) / 300 + .25f + .5f * N((cx + ox) / 300, (cz + oz) / 300, 360)); if (Mathf.Sqrt(cx * cx + cz * cz) > R - 40) whole = 0; if (karst) { H = r2 < .12f ? 0 : (60 + 165 * r2 * r2 + 45 * r3) * (.35f + .65f * whole); G = 34 + 30 * r3; } else { float m = TerrainNoise.Fbm((cx + ox) / 480, (cz + oz) / 480, 3, 335); H = (120 + 190 * Mathf.Clamp01(.5f + 1.7f * m) * (.45f + .75f * r2)) * S(whole); G = 44 + 22 * r3; } if (whole <= 0 || H < 25) H = 0;
            cell[o] = cx; cell[o + 1] = cz; cell[o + 2] = H; cell[o + 3] = G; cell[o + 4] = r0; for (int k = 0; k < 4; k++) { uint g = TerrainNoise.Hash(h2, (uint)k, 337); float ga = (g & 255) / 40.6f, gq = k == 0 ? 0 : G * (.30f + .34f * (g >> 8 & 255) / 255f); int b = o + 5 + k * 13; cell[b] = gq * Mathf.Cos(ga); cell[b + 1] = gq * Mathf.Sin(ga); cell[b + 2] = H * (k == 0 ? 1 : .55f + .38f * (g >> 16 & 255) / 255f); for (int f = 0; f < 5; f++) { float fa = f * 1.2566f + (g >> 24) / 60f + .5f * Mathf.Sin(f * 7.3f + ga), wd = .82f + .18f * Mathf.Sin(f * 3.1f + ga * 2); cell[b + 3 + 2 * f] = Mathf.Cos(fa) / wd; cell[b + 4 + 2 * f] = Mathf.Sin(fa) / wd; } }
        }
    }
    float Bare(Vector3 p, out float lid)
    {
        lid = -99; float X = p.x + ox, Z = p.z + oz, wx = p.x + 18 * N(X / 90, Z / 90, 331), wz = p.z + 18 * N(X / 90, Z / 90, 332), best = 1e6f; int I = Mathf.FloorToInt(wx / C), J = Mathf.FloorToInt(wz / C); for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++)
        {
            int ci = I + a + AC / 2, cj = J + b + AC / 2; if (ci < 0 || cj < 0 || ci >= AC || cj >= AC) continue; int o = (cj * AC + ci) * AF; float H = cell[o + 2], G = cell[o + 3], r0 = cell[o + 4]; if (H == 0) continue; float dx = wx - cell[o], dz = wz - cell[o + 1], q = Mathf.Sqrt(dx * dx + dz * dz), away = Mathf.Max(q - G * 1.75f, p.y - H - 8); if (away > 14) { best = Mathf.Min(best, away - 2); continue; } float t = Mathf.Max(0, p.y) / H, d;
            if (karst) { float an = Mathf.Atan2(dz, dx), prof = G * Mathf.Pow(Mathf.Max(0, 1 - Mathf.Pow(Mathf.Min(1, t), 2.1f)), .62f) * (1 + .14f * N(Mathf.Cos(an) * 1.3f + r0 * 9, Mathf.Sin(an) * 1.3f + t * 1.5f, 336)) + 9 * Mathf.Exp(-Mathf.Max(0, p.y) / 9); d = Smax(q - prof, p.y - H, 9) * .72f; if (d < best) { best = d; lid = p.y - H; } }
            else
            {   // several splinters lean together; each a few flat faces that taper to a blunt head
                d = 1e6f; for (int k = 0; k < 4; k++) { int c = o + 5 + k * 13; float hh = cell[c + 2], rr = G * (k == 0 ? .74f : .50f), ex = dx - cell[c], ez = dz - cell[c + 1], far = 0; for (int f = 0; f < 5; f++) far = Mathf.Max(far, ex * cell[c + 3 + 2 * f] + ez * cell[c + 4 + 2 * f]); float tt = Mathf.Clamp01(p.y / hh), pr = rr * (1.18f - .62f * tt - .34f * Mathf.Pow(tt, 6)), e = Smax((far - pr) * .82f, .8f * (p.y - hh), 7); d = k == 0 ? e : Smin(d, e, 2.5f); if (e < best) lid = Mathf.Max(-99, p.y - hh); } best = Mathf.Min(best, d);
            }
        }
        return Mathf.Min(best, .5f * C);
    }
    float Whole(float x, float z) => S(Mathf.Clamp01((R + 60 - Mathf.Sqrt(x * x + z * z)) / 220));
    public override float Ground(float x, float z, float land) => karst ? land + Whole(x, z) * 1.2f * N((x + ox) / 60, (z + oz) / 60, 338) : land + Whole(x, z) * (10 + 45 * TerrainNoise.Fbm((x + ox) / 380, (z + oz) / 380, 3, 339) + 7 * TerrainNoise.Fbm((x + ox) / 11, (z + oz) / 11, 3, 341));
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; float rock = Bare(p, out float lid); if (rock >= 12) return rock - 8; if (rock < -14 - 2 * spacing) return rock + 8; var q = new Vector3(p.x + ox, p.y, p.z + oz);      // granite: great whole faces, upright cracks, hardly a layer; limestone: fluted, worn
        float cut = karst ? RockLayers.Blocks(q, 30, 8, 2.4f, 4, 342, spacing) + .7f * RockLayers.Out(q, kKarst, spacing) : RockLayers.Blocks(q, 27, 10, 4.6f, 4, 343, spacing) + 1.3f * (.5f - Ridge(q.x / 9 + p.y / 160, q.z / 9, 344)); rock -= Mathf.Clamp(cut, -6, 3) + (spacing < 1.2f ? .5f * RockLayers.Rough(q, 345, spacing) : 0);
        if (karst) { float lf = TerrainNoise.Fbm3(q.x / 9, p.y / 8, q.z / 9, 3, 346); leaf = Mathf.Clamp01((lf + .30f * Mathf.Clamp01(1 + lid / 60) + .22f * Mathf.Clamp01(1 - p.y / 45) - .24f) * 6); return rock - 3.2f * leaf; }
        else { float lf = TerrainNoise.Fbm3(q.x / 6.5f, p.y / 2.3f, q.z / 6.5f, 3, 347) + .4f * TerrainNoise.Fbm(q.x / 40 + p.y / 50, q.z / 40, 2, 348); leaf = Mathf.Clamp01((lf + .24f * Mathf.Clamp01(1 + lid / 9) + .34f * Mathf.Clamp01(1 - (p.y - land) / 55) - .56f) * 9); return rock - 2.8f * leaf; }
    }
}
