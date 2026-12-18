using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The GPU cull + LOD + compaction pass over the flora pool (GPU-driven flora, Task 2).
    // Needs a graphics device with compute shaders (the Editor has one) and
    // Resources/Flora/FloraCull.compute imported.
    public class FloraGpuCullTests
    {
        const int Tree = 0, Shrub = 1, Rock = 2, Disabled = 3;
        const float LocalRadius = 1.5f;

        FloraGpuPool _pool;
        FloraGpuCuller _culler;
        PlantSpecies[] _species;
        readonly List<Object> _owned = new List<Object>();
        Camera _cam;

        // Pool index -> (species, variant, lod expected-by-caller) bookkeeping.
        struct Placed { public int species, variant; public Vector3 pos; public float radius; }
        readonly Dictionary<int, Placed> _byPoolIndex = new Dictionary<int, Placed>();

        [SetUp]
        public void SetUp()
        {
            _pool = new FloraGpuPool(initialSlots: 512, maxSlots: 4096);
            _culler = new FloraGpuCuller();
            Assume.That(_culler.IsSupported, "FloraCull.compute not loaded or no compute support");

            var mat = new Material(Shader.Find("Hidden/Internal-Colored"));
            _owned.Add(mat);

            // A tree with mesh LODs + impostor, a shrub without LODs or impostor,
            // a rock set (no impostor, its own LOD distances), and a disabled species.
            _species = new PlantSpecies[4];
            _species[Tree] = new PlantSpecies { label = "tree", prototypes = MakeSet<PlantPrototypeSet>(3, 2, mat, true), useLod = true, lod1Distance = 20f, lod2Distance = 40f, impostorDistance = 60f, cullDistance = 90f };
            _species[Shrub] = new PlantSpecies { label = "shrub", prototypes = MakeSet<PlantPrototypeSet>(2, 1, mat, false), useLod = false, lod1Distance = 10f, lod2Distance = 20f, impostorDistance = 30f, cullDistance = 45f };
            _species[Rock] = new PlantSpecies { label = "rock", prototypes = MakeSet<RockPrototypeSet>(4, 1, mat, false), useLod = true, lod1Distance = 15f, lod2Distance = 30f, impostorDistance = 50f, cullDistance = 70f };
            _species[Disabled] = new PlantSpecies { label = "off", prototypes = MakeSet<PlantPrototypeSet>(1, 1, mat, false), enabled = false, cullDistance = 200f };
            _culler.SetSpecies(_species);

            _cam = new GameObject("FloraGpuCullTests camera").AddComponent<Camera>();
            _owned.Add(_cam.gameObject);
            _cam.fieldOfView = 60f; _cam.nearClipPlane = 0.3f; _cam.farClipPlane = 1000f; _cam.aspect = 16f / 9f;
        }

        [TearDown]
        public void TearDown()
        {
            _culler?.Dispose(); _culler = null;
            _pool?.Dispose(); _pool = null;
            foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            _owned.Clear();
            _byPoolIndex.Clear();
        }

        T MakeSet<T>(int variants, int submeshes, Material mat, bool impostor) where T : PlantPrototypeSet
        {
            var set = ScriptableObject.CreateInstance<T>();
            _owned.Add(set);
            set.barkMaterial = mat; set.leafMaterial = mat;
            if (impostor) set.impostorMaterial = mat;
            set.variants = new PlantVariant[variants];
            for (int v = 0; v < variants; v++)
            {
                var pv = new PlantVariant { lods = new Mesh[3] };
                for (int lod = 0; lod < 3; lod++) pv.lods[lod] = MakeMesh(submeshes, 4 - lod);
                pv.bounds = pv.lods[0].bounds;
                if (impostor) pv.impostor = MakeMesh(1, 1);
                set.variants[v] = pv;
            }
            return set;
        }

        // `tris` triangles per submesh, so each LOD has a distinct index count.
        Mesh MakeMesh(int submeshes, int tris)
        {
            var m = new Mesh();
            _owned.Add(m);
            var verts = new Vector3[tris * 3 * submeshes];
            for (int i = 0; i < verts.Length; i++) verts[i] = new Vector3(i % 3 == 1 ? 1f : 0f, i % 3 == 2 ? 1f : 0f, i * 0.01f);
            m.vertices = verts;
            m.subMeshCount = submeshes;
            for (int s = 0; s < submeshes; s++)
            {
                var idx = new int[tris * 3];
                for (int i = 0; i < idx.Length; i++) idx[i] = s * tris * 3 + i;
                m.SetTriangles(idx, s);
            }
            m.RecalculateBounds();
            return m;
        }

        // Uploads `placed` as one plot and records where each instance landed in the pool.
        void UploadPlot(long key, List<Placed> placed)
        {
            // Species-major, like a built plot.
            placed.Sort((a, b) => a.species.CompareTo(b.species));
            var data = new FloraGpuPool.FloraInstance[placed.Count];
            for (int i = 0; i < placed.Count; i++)
            {
                Placed p = placed[i];
                Matrix4x4 trs = Matrix4x4.TRS(p.pos, Quaternion.Euler(0f, i * 37f, 0f), Vector3.one);
                data[i] = PlantScatter.ToFloraInstance(trs, p.species, p.variant, LocalRadius);
                p.radius = data[i].radius;
                placed[i] = p;
            }
            Assert.IsTrue(_pool.Upload(key, _pool.Generation, data, data.Length), "upload");
            Assert.IsTrue(_pool.TryGetPlot(key, out int slot, out _, out _));
            int j = 0;
            for (; slot >= 0; slot = _pool.NextSlot(slot))
                for (int k = 0; k < _pool.SlotCount(slot); k++)
                    _byPoolIndex[slot * FloraGpuPool.SlotSize + k] = placed[j++];
            Assert.AreEqual(placed.Count, j);
        }

        // The CPU path's choice for one instance (PlantScatter.Gather: same thresholds,
        // same SelectLod, distance from the viewer), plus the frustum sphere test the
        // GPU adds (the CPU path leaves that to Unity's per-batch bounds).
        int ExpectedLod(Placed p, Vector3 eye, Plane[] planes)
        {
            PlantScatter.SpeciesThresholds(_species[p.species], out _, out float cull2, out float imp2, out float l1, out float l2, out bool useLod, out bool hasImpostor);
            float rx = p.pos.x - eye.x, ry = p.pos.y - eye.y, rz = p.pos.z - eye.z;
            float d2 = rx * rx + ry * ry + rz * rz;
            int lod = PlantScatter.SelectLod(d2, cull2, imp2, l1, l2, useLod, hasImpostor);
            if (lod < 0) return -1;
            for (int i = 0; i < 6; i++)
                if (Vector3.Dot(planes[i].normal, p.pos) + planes[i].distance < -p.radius) return -1;
            return lod;
        }

        // pool index -> lod, read back from the GPU; checks each bucket's species/variant.
        Dictionary<int, int> ReadVisible()
        {
            int b = _culler.BucketCount;
            var counts = new uint[b]; var offsets = new uint[b];
            _culler.BucketCounts.GetData(counts, 0, 0, b);
            _culler.BucketOffsets.GetData(offsets, 0, 0, b);
            var visible = new uint[_culler.VisibleCapacity];
            _culler.Visible.GetData(visible);

            var result = new Dictionary<int, int>();
            for (int bucket = 0; bucket < b; bucket++)
            {
                if (counts[bucket] == 0) continue;
                Assert.IsTrue(_culler.TryGetBucket(bucket, out int s, out int v, out int lod), $"bucket {bucket} decodes");
                for (uint k = 0; k < counts[bucket]; k++)
                {
                    int idx = (int)visible[offsets[bucket] + k];
                    Assert.IsTrue(_byPoolIndex.TryGetValue(idx, out Placed p), $"visible index {idx} is a live instance");
                    Assert.AreEqual(p.species, s, $"instance {idx} species bucket");
                    Assert.AreEqual(p.variant, v, $"instance {idx} variant bucket");
                    Assert.IsFalse(result.ContainsKey(idx), $"instance {idx} listed twice");
                    result[idx] = lod;
                }
            }
            return result;
        }

        uint[] ReadArgs()
        {
            var args = new uint[_culler.EntryCount * FloraGpuCuller.ArgsPerEntry];
            _culler.Args.GetData(args, 0, 0, args.Length);
            return args;
        }

        [Test]
        public void VisibleSet_EqualsCpuPath()
        {
            var rng = new System.Random(11);
            for (int plot = 0; plot < 4; plot++)
            {
                var placed = new List<Placed>();
                for (int i = 0; i < 700; i++)
                {
                    float a = (float)(rng.NextDouble() * Mathf.PI * 2.0), r = (float)(rng.NextDouble() * 120.0);
                    int s = rng.Next(0, 4);
                    placed.Add(new Placed
                    {
                        species = s,
                        variant = rng.Next(0, _species[s].prototypes.variants.Length),
                        pos = new Vector3(Mathf.Cos(a) * r, (float)rng.NextDouble() * 13f - 3f, Mathf.Sin(a) * r),
                    });
                }
                UploadPlot(100 + plot, placed);
            }

            // The viewer (distances) and the camera (frustum) are different on purpose.
            Vector3 eye = new Vector3(1f, 0.5f, -2f);
            _cam.transform.SetPositionAndRotation(new Vector3(0f, 2f, -5f), Quaternion.Euler(10f, 30f, 0f));
            var planes = GeometryUtility.CalculateFrustumPlanes(_cam);
            Assert.IsTrue(_culler.Cull(_pool, _cam, eye), "cull ran");

            var gpu = ReadVisible();
            int expectedCount = 0, perLod0 = 0, perImp = 0, culledByFrustum = 0;
            foreach (var kv in _byPoolIndex)
            {
                int want = ExpectedLod(kv.Value, eye, planes);
                gpu.TryGetValue(kv.Key, out int got);
                if (want < 0) { Assert.IsFalse(gpu.ContainsKey(kv.Key), $"instance {kv.Key} ({_species[kv.Value.species].label}) should be culled"); }
                else { Assert.IsTrue(gpu.ContainsKey(kv.Key), $"instance {kv.Key} ({_species[kv.Value.species].label}) missing"); Assert.AreEqual(want, got, $"instance {kv.Key} lod"); expectedCount++; }
                if (want == 0) perLod0++;
                if (want == FloraGpuCuller.ImpostorLod) perImp++;
                PlantScatter.SpeciesThresholds(_species[kv.Value.species], out float cull, out _, out _, out _, out _, out _, out _);
                if (want < 0 && (kv.Value.pos - eye).magnitude < cull - 2f) culledByFrustum++;
            }
            Assert.AreEqual(expectedCount, gpu.Count, "visible count");
            // The scene exercises every path (not a margin: just that the seed is not degenerate).
            Assert.Greater(perLod0, 0); Assert.Greater(perImp, 0); Assert.Greater(culledByFrustum, 0);

            // Args: each non-empty bucket's entries carry its count and the mesh's index range.
            var args = ReadArgs();
            var counts = new uint[_culler.BucketCount];
            _culler.BucketCounts.GetData(counts, 0, 0, counts.Length);
            for (int bucket = 0; bucket < _culler.BucketCount; bucket++)
            {
                _culler.TryGetBucket(bucket, out int s, out int v, out int lod);
                PlantVariant pv = _species[s].prototypes.Variant(v);
                Mesh mesh = lod == FloraGpuCuller.ImpostorLod ? pv.impostor : pv.Lod(lod);
                for (int sub = 0; sub < FloraGpuCuller.SubmeshesPerBucket; sub++)
                {
                    int a = (bucket * FloraGpuCuller.SubmeshesPerBucket + sub) * FloraGpuCuller.ArgsPerEntry;
                    bool exists = mesh != null && sub < (lod == FloraGpuCuller.ImpostorLod ? 1 : mesh.subMeshCount);
                    Assert.AreEqual(exists ? mesh.GetIndexCount(sub) : 0u, args[a], $"bucket {bucket} sub {sub} indexCount");
                    Assert.AreEqual(exists ? counts[bucket] : 0u, args[a + 1], $"bucket {bucket} sub {sub} instanceCount");
                }
            }
        }

        // The reach marks (read back asynchronously, used to skip draws of buckets nothing
        // can fill) ignore the frustum and cover every bucket an instance can be in while
        // the eye stays within ReachMargin: facing away, every instance's own bucket is
        // still marked; the shrub (no instances) never is.
        [Test]
        public void Reach_CoversDistanceBuckets_IgnoresFrustum()
        {
            Assume.That(SystemInfo.supportsAsyncGPUReadback, "no async readback");
            var placed = new List<Placed>();
            for (int i = 0; i < 40; i++)
                placed.Add(new Placed { species = i % 2 == 0 ? Tree : Rock, variant = i % 3, pos = new Vector3((i % 8) - 4f, 0f, 5f + i * 2f) });
            UploadPlot(9, placed);

            Vector3 eye = Vector3.zero;
            _cam.transform.SetPositionAndRotation(eye, Quaternion.Euler(0f, 180f, 0f));   // facing away
            _culler.ReachMargin = 3f;
            Assert.IsTrue(_culler.Cull(_pool, _cam, eye));
            UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(_culler.ReachUsable(eye), "readback arrived and is current");
            Assert.IsFalse(_culler.ReachUsable(eye + Vector3.right * 3f), "eye moved past the margin: not usable");

            var noFrustum = new Plane[6];
            for (int i = 0; i < 6; i++) noFrustum[i] = new Plane(Vector3.up, 1e6f);   // everything inside
            foreach (var kv in _byPoolIndex)
            {
                int lod = ExpectedLod(kv.Value, eye, noFrustum);
                if (lod < 0) continue;
                int bucket = _culler.BucketIndex(kv.Value.species, kv.Value.variant, lod);
                Assert.IsTrue(_culler.BucketReachable(bucket), $"instance {kv.Key} bucket {bucket} (lod {lod}) marked");
            }
            for (int v = 0; v < 2; v++)
                for (int lod = 0; lod < FloraGpuCuller.LodSlots; lod++)
                    Assert.IsFalse(_culler.BucketReachable(_culler.BucketIndex(Shrub, v, lod)), $"shrub v{v} lod{lod} unmarked");
        }

        // GPU flora Task 4: one list for the main and the shadow pass. With the sun to
        // the right, the cull volume is the camera frustum swept toward it: a tree
        // just outside the right edge is in the list (its shadow falls into view), as
        // is the on-screen tree; the same tree mirrored to the left (away from the
        // sun) is not, and neither is a tree behind the camera.
        [Test]
        public void ShadowCaster_OffscreenTree_CastsIntoView()
        {
            var placed = new List<Placed>
            {
                new Placed { species = Tree, variant = 0, pos = new Vector3(26f, 0f, 20f) },    // off-screen, sun side
                new Placed { species = Tree, variant = 1, pos = new Vector3(-26f, 0f, 20f) },   // off-screen, away from the sun
                new Placed { species = Tree, variant = 2, pos = new Vector3(0f, 0f, 20f) },     // on screen
                new Placed { species = Tree, variant = 0, pos = new Vector3(0f, 0f, -20f) },    // behind the camera
            };
            UploadPlot(11, placed);
            int sunSide = -1, farSide = -1, onScreen = -1, behind = -1;
            foreach (var kv in _byPoolIndex)
            {
                Vector3 p = kv.Value.pos;
                if (p.z < 0f) behind = kv.Key;
                else if (p.x > 1f) sunSide = kv.Key;
                else if (p.x < -1f) farSide = kv.Key;
                else onScreen = kv.Key;
            }

            Vector3 eye = Vector3.zero;
            _cam.transform.SetPositionAndRotation(eye, Quaternion.identity);   // looking +z
            Vector3 towardSun = new Vector3(1f, 1f, 0f).normalized;

            var planes = new Plane[FloraShadowVolume.MaxPlanes];
            int count = FloraShadowVolume.Build(_cam, 90f, towardSun, planes);   // far = the tree's cull distance
            Assert.Greater(count, 0, "volume built");
            Assert.IsTrue(_culler.Cull(_pool, planes, count, eye));
            var list = ReadVisible();
            Assert.IsTrue(list.ContainsKey(sunSide), "off-screen tree on the sun side is in the one list (casts into view)");
            Assert.IsTrue(list.ContainsKey(onScreen), "on-screen tree");
            Assert.IsFalse(list.ContainsKey(farSide), "off-screen tree away from the sun");
            Assert.IsFalse(list.ContainsKey(behind), "tree behind the camera, sun to the side");
            Assert.AreNotEqual(FloraGpuCuller.ImpostorLod, list[sunSide], "a mesh LOD at 33 m, which casts");
        }

        [Test]
        public void EmptyBucket_ZeroInstances()
        {
            // Trees and rocks ahead (+z) of the viewer; nothing of the shrub at all.
            var placed = new List<Placed>();
            for (int i = 0; i < 40; i++)
                placed.Add(new Placed { species = i % 2 == 0 ? Tree : Rock, variant = i % 3 % (i % 2 == 0 ? 3 : 4), pos = new Vector3((i % 8) - 4f, 0f, 5f + i) });
            UploadPlot(7, placed);

            Vector3 eye = Vector3.zero;
            _cam.transform.SetPositionAndRotation(eye, Quaternion.identity);
            Assert.IsTrue(_culler.Cull(_pool, _cam, eye));
            var args = ReadArgs();
            uint total = 0;
            for (int e = 0; e < _culler.EntryCount; e++) total += args[e * FloraGpuCuller.ArgsPerEntry + 1];
            Assert.Greater(total, 0u, "facing the instances, something draws");
            for (int v = 0; v < 2; v++)
                for (int lod = 0; lod < FloraGpuCuller.LodSlots; lod++)
                {
                    int bucket = _culler.BucketIndex(Shrub, v, lod);
                    for (int sub = 0; sub < FloraGpuCuller.SubmeshesPerBucket; sub++)
                        Assert.AreEqual(0u, args[(bucket * FloraGpuCuller.SubmeshesPerBucket + sub) * FloraGpuCuller.ArgsPerEntry + 1], $"shrub bucket v{v} lod{lod} sub{sub}");
                }

            // Turn around: every bucket that drew last time must now say 0 (no stale counts).
            _cam.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Assert.IsTrue(_culler.Cull(_pool, _cam, eye));
            args = ReadArgs();
            for (int e = 0; e < _culler.EntryCount; e++)
                Assert.AreEqual(0u, args[e * FloraGpuCuller.ArgsPerEntry + 1], $"entry {e} instanceCount after turning away");
            Assert.AreEqual(0, ReadVisible().Count);
        }

        [Test]
        public void Lod_SwitchDistances_MatchSpecies()
        {
            // Along +z from the viewer, just inside and just past each switch.
            var cases = new List<(int species, float dist, int lod)>
            {
                (Tree, 19.5f, 0), (Tree, 20.5f, 1), (Tree, 39.5f, 1), (Tree, 40.5f, 2),
                (Tree, 59.5f, 2), (Tree, 60.5f, FloraGpuCuller.ImpostorLod), (Tree, 89.5f, FloraGpuCuller.ImpostorLod), (Tree, 90.5f, -1),
                (Rock, 14.5f, 0), (Rock, 15.5f, 1), (Rock, 29.5f, 1), (Rock, 30.5f, 2), (Rock, 69.5f, 2), (Rock, 70.5f, -1),   // no impostor: LOD2 to the cull
                (Shrub, 25f, 0), (Shrub, 44.5f, 0), (Shrub, 45.5f, -1),                                                       // useLod off, no impostor
                (Disabled, 5f, -1),
            };
            var placed = new List<Placed>();
            for (int i = 0; i < cases.Count; i++)
                placed.Add(new Placed { species = cases[i].species, variant = 0, pos = new Vector3((i % 2 == 0 ? -1f : 1f) * 0.25f, 0f, cases[i].dist) });
            UploadPlot(9, placed);

            Vector3 eye = Vector3.zero;
            _cam.transform.SetPositionAndRotation(new Vector3(0f, 0f, -1f), Quaternion.identity);
            Assert.IsTrue(_culler.Cull(_pool, _cam, eye));
            var gpu = ReadVisible();

            foreach (var kv in _byPoolIndex)
            {
                Placed p = kv.Value;
                int want = -1;
                for (int i = 0; i < cases.Count; i++)
                    if (cases[i].species == p.species && Mathf.Approximately(cases[i].dist, p.pos.z)) want = cases[i].lod;
                string what = $"{_species[p.species].label} at {p.pos.z} m";
                if (want < 0) Assert.IsFalse(gpu.ContainsKey(kv.Key), what + " should be culled");
                else { Assert.IsTrue(gpu.TryGetValue(kv.Key, out int got), what + " missing"); Assert.AreEqual(want, got, what); }
            }
        }
        [Test]
        public void ImpostorBakedInPlace_ImpostorBucketDraws()
        {
            // The rock set has no impostor. Put rocks past a (new) impostor distance.
            PlantSpecies rock = _species[Rock];
            rock.impostorDistance = 20f;
            var placed = new List<Placed>();
            for (int i = 0; i < 8; i++) placed.Add(new Placed { species = Rock, variant = 0, pos = new Vector3(i - 4f, 0f, 40f) });
            UploadPlot(5, placed);

            Vector3 eye = Vector3.zero;
            _cam.transform.SetPositionAndRotation(eye, Quaternion.identity);
            Assert.IsTrue(_culler.Cull(_pool, _cam, eye));
            // The layout is built lazily by Cull: BucketIndex is -1 before the first one.
            int impBucket = _culler.BucketIndex(Rock, 0, FloraGpuCuller.ImpostorLod);
            Assert.GreaterOrEqual(impBucket, 0, "rock impostor bucket exists");
            int impEntry = impBucket * FloraGpuCuller.SubmeshesPerBucket;
            Assert.IsFalse(_culler.EntryHasMesh(impEntry), "no impostor yet");
            Assert.AreEqual(0u, ReadArgs()[impEntry * FloraGpuCuller.ArgsPerEntry + 1], "no impostor yet: nothing in the card bucket");

            // What the impostor bake does: cards written into the SAME variants array.
            PlantPrototypeSet set = rock.prototypes;
            var mat = new Material(Shader.Find("Hidden/Internal-Colored"));
            _owned.Add(mat);
            set.impostorMaterial = mat;
            foreach (PlantVariant pv in set.variants) pv.impostor = MakeMesh(1, 1);

            Assert.IsTrue(_culler.Cull(_pool, _cam, eye));
            var args = ReadArgs();
            Assert.IsTrue(_culler.EntryHasMesh(impEntry), "layout rebuilt with the card");
            Assert.AreEqual(set.variants[0].impostor.GetIndexCount(0), args[impEntry * FloraGpuCuller.ArgsPerEntry], "card indexCount");
            Assert.AreEqual((uint)placed.Count, args[impEntry * FloraGpuCuller.ArgsPerEntry + 1], "rocks past the impostor distance draw as cards");
        }
    }
}
