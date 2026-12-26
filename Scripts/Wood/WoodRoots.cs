using UnityEngine;

// What holds a tree in the ground. In extreme wind the roots on the windward side give and the root plate turns up about its lee edge: it rocks, keeps a little of every gust, holds less the farther it has turned, and goes over.
// Until it moves, rod 0 stands on its own joint; then the joint is under the plate's lee edge, and the plate's earth hangs on the rod.
public sealed class WoodRoots
{
    public bool moved;                    // the plate has its hinge
    public float radius, depth, mass;     // of the plate: m, m, kg
    public float hold;                    // N m at the foot of the stem that the ground stands
    public float angle, set, most;        // rad: turned now, turned for good, farthest ever
    public Vector3 way, hinge;            // unit, to the lee side; foot -> the hinge (object axes, m)
    public float load;                    // moment at the foot / hold, eased
    public float cut;                     // share of the plate whose ground is gone
    float _roots, _whole; Quaternion _was; Vector3 _pull;

    public const float Harm = 0.035f, Down = 0.7f;   // rad: it no longer straightens up; it lies

    // Trees anchor themselves for the wind they grow in, as their wood does; wet ground lets go sooner (the pulling tests behind GALES: a fifth to a third less), tall trees and shallow rooters too.
    public static float Hold(WoodShape sh, uint seed, float dead, float scale, float wet, float soil, in PlantWind plant)
    {
        float stands = plant.Goes(seed, sh.height * scale, dead) * (plant.bends ? 9f : plant.Snaps(seed, dead) ? 1.6f : 1f), leans = sh.leans * WoodTree.Light(0f, dead);   // the plant tells
        return Mathf.Max(0.95f * leans + sh.turns * WoodTree.Sail(0f, dead) * plant.Load(stands), 1.5f * leans) * scale * scale * scale * Mathf.Lerp(1.12f, 0.72f, Mathf.Clamp01(wet)) * Mathf.Max(soil, 0.05f);
    }
    public static float PlateRadius(WoodShape sh, float scale) => Mathf.Clamp(4.2f * sh.rods[0].radius * scale, 0.35f, 2.6f);

    // Rotten roots that a gust has worked loose.
    internal void Tire(float left) { hold *= left; _roots *= left; }

    internal void Set(WoodShape sh, uint seed, float dead, float scale, float wet, float soil, float before, in PlantWind plant) { moved = false; cut = 0f; _pull = Vector3.zero; hold = Hold(sh, seed, dead, scale, wet, soil, plant); _whole = hold; radius = PlateRadius(sh, scale); depth = 0.42f * radius; angle = set = load = 0f; most = before; }

    // Ground dug or blown away under a share of the plate. What is left holds less than its share, since the far roots hold the most, and the weight stands beside it: it pulls towards the hole (pull: level, m).
    // From a quarter on the cut roots tie less and less: with half of them gone the tree stands on little but its own weight, and goes. Weight: N.
    internal static float Keeps(float hold, float cut, Vector3 pull, float weight) { if (cut <= 0f) return hold; float left = hold * Mathf.Max((1f - cut) * (1f - cut), 0.02f); return Mathf.Lerp(left, Mathf.Min(left, weight * pull.magnitude / (2.4f * cut)), (cut - 0.25f) * 5f); }
    internal void Cut(float share, Vector3 pull, float weight) { if (share <= cut) return; float f = Keeps(_whole, share, pull, weight) / Mathf.Max(Keeps(_whole, cut, _pull, weight), 1f); cut = share; _pull = pull; if (f < 1f) { hold *= f; _roots *= f; } }

    static float Left(float most) => most < 0.05f ? 1f : most < 0.25f ? Mathf.Lerp(1f, 0.3f, (most - 0.05f) / 0.2f) : Mathf.Lerp(0.3f, 0f, (most - 0.25f) / 0.35f);

    // After the rods have moved. True: the tree just began to lean for good.
    internal bool Step(WoodTree t, float dt, float gravity)
    {
        ref WoodRod r = ref t.rods[0]; ref WoodState s = ref t.state[0]; if (r.free != 0 || r.mass <= 0f || t.count > t.shape.count) return false;
        if (cut > 0f) s.pushTurn += Vector3.Cross(Vector3.up, _pull) * (t.shape.mass * t.scale * t.scale * t.scale * gravity * dt);
        if (!moved)
        {
            Vector3 over = -s.torque; over.y = 0f; float m = over.magnitude; load += (m / hold - load) * (dt / (dt + 0.03f)); if (load < 0.6f * Left(most) || t.age < 0.05f) return false; foreach (var b in t.breaks) if (b.rod == 0 || b.flat) return false;
            if (t.condition.dead > 0.5f)
            {   // rotten roots let go: it falls where its lean and the steady part of the wind take it, not where one gust pulls
                Vector3 lean = Vector3.zero; for (int i = 0; i < t.count; i++) if (t.Root(i) == 0) { Vector3 c = t.state[i].at + t.state[i].turn * t.rods[i].com; lean += new Vector3(c.z, 0f, -c.x) * (t.rods[i].mass * gravity); }
                if (Vector3.Dot(lean + 0.5f * (over - lean), over) <= 0f) return false;
            }
            Begin(t, ref r, ref s, over / m, gravity); return false;
        }
        if (t.condition.dead > 0.5f && most < 0.3f)
        {   // rotten roots hold no side better than another: the plate follows the way the tree really tips
            Vector3 tips = WoodMath.RotVec(s.turn * WoodMath.Conj(_was)); tips.y = 0f; float far = tips.magnitude; if (far > 0.03f && Vector3.Dot(tips, Vector3.Cross(Vector3.up, way)) < 0.9f * far) { way = Vector3.Cross(tips / far, Vector3.up); set = 0f; }
        }
        Vector3 a = Vector3.Cross(Vector3.up, way); angle = Vector3.Dot(WoodMath.RotVec(s.turn * WoodMath.Conj(_was)), a); bool stood = most < Harm; if (angle > most) most = angle;
        float left = Left(most), cap = _roots * left, K = Stiff(left), back = 0.3f * cap + 0.02f * hold, b0 = angle + back / K;
        if (K * (angle - set) > cap) set = angle - cap / K; else if (set > b0) set = Mathf.Max(Mathf.Min(set, 0f), b0);   // it settles back, but not deeper than it grew
        r.bend = K; r.twist = 0.6f * K; r.rest = WoodMath.Unit(WoodMath.Conj(t.turn) * (WoodMath.FromRotVec(a * set) * _was)); load = K * (angle - set) / Mathf.Max(_roots, 1f);
        if (stood && set > Harm) { most = Mathf.Max(most, Harm); t.harmed = true; t.version++; return true; } if (stood) most = Mathf.Min(most, 0.99f * Harm); return false;
    }
    float Stiff(float left) => hold / 0.035f * Mathf.Max(left, 0.3f);

    internal void Begin(WoodTree t, ref WoodRod r, ref WoodState s, Vector3 axis, float gravity)
    {
        moved = true; _was = t.turn; way = Vector3.Cross(axis, Vector3.up).normalized; float edge = 0.6f * radius * Mathf.Clamp01(1f - 2f * cut * Mathf.Max(0f, Vector3.Dot(way, _pull.normalized))); /* over a hole it turns about the brink */ Vector3 d = WoodMath.Conj(t.turn) * (way * edge - Vector3.up * (0.3f * depth)); hinge = d; Vector3 T = s.torque - Vector3.Cross(t.turn * d, s.force);
        t.MoveRoot(d);
        // the plate: a flat bowl of earth and roots round the foot of the stem
        mass = 1500f * 0.55f * Mathf.PI * radius * radius * depth; Vector3 c = -d - WoodMath.Conj(t.turn) * (Vector3.up * (0.4f * depth)), old = r.com; float all = r.mass + mass; r.com = (old * r.mass + c * mass) / all; float R2 = radius * radius;
        Add(ref r, old - r.com, r.mass); Add(ref r, c - r.com, mass); r.inertia += new Vector3(0.22f * R2, 0.4f * R2, 0.22f * R2) * mass; r.mass = all; s.speed = Vector3.Cross(s.spin, s.turn * r.com);
        _roots = Mathf.Max(hold - edge * gravity * (t.shape.mass * t.scale * t.scale * t.scale + mass), 0.35f * hold);
        float K = Stiff(Left(most)); r.restTorque = Vector3.zero; r.damping = 0.06f; angle = Vector3.Dot(WoodMath.RotVec(s.turn * WoodMath.Conj(_was)), axis); T += axis * (mass * gravity * edge); set = angle + Vector3.Dot(T, axis) / K; r.bend = K; r.twist = 0.6f * K; r.rest = WoodMath.Unit(WoodMath.Conj(t.turn) * (WoodMath.FromRotVec(axis * set) * _was));
        static void Add(ref WoodRod r, Vector3 o, float m) { r.inertia += new Vector3(o.y * o.y + o.z * o.z, o.x * o.x + o.z * o.z, o.x * o.x + o.y * o.y) * m; r.inertiaOff -= new Vector3(o.x * o.y, o.x * o.z, o.y * o.z) * m; }
    }
}
