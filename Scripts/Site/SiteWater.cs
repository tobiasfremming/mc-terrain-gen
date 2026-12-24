using System;
using UnityEngine;

// How far the next fresh water and the next sea are from every cell of the saved world, and how high the fresh water stands. From Config/WorldLab/Water.bytes (WORLD_LAB.md).
public sealed class SiteWater
{
    public readonly int width, depth; public readonly float cell;
    public readonly byte[] kind;                // 0 land, 1 open sea, 2 inland sea, 3 lake, 4 river, 5 delta channel
    readonly byte[] _wide;                      // m, of rivers and channels
    readonly ushort[] _fresh, _salt, _level;    // tenths of a cell; the level of that fresh water as in the file
    readonly float _low, _high; const int kFar = 60000;

    public static SiteWater Load(byte[] b)
    {
        if (b == null || b.Length < 24 || b[0] != 'W' || b[1] != 'W' || b[2] != 'T' || b[3] != '1') return null;
        int w = BitConverter.ToInt32(b, 4), d = BitConverter.ToInt32(b, 8); if (w < 2 || d < 2 || b.Length < 24 + 9L * w * d) return null;
        int n = w * d; var kind = new byte[n]; Buffer.BlockCopy(b, 24, kind, 0, n); var level = new ushort[n]; Buffer.BlockCopy(b, 24 + n, level, 0, 2 * n); var wide = new byte[n]; Buffer.BlockCopy(b, 24 + 7 * n, wide, 0, n);
        return new SiteWater(w, d, BitConverter.ToSingle(b, 12), BitConverter.ToSingle(b, 16), BitConverter.ToSingle(b, 20), kind, level, wide);
    }

    public SiteWater(int width, int depth, float cell, float low, float high, byte[] kind, ushort[] level, byte[] wide)
    {
        this.width = width; this.depth = depth; this.cell = cell; _low = low; _high = high; this.kind = kind; _wide = wide; _level = (ushort[])level.Clone();
        _fresh = Spread(k => k >= 3, _level); _salt = Spread(k => k == 1 || k == 2, null);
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

    // What water stands or runs here. A river is a line from cell to cell, as wide as it is, not a row of squares
    public byte KindAt(in Spot s)
    {
        byte k = Nearest(s); if (k != 0 && k < 4) return k; int x0 = s.c % width, z0 = s.c / width; byte found = 0;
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
