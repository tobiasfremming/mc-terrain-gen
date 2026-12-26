using System;
using UnityEngine;

// What people build with where they settle: stone where rock is at hand, clay where it is dry and the soil deep, wood near woods; straw for sheds, byres and granaries among others. The hamlets of the Mediterranean hills (Villages.Settle) are not asked and stay of stone.
// Any thread, the same for the same place
public static class BuiltPlaces
{
    public struct Near { public float stone, clay, wood, summer; public SiteGround rock; }       // 0..1 how much there is of each; deg C

    static float U(uint a, uint b) => (TerrainNoise.Hash(a, b, 41u) >> 8) * (1f / 16777216f);
    // How well trees grow there, by the numbers of the place alone: the plant solver is not made yet when settlements are
    public static float Woods(in SiteConditions c) => c.water ? 0f : SiteRules.Smooth(0.34f, 0.52f, c.moisture) * SiteRules.Smooth(0.95f, 0.85f, c.moisture) * SiteRules.Smooth(0.2f, 0.5f, c.soilDepth) * SiteRules.Smooth(8f, 11f, c.summer) * (1f - Mathf.Clamp01(c.salt * 1.5f));
    public static float Clay(in SiteConditions c) => c.water ? 0f : SiteRules.Smooth(0.46f, 0.32f, c.moisture) * SiteRules.Smooth(0.35f, 0.8f, c.soilDepth) * SiteRules.Smooth(14f, 19f, c.summer) * (1f - SiteRules.Smooth(0.5f, 0.8f, c.grounds[SiteGround.Sand]));

    public static Near At(SiteModel s, double x, double z)
    {
        var c = s.At(x, z); var o = new Near { summer = c.summer, clay = Clay(c), rock = SiteGround.Granite }; var mix = new GroundMix(); for (int k = 0; k < 8; k++)
        {
            float a = k * 0.7854f, r = (k & 1) == 0 ? 150f : 420f; var q = s.At(x + r * Mathf.Cos(a), z + r * Mathf.Sin(a)); float here = q.grounds[SiteGround.Scree]; for (var g = SiteGround.Sandstone; g <= SiteGround.DesertRock; g++) { here += q.grounds[g]; mix[g] += q.grounds[g]; }
            o.stone = Mathf.Max(o.stone, Mathf.Max(here, SiteRules.Smooth(12f, 26f, q.degrees))); o.wood += Woods(q) / 8f; o.clay = Mathf.Max(o.clay, 0.8f * Clay(q));
        }
        float most = 0.05f; for (var g = SiteGround.Sandstone; g <= SiteGround.DesertRock; g++) if (mix[g] > most) { most = mix[g]; o.rock = g; } return o;
    }

    // What the dwellings are of; null: dry stone, which wins where there is enough of it
    public static BuiltKind? Main(in Near n)
    {
        float stone = 1.1f * n.stone, wood = n.wood, clay = 1.05f * n.clay; if (stone >= 0.4f && stone >= wood && stone >= clay || Mathf.Max(wood, clay) < 0.2f) return n.stone >= 0.2f ? (BuiltKind?)null : BuiltKind.Straw; return clay > wood ? BuiltKind.Clay : BuiltKind.Log;
    }
    // And the sheds
    public static BuiltKind? Shed(in Near n, uint seed, BuiltKind? main) { float u = U(seed, 1), wood = 0.65f * n.wood, straw = SiteRules.Smooth(10f, 17f, n.summer) * 0.6f; return u < wood ? BuiltKind.Plank : u < wood + straw ? BuiltKind.Straw : main; }

    // Houses of logs, planks and clay, and the settlements of them: kept for later. Until then only huts of straw stand among those of stone
    public static bool wood = false;
    // What else than stone a settlement of dry stone has
    public static void Sheds(SiteModel s, Villages.Village v) { var n = At(s, v.x, v.z); if (wood) v.built = Furnish(v.plan, n, null); else Straw(v, 0.45f * SiteRules.Smooth(9f, 14f, n.summer)); }
    // Round huts of straw for this share of a settlement: mostly the small ones and those further out, never the largest. The low walls that would end at one are left out. Before anybody else reads the plan
    public static void Straw(Villages.Village v, float share)
    {
        var l = v.plan.houses; v.built = new BuiltHouse[l.Count]; if (v.lone) { if (U(v.seed, 51) < share) Put(0); return; } int large = 0, want = Mathf.RoundToInt(share * l.Count); for (int i = 1; i < l.Count; i++) if (Wide(l[i]) > Wide(l[large])) large = i;
        float Likes(int i) => U(l[i].seed, 52) + 0.9f * l[i].at.magnitude / v.plan.yard - 0.35f * Wide(l[i]); void Put(int i) { v.built[i] = BuiltHouse.Of(BuiltKind.Straw, l[i].seed, Wide(l[i]) - 0.05f); v.built[i].rock = v.rock; }
        for (int k = 0; k < want; k++) { int best = -1; for (int i = 0; i < l.Count; i++) if (i != large && v.built[i] == null && (best < 0 || Likes(i) > Likes(best))) best = i; if (best < 0) break; Put(best); }
        bool At(Vector2 p) { for (int i = 0; i < l.Count; i++) if (v.built[i] != null && (p - l[i].at).magnitude < Wide(l[i]) + 0.3f) return true; return false; } v.plan.walls.RemoveAll(w => At(w.a) || At(w.b));
    }
    // The house for each place of a plan; null where a stone hut stands. At most every third is a shed, and the largest never
    public static BuiltHouse[] Furnish(StoneVillage plan, in Near n, BuiltKind? main)
    {
        var o = new BuiltHouse[plan.houses.Count]; int large = 0, sheds = 0; for (int i = 1; i < o.Length; i++) if (Wide(plan.houses[i]) > Wide(plan.houses[large])) large = i;
        for (int i = 0; i < o.Length; i++)
        {
            var h = plan.houses[i]; float r = Wide(h); bool shed = i != large && 3 * (sheds + 1) <= o.Length && U(h.seed, 2) < (r < 2.7f ? 0.6f : 0.25f); if (shed) sheds++; var kind = shed ? Shed(n, h.seed, main) : main; if (kind == null) continue; o[i] = BuiltHouse.Of(kind.Value, h.seed, r - 0.05f); o[i].rock = n.rock;
        }
        return o;
    }
    static float Wide(in StoneVillage.House h) => h.hut.room + h.hut.wall;

    // A settlement for a square of the world where there is too little stone for one of stone (Villages.Best found none), or null
    public static Villages.Village Best(SiteModel s, int cx, int cz, uint seed)
    {
        if (!wood) return null; Villages.Village best = null; uint cell = TerrainNoise.Hash((uint)cx, (uint)cz, seed + 733u); for (uint i = 0; i < 24; i++)
        {
            double x = (cx + 0.06 + 0.88 * U(cell, 2u * i + 1u)) * Villages.Square, z = (cz + 0.06 + 0.88 * U(cell, 2u * i + 2u)) * Villages.Square; float near = s.water.FreshMetres(s.water.At(x, z)); if (near < 45f || near > 900f || s.water.rivers != null && s.water.rivers.At(x, z).edge < 45f || s.world.Height(x, z, 4) < 3f || s.WaterAt(x, z) != 0) continue;
            var c = s.At(x, z); if (c.water || c.degrees > 8f || c.summer < 9f || c.boils > 0f || c.moisture > 0.85f || c.salt > 0.6f || c.hollow > 0.6f || c.grounds[SiteGround.Ice] > 0.05f || c.grounds[SiteGround.Sulfur] > 0.1f) continue;
            var n = At(s, x, z); float fit = 0.35f * (1f - c.degrees / 8f) + 0.35f * Mathf.Max(n.wood, n.clay) + 0.3f * SiteRules.Smooth(900f, 120f, near); if (Mathf.Max(n.wood, n.clay) < 0.35f || Main(n) == null || fit < 0.5f || best != null && fit <= best.fit) continue;
            uint own = TerrainNoise.Hash(cell, i, 9u); var plan = new StoneVillage(own, 4 + (int)(U(own, 3) * 5f)); if (!Level(s, x, z, plan.yard + 5f)) continue; plan.walls.Clear(); best = new Villages.Village { x = x, z = z, seed = own, fit = fit, rock = n.rock, plan = plan, built = Furnish(plan, n, Main(n)) };
        }
        return best;
    }
    static bool Level(SiteModel s, double x, double z, float r)
    {
        float low = 1e9f, high = -1e9f; for (int k = 0; k < 12; k++) { float a = k * 0.5236f; double px = x + r * Mathf.Cos(a), pz = z + r * Mathf.Sin(a); if (s.WaterAt(px, pz) != 0) return false; float h = s.world.Height(px, pz, 7, 2f); low = Mathf.Min(low, h); high = Mathf.Max(high, h); } return high - low < 0.18f * r && low > 1.5f;
    }
}
