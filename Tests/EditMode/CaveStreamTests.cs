using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 8D: cave streams (channels in passage floors) and the StreamPaths API the water track renders from.
    public class CaveStreamTests
    {
        static readonly Func<Vector3, float> Rock = q => 200f - q.y;

        [Test]
        public void StreamPaths_ChannelsCarved_DownhillAndDeterministic()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            try
            {
                s.pStream = 0.35f;
                var net = new CaveNetwork(s, CaveFrame.Flat);
                var streams = new List<CaveStream>();
                var falls = new List<CaveFall>();
                net.StreamPaths(Vector3.zero, 800f, streams, falls);
                Assert.GreaterOrEqual(streams.Count, 10, "fewer than 10 streams within 800 m");
                Assert.Greater(falls.Count, 0, "no waterfall within 800 m");

                int points = 0, inAir = 0, bed = 0;
                foreach (var st in streams)
                {
                    Assert.AreEqual(st.points.Length, st.width.Length);
                    Assert.AreEqual(st.points.Length, st.surface.Length);
                    Assert.GreaterOrEqual(st.surface[0], st.surface[st.surface.Length - 1], "a stream runs uphill");
                    foreach (var p in st.points)
                    {
                        points++;
                        if (net.Carve(p, Rock(p), 0.5f, Rock, 1f) < 0f) inAir++;
                        Vector3 below = p - Vector3.up * 1.2f;
                        if (net.Carve(below, Rock(below), 0.5f, Rock, 1f) >= 0f) bed++;
                    }
                }
                Debug.Log($"[CaveStreamTests] {streams.Count} streams, {falls.Count} falls; {points} points: {inAir} surface in air, {bed} with rock 1.2 m below");
                Assert.GreaterOrEqual(inAir, (int)(0.85f * points), "the water line is not in the carved channel");
                Assert.GreaterOrEqual(bed, (int)(0.7f * points), "no channel bed under the water line");
                foreach (var f in falls)
                {
                    Assert.Greater(f.top.y - f.bottom.y, 5f, "a fall that does not drop");
                    // the plunge pool: air 0.6 m under the passage floor at its foot (its water: 0.1 m under the floor)
                    Assert.Greater(f.poolRadius, 0f, "a fall without a plunge pool");
                    Vector3 under = f.pool - Vector3.up * 0.6f;
                    Assert.Less(net.Carve(under, Rock(under), 0.5f, Rock, 1f), 0f, $"no pool carved at the foot of the fall at {f.pool}");
                }

                var again = new List<CaveStream>();
                net.StreamPaths(Vector3.zero, 800f, again, new List<CaveFall>());
                Assert.AreEqual(streams.Count, again.Count);
                for (int i = 0; i < streams.Count; i++) Assert.AreEqual(streams[i].points[0], again[i].points[0]);
            }
            finally { UnityEngine.Object.DestroyImmediate(s); }
        }
    
        // Feedback C8: some great caverns get a fall from a passage high on the wall straight into their lake:
        // StreamPaths reports it (poolRadius 0, landing at the lake's level), its mouth is open and it lands on water.
        [Test]
        public void GreatCavernFalls_LandInTheLake()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            try
            {
                s.pGreatCavern = 0.3f;
                s.pStream = 0.35f;
                var net = new CaveNetwork(s, CaveFrame.Flat);
                var greats = new List<GreatCavern>();
                net.GreatCavernsNear(Vector2.zero, 3000f, greats);
                var streams = new List<CaveStream>();
                var falls = new List<CaveFall>();
                net.StreamPaths(Vector3.zero, 3000f, streams, falls);
                int found = 0;
                foreach (var f in falls)
                {
                    if (f.poolRadius != 0f) continue;
                    bool great = false;
                    foreach (var g in greats)
                        if (g.hasFall && Mathf.Abs(f.bottom.y - g.lakeLevel) < 0.01f && new Vector2(f.bottom.x - g.centre.x, f.bottom.z - g.centre.z).magnitude < Mathf.Max(g.radii.x, g.radii.z)) great = true;
                    if (!great) continue;
                    found++;
                    Vector3 below = f.bottom + Vector3.down * 0.5f, mouth = f.top + Vector3.up * 0.3f;
                    Assert.Less(net.Carve(below, Rock(below), 1f, Rock, 1f), 0f, $"the fall at {f.top} does not land on the lake");
                    Assert.Less(net.Carve(mouth, Rock(mouth), 1f, Rock, 1f), 0f, $"the fall's mouth at {f.top} is closed");
                    Assert.Greater(f.top.y - f.bottom.y, 5f, "a great fall that does not drop");
                }
                Assert.Greater(found, 0, "no great-cavern fall within 3 km");
            }
            finally { UnityEngine.Object.DestroyImmediate(s); }
        }
}
}
