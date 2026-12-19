using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The terrace cavern's descent (CaveNetwork.Profile): no stretch steeper than 35 degrees, the whole drop
    // delivered by the walk (no cliff on the last stretch), gours demoted when the drop cannot be delivered.
    // The floor reaches the GPU as kFloorSeg prim data, so there is no separate HLSL profile to keep in step.
    public class CaveDescentProfileTests
    {
        const float kCap = 0.70f, kEps = 1e-3f;

        static CaveNetwork Net() => new CaveNetwork(ScriptableObject.CreateInstance<CaveSettings>(), CaveFrame.Flat);   // seed 4242

        [Test]
        public void Descent_NeverSteeperThanCap_AndDeliversItsFullDrop_OverSeed4242Sweep()
        {
            var net = Net();
            var segs = new List<(float a0, float a1, float y0, float y1, bool gour)>();
            float worst = 0f, worstLast = 0f, worstResidual = 0f;
            int regions = 0;
            for (int rx = -12; rx <= 12; rx++)
                for (int ry = -12; ry <= 12; ry++)
                {
                    segs.Clear();
                    net.TerraceProfileForTest(new Vector2Int(rx, ry), segs, out float top, out float floorEnd, out int n);
                    Assert.Greater(segs.Count, 0);
                    float y = top;
                    for (int k = 0; k < segs.Count; k++)
                    {
                        var s = segs[k];
                        float len = s.a1 - s.a0, slope = (s.y0 - s.y1) / len;
                        worst = Mathf.Max(worst, Mathf.Abs(slope));
                        if (k == segs.Count - 1) worstLast = Mathf.Max(worstLast, Mathf.Abs(slope));
                        Assert.LessOrEqual(Mathf.Abs(slope), kCap + kEps, $"region ({rx},{ry}) stretch {k} [{s.a0:F1}..{s.a1:F1}] slope {slope:F3}");
                        Assert.LessOrEqual(s.y0, y + kEps, $"region ({rx},{ry}) stretch {k} starts above the previous end");   // ledges only drop
                        y = s.y1;
                    }
                    float residual = Mathf.Abs(y - floorEnd);
                    worstResidual = Mathf.Max(worstResidual, residual);
                    Assert.AreEqual(0f, residual, 1e-3f, $"region ({rx},{ry}): the descent ends {residual:F3} m off the hall floor");
                    Assert.AreEqual(n * 24f, segs[segs.Count - 1].a1, 1e-3f, $"region ({rx},{ry}) length");
                    regions++;
                }
            Assert.AreEqual(625, regions);
            Debug.Log($"[CaveDescentProfileTests] {regions} regions: max |slope| {worst:F3} (cap {kCap}), last stretch max {worstLast:F3}, worst landing residual {worstResidual:E2} m");
        }

        [Test]
        public void Descent_IsDeterministic()
        {
            var a = new List<(float, float, float, float, bool)>(); var b = new List<(float, float, float, float, bool)>();
            Net().TerraceProfileForTest(new Vector2Int(3, 7), a, out _, out _, out _);
            Net().TerraceProfileForTest(new Vector2Int(3, 7), b, out _, out _, out _);
            CollectionAssert.AreEqual(a, b);
        }

        // Values from the Python model (diag-seam/fix3.py), 4 decimals: (a1, y1, gour) per stretch.
        static readonly (Vector2Int region, (float a1, float y1, bool gour)[] rows)[] Reference =
        {
            (new Vector2Int(4, -1), new[] { (7.9936f, -85.2417f, false), (20.6937f, -85.9755f, true), (35.3148f, -86.9673f, true), (49.6390f, -88.2948f, true), (63.3668f, -89.4859f, true), (78.0439f, -99.7598f, false), (83.3167f, -103.4507f, false), (94.0702f, -110.9782f, false), (102.8201f, -117.1031f, false), (117.8740f, -126.2686f, false), (124.7853f, -131.1065f, false), (139.2498f, -140.3603f, false), (144.0000f, -142.0000f, false) }),
            (new Vector2Int(0, 0), new[] { (8.6878f, -85.7276f, false), (15.5281f, -89.4019f, false), (24.9478f, -95.5969f, false), (40.8851f, -96.5816f, true), (48.9531f, -101.1014f, false), (53.2964f, -103.9446f, false), (67.7924f, -105.3676f, true), (72.3989f, -108.5922f, false), (87.4505f, -110.0313f, true), (102.9612f, -119.1365f, false), (109.8913f, -123.9876f, false), (115.3146f, -126.6114f, false), (128.2469f, -134.8521f, false), (134.6335f, -138.0542f, false), (144.0000f, -142.0000f, false) }),
            (new Vector2Int(-7, 3), new[] { (9.8274f, -86.5254f, false), (19.3423f, -93.3547f, false), (24.1993f, -96.7546f, false), (33.0153f, -102.0177f, false), (42.2709f, -107.6285f, false), (46.9479f, -111.1759f, false), (62.3497f, -112.5154f, true), (72.9503f, -113.4906f, true), (88.6625f, -114.9433f, true), (100.9091f, -116.0212f, true), (110.1723f, -122.7189f, false), (124.2715f, -130.8345f, false), (136.3574f, -139.2946f, false), (144.0000f, -142.0000f, false) }),
        };

        [Test]
        public void Descent_MatchesPythonModel()
        {
            var net = Net();
            foreach (var (region, rows) in Reference)
            {
                var segs = new List<(float a0, float a1, float y0, float y1, bool gour)>();
                net.TerraceProfileForTest(region, segs, out _, out _, out _);
                Assert.AreEqual(rows.Length, segs.Count, $"region {region}: stretch count");
                for (int k = 0; k < rows.Length; k++)
                {
                    Assert.AreEqual(rows[k].a1, segs[k].a1, 2e-4f, $"region {region} stretch {k} end");
                    Assert.AreEqual(rows[k].y1, segs[k].y1, 2e-4f, $"region {region} stretch {k} height");
                    Assert.AreEqual(rows[k].gour, segs[k].gour, $"region {region} stretch {k} gour");
                }
            }
        }
    }
}
