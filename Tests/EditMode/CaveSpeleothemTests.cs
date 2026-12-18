using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 6: stalactites, stalagmites, columns and breakdown boulders.
    // One seed (the defaults, 4242), flat world, deep rock (ground at y = 200).
    public class CaveSpeleothemTests
    {
        static readonly Func<Vector3, float> Rock = q => 200f - q.y;
        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        CaveNetwork Net(Action<CaveSettings> tweak = null)
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            tweak?.Invoke(s);
            return new CaveNetwork(s, CaveFrame.Flat);
        }

        static float C(CaveNetwork net, Vector3 p, float fw = 0f) => net.Carve(p, Rock(p), fw, Rock, 1f);

        static List<CaveNode> Caverns(CaveNetwork net, int count, bool lakes = false)
        {
            var list = new List<CaveNode>();
            for (int x = -6; x <= 6 && list.Count < count; x++)
                for (int z = -6; z <= 6 && list.Count < count; z++)
                    if (net.TryGetNode(new Vector3Int(x, -1, z), out var n) && n.cavern && (!lakes || n.lake)) list.Add(n);
            return list;
        }

        // For up to 50 stalactites (not columns) of the caverns nearest the
        // origin: 0.2 m above the tip is rock, 0.3 m below it is air (on the
        // warped tip position).
        [Test]
        public void Stalactite_TipBelowCeiling_BaseEmbedded()
        {
            var net = Net();
            var list = new List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)>();
            int n = 0;
            foreach (var c in Caverns(net, 4))
            {
                list.Clear();
                net.FormationList(c, list);
                foreach (var f in list)
                {
                    if (f.boulder || (f.mite && f.tip.y <= f.miteTop.y + 0.5f) || n >= 50) continue;
                    n++;
                    Vector3 p = net.Unwarped(f.tip, 1f);
                    Assert.GreaterOrEqual(C(net, p + Vector3.up * 0.2f), 0f, $"no rock just above the tip at {f.tip}");
                    Assert.Less(C(net, p - Vector3.up * 0.3f), 0f, $"no air just below the tip at {f.tip}");
                }
            }
            Assert.Greater(n, 10);
        }

        // Every stalagmite stands under a stalactite (same x, z).
        [Test]
        public void Stalagmite_UnderStalactite()
        {
            var net = Net();
            var list = new List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)>();
            int mites = 0;
            foreach (var c in Caverns(net, 4))
            {
                list.Clear();
                net.FormationList(c, list);
                foreach (var f in list)
                {
                    if (!f.mite) continue;
                    mites++;
                    Assert.AreEqual(f.tip.x, f.miteTop.x, 1e-3f);
                    Assert.AreEqual(f.tip.z, f.miteTop.z, 1e-3f);
                    Assert.Less(f.miteTop.y, f.tip.y + 0.5f);
                }
            }
            Assert.Greater(mites, 0);
        }

        // No formation over a lake basin (within 1.2 x the lake's radii).
        [Test]
        public void NoSpeleothems_OverLakes()
        {
            var net = Net();
            var list = new List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)>();
            var lakes = Caverns(net, 3, true);
            Assert.Greater(lakes.Count, 0);
            foreach (var c in lakes)
            {
                net.NodeBasis(c, out var e1, out _, out var e2);
                list.Clear();
                net.FormationList(c, list);
                foreach (var f in list)
                {
                    Vector3 d = f.tip - c.pos;
                    float lx = Vector3.Dot(d, e1) / (0.6f * c.radii.x), lz = Vector3.Dot(d, e2) / (0.6f * c.radii.z);
                    Assert.GreaterOrEqual(lx * lx + lz * lz, 1.44f - 1e-3f, $"a formation over the lake of {c.cell}");
                }
            }
        }

        // At fw = 8 every formation (base radius <= 2 m, boulders <= 4 m, all
        // under 12 m) has retracted: the carve equals the carve with none.
        [Test]
        public void ThinCones_FadeAtCoarseLod()
        {
            var net = Net();
            var none = Net(s => { s.speleoDensity = 0f; s.pBoulder = 0f; });
            var list = new List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)>();
            int n = 0;
            foreach (var c in Caverns(net, 3))
            {
                list.Clear();
                net.FormationList(c, list);
                foreach (var f in list)
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 q = net.Unwarped(f.tip, 1f) + new Vector3(i - 1.5f, 0.7f * i, 0.5f * i);
                        Assert.AreEqual(none.Carve(q, Rock(q), 8f, Rock, 1f), C(net, q, 8f), 0f, $"a formation still shows at fw 8 near {f.tip}");
                        n++;
                    }
            }
            Assert.Greater(n, 0);
        }

        // The floater rule round the first 4 caverns, sampled at 1 m with fw 1.
        [Test]
        public void NoFloaters_AtFoundCaverns()
        {
            var net = Net();
            foreach (var c in Caverns(net, 4))
                Assert.AreEqual(0, CaveTunnelTests.Floaters(q => C(net, q, 1f), c.pos, out _), $"floating rock in cavern {c.cell}");
        }

        // GPU parity on a 33^3 grid at 1 m round the first stalactite tip of a
        // buried cavern in BiomeWorld.
        [Test, Category("GPU")]
        public void Gpu_MatchesCpu_Speleothems()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>("Assets/TerrainGen/Config/BiomeWorld.asset");
            Assert.IsNotNull(asset);
            var world = UnityEngine.Object.Instantiate(asset);
            _made.Add(world);
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);
            var list = new List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)>();
            Vector3 site = default;
            bool found = false;
            for (int x = -10; x <= 10 && !found; x++)
                for (int z = -10; z <= 10 && !found; z++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n) || !n.cavern || world.SampleUncarved(n.pos + Vector3.up * 40f, 0f) <= 0f) continue;
                    list.Clear();
                    net.FormationList(n, list);
                    foreach (var f in list) if (!f.boulder) { site = net.Unwarped(f.tip, 1f); found = true; break; }
                }
            Assert.IsTrue(found, "no buried cavern with a formation near the origin");
            var st = CaveGpuParityTests.Compare(world, net, site, 1f, "speleothems");
            Assert.Greater(st.carved, 0);
        }
    }
}
