using System;
using System.Collections.Generic;
using UnityEngine;

// Zhangjiajie: hard sandstone that has split along upright cracks into hundreds of pillars, the tableland they broke from behind them, one bridge of rock between two. Woods stand on their heads and at their feet
public sealed class Pillars : RockForm
{
    static readonly RockLayers.Look kQuartz = new RockLayers.Look { seed = 21, thick = 4.2f, vary = .95f, reach = 1.15f, soft = .3f, block = 8, crack = .5f, deep = 1.2f, bend = .7f, dip = new Vector2(.02f, .01f), chip = .6f };
    public override Kind kind => Kind.Pillars; public override SiteGround Stone => SiteGround.Sandstone;
    readonly float ox, oz, R; bool span; Vector3 spanA, spanB; float spanY;
    public bool Bridge(out Vector3 a, out Vector3 b) { a = spanA; b = spanB; return span; }
    public Pillars(int seed) : base(seed) { ox = 60 + 9000 * Rnd(1, 475); oz = 9000 * Rnd(2, 475); R = 560 + 240 * Rnd(3, 475); reach = R + 130; high = 330; FindSpan(); }

    // how whole the forest of pillars is there: 1 in the middle, 0 at its edge
    float Whole(float x, float z) => S(Mathf.Clamp01((R + 70 * TerrainNoise.Fbm((x + ox) / 240, (z + oz) / 240, 2, 226) - Mathf.Sqrt(x * x + z * z)) / 260 + .1f));
    // the tableland: metres inside its edge. Its cracks open toward the edge: walls first, then pillars
    float Inland(float x, float z) => Mathf.Min(z - 210 + 190 * TerrainNoise.Fbm((x + ox) / 380, (z + oz) / 380, 3, 220) + .22f * Mathf.Abs(x), R - 130 - Mathf.Sqrt(x * x + z * z) + 110 * TerrainNoise.Fbm((x + ox) / 200, (z + oz) / 200, 3, 227));
    // a bridge between two pillars: what stayed when the rock under it fell
    float Span(Vector3 p, out float lid)
    {
        lid = -99; if (!span) return 1e6f; float dx = spanB.x - spanA.x, dz = spanB.z - spanA.z, L = Mathf.Sqrt(dx * dx + dz * dz); dx /= L; dz /= L; float t = (p.x - spanA.x) * dx + (p.z - spanA.z) * dz - L / 2; if (Mathf.Abs(t) > L) return 1e6f; float a = (p.z - spanA.z) * dx - (p.x - spanA.x) * dz + 2.5f * N(t / 18, 1, 221), u = 2 * t / L;
        float top = spanY + 3 * N(t / 14, 2, 222) + 2 * u * u, under = spanY - 13 - 34 * Mathf.Pow(Mathf.Abs(u), 2.6f) + 2 * N(t / 9, 3, 223); lid = p.y - top; return Smax(Smax(Mathf.Abs(a) - 6 - 2.5f * u * u, Mathf.Max(lid, .8f * (under - p.y)), 2), Mathf.Abs(t) - L / 2, 2);
    }
    // the room under and beside it: the rock there has fallen
    float Under(Vector3 p) { float dx = spanB.x - spanA.x, dz = spanB.z - spanA.z, L = Mathf.Sqrt(dx * dx + dz * dz); dx /= L; dz /= L; float t = (p.x - spanA.x) * dx + (p.z - spanA.z) * dz - L / 2, a = (p.z - spanA.z) * dx - (p.x - spanA.x) * dz; return Mathf.Max(Mathf.Abs(t + 3 * N(p.y / 30, 1, 225)) - (L / 2 - 9 - .02f * (spanY - p.y)), Mathf.Abs(a) - 34); }
    void FindSpan()
    {
        var c = new List<(Vector3 p, uint id)>(); for (int j = 0; j < 44; j++) for (int i = 0; i < 60; i++) { float x = -230 + i * 8, z = -290 + j * 8, s = Pillar(x, z, out float top, out uint id); if (s < -8 && top > 165 && Inland(x, z) < -30) c.Add((new Vector3(x, top, z), id)); }
        float best = -1e9f; for (int i = 0; i < c.Count; i++) for (int j = i + 1; j < c.Count; j++)
        {
            if (c[i].id == c[j].id) continue; Vector3 a = c[i].p, b = c[j].p; float L = Mathf.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z)); if (L < 48 || L > 72) continue; float open = 0, yy = Mathf.Min(a.y, b.y); if (Pillar(.5f * (a.x + b.x), .5f * (a.z + b.z), out _, out _) < -4) continue;
            foreach (int sg in new[] { -1, 1 }) for (float t = 34; t < 170; t += 8) { if (Pillar(.5f * (a.x + b.x) - sg * (b.z - a.z) / L * t, .5f * (a.z + b.z) + sg * (b.x - a.x) / L * t, out float tq, out _) < 3 && tq > yy - 80) break; open += 2; }
            float score = 3 * open + .25f * yy - .3f * Mathf.Abs(a.y - b.y); if (score > best) { best = score; spanA = a; spanB = b; }
        }
        spanY = Mathf.Min(spanA.y, spanB.y) - 26; span = best > -1e8f;
    }
    // the pillar a place belongs to: how far to its wall (inside below 0) and how high it stands
    float Pillar(float x, float z, out float top, out uint id)
    {
        float X = x + ox, Z = z + oz; const float C = 46; float u = (X + 16 * TerrainNoise.Fbm(X / 95, Z / 95, 2, 203)) / C, v = (Z + 16 * TerrainNoise.Fbm(X / 95, Z / 95, 2, 204)) / C; int I = Mathf.FloorToInt(u), J = Mathf.FloorToInt(v); float f1 = 9, f2 = 9, cx = 0, cz = 0; id = 0;
        for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { uint h = TerrainNoise.Hash((uint)(I + a), (uint)(J + b), 205); float px = I + a + .5f + .78f * ((h & 255) / 255f - .5f), pz = J + b + .5f + .78f * ((h >> 8 & 255) / 255f - .5f), d = (px - u) * (px - u) + (pz - v) * (pz - v); if (d < f1) { f2 = f1; f1 = d; id = h; cx = px; cz = pz; } else if (d < f2) f2 = d; }
        float r = (id >> 16 & 255) / 255f, r2 = (id >> 24) / 255f, m = TerrainNoise.Fbm(cx * C / 520, cz * C / 520, 3, 206), much = Mathf.Clamp01(.50f + 1.9f * m), all = Whole(cx * C - ox, cz * C - oz); much *= all; top = 24 + (150 + 130 * much) * (.42f + .58f * r) * S(Mathf.Clamp01((much - .12f) / .4f)); if (r2 < .22f) top *= .25f;
        float gap = Mathf.Lerp(9.5f, 3.2f, much) + 3 * r2 + 40 * (1 - Mathf.Clamp01(3 * all)), inl = Inland(x, z), near = S(Mathf.Clamp01((inl + 75) / 90)), whole = S(Mathf.Clamp01((inl - 5) / 45)); top = Mathf.Lerp(top, 262 + 34 * TerrainNoise.Fbm(X / 260, Z / 260, 3, 224) + .05f * Mathf.Max(0, inl), near); gap = Mathf.Lerp(Mathf.Lerp(gap, 3, near), -14, whole); return gap - .5f * C * (Mathf.Sqrt(f2) - Mathf.Sqrt(f1));
    }
    // green keeps to some beds, the ledges of the soft ones
    static float Beds(float y) { float t = y / 9.5f; int k = Mathf.FloorToInt(t); float f = t - k; return (TerrainNoise.Hash((uint)(k + 99), 4, 217) & 255) / 255f * Mathf.Clamp01(1 - Mathf.Abs(f - .5f) * 3.4f) * 1.6f - .3f; }

    struct Column { public object of; public float x, z, side, top, inl, crown; public uint id; } [ThreadStatic] static Column t_c;
    Column At(float x, float z) { if (ReferenceEquals(t_c.of, this) && t_c.x == x && t_c.z == z) return t_c; var o = new Column { of = this, x = x, z = z }; o.side = Pillar(x, z, out o.top, out o.id); o.inl = Inland(x, z); o.crown = o.top + 5 * N((x + ox) / 14, (z + oz) / 14, 207) - .008f * Mathf.Min(o.side * o.side, 260); t_c = o; return o; }
    public override float Ground(float x, float z, float land)
    {
        float all = Whole(x, z); if (all <= 0) return land; var c = At(x, z); return land + all * (10 + 45 * TerrainNoise.Fbm((x + ox) / 420, (z + oz) / 420, 3, 201) + 5 * TerrainNoise.Fbm((x + ox) / 50, (z + oz) / 50, 2, 202)) + Mathf.Min(1, 2 * all) * 26 * Mathf.Exp(-Mathf.Max(0, c.side) / 11);
    }
    public override float Rock(Vector3 p, float land, float spacing, out float leaf)
    {
        leaf = 0; var c = At(p.x, p.z); float side = c.side, top = c.top, k = (c.id & 1023) * .37f, w = side - 1.5f + .022f * (p.y - 60) + 2.6f * N(p.y / 34 + k, k, 208) + 3.2f * S(Mathf.Clamp01((p.y / Mathf.Max(top, 1) - .55f) / .1f)) * ((c.id >> 5 & 7) < 3 ? -1 : .4f), lid = p.y - c.crown, rock = Smax(w, .8f * lid, 3), br = Span(p, out float lidB);
        if (span && br < 1e5f) { rock = Smax(rock, -Under(p), 6); if (br < 30) { if (br < rock) lid = Mathf.Max(lid, lidB); rock = Smin(rock, br, 7); } } if (rock >= 14) return rock - 8; if (rock < -14 - 2 * spacing) return rock + 8;
        var q = new Vector3(p.x + ox, p.y, p.z + oz); float cut = RockLayers.Blocks(q, 15, 5.2f, 3.4f, 3, 209, spacing) + RockLayers.Out(q, kQuartz, spacing); cut = Mathf.Clamp(cut, -6, 1.8f) * Mathf.Lerp(.35f, 1, Mathf.Clamp01(-lid / 14)); rock -= cut;
        float low = land + 10, l = TerrainNoise.Fbm3(q.x / 7, p.y / 5, q.z / 7, 2, 210) + .20f * Mathf.Clamp01(1 + lid / 30) + .14f * Mathf.Clamp01(1 - (p.y - low) / 40) + .10f * Beds(p.y); leaf = Mathf.Clamp01((l - .34f - .13f * Mathf.Clamp01((c.inl + 90) / 90) * Mathf.Clamp01(-lid / 12)) * 9); return rock - 2.1f * leaf;
    }
    public override Color Paint(float x, float z, float ground, float land) { float w = TerrainNoise.Fbm(x / 9, z / 9, 3, 213); return new Color(.09f + .05f * w, .145f + .06f * w, .05f + .02f * w, .85f * Whole(x, z)); }
}
