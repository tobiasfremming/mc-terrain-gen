using System;
using System.Collections.Generic;
using UnityEngine;

// How big a species gets and how it deals with shade
[Serializable]
public struct PlantForm
{
    [Min(0.1f), Tooltip("Metres, the youngest or most stunted that is planted.")] public float least;
    [Min(0.1f), Tooltip("Metres, full grown on a good place.")] public float height;
    [Min(0.1f), Tooltip("Metres from the trunk to the edge of its crown, full grown.")] public float crown;
    [Range(0f, 1f), Tooltip("How dark it is under it.")] public float casts;
    [Range(0f, 1f), Tooltip("How much shade it grows in.")] public float stands;
}
public struct PlantKind { public PlantAsks asks; public float wind; public PlantForm form; public bool tree; public float leads; }

// One plant in the world. room: metres it keeps for itself, more than its crown where the ground is poor and the roots must reach far; toward: degrees from east to north, where the strong winds push it; strong: m/s, what the other trees leave of it
public struct PlantSpot { public double x, z; public int kind; public float height, crown, room, fit, age, strong, toward; public uint seed; }

// What the solver asks of the world
public interface ISites { SiteConditions At(double mx, double mz); bool Wet(double mx, double mz); }
public sealed class WorldSites : ISites
{
    readonly SiteModel _m; public WorldSites(SiteModel m) { _m = m; }
    public SiteConditions At(double mx, double mz) => _m.At(mx, mz); public bool Wet(double mx, double mz) => _m.WaterAt(mx, mz) != 0;
}

[Serializable]
public class PlantSolverParams
{
    public uint seed = 1;
    [Range(0f, 1f), Tooltip("How often dry land burns. Woods take the land that suits them; what is open there has one of these reasons.")] public float fires = 0.5f;
    [Range(0f, 1f), Tooltip("How often storms throw trees, on windy land.")] public float storms = 0.5f;
    [Range(0f, 1f), Tooltip("How much good, level land animals keep open.")] public float grazing = 0.5f;
    [Range(20f, 300f), Tooltip("Metres: the size of a stand, where one kind leads and the trees are of an age.")] public float standSize = 90f;
    [Range(0f, 0.5f), Tooltip("Share of plants that are of another kind than their stand.")] public float strays = 0.1f;
    [Range(0f, 1f), Tooltip("How much ground shrubs take where they suit.")] public float thickets = 0.22f;
    [Range(0.4f, 1.2f), Tooltip("How much room a crown keeps to the next: 1 they touch, less they grow into each other.")] public float room = 0.85f;
    public PlantSolverParams Copy() => (PlantSolverParams)MemberwiseClone();
}

// Decides where every single tree and shrub stands. The answer depends on the place alone: not on who asks, from where, or in what order. Any thread. SITE.md, "The solver".
public sealed class PlantSolver
{
    public const double Tile = 128.0; const int kNodes = 16, kRounds = 4, kTreeSide = 32, kShrubSide = 80; const double kStep = Tile / kNodes; const float kBiggest = 1.08f;
    readonly PlantKind[] _k; readonly ISites _s; readonly PlantSolverParams _p; readonly int _w; readonly int[] _trees, _shrubs;
    readonly Dictionary<(int, int), float[]> _blocks = new Dictionary<(int, int), float[]>(); readonly Queue<(int, int)> _old = new Queue<(int, int)>(); const int kKeep = 1200;

    public PlantSolver(PlantKind[] kinds, ISites sites, PlantSolverParams p)
    {
        _k = (PlantKind[])kinds.Clone(); _s = sites; _p = p.Copy(); _w = 2 * kinds.Length + 4; past = new PlantPast(sites, _p); var t = new List<int>(); var u = new List<int>(); for (int i = 0; i < kinds.Length; i++) (kinds[i].tree ? t : u).Add(i); _trees = t.ToArray(); foreach (int i in _trees) _over = Mathf.Max(_over, kinds[i].form.crown * kBiggest); _shrubs = u.ToArray();
    }

    public readonly PlantPast past;

    // All plants whose foot is on tile (tx, tz), 128 m wide, trees first
    public List<PlantSpot> At(int tx, int tz) { var o = new List<PlantSpot>(Settled(tx, tz, 1)); o.AddRange(Settled(tx, tz, 2)); return o; }
    public List<PlantSpot> Trees(int tx, int tz) => Settled(tx, tz, 1); public List<PlantSpot> Low(int tx, int tz) => Settled(tx, tz, 2);      // the one half and the other; not to be changed
    // 0..1: how much of the land there lies under crowns, without planting it; share: of each kind, together 1. stands: the kind that leads just there, else the mean of many stands
    public float Woods(double x, double z, in SiteConditions c, bool stands, float[] share)
    {
        Array.Clear(share, 0, share.Length); if (c.water || _trees.Length == 0) return 0f; float years = PlantPast.kLong, grazed = 0f; if (stands) years = past.At(x, z, c.moisture, out grazed); float old = Mathf.Clamp01(years / 120f), cover = 0f; int n = stands ? 1 : 8; uint first = Stand(x, z, _p.standSize); var fits = new float[_k.Length]; bool some = false;
        foreach (int k in _trees) { fits[k] = PlantFit.Of(PlantFit.Rest(_k[k].asks, c, out float sum, out _), sum, _k[k].wind, c.wind.strong); some |= fits[k] >= PlantFit.kGrows; } if (!some) return 0f;
        for (int i = 0; i < n; i++)
        {
            uint who = first + (uint)i * 7919u; int best = -1; float most = 0f; foreach (int k in _trees) { if (fits[k] < PlantFit.kGrows) continue; float score = fits[k] * (0.55f + 0.45f * Mathf.Lerp(1f - _k[k].asks.crowds, _k[k].asks.crowds, old)) * (0.55f + 0.9f * U(TerrainNoise.Hash(who, (uint)k, 21u))); if (score > most) { most = score; best = k; } }
            if (best < 0) continue; float f = fits[best], chance = SiteRules.Smooth(PlantFit.kGrows, 0.7f, f) * Mathf.Lerp(0.04f, 1f, f) * SiteRules.Smooth(4f, 30f, years) * (1f - 0.988f * grazed), crown = _k[best].form.crown * Mathf.Lerp(0.35f, 0.8f, f), here = kClosed * (1f - Mathf.Exp(-chance * crown * crown * kSpread)); share[best] += here; cover += here;
        }
        if (cover <= 0f) return 0f; for (int k = 0; k < share.Length; k++) share[k] /= cover; return cover / n;
    }
    const float kClosed = 0.62f, kSpread = 0.2f;       // fitted to what is planted: WorldTreesTests
    public List<PlantSpot> Within(double x0, double z0, double x1, double z1) => Gather(x0, z0, x1, z1, At);

    // ---- three passes: 0 the trees that stand the open wind, 1 those that only grow behind them (and what is left of the room), 2 the shrubs under and between.
    // Each works on tiles, and a tile is kept: what may grow on it, and what does. Both are the same whoever asks first
    sealed class May { public PlantSpot[] c; public bool[] some; }
    readonly float _over; readonly Dictionary<(int, int, int), object> _kept = new Dictionary<(int, int, int), object>(); readonly Queue<(int, int, int)> _oldest = new Queue<(int, int, int)>();
    T Kept<T>(int tx, int tz, int what, Func<T> make) where T : class
    {
        var key = (tx, tz, what); lock (_kept) if (_kept.TryGetValue(key, out var have)) return (T)have; var l = make(); lock (_kept) if (!_kept.ContainsKey(key)) { _kept[key] = l; _oldest.Enqueue(key); if (_oldest.Count > 5 * kKeep) _kept.Remove(_oldest.Dequeue()); } return l;
    }
    static List<PlantSpot> Gather(double x0, double z0, double x1, double z1, Func<int, int, List<PlantSpot>> tile)
    {
        var o = new List<PlantSpot>(); for (int j = (int)Math.Floor(z0 / Tile); j * Tile < z1; j++) for (int i = (int)Math.Floor(x0 / Tile); i * Tile < x1; i++) foreach (var t in tile(i, j)) if (t.x >= x0 && t.x < x1 && t.z >= z0 && t.z < z1) o.Add(t); return o;
    }
    Canopy Round(int tx, int tz, double m, int pass) => new Canopy(Gather(tx * Tile - m, tz * Tile - m, (tx + 1) * Tile + m, (tz + 1) * Tile + m, (i, j) => Settled(i, j, pass)), _over, _k);
    Canopy First(int tx, int tz) => Kept(tx, tz, 6, () => Round(tx, tz, Canopy.kLee + _over, 0));

    // What stands on a tile after a pass; after pass 1 with the trees of pass 0
    List<PlantSpot> Settled(int tx, int tz, int pass) => Kept(tx, tz, 3 + pass, () =>
    {
        var o = new List<PlantSpot>(); var kinds = pass < 2 ? _trees : _shrubs; if (kinds.Length == 0) return o; int side = pass < 2 ? kTreeSide : kShrubSide; float cell = (float)(Tile / side), far = Farthest(kinds); int m = Mathf.CeilToInt((2 * kRounds - 1) * far / cell) + 1, w = side + 2 * m; var c = new PlantSpot[w * w]; var state = new byte[w * w];
        for (int bz = Floor(-m, side); bz <= Floor(side + m - 1, side); bz++)
            for (int bx = Floor(-m, side); bx <= Floor(side + m - 1, side); bx++)
            {
                int nx = tx + bx, nz = tz + bz, sx = bx * side + m, sz = bz * side + m; var from = Kept(nx, nz, pass, () => Possible(nx, nz, pass));
                for (int j = Math.Max(0, sz); j < Math.Min(w, sz + side); j++) for (int i = Math.Max(0, sx); i < Math.Min(w, sx + side); i++) { int e = (j - sz) * side + i - sx; if (from.some[e]) { c[j * w + i] = from.c[e]; state[j * w + i] = 1; } }
            }
        Settle(c, state, w, w, Mathf.CeilToInt(far / cell)); if (pass == 1) { var first = First(tx, tz); foreach (var t in Settled(tx, tz, 0)) { var q = t; q.strong *= first.Calm(t.x, t.z, t.toward); o.Add(q); } }
        for (int j = m; j < m + side; j++) for (int i = m; i < m + side; i++) if (state[j * w + i] == 2) o.Add(c[j * w + i]); return o;
    });

    // ---- the places, asked every 8 m and kept: how each kind does but for the wind, the strong wind and where it goes
    float[] Block(int bx, int bz)
    {
        lock (_blocks) if (_blocks.TryGetValue((bx, bz), out var have)) return have; var b = new float[kNodes * kNodes * _w];
        for (int j = 0; j < kNodes; j++)
            for (int i = 0; i < kNodes; i++)
            {
                var c = _s.At((bx * kNodes + i) * kStep, (bz * kNodes + j) * kStep); int o = (j * kNodes + i) * _w; for (int k = 0; k < _k.Length; k++) { b[o + 2 * k] = PlantFit.Rest(_k[k].asks, c, out float sum, out _); b[o + 2 * k + 1] = sum; } b[o + _w - 3] = c.wind.strong; b[o + _w - 2] = c.wind.toward.x; b[o + _w - 1] = c.wind.toward.y; b[o + _w - 4] = c.moisture;
            }
        lock (_blocks) if (!_blocks.ContainsKey((bx, bz))) { _blocks[(bx, bz)] = b; _old.Enqueue((bx, bz)); if (_old.Count > kKeep) _blocks.Remove(_old.Dequeue()); }
        return b;
    }
    static int Floor(int a, int b) => a >= 0 ? a / b : -((b - 1 - a) / b);

    sealed class Nodes
    {
        public int x0, z0, w; public float[] a; readonly int _s; public Nodes(int s) { _s = s; }
        public void Read(double x, double z, float[] to)
        {
            double fx = x / kStep - x0, fz = z / kStep - z0; int i = (int)fx, j = (int)fz, o = (j * w + i) * _s, up = w * _s; float u = (float)(fx - i), v = (float)(fz - j); for (int k = 0; k < _s; k++) to[k] = Mathf.Lerp(Mathf.Lerp(a[o + k], a[o + _s + k], u), Mathf.Lerp(a[o + up + k], a[o + up + _s + k], u), v);
        }
    }
    Nodes Gather(double x0, double z0, double x1, double z1)
    {
        int a = (int)Math.Floor(x0 / kStep), b = (int)Math.Floor(z0 / kStep), c = (int)Math.Floor(x1 / kStep) + 2, d = (int)Math.Floor(z1 / kStep) + 2; var n = new Nodes(_w) { x0 = a, z0 = b, w = c - a + 1 }; n.a = new float[n.w * (d - b + 1) * _w];
        for (int bz = Floor(b, kNodes); bz <= Floor(d, kNodes); bz++)
            for (int bx = Floor(a, kNodes); bx <= Floor(c, kNodes); bx++)
            {
                var from = Block(bx, bz); int i0 = Math.Max(a, bx * kNodes), i1 = Math.Min(c, bx * kNodes + kNodes - 1); for (int j = Math.Max(b, bz * kNodes); j <= Math.Min(d, bz * kNodes + kNodes - 1); j++) Array.Copy(from, ((j - bz * kNodes) * kNodes + i0 - bx * kNodes) * _w, n.a, ((j - b) * n.w + i0 - a) * _w, (i1 - i0 + 1) * _w);
            }
        return n;
    }

    // ---- one storey of plants
    float Farthest(int[] kinds) { float r = 0f; foreach (int i in kinds) r = Mathf.Max(r, _k[i].form.crown); return 2f * r * kBiggest * _p.room; }
    uint H(long x, long z, uint what) => TerrainNoise.Hash(unchecked((uint)x), unchecked((uint)z), _p.seed * 977u + what);
    static float U(uint h) => (h >> 8) * (1f / 16777216f);

    // Stands: cells round scattered points, their borders bent by noise
    uint Stand(double x, double z, double s)
    {
        float bend = 0.45f, fx = (float)(x / (0.8 * s)), fz = (float)(z / (0.8 * s)); x = x / s + bend * TerrainNoise.Fbm(fx, fz, 3, _p.seed * 31u + 5u); z = z / s + bend * TerrainNoise.Fbm(fx, fz, 3, _p.seed * 31u + 6u);
        long cx = (long)Math.Floor(x), cz = (long)Math.Floor(z); double best = 1e9; uint id = 0;
        for (long j = cz - 1; j <= cz + 1; j++) for (long i = cx - 1; i <= cx + 1; i++) { double dx = i + U(H(i, j, 11)) - x, dz = j + U(H(i, j, 12)) - z, d = dx * dx + dz * dz; if (d < best) { best = d; id = H(i, j, 13); } } return id;
    }

    // 0..1: how much of the ground is taken here, from patches of a size
    float Cover(double x, double z, double size, uint what, float share, float fit)
    {
        float n = 1f / (1f + (float)Math.Exp(-1.7 / 0.212 * TerrainNoise.Fbm((float)(x / size), (float)(z / size), 4, _p.seed * 31u + what)));     // even from 0 to 1 (0.212: the spread of four octaves), so a share of 0.5 is half the land
        return SiteRules.Smooth(-0.07f, 0.07f, share * SiteRules.Smooth(PlantFit.kGrows, 0.55f, fit) + n - 1f);
    }

    // One plant at the most in each cell of a tile: where, which and how big, if it had the room
    May Possible(int tx, int tz, int pass)
    {
        bool tree = pass < 2; var kinds = tree ? _trees : _shrubs; int side = tree ? kTreeSide : kShrubSide; double cell = Tile / side; var o = new May { c = new PlantSpot[side * side], some = new bool[side * side] }; long ax = (long)tx * side, az = (long)tz * side;
        var above = pass == 2 ? Round(tx, tz, _over, 1) : null; var lee = pass == 1 ? First(tx, tz) : null; var nodes = Gather(tx * Tile, tz * Tile, (tx + 1) * Tile, (tz + 1) * Tile); var here = new float[_w];
        for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++)
            {
                long ix = ax + i, iz = az + j; uint id = H(ix, iz, tree ? 1u : 101u); double x = (ix + U(H(ix, iz, tree ? 2u : 102u))) * cell, z = (iz + U(H(ix, iz, tree ? 3u : 103u))) * cell; nodes.Read(x, z, here); if (lee != null && lee.Holds(x, z)) continue; float toward = Mathf.Atan2(here[_w - 1], here[_w - 2]) * Mathf.Rad2Deg, strong = here[_w - 3] * (lee != null ? lee.Calm(x, z, toward) : 1f); float dark = tree ? 0f : above.Shade(x, z, out bool trunk) + (trunk ? 9f : 0f);
                float years = past.At(x, z, here[_w - 4], out float grazed), old = Mathf.Clamp01(years / 120f), own = U(H(ix, iz, tree ? 6u : 106u)); if (tree && years < PlantPast.kLong && U(H(ix, iz, 10)) < 0.06f) { years = PlantPast.kLong; old = 1f; }      // a few big ones outlive it
                uint stand = Stand(x, z, tree ? _p.standSize : 0.3 * _p.standSize), who = U(H(ix, iz, tree ? 4u : 104u)) >= _p.strays ? stand : id; int best = -1; float most = 0f, fit = 0f;
                foreach (int k in kinds)
                {
                    float f = PlantFit.Of(here[2 * k], here[2 * k + 1], _k[k].wind, strong); if (!tree) f *= 1f - SiteRules.Smooth(_k[k].form.stands, _k[k].form.stands + 0.35f, dark); if (f < PlantFit.kGrows) continue; float score = f * (0.55f + 0.45f * Mathf.Lerp(1f - _k[k].asks.crowds, _k[k].asks.crowds, old)) * (0.55f + 0.9f * U(TerrainNoise.Hash(who, (uint)k, 21u))); if (score > most) { most = score; best = k; fit = f; }
                }
                if (best < 0) continue; float good = SiteRules.Smooth(PlantFit.kGrows, 0.7f, fit) * Mathf.Lerp(0.04f, 1f, fit), chance = tree ? good * SiteRules.Smooth(4f, 30f, years) * (1f - 0.988f * grazed)
                    : Mathf.Max(Cover(x, z, 45.0, 8, _p.thickets, fit) * Mathf.Lerp(0.04f, 1f, fit), 0.55f * good * SiteRules.Smooth(1f, 6f, years) * SiteRules.Smooth(45f, 20f, years)) * (1f - 0.93f * grazed); if (U(H(ix, iz, tree ? 5u : 105u)) >= chance || _s.Wet(x, z)) continue;
                float age = tree ? 0.65f * U(TerrainNoise.Hash(stand, 3u, 22u)) + 0.35f * own : own; if (tree) age = Mathf.Min(age, years / 150f * (0.7f + 0.3f * own)); float size = Mathf.Lerp(_k[best].form.least / _k[best].form.height, 1f, Mathf.Sqrt(age) * Mathf.Lerp(0.15f, 1f, fit)) * Mathf.Lerp(2f - kBiggest, kBiggest, U(H(ix, iz, tree ? 9u : 109u)));
                var spot = new PlantSpot { x = x, z = z, kind = best, height = _k[best].form.height * size, crown = _k[best].form.crown * size, room = _k[best].form.crown * Mathf.Min(size * (1.5f - 0.5f * fit), kBiggest), fit = fit, age = age, strong = strong, toward = toward, seed = id }; if (lee != null && lee.Touches(spot, _p.room)) continue; int q = j * side + i; o.some[q] = true; o.c[q] = spot;
            }
        return o;
    }

    // The big claim their room first. In each round everyone who is the biggest among those it would touch stays, and those it touches go. So a plant can only hear of others two reaches further off a round,
    // and a tile that looks that far past its edge gives the very plants its neighbour does
    void Settle(PlantSpot[] c, byte[] state, int w, int h, int reach)
    {
        bool Touch(int a, int b) { double dx = c[a].x - c[b].x, dz = c[a].z - c[b].z, r = (c[a].room + c[b].room) * _p.room; return dx * dx + dz * dz < r * r; }
        bool Over(int a, int b) => c[a].crown != c[b].crown ? c[a].crown > c[b].crown : c[a].seed != c[b].seed ? c[a].seed > c[b].seed : c[a].x != c[b].x ? c[a].x > c[b].x : c[a].z > c[b].z;
        var stay = new List<int>(); var open = new List<int>(); for (int q = 0; q < c.Length; q++) if (state[q] == 1) open.Add(q);
        for (int round = 0; round < kRounds && open.Count > 0; round++)
        {
            stay.Clear();
            foreach (int q in open)
            {
                int x = q % w, z = q / w; bool first = true; for (int j = Math.Max(0, z - reach); first && j <= Math.Min(h - 1, z + reach); j++) for (int i = Math.Max(0, x - reach); i <= Math.Min(w - 1, x + reach); i++) { int e = j * w + i; if (e != q && state[e] == 1 && Touch(q, e) && Over(e, q)) { first = false; break; } } if (first) stay.Add(q);
            }
            foreach (int q in stay) state[q] = 2; foreach (int q in stay) { int x = q % w, z = q / w; for (int j = Math.Max(0, z - reach); j <= Math.Min(h - 1, z + reach); j++) for (int i = Math.Max(0, x - reach); i <= Math.Min(w - 1, x + reach); i++) { int e = j * w + i; if (state[e] == 1 && Touch(q, e)) state[e] = 0; } } open.RemoveAll(q => state[q] != 1);
        }
    }

    // Trees that stand: how dark it is under them, how calm behind them, and where there is no room
    sealed class Canopy
    {
        public const double kLee = 105.0; const double kMass = 14.0; readonly Dictionary<(int, int), List<PlantSpot>> _at = new Dictionary<(int, int), List<PlantSpot>>(); readonly Dictionary<(int, int), float> _mass = new Dictionary<(int, int), float>(); readonly double _c; readonly PlantKind[] _k;
        public Canopy(List<PlantSpot> trees, float widest, PlantKind[] kinds)
        {
            _c = Math.Max(4.0, widest); _k = kinds; foreach (var t in trees) { var k = Cell(t.x, t.z, _c); if (!_at.TryGetValue(k, out var l)) _at[k] = l = new List<PlantSpot>(); l.Add(t); k = Cell(t.x, t.z, kMass); _mass.TryGetValue(k, out float m); _mass[k] = m + 3.14f * t.crown * t.crown * Mathf.Min(t.height / 14f, 1.4f) / (float)(kMass * kMass); }
        }
        static (int, int) Cell(double x, double z, double c) => ((int)Math.Floor(x / c), (int)Math.Floor(z / c));

        public float Shade(double x, double z, out bool trunk)
        {
            trunk = false; float light = 1f; var (a, b) = Cell(x, z, _c);
            for (int j = b - 1; j <= b + 1; j++) for (int i = a - 1; i <= a + 1; i++) if (_at.TryGetValue((i, j), out var l)) foreach (var t in l) { float d = (float)Math.Sqrt((t.x - x) * (t.x - x) + (t.z - z) * (t.z - z)); if (d < 0.4f + 0.05f * t.height) trunk = true; light *= 1f - _k[t.kind].form.casts * SiteRules.Smooth(t.crown, 0.7f * t.crown, d); }
            return 1f - light;
        }
        public bool Holds(double x, double z) { var (a, b) = Cell(x, z, _c); for (int j = b - 1; j <= b + 1; j++) for (int i = a - 1; i <= a + 1; i++) if (_at.TryGetValue((i, j), out var l)) foreach (var t in l) if ((t.x - x) * (t.x - x) + (t.z - z) * (t.z - z) < 0.5 * t.crown * t.crown) return true; return false; }
        public bool Touches(in PlantSpot p, float room)
        {
            var (a, b) = Cell(p.x, p.z, _c); for (int j = b - 2; j <= b + 2; j++) for (int i = a - 2; i <= a + 2; i++) if (_at.TryGetValue((i, j), out var l)) foreach (var t in l) { double dx = t.x - p.x, dz = t.z - p.z, r = (t.room + p.room) * room; if (dx * dx + dz * dz < r * r) return true; } return false;
        }

        // 1 in the open .. 0.4 deep in a wood: what the crowns upwind leave of the wind, those near by most, up to some eight heights away
        float Mass(double x, double z)
        {
            x = x / kMass - 0.5; z = z / kMass - 0.5; int i = (int)Math.Floor(x), j = (int)Math.Floor(z); float u = (float)(x - i), v = (float)(z - j); float M(int a, int b) => _mass.TryGetValue((a, b), out float m) ? Mathf.Min(m, 1f) : 0f; return Mathf.Lerp(Mathf.Lerp(M(i, j), M(i + 1, j), u), Mathf.Lerp(M(i, j + 1), M(i + 1, j + 1), u), v);
        }
        public float Calm(double x, double z, float toward)
        {
            double a = toward * Mathf.Deg2Rad, dx = Math.Cos(a), dz = Math.Sin(a); float sum = 0f; for (int k = 0; k < kAway.Length; k++) sum += kCounts[k] * Mass(x - dx * kAway[k], z - dz * kAway[k]); return 0.4f + 0.6f * Mathf.Exp(-1.2f * sum);
        }
        static readonly float[] kAway = { 14f, 30f, 52f, 80f }, kCounts = { 0.6f, 0.55f, 0.45f, 0.35f };
    }
}
