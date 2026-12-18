using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The GPU instance pool PlantScatter mirrors its built plots into (GPU-driven flora, Task 1).
    // Needs a graphics device (the Editor has one).
    public class FloraGpuPoolTests
    {
        FloraGpuPool _pool;

        [SetUp] public void SetUp() { _pool = new FloraGpuPool(initialSlots: 16, maxSlots: 64); }
        [TearDown] public void TearDown() { _pool?.Dispose(); _pool = null; }

        // A plot-like run: three species, mixed variants, scaled/rotated matrices.
        static FloraGpuPool.FloraInstance[] MakePlot(int n, out Matrix4x4[] trs, out int[] species, out int[] variant, float localRadius)
        {
            var rng = new System.Random(7);
            trs = new Matrix4x4[n]; species = new int[n]; variant = new int[n];
            var data = new FloraGpuPool.FloraInstance[n];
            for (int i = 0; i < n; i++)
            {
                var pos = new Vector3((float)rng.NextDouble() * 24f, (float)rng.NextDouble() * 5f, (float)rng.NextDouble() * 24f);
                var rot = Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 10f);
                var scl = new Vector3(0.5f + (float)rng.NextDouble(), 0.5f + (float)rng.NextDouble(), 0.5f + (float)rng.NextDouble());
                trs[i] = Matrix4x4.TRS(pos, rot, scl);
                species[i] = i * 3 / n;
                variant[i] = rng.Next(0, 64);
                data[i] = PlantScatter.ToFloraInstance(trs[i], species[i], variant[i], localRadius);
            }
            return data;
        }

        static void AssertSame(FloraGpuPool.FloraInstance[] expected, int count, FloraGpuPool.FloraInstance[] actual, string what)
        {
            Assert.AreEqual(count, actual.Length, what + " count");
            for (int i = 0; i < count; i++)
            {
                Assert.AreEqual(expected[i].row0, actual[i].row0, $"{what} row0 {i}");
                Assert.AreEqual(expected[i].row1, actual[i].row1, $"{what} row1 {i}");
                Assert.AreEqual(expected[i].row2, actual[i].row2, $"{what} row2 {i}");
                Assert.AreEqual(expected[i].speciesVariant, actual[i].speciesVariant, $"{what} speciesVariant {i}");
                Assert.AreEqual(expected[i].radius, actual[i].radius, $"{what} radius {i}");
            }
        }

        static FloraGpuPool.FloraInstance[] ReadPlot(FloraGpuPool pool, long key)
        {
            Assert.IsTrue(pool.TryGetPlot(key, out int slot, out int slots, out int count));
            var all = new FloraGpuPool.FloraInstance[pool.SlotCapacity * FloraGpuPool.SlotSize];
            pool.Instances.GetData(all);
            var counts = new uint[pool.SlotCapacity];
            pool.SlotCounts.GetData(counts);
            var result = new FloraGpuPool.FloraInstance[count];
            int k = 0, seen = 0;
            for (; slot >= 0; slot = pool.NextSlot(slot), seen++)
                for (int j = 0; j < counts[slot]; j++) result[k++] = all[slot * FloraGpuPool.SlotSize + j];
            Assert.AreEqual(slots, seen, "slot chain length");
            Assert.AreEqual(count, k, "SlotCounts on the GPU add up to the plot");
            return result;
        }

        [Test] public void Upload_ReadBack_MatchesPlot()
        {
            const float localRadius = 1.5f;
            var data = MakePlot(150, out var trs, out var species, out var variant, localRadius);
            Assert.IsTrue(_pool.Upload(42L, 0, data, data.Length));
            Assert.AreEqual((150 + FloraGpuPool.SlotSize - 1) / FloraGpuPool.SlotSize, _pool.LiveSlots);
            Assert.AreEqual(150, _pool.LiveInstances);

            var back = ReadPlot(_pool, 42L);
            for (int i = 0; i < back.Length; i++)
            {
                Matrix4x4 m = trs[i];
                Assert.AreEqual(new Vector4(m.m00, m.m01, m.m02, m.m03), back[i].row0, $"row0 {i}");
                Assert.AreEqual(new Vector4(m.m10, m.m11, m.m12, m.m13), back[i].row1, $"row1 {i}");
                Assert.AreEqual(new Vector4(m.m20, m.m21, m.m22, m.m23), back[i].row2, $"row2 {i}");
                Assert.AreEqual(species[i], FloraGpuPool.SpeciesOf(back[i].speciesVariant), $"species {i}");
                Assert.AreEqual(variant[i], FloraGpuPool.VariantOf(back[i].speciesVariant), $"variant {i}");
                float maxScale = Mathf.Max(m.GetColumn(0).magnitude, Mathf.Max(m.GetColumn(1).magnitude, m.GetColumn(2).magnitude));
                Assert.AreEqual(localRadius * maxScale, back[i].radius, 1e-4f, $"radius {i}");
            }
        }

        [Test] public void Evict_FreesSlot_Reused()
        {
            var data = MakePlot(10, out _, out _, out _, 1f);
            Assert.IsTrue(_pool.Upload(1L, 0, data, data.Length));
            Assert.IsTrue(_pool.TryGetPlot(1L, out int slotA, out _, out _));

            Assert.IsTrue(_pool.Free(1L));
            Assert.IsFalse(_pool.IsResident(1L));
            Assert.AreEqual(0, _pool.LiveSlots);
            var counts = new uint[_pool.SlotCapacity];
            _pool.SlotCounts.GetData(counts);
            Assert.AreEqual(0u, counts[slotA], "a freed slot reads as empty on the GPU");

            Assert.IsTrue(_pool.Upload(2L, 0, data, data.Length));
            Assert.IsTrue(_pool.TryGetPlot(2L, out int slotB, out _, out _));
            Assert.AreEqual(slotA, slotB, "the freed slot is reused");
            Assert.AreEqual(1, _pool.LiveSlots);
        }

        [Test] public void StaleGeneration_Dropped()
        {
            var data = MakePlot(10, out _, out _, out _, 1f);
            Assert.IsTrue(_pool.Upload(1L, 0, data, data.Length));
            _pool.Reset(1);                       // PlantScatter.ClearCache
            Assert.IsFalse(_pool.IsResident(1L), "Reset drops every plot");
            Assert.AreEqual(0, _pool.LiveSlots);

            Assert.IsFalse(_pool.Upload(5L, 0, data, data.Length), "a result built for generation 0 must not land");
            Assert.IsFalse(_pool.IsResident(5L));
            Assert.AreEqual(0, _pool.LiveInstances);

            Assert.IsTrue(_pool.Upload(5L, 1, data, data.Length));
            Assert.AreEqual(10, _pool.LiveInstances);
        }

        [Test] public void NoGcAfterWarmup()
        {
            GcAllocs.AssertCounterWorks();
            var data = MakePlot(100, out _, out _, out _, 1f);
            // Warm-up: fill past the initial 16 slots so the pool grows (that allocates, once).
            for (long k = 0; k < 6; k++) Assert.IsTrue(_pool.Upload(k, 0, data, data.Length));
            for (long k = 0; k < 6; k++) _pool.Free(k);

            int allocs = GcAllocs.Count(() =>
            {
                for (int round = 0; round < 20; round++)
                {
                    for (long k = 0; k < 6; k++) _pool.Upload(k, 0, data, 1 + (int)((k * 37 + round * 11) % data.Length));
                    for (long k = 0; k < 6; k += 2) _pool.Free(k);
                }
                for (long k = 0; k < 6; k++) _pool.Free(k);
            });
            Assert.AreEqual(0, allocs, "upload/free allocated after warm-up");
            Assert.AreEqual(0, _pool.Overflows);
        }

        [Test] public void Grow_PreservesData()
        {
            _pool.Dispose();
            _pool = new FloraGpuPool(initialSlots: 2, maxSlots: 64);
            Assert.IsTrue(_pool.CanCopyOnGrow, "Resources/Flora/FloraPoolCopy.compute did not load");
            var a = MakePlot(30, out _, out _, out _, 1f);
            var b = MakePlot(40, out _, out _, out _, 2f);
            Assert.IsTrue(_pool.Upload(1L, 0, a, a.Length));
            Assert.AreEqual(0, _pool.Grows);
            Assert.IsTrue(_pool.Upload(2L, 0, b, b.Length));     // 2 + 3 slots > 2: grows GPU-side
            Assert.AreEqual(1, _pool.Grows);
            Assert.GreaterOrEqual(_pool.SlotCapacity, 5);
            AssertSame(a, a.Length, ReadPlot(_pool, 1L), "plot uploaded before the grow");
            AssertSame(b, b.Length, ReadPlot(_pool, 2L), "plot uploaded into the grown pool");
            Assert.IsFalse(_pool.ContentsLost);
        }

        [Test] public void Overflow_MarksPlotNotResident()
        {
            _pool.Dispose();
            _pool = new FloraGpuPool(initialSlots: 2, maxSlots: 4);
            var a = MakePlot(4 * FloraGpuPool.SlotSize, out _, out _, out _, 1f);
            Assert.IsTrue(_pool.Upload(1L, 0, a, a.Length));     // fills all 4 slots
            Assert.IsFalse(_pool.Upload(2L, 0, a, 1), "no slot left at MaxSlots");
            Assert.IsFalse(_pool.IsResident(2L), "a refused plot must be marked for the CPU path");
            Assert.AreEqual(1, _pool.Overflows);
            Assert.IsTrue(_pool.IsResident(1L));
            Assert.IsTrue(_pool.Upload(3L, 0, a, 0));
            Assert.IsTrue(_pool.IsResident(3L), "an empty plot is resident (nothing to draw)");
        }

        [Test] public void Radius_RetriedWhenNotReady()
        {
            var radii = new FloraLocalRadii();
            radii.Reset(1, 64);
            var set = ScriptableObject.CreateInstance<PlantPrototypeSet>();
            var mesh = new Mesh();
            try
            {
                set.variants = new PlantVariant[0];              // set assigned, nothing baked yet
                var sp = new PlantSpecies { prototypes = set };
                Assert.IsFalse(radii.TryGet(0, 3, sp, out _), "an unbaked set is not measurable");

                mesh.vertices = new[] { new Vector3(-1f, 0f, -1f), new Vector3(1f, 4f, 1f), new Vector3(1f, 0f, -1f) };
                mesh.triangles = new[] { 0, 1, 2 };
                set.variants = new[] { new PlantVariant { lods = new[] { mesh } } };
                Assert.IsTrue(radii.TryGet(0, 3, sp, out float r), "measured once the set is baked");
                Assert.AreEqual(PlantScatter.LocalRadiusOf(mesh.bounds), r, 1e-6f);
                Assert.Greater(r, 0f);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(set);
            }
        }

        // PlantScatter retries unmeasurable plots a few per frame. A plot that never becomes ready
        // must go behind the others, not take every try.
        [Test] public void RetryQueue_NeverReadyPlot_DoesNotStarveOthers()
        {
            var q = new FloraRetryQueue();
            const long stuck = 1L;
            q.Enqueue(stuck); q.Enqueue(2L); q.Enqueue(3L);
            q.Enqueue(2L);                                     // deduped
            Assert.AreEqual(3, q.Count);

            var take = new long[1];
            bool got2 = false, got3 = false;
            for (int frame = 0; frame < 3; frame++)            // one try per frame
            {
                int n = q.TakeFront(take, 1);
                Assert.AreEqual(1, n);
                if (take[0] == stuck) q.Enqueue(stuck);         // still not ready: re-queued
                else if (take[0] == 2L) got2 = true;
                else if (take[0] == 3L) got3 = true;
            }
            Assert.IsTrue(got2 && got3, "the never-ready plot starved the others");
            Assert.AreEqual(1, q.Count);
            Assert.IsTrue(q.Contains(stuck));

            q.Remove(stuck);                                   // evicted
            Assert.AreEqual(0, q.Count);
            Assert.AreEqual(0, q.TakeFront(take, 1));
        }
    }
}
