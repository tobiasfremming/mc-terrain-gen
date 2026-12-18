// Creature kit (2026-10-26, the group fix): KeepApart - a walker that keeps clear of its group mates.
//
// The brains a group walks with (WanderBrain, a ModularBrain's behaviours: Follow, Forage, ...) each pick a target
// without knowing the others, so members walked into each other (the kit's Group check, check 14). KeepApart is a
// behaviour module with no behaviour of its own: BrainFactory gives the brain it builds a GroupSpacing, which bends
// whatever target the brain chose, every tick, away from a mate that comes too close (KitGroup: same species, same
// enclosure; Separation.Weight).
//
// A body is the capsules fitted to its real mesh (BoneCapsules, the group check's own: one or more per bone, fitted
// once per group), so a leg tip, a claw or a tail counts, not only the heads. A mate's body inside the zone (twice the
// clearance, x body length, plus the way the walker covers in kLook seconds) is handled by where it is on mine:
//   at my front   slide: the wish without the part that closes on it, leaning away as hard as it is close (a glance
//                 off, not a reversal), slowing down if my travel closes on it - the one that walks into another yields
//   at my hind end (more than kRear L behind the head): walk on, turning gently away (the hind end follows the path and
//                 cuts the inside of a turn; a turn in place would step the hind legs out into the mate)
// A walker inside the clearance that is not closing on the mate still steps away (the one walked into steps aside).
// The escape is smoothed so the walker commits to a way round. A walker out of sight (KitGroup.Concealed: a burrower
// underground) does not steer, but the others steer round its real body below, so it surfaces clear of them.
// Member liveness is the steering's own clock (a sleeping posture stops the sim's clock: KitGroup.Live would drop it).
//
// Opt-in: a species without the module gets no GroupSpacing and ticks exactly as before. Allocation-free per tick
// after the first (joining the group, the capsule fit and each member's buffers allocate once). Main thread.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Module("KeepApart", CreatureModule.Behaviour, Summary = "Keeps clear of its group mates (KitGroup: same species, same enclosure): every behaviour's target is bent away from a mate whose body (capsules fitted to the real mesh: legs, claws, tail) comes near; the one walking into another slides round it and slows, one with a mate at its hind end walks on. No behaviour of its own; the brain stays the one its other behaviours give.",
            KitOnly = true)]
    public sealed class KeepApart : CreatureModule
    {
        [Param(ParamUnit.Fraction, "the gap it keeps between its body and a mate's, x its body length", Min = 0.02f, Max = 2, Default = "0.25")] public float clearance = 0.25f;

        public override string Validate(in SpeciesCtx c)
            => !(clearance >= 0.02f) ? "KeepApart: clearance >= 0.02" : null;

        public static KeepApart Of(CreatureSpecies sp)
        {
            if (sp == null) return null;
            IReadOnlyList<CreatureModule> mods = KitView.Modules(sp.Compiled.Runtime);
            for (int i = 0; i < mods.Count; i++) if (mods[i] is KeepApart k) return k;
            return null;
        }
    }

    // One member's spacing (BrainFactory makes one per individual of a KeepApart species).
    public sealed class GroupSpacing
    {
        // Shared by the group (KitGroup.Shared: starts over with it): the species' capsules (fitted once) and every
        // member's latest body.
        public sealed class Board
        {
            public readonly Dictionary<CreatureSim, Body> Bodies = new Dictionary<CreatureSim, Body>();
            public BoneCapsules Caps;
        }

        // A member's body this tick: its capsules in world space and a bounding sphere.
        public sealed class Body
        {
            public Vector3[] A, B;
            public float[] R;
            public Vector3[] C;     // each capsule's bounding sphere (the pair test's cheap lower bound)
            public float[] Rho;
            public Vector3 Centre;
            public float Reach;
            public float Age;       // brain seconds this member has been steered (KitGroup.Live reads sim clocks, which stop while a posture sleeps)
        }

        readonly KeepApart m;
        readonly EnclosureArea area;
        KitGroup group;
        Board board;
        Body me;
        Matrix4x4[] bones;

        // stats / tests
        public int Steered { get; private set; }
        public float NearestGap { get; private set; } = float.PositiveInfinity;   // within the zone; infinity beyond it
        public Vector3 NearestMine { get; private set; }
        public Vector3 NearestTheirs { get; private set; }
        public Vector3 Escape => escape;
        public float Brake => escBrake;
        public float Rear => rearHold;

        public GroupSpacing(KeepApart m, in EnclosureArea area) { this.m = m; this.area = area; }

        // The capsules of the species' real mesh, one or more per bone (the same fit the kit's group check uses).
        static BoneCapsules Fit(CreatureSpecies sp)
        {
            Mesh mesh = PartMeshEmitter.Build(sp);
            Vector3[] v = mesh.vertices;
            var uv2 = new List<Vector4>(); mesh.GetUVs(2, uv2);
            UnityEngine.Object.DestroyImmediate(mesh);
            return BoneCapsules.Fit(v, uv2, CreatureRestPose.BindPoses(sp));
        }

        void Measure(CreatureSim sim, Body b)
        {
            BoneCapsules caps = board.Caps;
            int nb = sim.Species.BoneCount, n = caps.Count;
            if (bones == null || bones.Length != nb) bones = new Matrix4x4[nb];
            if (b.A == null || b.A.Length != n) { b.A = new Vector3[n]; b.B = new Vector3[n]; b.R = new float[n]; b.C = new Vector3[n]; b.Rho = new float[n]; }
            sim.WriteBoneWorld(bones, 0);
            caps.World(bones, b.A, b.B, b.R);
            Vector3 lo = sim.Joints[0], hi = lo;
            for (int c = 0; c < n; c++)
            {
                b.C[c] = 0.5f * (b.A[c] + b.B[c]); b.Rho[c] = b.R[c] + 0.5f * (b.B[c] - b.A[c]).magnitude;
                Vector3 r = Vector3.one * b.R[c];
                lo = Vector3.Min(lo, Vector3.Min(b.A[c], b.B[c]) - r); hi = Vector3.Max(hi, Vector3.Max(b.A[c], b.B[c]) + r);
            }
            b.Centre = 0.5f * (lo + hi); b.Reach = 0.5f * (hi - lo).magnitude;
        }

        // The target the brain chose, bent away from mates that are too close.
        public Vector3 Apply(CreatureSim sim, Vector3 target, float dt)
        {
            if (group == null)
            {
                group = KitGroup.For(sim.Species, area);
                group.Join(sim);
                board = null;
            }
            else if (!group.Members.Contains(sim)) { group.Join(sim); board = null; }
            if (board == null || group.Shared<Board>() != board)
            {
                board = group.Shared<Board>();
                if (board.Caps == null) board.Caps = Fit(sim.Species);
                if (!board.Bodies.TryGetValue(sim, out me)) { me = new Body(); board.Bodies[sim] = me; }
            }
            Measure(sim, me);
            me.Age += dt;
            NearestGap = float.PositiveInfinity;
            if (KitGroup.Concealed(sim)) return target;

            Vector3 up = area.up.sqrMagnitude > 0.5f ? area.up : Vector3.up;
            Vector3 head = sim.Joints[0];
            float L = sim.Species.BodyLength * sim.SizeScale;
            float keep = m.clearance * L;
            // the zone a mate starts to count in: twice the keep, plus the way it covers in kLook seconds (x sqrt s) at its
            // speed now - a heavy, slow-turning walker reacts earlier
            float zone = 2f * keep + sim.Speed * kLook * sim.TimeScale;
            Vector3 travel = sim.TravelSide != 0 ? sim.Travel : sim.Heading;
            travel -= up * Vector3.Dot(travel, up);
            travel = travel.sqrMagnitude > 1e-10f ? travel.normalized : Vector3.zero;

            Vector3 push = Vector3.zero;
            float brake = 0f, rear = 0f;
            Vector3 rearPush = Vector3.zero;
            List<CreatureSim> mem = group.Members;
            for (int i = 0; i < mem.Count; i++)
            {
                CreatureSim o = mem[i];
                // (a mate underground still counts, by its real body below: one surfacing comes up clear of the others)
                if (o == sim) continue;
                if (!board.Bodies.TryGetValue(o, out Body ob) || ob.A == null) continue;
                if (Mathf.Abs(ob.Age - me.Age) > 0.5f) continue;   // not steered with me any more (a ghost)
                float near = ob.Reach + zone;
                if ((ob.Centre - me.Centre).magnitude > me.Reach + near) continue;   // broad phase
                // the gap (only below the zone matters): a capsule pair is measured only when its bounding spheres could
                // beat the best so far
                float gap = zone; Vector3 pm = head, po = ob.Centre; bool found = false;
                for (int a = 0; a < me.A.Length; a++)
                {
                    Vector3 ca0 = me.C[a]; float rho = me.Rho[a];
                    if ((ca0 - ob.Centre).magnitude - rho - ob.Reach >= gap) continue;
                    for (int b = 0; b < ob.A.Length; b++)
                    {
                        float lim = gap + rho + ob.Rho[b];
                        if (lim <= 0f || (ca0 - ob.C[b]).sqrMagnitude >= lim * lim) continue;
                        float g = BoneCapsules.SegmentDistance(me.A[a], me.B[a], ob.A[b], ob.B[b], out Vector3 ca, out Vector3 cb) - me.R[a] - ob.R[b];
                        if (g < gap) { gap = g; pm = ca; po = cb; found = true; }
                    }
                }
                if (!found) continue;
                if (gap < NearestGap) { NearestGap = gap; NearestMine = pm; NearestTheirs = po; }
                // away: from the closest points, steadied by the bodies' centres (the closest pair hops between limbs
                // tick to tick)
                Vector3 away = Planar(pm - po, up) + Planar(me.Centre - ob.Centre, up);
                if (away.sqrMagnitude < 1e-12f) continue;
                away.Normalize();
                float w = Mathf.Min(1f, Separation.Weight(gap, zone) + (gap < 0f ? 1f : 0f));
                // a mate at my hind end (behind the head by more than kRear x L along my travel): turning away would swing
                // the hind end and the hind legs (a turn in place steps them out); walking on draws them off along the path
                if (Vector3.Dot(pm - head, -travel) > kRear * L) { rear = Mathf.Max(rear, w); rearPush += away * w; continue; }
                float toward = -Vector3.Dot(travel, away);   // > 0: my travel closes on it
                if (toward > 0f) brake = Mathf.Max(brake, Mathf.Min(1f, 1.5f * w * toward));
                else if (gap > keep) continue;                // walking off already: let it go unless it is inside the keep
                push += away * w;
            }
            // the escape is smoothed (tau x sqrt s) so the walker commits to a way round instead of dithering
            float k = 1f - Mathf.Exp(-dt / (kTau * sim.TimeScale));
            escape += (push - escape) * k;
            escBrake += (brake - escBrake) * k;
            rearHold += (rear - rearHold) * k;
            rearAway += (rearPush - rearAway) * k;
            bool front = escape.sqrMagnitude >= kQuiet * kQuiet;
            if (!front && rearHold < kQuiet) return target;
            Steered++;

            Vector3 desired = target - head; desired -= up * Vector3.Dot(desired, up);
            float dist = desired.magnitude;
            Vector3 dir = dist > 1e-4f ? desired / dist : Vector3.zero;
            float reachOut = Mathf.Max(0.5f * L, Mathf.Min(dist, L));
            if (!front)
            {
                // only the hind end is close: walk on, turning gently away from the mate (the hind end cuts the inside of
                // a turn: the mate stays outside it), never more than acos(kRearCos) off the travel
                if (travel == Vector3.zero) return target;
                Vector3 side = Vector3.Cross(up, travel);
                if (Vector3.Dot(side, rearAway) < 0f) side = -side;
                if (Vector3.Dot(dir, travel) < kRearCos || Vector3.Dot(dir, side) < 0f)
                    dir = travel * kRearCos + side * Mathf.Sqrt(1f - kRearCos * kRearCos);
                return Inside(head + dir * reachOut, L);
            }
            float pw = Mathf.Min(1f, escape.magnitude);
            Vector3 pn = escape.normalized;
            // slide: the wish without the part that closes on the mates (or, if that leaves little, the way round on the
            // side it is heading), leaning away as hard as they are close - a glance off, not a reversal (a long body
            // turned in place swings its hind legs into whatever is beside it)
            Vector3 tangent = Vector3.Cross(up, pn);
            if (Vector3.Dot(tangent, travel != Vector3.zero ? travel : dir) < 0f) tangent = -tangent;
            float into = -Vector3.Dot(dir, pn);
            if (into > 0f) dir += pn * into;
            if (dir.sqrMagnitude < 0.25f) dir = tangent;
            dir = dir.normalized + pn * pw;
            if (dir.sqrMagnitude < 1e-10f) dir = pn;
            dir.Normalize();
            // the walker that closes on a mate slows (the sim's speed follows the target's distance: 2.5 x dist), but a
            // sideways walker never to a target so near that it may not turn (it holds its heading within 0.15 L)
            float d = reachOut;
            if (escBrake > 0f)
            {
                float top = sim.Species.speed * sim.TimeScale / 2.5f;   // the target distance the sim walks at full speed
                d = Mathf.Min(reachOut, Mathf.Lerp(top, (sim.Species.sideways ? kNearestSideways : kNearest) * L, escBrake));
            }
            return Inside(head + dir * d, L);
        }

        // a way round never aims at the wall: inside the safe disc less kWall body lengths (pressed to the wall, a long
        // body turning along it swings its hind end out)
        Vector3 Inside(Vector3 t, float L)
        {
            Vector3 up = area.up.sqrMagnitude > 0.5f ? area.up : Vector3.up;
            Vector3 d = t - area.center; float h = Vector3.Dot(d, up); Vector3 pl = d - up * h;
            float r = Mathf.Max(0f, area.safeRadius - kWall * L), m = pl.magnitude;
            return m <= r ? t : area.center + (m > 1e-6f ? pl * (r / m) : Vector3.zero) + up * h;
        }

        const float kTau = 0.25f, kQuiet = 0.02f, kNearest = 0.02f, kNearestSideways = 0.35f, kRear = 0.4f, kRearCos = 0.94f /* 20 deg */, kLook = 1.5f, kWall = 0.5f;
        Vector3 escape, rearAway;
        float escBrake, rearHold;

        static Vector3 Planar(Vector3 v, Vector3 up)
        {
            v -= up * Vector3.Dot(v, up);
            float m = v.magnitude;
            return m > 1e-6f ? v / m : Vector3.zero;
        }
    }
}
