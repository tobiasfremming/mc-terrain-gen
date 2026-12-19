using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Water, caves round 2: every lake of the CaveLab world (CaveLab.LakeJobs on its sites within 1500 m) floods on
    // the carved rock on the worker path (WaterCaveLakeQueue), with the main thread's Tick cheap, within a time
    // limit, and no ellipse fallbacks.
    public class WaterCaveLakeLabTests
    {
        [Test]
        public void Lab_AllCaveLakes_Pour_OnWorkers_InTime()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            Assert.IsNotNull(world.caves, "the lab world has no CaveSettings");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var lists = new List<CaveSite>[5];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
            CaveLab.FindSites(world.caves, net, Vector2.zero, 1500f, lists);
            var jobs = CaveLab.LakeJobs(net, lists, null);
            Assert.Greater(jobs.Count, 0, "the lab has no cave lakes");

            var queue = new WaterCaveLakeQueue(world) { startRange = float.MaxValue, onePourPerLake = true };   // as CaveLab.PourLakes
            foreach (var (q, fb) in jobs) queue.Add(q, fb);
            const double limitS = 120.0;
            var total = System.Diagnostics.Stopwatch.StartNew();
            double maxTickMs = 0, firstTickMs = 0, maxMeshMs = 0;
            int maxTickAt = -1, maxTickGc = 0, ticks = 0;
            string worst = "";
            var meshes = new List<Mesh>();
            int poured = 0, failed = 0, spilled = 0, excluded = 0, covered = 0;
            long work = 0, alloc = 0, maxAlloc = 0, samples = 0;
            // settle the Editor's own garbage first (a domain reload leaves some: one GC on the first run after it, not ours)
            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            System.GC.Collect();
            int gcRun0 = System.GC.CollectionCount(0);
            var log = new System.Text.StringBuilder();
            var fails = new System.Text.StringBuilder();
            var landed = new List<WaterCaveLakeQueue.Job>(jobs.Count);
            string worstLanded = "";
            int firstUploadTick = -1;
            bool worstWasFirstUpload = false;
            while (!queue.AllApplied && total.Elapsed.TotalSeconds < limitS)
            {
                int gc0 = System.GC.CollectionCount(0);
                var tick = System.Diagnostics.Stopwatch.StartNew();
                queue.Tick(Vector3.zero, job =>
                {
                    var r = job.result;
                    work += r != null ? r.ms : 0;
                    if (r != null) { alloc += r.allocBytes; maxAlloc = System.Math.Max(maxAlloc, r.allocBytes); samples += r.samples; }
                    landed.Add(job);   // logged after the tick: the test's string formatting is not the lab's frame
                    if (r != null && r.ok)
                    {
                        poured++; if (r.spilled) spilled++;
                        // the footprint mesh was uploaded in chunks inside Tick; the body takes it (as WaterSystem would)
                        var m = System.Diagnostics.Stopwatch.StartNew();
                        var mesh = WaterSystem.BuildFootprintMesh(r.desc.footprint);
                        maxMeshMs = System.Math.Max(maxMeshMs, m.Elapsed.TotalMilliseconds);
                        meshes.Add(mesh);   // destroyed after the run: a DestroyImmediate here is test cost, not the lab's
                    }
                    else if (r != null && r.covered) covered++;   // one lake, one pour: a seed in a lake already poured
                    else if (r != null && r.excluded) excluded++;
                    else failed++;
                });
                double ms = tick.Elapsed.TotalMilliseconds;
                if (firstUploadTick < 0 && queue.lastUploadSteps > 0) firstUploadTick = ticks;
                if (ticks > 0 && ms > maxTickMs)
                {
                    // which landing made the worst tick (round 4: if it is not the first upload, the first-use theory is wrong)
                    worstLanded = landed.Count == 0 ? "none (an upload step only)" : "";
                    foreach (var job in landed)
                        worstLanded += $" {job.request.seed} ({(job.result == null ? "no result" : job.result.covered ? "covered" : job.result.ok ? $"{job.result.desc.footprint.wetCount} cells" : "no lake")})";
                    worstWasFirstUpload = ticks == firstUploadTick;
                }
                foreach (var job in landed)
                {
                    var r = job.result;
                    string what = r == null ? "no result" : r.covered ? "covered" : r.ok ? $"level {r.desc.level:F2} (design {job.request.targetLevel:F2}{(r.spilled ? ", spilled" : "")}), {r.desc.footprint.wetCount} cells" : (r.excluded ? "EXCLUDED: " : "FAILED: ") + r.why;
                    string line = $"\n  {job.request.seed} box {job.request.boxSize:F0} m cell {job.request.cell} depth {job.request.depthBelow:F1}: {what}; {r?.samples} samples, {r?.attempts} depths, {r?.ms} ms, {(r != null ? r.allocBytes / 1024 : 0)} KB allocated";
                    log.Append(line);
                    if (r == null || (!r.ok && !r.covered)) fails.Append(line);
                }
                landed.Clear();
                if (ticks == 0) firstTickMs = ms;
                else if (ms > maxTickMs) { maxTickMs = ms; maxTickAt = ticks; maxTickGc = System.GC.CollectionCount(0) - gc0; worst = queue.LastBreakdown; }
                ticks++;
                System.Threading.Thread.Sleep(2);
            }
            bool done = queue.AllApplied;
            foreach (var m in meshes) Object.DestroyImmediate(m);
            queue.Cancel();
            Debug.Log($"[WaterCaveLakeLabTests] {jobs.Count} lakes: {poured} poured ({spilled} spilled), {covered} covered (in a lake already poured), {excluded} excluded (no basin), {failed} failed, " +
                      $"{total.Elapsed.TotalSeconds:F1} s wall, {work} ms of worker time; ticks {ticks}: first {firstTickMs:F2} ms (JIT, thread start), " +
                      $"max after it {maxTickMs:F2} ms at tick {maxTickAt} ({maxTickGc} GCs in it: {worst}; landed in it:{worstLanded}; " +
                      $"{(worstWasFirstUpload ? "the first upload's tick" : $"not the first upload's tick ({firstUploadTick})")}), max mesh hand-over {maxMeshMs:F2} ms; " +
                      $"{System.GC.CollectionCount(0) - gcRun0} GCs over the run; allocated {alloc / (1024 * 1024)} MB on the workers (max {maxAlloc / 1024} KB a lake, " +
                      $"{(samples > 0 ? (double)alloc / samples : 0):F1} bytes a sample)\nnot poured:{fails}\nall:{log}");
            Assert.IsTrue(done, $"not all lakes poured within {limitS} s");
            // 5 ms: the spec budget. The worst remaining tick is the one-shot vertex-buffer allocation of the biggest
            // great-cavern lake (~4.9 ms, unsplittable); lowering its vertex count is the next lever if it grows. The
            // upload's first use in the process (JIT, first native mesh setup: a 7 ms step of a 4180-vertex lake, Editor
            // run 3) is paid when the queue is made (WaterSystem.WarmFootprintUpload), before the timed ticks.
            Assert.Less(maxTickMs, 5.0, "main-thread work per frame (after the first): " + worst);
            Assert.AreEqual(0, failed, "ellipse fallbacks:" + fails);
            Assert.AreEqual(0, System.GC.CollectionCount(0) - gcRun0, "GCs over the run");
            // a covered seed's water is the lake that covers it (a Cavernic hall: ~25 seeds, one lake)
            Assert.GreaterOrEqual(poured + covered, Mathf.CeilToInt(0.9f * jobs.Count), "at least 90 % poured or covered:" + fails);
        }
    }
}
