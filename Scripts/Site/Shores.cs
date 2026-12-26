using System;
using System.Collections.Generic;
using UnityEngine;

// The coasts the ice did not make (those: RaisedLand, Svaberg): sand beaches with dunes, cliffs with stacks and a platform, coral reefs and atolls, basalt columns. Which one is where follows from the land
// behind the coast, the warmth of the sea and the volcanoes. They shape the ground between some hundred metres out and some hundred metres in; the files of the world stay as they are.
// The answer depends on the place only. Any thread. SITE.md, "Shores"
public sealed class Shores
{
    public enum Kind { Beach, Cliff, Reef, Basalt }
    // height: m, of the ground with the shore in it; on: 0..1 how much of it is the shore's; the shares of what lies there (loose sand, bare rock, living coral), of on; column: 0 the edge .. 1 the middle of a basalt column
    public struct Shape { public float height, on, sand, rock, coral, basalt, column, offshore; public Vector4 kinds; }      // offshore: m to the shore line, the land positive; kinds: the share of each Kind

    readonly WorldData _w; readonly short[] _off; readonly Vector4[] _kinds; readonly int _bw, _bh; const int kCoarse = 8; const float kReach = 900f;
    readonly List<Vector4> _atolls = new List<Vector4>(); const double kAtolls = 9000.0;     // x, z, radius, seed

    // world becomes a new one with the shores in it. Before Islands.Add
    public static void Add(ref WorldData world, SiteWater water, ISiteClimate climate, SiteParams p) { if (p.shores > 0f) world = world.With(new Shores(world, water, climate, p.shores)); }

    Shores(WorldData w, SiteWater water, ISiteClimate climate, float share)
    {
        _w = w; _off = water.Offshore(kReach * 1.6f); _bw = Math.Max(2, w.width / kCoarse); _bh = Math.Max(2, w.depth / kCoarse); double sx = w.SizeX / _bw, sz = w.SizeZ / _bh; int n = _bw * _bh; var land = new float[n]; var high = new float[n]; _kinds = new Vector4[n];
        for (int j = 0; j < _bh; j++) for (int i = 0; i < _bw; i++) for (int k = 0; k < 16; k++) { float h = w.CellHeight(Mathf.Min((int)((j + (k / 4 + 0.5) / 4) * sz / w.cell), w.depth - 1) * w.width + Mathf.Min((int)((i + (k % 4 + 0.5) / 4) * sx / w.cell), w.width - 1)); if (h > 0f) { land[j * _bw + i] += 1f / 16f; high[j * _bw + i] += h / 16f; } }
        int r = Mathf.Max(1, Mathf.RoundToInt(600f / (kCoarse * w.cell))); for (int k = 0; k < 2; k++) { WindWorldLayer.Blur(land, _bw, _bh, r); WindWorldLayer.Blur(high, _bw, _bh, r); }
        for (int j = 0; j < _bh; j++) for (int i = 0; i < _bw; i++)
        {
            int c = j * _bw + i; if (land[c] < 0.002f || land[c] > 0.998f) continue; double x = (i + 0.5) * sx, z = (j + 0.5) * sz; climate.Temperature(x, z, out float atSea, out _); float open = 1f - RaisedLand.Iced(atSea), river = SiteRules.Smooth(200f, 700f, water.FreshMetres(water.At(x, z))); if (open * river <= 0f) continue;
            float behind = high[c] / land[c], patch = TerrainNoise.Fbm((float)(x / 9000.0), (float)(z / 9000.0), 2, 95u), fire = SiteRules.Smooth(0.35f, 0.6f, w.Layer(WorldData.Kind.Volcanism, x, z) + 0.3f * patch), steep = SiteRules.Smooth(22f, 60f, behind * (1f + 1.2f * patch)), warm = SiteRules.Smooth(19f, 23f, atSea) * SiteRules.Smooth(-0.25f, 0f, TerrainNoise.Fbm((float)(x / 14000.0), (float)(z / 14000.0), 2, 96u));
            float basalt = fire, cliff = (1f - fire) * steep, flat = (1f - fire) * (1f - steep); _kinds[c] = open * river * Mathf.Min(1f, 2f * share) * new Vector4(flat * (1f - warm), cliff, flat * warm, basalt);
        }
        // atolls: rings of coral where a volcano sank in warm, deep, open sea
        float fit = Mathf.Clamp((float)(w.SizeX / 266625.0), 0.5f, 1f); double every = kAtolls * fit;      // smaller and closer in a smaller world
        for (int j = 0; j * every < w.SizeZ; j++) for (int i = 0; i * every < w.SizeX; i++)
        {
            float U(uint k) => (TerrainNoise.Hash((uint)i, (uint)j, 970u + k) >> 8) * (1f / 16777216f); if (U(0) > 0.55f * share) continue; double x = (i + 0.2 + 0.6 * U(1)) * every, z = (j + 0.2 + 0.6 * U(2)) * every; float size = fit * Mathf.Lerp(500f, 1700f, U(3)); if (x < 2 * every / 3 || z < 2 * every / 3 || x > w.SizeX - 2 * every / 3 || z > w.SizeZ - 2 * every / 3) continue;
            climate.Temperature(x, z, out float atSea, out _); if (atSea < 21f) continue; bool open = true; for (int k = 0; k < 24 && open; k++) { double a = k * Math.PI / 6, d = (k < 12 ? 1.0 : 0.5) * (1.4 * size + 1200.0 * fit); open = w.Base(x + d * Math.Cos(a), z + d * Math.Sin(a)).x < -40f; } if (open) _atolls.Add(new Vector4((float)x, (float)z, size, U(4) * 100f));
        }
    }
    public IReadOnlyList<Vector4> Atolls => _atolls;

    Vector4 Kinds(double mx, double mz)
    {
        float x = Mathf.Clamp((float)(mx / _w.SizeX * _bw - 0.5), 0f, _bw - 1.001f), z = Mathf.Clamp((float)(mz / _w.SizeZ * _bh - 0.5), 0f, _bh - 1.001f); int i = (int)x, j = (int)z, c = j * _bw + i; x -= i; z -= j; return Vector4.Lerp(Vector4.Lerp(_kinds[c], _kinds[c + 1], x), Vector4.Lerp(_kinds[c + _bw], _kinds[c + _bw + 1], x), z);
    }
    // m from the shore line of the saved world, the land positive, smooth over the corners of its cells
    float Offshore(double mx, double mz)
    {
        double tx = mx / _w.cell - 0.5, tz = mz / _w.cell - 0.5; int i = (int)Math.Floor(tx), j = (int)Math.Floor(tz); var a = Bell((float)(tx - i)); var b = Bell((float)(tz - j)); float o = 0f;
        for (int q = 0; q < 4; q++) { int k = Mathf.Clamp(j + q - 1, 0, _w.depth - 1) * _w.width; for (int e = 0; e < 4; e++) o += a[e] * b[q] * _off[k + Mathf.Clamp(i + e - 1, 0, _w.width - 1)]; } return o;
    }
    static Vector4 Bell(float f) { float g = 1f - f, f2 = f * f, f3 = f2 * f; return new Vector4(g * g * g / 6f, (3f * f3 - 6f * f2 + 4f) / 6f, (-3f * f3 + 3f * f2 + 3f * f + 1f) / 6f, f3 / 6f); }
    static float N(double x, double z, double size, uint seed) => Svaberg.Noise(x / size, z / size, seed);
    static float S(float a, float b, float x) => SiteRules.Smooth(a, b, x);
    static float Hump(float x, float at, float wide) { x = (x - at) / wide; return Mathf.Exp(-x * x); }

    Vector4 Atoll(double mx, double mz) { foreach (var a in _atolls) { float r = 1.4f * a.z + 900f; if (Math.Abs(mx - a.x) < r && Math.Abs(mz - a.y) < r) return a; } return Vector4.zero; }

    public bool Any(double mx, double mz)
    {
        if (_atolls.Count > 0 && Atoll(mx, mz).z > 0f) return true; int x = Mathf.Clamp((int)(mx / _w.cell), 0, _w.width - 1), z = Mathf.Clamp((int)(mz / _w.cell), 0, _w.depth - 1); if (Math.Abs((int)_off[z * _w.width + x]) > kReach) return false; var k = Kinds(mx, mz); return k.x + k.y + k.z + k.w > 0.001f;
    }

    // height: of the world without it
    public Shape At(double mx, double mz, float height)
    {
        var s = new Shape { height = height, offshore = 1e4f }; if (!Any(mx, mz)) return s; var ring = _atolls.Count > 0 ? Atoll(mx, mz) : Vector4.zero; if (ring.z > 0f) { Ring(ref s, mx, mz, height, ring); return s; }
        float d = Offshore(mx, mz) + 34f * N(mx, mz, 310.0, 960u) + 11f * N(mx, mz, 85.0, 961u); var k = Kinds(mx, mz); float all = k.x + k.y + k.z + k.w; if (all < 0.001f) return s; s.offshore = d; s.kinds = k; float sum = 0f;
        if (k.x > 0.001f) Take(ref s, ref sum, k.x, Beach(mx, mz, d, height, false)); if (k.y > 0.001f) Take(ref s, ref sum, k.y, Cliff(mx, mz, d, height)); if (k.z > 0.001f) Take(ref s, ref sum, k.z, Reef(mx, mz, d, height)); if (k.w > 0.001f) Take(ref s, ref sum, k.w, Basalt(mx, mz, d, height));
        if (sum <= 0f) return s;       // a trace of each kind, of none enough
        sum = 1f / sum; float g = S(0f, 0.6f, all); s.height = Mathf.Lerp(height, height + s.height * sum, g); s.on *= sum * g; s.sand *= sum; s.rock *= sum; s.coral *= sum; s.basalt *= sum; s.column *= sum; return s;
    }
    // While the kinds are added up, s.height is the sum of what they add to the ground
    static void Take(ref Shape s, ref float sum, float k, in Shape o)
    {
        k = k * k; if (sum == 0f) { s.height = 0f; } sum += k; s.height += k * o.height; s.on += k * o.on; s.sand += k * o.sand; s.rock += k * o.rock; s.coral += k * o.coral; s.basalt += k * o.basalt; s.column += k * o.column;
    }
    // own: the shore's ground; on: how much it counts here. What it adds to the ground of the world
    static Shape Made(float own, float on, float height) => new Shape { height = on * (own - height), on = on };

    // Sand: bars under water, the wet slope, a berm, the first dune the wind piled behind it, with gaps, and older dunes after it
    static Shape Beach(double x, double z, float d, float height, bool narrow)
    {
        float wave = N(x, z, 34.0, 962u), slow = N(x, z, 190.0, 963u), own;
        if (d < 0f) { float o = -d; own = -(0.02f * o + 0.00004f * o * o) + 0.75f * Hump(o, 55f + 14f * slow, 13f) * S(-0.5f, 0.1f, N(x, z, 120.0, 964u)) + 0.95f * Hump(o, 125f + 25f * slow, 22f) - 0.35f * Hump(o, 34f, 10f) + 0.05f * wave; }
        else
        {
            float gap = S(-0.42f, -0.12f, N(x, z, 105.0, 965u)), face = 2.1f * (1f - Mathf.Exp(-d / 17f)) + 0.12f * wave * S(0f, 12f, d) + 0.004f * d, back = narrow ? 0f : 1f, first = (4.2f + 3.6f * N(x, z, 150.0, 966u) + 1.6f * wave) * gap;
            float e = d - 62f - 9f * N(x, z, 60.0, 967u), dune = first * (e < 0f ? S(-30f, 0f, e) : 1f - 0.8f * S(0f, 42f, e)); double u = x + 26.0 * slow, v = z + 26.0 * wave; float old = Mathf.Abs(N(u, v, 66.0, 968u)); old = (1f - Mathf.Min(1f, 2.6f * old)) * 5.2f + 1.7f * N(x, z, 23.0, 969u); own = face + back * (dune + S(80f, 130f, d) * Mathf.Max(0f, old));
        }
        float on = d < 0f ? S(520f, 230f, -d) : S(narrow ? 90f : 420f, narrow ? 45f : 210f, d); var s = Made(own, on, height); s.sand = d < 0f ? 1f : S(narrow ? 60f : 330f, narrow ? 30f : 120f, d + 60f * slow); return s;
    }

    // Rock the sea eats into: a platform at the height of the water, a wall of beds, hard and soft, gullies along the joints, and stacks where the coast once stood
    static Shape Cliff(double x, double z, float d, float height)
    {
        float top = Mathf.Max(height, 0f) + S(500f, 60f, Mathf.Max(0f, d)) * Mathf.Max(0f, 24f + 26f * N(x, z, 900.0, 971u) + 7f * N(x, z, 140.0, 972u) - 0.6f * Mathf.Max(0f, height)); float d1 = Edge(x, z, d), own, on;
        float bed = 0f, wall = Wall(x, z, d1, top, ref bed), flat = 0.35f - 0.013f * Mathf.Max(0f, -d1) + 0.35f * N(x, z, 9.0, 973u) + 0.18f * N(x, z, 2.6, 974u) + 0.5f * Mathf.Round(1.5f * N(x, z, 21.0, 975u)); float o = Mathf.Max(0f, -d1 - 95f - 25f * N(x, z, 70.0, 976u)); flat -= 5.5f * S(0f, 14f, o) + 0.05f * o;
        float foot = 2.4f * Hump(d1, -2f, 7f) * S(0f, 0.35f, N(x, z, 26.0, 977u)) * (0.6f + 0.6f * Mathf.Abs(N(x, z, 1.9, 978u))); own = Mathf.Max(wall, flat + foot);
        // stacks: one possible in every 58 m
        double cx = x / 58.0, cz = z / 58.0; long i0 = (long)Math.Floor(cx), j0 = (long)Math.Floor(cz); for (long j = j0 - 1; j <= j0 + 1; j++) for (long i = i0 - 1; i <= i0 + 1; i++)
        {
            if (Svaberg.U(i, j, 980u) > 0.42f) continue; double sx = (i + 0.15 + 0.7 * Svaberg.U(i, j, 981u)) * 58.0, sz = (j + 0.15 + 0.7 * Svaberg.U(i, j, 982u)) * 58.0; float away = (float)Math.Sqrt((x - sx) * (x - sx) + (z - sz) * (z - sz)); float r = Mathf.Lerp(5f, 13f, Svaberg.U(i, j, 983u)); if (away > 2f * r + 6f) continue; float there = Edge(sx, sz, d); if (there > -r - 3f || there < -105f) continue;
            float tall = top * Mathf.Lerp(0.45f, 0.98f, Svaberg.U(i, j, 984u)) * S(-115f, -60f, there), b2 = 0f, e = r - Block(x - sx, z - sz, Svaberg.U(i, j, 989u)) + 1.6f * N(x, z, 7.0, 985u) + 0.7f * N(x, z, 2.4, 986u); own = Mathf.Max(own, Wall(x, z, e, tall + 0.8f * N(x, z, 4.0, 987u), ref b2));
        }
        on = d < 0f ? S(420f, 220f, -d) : S(500f, 90f, d); var s = Made(own, on, height); s.rock = d1 > 0f ? S(12f, 4f, d1 + 4f * N(x, z, 12.0, 988u)) : 1f; return s;
    }
    // m from the middle of a stack, as its joints cut it: a block with worn corners, longer one way
    static float Block(double x, double z, float long1) { float a = Mathf.Abs((float)(0.906 * x + 0.423 * z)) * (0.75f + 0.5f * long1), b = Mathf.Abs((float)(-0.423 * x + 0.906 * z)) * (1.25f - 0.5f * long1); float a2 = a * a, b2 = b * b; return Mathf.Sqrt(Mathf.Sqrt(a2 * a2 + b2 * b2)); }
    static float Edge(double x, double z, float d) { float bays = N(x, z, 230.0, 990u), nick = Mathf.Abs(N(x, z, 74.0, 991u)); RaisedLand.Split(x, z, 48f, out float off, out float half); float cut = half > 0f ? S(half + 1.5f, 0.2f * half, off) * (10f + 4.5f * half) : 0f; return d + 46f * bays + 30f * nick - cut + 4f * N(x, z, 15.0, 993u) + 1.1f * N(x, z, 4.2, 994u) - 6f; }
    // e: m inside the edge. Beds of 3 to 5 m: each stands a little back of the one under it, the soft ones slope
    static float Wall(double x, double z, float e, float top, ref float bed)
    {
        if (e <= 0f) return -50f; float lean = e * 5.5f, beds = lean / 4.2f + 0.35f * N(x, z, 60.0, 995u), f = beds - Mathf.Floor(beds); bed = beds; float h = (Mathf.Floor(beds) + S(0.22f, 0.70f, f)) * 4.2f; return Mathf.Min(h, top - 1.6f * Mathf.Exp(-e / 5f));
    }

    // Coral: a white beach, a lagoon with heads of coral, the crest the waves break on, with gaps, and the drop behind it
    static Shape Reef(double x, double z, float d, float height)
    {
        if (d >= 0f) { var b = Beach(x, z, d, height, true); return b; }
        float o = -d, crest = 300f + 90f * N(x, z, 700.0, 1001u) + 22f * N(x, z, 90.0, 1002u), own = Lagoon(x, z, o, Mathf.Min(5f, 0.045f * o), out float coral), pass = S(-0.52f, -0.36f, N(x, z, 420.0, 1003u)); own = Crest(x, z, o - crest, own, pass, ref coral);
        var s = Made(own, S(760f, 560f, o), height); s.coral = coral; s.sand = 1f - coral; return s;
    }
    static float Lagoon(double x, double z, float o, float deep, out float coral)
    {
        float heads = S(0.12f, 0.34f, N(x, z, 38.0, 1004u) + 0.35f * N(x, z, 11.0, 1005u)) * S(18f, 60f, o); coral = heads; return -deep + 0.25f * N(x, z, 26.0, 1006u) + heads * Mathf.Max(0f, deep - 1.2f) * Mathf.Min(1f, 0.68f + 0.35f * N(x, z, 5.0, 1007u));
    }
    // e: m outside the crest
    static float Crest(double x, double z, float e, float inside, float pass, ref float coral)
    {
        float knobs = 0.22f * N(x, z, 3.1, 1008u) + 0.12f * N(x, z, 1.2, 1009u), flat = -0.45f + knobs, spur = Mathf.Abs(N(x, z, 17.0, 1010u)), outer = -0.7f - 0.10f * Mathf.Max(0f, e - 12f) - 0.9f * S(18f, 60f, e) * Mathf.Max(0f, e - 18f) * 0.6f - 2.2f * S(0.12f, 0f, spur) * S(6f, 30f, e) + knobs, on = S(-85f, -55f, e); float reef = e < 12f ? flat : outer, h = Mathf.Lerp(inside, Mathf.Lerp(Mathf.Min(reef, inside - 3f), reef, pass), on); coral = Mathf.Lerp(coral, S(170f, 60f, e) * pass, on); return Mathf.Max(h, -260f);
    }
    void Ring(ref Shape s, double x, double z, float height, Vector4 a)
    {
        double dx = x - a.x, dz = z - a.y; float r = (float)Math.Sqrt(dx * dx + dz * dz), bent = a.z * (1f + 0.30f * N(x + 977.0 * a.w, z, 1.1 * a.z, 1020u) + 0.10f * N(x, z + 977.0 * a.w, 0.4 * a.z, 1021u)), e = r - bent, own = Lagoon(x, z, Mathf.Max(0f, -e - 60f), Mathf.Min(14f, 1f + 0.05f * Mathf.Max(0f, -e - 60f)), out float coral), pass = S(-0.42f, -0.28f, N(x, z, 520.0, 1022u)); own = Crest(x, z, e, own, pass, ref coral);
        float islet = S(0.02f, 0.30f, N(x, z, 330.0, 1023u) + 0.25f * N(x, z, 60.0, 1024u)) * pass, back = Mathf.Abs(e + 48f) - 34f * islet, sand = islet > 0f ? (0.4f + 2.6f * islet + 0.3f * N(x, z, 14.0, 1025u) * islet) * S(16f, -14f, back) : 0f; if (sand > 0.05f) { own = Mathf.Max(own, -0.6f + 1.25f * sand); coral *= S(0.6f, 0.1f, sand); }
        float on = S(1.4f * a.z + 880f, 1.4f * a.z + 500f, r); s.on = on; s.height = Mathf.Lerp(height, Mathf.Max(own, height), on); s.coral = coral; s.sand = 1f - coral; s.offshore = own > 0f ? 10f : -10f; s.kinds = new Vector4(0f, 0f, on, 0f);
    }

    // Lava that cooled slowly and split into columns: steps down into the sea, a wall of them behind
    static Shape Basalt(double x, double z, float d, float height)
    {
        const double size = 1.7; double gx = x / size, gz = z / size / 0.866; long j0 = (long)Math.Floor(gz); double best = 1e9, next = 1e9, bx = x, bz = z; uint id = 0;       // the nearest of slightly shaken hexagon middles
        for (long j = j0 - 1; j <= j0 + 2; j++) { double shift = (j & 1) * 0.5; long i1 = (long)Math.Floor(gx - shift); for (long i = i1 - 1; i <= i1 + 2; i++) { double px = i + shift + 0.26 * (Svaberg.U(i, j, 1030u) - 0.5), pz = (j + 0.26 * (Svaberg.U(i, j, 1031u) - 0.5)) * 0.866, q = (gx - px) * (gx - px) + (gz * 0.866 - pz) * (gz * 0.866 - pz); if (q < best) { next = best; best = q; bx = px * size; bz = pz * size; id = TerrainNoise.Hash(unchecked((uint)i), unchecked((uint)j), 1032u); } else if (q < next) next = q; } }
        float rim = (float)((Math.Sqrt(next) - Math.Sqrt(best)) * 0.5 * size), e = d + 38f * N(bx, bz, 150.0, 1033u) + 17f * N(bx, bz, 47.0, 1034u), jag = (id & 1023u) / 1023f, wall = e - 34f - 16f * N(bx, bz, 82.0, 1035u), top = Mathf.Max(height, 13f + 7f * N(bx, bz, 260.0, 1036u));
        float walk = e < 0f ? 0.075f * e : 0.085f * e; walk += 1.5f * N(bx, bz, 21.0, 1037u) + 0.6f * N(bx, bz, 7.0, 1038u) - 0.05f * Mathf.Max(0f, -e - 60f); float h = Mathf.Lerp(walk, top, S(0f, 9f, wall + 5f * (jag - 0.5f)));
        h = Mathf.Round(h / 0.45f) * 0.45f + 0.22f * jag; float col = S(0.02f, 0.17f, rim), grass = S(13f, 24f, wall); h -= 0.16f * (1f - col); float own = Mathf.Lerp(h, top + 0.35f * N(x, z, 9.0, 1039u), grass);
        var s = Made(own, d < 0f ? S(380f, 190f, -d) : S(420f, 80f, d), height); s.rock = 1f - grass; s.basalt = 1f; s.column = col * (0.6f + 0.4f * jag); return s;
    }

    // ---- how it looks. sea: m above the sea; up: 1 level .. 0 a wall; land: the colour of the ground where the shore ends
    static readonly Vector3 kGold = new Vector3(0.78f, 0.68f, 0.50f), kWhite = new Vector3(0.90f, 0.86f, 0.76f), kBasalt = new Vector3(0.215f, 0.215f, 0.225f), kRust = new Vector3(0.40f, 0.27f, 0.17f), kLichen = new Vector3(0.56f, 0.54f, 0.42f), kWeed = new Vector3(0.17f, 0.19f, 0.09f), kMarram = new Vector3(0.44f, 0.48f, 0.27f);
    static readonly Vector3[] kBeds = { new Vector3(0.87f, 0.85f, 0.79f), new Vector3(0.60f, 0.36f, 0.24f), new Vector3(0.62f, 0.57f, 0.47f) }, kSoft = { new Vector3(0.74f, 0.71f, 0.63f), new Vector3(0.70f, 0.49f, 0.34f), new Vector3(0.44f, 0.41f, 0.35f) }, kCoral = { new Vector3(0.50f, 0.38f, 0.24f), new Vector3(0.56f, 0.30f, 0.33f), new Vector3(0.36f, 0.42f, 0.22f), new Vector3(0.62f, 0.52f, 0.34f) };
    public static Vector3 Colour(double x, double z, in Shape s, float sea, float up, Vector3 land)
    {
        if (s.on <= 0f) return land; float fine = N(x, z, 0.5, 1050u), grain = N(x, z, 0.15, 1051u), mid = N(x, z, 5.0, 1052u), slow = N(x, z, 60.0, 1053u), all = s.kinds.x + s.kinds.y + s.kinds.z + s.kinds.w + 1e-4f, white = s.kinds.z / all; var c = land;
        // sand: ripples, damp where the waves come, dune grass on the dunes
        var sand = Vector3.Lerp(kGold, kWhite, white) * (1f + 0.05f * mid + 0.05f * fine + 0.05f * grain); sand *= Mathf.Lerp(0.66f, 1f, S(0.25f, 1.1f, sea + 0.25f * mid)); if (white < 0.5f) sand = Vector3.Lerp(sand, kMarram * (1f + 0.25f * fine), 0.75f * S(2.8f, 4.2f, sea) * S(0.1f, 0.42f, N(x, z, 2.3, 1054u) + 0.5f * mid + 0.35f * slow)); else sand = Vector3.Lerp(sand, land, S(1.5f, 2.1f, sea + 0.4f * mid));
        c = Vector3.Lerp(c, sand, s.sand);
        if (s.coral > 0f) { float pick = 2f + 1.9f * N(x, z, 7.0, 1055u) + 0.9f * N(x, z, 1.3, 1056u); int i = Mathf.Clamp((int)pick, 0, 3); c = Vector3.Lerp(c, kCoral[i] * (1f + 0.35f * fine + 0.2f * grain), s.coral * S(-0.45f, -0.05f, N(x, z, 2.2, 1057u) + 0.2f)); }
        float wall = Mathf.Max(s.rock, (s.kinds.y + s.kinds.w) / all * S(0.78f, 0.55f, up)); if (wall > 0f)
        {
            float tone = 1.5f + 2.6f * N(x, z, 5200.0, 1058u); int t = Mathf.Clamp((int)tone, 0, 2); float layer = sea + 0.5f * mid + 1.4f * N(x, z, 60.0, 995u), b = Svaberg.Noise(layer / 1.9, t * 7.7, 1059u) + 0.5f * Svaberg.Noise(layer / 0.55, t * 3.3, 1060u); var rock = Vector3.Lerp(kBeds[t], kSoft[t], S(-0.05f, 0.25f, b)) * (1f - 0.28f * S(0.35f, 0.6f, b)) * (1f + 0.10f * mid + 0.10f * fine + 0.06f * grain);
            rock *= 1f - 0.22f * S(0.1f, 0.4f, N(x, z, 1.6, 1061u)) * (1f - up); var dark = Vector3.Lerp(kBasalt * (0.75f + 0.5f * s.column + 0.15f * fine), kRust, 0.35f * S(0.1f, 0.5f, mid + 0.4f * fine)); dark = Vector3.Lerp(dark, kLichen, 0.5f * S(3f, 6f, sea) * S(0.15f, 0.4f, fine + 0.6f * mid) * S(0.7f, 0.95f, up)); rock = Vector3.Lerp(rock, dark, s.basalt);
            rock = Vector3.Lerp(rock, kWeed * (1f + 0.4f * fine), 0.8f * S(1.0f, 0.2f, sea + 0.4f * mid) * S(-0.45f, 0.45f, 0.5f * N(x, z, 3.4, 1062u) + 0.5f * N(x, z, 0.9, 1063u) + 0.45f * fine + 0.4f * up - 0.1f)); c = Vector3.Lerp(c, rock, wall);
        }
        return Vector3.Lerp(land, c, S(0f, 0.5f, s.on));
    }
}
