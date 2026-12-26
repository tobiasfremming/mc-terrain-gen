using System;
using System.Collections.Generic;
using UnityEngine;

// Warm oases on volcanic land: heat from below gathers in low places, melts the snow and keeps the air mild; in the middle some spots boil. SITE.md, "Warm oases".
// The answer depends on the place alone. Any thread.
public sealed class WarmGround
{
    const double kCell = 1600.0; const float kMost = 750f, kLeast = 100f;       // m: at most one oasis in a cell, and its size from the middle to its rim
    sealed class Oasis { public double x, z; public float height, size; public Vector3[] boils; }     // boils: metres east and north of the middle, and across
    readonly WorldData _w; readonly SiteWater _water; readonly float _share; readonly Dictionary<(int, int), Oasis> _known = new Dictionary<(int, int), Oasis>();
    public WarmGround(WorldData world, SiteWater water, float share) { _w = world; _water = water; _share = share; }

    static float U(int x, int z, uint what) => (TerrainNoise.Hash(unchecked((uint)x), unchecked((uint)z), what) >> 8) * (1f / 16777216f);

    // The lowest of some spots in the cell: warm water and warm air run together there
    Oasis Make(int cx, int cz)
    {
        double bx = 0, bz = 0; float low = 1e9f;
        for (uint k = 0; k < 8; k++)
        {
            double x = (cx + U(cx, cz, 810u + 2u * k)) * kCell, z = (cz + U(cx, cz, 811u + 2u * k)) * kCell; if (x < 0 || z < 0 || x > _w.SizeX || z > _w.SizeZ) continue; float h = _w.Height(x, z, 4); if (h < 1f || h >= low || _water.KindAt(_water.At(x, z)) != 0) continue; low = h; bx = x; bz = z;
        }
        if (low > 1e8f || U(cx, cz, 801u) >= _share * SiteRules.Smooth(0.3f, 0.6f, _w.Layer(WorldData.Kind.Volcanism, bx, bz))) return null; float u = U(cx, cz, 802u), size = Mathf.Lerp(kLeast, kMost, u * u);
        var b = new Vector3[1 + (int)(3.99f * U(cx, cz, 803u) * Mathf.Sqrt(u))]; for (int i = 0; i < b.Length; i++) { uint q = (uint)i * 4u; float a = 2f * Mathf.PI * U(cx, cz, 830u + q), r = 0.35f * size * Mathf.Sqrt(U(cx, cz, 831u + q)); b[i] = new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), Mathf.Lerp(8f, 30f, U(cx, cz, 832u + q)) * Mathf.Lerp(0.6f, 1f, u)); }
        return new Oasis { x = bx, z = bz, height = low, size = size, boils = b };
    }
    Oasis Cell(int cx, int cz) { lock (_known) { if (!_known.TryGetValue((cx, cz), out var o)) { if (_known.Count > 20000) _known.Clear(); _known[(cx, cz)] = o = Make(cx, cz); } return o; } }

    // 0 none .. 1 the mild middle. height: of the ground here, m. boils 0..1: too hot for anything to grow
    public float At(double mx, double mz, float height, out float boils)
    {
        boils = 0f; float warm = 0f; if (_share <= 0f) return 0f; int cx = (int)Math.Floor(mx / kCell), cz = (int)Math.Floor(mz / kCell);
        for (int j = cz - 1; j <= cz + 1; j++)
            for (int i = cx - 1; i <= cx + 1; i++)
            {
                var o = Cell(i, j); if (o == null) continue; float dx = (float)(mx - o.x), dz = (float)(mz - o.z), d = Mathf.Sqrt(dx * dx + dz * dz) / o.size; if (d > 1.6f) continue;
                d = d * (1f + 0.45f * TerrainNoise.Fbm((float)(mx / (0.6 * o.size)), (float)(mz / (0.6 * o.size)), 3, 74u)) + Mathf.Max(0f, height - o.height) / 90f; warm = Mathf.Max(warm, SiteRules.Smooth(1f, 0.45f, d));      // it does not climb the hills round it
                foreach (var b in o.boils) { float r = Mathf.Sqrt((dx - b.x) * (dx - b.x) + (dz - b.y) * (dz - b.y)) / b.z * (1f + 0.4f * TerrainNoise.Fbm((float)(mx / 12.0), (float)(mz / 12.0), 2, 75u)); boils = Mathf.Max(boils, SiteRules.Smooth(1.3f, 0.7f, r)); }
            }
        return warm;
    }

    // Every oasis whose middle is in the box: for maps, steam and hot water
    public List<(double x, double z, float size)> Within(double x0, double z0, double x1, double z1)
    {
        var l = new List<(double, double, float)>(); for (int j = (int)Math.Floor(z0 / kCell); j <= (int)Math.Floor(z1 / kCell); j++) for (int i = (int)Math.Floor(x0 / kCell); i <= (int)Math.Floor(x1 / kCell); i++) { var o = Cell(i, j); if (o != null && o.x >= x0 && o.x < x1 && o.z >= z0 && o.z < z1) l.Add((o.x, o.z, o.size)); } return l;
    }
}
