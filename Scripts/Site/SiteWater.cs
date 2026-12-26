using System;
using UnityEngine;

// How far the next fresh water and the next sea are from every cell of the saved world, and how high the fresh water stands. From Config/WorldLab/Water.bytes (WORLD_LAB.md).
public sealed class SiteWater
{
    public readonly int width, depth; public readonly float cell;
    public readonly byte[] kind;                // 0 land, 1 open sea, 2 inland sea, 3 lake, 4 river, 5 delta channel
    readonly byte[] _wide;                      // m, of rivers and channels
    readonly ushort[] _fresh, _salt, _level;    // tenths of a cell; the level of that fresh water as in the file
    public Rivers rivers { get; private set; }  // the courses to the metre; null for water made without currents
    readonly float _low, _high; const int kFar = 60000;

    public static SiteWater Load(byte[] b)
    {
        if (b == null || b.Length < 24 || b[0] != 'W' || b[1] != 'W' || b[2] != 'T' || b[3] != '1') return null;
        int w = BitConverter.ToInt32(b, 4), d = BitConverter.ToInt32(b, 8); if (w < 2 || d < 2 || b.Length < 24 + 9L * w * d) return null;
        int n = w * d; var kind = new byte[n]; Buffer.BlockCopy(b, 24, kind, 0, n); var level = new ushort[n]; Buffer.BlockCopy(b, 24 + n, level, 0, 2 * n); var wide = new byte[n]; Buffer.BlockCopy(b, 24 + 7 * n, wide, 0, n);
        return new SiteWater(w, d, BitConverter.ToSingle(b, 12), BitConverter.ToSingle(b, 16), BitConverter.ToSingle(b, 20), kind, level, wide) { rivers = Rivers.Load(b) };
    }

    public SiteWater(int width, int depth, float cell, float low, float high, byte[] kind, ushort[] level, byte[] wide)
    {
        this.width = width; this.depth = depth; this.cell = cell; _low = low; _high = high; this.kind = kind; _wide = wide; _level = (ushort[])level.Clone();
        _fresh = Spread(k => k >= 3, _level); _salt = Spread(k => k == 1 || k == 2, null);
    }

    // The same water where the sea of these cells has become land. Its coast moves; rivers and lakes stay
    public SiteWater Without(bool[] dry) { var k = (byte[])kind.Clone(); for (int i = 0; i < k.Length; i++) if (dry[i] && (k[i] == 1 || k[i] == 2)) k[i] = 0; return new SiteWater(this, k); }
    SiteWater(SiteWater a, byte[] k) { width = a.width; depth = a.depth; cell = a.cell; _low = a._low; _high = a._high; _wide = a._wide; _level = a._level; _fresh = a._fresh; rivers = a.rivers; kind = k; _salt = Spread(q => q == 1 || q == 2, null); }

    // m from the shore line between the cells, the land positive, no more than most
    public short[] Offshore(float most)
    {
        var land = Spread(k => k != 1 && k != 2, null); var o = new short[kind.Length]; for (int i = 0; i < o.Length; i++) { float v = land[i] == 0 ? _salt[i] * 0.1f * cell - 0.5f * cell : 0.5f * cell - land[i] * 0.1f * cell; o[i] = (short)Mathf.Clamp(v, -most, most); } return o;
    }

    // Two sweeps over the map: each cell takes the nearest water of its neighbours (a diagonal step counts 1.4)
    ushort[] Spread(Func<byte, bool> source, ushort[] carry)
    {
        var o = new ushort[kind.Length]; for (int i = 0; i < o.Length; i++) o[i] = source(kind[i]) ? (ushort)0 : (ushort)kFar;
        void Take(int c, int from, int step) { int v = o[from] + step; if (v < o[c]) { o[c] = (ushort)v; if (carry != null) carry[c] = carry[from]; } }
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                int c = z * width + x; if (o[c] == 0) continue; if (x > 0) Take(c, c - 1, 10);
                if (z > 0) { Take(c, c - width, 10); if (x > 0) Take(c, c - width - 1, 14); if (x < width - 1) Take(c, c - width + 1, 14); }
            }
        for (int z = depth - 1; z >= 0; z--)
            for (int x = width - 1; x >= 0; x--)
            {
                int c = z * width + x; if (o[c] == 0) continue; if (x < width - 1) Take(c, c + 1, 10);
                if (z < depth - 1) { Take(c, c + width, 10); if (x < width - 1) Take(c, c + width + 1, 14); if (x > 0) Take(c, c + width - 1, 14); }
            }
        return o;
    }

    public struct Spot { public int c; public float x, z; }
    public Spot At(double mx, double mz)
    {
        float x = Mathf.Clamp((float)(mx / cell - 0.5), 0f, width - 1.001f), z = Mathf.Clamp((float)(mz / cell - 0.5), 0f, depth - 1.001f); int i = (int)x, j = (int)z; return new Spot { c = j * width + i, x = x - i, z = z - j };
    }
    float Mix(in Spot s, float a, float b, float c, float d) => Mathf.Lerp(Mathf.Lerp(a, b, s.x), Mathf.Lerp(c, d, s.x), s.z);
    float Metres(ushort[] a, in Spot s) => Mix(s, a[s.c], a[s.c + 1], a[s.c + width], a[s.c + width + 1]) * 0.1f * cell;
    public float FreshMetres(in Spot s) => Metres(_fresh, s);
    public float SaltMetres(in Spot s) => Metres(_salt, s);
    byte Nearest(in Spot s) => kind[s.c + (s.x >= 0.5f ? 1 : 0) + (s.z >= 0.5f ? width : 0)];

    // A lake is flat in the saved world, so its shore is not in the heights: it is a smooth line round the cells, a little crooked
    bool Lake(in Spot s)
    {
        int x0 = s.c % width, z0 = s.c / width; float sum = 0f; for (int j = -1; j < 3; j++) for (int i = -1; i < 3; i++) if (kind[Mathf.Clamp(z0 + j, 0, depth - 1) * width + Mathf.Clamp(x0 + i, 0, width - 1)] == 3) sum += Bell(s.x - i) * Bell(s.z - j);
        return sum > 0.02f && sum + 0.14f * TerrainNoise.Fbm((x0 + s.x) * cell / 70f, (z0 + s.z) * cell / 70f, 3, 73u) > 0.36f;
    }
    static float Bell(float t) { t = Mathf.Abs(t); return t < 1f ? (4f - 6f * t * t + 3f * t * t * t) / 6f : t < 2f ? (2f - t) * (2f - t) * (2f - t) / 6f : 0f; }

    // The sea by a coast (1 open, 2 inland), 0 where the cells round here are all sea or none is: at a coast the ground's own height says where the water ends
    public byte Coast(in Spot s)
    {
        int x0 = s.c % width, z0 = s.c / width, sea = 0, all = 0; byte what = 0; for (int z = Math.Max(z0 - 1, 0); z <= Math.Min(z0 + 2, depth - 1); z++) for (int x = Math.Max(x0 - 1, 0); x <= Math.Min(x0 + 2, width - 1); x++) { byte k = kind[z * width + x]; all++; if (k == 1 || k == 2) { sea++; what = k; } } return sea == all ? (byte)0 : what;
    }

    // What water stands or runs here, the sea by its cells (SiteModel.WaterAt: by the ground). A river is a line from cell to cell, as wide as it is, not a row of squares
    public byte KindAt(in Spot s)
    {
        byte k = Nearest(s); if (k == 1 || k == 2) return k; if (Lake(s)) return 3; int x0 = s.c % width, z0 = s.c / width; byte found = 0;
        if (rivers != null) return rivers.At((x0 + s.x + 0.5) * cell, (z0 + s.z + 0.5) * cell).edge <= 0f ? k == 5 ? k : (byte)4 : (byte)0;
        for (int z = Math.Max(z0 - 1, 0); z <= Math.Min(z0 + 2, depth - 1); z++)
            for (int x = Math.Max(x0 - 1, 0); x <= Math.Min(x0 + 2, width - 1); x++)
            {
                int c = z * width + x; if (kind[c] < 4) continue; float px = s.x - (x - x0), pz = s.z - (z - z0), half = 0.5f * _wide[c] / cell; if (px * px + pz * pz <= half * half) found = kind[c];
                for (int q = 0; q < 4; q++)     // east, and the three to the north
                {
                    int dx = q == 0 ? 1 : q - 2, dz = q == 0 ? 0 : 1, nx = x + dx, nz = z + dz; if (nx < 0 || nx >= width || nz >= depth) continue; int e = nz * width + nx; if (kind[e] < 3) continue;
                    if (dx != 0 && dz != 0 && (kind[c + dx] >= 3 || kind[c + dz * width] >= 3)) continue;       // round the corner already
                    float t = Mathf.Clamp01((px * dx + pz * dz) / (dx * dx + dz * dz)), ax = px - t * dx, az = pz - t * dz; half = 0.5f * (kind[e] == 3 ? _wide[c] : Mathf.Lerp(_wide[c], _wide[e], t)) / cell; if (ax * ax + az * az <= half * half) found = kind[c];
                }
            }
        return found;
    }

    // 0..1: how much of a river or lake seeps into the ground here: near it and hardly above it. Asked of each cell with its own water, or it would jump where two rivers are as near.
    // over: how far the place itself is above the saved ground, m
    public float Seep(in Spot s, Func<int, float> ground, float over, float reach, float rise)
    {
        float One(int c) => _fresh[c] >= kFar ? 0f : Mathf.Exp(-_fresh[c] * 0.1f * cell / reach) * SiteRules.Smooth(rise, 0f, ground(c) + over - (_low + _level[c] / 65535f * (_high - _low)));
        return Mix(s, One(s.c), One(s.c + 1), One(s.c + width), One(s.c + width + 1));
    }
}
