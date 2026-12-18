using UnityEngine;

// The rest pose the creature mesh is authored in: a fresh, unticked CreatureSim on flat ground (y = 0,
// up = +Y) at the origin, facing +Z, sizeScale 1. On flat ground droop is zero and the feet stand on
// their rest points, so the pose is fully determined by the species.
public static class CreatureRestPose
{
    internal static CreatureSim Sim(CreatureSpecies sp) =>
        new CreatureSim(sp, new FlatGroundProbe(), _ => Vector3.up, Vector3.zero, Vector3.forward);

    // The bind's rest sim: the rest sim, its spine straightened for a tall-stance winged species
    // (WingedMeshBuilder.StraightenBind; no-op otherwise, and for a species bound at its stance: restAtSpacing). The one source the mesh (PartMeshEmitter), the bind bones
    // (BoneWorld, WingedMeshBuilder.RestBoneWorld) and parts that build bind geometry of their own (Dewlap) share.
    // wings: the wings drawn (null = the species' own).
    // (opt-in) a species with a stance bind (CreatureKit.ImplicitSkin.stanceJoints): the rest sim laid on its stance - every
    // spine joint where the stance puts it (StanceProbe hands the sim's construction each joint's place as its ground point
    // under it, so the frames, the legs' rest and the part runtimes are all built on it), then the listed limbs on their
    // stance points (ImplicitSkin.PoseStanceLimbs); never straightened.
    internal static CreatureSim BindSim(CreatureSpecies sp, WingSpec[] wings = null)
    {
        Vector3[] stance = CreatureKit.ImplicitSkin.StanceOf(sp);
        if (stance != null)
        {
            CreatureSim st = new CreatureSim(sp, new StanceProbe(sp, stance), _ => Vector3.up, Vector3.zero, Vector3.forward);
            CreatureKit.ImplicitSkin.PoseStanceLimbs(sp, st);
            return st;
        }
        CreatureSim sim = Sim(sp);
        wings = wings ?? sp.wings;
        if (wings != null && wings.Length > 0) WingedMeshBuilder.StraightenBind(sp, wings, sim);
        return sim;
    }

    // The stance bind's probe: its first JointCount answers (CreatureSim's constructor probes the spine's joints first, in
    // order) put joint i's ground point its clearance under stance[i] (flat, up); every later one is flat ground at y = 0.
    sealed class StanceProbe : IGroundProbe
    {
        readonly Vector3[] stance;
        readonly float[] clear;
        int next;

        public StanceProbe(CreatureSpecies sp, Vector3[] stance)
        {
            sp = sp.Compiled.Runtime;
            this.stance = stance;
            clear = new float[sp.JointCount];
            for (int i = 0; i < clear.Length; i++) clear[i] = sp.joints[i].clearance;
        }

        public bool Probe(Vector3 near, Vector3 up, float window, out Vector3 point, out Vector3 normal)
        {
            normal = Vector3.up;
            if (next < clear.Length && next < stance.Length) { point = stance[next] - Vector3.up * clear[next]; next++; return true; }
            point = new Vector3(near.x, 0f, near.z);
            return true;
        }
    }

    // A winged species' rest pose has its wings spread (WingedMeshBuilder), not walked on.
    public static Matrix4x4[] BoneWorld(CreatureSpecies sp)
    {
        sp = sp.Compiled.Runtime;   // creature kit: the runtime view (a legacy asset is its own)
        if (sp.WingCount == 0) return BoneWorld(Sim(sp));
        // an ImplicitSkin binds mid-stroke (its mesh is meshed and weighted there: PartMeshEmitter.Bones)
        if (CreatureKit.ImplicitSkin.Of(sp) != null) return CreatureKit.ImplicitSkin.MidStrokeBind(sp, sp.wings, BindSim(sp, sp.wings));
        // = WingedMeshBuilder.RestBoneWorld(sp, sp.wings), then the parts whose bones follow the wing bones re-pose
        // them on the spread wings (CreatureKit.KitRuntime.AfterSpreadWings; none for the shipped species)
        CreatureSim sim = BindSim(sp, sp.wings);
        Matrix4x4[] m = WingedMeshBuilder.RestBoneWorld(sp, sp.wings, sim, out _);
        CreatureKit.KitRuntime.AfterSpreadWings(sim, m);
        return m;
    }

    internal static Matrix4x4[] BoneWorld(CreatureSim sim)
    {
        var m = new Matrix4x4[sim.Species.BoneCount];
        sim.WriteBoneWorld(m, 0);
        return m;
    }

    // Inverses of BoneWorld: skin matrix = boneWorld x bindPose.
    public static Matrix4x4[] BindPoses(CreatureSpecies sp)
    {
        Matrix4x4[] m = BoneWorld(sp);
        for (int i = 0; i < m.Length; i++) m[i] = m[i].inverse;
        return m;
    }
}
