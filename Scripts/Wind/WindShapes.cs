using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

// 32 bytes; mirrors WindShape in WindFluid.compute. A circle in the air near the ground: a rough stand-in for whatever is there.
[StructLayout(LayoutKind.Sequential)]
public struct WindShape
{
    public Vector2 at;         // world x / z
    public float radius;       // m
    public float solid;        // 1: air goes round it, 0: air passes, slowed by drag
    public Vector2 velocity;   // m/s
    public float drag;         // 1/m
    public float pad;

    public static WindShape Solid(Vector2 at, float radius) => new WindShape { at = at, radius = radius, solid = 1f };
    public static WindShape Soft(Vector2 at, float radius, float drag, Vector2 velocity = default) => new WindShape { at = at, radius = radius, drag = drag, velocity = velocity };
}

// Whoever has things standing in the wind (trees, rocks, buildings). Asked before each step of the fluid.
public interface IWindShapes
{
    // Adds what lies within 'half' metres of 'centre' (a square).
    void AddWindShapes(List<WindShape> to, Vector2 centre, float half, WindFluidSettings s);
}

public static class WindShapes
{
    public const int Max = 512;
    static readonly List<IWindShapes> s_from = new List<IWindShapes>();
    public static void Add(IWindShapes s) { if (!s_from.Contains(s)) s_from.Add(s); }
    public static void Remove(IWindShapes s) => s_from.Remove(s);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Prune() => s_from.RemoveAll(s => s == null || s is Object o && o == null);

    // Movers first: when there are more than Max, still things far out are what is left away.
    public static void Gather(List<WindShape> to, Vector2 centre, float half, float dt, WindFluidSettings s, WindField field)
    {
        to.Clear();
        Benders(to, centre, half, s.bodyDrag);
        Creatures(to, centre, half, dt, s, field);
        int movers = to.Count;
        for (int i = 0; i < s_from.Count; i++) s_from[i].AddWindShapes(to, centre, half, s);
        if (to.Count <= Max) return;
        to.Sort(movers, to.Count - movers, Comparer<WindShape>.Create((a, b) => (a.at - centre).sqrMagnitude.CompareTo((b.at - centre).sqrMagnitude)));
        to.RemoveRange(Max, to.Count - Max);
    }

    static void Benders(List<WindShape> to, Vector2 centre, float half, float drag)
    {
        foreach (var b in GrassBender.Active)
        {
            if (b == null || !b.isActiveAndEnabled || !(b.radius > 0f)) continue;
            Vector3 f = b.Foot;
            if (!Near(f, centre, half) || !(b.GroundWeight() > 0f)) continue;
            // the bender's radius is the reach of its trampling; the body is about half that
            to.Add(WindShape.Soft(new Vector2(f.x, f.z), 0.55f * b.radius, drag, new Vector2(b.Velocity.x, b.Velocity.z)));
        }
    }

    // Bodies near 'centre' that go faster than minSpeed (m/s). Cheap mode knows the grass benders only.
    public static void Movers(List<WindShape> to, WindField field, Vector2 centre, float half, float minSpeed)
    {
        to.Clear();
        if (field.Fluid == null) Benders(to, centre, half, 1f);
        else foreach (var s in field.Fluid.InTheAir) if (Near(new Vector3(s.at.x, 0f, s.at.y), centre, half)) to.Add(s);
        for (int i = to.Count - 1; i >= 0; i--) if (!(to[i].velocity.sqrMagnitude > minSpeed * minSpeed)) to.RemoveAt(i);
    }

    static bool Near(Vector3 p, Vector2 c, float half) => Mathf.Abs(p.x - c.x) < half && Mathf.Abs(p.z - c.y) < half;

    // ---- creatures: three circles along the spine; a downstroke near the ground pushes air outward -------------------------

    sealed class Seen { public readonly Vector3[] at = new Vector3[3]; public readonly Vector2[] v = new Vector2[3]; public int beats, frame; }
    static readonly Dictionary<CreatureSim, Seen> s_seen = new Dictionary<CreatureSim, Seen>();
    static readonly List<CreatureSim> s_gone = new List<CreatureSim>();
    static int s_frame;
    const float kSlice = 4f;   // m above the ground: higher up a body no longer stirs the air down here

    static void Creatures(List<WindShape> to, Vector2 centre, float half, float dt, WindFluidSettings s, WindField field)
    {
        s_frame++;
        var world = CreatureWorld.Instance;
        if (world != null)
            foreach (var sim in world.Sims)
            {
                var j = sim.Joints;
                if (j == null || j.Length < 2 || !Near(j[0], centre, half)) continue;
                bool fresh = !s_seen.TryGetValue(sim, out var seen);
                if (fresh) s_seen[sim] = seen = new Seen();
                fresh |= seen.frame != s_frame - 1; seen.frame = s_frame;
                float length = 0f;
                for (int k = 1; k < j.Length; k++) length += (j[k] - j[k - 1]).magnitude;
                float radius = Mathf.Clamp(length * 0.12f, 0.1f, 4f);
                for (int k = 0; k < 3; k++)
                {
                    Vector3 p = j[Mathf.Clamp(Mathf.RoundToInt((0.12f + 0.33f * k) * (j.Length - 1)), 0, j.Length - 1)];
                    Vector3 step = p - seen.at[k]; seen.at[k] = p;
                    if (fresh || dt <= 0f) { seen.v[k] = Vector2.zero; continue; }
                    Vector2 v = Vector2.ClampMagnitude(new Vector2(step.x, step.z) / dt, 30f);
                    seen.v[k] = Vector2.Lerp(seen.v[k], v, 1f - Mathf.Exp(-dt / 0.1f));
                    float low = 1f - Mathf.Clamp01((Above(world, p) - radius) / kSlice);
                    if (low > 0f) to.Add(WindShape.Soft(new Vector2(p.x, p.z), radius * (k == 1 ? 1f : 0.75f), s.bodyDrag * low, seen.v[k]));
                }
                Wingbeat(world, sim, seen, fresh, s, field);
            }
        s_gone.Clear();
        foreach (var kv in s_seen) if (kv.Value.frame != s_frame) s_gone.Add(kv.Key);
        foreach (var g in s_gone) s_seen.Remove(g);
    }

    static float Above(CreatureWorld world, Vector3 p)
    {
        var g = world.Ground;
        return g != null && g.Probe(p, Vector3.up, 30f, out var at, out _) ? Mathf.Max(0f, p.y - at.y) : p.y > 0f ? kSlice * 2f : 0f;
    }

    static void Wingbeat(CreatureWorld world, CreatureSim sim, Seen seen, bool fresh, WindFluidSettings s, WindField field)
    {
        var wings = sim.Flight?.Wings;
        if (wings == null || wings.Count == 0 || field == null) return;
        int beats = wings.State[0].beats;   // counts upstrokes: a downstroke has just ended
        bool beat = !fresh && beats > seen.beats; seen.beats = beats;
        if (!beat || sim.Mode == FlightMode.Ground || !(s.wingbeat > 0f)) return;
        Vector3 p = wings.State[0].shoulder;
        float reach = wings.Reach(0), near = 1f - Above(world, p) / (3f * reach);
        if (near <= 0f) return;
        field.AddVorticle(new WindField.Vorticle { pos = p, radius = 2.2f * reach, strength = s.wingbeat * near, life = 0.9f, kind = WindField.KindBlast });
    }
}
