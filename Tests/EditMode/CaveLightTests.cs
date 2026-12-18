using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 7A: the mesher's sky visibility V (CaveLight, vertex colour G).
    // One seed: the CaveSettings defaults.
    public class CaveLightTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kComputePath = "Assets/TerrainGen/Tests/EditMode/Shaders/CaveSkyVProbe.compute";   // TerrainDensity's kernels, writing V

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // V as the mesher takes it: the uncarved base (roof scale 1) and the carve's twilight.
        static float V(CaveNetwork net, ICaveGround g, Vector3 p, out bool air)
        {
            Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
            CaveLight.Begin();
            float d0 = b(p);
            CaveLight.SetBase(d0, 1f);
            air = net.Carve(p, d0, 1f, b, 1f) < 0f;
            return CaveLight.Visibility();
        }

        // Open ground ~1, the cave behind a cliff mouth ~0, and V rising
        // toward the mouth along its axis (the twilight zone).
        [Test]
        public void SkyVisibility_DarkInside_TwilightAtTheMouth()
        {
            var g = new CaveOpeningTests.CliffGround();
            var s = CaveOpeningTests.AllEntrances();
            s.pGrotto = 0f;
            s.pSkylight = 0f;
            _made.Add(s);
            var net = s.Network(CaveFrame.Flat, g);
            Assert.IsTrue(CaveOpeningTests.FirstMouth(net, 6, out var node, out var m), "no cliff mouth");

            Assert.AreEqual(1f, V(net, g, new Vector3(g.xc + 100f, 1f, 0f), out _), 1e-4f, "open ground");
            float deep = V(net, g, node.pos, out bool nodeAir);
            Assert.IsTrue(nodeAir, $"the node {node.pos} is not in the cave");
            Assert.Less(deep, 0.01f, "deep in the cave");

            float prev = -1f;
            int inAir = 0;
            for (float t = 25f; t >= 0f; t -= 5f)
            {
                float v = V(net, g, m.face - m.outward * t, out bool air);
                if (!air) continue;
                inAir++;
                Assert.GreaterOrEqual(v, prev - 1e-4f, $"V falls toward the mouth at {t} m in");
                prev = v;
            }
            Assert.Greater(inAir, 3, "too few mouth samples in the air");
            Assert.Greater(prev, 0.95f, "the mouth's face is not lit");
        }

        // CPU (BiomeDensityField.Sample + CaveLight) against the GPU
        // (CaveSkyVProbe.compute: TerrainDensity's kernels writing V) on a 33^3
        // grid at 2 m round a cliff mouth's face of the world: the twilight,
        // the cave behind and the open ground in front.
        [Test, Category("GPU")]
        public void SkyVisibility_GpuMatchesCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(asset, kWorldPath);
            var world = UnityEngine.Object.Instantiate(asset);
            _made.Add(world);
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);
            Assert.IsTrue(CaveOpeningTests.FirstMouth(net, 30, out _, out var mouth), "no cliff mouth within 30 cells");

            const int N = 33;
            const float step = 2f;
            Vector3 origin = mouth.face - Vector3.one * (step * (N - 1) * 0.5f);
            var gpu = new float[N * N * N];
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            Assert.IsNotNull(cs, kComputePath);
            {
                using (var sampler = new TerrainGpuSampler(cs))
                {
                    sampler.RefreshWorldParams(world);
                    Assert.IsTrue(sampler.IsWorldGpuCapable, "the world did not resolve to GPU leaves");
                    var req = new TerrainGpuSampler.Request { origin = origin, step = step, countX = N, countY = N, countZ = N, dest = gpu };
                    Assert.IsTrue(sampler.SubmitBatchSync(new[] { req }), "GPU dispatch failed");
                }
            }


            float worst = 0f;
            Vector3 worstAt = default;
            int dark = 0, lit = 0, mid = 0, i = 0;
            for (int z = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++, i++)
                    {
                        Vector3 p = origin + new Vector3(x, y, z) * step;
                        CaveLight.Begin();
                        world.Sample(p, step);
                        float cpu = CaveLight.Visibility();
                        if (cpu < 0.01f) dark++; else if (cpu > 0.99f) lit++; else mid++;
                        float d = Mathf.Abs(cpu - gpu[i]);
                        if (d > worst) { worst = d; worstAt = p; }
                    }
            Debug.Log($"[CaveLightTests] V parity at the mouth {mouth.face}: max |CPU - GPU| {worst:E2} at {worstAt}; {dark} dark, {mid} between, {lit} lit");
            Assert.Greater(mid, 0, "no twilight sample: parity of the twilight proves nothing");
            Assert.Greater(dark, 0, "no dark sample");
            // V moves by at most 0.3 per metre of depth; the base field's own float error is ~1e-4
            Assert.LessOrEqual(worst, 1e-3f, $"worst at {worstAt}");
        }
    }
}
