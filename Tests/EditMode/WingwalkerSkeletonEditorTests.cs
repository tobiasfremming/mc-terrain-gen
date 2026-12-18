using System.IO;
using CreatureKit;
using NUnit.Framework;
using TerrainGen.EditorTools;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The Wingwalker Skeleton Editor (Editor/WingwalkerSkeletonEditor.cs): its preview (Tools~/SpeciesGen/Wingwalker.preview.json,
    // written by Wingwalker.py) is where the real creature spawns, and a limb joint dragged in preview space turns into limb
    // values that put the joint back where it was dragged when the sim stands the creature up with them (the generator's
    // side of the round trip - overrides -> these asset fields - is test_wingwalker_preview.py). Light: one move per joint.
    public class WingwalkerSkeletonEditorTests
    {
        const float kMm = 1e-3f;
        static CreatureSpecies Wingwalker() => UnityEditor.AssetDatabase.LoadAssetAtPath<CreatureSpecies>("Assets/TerrainGen/Config/Creatures/Wingwalker.asset");
        static WingwalkerPreview Preview() => WingwalkerPreview.Load(Path.GetFullPath("Assets/TerrainGen/Tools~/SpeciesGen/Wingwalker.preview.json"));

        [Test] public void Preview_IsWhereTheSimSpawns()
        {
            WingwalkerPreview pv = Preview();
            WingwalkerPose pose = WingwalkerPose.Build(Wingwalker(), pv.spawnOffsetZ);
            Assert.AreEqual(pv.n, pose.spawnSpine.Length);
            for (int j = 0; j < pv.n; j++)
                Assert.Less((pose.spawnSpine[j] - pv.spawnPos[j]).magnitude, 1e-4f, $"spine joint {j}: preview {pv.spawnPos[j]} vs spawn {pose.spawnSpine[j]}");
            // standing: the preview's re-laid body is the sim's after its first tick but for the grounding and the tail's
            // first sway - within 2 cm from the head to the hips (the editor draws the sim's own)
            for (int j = 0; j <= pv.hind.joint; j++)
                Assert.Less((pose.spine[j] - pv.pos[j]).magnitude, 0.02f, $"spine joint {j} standing: preview {pv.pos[j]} vs sim {pose.spine[j]}");
            pv = pv.Posed(pose.spine, pose.pitch);
            // the sockets: the preview's joint frame carries the asset's socket offset to where the sim puts the shoulder
            for (int li = 0; li < 2; li++)
            {
                WingwalkerPreview.Limb pl = li == 0 ? pv.arm : pv.hind;
                for (int s = 0; s < 2; s++)
                {
                    WingwalkerPose.Limb a = pose.limbs[li][s];
                    Vector3 sock = pl.socket; sock.x *= a.side;
                    Vector3 want = pv.pos[pl.joint] + WingwalkerPreview.Turn(pv.pitch[pl.joint], sock);
                    Assert.Less((a.s - want).magnitude, kMm, $"limb {li} side {s}: socket");
                }
            }
        }

        // a clone of the species with limb li's values (both sides) set the way Wingwalker.py writes them
        static CreatureSpecies With(CreatureSpecies sp, int li, WingwalkerLimbs.Values v)
        {
            CreatureSpecies c = Object.Instantiate(sp);
            foreach (CreaturePart p in c.parts)
            {
                if (li == 0 && p is Leg2Bone arm && arm.id.StartsWith("arm."))
                {
                    arm.at.offset = v.socket; arm.upperLength = v.upper; arm.lowerLength = v.lower; arm.pole = v.pole;
                    arm.restOffset = new Vector3(v.rest.x, 0f, v.rest.y);
                }
                if (li == 0 && p is FingerWing w)
                {
                    w.clubHeight = v.extra; w.spec.groundHandHeight = v.extra;
                    w.clubLeanDeg = v.clubLean; w.spec.groundHandLeanDeg = v.clubLean;
                    w.clubOutward = Mathf.Max(0f, v.clubOutward); w.spec.groundHandOutward = w.clubOutward;
                }
                if (li == 1 && p is DrakeLeg h && h.id.StartsWith("hind."))
                {
                    h.at.offset = v.socket; h.upperLength = v.upper; h.lowerLength = v.lower; h.pole = v.pole; h.ankleHeight = v.extra;
                    h.restOffset = new Vector3(v.rest.x, 0f, v.rest.y);
                }
            }
            return c;
        }

        static Vector3 Pt(WingwalkerLimbs.Points q, int i) => i == 0 ? q.s : i == 1 ? q.m : i == 2 ? q.e : q.c;

        [Test] public void LimbDrag_RoundTrips([Values(0, 1)] int li, [Values(0, 1, 2, 3)] int joint)
        {
            CreatureSpecies sp = Wingwalker();
            WingwalkerPreview pv = Preview();
            WingwalkerPreview.Limb pl = li == 0 ? pv.arm : pv.hind;
            WingwalkerPose pose = WingwalkerPose.Build(sp, pv.spawnOffsetZ);
            pv = pv.Posed(pose.spine, pose.pitch);
            const int side = 1;
            WingwalkerPose.Limb a = pose.limbs[li][side];
            WingwalkerLimbs.Points q = WingwalkerLimbs.Of(a), q0 = q;
            // the editor's moves (DragLimb): 3 cm out / down / ahead depending on the joint
            var d = new Vector3(0.03f, -0.02f, 0.03f);
            Vector3[] moves = { new Vector3(0.02f, 0.02f, -0.02f), d, li == 0 ? new Vector3(0.02f, 0.02f, 0.03f) : -0.02f * (q.e - q.c).normalized, new Vector3(0.02f, 0f, 0.03f) };
            q = WingwalkerLimbs.Move(li, a, pl, q, joint, Pt(q, joint) + moves[joint]);
            Assert.Less((Pt(q, joint) - (Pt(q0, joint) + moves[joint])).magnitude, joint == 2 && li == 1 ? 2e-3f : 1e-5f, "the joint went where it was put");
            WingwalkerLimbs.Values v = WingwalkerLimbs.ValuesOf(li, a, q, pl.pole);
            Assert.IsNull(WingwalkerLimbs.Problem(li, a, q, v, pv.HalfWidth(a.joint)));
            // the values as the generator would write them: the untouched ones are the asset's own
            WingwalkerLimbs.Values v0 = WingwalkerLimbs.ValuesOf(li, a, q0, pl.pole);
            Assert.Less((v0.socket - pl.socket).magnitude, kMm, "socket read back");
            Assert.Less(Mathf.Abs(v0.upper - pl.upper) + Mathf.Abs(v0.lower - pl.lower), kMm, "lengths read back");
            Assert.Less(Mathf.Abs(v0.extra - pl.extra), kMm, "club height / hock read back");
            if (li == 0) Assert.Less(Mathf.Abs(v0.clubLean - pl.clubLeanDeg) + Mathf.Abs(v0.clubOutward - pl.clubOutward), 0.05f, "club angle read back");
            // a joint drag changes only the bones beside it: every other joint stays where it was (the hind leg's foot
            // follows a socket / knee move, the hock a foot move - the sim leans the hock from them)
            for (int k = 0; k < 4; k++)
                if (k != joint && !(li == 1 && (k == 3 && joint < 2 || k == 2 && joint == 3)))
                    Assert.Less((Pt(q, k) - Pt(q0, k)).magnitude, 1e-5f, $"joint {k} stayed (dragged {joint})");
            Assert.Less((new Vector3(v0.rest.x, 0f, v0.rest.y) - pl.rest).magnitude, kMm, "rest read back");
            CreatureSpecies moved = With(sp, li, v);
            try
            {
                WingwalkerPose p2 = WingwalkerPose.Build(moved, pv.spawnOffsetZ);
                for (int s = 0; s < 2; s++)
                {
                    WingwalkerLimbs.Points want = s == side ? q : WingwalkerLimbs.Mirrored(q);
                    WingwalkerLimbs.Points got = WingwalkerLimbs.Of(p2.limbs[li][s]);
                    for (int i = 0; i < 4; i++)
                        Assert.Less((Pt(got, i) - Pt(want, i)).magnitude, kMm, $"limb {li} side {s} joint {i} (dragged {joint}): {Pt(got, i)} vs {Pt(want, i)}");
                }
            }
            finally { Object.DestroyImmediate(moved); }
        }

        [Test] public void SpineChainDrag_BendsWithoutStretching()
        {
            WingwalkerPreview pv = Preview();
            int j = pv.hind.joint;
            var over = new System.Collections.Generic.List<string>();
            Vector3[] P = pv.ChainDrag(pv.pos, j, pv.pos[j] + new Vector3(0f, 0.05f, 0f), WingwalkerPreview.kChainSpread, over);
            Assert.Less(Mathf.Abs(P[j].y - pv.pos[j].y - 0.05f), 1e-5f, "the dragged joint's height");
            Assert.Less(Mathf.Abs(P[0].z - pv.pos[0].z), 1e-5f, "the snout's anchor keeps its z");
            int moved = 0;
            for (int i = 0; i < pv.n - 1; i++)
            {
                Vector2 a = new Vector2(P[i].y - P[i + 1].y, P[i].z - P[i + 1].z), b = new Vector2(pv.pos[i].y - pv.pos[i + 1].y, pv.pos[i].z - pv.pos[i + 1].z);
                Assert.Less(Mathf.Abs(a.magnitude - b.magnitude), 1e-4f, $"segment {i} keeps its length");
                Assert.Greater(a.y, 0f, $"segment {i} runs back");
            }
            for (int i = 0; i < pv.n; i++) if (i != j && Mathf.Abs(P[i].y - pv.pos[i].y) > 1e-3f) moved++;
            Assert.Greater(moved, 4, "the neighbours follow");
        }

        // = test_wingwalker_hump.py's test_chain_weights_bend_like_a_rod (the Python twin)
        [Test] public void SpineChainDrag_BendsLikeARod_PinsHold_HeadRigid()
        {
            float[] w = WingwalkerPreview.ChainWeights(44, 12, 10, null, 7);
            Assert.AreEqual(1f, w[12]); Assert.AreEqual(0f, w[22]);
            Assert.That(0f < w[21] && w[21] < w[17] && w[17] < w[13] && w[13] < 1f, "a smooth falloff over the spread");
            Assert.AreEqual(w[11], w[13], 1e-6f, "symmetric about the leader");
            for (int i = 0; i < 7; i++) Assert.AreEqual(w[6], w[i], "the rigid head moves as one body");
            float[] pinned = WingwalkerPreview.ChainWeights(44, 12, 10, new[] { 17 }, 7);
            for (int i = 17; i < 44; i++) Assert.AreEqual(0f, pinned[i], $"joint {i}: a pin holds, and everything past it");
            Assert.That(0f < pinned[16] && pinned[16] < pinned[13], "the arch reaches 0 at the pin");
            float[] head = WingwalkerPreview.ChainWeights(44, 3, 10, null, 7);
            for (int i = 0; i < 7; i++) Assert.AreEqual(1f, head[i], "a head joint moves the whole head");
            // a hump over the shoulders: joint 12 up 10 cm, the back and the neck follow in an arch
            WingwalkerPreview pv = Preview();
            Vector3[] P = pv.ChainDrag(pv.pos, 12, pv.pos[12] + new Vector3(0f, 0.1f, 0f), WingwalkerPreview.kChainSpread, null);
            Assert.AreEqual(pv.pos[12].y + 0.1f, P[12].y, 1e-5f);
            Assert.Greater(P[16].y - pv.pos[16].y, 0.02f, "the back follows");
            Assert.Greater(P[8].y - pv.pos[8].y, 0.02f, "the neck follows");
            float[] pitch = pv.BentPitch(pv.pos, P);
            Assert.Greater(pitch[16] - pv.pitch[16], 0.01f, "behind the hump the frames pitch up (their forward rises toward the hump)");
            Assert.Less(pitch[9] - pv.pitch[9], -0.01f, "ahead of the hump the frames pitch down toward the head");
        }

        // The editor's safety net: every replaced state is kept; Undo / Redo step through them, from a fresh instance too (the
        // window closed and opened again); Revert is a new state, so it is undoable; the copies stay at the last kKeep.
        [Test] public void History_UndoRedoRevert_SurviveReopening()
        {
            string dir = Path.Combine(Path.GetTempPath(), "WingwalkerHistoryTest-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "Wingwalker.overrides.json"), hist = Path.Combine(dir, "history");
            try
            {
                File.WriteAllText(file, "A");
                var h = new WingwalkerOverridesHistory(file, hist);
                h.Snapshot();                                   // the editor opening
                string opened = File.ReadAllText(file);
                Assert.IsFalse(h.CanUndo);
                h.Save("B"); h.Save("C");
                Assert.AreEqual("C", File.ReadAllText(file));
                Assert.AreEqual("B", h.Undo()); Assert.AreEqual("B", File.ReadAllText(file));
                Assert.AreEqual("A", h.Undo()); Assert.IsNull(h.Undo(), "nothing before the first state");
                Assert.AreEqual("A", File.ReadAllText(file));
                Assert.AreEqual("B", h.Redo());
                h = new WingwalkerOverridesHistory(file, hist);   // closed and reopened
                Assert.IsTrue(h.CanRedo && h.CanUndo);
                Assert.AreEqual("C", h.Redo()); Assert.IsNull(h.Redo());
                h.Save(opened);                                   // Revert to when the editor was opened
                Assert.AreEqual("A", File.ReadAllText(file));
                Assert.AreEqual("C", h.Undo(), "the revert is undoable: the changes come back");
                // a new edit after Undo drops the redo branch from the timeline (its copy stays on disk until pruned)
                h.Save("D");
                Assert.IsNull(h.Redo());
                Assert.AreEqual("C", h.Undo());
                // an edit made outside the editor is kept before anything replaces it
                File.WriteAllText(file, "E");
                Assert.AreEqual("C", h.Undo(), "Undo after an outside edit: back to the editor's last state");
                Assert.AreEqual("E", h.Redo(), "... and the outside edit is in the history");
                for (int i = 0; i < 70; i++) h.Save("S" + i);
                Assert.LessOrEqual(Directory.GetFiles(hist, "Wingwalker.overrides.*.json").Length, WingwalkerOverridesHistory.kKeep);
                Assert.AreEqual("S68", h.Undo(), "still steps back after pruning");
            }
            finally { Directory.Delete(dir, true); }
        }

        // the rendered creature (WingwalkerCreaturePreview): its mesh builds; skinned with the bones it draws (the renderer's own
        // skin matrices, at a spot and a scale) it stands where the creature stands - a fresh sim of the asset stood up the same
        // way, skinned by the CPU mirror of the shader - within 2 cm, contains the skeleton the editor draws and stands on the
        // ground; a drag pose with nothing moved is the standing pose, and a lifted joint lifts its bone
        [Test] public void CreaturePreview_Builds_AndStandsAsTheCreature()
        {
            WingwalkerPreview pv = Preview();
            CreatureSpecies asset = Wingwalker();
            var origin = new Vector3(3f, 0.5f, -2f);
            const float scale = 4f;
            var off = new Vector3(0f, 0f, pv.spawnOffsetZ);
            using (WingwalkerCreaturePreview cp = WingwalkerCreaturePreview.Build(asset, null, pv.spawnOffsetZ))
            {
                Assert.IsNotNull(cp.Mesh, "the preview mesh builds");
                Assert.Greater(cp.Mesh.vertexCount, 0, "the preview mesh has vertices");
                cp.Place(origin, scale);
                cp.Renderer.Render();   // (no material: the skin matrices only)
                int nb = cp.Renderer.BonesPerCreature;
                var drawn = new Matrix4x4[nb];
                for (int b = 0; b < nb; b++) drawn[b] = cp.Renderer.SkinForTest[b] * cp.Renderer.BindPoses[b].inverse;

                CreatureSpecies sp = Object.Instantiate(asset);
                try
                {
                    var sim = new CreatureSim(sp, new FlatGroundProbe(), _ => Vector3.up, Vector3.zero, Vector3.forward, 1f, 1);
                    sim.Tick(1e-3f, sim.Joints[0]);
                    var bones = new Matrix4x4[sim.Species.BoneCount];
                    sim.WriteBoneWorld(bones, 0);
                    CreatureImplicitSkinTests.Drawn d = CreatureImplicitSkinTests.DrawnOf(sp);
                    Assert.AreEqual(cp.Mesh.vertexCount, d.pos.Length, "the preview draws the species' own mesh");
                    var pos = new Vector3[d.pos.Length]; var nrm = new Vector3[d.pos.Length];
                    CreatureImplicitSkinTests.SkinCpu(d, CreatureImplicitSkinTests.RendererBones(d, bones), pos, nrm);
                    var want = new Bounds(origin + (pos[0] + off) * scale, Vector3.zero);
                    foreach (Vector3 p in pos) want.Encapsulate(origin + (p + off) * scale);
                    CreatureImplicitSkinTests.SkinCpu(d, drawn, pos, nrm);
                    var got = new Bounds(pos[0], Vector3.zero);
                    foreach (Vector3 p in pos) got.Encapsulate(p);
                    TestContext.Out.WriteLine($"standing bounds {want.min:F3}..{want.max:F3}; drawn {got.min:F3}..{got.max:F3}");
                    Assert.Less((got.min - want.min).magnitude, 0.02f, "the drawn skin's low corner");
                    Assert.Less((got.max - want.max).magnitude, 0.02f, "the drawn skin's high corner");
                    Assert.Less(Mathf.Abs(got.min.y - origin.y), 0.05f * scale, "the creature stands on the ground under the spot (the toes dip ~3 cm)");
                    WingwalkerPose pose = WingwalkerPose.Build(asset, pv.spawnOffsetZ);
                    Bounds grown = got; grown.Expand(0.02f);
                    for (int j = 0; j < pose.spine.Length; j++)
                        Assert.IsTrue(grown.Contains(origin + pose.spine[j] * scale), $"spine joint {j} inside the drawn skin's bounds");

                    // the drag pose: nothing moved -> the standing bones; joint 10 lifted 5 cm -> its bone 5 cm up
                    int n = pose.spine.Length, k = Mathf.Min(10, n - 1);
                    var limbs = new WingwalkerLimbs.Points[4];
                    for (int ls = 0; ls < 4; ls++) limbs[ls] = WingwalkerLimbs.Of(pose.limbs[ls / 2][ls % 2]);
                    cp.Pose(pose.spine, pose.pitch, pose.spine, pose.pitch, limbs);
                    for (int b = 0; b < cp.RestBones.Length; b++)
                        Assert.Less(((Vector3)(cp.PosedBones[b].GetColumn(3) - cp.RestBones[b].GetColumn(3))).magnitude, 1e-4f, $"bone {b} unmoved");
                    var to = (Vector3[])pose.spine.Clone();
                    to[k] += Vector3.up * 0.05f;
                    cp.Pose(pose.spine, pose.pitch, to, pose.pitch, limbs);
                    Vector3 lift = cp.PosedBones[k].GetColumn(3) - cp.RestBones[k].GetColumn(3);
                    Assert.Less((lift - Vector3.up * 0.05f).magnitude, 1e-4f, $"spine bone {k} follows its joint");
                }
                finally { Object.DestroyImmediate(sp); }
            }
        }

        // a section this editor does not know is written back unchanged (saving never drops entries)
        [Test] public void Overrides_KeepUnknownSections()
        {
            WingwalkerMeasure m = WingwalkerMeasure.Load(Path.GetFullPath("Assets/TerrainGen/Tools~/SpeciesGen/WingwalkerMeasure.json"));
            var ov = ScriptableObject.CreateInstance<WingwalkerSkeletonOverrides>();
            try
            {
                ov.FromJson("{\"spine\": {\"10\": 0.825}, \"spineHeight\": {\"12\": 0.03}, \"later\": {\"a\": [1, 2.5, \"x\"], \"b\": true}}", m);
                string json = ov.ToJson();
                var back = (System.Collections.Generic.Dictionary<string, object>)WwJson.Parse(json);
                Assert.IsTrue(back.ContainsKey("later"), json);
                Assert.AreEqual(WwJson.Write(WwJson.Parse("{\"a\": [1, 2.5, \"x\"], \"b\": true}")), WwJson.Write(back["later"]));
                Assert.AreEqual(0.03f, ov.LiftOf(12), 1e-6f);
            }
            finally { Object.DestroyImmediate(ov); }
        }
    }
}
