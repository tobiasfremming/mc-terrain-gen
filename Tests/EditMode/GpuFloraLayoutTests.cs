using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GpuFloraLab's garden plan (GpuFloraLayout) and its per-bed settings copies. Written offline: UNRUN in Unity so far.
    public class GpuFloraLayoutTests
    {
        [Test]
        public void Layout_Deterministic()
        {
            var a = GpuFloraLayout.Build();
            var b = GpuFloraLayout.Build();
            Assert.AreEqual(a.beds.Count, b.beds.Count);
            for (int i = 0; i < a.beds.Count; i++)
            {
                Assert.AreEqual(a.beds[i].centre, b.beds[i].centre);
                Assert.AreEqual(a.beds[i].angleDeg, b.beds[i].angleDeg);
                Assert.AreEqual(a.beds[i].halfX, b.beds[i].halfX);
            }
            for (int i = 0; i < a.shrubs.Count; i++) Assert.AreEqual(a.shrubs[i].pos, b.shrubs[i].pos);
        }

        [Test]
        public void Layout_EveryKindHasExactlyOneBed()
        {
            var p = GpuFloraLayout.Build();
            var seen = new HashSet<(GpuFloraLayout.Layer, int)>();
            foreach (var b in p.beds) Assert.IsTrue(seen.Add((b.layer, b.kind)), $"two beds for {b.layer} {b.kind}");
            int total = 0;
            for (int l = 0; l < GpuFloraLayout.LayerCount; l++)
            {
                total += GpuFloraLayout.KindCounts[l];
                for (int k = 0; k < GpuFloraLayout.KindCounts[l]; k++)
                    Assert.IsTrue(seen.Contains(((GpuFloraLayout.Layer)l, k)), $"no bed for {(GpuFloraLayout.Layer)l} {k}");
            }
            Assert.AreEqual(total, p.beds.Count);
            Assert.AreEqual(7, p.groups.Count);
            int hazels = 0, brambles = 0;
            foreach (var s in p.shrubs) if (s.bramble) brambles++; else hazels++;
            Assert.AreEqual(6, hazels);
            Assert.AreEqual(4, brambles);
        }

        // Sampled every 0.15 m: no point lies in two beds (or a bed and the plot) grown by 0.4 m, nor in a bed and within 0.3 m of a path.
        [Test]
        public void Layout_BedsDoNotOverlapEachOtherOrPaths()
        {
            var p = GpuFloraLayout.Build();
            var all = new List<GpuFloraLayout.Bed>(p.beds) { p.plot };
            for (int a = 0; a < all.Count; a++)
            {
                var A = all[a];
                float R = GpuFloraLayout.BoundRadius(A);
                for (float x = A.centre.x - R; x <= A.centre.x + R; x += 0.15f)
                    for (float z = A.centre.y - R; z <= A.centre.y + R; z += 0.15f)
                    {
                        if (!GpuFloraLayout.InBed(A, x, z)) continue;
                        Assert.IsFalse(GpuFloraLayout.OnPath(x, z, 0.3f), $"{A.name} reaches a path at ({x:F1}, {z:F1})");
                        for (int b = a + 1; b < all.Count; b++)
                            Assert.IsFalse(GpuFloraLayout.InBed(all[b], x, z, 0.4f), $"{A.name} and {all[b].name} overlap at ({x:F1}, {z:F1})");
                    }
            }
        }

        [Test]
        public void Layout_ShrubsClearOfBedsAndPaths()
        {
            var p = GpuFloraLayout.Build();
            for (int i = 0; i < p.shrubs.Count; i++)
            {
                var s = p.shrubs[i];
                Assert.IsFalse(GpuFloraLayout.InAnyBed(p, s.pos.x, s.pos.y, 2f), $"shrub {i} on a bed");
                Assert.IsFalse(GpuFloraLayout.OnPath(s.pos.x, s.pos.y, 1.5f), $"shrub {i} on a path");
                for (int j = i + 1; j < p.shrubs.Count; j++)
                    Assert.Greater((p.shrubs[j].pos - s.pos).magnitude, 3.5f, $"shrubs {i} and {j} too close");
            }
        }

        static GrassSettings Layer(GrassSettings main, GpuFloraLayout.Layer l) => l switch
        {
            GpuFloraLayout.Layer.Straw => main.strawLayer,
            GpuFloraLayout.Layer.StrawHead => main.strawHeadLayer,
            GpuFloraLayout.Layer.Stand => main.standLayer,
            GpuFloraLayout.Layer.StandAwn => main.standAwnLayer,
            GpuFloraLayout.Layer.Flower => main.flowerLayer,
            _ => main.weedLayer,
        };

        // The layout's kind table must match the shipped layer assets (a kind appended to an asset needs a bed).
        [Test]
        public void Assets_KindCountsAndNamesMatchLayout()
        {
            var main = AssetDatabase.LoadAssetAtPath<GrassSettings>("Assets/TerrainGen/Config/GrassSettings.asset");
            Assert.IsNotNull(main);
            for (int l = 0; l < GpuFloraLayout.LayerCount; l++)
            {
                var s = Layer(main, (GpuFloraLayout.Layer)l);
                Assert.IsNotNull(s, $"main settings has no {(GpuFloraLayout.Layer)l} layer");
                Assert.AreEqual(GpuFloraLayout.KindCounts[l], s.TypeCount, s.name);
                for (int k = 0; k < s.TypeCount; k++) Assert.AreEqual(GpuFloraLayout.KindNames[l][k], s.TypeAt(k).name, s.name);
            }
        }

        // A bed copy draws its one kind only, fills the bed, and leaves the source asset untouched.
        [Test]
        public void BedCopy_OneKindNoLegacyNoMixing()
        {
            var main = AssetDatabase.LoadAssetAtPath<GrassSettings>("Assets/TerrainGen/Config/GrassSettings.asset");
            var src = main.flowerLayer;
            int srcTypes = src.TypeCount;
            float srcChance = src.clusterChance;
            var c = GpuFloraLab.BedCopy(src, 5, GpuFloraLab.FillFor(GpuFloraLayout.Layer.Flower), 70f);
            try
            {
                Assert.AreEqual(1, c.TypeCount);
                Assert.AreEqual(src.TypeAt(5).flowerHead, c.TypeAt(0).flowerHead);
                Assert.AreEqual(src.TypeAt(5).name, c.TypeAt(0).name);
                Assert.AreEqual(0, c.clusterLegacyKinds);
                Assert.AreEqual(0f, c.clusterMixedPatchChance);
                Assert.AreEqual(0f, c.clusterKindMix);
                Assert.AreEqual(1f, c.clusterChance);
                Assert.AreEqual(1, c.maxSlots);
                Assert.GreaterOrEqual(c.fadeEnd, 70f);
                Assert.AreEqual(GrassSystem.HighSegmentsOf(src), GrassSystem.HighSegmentsOf(c), "same strip as the layer");
                Assert.AreEqual(srcTypes, src.TypeCount, "source asset changed");
                Assert.AreEqual(srcChance, src.clusterChance, "source asset changed");
            }
            finally { Object.DestroyImmediate(c); }
        }
    }
}
