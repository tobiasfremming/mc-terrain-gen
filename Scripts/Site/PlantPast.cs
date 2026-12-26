using System;
using System.Collections.Generic;
using UnityEngine;

// Why good land is not all old wood: fires on dry land, storms that throw trees, animals that keep meadows open. Each has a place, a reach and a year, and the land's own conditions decide how many there are.
// The answer depends on the place alone. Any thread. SITE.md, "The solver"
public sealed class PlantPast
{
    public const float kLong = 200f;        // years: no trace any more
    enum What { Fire, Storm, Herd }
    sealed class Event { public What what; public double x, z; public float along, across, cos, sin, years; }
    static readonly double[] kCell = { 1000.0, 500.0, 700.0 }; readonly ISites _s; readonly PlantSolverParams _p; readonly Dictionary<(int, int, int), Event> _known = new Dictionary<(int, int, int), Event>();
    public PlantPast(ISites sites, PlantSolverParams p) { _s = sites; _p = p; }

    Event Make(int w, int cx, int cz)
    {
        float U(uint k) => (TerrainNoise.Hash(unchecked((uint)cx), unchecked((uint)cz), _p.seed * 613u + (uint)w * 97u + k) >> 8) * (1f / 16777216f); double x = (cx + U(1)) * kCell[w], z = (cz + U(2)) * kCell[w]; var c = _s.At(x, z); if (c.water) return null;
        var what = (What)w; float likely, along, across, size = U(4) * U(4), a = Mathf.Atan2(c.wind.toward.y, c.wind.toward.x) + 0.6f * (U(5) - 0.5f);
        if (what == What.Fire) { likely = _p.fires * (0.12f + 1.5f * SiteRules.Smooth(0.6f, 0.25f, c.moisture) * SiteRules.Smooth(8f, 20f, c.summer)); along = Mathf.Lerp(70f, 450f, size); across = along * Mathf.Lerp(0.35f, 0.6f, U(6)); }
        else if (what == What.Storm) { likely = 1.6f * _p.storms * SiteRules.Smooth(4f, 15f, c.wind.strong); along = Mathf.Lerp(20f, 130f, size); across = along * Mathf.Lerp(0.3f, 0.7f, U(6)); }
        else { likely = 1.6f * _p.grazing * SiteRules.Smooth(16f, 5f, c.degrees) * SiteRules.Smooth(0.25f, 0.45f, c.moisture) * SiteRules.Smooth(0.15f, 0.5f, c.richness) * SiteRules.Smooth(2f, 9f, c.summer) * (0.6f + 0.4f * Mathf.Exp(-c.toFresh / 400f)); along = Mathf.Lerp(60f, 280f, size); across = along * Mathf.Lerp(0.5f, 1f, U(6)); a = 6.28f * U(7); }
        return U(3) >= likely ? null : new Event { what = what, x = x, z = z, along = along, across = across, cos = Mathf.Cos(a), sin = Mathf.Sin(a), years = U(8) * (what == What.Fire ? 130f : 80f) };
    }
    Event Cell(int w, int cx, int cz) { lock (_known) if (_known.TryGetValue((w, cx, cz), out var e)) return e; var made = Make(w, cx, cz); lock (_known) { if (_known.Count > 50000) _known.Clear(); _known[(w, cx, cz)] = made; } return made; }

    // Those that can reach a tile of 128 m, kept: every plant of it asks
    readonly Dictionary<(int, int), Event[]> _near = new Dictionary<(int, int), Event[]>();
    Event[] Near(int tx, int tz)
    {
        lock (_near) if (_near.TryGetValue((tx, tz), out var have)) return have; var l = new List<Event>(); const double t = 128.0; double x0 = tx * t, z0 = tz * t;
        for (int w = 0; w < 3; w++) { double c = kCell[w]; for (int j = (int)Math.Floor(z0 / c) - 1; j <= (int)Math.Floor((z0 + t) / c) + 1; j++) for (int i = (int)Math.Floor(x0 / c) - 1; i <= (int)Math.Floor((x0 + t) / c) + 1; i++) { var e = Cell(w, i, j); if (e == null) continue; double r = 1.5 * Math.Max(e.along, e.across); if (e.x > x0 - r && e.x < x0 + t + r && e.z > z0 - r && e.z < z0 + t + r) l.Add(e); } }
        var a = l.ToArray(); lock (_near) { if (_near.Count > 20000) _near.Clear(); _near[(tx, tz)] = a; } return a;
    }

    // Years since the wood here went, kLong where it never did. grazed 0..1: kept open. moisture: a fire dies on wet ground
    public float At(double x, double z, float moisture, out float grazed)
    {
        float years = kLong, bend = float.NaN; grazed = 0f;
        foreach (var e in Near((int)Math.Floor(x / 128.0), (int)Math.Floor(z / 128.0)))
        {
            float dx = (float)(x - e.x), dz = (float)(z - e.z), a = (dx * e.cos + dz * e.sin) / e.along, b = (dz * e.cos - dx * e.sin) / e.across, d = Mathf.Sqrt(a * a + b * b); if (d > 1.5f) continue;
            if (float.IsNaN(bend)) bend = TerrainNoise.Fbm((float)(x / 110.0), (float)(z / 110.0), 4, _p.seed * 31u + 9u); d *= 1f + 0.8f * bend; if (e.what == What.Fire) d += SiteRules.Smooth(0.6f, 0.85f, moisture);
            if (e.what == What.Herd) grazed = Mathf.Max(grazed, SiteRules.Smooth(1.05f, 0.8f, d)); else if (d < 1f) years = Mathf.Min(years, e.years);
        }
        return years;
    }
}
