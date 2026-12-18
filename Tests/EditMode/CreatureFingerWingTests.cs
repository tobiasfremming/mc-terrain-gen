using System.Collections.Generic;
using CreatureKit;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Creature pipeline step 1, task 3: FingerWing - a wing arm ending in a club on the floor, a thumb claw at the club
    // and four large fingers from the wrist that, folded on the ground, lie straight up along the forearm's line (posed in
    // a frame built from the arm's own points, FingerWing.FoldArmFrame) and spread into the wing in flight. The fixture
    // is a SectionSpine (12 joints) with mirrored Leg2Bone arms carrying a mirrored FingerWing, two hind Leg2Bones, Eyes,
    // SkeletonOnly, Walk and Fly; seed 1. Light testing: one seed, only what the part does.
    public class CreatureFingerWingTests
    {
        const float kDt = 1f / 60f;
        const int kShoulder = 3, kHips = 8, kJoints = 12, kAngles = 5;

        static SectionSpine Body()
        {
            var radii = new float[kJoints * kAngles];
            var seg = new float[kJoints - 1];
            var clear = new float[kJoints];
            var bend = new float[kJoints];
            for (int j = 0; j < kJoints; j++)
            {
                // thick over the shoulders and hips, thinning to the tail
                float r = j <= kHips ? 0.07f : Mathf.Lerp(0.07f, 0.025f, (j - kHips) / (float)(kJoints - 1 - kHips));
                for (int i = 0; i < kAngles; i++) radii[j * kAngles + i] = r * (i == kAngles / 2 ? 1.1f : 1f);
                clear[j] = j <= kHips ? 0.3f : Mathf.Lerp(0.3f, 0.18f, (j - kHips) / (float)(kJoints - 1 - kHips));
                bend[j] = j < 2 ? 10f : 20f;
            }
            for (int i = 0; i < seg.Length; i++) seg[i] = 0.1f;
            return new SectionSpine
            {
                id = "body", jointCount = kJoints, spacing = 0.1f, segmentLengths = seg, clearance = clear, bendLimitDeg = bend,
                rigidHeadJoints = 1, headCapLength = 0.08f, tailTipLength = 0.1f, sectionAngles = kAngles, sectionRadii = radii,
                sectionCentreY = new float[kJoints],
            };
        }

        static Leg2Bone Arm() => new Leg2Bone
        {
            id = "arm", at = new PartSocket(kShoulder, 0, new Vector3(0.08f, 0.02f, 0f)), mirror = true,
            restOffset = new Vector3(0.1f, 0f, 0.12f), upperLength = 0.15f, lowerLength = 0.25f, upperRadius = 0.03f, lowerRadius = 0.02f,
            pole = new Vector3(1f, 0.3f, -0.6f), stepThreshold = 0.14f, stepDuration = 0.3f, stepLift = 0.06f,
        };

        static Leg2Bone Hind() => new Leg2Bone
        {
            id = "hind", at = new PartSocket(kHips, 0, new Vector3(0.08f, -0.03f, 0f)), mirror = true,
            restOffset = new Vector3(0.16f, 0f, 0.02f), upperLength = 0.22f, lowerLength = 0.22f, upperRadius = 0.03f, lowerRadius = 0.02f,
            pole = new Vector3(0.3f, 0.2f, 0.9f), stepThreshold = 0.15f, stepDuration = 0.25f, stepLift = 0.06f,
        };

        internal static FingerWing Wing(float heelLength = 0f, float clubOutward = 0f)
        {
            var f = new FingerWing
            {
                id = "wing", at = new PartSocket(kShoulder, 0, Vector3.zero), mirror = true, arm = "arm",
                fingerLength = 0.8f, foldDir = new Vector3(0.05f, 0f, 1f), foldFanDeg = 2f, clubHeight = 0.1f, clubLeanDeg = 15f,
                thumbLength = 0.06f, thumbSegments = 2, thumbRelaxCurlDeg = 150f, thumbRaise = 0f, heelLength = heelLength, clubOutward = clubOutward,
            };
            f.spec.restTip = new Vector3(0.36f, 0.04f, 0.03f);   // the 0.4 m arm's glide wrist
            return f;
        }

        static Fly FlyModule()
        {
            var f = new Fly();
            FlightSpec s = f.spec;
            s.cruiseSpeed = 3f; s.minSpeed = 2f; s.maxSpeed = 6f; s.kGrip = 0.4f; s.vGripMin = 2.2f; s.kLift = 0.75f;
            s.strokeRateMin = 2.5f; s.strokeRateMax = 6f; s.amplitudeMin = 0.7f; s.glideDemand = 0.1f;
            s.airUndulationDeg = 0f; s.airUndulationHz = 0f; s.tailSag = 0f; s.headStabilise = 0.3f;
            s.launchSpeed = 2.5f; s.flareDistance = 2.2f; s.minAltitude = 1.2f; s.touchdownTogether = true; s.airLevel = 0.8f;
            return f;
        }

        internal static CreatureSpecies Species(string name = "FingerWingFixture", float heelLength = 0f, float clubOutward = 0f)
        {
            var parts = new List<CreaturePart> { Body(), Arm(), Hind(), Wing(heelLength, clubOutward), CreatureKitComposeTests.TwoEyes() };
            var mods = new List<CreatureModule>
            {
                new SkeletonOnly(), new Walk { speed = 0.45f, turnRateDeg = 60f, accel = 1.5f, turnSlowdown = 0.5f }, FlyModule(),
            };
            return FlowKit.Build(name, 1f, parts, mods);
        }

        static FingerWing Part(CreatureSpecies sp)
        {
            foreach (CreaturePart p in KitView.Parts(sp)) if (p is FingerWing f) return f;
            return null;
        }

        static FingerWingRuntime Runtime(CreatureSim sim, int w)
        {
            foreach (IPartRuntime r in sim.PartRuntimes) if (r is FingerWingRuntime f && f.Wing == w) return f;
            return null;
        }

        static Vector3 Ahead(CreatureSim sim) => sim.Joints[0] + sim.Rotations[0] * Vector3.forward * 2f;
        static Vector3 Pos(in Matrix4x4 m) => new Vector3(m.m03, m.m13, m.m23);

        // the folded direction of finger k, recomputed from the arm's points (independent of the runtime's code)
        static Vector3 ExpectedFold(CreatureSpecies sp, CreatureSim sim, Matrix4x4[] bones, FingerWing p, int w, int k)
        {
            int leg = sp.wings[w].leg;
            Vector3 wrist = Pos(bones[sp.LegBone(leg, 2)]), elbow = Pos(bones[sp.LegBone(leg, 1)]);
            Vector3 right = sim.Rotations[sp.legs[leg].attachJoint] * Vector3.right;
            float side = sim.Flight.Wings.Side(w);
            Matrix4x4 f = FingerWing.FoldArmFrame(wrist, elbow, right, 1f);
            Vector3 d = f.MultiplyVector(new Vector3(p.foldDir.x * side, p.foldDir.y, p.foldDir.z)).normalized;
            Vector3 up = ((Vector3)f.GetColumn(1)).normalized;
            return Quaternion.AngleAxis((1.5f - k) * p.foldFanDeg * side, up) * d;
        }

        // ------------------------------------------------------------ folded

        [Test] public void Folded_FingersOnTheForearmLine()
        {
            CreatureSpecies sp = Species();
            Assert.IsNull(sp.Validate());
            FingerWing p = Part(sp);
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            var bones = new Matrix4x4[sp.BoneCount];
            float sc = sim.SizeScale;
            float worstDeg = 0f, worstRoot = 0f, worstLen = 0f;
            int checks = 0;
            void Check(string when)
            {
                sim.WriteBoneWorld(bones, 0);
                for (int w = 0; w < 2; w++)
                {
                    FingerWingRuntime rt = Runtime(sim, w);
                    Assert.IsNotNull(rt, "runtime " + w);
                    Vector3 wrist = Pos(bones[sp.LegBone(sp.wings[w].leg, 2)]);
                    for (int k = 0; k < rt.Fingers; k++)
                    {
                        Vector3 want = ExpectedFold(sp, sim, bones, p, w, k);
                        Vector3 got = (rt.Joint(k, 1) - rt.Joint(k, 0)).normalized;
                        float deg = Vector3.Angle(want, got), root = (rt.Joint(k, 0) - wrist).magnitude;
                        float len = Mathf.Abs((rt.Joint(k, rt.Segments) - wrist).magnitude - p.fingerLength * sc);
                        // the bone itself: at the joint, +Z along the segment
                        Matrix4x4 b = bones[rt.FirstExtraBone + p.FingerBone(k, 0)];
                        Assert.Less((Pos(b) - wrist).magnitude, 1e-4f, $"{when} wing {w} finger {k}: bone at the wrist");
                        Assert.Less(Vector3.Angle(b.GetColumn(2), want), 3f, $"{when} wing {w} finger {k}: bone along the fold");
                        worstDeg = Mathf.Max(worstDeg, deg); worstRoot = Mathf.Max(worstRoot, root); worstLen = Mathf.Max(worstLen, len);
                        Assert.Less(deg, 3f, $"{when} wing {w} finger {k}: {deg:F2} deg off the folded line");
                        Assert.Less(root, 1e-4f, $"{when} wing {w} finger {k}: root {root:F5} m off the wrist");
                        Assert.Less(len, 1e-4f, $"{when} wing {w} finger {k}: tip {len:F5} m off fingerLength x size");
                    }
                }
                checks++;
            }
            for (int t = 0; t < 30; t++) sim.Tick(kDt, sim.Joints[0]);
            Check("standing");
            Vector3 start = sim.Joints[0];
            int n = Mathf.RoundToInt(6f / kDt);
            for (int t = 0; t < n; t++)
            {
                sim.Tick(kDt, Ahead(sim));
                if (t % 10 == 0) Check($"walk tick {t}");
            }
            Assert.AreEqual(FlightMode.Ground, sim.Mode, "walked on the ground");
            TestContext.Out.WriteLine($"{checks} checks; worst {worstDeg:F3} deg, root {worstRoot:E1} m, length {worstLen:E1} m; the head walked {(sim.Joints[0] - start).magnitude:F2} m");
        }

        // fingerRootSpread 1: the roots lie on the heel bone, evenly spaced, finger 0 at the heel's end
        [Test] public void Folded_RootSpread_RootsEvenlyAlongTheHeel()
        {
            const float heel = 0.08f;
            CreatureSpecies sp = Species("FingerWingSpread", heel);
            foreach (CreaturePart cp in KitView.Parts(sp)) if (cp is FingerWing fw) fw.fingerRootSpread = 1f;
            Assert.IsNull(sp.Validate());
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            for (int t = 0; t < 30; t++) sim.Tick(kDt, sim.Joints[0]);
            sim.WriteBoneWorld(new Matrix4x4[sp.BoneCount], 0);
            for (int w = 0; w < 2; w++)
            {
                FingerWingRuntime rt = Runtime(sim, w);
                Vector3 a = rt.ClubTip, b = rt.HeelEnd, ab = b - a;
                Assert.Less((rt.Joint(0, 0) - b).magnitude, 1e-4f, $"wing {w}: finger 0 at the heel's end");
                int n = rt.Fingers;
                for (int k = 0; k < n; k++)
                {
                    Vector3 r = rt.Joint(k, 0);
                    float u = Vector3.Dot(r - a, ab) / ab.sqrMagnitude;
                    Assert.Less((a + ab * u - r).magnitude, 1e-4f, $"wing {w} finger {k}: on the heel bone");
                    Assert.AreEqual(1f - (float)k / (n - 1), u, 1e-3f, $"wing {w} finger {k}: evenly spaced");
                }
            }
        }

        // clubOutward: the contact is that much further out; the wrist is where the plain run has it for a contact that much further in
        [Test] public void ClubOutward_ContactOutWristStays()
        {
            const float out_ = 0.1f;
            float[] wx = new float[2], cx = new float[2];
            for (int pass = 0; pass < 2; pass++)
            {
                CreatureSpecies sp = Species("FingerWingOut" + pass, 0f, pass == 1 ? out_ : 0f);
                Assert.IsNull(sp.Validate());
                CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
                for (int t = 0; t < 30; t++) sim.Tick(kDt, sim.Joints[0]);
                var bones = new Matrix4x4[sp.BoneCount];
                sim.WriteBoneWorld(bones, 0);
                FingerWingRuntime rt = Runtime(sim, 0);
                Vector3 right = sim.Rotations[sp.legs[sp.wings[0].leg].attachJoint] * Vector3.right * sim.Flight.Wings.Side(0);
                wx[pass] = Vector3.Dot(Pos(bones[sp.LegBone(sp.wings[0].leg, 2)]), right);
                cx[pass] = Vector3.Dot(rt.ClubTip, right);
            }
            float sc = 1f;
            Assert.AreEqual(out_, cx[1] - wx[1] - (cx[0] - wx[0]), 0.005f, "the contact lies clubOutward further out of the wrist");
            Assert.AreEqual(cx[0], cx[1], 0.005f, "same planted contact");
            Assert.AreEqual(wx[0] - out_ * sc, wx[1], 0.005f, "the wrist moved inward by clubOutward");
        }

        // (round U1) the heel: a club bone from the floor contact straight back along the ground; the fingers root at its
        // end and, folded, point at the tip the wrist-rooted fold gives, still fingerLength long.
        [Test] public void Folded_Heel_FingersFromTheHeelEnd()
        {
            const float heel = 0.08f;
            CreatureSpecies sp = Species("FingerWingHeel", heel);
            Assert.IsNull(sp.Validate());
            FingerWing p = Part(sp);
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            var bones = new Matrix4x4[sp.BoneCount];
            float sc = sim.SizeScale, worstDot = -1f, worstY = 0f, worstDeg = 0f;
            void Check(string when)
            {
                sim.WriteBoneWorld(bones, 0);
                for (int w = 0; w < 2; w++)
                {
                    FingerWingRuntime rt = Runtime(sim, w);
                    int g = sp.legs[sp.wings[w].leg].attachJoint;
                    Vector3 fwd = sim.Rotations[g] * Vector3.forward; fwd.y = 0f; fwd.Normalize();
                    Vector3 h = rt.HeelEnd - rt.ClubTip;
                    Assert.AreEqual(heel * sc, h.magnitude, 1e-4f, $"{when} wing {w}: heel length");
                    float dot = Vector3.Dot(h.normalized, fwd);
                    // level always (along the ground plane); on the ground while the arm is planted (a stepping club lifts)
                    bool planted = !sim.Legs[sp.wings[w].leg].stepping;
                    float y = Mathf.Max(Mathf.Abs(rt.HeelEnd.y - rt.ClubTip.y), planted ? Mathf.Abs(rt.ClubTip.y) : 0f);
                    worstDot = Mathf.Max(worstDot, dot); worstY = Mathf.Max(worstY, y);
                    Assert.Less(dot, -0.9f, $"{when} wing {w}: the heel runs back (dot {dot:F3})");
                    Assert.Less(y, 0.01f * sc, $"{when} wing {w}: the heel lies on the ground (y {rt.ClubTip.y:F4} .. {rt.HeelEnd.y:F4})");
                    Matrix4x4 hb = bones[rt.FirstExtraBone + p.HeelBone];
                    Assert.Less((Pos(hb) - rt.ClubTip).magnitude, 1e-4f, $"{when} wing {w}: heel bone at the contact");
                    Vector3 wrist = Pos(bones[sp.LegBone(sp.wings[w].leg, 2)]);
                    for (int k = 0; k < rt.Fingers; k++)
                    {
                        Assert.Less((rt.Joint(k, 0) - rt.HeelEnd).magnitude, 1e-4f, $"{when} wing {w} finger {k}: rooted at the heel's end");
                        Vector3 tip = wrist + ExpectedFold(sp, sim, bones, p, w, k) * (p.fingerLength * sc);
                        float deg = Vector3.Angle(tip - rt.HeelEnd, rt.Joint(k, 1) - rt.Joint(k, 0));
                        worstDeg = Mathf.Max(worstDeg, deg);
                        Assert.Less(deg, 3f, $"{when} wing {w} finger {k}: {deg:F2} deg off the line to the folded tip");
                        Assert.AreEqual(p.fingerLength * sc, (rt.Joint(k, rt.Segments) - rt.Joint(k, 0)).magnitude, 1e-4f, $"{when} wing {w} finger {k}: length");
                    }
                }
            }
            for (int t = 0; t < 30; t++) sim.Tick(kDt, sim.Joints[0]);
            Check("standing");
            int n = Mathf.RoundToInt(6f / kDt);
            for (int t = 0; t < n; t++)
            {
                sim.Tick(kDt, Ahead(sim));
                if (t % 10 == 0) Check($"walk tick {t}");
            }
            TestContext.Out.WriteLine($"heel: worst dot with the heading {worstDot:F3}, worst height {worstY:E1} m; fingers worst {worstDeg:F3} deg off the folded tip line");
        }

        // fingerLengthScale: each finger is fingerLength x scale x size from its root, folded and spread, and the outermost
        // folded finger (the largest outward offset from the body midline) is the longest, the next outside the next.
        // foldDropDeg: the shorter the finger, the lower its folded tip; the longest finger's line is unchanged
        [Test] public void FoldDrop_ShorterFingersSitLower()
        {
            Vector3[,] dir = new Vector3[2, 4];
            float[,] tipY = new float[2, 4];
            for (int pass = 0; pass < 2; pass++)
            {
                CreatureSpecies sp = Species("FingerWingDrop" + pass);
                foreach (CreaturePart cp in KitView.Parts(sp))
                    if (cp is FingerWing fw) { fw.fingerLengthScale = new[] { 1f, 0.85f, 0.72f, 0.6f }; fw.foldDropDeg = pass == 1 ? 25f : 0f; }
                Assert.IsNull(sp.Validate());
                CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
                for (int t = 0; t < 30; t++) sim.Tick(kDt, sim.Joints[0]);
                var bones = new Matrix4x4[sp.BoneCount];
                sim.WriteBoneWorld(bones, 0);
                for (int w = 0; w < 2; w++)
                {
                    FingerWingRuntime rt = Runtime(sim, w);
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3 d = (rt.Joint(k, rt.Segments) - rt.Joint(k, 0)).normalized;
                        if (pass == 0) dir[w, k] = d; else tipY[w, k] = rt.Joint(k, rt.Segments).y - rt.Joint(k, 0).y;
                        if (pass == 1 && k == 0) Assert.Less(Vector3.Angle(d, dir[w, 0]), 0.01f, $"wing {w}: finger 0 keeps its line");
                    }
                    if (pass == 1) for (int k = 1; k < 4; k++) Assert.Less(tipY[w, k], tipY[w, k - 1], $"wing {w}: finger {k} tip lower than finger {k - 1}");
                }
            }
        }

        // foldCurlDeg: folded, each finger curls toward the body midline: its tip is nearer (smaller |x| in the body frame),
        // its root and summed segment length unchanged
        [Test] public void FoldCurl_TipsCurlTowardTheMidline()
        {
            float[,] tipX = new float[2, 4], rootX = new float[2, 4], len = new float[2, 4];
            for (int pass = 0; pass < 2; pass++)
            {
                CreatureSpecies sp = Species("FingerWingCurl" + pass);
                foreach (CreaturePart cp in KitView.Parts(sp)) if (cp is FingerWing fw) fw.foldCurlDeg = pass == 1 ? 30f : 0f;
                Assert.IsNull(sp.Validate());
                CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
                for (int t = 0; t < 60; t++) sim.Tick(kDt, sim.Joints[0]);
                var bones = new Matrix4x4[sp.BoneCount];
                sim.WriteBoneWorld(bones, 0);
                Vector3 right = sim.Rotations[0] * Vector3.right;
                for (int w = 0; w < 2; w++)
                {
                    FingerWingRuntime rt = Runtime(sim, w);
                    Assert.AreEqual(1f, rt.FoldWeight, 1e-3f);
                    for (int k = 0; k < 4; k++)
                    {
                        float l = 0f;
                        for (int j = 0; j < rt.Segments; j++) l += (rt.Joint(k, j + 1) - rt.Joint(k, j)).magnitude;
                        len[pass, k] = l;
                        float tx = Mathf.Abs(Vector3.Dot(rt.Joint(k, rt.Segments) - sim.Joints[0], right));
                        float rx = Vector3.Dot(rt.Joint(k, 0) - sim.Joints[0], right);
                        if (pass == 0) { tipX[w, k] = tx; rootX[w, k] = rx; }
                        else
                        {
                            Assert.Less(tx, tipX[w, k] - 1e-3f, $"wing {w} finger {k}: tip nearer the midline");
                            Assert.AreEqual(rootX[w, k], rx, 1e-4f, $"wing {w} finger {k}: root unchanged");
                            Assert.AreEqual(len[0, k], l, 1e-4f, $"wing {w} finger {k}: length unchanged");
                        }
                    }
                }
            }
        }

        [Test] public void FingerLengthScale_OuterLongest()
        {
            CreatureSpecies sp = Species("FingerWingScale");
            FingerWing p = Part(sp);
            foreach (CreaturePart cp in KitView.Parts(sp)) if (cp is FingerWing fw) fw.fingerLengthScale = new[] { 1f, 0.85f, 0.72f, 0.6f };   // both mirrored wings
            Assert.IsNull(sp.Validate());
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            var bones = new Matrix4x4[sp.BoneCount];
            float sc = sim.SizeScale;
            void Lengths(string when)
            {
                sim.WriteBoneWorld(bones, 0);
                for (int w = 0; w < 2; w++)
                {
                    FingerWingRuntime rt = Runtime(sim, w);
                    for (int k = 0; k < rt.Fingers; k++)
                        Assert.AreEqual(p.fingerLength * p.fingerLengthScale[k] * sc, (rt.Joint(k, rt.Segments) - rt.Joint(k, 0)).magnitude, 1e-4f, $"{when} wing {w} finger {k}: length");
                }
            }
            for (int t = 0; t < 60; t++) sim.Tick(kDt, sim.Joints[0]);
            Assert.AreEqual(FlightMode.Ground, sim.Mode);
            Lengths("folded");
            for (int w = 0; w < 2; w++)
            {
                FingerWingRuntime rt = Runtime(sim, w);
                int g = sp.legs[sp.wings[w].leg].attachJoint;
                Quaternion inv = Quaternion.Inverse(sim.Rotations[g]);
                float side = sim.Flight.Wings.Side(w);
                float prevOut = float.MaxValue, prevLen = float.MaxValue;
                // sort fingers by outward offset (largest first): lengths must fall in that order
                var order = new List<int>();
                for (int k = 0; k < rt.Fingers; k++) order.Add(k);
                float Out(int k) => side * (inv * (rt.Joint(k, rt.Segments) - sim.Joints[g])).x;
                order.Sort((a, b) => Out(b).CompareTo(Out(a)));
                foreach (int k in order)
                {
                    float len = (rt.Joint(k, rt.Segments) - rt.Joint(k, 0)).magnitude;
                    Assert.Less(Out(k), prevOut + 1e-6f);
                    Assert.Less(len, prevLen, $"wing {w}: finger {k} (outward {Out(k):F3}) not shorter than the one outside it");
                    prevOut = Out(k); prevLen = len;
                }
                Assert.AreEqual(0, order[0], $"wing {w}: finger 0 is the outermost folded");
            }
            var r = new CreatureCommandBrainTests.Rig(sp, null, 1);
            r.Run(0.5f);
            Assert.IsNull(r.Airborne());
            r.Run(1f);
            Assert.AreEqual(FlightMode.Air, r.sim.Mode);
            sim = r.sim;
            Lengths("spread");
        }

        [Test] public void Folded_SidesNotSwapped()
        {
            CreatureSpecies sp = Species();
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            var bones = new Matrix4x4[sp.BoneCount];
            int n = Mathf.RoundToInt(3f / kDt);
            for (int t = 0; t < n; t++)
            {
                sim.Tick(kDt, Ahead(sim));
                if (t % 10 != 0) continue;
                sim.WriteBoneWorld(bones, 0);
                for (int w = 0; w < 2; w++)
                {
                    FingerWingRuntime rt = Runtime(sim, w);
                    int g = sp.legs[sp.wings[w].leg].attachJoint;
                    Quaternion inv = Quaternion.Inverse(sim.Rotations[g]);
                    float side = sim.Flight.Wings.Side(w);
                    for (int k = 0; k < rt.Fingers; k++)
                    {
                        float x = (inv * (rt.Joint(k, rt.Segments) - sim.Joints[g])).x;
                        int lg = sp.wings[w].leg;
                        Vector3 L(Vector3 v) => inv * (v - sim.Joints[g]);
                        Assert.Greater(x * side, 0f, $"tick {t} wing {w} (side {side}) finger {k}: tip x {x:F3} on the wrong side; wrist {L(Pos(bones[sp.LegBone(lg, 2)]))} elbow {L(Pos(bones[sp.LegBone(lg, 1)]))} shoulder {L(Pos(bones[sp.LegBone(lg, 0)]))} tip {L(rt.Joint(k, rt.Segments))} fold {rt.FoldWeight:F2}");
                    }
                }
            }
        }

        // ------------------------------------------------------------ air

        [Test] public void Air_FingersSpread()
        {
            CreatureSpecies sp = Species();
            var r = new CreatureCommandBrainTests.Rig(sp, null, 1);
            r.Run(0.5f);
            string e = r.Airborne();
            Assert.IsNull(e, e);
            r.Run(1f);
            Assert.AreEqual(FlightMode.Air, r.sim.Mode);
            var bones = new Matrix4x4[sp.BoneCount];
            r.sim.WriteBoneWorld(bones, 0);
            for (int w = 0; w < 2; w++)
            {
                FingerWingRuntime rt = Runtime(r.sim, w);
                Vector3 d0 = rt.Joint(0, 1) - rt.Joint(0, 0), d3 = rt.Joint(3, 1) - rt.Joint(3, 0);
                float a = Vector3.Angle(d0, d3);
                TestContext.Out.WriteLine($"wing {w}: finger 0 - 3 {a:F1} deg");
                Assert.Greater(a, 30f, $"wing {w}: fingers spread");
            }
        }

        // ------------------------------------------------------------ thumb

        [Test] public void Thumb_RaiseSwingsForward()
        {
            CreatureSpecies sp = Species();
            FingerWing p = Part(sp);
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            for (int t = 0; t < 60; t++) sim.Tick(kDt, sim.Joints[0]);
            var bones = new Matrix4x4[sp.BoneCount];
            try
            {
                for (int w = 0; w < 2; w++)
                {
                    int g = sp.legs[sp.wings[w].leg].attachJoint;
                    Vector3 fwd = sim.Rotations[g] * Vector3.forward;
                    FingerWingRuntime rt = Runtime(sim, w);
                    FingerWing.PreviewThumbRaise = 0f;
                    sim.WriteBoneWorld(bones, 0);
                    float z0 = Vector3.Dot(rt.ThumbJoint(rt.ThumbSegments) - sim.Joints[g], fwd);
                    FingerWing.PreviewThumbRaise = 1f;
                    sim.WriteBoneWorld(bones, 0);
                    float z1 = Vector3.Dot(rt.ThumbJoint(rt.ThumbSegments) - sim.Joints[g], fwd);
                    Assert.Less((rt.ThumbJoint(0) - rt.ClubTip).magnitude, 1e-4f, "the thumb roots at the club's tip");
                    TestContext.Out.WriteLine($"wing {w}: thumb tip forward relaxed {z0:F3}, raised {z1:F3} (thumbLength {p.thumbLength})");
                    Assert.GreaterOrEqual(z1 - z0, 0.5f * p.thumbLength * sim.SizeScale, $"wing {w}: the raised thumb swings forward");
                }
            }
            finally { FingerWing.PreviewThumbRaise = -1f; }
        }

        // ------------------------------------------------------------ allocations

        [Test] public void Bones_NoGc()
        {
            CreatureSpecies sp = Species();
            CreatureSim sim = FlowKit.Sim(sp, 1f, 1);
            var bones = new Matrix4x4[sp.BoneCount];
            for (int t = 0; t < 60; t++) { sim.Tick(kDt, Ahead(sim)); sim.WriteBoneWorld(bones, 0); }
            GcAllocs.AssertCounterWorks();
            int allocs = GcAllocs.Count(() =>
            {
                for (int t = 0; t < 300; t++) { sim.Tick(kDt, Ahead(sim)); sim.WriteBoneWorld(bones, 0); }
            });
            Assert.AreEqual(0, allocs, "ticking and posing a FingerWing species allocates");
        }
    }
}
