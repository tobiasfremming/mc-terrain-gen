using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ChunkKey = MCChunkManager.ChunkKey;
using Kind = LodSwapPlanner.Kind;

namespace TerrainGen.Tests
{
    // The LOD-swap commit (seam fix 2026-12-19, LodSwapPlanner + MCChunkManager).
    // Written while the Editor was busy compiling shaders: not yet run in
    // Unity. The same file was compiled and run offline against the real
    // UnityEngine.CoreModule (see .superpowers/sdd/water-look-fixes/seam-swap-report.md).
    public class LodSwapPlannerTests
    {
        static ChunkKey K(int level, int x, int y, int z) => new ChunkKey { level = level, coord = new Vector3Int(x, y, z) };

        readonly List<LodSwapPlanner.Member> _rel = new(), _rev = new(), _app = new();
        readonly List<LodSwapPlanner.Stall> _stalls = new();

        void Sweep(LodSwapPlanner p, Func<ChunkKey, bool> ready, float now = 0f, float stall = 100f)
        {
            _rel.Clear(); _rev.Clear(); _app.Clear(); _stalls.Clear();
            p.Sweep((k, kind, mask) => kind == Kind.Remove || ready(k), now, stall, _rel, _rev, _app, _stalls);
        }

        static bool Has(List<LodSwapPlanner.Member> list, ChunkKey k)
        {
            foreach (var m in list) if (m.key.Equals(k)) return true;
            return false;
        }

        [Test]
        public void TouchingCountsFacesEdgesAndCorners()
        {
            Assert.IsTrue(LodSwapPlanner.Touches(K(0, 0, 0, 0), K(0, 1, 0, 0)), "face");
            Assert.IsTrue(LodSwapPlanner.Touches(K(0, 0, 0, 0), K(0, 1, 1, 0)), "edge");
            Assert.IsTrue(LodSwapPlanner.Touches(K(0, 0, 0, 0), K(0, 1, 1, 1)), "corner");
            Assert.IsFalse(LodSwapPlanner.Touches(K(0, 0, 0, 0), K(0, 2, 0, 0)), "one chunk apart");
            // level 1 (0,0,0) spans level-0 [0,2]^3
            Assert.IsTrue(LodSwapPlanner.Touches(K(1, 0, 0, 0), K(0, 2, 2, 2)), "coarse corner");
            Assert.IsTrue(LodSwapPlanner.Touches(K(1, 0, 0, 0), K(0, 1, 1, 1)), "inside");
            Assert.IsFalse(LodSwapPlanner.Touches(K(1, 0, 0, 0), K(0, 3, 0, 0)), "coarse, apart");
            Assert.IsTrue(LodSwapPlanner.Touches(K(1, -1, 0, 0), K(0, 0, 0, 0)), "negative coords");
        }

        [Test]
        public void CornerContactJoinsComponentsAndAGapSplitsThem()
        {
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(0, 0, 0, 0), Kind.Remask, 1);
            p.Add(K(0, 1, 1, 1), Kind.Remask, 1);   // corner contact with the first
            p.Add(K(0, 5, 0, 0), Kind.Remask, 1);   // apart
            p.Build(Vector3.zero, 0f);
            Assert.AreEqual(2, p.ComponentCount);
            p.TryGetMember(K(0, 0, 0, 0), out var a);
            p.TryGetMember(K(0, 1, 1, 1), out var b);
            p.TryGetMember(K(0, 5, 0, 0), out var c);
            Assert.AreEqual(a.component, b.component);
            Assert.AreNotEqual(a.component, c.component);
        }

        [Test]
        public void ComponentCommitsOnlyWhenEveryMemberIsReady()
        {
            // a coarse chunk retires, its replacement is built hidden, and a
            // drawn neighbour must change its transition face with it
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(1, 0, 0, 0), Kind.Remove, 0);
            p.Add(K(0, 0, 0, 0), Kind.Add, 0);
            p.Add(K(1, 1, 0, 0), Kind.Remask, 2);
            p.Build(Vector3.zero, 0f);
            Assert.AreEqual(1, p.ComponentCount);

            var ready = new HashSet<ChunkKey> { K(0, 0, 0, 0) };
            Sweep(p, ready.Contains);
            Assert.AreEqual(0, _rel.Count + _rev.Count + _app.Count, "the remask is not ready: nothing may change");
            Assert.AreEqual(1, p.PendingComponents);

            ready.Add(K(1, 1, 0, 0));
            Sweep(p, ready.Contains);
            Assert.IsTrue(Has(_rel, K(1, 0, 0, 0)), "release");
            Assert.IsTrue(Has(_rev, K(0, 0, 0, 0)), "reveal");
            Assert.IsTrue(Has(_app, K(1, 1, 0, 0)), "apply the parked remask");
            Assert.AreEqual(0, p.PendingComponents);

            Sweep(p, ready.Contains);
            Assert.AreEqual(0, _rel.Count + _rev.Count + _app.Count, "a committed group is output once");
        }

        [Test]
        public void SharedNeighbourHoldsBothGroupsTogether()
        {
            // two retiring chunks that do not touch, joined through one drawn
            // neighbour that touches both: one group, one commit
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(1, 0, 0, 0), Kind.Remove, 0);   // level-0 [0,2]
            p.Add(K(1, 2, 0, 0), Kind.Remove, 0);   // level-0 [4,6]
            p.Add(K(0, 2, 0, 0), Kind.Remask, 3);   // [2,3]: touches the first
            p.Add(K(0, 3, 0, 0), Kind.Remask, 3);   // [3,4]: touches the second
            p.Build(Vector3.zero, 0f);
            Assert.AreEqual(1, p.ComponentCount);
            var ready = new HashSet<ChunkKey> { K(0, 2, 0, 0) };
            Sweep(p, ready.Contains);
            Assert.AreEqual(0, _rel.Count, "neither retiring chunk leaves while the shared neighbour waits");
            ready.Add(K(0, 3, 0, 0));
            Sweep(p, ready.Contains);
            Assert.AreEqual(2, _rel.Count);
            Assert.AreEqual(2, _app.Count);
        }

        [Test]
        public void NoTimeoutCommitsEarly()
        {
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(1, 0, 0, 0), Kind.Remove, 0);
            p.Add(K(0, 0, 0, 0), Kind.Add, 0);
            p.Build(Vector3.zero, 0f);
            Sweep(p, _ => false, now: 1000f, stall: 2f);
            Assert.AreEqual(0, _rel.Count + _rev.Count, "strict: no partial or timed-out commit");
            Assert.AreEqual(1, _stalls.Count, "a long wait is reported");
            Assert.AreEqual(1, _stalls[0].notReady);
            Assert.IsTrue(_stalls[0].example.Equals(K(0, 0, 0, 0)));
            Sweep(p, _ => false, now: 1001f, stall: 2f);
            Assert.AreEqual(0, _stalls.Count, "reported once per plan");
        }

        [Test]
        public void RemovesOnlyGroupCommitsAtOnce()
        {
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(2, 9, 0, 0), Kind.Remove, 0);   // fell off the far edge: nothing replaces it
            p.Build(Vector3.zero, 0f);
            Sweep(p, _ => false);
            Assert.AreEqual(1, _rel.Count);
        }

        [Test]
        public void PureAddGroupFillsInChunkByChunk()
        {
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(0, 0, 0, 0), Kind.Add, 0);
            p.Add(K(0, 1, 0, 0), Kind.Add, 0);
            p.Build(Vector3.zero, 0f);
            Assert.AreEqual(1, p.ComponentCount);
            var ready = new HashSet<ChunkKey> { K(0, 1, 0, 0) };
            Sweep(p, ready.Contains);
            Assert.AreEqual(1, _rev.Count, "nothing drawn changes: a ready add may appear alone");
            Assert.IsTrue(Has(_rev, K(0, 1, 0, 0)));
            ready.Add(K(0, 0, 0, 0));
            Sweep(p, ready.Contains);
            Assert.AreEqual(1, _rev.Count);
            Assert.AreEqual(0, p.PendingComponents);
        }

        [Test]
        public void ClockSurvivesARebuildWhileStillAMember()
        {
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(1, 0, 0, 0), Kind.Remove, 0);
            p.Add(K(0, 0, 0, 0), Kind.Add, 0);
            p.Build(Vector3.zero, 0f);
            p.Begin();
            p.Add(K(1, 0, 0, 0), Kind.Remove, 0);
            p.Add(K(0, 0, 0, 0), Kind.Add, 4);
            p.Build(Vector3.zero, 1f);
            Sweep(p, _ => true, now: 3f);
            Assert.AreEqual(2, _rel.Count + _rev.Count);
            foreach (var m in _rel) Assert.AreEqual(3.0, m.waited, 1e-6);
            foreach (var m in _rev) Assert.AreEqual(3.0, m.waited, 1e-6);
        }

        [Test]
        public void NearGroupsArePriorityAndRemovesAreNot()
        {
            var p = new LodSwapPlanner();
            p.Begin();
            p.Add(K(1, 0, 0, 0), Kind.Remove, 0);
            p.Add(K(0, 0, 0, 0), Kind.Add, 0);
            p.Add(K(0, 20, 0, 0), Kind.Add, 0);
            p.Build(new Vector3(0.5f, 0.5f, 0.5f), 0f);
            Assert.IsTrue(p.IsPriority(K(0, 0, 0, 0)));
            Assert.IsFalse(p.IsPriority(K(1, 0, 0, 0)), "removes have nothing to build");
            Assert.IsFalse(p.IsPriority(K(0, 20, 0, 0)));
            Assert.Less(p.ComponentDistSq(K(0, 0, 0, 0)), p.ComponentDistSq(K(0, 20, 0, 0)));
            Assert.IsTrue(float.IsPositiveInfinity(p.ComponentDistSq(K(0, 50, 0, 0))), "not a member");
        }

        [Test]
        public void HoldAndReadinessRules()
        {
            // MustHold(visible, hasMesh, meshMask, buildMask)
            Assert.IsTrue(LodSwapPlanner.MustHold(true, true, 1, 2), "drawn, mask changes: park");
            Assert.IsTrue(LodSwapPlanner.MustHold(true, false, 0, 2), "drawn, no recorded mask: park");
            Assert.IsFalse(LodSwapPlanner.MustHold(true, true, 2, 2), "drawn, same mask (an edit): apply");
            Assert.IsFalse(LodSwapPlanner.MustHold(false, true, 1, 2), "hidden: apply");

            // AddReady(exists, visible, hasMesh, meshMask, targetMask): built for the CURRENT mask
            Assert.IsTrue(LodSwapPlanner.AddReady(true, false, true, 5, 5));
            Assert.IsFalse(LodSwapPlanner.AddReady(true, false, true, 4, 5), "built under an earlier box move");
            Assert.IsFalse(LodSwapPlanner.AddReady(true, false, false, 0, 0), "not built");
            Assert.IsFalse(LodSwapPlanner.AddReady(false, false, false, 0, 0));

            // RemaskReady(parked, parkedMask, hasMesh, meshMask, targetMask)
            Assert.IsTrue(LodSwapPlanner.RemaskReady(true, 7, true, 1, 7));
            Assert.IsFalse(LodSwapPlanner.RemaskReady(true, 6, true, 1, 7), "parked for a stale mask");
            Assert.IsFalse(LodSwapPlanner.RemaskReady(false, 0, true, 1, 7));
        }

        // ---- the 3D state-machine walk (port of swap_model_commit.py) -------

        [TestCase(0.03f, 10000)]
        [TestCase(0.1f, 10000)]
        public void SeededWalkHasNoCracksHolesOrOverlaps(float speed, int frames)
        {
            var r = new LodSwapSim(seed: 1, speed: speed, failP: 0f).Run(frames);
            TestContext.WriteLine(r.ToString());
            Assert.AreEqual(0, r.mismatchFrames, "frames where a drawn chunk's mask disagrees with what is drawn around it");
            Assert.AreEqual(0, r.holeFrames, "holes");
            Assert.AreEqual(0, r.overlapFrames, "overlaps");
            Assert.Greater(r.commits, 100, "the walk must actually swap LOD rings");
            Assert.IsTrue(r.settled, "stopped, every build lands and every group commits");
        }

        [Test]
        public void SeededWalkWithApplyFailuresLosesNothing()
        {
            var r = new LodSwapSim(seed: 2, speed: 0.1f, failP: 0.02f).Run(4000);
            TestContext.WriteLine(r.ToString());
            Assert.Greater(r.applyFailures, 50, "the run must exercise the failure path");
            Assert.AreEqual(0, r.holeFrames, "holes");
            Assert.AreEqual(0, r.overlapFrames, "overlaps");
            if (r.giveUps == 0) Assert.AreEqual(0, r.mismatchFrames, "mismatches");
            Assert.IsTrue(r.settled, "requeued builds land and their groups commit");
        }
    }

    // MCChunkManager's swap state machine on a 3D clipmap (E = 6, L = 3) with
    // the build pipeline faked: 2-8 frames latency, 4 non-empty builds a frame,
    // 60 % empty chunks finishing at admission, LOD0 builds read back and
    // L >= 1 builds uploaded direct. It uses the planner and its rules exactly
    // as the manager does (RecomputeTargets, RebuildSwapPlan, ApplyBuildResult,
    // OnApplyFailed, SweepRetiring), and checks what would be drawn each frame
    // (swap_model.py's checks):
    //   * mismatch: a drawn chunk whose mesh mask differs from the mask the
    //     drawn chunks around it imply (a crack); a bit toward a neighbour
    //     volume with nothing drawn in it is counted apart (void: ground not
    //     streamed in yet, no surface to crack against);
    //   * hole: a level-0 cell inside the outer box drawn before, not now;
    //   * overlap: a level-0 cell drawn twice.
    internal sealed class LodSwapSim
    {
        public const int E = 6, L = 3;
        const int kAdmissionCap = 64, kMaxApplyFailures = 3;

        public struct Result
        {
            public int frames, mismatchFrames, mismatchChunkFrames, voidChunkFrames, holeFrames, overlapFrames;
            public int commits, applyFailures, giveUps, directRequeued, planRebuilds, stalls, heldDropped;
            public bool settled;
            public int latencyMedian, latencyP99, latencyMax;

            public override string ToString() =>
                $"frames {frames}  mismatch frames {mismatchFrames} (chunk-frames {mismatchChunkFrames}, vs void {voidChunkFrames})  " +
                $"holes {holeFrames}  overlaps {overlapFrames}  commits {commits}  failures {applyFailures} (give-ups {giveUps})  " +
                $"direct requeued {directRequeued}  plan rebuilds {planRebuilds}  stalls {stalls}  held dropped {heldDropped}  " +
                $"settled {settled}  latency frames median {latencyMedian} p99 {latencyP99} max {latencyMax}";
        }

        sealed class Chunk
        {
            public bool visible, hasMesh;
            public uint mesh;      // recorded mask (_generatedNeeds)
            public int drawn = -1; // mask of the geometry actually in the mesh, -1 = none
        }

        struct Flight { public int done; public ChunkKey key; public uint mask; public bool direct; }

        readonly System.Random _rng;
        float _speed;
        readonly float _failP;
        Vector3 _p, _v;
        int _t;
        bool _checking = true, _viewChanged = true, _planDirty;
        readonly Vector3Int[] _box = new Vector3Int[L], _boxNew = new Vector3Int[L];
        readonly Dictionary<ChunkKey, Chunk> _chunks = new(), _retiring = new();
        readonly Dictionary<ChunkKey, uint> _held = new();
        readonly Dictionary<ChunkKey, int> _failures = new();
        readonly List<Flight> _inflight = new();
        readonly List<ChunkKey> _jobs = new();
        int _cursor;
        readonly HashSet<ChunkKey> _needed = new(), _forceCpu = new();
        readonly LodSwapPlanner _swap = new();
        readonly List<LodSwapPlanner.Member> _rel = new(), _rev = new(), _app = new();
        readonly List<LodSwapPlanner.Stall> _stalls = new();
        readonly List<ChunkKey> _scratch = new();
        readonly List<int> _latencies = new();
        Result _r;

        readonly int _perFrame;

        public LodSwapSim(int seed, float speed, float failP, int perFrame = 4)
        {
            _perFrame = perFrame;
            _rng = new System.Random(seed);
            _speed = speed;
            _failP = failP;
            _p = new Vector3(0.37f, 0.61f, 0.23f);
            _v = new Vector3(speed, 0f, 0f);
        }

        // ---- clipmap (MCChunkManager.ComputeBoxes / ParentAxis / CoveredByFiner / ComputeNeeds)
        static int FloorDiv(float a, float b) => (int)Math.Floor(a / b);

        static void ComputeBoxes(Vector3 p, Vector3Int[] dst)
        {
            const float s1 = 2f;
            var c0 = new Vector3Int(FloorDiv(p.x + 0.5f * s1, s1), FloorDiv(p.y + 0.5f * s1, s1), FloorDiv(p.z + 0.5f * s1, s1));
            int half = 2 * (E / 4);
            dst[0] = 2 * c0 - new Vector3Int(half, half, half);
            for (int k = 1; k < L; k++)
                dst[k] = new Vector3Int(ParentAxis(dst[k - 1].x), ParentAxis(dst[k - 1].y), ParentAxis(dst[k - 1].z));
        }

        static int ParentAxis(int childMin)
        {
            int c = childMin >> 1;
            int lo = c - E / 2 + 1, hi = c - 1;
            int mn = Mathf.Clamp(c - E / 4, lo, hi);
            if ((mn & 1) != 0) mn = (mn + 1 <= hi) ? mn + 1 : mn - 1;
            return mn;
        }

        bool InBox(int k, Vector3Int q)
        {
            var d = q - _box[k];
            return d.x >= 0 && d.x < E && d.y >= 0 && d.y < E && d.z >= 0 && d.z < E;
        }

        bool CoveredByFiner(int k, Vector3Int q)
        {
            if (k == 0) return false;
            var d = q - _box[k - 1] / 2;
            int h = E / 2;
            return d.x >= 0 && d.x < h && d.y >= 0 && d.y < h && d.z >= 0 && d.z < h;
        }

        bool Desired(ChunkKey key) => InBox(key.level, key.coord) && !CoveredByFiner(key.level, key.coord);

        uint Needs(ChunkKey key)
        {
            uint m = 0;
            for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        if (CoveredByFiner(key.level, key.coord + new Vector3Int(dx, dy, dz)))
                            m |= 1u << ((dz + 1) * 9 + (dy + 1) * 3 + (dx + 1));
                    }
            return m;
        }

        float DistSq(ChunkKey key)
        {
            float s = 1 << key.level;
            var c = ((Vector3)key.coord + Vector3.one * 0.5f) * s;
            return (c - _p).sqrMagnitude;
        }

        // ---- state predicates ---------------------------------------------
        bool Visible(ChunkKey key) => _chunks.TryGetValue(key, out var c) && c.visible;

        bool WouldHold(ChunkKey key, uint mask)
        {
            _chunks.TryGetValue(key, out var c);
            return LodSwapPlanner.MustHold(c != null && c.visible, c != null && c.hasMesh, c != null ? c.mesh : 0u, mask);
        }

        bool Pending(ChunkKey key)
        {
            if (_held.ContainsKey(key)) return true;
            foreach (var f in _inflight) if (f.key.Equals(key)) return true;
            return false;
        }

        bool NeedsWork(ChunkKey key)
        {
            if (Pending(key)) return false;
            if (!_chunks.TryGetValue(key, out var c) || !c.hasMesh) return true;
            return c.mesh != Needs(key);
        }

        bool IsReady(ChunkKey key) => _chunks.TryGetValue(key, out var c) && c.hasMesh && c.mesh == Needs(key);

        bool MemberReady(ChunkKey key, Kind kind, uint target)
        {
            _chunks.TryGetValue(key, out var c);
            bool exists = c != null, hasMesh = exists && c.hasMesh;
            uint have = exists ? c.mesh : 0u;
            switch (kind)
            {
                case Kind.Add: return LodSwapPlanner.AddReady(exists, exists && c.visible, hasMesh, have, target);
                case Kind.Remask:
                    bool parked = _held.TryGetValue(key, out uint pm);
                    return LodSwapPlanner.RemaskReady(parked, pm, hasMesh, have, target);
                default: return true;
            }
        }

        // ---- RecomputeTargets ---------------------------------------------
        void Recompute()
        {
            _needed.Clear();
            for (int k = 0; k < L; k++)
                for (int z = 0; z < E; z++)
                    for (int y = 0; y < E; y++)
                        for (int x = 0; x < E; x++)
                        {
                            var q = _box[k] + new Vector3Int(x, y, z);
                            if (!CoveredByFiner(k, q)) _needed.Add(new ChunkKey { level = k, coord = q });
                        }

            _scratch.Clear();
            foreach (var kv in _chunks) if (!_needed.Contains(kv.Key)) _scratch.Add(kv.Key);
            foreach (var key in _scratch) { _retiring[key] = _chunks[key]; _chunks.Remove(key); }

            _scratch.Clear();
            foreach (var kv in _retiring) if (_needed.Contains(kv.Key) && !_chunks.ContainsKey(kv.Key)) _scratch.Add(kv.Key);
            foreach (var key in _scratch) { _chunks[key] = _retiring[key]; _retiring.Remove(key); } // visibility untouched

            _scratch.Clear();
            foreach (var kv in _retiring) if (!kv.Value.visible) _scratch.Add(kv.Key);
            foreach (var key in _scratch) _retiring.Remove(key);

            _scratch.Clear();
            foreach (var kv in _held)
                if (!Desired(kv.Key) || !Visible(kv.Key) || kv.Value != Needs(kv.Key)) _scratch.Add(kv.Key);
            foreach (var key in _scratch) { _held.Remove(key); _r.heldDropped++; }

            RebuildPlan();

            _jobs.Clear();
            _cursor = 0;
            foreach (var key in _needed) if (NeedsWork(key)) _jobs.Add(key);
            _jobs.Sort((a, b) =>
            {
                bool pa = _swap.IsPriority(a), pb = _swap.IsPriority(b);
                if (pa != pb) return pa ? -1 : 1;
                int c = _swap.ComponentDistSq(a).CompareTo(_swap.ComponentDistSq(b));
                if (c != 0) return c;
                c = DistSq(a).CompareTo(DistSq(b));
                if (c != 0) return c;
                c = a.level.CompareTo(b.level);
                if (c != 0) return c;
                c = a.coord.x.CompareTo(b.coord.x);
                if (c != 0) return c;
                c = a.coord.y.CompareTo(b.coord.y);
                return c != 0 ? c : a.coord.z.CompareTo(b.coord.z); // total order: deterministic runs
            });
        }

        void RebuildPlan()
        {
            _planDirty = false;
            _swap.Begin();
            foreach (var key in _needed)
            {
                uint want = Needs(key);
                if (!_chunks.TryGetValue(key, out var c) || !c.visible) _swap.Add(key, Kind.Add, want);
                else if (!c.hasMesh || c.mesh != want) _swap.Add(key, Kind.Remask, want);
            }
            foreach (var kv in _retiring) _swap.Add(kv.Key, Kind.Remove, 0);
            _swap.Build(_p, _t);
        }

        // ---- pipeline -----------------------------------------------------
        void RequeueFront(ChunkKey key) => _jobs.Insert(Math.Min(_cursor, _jobs.Count), key);

        void Dispatch()
        {
            int budget = _perFrame, admitted = 0;
            while (budget > 0 && _cursor < _jobs.Count && admitted < kAdmissionCap)
            {
                var key = _jobs[_cursor++];
                if (Pending(key) || !Desired(key)) continue;
                uint mask = Needs(key);
                if (_chunks.TryGetValue(key, out var c) && c.hasMesh && c.mesh == mask) continue;
                admitted++;
                if (_rng.NextDouble() < 0.6) { ApplyResult(key, mask, false, true); continue; } // FinishEmptyBuild
                budget--;
                bool direct = key.level >= 1 && !_forceCpu.Contains(key) && !WouldHold(key, mask);
                _inflight.Add(new Flight { done = _t + _rng.Next(2, 9), key = key, mask = mask, direct = direct });
            }
        }

        void Complete()
        {
            for (int i = 0; i < _inflight.Count;)
            {
                var f = _inflight[i];
                if (f.done > _t) { i++; continue; }
                _inflight.RemoveAt(i);
                ApplyResult(f.key, f.mask, f.direct, true);
            }
        }

        // ApplyBuildResult / ApplyOrPark
        void ApplyResult(ChunkKey key, uint mask, bool direct, bool allowHold)
        {
            bool stale = !Desired(key) || Needs(key) != mask;
            // a parked build was validated before parking: failures happen on arrival
            bool failed = allowHold && _failP > 0f && _rng.NextDouble() < _failP;
            if (!stale && allowHold && WouldHold(key, mask))
            {
                if (direct) { _r.directRequeued++; RequeueFront(key); return; }
                if (failed) { OnFailed(key, mask); return; }
                _held[key] = mask;
                if (!_swap.TryGetMember(key, out var m) || m.done) _planDirty = true;
                return;
            }
            if (!stale)
            {
                if (failed) { OnFailed(key, mask); return; }
                if (!_chunks.TryGetValue(key, out var c)) { c = new Chunk(); _chunks[key] = c; }
                c.hasMesh = true;
                c.mesh = mask;
                c.drawn = (int)mask;
                if (c.visible) _viewChanged = true;
                _failures.Remove(key);
                _forceCpu.Remove(key);
            }
            else if (Desired(key) && NeedsWork(key)) RequeueFront(key);
        }

        void OnFailed(ChunkKey key, uint mask)
        {
            _r.applyFailures++;
            if (!Desired(key)) return;
            int n = _failures.TryGetValue(key, out int prev) ? prev + 1 : 1;
            if (n >= kMaxApplyFailures)
            {
                _r.giveUps++;
                _failures.Remove(key);
                _forceCpu.Remove(key);
                if (!_chunks.TryGetValue(key, out var c)) { c = new Chunk(); _chunks[key] = c; }
                c.hasMesh = true;
                c.mesh = mask; // recorded as current; the geometry (drawn) stays what it was
                return;
            }
            _failures[key] = n;
            _forceCpu.Add(key);
            RequeueFront(key);
        }

        // ---- SweepRetiring ------------------------------------------------
        void Sweep()
        {
            if (_planDirty) { RebuildPlan(); _r.planRebuilds++; }
            if (_swap.PendingComponents == 0) return;
            _rel.Clear(); _rev.Clear(); _app.Clear(); _stalls.Clear();
            _swap.Sweep(MemberReady, _t, 120f, _rel, _rev, _app, _stalls);
            _r.stalls += _stalls.Count;
            if (_rel.Count + _rev.Count + _app.Count > 0) { _r.commits++; _viewChanged = true; }
            foreach (var m in _app)
            {
                if (!_held.TryGetValue(m.key, out uint mask)) continue;
                _held.Remove(m.key);
                ApplyResult(m.key, mask, false, false);
                if (!IsReady(m.key)) _planDirty = true;
            }
            foreach (var m in _rev) if (_chunks.TryGetValue(m.key, out var c)) c.visible = true;
            foreach (var m in _rel) _retiring.Remove(m.key);
            foreach (var m in _rel) _latencies.Add((int)m.waited);
            foreach (var m in _rev) _latencies.Add((int)m.waited);
            foreach (var m in _app) _latencies.Add((int)m.waited);
        }

        // ---- loop ---------------------------------------------------------
        public Result Run(int frames, int settleFrames = 600)
        {
            ComputeBoxes(_p, _box);
            Recompute();
            while (_cursor < _jobs.Count)  // initial sync build, as Start()
            {
                var key = _jobs[_cursor++];
                if (!Pending(key) && NeedsWork(key)) ApplyResult(key, Needs(key), false, true);
            }
            Sweep();
            for (int i = 0; i < frames; i++) Step();

            _v = Vector3.zero;
            _speed = 0f;
            _checking = false;
            for (int i = 0; i < settleFrames; i++) Step();

            bool settled = _retiring.Count == 0 && _held.Count == 0 && _inflight.Count == 0;
            foreach (var key in _needed)
            {
                if (!_chunks.TryGetValue(key, out var c) || !c.visible || !c.hasMesh || c.mesh != Needs(key)) { settled = false; break; }
            }
            _r.settled = settled;
            _latencies.Sort();
            if (_latencies.Count > 0)
            {
                _r.latencyMedian = _latencies[_latencies.Count / 2];
                _r.latencyP99 = _latencies[Math.Min(_latencies.Count - 1, (int)(0.99 * _latencies.Count))];
                _r.latencyMax = _latencies[_latencies.Count - 1];
            }
            return _r;
        }

        void Step()
        {
            if (_speed > 0f && _rng.NextDouble() < 0.01)
            {
                // a new heading: mostly horizontal, sometimes a 3x burst
                float a = (float)(_rng.NextDouble() * 2 * Math.PI);
                float y = (float)(_rng.NextDouble() * 2 - 1) * 0.4f;
                float s = _speed * (_rng.NextDouble() < 0.2 ? 3f : 1f);
                _v = new Vector3((float)Math.Cos(a), y, (float)Math.Sin(a)).normalized * s;
            }
            if (_speed > 0f && _rng.NextDouble() < 0.004) _v = -_v; // flip-flop across a boundary
            _p += _v;
            ComputeBoxes(_p, _boxNew);
            bool changed = false;
            for (int k = 0; k < L; k++) if (_boxNew[k] != _box[k]) changed = true;
            if (changed)
            {
                Array.Copy(_boxNew, _box, L);
                Recompute();
            }
            Complete();
            Dispatch();
            Sweep();
            if (_checking) Check();
            _t++;
        }

        // ---- what is drawn ------------------------------------------------
        readonly List<KeyValuePair<ChunkKey, Chunk>> _drawn = new();
        readonly HashSet<ChunkKey> _prevDrawn = new(), _nowDrawn = new();
        int[] _cnt = Array.Empty<int>();
        byte[] _minLv = Array.Empty<byte>();
        int[][] _pyCnt = new int[L][];
        byte[][] _pyMin = new byte[L][];
        int _lastBad, _lastVoid;
        bool _lastOverlap;

        void Check()
        {
            _r.frames++;
            if (!_viewChanged)
            {
                // nothing drawn changed: the same verdict as last frame, and no new hole
                if (_lastBad > 0) _r.mismatchFrames++;
                _r.mismatchChunkFrames += _lastBad;
                _r.voidChunkFrames += _lastVoid;
                if (_lastOverlap) _r.overlapFrames++;
                return;
            }
            _viewChanged = false;

            _drawn.Clear();
            _nowDrawn.Clear();
            foreach (var kv in _chunks) if (kv.Value.visible && kv.Value.drawn >= 0) { _drawn.Add(kv); _nowDrawn.Add(kv.Key); }
            foreach (var kv in _retiring) if (kv.Value.visible && kv.Value.drawn >= 0) { _drawn.Add(kv); _nowDrawn.Add(kv.Key); }

            int S = 1 << (L - 1);
            Vector3Int lo = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue), hi = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
            foreach (var kv in _drawn)
            {
                LodSwapPlanner.Volume(kv.Key, out var mn, out var mx);
                lo = Vector3Int.Min(lo, mn);
                hi = Vector3Int.Max(hi, mx);
            }
            // the outer box too, so hole checks can index it; aligned to the outer chunk size
            var ob0 = _box[L - 1] * S;
            var ob1 = ob0 + new Vector3Int(E * S, E * S, E * S);
            lo = Vector3Int.Min(lo, ob0) - new Vector3Int(S, S, S);
            hi = Vector3Int.Max(hi, ob1) + new Vector3Int(S, S, S);
            lo = new Vector3Int(FloorTo(lo.x, S), FloorTo(lo.y, S), FloorTo(lo.z, S));
            hi = new Vector3Int(-FloorTo(-hi.x, S), -FloorTo(-hi.y, S), -FloorTo(-hi.z, S));
            var dim = hi - lo;
            int n = dim.x * dim.y * dim.z;
            if (_cnt.Length < n) { _cnt = new int[n]; _minLv = new byte[n]; }
            Array.Clear(_cnt, 0, n);
            for (int i = 0; i < n; i++) _minLv[i] = 255;

            bool overlap = false;
            foreach (var kv in _drawn)
            {
                LodSwapPlanner.Volume(kv.Key, out var mn, out var mx);
                for (int z = mn.z; z < mx.z; z++)
                    for (int y = mn.y; y < mx.y; y++)
                        for (int x = mn.x; x < mx.x; x++)
                        {
                            int i = (x - lo.x) + dim.x * ((y - lo.y) + dim.y * (z - lo.z));
                            if (++_cnt[i] > 1) overlap = true;
                            if (kv.Key.level < _minLv[i]) _minLv[i] = (byte)kv.Key.level;
                        }
            }

            // pyramid: per level-k block, how many cells are drawn and the finest level drawn
            _pyCnt[0] = _cnt;
            _pyMin[0] = _minLv;
            for (int k = 1; k < L; k++)
            {
                var d = new Vector3Int(dim.x >> k, dim.y >> k, dim.z >> k);
                var pd = new Vector3Int(dim.x >> (k - 1), dim.y >> (k - 1), dim.z >> (k - 1));
                int nk = d.x * d.y * d.z;
                if (_pyCnt[k] == null || _pyCnt[k].Length < nk) { _pyCnt[k] = new int[nk]; _pyMin[k] = new byte[nk]; }
                for (int z = 0; z < d.z; z++)
                    for (int y = 0; y < d.y; y++)
                        for (int x = 0; x < d.x; x++)
                        {
                            int c = 0;
                            byte m = 255;
                            for (int dz = 0; dz < 2; dz++)
                                for (int dy = 0; dy < 2; dy++)
                                    for (int dx = 0; dx < 2; dx++)
                                    {
                                        int pi = (2 * x + dx) + pd.x * ((2 * y + dy) + pd.y * (2 * z + dz));
                                        c += _pyCnt[k - 1][pi];
                                        if (_pyMin[k - 1][pi] < m) m = _pyMin[k - 1][pi];
                                    }
                            int i = x + d.x * (y + d.y * z);
                            _pyCnt[k][i] = c;
                            _pyMin[k][i] = m;
                        }
            }

            int bad = 0, vd = 0;
            foreach (var kv in _drawn)
            {
                int k = kv.Key.level;
                var d = new Vector3Int(dim.x >> k, dim.y >> k, dim.z >> k);
                var o = new Vector3Int(lo.x >> k, lo.y >> k, lo.z >> k);
                uint want = 0, empty = 0;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0 && dz == 0) continue;
                            uint bit = 1u << ((dz + 1) * 9 + (dy + 1) * 3 + (dx + 1));
                            var b = kv.Key.coord + new Vector3Int(dx, dy, dz) - o;
                            if (b.x < 0 || b.y < 0 || b.z < 0 || b.x >= d.x || b.y >= d.y || b.z >= d.z) { empty |= bit; continue; }
                            int i = b.x + d.x * (b.y + d.y * b.z);
                            if (_pyCnt[k][i] == 0) empty |= bit;
                            if (_pyMin[k][i] < k) want |= bit;
                        }
                uint diff = want ^ (uint)kv.Value.drawn;
                if ((diff & ~empty) != 0) bad++;
                else if (diff != 0) vd++;
            }

            bool hole = false;
            foreach (var key in _prevDrawn)
            {
                if (_nowDrawn.Contains(key)) continue;
                LodSwapPlanner.Volume(key, out var mn, out var mx);
                for (int z = mn.z; z < mx.z && !hole; z++)
                    for (int y = mn.y; y < mx.y && !hole; y++)
                        for (int x = mn.x; x < mx.x && !hole; x++)
                        {
                            if (x < ob0.x || y < ob0.y || z < ob0.z || x >= ob1.x || y >= ob1.y || z >= ob1.z) continue;
                            int i = (x - lo.x) + dim.x * ((y - lo.y) + dim.y * (z - lo.z));
                            if (_cnt[i] == 0) hole = true;
                        }
            }
            _prevDrawn.Clear();
            foreach (var key in _nowDrawn) _prevDrawn.Add(key);

            _lastBad = bad;
            _lastVoid = vd;
            _lastOverlap = overlap;
            if (bad > 0) _r.mismatchFrames++;
            _r.mismatchChunkFrames += bad;
            _r.voidChunkFrames += vd;
            if (overlap) _r.overlapFrames++;
            if (hole) _r.holeFrames++;
        }

        static int FloorTo(int v, int s) => (int)Math.Floor(v / (double)s) * s;
    }
}
