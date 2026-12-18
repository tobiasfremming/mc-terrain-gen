using System.Collections.Generic;
using CreatureKit;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Creature pipeline step 1, task 2: SectionSpine - a chain body with per-joint symmetric polar sections and its own
    // segment lengths (ISegmentedSpine).
    public class CreatureSectionSpineTests
    {
        static SectionSpine Fixture(int n = 3, int a = 5)
        {
            var radii = new float[n * a];
            for (int j = 0; j < n; j++) for (int i = 0; i < a; i++) radii[j * a + i] = 0.04f + 0.01f * j + 0.002f * i;
            var seg = new float[n - 1];
            for (int i = 0; i < seg.Length; i++) seg[i] = 0.08f + 0.02f * i;
            return new SectionSpine
            {
                id = "body", jointCount = n, sectionAngles = a, sectionRadii = radii, segmentLengths = seg,
                clearance = new float[n], bendLimitDeg = new float[n], sectionCentreY = new float[n],
            };
        }

        static string Validate(SectionSpine s) => s.Validate(new SpeciesCtx(new List<CreaturePart> { s }, new List<CreatureModule>(), s.jointCount, false));

        [Test] public void Validate_RejectsBadArrays()
        {
            Assert.IsNull(Validate(Fixture()));
            var s = Fixture(); s.sectionRadii = new float[14]; Assert.IsNotNull(Validate(s), "radii length");
            s = Fixture(); s.sectionRadii[4] = 0f; Assert.IsNotNull(Validate(s), "radius <= 0");
            s = Fixture(); s.segmentLengths = new float[3]; Assert.IsNotNull(Validate(s), "segment count");
            s = Fixture(); s.sectionAngles = 4; s.sectionRadii = new float[12]; for (int i = 0; i < 12; i++) s.sectionRadii[i] = 0.05f; Assert.IsNotNull(Validate(s), "angles < 5");
        }

        [Test] public void SectionPoint_IsMirrorSymmetric()
        {
            SectionSpine s = Fixture(4, 7);
            for (int j = 0; j < 4; j++) for (int i = 0; i < 7; i++)
            {
                Vector3 r = s.SectionPoint(j, i, 1), l = s.SectionPoint(j, i, -1);
                Assert.AreEqual(r.x, -l.x, 1e-6f); Assert.AreEqual(r.y, l.y, 1e-6f); Assert.AreEqual(0f, r.z);
            }
        }

        [Test] public void BuildJoints_HalfExtentsFromSections()
        {
            // 3 joints, 5 angles (t = 0, 45, 90, 135, 180 deg); joint 1 is centred 0.1 up
            var s = Fixture();
            s.sectionRadii = new float[] { 0.1f, 0.1f, 0.1f, 0.1f, 0.1f,   0.2f, 0.2f, 0.3f, 0.2f, 0.2f,   0.05f, 0.05f, 0.05f, 0.05f, 0.05f };
            s.sectionCentreY = new float[] { 0f, 0.1f, 0f };
            SpineJoint[] j = s.BuildJoints();
            Assert.AreEqual(0.1f, j[0].halfWidth, 1e-5f); Assert.AreEqual(0.1f, j[0].halfHeight, 1e-5f);
            Assert.AreEqual(0.3f, j[1].halfWidth, 1e-5f);
            Assert.AreEqual(0.5f * ((0.1f + 0.2f) - (0.1f - 0.2f)), j[1].halfHeight, 1e-5f);
            Assert.AreEqual(0.05f, j[2].halfWidth, 1e-5f); Assert.IsFalse(j[2].rigid);
        }

        [Test] public void Compile_ChainUsesSegmentLengths()
        {
            SectionSpine s = Fixture(5, 5);
            CreatureSpecies sp = FlowKit.Build("SectionSpineFixture", 1f,
                new List<CreaturePart> { s, CreatureKitComposeTests.TwoEyes() },
                new List<CreatureModule> { new SkeletonOnly(), new Walk { speed = 0.5f, turnRateDeg = 160f, accel = 2f } });
            Assert.IsNotNull(sp.segmentLengths); Assert.AreEqual(s.segmentLengths.Length, sp.segmentLengths.Length); for (int i = 0; i < s.segmentLengths.Length; i++) Assert.AreEqual(s.segmentLengths[i], sp.segmentLengths[i], 1e-6f, "segment " + i);
            CreatureSim sim = FlowKit.Sim(sp, 1f, 5);
            for (int t = 0; t < 600; t++)
            {
                sim.Tick(FlowKit.kDt, new Vector3(2f * Mathf.Sin(t * 0.01f), 0f, 3f));
                for (int i = 0; i < s.segmentLengths.Length; i++)
                    Assert.AreEqual(s.segmentLengths[i], Vector3.Distance(sim.Joints[i], sim.Joints[i + 1]), 1e-4f, $"tick {t} segment {i}");
            }
        }

        // (step 2, the skin) The Wingwalker's body loft passes exactly through its sections and is a closed surface: in the bind
        // pose every joint's 2A - 2 outline points (SectionPoint, both halves) are body vertices rigid to that joint within
        // 1 mm, and every body vertex rigid to it in its section plane lies on one; welded, every body edge is shared by exactly
        // two triangles running it in opposite directions (no open edge, consistent winding), and the enclosed volume is
        // positive (outward).
        [Test] public void Mesh_LoftsThroughTheSections_AndIsClosed()
        {
            CreatureSpecies sp = CreatureKitAssets.Load("Wingwalker");
            Assert.IsNotNull(sp, "Config/Creatures/Wingwalker.asset");
            SectionSpine body = null;
            foreach (CreaturePart p in KitView.Parts(sp.Compiled.Runtime)) if (p is SectionSpine x) body = x;
            Assert.IsNotNull(body, "a SectionSpine body");
            // (the exact sections are the plain loft's promise: the bend-safe loft turns and eases its rings at bends -
            // BendSafeLoft_* below. Checked with it off; the closed surface with it as the asset has it, further down)
            // (and without the crests of the chains the loft wraps, AttachedChain.webWrap: they raise the sections at the chain)
            bool safe = body.bendSafeLoft;
            body.bendSafeLoft = false;
            var wraps = new List<AttachedChain>();
            foreach (CreaturePart p in KitView.Parts(sp.Compiled.Runtime)) if (p is AttachedChain ch && ch.webWrap) { wraps.Add(ch); ch.webWrap = false; }
            Mesh mesh;
            try { mesh = PartMeshEmitter.Build(sp); } finally { body.bendSafeLoft = safe; foreach (AttachedChain ch in wraps) ch.webWrap = true; }
            Vector3[] v = mesh.vertices; int[] tri = mesh.triangles;
            var uv1 = new List<Vector2>(); var uv2 = new List<Vector4>();
            mesh.GetUVs(1, uv1); mesh.GetUVs(2, uv2);
            Object.DestroyImmediate(mesh);
            Matrix4x4[] bones = CreatureRestPose.BoneWorld(sp);
            int A = body.sectionAngles, M = 2 * A - 2;
            const float kTol = 1e-3f;
            for (int j = 0; j < body.jointCount; j++)
            {
                Vector3 o = bones[j].GetColumn(3);
                Quaternion inv = Quaternion.Inverse(bones[j].rotation);
                var ring = new List<Vector3>();
                for (int i = 0; i < v.Length; i++)
                {
                    if (uv1[i].x != PartMeshEmitter.PartBody || uv2[i].x != j || uv2[i].z != 1f) continue;
                    Vector3 l = inv * (v[i] - o);
                    if (Mathf.Abs(l.z) < 1e-4f) ring.Add(l);
                }
                Assert.GreaterOrEqual(ring.Count, M, $"joint {j}: its ring");
                var outline = new List<Vector3>();
                for (int k = 0; k < M; k++) { int ii = body.RingIndex(k, out int side); outline.Add(body.SectionPoint(j, ii, side)); }
                foreach (Vector3 q in outline)
                {
                    float best = float.MaxValue; foreach (Vector3 r in ring) best = Mathf.Min(best, (r - q).magnitude);
                    Assert.Less(best, kTol, $"joint {j}: outline point {q} has no ring vertex within 1 mm ({best * 1000f:F3} mm)");
                }
                foreach (Vector3 r in ring)
                {
                    float best = float.MaxValue; foreach (Vector3 q in outline) best = Mathf.Min(best, (r - q).magnitude);
                    Assert.Less(best, kTol, $"joint {j}: ring vertex {r} is off the outline ({best * 1000f:F3} mm)");
                }
            }

            // closed: the body's triangles, vertices welded by position (the asset's loft)
            mesh = PartMeshEmitter.Build(sp);
            v = mesh.vertices; tri = mesh.triangles; mesh.GetUVs(1, uv1);
            Object.DestroyImmediate(mesh);
            var id = new Dictionary<(int, int, int), int>();
            int Weld(int i) { var key = (Mathf.RoundToInt(v[i].x * 1e5f), Mathf.RoundToInt(v[i].y * 1e5f), Mathf.RoundToInt(v[i].z * 1e5f)); if (!id.TryGetValue(key, out int w)) { w = id.Count; id[key] = w; } return w; }
            var edges = new Dictionary<long, int>();
            double volume = 0.0;
            int tris = 0;
            for (int t = 0; t < tri.Length; t += 3)
            {
                int a = tri[t], b = tri[t + 1], c = tri[t + 2];
                if (uv1[a].x != PartMeshEmitter.PartBody || uv1[b].x != PartMeshEmitter.PartBody || uv1[c].x != PartMeshEmitter.PartBody) continue;
                tris++;
                volume += Vector3.Dot(v[a], Vector3.Cross(v[b], v[c])) / 6.0;
                int[] w = { Weld(a), Weld(b), Weld(c) };
                for (int e = 0; e < 3; e++)
                {
                    long key = ((long)w[e] << 32) | (uint)w[(e + 1) % 3];
                    edges.TryGetValue(key, out int n); edges[key] = n + 1;
                }
            }
            Assert.Greater(tris, 0, "body triangles");
            int open = 0, twice = 0;
            foreach (KeyValuePair<long, int> e in edges)
            {
                long rev = ((e.Key & 0xffffffffL) << 32) | (e.Key >> 32);
                if (e.Value > 1) twice++;
                if (!edges.ContainsKey(rev)) open++;
            }
            Assert.AreEqual(0, open, "open (or inconsistently wound) body edges");
            Assert.AreEqual(0, twice, "body edges run twice in one direction");
            Assert.Greater(volume, 0.0, "outward winding (positive enclosed volume)");
        }

        // ---- bendSafeLoft (2026-10-30): the loft that survives strong bends (the Wingwalker's hump / neck S bound at the stance)

        // LoftSkin: off = SpineBody.SegmentSkin; on = each joint's bend centred on it (a joint ring half and half, linear,
        // continuous across the joints, rigid to the last joint past the middle of the last segment).
        [Test] public void BendSafeLoft_SkinCentredOnTheJoints()
        {
            SectionSpine s = Fixture(4, 5);
            for (int j = 0; j < 3; j++) for (int k = 0; k <= 4; k++) { float f = k / 4f; Assert.AreEqual(PartMeshEmitter.Blend(j, j + 1, f * f * (3f - 2f * f)), s.LoftSkin(j, f), "off: the segment skin (smoothstep)"); }
            s.bendSafeLoft = true;
            Assert.AreEqual(PartMeshEmitter.Blend(1, 2, 0.5f), s.LoftSkin(1, 0f), "a joint ring: half and half");
            { Vector4 m = s.LoftSkin(1, 0.5f); Assert.AreEqual(2f, m.x, "mid-segment: the segment's bone"); Assert.AreEqual(1f, m.z, "... alone"); }
            Assert.AreEqual(PartMeshEmitter.Blend(2, 3, 0.25f), s.LoftSkin(1, 0.75f), "linear");
            for (int j = 0; j + 1 < 3; j++) Assert.AreEqual(s.LoftSkin(j + 1, 0f), s.LoftSkin(j, 1f), "continuous at joint " + (j + 1));
            Assert.AreEqual(PartMeshEmitter.Rigid(3), s.LoftSkin(2, 0.75f), "the last segment's back half: the last joint");
            s.bendKeep = 1f; Assert.IsNotNull(Validate(s), "bendKeep > 0.9");
        }

        // sideLimitDeg: the walking chain's sideways limit, its own when given (else the bend limit).
        [Test] public void SideLimit_OwnWhenGiven()
        {
            SectionSpine s = Fixture(3, 5);
            s.bendLimitDeg = new[] { 30f, 30f, 30f };
            Assert.AreEqual(30f, s.BuildJoints()[1].SideLimitDeg, "none: the bend limit");
            s.sideLimitDeg = new[] { 10f, 12f, 14f };
            Assert.IsNull(Validate(s));
            Assert.AreEqual(12f, s.BuildJoints()[1].SideLimitDeg); Assert.AreEqual(30f, s.BuildJoints()[1].bendLimitDeg);
            s.sideLimitDeg = new[] { 10f }; Assert.IsNotNull(Validate(s), "count");
        }

        // The Wingwalker with its bend handling (bendSafeLoft, sideLimitDeg, FlightSpec.airTrunkStance / airStanceNarrow /
        // launchNeckBySegment): the body loft (part body, spine bones) never inverts against its bind - the kit's tight
        // circle, standing, walking, flying (launch + air). RED: all of it off folds the loft.
        [Test] public void BendSafeLoft_Wingwalker_LoftNeverInverts()
        {
            CreatureSpecies sp = CreatureKitAssets.Load("Wingwalker");
            Assert.IsTrue(Body(sp).bendSafeLoft, "the asset has the bend-safe loft on");
            string on = LoftInversions(sp);
            TestContext.Out.WriteLine("on:  " + on);
            Assert.AreEqual("circle 0, stand 0, walk 0, fly 0", on);
        }

        [Test] public void BendSafeLoft_Wingwalker_Red_OffFolds()
        {
            CreatureSpecies sp = CreatureKitAssets.Load("Wingwalker");
            SectionSpine body = Body(sp);
            var keepJ = (SpineJoint[])sp.joints.Clone();
            FlightSpec f = sp.flight;
            float ts = f.airTrunkStance; bool nw = f.airStanceNarrow, nb = f.launchNeckBySegment;
            try
            {
                body.bendSafeLoft = false; f.airTrunkStance = 0f; f.airStanceNarrow = false; f.launchNeckBySegment = false;
                for (int j = 0; j < sp.joints.Length; j++) sp.joints[j].sideLimitDeg = 0f;
                string off = LoftInversions(sp);
                TestContext.Out.WriteLine("off: " + off);
                Assert.AreNotEqual("circle 0, stand 0, walk 0, fly 0", off, "the bend handling off: the loft folds");
            }
            finally
            {
                body.bendSafeLoft = true; f.airTrunkStance = ts; f.airStanceNarrow = nw; f.launchNeckBySegment = nb;
                System.Array.Copy(keepJ, sp.joints, keepJ.Length);
            }
        }

        static SectionSpine Body(CreatureSpecies sp)
        {
            foreach (CreaturePart p in KitView.Parts(sp)) if (p is SectionSpine x) return x;
            return null;
        }

        // Inverted loft triangles (2-bone skin as the kit's MaxBend; part body, first bone a spine joint), summed over the
        // kit's 5 s tight circle (every 5th tick), 3 s standing, 12 s walking and 25 s flying (command brain; every 3rd tick).
        static string LoftInversions(CreatureSpecies sp)
        {
            Mesh mesh = CreatureKitAssets.BuildMesh(sp);
            Vector3[] v = mesh.vertices; int[] tri = mesh.triangles;
            var uv1 = new List<Vector2>(); var uv2 = new List<Vector4>(); mesh.GetUVs(1, uv1); mesh.GetUVs(2, uv2);
            Object.DestroyImmediate(mesh);
            Matrix4x4[] bind = CreatureRestPose.BindPoses(sp);
            var world = new Matrix4x4[sp.BoneCount]; var skin = new Matrix4x4[sp.BoneCount]; var pos = new Vector3[v.Length];
            int Count(CreatureSim sim)
            {
                sim.WriteBoneWorld(world, 0);
                for (int b = 0; b < skin.Length; b++) skin[b] = world[b] * bind[b];
                for (int i = 0; i < pos.Length; i++) { Vector4 w = uv2[i]; pos[i] = w.z * skin[(int)w.x].MultiplyPoint3x4(v[i]) + w.w * skin[(int)w.y].MultiplyPoint3x4(v[i]); }
                int c = 0;
                for (int k = 0; k < tri.Length; k += 3)
                {
                    int i0 = tri[k], i1 = tri[k + 1], i2 = tri[k + 2];
                    if (uv1[i0].x != PartMeshEmitter.PartBody || uv2[i0].x >= sp.JointCount) continue;
                    Vector3 rest = Vector3.Cross(v[i1] - v[i0], v[i2] - v[i0]);
                    Vector3 now = Vector3.Cross(pos[i1] - pos[i0], pos[i2] - pos[i0]);
                    if (!(Vector3.Dot(now, skin[(int)uv2[i0].x].MultiplyVector(rest)) > 0f)) c++;
                }
                return c;
            }
            int circle = 0;
            {
                float sc = sp.scale, ts = Mathf.Sqrt(sc);
                var sim = new CreatureSim(sp, new FlatGroundProbe(), _ => Vector3.up, Vector3.zero, Vector3.forward, sc, 1);
                Vector3 centre = new Vector3(0f, 0f, 0.25f) * sc;
                for (int t = 0; t < (int)(300 * ts); t++)
                {
                    float a = t / 60f * 3f / ts;
                    sim.Tick(CreatureKitTests.kDt, centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (0.12f * sc));
                    if (t % 5 == 4) circle += Count(sim);
                }
            }
            var n = new int[3];
            CreatureCommand[] cmd = { CreatureCommand.Stand, CreatureCommand.WalkAround, CreatureCommand.Fly };
            float[] secs = { 3f, 12f, 25f };
            for (int m = 0; m < 3; m++)
            {
                var r = new CreatureCommandBrainTests.Rig(sp, null, 1);
                r.brain.Command(cmd[m]);
                int ticks = Mathf.CeilToInt(secs[m] * r.T * 60f);
                for (int t = 0; t < ticks; t++) { r.Tick(); if (t % 3 == 0) n[m] += Count(r.sim); }
            }
            return $"circle {circle}, stand {n[0]}, walk {n[1]}, fly {n[2]}";
        }
    }
}
