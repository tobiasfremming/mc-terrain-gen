using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 7D: the instanced small dripstones (CaveDripstones) on the lab world's first buried cavern.
    public class CaveDripstoneTests
    {
        [Test]
        public void Dripstones_DenseOnTheCeiling_WalkwayClear()
        {
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(asset, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            // copies with no crystal caves (the lab's pCrystal made this test's cavern one): the subject stays
            // the cavern this test was written for
            var world = Object.Instantiate(asset);
            var caves = Object.Instantiate(asset.caves);
            caves.pCrystal = 0f;
            world.caves = caves;
            try { Run(world); }
            finally { Object.DestroyImmediate(world); Object.DestroyImmediate(caves); }
        }

        static void Run(BiomeDensityField world)
        {
            var net = world.caves.Network(CaveFrame.Flat, world);
            CaveNode node = default;
            bool found = false;
            // (every node may look for a cliff mouth, pEntrance 1; a mouth's twilight fades within its first 35 m
            // of arc, far from the cavern it winds down to, so only skylight caverns are skipped)
            foreach (var n in CaveOpeningTests.Nodes(net, 20))
                if (n.cavern && !n.skylight && world.SampleUncarved(n.pos + Vector3.up * 30f, 0f) > 0f) { node = n; found = true; break; }
            Assert.IsTrue(found, "no buried cavern without a skylight within 20 cells of the origin");

            var down = new List<Matrix4x4>();
            var up = new List<Matrix4x4>();
            var downV = new List<float>();
            var baked = new List<Color>();
            CaveDripstones.BuildCavernForTest(world, net, node, down, up, downV, baked);
            // colour match: baked in the terrain's vertex format (R ridge 0, G cave darkness, A AO), dark in a cavern
            Assert.Greater(baked.Count, 0, "nothing baked for the terrain material");
            int darkVerts = 0;
            foreach (var c in baked)
            {
                Assert.AreEqual(0f, c.r, "R (the erosion ridge) must stay 0");
                Assert.That(c.a, Is.InRange(0.35f, 1f), "A (AO)");
                if (c.g > 0.99f) darkVerts++;
            }
            Assert.Greater(darkVerts, baked.Count / 2, "the baked vertices are not cave-dark (G = 1 - V)");
            int dark = downV.FindAll(x => x == 0f).Count;
            float area = Mathf.PI * node.radii.x * node.radii.z;
            Debug.Log($"[CaveDripstoneTests] cavern {node.cell} ({2f * node.radii.x:F0} x {2f * node.radii.z:F0} m): {down.Count} stalactites, {up.Count} stalagmites, {dark} drawn dark");
            Assert.Greater(down.Count, area / 40f, "fewer than one stalactite per 40 m2 of plan");
            // Task 8A: they read: a typical stalactite is at least half a metre, and some reach 2.5 m
            var lengths = down.ConvertAll(m => m.lossyScale.y);
            lengths.Sort();
            Assert.GreaterOrEqual(lengths[lengths.Count / 2], 0.5f, "the median stalactite is shorter than 0.5 m");
            Assert.GreaterOrEqual(lengths[lengths.Count - 1], 4f, "no stalactite of 4 m");
            // a skylight-free cavern with no mouth: no sky anywhere in it (CaveLight V buckets, 0 = dark)
            Assert.GreaterOrEqual(dark, (int)(0.95f * down.Count), "the cavern's dripstones are not drawn dark");

            int bad = 0;
            foreach (var m in down)
            {
                Vector3 top = m.GetColumn(3);
                float L = m.lossyScale.y - 0.12f;
                Vector3 tip = top + Vector3.down * (L + 0.12f);
                if (world.Sample(top + Vector3.up * 0.1f, 0.5f) < 0f) bad++;          // hangs from rock
                else if (world.Sample(tip, 0.5f) >= 0f) bad++;                       // its tip in the air
                else
                {
                    // room under the tip (2.6 m over the walkway; elsewhere they may reach to 0.6 m off the floor)
                    for (float y = 0.2f; y < 0.5f; y += 0.15f)
                        if (world.Sample(tip + Vector3.down * y, 0.5f) >= 0f) { bad++; break; }
                }
            }
            Assert.LessOrEqual(bad, down.Count / 50, $"{bad} of {down.Count} stalactites not hanging from the ceiling with room under the tip");
            foreach (var m in up)
            {
                Vector3 b = m.GetColumn(3);
                Assert.Greater(world.Sample(b + Vector3.down * 0.05f, 0.5f), -0.5f, $"a stalagmite at {b} stands on nothing");
            }
        }
    }
}
