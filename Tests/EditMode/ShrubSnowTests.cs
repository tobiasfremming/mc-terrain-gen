using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Snow on trees, part 1 (GPU trees plan 2026-12-23, Task 7k): the droop twins (ShrubSnowDroop.cs vs
    // Shaders/Compute/ShrubSnowDroop.hlsl), the per-instance snow API (ShrubSnowBook, ShrubSystem.SetSnow /
    // SetSnowFromPose on a standing instance and on a piece) and the load-0 identity of the wind step; fix round 1: the
    // flag needs a pose, the record reset, the global's cap, GPU identity at load 0 and the far poses (GPU, UNRUN
    // offline), the hand-back / wind-edge seeds (CPU mirror); fix round 2: the soft hang limit (CPU + GPU twin), the eased
    // far load, the between-level start. One seed per test;
    // the offline harness (WindProg SNOW rows) covers the trees.
    public class ShrubSnowTests
    {
        const string ProbePath = "Assets/TerrainGen/Tests/EditMode/Shaders/ShrubSnowDroopProbe.compute";
        const string HazelPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";

        // ---- the twins ----
        static Vector4 Q(Vector3 axis, float deg)
        {
            Quaternion q = Quaternion.AngleAxis(deg, axis.normalized);
            return new Vector4(q.x, q.y, q.z, q.w);
        }

        [Test, Category("GPU")]
        public void Twins_HlslMatchesCSharp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ProbePath);
            Assert.IsNotNull(cs, ProbePath);
            Assert.IsTrue(cs.HasKernel("CSMain"), ProbePath + " has no CSMain (did it fail to compile?)");
            float[] radii = { 0.001f, 0.006f, 0.02f, 0.035f, 0.08f, 0.3f };
            float[] loads = { 0f, 2f, 12f, 32f };
            int[] levels = { 0, 1, 3 };
            Vector3[] dirs = { Vector3.up, Vector3.right, new Vector3(1f, 1f, 0f), new Vector3(1f, -0.5f, 0.3f), Vector3.down, new Vector3(0.2f, 0.9f, -0.4f) };
            float[] bends = { 0.3f, 1f };
            Vector4[] rots = { new Vector4(0f, 0f, 0f, 1f), Q(Vector3.up, 70f), Q(new Vector3(1f, 0f, 0.4f), 25f) };
            var cases = new List<Vector4>();
            var meta = new List<(float load, float bends, float r, float len, int level, Vector3 rest, Vector3 after, float scale, Vector4 qi, Vector4 q0)>();
            int k = 0;
            foreach (float r in radii)
                foreach (float l in loads)
                    foreach (int lv in levels)
                        foreach (Vector3 d in dirs)
                            foreach (float b in bends)
                            {
                                float len = 0.3f + 0.17f * (k % 7);
                                Vector3 after = Quaternion.AngleAxis(-40f + 13f * (k % 9), new Vector3(0.3f, 0.2f, 1f)) * d;
                                float scale = 0.8f + 0.1f * (k % 4);
                                Vector4 qi = rots[k % rots.Length], q0 = rots[(k / 3) % rots.Length];
                                meta.Add((l, b, r, len, lv, d, after, scale, qi, q0));
                                cases.Add(new Vector4(l, b, r, len)); cases.Add(new Vector4(d.x, d.y, d.z, lv));
                                cases.Add(new Vector4(after.x, after.y, after.z, scale)); cases.Add(qi); cases.Add(q0);
                                k++;
                            }
            int n = meta.Count;
            var inBuf = new ComputeBuffer(cases.Count, 16);
            var outBuf = new ComputeBuffer(n * 3, 16);
            var got = new Vector4[n * 3];
            try
            {
                inBuf.SetData(cases);
                int kernel = cs.FindKernel("CSMain");
                cs.SetBuffer(kernel, "_ProbeIn", inBuf);
                cs.SetBuffer(kernel, "_ProbeOut", outBuf);
                cs.SetInt("_ProbeCount", n);
                cs.Dispatch(kernel, (n + 63) / 64, 1, 1);
                outBuf.GetData(got);
            }
            finally { inBuf.Release(); outBuf.Release(); }
            // GPU asin / atan2 / rsqrt are approximations: angles to 1e-4 relative, directions and rotation vectors to 1e-3
            for (int i = 0; i < n; i++)
            {
                var m = meta[i];
                float ang = ShrubSnowDroop.Angle(m.load, m.bends, m.r, m.len, m.level, m.rest);
                Vector3 turned = ShrubSnowDroop.Turn(m.after, m.rest, ang);
                Vector3 loc = ShrubSnowDroop.Local(m.load, m.bends, m.scale, m.qi, m.q0, m.rest, m.r, m.len, m.level);
                float lo = ShrubSnowDroop.LoadOf(new Vector2(m.load - 10f, m.bends > 0.5f ? 1f : 0f), 7f, m.r * 100f);
                Vector3 big = ShrubSnowDroop.Turn(m.after, m.rest, m.len);
                string at = $"case {i}: load {m.load} bends {m.bends} r {m.r} len {m.len:F2} level {m.level} rest {m.rest}";
                Vector4 g0 = got[3 * i], g1 = got[3 * i + 1], g2 = got[3 * i + 2];
                Assert.That(g0.x, Is.EqualTo(ang).Within(1e-6f + 1e-4f * ang), at + " Angle");
                Assert.That(Vector3.Distance(new Vector3(g0.y, g0.z, g0.w), turned), Is.LessThan(1e-3f), at + " Turn");
                Assert.That(Vector3.Distance(new Vector3(g1.x, g1.y, g1.z), loc), Is.LessThan(1e-3f), at + " Local");
                Assert.That(g1.w, Is.EqualTo(lo).Within(1e-5f), at + " LoadOf");
                Assert.That(Vector3.Distance(new Vector3(g2.x, g2.y, g2.z), big), Is.LessThan(1e-3f), at + " Turn (big angle)");
            }
        }

        // fix round 2: the soft hang limit, HLSL vs C# (GPU exp is an approximation: 1e-4 rad)
        [Test, Category("GPU")]
        public void Hang_HlslMatchesCSharp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ProbePath);
            Assert.IsNotNull(cs, ProbePath);
            Assert.IsTrue(cs.HasKernel("CSHang"), ProbePath + " has no CSHang (did it fail to compile?)");
            var cases = HangCases();
            var inBuf = new ComputeBuffer(cases.Count, 8);
            var outBuf = new ComputeBuffer(cases.Count, 4);
            var got = new float[cases.Count];
            try
            {
                inBuf.SetData(cases);
                int k = cs.FindKernel("CSHang");
                cs.SetBuffer(k, "_HangIn", inBuf);
                cs.SetBuffer(k, "_HangOut", outBuf);
                cs.SetInt("_HangCount", cases.Count);
                cs.Dispatch(k, (cases.Count + 63) / 64, 1, 1);
                outBuf.GetData(got);
            }
            finally { inBuf.Release(); outBuf.Release(); }
            for (int i = 0; i < cases.Count; i++)
                Assert.That(got[i], Is.EqualTo(ShrubSnowDroop.Hang(cases[i].x, cases[i].y)).Within(1e-4f), $"e {cases[i].x * Mathf.Rad2Deg:F2} deg, angle {cases[i].y}");
        }

        // e over -90..+90 deg in 0.25 deg steps x a spread of angles (0 included)
        static List<Vector2> HangCases()
        {
            var l = new List<Vector2>();
            float[] angles = { 0f, 1e-4f, 0.01f, 0.1f, 0.3f, 0.5f, 0.87f, 1.2f, 2f, 3.14f, 10f };
            for (int i = 0; i <= 720; i++)
                foreach (float a in angles) l.Add(new Vector2((-90f + 0.25f * i) * Mathf.Deg2Rad, a));
            return l;
        }

        [Test]
        public void Hang_AngleZeroIsExactAndNeverLifts()
        {
            float lim = ShrubSnowDroop.SnowDroopHangLimit;
            // angle 0: e bit for bit, -90..+90 deg in 0.01 deg steps (and both ends exactly)
            for (int i = 0; i <= 18000; i++)
            {
                float e = (-90f + 0.01f * i) * Mathf.Deg2Rad;
                Assert.That(ShrubSnowDroop.Hang(e, 0f), Is.EqualTo(e), $"angle 0 at {e}");
            }
            Assert.That(ShrubSnowDroop.Hang(-0.5f * Mathf.PI, 0f), Is.EqualTo(-0.5f * Mathf.PI));
            Assert.That(ShrubSnowDroop.Hang(0.5f * Mathf.PI, 0f), Is.EqualTo(0.5f * Mathf.PI));
            foreach (var c in HangCases())
            {
                float e2 = ShrubSnowDroop.Hang(c.x, c.y);
                Assert.That(e2, Is.LessThanOrEqualTo(c.x), $"never lifts: e {c.x}, angle {c.y}");
                Assert.That(e2, Is.GreaterThanOrEqualTo(Mathf.Min(c.x, -lim) - 1e-6f), $"never past the limit (or below where it hung): e {c.x}, angle {c.y}");
                Assert.That(float.IsNaN(e2), Is.False);
            }
            // above the knee the bend is exact; monotone in the angle
            Assert.That(ShrubSnowDroop.Hang(0.2f, 0.5f), Is.EqualTo(0.2f - 0.5f).Within(1e-6f));
            float last = 1f;
            for (float a = 0f; a < 4f; a += 0.01f) { float e2 = ShrubSnowDroop.Hang(0.1f, a); Assert.That(e2, Is.LessThanOrEqualTo(last)); last = e2; }
            // Turn at angle 0 is the direction itself
            var dir = new Vector3(0.6f, -0.7f, 0.2f);
            Assert.That(Vector3.Distance(ShrubSnowDroop.Turn(dir, dir, 0f), dir.normalized), Is.LessThan(1e-6f));
        }

        // fix round 2 (item 3): a far tree's own load eases (no snap), lands, and costs nothing when settled
        [Test]
        public void Book_FarLoadEases()
        {
            var b = new ShrubSnowBook(4);
            float dt = 1f / 60f;
            b.Set(1, 12f);
            Assert.That(b.Records[1], Is.EqualTo(new Vector4(12f, 0f, 12f, 0f)), "a new instance takes its first value at once");
            Assert.That(b.Easing, Is.Zero);
            b.Ease(dt, 5f);
            b.ClearDirty();
            b.Ease(dt, 5f);
            Assert.That(b.Dirty, Is.Empty, "settled: nothing to upload");
            b.Set(1, 0f);
            Assert.That(b.Records[1].z, Is.EqualTo(12f), "drawn: z holds until it eases");
            // fix round 3: critically damped (omega = 2.146 / 1.0 s): it crosses 37 % of the drop at ~1.0 s (60 steps at
            // 60 Hz offline) and lands (the 1e-3 / 1e-2 snap) at ~5.58 s (335 steps)
            float last = 12f; int frames = 0, cross63 = -1;
            while (b.Easing > 0 && frames < 600)
            {
                b.Ease(dt, 5f); frames++;
                Assert.That(b.Records[1].z, Is.LessThanOrEqualTo(last), "no overshoot");
                last = b.Records[1].z;
                if (cross63 < 0 && last <= 12f * 0.37f) cross63 = frames;
            }
            Assert.That(b.Records[1].z, Is.Zero, "landed on 0"); Assert.That(b.Records[1].w, Is.Zero);
            Assert.That(cross63 * dt, Is.InRange(0.7f, 1.3f), "63 % of the fall in ~1.0 s: eased, not snapped");
            Assert.That(frames * dt, Is.LessThanOrEqualTo(7f), "lands within 7 s");
            Assert.That(b.Loaded, Is.Zero, "no snow left");
            // from the global (5) to its own 9, then back to the global: z starts at the global and lands back on < 0
            b.Set(2, ShrubSnowBook.Global); b.Ease(dt, 5f);
            b.Set(2, 9f);
            Assert.That(b.Records[2].z, Is.EqualTo(5f), "eases from what it drew: the global");
            b.Ease(dt, 5f); Assert.That(b.Records[2].z, Is.InRange(5f, 9f));
            for (int k = 0; k < 600 && b.Easing > 0; k++) b.Ease(dt, 5f);
            Assert.That(b.Records[2].z, Is.EqualTo(9f));
            b.Set(2, ShrubSnowBook.Global);
            for (int k = 0; k < 600 && b.Easing > 0; k++) b.Ease(dt, 5f);
            Assert.That(b.Records[2].z, Is.LessThan(0f), "back on the global: level 4 again");
            // no step this frame (wind frozen / Edit mode): lands at once
            b.Set(3, 7f); b.Ease(dt, 0f); b.Set(3, 20f); b.Ease(0f, 0f);
            Assert.That(b.Records[3].z, Is.EqualTo(20f)); Assert.That(b.Easing, Is.Zero);
            // a reset instance takes its next value at once again
            b.Reset(3); b.Set(3, 4f);
            Assert.That(b.Records[3].z, Is.EqualTo(4f)); Assert.That(b.Easing, Is.Zero);
            // a seed: the far tree's (z, w), or the slot's load when settled on the global
            Assert.That(ShrubSnowDroop.SeedOf(new Vector4(8f, 0f, 3f, 2f), 8f), Is.EqualTo(new Vector2(3f, 2f)));
            Assert.That(ShrubSnowDroop.SeedOf(ShrubSnowBook.Default, 6f), Is.EqualTo(new Vector2(6f, 0f)));
        }

        // ---- the rules the twins share (CPU) ----
        [Test]
        public void Droop_BoundedOrderedAndNeverPastStraightDown()
        {
            Vector3 flat = new Vector3(1f, 0f, 0.2f);
            Assert.That(ShrubSnowDroop.Angle(30f, 1f, 0.01f, 1f, 0, flat), Is.Zero, "the trunk never droops");
            Assert.That(ShrubSnowDroop.Angle(30f, 1f, 0.01f, 1f, 2, Vector3.up), Is.Zero, "a vertical axis never droops");
            Assert.That(ShrubSnowDroop.Angle(0f, 1f, 0.01f, 1f, 2, flat), Is.Zero, "no load");
            float thin = ShrubSnowDroop.Angle(12f, 0.55f, 0.008f, 0.6f, 2, flat), thick = ShrubSnowDroop.Angle(12f, 0.55f, 0.12f, 0.6f, 1, flat);
            Assert.That(thin, Is.GreaterThan(thick * 10f), "thin twigs droop far more than thick limbs (r^3)");
            Assert.That(ShrubSnowDroop.Angle(1e6f, 1f, 0.001f, 5f, 3, flat), Is.EqualTo(ShrubSnowDroop.SnowDroopMaxAngle), "saturates");
            Vector3 down = ShrubSnowDroop.Turn(new Vector3(1f, -0.9f, 0f), flat, 3f);
            Assert.That(down.y, Is.EqualTo(-Mathf.Sin(ShrubSnowDroop.SnowDroopHangLimit)).Within(1e-4f), "fix round 2: eased into the hang limit");
            Assert.That(down.y, Is.GreaterThanOrEqualTo(-Mathf.Sin(ShrubSnowDroop.SnowDroopHangLimit)), "never past it");
            Assert.That(ShrubSnowDroop.Turn(Vector3.up, Vector3.up, 0.5f), Is.EqualTo(Vector3.up), "both vertical: no turn");
            Assert.That(ShrubSnowDroop.Local(12f, 1f, 1f, new Vector4(0, 0, 0, 1), new Vector4(0, 0, 0, 1), Vector3.up, 0.01f, 1f, 2), Is.EqualTo(Vector3.zero));
            // Local turns the axis down by exactly the angle (identity frames)
            Vector3 lv = ShrubSnowDroop.Local(12f, 1f, 1f, new Vector4(0, 0, 0, 1), new Vector4(0, 0, 0, 1), flat.normalized, 0.01f, 0.5f, 2);
            float a = ShrubSnowDroop.Angle(12f, 1f, 0.01f, 0.5f, 2, flat);
            Assert.That(lv.magnitude, Is.EqualTo(a).Within(1e-4f));
            Assert.That(Vector3.Dot(Quaternion.AngleAxis(lv.magnitude * Mathf.Rad2Deg, lv.normalized) * flat.normalized, Vector3.up), Is.LessThan(0f), "down, not up");
        }

        // ---- the book (no GPU) ----
        [Test]
        public void Book_SetGlobalPoseRefreshCopy()
        {
            var b = new ShrubSnowBook(4);
            Assert.That(b.Records[2], Is.EqualTo(ShrubSnowBook.Default), "unset = the global");
            Assert.That(b.Set(2, 12f), Is.True); Assert.That(b.Load(2), Is.EqualTo(12f));
            Assert.That(b.Set(2, 12f), Is.False, "unchanged: free");
            Assert.That(b.Set(2, -3f), Is.True); Assert.That(b.Load(2), Is.EqualTo(ShrubSnowBook.Global), "negative = the global");
            Assert.That(b.Effective(2, 5f), Is.EqualTo(5f)); b.Set(2, 0f); Assert.That(b.Effective(2, 5f), Is.Zero, "0 is a load, not the global");
            Assert.That(b.Set(2, float.NaN), Is.False); Assert.That(b.Load(2), Is.Zero, "NaN ignored");
            Assert.That(b.Set(9, 4f), Is.False); Assert.That(b.Set(-1, 4f), Is.False, "unknown id ignored");
            Assert.That(b.SetFromPose(1, true, false), Is.False, "asked, but no pose: record unchanged");
            Assert.That(b.FromPose(1), Is.True); Assert.That(b.Records[1].y, Is.Zero);
            Assert.That(b.Refresh(1, true), Is.True); Assert.That(b.Records[1].y, Is.EqualTo(1f), "driven now: the pose carries it");
            b.Set(1, 8f); Assert.That((Vector2)b.Records[1], Is.EqualTo(new Vector2(8f, 1f)));
            Assert.That(b.Copy(1, 3, true), Is.True); Assert.That((Vector2)b.Records[3], Is.EqualTo(new Vector2(8f, 1f)), "a piece takes its source's");
            Assert.That(b.Records[3].z, Is.EqualTo(b.Records[1].z), "and its eased far load");
            b.Refresh(1, false); Assert.That(b.Records[1].y, Is.Zero, "released");
            b.Reset(3); Assert.That(b.Records[3], Is.EqualTo(ShrubSnowBook.Default)); Assert.That(b.FromPose(3), Is.False);
            Assert.That(b.Dirty, Is.EquivalentTo(new[] { 2, 1, 3 }));
            b.ClearDirty(); Assert.That(b.Dirty, Is.Empty);
        }

        // fix round 1 (item 6): what RemoveInstance / AddInstance do to a record, through the book itself (ShrubSystem's
        // SnowOf answers SnowGlobal for any dead id, so it cannot show the reset)
        [Test]
        public void Book_ResetClearsALoadedPosedRecord()
        {
            var b = new ShrubSnowBook(4);
            b.Set(2, 9f); b.SetFromPose(2, true, true);
            Assert.That((Vector2)b.Records[2], Is.EqualTo(new Vector2(9f, 1f)));
            Assert.That(b.Loaded, Is.EqualTo(1)); Assert.That(b.MaxLoadSet, Is.EqualTo(9f));
            b.ClearDirty();
            Assert.That(b.Reset(2), Is.True, "a loaded, posed record changes");
            Assert.That(b.Records[2], Is.EqualTo(ShrubSnowBook.Default), "the GPU record is the global again");
            Assert.That(b.Load(2), Is.EqualTo(ShrubSnowBook.Global)); Assert.That(b.FromPose(2), Is.False);
            Assert.That(b.Dirty, Is.EquivalentTo(new[] { 2 }), "and is uploaded");
            Assert.That(b.Loaded, Is.Zero, "no tree holds snow now (the far poses' off switch)");
            Assert.That(b.Refresh(2, true), Is.False, "the pose wish went with it");
            Assert.That(b.Reset(2), Is.False, "already clean: nothing to upload");
        }

        // fix round 1 (item 3): the global's cap
        [Test]
        public void GlobalLoad_CappedByHolds()
        {
            Assert.That(ShrubSnowDroop.GlobalLoad(10f, 25f), Is.EqualTo(10f));
            Assert.That(ShrubSnowDroop.GlobalLoad(40f, 25f), Is.EqualTo(25f), "pine holds 25");
            Assert.That(ShrubSnowDroop.GlobalLoad(40f, 18f), Is.EqualTo(18f), "olive 18");
            Assert.That(ShrubSnowDroop.GlobalLoad(40f, 25f, 1f), Is.EqualTo(Mathf.Min(16f, 6.25f)).Within(1e-5f), "bare: min(0.4 c, 0.25 holds)");
            Assert.That(ShrubSnowDroop.GlobalLoad(-1f, 25f), Is.Zero); Assert.That(ShrubSnowDroop.GlobalLoad(float.NaN, 25f), Is.Zero);
            Assert.That(ShrubSnowDroop.FarLoad(12f, 25f), Is.EqualTo(12f), "the load itself");
            Assert.That(ShrubSnowDroop.FarLoad(40f, 25f), Is.EqualTo(25f), "the far poses end at holds");
            Assert.That(ShrubSnowDroop.FarPick(25f, 25f, 0f, out int lo, out int up), Is.EqualTo(1f)); Assert.That(lo, Is.EqualTo(2)); Assert.That(up, Is.EqualTo(3));
            Assert.That(ShrubSnowDroop.FarPick(0f, 25f, 0f, out lo, out up), Is.Zero); Assert.That(lo, Is.Zero);
            // fix round 2: the global level (built at 10) takes its place between holds x 1/3 and 2/3
            Assert.That(ShrubSnowDroop.FarPick(10f, 25f, 10f, out lo, out up), Is.Zero); Assert.That(lo, Is.EqualTo(ShrubSnowDroop.PoseGlobal), "on the global: level 4 exactly");
            Assert.That(ShrubSnowDroop.FarPick(9f, 25f, 10f, out lo, out up), Is.EqualTo((9f - 25f / 3f) / (10f - 25f / 3f)).Within(1e-5f));
            Assert.That(lo, Is.EqualTo(1)); Assert.That(up, Is.EqualTo(ShrubSnowDroop.PoseGlobal));
            Assert.That(ShrubSnowDroop.FarPick(12f, 25f, 10f, out lo, out up), Is.EqualTo((12f - 10f) / (50f / 3f - 10f)).Within(1e-5f));
            Assert.That(lo, Is.EqualTo(ShrubSnowDroop.PoseGlobal)); Assert.That(up, Is.EqualTo(2));
            Assert.That(ShrubSnowDroop.FarPick(20f, 25f, 10f, out lo, out up), Is.EqualTo(ShrubSnowDroop.FarPick(20f, 25f, 0f, out _, out _)), "other brackets unchanged");
        }

        // ---- ShrubSystem: a standing instance and a piece ----
        [Test, Category("GPU")]
        public void System_SetSnowOnStandingAndPiece()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/ShrubSystem.compute");
            var bark = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Materials/ShrubBarkInstanced.mat");
            var leaf = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Materials/ShrubLeafInstanced.mat");
            Assert.That(sp, Is.Not.Null); Assert.That(cs, Is.Not.Null); Assert.That(bark, Is.Not.Null); Assert.That(leaf, Is.Not.Null);
            var sys = new ShrubSystem(sp, cs, bark, leaf, null, new ShrubSystemSettings { instanceCapacity = 8, windPool = 2 });
            try
            {
                int v = sys.AddVariant(11u);
                Assert.That(v, Is.GreaterThanOrEqualTo(0));
                int a = sys.AddInstance(v, Vector3.zero, Quaternion.identity, 1f);
                Assert.That(sys.SnowOf(a), Is.EqualTo(ShrubSystem.SnowGlobal), "starts at the global");
                sys.SetSnow(a, 12f);
                Assert.That(sys.SnowOf(a), Is.EqualTo(12f)); Assert.That(sys.SnowRecord(a), Is.EqualTo(new Vector2(12f, 0f)));
                sys.SetSnowFromPose(a, true);
                Assert.That(sys.SnowRecord(a).y, Is.Zero, "standing in the wind: SetSnow's load, not the pose's");
                Assert.That(sys.SetDriven(a), Is.True);
                // fix round 1 (item 5): the flag means "posed" - a newly taken slot holds someone else's frames
                Assert.That(sys.SnowRecord(a).y, Is.Zero, "driven but not posed yet: no pose to carry the load");
                int nf = 64;
                var frames = new ShrubSegFrame[nf];
                for (int k = 0; k < nf; k++) frames[k] = ShrubSegFrame.Rest(Vector3.zero);
                sys.UploadPose(a, frames, nf, new ShrubVolState[0], 0, new Bounds(Vector3.zero, Vector3.one * 4f));
                Assert.That(sys.SnowRecord(a).y, Is.EqualTo(1f), "posed: the pose carries the load");
                int p = sys.AddPiece(a);
                Assert.That(p, Is.GreaterThanOrEqualTo(0));
                Assert.That(sys.SnowRecord(p), Is.EqualTo(new Vector2(12f, 0f)), "the piece keeps its source's snow; no pose yet");
                sys.SetSnowFromPose(p, true);
                Assert.That(sys.SnowRecord(p).y, Is.Zero, "a piece that was never driven / posed has no frames");
                if (sys.SetDriven(p))
                {
                    Assert.That(sys.SnowRecord(p).y, Is.Zero, "driven, not posed");
                    sys.UploadPose(p, frames, nf, new ShrubVolState[0], 0, new Bounds(Vector3.zero, Vector3.one * 4f));
                    Assert.That(sys.SnowRecord(p).y, Is.EqualTo(1f), "a posed piece carries its pose");
                }
                sys.SetSnow(p, 0f);
                Assert.That(sys.SnowOf(p), Is.Zero); Assert.That(sys.SnowOf(a), Is.EqualTo(12f), "per instance");
                sys.ReleaseDriven(a, false);
                Assert.That(sys.SnowRecord(a).y, Is.Zero, "back in the wind");
                sys.SetSnowFromPose(p, false); Assert.That(sys.SnowRecord(p).y, Is.Zero);
                sys.SetSnow(a, -4f); Assert.That(sys.SnowOf(a), Is.EqualTo(ShrubSystem.SnowGlobal));
                Assert.DoesNotThrow(() => { sys.SetSnow(999, 3f); sys.SetSnow(-1, 3f); sys.SetSnowFromPose(999, true); });
                // fix round 1 (item 6): removal resets the record itself - the freed id is reused next, and reads clean
                sys.SetSnow(p, 7f); sys.SetSnowFromPose(p, true);
                sys.RemovePiece(p);
                int c = sys.AddInstance(v, Vector3.one, Quaternion.identity, 1f);
                Assert.That(c, Is.EqualTo(p), "the freed id comes back first (ShrubSystem's free stack)");
                Assert.That(sys.SnowRecord(c), Is.EqualTo(new Vector2(ShrubSystem.SnowGlobal, 0f)), "the removed piece's record was reset");
                Assert.That(sys.SnowOf(c), Is.EqualTo(ShrubSystem.SnowGlobal)); Assert.That(sys.SnowFromPose(c), Is.False);
                sys.Tick(0f);   // uploads the records (and binds _ShrubSnow for CSStep) without throwing
            }
            finally { sys.Dispose(); }
        }

        static bool Same(Vector4 x, Vector4 y) => x.x == y.x && x.y == y.y && x.z == y.z && x.w == y.w;   // exact (== on Vector4 is approximate)
        static bool Same(ShrubWindModel.Frame x, ShrubWindModel.Frame y) =>
            Same(x.q0, y.q0) && Same(x.q1, y.q1) && Same(x.q0Prev, y.q0Prev) && Same(x.q1Prev, y.q1Prev)
            && x.pivot.x == y.pivot.x && x.pivot.y == y.pivot.y && x.pivot.z == y.pivot.z;

        // ---- load 0 = the step before 7k, bit for bit (the CPU mirror of CSStep) ----
        [Test]
        public void WindStep_LoadZeroIsIdentical()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            Assert.That(sp, Is.Not.Null);
            ShrubData d = ShrubBuild.Build(sp, 11u);
            try
            {
                var a = ShrubWindModel.CreateState(d);
                var b = ShrubWindModel.CreateState(d);
                var c = ShrubWindModel.CreateState(d);
                var zero = new ShrubWindModel.Snow { load = 0f, bends = 1f };
                var stiff = new ShrubWindModel.Snow { load = 12f, bends = 0f };
                float dt = 1f / 60f;
                System.Func<Vector3, Vector4> wind0 = p => Vector4.zero;
                ShrubWindModel.Step(d, a, wind0, dt, 0f, true);
                ShrubWindModel.Step(d, b, wind0, dt, 0f, true, null, null, 0f, zero);
                ShrubWindModel.Step(d, c, wind0, dt, 0f, true, null, null, 0f, stiff);
                for (int k = 0; k < 90; k++)
                {
                    float t = k * dt;
                    System.Func<Vector3, Vector4> w = p => new Vector4(12f * (0.7f + 0.3f * Mathf.Sin(3f * t + p.x)), 0f, 4f * Mathf.Cos(2.3f * t), 0.6f);
                    ShrubWindModel.Step(d, a, w, dt, t, false);
                    ShrubWindModel.Step(d, b, w, dt, t, false, null, null, 0f, zero);
                    ShrubWindModel.Step(d, c, w, dt, t, false, null, null, 0f, stiff);
                }
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    Assert.IsTrue(Same(b.frames[i], a.frames[i]), "load 0: segment " + i);
                    Assert.IsTrue(Same(c.frames[i], a.frames[i]), "bends 0: segment " + i);
                }
            }
            finally
            {
                if (d.Bark != null) Object.DestroyImmediate(d.Bark);
                if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
            }
        }

        // ---- fix round 1: GPU identity at load 0, the far poses, the hand-back (CPU mirror) ----
        static ShrubSystem NewHazelSystem(ShrubSpecies sp, out int variant)
        {
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/ShrubSystem.compute");
            var bark = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Materials/ShrubBarkInstanced.mat");
            var leaf = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Materials/ShrubLeafInstanced.mat");
            Assert.That(cs, Is.Not.Null); Assert.That(bark, Is.Not.Null); Assert.That(leaf, Is.Not.Null);
            var sys = new ShrubSystem(sp, cs, bark, leaf, null, new ShrubSystemSettings { instanceCapacity = 4, windPool = 2 });
            variant = sys.AddVariant(11u);
            Assert.That(variant, Is.GreaterThanOrEqualTo(0));
            return sys;
        }

        static void Free(ShrubData d)
        {
            if (d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        static ShrubSegFrame[] ReadFrames(ShrubSystem sys, int instance, int n)
        {
            var buf = sys.Frames(instance, out int first);
            Assert.That(buf, Is.Not.Null, "the instance has a wind slot (the test camera is at it)");
            var f = new ShrubSegFrame[n];
            buf.GetData(f, 0, first, n);
            return f;
        }

        static bool Same(ShrubSegFrame x, ShrubSegFrame y) =>
            Same(x.q0, y.q0) && Same(x.q1, y.q1) && Same(x.pivot, y.pivot) && Same(x.q0Prev, y.q0Prev) && Same(x.q1Prev, y.q1Prev) && Same(x.pivotPrev, y.pivotPrev);

        // Item 7 (UNRUN offline; for the weather session in the Editor): CSStep's frames at load 0 (bends 1) are bit for bit
        // those at bends 0 (load 12), and a loaded bends-1 run differs (the test can see a droop). 2 s of stepping, a slot
        // each (the camera at the trees), no wind field (rest + springs: the snow path is what differs).
        [Test, Category("GPU")]
        public void System_FramesAtLoadZero_MatchBendsZero()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            Assert.That(sp, Is.Not.Null);
            var limp = Object.Instantiate(sp); limp.snowBends = 1f;
            var stiff = Object.Instantiate(sp); stiff.snowBends = 0f;
            var camGo = new GameObject("snow test camera");
            var cam = camGo.AddComponent<Camera>();
            camGo.transform.position = new Vector3(0f, 1.5f, -4f);
            float oldSnow = Shader.GetGlobalFloat("_TreeSnow");
            Shader.SetGlobalFloat("_TreeSnow", 0f);
            ShrubSystem a = null, b = null, c = null;
            try
            {
                a = NewHazelSystem(limp, out int va); b = NewHazelSystem(stiff, out int vb); c = NewHazelSystem(limp, out int vc);
                int ia = a.AddInstance(va, Vector3.zero, Quaternion.identity, 1f);
                int ib = b.AddInstance(vb, Vector3.zero, Quaternion.identity, 1f);
                int ic = c.AddInstance(vc, Vector3.zero, Quaternion.identity, 1f);
                a.SetSnow(ia, 0f); b.SetSnow(ib, 12f); c.SetSnow(ic, 12f);
                foreach (var s in new[] { a, b, c }) { s.statsCamera = cam; s.stepWhenNotPlaying = true; s.collectStats = false; }
                for (int k = 0; k < 120; k++) { a.Tick(1f / 60f); b.Tick(1f / 60f); c.Tick(1f / 60f); }
                var built = ShrubBuild.Build(sp, 11u);
                int n = built.Segments.Length;
                Free(built);
                var fa = ReadFrames(a, ia, n); var fb = ReadFrames(b, ib, n); var fc = ReadFrames(c, ic, n);
                int differ = 0;
                for (int i = 0; i < n; i++)
                {
                    Assert.IsTrue(Same(fa[i], fb[i]), "load 0 == bends 0: segment " + i);
                    if (!Same(fa[i], fc[i])) differ++;
                }
                Assert.That(differ, Is.GreaterThan(0), "a loaded, bending tree droops (else the comparison above proves nothing)");
                Assert.That(a.SnowPosesBuilt, Is.False, "no tree with snow in a: no far poses built (zero cost)");
            }
            finally
            {
                a?.Dispose(); b?.Dispose(); c?.Dispose();
                Object.DestroyImmediate(camGo); Object.DestroyImmediate(limp); Object.DestroyImmediate(stiff);
                Shader.SetGlobalFloat("_TreeSnow", oldSnow);
            }
        }

        // Item 2 (UNRUN offline): CSSnowPose's poses == the CPU twin ShrubWindModel.SnowPoses (no slots: the far path only)
        [Test, Category("GPU")]
        public void System_SnowPoses_MatchCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            Assert.That(sp, Is.Not.Null);
            ShrubSystem sys = null;
            try
            {
                sys = NewHazelSystem(sp, out int v);
                int i = sys.AddInstance(v, Vector3.zero, Quaternion.identity, 1f);
                sys.Tick(0f);
                Assert.That(sys.SnowPosesBuilt, Is.False, "no snow: nothing built");
                sys.SetSnow(i, 9f);
                sys.Tick(0f);
                Assert.That(sys.SnowPosesBuilt, Is.True);
                Assert.That(sys.SnowPad, Is.GreaterThan(0f), "the cull boxes grow by the droop");
                var d = ShrubBuild.Build(sp, 11u);
                int n = d.Segments.Length;
                var cpu = ShrubWindModel.SnowPoses(d, sp.snowHolds, Mathf.Clamp01(sp.snowBends), 0f);   // no global: level 4 = rest
                Free(d);
                var gpu = new Vector4[sys.SnowPoses.count];
                sys.SnowPoses.GetData(gpu);
                int total = gpu.Length / (3 * ShrubSnowDroop.PoseStored);
                float worst = 0f;
                for (int lv = 0; lv < ShrubSnowDroop.PoseStored; lv++)
                    for (int j = 0; j < n; j++)
                    {
                        int k = (lv * total + j) * 3;   // one variant: first segment 0
                        var f = cpu[lv][j];
                        worst = Mathf.Max(worst, (gpu[k] - f.q0).magnitude, (gpu[k + 1] - f.q1).magnitude);
                        worst = Mathf.Max(worst, ((Vector3)gpu[k + 2] - f.pivot).magnitude);
                    }
                Assert.That(worst, Is.LessThan(2e-4f), "GPU poses = the CPU twin");
            }
            finally { sys?.Dispose(); }
        }

        // Items 1 + 2 through the CPU mirror of CSStep: a hand-back from a driven pose (its frames kept) starts at the
        // droop (no jump to rest), and a fresh slot starts at the far pose the tree drew without one.
        [Test]
        public void WindStep_HandBackAndFarEdgeDoNotJump()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            Assert.That(sp, Is.Not.Null);
            ShrubData d = ShrubBuild.Build(sp, 11u);
            try
            {
                int n = d.Segments.Length;
                float dt = 1f / 60f, load = 9f, holds = 14f;
                System.Func<Vector3, Vector4> calm = p => Vector4.zero;
                // settle a droop (ramp 1), then hand back: frames kept, reset, ramp 0
                var st = ShrubWindModel.CreateState(d);
                var snow = new ShrubWindModel.Snow { load = load, bends = 1f };
                ShrubWindModel.Step(d, st, calm, dt, 0f, true, null, null, 0f, snow);
                for (int k = 0; k < 600; k++) ShrubWindModel.Step(d, st, calm, dt, k * dt, false, null, null, 0f, snow);
                var before = (ShrubWindModel.Frame[])st.frames.Clone();
                var back = new ShrubWindModel.Snow { load = load, bends = 1f, fromPose = true, ramp = 0f };
                ShrubWindModel.Step(d, st, calm, dt, 10f, true, null, null, 0f, back);
                float jump = 0f;
                for (int i = 0; i < n; i++) jump = Mathf.Max(jump, Vector3.Angle(ShrubWindModel.QRotate(before[i].q1, d.Segments[i].Axis), ShrubWindModel.QRotate(st.frames[i].q1, d.Segments[i].Axis)));
                Assert.That(jump, Is.LessThan(0.5f), "hand-back: the first frame stays at the droop (deg)");
                // a fresh slot at a pose level (holds x 2/3): its first frame is the far pose
                var levels = ShrubWindModel.SnowPoses(d, holds, 1f, 0f);
                float lvLoad = holds * 2f / 3f;
                var far = ShrubWindModel.SnowFarPose(d, levels, new Vector4(lvLoad, 0f, lvLoad, 0f), holds, 0f);
                var fresh = ShrubWindModel.CreateState(d);
                var seed = new ShrubWindModel.Snow { load = lvLoad, bends = 1f, ramp = 0f, farPose = far };
                ShrubWindModel.Step(d, fresh, calm, dt, 0f, true, null, null, 0f, seed);
                float edge = 0f;
                for (int i = 0; i < n; i++) edge = Mathf.Max(edge, (ShrubWindModel.MovePoint(fresh.frames[i], d.Segments[i], 1f, d.Segments[i].End) - ShrubWindModel.MovePoint(far[i], d.Segments[i], 1f, d.Segments[i].End)).magnitude);
                Assert.That(edge, Is.LessThan(1e-3f), "wind-range edge at a pose level: the slot starts where the far tree was (m)");
                // a tree on the global (record < 0) draws level 4, built at the global: exact whatever the load
                float g = 0.55f * holds;
                var levelsG = ShrubWindModel.SnowPoses(d, holds, 1f, g);
                var farG = ShrubWindModel.SnowFarPose(d, levelsG, ShrubSnowBook.Default, holds, g);
                var freshG = ShrubWindModel.CreateState(d);
                ShrubWindModel.Step(d, freshG, calm, dt, 0f, true, null, null, 0f, new ShrubWindModel.Snow { load = g, bends = 1f, ramp = 0f, farPose = farG });
                float edgeG = 0f;
                for (int i = 0; i < n; i++) edgeG = Mathf.Max(edgeG, (ShrubWindModel.MovePoint(freshG.frames[i], d.Segments[i], 1f, d.Segments[i].End) - ShrubWindModel.MovePoint(farG[i], d.Segments[i], 1f, d.Segments[i].End)).magnitude);
                Assert.That(edgeG, Is.LessThan(1e-3f), "on the global, between the fixed levels: still no jump (m)");
                // fix round 2: a per-instance load between two stored levels (the far pose's chord blend): the slot's frames
                // start at the far pose (draw 0) and ease to its own; no per-frame move above 5 cm
                float mid = 0.5f * holds;
                var farM = ShrubWindModel.SnowFarPose(d, levels, new Vector4(mid, 0f, mid, 0f), holds, 0f);
                var freshM = ShrubWindModel.CreateState(d);
                float draw = ShrubSystemCpu.SlotDrawStep(0f, -1f, dt);
                var snM = new ShrubWindModel.Snow { load = mid, bends = 1f, ramp = 0f, farPose = farM, draw = ShrubSystemCpu.SlotDrawWeight(draw) };
                ShrubWindModel.Step(d, freshM, calm, dt, 0f, true, null, null, 0f, snM);
                float edgeM = 0f, stepM = 0f;
                for (int i = 0; i < n; i++) edgeM = Mathf.Max(edgeM, (ShrubWindModel.MovePoint(freshM.frames[i], d.Segments[i], 1f, d.Segments[i].End) - ShrubWindModel.MovePoint(farM[i], d.Segments[i], 1f, d.Segments[i].End)).magnitude);
                Assert.That(edgeM, Is.LessThan(5e-3f), "between two levels: the slot starts at the far pose (m)");
                var prevM = (ShrubWindModel.Frame[])freshM.frames.Clone();
                for (int k = 1; k <= 60; k++)
                {
                    draw = ShrubSystemCpu.SlotDrawStep(draw, -1f, dt); snM.draw = ShrubSystemCpu.SlotDrawWeight(draw);
                    snM.ramp = ShrubSystemCpu.SlotRamp(ShrubSystemCpu.SlotStartAge(true) + k * dt, -1f);
                    ShrubWindModel.Step(d, freshM, calm, dt, k * dt, false, null, null, 0f, snM);
                    for (int i = 0; i < n; i++) stepM = Mathf.Max(stepM, (ShrubWindModel.MovePoint(freshM.frames[i], d.Segments[i], 1f, d.Segments[i].End) - ShrubWindModel.MovePoint(prevM[i], d.Segments[i], 1f, d.Segments[i].End)).magnitude);
                    prevM = (ShrubWindModel.Frame[])freshM.frames.Clone();
                }
                Assert.That(draw, Is.EqualTo(1f), "its own frames after SlotDrawSeconds");
                Assert.That(stepM, Is.LessThan(0.05f), "eased, not a jump (m per frame)");
            }
            finally
            {
                if (d.Bark != null) Object.DestroyImmediate(d.Bark);
                if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
            }
        }
    }
}
