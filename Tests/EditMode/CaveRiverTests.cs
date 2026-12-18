using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Water Task 13: river channels from a HydrologyAsset carved through the cave pipeline. One seed each. The CPU
    // tests use an analytic plane falling along +x; the parity grid uses the WaterLab world.
    public class CaveRiverTests
    {
        const string kWaterLabWorld = "Assets/TerrainGen/Config/WaterLab/WaterLabWorld.asset";
        const float kHalfWidth = 4f, kDepth = 1.5f;

        // y = 10 - 0.01 x, solid below.
        sealed class Slope : ICaveGround
        {
            public float SampleUncarved(Vector3 p, float fw) => 10f - 0.01f * p.x - p.y;
            public bool TryGetSurfaceAltitudes(out float lo, out float hi) { lo = hi = 0f; return false; }
        }

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // A straight river along +x at z = 0 from x0 to x1, its bed kDepth under groundY(x), every 5 m.
        HydrologyAsset River(Func<float, float> groundY, float x0, float x1, float z = 0f)
        {
            var a = ScriptableObject.CreateInstance<HydrologyAsset>();
            _made.Add(a);
            int n = Mathf.RoundToInt((x1 - x0) / 5f) + 1;
            var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n] };
            for (int i = 0; i < n; i++)
            {
                float x = x0 + 5f * i;
                r.points[i] = new Vector3(x, groundY(x) - kDepth - 0.001f * i, z);   // strictly falling
                r.width[i] = 2f * kHalfWidth;
                r.depth[i] = kDepth;
                r.surface[i] = r.points[i].y + 0.75f * kDepth;
            }
            a.rivers.Add(r);
            a.version = 1;
            return a;
        }

        CaveSettings RiversOnly(HydrologyAsset h)
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.tunnels = false; s.pCavern = 0f; s.pEntrance = 0f; s.pSkylight = 0f; s.pLakeBasin = 0f;
            s.lakeBasins = new List<LakeBasinDesc>();
            s.hydrology = h;
            return s;
        }

        static float Carved(CaveNetwork net, ICaveGround g, Vector3 p)
        {
            Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
            return net.Carve(p, b(p), 0f, b, 1f);
        }

        [Test]
        public void Channel_CarveStaysInCorridor()
        {
            var g = new Slope();
            var net = RiversOnly(River(x => 10f - 0.01f * x, 0f, 200f)).Network(CaveFrame.Flat, g);
            Assert.That(net.ChannelCount, Is.GreaterThan(0));
            float corridor = kHalfWidth * 6.6f + 0.5f;   // the bank profile (1.6) and band (5) end at 6.6 half widths
            int carved = 0;
            for (float x = 20f; x <= 180f; x += 7.3f)
                for (float z = -15f; z <= 15f; z += 0.5f)
                    for (float dy = -3f; dy <= 3f; dy += 0.5f)
                    {
                        Vector3 p = new Vector3(x, 10f - 0.01f * x + dy, z);
                        if ((Carved(net, g, p) <= 0f) == (g.SampleUncarved(p, 0f) <= 0f)) continue;   // solid / air unchanged
                        carved++;
                        Assert.That(Mathf.Abs(z), Is.LessThanOrEqualTo(corridor), $"carved outside the corridor at {p}");
                    }
            Assert.Greater(carved, 0, "nothing turned to air");
            // the bed on the axis is where the bake put it
            float bed = 10f - 0.01f * 100f - kDepth;
            Assert.That(Carved(net, g, new Vector3(100f, bed + 0.15f, 0f)), Is.LessThan(0f), "air just above the bed");
            Assert.That(Carved(net, g, new Vector3(100f, bed - 0.3f, 0f)), Is.GreaterThan(0f), "rock below the bed");
        }

        [Test]
        public void Channel_OpenToSky_NoFloaters()
        {
            var g = new Slope();
            var net = RiversOnly(River(x => 10f - 0.01f * x, 0f, 200f)).Network(CaveFrame.Flat, g);
            foreach (float z in new[] { 0f, 0.5f * kHalfWidth, -0.7f * kHalfWidth })
                for (float x = 30f; x <= 170f; x += 20f)
                {
                    // walking up from 2 m under the bed: once in air, always air (no rock left floating)
                    float bed = 10f - 0.01f * x - kDepth;
                    bool air = false;
                    for (float y = bed - 2f; y <= bed + 25f; y += 0.1f)
                    {
                        bool a = Carved(net, g, new Vector3(x, y, z)) <= 0f;
                        if (air) Assert.IsTrue(a, $"rock above air at ({x}, {y}, {z})");
                        air |= a;
                    }
                    Assert.IsTrue(air, $"no air in the channel at x {x}, z {z}");
                }
        }

        [Test]
        public void NoHydrology_BitIdentical()
        {
            var g = new Slope();
            var none = RiversOnly(null).Network(CaveFrame.Flat, g);
            var s = RiversOnly(River(x => 10f - 0.01f * x, 0f, 200f));
            s.carveRivers = false;
            var off = s.Network(CaveFrame.Flat, g);
            Assert.That(off.ChannelCount, Is.EqualTo(0));
            for (float x = 0f; x <= 200f; x += 9.7f)
                for (float y = 5f; y <= 12f; y += 0.37f)
                {
                    Vector3 p = new Vector3(x, y, 1.3f);
                    float b = g.SampleUncarved(p, 0f);
                    Assert.That(Carved(none, g, p), Is.EqualTo(b));
                    Assert.That(Carved(off, g, p), Is.EqualTo(b));
                }
        }

        [Test]
        public void Channel_GpuMatchesCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWaterLabWorld);
            Assert.IsNotNull(asset, kWaterLabWorld);
            var world = UnityEngine.Object.Instantiate(asset);
            _made.Add(world);
            // a river on the lab ground around (0, 0): its bed 1.5 m under the uncarved surface
            float GroundY(float x)
            {
                for (float y = 200f; y > -100f; y -= 0.5f)
                    if (world.SampleUncarved(new Vector3(x, y, 0f), 0f) > 0f) return y;
                return 0f;
            }
            var h = River(GroundY, -60f, 60f);
            world.caves = RiversOnly(h);
            var net = world.caves.Network(CaveFrame.Flat, world);
            Assert.That(net.ChannelCount, Is.GreaterThan(0));
            var st = CaveGpuParityTests.Compare(world, net, new Vector3(0f, GroundY(0f), 0f), 1f, "river channel");
            Assert.Greater(st.carved, 0, "the grid around the channel is not carved, so parity proves nothing");
        }
    }
}
