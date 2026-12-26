using System.Collections.Generic;
using UnityEngine;

public enum FireState { Cold, Smoking, Flaming, Embers, Ash }

// One piece of wood as it lies, world space, SI. A bent log is several parts with one id.
[System.Serializable]
public struct FireLog
{
    public int id, part;            // id > 0, stable
    public Vector3 a, b; public float ra, rb;
    [Tooltip("kg dry wood left.")] public float wood;
    [Tooltip("kg water per kg dry wood: 0.12 seasoned .. 0.8 green.")] public float water;
    [Tooltip("deg C at the surface.")] public float heat;
    [Range(0f, 1f)] public float charred;
    [Tooltip("Surface per kg against a solid log: 1 log, about 8 twigs, about 20 tinder. 0 counts as 1.")] public float fineness;
    public FireState state;         // out only
    // Out only, but hand them back when you Put the piece again (all zero: even, from the single values above). At 1/8, 3/8, 5/8, 7/8 of the way from a to b:
    public Vector4 heats, chars, lefts;     // deg C at the surface; charred 0..1; share of the wood left there. Means of chars and lefts: charred and what is left of the whole; heat is that of the hot places
    [Tooltip("Out only: from this piece towards where its heat comes from, world space, over the last seconds; length 0..1 (1: all from one side).")] public Vector3 hotSide;

    public float Radius => 0.5f * (ra + rb);
    // A dry log of its own size and weight.
    public static FireLog Of(int id, Vector3 a, Vector3 b, float radius, float water = 0.14f, float fineness = 1f) => new FireLog
    {
        id = id, a = a, b = b, ra = radius, rb = radius, water = water, fineness = fineness, heat = 15f, wood = Mathf.PI * radius * radius * Vector3.Distance(a, b) * 520f / Mathf.Sqrt(Mathf.Max(1f, fineness)),
    };
}

public struct FireStone { public int id; public Vector3 centre, half; public Quaternion turn; }     // an ellipsoid
public struct FireAir { public Vector3 wind; public float rain, wet; }

// How the wood of one heap heats, dries, catches, burns, glows and goes out. Plain sums on the CPU, ten times a second; a much simplified form of the
// heat and char of Pirk et al. 2017, "Interactive Wood Combustion for Botanical Tree Models": one surface value a piece, not one a triangle.
public sealed class FireWood
{
    public sealed class Part
    {
        public FireLog log; public float flame, wood0, area, wind, heated;       // flame 0..1; wind: what reaches it, m/s; heated: W/m^2 from a fire that is not in this heap (FireSite.HeatAt), set by the caller
        public Vector3 heatedFrom;      // the way from here to that fire, if known
        public Vector4 gas; public Vector3 gasFrom; public bool gasKnown;       // what the fluid finds round it: heat of the gas at the four places, and the side it is hottest
        public Vector4 share = Vector4.one;     // of the heat that reaches it, at the four places; mean 1
        public float fumes;             // 1 while it burns, falling after its flame died: what it still gives off
        public int emitter = -1;
        public void Size()
        {
            float r = Mathf.Max(0.005f, log.Radius); area = Mathf.Max(1e-3f, 2f * Mathf.PI * r * (Vector3.Distance(log.a, log.b) + r)); if (wood0 <= 0f) wood0 = Mathf.Max(1e-4f, log.wood);
            if (log.fineness < 1f) log.fineness = 1f;
        }
    }
    public readonly List<Part> parts = new List<Part>();
    public const float Air = 15f, Catches = 300f;      // deg C
    // W/m^2: what a flame gives the wood it stands on, and the wood beside or above it
    public const float kOwn = 17e3f, kNext = 55e3f, kGlow = 6e3f;

    public Part Find(int id, int part) { for (int i = 0; i < parts.Count; i++) if (parts[i].log.id == id && parts[i].log.part == part) return parts[i]; return null; }
    public bool endless;            // for looking at flames: what burns stays as it is, only wind and rain put it out
    public bool Burning { get { for (int i = 0; i < parts.Count; i++) if (parts[i].flame > 0.01f) return true; return false; } }
    // How large the fire is, 0..1 (1: a good campfire).
    public float Strength { get { float s = 0f; for (int i = 0; i < parts.Count; i++) s += parts[i].flame * parts[i].area; return Mathf.Clamp01(s / 0.7f); } }
    // m/s a flame of this strength stands: a lit twig goes out in a breeze, a campfire needs a storm.
    public static float Holds(float strength) => 2.2f + 9.8f * Mathf.Sqrt(Mathf.Clamp01(strength));

    float _held;
    public float Holding => Holds(Mathf.Max(_held, Strength));         // m/s this fire stands now
    // The smoke of a piece that is hot but has no flame, as a share of its surface: from fresh wood as long as it is hot, from charred wood only for a while after its flame died.
    public static float Fumes(Part p)
    {
        ref var l = ref p.log; return Mathf.Clamp01((l.heat - 180f) / 140f) * (1f - Mathf.Clamp01(2f * p.flame)) * Mathf.Clamp01(6f * l.wood / Mathf.Max(1e-4f, p.wood0)) * Mathf.Max(0.6f * Mathf.Clamp01(1f - l.charred), 0.45f * p.fumes);
    }

    static float SkinCapacity(Part p) => p.area * 1300f / p.log.fineness;      // J/K of the thin outside that heats first

    // Sparks, a match, a burning brand held to it. Returns the share taken up.
    public float Ignite(Vector3 point, float joules, float radius)
    {
        Part best = null; float most = 0f;
        for (int i = 0; i < parts.Count; i++) { var p = parts[i]; if (p.log.wood <= 0f) continue; float d = Distance(point, p.log.a, p.log.b) - p.log.Radius; if (d > radius) continue; float gain = (1.2f - Mathf.Clamp01(d / Mathf.Max(0.01f, radius))) / SkinCapacity(p); if (gain > most) { most = gain; best = p; } }
        if (best == null || joules <= 0f) return 0f;
        // it goes where it warms most: into the finest stuff within reach
        float dry = Mathf.Clamp01(1f - best.log.water / 0.6f), took = joules * Mathf.Lerp(0.15f, 1f, dry);
        best.log.heat = Mathf.Min(850f, best.log.heat + took / Mathf.Max(4f, SkinCapacity(best)));
        if (best.log.heat > Catches && dry > 0.3f) best.flame = Mathf.Max(best.flame, 0.15f);
        return took / joules;
    }

    public void Blow(Vector3 mouth, Vector3 dir, float strength, float dt)
    {
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i]; Vector3 to = 0.5f * (p.log.a + p.log.b) - mouth; float d = to.magnitude;
            if (d > 1.6f || Vector3.Dot(to, dir) < 0.75f * d) continue;
            if (p.log.heat > 260f && p.log.charred > 0.02f) p.log.heat = Mathf.Min(900f, p.log.heat + 90f * strength * dt * (1f - 0.4f * d));
        }
    }

    public void Tick(float dt, float rain)
    {
        // a gust does not make a big fire a small one at once
        float strength = Strength; _held = Mathf.Max(strength, _held - dt / 25f); float holds = Holds(_held);
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i]; ref var l = ref p.log;
            float gain = kOwn * p.flame * (1f + 0.04f * (l.fineness - 1f)) + p.heated, pilot = Mathf.Max(p.flame, p.heated / kNext), sides = p.heated; Vector3 mid = 0.5f * (l.a + l.b), side = p.heated * p.heatedFrom.normalized; Vector4 near = 0.3f * p.flame * Vector4.one;
            for (int j = 0; j < parts.Count; j++)
            {
                var o = parts[j]; if (j == i || o.flame <= 0.01f && o.log.heat < 450f) continue;
                float gap = Mathf.Max(0f, Gap(l.a, l.b, o.log.a, o.log.b) - l.Radius - o.log.Radius), up = 0.5f * (l.a.y + l.b.y - o.log.a.y - o.log.b.y);
                float close = Mathf.Exp(-gap / 0.07f) * Mathf.Clamp(0.55f + 3f * up, 0.3f, 1.3f);
                float gives = kNext * o.flame + 0.25f * kGlow * Mathf.Clamp01((o.log.heat - 400f) / 300f); gain += close * gives; pilot = Mathf.Max(pilot, close * o.flame);
                if (p.gasKnown || close < 0.02f) continue;
                sides += close * gives; side += close * gives * (0.5f * (o.log.a + o.log.b) - mid).normalized;
                for (int k = 0; k < 4; k++) near[k] += o.flame * Mathf.Exp(-Mathf.Max(0f, Distance(Vector3.Lerp(l.a, l.b, 0.125f + 0.25f * k), o.log.a, o.log.b) - l.Radius - o.log.Radius) / 0.10f);
            }
            // where along the piece, and on which side, the heat comes in: from the gas round it, or without a fluid from the neighbours
            if (p.gasKnown) { near = p.gas; side = p.gasFrom; } else side /= Mathf.Max(5000f, sides);
            float all = 0.25f * (near.x + near.y + near.z + near.w) + 0.02f, ease = 1f - Mathf.Exp(-dt / 3f); p.share = Vector4.Lerp(p.share, (near + 0.02f * Vector4.one) / all, ease); l.hotSide = Vector3.Lerp(l.hotSide, side, ease);
            One(p, gain, pilot, strength, holds, rain, dt, endless);
        }
    }

    // One piece for dt. gain: W/m^2 it gets from its own flame, its neighbours and other fires; pilot: how much of a flame touches it, 0..1. strength and holds: of the whole fire.
    // For whoever finds the neighbours in another way (the branches of a tree).
    public static void One(Part p, float gain, float pilot, float strength, float holds, float rain, float dt, bool endless = false)
    {
            ref var l = ref p.log; float left = Mathf.Clamp01(l.wood / p.wood0), burnable = left > 0.03f ? Mathf.Clamp01(left * 6f) : 0f, wood = l.wood, coal = l.charred;
            // embers: more air, more heat
            float glow = Mathf.Clamp01((l.heat - 300f) / 250f) * Mathf.Clamp01(l.charred * 3f) * burnable;
            gain += kGlow * glow * (1f + 0.35f * Mathf.Min(p.wind, 6f));
            float K = l.heat + 273f, lost = (10f + 1.5f * p.wind) * (l.heat - Air) + 0.85f * 5.67e-8f * (K * K * K * K - 6.9e9f) + 26e3f * rain * Mathf.Clamp01((l.heat - 60f) / 100f);
            // water must boil off first
            float net = gain - lost, boil = l.heat > 95f && net > 0f ? Mathf.Clamp01(l.water / 0.35f) * 0.85f : 0f;
            l.water = Mathf.Clamp(l.water - boil * net * p.area * dt / (2.5e6f * Mathf.Max(0.02f, 0.25f * l.wood)) + (l.heat < 100f ? 0.001f * rain * dt : 0f), 0f, 1.2f);
            l.heat = Mathf.Clamp(l.heat + (1f - boil) * net * p.area * dt / SkinCapacity(p) * 0.6f, Air, 950f);

            bool catches = l.heat > Catches && (pilot > 0.05f || l.heat > 520f);
            float want = catches ? Mathf.Clamp01((l.heat - 370f + 90f * Mathf.Clamp01(pilot - p.flame)) / 150f) * Mathf.Clamp01(1.5f - 2.5f * l.water) * burnable : 0f;
            p.fumes = p.flame > 0.1f ? 1f : p.fumes * Mathf.Exp(-dt / 14f);
            // a twig is blown out at once, a big fire gutters first
            if (p.wind > holds) p.flame = Mathf.Max(0f, p.flame - dt * (p.wind / holds) * Mathf.Lerp(1.6f, 0.12f + 1.6f * Mathf.Clamp01(p.wind / holds - 1f), Mathf.Clamp01(2f * (holds - 5f) / 7f))); else p.flame = Mathf.MoveTowards(p.flame, want, (want > p.flame ? 0.45f * (1f - 0.8f * rain) : 0.7f) * dt);
            if (endless && p.flame > 0.2f && p.wind <= holds && rain <= 0f) { l.heat = Mathf.Max(l.heat, 620f); Along(p, wood, coal, dt); return; }
            // blown out, not put out: its embers last too
            if (endless && rain <= 0f && l.heat > 330f && l.charred > 0.2f) l.heat = Mathf.Max(l.heat, 560f);
            if (rain > 0f) p.flame = Mathf.Max(0f, p.flame - 0.25f * rain * dt * (1f - 0.6f * strength));

            float eaten = p.area * dt * (0.012f * p.flame + 0.0012f * glow * (1f + 0.3f * Mathf.Min(p.wind, 6f))) * Mathf.Sqrt(l.fineness);
            l.wood = Mathf.Max(0f, l.wood - eaten); l.charred = Mathf.Clamp01(l.charred + dt * (p.flame * 0.03f + 0.004f * glow) * Mathf.Sqrt(l.fineness));
            if (l.wood <= 0.03f * p.wood0) l.wood = Mathf.Max(0f, l.wood - 0.002f * dt);
            l.state = p.flame > 0.02f ? FireState.Flaming : l.wood <= 0.03f * p.wood0 ? FireState.Ash : l.heat > 300f && l.charred > 0.05f ? FireState.Embers : l.heat > 160f ? FireState.Smoking : FireState.Cold;
            Along(p, wood, coal, dt);
    }

    // Shares heat, char and loss out along the piece: hottest where the flames are, so that it glows and burns through there. The means of char and loss stay those of the whole; its heat is that of the hot places.
    static void Along(Part p, float woodBefore, float charBefore, float dt)
    {
        ref var l = ref p.log; float left = Mathf.Clamp01(l.wood / p.wood0); Even(ref l, left); Vector4 e = p.share == Vector4.zero ? Vector4.one : p.share;
        float lost = Mathf.Max(0f, woodBefore - l.wood) / p.wood0, more = Mathf.Max(0f, l.charred - charBefore), ease = 1f - Mathf.Exp(-dt / 2f);
        for (int k = 0; k < 4; k++)
        {
            // a fifth of the heat runs along the wood
            float s = 0.2f + 0.8f * Mathf.Clamp(e[k], 0f, 2.5f); l.heats[k] = Mathf.Lerp(l.heats[k], Air + (l.heat - Air) * Mathf.Min(s, 1.1f), ease); l.chars[k] += more * s; l.lefts[k] -= lost * s;
        }
        Mean(ref l.chars, l.charred, 1f); Mean(ref l.lefts, left, 1f);
    }
    // Never been told: the same all along.
    internal static void Even(ref FireLog l, float left) { if (l.heats == Vector4.zero) { l.heats = l.heat * Vector4.one; l.chars = l.charred * Vector4.one; l.lefts = left * Vector4.one; } }
    // Brings the mean of four to m, each within 0..most.
    static void Mean(ref Vector4 v, float m, float most)
    {
        for (int k = 0; k < 4; k++) v[k] = Mathf.Clamp(v[k], 0f, most);
        for (int n = 0; n < 4; n++) { float off = m - 0.25f * (v.x + v.y + v.z + v.w); if (Mathf.Abs(off) < 1e-5f * most) break; for (int k = 0; k < 4; k++) v[k] = Mathf.Clamp(v[k] + off, 0f, most); }
    }

    // W/m^2 that a small thing at this point gets from the flames and embers of the heap; from a full flame right under it about 55000.
    public float HeatAt(Vector3 point)
    {
        float sum = 0f;
        for (int i = 0; i < parts.Count; i++)
        {
            var o = parts[i]; if (o.flame <= 0.01f && o.log.heat < 450f) continue;
            sum += Near(point, o.log.a, o.log.b, o.log.Radius) * (kNext * o.flame + 0.25f * kGlow * Mathf.Clamp01((o.log.heat - 400f) / 300f));
        }
        return Mathf.Min(sum, kNext);
    }
    public static float HeatOf(Vector3 point, Vector3 a, Vector3 b, float radius, float flame) => kNext * flame * Near(point, a, b, radius);
    // flames reach further up than sideways
    static float Near(Vector3 point, Vector3 a, Vector3 b, float radius)
    {
        float gap = Mathf.Max(0f, Distance(point, a, b) - radius), up = point.y - 0.5f * (a.y + b.y); return Mathf.Exp(-gap / (up > 0f && up > 0.7f * gap ? 0.16f : 0.07f)) * Mathf.Clamp(0.55f + 3f * up, 0.3f, 1f);
    }

    // m: a point from a piece, and two pieces from each other (their closest points)
    public static float Distance(Vector3 p, Vector3 a, Vector3 b) { Vector3 ab = b - a; return (p - a - ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-8f, ab.sqrMagnitude))).magnitude; }
    public static float Gap(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Vector3 u = b - a, v = d - c, w = a - c; float uu = Mathf.Max(1e-8f, u.sqrMagnitude), vv = Mathf.Max(1e-8f, v.sqrMagnitude), uv = Vector3.Dot(u, v), uw = Vector3.Dot(u, w), vw = Vector3.Dot(v, w), k = uu * vv - uv * uv;
        float s = k > 1e-7f * uu * vv ? Mathf.Clamp01((uv * vw - vv * uw) / k) : 0f, t = Mathf.Clamp01((uv * s + vw) / vv); s = Mathf.Clamp01((uv * t - uw) / uu);
        return (w + u * s - v * t).magnitude;
    }
}
