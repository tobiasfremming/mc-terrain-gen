// The Wingwalker Skeleton Editor's rendered creature: the real skin (the kit's mesh - SectionSpine loft, FingerWing, DrakeLeg /
// DrakeToes, AttachedChain webs, head - with the game's material and colours) drawn in the Scene view in edit mode, standing
// as the editor's skeleton shows it, at the editor's spot and scale.
//  - Built once per regenerate / reload: a CreatureSim of a fresh copy of Config/Creatures/Wingwalker.asset spawned on flat
//    ground and ticked once (exactly WingwalkerPose's standing pose), its bones written once (rest bones, preview space:
//    + spawnOffsetZ), and a CreatureRenderer of the copy - the game's own mesh builder (KitRender), bind poses, skin helpers,
//    four-bone / dual-quaternion variant and look properties. Nothing is a GameObject: nothing can be saved into the scene;
//    the editor disposes it on close and before a domain reload (OnDisable).
//  - Drawn by the renderer itself (one RenderMeshPrimitives) just before each Scene-view camera renders (SRP:
//    RenderPipelineManager.beginCameraRendering; built-in: Camera.onPreCull) - only Scene-view cameras, only in edit mode.
//  - During a drag: Pose() re-poses the rest bones from the edited skeleton (approximate; the regenerated creature replaces
//    it): each bone rides a carrier - a spine bone its joint (moved and turned by the bend), a limb / wing bone the nearest
//    limb segment (socket-elbow, elbow-wrist, wrist-contact; turned onto the segment as dragged), any other bone (the fin,
//    the throat skin, the head's parts) the nearest spine joint. Per frame that is one matrix per bone, nothing rebuilt.
using System;
using CreatureKit;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TerrainGen.EditorTools
{
    public sealed class WingwalkerCreaturePreview : IDisposable
    {
        public const string kMaterial = "Assets/TerrainGen/Config/Creatures/Creature.mat";

        CreatureSpecies copy;               // the asset's copy the sim and the renderer run on (HideAndDontSave)
        CreatureSpecies rt;                 // its runtime view (what the renderer draws)
        CreatureRenderer renderer;
        Body body;
        Matrix4x4[] rest, posed;            // bone worlds, preview space (scale 1, facing +Z, the editor's frame)
        Vector3[] restJoints;               // the spine joints standing, preview space
        Vector3[][] restLimb;               // per leg: socket, elbow / knee, wrist / hock, contact / foot (preview space)
        int[] legKey;                       // per leg: limb x 2 + side (0 arm, 1 hind; 0 left, 1 right) - the editor's index
        int[] carrier;                      // per bone: < n a spine joint, else n + leg x 3 + segment
        Matrix4x4[] carry;                  // per carrier, this frame
        bool deformed;
        CreatureInstance inst;
        bool registered;

        public Vector3 Origin { get; private set; } = Vector3.zero;
        public float Scale { get; private set; } = 1f;
        public bool Visible = true;
        public Mesh Mesh => renderer?.Mesh;
        public CreatureRenderer Renderer => renderer;
        public CreatureSpecies Species => rt;
        public int JointCount => restJoints.Length;
        public Matrix4x4[] RestBones => rest;
        public Matrix4x4[] PosedBones => posed;

        sealed class Body : ICreatureBody
        {
            readonly WingwalkerCreaturePreview o;
            public Body(WingwalkerCreaturePreview o) { this.o = o; }
            public CreatureSpecies Species => o.rt;
            public float SizeScale => o.Scale;
            public void WriteBoneWorld(Matrix4x4[] dst, int offset)
            {
                Matrix4x4 m = o.Placement;
                for (int b = 0; b < o.posed.Length; b++) dst[offset + b] = m * o.posed[b];
            }
            public void EncapsulateBounds(ref Vector3 lo, ref Vector3 hi)
            {
                Matrix4x4 m = o.Placement;
                for (int b = 0; b < o.posed.Length; b++)
                {
                    Vector3 p = m.MultiplyPoint3x4(o.posed[b].GetColumn(3));
                    lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
                }
            }
            public void Tick(float dt) { }
            public bool DynamicLook => false;
            public void UpdateLook(ref CreatureInstance i) { }
        }

        // preview space -> the Scene view (the editor's W: origin + local x scale)
        public Matrix4x4 Placement => Matrix4x4.TRS(Origin, Quaternion.identity, Vector3.one * Scale);

        // `material` null: built and posed, never drawn (tests)
        public static WingwalkerCreaturePreview Build(CreatureSpecies asset, Material material, float offsetZ)
        {
            var o = new WingwalkerCreaturePreview();
            try { o.Init(asset, material, offsetZ); }
            catch { o.Dispose(); throw; }
            return o;
        }

        void Init(CreatureSpecies asset, Material material, float offsetZ)
        {
            copy = Object.Instantiate(asset);   // a fresh compile (the asset may have just been reimported)
            copy.hideFlags = HideFlags.HideAndDontSave;
            // the standing pose: WingwalkerPose's exactly (spawned on flat ground, one 1 ms tick, bones written once)
            var sim = new CreatureSim(copy, new FlatGroundProbe(), _ => Vector3.up, Vector3.zero, Vector3.forward, 1f, 1);
            sim.Tick(1e-3f, sim.Joints[0]);
            rt = sim.Species;
            var bones = new Matrix4x4[rt.BoneCount];
            sim.WriteBoneWorld(bones, 0);
            var off = new Vector3(0f, 0f, offsetZ);
            Matrix4x4 shift = Matrix4x4.TRS(off, Quaternion.identity, Vector3.one);
            rest = new Matrix4x4[bones.Length];
            for (int b = 0; b < bones.Length; b++) rest[b] = shift * bones[b];
            posed = (Matrix4x4[])rest.Clone();
            int n = sim.Joints.Length;
            restJoints = new Vector3[n];
            for (int j = 0; j < n; j++) restJoints[j] = sim.Joints[j] + off;
            var isArm = new bool[rt.legs.Length];
            for (int w = 0; w < rt.WingCount; w++) isArm[rt.wings[w].leg] = true;
            restLimb = new Vector3[rt.legs.Length][];
            legKey = new int[rt.legs.Length];
            for (int l = 0; l < rt.legs.Length; l++)
            {
                LegState st = sim.Legs[l];
                restLimb[l] = new[] { st.shoulder + off, st.elbow + off, st.ankle + off, st.foot + off };
                legKey[l] = (isArm[l] ? 0 : 2) + (rt.legs[l].side < 0 ? 0 : 1);
            }
            Bind();
            carry = new Matrix4x4[n + 3 * rt.legs.Length];

            renderer = new CreatureRenderer(copy, material);
            if (renderer.Mesh != null) renderer.Mesh.hideFlags = HideFlags.HideAndDontSave;
            body = new Body(this);
            inst = new CreatureInstance { sizeScale = 1f };
            renderer.Add(body, inst);
            if (material != null)
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCamera;
                Camera.onPreCull += OnPreCull;
                registered = true;
            }
        }

        // which carrier each bone rides while the skeleton is dragged: a spine bone its joint; a part's bones (one bone range)
        // ride one limb - the one nearest the part's first bone - when the part is a limb or a wing or starts on a limb (the
        // toes at the foot), each bone the nearest of that limb's segments; any other part's bones the nearest spine joint
        void Bind()
        {
            int n = restJoints.Length, nb = rest.Length;
            carrier = new int[nb];
            for (int b = 0; b < nb; b++) carrier[b] = b < n ? b : NearestJoint(rest[b].GetColumn(3), out _);
            BoneRange[] ranges;
            try { ranges = rt.Layout.Ranges; }
            catch (Exception) { return; }   // no layout: every part bone on its nearest spine joint
            foreach (BoneRange r in ranges)
            {
                if (r.Kind == PartKind.Body || r.Count <= 0 || r.Start >= nb || restLimb.Length == 0) continue;
                Vector3 root = rest[r.Start].GetColumn(3);
                NearestJoint(root, out float ds);
                int leg = 0; float dl = float.MaxValue;
                for (int l = 0; l < restLimb.Length; l++)
                    for (int s = 0; s < 3; s++) { float d = SegDist(root, restLimb[l][s], restLimb[l][s + 1]); if (d < dl) { dl = d; leg = l; } }
                bool onLimb = r.Kind == PartKind.Limb || r.Kind == PartKind.Wing || dl < 0.0625f * ds;   // (squared: 1/4 the distance)
                if (!onLimb) continue;
                for (int b = r.Start; b < Mathf.Min(nb, r.Start + r.Count); b++)
                {
                    Vector3 p = rest[b].GetColumn(3);
                    int best = 0; float bd = float.MaxValue;
                    for (int s = 0; s < 3; s++) { float d = SegDist(p, restLimb[leg][s], restLimb[leg][s + 1]); if (d < bd) { bd = d; best = s; } }
                    carrier[b] = n + 3 * leg + best;
                }
            }
        }

        int NearestJoint(Vector3 p, out float d2)
        {
            int best = 0; d2 = float.MaxValue;
            for (int j = 0; j < restJoints.Length; j++) { float d = (restJoints[j] - p).sqrMagnitude; if (d < d2) { d2 = d; best = j; } }
            return best;
        }

        static float SegDist(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float t = ab.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return (a + ab * t - p).sqrMagnitude;
        }

        public void Place(Vector3 origin, float scale) { Origin = origin; Scale = Mathf.Max(1e-4f, scale); }

        // the "see through" dither (CreatureInstance.cloak: the Forward pass dissolves the skin through a screen dither)
        public void SetSeeThrough(float t)
        {
            t = Mathf.Clamp01(t);
            if (renderer == null || Mathf.Approximately(t, inst.cloak)) return;
            inst.cloak = t;
            renderer.Remove(body);
            renderer.Add(body, inst);
        }

        // the creature standing as built (the regenerated result)
        public void ResetPose()
        {
            if (!deformed || rest == null) return;
            Array.Copy(rest, posed, rest.Length);
            deformed = false;
        }

        // the skeleton as edited, preview space: the spine joints from -> to with their frames' pitch (rad, nose-up) from ->
        // to, and each limb's four points by the editor's index (limb x 2 + side; null: the limbs ride as built)
        public void Pose(Vector3[] spineFrom, float[] pitchFrom, Vector3[] spineTo, float[] pitchTo, WingwalkerLimbs.Points[] limbsTo)
        {
            if (rest == null) return;
            int n = restJoints.Length;
            for (int j = 0; j < n; j++)
            {
                bool ok = spineFrom != null && spineTo != null && pitchFrom != null && pitchTo != null && j < spineFrom.Length && j < spineTo.Length
                          && j < pitchFrom.Length && j < pitchTo.Length;
                if (!ok) { carry[j] = Matrix4x4.identity; continue; }
                Quaternion R = Quaternion.AngleAxis(-(pitchTo[j] - pitchFrom[j]) * Mathf.Rad2Deg, Vector3.right);
                carry[j] = Matrix4x4.TRS(spineTo[j] - R * spineFrom[j], R, Vector3.one);   // x -> to + R (x - from)
            }
            for (int l = 0; l < restLimb.Length; l++)
            {
                bool has = limbsTo != null && legKey[l] < limbsTo.Length;
                Vector3[] q = has ? new[] { limbsTo[legKey[l]].s, limbsTo[legKey[l]].m, limbsTo[legKey[l]].e, limbsTo[legKey[l]].c } : null;
                for (int s = 0; s < 3; s++)
                {
                    if (!has) { carry[n + 3 * l + s] = Matrix4x4.identity; continue; }
                    Vector3 a0 = restLimb[l][s], b0 = restLimb[l][s + 1], a1 = q[s], b1 = q[s + 1];
                    Quaternion R = (b0 - a0).sqrMagnitude > 1e-12f && (b1 - a1).sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0 - a0, b1 - a1) : Quaternion.identity;
                    carry[n + 3 * l + s] = Matrix4x4.TRS(a1 - R * a0, R, Vector3.one);
                }
            }
            for (int b = 0; b < rest.Length; b++) posed[b] = carry[carrier[b]] * rest[b];
            deformed = true;
        }

        void Submit(Camera cam)
        {
            if (!Visible || renderer == null || cam == null || cam.cameraType != CameraType.SceneView) return;
            if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return;
            renderer.Render();
        }

        void OnBeginCamera(ScriptableRenderContext ctx, Camera cam) => Submit(cam);
        void OnPreCull(Camera cam) { if (GraphicsSettings.currentRenderPipeline == null) Submit(cam); }

        public void Dispose()
        {
            if (registered)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
                Camera.onPreCull -= OnPreCull;
                registered = false;
            }
            renderer?.Dispose(); renderer = null;
            if (copy != null) { Object.DestroyImmediate(copy); copy = null; }
        }
    }
}
