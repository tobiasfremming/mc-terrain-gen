using System;
using UnityEngine;

// What lies round the place, as capsules in the world. Filled anew by whoever asks; keeps its room.
public sealed class Things
{
    public ItemCapsule[] caps = new ItemCapsule[64]; public int[] id = new int[64]; public ItemKind[] kind = new ItemKind[64];
    public bool[] leans = new bool[64]; public Vector3[] top = new Vector3[64];     // a stick that stands in the ground: where the next one may lean
    public int count;
    public void Clear() => count = 0;
    public void Add(in ItemCapsule c, int ofItem, ItemKind k, bool lean = false, Vector3 apex = default)
    {
        if (count == caps.Length) { int n = 2 * count; Array.Resize(ref caps, n); Array.Resize(ref id, n); Array.Resize(ref kind, n); Array.Resize(ref leans, n); Array.Resize(ref top, n); }
        caps[count] = c; id[count] = ofItem; kind[count] = k; leans[count] = lean; top[count++] = apex;
    }
    public void Add(Item it, Vector3 p, Quaternion q, bool lean = false, Vector3 apex = default) { for (int i = 0; i < it.chain.Length; i++) Add(it.Part(i, p, q), it.id, it.kind, lean && i == 0, apex); }
    public bool SoftAt(int i) => kind[i] == ItemKind.Tinder || kind[i] == ItemKind.Twigs;
}

public struct Placed
{
    public bool ok; public string why;          // why not
    public Vector3 at; public Quaternion turn;
    public bool stands;                         // its foot is pushed into the ground: it stays by itself
    public bool leans; public Vector3 apex;     // where the sticks of the tepee meet
}

// Finds how a thing comes to rest where the player looks: it is laid ON what is there, never dropped, so physics has nothing left to do but hold it.
// Lying wood: the line that rests on the two highest points on either side of its middle, so it does not tip over.
public sealed class Placing
{
    public const float Air = 0.003f;            // m left between surfaces
    const float kInto = 0.008f;                 // deeper than this is inside another thing
    public const float StandsUpTo = 0.055f;     // m: thicker wood does not stand by itself
    const float kSink = 0.05f;                  // m a standing stick goes into the ground
    const float kUnder = 0.35f;                 // m over the point looked at: what is higher is a roof, not a support
    const int kN = 33;

    readonly float[] _s = new float[kN], _h = new float[kN];
    public Func<float, float, float> ground = (x, z) => 0f;

    // at: the point looked at. yaw: way it points, tilt: deg the far end is raised (0 lies).
    public Placed Find(Item it, Vector3 at, float yaw, float tilt, Things near)
    {
        Placed p = it.Lies || it.kind == ItemKind.Twigs ? (tilt > 12f && it.Lies ? Lean(it, at, yaw, tilt, near) : Lay(it, at, yaw, near)) : Set(it, at, yaw, near);
        if (p.ok && Inside(it, p, near)) { p.ok = false; p.why = "something is in the way"; }
        return p;
    }

    // Would it be inside another thing?
    public static bool Inside(Item it, in Placed p, Things near)
    {
        if (it.Soft) return false;
        for (int i = 0; i < it.chain.Length; i++) { var c = it.Part(i, p.at, p.turn); for (int k = 0; k < near.count; k++) if (!near.SoftAt(k) && near.id[k] != it.id && ItemMath.Gap(c, near.caps[k]) < -kInto) return true; }
        return false;
    }

    // Height for the middle of a ball of radius r over (x, z).
    float Top(float x, float z, float r, float g, float ceiling, Things near, int self)
    {
        float y = g + r;
        for (int k = 0; k < near.count; k++)
        {
            if (near.SoftAt(k) || near.id[k] == self) continue; ref ItemCapsule c = ref near.caps[k]; if (Mathf.Min(c.a.y - c.ra, c.b.y - c.rb) > ceiling) continue;
            if (ItemMath.Over(c, x, z, r, out float h) && h > y) y = h;
        }
        return y;
    }

    // ---- lying wood ------------------------------------------------------------------------------------------------
    Placed Lay(Item it, Vector3 at, float yaw, Things near)
    {
        var res = new Placed(); if (it.Lies) yaw = Square(at, yaw, near); Vector3 d = ItemMath.Ahead(yaw); var side = Vector3.Cross(d, Vector3.up);
        float lo = it.chain[0].a.y - it.chain[0].ra, hi = it.chain[it.chain.Length - 1].b.y + it.chain[it.chain.Length - 1].rb, slope = 0f, mid = 0f; Quaternion back = ItemMath.Turn(Vector3.up, it.roll);
        for (int pass = 0; pass < 2; pass++)
        {
            float cos = 1f / Mathf.Sqrt(1f + slope * slope), l = lo * cos, u1 = hi * cos;
            float g0 = ground(at.x + d.x * l, at.z + d.z * l), g1 = ground(at.x, at.z), g2 = ground(at.x + d.x * u1, at.z + d.z * u1), q0 = ground(at.x + d.x * l * 0.5f, at.z + d.z * l * 0.5f), q2 = ground(at.x + d.x * u1 * 0.5f, at.z + d.z * u1 * 0.5f);
            for (int i = 0; i < kN; i++)
            {
                float y = Mathf.Lerp(lo, hi, i / (kN - 1f)); Shape(it, y, back, out float ox, out float oz, out float r); float s = y * cos, x = at.x + d.x * s + side.x * ox, z = at.z + d.z * s + side.z * ox;
                float u = y < 0f ? 2f * (1f - y / lo) : 2f + 2f * y / hi, g = u < 1f ? Mathf.Lerp(g0, q0, u) : u < 2f ? Mathf.Lerp(q0, g1, u - 1f) : u < 3f ? Mathf.Lerp(g1, q2, u - 2f) : Mathf.Lerp(q2, g2, u - 3f);
                _s[i] = s; _h[i] = Top(x, z, r, g, at.y + kUnder, near, it.id) - oz * cos + r * (1f / cos - 1f);
            }
            // the resting line: highest over the middle of all lines through a point on each side
            float best = float.NegativeInfinity, wide = 0f; float m = 0f;
            for (int i = 0; i < kN && _s[i] <= 0f; i++) for (int j = kN - 1; j >= 0 && _s[j] >= 0f; j--)
            {
                float w = _s[j] - _s[i]; if (w < 1e-4f) continue; float k = (_h[j] - _h[i]) / w, y = _h[i] - k * _s[i];
                if (y > best + 1e-4f || (y > best - 1e-4f && w > wide)) { best = Mathf.Max(best, y); wide = w; m = k; }
            }
            mid = best; slope = m;
        }
        res.at = new Vector3(at.x, mid + Air, at.z); res.turn = ItemMath.Along(new Vector3(d.x, slope, d.z), it.roll, yaw); res.ok = Mathf.Abs(slope) < 0.85f; if (!res.ok) res.why = "too steep"; return res;
    }
    // Middle line and radius of the wood at y, turned so that it bends to the side. ox: to the side, oz: up.
    static void Shape(Item it, float y, Quaternion back, out float ox, out float oz, out float r)
    {
        int i = 0; while (i < it.chain.Length - 1 && y > it.chain[i].b.y) i++; ref ItemCapsule c = ref it.chain[i]; float t = Mathf.Clamp01((y - c.a.y) / Mathf.Max(c.b.y - c.a.y, 1e-4f)), f = it.Thin;
        Vector3 p = ItemMath.Unit(new Quaternion(-back.x, -back.y, -back.z, back.w)) * Vector3.LerpUnclamped(c.a, c.b, t); ox = p.x * f; oz = p.z * f; r = Mathf.LerpUnclamped(c.ra, c.rb, t) * f;
        float end = y < c.a.y ? c.a.y - y : y > c.b.y ? y - c.b.y : 0f; if (end > 0f) r = Mathf.Sqrt(Mathf.Max(r * r - end * end, 0f));     // the round end
    }
    // Within 9 degrees of lying along or square across the wood under it: exactly so.
    static float Square(Vector3 at, float yaw, Things near)
    {
        float best = 0.25f, turn = yaw;
        for (int k = 0; k < near.count; k++)
        {
            if (near.kind[k] != ItemKind.Log && near.kind[k] != ItemKind.Stick || near.leans[k]) continue; var c = near.caps[k]; float gap = ItemMath.Gap(new ItemCapsule(at, at, 0f, 0f), c); if (gap > best) continue;
            Vector3 v = c.b - c.a; if (v.x * v.x + v.z * v.z < 0.01f) continue; float y = Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg, off = Mathf.Repeat(yaw - y + 45f, 90f) - 45f; best = gap; turn = Mathf.Abs(off) < 9f ? yaw - off : yaw;
        }
        return turn;
    }

    // ---- standing and leaning wood -----------------------------------------------------------------------------------
    Placed Lean(Item it, Vector3 at, float yaw, float tilt, Things near)
    {
        var res = new Placed(); ref ItemCapsule low = ref it.chain[0]; float r = low.ra * it.Thin; bool thin = it.radius * it.Thin <= StandsUpTo;
        float g = ground(at.x, at.z); Vector3 foot = new Vector3(at.x, g + r - (thin ? kSink : -Air), at.z);
        // the tepee: the nearest top within reach
        int apex = -1; float near2 = 1e9f; for (int k = 0; k < near.count; k++) { if (!near.leans[k] || near.id[k] == it.id) continue; Vector3 v = near.top[k] - foot; float far = v.magnitude, flat = Mathf.Sqrt(v.x * v.x + v.z * v.z); if (v.y > 0.15f && flat > 0.08f && v.y > 0.45f * flat && far < it.length + 0.02f && far < near2) { near2 = far; apex = k; } }
        if (apex >= 0)
        {
            Vector3 goal = near.top[apex], v = goal - foot, side = Vector3.Cross(Vector3.up, v).normalized;
            for (int k = 0; k <= 80; k++) for (int sign = 1; sign >= -1; sign -= 2)      // past the others, as close as it goes
            {
                Pose(it, foot, v + side * (sign * 0.005f * k), yaw, ref res); if (Inside(it, res, near, 0f)) continue;
                res.ok = res.leans = true; res.stands = thin; res.apex = goal; return res;
            }
            res.why = "no room at the top"; return res;
        }
        tilt = Mathf.Min(tilt, 85f); Vector3 ahead = ItemMath.Ahead(yaw);
        if (thin) { Pose(it, foot, Up(ahead, tilt), yaw, ref res); res.ok = res.stands = res.leans = true; Vector3 way = Up(ahead, tilt); res.apex = foot + way * Mathf.Max(it.length - 0.12f, 0.6f * it.length); return res; }
        // heavy wood needs something under its upper part: lowered until it touches
        bool was = false; for (float a = tilt; a > 10f; a -= 1f)
        {
            Pose(it, foot, Up(ahead, a), yaw, ref res); if (Inside(it, res, near, 0f)) { if (!was) { res.why = "something is in the way"; return res; } Pose(it, foot, Up(ahead, a + 1f), yaw, ref res); res.ok = true; return res; }
            was = true;
        }
        Pose(it, foot, Up(ahead, tilt), yaw, ref res); res.why = "too heavy to stand alone: lean it on something"; return res;
    }
    static Vector3 Up(Vector3 ahead, float tilt) { float t = tilt * Mathf.Deg2Rad; return ahead * Mathf.Cos(t) + Vector3.up * Mathf.Sin(t); }
    // Puts the middle of the lowest round end at `foot`, the wood along `way`.
    static void Pose(Item it, Vector3 foot, Vector3 way, float yaw, ref Placed p) { p.turn = ItemMath.Along(way, it.roll, yaw); p.at = foot - p.turn * it.chain[0].a; }
    static bool Inside(Item it, in Placed p, Things near, float into) { for (int i = 0; i < it.chain.Length; i++) { var c = it.Part(i, p.at, p.turn); for (int k = 0; k < near.count; k++) if (!near.SoftAt(k) && near.id[k] != it.id && ItemMath.Gap(c, near.caps[k]) < into) return true; } return false; }

    // ---- stones, grass ---------------------------------------------------------------------------------------------
    Placed Set(Item it, Vector3 at, float yaw, Things near)
    {
        Vector3 h = it.half; var res = new Placed { ok = true }; float me = 0.5f * (h.x + h.z);
        if (it.kind != ItemKind.Tinder) for (int pass = 0; pass < 4; pass++)       // beside the stone looked at, not in it
            for (int k = 0; k < near.count; k++)
            {
                if (near.kind[k] != ItemKind.Stone || near.id[k] == it.id) continue; ref ItemCapsule c = ref near.caps[k]; Vector3 m = 0.5f * (c.a + c.b); if (at.y > m.y + 0.5f * c.ra) continue;     // looked at from above: on top of it
                float gap = ItemMath.Gap(new ItemCapsule(new Vector3(at.x, m.y, at.z), new Vector3(at.x, m.y, at.z), me, me), c); if (gap >= 0.0095f) continue;
                Vector3 off = new Vector3(at.x - m.x, 0f, at.z - m.z); off = off.sqrMagnitude > 1e-6f ? off.normalized : ItemMath.Ahead(yaw + 90f); at += off * (0.01f - gap);
            }
        Vector3 f = ItemMath.Ahead(yaw), s = new Vector3(f.z, 0f, -f.x); float y = float.NegativeInfinity, gc = ground(at.x, at.z); float r = Mathf.Min(h.y, Mathf.Min(h.x, h.z));
        for (int i = 0; i < 7; i++)
        {
            float a = i * Mathf.PI / 3f, wide = i == 6 ? 0f : 1f; Vector3 q = at + s * (Mathf.Cos(a) * wide * Mathf.Max(0.95f * h.x - 0.8f * r, 0f)) + f * (Mathf.Sin(a) * wide * Mathf.Max(0.95f * h.z - 0.8f * r, 0f)); float ball = i == 6 ? r : 0.8f * r;
            y = Mathf.Max(y, Top(q.x, q.z, ball, i == 6 ? gc : Mathf.Min(ground(q.x, q.z), gc + 0.5f * r), at.y + kUnder, near, it.id) - ball + h.y);
        }
        res.at = new Vector3(at.x, y + Air, at.z); res.turn = ItemMath.Turn(Vector3.up, yaw); return res;
    }
}
