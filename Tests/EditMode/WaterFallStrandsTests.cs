using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // A narrow fall as strands: ~6 per m of width (+2 core), one trail each, and the fall spreads as it drops.
    public class WaterFallStrandsTests
    {
        [Test]
        public void Strands_CountAndSpread()
        {
            var spine = new List<Vector3> { new Vector3(0f, 40f, 0f), new Vector3(0f, 0f, 2f) };
            var m = WaterRivers.BuildStrandMesh(spine, Vector3.forward, 2.2f, 1.4f, 7u);
            try
            {
                int rows = 41, strands = 13 + 2;
                Assert.AreEqual(strands * rows * 2, m.vertexCount);
                var v = m.vertices;
                float Spread(int r)
                {
                    float lo = float.MaxValue, hi = float.MinValue;
                    for (int k = 0; k < strands - 2; k++) { float x = v[(k * rows + r) * 2].x; lo = Mathf.Min(lo, x); hi = Mathf.Max(hi, x); }
                    return hi - lo;
                }
                Assert.Greater(Spread(rows - 1), 1.3f * Spread(0), "the fall widens as it drops");
            }
            finally { Object.DestroyImmediate(m); }
        }
    }
}
