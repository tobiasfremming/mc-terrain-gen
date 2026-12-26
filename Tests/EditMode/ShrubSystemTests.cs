using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // ShrubSystem's CPU half (ShrubSystemCpu; shrub GPU system plan, Task 5): packing, the instance bound that must hold
    // every wind pose, and the wind-slot assignment. One seed per test; the GPU path is the user's look pass.
    public class ShrubSystemTests
    {
        const string SpeciesPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";

        static ShrubData Build(uint seed)
        {
            var s = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(SpeciesPath);
            Assert.That(s, Is.Not.Null, SpeciesPath);
            return ShrubBuild.Build(s, seed);
        }

        static void Release(ShrubData d)
        {
            if (d == null) return;
            if (d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        [Test]
        public void Records_Strides()
        {
            Assert.That(Marshal.SizeOf<ShrubVariant>(), Is.EqualTo(ShrubVariant.Stride).And.EqualTo(64));
            Assert.That(Marshal.SizeOf<ShrubInstance>(), Is.EqualTo(ShrubInstance.Stride).And.EqualTo(48));
            Assert.That(Marshal.SizeOf<ShrubTube>(), Is.EqualTo(ShrubTube.Stride).And.EqualTo(32));
            Assert.That(Marshal.SizeOf<ShrubPart>(), Is.EqualTo(ShrubPart.Stride).And.EqualTo(32));
            Assert.That(Marshal.SizeOf<ShrubPart>(), Is.EqualTo(Marshal.SizeOf<ShrubLeaf>()), "the leaf cull reads a part as a leaf");
        }

        // Berries and flowers (bramble plan 2026-12-22 Task 3): Pack concatenates the parts and gives each variant a part
        // range (the part variant table: firstLeaf / leafCount = the parts', everything else the variant's); the hazel has none.
        [Test]
        public void Pack_PartsAndPartVariants()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>("Assets/TerrainGen/Config/Shrub/BrambleShrub.asset");
            Assert.That(sp, Is.Not.Null);
            ShrubData a = ShrubBuild.Build(sp, 5u), b = ShrubBuild.Build(sp, 17u), h = Build(11u);
            try
            {
                var p = ShrubSystemCpu.Pack(new[] { a, h, b });
                Assert.That(p.parts.Length, Is.EqualTo(a.Parts.Length + b.Parts.Length));
                Assert.That(p.maxParts, Is.EqualTo(Mathf.Max(a.Parts.Length, b.Parts.Length)));
                Assert.That(p.partVariants[0].firstLeaf, Is.EqualTo(0));
                Assert.That(p.partVariants[0].leafCount, Is.EqualTo(a.Parts.Length));
                Assert.That(p.partVariants[1].leafCount, Is.EqualTo(0), "hazel: no parts");
                Assert.That(p.partVariants[2].firstLeaf, Is.EqualTo(a.Parts.Length));
                Assert.That(p.partVariants[2].firstSegment, Is.EqualTo(p.variants[2].firstSegment));
                Assert.That(p.partVariants[2].restExtents, Is.EqualTo(p.variants[2].restExtents));
                Assert.That(p.parts[a.Parts.Length], Is.EqualTo(b.Parts[0]));
                var hp = ShrubSystemCpu.Pack(new[] { h });
                Assert.That(hp.maxParts, Is.EqualTo(0));
            }
            finally { Release(a); Release(b); Release(h); }
        }

        [Test]
        public void Pack_OffsetsAreCumulativeAndLocal()
        {
            ShrubData a = Build(11u), b = Build(23u);
            try
            {
                var p = ShrubSystemCpu.Pack(new[] { a, b });
                ShrubVariant v0 = p.variants[0], v1 = p.variants[1];
                Assert.That(v0.firstSegment, Is.Zero);
                Assert.That(v1.firstSegment, Is.EqualTo(v0.segmentCount));
                Assert.That(v1.firstDepth, Is.EqualTo(v0.depthCount));
                Assert.That(v1.firstVolume, Is.EqualTo(v0.volumeCount));
                Assert.That(v1.firstLeaf, Is.EqualTo(v0.leafCount));
                Assert.That(v0.segmentCount, Is.EqualTo(a.Segments.Length));
                Assert.That(v1.leafCount, Is.EqualTo(b.Leaves.Length));
                Assert.That(p.segments.Length, Is.EqualTo(a.Segments.Length + b.Segments.Length));
                Assert.That(p.leaves.Length, Is.EqualTo(a.Leaves.Length + b.Leaves.Length));
                foreach (var v in p.variants)
                {
                    for (int i = 0; i < v.segmentCount; i++)
                        Assert.That(p.segments[v.firstSegment + i].parent, Is.LessThan(v.segmentCount), "segment parent is local");
                    for (int i = 0; i < v.leafCount; i++)
                    {
                        var l = p.leaves[v.firstLeaf + i];
                        Assert.That((int)(l.segmentT & 0xFFFFFu), Is.LessThan(v.segmentCount), "leaf segment id is local");
                        Assert.That(l.Volume, Is.LessThan(v.volumeCount), "leaf volume id is local");
                    }
                    Assert.That(p.segStride, Is.GreaterThanOrEqualTo(v.segmentCount));
                    Assert.That(p.volStride, Is.GreaterThanOrEqualTo(v.volumeCount));
                    Assert.That(p.maxLeaves, Is.GreaterThanOrEqualTo(v.leafCount));
                }
                Assert.That(p.segStride % 64, Is.Zero);
                Assert.That(p.volStride % 64, Is.Zero);
                Assert.That(p.tubes.Length, Is.EqualTo((a.Tubes?.Length ?? 0) + (b.Tubes?.Length ?? 0)));
            }
            finally { Release(a); Release(b); }
        }

        // Review Focus 5: an over-budget variant must be refused, not packed with aliased 16-bit ids.
        [Test]
        public void Pack_RejectsOverBudget()
        {
            var big = new ShrubData { Segments = new ShrubSegment[65536] };
            Assert.Throws<System.ArgumentException>(() => ShrubSystemCpu.Pack(new[] { big }));
        }

        // Built without its finest bark a plant is whole but for that one mesh; its rings are kept, and the numbers outlive the arrays
        [Test]
        public void Bark_NearMeshCanWait()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>("Assets/TerrainGen/Config/Shrub/HazelShrub.asset");
            ShrubData d = ShrubBuild.BuildMaths(ShrubBuild.Job(sp, 11u)), all = Build(11u);
            try
            {
                var want = ShrubCut.RingSpans(d.BarkGeometry, d.Segments.Length);
                ShrubBuild.CreateMeshes(d, "test", false);
                Assert.That(d.Bark == null, Is.True); Assert.That(d.BarkLods.Length, Is.EqualTo(all.BarkLods.Length));
                Assert.That(d.BarkLods[0].vertexCount, Is.EqualTo(all.BarkLods[0].vertexCount));
                d.LetGoOfBark();
                Assert.That(d.BarkGeometry, Is.Null); Assert.That(d.KeptRings[0], Is.EqualTo(want)); Assert.That(d.BarkLods[0].isReadable, Is.False);
                Assert.That(ShrubSystemCpu.Pack(new[] { d }).leaves.Length, Is.EqualTo(all.Leaves.Length), "it can still be packed");
                var n = d.NumbersOnly();
                Assert.That(n.Height, Is.EqualTo(d.Height)); Assert.That(n.Segments, Is.Null); Assert.That(d.Segments, Is.Not.Null);
            }
            finally { Release(d); Release(all); }
        }

        // Review Focus 3: a shrub at the screen edge in a gust must not be instance-culled while a tip is on screen.
        [Test]
        public void InstanceBounds_HoldWindPose()
        {
            ShrubData d = Build(11u);
            try
            {
                var p = ShrubSystemCpu.Pack(new[] { d });
                var pos = new Vector3(3f, 1f, -2f);
                Quaternion rot = Quaternion.Euler(0f, 40f, 0f);
                const float scale = 1.2f;
                Bounds b = ShrubSystemCpu.InstanceBounds(p.variants[0], pos, rot, scale);

                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, x => Vector4.zero, dt, 0f, true);
                // 30 m/s, full gust, in object space (the instance's yaw does not matter for the box test: it holds any pose)
                for (int k = 0; k < 180; k++) ShrubWindModel.Step(d, st, x => new Vector4(30f, 0f, 0f, 1f), dt, k * dt, false);

                void Inside(Vector3 obj, float r, string what)
                {
                    Vector3 w = pos + rot * (obj * scale);
                    Vector3 lo = b.min + Vector3.one * (r * scale), hi = b.max - Vector3.one * (r * scale);
                    bool ok = w.x >= lo.x - 1e-4f && w.y >= lo.y - 1e-4f && w.z >= lo.z - 1e-4f
                           && w.x <= hi.x + 1e-4f && w.y <= hi.y + 1e-4f && w.z <= hi.z + 1e-4f;
                    Assert.That(ok, what + " at " + w + " (r " + r * scale + ") outside " + b);
                }
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    Inside(ShrubWindModel.LinePoint(d, st, i, 0f), 0f, "segment " + i + " t 0");
                    Inside(ShrubWindModel.LinePoint(d, st, i, 1f), 0f, "segment " + i + " t 1");
                }
                for (int i = 0; i < d.Leaves.Length; i++)
                {
                    var l = d.Leaves[i];
                    Inside(ShrubWindModel.LeafBase(d, st, l), l.PetioleLength + l.BladeLength, "leaf " + i);
                }
            }
            finally { Release(d); }
        }

        // Review Focus 4: walking toward / away from shrubs must not pop: nearest first, stable while in range, a slot that
        // leaves the range ramps its wind out and is held until ReleaseSeconds before it is freed.
        [Test]
        public void WindSlots_NearestFirstAndStable()
        {
            const int n = 10, pool = 4;
            var pos = new Vector3[n];
            var alive = new bool[n];
            for (int i = 0; i < n; i++) { pos[i] = new Vector3(3f * i, 0f, 0f); alive[i] = true; }
            var slotOf = new int[n];
            for (int i = 0; i < n; i++) slotOf[i] = -1;
            var inst = new[] { -1, -1, -1, -1 };
            var age = new float[pool];
            var leave = new[] { -1f, -1f, -1f, -1f };
            void Assign(Vector3 e, float dt) => ShrubSystemCpu.AssignWindSlots(e, pos, alive, 20f, pool, slotOf, inst, age, leave, dt);

            // eye 14 m off the line: instances 0..4 within 20 m, the four nearest (0, 1, 2, 3) get slots
            var eye = new Vector3(0f, 0f, 14f);
            Assign(eye, 0.5f);
            for (int i = 0; i < n; i++) Assert.That(slotOf[i] >= 0, Is.EqualTo(i < 4), "first pick, instance " + i);
            for (int s = 0; s < pool; s++) Assert.That(age[s], Is.Zero);
            var first = (int[])slotOf.Clone();

            // 1 m along: every assignment kept, ages grow
            eye += new Vector3(1f, 0f, 0f);
            Assign(eye, 0.5f);
            Assert.That(slotOf, Is.EqualTo(first), "a 1 m step keeps every slot");
            for (int s = 0; s < pool; s++) Assert.That(age[s], Is.EqualTo(0.5f));

            // 15 m along (eye x 16): instance 0 is 21.3 m away. It is NOT freed yet: it ramps out (held, ramp 1 -> 0 over
            // RampOutSeconds), 1, 2, 3 stay in range; the pool is full, so instance 5 (x 15, the nearest unslotted) waits
            eye += new Vector3(15f, 0f, 0f);
            int s0 = first[0];
            Assign(eye, 0.5f);
            Assert.That(slotOf[0], Is.EqualTo(s0), "leaving: the slot is held while it ramps out");
            Assert.That(leave[s0], Is.EqualTo(0f), "ramp-out starts");
            Assert.That(slotOf[5], Is.EqualTo(-1), "no free slot yet");
            Assert.That(ShrubSystemCpu.SlotRamp(age[s0], leave[s0]), Is.EqualTo(ShrubSystemCpu.WindRamp(age[s0])).Within(1e-6f), "the ramp-out starts from the level it had");
            Assign(eye, 0.5f);
            float mid = ShrubSystemCpu.SlotRamp(age[s0], leave[s0]);
            Assert.That(mid, Is.GreaterThan(0f).And.LessThan(1f), "half way out");
            Assign(eye, 1f);   // 1.5 s out: no wind, still held while the springs settle
            Assert.That(slotOf[0], Is.EqualTo(s0), "held while settling");
            Assert.That(ShrubSystemCpu.SlotRamp(age[s0], leave[s0]), Is.EqualTo(0f), "ramped out");
            for (int i = 1; i < 4; i++) Assert.That(slotOf[i], Is.EqualTo(first[i]), "in range: kept, instance " + i);

            // past ReleaseSeconds: freed, and the newly nearest (instance 5) takes it with age 0
            Assign(eye, ShrubSystemCpu.ReleaseSeconds);
            Assert.That(slotOf[0], Is.EqualTo(-1), "instance 0 freed after the ramp-out");
            Assert.That(slotOf[5], Is.EqualTo(s0), "the newly nearest takes the freed slot");
            Assert.That(age[s0], Is.Zero, "a new slot starts at age 0");
            Assert.That(leave[s0], Is.EqualTo(-1f));
            Assert.That(inst[s0], Is.EqualTo(5));
            for (int i = 0; i < n; i++) if (i != 5 && (i < 1 || i > 3)) Assert.That(slotOf[i], Is.EqualTo(-1), "unslotted " + i);

            // two slots at once: eye x 22 puts instances 1 (23.6 m) and 2 (21.3 m) out of range, 3 (19.1 m) and 5 stay;
            // after the release the two nearest unslotted (7 at 14.04 m, 8 at 14.14 m) take slots 1 and 2 in slot order
            eye = new Vector3(22f, 0f, 14f);
            int s1 = first[1], s2 = first[2];
            Assign(eye, 0.5f);
            Assert.That(slotOf[1], Is.EqualTo(s1)); Assert.That(slotOf[2], Is.EqualTo(s2));
            Assign(eye, ShrubSystemCpu.ReleaseSeconds);
            Assert.That(slotOf[1], Is.EqualTo(-1)); Assert.That(slotOf[2], Is.EqualTo(-1));
            Assert.That(slotOf[3], Is.EqualTo(first[3]), "still in range");
            Assert.That(slotOf[5], Is.EqualTo(s0), "still in range");
            Assert.That(slotOf[System.Math.Min(s1, s2) == s1 ? 7 : 8], Is.EqualTo(s1));
            Assert.That(slotOf[System.Math.Min(s1, s2) == s1 ? 8 : 7], Is.EqualTo(s2));

            // hysteresis: a leaving instance that comes back keeps its slot and ramps in from where it was
            eye = new Vector3(30f, 0f, 14f);           // instance 3 (x 9): 25.0 m, leaving
            Assign(eye, 0.5f);
            Assign(eye, 0.5f);                          // half ramped out
            float before = ShrubSystemCpu.SlotRamp(age[first[3]], leave[first[3]]);
            eye = new Vector3(16f, 0f, 14f);            // 15.7 m: within windDistance - ReentryHysteresis
            Assign(eye, 0f);
            Assert.That(slotOf[3], Is.EqualTo(first[3]), "re-entry keeps the slot");
            Assert.That(leave[first[3]], Is.EqualTo(-1f));
            Assert.That(ShrubSystemCpu.SlotRamp(age[first[3]], leave[first[3]]), Is.EqualTo(before).Within(1e-4f), "no jump on re-entry");

            Assert.That(ShrubSystemCpu.WindRamp(0f), Is.EqualTo(0f));
            Assert.That(ShrubSystemCpu.WindRamp(1f), Is.EqualTo(1f));
            float prev = 0f;
            for (int k = 0; k <= 100; k++)
            {
                float r = ShrubSystemCpu.WindRamp(k / 100f);
                Assert.That(r, Is.GreaterThanOrEqualTo(prev), "ramp non-decreasing");
                prev = r;
            }
        }

        // Review minor (Task 5): an instance that leaves while still ramping in (age < 1) and comes back must continue from
        // the wind level it had (smoothstep is not multiplicative: the new age is its inverse of that level).
        [Test]
        public void WindSlots_ReentryWhileRampingInIsContinuous()
        {
            var pos = new[] { new Vector3(0f, 0f, 0f) };
            var alive = new[] { true };
            var slotOf = new[] { -1 };
            var inst = new[] { -1 };
            var age = new float[1];
            var leave = new[] { -1f };
            void Assign(Vector3 e, float dt) => ShrubSystemCpu.AssignWindSlots(e, pos, alive, 20f, 1, slotOf, inst, age, leave, dt);

            Assign(new Vector3(5f, 0f, 0f), 0f);       // slotted, age 0
            Assert.That(slotOf[0], Is.EqualTo(0));
            Assign(new Vector3(5f, 0f, 0f), 0.4f);     // age 0.4: still ramping in
            Assign(new Vector3(25f, 0f, 0f), 0.1f);    // leaves (held)
            Assign(new Vector3(25f, 0f, 0f), 0.3f);    // 0.3 s into the ramp-out
            Assert.That(age[0], Is.LessThan(1f));
            float before = ShrubSystemCpu.SlotRamp(age[0], leave[0]);
            Assert.That(before, Is.GreaterThan(0f).And.LessThan(ShrubSystemCpu.WindRamp(0.4f)), "partly ramped out");
            Assign(new Vector3(5f, 0f, 0f), 0f);       // back within windDistance - ReentryHysteresis
            Assert.That(slotOf[0], Is.EqualTo(0), "keeps its slot");
            Assert.That(leave[0], Is.EqualTo(-1f));
            Assert.That(ShrubSystemCpu.SlotRamp(age[0], leave[0]), Is.EqualTo(before).Within(1e-4f), "no jump on re-entry at age < 1");
            for (int k = 0; k <= 20; k++)
                Assert.That(ShrubSystemCpu.WindRamp(ShrubSystemCpu.WindRampInverse(k / 20f)), Is.EqualTo(k / 20f).Within(1e-5f), "inverse " + k);
        }
        // ---- driven trees (GPU trees plan 2026-12-23, Task 7f; ShrubDriven.cs). UNRUN: written offline, the harness runs
        // the same checks (Program.cs Driven). ----
        [Test]
        public void Driven_PoseRecordsAndUnchangedStrides()
        {
            Assert.That(Marshal.SizeOf<ShrubSegFrame>(), Is.EqualTo(ShrubSegFrame.Stride).And.EqualTo(96));
            Assert.That(Marshal.SizeOf<ShrubVolState>(), Is.EqualTo(ShrubVolState.Stride).And.EqualTo(96));
            Assert.That((int)Marshal.OffsetOf<ShrubSegFrame>("pivot"), Is.EqualTo(32));
            Assert.That((int)Marshal.OffsetOf<ShrubSegFrame>("q0Prev"), Is.EqualTo(48));
            Assert.That((int)Marshal.OffsetOf<ShrubSegFrame>("pivotPrev"), Is.EqualTo(80));
            Assert.That((int)Marshal.OffsetOf<ShrubVolState>("attach"), Is.EqualTo(32));
            Assert.That((int)Marshal.OffsetOf<ShrubVolState>("windPrev"), Is.EqualTo(80));
            Assert.That(Marshal.SizeOf<ShrubLeaf>(), Is.EqualTo(32));
            Assert.That(Marshal.SizeOf<ShrubSegment>(), Is.EqualTo(80));
            Assert.That(Marshal.SizeOf<ShrubTube>(), Is.EqualTo(32));
        }

        [Test]
        public void Driven_PinTakesTheFarthestUnpinnedFalseWhenAllPinned()
        {
            var book = new ShrubDrivenBook(4, 2, 8);
            var slotOf = new[] { -1, -1, -1, -1 };
            var inst = new[] { -1, -1 };
            var pos = new[] { new Vector3(500f, 0f, 0f), Vector3.zero, new Vector3(2f, 0f, 0f), new Vector3(900f, 0f, 0f) };
            Assert.That(book.Pin(0, slotOf, inst, pos, Vector3.zero, out int e0), Is.EqualTo(0)); Assert.That(e0, Is.EqualTo(-1));
            inst[1] = 3; slotOf[3] = 1;                       // the wind gave slot 1 to instance 3 (swaying)
            Assert.That(book.Pin(1, slotOf, inst, pos, Vector3.zero, out int e1), Is.EqualTo(1), "a full pool gives up an unpinned slot");
            Assert.That(e1, Is.EqualTo(3)); Assert.That(slotOf[3], Is.EqualTo(-1)); Assert.That(inst[1], Is.EqualTo(1));
            Assert.That(book.Pin(2, slotOf, inst, pos, Vector3.zero, out int e2), Is.EqualTo(-1), "every slot pinned: false");
            Assert.That(e2, Is.EqualTo(-1)); Assert.That(inst[0], Is.EqualTo(0)); Assert.That(inst[1], Is.EqualTo(1));
            // the allocator keeps a pinned slot at any distance
            var alive = new[] { true, true, true, true };
            ShrubSystemCpu.AssignWindSlots(Vector3.zero, pos, alive, 20f, 2, slotOf, inst, new float[2], new[] { -1f, -1f }, 5f, book.PinnedSlots);
            Assert.That(slotOf[0], Is.EqualTo(0)); Assert.That(slotOf[1], Is.EqualTo(1));
            Assert.That(book.Unpin(0, slotOf), Is.EqualTo(0));
            Assert.That(book.Pinned(0), Is.False);
        }

        [Test]
        public void Driven_CutPoolFullAndRanges()
        {
            var book = new ShrubDrivenBook(ShrubDrivenBook.CutPool + 1, 1, 4);
            Assert.That(book.SetRanges(0, new uint[4], 4, out _), Is.False, "no record yet");
            for (int i = 0; i < ShrubDrivenBook.CutPool; i++) Assert.That(book.ReserveCut(i, out _), Is.True);
            Assert.That(book.ReserveCut(ShrubDrivenBook.CutPool, out _), Is.False, "pool full");
            Assert.That(book.SetRanges(ShrubDrivenBook.CutPool, new uint[4], 4, out _), Is.False);
            Assert.That(book.SetRanges(0, new uint[5], 5, out _), Is.False, "past the stride");
            book.ClearCut(7);
            Assert.That(book.ReserveCut(ShrubDrivenBook.CutPool, out int r), Is.True);
            Assert.That(r, Is.EqualTo(7));
        }

        [Test]
        public void Driven_PackRangeRoundTrips()
        {
            // the word (fix round 2): from bits 0-11 | to bits 12-23 | run bits 24-31; q 0..4094 = q / 4096, 4095 = 1
            Assert.That(ShrubSystem.PackRange(0f, 1f), Is.EqualTo(ShrubCut.Whole));
            Assert.That(ShrubCut.Whole, Is.EqualTo(0x00FFF000u));
            Assert.That(ShrubSystem.PackRange(0.5f, 1f, 3), Is.EqualTo(2048u | 4095u << 12 | 3u << 24));
            Assert.That(ShrubSystem.PackRange(0f, 0.25f, 255), Is.EqualTo(1024u << 12 | 255u << 24));
            foreach (float a in new[] { 0f, 0.25f, 0.35f, 0.5f, 0.999f, 1f })
                foreach (float b in new[] { 0f, 0.125f, 0.6f, 1f })
                    foreach (int run in new[] { 0, 1, 255 })
                    {
                        uint w = ShrubSystem.PackRange(a, b, run);
                        ShrubCut.UnpackRange(w, out float s, out float e);
                        Assert.That(s, Is.EqualTo(a).Within(1f / 8192f + 1e-7f)); Assert.That(e, Is.EqualTo(b).Within(1f / 8192f + 1e-7f));
                        Assert.That(ShrubCut.RunOf(w), Is.EqualTo(run));
                        Assert.That(ShrubCut.PackRange(s, e, ShrubCut.RunOf(w)), Is.EqualTo(w), "exact on a second trip");
                        Assert.That(ShrubCut.Keeps(w, 0.3f), Is.EqualTo(ShrubCut.Keeps(ShrubSystem.PackRange(a, b), 0.3f)), "the run plays no part");
                    }
            Assert.That(ShrubCut.Keeps(ShrubSystem.PackRange(0.5f, 0.5f), 0.5f), Is.False, "start >= end: hidden");
        }

        [Test]
        public void Driven_PieceLimitAndForget()
        {
            var book = new ShrubDrivenBook(8, 2, 4);
            Assert.That(book.CanAddPiece(0), Is.True); book.AddPiece(0, 1); book.ReserveCut(1, out _);
            Assert.That(book.CanAddPiece(0), Is.True); book.AddPiece(0, 2); book.ReserveCut(2, out _);
            Assert.That(book.CanAddPiece(0), Is.False, "at most two");
            book.Forget(1);
            Assert.That(book.SourceOf(1), Is.EqualTo(-1)); Assert.That(book.CutOf(1), Is.EqualTo(-1));
            Assert.That(book.CanAddPiece(0), Is.True);
            Assert.That(book.CutsUsed, Is.EqualTo(1));
            book.Forget(0);   // the source goes first (fix round 1): piece 2 is an orphan, still a piece
            Assert.That(book.SourceOf(2), Is.EqualTo(-1)); Assert.That(book.IsPiece(2), Is.True);
            book.Forget(2);
            Assert.That(book.IsPiece(2), Is.False); Assert.That(book.CutsUsed, Is.Zero);
        }
    }
}
