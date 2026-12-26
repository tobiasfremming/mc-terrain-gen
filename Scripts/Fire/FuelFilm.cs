using System;
using System.Collections.Generic;
using UnityEngine;

// Spilt fuel, or dry litter that caught: places of a hand's width or two that lie on what is there. Fuel runs on to the next place while it lies thicker than the ground holds it, downhill first; fire goes from place to
// place; a place with nothing beside it burns away faster, so all of it dies from the rim inwards. Plain sums; the ground is asked by a delegate: tested offline. The scene side is FireGround.
public enum FuelOn { Stone, Soil, Sand }
public delegate bool FuelRay(Vector3 from, Vector3 way, float far, out Vector3 at, out Vector3 n, out FuelOn on);

public sealed class FuelSpot
{
    public Vector3 at, n; public float r, fuel, flame, wet, scorch, spilt; public FuelOn on; public bool litter;     // m; fuel: mm lying there; the rest 0..1; spilt: how wet with fuel it has been
    internal float hot; internal int turn;
    public bool Alive => fuel > 0f || flame > 0f;
}

public sealed class FuelFilm
{
    public const int Most = 32; const float kNext = 1.5f, kBeside = 2.4f, kOut = 0.03f;     // radii to the next place; radii within which fire goes over; mm that no longer burn
    public readonly List<FuelSpot> spots = new List<FuelSpot>(Most);
    // Heart: the middle of what burns; Off: away from the ground or wall there, as a mean
    public float Flame { get; private set; } public float Kilowatt { get; private set; } public Vector3 Heart { get; private set; } public Vector3 Off { get; private set; } public bool Alive { get; private set; } = true; public bool Burns => Flame > 0f;

    // mm that stay where they fall; mm a second in full flame; s until a third is left, unlit
    static float Holds(FuelOn on) => on == FuelOn.Stone ? 0.8f : on == FuelOn.Soil ? 1.5f : 2.0f;
    static float Burning(FuelOn on) => on == FuelOn.Stone ? 0.056f : on == FuelOn.Soil ? 0.050f : 0.060f;
    static float Dries(FuelOn on) => on == FuelOn.Stone ? 80f : 130f;
    // sine of the slope: a wall keeps only a thin film; much fuel lies deeper, for it also fills the hollows
    static float Holds(FuelSpot s) { float fall = Mathf.Sqrt(Mathf.Max(0f, 1f - s.n.y * s.n.y)); return Holds(s.on) * (1f - 0.8f * fall) * Mathf.Sqrt(s.r / 0.13f); }
    static float Area(float r) => 1.95f * r * r;

    // ---- how it gets there ----------------------------------------------------------------------------------------------

    // On to the surface near p, seen from a little off it; over an edge it falls. from: where it comes from, so that it stops at a wall between.
    static bool Lay(FuelRay ray, Vector3 from, Vector3 fromN, Vector3 p, float r, out Vector3 at, out Vector3 n, out FuelOn on)
    {
        Vector3 eye = from + fromN * (0.5f * r), way = p + fromN * (0.5f * r) - eye; float far = way.magnitude;
        if (far > 1e-3f && ray(eye, way / far, far, out at, out n, out on)) return true;
        return ray(p + fromN * r, -fromN, 2.2f * r, out at, out n, out on) || ray(p + fromN * (0.5f * r), Vector3.down, 6f, out at, out n, out on);
    }
    FuelSpot Pour(Vector3 at, Vector3 n, FuelOn on, float r, float mm, FuelSpot not = null)
    {
        FuelSpot best = null; float near = 0.8f * r; foreach (var s in spots) { float d = (s.at - at).magnitude; if (d < near && !s.litter && s != not && Vector3.Dot(s.n, n) > 0.5f) { near = d; best = s; } }
        if (best == null)
        {
            if (spots.Count >= Most) { float most = float.MaxValue; foreach (var s in spots) { float d = (s.at - at).sqrMagnitude; if (d < most && !s.litter && s != not) { most = d; best = s; } } if (best == null) return null; }
            else spots.Add(best = new FuelSpot { at = at, n = n, on = on, r = r, turn = spots.Count * 5 });
        }
        best.fuel += mm * Area(r) / Area(best.r); Alive = true; return best;
    }
    // way: m/s with which it goes on. False: nothing there to lie on.
    public bool Spill(FuelRay ray, Vector3 point, Vector3 normal, Vector3 way, float litres, bool lit, float salt)
    {
        if (!(litres > 0f)) return false; normal = normal.sqrMagnitude > 0.1f ? normal.normalized : Vector3.up; Vector3 along = way - normal * Vector3.Dot(way, normal); float speed = along.magnitude, r = 0.13f * Mathf.Sqrt(Mathf.Clamp(litres / 0.5f, 0.4f, 6f)), far = Mathf.Min(0.10f * speed, 1.1f);
        Vector3 x = speed > 0.3f ? along / speed : Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(normal, x); if (!Lay(ray, point, normal, point, r, out var o, out var n0, out var on)) return false;
        const int main = 7, all = 10; float share = 0f; for (int i = 0; i < all; i++) share += Share(i); int laid = 0;
        for (int i = 0; i < all; i++)
        {
            // most of it in a drawn-out blot, a few splashes beyond
            float u = Noise(salt + 7.3f * i), v = Noise(salt + 3.1f * i + 40f), a = i < main ? Mathf.Lerp(-0.7f * r, 1.2f * r + far, i / (main - 1f)) : far + r * (2.2f + 1.6f * u) + 0.4f * far * v, b = i < main ? ((i & 1) == 0 ? 0.7f : -0.7f) * r * (0.5f + u) : (v - 0.5f) * (3f * r + 0.6f * far);
            float mm = litres * Share(i) / share / Area(r); if (!Lay(ray, o, n0, o + x * a + y * b, r, out var at, out var n, out var k)) { at = o; n = n0; k = on; } var s = Pour(at, n, k, r, mm); if (s == null) continue; laid++; if (lit) s.flame = Mathf.Max(s.flame, i < main ? 0.65f : 0.3f);
        }
        Sum(); return laid > 0;
    }
    static float Share(int i) => i < 7 ? 1.2f - 0.12f * i : 0.10f;
    static float Noise(float x) => Mathf.Repeat(Mathf.Sin(x * 12.9898f) * 43758.547f, 1f);
    // Dry grass, leaves, twigs. mm: as much as so much fuel, 0.3 .. 0.9.
    public bool Litter(Vector3 at, Vector3 n, float r, float mm) { if (spots.Count >= Most) return false; spots.Add(new FuelSpot { at = at, n = n, on = FuelOn.Soil, r = r, fuel = mm, flame = 0.2f, litter = true }); Alive = true; Sum(); return true; }

    // An open flame or something hot has touched it.
    public bool Light(Vector3 p, float reach) { bool any = false; foreach (var s in spots) if (s.fuel > 0.05f && s.flame <= 0f && s.wet < 0.6f && (s.at - p).sqrMagnitude < (reach + s.r) * (reach + s.r)) { s.flame = 0.15f; any = true; } if (any) Sum(); return any; }
    public void PutOut(Vector3 p, float reach) { foreach (var s in spots) if ((s.at - p).sqrMagnitude < reach * reach) { s.flame = 0f; s.wet = 1f; } Sum(); }

    // ---- a tenth of a second -----------------------------------------------------------------------------------------------

    // heat: W/m^2 from other fires (null: none); rain 0..1; wind m/s; under: is this place under water (null: no)
    public void Step(float dt, FuelRay ray, Func<Vector3, float> heat, Func<Vector3, bool> under, float rain, float wind)
    {
        int n = spots.Count;
        // runs on: each place gives what it cannot hold to the next, one ray or so a time
        for (int i = 0; i < n; i++)
        {
            var s = spots[i]; float hold = Holds(s), over = s.fuel - hold; if (s.litter || over < 0.06f * hold) continue; Vector3 g = Vector3.down - s.n * Vector3.Dot(Vector3.down, s.n); float fall = g.magnitude; s.turn++;
            float turn = fall > 0.08f ? (Noise(s.turn * 1.7f + i) - 0.5f) * 1.1f : s.turn * 2.39996f; Vector3 a = fall > 0.08f ? g / fall : Vector3.Cross(s.n, Mathf.Abs(s.n.x) < 0.7f ? Vector3.right : Vector3.forward).normalized, b = Vector3.Cross(s.n, a), way = a * Mathf.Cos(turn) + b * Mathf.Sin(turn), to = s.at + way * (kNext * s.r);
            float gives = over * Mathf.Min(0.8f, dt * (4f + 8f * fall)); FuelSpot next = null; float near = 0.95f * s.r; for (int k = 0; k < spots.Count; k++) { var q = spots[k]; if (q == s || q.litter) continue; float d = (q.at - to).magnitude; if (d < near) { near = d; next = q; } }
            if (next != null) { if (next.at.y < s.at.y - 0.3f * s.r || next.fuel / Holds(next) < s.fuel / hold) { if (next.at.y > s.at.y - 0.3f * s.r) gives = Mathf.Min(gives, 0.5f * Mathf.Max(0f, s.fuel - next.fuel)); s.fuel -= gives; next.fuel += gives * Area(s.r) / Area(next.r); } continue; }
            // no more places: what runs down a wall still goes to the nearest one there is
            if (spots.Count >= Most && fall < 0.3f || ray == null || !Lay(ray, s.at, s.n, to, s.r, out var at, out var m, out var on) || at.y > s.at.y + 0.7f * s.r) continue; var made = Pour(at, m, on, s.r, gives, s); if (made == null) continue; s.fuel -= gives; if (s.flame > 0.2f) made.flame = Mathf.Max(made.flame, 0.1f);
        }
        n = spots.Count;
        for (int i = 0; i < n; i++)
        {
            var s = spots[i]; if (!s.Alive) { s.flame = 0f; continue; } int beside = 0; float near = 0f;
            for (int k = 0; k < n; k++) { if (k == i) continue; var q = spots[k]; if (q.fuel <= 0.08f && q.flame <= 0f || (q.at - s.at).sqrMagnitude > kBeside * kBeside * s.r * s.r) continue; beside++; near = Mathf.Max(near, q.flame); }
            float rim = 1f - Mathf.Min(1f, beside / 5f); if (!s.litter) s.spilt = Mathf.Max(s.spilt, Mathf.Clamp01(s.fuel / 0.25f)); bool drowned = under != null && under(s.at);
            s.wet = drowned ? 1f : Mathf.Clamp01(s.wet + dt * ((s.litter ? 0.7f : 0.45f) * rain - 0.02f - 0.1f * s.flame));
            if (s.flame <= 0f)
            {
                s.fuel *= Mathf.Exp(-dt * (1f + 6f * rain + (drowned ? 20f : 0f)) / Dries(s.on)); if (s.fuel < kOut) { s.fuel = 0f; continue; }
                // its fumes catch from the flame beside it at once, from heat alone after a second or two
                float hot = near > 0.25f ? near * dt / 0.12f : 0f; if (heat != null) hot += Mathf.Max(0f, heat(s.at + s.n * 0.05f) - 6e3f) / 12e3f * dt; if (hot > 0f) s.hot += hot; else if (heat != null) s.hot = 0f; if (s.hot > 1f && s.wet < 0.6f) { s.flame = 0.12f; s.hot = 0f; } continue;
            }
            s.fuel -= Burning(s.on) * s.flame * (1f + 0.9f * rim) * (1f + 0.03f * Mathf.Min(wind, 12f)) * dt; s.scorch = Mathf.Min(1f, s.scorch + dt * s.flame * (s.on == FuelOn.Stone ? 0.07f : 0.14f));
            float want = Mathf.Clamp01((s.fuel - kOut) / 0.14f) * Mathf.Clamp01(1.15f - 1.35f * s.wet); s.flame = Mathf.MoveTowards(s.flame, want, dt * (want > s.flame ? 2.5f : 0.7f)); if (want <= 0.02f && s.flame < 0.04f) { s.flame = 0f; if (s.fuel < 2f * kOut) s.fuel = 0f; }
        }
        Sum();
    }
    void Sum()
    {
        float all = 0f, kw = 0f; Vector3 at = Vector3.zero, off = Vector3.zero; bool alive = false; foreach (var s in spots) { alive |= s.Alive; if (s.flame <= 0f) continue; float w = s.flame * Area(s.r) * (s.litter ? 150f : 900f); all += s.flame; kw += w; at += w * s.at; off += w * s.n; }
        Flame = all; Kilowatt = kw; Alive = alive; if (kw > 0f) { Heart = at / kw; Off = off / kw; } else if (spots.Count > 0) { foreach (var s in spots) at += s.at; Heart = at / spots.Count; }
    }
    // m that the flames of a place reach up: as high as so great a fire burns, no two the same.
    public float High(int i) { var s = spots[i]; return Mathf.Min(0.25f * Mathf.Pow(Mathf.Max(Kilowatt, 0.1f), 0.4f), 13f * s.r) * (0.4f + 0.6f * Noise(7f * i + 0.5f)) * Mathf.Sqrt(s.flame); }
    // The ground there is gone (dug, blown away): so is what lay on it. One place a call.
    int _feel; public void Feel(FuelRay ray) { if (spots.Count == 0) return; _feel = (_feel + 1) % spots.Count; var s = spots[_feel]; if (ray(s.at + s.n * 0.1f, -s.n, 0.25f, out var at, out _, out _) && (at - s.at).sqrMagnitude < 0.0036f) return; spots.RemoveAt(_feel); Sum(); }

    // W/m^2 to a small thing here: in the flames, in the hot air over them, by their glow.
    public float HeatAt(Vector3 p, Vector3 wind)
    {
        if (!Burns) return 0f; float sum = 0f; Vector3 to = p - Heart; foreach (var s in spots) if (s.flame > 0f && (p - s.at).sqrMagnitude < 2.5f) { Vector3 a = s.at + s.n * 0.03f; sum = Mathf.Max(sum, FireWood.HeatOf(p, a, a + Vector3.up * ((s.litter ? 0.12f : 0.3f) * s.flame), 0.8f * s.r, s.flame)); }
        return Mathf.Min(55e3f, Mathf.Max(sum, FireHeat.Plume(to, Mathf.Min(Kilowatt, 150f), wind)) + FireHeat.Glow(to.sqrMagnitude, Kilowatt));
    }
}
