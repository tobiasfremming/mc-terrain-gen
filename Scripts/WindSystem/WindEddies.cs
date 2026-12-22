using System;
using UnityEngine;

// What one level adds to the wind it was given: a square grid of extra wind (m/s) and of that level's own highs and lows (-1..1).
public sealed class WindEddyField
{
    public const int N = 128;
    public bool on;
    public double x0, z0, cell;                       // map metres of the south-west corner
    public readonly Vector2[] wind = new Vector2[N * N];
    public readonly float[] pressure = new float[N * N];

    // Extra wind and own pressure; fades to nothing over the last cells, 0 outside.
    public Vector2 At(double mx, double mz, out float own)
    {
        own = 0f;
        if (!on) return default;
        double dx = (mx - x0) / cell - 0.5, dz = (mz - z0) / cell - 0.5;
        if (!(dx > 0.0 && dz > 0.0 && dx < N - 1 && dz < N - 1)) return default;
        float fx = (float)dx, fz = (float)dz, edge = Mathf.Min(Mathf.Min(fx, fz), Mathf.Min(N - 1 - fx, N - 1 - fz));
        int i = (int)fx, j = (int)fz, c = j * N + i; fx -= i; fz -= j;
        float k = Mathf.Clamp01(edge / 3f), a = (1f - fx) * (1f - fz) * k, b = fx * (1f - fz) * k, d = (1f - fx) * fz * k, e = fx * fz * k;
        own = pressure[c] * a + pressure[c + 1] * b + pressure[c + N] * d + pressure[c + N + 1] * e;
        return wind[c] * a + wind[c + 1] * b + wind[c + N] * d + wind[c + N + 1] * e;
    }

    public void CopyFrom(WindEddyField o)
    {
        on = o.on; x0 = o.x0; z0 = o.z0; cell = o.cell;
        if (!on) return;
        Array.Copy(o.wind, wind, wind.Length); Array.Copy(o.pressure, pressure, pressure.Length);
    }
}

// The live part of one level (region or local). It is given the wind of the level above, bent by its own terrain, and keeps its own pressure
// map: highs and lows of its own size that are born, drift along with the wind, are pulled out of shape by it and die. World Domain's formula
// (pressure gradient + Coriolis) turns them into wind, and that wind carries itself on and is kept from piling up as in "Fast Fluid Dynamics
// Simulation on the GPU" (Mark Harris, GPU Gems 38; Stam's stable fluids). Like the moisture it has memory; after a jump of the clock it
// starts from the state that belongs to that moment, so the same jump always gives the same wind.
public sealed class WindEddies
{
    const int N = WindEddyField.N, kSweeps = 24;
    readonly double cell; readonly float size, strength, force, turn; readonly int seed;
    readonly float life;                               // s: how long a high or low keeps its identity
    public readonly WindEddyField now = new WindEddyField();
    readonly Vector2[] carrier = new Vector2[N * N];   // the wind given, m/s
    readonly float[] born = new float[N * N], q = new float[N * N];
    Vector2[] tmp = new Vector2[N * N]; float[] tmpP = new float[N * N];
    double time = double.NaN;

    // size: metres across one high or low; strength: extra wind as a share of the wind given.
    public WindEddies(double cell, float size, float strength, WindParams p, int seed)
    {
        this.cell = cell; this.size = Mathf.Max(size, 4f * (float)cell); this.strength = strength; this.seed = seed;
        float len = Mathf.Sqrt(p.pressureForce * p.pressureForce + p.coriolisStrength * p.coriolisStrength) + 1e-6f;
        force = p.pressureForce / len; turn = p.coriolisStrength / len;
        life = this.size / 5f * 1.5f;
    }

    // Advances to time t round (cx, cz). given: the wind of the level above at a place, m/s.
    public void Advance(double t, double cx, double cz, float latitude, Func<double, double, Vector2> given)
    {
        double dt = t - time;
        bool fresh = !now.on || !(dt >= 0.0) || dt > 1800.0;
        double mx = now.x0 + 0.5 * N * cell, mz = now.z0 + 0.5 * N * cell;
        if (fresh || Math.Abs(cx - mx) > 1.5 * cell || Math.Abs(cz - mz) > 1.5 * cell)
        {
            double x0 = Math.Round(cx / cell) * cell - 0.5 * N * cell, z0 = Math.Round(cz / cell) * cell - 0.5 * N * cell;
            int di = (int)Math.Round((x0 - now.x0) / cell), dj = (int)Math.Round((z0 - now.z0) / cell);
            now.x0 = x0; now.z0 = z0; now.cell = cell;
            if (!fresh) Shift(di, dj, t);
        }
        time = t; now.on = true;
        Carrier(given);
        float hemi = Mathf.Clamp(latitude * 4f, -1f, 1f);   // lows turn the other way in the south
        Born(t);
        if (fresh) { Array.Copy(born, now.pressure, born.Length); Array.Clear(q, 0, q.Length); Respond(1f, hemi); return; }
        if (dt <= 0.0) return;
        float fastest = 1f;
        for (int c = 0; c < carrier.Length; c++) fastest = Mathf.Max(fastest, carrier[c].sqrMagnitude);
        double step = 3.0 * cell / Math.Sqrt(fastest);
        int steps = Mathf.Clamp((int)Math.Ceiling(dt / step), 1, 6);   // a very fast clock shows fewer steps than time passed, not a stall
        float h = (float)Math.Min(dt / steps, step);
        for (int s = 0; s < steps; s++) Step(h, hemi);
    }

    void Step(float dt, float hemi)
    {
        // carried along by the whole wind, itself included
        float k = dt / (float)cell;
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int c = j * N + i;
                Vector2 w = carrier[c] + now.wind[c];
                float x = Mathf.Clamp(i - w.x * k, 0f, N - 1.001f), z = Mathf.Clamp(j - w.y * k, 0f, N - 1.001f);
                int a = (int)x, b = (int)z, o = b * N + a; x -= a; z -= b;
                float k00 = (1f - x) * (1f - z), k10 = x * (1f - z), k01 = (1f - x) * z, k11 = x * z;
                tmp[c] = now.wind[o] * k00 + now.wind[o + 1] * k10 + now.wind[o + N] * k01 + now.wind[o + N + 1] * k11;
                tmpP[c] = now.pressure[o] * k00 + now.pressure[o + 1] * k10 + now.pressure[o + N] * k01 + now.pressure[o + N + 1] * k11;
            }
        Project(tmp);
        Array.Copy(tmp, now.wind, tmp.Length);
        float renew = 1f - Mathf.Exp(-dt / life);
        for (int c = 0; c < born.Length; c++) now.pressure[c] = tmpP[c] + (born[c] - tmpP[c]) * renew;
        Respond(1f - Mathf.Exp(-dt / (0.5f * life)), hemi);
    }

    // The wind this level's pressure asks for, approached by share k.
    void Respond(float k, float hemi)
    {
        float g = 0.5f * size / (float)cell * strength * 0.75f;
        var p = now.pressure;
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int c = j * N + i;
                float gx = p[j * N + Math.Min(i + 1, N - 1)] - p[j * N + Math.Max(i - 1, 0)], gz = p[Math.Min(j + 1, N - 1) * N + i] - p[Math.Max(j - 1, 0) * N + i];
                float speed = carrier[c].magnitude * g;
                var want = new Vector2(-gx * force - gz * turn * hemi, -gz * force + gx * turn * hemi) * speed;
                now.wind[c] += (want - now.wind[c]) * k;
            }
    }

    // Takes out what would pile air up: q solves lap q = div v (open edges), v -= grad q. q is kept as the next start.
    void Project(Vector2[] v)
    {
        for (int s = 0; s < kSweeps; s++)
            for (int colour = 0; colour < 2; colour++)
                for (int j = 1; j < N - 1; j++)
                    for (int i = 1 + ((j + colour) & 1); i < N - 1; i += 2)
                    {
                        int c = j * N + i;
                        float div = 0.5f * (v[c + 1].x - v[c - 1].x + v[c + N].y - v[c - N].y);
                        q[c] += 1.6f * (0.25f * (q[c + 1] + q[c - 1] + q[c + N] + q[c - N] - div) - q[c]);
                    }
        for (int j = 1; j < N - 1; j++)
            for (int i = 1; i < N - 1; i++) { int c = j * N + i; v[c].x -= 0.5f * (q[c + 1] - q[c - 1]); v[c].y -= 0.5f * (q[c + N] - q[c - N]); }
    }

    // Every second point, blended between: the wind given is smooth next to this.
    void Carrier(Func<double, double, Vector2> given)
    {
        for (int j = 0; j < N; j += 2)
            for (int i = 0; i < N; i += 2) carrier[j * N + i] = given(now.x0 + (i + 0.5) * cell, now.z0 + (j + 0.5) * cell);
        for (int j = 0; j < N; j += 2)
            for (int i = 1; i < N; i += 2) carrier[j * N + i] = i + 1 < N ? 0.5f * (carrier[j * N + i - 1] + carrier[j * N + i + 1]) : carrier[j * N + i - 1];
        for (int j = 1; j < N; j += 2)
            for (int i = 0; i < N; i++) carrier[j * N + i] = j + 1 < N ? 0.5f * (carrier[(j - 1) * N + i] + carrier[(j + 1) * N + i]) : carrier[(j - 1) * N + i];
    }

    // The highs and lows being born at time t: smooth noise fixed to the map, changing over a life. -1..1.
    void Born(double t)
    {
        Array.Clear(born, 0, born.Length);
        Octave(size, t / life, 1, 1.1f);
        Octave(size * 0.45f, t / life * 1.7, 2, 0.5f);
    }

    void Octave(double scale, double phase, int salt, float amount)
    {
        long gx = (long)Math.Floor(now.x0 / scale), gz = (long)Math.Floor(now.z0 / scale), gt = (long)Math.Floor(phase);
        int m = (int)(N * cell / scale) + 3; float ft = Smooth((float)(phase - gt));
        var a = new float[m * m];
        for (int j = 0; j < m; j++)
            for (int i = 0; i < m; i++) a[j * m + i] = Mathf.Lerp(Value(gx + i, gz + j, gt, salt), Value(gx + i, gz + j, gt + 1, salt), ft);
        for (int j = 0; j < N; j++)
        {
            double z = (now.z0 + (j + 0.5) * cell) / scale - gz; int zi = (int)z; float fz = Smooth((float)(z - zi));
            for (int i = 0; i < N; i++)
            {
                double x = (now.x0 + (i + 0.5) * cell) / scale - gx; int xi = (int)x, c = zi * m + xi; float fx = Smooth((float)(x - xi));
                born[j * N + i] += amount * Mathf.Lerp(Mathf.Lerp(a[c], a[c + 1], fx), Mathf.Lerp(a[c + m], a[c + m + 1], fx), fz);
            }
        }
    }

    float Value(long x, long z, long t, int salt) => unchecked(WindWorldLayer.Hash(seed + salt * 7919, (int)x, (int)z, (int)t)) * 2f - 1f;
    static float Smooth(float f) => f * f * (3f - 2f * f);

    // The grid follows the viewer by whole cells; what comes in new starts from its own moment.
    void Shift(int di, int dj, double t)
    {
        Born(t);
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int a = i + di, b = j + dj, c = j * N + i; bool had = a >= 0 && b >= 0 && a < N && b < N;
                tmp[c] = had ? now.wind[b * N + a] : Vector2.zero; tmpP[c] = had ? now.pressure[b * N + a] : born[c];
            }
        Array.Copy(tmp, now.wind, tmp.Length); Array.Copy(tmpP, now.pressure, tmpP.Length); Array.Clear(q, 0, q.Length);
    }
}

// The live levels of one worker: region from the world wind, local from the region's live wind.
public sealed class WindLevels
{
    readonly WindModel m;
    readonly WindEddies region, local;

    public WindLevels(WindModel model)
    {
        m = model; var p = m.p;
        region = new WindEddies(p.regionCell, p.eddySize.x, p.eddyStrength.x, p, p.seed + 101);
        local = new WindEddies(p.localCell, p.eddySize.y, p.eddyStrength.y, p, p.seed + 202);
    }

    // Brings the levels a grid needs to s.time and gives s its own copy. Heights: where each level's gusts travel.
    public void Advance(WindWorldState s, double cx, double cz, WindLayer deepest, WindTerms terms)
    {
        s.region.on = s.local.on = false;
        if (deepest == WindLayer.World || (terms & WindTerms.Eddies) == 0) return;
        float lat = m.frame.Latitude(cz);
        double half = 0.5 * WindEddyField.N * m.p.regionCell;
        m.Prewarm(cx - half, cz - half, cx + half, cz + half, WindLayer.Region);
        region.Advance(s.time, cx, cz, lat, (x, z) => m.Sample(s, x, z, 400f, true, terms, WindLayer.Region).Horizontal);
        s.region.CopyFrom(region.now);
        if (deepest != WindLayer.Local) return;
        local.Advance(s.time, cx, cz, lat, (x, z) => m.Sample(s, x, z, 60f, true, terms).Horizontal);
        s.local.CopyFrom(local.now);
    }
}
