using System.Collections.Generic;
using UnityEngine;

// What lies there from earlier blasts when the ground changes under it. Stones and clods whose ground is gone fall, tumble and slide until they lie again; near a new blast they are thrown, those in the
// middle of the new hole leave with its dirt; what new dirt lies on is under it. The painted dirt and soot of an old hole go where they have been dug away or covered. Plain maths, all on a worker.
public sealed class GroundStir
{
    // asked for
    public Bounds where; public DensityField field; public float cell = 0.5f, gravity = 9.81f; public Vector3 up = Vector3.up; public int seed = 1; public GroundCrater hole;       // hole: the new one; null: somebody dug or filled
    public struct Moved { public int i; public GroundClod c; public bool flies; }       // flies: its times count from the moment it is taken over

    public const float Reach = 5f;      // radii: how far a blast throws what lies there
    const float kLies = 0.03f;          // m it may be off and still lies

    // Where the middle of a lump is above the ground
    public static float Off(in GroundClod c, bool slab) => (slab ? 0.04f : 0.22f) * c.size;
    // m/s that a lump gets from the hole's blast at this place
    public static float Push(GroundCrater hole, Vector3 p, float size, float dense)
    {
        float d = (p - hole.at).magnitude, reach = Reach * hole.radius; if (hole.dent || d > reach) return 0f; return Mathf.Min(0.5f * Explosion.Push(hole.energy, d) / (Mathf.Max(size, 0.02f) * dense) * (1f - d / reach), Mathf.Min(9f, Mathf.Sqrt(5f * gravityOf(hole) * hole.radius)));
    }
    static float gravityOf(GroundCrater h) => Mathf.Max(h.gravity, 0.1f);

    bool In(Vector3 p) { p -= where.center; Vector3 e = where.extents; return Mathf.Abs(p.x) <= e.x && Mathf.Abs(p.y) <= e.y && Mathf.Abs(p.z) <= e.z; }

    // clods: of one hole, first `staying` that stay, last `slabs` plates; age: s since its blast; bodies: so many of the first are bodies still, if held says so
    public List<Moved> Of(GroundClod[] clods, int staying, int slabs, float age, GroundStuff stuff, bool[] held)
    {
        var to = new List<Moved>(); var way = new GroundCrater { at = where.center, up = up, field = field, cell = cell, gravity = gravity, radius = 0.4f }; way.Chance(seed); float slip = Mathf.Cos(stuff.rest * Mathf.Deg2Rad), dense = stuff.kind == GroundKind.Rock ? 2600f : 1700f, roll = stuff.kind == GroundKind.Rock ? 0.35f : stuff.kind == GroundKind.Sand ? 0.1f : 0.22f;
        for (int i = 0; i < clods.Length; i++)
        {
            if (i == staying) i = Mathf.Max(clods.Length - slabs, staying); if (i >= clods.Length) break; if (held != null && i < held.Length && held[i]) continue;
            var c = clods[i]; bool slab = i >= clods.Length - slabs; if (((int)(c.stay + 0.5f) & 1) == 0 || !In(c.rest)) continue; Vector3 q = c.rest; bool ground = way.Down(ref q); float d = ground ? Vector3.Dot(c.rest - q, up) - Off(c, slab) : 1e3f, lies = held != null && i < held.Length ? kLies + 0.1f * c.size : kLies;
            if (c.land >= 0f && age < c.land) { if (Mathf.Abs(d) > lies) { way.Fly(ref c, false, slip, roll); to.Add(new Moved { i = i, c = c }); } continue; }      // still in the air: it only lands elsewhere
            bool under = d < -0.3f * c.size; if (hole != null && !hole.dent && !under)
            {
                Vector3 o = c.rest - hole.foot; o -= hole.n * Vector3.Dot(o, hole.n); float r = o.magnitude / hole.radius, a = 6.2831853f * way.Rnd(); Vector3 out_ = (o.sqrMagnitude > 1e-6f ? o.normalized : hole.u) + 0.5f * (hole.u * Mathf.Cos(a) + hole.v * Mathf.Sin(a)); out_ = out_.normalized; float v = Push(hole, c.rest, c.size, dense);
                if (r < 0.8f) { if (c.size < 0.05f * hole.radius && way.Rnd() < 0.5f) { c.stay = 0f; c.start = c.land = 0f; to.Add(new Moved { i = i, c = c }); continue; } v = Mathf.Max(v, Mathf.Sqrt(gravity * hole.radius * Mathf.Lerp(1.1f, 2.6f, way.Rnd()))); }     // out with the dirt, or lost in it
                if (v > 0.8f) { float rise = Mathf.Lerp(40f, 68f, way.Rnd()) * Mathf.Deg2Rad; v *= Mathf.Lerp(0.6f, 1f, way.Rnd()); c.rest += up * (0.05f * c.size); Go(ref c, i, slab, way, (out_ * Mathf.Cos(rise) + hole.n * Mathf.Sin(rise)) * v, slip, roll, to); continue; }
            }
            if (d > lies) { Go(ref c, i, slab, way, Vector3.zero, slip, roll, to); continue; }
            if (under) { if (d + Off(c, slab) > -0.55f * c.size) { c.rest = q - up * (0.55f * c.size + 0.02f); c.land = -1f; to.Add(new Moved { i = i, c = c }); } continue; }      // so much lies on it that it is gone from sight, all of it
            if (d < -lies) { c.rest = q + up * Off(c, slab); c.land = -1f; to.Add(new Moved { i = i, c = c }); continue; }        // a little more ground: it lies on that
            if (!slab && Vector3.Dot(way.Out(q, 0.5f * cell), up) < slip - 0.06f) Go(ref c, i, slab, way, Vector3.zero, slip, roll, to);        // its ground is there but has become too steep
        }
        return to;
    }

    void Go(ref GroundClod c, int i, bool slab, GroundCrater way, Vector3 speed, float slip, float roll, List<Moved> to)
    {
        var was = c.turn; c.from = c.rest; c.speed = speed; c.start = 0f; if (!way.Fly(ref c, false, slip, roll)) { c.land = Mathf.Max(c.land, 0.1f); to.Add(new Moved { i = i, c = c, flies = true }); return; }
        if (slab) { Vector3 p = c.rest - up * (0.22f * c.size), n = way.Out(p, cell), x = Vector3.Cross(n, Mathf.Abs(n.x) < 0.8f ? Vector3.right : Vector3.forward).normalized; c.turn = GroundCrater.Turn(x, n, Vector3.Cross(x, n)); c.rest = p + up * Off(c, true); }
        else { var s = Spin(c, i); c.turn = Times(new Quaternion(-s.x, -s.y, -s.z, s.w), was); }        // the shader turns it on the way; it must begin as it lay
        to.Add(new Moved { i = i, c = c, flies = true });
    }

    // How GroundClods.shader has turned lump i when it leaves
    Quaternion Spin(in GroundClod c, int i)
    {
        float t = c.land - c.start, x = Hash(i, 1), y = Hash(i, 2), z = Hash(i, 3), h = Hash(i, 4); Vector3 hit = c.from + c.speed * t - up * (0.5f * gravity * t * t), axis = new Vector3(x - 0.499f, y - 0.499f, z - 0.499f).normalized; float roll = Mathf.Max(0.3f, 0.35f * (hit - c.rest).magnitude) * (0.7f + 0.6f * h), w = 0.5f * (t + 0.5f * roll) * Mathf.Lerp(4f, 14f, h), s = Mathf.Sin(w); return new Quaternion(axis.x * s, axis.y * s, axis.z * s, Mathf.Cos(w));
    }
    static float Hash(int x, int y) { unchecked { uint h = (uint)x * 374761393u + (uint)y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u; return ((h ^ (h >> 16)) & 0xFFFFFFu) / 16777216f; } }
    static Quaternion Times(Quaternion a, Quaternion b) => new Quaternion(a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z, a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

    // The painted dirt and soot of an old hole, where the ground is another now. True: its map has to be made anew (Pixels)
    public bool Wipe(GroundCrater old)
    {
        const int N = GroundCrater.N; if (old.height == null || !where.Intersects(new Bounds(old.foot, Vector3.one * (3.5f * old.used)))) return false; bool any = false; float off = 0.12f + 0.25f * cell;
        for (int j = 0; j < N; j++) for (int i = 0; i < N; i++)
        {
            int k = j * N + i; if (old.dirt[k] < 0.0008f && old.scorch[k] < 0.01f) continue; float a = ((i + 0.5f) / N * 2f - 1f) * old.half, b = ((j + 0.5f) / N * 2f - 1f) * old.half, h, on = 0f; Vector3 p = old.World(a, b, old.height[k]); if (!In(p)) continue;
            if (hole != null) { Vector3 e = p - hole.foot; float x = Vector3.Dot(e, hole.u), y = Vector3.Dot(e, hole.v); if (Mathf.Abs(x) > 0.98f * hole.half || Mathf.Abs(y) > 0.98f * hole.half) continue; float g = hole.On(hole.old, x, y); if (Mathf.Abs(Vector3.Dot(e, hole.n) - g) > off + 0.2f * hole.radius) continue; h = hole.On(hole.height, x, y) - g; on = hole.On(hole.dirt, x, y); if (h > -0.02f && on < 0.01f) continue; }
            else { if (!old.Surface(a, b, old.height[k], out float s, out _)) s = old.height[k] - 1f; h = s - old.height[k]; if (Mathf.Abs(h) < off) continue; on = Mathf.Max(h, 0f); }
            float left = Mathf.Clamp01(1f + h / 0.05f) * Mathf.Clamp01(1f - on / 0.04f); old.dirt[k] = h < 0f ? Mathf.Max(old.dirt[k] + h, 0f) * left : old.dirt[k] * left; old.scorch[k] *= left; old.height[k] += h; any = true;
        }
        return any;
    }
}
