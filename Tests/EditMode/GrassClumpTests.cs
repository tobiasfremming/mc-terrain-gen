using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 2 (grass-ghost): Voronoi clumps and the 32-byte blade record.
    // GrassClumpCpu mirrors GrassCommon.hlsl's GrassClumpAt. Written offline: UNRUN in Unity so far.
    public class GrassClumpTests
    {
        const float kCell = 1.8f;

        // Two chunks meeting at a tile edge evaluate the clump on either side of
        // it: the id must not change across the edge unless the point is on a
        // Voronoi border. x = 16 is a chunk edge (not a cell line); x = 16.2 is a
        // cell line of the 1.8 m grid, where the 3x3 neighbourhood switches cells.
        [Test]
        public void Clump_IsContinuousAcrossTileEdge()
        {
            var rng = new System.Random(1234);
            var dx = new Vector3(1e-4f, 0f, 0f);
            int checkedCount = 0;
            foreach (float x in new[] { 16f, 9f * kCell })
            {
                for (int i = 0; i < 200; i++)
                {
                    var p = new Vector3(x, (float)rng.NextDouble() * 20f, (float)(rng.NextDouble() * 400.0 - 200.0));
                    var a = GrassClumpCpu.At(p - dx, Vector3.up, kCell);
                    var b = GrassClumpCpu.At(p + dx, Vector3.up, kCell);
                    if (GrassClumpCpu.At(p, Vector3.up, kCell).gap < 1e-3f) continue;   // on a Voronoi border
                    checkedCount++;
                    Assert.AreEqual(a.id, b.id, "clump id across the edge at " + p);
                    Assert.AreEqual(a.centre, b.centre, "clump centre at " + p);
                    Assert.AreEqual(a.heightScale, b.heightScale, "clump height at " + p);
                }
            }
            Assert.Greater(checkedCount, 300, "most points are off a border");
        }

        [Test]
        public void Clump_DeterministicFromSeed()
        {
            var p = new Vector3(37.25f, 4.5f, -112.75f);
            var a = GrassClumpCpu.At(p, Vector3.up, kCell);
            var b = GrassClumpCpu.At(p, Vector3.up, kCell);
            Assert.AreEqual(a, b);
        }

        [Test]
        public void Blade_StrideIs32()
        {
            Assert.AreEqual(32, Marshal.SizeOf<GrassSystem.Blade>());
            Assert.AreEqual(GrassSystem.BladeStride, Marshal.SizeOf<GrassSystem.Blade>());
        }
    }
}
