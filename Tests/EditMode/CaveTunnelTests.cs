using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 5b: organic tunnels (meandering round-cone chains, per-tunnel
    // radius classes, pinches and swells, section types with a sediment
    // floor, side pockets). One seed (the CaveSettings default, 4242), flat
    // world, deep rock (ground at y = 200) so the gate never closes a tunnel.
    public class CaveTunnelTests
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

        static float Carved(CaveNetwork net, Vector3 p) => net.Carve(p, Rock(p), 0f, Rock, 1f);

        static bool Less(Vector3Int a, Vector3Int b) => a.x != b.x ? a.x < b.x : (a.y != b.y ? a.y < b.y : a.z < b.z);

        // Every edge with an endpoint in cells x, z in [-r, r], once.
        static List<CaveEdge> Edges(CaveNetwork net, int r)
        {
            var list = new List<CaveEdge>();
            var seen = new HashSet<(Vector3Int, Vector3Int)>();
            var tmp = new List<CaveEdge>();
            for (int x = -r; x <= r; x++)
                for (int z = -r; z <= r; z++)
                {
                    tmp.Clear();
                    net.EdgesOf(new Vector3Int(x, -1, z), tmp);
                    foreach (var e in tmp)
                        if (seen.Add(Less(e.a.cell, e.b.cell) ? (e.a.cell, e.b.cell) : (e.b.cell, e.a.cell))) list.Add(e);
                }
            return list;
        }

        static float Arc(List<Vector3> path)
        {
            float a = 0f;
            for (int i = 1; i < path.Count; i++) a += (path[i] - path[i - 1]).magnitude;
            return a;
        }

        [Test]
        public void Tunnels_NotStraight()
        {
            var net = Net();
            var edges = Edges(net, 4);
            var path = new List<Vector3>();
            int bent = 0;
            foreach (var e in edges)
            {
                net.TunnelPath(e, path, out _, out _, out _);
                Vector3 a = path[0], b = path[path.Count - 1];
                float dev = 0f;
                foreach (var p in path) dev = Mathf.Max(dev, CaveSdf.Capsule(p, a, b, 0f));
                if (dev >= 0.1f * (b - a).magnitude) bent++;
            }
            Debug.Log($"[CaveTunnelTests] {bent} of {edges.Count} tunnels deviate >= 0.1 x their chord");
            Assert.Greater(edges.Count, 20);
            Assert.GreaterOrEqual(bent, Mathf.CeilToInt(0.8f * edges.Count), "most tunnels should meander");
        }

        [Test]
        public void Tunnels_RadiusVaries()
        {
            var net = Net();
            var edges = Edges(net, 4);
            var path = new List<Vector3>();
            var baseR = new List<float>();
            var ratio = new List<float>();
            foreach (var e in edges)
            {
                net.TunnelPath(e, path, out float R, out _, out _);
                baseR.Add(R);
                var rs = new List<float>();
                float arc = Arc(path);
                for (float s = 0f; s <= arc; s += 2f) rs.Add(net.TunnelRadiusAlong(e, s));
                float mean = 0f, v = 0f;
                foreach (var r in rs) mean += r;
                mean /= rs.Count;
                foreach (var r in rs) v += (r - mean) * (r - mean);
                ratio.Add(Mathf.Sqrt(v / rs.Count) / mean);
            }
            baseR.Sort();
            ratio.Sort();
            int crawl = baseR.FindAll(r => r < 2.2f).Count, gallery = baseR.FindAll(r => r > 5.5f).Count;
            Debug.Log($"[CaveTunnelTests] {edges.Count} tunnels: base radius {baseR[0]:F1} .. {baseR[baseR.Count - 1]:F1} m (median {baseR[baseR.Count / 2]:F1}), " +
                      $"{crawl} crawlways, {gallery} galleries; along-path std / mean median {ratio[ratio.Count / 2]:F2}");
            // Task 7B: mostly galleries (the user prefers them), crawlways rare
            Assert.LessOrEqual(crawl, Mathf.CeilToInt(0.05f * baseR.Count), "crawlways are not rare");
            Assert.GreaterOrEqual(baseR[baseR.Count / 2], 4f, "the typical passage is not a gallery");
            Assert.Greater(gallery, 0, "no large gallery");
            Assert.GreaterOrEqual(ratio[ratio.Count / 2], 0.2f, "the radius along a typical tunnel varies by less than 20 %");
        }

        // Phreatic tubes (the sediment-filled type): across the section at a
        // few places along each tunnel, the floor profile bends less than the
        // roof (mean |second difference| of the floor and roof heights over
        // the middle 60 % of the width, bisected to 1 cm).
        [Test]
        public void Tunnels_FloorFlatter()
        {
            var net = Net();
            var path = new List<Vector3>();
            float floorC = 0f, roofC = 0f;
            int sections = 0;
            foreach (var e in Edges(net, 3))
            {
                net.TunnelPath(e, path, out _, out int sec, out _);
                if (sec != 0 || e.river) continue;
                for (int k = 2; k < path.Count - 2; k += 3)
                {
                    Vector3 c = net.Unwarped(path[k], 1f);
                    Vector3 d = path[k + 1] - path[k - 1];
                    d.y = 0f;
                    d.Normalize();
                    Vector3 side = Vector3.Cross(Vector3.up, d);
                    if (Carved(net, c) >= 0f) continue;
                    float hw = 0f;
                    for (float w = 0.25f; w < 40f; w += 0.25f)
                    {
                        if (Carved(net, c + side * w) >= 0f || Carved(net, c - side * w) >= 0f) break;
                        hw = w;
                    }
                    if (hw < 1f) continue;
                    var fl = new float[9];
                    var rf = new float[9];
                    bool ok = true;
                    for (int j = 0; j < 9 && ok; j++)
                    {
                        Vector3 q = c + side * ((j - 4) / 4f * 0.6f * hw);
                        fl[j] = -Edge(net, q, -1f);
                        rf[j] = Edge(net, q, 1f);
                        ok = !float.IsNaN(fl[j]) && !float.IsNaN(rf[j]);
                    }
                    if (!ok) continue;
                    for (int j = 1; j < 8; j++)
                    {
                        floorC += Mathf.Abs(fl[j + 1] - 2f * fl[j] + fl[j - 1]) / 7f;
                        roofC += Mathf.Abs(rf[j + 1] - 2f * rf[j] + rf[j - 1]) / 7f;
                    }
                    sections++;
                }
            }
            Debug.Log($"[CaveTunnelTests] {sections} phreatic sections: floor curvature {floorC / sections:F3}, roof {roofC / sections:F3}");
            Assert.Greater(sections, 10);
            Assert.Less(floorC, roofC, "the floor is not flatter than the roof");
        }

        // distance from q to the first rock along +-up, bisected to 1 cm
        static float Edge(CaveNetwork net, Vector3 q, float sg)
        {
            for (float dy = 0.25f; dy < 60f; dy += 0.25f)
                if (Carved(net, q + Vector3.up * (sg * dy)) >= 0f)
                {
                    float lo = dy - 0.25f, hi = dy;
                    for (int i = 0; i < 14; i++)
                    {
                        float m = 0.5f * (lo + hi);
                        if (Carved(net, q + Vector3.up * (sg * m)) >= 0f) hi = m; else lo = m;
                    }
                    return 0.5f * (lo + hi);
                }
            return float.NaN;
        }

        // An air path from A to B along each edge: a 6-connected flood fill
        // of carved air on a grid (spacing R / 3, 0.4 .. 1.5 m) inside a
        // corridor round the centreline (rBound + warp bound + 1 m), from the
        // air next to A's end until it comes within reach of B's.
        [Test]
        public void Tunnels_Connected()
        {
            var net = Net();
            var path = new List<Vector3>();
            int tested = 0;
            foreach (var e in Edges(net, 4))
            {
                net.TunnelPath(e, path, out float R, out _, out float rb);
                if (R > 5f) continue;   // keep the grid small
                Assert.IsTrue(Connected(net, path, R, rb, out int cells), $"no air path along {e.a.cell} - {e.b.cell} (R {R:F1}, {cells} air cells reached)");
                if (++tested == 6) break;
            }
            Assert.AreEqual(6, tested);
        }

        static bool Connected(CaveNetwork net, List<Vector3> path, float R, float rb, out int cells)
        {
            float step = Mathf.Clamp(R / 3f, 0.4f, 1.5f), corr = rb + 17f;
            Vector3 lo = path[0];
            foreach (var p in path) lo = Vector3.Min(lo, p);
            lo -= Vector3.one * corr;
            Vector3 W(Vector3Int c) => lo + (Vector3)c * step;
            bool InCorr(Vector3 p)
            {
                for (int i = 0; i + 1 < path.Count; i++) if (CaveSdf.Capsule(p, path[i], path[i + 1], corr) < 0f) return true;
                return false;
            }
            Vector3 a = net.Unwarped(path[0], 1f), b = net.Unwarped(path[path.Count - 1], 1f);
            var seen = new HashSet<Vector3Int>();
            var q = new Queue<Vector3Int>();
            var s = Vector3Int.FloorToInt((a - lo) / step);
            for (int dx = -3; dx <= 3; dx++)
                for (int dy = -3; dy <= 3; dy++)
                    for (int dz = -3; dz <= 3; dz++)
                    {
                        var c = s + new Vector3Int(dx, dy, dz);
                        if (seen.Add(c) && Carved(net, W(c)) < 0f) q.Enqueue(c);
                    }
            var nb = new[] { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1) };
            cells = 0;
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                cells++;
                if ((W(c) - b).magnitude < 3f * step + 2f) return true;
                foreach (var d in nb)
                {
                    var n = c + d;
                    if (!seen.Add(n)) continue;
                    Vector3 p = W(n);
                    if (InCorr(p) && Carved(net, p) < 0f) q.Enqueue(n);
                }
            }
            return false;
        }

        // The noise-terrain floater rule: round three nodes with >= 3 tunnels,
        // a 70 x 50 x 70 m grid at 1 m; every solid cell must connect (6-way)
        // to rock on the grid's boundary.
        [Test]
        public void Tunnels_NoFloaters()
        {
            var net = Net();
            var tmp = new List<CaveEdge>();
            int nodes = 0;
            for (int x = -2; x <= 2 && nodes < 3; x++)
                for (int z = -2; z <= 2 && nodes < 3; z++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n)) continue;
                    tmp.Clear();
                    net.EdgesOf(n.cell, tmp);
                    if (tmp.Count < 3) continue;
                    nodes++;
                    Assert.AreEqual(0, Floaters(net, n.pos, out int air), $"floating rock round node {n.cell}");
                    Assert.Greater(air, 0, $"no air round node {n.cell}");
                }
            Assert.AreEqual(3, nodes);
        }

        // sampled with fw = 1, the grid's spacing (Task 6: thin speleothem tips
        // retract below 1.5 x the spacing, as a mesher at that spacing sees them)
        static int Floaters(CaveNetwork net, Vector3 c, out int air) => Floaters(q => net.Carve(q, Rock(q), 1f, Rock, 1f), c, out air);

        internal static int Floaters(Func<Vector3, float> density, Vector3 c, out int air)
        {
            const int N = 70, NY = 50;
            Vector3 lo = c - new Vector3(N / 2, NY / 2, N / 2);
            var solid = new bool[N, NY, N];
            var seen = new bool[N, NY, N];
            air = 0;
            for (int x = 0; x < N; x++)
                for (int y = 0; y < NY; y++)
                    for (int z = 0; z < N; z++)
                    {
                        solid[x, y, z] = density(lo + new Vector3(x, y, z)) >= 0f;
                        if (!solid[x, y, z]) air++;
                    }
            var q = new Queue<Vector3Int>();
            for (int x = 0; x < N; x++)
                for (int y = 0; y < NY; y++)
                    for (int z = 0; z < N; z++)
                        if ((x == 0 || y == 0 || z == 0 || x == N - 1 || y == NY - 1 || z == N - 1) && solid[x, y, z])
                        {
                            seen[x, y, z] = true;
                            q.Enqueue(new Vector3Int(x, y, z));
                        }
            var nb = new[] { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1) };
            while (q.Count > 0)
            {
                var p = q.Dequeue();
                foreach (var d in nb)
                {
                    var n = p + d;
                    if (n.x < 0 || n.y < 0 || n.z < 0 || n.x >= N || n.y >= NY || n.z >= N) continue;
                    if (!solid[n.x, n.y, n.z] || seen[n.x, n.y, n.z]) continue;
                    seen[n.x, n.y, n.z] = true;
                    q.Enqueue(n);
                }
            }
            int fl = 0;
            for (int x = 0; x < N; x++)
                for (int y = 0; y < NY; y++)
                    for (int z = 0; z < N; z++)
                        if (solid[x, y, z] && !seen[x, y, z]) fl++;
            return fl;
        }

        // Reach: the cached neighbourhood equals the radius-2 reference round
        // the meandering tunnels, flat and on the planet at the (1,1,1)
        // diagonal (exact).
        [Test]
        public void Tunnels_MatchReference_FlatAndPlanet()
        {
            var net = Net();
            var rng = new System.Random(15);
            var path = new List<Vector3>();
            var edges = Edges(net, 4);
            int changed = 0;
            for (int i = 0; i < 1500; i++)
            {
                var e = edges[rng.Next(edges.Count)];
                net.TunnelPath(e, path, out _, out _, out _);
                var p = path[rng.Next(path.Count)] + new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f) * 70f;
                float d = Rock(p), got = net.Carve(p, d, 0f, Rock);
                Assert.AreEqual(net.CarveReference(p, d, 0f, Rock, 2), got, 0f, $"flat {p}");
                if (got != d) changed++;
            }
            Assert.Greater(changed, 0);

            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            // review I2: also a small planet, where the shell projection stretches the reach
            foreach (float R in new[] { 100000f, 1000f })
            {
            var frame = CaveFrame.Planet(Vector3.zero, R);
            var planet = new CaveNetwork(s, frame);
            Func<Vector3, float> sphere = q => 200f - frame.Altitude(q);
            Vector3 diag = new Vector3(1f, 1f, 1f).normalized;
            int pc = 0;
            for (int i = 0; i < 1500; i++)
            {
                var off = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * Mathf.Min(1500f, 0.8f * R);
                Vector3 p = (diag * R + off).normalized * (R + (float)rng.NextDouble() * 215f - 205f);
                float d = sphere(p), got = planet.Carve(p, d, 0f, sphere);
                Assert.AreEqual(planet.CarveReference(p, d, 0f, sphere, 2), got, 0f, $"planet R {R} at {p}");
                if (got != d) pc++;
            }
            Assert.Greater(pc, 0);
            }
        }
    }
}
