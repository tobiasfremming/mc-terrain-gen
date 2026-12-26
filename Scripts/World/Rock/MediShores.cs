using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The shores of the mainland where the climate is Mediterranean: tablelands that end in pale cliffs, beaches in the bays, and coasts of nothing but boulders, great ones out in the water. Which is where follows from the
// map: how high the land behind lies, and whether the coast is a headland or a bay. Worked out in squares when somebody asks, each from the world alone: any thread, the same in any order, as DolomiteMountains
public sealed class MediShores
{
    readonly SiteModel _s; readonly float[] _own; readonly short[] _off; readonly int _w, _d; readonly float _cell; const float kOut = 430f, kIn = 440f; const int kKeep = 200;
    readonly ConcurrentDictionary<(int, int, int), Lazy<Square>> _all = new ConcurrentDictionary<(int, int, int), Lazy<Square>>(); int _clock, _tidy;
    // Where to see them from, and what to look at (m of the map): cliffs, beaches, boulders
    public readonly List<Vector4>[] views = { new List<Vector4>(), new List<Vector4>(), new List<Vector4>() };

    // clear: circles of the map (z: how wide) that something else has
    public MediShores(SiteModel s, IList<Vector3> clear, DolomiteMountains mountains)
    {
        _s = s; var w = s.world; _w = w.width; _d = w.depth; _cell = w.cell; _off = s.water.Offshore(900f); _own = new float[_w * _d]; const int by = 8; int bw = _w / by + 2, bd = _d / by + 2; var fit = new float[bw * bd]; var asked = new bool[bw * bd];
        for (int j = 0; j < _d; j++) for (int i = 0; i < _w; i++) if (Math.Abs((int)_off[j * _w + i]) < 620) for (int k = 0; k < 4; k++) asked[(j / by + (k >> 1)) * bw + i / by + (k & 1)] = true;
        int next = -1; Exception wrong = null; void Go()
        {
            try { int k; while ((k = Interlocked.Increment(ref next)) < fit.Length) if (asked[k]) { double x = Math.Min(w.SizeX - 1, (k % bw * by + 0.5) * _cell), z = Math.Min(w.SizeZ - 1, (k / bw * by + 0.5) * _cell); fit[k] = RockForms.Fit(RockForm.Kind.MediShore, s.At(x, z), 0f, 0f); } } catch (Exception e) { wrong = e; }
        }
        var t = new Thread[2]; for (int k = 0; k < t.Length; k++) { t[k] = new Thread(Go) { IsBackground = true, Name = "Mediterranean shores" }; t[k].Start(); } Go(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("shores: " + wrong.Message, wrong);
        for (int j = 0, c = 0; j < _d; j++) for (int i = 0; i < _w; i++, c++)
        {
            if (Math.Abs((int)_off[c]) >= 620) continue; int a = i / by, b = (j / by) * bw; float u = i % by / (float)by, v = j % by / (float)by, f = Mathf.Lerp(Mathf.Lerp(fit[b + a], fit[b + a + 1], u), Mathf.Lerp(fit[b + bw + a], fit[b + bw + a + 1], u), v), m = S((f - 0.25f) / 0.3f) * S((Mathf.Min(Mathf.Min(i, _w - 1 - i), Mathf.Min(j, _d - 1 - j)) - 6f) / 6f); if (m <= 0f) continue; double mx = (i + 0.5) * _cell, mz = (j + 0.5) * _cell;
            if (clear != null) foreach (var o in clear) { double dx = mx - o.x, dz = mz - o.y; if (Math.Abs(dx) < o.z + 300f && Math.Abs(dz) < o.z + 300f) m *= S(((float)Math.Sqrt(dx * dx + dz * dz) - o.z - 1.5f * _cell) / 110f); } if (mountains != null) m *= 1f - S(3f * mountains.Own(mx, mz)); _own[c] = m;
        }
        Views();
    }
    static float S(float t) => Mathf.SmoothStep(0f, 1f, t);
    static float N(double x, double z, double size, uint k, int oct = 3) => TerrainNoise.Fbm((float)(x / size), (float)(z / size), oct, k);

    // 0 not ours .. 1
    public float Own(double mx, double mz)
    {
        float x = (float)(mx / _cell - 0.5), z = (float)(mz / _cell - 0.5); if (x < 0f || z < 0f || x >= _w - 1 || z >= _d - 1) return 0f; int i = (int)x, j = (int)z, k = j * _w + i; x -= i; z -= j; return Mathf.Lerp(Mathf.Lerp(_own[k], _own[k + 1], x), Mathf.Lerp(_own[k + _w], _own[k + _w + 1], x), z);
    }
    public bool Any(double x0, double z0, double x1, double z1)
    {
        int i0 = Mathf.Clamp((int)(x0 / _cell) - 1, 0, _w - 1), i1 = Mathf.Clamp((int)(x1 / _cell) + 1, 0, _w - 1), j0 = Mathf.Clamp((int)(z0 / _cell) - 1, 0, _d - 1), j1 = Mathf.Clamp((int)(z1 / _cell) + 1, 0, _d - 1); for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) if (_own[j * _w + i] > 0f) return true; return false;
    }
    // On its own: in At the lambda would cost memory each time a point is asked for
    Lazy<Square> Add(int far, int i, int j) { var l = _all.GetOrAdd((far, i, j), new Lazy<Square>(() => new Square(this, far, i, j))); Tidy(); return l; }
    public Square At(double mx, double mz, float spacing, out float x, out float z)
    {
        x = z = 0f; if (Own(mx, mz) <= 0f) return null; int far = spacing >= 64f ? 2 : spacing >= 8f ? 1 : 0; double size = Square.Size(far); var key = (far, i: (int)Math.Floor(mx / size), j: (int)Math.Floor(mz / size));
        if (!_all.TryGetValue(key, out var l)) l = Add(key.far, key.i, key.j); var o = l.Value; o.used = Interlocked.Increment(ref _clock); x = (float)(mx - o.x); z = (float)(mz - o.z); return o;
    }
    void Tidy()
    {
        if (_all.Count < kKeep || Interlocked.Exchange(ref _tidy, 1) != 0) return; try { var ages = new List<int>(); foreach (var p in _all) if (p.Value.IsValueCreated) ages.Add(p.Value.Value.used); if (ages.Count < 8) return; ages.Sort(); int old = ages[ages.Count / 3]; foreach (var p in _all) if (p.Value.IsValueCreated && p.Value.Value.used <= old) _all.TryRemove(p.Key, out _); } finally { Interlocked.Exchange(ref _tidy, 0); }
    }

    // m from the shore line of the map, the land positive, smooth over its cells
    float Offshore(double mx, double mz)
    {
        double tx = mx / _cell - 0.5, tz = mz / _cell - 0.5; int i = (int)Math.Floor(tx), j = (int)Math.Floor(tz); var a = Bell((float)(tx - i)); var b = Bell((float)(tz - j)); float o = 0f; for (int q = 0; q < 4; q++) { int k = Mathf.Clamp(j + q - 1, 0, _d - 1) * _w; for (int e = 0; e < 4; e++) o += a[e] * b[q] * _off[k + Mathf.Clamp(i + e - 1, 0, _w - 1)]; } return o;
    }
    static Vector4 Bell(float f) { float g = 1f - f, f2 = f * f, f3 = f2 * f; return new Vector4(g * g * g / 6f, (3f * f3 - 6f * f2 + 4f) / 6f, (-3f * f3 + 3f * f2 + 3f * f + 1f) / 6f, f3 / 6f); }
    // What kind of shore a place has: the shares of cliff, beach and boulders, together 1
    public Vector3 Kinds(double x, double z)
    {
        float mid = Offshore(x, z), round = 0f, high = 0f, land = 0f; for (int k = 0; k < 8; k++) { double c = Math.Cos(k * 0.7854), s = Math.Sin(k * 0.7854); round += Offshore(x + 280 * c, z + 280 * s) / 8f; float h = _s.world.Inland(x + 420 * c, z + 420 * s); if (h > 0f) { high += h; land++; } }
        float head = Mathf.Clamp((mid - round) / 45f, -1f, 1f), behind = land > 0f ? high / land : 0f, a = N(x, z, 900, 1101u, 2), b = N(x, z, 700, 1102u, 2); float cliff = 0.10f + 0.75f * S((behind - 8f) / 38f) + 0.40f * head + 1.3f * a, beach = 0.42f - 0.45f * head - 0.7f * a - 0.5f * b, stones = 0.33f + 0.15f * head + 1.3f * b;
        cliff = Mathf.Exp(7f * cliff); beach = Mathf.Exp(7f * beach); stones = Mathf.Exp(7f * stones); return new Vector3(cliff, beach, stones) / (cliff + beach + stones);
    }
    void Views()
    {
        var best = new List<(float fit, Vector4 v)>[] { new List<(float, Vector4)>(), new List<(float, Vector4)>(), new List<(float, Vector4)>() }; for (int j = 6; j < _d - 6; j += 3) for (int i = 6; i < _w - 6; i += 3)
        {
            int c = j * _w + i; if (_own[c] < 0.95f || Math.Abs((int)_off[c]) > _cell) continue; double x = (i + 0.5) * _cell, z = (j + 0.5) * _cell; float gx = Offshore(x + 80, z) - Offshore(x - 80, z), gz = Offshore(x, z + 80) - Offshore(x, z - 80), g = Mathf.Sqrt(gx * gx + gz * gz); if (g < 60f) continue; gx /= g; gz /= g; var k = Kinds(x, z); double ex = x - 190 * gx - 120 * gz, ez = z - 190 * gz + 120 * gx; if (_s.world.Inland(ex, ez) > -3f || Own(ex, ez) < 0.5f) continue;
            for (int q = 0; q < 3; q++) if (k[q] > 0.75f) best[q].Add((k[q] - 0.2f * gz, new Vector4((float)ex, (float)ez, (float)x, (float)z)));      // the sun is in the south
        }
        for (int q = 0; q < 3; q++) { best[q].Sort((a, b) => a.fit != b.fit ? b.fit.CompareTo(a.fit) : a.v.x.CompareTo(b.v.x)); foreach (var (_, v) in best[q]) { bool free = true; foreach (var o in views[q]) free &= (o.x - v.x) * (o.x - v.x) + (o.y - v.y) * (o.y - v.y) > 4e6f; if (free) views[q].Add(v); } }
    }

    // Its places are metres of the map from its middle, but every noise and every stone is counted in those of the whole map, so that squares fit together
    public sealed class Square : RockForm, IPlanted
    {
        // The layers of its cliffs: as those of the islands, but nearly level, wandering up and down, and the soft ones washed out in some places and hardly in others. MediOut in WorldGround.shader does the same
        static readonly RockLayers.Look kBeds = Level(MediIsland.Beds); static RockLayers.Look Level(RockLayers.Look l) { l.dip = Vector2.zero; return l; }
        static float Layers(Vector3 q, float spacing)
        {
            float o = RockLayers.Out(new Vector3(q.x, q.y + 5f * TerrainNoise.Fbm(q.x / 110f, q.z / 110f, 2, 1124u) - 0.07f * q.x - 0.04f * q.z, q.z), kBeds, spacing); return o < 0f ? o * Mathf.Lerp(0.2f, 1f, S((TerrainNoise.Fbm(q.x / 34f + q.y / 21f, q.z / 34f, 2, 1125u) + 0.16f) / 0.36f)) : o;
        }
        const int n = 129; readonly MediShores _all; readonly float _step, _half, _x, _z; readonly float[] own, off, inland, table, cliff, beach, stones; internal int used;
        public static double Size(int far) => far == 0 ? 512.0 : far == 1 ? 4096.0 : 16384.0; public override Kind kind => Kind.MediShore; public override SiteGround Stone => SiteGround.Dolomite;
        internal Square(MediShores all, int far, int i0, int j0) : base(0)
        {
            _all = all; double size = Size(far); _step = (float)(size / (n - 1)); _half = (float)(0.5 * size); x = (i0 + 0.5) * size; z = (j0 + 0.5) * size; _x = (float)x; _z = (float)z; reach = (float)size; own = new float[n * n]; off = new float[n * n]; inland = new float[n * n]; table = new float[n * n]; cliff = new float[n * n]; beach = new float[n * n]; stones = new float[n * n]; high = 20f;
            var kinds = new Vector3[17 * 17]; for (int k = 0; k < kinds.Length; k++) { double mx = x - _half + k % 17 * size / 16, mz = z - _half + k / 17 * size / 16; if (Math.Abs(all.Offshore(mx, mz)) < 560f) kinds[k] = all.Kinds(mx, mz); else kinds[k] = new Vector3(0f, 1f, 0f); }
            for (int j = 0, k = 0; j < n; j++) for (int i = 0; i < n; i++, k++)
            {
                double mx = x - _half + i * (double)_step, mz = z - _half + j * (double)_step; float o = all.Own(mx, mz); var rivers = all._s.world.rivers; if (o > 0f && rivers != null) { var v = rivers.At(mx, mz); if (v.near) o *= S((v.edge - 10f) / 60f); } if (o <= 0f) { off[k] = 1000f; continue; }
                float d = all.Offshore(mx, mz) + 34f * N(mx, mz, 310, 1110u) + 12f * N(mx, mz, 85, 1111u); float h = all._s.world.Inland(mx, mz); own[k] = o * (d < 0f ? S((kOut + d) / 190f) : S((kIn - d) / 320f)); off[k] = d; inland[k] = h; int a = Mathf.Min(15, i / 8), b = Mathf.Min(15, j / 8); float u = i / 8f - a, w = j / 8f - b; var q = Vector3.Lerp(Vector3.Lerp(kinds[b * 17 + a], kinds[b * 17 + a + 1], u), Vector3.Lerp(kinds[b * 17 + a + 17], kinds[b * 17 + a + 18], u), w); cliff[k] = S(1.25f * q.x - 0.1f); beach[k] = q.y; stones[k] = q.z;
                table[k] = Mathf.Max(h, 0f) + Mathf.Max(0f, 40f + 48f * N(mx, mz, 800, 1112u, 2) + 9f * N(mx, mz, 130, 1113u) - 0.5f * Mathf.Max(h, 0f)); high = Mathf.Max(high, Mathf.Max(h, table[k]) + 22f);
            }
        }
        float G(float[] t, float lx, float lz) { float a = Mathf.Clamp((lx + _half) / _step, 0f, n - 1.001f), b = Mathf.Clamp((lz + _half) / _step, 0f, n - 1.001f); int i = (int)a, j = (int)b, k = j * n + i; a -= i; b -= j; return Mathf.Lerp(Mathf.Lerp(t[k], t[k + 1], a), Mathf.Lerp(t[k + n], t[k + n + 1], a), b); }
        // m inside the edge of the cliff: coves, and gullies along the cracks
        float Edge(float X, float Z, float d) => d - 14f + 34f * TerrainNoise.Fbm(X / 150f, Z / 150f, 3, 1115u) + 24f * Mathf.Abs(TerrainNoise.Fbm(X / 58f, Z / 58f, 2, 1116u)) + 5f * TerrainNoise.Fbm(X / 17f, Z / 17f, 2, 1117u);
        // The land without its cliffs: a beach or a bouldery slope that runs up to the height of the map, and under water the bed
        float Low(float X, float Z, float d, float h, float sand, float rough)
        {
            if (d < 0f) { float o = -d, bed = -(0.030f * o + 0.00012f * o * o); return Mathf.Lerp(bed, -(1.1f * (1f - Mathf.Exp(-o / 9f)) + 0.055f * o), rough) + (0.5f + 0.9f * rough) * TerrainNoise.Fbm(X / 24f, Z / 24f, 3, 1118u) * Mathf.Clamp01(o / 12f); }
            float shore = Mathf.Lerp(2.1f * (1f - Mathf.Exp(-d / 17f)) + 0.012f * d, 0.16f * Mathf.Min(d, 60f) + 0.03f * d + 2.6f * TerrainNoise.Fbm(X / 30f, Z / 30f, 3, 1119u) * Mathf.Clamp01(d / 18f), 1f - sand); return Mathf.Lerp(shore, Mathf.Max(h, shore), S((d - 30f) / 150f));
        }
        // wall: how high the cliff stands there over the land in front of it, 0: none; top: the land over it
        float Lie(float lx, float lz, float land, out float d, out float e, out float top, out float wall)
        {
            float o = G(own, lx, lz); d = e = -1000f; top = land; wall = 0f; if (o <= 0f) return land; float X = _x + lx, Z = _z + lz, c = G(cliff, lx, lz), s = G(beach, lx, lz), r = G(stones, lx, lz); d = G(off, lx, lz); float low = Low(X, Z, d, G(inland, lx, lz), s / Mathf.Max(0.01f, s + r + c), Mathf.Clamp01(r + 0.7f * c)); if (c <= 0.02f) return Mathf.Lerp(land, low, o);
            e = Edge(X, Z, d); float t = Mathf.Lerp(Mathf.Max(low, 0f), G(table, lx, lz), c * S((kIn - d) / 260f)); t = Mathf.Max(t, low); top = Mathf.Lerp(land, t, o); float foot = Mathf.Min(low, e < 0f ? -0.6f + 0.05f * e : 1.2f), ground = Mathf.Lerp(land, Mathf.Lerp(Mathf.Lerp(low, foot, c), t, S((e - 9f) / 11f)), o); wall = o * (t - Mathf.Max(0f, foot)) * S((o - 0.2f) / 0.3f); return ground;
        }
        public override float Ground(float x, float z, float land) => Lie(x, z, land, out _, out _, out _, out _);
        public override float Roof(float x, float z) => Mathf.Min(high, Mathf.Max(G(inland, x, z), Mathf.Max(0f, G(table, x, z))) + 20f);
        // All of Rock that is the same from top to bottom of a place, for the graphics card: WorldShore.hlsl does the rest as Rock, change both
        public RockCard.Shore Column(float x, float z, float land)
        {
            float ground = Lie(x, z, land, out float d, out float e, out float top, out float wall); var o = new RockCard.Shore { X = _x + x, Z = _z + z, ground = ground, top = top, wall = wall, edge = e, roof = Roof(x, z) }; if (d < -900f || d > 260f) { o.wall = 0f; o.edge = -1000f; return o; } if (d <= -75f || d >= 90f) return o;
            Boulders(x, z, d, e, out o.great, out o.many); return o;
        }
        void Boulders(float x, float z, float d, float e, out float great, out float many)
        {
            float c = G(cliff, x, z), r = G(stones, x, z), o = S((G(own, x, z) - 0.3f) / 0.3f), wet = S((d + 70f) / 28f) * S((26f - d) / 16f), band = S((d + 60f) / 22f) * S((78f - d) / 40f), foot = c * S((e + 34f) / 14f) * S((10f - e) / 8f); many = o * Mathf.Max(band * S(1.6f * r - 0.15f), 0.75f * foot) + o * 0.05f * band; great = 0.75f * o * wet * Mathf.Max(S(1.6f * r - 0.15f), 0.5f * foot);
        }
        public override float Rock(Vector3 p, float land, float spacing, out float leaf)
        {
            leaf = 0f; float ground = Lie(p.x, p.z, land, out float d, out float e, out float top, out float wall), rock = 8f, g = p.y - ground; if (d < -900f || g > 60f + wall || d > 260f) return rock; var q = new Vector3(_x + p.x, p.y, _z + p.z);
            if (wall > 3f && e > -24f && e < 44f)
            {
                float head = p.y - top - 0.7f + 6f * S((e - 20f) / 14f), body = Smax(-0.62f * (e - 0.10f * p.y - 5f * S((p.y / Mathf.Max(12f, top) - 0.55f) / 0.06f)), 0.62f * head, 4.5f); rock = body;
                if (body < 13f && body > -14f - 2f * spacing)
                {
                    float y = p.y - 1.3f, some = S((wall - 3f) / 9f), cut = 0.8f * RockLayers.Blocks(q, 24f, 8f, 2.3f, 4, 268, spacing) + Layers(q, spacing); rock += 1.3f * Mathf.Exp(-y * y / 3f) - some * Mathf.Clamp(cut, -5f, 4f) - (spacing < 1.2f ? 0.4f * RockLayers.Rough(q, 270u, spacing) : 0f);
                    leaf = Mathf.Clamp01((TerrainNoise.Fbm3(q.x / 8f, q.y / 6f, q.z / 8f, 3, 271u) - 0.06f - 0.60f * Mathf.Clamp01(-(p.y - top) / 7f - 0.3f)) * 8f); rock -= 1.4f * leaf;
                }
            }
            if (g < 16f && d > -75f && d < 90f)      // boulders: everywhere on their own coasts, the greatest in the water; under the cliffs what has fallen from them; on a beach one here and there
            {
                Boulders(p.x, p.z, d, e, out float great, out float b); if (b > 0.01f)
                {
                    float cliff = rock; rock = Mathf.Min(rock, Stones(q, g, 27f, great, 1120u)); rock = Mathf.Min(rock, Stones(q, g, 13f, 0.62f * b, 1121u)); if (rock < cliff && rock < 3f && rock > -4f) rock -= Mathf.Clamp(0.7f * RockLayers.Blocks(q, 6f, 1.7f, 1.3f, 3, 1126u, spacing), -0.9f, 0.8f) + (spacing < 1.2f ? 0.35f * RockLayers.Rough(q, 1127u, spacing) : 0f); if (spacing < 3f) rock = Mathf.Min(rock, Stones(q, g, 6.5f, 0.70f * b, 1122u)); if (spacing < 1.5f) rock = Mathf.Min(rock, Stones(q, g, 2.6f, 0.75f * b, 1123u)); if (rock < cliff) leaf = 0f;      // what grows on the cliff does not grow on a boulder before it
                }
            }
            return rock;
        }
        // The colours: sand, the grey earth between boulders, dry grass with scrub on the tablelands. The rock has its own from the shader
        public override Color Paint(float x, float z, float ground, float land)
        {
            float o = G(own, x, z); if (o <= 0f) return default; float X = _x + x, Z = _z + z, d = G(off, x, z), c = G(cliff, x, z), s = G(beach, x, z), w = TerrainNoise.Fbm(X / 7f, Z / 7f, 4, 454u), w2 = TerrainNoise.Fbm(X / 60f, Z / 60f, 3, 455u); float up = S((ground - 1.6f - 2f * w) / 2.2f) * S((d - 24f) / 30f + c + (ground - 5f) / 6f);
            var sand = Color.Lerp(new Color(0.36f, 0.33f, 0.275f), new Color(0.56f, 0.46f, 0.30f), S(1.6f * s + w)) * (1f + 0.15f * w); if (ground < 0.7f) sand *= Mathf.Lerp(0.72f, 1f, Mathf.Clamp01(ground / 0.7f)); var dry = Color.Lerp(new Color(0.29f, 0.235f, 0.125f), new Color(0.19f, 0.18f, 0.08f), 0.5f + 2f * w2 + w); dry = Color.Lerp(dry, new Color(0.075f, 0.092f, 0.036f), 0.8f * Mathf.Clamp01(0.35f + 1.8f * TerrainNoise.Fbm(X / 75f, Z / 75f, 3, 452u) + 1.2f * w)); var r = Color.Lerp(sand, dry, up); r.a = Mathf.Clamp01(1.4f * o) * (ground < 0f ? Mathf.Clamp01((ground + 9f) / 6f) : 1f); return r;
        }
        // Scrub and small oaks behind the beach and on the tablelands, thin where the salt reaches them
        public bool Self(float x, float z) => G(own, x, z) > 0.5f && G(off, x, z) > -30f; public float Foot(float x, float z) => Ground(x, z, G(inland, x, z));
        bool Green(float x, float z) { float g = Lie(x, z, G(inland, x, z), out float d, out float e, out _, out float wall); if (g < 1.8f || d < 26f || wall > 3f && e < 36f) return false; for (int i = 0; i < 2; i++) if (Mathf.Abs(Foot(x + (i == 0 ? 2.5f : 0f), z + (i == 1 ? 2.5f : 0f)) - g) > 2.4f) return false; return true; }
        public MediHills.Plant Tree(float x, float z, float u, float v, out float tall) { tall = 5f + 4f * v; float wood = TerrainNoise.Fbm((_x + x) / 170f, (_z + z) / 170f, 3, 450u) + 0.10f; return wood > 0.1f && u < 1.8f * wood * S((G(off, x, z) - 40f) / 90f) && Green(x, z) ? MediHills.Plant.Oak : MediHills.Plant.None; }
        public bool Bush(float x, float z, float u, float v, out float tall) { tall = 1.1f + 1.7f * v; return u < 0.85f * Mathf.Clamp01(0.62f + 1.8f * TerrainNoise.Fbm((_x + x) / 75f, (_z + z) / 75f, 3, 452u)) && Green(x, z); }
        static float N(double a, double b, double size, uint k, int oct = 3) => MediShores.N(a, b, size, k, oct);
    }
}
