using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 5d: real caves, not a labyrinth of bubbles. Walkable
    // headroom, walkable floors, caverns that are not ellipsoids, rough walls,
    // no floating rock. One seed (the defaults, 4242), flat world, deep rock
    // (ground at y = 200). The dendritic network is CaveNetworkTests.Network_Dendritic.
    public class CaveRealismTests
    {
        static readonly Func<Vector3, float> Rock = q => 200f - q.y;
        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        CaveNetwork Net()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            return new CaveNetwork(s, CaveFrame.Flat);
        }

        static float C(CaveNetwork net, Vector3 p) => net.Carve(p, Rock(p), 0f, Rock, 1f);

        static bool Less(Vector3Int a, Vector3Int b) => a.x != b.x ? a.x < b.x : (a.y != b.y ? a.y < b.y : a.z < b.z);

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

        // distance from q to the first rock along +-up (0.1 m steps)
        static float ToRock(CaveNetwork net, Vector3 q, float sg)
        {
            for (float d = 0.1f; d < 40f; d += 0.1f)
                if (C(net, q + Vector3.up * (sg * d)) >= 0f) return d;
            return 40f;
        }

        static List<CaveNode> Caverns(CaveNetwork net, int count)
        {
            var list = new List<CaveNode>();
            for (int x = -4; x <= 4 && list.Count < count; x++)
                for (int z = -4; z <= 4 && list.Count < count; z++)
                    if (net.TryGetNode(new Vector3Int(x, -1, z), out var n) && n.cavern) list.Add(n);
            return list;
        }

        // Floor-to-ceiling clearance along every tunnel's centreline (as the
        // warp places it, 4 samples per segment) and on cavern floors: >= 90 %
        // have >= 2.4 m, none under 1.2 m.
        [Test]
        public void Caves_Headroom()
        {
            var net = Net();
            var path = new List<Vector3>();
            int samples = 0, ok = 0, low = 0;
            foreach (var e in Edges(net, 3))
            {
                net.TunnelPath(e, path, out _, out _, out _);
                for (int i = 0; i + 1 < path.Count; i++)
                    for (float t = 0f; t < 1f; t += 0.25f)
                    {
                        Vector3 q = net.Unwarped(Vector3.Lerp(path[i], path[i + 1], t), 1f);
                        if (C(net, q) >= 0f) continue;
                        float cl = ToRock(net, q, -1f) + ToRock(net, q, 1f);
                        samples++;
                        if (cl >= 2.4f) ok++;
                        if (cl < 1.2f) low++;
                    }
            }
            foreach (var n in Caverns(net, 3))
            {
                net.NodeBasis(n, out var e1, out var up, out var e2);
                // the cavern's walkway (its long axis, kept free of formations, Task 6)
                for (float t = -0.6f; t <= 0.6f; t += 0.1f)
                {
                    Vector3 off = e1 * (t * n.radii.x);
                    Vector3 q = net.Unwarped(n.pos + off + up * (n.floorAlt + 1f - n.pos.y), 1f);
                    if (C(net, q) >= 0f) continue;
                    float cl = ToRock(net, q, -1f) + ToRock(net, q, 1f);
                    samples++;
                    if (cl >= 2.4f) ok++;
                    if (cl < 1.2f) low++;
                }
            }
            Debug.Log($"[CaveRealismTests] headroom: {ok} of {samples} samples >= 2.4 m, {low} under 1.2 m");
            Assert.Greater(samples, 100);
            Assert.GreaterOrEqual(ok, Mathf.CeilToInt(0.9f * samples), "too little headroom");
            Assert.AreEqual(0, low, "a passage is lower than 1.2 m");
        }

        // The floor along tunnel centrelines (not river waterfalls) climbs
        // <= 35 degrees between samples for >= 90 % of the steps.
        [Test]
        public void Caves_FloorsWalkable()
        {
            var net = Net();
            var path = new List<Vector3>();
            int steps = 0, steep = 0;
            foreach (var e in Edges(net, 3))
            {
                if (e.river) continue;
                net.TunnelPath(e, path, out _, out _, out _);
                float prevF = float.NaN;
                Vector3 prevP = default;
                for (int i = 0; i + 1 < path.Count; i++)
                    for (float t = 0f; t < 1f; t += 0.25f)
                    {
                        Vector3 q = net.Unwarped(Vector3.Lerp(path[i], path[i + 1], t), 1f);
                        if (C(net, q) >= 0f) { prevF = float.NaN; continue; }
                        float fl = q.y - ToRock(net, q, -1f);
                        float h = new Vector2(q.x - prevP.x, q.z - prevP.z).magnitude;
                        if (!float.IsNaN(prevF) && h > 0.5f)
                        {
                            steps++;
                            if (Mathf.Abs(fl - prevF) / h > 0.7002075f) steep++;
                        }
                        prevF = fl;
                        prevP = q;
                    }
            }
            Debug.Log($"[CaveRealismTests] floors: {steep} of {steps} steps steeper than 35 degrees");
            Assert.Greater(steps, 100);
            Assert.LessOrEqual(steep, Mathf.CeilToInt(0.1f * steps));
        }

        // Each cavern's wall, 3 m over its floor along 64 directions, deviates
        // from the ellipse of its radii by >= 8 % on average: not a bubble.
        // And the wall is rough at small scale: along 360 directions the
        // residual from a 15-sample moving average is >= 0.4 m rms (averaged
        // over three caverns; gaps > 5 m are openings, not relief).
        [Test]
        public void Caverns_NotEllipsoid_AndWallsRough()
        {
            var net = Net();
            var caverns = Caverns(net, 3);
            Assert.AreEqual(3, caverns.Count);
            float roughSum = 0f;
            foreach (var n in caverns)
            {
                net.NodeBasis(n, out var e1, out var up, out var e2);
                Vector3 c0 = n.pos + up * (n.floorAlt + 3f - n.pos.y);
                var rr = new List<float>();
                float dev = 0f;
                for (int k = 0; k < 360; k++)
                {
                    float a = k * Mathf.PI / 180f;
                    Vector3 dir = e1 * Mathf.Cos(a) + e2 * Mathf.Sin(a);
                    float r = 0f, lo = 0f;
                    for (float t = 0f; t < 90f; t += 0.5f)
                    {
                        if (C(net, c0 + dir * t) >= 0f)
                        {
                            float hi = t;
                            for (int i = 0; i < 10; i++) { float m = 0.5f * (lo + hi); if (C(net, c0 + dir * m) >= 0f) hi = m; else lo = m; }
                            r = hi;
                            break;
                        }
                        lo = t;
                    }
                    rr.Add(r);
                    if (k % 6 == 0)
                    {
                        float er = 1f / Mathf.Sqrt(Mathf.Pow(Mathf.Cos(a) / n.radii.x, 2f) + Mathf.Pow(Mathf.Sin(a) / n.radii.z, 2f));
                        dev += Mathf.Abs(r - er) / er / 60f;
                    }
                }
                float res = 0f;
                int nres = 0;
                for (int k = 0; k < 360; k++)
                {
                    float m = 0f;
                    for (int d = -7; d <= 7; d++) m += rr[(k + d + 360) % 360];
                    float dd = rr[k] - m / 15f;
                    if (Mathf.Abs(dd) < 5f) { res += dd * dd; nres++; }
                }
                float rough = Mathf.Sqrt(res / Mathf.Max(1, nres));
                roughSum += rough;
                Debug.Log($"[CaveRealismTests] cavern {n.cell}: {100f * dev:F0} % off its ellipse, wall relief {rough:F2} m rms");
                Assert.GreaterOrEqual(dev, 0.08f, $"cavern {n.cell} is still a bubble");
            }
            Assert.GreaterOrEqual(roughSum / 3f, 0.4f, "the walls are too smooth");
        }

        // The floater rule round three caverns (lobes, slab ceilings, the new
        // wall relief): every solid cell connects to the boundary rock.
        [Test]
        public void Caverns_NoFloaters()
        {
            var net = Net();
            foreach (var n in Caverns(net, 3))
            {
                Assert.AreEqual(0, CaveTunnelTests.Floaters(q => net.Carve(q, Rock(q), 1f, Rock, 1f), n.pos, out int air), $"floating rock in cavern {n.cell}");
                Assert.Greater(air, 0);
            }
        }
    
        // Task 7C: the first great cavern near the origin is one open hall on
        // a solid floor (dry ring), with no floating rock anywhere in it
        // (flood fill at 2 m, the 2 m LOD's filter width).
        [Test]
        public void GreatCavern_OpenHall_NoFloaters()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.pGreatCavern = 0.3f;
            var net = new CaveNetwork(s, CaveFrame.Flat);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 1500f, greats);
            Assert.Greater(greats.Count, 0, "no great cavern within 1500 m");
            // a hall with a lake (low hall or classic; rifts have none, terraces their own test)
            int gi = greats.FindIndex(x => x.style != 1 && x.style != 3 && x.lakeRadii.x > 0f);
            Assert.GreaterOrEqual(gi, 0, "no lake hall within 1500 m");
            var g = greats[gi];
            const float st = 2f;
            Func<Vector3, float> C = q => net.Carve(q, Rock(q), st, Rock, 1f);

            // the dry ring on the side away from the lake (C8 moves a fall hall's lake toward its fall)
            Vector3 away = g.hasFall ? -g.fallDir : Vector3.right;
            float rAway = 1f / Mathf.Sqrt((away.x / g.radii.x) * (away.x / g.radii.x) + (away.z / g.radii.z) * (away.z / g.radii.z));
            float lAway = 1f / Mathf.Sqrt((away.x / g.lakeRadii.x) * (away.x / g.lakeRadii.x) + (away.z / g.lakeRadii.y) * (away.z / g.lakeRadii.y));
            float off = Vector3.Dot(g.lakeCentre - g.centre, away);
            var dry = g.centre + away * (0.5f * (off + lAway + rAway));
            dry.y = 0f;
            Assert.Greater(C(new Vector3(dry.x, g.floorAlt - 4f, dry.z)), 0f, "no floor under the dry ring");
            int open = 0;
            for (float y = g.floorAlt + 3f; y < g.ceilingAlt - 4f; y += 2f) if (C(new Vector3(dry.x, y, dry.z)) < 0f) open++;
            Assert.Greater(open, (int)(0.7f * (g.Height - 7f) / 2f), "the hall is not open over the dry ring");
            Assert.Less(C(new Vector3(g.lakeCentre.x, g.lakeLevel - 1f, g.lakeCentre.z)), 0f, "no lake basin under the water level");

            Vector3 lo = new Vector3(g.centre.x - 1.15f * g.radii.x, g.floorAlt - 14f, g.centre.z - 1.15f * g.radii.z);
            int nx = (int)(2.3f * g.radii.x / st), ny = (int)((g.Height + 30f) / st), nz = (int)(2.3f * g.radii.z / st);
            var solid = new bool[nx, ny, nz];
            var seen = new bool[nx, ny, nz];
            var q = new Queue<Vector3Int>();
            for (int x = 0; x < nx; x++)
                for (int y = 0; y < ny; y++)
                    for (int z = 0; z < nz; z++)
                    {
                        solid[x, y, z] = C(lo + new Vector3(x, y, z) * st) >= 0f;
                        if (solid[x, y, z] && (x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1)) { seen[x, y, z] = true; q.Enqueue(new Vector3Int(x, y, z)); }
                    }
            var dirs = new[] { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1) };
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                foreach (var d in dirs)
                {
                    var n = c + d;
                    if (n.x < 0 || n.y < 0 || n.z < 0 || n.x >= nx || n.y >= ny || n.z >= nz || !solid[n.x, n.y, n.z] || seen[n.x, n.y, n.z]) continue;
                    seen[n.x, n.y, n.z] = true;
                    q.Enqueue(n);
                }
            }
            int floaters = 0;
            for (int x = 0; x < nx; x++)
                for (int y = 0; y < ny; y++)
                    for (int z = 0; z < nz; z++)
                        if (solid[x, y, z] && !seen[x, y, z]) floaters++;
            Assert.AreEqual(0, floaters, $"floating rock in the great cavern at {g.centre}");
        }

        // Round 4: a fault rift - no roof (the leaning wall meets the vertical one at the top), a walkable ledge along
        // the vertical wall, a chasm tens of metres deep beside it, and no floating rock (the ledge is attached).
        [Test]
        public void FaultRift_LedgeOverChasm_NoFloaters()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.pGreatCavern = 0.3f;
            var net = new CaveNetwork(s, CaveFrame.Flat);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 1500f, greats);
            int gi = greats.FindIndex(x => x.style == 1);
            Assert.GreaterOrEqual(gi, 0, "no fault rift within 1500 m");
            var g = greats[gi];
            const float st = 1.5f;
            Func<Vector3, float> C = q => net.Carve(q, Rock(q), st, Rock, 1f);
            Assert.Greater(g.chasmDepth, 20f, "the chasm is shallow");
            int stand = 0, n = 0, chasm = 0;
            for (float x = -0.8f * g.radii.x; x <= 0.8f * g.radii.x; x += 0.2f * g.radii.x)
            {
                n++;
                var p = net.Unwarped(new Vector3(g.centre.x + x, g.ledge.y, g.ledge.z), 1f);
                if (C(p + Vector3.up * 0.3f) < 0f && C(p + Vector3.up * 2f) < 0f && C(p + Vector3.down * 0.8f) >= 0f) stand++;
                // the gap beside the ledge: air from the ledge's level down 20 m
                var gap = net.Unwarped(new Vector3(g.centre.x + x, g.ledge.y, g.centre.z + (g.centre.z - g.ledge.z) * 0.6f), 1f);
                bool open = true;
                for (float d = 1f; d <= 20f; d += 1f) if (C(gap + Vector3.down * d) >= 0f) { open = false; break; }
                if (open) chasm++;
            }
            Debug.Log($"[CaveRealismTests] rift at {g.centre}: ledge standable at {stand}/{n}, chasm open 20 m at {chasm}/{n}, {g.chasmDepth:F0} m deep");
            Assert.GreaterOrEqual(stand, n - 1, "the ledge is not walkable along the rift");
            Assert.GreaterOrEqual(chasm, n - 2, "no chasm beside the ledge");
            // no roof: rock right over the apex line, air 6 m under it
            // (the apex: over the vertical wall's face, where the leaning wall meets it)
            var apex = net.Unwarped(new Vector3(g.centre.x, g.ceilingAlt, g.centre.z + Mathf.Sign(g.ledge.z - g.centre.z) * (g.radii.z - 1f)), 1f);
            Assert.Greater(C(apex + Vector3.up * 6f), 0f, "air above the rift's top");
            Assert.Less(C(apex + Vector3.down * 0.5f * g.Height), 0f, "the rift is closed half-way up its vertical wall");

            Vector3 lo = new Vector3(g.centre.x - g.radii.x - 8f, g.floorAlt - g.chasmDepth - 8f, g.centre.z - g.radii.z - 8f);
            int nx = (int)((2f * g.radii.x + 16f) / st), ny = (int)((g.Height + g.chasmDepth + 16f) / st), nz = (int)((2f * g.radii.z + 16f) / st);
            var solid = new bool[nx, ny, nz];
            var seen = new bool[nx, ny, nz];
            var q = new Queue<Vector3Int>();
            for (int x = 0; x < nx; x++)
                for (int y = 0; y < ny; y++)
                    for (int z = 0; z < nz; z++)
                    {
                        solid[x, y, z] = C(lo + new Vector3(x, y, z) * st) >= 0f;
                        if (solid[x, y, z] && (x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1)) { seen[x, y, z] = true; q.Enqueue(new Vector3Int(x, y, z)); }
                    }
            var dirs = new[] { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1) };
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                foreach (var d in dirs)
                {
                    var m = c + d;
                    if (m.x < 0 || m.y < 0 || m.z < 0 || m.x >= nx || m.y >= ny || m.z >= nz || !solid[m.x, m.y, m.z] || seen[m.x, m.y, m.z]) continue;
                    seen[m.x, m.y, m.z] = true;
                    q.Enqueue(m);
                }
            }
            int floaters = 0;
            for (int x = 0; x < nx; x++)
                for (int y = 0; y < ny; y++)
                    for (int z = 0; z < nz; z++)
                        if (solid[x, y, z] && !seen[x, y, z]) floaters++;
            Assert.AreEqual(0, floaters, $"floating rock in the rift at {g.centre}");
        }

        // Task 8B: some caverns have a dipping bedding-plane floor (the carved floor follows the slope), and the
        // caverns hold breakdown blocks; no floating rock (Caverns_NoFloaters covers the blocks too).
        [Test]
        public void Caverns_TiltedFloorsAndBlocks()
        {
            var net = Net();
            int tilted = 0, blocks = 0, checkedOne = 0;
            var forms = new List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)>();
            for (int x = -6; x <= 6; x++)
                for (int z = -6; z <= 6; z++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n) || !n.cavern) continue;
                    forms.Clear();
                    net.FormationList(n, forms);
                    foreach (var f in forms) if (f.boulder) blocks++;
                    Vector2 sl = net.CavernFloorSlope(n);
                    if (sl.magnitude < 0.08f) continue;
                    tilted++;
                    if (checkedOne > 0) continue;
                    // the carved floor 0.35 r either side of the centre, along the dip
                    Vector2 dir = sl.normalized;
                    float d = 0.35f * Mathf.Min(n.radii.x, n.radii.z);
                    float hiY = Floor(net, n, dir * d), loY = Floor(net, n, -dir * d);
                    if (float.IsNaN(hiY) || float.IsNaN(loY)) continue;
                    checkedOne++;
                    float expect = 2f * d * sl.magnitude;
                    Assert.Greater(hiY - loY, 0.5f * expect, $"cavern {n.cell}: floor rises {hiY - loY:F1} m over {2f * d:F0} m, slope {sl.magnitude:F2} wants {expect:F1}");
                }
            Debug.Log($"[CaveRealismTests] {tilted} tilted cavern floors, {blocks} blocks");
            Assert.Greater(tilted, 0, "no tilted cavern floor");
            Assert.Greater(checkedOne, 0, "no tilted floor could be measured");
            Assert.Greater(blocks, 0, "no breakdown block");
        }

        // The floor under the plan offset o from a cavern node: the first rock below its centre height. NaN if none.
        static float Floor(CaveNetwork net, CaveNode n, Vector2 o)
        {
            float top = n.pos.y;
            for (float y = top; y > n.floorAlt - 25f; y -= 0.25f)
            {
                var p = net.Unwarped(new Vector3(n.pos.x + o.x, y, n.pos.z + o.y), 1f);   // the cavern's own (warped) frame
                if (net.Carve(p, Rock(p), 0.5f, Rock, 1f) >= 0f) return y;
            }
            return float.NaN;
        }

        // Task 8C: every cavern sits on the network (a passage leaves it, through air: its attach point and a point
        // 1.3 cavern radii out along the passage are both carved), and none reads as an ellipsoid.
        [Test]
        public void Caverns_OnTheNetwork_NotEllipsoids()
        {
            var net = Net();
            var edges = new List<CaveEdge>();
            var path = new List<Vector3>();
            int caverns = 0;
            for (int x = -5; x <= 5; x++)
                for (int z = -5; z <= 5; z++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n) || !n.cavern) continue;
                    caverns++;
                    edges.Clear();
                    net.EdgesOf(n.cell, edges);
                    Assert.Greater(edges.Count, 0, $"cavern {n.cell} has no passage");
                    net.TunnelPath(edges[0], path, out _, out _, out _);
                    // the path point nearest 1.3 x the cavern's largest plan radius from the node
                    float want = 1.3f * Mathf.Max(n.radii.x, n.radii.z), best = float.MaxValue;
                    Vector3 at = path[0];
                    foreach (var p in path)
                    {
                        float d = Mathf.Abs(new Vector2(p.x - n.pos.x, p.z - n.pos.z).magnitude - want);
                        if (d < best) { best = d; at = p; }
                    }
                    Vector3 q = net.Unwarped(at, 1f);
                    Assert.Less(net.Carve(q, Rock(q), 1f, Rock, 1f), 0f, $"cavern {n.cell}: its passage is not open {want:F0} m out at {q}");
                }
            Assert.Greater(caverns, 5);
        }

        // Lake caverns hold water: from the bowl's bottom, the air below the water level (floorAlt - 0.4) stays
        // inside the cavern (flood fill at 1 m in a box of 1.3 cavern radii; no passage drains it). The first four
        // lake caverns near the origin (the water track's pour skipped drained bowls).
        [Test]
        public void LakeCaverns_HoldWater()
        {
            var net = Net();
            int lakes = 0;
            for (int ring = 0; ring <= 8 && lakes < 4; ring++)
                for (int x = -ring; x <= ring && lakes < 4; x++)
                    for (int z = -ring; z <= ring && lakes < 4; z++)
                    {
                        if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)) != ring) continue;
                        if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n) || !n.lake) continue;
                        lakes++;
                        Assert.IsFalse(LakeDrains(net, n, out Vector3 exit), $"lake cavern {n.cell}: the water drains out at {exit}");
                    }
            Assert.AreEqual(4, lakes, "fewer than 4 lake caverns near the origin");
        }

        static bool LakeDrains(CaveNetwork net, CaveNode n, out Vector3 exit)
        {
            float lvl = n.floorAlt - 0.4f, R = 1.3f * Mathf.Max(n.radii.x, n.radii.z);
            int N = (int)(2f * R) + 1, NY = 14;
            var lo = new Vector3(n.pos.x - R, lvl - NY, n.pos.z - R);
            var air = new bool[N, NY, N];
            var seen = new bool[N, NY, N];
            for (int x = 0; x < N; x++)
                for (int y = 0; y < NY; y++)
                    for (int z = 0; z < N; z++)
                    {
                        var p = lo + new Vector3(x, y + 0.5f, z);
                        air[x, y, z] = net.Carve(p, Rock(p), 1f, Rock, 1f) < 0f;
                    }
            exit = default;
            int c = N / 2, cy = -1;
            for (int y = 0; y < NY; y++) if (air[c, y, c]) { cy = y; break; }
            if (cy < 0) return false;
            var q = new Queue<Vector3Int>();
            q.Enqueue(new Vector3Int(c, cy, c));
            seen[c, cy, c] = true;
            var dirs = new[] { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1) };
            while (q.Count > 0)
            {
                var v = q.Dequeue();
                if (v.x == 0 || v.z == 0 || v.x == N - 1 || v.z == N - 1 || v.y == 0) { exit = lo + v; return true; }
                foreach (var d in dirs)
                {
                    var w = v + d;
                    if (w.x < 0 || w.y < 0 || w.z < 0 || w.x >= N || w.y >= NY || w.z >= N || !air[w.x, w.y, w.z] || seen[w.x, w.y, w.z]) continue;
                    seen[w.x, w.y, w.z] = true;
                    q.Enqueue(w);
                }
            }
            return false;
        }

        // Feedback C6: every great cavern near the origin is joined by 3-5 passages, each open (air) along its
        // first segment from the cavern's floor-level rim.
        [Test]
        public void GreatCaverns_JoinedByPassages()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.pGreatCavern = 0.3f;
            var net = new CaveNetwork(s, CaveFrame.Flat);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 1500f, greats);
            Assert.Greater(greats.Count, 0);
            var segs = new List<(Vector3 a, Vector3 b, float r)>();
            foreach (var g in greats)
            {
                if (g.style == 3) continue;   // a terrace's list also holds its chambers and pools (its own tests)
                segs.Clear();
                net.GreatEntrySegmentsForTest(g.region, segs);
                int chains = 0;
                for (int i = 0; i < segs.Count; i++)
                {
                    if (i > 0 && (segs[i].a - segs[i - 1].b).sqrMagnitude < 1e-4f) continue;
                    chains++;
                    Vector3 m = 0.5f * (segs[i].a + segs[i].b);
                    Assert.Less(net.Carve(m, Rock(m), 1f, Rock, 1f), 0f, $"great cavern {g.centre}: entry passage closed at {m}");
                    Assert.Less(Mathf.Abs(segs[i].a.y - g.floorAlt), 12f, $"great cavern {g.centre}: an entry not at floor level ({segs[i].a.y:F1} vs floor {g.floorAlt:F1})");
                }
                Assert.GreaterOrEqual(chains, 3, $"great cavern {g.centre}: {chains} entry passages");
            }
        }
}
}
