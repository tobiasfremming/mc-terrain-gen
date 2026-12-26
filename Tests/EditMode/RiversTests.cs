using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class RiversTests
    {
        // A river from the east to the sea in the west with a bend in it, and a brook from the north that joins it. 75 m cells
        const int W = 24, D = 16;
        static Rivers Two(out byte[] kind)
        {
            var k = new byte[W * D]; var level = new float[W * D]; var flow = new Vector2[W * D]; var wide = new float[W * D]; for (int i = 0; i < k.Length; i++) level[i] = 20f; for (int z = 0; z < D; z++) for (int x = 0; x < 2; x++) { k[z * W + x] = 1; level[z * W + x] = 0f; }
            int[] row = { 0, 0, 5, 5, 5, 6, 7, 8, 8, 8, 7, 6, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6 }; for (int x = 21; x >= 2; x--) { int c = row[x] * W + x; k[c] = 4; level[c] = (x - 1) * 0.6f; wide[c] = 40f - x; int next = x > 2 ? row[x - 1] : row[x]; flow[c] = new Vector2(-1f, next - row[x]).normalized; }
            for (int z = 14; z > 8; z--) { int c = z * W + 9; k[c] = 4; level[c] = 4.8f + (z - 8) * 1.5f; wide[c] = 12f; flow[c] = new Vector2(0f, -1f); } kind = k; return new Rivers(W, D, 75f, k, i => level[i], i => level[i] - 1.5f, i => flow[i], i => wide[i]);
        }

        [Test]
        public void NothingJumps_AlsoWhereTwoRiversMeet()
        {
            var r = Two(out _); var rnd = new System.Random(4); float level = 0f, edge = 0f, ground = 0f; int wet = 0; for (int k = 0; k < 250; k++)
            {
                double a = rnd.NextDouble() * 6.283, x = (k % 2 == 0 ? 9.5 + 3 * (rnd.NextDouble() - 0.5) : 2.5 + 18 * rnd.NextDouble()) * 75, z = (k % 2 == 0 ? 8.5 + 3 * (rnd.NextDouble() - 0.5) : 5 + 4 * rnd.NextDouble()) * 75; var was = r.At(x, z);
                for (int i = 0; i < 300; i++) { x += 0.05 * Math.Cos(a); z += 0.05 * Math.Sin(a); var p = r.At(x, z); if (p.near && was.near && p.edge < 5f) { if (p.edge < 0f) wet++; level = Mathf.Max(level, Mathf.Abs(p.level - was.level)); edge = Mathf.Max(edge, Mathf.Abs(p.edge - was.edge)); ground = Mathf.Max(ground, Mathf.Abs(Rivers.Ground(p, 30f) - Rivers.Ground(was, 30f))); } was = p; }
            }
            Assert.Greater(wet, 3000); Assert.Less(level, 0.03f); Assert.Less(edge, 0.06f); Assert.Less(ground, 0.2f, "of 5 cm");
        }

        [Test]
        public void WaterRunsDownToTheSea()
        {
            var r = Two(out _); double x = 21.3 * 75, z = 6.5 * 75; float last = 1e9f; int steps = 0; for (; steps < 4000 && x > 2.2 * 75; steps++) { var p = r.At(x, z); Assert.IsTrue(p.near && p.edge < 0f, $"left the river at {x / 75:0.0} {z / 75:0.0}"); Assert.LessOrEqual(p.level, last + 0.02f); last = p.level; x += p.flow.x; z += p.flow.y; } Assert.Less(x, 2.3 * 75);
        }

        [Test]
        public void TheBedIsUnderTheWater_AndTheBanksHoldIt()
        {
            var r = Two(out _); for (double z = 4 * 75; z < 10 * 75; z += 1.7) for (double x = 4 * 75; x < 20 * 75; x += 3.3)
            {
                var p = r.At(x, z); if (!p.near) continue; foreach (float land in new[] { Mathf.Max(0.2f, p.level - 3f), p.level + 0.1f, p.level + 12f }) { float g = Rivers.Ground(p, land); if (p.edge < 0f) Assert.LessOrEqual(g, p.level); else if (p.edge < 5f) Assert.GreaterOrEqual(g, p.level); if (p.edge > 45f && land > p.level) Assert.AreEqual(land, g, 0.001f); }
            }
        }

        [Test]
        public void ARiverThrowsUpNoBanksInTheSea()
        {
            var r = Two(out _); int n = 0; for (double z = 4 * 75; z < 7 * 75; z += 1.3) for (double x = 75; x < 3 * 75; x += 2.1) { var p = r.At(x, z); if (!p.near) continue; n++; Assert.LessOrEqual(Rivers.Ground(p, -4f), p.edge < 0f ? p.level : -4f + 0.001f); } Assert.Greater(n, 1000);
        }
    }
}
