using System;
using UnityEngine;

// One break: a bundle of 32 fibres across the wood, torn one by one, and the shape they leave. Pooled by WoodWorld.
// The torn zone runs from cut - half to cut + half along the branch; the joint is moved into it, to the squeezed side, where the last fibres bend.
public sealed class WoodBreak
{
    public const int Fibres = 32;
    // Cells of the cut face, exact tiles of the round: 4 in the middle, 10 round them, 18 at the bark.
    static readonly int[] kSectors = { 4, 10, 18 };
    static readonly float[] kRings = { 0f, 0.34f, 0.68f, 1f };
    public struct Cell { public float a0, a1, r0, r1, area; public Vector2 mid; public int ring; }
    public static readonly Cell[] Cells = MakeCells();

    public WoodTree tree; public int rod, stub;     // the rod above the break; the one below it (-1: the ground)
    public int serial;
    public float cut, half, radius, along0;         // m along the branch from the rod's old pivot; the zone's half length
    public Vector3 axis, e1, e2, centre;            // object axes; the middle of the cut, object space of the tree (scaled)
    public uint alive; public int left;
    public readonly float[] torn = new float[Fibres];    // where along the zone fibre k tore, -1 .. 1 of half
    public readonly float[] bent = new float[Fibres];    // how far its end stands out, rad
    public readonly float[] tough = new float[Fibres];
    float sawn; public bool stubGone, overGone;   // the wood on that side was carried away
    public bool flat, blown;                        // sawn, not torn; torn by a blast
    public bool peels;                              // the foot of the half that comes off a split trunk: tears on from the split face until it falls
    float loosens;                                  // the share it still holds: it lets go within a tenth of a second as far as it takes to move, then slowly, and holds again when it stops: it creaks open
    public bool wound; internal float hurt;         // a blast tore only the near side open: it stands on the rest. hurt: how much of what fells it
    public Vector3 squeezed;                        // unit, towards the squeezed side (object axes)
    public float strength, stretch, brittle, length, stiffness, full, levers, budget, since, energy;
    public bool parted;                             // its two sides are drawn by two instances (WoodParts): the wood below it is not ours to draw
    public float Below => Mathf.Max(0f, cut - half);   // m: where the torn zone begins
    public bool Hole => wound && !done && !parted && !stubGone && !overGone && left > 0 && side == Vector2.zero;     // a hole in a trunk that is whole round the back (WoodMeshes.Wound)
    public float[] rim;                             // the trunk's outline there, for one that is no circle (WoodMeshes.Rim); null: a circle of 'radius'
    public bool pending;                            // its torn ends are not made yet; whoever draws them clears this
    public bool flowing, done; public int version;  // version grows whenever the shape changes
    public uint seed;
    // The half of a trunk split lengthwise: only fibres with dot(place, side) > 0 are its own. Zero: a whole branch.
    public Vector2 side;

    static Cell[] MakeCells()
    {
        var c = new Cell[Fibres]; int n = 0;
        for (int k = 0; k < 3; k++)
            for (int j = 0; j < kSectors[k]; j++)
            {
                float w = 2f * Mathf.PI / kSectors[k], a0 = (j + 0.37f * k) * w, r0 = kRings[k], r1 = kRings[k + 1], m = (r0 + r1) * 0.5f, am = a0 + 0.5f * w;
                c[n++] = new Cell { a0 = a0, a1 = a0 + w, r0 = r0, r1 = r1, ring = k, area = (r1 * r1 - r0 * r0) / kSectors[k], mid = new Vector2(Mathf.Cos(am) * m, Mathf.Sin(am) * m) };
            }
        return c;
    }

    static readonly float[] Outer = Outers(); static float[] Outers() { var o = new float[Fibres]; for (int k = 0; k < Fibres; k++) o[k] = Cells[k].mid.magnitude; return o; }
    readonly float[] _far = new float[Fibres];
    public Vector3 Place(int k) => (e1 * Cells[k].mid.x + e2 * Cells[k].mid.y) * radius;

    // How long, how ragged: by the seed, in clusters of neighbours; long where the wood was stretched, short where it was crushed.
    internal void Shape(Vector3 stretched, float splinter)
    {
        float turn = WoodMath.Hash01(seed, 1u) * 6.28f, wave = WoodMath.Hash01(seed, 2u) * 6.28f; int longest = (int)(WoodMath.Hash01(seed, 3u) * 18f), second = (longest + 5 + (int)(WoodMath.Hash01(seed, 4u) * 7f)) % 18;
        for (int k = 0; k < Fibres; k++)
        {
            Cell c = Cells[k]; float a = Mathf.Atan2(c.mid.y, c.mid.x), n = 0.45f * Mathf.Sin(2f * a + turn) + 0.35f * Mathf.Sin(5f * a + wave), h = WoodMath.Hash01(seed, 16u + (uint)k) * 2f - 1f;
            float pull = Vector3.Dot(e1 * c.mid.x + e2 * c.mid.y, stretched);   // -1 .. 1
            float z = (0.40f * n + 0.45f * h + 0.35f * Mathf.Cos(a - wave)) * Mathf.Lerp(0.30f, 0.85f, 0.5f + 0.5f * pull);   // ragged, and slanting as a whole
            if (c.ring == 2) { int j = k - 14; if (j == longest) z = 0.98f; else if (j == second) z = -0.92f; else if (j == (longest + 1) % 18) z = 0.72f; else if (j == (second + 1) % 18) z = -0.6f; } else if (c.ring == 1 && (k - 4) * 18 / 10 == longest) z = 0.8f;
            torn[k] = Mathf.Clamp(z, -0.98f, 0.98f);
            bent[k] = (0.05f + 0.22f * WoodMath.Hash01(seed, 64u + (uint)k)) * (c.ring == 2 ? 1f : 0.35f) * Mathf.Clamp01(splinter);
            tough[k] = Mathf.Lerp(0.65f, 1.45f, WoodMath.Hash01(seed, 128u + (uint)(k >> 1))) * (c.ring == 2 ? 1.15f : 1f);   // the bark side is stringy
        }
    }

    // Bending stiffness and what the fibres left can carry, from where they sit.
    void Section(Vector3 towards, out float area, out float inertia, out float lever, out float edge)
    {
        float tx = Vector3.Dot(e1, towards) * radius, ty = Vector3.Dot(e2, towards) * radius; Cell[] cells = Cells; float[] far = _far; for (int k = 0; k < Fibres; k++) far[k] = cells[k].mid.x * tx + cells[k].mid.y * ty;   // how far each sits towards that side
        area = 0f; float mid = 0f, lo = 1e9f;
        for (int k = 0; k < Fibres; k++) if ((alive >> k & 1u) != 0u) { float a = cells[k].area, d = far[k]; area += a; mid += a * d; if (d < lo) lo = d; }
        if (area <= 0f) { inertia = lever = edge = 0f; return; }
        mid /= area; edge = Mathf.Lerp(mid, lo, 0.7f); inertia = 0f; lever = 0f; float own = radius * 0.3f;
        for (int k = 0; k < Fibres; k++) if ((alive >> k & 1u) != 0u) { float a = cells[k].area, d = far[k]; inertia += a * ((d - mid) * (d - mid) + 0.08f * own * own); lever += a * (d > edge ? d - edge : edge - d); }
        float whole = Mathf.PI * radius * radius; area *= whole; inertia *= whole; lever *= whole;
    }

    // The first tear. The rod's joint is then ours: it holds what the fibres left hold.
    internal void Begin(ref WoodRod r, Vector3 stretched)
    {
        uint now = alive; alive = 0xFFFFFFFFu; Section(stretched, out _, out _, out float lever, out _); levers = Mathf.Max(lever, 1e-9f); alive = now; Section(stretched, out _, out float i, out _, out _); full = 0.25f * Mathf.PI * radius * radius * radius * strength;
        r.bend = stiffness * i / length; r.twist = 0.2f * r.bend; r.damping = 0.02f; flowing = false; since = sawn = 0f; budget = 0.5f; loosens = 1f;
    }

    // A blast takes the fibres nearest to it until this many are left.
    internal void Take(int keep)
    {
        while (left > keep) { int near = -1; float most = -1e9f; for (int k = 0; k < Fibres; k++) if ((alive >> k & 1u) != 0u) { float d = Vector3.Dot(Place(k), e1); if (d > most) { most = d; near = k; } } alive &= ~(1u << near); left--; } version++;
    }
    // Fibres that are left in a wound this deep.
    internal static int Keeps(float hurt) => Fibres - Mathf.RoundToInt(Mathf.Lerp(4f, 19f, hurt));

    // Under a load that lasts the fibres left hold this share of what they held.
    internal void Give(float share) { share = Mathf.Clamp(share, 0.25f, 0.8f); full *= share; strength *= share; since = 0f; flowing = false; }

    // One step of the fibres, after the rods have moved. hold = the joint's torque and pull on the rod now. Returns the number torn.
    internal int Step(ref WoodRod r, ref WoodState s, Quaternion parent, Vector3 parentSpin, float dt)
    {
        since += dt; Quaternion inv = WoodMath.Conj(s.turn); Vector3 T = inv * s.torque, F = inv * s.force;
        Vector3 open = WoodMath.RotVec(WoodMath.Conj(parent) * s.turn); float twist = Vector3.Dot(open, axis); Vector3 bend = open - axis * twist; float angle = bend.magnitude;
        Vector3 Tb = T - axis * Vector3.Dot(T, axis); float Tm = Tb.magnitude;
        Vector3 way = angle > 0.02f ? Vector3.Cross(axis, bend) / angle : Tm > 1e-3f ? Vector3.Cross(Tb, axis) / Tm : -squeezed;   // the side that opens
        Section(way, out float area, out float inertia, out float lever, out float edge); int before = left;
        if (flat && angle < 0.05f && left > 2 && since > sawn + 0.25f)
        {   // the saw goes on, from the back, until the tree moves
            sawn = since; int back = -1; float most = -1e9f; for (int k = 0; k < Fibres; k++) if ((alive >> k & 1u) != 0u) { float d = Vector3.Dot(Place(k), e1); if (d > most) { most = d; back = k; } }
            alive &= ~(1u << back); left--; torn[back] = 0f; version++; Section(way, out area, out inertia, out lever, out edge);
            r.bend = stiffness * inertia / length;
        }
        if (flat && angle > 0.7f && left > 0) { alive = 0u; left = 0; version++; return before; }   // the notch has closed: the holding wood tears off
        if (flat && since > 5f && angle > 0.08f && left > 0 && since > sawn + 0.2f) { sawn = since; int last = -1; for (int k = 0; k < Fibres; k++) if ((alive >> k & 1u) != 0u) last = k; alive &= ~(1u << last); left--; version++; if (left == 0) return before; Section(way, out area, out inertia, out lever, out edge); }   // it leans on something: the last fibres tear one after the other
        if ((blown && !wound || peels) && left > (angle > 0.12f || peels && since > 3f ? 0 : 2) && since > sawn + (peels ? 0.2f : 0.12f)) { sawn = since; int last = -1; float most = -1e9f; for (int k = 0; k < Fibres; k++) if ((alive >> k & 1u) != 0u) { float d = Vector3.Dot(Place(k), e1); if (d > most) { most = d; last = k; } } alive &= ~(1u << last); left--; version++; if (left == 0) return before; Section(way, out area, out inertia, out lever, out edge); }   // the strip a blast left cannot carry a tree
        if (left > 0)
        {
            if (peels) loosens *= Mathf.Exp(-dt * (flowing ? 0.25f : 25f)); float cap = full * loosens * lever / levers, pull = Mathf.Max(0f, -Vector3.Dot(F, axis)) / Mathf.Max(area, 1e-9f) / strength, over = brittle * Tm / Mathf.Max(cap, 1e-6f);
            budget = Mathf.Min(budget + dt * Mathf.Lerp(75f, 700f, brittle), 6f);
            float tear = 1f / (length * stretch), turned = 0.3f * Mathf.Abs(twist) * radius;
            while (budget >= 1f && left > 0)
            {
                int worst = -1; float most = 1f;
                for (int k = 0; k < Fibres; k++)
                {
                    if ((alive >> k & 1u) == 0u) continue;
                    float d = _far[k] - edge, strain = (((d > 0f ? d : 0f) + 0.1f * radius) * angle + turned * Outer[k]) * tear, stress = pull + over * Mathf.Clamp01(0.6f + 0.4f * d / radius);
                    float e = Mathf.Max(strain, stress) / tough[k]; if (e > most) { most = e; worst = k; }
                }
                if (worst < 0) break;
                alive &= ~(1u << worst); left--; budget -= 1f; energy += 0.5f * strength * strength / stiffness * Cells[worst].area * Mathf.PI * radius * radius * length * 40f;
            }
            if (left == 0) { version++; return before; }
            if (left != before) { version++; Section(way, out area, out inertia, out lever, out edge); cap = full * loosens * lever / levers; }
            // elastic up to what the fibres carry, then it gives way and keeps the bend
            float K = stiffness * inertia / length; Vector3 rel = inv * (s.spin - parentSpin); rel -= axis * Vector3.Dot(rel, axis);
            if (!flowing && Tm > cap) flowing = true;
            else if (flowing && Vector3.Dot(rel, Tb) > 0f) { flowing = false; Rest(ref r, s.turn, parent, Tb, K); }
            if (flowing)
            {
                Vector3 back = rel.sqrMagnitude > 1e-4f ? -rel.normalized : Tm > 0f ? Tb / Tm : Vector3.zero;
                r.bend = cap * 2f; r.twist = 0.3f * K; r.damping = 0.12f; r.rest = Untwisted(s.turn, parent, twist); r.restTorque = back * cap;
            }
            else { if (left != before) Rest(ref r, s.turn, parent, Tm > cap ? Tb * (cap / Tm) : Tb, K); r.bend = K; r.twist = 0.3f * K; r.damping = 0.02f; r.restTorque = Vector3.zero; }
        }
        return before - left;
    }

    // The rest turn at which a joint of stiffness K carries torque T (rod's axes) as it stands.
    static void Rest(ref WoodRod r, Quaternion turn, Quaternion parent, Vector3 T, float K) => r.rest = WoodMath.Unit(WoodMath.Conj(parent) * (turn * WoodMath.FromRotVec(T / Mathf.Max(K, 1e-3f))));
    Quaternion Untwisted(Quaternion turn, Quaternion parent, float twist) => WoodMath.Unit(WoodMath.Conj(parent) * (turn * WoodMath.FromRotVec(axis * -twist)));
}
