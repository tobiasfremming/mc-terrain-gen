using System;
using UnityEngine;

// A real island from a height file ("ISL1", width, depth, metres a cell, then (m + 700) * 50 as ushort, from the south-west corner), set into the world smaller than it is
public sealed class IslandStamp
{
    public readonly int width, depth; public readonly float cell; readonly ushort[] _h; public Vector2 at, ice; public float size = 1f / 3f, tall = 0.5f; public string name;

    public static IslandStamp Load(byte[] b)
    {
        if (b == null || b.Length < 16 || b[0] != 'I' || b[1] != 'S' || b[2] != 'L' || b[3] != '1') return null; int w = BitConverter.ToInt32(b, 4), d = BitConverter.ToInt32(b, 8); if (w < 4 || d < 4 || b.Length != 16 + 2L * w * d) return null;
        var h = new ushort[w * d]; Buffer.BlockCopy(b, 16, h, 0, 2 * h.Length); return new IslandStamp(w, d, BitConverter.ToSingle(b, 12), h);
    }
    IslandStamp(int w, int d, float c, ushort[] h) { width = w; depth = d; cell = c; _h = h; }

    public float HalfX => 0.5f * (width - 3) * cell * size;
    public float HalfZ => 0.5f * (depth - 3) * cell * size;
    // x, z: metres east and north of its middle. Smooth between the measured points
    public float Height(double x, double z)
    {
        double u = x / (cell * size) + 0.5 * (width - 1), v = z / (cell * size) + 0.5 * (depth - 1); int i = (int)Math.Floor(u), j = (int)Math.Floor(v); if (i < 1 || j < 1 || i > width - 3 || j > depth - 3) return -1e4f; var a = Bell((float)(u - i)); var b = Bell((float)(v - j)); float h = 0f;
        for (int q = 0; q < 4; q++) { int k = (j + q - 1) * width + i - 1; h += b[q] * (a.x * _h[k] + a.y * _h[k + 1] + a.z * _h[k + 2] + a.w * _h[k + 3]); } return tall * (h / 50f - 700f);
    }
    static Vector4 Bell(float f) { float g = 1f - f, f2 = f * f, f3 = f2 * f; return new Vector4(g * g * g / 6f, (3f * f3 - 6f * f2 + 4f) / 6f, (-3f * f3 + 3f * f2 + 3f * f + 1f) / 6f, f3 / 6f); }
}

// Islands the saved world does not have: belts of skerries off coasts the ice once covered, and real islands (IslandStamp). They rise out of the sea; the files of the world stay as they are.
// The height depends on the place only. Any thread. SITE.md, "Islands"
public sealed class Islands
{
    readonly WorldData _w; readonly float[] _belt; readonly int _bw, _bh; readonly IslandStamp[] _real; const int kCoarse = 8; const float kLand = 4f;      // cells of the file to one of _belt; m above the sea where the world's own land is left alone

    // world and water become new ones with the islands in them; the old ones stay as they were
    public static void Add(ref WorldData world, ref SiteWater water, ISiteClimate climate, SiteParams p, IslandStamp[] real)
    {
        if (p.islands <= 0f && (real == null || real.Length == 0)) return; var on = new Islands(world, climate, p.islands, real ?? new IslandStamp[0]); var with = world.With(on); var old = water; var dry = new bool[old.kind.Length];
        SvabergPatch.Rows(old.depth, j => { for (int i = 0; i < old.width; i++) { int c = j * old.width + i; if (old.kind[c] != 1 && old.kind[c] != 2) continue; double x = (i + 0.5) * old.cell, z = (j + 0.5) * old.cell; dry[c] = on.Any(x, z) && with.Height(x, z, 4) > 0f; } });
        world = with; water = old.Without(dry);
    }

    Islands(WorldData w, ISiteClimate climate, float share, IslandStamp[] real)
    {
        _w = w; _real = real; _bw = Math.Max(2, w.width / kCoarse); _bh = Math.Max(2, w.depth / kCoarse); double sx = w.SizeX / _bw, sz = w.SizeZ / _bh; var near = new float[_bw * _bh]; _belt = new float[near.Length]; if (share <= 0f) return;
        for (int j = 0; j < _bh; j++) for (int i = 0; i < _bw; i++) { int land = 0; for (int k = 0; k < 16; k++) if (w.CellHeight(Mathf.Min((int)((j + (k / 4 + 0.5) / 4) * sz / w.cell), w.depth - 1) * w.width + Mathf.Min((int)((i + (k % 4 + 0.5) / 4) * sx / w.cell), w.width - 1)) > 0f) land++; near[j * _bw + i] = land / 16f; }
        for (int k = 0; k < 3; k++) WindWorldLayer.Blur(near, _bw, _bh, Mathf.Max(1, Mathf.RoundToInt(1500f / (kCoarse * w.cell))));
        for (int j = 0; j < _bh; j++) for (int i = 0; i < _bw; i++)
        {
            int c = j * _bw + i; float by = SiteRules.Smooth(0.004f, 0.10f, near[c]); if (by <= 0f) continue; double x = (i + 0.5) * sx, z = (j + 0.5) * sz; climate.Temperature(x, z, out float atSea, out _); float here = TerrainNoise.Fbm((float)(x / 17000.0), (float)(z / 17000.0), 2, 91u);
            _belt[c] = by * RaisedLand.Iced(atSea) * SiteRules.Smooth(-0.28f, 0.12f, here + 0.45f * (share - 0.5f)) * Mathf.Min(1f, 3f * share); foreach (var r in real) { double ax = r.at.x * w.SizeX, az = r.at.y * w.SizeZ, off = Math.Max(Math.Abs(x - ax) - r.HalfX, Math.Abs(z - az) - r.HalfZ); _belt[c] *= SiteRules.Smooth(100f, 1200f, (float)off); }
        }
    }

    float Belt(double mx, double mz)
    {
        float x = Mathf.Clamp((float)(mx / _w.SizeX * _bw - 0.5), 0f, _bw - 1.001f), z = Mathf.Clamp((float)(mz / _w.SizeZ * _bh - 0.5), 0f, _bh - 1.001f); int i = (int)x, j = (int)z, c = j * _bw + i; x -= i; z -= j; return Mathf.Lerp(Mathf.Lerp(_belt[c], _belt[c + 1], x), Mathf.Lerp(_belt[c + _bw], _belt[c + _bw + 1], x), z);
    }
    IslandStamp Real(double mx, double mz, out double x, out double z)
    {
        x = z = 0; foreach (var r in _real) { x = mx - r.at.x * _w.SizeX; z = mz - r.at.y * _w.SizeZ; if (Math.Abs(x) < r.HalfX && Math.Abs(z) < r.HalfZ) return r; } return null;
    }

    // May there be islands here? Quick
    public bool Any(double mx, double mz) => Belt(mx, mz) > 0f || Real(mx, mz, out _, out _) != null;
    // The way the ice went, or zero for the usual one
    public Vector2 Ice(double mx, double mz) => Real(mx, mz, out _, out _)?.ice ?? Vector2.zero;

    // height: of the world without them
    public float On(double mx, double mz, float height)
    {
        if (height >= kLand) return height; var r = Real(mx, mz, out double x, out double z); if (r != null) return Mathf.Max(height, r.Height(x, z)); float belt = Belt(mx, mz); if (belt <= 0f) return height;
        double u = mx * Svaberg.AlongX + mz * Svaberg.AlongZ, v = -mx * Svaberg.AlongZ + mz * Svaberg.AlongX; float n = TerrainNoise.Fbm((float)(u / 1500.0), (float)(v / 640.0), 5, 92u) + 0.35f * TerrainNoise.Fbm((float)(u / 260.0), (float)(v / 110.0), 2, 93u);
        float e = n - Mathf.Lerp(0.55f, 0.10f, belt), rise = (e > 0f ? 75f * e : 95f * e) - 420f * (1f - belt) * (1f - belt) * (1f - belt) - 14f * SiteRules.Smooth(-7f, kLand, height); return Mathf.Max(height, rise);       // a sound stays open between them and the coast
    }
}
