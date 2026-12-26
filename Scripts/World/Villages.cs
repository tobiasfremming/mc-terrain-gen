using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Where the world has settlements of stone huts (RockPiles/StoneVillage.cs): on dry, fairly level ground, near fresh water but not in reach of a flood, with loose rock near by to build from, and warm enough to live.
// At most one in each square of the world, at its best place. Any thread, the same for the same world
public sealed class Villages
{
    public sealed class Village { public double x, z; public uint seed; public float fit; public SiteGround rock; public StoneVillage plan; public bool lone; public BuiltHouse[] built; public float Clear => plan.yard + (lone ? 2.5f : 9f); }      // lone: one hut out in the fields
    public const double Square = 4500.0; const float kLeast = 0.55f; const int kTries = 40;
    public readonly List<Village> all = new List<Village>(); readonly Dictionary<(int, int), List<Village>> _at = new Dictionary<(int, int), List<Village>>();

    static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);
    public Villages() { }
    public Villages(SiteModel s, uint seed = 1, Func<bool> stop = null)
    {
        int w = (int)(s.world.SizeX / Square), h = (int)(s.world.SizeZ / Square), next = -1; var found = new Village[w * h]; Exception wrong = null;
        void Go() { try { int i; while ((i = Interlocked.Increment(ref next)) < found.Length && (stop == null || !stop())) found[i] = Best(s, i % w, i / w, seed); } catch (Exception e) { wrong = e; } }
        var t = new Thread[2]; for (int k = 0; k < t.Length; k++) { t[k] = new Thread(Go) { IsBackground = true, Name = "Villages" }; t[k].Start(); } Go(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("settlements: " + wrong.Message, wrong); foreach (var v in found) if (v != null) Add(v);
    }
    // In every square it reaches into
    public void Add(Village v) { all.Add(v); double r = v.plan.yard + 45.0; var (i0, j0) = Key(v.x - r, v.z - r); var (i1, j1) = Key(v.x + r, v.z + r); for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) { if (!_at.TryGetValue((i, j), out var l)) _at[(i, j)] = l = new List<Village>(); l.Add(v); } }
    // The hamlets of the Mediterranean hills, and the lone huts in their groves and fields. Before anybody else reads this
    public void Settle(RockForms forms)
    {
        foreach (var f in forms.all) if (f is MediHills m) foreach (var h in m.Hamlets)
        {
            void Put(Vector2 at, uint seed, int huts) { var v = new Village { x = f.x + at.x, z = f.z + at.y, seed = seed, fit = 1f, rock = f.Stone, plan = StoneVillage.Scattered(seed, huts), lone = huts == 1 }; BuiltPlaces.Straw(v, huts == 1 ? 0.4f : 0.5f); Add(v); } Put(h.at, h.seed, h.huts);
            int want = 3 + (int)(5f * U(h.seed, 1, 31)); var had = new List<Vector2>(); for (uint k = 0; k < 60 && had.Count < want; k++) { float a = 6.2832f * U(h.seed, k, 32), d = Mathf.Lerp(h.yard + 45f, 0.9f * h.reach, U(h.seed, k, 33)); var at = h.at + d * new Vector2(Mathf.Cos(a), Mathf.Sin(a)); if (!m.Room(at.x, at.y) || had.Exists(q => (q - at).sqrMagnitude < 8100f)) continue; had.Add(at); Put(at, TerrainNoise.Hash(h.seed, k, 34u), 1); }
        }
    }
    static (int, int) Key(double x, double z) => ((int)Math.Floor(x / Square), (int)Math.Floor(z / Square));

    static Village Best(SiteModel s, int cx, int cz, uint seed)
    {
        Village best = null; uint cell = TerrainNoise.Hash((uint)cx, (uint)cz, seed + 311u);
        for (uint i = 0; i < kTries; i++)
        {
            double x = (cx + 0.06 + 0.88 * U(cell, i, 1)) * Square, z = (cz + 0.06 + 0.88 * U(cell, i, 2)) * Square; float near = s.water.FreshMetres(s.water.At(x, z)); if (near < 45f || near > 900f || s.water.rivers != null && s.water.rivers.At(x, z).edge < 45f || s.world.Height(x, z, 4) < 3f || s.WaterAt(x, z) != 0) continue;
            float fit = Fit(s, x, z, near, out var rock); if (fit < kLeast || best != null && fit <= best.fit) continue; uint own = TerrainNoise.Hash(cell, i, 9u); int huts = 4 + (int)(U(own, 1, 3) * 5f); var plan = new StoneVillage(own, huts); if (Level(s, x, z, plan.yard + 5f)) best = new Village { x = x, z = z, seed = own, fit = fit, rock = rock, plan = plan };
        }
        if (best != null) BuiltPlaces.Sheds(s, best); else best = BuiltPlaces.Best(s, cx, cz, seed); return best;
    }
    // 0 nobody would live here .. 1 the best
    public static float Fit(SiteModel s, double x, double z, float toWater, out SiteGround rock)
    {
        rock = SiteGround.Granite; var c = s.At(x, z); if (c.water || c.degrees > 8f || c.summer < 9f || c.boils > 0f || c.moisture > 0.85f || c.salt > 0.6f || c.hollow > 0.6f || c.grounds[SiteGround.Ice] > 0.05f || c.grounds[SiteGround.Sand] > 0.6f || c.grounds[SiteGround.Sulfur] > 0.1f) return 0f;
        var mix = new GroundMix(); float stone = 0f; for (int k = 0; k < 8; k++) { float a = k * 0.7854f, r = (k & 1) == 0 ? 150f : 420f; var q = s.At(x + r * Mathf.Cos(a), z + r * Mathf.Sin(a)); float here = q.grounds[SiteGround.Scree]; for (var g = SiteGround.Sandstone; g <= SiteGround.DesertRock; g++) { here += q.grounds[g]; mix[g] += q.grounds[g]; } stone = Mathf.Max(stone, Mathf.Max(here, SiteRules.Smooth(12f, 26f, q.degrees))); }
        if (stone < 0.2f) return 0f; float most = 0.05f; if (s.world.Layer(WorldData.Kind.Dolomite, x, z) > 0.5f) rock = SiteGround.Dolomite; else if (s.world.Layer(WorldData.Kind.Canyon, x, z) > 0.5f) rock = SiteGround.Sandstone; for (var g = SiteGround.Sandstone; g <= SiteGround.DesertRock; g++) if (mix[g] > most) { most = mix[g]; rock = g; }
        return 0.35f * (1f - c.degrees / 8f) + 0.35f * Mathf.Min(1f, stone) + 0.3f * SiteRules.Smooth(900f, 120f, toWater);
    }
    static bool Level(SiteModel s, double x, double z, float r)
    {
        float low = 1e9f, high = -1e9f; for (int k = 0; k < 12; k++) { float a = k * 0.5236f; double px = x + r * Mathf.Cos(a), pz = z + r * Mathf.Sin(a); if (s.WaterAt(px, pz) != 0) return false; float h = s.world.Height(px, pz, 7, 2f); low = Mathf.Min(low, h); high = Mathf.Max(high, h); } return high - low < 0.22f * r && low > 1.5f;
    }

    // The nearest of those that reach into this square
    public Village At(double x, double z) { if (!_at.TryGetValue(Key(x, z), out var l)) return null; Village o = null; double best = 1e30; foreach (var v in l) { double d = Math.Sqrt((v.x - x) * (v.x - x) + (v.z - z) * (v.z - z)) - v.plan.yard; if (d < best) { best = d; o = v; } } return o; }
    public Village Nearest(double x, double z, double from = 0.0) { Village o = null; double best = 1e30; foreach (var v in all) { if (v.lone) continue; double d = (v.x - x) * (v.x - x) + (v.z - z) * (v.z - z); if (d < best && d >= from * from) { best = d; o = v; } } return o; }
    // No tree grows here
    public bool Cleared(double x, double z) { var v = At(x, z); if (v == null) return false; double dx = x - v.x, dz = z - v.z; float r = v.Clear; return dx * dx + dz * dz < r * r; }
    // 0..1: bare trodden earth, in the yard, round the huts and out through the gap
    public float Trodden(double x, double z)
    {
        var v = At(x, z); if (v == null) return 0f; float px = (float)(x - v.x), pz = (float)(z - v.z), r = Mathf.Sqrt(px * px + pz * pz); if (r > v.plan.yard + 40f || v.lone) return 0f; if (v.plan.lanes.Count > 0) { float m = TerrainNoise.Fbm((float)(x % 4096.0) * 0.23f, (float)(z % 4096.0) * 0.23f, 3, 3u); return Mathf.Max(SiteRules.Smooth(1.5f, 0.1f, v.plan.Street(new Vector2(px, pz)) + 1.2f * m), 0.45f * SiteRules.Smooth(1f, 0.6f, r / v.plan.yard + 0.6f * m)); } float n = TerrainNoise.Fbm((float)(x % 4096.0) * 0.23f, (float)(z % 4096.0) * 0.23f, 3, 3u), o = SiteRules.Smooth(0.95f, 0.5f, r / v.plan.yard + 0.5f * n);
        float along = px * v.plan.gate.x + pz * v.plan.gate.y, off = Mathf.Abs(px * v.plan.gate.y - pz * v.plan.gate.x + 2.5f * Mathf.Sin(along * 0.11f)); if (along > 0f) o = Mathf.Max(o, SiteRules.Smooth(1.7f, 0.6f, off + 1.2f * n) * SiteRules.Smooth(v.plan.yard + 38f, v.plan.yard + 8f, along)); return o;
    }
}
