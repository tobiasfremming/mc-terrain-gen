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
            Assert.AreEqual(a.trees.Count, b.trees.Count);
            for (int i = 0; i < a.trees.Count; i++) { Assert.AreEqual(a.trees[i].pos, b.trees[i].pos); Assert.AreEqual(a.trees[i].scale, b.trees[i].scale); }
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
            foreach (var n in WildFlowers.Names) Assert.AreEqual(1, p.beds.FindAll(b => b.name == n && b.group == GpuFloraLayout.WildGroup).Count, n);
            Assert.AreEqual(total + WildFlowers.Names.Length, p.beds.Count);
            Assert.AreEqual("Wild flowers", p.groups[GpuFloraLayout.WildGroup].name);
            Assert.AreEqual(10 + GpuFloraLayout.NewStands.Length, GpuFloraLayout.FirstShoreGroup);
            Assert.AreEqual(GpuFloraLayout.FirstShoreGroup + 3 + p.water.Count, p.groups.Count);   // beach, waterline, pond, then one per stand of water plants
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

        // ---- the grove (GPU trees plan 2026-12-23, Task 11) ----

        [Test]
        public void Layout_TreesClearOfBedsAndPaths()
        {
            var p = GpuFloraLayout.Build();
            Assert.Greater(p.trees.Count, 0);
            var all = new List<GpuFloraLayout.Bed>(p.beds) { p.plot };
            foreach (var t in p.trees)
            {
                string n = GpuFloraLayout.TreeName(t.species) + " " + t.variant;
                float clear = GpuFloraLayout.IsBush(t.species) ? GpuFloraLayout.TreeCrownRadius(t.species, t.variant) * t.scale + GpuFloraLayout.BushClearance : GpuFloraLayout.TreeClearance;
                foreach (var b in all) Assert.IsFalse(GpuFloraLayout.InBed(b, t.pos.x, t.pos.y, clear), $"{n} within {clear} m of {b.name}");
                Assert.IsFalse(GpuFloraLayout.OnPath(t.pos.x, t.pos.y, clear), $"{n} within {clear} m of a path");
            }
        }

        // Trunks >= 0.6 x (crown radius a + crown radius b) apart, radii x instance scale.
        [Test]
        public void Layout_TreesSpaced()
        {
            var p = GpuFloraLayout.Build();
            for (int i = 0; i < p.trees.Count; i++)
                for (int j = i + 1; j < p.trees.Count; j++)
                {
                    var a = p.trees[i]; var b = p.trees[j];
                    float need = GpuFloraLayout.TreeSpacing * (GpuFloraLayout.TreeCrownRadius(a.species, a.variant) * a.scale + GpuFloraLayout.TreeCrownRadius(b.species, b.variant) * b.scale);
                    Assert.GreaterOrEqual((a.pos - b.pos).magnitude, need, $"trees {i} and {j} too close");
                }
        }

        [Test]
        public void Layout_TreeCountsMatch()
        {
            var p = GpuFloraLayout.Build();
            var n = new int[GpuFloraLayout.TreeSpeciesCount];
            int fresh = 0;
            foreach (var t in p.trees) if (t.species < n.Length) n[t.species]++; else fresh++;
            int spots = 0; foreach (var q in GpuFloraLayout.NewPlants) spots += q.spots.Length;
            Assert.AreEqual(spots, fresh);
            for (int g = 0; g < GpuFloraLayout.NewStands.Length; g++) Assert.AreEqual(GpuFloraLayout.NewStands[g], p.groups[10 + g].name);
            // the tropics stand on their own floor, everything else on the lawn; and that floor leaves the grass its 96 tiles
            foreach (var t in p.trees)
            {
                bool hot = t.species >= GpuFloraLayout.TreeSpeciesCount && GpuFloraLayout.NewPlants[t.species - GpuFloraLayout.TreeSpeciesCount].stand is 7 or 8;
                Assert.AreEqual(hot, GpuFloraLayout.ForestFloor(t.pos.x, t.pos.y), GpuFloraLayout.TreeName(t.species));
            }
            for (float x = -64f; x <= 64f; x += 1f) { Assert.IsFalse(GpuFloraLayout.ForestFloor(x, 112f)); Assert.IsTrue(GpuFloraLayout.ForestFloor(x, 128f)); }
            Assert.AreEqual(GpuFloraLayout.NewPlantCount, GpuFloraLayout.NewPlants.Length);
            var named = new HashSet<string>();
            foreach (var n2 in GpuFloraLayout.NewPlants)
            {
                Assert.IsTrue(named.Add(n2.name), "two plants named " + n2.name);
                if (n2.book != null) Assert.IsNotNull(PlantBook.Find(n2.book), n2.book); else CollectionAssert.Contains(TreePresets.Names, n2.preset);
            }
            CollectionAssert.AreEqual(GpuFloraLayout.TreeCounts, n);
            Assert.AreEqual("Oaks", p.groups[7].name);
            Assert.AreEqual("Pines", p.groups[8].name);
            Assert.AreEqual("Olives", p.groups[9].name);   // Task 13
            Assert.AreEqual(GpuFloraLayout.TreeSpeciesCount, GpuFloraLayout.TreeCrownRadii.Length);
        }

        // Trunks inside the grown field (+-64 m) with 4 m to spare, the crown (0.8 r) on the ground across x; scales
        // within 0.75-1.3 and spread (the user asked for a lot of size variation).
        [Test]
        public void Layout_TreesInsideField()
        {
            var p = GpuFloraLayout.Build();
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var t in p.trees)
            {
                Assert.LessOrEqual(Mathf.Abs(t.pos.x), GpuFloraLayout.FieldHalf - 4f);
                Assert.That(t.pos.y, Is.InRange(-GpuFloraLayout.FieldHalf + 4f, GpuFloraLayout.FieldNorth - 4f));
                Assert.LessOrEqual(Mathf.Abs(t.pos.x) + 0.8f * GpuFloraLayout.TreeCrownRadius(t.species, t.variant) * t.scale, GpuFloraLayout.FieldHalf + 1e-3f);
                Assert.That(t.scale, Is.InRange(GpuFloraLayout.TreeScaleMin, GpuFloraLayout.TreeScaleMax));
                lo = Mathf.Min(lo, t.scale); hi = Mathf.Max(hi, t.scale);
            }
            Assert.Greater(hi - lo, 0.4f, "scales spread");
            var lab = new GameObject("lab").AddComponent<GpuFloraLab>();
            try { Assert.GreaterOrEqual(lab.FieldHalfExtent, GpuFloraLayout.FieldHalf, "the lab's default ground holds the grove"); Assert.GreaterOrEqual(lab.FieldHalfExtent + lab.tilesNorth * lab.tileSize, GpuFloraLayout.FieldNorth); }
            finally { Object.DestroyImmediate(lab.gameObject); }
        }

        // The windswept yaw puts the baked downwind side (windDirDeg, object space) on the world wind azimuth.
        [Test]
        public void Windswept_YawFacesTheWind()
        {
            const float windDir = 0f, windAz = 73f;
            Quaternion q = GpuFloraLayout.WindsweptRotation(windAz, windDir);
            float a = windDir * Mathf.Deg2Rad;
            Vector3 w = q * new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            Assert.AreEqual(windAz, GpuFloraLayout.Azimuth(new Vector2(w.x, w.z)), 1e-3f);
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
