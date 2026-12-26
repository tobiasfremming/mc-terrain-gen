using System;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

// The loops of Scripts/Wood: trees as branched chains of stiff rods. WOOD.md says how it works.
// A rod hangs on its parent by one joint at its pivot. Rest vectors are in the tree's own axes (metres), everything in WoodState in the world's, seen from the tree's foot.

public struct WoodRod
{
    public int parent;              // the rod it hangs on, -1: the ground (anchored) or nothing (free)
    public int free;                // 1: a loose piece's lowest rod
    public Vector3 offset;          // the parent's pivot -> this pivot
    public Vector3 end;             // pivot -> tip
    public Vector3 axis;            // unit, the way the rod leaves its joint
    public float radius, tipRadius; // m, as thick as it is now (burnt wood is thinner)
    public float mass;              // kg, with the twigs and leaves it carries
    public Vector3 com;             // pivot -> centre of mass
    public Vector3 inertia, inertiaOff;   // about the centre of mass: (xx, yy, zz), (xy, xz, yz)
    public float drag;              // half x air density x drag area, N per (m/s)^2
    public Vector3 dragAt;          // pivot -> where the wind takes hold
    public float pad;               // m, how far leaves and twigs stick out round dragAt (0: none)
    public float bend, twist;       // N m per radian
    public float damping;           // s: this x stiffness = the joint's damping
    public Quaternion rest;         // the joint's rest turn, identity until the wood gives
    public Vector3 restTorque;      // N m, what the joint carries at rest (the tree grew under its own weight)
}

// A clump of flames for WoodFast.Warm; Of works out once what every piece near it needs. cell: whose it is, so that no piece heats itself.
public struct WoodFlame
{
    public Vector3 at; public float kw, column, third, tongue; public long cell;
    public static WoodFlame Of(Vector3 at, float kw, float column, long cell) => new WoodFlame { at = at, kw = kw, column = column, third = Mathf.Pow(0.67f * Mathf.Max(kw, column), 1f / 3f), tongue = 0.3f + 0.1f * Mathf.Pow(kw, 0.4f), cell = cell };
}
public struct WoodHeap { public Vector3 at; public float kw; public int from, count; }      // clumps that lie together: from .. from + count

public struct WoodState
{
    public Quaternion turn;         // rest -> now
    public Vector3 at;              // the pivot
    public Vector3 spin, speed;     // rad/s; m/s of the centre of mass
    public Vector3 push, pushTurn;  // N s and N m s (about the pivot) for the next step only
    public Vector3 torque, force;   // N m, N: what the joint gave the rod in the last step
    public Vector4 ground;          // the ground below the tip: normal, height along it
    public float struck;            // N, the hardest contact of the last step
    public int group;               // rods joined by sound wood
}

// The solver's own notes per rod.
struct WoodWork { public float3x3 aw, b, av, g, d, bs, avs; public float3 bw, bv, t0, bvs, off, com, w, v; }

// A round-ended log that does not move: a stone, a trunk, a tree at rest.
public struct WoodCapsule { public Vector3 a, b; public float ra, rb; public int tree, rod; }

public struct WoodStep
{
    public float dt;
    public Vector3 gravity;
    public Quaternion root;                // how the tree stands: the parent's turn of the rod in the ground
    public float folds;                    // PlantWind.folds
    public float groundPush, groundGrip;   // N/m under a thick rod; friction
}

// The solver's scratch memory, one per tree. (WoodWork is made of Unity.Mathematics types, which other assemblies do not see.)
public sealed class WoodRoom { internal WoodWork[] all = Array.Empty<WoodWork>(); public void Need(int n) { if (all.Length < n) all = new WoodWork[n]; } }

[BurstCompile]
public static unsafe class WoodFast
{
    // ---- load check: weight, wind and blows summed from the twigs to the root in the pose they stand in. share[i] = stress / strength at the joint of rod i; returns the largest.
    public static float Check(WoodRod[] rods, WoodState[] state, int[] order, int count, float[] strength, Vector3[] wind, Vector3 gravity, float gust, float[] share, Vector3[] moment, Vector3[] force, float folds = 0.55f)
    {
        int n = rods.Length; Need(state.Length >= n && order.Length >= count && strength.Length >= n && wind.Length >= n && share.Length >= n && moment.Length >= n && force.Length >= n);
        fixed (WoodRod* r = rods) fixed (WoodState* s = state) fixed (int* o = order) fixed (float* k = strength, h = share) fixed (Vector3* w = wind, m = moment, f = force) return CheckAll(r, s, o, count, k, w, ref gravity, gust, h, m, f, folds);
    }
    [BurstCompile] static float CheckAll([NoAlias] WoodRod* rods, [NoAlias] WoodState* state, [NoAlias] int* order, int count, [NoAlias] float* strength, [NoAlias] Vector3* wind, ref Vector3 gravity, float gust, [NoAlias] float* share, [NoAlias] Vector3* moment, [NoAlias] Vector3* force, float folds)
    {
        float worst = 0f; float3 g = gravity;
        for (int k = 0; k < count; k++) { int i = order[k]; moment[i] = default; force[i] = default; }
        for (int k = count - 1; k >= 0; k--)
        {
            int i = order[k]; ref WoodRod r = ref rods[i]; quaternion q = state[i].turn; float3 u = wind[i];
            float3 blow = Drag(r.drag, math.length(u), folds) * gust * u, w = r.mass * g;
            float3 f = (float3)force[i] + w + blow, m = (float3)moment[i] + math.cross(math.rotate(q, r.com), w) + math.cross(math.rotate(q, r.dragAt), blow);
            force[i] = f; moment[i] = m;
            float s = Stress(m, f, math.rotate(q, r.axis), r.radius) / math.max(strength[i], 1f);
            share[i] = s; worst = math.max(worst, s);
            if (r.parent >= 0) { float3 off = math.rotate(state[r.parent].turn, r.offset); force[r.parent] = (float3)force[r.parent] + f; moment[r.parent] = (float3)moment[r.parent] + m + math.cross(off, f); }
        }
        return worst;
    }

    // Leaves fold and crowns stream out in a storm: above 9 m/s the drag grows slower than the square of the wind.
    static float Drag(float drag, float speed, float folds) => drag * speed * (speed > 9f ? math.pow(speed / 9f, -folds) : 1f);

    // Stress at the rim of a round beam: 4 M / (pi r^3) from bending, F / (pi r^2) along it, twist at a third (wood splits before it shears off).
    static float Stress(float3 m, float3 f, float3 axis, float radius)
    {
        float tw = math.dot(m, axis), r2 = radius * radius, bend = math.length(m - axis * tw);
        return (4f * bend + 1.3f * math.abs(tw)) / (math.PI * r2 * radius) + math.abs(math.dot(f, axis)) / (math.PI * r2);
    }

    // ---- one step of the rods in order[0 .. count), parents first. The whole tree is solved exactly in two sweeps, so real stiffness costs nothing extra. Returns the largest stress / strength.
    public static float Step(WoodRod[] rods, WoodState[] state, WoodRoom room, int[] order, int count, float[] strength, Vector3[] wind, float[] share, WoodCapsule[] still, int stills, WoodStep step)
    {
        WoodWork[] work = room.all;
        int n = rods.Length; Need(state.Length >= n && work.Length >= n && order.Length >= count && strength.Length >= n && wind.Length >= n && share.Length >= n && still.Length >= stills && step.dt > 0f);
        if (count == 0) return 0f;
        fixed (WoodRod* r = rods) fixed (WoodState* s = state) fixed (WoodWork* w = work) fixed (int* o = order) fixed (float* k = strength, h = share) fixed (Vector3* u = wind) fixed (WoodCapsule* c = still)
            return StepAll(r, s, w, o, count, k, u, h, c, stills, ref step);
    }
    [BurstCompile] static float StepAll([NoAlias] WoodRod* rods, [NoAlias] WoodState* state, [NoAlias] WoodWork* work, [NoAlias] int* order, int count, [NoAlias] float* strength, [NoAlias] Vector3* wind, [NoAlias] float* share, [NoAlias] WoodCapsule* still, int stills, ref WoodStep step)
    {
        float h = step.dt; float3 g = step.gravity;
        // each rod alone: its mass, the wind, what it touches
        for (int k = 0; k < count; k++)
        {
            int i = order[k]; ref WoodRod r = ref rods[i]; ref WoodState s = ref state[i]; ref WoodWork a = ref work[i];
            quaternion q = s.turn; float3x3 R = new float3x3(q); float3 com = math.mul(R, (float3)r.com), w0 = s.spin, vc = s.speed;
            float3x3 I0 = new float3x3(r.inertia.x, r.inertiaOff.x, r.inertiaOff.y, r.inertiaOff.x, r.inertia.y, r.inertiaOff.z, r.inertiaOff.y, r.inertiaOff.z, r.inertia.z);
            float3x3 I = math.mul(math.mul(R, I0), math.transpose(R));
            a.com = com; a.aw = I; a.b = float3x3.zero; a.av = float3x3.zero; a.bw = math.mul(I, w0) + (float3)s.pushTurn; a.bv = s.push;
            Hold(ref a, com, float3x3.identity * r.mass, r.mass * (vc + h * g));
            float3 v0 = vc - math.cross(w0, com);   // the pivot's speed
            // air: pulls the rod towards the wind's own speed, so it damps a swing or a fall as well
            float3 at = math.mul(R, (float3)r.dragAt), un = (float3)wind[i] - (v0 + math.cross(w0, at)); float c = h * Drag(r.drag, math.length(un), step.folds);
            Hold(ref a, at, float3x3.identity * c, c * (float3)wind[i]);
            // ground and still things
            float hit = 0f; float3 tip = math.mul(R, (float3)r.end), p = s.at; float4 gr = s.ground; float thick = math.saturate(r.radius * 14f), push = step.groundPush * (0.15f + 0.85f * thick);
            Touch(ref a, tip, gr.xyz, gr.w - math.dot(gr.xyz, p + tip) + r.tipRadius, push, 0.012f, step.groundGrip, r.mass, v0, w0, h, ref hit);
            if (r.free != 0 || s.group != (r.parent >= 0 ? state[r.parent].group : s.group)) Touch(ref a, float3.zero, gr.xyz, gr.w - math.dot(gr.xyz, p) + r.radius, push, 0.012f, step.groundGrip, r.mass, v0, w0, h, ref hit);
            if (r.pad > 0f) Touch(ref a, at, gr.xyz, gr.w - math.dot(gr.xyz, p + at) + r.pad, 900f * r.pad * r.pad + 150f, 0.12f, step.groundGrip, r.mass, v0, w0, h, ref hit);
            for (int j = 0; j < stills; j++)
            {
                ref WoodCapsule o = ref still[j];
                float3 lo = math.min(p, p + tip) - r.radius, hi = math.max(p, p + tip) + r.radius, oa = o.a, ob = o.b; float or = math.max(o.ra, o.rb);
                if (math.any(lo > math.max(oa, ob) + or) || math.any(hi < math.min(oa, ob) - or)) continue;
                Closest(p, tip, oa, ob - oa, out float t, out float u); float3 gap = p + tip * t - (oa + (ob - oa) * u); float far = math.length(gap), deep = math.lerp(r.radius, r.tipRadius, t) + math.lerp(o.ra, o.rb, u) - far;
                if (deep > 0f && far > 1e-4f) Touch(ref a, tip * t, gap / far, deep, push, 0.012f, 0.4f, r.mass, v0, w0, h, ref hit);
            }
            s.struck = hit; s.push = default; s.pushTurn = default;
        }
        // twigs -> root: fold every rod into the one it hangs on
        for (int k = count - 1; k >= 0; k--)
        {
            int i = order[k]; ref WoodRod r = ref rods[i]; ref WoodState s = ref state[i]; ref WoodWork a = ref work[i];
            if (r.free != 0) continue;
            quaternion q = s.turn, qp = r.parent >= 0 ? (quaternion)state[r.parent].turn : (quaternion)step.root;
            quaternion rest = math.mul(qp, (quaternion)r.rest); float3 th = RotVec(math.mul(q, math.conjugate(rest))), ax = math.rotate(q, r.axis);
            float3x3 K = Scale(r.bend) + Outer(ax, ax * (r.twist - r.bend));
            a.t0 = h * ((float3)math.rotate(q, r.restTorque) - math.mul(K, th)); a.d = K * (h * (h + r.damping));
            a.g = math.inverse(a.aw + a.d); float3x3 dg = math.mul(a.d, a.g);
            float3x3 aw = math.mul(dg, a.aw); aw = 0.5f * (aw + math.transpose(aw)); float3x3 b = math.mul(dg, a.b), gb = math.mul(a.g, a.b);
            float3x3 av = a.av - math.mul(math.transpose(a.b), gb); av = 0.5f * (av + math.transpose(av));
            float3 gt = math.mul(a.g, a.t0), bw = math.mul(dg, a.bw) - math.mul(a.aw, gt), bv = a.bv - math.mul(math.transpose(a.b), math.mul(a.g, a.bw) + gt);
            a.bs = b; a.avs = av; a.bvs = bv;
            if (r.parent < 0) { a.off = float3.zero; continue; }
            float3 off = math.rotate(qp, r.offset); a.off = off; float3x3 X = Cross(off), Xa = math.mul(X, av); ref WoodWork c = ref work[r.parent];
            float3x3 bx = math.mul(b, X); c.aw += aw - bx - math.transpose(bx) - math.mul(Xa, X); c.b += b + Xa; c.av += av; c.bw += bw + math.cross(off, bv); c.bv += bv;
        }
        // root -> twigs: speeds, then turns and places
        float worst = 0f;
        for (int k = 0; k < count; k++)
        {
            int i = order[k]; ref WoodRod r = ref rods[i]; ref WoodState s = ref state[i]; ref WoodWork a = ref work[i]; float3 w, v;
            if (r.free != 0)
            {
                float3x3 ai = math.inverse(a.av), ba = math.mul(a.b, ai); float3x3 S = a.aw - math.mul(ba, math.transpose(a.b));
                w = math.mul(math.inverse(S), a.bw - math.mul(ba, a.bv)); v = math.mul(ai, a.bv - math.mul(math.transpose(a.b), w));
                s.torque = default; s.force = default; share[i] = 0f; s.at = (float3)s.at + h * v;
            }
            else
            {
                float3 wp = float3.zero, vp = float3.zero; if (r.parent >= 0) { wp = work[r.parent].w; vp = work[r.parent].v + math.cross(wp, a.off); }
                float3 u = math.mul(a.g, a.bw + a.t0 - math.mul(a.aw, wp) - math.mul(a.b, vp)); w = wp + u; v = vp;
                float3 T = (a.t0 - math.mul(a.d, u)) / h, F = (math.mul(math.transpose(a.bs), wp) + math.mul(a.avs, vp) - a.bvs) / h;
                s.torque = T; s.force = F; float e = Stress(T, F, math.rotate(s.turn, r.axis), r.radius) / math.max(strength[i], 1f); share[i] = e; worst = math.max(worst, e);
            }
            float sp = math.length(w); if (sp > 60f) w *= 60f / sp;
            a.w = w; a.v = v; s.spin = w; s.speed = v + math.cross(w, a.com);
            quaternion q = math.normalize(math.mul(Turn(w * h), (quaternion)s.turn)); s.turn = q;
            if (r.free == 0 && r.parent >= 0) s.at = (float3)state[r.parent].at + math.rotate(state[r.parent].turn, r.offset);
        }
        return worst;
    }

    // Something takes hold at arm: the rod's speed there is drawn into C with the push j.
    static void Hold(ref WoodWork a, float3 arm, float3x3 C, float3 j)
    {
        float3x3 X = Cross(arm), XC = math.mul(X, C); a.aw -= math.mul(XC, X); a.b += XC; a.av += C; a.bw += math.cross(arm, j); a.bv += j;
    }

    // A stiff spring along n that only pushes, and friction, both taken at the end of the step (never too strong for the step).
    static void Touch(ref WoodWork a, float3 arm, float3 n, float deep, float k, float damp, float grip, float mass, float3 v, float3 w, float h, ref float hit)
    {
        if (deep <= 0f) return;
        deep = math.min(deep, 0.4f); float3 u = v + math.cross(w, arm); float un = math.dot(u, n), f = k * (deep - (h + damp) * un); if (f <= 0f) return;
        float3 side = u - n * un; float c = math.min(grip * k * deep / math.max(math.length(side), 0.03f), 40f * mass / h);
        Hold(ref a, arm, Outer(n, n * (h * (h + damp) * k)) + (float3x3.identity - Outer(n, n)) * (h * c), n * (h * k * deep)); hit = math.max(hit, f);
    }

    // Where two sticks come nearest: p + d t and q + e u, t and u in 0 .. 1.
    static void Closest(float3 p, float3 d, float3 q, float3 e, out float t, out float u)
    {
        float3 r = p - q; float a = math.dot(d, d) + 1e-9f, c = math.dot(e, e) + 1e-9f, b = math.dot(d, e), dr = math.dot(d, r), er = math.dot(e, r), den = a * c - b * b;
        t = den > 1e-6f * a * c ? math.saturate((b * er - c * dr) / den) : 0.5f; u = math.saturate((b * t + er) / c); t = math.saturate((b * u - dr) / a);
    }

    // ---- two sets of rods that both move: equal and opposite pushes for the next step. between: B's foot seen from A's. Rods of one group never touch; nor do a rod and the stub it broke from. Returns the hardest push, N s.
    public static float Meet(WoodRod[] ra, WoodState[] sa, int[] oa, int na, int[] fromA, WoodRod[] rb, WoodState[] sb, int[] ob, int nb, Vector3 between, bool same, float dt, float thin, float[] strain)
    {
        Need(sa.Length >= ra.Length && sb.Length >= rb.Length && oa.Length >= na && ob.Length >= nb && fromA.Length >= ra.Length && strain.Length >= rb.Length);
        fixed (WoodRod* a = ra, b = rb) fixed (WoodState* s = sa, z = sb) fixed (int* o = oa, p = ob, f = fromA) fixed (float* e = strain) return MeetAll(a, s, o, na, f, b, z, p, nb, ref between, same ? 1 : 0, dt, thin, e);
    }
    [BurstCompile] static float MeetAll(WoodRod* ra, WoodState* sa, int* oa, int na, int* from, WoodRod* rb, WoodState* sb, int* ob, int nb, ref Vector3 between, int same, float dt, float thin, float* strain)
    {
        float most = 0f; float3 d = between; float3 lo = 1e9f, hi = -1e9f;
        // the boxes once: x = low corner, radius taken off; y = high corner
        float3* box = stackalloc float3[2 * nb]; int* who = stackalloc int[nb]; int count = 0;
        for (int k = 0; k < nb; k++)
        {
            int j = ob[k]; ref WoodRod o = ref rb[j]; if (o.radius < thin) continue; ref WoodState s = ref sb[j]; float3 p = (float3)s.at + d, q = p + math.rotate(s.turn, o.end);
            float3 l = math.min(p, q) - o.radius, h = math.max(p, q) + o.radius; box[2 * count] = l; box[2 * count + 1] = h; who[count++] = j; lo = math.min(lo, l); hi = math.max(hi, h);
        }
        int seen = 0;
        for (int k = 0; k < na; k++)
        {
            int i = oa[k]; ref WoodRod r = ref ra[i]; if (r.radius < thin) continue; seen++;
            ref WoodState s = ref sa[i]; float3 p = s.at, e = math.rotate(s.turn, r.end), a0 = math.min(p, p + e) - r.radius, a1 = math.max(p, p + e) + r.radius; if (math.any(a0 > hi) || math.any(a1 < lo)) continue;
            for (int m = same != 0 ? seen : 0; m < count; m++)
            {
                float3 bl = box[2 * m], bh = box[2 * m + 1]; if (a0.x > bh.x || a1.x < bl.x || a0.z > bh.z || a1.z < bl.z || a0.y > bh.y || a1.y < bl.y) continue;
                int j = who[m]; ref WoodRod o = ref rb[j];
                ref WoodState z = ref sb[j]; if (same != 0 && (z.group == s.group || from[i] == j || from[j] == i || from[i] == from[j])) continue;
                float3 q = (float3)z.at + d, f = math.rotate(z.turn, o.end);
                Closest(p, e, q, f, out float t, out float u); float3 gap = p + e * t - q - f * u; float far = math.length(gap), deep = math.lerp(r.radius, r.tipRadius, t) + math.lerp(o.radius, o.tipRadius, u) - far; if (deep <= 0f || far < 1e-4f) continue;
                float3 n = gap / far, la = e * t, lb = f * u, va = (float3)s.speed + math.cross(s.spin, la - math.rotate(s.turn, r.com)), vb = (float3)z.speed + math.cross(z.spin, lb - math.rotate(z.turn, o.com)), v = va - vb;
                float mass = r.mass * o.mass / (r.mass + o.mass), vn = math.dot(v, n), jn = mass * (0.25f * math.min(deep, 0.1f) / dt * math.saturate(1f - vn / 0.3f) /* what already comes apart is not thrown up */ - 0.6f * vn); if (jn <= 0f) continue;
                float3 side = v - n * vn; float sl = math.length(side); float3 push = n * jn - (sl > 1e-3f ? side / sl * math.min(0.35f * jn, 0.4f * mass * sl) : float3.zero);
                s.push = (float3)s.push + push; s.pushTurn = (float3)s.pushTurn + math.cross(la, push); z.push = (float3)z.push - push; z.pushTurn = (float3)z.pushTurn - math.cross(lb, push);
                strain[j] = math.max(strain[j], jn); most = math.max(most, jn);
            }
        }
        return most;
    }

    // ---- burning trees: W/m^2 through the air to a piece at 'at': hot air over the clumps (FireHeat.Plume), their glow (FireHeat.Glow), and for leaves the flames that reach over. mine: kW of the piece's own flame, in the clump 'cell'.
    public static float Warm(WoodHeap[] heaps, int count, WoodFlame[] flames, Vector3 at, Vector3 wind, long cell, float mine, bool tuft, float thin, float wide)
    {
        Need(heaps.Length >= count); if (count == 0) return 0f; for (int i = 0; i < count; i++) Need(heaps[i].from >= 0 && heaps[i].from + heaps[i].count <= flames.Length);
        fixed (WoodHeap* h = heaps) fixed (WoodFlame* f = flames) return WarmAll(h, count, f, ref at, ref wind, cell, mine, tuft ? 1 : 0, thin, wide);
    }
    [BurstCompile] static float WarmAll([NoAlias] WoodHeap* heaps, int count, [NoAlias] WoodFlame* flames, ref Vector3 at, ref Vector3 wind, long cell, float mine, int tuft, float thin, float wide)
    {
        const float kGlow = 300f / (4f * math.PI); float3 p = at, w = wind; float sum = 0f, speed = math.length(w.xz), opens = 0.5f + math.min(3f, speed); float2 way = speed > 0.01f ? w.xz / speed : 0f;
        for (int h = 0; h < count; h++)
        {
            WoodHeap* g = heaps + h; float3 off = p - (float3)g->at; float o2 = math.lengthsq(off); if (off.y < -6f || o2 > 200f) continue;
            // far off and not over it: one glow for the heap
            if (o2 > 9f) { float r = 2.9f + math.max(0f, off.y + 1.5f) * opens; if (off.y < -0.5f || math.lengthsq(off.xz) > r * r) { if (o2 < 160f && off.y > -4f) sum += kGlow * g->kw / o2; continue; } }
            for (WoodFlame* c = flames + g->from, end = c + g->count; c < end; c++)
            {
                float3 to = p - (float3)c->at; float d2 = math.lengthsq(to); if (to.y < -4f || d2 > 160f) continue; bool own = c->cell == cell; float kw = own ? c->kw - mine : c->kw; if (kw < 1f) continue;
                if (tuft != 0) { float d = math.sqrt(d2), s = d > 1e-4f ? math.max(0.2f, 1f - wide / d) : 1f; to *= s; d2 *= s * s; if (d * s < 2f * c->tongue) sum += 22e3f * math.saturate(kw / 40f) * math.saturate(2f - 2f * d * s / c->tongue); }     // a tuft lights at its edge
                sum += kGlow * kw / math.max(d2, 0.7f); if (d2 < 1f) to.y = math.max(to.y, 0.35f);     // among the flames
                float open = 0.7f + (to.y + 0.25f) * opens; if (to.y <= -0.05f || math.lengthsq(to.xz) >= open * open) continue;
                float third = own ? math.pow(0.67f * math.max(kw, c->column - mine), 1f / 3f) : c->third, z = to.y + 0.25f, cube = math.pow(z, -1f / 3f), rises = 1.03f * third * cube, lean = speed > 0.01f ? math.min(3f, 0.55f * speed / math.max(0.2f, rises)) : 0f, l2 = 1f + lean * lean, path = z * math.sqrt(l2), across = 0.13f * path + 0.12f;
                float away = math.lengthsq(to.xz - way * (lean * z)) / (across * across * (1f + lean * lean * 0.5f)); if (away > 9f || z > 25f) continue;
                sum += thin * 22f * math.min(850f, 25f * third * third * math.pow(path, -5f / 3f)) * math.exp(-away);
            }
        }
        return sum;
    }

    static float3x3 Scale(float s) => new float3x3(s, 0f, 0f, 0f, s, 0f, 0f, 0f, s);
    static float3x3 Outer(float3 a, float3 b) => new float3x3(a * b.x, a * b.y, a * b.z);
    static float3x3 Cross(float3 v) => new float3x3(0f, -v.z, v.y, v.z, 0f, -v.x, -v.y, v.x, 0f);
    static quaternion Turn(float3 r) { float a = math.length(r); return a < 1e-6f ? math.normalize(new quaternion(new float4(0.5f * r, 1f))) : new quaternion(new float4(r * (math.sin(0.5f * a) / a), math.cos(0.5f * a))); }
    static float3 RotVec(quaternion q) { float4 v = q.value; if (v.w < 0f) v = -v; float s = math.length(v.xyz); return s < 1e-6f ? 2f * v.xyz : v.xyz * (2f * math.atan2(s, v.w) / s); }
    static void Need(bool ok) { if (!ok) throw new IndexOutOfRangeException("WoodFast: an array is too short."); }
}
