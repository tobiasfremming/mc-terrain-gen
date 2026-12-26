using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Where in the world the landforms of bare rock stand (RockForm): each where its climate, ground, height and the lie of the land are what the real one has. Their circles never meet, so a place has one of them or none.
// Any thread, the same for the same world. How to add one: the skill rock-form-placement
public sealed class RockForms
{
    public readonly List<RockForm> all = new List<RockForm>(); readonly Dictionary<(int, int), List<RockForm>> _at = new Dictionary<(int, int), List<RockForm>>(); const double kCell = 1000.0;
    public RockForms() { }
    bool Free(double mx, double mz) => At(mx, mz, out _, out _) is DolomiteMountains.Square;
    // The water of a pond there, m above the sea; NaN: none
    public float Pond(double mx, double mz) { float u = 9f; var p = mountains != null && Free(mx, mz) ? mountains.PondAt(mx, mz, out u) : null; return p != null && u < 1f ? p.level : float.NaN; }
    public DolomiteMountains mountains;        // they fill all the land of their rock that no other landform has taken; null: none
    public MediShores shores;        // along all the coasts of their climate that no landform has taken; null: none
    public bool None => all.Count == 0 && mountains == null && shores == null;
    public void Add(RockForm f)
    {
        all.Add(f); for (int j = (int)Math.Floor((f.z - f.reach) / kCell); j <= (int)Math.Floor((f.z + f.reach) / kCell); j++) for (int i = (int)Math.Floor((f.x - f.reach) / kCell); i <= (int)Math.Floor((f.x + f.reach) / kCell); i++) { if (!_at.TryGetValue((i, j), out var l)) _at[(i, j)] = l = new List<RockForm>(); l.Add(f); }
    }
    // The one whose circle a place of the map lies in, and where in it
    // spacing: m between the points asked for
    public RockForm At(double mx, double mz, out float x, out float z, float spacing = 0f)
    {
        x = z = 0f; if (_at.TryGetValue(((int)Math.Floor(mx / kCell), (int)Math.Floor(mz / kCell)), out var l)) foreach (var f in l) { x = (float)(mx - f.x); z = (float)(mz - f.z); if (x * x + z * z < f.reach * f.reach) return f; } var shore = shores?.At(mx, mz, spacing, out x, out z); if (shore != null) return shore; return mountains?.At(mx, mz, spacing, out x, out z);
    }
    // Those that reach into a box of the map
    public void Within(double x0, double z0, double x1, double z1, List<RockForm> o) { o.Clear(); foreach (var f in all) { double dx = Math.Max(0.0, Math.Max(x0 - f.x, f.x - x1)), dz = Math.Max(0.0, Math.Max(z0 - f.z, f.z - z1)); if (dx * dx + dz * dz < (double)f.reach * f.reach) o.Add(f); } }

    // ---- placing
    // kind; how wide it may get; m to the next of its kind; how likely at a place that fits; how far before others it chooses its place (large and rare ones)
    public readonly struct Rule { public readonly RockForm.Kind kind; public readonly float reach, apart, chance, first; public readonly bool small; public Rule(RockForm.Kind k, float r, float a, float c, float first = 0f, bool small = false) { kind = k; reach = r; apart = a; chance = c; this.first = first; this.small = small; } public int Seed(int s) => small ? s | MediIsland.kSmall : s; public bool Sea => IsSea(kind); }
    public static bool IsSea(RockForm.Kind k) => k == RockForm.Kind.MediIsland || k == RockForm.Kind.ThaiIsland || k == RockForm.Kind.Chalk;
    public static readonly Rule[] kRules =
    {
        new Rule(RockForm.Kind.MediIsland, 520f, 1300f, 0.9f), new Rule(RockForm.Kind.ThaiIsland, 660f, 5000f, 0.7f), new Rule(RockForm.Kind.Mesa, 1220f, 3000f, 0.9f), new Rule(RockForm.Kind.Arches, 132f, 3500f, 0.35f),
        new Rule(RockForm.Kind.Dolomite, 1260f, 2600f, 0f), new Rule(RockForm.Kind.Pillars, 930f, 6000f, 0.7f), new Rule(RockForm.Kind.Granite, 990f, 6000f, 0.6f), new Rule(RockForm.Kind.Karst, 1460f, 6000f, 0.6f), new Rule(RockForm.Kind.Chalk, 740f, 8000f, 0.7f),
        new Rule(RockForm.Kind.Canyon, 2772f, 12000f, 1f, 0.6f), new Rule(RockForm.Kind.MediHills, 1500f, 7000f, 0.6f),
        new Rule(RockForm.Kind.MediIsland, 215f, 460f, 0.9f, -3f, true),       // the small ones, in what room is left
    };
    static readonly Rule kRift = new Rule(RockForm.Kind.Rift, 500f, 1040f, 1f);       // not looked for: they stand where the plates part
    public static RockForm Make(RockForm.Kind k, int seed)
    {
        switch (k) { case RockForm.Kind.MediIsland: return new MediIsland(seed); case RockForm.Kind.ThaiIsland: return new ThaiIsland(seed); case RockForm.Kind.Mesa: return new Mesa(seed); case RockForm.Kind.Arches: return new Arches(seed); case RockForm.Kind.Dolomite: return new Dolomites(seed); case RockForm.Kind.Pillars: return new Pillars(seed); case RockForm.Kind.Granite: return new Peaks(seed, false); case RockForm.Kind.Karst: return new Peaks(seed, true); case RockForm.Kind.Chalk: return new Chalk(seed); case RockForm.Kind.Canyon: return new Canyon(seed); case RockForm.Kind.MediHills: return new MediHills(seed); case RockForm.Kind.Rift: return new Rift(seed); } return null;
    }

    static float In(float v, float none0, float all0, float all1, float none1) => SiteRules.Smooth(none0, all0, v) * SiteRules.Smooth(none1, all1, v);
    // 0..1: do the climate and the rock of the place itself suit it? The lie of the land is asked after: Survey
    public static float Fit(RockForm.Kind k, in SiteConditions c, float canyon, float dolomite)
    {
        float swing = c.summer - c.winter; if (c.warm > 0.05f || c.boils > 0f) return 0f; switch (k)
        {
            case RockForm.Kind.MediIsland: case RockForm.Kind.MediHills: case RockForm.Kind.MediShore: return In(c.summer, 18f, 21f, 29f, 32f) * In(c.winter, 2f, 5f, 16f, 19f) * In(c.rain, 200f, 320f, 900f, 1150f);
            case RockForm.Kind.ThaiIsland: return SiteRules.Smooth(20f, 23f, c.mean) * SiteRules.Smooth(16f, 19f, c.winter) * SiteRules.Smooth(1100f, 1500f, c.rain);
            case RockForm.Kind.Chalk: return In(c.mean, 4f, 7f, 13f, 15.5f) * SiteRules.Smooth(-5f, -1f, c.winter) * In(c.rain, 380f, 520f, 1200f, 1600f);
            case RockForm.Kind.Canyon: case RockForm.Kind.Mesa: case RockForm.Kind.Arches: return Mathf.Max(canyon, c.grounds[SiteGround.Sandstone] + c.grounds[SiteGround.DesertRock]) * SiteRules.Smooth(480f, 330f, c.rain) * SiteRules.Smooth(12f, 19f, c.summer);
            case RockForm.Kind.Dolomite: return dolomite * SiteRules.Smooth(350f, 550f, c.rain) * In(c.summer, 2f, 7f, 20f, 25f);
            case RockForm.Kind.Pillars: return In(c.mean, 10f, 13f, 21f, 23f) * SiteRules.Smooth(950f, 1250f, c.rain) * In(c.height, 60f, 160f, 1000f, 1400f) * (1f - dolomite);
            case RockForm.Kind.Granite: return In(c.mean, 3f, 6f, 15f, 18f) * SiteRules.Smooth(780f, 1000f, c.rain) * SiteRules.Smooth(120f, 280f, c.height) * (1f - dolomite);
            case RockForm.Kind.Karst: return SiteRules.Smooth(16f, 18.5f, c.mean) * SiteRules.Smooth(1000f, 1350f, c.rain) * In(c.height, 2f, 8f, 260f, 420f);
        }
        return 0f;
    }
    // The most the ground may stray from the plane under it (m, the middle of all), stand over it (m), and how much that plane may lean
    static void Lie(RockForm.Kind k, out float stray, out float over, out float lean) { switch (k) { case RockForm.Kind.Mesa: stray = 16f; over = 45f; lean = 0.05f; break; case RockForm.Kind.Arches: stray = 3f; over = 7f; lean = 0.08f; break; case RockForm.Kind.Dolomite: stray = 105f; over = 190f; lean = 0.12f; break; case RockForm.Kind.Karst: stray = 14f; over = 40f; lean = 0.02f; break; case RockForm.Kind.Canyon: stray = 150f; over = 380f; lean = 0.02f; break; case RockForm.Kind.MediHills: stray = 38f; over = 95f; lean = 0.04f; break; case RockForm.Kind.Rift: stray = 60f; over = 140f; lean = 0.3f; break; default: stray = 50f; over = 110f; lean = 0.10f; break; } }

    public sealed class Site { public double x, z; public Rule rule; public float fit, level; public Vector2 lean; public float turn; public int seed; }
    // Is all the ground it would cover right: sea of the right depth, or dry land without a river, near enough to a plane? The plane: least squares over rings of places
    public static bool Survey(SiteModel s, in Rule r, double x, double z, float reach, out float level, out Vector2 lean, out string why)
    {
        level = 0f; lean = Vector2.zero; why = "off the map"; if (x < reach + 200f || z < reach + 200f || x > s.world.SizeX - reach - 200f || z > s.world.SizeZ - reach - 200f) return false; const int rings = 6, round = 16; float sum = 0f, sxx = 0f, sx = 0f, sz = 0f; int n = 0; bool deep = s.world.Height(x, z, 4) < 0f; var h = new float[rings * round + 1]; var at = new Vector2[h.Length];
        for (int i = 0; i < h.Length; i++)
        {
            float q = i == 0 ? 0f : reach * ((i - 1) / round + 1) / rings, a = i * 6.2832f / round + 0.2f * ((i - 1) / round); at[i] = new Vector2(q * Mathf.Cos(a), q * Mathf.Sin(a)); double px = x + at[i].x, pz = z + at[i].y; h[i] = s.world.Height(px, pz, 4); bool inner = q < 0.7f * reach; if (r.kind == RockForm.Kind.Dolomite && q > 0.7f * reach && h[i] > 1.5f) goto counts;      // out there it only adds some scree to what is there
            if (r.kind == RockForm.Kind.Rift && deep) { why = "too shallow"; if (h[i] > -70f) return false; }
            else if (r.Sea) { why = "too shallow"; bool medi = r.kind == RockForm.Kind.MediIsland; if (h[i] > (medi ? inner ? -4f : -1.5f : inner ? -9f : -5f)) return false; why = "too deep"; if (h[i] < (r.kind == RockForm.Kind.Chalk ? -220f : -290f)) return false; }
            else { why = "water"; if (h[i] < 1.5f || s.WaterAt(px, pz) != 0) return false; if (s.water.rivers != null) { var w = s.water.rivers.At(px, pz); if (w.near && w.edge < 25f) return false; } if (s.world.ShoreAt(px, pz).on > 0f) return false; }
            counts: sum += h[i]; sx += h[i] * at[i].x; sz += h[i] * at[i].y; sxx += at[i].x * at[i].x; n++;
        }
        if (r.Sea) { why = "far from any coast"; bool close = r.kind == RockForm.Kind.MediIsland; for (float d = close ? reach : reach + 300f; d < (close ? reach + 800f : 4500f); d += close ? 200f : 500f) for (int k = 0; k < 12; k++) if (s.world.Height(x + d * Mathf.Cos(k * 0.5236f), z + d * Mathf.Sin(k * 0.5236f), 3) > 2f) return true; return false; }
        level = sum / n; lean = new Vector2(sx, sz) / sxx; Lie(r.kind, out float stray, out float over, out float most); lean = Vector2.ClampMagnitude(lean, most); float off = 0f, worst = 0f; for (int i = 0; i < n; i++) { float d = h[i] - level - lean.x * at[i].x - lean.y * at[i].y; off += d * d; worst = Mathf.Max(worst, d); } why = "uneven"; if (Mathf.Sqrt(off / n) >= stray || worst >= over) return false; if (r.kind == RockForm.Kind.Rift && deep) return true;
        why = "water"; for (int i = 0; i < 500; i++) { double a = i * 2.399963, q = reach * Math.Sqrt((i + 0.5) / 500.0), px = x + q * Math.Cos(a), pz = z + q * Math.Sin(a); if (r.kind == RockForm.Kind.Dolomite && q > 0.7 * reach) continue; if (s.world.Height(px, pz, 4) < 0f || s.WaterAt(px, pz) != 0) return false; } return true;      // the rings alone let a narrow river through
    }

    public const double Square = 2500.0; const int kTries = 30;
    // clear: places of the map (m) with how far to stay from them (z)
    public RockForms(SiteModel s, Villages villages, IList<Vector3> clear = null, uint seed = 1, Func<bool> stop = null, IList<Vector4> parting = null)
    {
        int w = (int)(s.world.SizeX / Square), d = (int)(s.world.SizeZ / Square), next = -1; var found = new List<Site>[w * d]; Exception wrong = null;
        void Go() { try { int i; while ((i = Interlocked.Increment(ref next)) < found.Length && (stop == null || !stop())) found[i] = Look(s, i % w, i / w, seed); } catch (Exception e) { wrong = e; } }
        var t = new Thread[2]; for (int k = 0; k < t.Length; k++) { t[k] = new Thread(Go) { IsBackground = true, Name = "Rock forms" }; t[k].Start(); } Go(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("landforms: " + wrong.Message, wrong);
        var sorted = new List<Site>(); if (parting != null) for (int i = 0; i < parting.Count; i++) { double x = Math.Round(parting[i].x), z = Math.Round(parting[i].y); if (Survey(s, kRift, x, z, kRift.reach, out float level, out var lean, out _)) sorted.Add(new Site { x = x, z = z, rule = kRift, fit = 2f, level = level, lean = lean, turn = parting[i].z, seed = (int)(TerrainNoise.Hash((uint)x, (uint)z, seed + 41u) & 0xFFFFF) }); }       // rarer than the climates, so they come first
        foreach (var l in found) if (l != null) sorted.AddRange(l); sorted.Sort((a, b) => a.fit != b.fit ? b.fit.CompareTo(a.fit) : a.x != b.x ? a.x.CompareTo(b.x) : a.z.CompareTo(b.z));       // the best places first
        foreach (var c in sorted)
        {
            if (stop != null && stop()) return; bool free = true; foreach (var f in all) { double dx = f.x - c.x, dz = f.z - c.z, q = Math.Sqrt(dx * dx + dz * dz); if (q < f.reach + c.rule.reach + 40f || f.kind == c.rule.kind && q < c.rule.apart) { free = false; break; } } if (!free) continue;
            if (clear != null) foreach (var p in clear) if ((p.x - c.x) * (p.x - c.x) + (p.y - c.z) * (p.y - c.z) < (c.rule.reach + p.z) * (c.rule.reach + p.z)) free = false; if (villages != null) foreach (var v in villages.all) if ((v.x - c.x) * (v.x - c.x) + (v.z - c.z) * (v.z - c.z) < (c.rule.reach + v.Clear + 60f) * (double)(c.rule.reach + v.Clear + 60f)) free = false; if (!free) continue;
            var o = c.rule.kind == RockForm.Kind.Rift ? new Rift(c.seed, c.turn, SiteRules.Smooth(-6f, 1f, s.At(c.x, c.z).mean)) : Make(c.rule.kind, c.seed); if (o.reach > c.rule.reach) continue; o.x = c.x; o.z = c.z; o.level = c.level; o.leanX = c.lean.x; o.leanZ = c.lean.y; Add(o);
        }
        var taken = new List<Vector3>(); foreach (var f in all) taken.Add(new Vector3((float)f.x, (float)f.z, f.reach)); if (clear != null) taken.AddRange(clear); if (villages != null) foreach (var v in villages.all) taken.Add(new Vector3((float)v.x, (float)v.z, v.Clear + 60f)); mountains = new DolomiteMountains(s, taken, seed);       // dolomite is not placed: its mountains are there already
        shores = new MediShores(s, taken, mountains);
    }
    // Where the plates of this world part: place (m), the way the line runs from north, how fast. null: worked out for another world, so not to be used
    public static List<Vector4> Parting(byte[] parting, byte[] world)
    {
        if (parting == null || parting.Length < 12 || parting[0] != 'P' || parting[3] != '1') return null; int cells = BitConverter.ToInt32(world, 4) * BitConverter.ToInt32(world, 8); uint sum = 0; for (int i = 0; i < cells; i++) sum += (uint)(world[28 + 2 * i] | world[29 + 2 * i] << 8); if (sum != BitConverter.ToUInt32(parting, 4)) return null;
        var o = new List<Vector4>(); int n = BitConverter.ToInt32(parting, 8); for (int i = 0; i < n; i++) { int k = 12 + 16 * i; o.Add(new Vector4(BitConverter.ToSingle(parting, k), BitConverter.ToSingle(parting, k + 4), BitConverter.ToSingle(parting, k + 8), BitConverter.ToSingle(parting, k + 12))); } return o;
    }
    static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);
    static List<Site> Look(SiteModel s, int cx, int cz, uint seed)
    {
        var o = new List<Site>(); uint cell = TerrainNoise.Hash((uint)cx, (uint)cz, seed + 733u); for (uint i = 0; i < kTries; i++)
        {
            double x = Math.Round((cx + U(cell, i, 1)) * Square), z = Math.Round((cz + U(cell, i, 2)) * Square); float h = s.world.Height(x, z, 4); bool sea = h < -4f; if (!sea && h < 2f) continue; var c = s.At(x, z); if (sea != c.water) continue; float canyon = s.world.Layer(WorldData.Kind.Canyon, x, z), dolomite = s.world.Layer(WorldData.Kind.Dolomite, x, z);
            for (int k = 0; k < kRules.Length; k++) { var r = kRules[k]; if (r.Sea != sea || U(cell, (uint)k, 3) >= r.chance) continue; float fit = Fit(r.kind, c, canyon, dolomite); if (fit < 0.4f || !Survey(s, r, x, z, r.reach, out float level, out var lean, out _)) continue; o.Add(new Site { x = x, z = z, rule = r, fit = fit + r.first + 0.2f * U(cell, i, 20u + (uint)k), level = level, lean = lean, seed = r.Seed((int)(TerrainNoise.Hash(cell, i, 40u + (uint)k) & 0xFFFFF)) }); }
        }
        return o;
    }

    // A place to see it from and one to look at, m from its middle: where the form itself says, or outside its rock, over the sea or on the most open side
    public static Vector2 View(RockForm f, Func<float, float, float> land, out Vector2 to)
    {
        if (f.Stand(out var stand, out to)) return stand; to = Vector2.zero; bool sea = IsSea(f.kind); var best = Vector2.zero; float most = -1e9f; for (int i = 0; i < 16; i++) { float a = i * 0.3927f; for (float q = 1.15f; q > 0.6f; q -= 0.1f) { var p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * f.reach * q; float l = land(p.x, p.y) - f.Level(p.x, p.y), g = q < 1f ? f.Ground(p.x, p.y, l) : l; if (!sea && l + f.Level(p.x, p.y) < 1f || q < 1f && f.Rock(new Vector3(p.x, g + 2f, p.y), l, 1f, out _) < 12f) continue; float fit = 0.5f * Mathf.Clamp(l, -40f, 40f) - 60f * Mathf.Abs(q - (sea ? 0.85f : 1.1f)) + 12f * Vector2.Dot(p.normalized, new Vector2(0f, -1f)); if (fit > most) { most = fit; best = p; } } } return best;       // the sun is in the south
    }
    // From above, where only the top of the rock is seen: linear colours, in the order of Kind
    static readonly Color[] kAbove = { new Color(.27f, .26f, .15f), new Color(.075f, .12f, .035f), new Color(.43f, .235f, .14f), new Color(.10f, .15f, .055f), new Color(.44f, .41f, .35f), new Color(.21f, .22f, .135f), new Color(.10f, .16f, .055f), new Color(.36f, .23f, .15f), new Color(.24f, .24f, .13f), new Color(.15f, .19f, .06f), new Color(.46f, .27f, .17f), new Color(.42f, .38f, .28f), new Color(.40f, .37f, .29f) };
    public static Color Above(RockForm f) => kAbove[(int)f.kind];
}
