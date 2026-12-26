using System;
using System.Collections.Generic;
using UnityEngine;

// What a cloth is and where it hangs. Positions from an origin of your choice, the same for all of them
public sealed class ClothSpec
{
    public Vector2[] outline;                                  // the cloth laid flat, m; x along the weft, y along the warp
    public (Vector2 on, Vector3 at)[] pins;                    // spots of it that are held, and where
    public Func<Vector2, Vector3> start;                       // about where each spot of it is before it falls into place, above what it lies on
    public ClothPole[] poles = Array.Empty<ClothPole>();       // what it lies on: branches, balls
    public float[] land; public Vector4 landAt; public int landWide;      // the ground, if it can reach it: ClothStep.land
    public float weight = 0.32f;                               // kg/m^2: coarse linen 0.3, wool 0.5
    public float shear = 260f, bend = 6e-4f, grip = 0.7f, thick = 0.012f, leak = 0.25f;      // leak: how much of the wind goes through
    public float fine = 0.14f, coarse = 0.34f;                 // m between its points near you and further off
    public uint seed = 1;

    // No outline is wrong: from the pins alone. The best even fit through them, bent so that it meets each
    public static Func<Vector2, Vector3> Between((Vector2 on, Vector3 at)[] pins, float lift = 0f) => q =>
    {
        Vector3 sum = Vector3.zero; float all = 0f; foreach (var p in pins) { float d = (p.on - q).sqrMagnitude; if (d < 1e-8f) return p.at; float k = 1f / (d * d); sum += p.at * k; all += k; } return sum / all + Vector3.up * lift;
    };
}

// The wind at the four corners of a box (x and z), m/s
public struct ClothAir
{
    public Vector3 w00, w10, w01, w11; public Vector4 box; public ClothAir(Vector3 all) { w00 = w10 = w01 = w11 = all; box = new Vector4(0f, 0f, 1f, 1f); }
    public Vector3 Mean => 0.25f * (w00 + w10 + w01 + w11);
}

// One cloth at one fineness, simulated: extended position based dynamics with many small steps (Macklin and others 2019, "Small Steps in Physics Simulation"). Any thread, one at a time
public sealed class ClothBody
{
    public readonly ClothSheet sheet; public readonly ClothSpec spec; public readonly Vector3[] x, v; public readonly float dt; readonly Vector3[] _before, _wind; readonly float[] _w; readonly ClothTether[] _tethers; int[] _near; Vector3 _went; float _left; int _pairs;
    public float Ahead => _left;        // s that are too short for a step: what is seen is that far ahead
    public int Pairs => _pairs;
    const float kRub = 0.4f;             // m^2/s: how fast a tremble spreads out, the same at every fineness
    const float kAir = 0.5f * 1.2f * 1.25f;      // half its density x a flat sheet's drag

    public ClothBody(ClothSpec s, float spacing, float dt)
    {
        spec = s; this.dt = dt; var on = new Vector2[s.pins.Length]; for (int i = 0; i < on.Length; i++) on[i] = s.pins[i].on; sheet = ClothSheet.Cut(s.outline, spacing, on, s.seed, s.shear, s.bend); int n = sheet.points.Length; x = new Vector3[n]; v = new Vector3[n]; _before = new Vector3[n]; _wind = new Vector3[n]; _w = new float[n]; _near = new int[2 * Mathf.Max(256, 3 * sheet.links.Length)];
        for (int i = 0; i < n; i++) { x[i] = s.start(sheet.points[i]); _w[i] = 1f / (s.weight * Mathf.Max(sheet.area[i], 0.15f * spacing * spacing)); } for (int i = 0; i < on.Length; i++) { _w[sheet.must[i]] = 0f; x[sheet.must[i]] = s.pins[i].at; }
        // to the three nearest pins: far pulls get through at once, however fine the cloth
        var t = new List<ClothTether>(); var far = new List<(float d, int pin)>(); for (int i = 0; i < n; i++)
        {
            if (_w[i] == 0f) continue; far.Clear(); foreach (int k in sheet.must) far.Add(((sheet.points[k] - sheet.points[i]).magnitude, k)); far.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.pin.CompareTo(b.pin));
            for (int k = 0; k < far.Count && k < 3; k++) { var d = sheet.points[far[k].pin] - sheet.points[i]; float askew = 2f * d.x * d.y / Mathf.Max(1e-9f, d.sqrMagnitude); t.Add(new ClothTether { point = i, pin = far[k].pin, most = far[k].d * (1.01f + 0.1f * askew * askew) }); }
        }
        _tethers = t.ToArray();
    }
    // Over the branches under it: a coarser sheet cuts through them between its points
    public void Clear()
    {
        foreach (var p in spec.poles) { Vector3 d = p.b - p.a; if (Mathf.Abs(d.y) > 0.6f * d.magnitude || p.ra > 0.12f) continue; float flat = Mathf.Max(1e-9f, d.x * d.x + d.z * d.z), wide = Mathf.Max(p.ra, p.rb) + 0.45f * sheet.spacing; for (int i = 0; i < x.Length; i++) { if (_w[i] == 0f) continue; float qx = x[i].x - p.a.x, qz = x[i].z - p.a.z, t = Mathf.Clamp01((qx * d.x + qz * d.z) / flat), top = p.a.y + t * d.y; qx -= t * d.x; qz -= t * d.z; if (qx * qx + qz * qz < wide * wide && x[i].y > top - 0.2f) x[i].y = Mathf.Max(x[i].y, top + Mathf.Lerp(p.ra, p.rb, t) + spec.thick + 0.01f); } }
    }
    public bool Held(int i) => _w[i] == 0f;

    // time: s since the last call. What is more than kLongest is dropped: after a long frame the cloth is a little late instead of wild
    public const float Longest = 1f / 12f;
    public void Step(float time, in ClothAir air, float damping = 0.5f)
    {
        if (!(time > 0f)) return; _left += Mathf.Min(time, Longest); int n = (int)(_left / dt); if (n <= 0) return; _left -= n * dt; var mean = air.Mean; _went += mean * (0.6f * n * dt);
        var s = new ClothStep { steps = n, dt = dt, gravity = new Vector3(0f, -9.81f, 0f), thick = spec.thick, grip = spec.grip, air = kAir * (1f - spec.leak), damping = damping, rub = kRub / (sheet.spacing * sheet.spacing), fastest = 14f, w00 = air.w00, w10 = air.w10, w01 = air.w01, w11 = air.w11, box = air.box, went = _went, ripple = 0.42f, rippleSize = 0.8f, land = spec.landAt, landWide = spec.land != null ? spec.landWide : 0 };
        _pairs = ClothFast.Step(x, v, _before, _wind, _w, sheet.links, sheet.folds, _tethers, sheet.tris, spec.poles, spec.land ?? Array.Empty<float>(), _near, s); if (_pairs * 2 >= _near.Length) _near = new int[2 * _near.Length];
    }
    // Threads and poles get their due without a swing from it
    public void Ease() { var keep = (Vector3[])v.Clone(); float left = _left; _left = 0f; for (int i = 0; i < 3; i++) { Array.Clear(v, 0, v.Length); Step(4.01f * dt, new ClothAir(Vector3.zero)); } Array.Copy(keep, v, v.Length); _left = left; }
    public void Still() { Array.Clear(v, 0, v.Length); _left = 0f; }
    public float Fastest { get { float o = 0f; foreach (var q in v) o = Mathf.Max(o, q.sqrMagnitude); return Mathf.Sqrt(o); } }
    // Points near a pole, for whoever wants to know what lies on it
    public bool Lies(int i, float within) { foreach (var p in spec.poles) { Vector3 d = p.b - p.a, q = x[i] - p.a; float t = Mathf.Clamp01(Vector3.Dot(q, d) / Mathf.Max(1e-9f, d.sqrMagnitude)); if ((q - t * d).magnitude < Mathf.Lerp(p.ra, p.rb, t) + within) return true; } return false; }
}
