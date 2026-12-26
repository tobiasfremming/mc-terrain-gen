using System;
using System.Collections.Generic;
using UnityEngine;

public enum SmokeKind { Dry, Wet, Dark }        // thin blue-grey; thick white; black-brown (resin, leaves)

// One column of smoke: a bent tube through puffs that rise, widen, cool and are carried off, each by the wind where it is. No Unity calls: also run outside the Editor.
//   A puff is a cross-section of the plume (Morton, Taylor, Turner 1956): what it draws in from the side widens it, thins its heat and slows it; the still air's own
//   layering stops it in the end. In a wind it takes the wind on by the same mixing. Its smoke is kept: what hides (m^2) is spread over ever more room.
public sealed class SmokeColumn
{
    public struct Puff
    {
        public Vector3 at, go, side;        // m, m/s; a direction across the tube that turns as little as possible
        public float wide, heat, hides;     // m; m/s^2 of lift; m^2 that the smoke of this piece covers
        public float along, age;            // m of smoke made before it (its place in the noise); s
        public Vector3 kind;                // shares dry, wet, dark
        public int number;                  // counted at the fire: far off only every 2nd, 4th, 8th .. is drawn, always the same ones
        public float turns;                 // its place among the puffs of a flickering fire: thicker, thinner, now and then none
        public float born;                  // 0 at the fire .. 1 where the fluid's own smoke has gone
    }
    // What the renderer needs of a puff, 6 float4 as SmokePuff in FireSmoke.hlsl.
    public struct Seen { public Vector4 at, across, side, colour, lit, lamp, other, from; public const int Stride = 128; }

    public const int Most = 56;
    public readonly List<Puff> puffs = new List<Puff>(Most + 1);        // oldest first; the last one sits at the fire
    public Vector3 from; public float size = 0.3f;                      // where it begins, m; its radius there
    public float Covers { get; private set; }                           // m^2 of smoke a second
    public float Power { get; private set; }                            // kW that lift it
    public Vector3 Kind { get; private set; } = new Vector3(1f, 0f, 0f);
    public float stable = 1.5e-4f;                                      // 1/s^2: how strongly the air is layered; about 1e-3 on a still evening
    public bool cooled;                                                 // it takes over smoke that has risen some metres already (FireRise)
    public float life = 90f, rain, lift = 14f;
    public bool Gone => puffs.Count == 0;
    float _made, _quiet, _turns; int _count; bool _begun;

    public void Begin(Vector3 at, float radius) { puffs.Clear(); from = at; size = radius; Covers = Power = _made = _quiet = _turns = 0f; _begun = false; }

    // This step's feed. covers: m^2 of smoke a second. A new fire begins at once, later ones ease in.
    public void Feed(Vector3 at, float radius, float covers, float kilowatt, Vector3 kind, float dt)
    {
        float k = _begun ? 1f - Mathf.Exp(-dt / 0.8f) : 1f; if (covers > 1e-4f) { _quiet = 0f; } else _quiet += dt;
        if (covers > 1e-4f || kilowatt > 0.01f) { from = _begun ? Vector3.Lerp(from, at, 1f - Mathf.Exp(-dt / 0.35f)) : at; size = Mathf.Lerp(_begun ? size : radius, radius, k); if (kind.sqrMagnitude > 0f) Kind = Vector3.Lerp(_begun ? Kind : kind, kind, k); _begun = true; }
        Covers = Mathf.Lerp(Covers, Mathf.Max(0f, covers), _quiet > 0f ? 1f - Mathf.Exp(-dt / 1.2f) : k); Power = Mathf.Lerp(Power, Mathf.Max(0f, kilowatt), k);
        life = 70f + 6f * Mathf.Sqrt(Power);
    }

    // wind: m/s at a place. Steps of at most 0.1 s.
    public void Step(float dt, Func<Vector3, Vector3> wind)
    {
        if (!(dt > 0f)) return; bool burns = Covers > 2e-3f && _begun;
        // F = g Q / (rho c T): m^4/s^3 for the convective two thirds of the heat, over pi
        // A campfire's true plume lies nearly flat in a breeze; small fires get more lift than they have, so that one sees their smoke go up. Big ones have their own.
        float r0 = Mathf.Max(0.08f, size), F = 2.8e-2f * 0.67f * Power / Mathf.PI * (1f + lift / (1f + Power / 300f)), w0 = Mathf.Clamp(0.9f * Mathf.Pow(Mathf.Max(F, 0.01f) / r0, 1f / 3f), 0.4f, 9f);
        for (int i = puffs.Count - 1; i >= 0; i--)
        {
            var p = puffs[i]; p.age += dt; Vector3 air = wind(p.at), rel = p.go - air; float w = p.go.y, slip = rel.magnitude, blow = new Vector2(air.x, air.z).magnitude;
            // small whirls of its own: they bend the tube, more the wider it is
            float s = p.along / (5f * r0 + 2.5f * p.wide), t = p.age * 0.05f; float stir = 0.07f * blow + 0.24f * Mathf.Abs(w) + 0.08f;
            Vector3 eddy = new Vector3(FireNoise.At(s, t, 3.7f), 0.5f * FireNoise.At(s, t, 17.1f), FireNoise.At(s, t, 29.3f)) * (2f * stir);
            float grow = 0.10f * slip + 0.042f * blow + 0.03f, was = p.wide; p.wide += grow * dt; float keep = was / p.wide; keep *= keep;
            p.heat = p.heat * keep - stable * w * dt; Vector3 go = air + (p.go - air) * keep; go.x = Mathf.Lerp(go.x, air.x, 0.6f * dt); go.z = Mathf.Lerp(go.z, air.z, 0.6f * dt); go.y += (p.heat * 0.8f - 0.05f * Mathf.Abs(w) * w / Mathf.Max(1f, p.wide)) * dt;
            if (p.heat < 0f) go.y *= Mathf.Exp(-0.25f * dt);                // it has found its level
            p.go = go; p.at += (go + eddy) * dt; if (p.at.y < from.y + 0.3f * p.wide && p.age > 1f) p.at.y = Mathf.Lerp(p.at.y, from.y + 0.3f * p.wide, dt);
            p.hides *= Mathf.Exp(-dt * (0.012f + 0.05f * rain)); p.born = Mathf.Min(1f, p.born + dt * (Mathf.Abs(w) + blow) / (2.2f * r0 + 0.2f)); puffs[i] = p;
        }
        // neighbours pull each other along: no puff overtakes the next, the tube never folds
        for (int i = 1; i < puffs.Count - 1; i++)
        {
            var p = puffs[i]; var a = puffs[i - 1]; var b = puffs[i + 1]; float k = 1f - Mathf.Exp(-dt * (0.25f + (0.35f * p.go.magnitude + 0.2f) / p.wide)); p.go = Vector3.Lerp(p.go, 0.5f * (a.go + b.go), k);
            float u = (a.along - p.along) / Mathf.Min(-1e-4f, a.along - b.along); p.at = Vector3.Lerp(p.at, Vector3.Lerp(a.at, b.at, Mathf.Clamp(u, 0.2f, 0.8f)), 0.35f * k); puffs[i] = p;
        }
        if (burns)
        {
            Vector3 air = wind(from), go = Vector3.up * w0 + new Vector3(air.x, 0f, air.z) * 0.6f; { float more = (go.magnitude + 0.5f * new Vector2(air.x, air.z).magnitude) * dt; _made += more; _turns += more / r0; }
            Puff New() => new Puff { at = from, go = go, side = Vector3.right, wide = r0, heat = Mathf.Min(12f, F / (w0 * r0 * r0)), along = _made, turns = _turns, kind = Kind, number = _count };
            if (puffs.Count == 0) puffs.Add(New());
            // the last one stays at the fire until the one before it is far enough off
            var last = puffs[puffs.Count - 1]; last.at = from; last.go = go; last.age = 0f; last.born = 0f; last.wide = r0; last.along = _made; last.turns = _turns; last.kind = Kind; last.heat = Mathf.Min(12f, F / (w0 * r0 * r0)); last.hides += Covers * dt; puffs[puffs.Count - 1] = last;
            if (puffs.Count == 1 || (puffs[puffs.Count - 2].at - from).sqrMagnitude > r0 * r0) { last.hides *= 0.5f; puffs[puffs.Count - 1] = last; _count++; var n = New(); n.hides = last.hides; n.side = last.side; puffs.Add(n); }
        }
        // too close together for their width: one goes, its smoke to its neighbours. Never the ends.
        for (int i = puffs.Count - 3; i >= 1; i--) if (puffs[i].born >= 1f && (puffs[i - 1].at - puffs[i].at).magnitude < 0.8f * puffs[i].wide) { Drop(i); i--; }
        while (puffs.Count > Most) { int least = 1; float near = float.MaxValue; for (int i = 1; i < puffs.Count - 2; i++) { float d = (puffs[i - 1].at - puffs[i + 1].at).magnitude / puffs[i].wide; if (d < near) { near = d; least = i; } } Drop(least); }
        // the first smoke of a fire that has grown since is overtaken by what follows: it goes into that, else the tube would turn back on itself there and hang beside it as a thin sheet
        for (int i = 0; i < puffs.Count - 4; i++)
        {
            Vector3 way = puffs[i + 1].at - puffs[i + 3].at; if (Vector3.Dot(puffs[i].at - puffs[i + 1].at, way.normalized) > 0.35f * puffs[i + 1].wide) continue; if (i > 0 && puffs[i - 1].hides > 0.2f * puffs[i].hides) continue;
            var p = puffs[i]; p.hides *= Mathf.Exp(-dt / 1.2f); puffs[i] = p; if (i == 0 && p.hides < 0.02f * puffs[1].hides) { puffs.RemoveAt(0); i--; }
        }
        // the oldest goes when nothing is left to see of it
        while (puffs.Count > 0 && (puffs[0].age > life || puffs.Count == 1 && !burns)) puffs.RemoveAt(0);
        // turn the side vectors along
        Vector3 side = Vector3.right;
        for (int i = puffs.Count - 1; i >= 0; i--) { var p = puffs[i]; Vector3 n = Way(i); side = p.age <= 0f ? p.side : side; side -= n * Vector3.Dot(side, n); side = side.sqrMagnitude > 1e-4f ? side.normalized : Vector3.Cross(n, Mathf.Abs(n.x) < 0.7f ? Vector3.right : Vector3.forward).normalized; p.side = side; puffs[i] = p; }
    }
    void Drop(int i)
    {
        var p = puffs[i]; var a = puffs[i - 1]; var b = puffs[i + 1]; float da = (a.at - p.at).magnitude, db = (b.at - p.at).magnitude, u = da / Mathf.Max(1e-4f, da + db); a.hides += (1f - u) * p.hides; b.hides += u * p.hides; puffs[i - 1] = a; puffs[i + 1] = b; puffs.RemoveAt(i);
    }
    Vector3 Way(int i)      // from the fire outwards
    {
        Vector3 d = puffs[Mathf.Max(0, i - 1)].at - puffs[Mathf.Min(puffs.Count - 1, i + 1)].at; return d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.up;
    }

    public static readonly Vector3[] Colours = { new Vector3(0.50f, 0.53f, 0.58f), new Vector3(0.80f, 0.80f, 0.79f), new Vector3(0.075f, 0.065f, 0.058f) };

    readonly List<float> _puffing = new List<float>(Most + 1);
    // How far the light of a fire carries through its smoke, m: a campfire's 4, a burning tree's some 13.
    public static float Reach(float kilowatt) => 4f * Mathf.Pow(Mathf.Clamp(kilowatt, 30f, 6000f) / 30f, 0.22f);
    // The widest a fire of that power can be where its smoke begins: about a megawatt a square metre.
    public static float Widest(float kilowatt) => 0.35f + 0.8f * Mathf.Sqrt(Mathf.Max(0f, kilowatt) / 1000f);
    // A big fire gets too little air: brown to dark smoke even from dry wood. Share of dark, 0..0.75
    public static float Sooty(float kilowatt) => 0.75f * Mathf.SmoothStep(0f, 1f, Mathf.Log10(Mathf.Max(1f, kilowatt) / 100f) / 1.2f);
    // Of a candela at the fire, so much lights the smoke at a distance (squared): it is lost within a few metres. The same in FireMarch.compute.
    public static float FireLight(float away2) { float k = Mathf.Clamp01(1f - away2 / 16f); return k * k / (1.6f * away2 + 2.2f); }
    // Whether a fire of so many kW feeds this column: 0 or more, yes. Big flames draw their neighbours in, so one crown is one column. It has nothing to do with where one looks from.
    public float Pull(Vector3 at, float radius, float kilowatt) => 1f + Mathf.Min(radius, 0.5f) + 0.14f * Mathf.Pow(Mathf.Max(kilowatt, Power), 0.4f) + size - (from - at).magnitude;
    readonly List<Vector3> _at = new List<Vector3>(Most + 1), _n = new List<Vector3>(Most + 1); readonly List<float> _far = new List<float>(Most + 1);
    // The tube as it is drawn: without bends tighter than it is wide, for there its slices cut through each other (straight edges, folded sheets). Both ends stay where they are.
    void Smooth()
    {
        _at.Clear(); _n.Clear(); _far.Clear(); int c = puffs.Count; float arc = 0f; for (int i = 0; i < c; i++) { if (i > 0) arc += (puffs[i].at - puffs[i - 1].at).magnitude; _far.Add(arc); }
        for (int i = 0; i < c; i++)
        {
            float s = Mathf.Min(0.8f * puffs[i].wide, 0.45f * Mathf.Min(_far[i], arc - _far[i])), all = 1f; Vector3 sum = puffs[i].at; if (s < 1e-3f) { _at.Add(sum); continue; }
            for (int way = -1; way <= 1; way += 2) for (int j = i + way; j >= 0 && j < c; j += way) { float d = (_far[j] - _far[i]) / s; if (d * d > 5f) break; float w = Mathf.Exp(-0.5f * d * d) * 0.5f * (_far[Mathf.Min(c - 1, j + 1)] - _far[Mathf.Max(0, j - 1)]) / Mathf.Max(1e-3f, 0.5f * (_far[Mathf.Min(c - 1, i + 1)] - _far[Mathf.Max(0, i - 1)])); w = Mathf.Min(w, 4f); sum += w * puffs[j].at; all += w; }
            _at.Add(sum / all);
        }
        for (int i = 0; i < c; i++) { Vector3 d = _at[Mathf.Max(0, i - 1)] - _at[Mathf.Min(c - 1, i + 1)]; _n.Add(d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.up); }
        for (int pass = 0; pass < 10; pass++) for (int i = 0; i + 1 < c; i++)
        {
            float turn = (_n[i] - _n[i + 1]).magnitude * 1.2f * Mathf.Max(puffs[i].wide, puffs[i + 1].wide), gap = 0.9f * (_at[i] - _at[i + 1]).magnitude; if (turn <= gap) continue;
            float k = 0.5f * (1f - gap / turn); Vector3 a = _n[i], b = _n[i + 1]; _n[i] = Vector3.Lerp(a, b, k).normalized; _n[i + 1] = Vector3.Lerp(b, a, k).normalized;
        }
    }
    // The puffs as drawn, from the fire outwards. least: m between two that are worth telling apart from where one stands (0: all). glow: light of the fire's lamp, there.
    public int Show(List<Seen> to, float least, Vector3 glow, Vector3 lamp)
    {
        float reach = Reach(Power), dark = Mathf.Clamp01(Kind.z / Mathf.Max(1e-3f, Kind.x + Kind.y + Kind.z)); var lit = new Vector4(lamp.x, lamp.y, lamp.z, 16f / (reach * reach)); int first = to.Count, prev = -1, every = 1; for (float d = Mathf.Max(0.15f, size); d < 0.7f * least; d *= 2f) every *= 2; _puffing.Clear(); if (puffs.Count < 2) return 0; Smooth();
        for (int i = puffs.Count - 1; i >= 0; i--)
        {
            var p = puffs[i]; if (i > 0 && prev >= 0 && i < puffs.Count - 2) { float gap = (puffs[prev].at - p.at).magnitude; if (gap < least && (gap < 0.4f * least || p.number % every != 0)) continue; } prev = i;
            float room = 0f; if (i > 0) room += 0.5f * (puffs[i - 1].at - p.at).magnitude; if (i < puffs.Count - 1) room += 0.5f * (puffs[i + 1].at - p.at).magnitude; if (i == 0 || i == puffs.Count - 1) room *= 2f;
            // no end is ever cut: it fades in at the fire and out with age
            float left = p.born * p.born * (3f - 2f * p.born) * Mathf.Clamp01(3f * (1f - p.age / life)) * (i == 0 ? 0f : 1f), thick = p.hides / (Mathf.PI * p.wide * p.wide * Mathf.Max(room, 0.35f * p.wide)) * left * (1f + (cooled ? 1.2f : 4f) * (1f - Mathf.Exp(-p.age / (cooled ? 5f : 2f))));      // it shows more as it cools
            Vector3 n = _n[i], side = p.side - n * Vector3.Dot(p.side, n), c = p.kind.x * Colours[0] + p.kind.y * Colours[1] + p.kind.z * Colours[2]; float sum = Mathf.Max(1e-3f, p.kind.x + p.kind.y + p.kind.z); Vector3 l = glow * Mathf.Lerp(1f, 0.35f, (Power - 100f) / 1000f);
            float beat = Mathf.Lerp(1f, 0.4f, (Power - 200f) / 1500f) * (0.9f * FireNoise.At(p.turns * 0.21f, 5.3f, 1.7f) + 0.7f * FireNoise.At(p.turns * 0.055f, 1.1f, 9.2f)); _puffing.Add(Mathf.Clamp(1f + 1.5f * beat, Mathf.Lerp(0.55f, 0.06f, p.age / 5f), 2.2f));
            to.Add(new Seen { at = new Vector4(_at[i].x, _at[i].y, _at[i].z, p.wide * (1f + 0.3f * Mathf.Clamp(beat, -0.8f, 0.8f))), across = new Vector4(n.x, n.y, n.z, thick), side = new Vector4(side.x, side.y, side.z, p.along), colour = new Vector4(c.x / sum, c.y / sum, c.z / sum, p.age), lit = new Vector4(l.x, l.y, l.z, 0f), lamp = lit });
        }
        // even: the pieces are cut unevenly, the smoke is not
        for (int i = first + 1; i < to.Count - 1; i++) { var p = to[i]; p.lit.w = 0.25f * to[i - 1].across.w + 0.5f * p.across.w + 0.25f * to[i + 1].across.w; to[i] = p; }
        for (int i = first + 1; i < to.Count - 1; i++) { var p = to[i]; float t = Mathf.Lerp(p.lit.w, p.across.w, i < first + 3 ? 1f : 0f) * _puffing[i - first]; p.across.w = t / (1f + t * p.at.w / Mathf.Lerp(0.55f, 1.6f, dark)); p.lit.w = 0f; to[i] = p; }
        // over some widths, not over one piece: that looked like a tube sawn off. The upper end always, the lower one when it has left the fire
        float off = puffs[puffs.Count - 1].born; Ends(to, first, to.Count - 1, 1, off * off); Ends(to, to.Count - 1, first, -1, 1f); return to.Count - first;
    }
    static void Ends(List<Seen> to, int from, int end, int way, float much)
    {
        if (much < 0.01f) return; float far = 0f, thin = 0f; Vector3 was = to[from].at;      // smoke that has all but gone does not count, so nothing jumps when it is taken away
        for (int i = from; i != end + way; i += way) { var p = to[i]; Vector3 at = p.at; far += (at - was).magnitude * Mathf.Clamp01(4f * thin / Mathf.Max(1e-6f, p.across.w)); was = at; thin = p.across.w; float k = Mathf.Clamp01(far / (3.5f * p.at.w)); if (k >= 1f) break; p.across.w *= Mathf.Lerp(1f, k * k * (3f - 2f * k), much); to[i] = p; }
    }

    // How much of the smoke at p an explosion's cloud has taken into itself, 0..1: there it is not drawn a second time. mid, wide, high: the box of the cloud, m, on the ground or lower; age in the blast's own time; stands: 1 thick .. 0 gone.
    public static float Taken(Vector3 p, Vector3 mid, float wide, float high, float age, float stands)
    {
        float inner = Mathf.Lerp(0.40f, 0.62f, age / 6f), side = new Vector2(p.x - mid.x, p.z - mid.z).magnitude * 2f / wide, up = (p.y - mid.y) * 2f / high;      // no lower end: smoke at its foot is in it as well
        return stands * (1f - Mathf.SmoothStep(0f, 1f, (side - inner) / 0.3f)) * (1f - Mathf.SmoothStep(0f, 1f, (up - inner) / 0.3f));
    }
}

// Smooth noise, -1..1, for smoke, sparks and gusts on the CPU.
public static class FireNoise
{
    static float Hash(int x, int y, int z) { uint h = (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)z * 0xCB1AB31Fu; h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15; return (h >> 8) * (2f / 16777216f) - 1f; }
    public static float At(float x, float y, float z)
    {
        int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(y), k = Mathf.FloorToInt(z); float u = x - i, v = y - j, w = z - k; u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v); w = w * w * (3f - 2f * w);
        float L(float a, float b, float t) => a + (b - a) * t;
        return L(L(L(Hash(i, j, k), Hash(i + 1, j, k), u), L(Hash(i, j + 1, k), Hash(i + 1, j + 1, k), u), v), L(L(Hash(i, j, k + 1), Hash(i + 1, j, k + 1), u), L(Hash(i, j + 1, k + 1), Hash(i + 1, j + 1, k + 1), u), v), w);
    }
}

