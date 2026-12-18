using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using CreatureKit;
using TerrainGen.EditorTools;

namespace TerrainGen.Tests
{
    // The Vesper Tuner (rev 3 task 5, docs/superpowers/specs/2026-10-22-vesper-rev3-design.md "The Vesper Tuner"): its pure
    // core (Editor/VesperTuner/Core) - no Editor UI here. The rig is the model's handles on the rest pose (a fresh,
    // unticked CreatureSim of the tuned copy on flat ground, as CreatureRestPose builds it), at scale 1, the head at the
    // origin facing +Z. A handle moved -> VesperTuner.Collect() has the tunable it maps to (the Vesper.py name) -> the
    // values applied to a COPY of the asset put that point where the handle was (within 1 mm); the asset is untouched.
    // Re-attaching changes the part's joint; the store keeps play-mode values past the end of play mode.
    // Also runs offline: the harness compiles Editor/VesperTuner/Core + this file with -p:HarnessExtra (see the task-5 report).
    public class VesperTunerTests
    {
        const float kMm = 0.001f;

        static CreatureSpecies Asset() => CreatureKitAssets.LoadAsset("Vesper");
        static VesperTunerModel Model() => new VesperTunerModel(Asset());

        // A fresh rest sim of a species built from the asset's data with the model's values (not the model's own preview).
        static CreatureSim RestOf(VesperTunerModel m) => VesperTunerModel.RestSim(m.BuildSpecies());

        // The asset carries the user's tuning (Vesper.tuning.json, applied by Vesper.py: e.g. PROFILE_7_HEIGHT, POUCH_JOINT,
        // KEEL_SLACK, HUMP_RADII), so a test reads what it starts from out of the asset instead of Vesper.py's defaults.
        static T Part<T>(string id) where T : CreaturePart
        {
            foreach (CreaturePart p in Asset().parts) if (p != null && p.id == id) return p as T;
            return null;
        }

        static void SameKeys(string[] want, ICollection<string> got)
        {
            var w = new List<string>(want); w.Sort(System.StringComparer.Ordinal);
            var g = new List<string>(got); g.Sort(System.StringComparer.Ordinal);
            Assert.AreEqual(string.Join(", ", w), string.Join(", ", g));
        }

        static void Near(Vector3 want, Vector3 got, float tol, string what) =>
            Assert.Less((want - got).magnitude, tol, $"{what}: want {want:F4}, got {got:F4}");

        // ------------------------------------------------------------ reading the asset

        [Test]
        public void Model_ReadsTheAsset_NothingChanged()
        {
            VesperTunerModel m = Model();
            AttachedChain pouch = Part<AttachedChain>("pouch");
            Assert.AreEqual(Part<CreaturePart>("arm").at.offset.x, m.Get("ARM_SOCKET_X")[0], 1e-6f);
            Assert.AreEqual(Part<FlowBody>("body").profile[7].clearance, m.Get("PROFILE_7_HEIGHT")[0], 1e-6f);
            Assert.AreEqual(pouch.endJoint, m.Get("POUCH_END")[0]);
            Assert.AreEqual(pouch.at.joint, m.Get("POUCH_JOINT")[0]);
            Assert.AreEqual(9, m.Get("HUMP_RADII").Length);
            Assert.AreEqual(0.5f, m.Get("WING_WRIST")[0], 1e-6f);
            Assert.AreEqual(3f, m.Get("FLY_CRUISE_SPEED")[0], 1e-6f);
            Assert.AreEqual(0, VesperTuner.Collect(m, null).Count, "nothing moved: nothing to save");
        }

        [Test]
        public void EveryTunable_ReadsWithItsShape()
        {
            VesperTunerModel m = Model();
            foreach (Tunable t in VesperTunables.All)
            {
                float[] v = m.Get(t.Name);
                Assert.IsNotNull(v, t.Name);
                Assert.AreEqual(t.Length, v.Length, t.Name);
            }
            Assert.Greater(VesperTunables.All.Count, 100);
        }

        // Read -> apply onto a copy -> read: every tunable unchanged (the setters invert the getters, derived values follow).
        [Test]
        public void ApplyingTheAssetsOwnValues_ChangesNothing()
        {
            VesperTunerModel m = Model();
            var parts = new List<CreaturePart>(); var modules = new List<CreatureModule>();
            VesperTunables.CopyInto(Asset(), parts, modules);
            VesperTunables.Apply(parts, modules, m.Values);
            Dictionary<string, float[]> back = VesperTunables.Read(parts, modules);
            foreach (Tunable t in VesperTunables.All)
                for (int i = 0; i < t.Length; i++) Assert.AreEqual(m.Get(t.Name)[i], back[t.Name][i], 1e-6f, t.Name);
        }

        [Test]
        public void Sliders_RangeHoldsTheAssetsValue()
        {
            VesperTunerModel m = Model();
            foreach (Tunable t in VesperTunables.All)
                foreach (float v in m.Get(t.Name))
                {
                    Assert.GreaterOrEqual(v, t.Min, t.Name);
                    Assert.LessOrEqual(v, t.Max, t.Name);
                }
        }

        // ------------------------------------------------------------ the handles sit on the rest pose

        [Test]
        public void Handles_SitOnTheRestPose()
        {
            VesperTunerModel m = Model();
            CreatureSim sim = m.Rest;
            int arm = m.LegIndex("arm.R"), hind = m.LegIndex("hind.R");
            Near(sim.Legs[arm].shoulder, m.Handle("ARM_SOCKET").Position, kMm, "arm socket");
            Near(sim.Legs[hind].shoulder, m.Handle("HIND_SOCKET").Position, kMm, "hip socket");
            Near(sim.LegRestPoint(arm), m.Handle("ARM_REST").Position, kMm, "knuckle rest");
            Near(sim.LegRestPoint(hind), m.Handle("HIND_REST").Position, kMm, "foot rest");
            AttachedChainRuntime pouch = m.Chain("pouch");
            Near(pouch.X[0], m.Handle("POUCH_START").Position, kMm, "pouch start");
            Near(pouch.X[pouch.JointCount - 1], m.Handle("POUCH_END_OFFSET").Position, kMm, "pouch end");
            Assert.AreEqual(m.Get("PROFILE_7_HEIGHT")[0], m.Handle("PROFILE_7").Position.y, kMm, "the hump key at its height");
            Assert.AreEqual(sim.Joints[12].z, m.Handle("PROFILE_7").Position.z, kMm, "the hump key (joint 12) along the spine");
            Assert.AreEqual(2f * 0.12f, m.Handle("PROFILE_5").Scale.x, 1e-5f, "a key's sphere: 2 x halfWidth");
            AttachedChainRuntime hump = m.Chain("hump");
            Near(hump.X[4], m.Handle("HUMP_RADII_4").Position, kMm, "a hump radius sphere on its chain joint");
            Assert.AreEqual(2f * m.Get("HUMP_RADII")[4], m.Handle("HUMP_RADII_4").Scale.x, 1e-5f);
        }

        // The gizmo's skeleton: the rest pose ticked twice standing - the wing fingers posed (an unticked sim has none),
        // the feet still on their rest points, the body where the rest pose has it.
        [Test]
        public void PosedPreview_HasTheFingers_AndStaysOnTheRestPose()
        {
            VesperTunerModel m = Model();
            CreatureSim p = m.PosedPreview();
            int wings = 0;
            foreach (IPartRuntime r in p.PartRuntimes) if (r is DigitWingRuntime w) { wings++; Assert.IsTrue(w.Posed, "fingers posed"); }
            Assert.AreEqual(2, wings);
            for (int l = 0; l < p.Legs.Length; l++) Near(m.Rest.LegRestPoint(l), p.Legs[l].foot, 0.02f, "foot " + l);
            for (int i = 0; i < p.Joints.Length; i++) Near(m.Rest.Joints[i], p.Joints[i], 0.02f, "joint " + i);
        }

        // ------------------------------------------------------------ drag -> Collect -> apply to a copy

        [Test]
        public void SpineKey_DraggedUp_CollectsItsHeight_AndTheCopyStandsThere()
        {
            VesperTunerModel m = Model();
            float h0 = m.Get("PROFILE_7_HEIGHT")[0];
            Vector3 h = m.Handle("PROFILE_7").Position + new Vector3(0f, 0.03f, 0f);
            m.MoveHandle("PROFILE_7", h, m.Handle("PROFILE_7").Scale);
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "PROFILE_7_HEIGHT" }, c.Keys);
            Assert.AreEqual(h0 + 0.03f, c["PROFILE_7_HEIGHT"][0], 1e-4f);
            CreatureSim sim = RestOf(m);
            Assert.AreEqual(h.y, sim.Joints[12].y, kMm, "joint 12 (the key's) stands at the dragged height");
            Assert.AreEqual(h.y, m.Handle("PROFILE_7").Position.y, kMm, "the handle stays where it was dropped");
        }

        [Test]
        public void ArmSocket_Dragged_CollectsTheOffset_AndTheCopysShoulderIsThere()
        {
            VesperTunerModel m = Model();
            Vector3 h = m.Handle("ARM_SOCKET").Position + new Vector3(0.02f, -0.015f, 0.01f);
            m.MoveHandle("ARM_SOCKET", h, Vector3.one);
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "ARM_SOCKET_X", "ARM_SOCKET_Y", "ARM_SOCKET_Z" }, c.Keys);
            CreatureSim sim = RestOf(m);
            Near(h, sim.Legs[m.LegIndex("arm.R")].shoulder, kMm, "the right shoulder");
            // the left one mirrored
            Vector3 l = sim.Legs[m.LegIndex("arm.L")].shoulder;
            Assert.AreEqual(-h.x, l.x, kMm); Assert.AreEqual(h.y, l.y, kMm); Assert.AreEqual(h.z, l.z, kMm);
            // the wing's glide wrist moves with its socket (Vesper.py: restTip = socket + WING_WRIST)
            Assert.IsFalse(c.ContainsKey("WING_WRIST"));
            DigitWing wing = null;
            foreach (CreaturePart p in m.BuildSpecies().parts) if (p is DigitWing w) wing = w;
            Vector3 socket = new Vector3(c["ARM_SOCKET_X"][0], c["ARM_SOCKET_Y"][0], c["ARM_SOCKET_Z"][0]);
            Near(socket + new Vector3(0.5f, 0.04f, 0.04f), wing.spec.restTip, 1e-5f, "the wing's restTip");
        }

        [Test]
        public void KnuckleRest_Dragged_CollectsTheRestOffset_AndTheCopyRestsThere()
        {
            VesperTunerModel m = Model();
            Vector3 h = m.Handle("ARM_REST").Position + new Vector3(0.03f, 0.2f, 0.05f);   // y: the rest is on the ground
            m.MoveHandle("ARM_REST", h, Vector3.one);
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "ARM_REST_X", "ARM_REST_Z" }, c.Keys);
            CreatureSim sim = RestOf(m);
            Near(new Vector3(h.x, 0f, h.z), sim.LegRestPoint(m.LegIndex("arm.R")), kMm, "the knuckles' rest");
            Assert.AreEqual(0f, m.Handle("ARM_REST").Position.y, kMm, "the handle snaps to the ground");
        }

        [Test]
        public void HindFoot_Dragged_TheCopyRestsThere_AndTheToesFollowTheSocket()
        {
            VesperTunerModel m = Model();
            Vector3 f = m.Handle("HIND_REST").Position + new Vector3(-0.02f, 0f, 0.04f);
            m.MoveHandle("HIND_REST", f, Vector3.one);
            Vector3 s = m.Handle("HIND_SOCKET").Position + new Vector3(0.01f, 0.02f, 0f);
            m.MoveHandle("HIND_SOCKET", s, Vector3.one);
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "HIND_REST", "HIND_SOCKET" }, c.Keys);
            CreatureSim sim = RestOf(m);
            Near(new Vector3(f.x, 0f, f.z), sim.LegRestPoint(m.LegIndex("hind.R")), kMm, "the foot's rest");
            Near(s, sim.Legs[m.LegIndex("hind.R")].shoulder, kMm, "the hip socket");
            var parts = new List<CreaturePart>(); var modules = new List<CreatureModule>();
            VesperTunables.CopyInto(Asset(), parts, modules);
            VesperTunables.Apply(parts, modules, m.Values);
            DrakeToes toes = null; DrakeLeg hind = null;
            foreach (CreaturePart p in parts) { if (p is DrakeToes t) toes = t; if (p is DrakeLeg d) hind = d; }
            Assert.AreEqual(hind.at.joint, toes.at.joint);
            Near(hind.at.offset, toes.at.offset, 1e-6f, "the toes' socket is the leg's");
        }

        [Test]
        public void PouchEnd_Dragged_CollectsTheEndOffset_AndTheCopysChainEndsThere()
        {
            VesperTunerModel m = Model();
            Vector3 h = m.Handle("POUCH_END_OFFSET").Position + new Vector3(0f, -0.02f, 0.015f);
            m.MoveHandle("POUCH_END_OFFSET", h, Vector3.one);
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "POUCH_END_OFFSET" }, c.Keys);
            CreatureSim sim = RestOf(m);
            AttachedChainRuntime pouch = Chain(sim, "pouch");
            Near(h, pouch.X[pouch.JointCount - 1], kMm, "the pouch's end");
        }

        [Test]
        public void HumpStart_Dragged_TheCopysChainStartsThere()
        {
            VesperTunerModel m = Model();
            Vector3 h = m.Handle("HUMP_START").Position + new Vector3(0f, 0.02f, -0.03f);
            m.MoveHandle("HUMP_START", h, Vector3.one);
            AttachedChainRuntime hump = Chain(RestOf(m), "hump");
            Near(h, hump.X[0], kMm, "the hump's front end");
        }

        [Test]
        public void HumpRadius_Scaled_CollectsTheRadius_AndTheCopyHasIt()
        {
            VesperTunerModel m = Model();
            m.MoveHandle("HUMP_RADII_4", m.Handle("HUMP_RADII_4").Position, Vector3.one * (2f * 0.06f));
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "HUMP_RADII" }, c.Keys);
            Assert.AreEqual(0.06f, c["HUMP_RADII"][4], 1e-5f);
            Assert.AreEqual(0.05f, c["HUMP_RADII"][3], 1e-6f, "the others kept");
            AttachedChainRuntime hump = Chain(RestOf(m), "hump");
            Assert.AreEqual(0.06f, hump.Radius(4), 1e-5f);
        }

        [Test]
        public void SpineKey_Scaled_CollectsItsHalfWidthAndHeight()
        {
            VesperTunerModel m = Model();
            m.MoveHandle("PROFILE_5", m.Handle("PROFILE_5").Position, new Vector3(0.3f, 0.32f, 0.3f));
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "PROFILE_5_HALF_WIDTH", "PROFILE_5_HALF_HEIGHT" }, c.Keys);
            Assert.AreEqual(0.15f, c["PROFILE_5_HALF_WIDTH"][0], 1e-5f);
            Assert.AreEqual(0.16f, c["PROFILE_5_HALF_HEIGHT"][0], 1e-5f);
            CreatureSpecies sp = m.BuildSpecies();
            Assert.AreEqual(0.15f, sp.Compiled.Runtime.joints[11].halfWidth, 1e-4f, "joint 11 = the shoulder key's joint");
        }

        // ------------------------------------------------------------ the skin (skin task 4)

        // A muscle mass's handle sits at its bone + offset (the renderer's bone on the posed preview) with the scale of its
        // diameters; dragged and scaled, it collects MASS_<M>_OFFSET / _RADII, and the copy's mass lands there.
        [Test]
        public void MuscleMass_Dragged_CollectsOffsetAndRadii_AndTheCopysMassIsThere()
        {
            VesperTunerModel m = Model();
            TunerHandle th = m.Handle("MASS_THIGH");
            Vector3 h = th.Position + new Vector3(0.02f, -0.01f, 0.015f);
            Vector3 sc = th.Scale + new Vector3(0.02f, 0.01f, 0.03f);
            m.MoveHandle("MASS_THIGH", h, sc);
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "MASS_THIGH_OFFSET", "MASS_THIGH_RADII" }, c.Keys);
            Near(0.5f * sc, new Vector3(c["MASS_THIGH_RADII"][0], c["MASS_THIGH_RADII"][1], c["MASS_THIGH_RADII"][2]), 1e-4f, "the radii");
            // the copy, rebuilt: its mass's centre on the renderer's posed bone is where the handle was dropped
            var m2 = new VesperTunerModel(Asset());
            m2.SetAll(new Dictionary<string, float[]>(m.Changed()));
            Near(h, m2.Handle("MASS_THIGH").Position, kMm, "the thigh mass's centre");
            m2.Dispose();
        }

        // The skin rebakes on a skin tunable: SKIN_INFLATE and a muscle mass each change the baked (posed) mesh's hash;
        // the same values bake the same mesh.
        [Test]
        public void Tuner_SkinTunable_RebakesMesh()
        {
            VesperTunerModel m = Model();
            VesperTunerModel.SkinPreview a = m.BakeSkin();
            Assert.IsNotNull(a, "the tuned copy has a skin");
            Assert.Greater(a.Pos.Length, 20000);
            VesperTunerModel.SkinPreview a2 = m.BakeSkin();
            Assert.AreEqual(a.Hash, a2.Hash, "the same values: the same mesh");
            m.Set("SKIN_INFLATE", new[] { m.Get("SKIN_INFLATE")[0] + 0.01f });
            VesperTunerModel.SkinPreview b = m.BakeSkin();
            Assert.AreNotEqual(a.Hash, b.Hash, "SKIN_INFLATE rebakes the skin");
            float[] r = m.Get("MASS_SHOULDER_RADII");
            m.Set("MASS_SHOULDER_RADII", new[] { r[0] + 0.02f, r[1], r[2] });
            VesperTunerModel.SkinPreview c = m.BakeSkin();
            Assert.AreNotEqual(b.Hash, c.Hash, "a muscle mass rebakes the skin");
            TestContext.Out.WriteLine($"skin preview: {a.Pos.Length} verts; bakes {a.BakeMs:F0} ms (first), {a2.BakeMs:F0} ms (skin mesh cached), {b.BakeMs:F0} / {c.BakeMs:F0} ms (rebaked)");
            m.Dispose();
        }

        // A handle moved by less than the snap (a click, a float round trip) changes nothing.
        [Test]
        public void Handle_NudgedBelowTheSnap_ChangesNothing()
        {
            VesperTunerModel m = Model();
            foreach (TunerHandle h in m.Handles) m.MoveHandle(h.Id, h.Position + new Vector3(2e-6f, -2e-6f, 2e-6f), h.Scale);
            Assert.AreEqual(0, VesperTuner.Collect(m, null).Count);
        }

        // ------------------------------------------------------------ re-attaching, sliders

        [Test]
        public void Reattach_ChangesTheAtJoint_AndTheStartHandleFollows()
        {
            VesperTunerModel m = Model();
            int was = Mathf.RoundToInt(m.Get("POUCH_JOINT")[0]), to = was + 1;
            Vector3 offset = Part<CreaturePart>("pouch").at.offset;
            m.Set("POUCH_JOINT", new[] { (float)to });
            Dictionary<string, float[]> c = VesperTuner.Collect(m, null);
            SameKeys(new[] { "POUCH_JOINT" }, c.Keys);
            Assert.AreEqual(to, c["POUCH_JOINT"][0]);
            var parts = new List<CreaturePart>(); var modules = new List<CreatureModule>();
            VesperTunables.CopyInto(Asset(), parts, modules);
            VesperTunables.Apply(parts, modules, m.Values);
            foreach (CreaturePart p in parts) if (p.id == "pouch") Assert.AreEqual(to, p.at.joint);
            // the start point now rides the new joint with the same offset
            CreatureSim sim = m.Rest;
            Vector3 want = sim.Joints[to] + sim.Rotations[to] * offset;
            Near(want, m.Handle("POUCH_START").Position, kMm, "the pouch start on its new joint");
            Assert.AreEqual(was, VesperTunables.Read(Asset().parts, Asset().modules)["POUCH_JOINT"][0], "the asset is untouched");
        }

        [Test]
        public void Reattach_TheArm_TakesTheWingAlong()
        {
            VesperTunerModel m = Model();
            m.Set("ARM_JOINT", new[] { 12f });
            var parts = new List<CreaturePart>(); var modules = new List<CreatureModule>();
            VesperTunables.CopyInto(Asset(), parts, modules);
            VesperTunables.Apply(parts, modules, m.Values);
            foreach (CreaturePart p in parts) if (p.id == "arm" || p.id == "wing") Assert.AreEqual(12, p.at.joint, p.id);
            Assert.IsNull(m.BuildSpecies().Compiled.Error);
        }

        [Test]
        public void Slider_SetsTheCopysField_NotTheAssets()
        {
            VesperTunerModel m = Model();
            float stiff = m.Get("POUCH_AIR_STIFF")[0], fold0 = m.Get("FINGER_FOLD")[0];   // the asset's (the tuck: 170, not 130)
            m.Set("POUCH_AIR_STIFF", new[] { stiff + 1f });
            m.Set("FLY_CRUISE_SPEED", new[] { 3.5f });
            m.Set("FINGER_FOLD", new[] { 128f, 131f, 134f, 137f });
            CreatureSpecies sp = m.BuildSpecies();
            Assert.AreEqual(3.5f, sp.Compiled.Runtime.flight.cruiseSpeed, 1e-6f);
            Dictionary<string, float[]> back = VesperTunables.Read(sp.parts, sp.modules);
            Assert.AreEqual(stiff + 1f, back["POUCH_AIR_STIFF"][0], 1e-6f);
            Assert.AreEqual(128f, back["FINGER_FOLD"][0], 1e-6f);
            Dictionary<string, float[]> asset = VesperTunables.Read(Asset().parts, Asset().modules);
            Assert.AreEqual(stiff, asset["POUCH_AIR_STIFF"][0], 1e-6f);
            Assert.AreEqual(3f, asset["FLY_CRUISE_SPEED"][0], 1e-6f);
            Assert.AreEqual(fold0, asset["FINGER_FOLD"][0], 1e-6f);
        }

        // ------------------------------------------------------------ the JSON, the merge, the diff

        [Test]
        public void Collect_KeepsEarlierTuning_AndUpdatesIt()
        {
            VesperTunerModel m = Model();
            float slack = m.Get("KEEL_SLACK")[0];
            m.Set("HUMP_HZ", new[] { 9f });
            var earlier = new Dictionary<string, float[]> { { "HUMP_HZ", new[] { 10f } }, { "KEEL_SLACK", new[] { slack + 0.1f } } };
            Dictionary<string, float[]> c = VesperTuner.Collect(m, earlier);
            Assert.AreEqual(9f, c["HUMP_HZ"][0], "the model's value wins");
            Assert.AreEqual(slack, c["KEEL_SLACK"][0], 1e-6f, "an earlier tuned name keeps the model's current value (the asset was built with it)");
        }

        [Test]
        public void Json_RoundTrips_InTableOrder_WithWholeJoints()
        {
            var d = new Dictionary<string, float[]>
            {
                { "POUCH_END_OFFSET", new[] { 0f, -0.05f, 0.01f } }, { "POUCH_JOINT", new[] { 2f } }, { "ARM_SOCKET_X", new[] { 0.17f } },
            };
            string json = VesperTuner.ToJson(d);
            StringAssert.Contains("\"POUCH_JOINT\": 2,", json);
            StringAssert.Contains("\"ARM_SOCKET_X\": 0.17,", json);
            StringAssert.Contains("\"POUCH_END_OFFSET\": [0, -0.05, 0.01]", json);
            Assert.Less(json.IndexOf("ARM_SOCKET_X"), json.IndexOf("POUCH_JOINT"), "table order (Vesper.py's)");
            Dictionary<string, float[]> back = VesperTuner.ParseJson(json);
            Assert.AreEqual(3, back.Count);
            Assert.AreEqual(3, back["POUCH_END_OFFSET"].Length);
            Assert.AreEqual(0f, back["POUCH_END_OFFSET"][0]); Assert.AreEqual(-0.05f, back["POUCH_END_OFFSET"][1]); Assert.AreEqual(0.01f, back["POUCH_END_OFFSET"][2]);
            Assert.AreEqual(0.17f, back["ARM_SOCKET_X"][0]);
            Assert.AreEqual(0, VesperTuner.ParseJson("{}").Count);
            Assert.AreEqual(0, VesperTuner.ParseJson(" { } ").Count);
        }

        [Test]
        public void Diff_ListsOldToNew_PerChangedTunable()
        {
            var a = new Dictionary<string, float[]> { { "HUMP_HZ", new[] { 8f } }, { "KEEL_HZ", new[] { 40f } }, { "POUCH_START", new[] { 0f, -0.03f, 0.01f } } };
            var b = new Dictionary<string, float[]> { { "HUMP_HZ", new[] { 9.5f } }, { "KEEL_HZ", new[] { 40f } }, { "POUCH_START", new[] { 0f, -0.04f, 0.01f } } };
            List<string> lines = VesperTuner.Diff(a, b);
            Assert.AreEqual(2, lines.Count);
            Assert.AreEqual("HUMP_HZ: 8 → 9.5", lines[0]);
            Assert.AreEqual("POUCH_START: [0, -0.03, 0.01] → [0, -0.04, 0.01]", lines[1]);
        }

        // ------------------------------------------------------------ play mode: the store keeps the values

        sealed class MemoryBackend : IVesperTunerBackend
        {
            public readonly Dictionary<string, string> d = new Dictionary<string, string>();
            public string Get(string key) => d.TryGetValue(key, out string v) ? v : null;
            public void Set(string key, string value) { if (value == null) d.Remove(key); else d[key] = value; }
        }

        [Test]
        public void Store_PlayModeValues_SurviveTheEndOfPlayMode()
        {
            var backend = new MemoryBackend();
            // in play mode: sliders and a drag, each kept
            VesperTunerModel play = Model();
            float h0 = play.Get("PROFILE_7_HEIGHT")[0], stiff = play.Get("POUCH_AIR_STIFF")[0] + 1f;
            var store = new VesperTunerStore(backend);
            play.Set("POUCH_AIR_STIFF", new[] { stiff });
            store.Keep(play);
            play.MoveHandle("PROFILE_7", play.Handle("PROFILE_7").Position + new Vector3(0f, 0.02f, 0f), play.Handle("PROFILE_7").Scale);
            store.Keep(play);
            // play mode ends (a domain reload: new objects, the same backend); the edit-mode tuner restores them
            VesperTunerModel edit = Model();
            Assert.IsTrue(new VesperTunerStore(backend).Restore(edit));
            Dictionary<string, float[]> c = VesperTuner.Collect(edit, null);
            SameKeys(new[] { "POUCH_AIR_STIFF", "PROFILE_7_HEIGHT" }, c.Keys);
            Assert.AreEqual(stiff, c["POUCH_AIR_STIFF"][0]);
            Assert.AreEqual(h0 + 0.02f, c["PROFILE_7_HEIGHT"][0], 1e-4f);
            Assert.AreEqual(h0 + 0.02f, edit.Handle("PROFILE_7").Position.y, kMm, "the rig shows them");
        }

        [Test]
        public void Store_Cleared_RestoresNothing_AndAStaleNameIsSkipped()
        {
            var backend = new MemoryBackend();
            var store = new VesperTunerStore(backend);
            VesperTunerModel m = Model();
            m.Set("HUMP_HZ", new[] { 9f });
            store.Keep(m);
            store.Clear();
            Assert.IsFalse(store.Restore(Model()));
            backend.Set(VesperTunerStore.kKey, "{\"NOT_A_TUNABLE\": 1, \"HUMP_HZ\": 9.5}");
            VesperTunerModel r = Model();
            Assert.IsTrue(store.Restore(r));
            Assert.AreEqual(9.5f, r.Get("HUMP_HZ")[0]);
        }

        // Values kept against one Vesper.asset are dropped when the asset's values differ (regenerated, a branch switch).
        [Test]
        public void Store_KeptAgainstAnotherAsset_IsDropped()
        {
            var backend = new MemoryBackend();
            var store = new VesperTunerStore(backend);
            VesperTunerModel m = Model();
            m.Set("HUMP_HZ", new[] { 9f });
            store.Keep(m);
            VesperTunerModel other = Model();
            other.Set("KEEL_SLACK", new[] { 1.3f });
            VesperTunerModel regenerated = new VesperTunerModel(other.BuildSpecies());   // an asset with other values
            Assert.IsFalse(store.Restore(regenerated));
            Assert.AreEqual(8f, regenerated.Get("HUMP_HZ")[0], "the stale value is not applied");
            Assert.IsFalse(store.HasValues, "and dropped");
        }

#if !CREATURE_HARNESS
        // The Editor's backend (SessionState: survives domain reloads, not an Editor restart).
        [Test]
        public void Store_SessionStateBackend_KeepsAndClears()
        {
            var store = new VesperTunerStore(new SessionStateBackend());
            VesperTunerModel m = Model();
            m.Set("KEEL_HZ", new[] { 35f });
            try
            {
                store.Keep(m);
                VesperTunerModel r = Model();
                Assert.IsTrue(new VesperTunerStore(new SessionStateBackend()).Restore(r));
                Assert.AreEqual(35f, r.Get("KEEL_HZ")[0]);
            }
            finally { store.Clear(); }
            Assert.IsFalse(store.Restore(Model()));
        }
#endif

        static AttachedChainRuntime Chain(CreatureSim sim, string id)
        {
            foreach (IPartRuntime r in sim.PartRuntimes) if (r is AttachedChainRuntime c && c.Part.id == id) return c;
            Assert.Fail("no chain " + id);
            return null;
        }
    }
}
