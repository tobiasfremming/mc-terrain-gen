using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 5: cliff mouths (surface-side grotto openings where a cliff
    // meets gentle ground) and skylights. One seed per test (the CaveSettings
    // default, 4242). The CPU tests use analytic ground: a straight 60 m cliff
    // or gentle hills. The GPU parity grids are in CaveGpuParityTests
    // (Gpu_MatchesCpu_Openings); the lab check in CaveLabTests.
    public class CaveOpeningTests
    {
        // A straight cliff along z: `top` m of rock for x < xc, ground at 0
        // for x > xc, and a face between rising `rise` m per m (20: 87
        // degrees; 1.19: a 50-degree slope).
        // Flat world, or on the planet of radius R round the origin with the
        // cliff line where the tangent coordinate along `across` is 0.
        internal sealed class CliffGround : ICaveGround
        {
            public float xc = 100f, top = 60f, rise = 20f;
            public float trench;   // > 0: the plateau is cut by 12 m wide trenches this deep, every 30 m from 20 m behind the face
            public bool planet;
            public float radius = 100000f;
            public Vector3 across = Vector3.right;   // planet: points out of the cliff
            public float Height(Vector3 p)
            {
                float u = planet ? Vector3.Dot(p, across) : p.x - xc;
                float h = Mathf.Clamp(-u * rise, 0f, top);
                if (trench > 0f && u < -20f)
                    h -= trench * Mathf.Clamp01((6f - Mathf.Abs(Mathf.Repeat(-u, 30f) - 15f)) / 3f);
                return h;
            }
            public float SampleUncarved(Vector3 p, float fw) => planet ? radius + Height(p) - p.magnitude : Height(p) - p.y;
            public bool TryGetSurfaceAltitudes(out float lo, out float hi) { lo = -trench; hi = top; return true; }
        }

        // Gentle hills, at most ~17 degrees anywhere: no cliff foot.
        sealed class GentleGround : ICaveGround
        {
            public float SampleUncarved(Vector3 p, float fw) => 12f * Mathf.Sin(p.x / 90f) * Mathf.Cos(p.z / 70f) - p.y;
            public bool TryGetSurfaceAltitudes(out float lo, out float hi) { lo = -12f; hi = 12f; return true; }
        }

        // Flat ground at y = h.
        sealed class PlaneGround : ICaveGround
        {
            public float h = 30f;
            public float SampleUncarved(Vector3 p, float fw) => h - p.y;
            public bool TryGetSurfaceAltitudes(out float lo, out float hi) { lo = hi = h; return true; }
        }

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // Defaults, with every node looking for a mouth.
        internal static CaveSettings AllEntrances()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            s.pEntrance = 1f;
            return s;
        }

        static float Carved(CaveNetwork net, ICaveGround g, Vector3 p)
        {
            Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
            return net.Carve(p, b(p), 0f, b, 1f);
        }

        // The flat-world nodes in cells x, z in [-r, r], nearest the origin first.
        internal static IEnumerable<CaveNode> Nodes(CaveNetwork net, int r)
        {
            for (int ring = 0; ring <= r; ring++)
                for (int z = -ring; z <= ring; z++)
                    for (int x = -ring; x <= ring; x++)
                    {
                        if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)) != ring) continue;
                        if (net.TryGetNode(new Vector3Int(x, -1, z), out var n)) yield return n;
                    }
        }

        internal static bool FirstMouth(CaveNetwork net, int r, out CaveNode node, out CaveMouth mouth)
        {
            foreach (var n in Nodes(net, r))
                if (net.TryGetMouth(n, out mouth)) { node = n; return true; }
            node = default; mouth = default;
            return false;
        }

        [Test]
        public void Entrance_OpensThroughCliff()
        {
            var g = new CliffGround();
            var s = AllEntrances();
            _made.Add(s);
            var net = s.Network(CaveFrame.Flat, g);
            Assert.IsTrue(FirstMouth(net, 6, out var node, out var m), "no node within 6 cells found the cliff");

            // on the cliff foot, opening out of the cliff
            Assert.Less(Mathf.Abs(m.face.x - g.xc), 2f, $"the mouth face {m.face} is not on the cliff line x = {g.xc}");
            Assert.Greater(m.outward.x, 0f, "the mouth does not open out of the cliff");
            Assert.Less(Mathf.Abs(m.floorAlt), 1f, "the mouth floor is not at the foot");
            Assert.That(m.radius, Is.InRange(3f, 6f));

            bool breach = CaveLab.MouthBreaches(net, m, q => Carved(net, g, q), q => g.SampleUncarved(q, 0f), out int inRock, out int outside, out var rock);
            Assert.IsTrue(breach, $"no breach: rock on the mouth axis at {rock} (mouth {m.face}, r {m.radius:F1}, node {node.pos}, {inRock} in rock, {outside} outside)");
            Assert.Greater(inRock, 4, "the open stretch does not reach into the cliff");
            Assert.Greater(outside, 0, "the mouth stretch never reaches the open air in front of the cliff");
        }

        [Test]
        public void Mouths_OnlyAtCliffFeet()
        {
            // gentle ground all round: no node finds a mouth
            var s = AllEntrances();
            _made.Add(s);
            var gentle = s.Network(CaveFrame.Flat, new GentleGround());
            int tried = 0;
            foreach (var n in Nodes(gentle, 5))
            {
                Assert.IsTrue(n.entrance);
                tried++;
                Assert.IsFalse(gentle.TryGetMouth(n, out var m), $"a mouth at {m.face} on gentle ground (node {n.pos})");
            }
            Assert.Greater(tried, 0);

            // a 20 m rise at 50 degrees passes the drop prefilter (9.5 m over
            // 8 m) but not the >= 55-degree face; at 40 degrees not even that
            // (review M2)
            foreach (float deg in new[] { 50f, 40f })
            {
                var slope = s.Network(CaveFrame.Flat, new CliffGround { top = 20f, rise = Mathf.Tan(deg * Mathf.Deg2Rad) });
                foreach (var n in Nodes(slope, 5))
                    Assert.IsFalse(slope.TryGetMouth(n, out var m), $"a mouth at {m.face} on a {deg}-degree slope (node {n.pos})");
            }

            // the cliff: every mouth sits on its foot (steep rock behind, flat ground in front)
            var cliff = new CliffGround();
            var net = s.Network(CaveFrame.Flat, cliff);
            int mouths = 0;
            foreach (var n in Nodes(net, 5))
            {
                if (!net.TryGetMouth(n, out var m)) continue;
                mouths++;
                Assert.Less(Mathf.Abs(m.face.x - cliff.xc), 2f, $"mouth at {m.face} off the cliff line");
                Vector3 o = new Vector3(m.outward.x, 0f, m.outward.z).normalized;
                Assert.Less(cliff.Height(m.face + o * 6f), 0.5f, $"no gentle ground in front of the mouth at {m.face}");
                Assert.GreaterOrEqual(cliff.Height(m.face - o * 6f), 8f, $"no cliff behind the mouth at {m.face}");
            }
            Assert.Greater(mouths, 0, "the cliff got no mouth, so the check proves nothing");
        }

        // The crown gate keeps the roof over the whole chain (review I2): with
        // skylights off, nothing within 4 m under the uncarved surface is air
        // anywhere round a mouth except near a mouth face (openLength + 6 m +
        // r). On the 60 m cliff, and on a 14 m one, near the roof limit
        // (1.6 r + 4.2 m: r = 6 just fits), and the trenched plateau below.
        // Checked once offline that it fails with the crown gate removed
        // (see the Task 5 report).
        [Test]
        public void Mouths_KeepTheRoof()
        {
            var s = AllEntrances();
            _made.Add(s);
            s.pSkylight = 0f;
            s.pGrotto = 0f;   // grottos have their own roof test (Grotto_RoofIntact)
            // plain 60 m and 14 m cliffs, and a 30 m cliff whose plateau is cut
            // by 60 m trenches the chains pass under: only there does the
            // crown gate decide (without it: 23 broken points, offline)
            foreach (var (top, trench) in new[] { (60f, 0f), (14f, 0f), (30f, 60f) })
            {
                var g = new CliffGround { top = top, trench = trench };
                var net = s.Network(CaveFrame.Flat, g);
                var mouths = new List<CaveMouth>();
                var nodes = new List<CaveNode>();
                foreach (var n in Nodes(net, 4))
                    if (net.TryGetMouth(n, out var m)) { mouths.Add(m); nodes.Add(n); }
                Assert.Greater(mouths.Count, 0, $"no mouth on the {top} m cliff, so the check proves nothing");

                // over each mouth's whole chain (its segments' box, padded by
                // their radii; re-review N6), at 2 m
                int checkedPts = 0;
                foreach (var n in nodes)
                {
                    Assert.IsTrue(net.MouthBounds(n, out Vector3 bmin, out Vector3 bmax));
                    for (float x = bmin.x; x <= bmax.x; x += 2f)
                        for (float z = bmin.z; z <= bmax.z; z += 2f)
                        {
                            var c = new Vector3(x, 0f, z);
                            bool nearFace = false;
                            foreach (var m in mouths)
                                if (new Vector2(c.x - m.face.x, c.z - m.face.z).magnitude < m.openLength + 6f + m.radius) { nearFace = true; break; }
                            if (nearFace) continue;
                            float h = g.Height(c);
                            for (float dy = 0.5f; dy <= 4f; dy += 1f)
                            {
                                var p = new Vector3(c.x, h - dy, c.z);
                                checkedPts++;
                                Assert.GreaterOrEqual(Carved(net, g, p), 0f, $"the roof is broken at {p} ({top} m cliff, ground {h:F1})");
                            }
                        }
                }
                Assert.Greater(checkedPts, 0);
            }
        }

        // ---- grottos (Task 5c) ----

        CaveNetwork GrottoNet(CliffGround g, out CaveNode node, out CaveMouth m)
        {
            var s = AllEntrances();
            _made.Add(s);
            s.pGrotto = 1f;
            var net = s.Network(CaveFrame.Flat, g);
            foreach (var n in Nodes(net, 6))
                if (net.TryGetMouth(n, out m) && m.grotto) { node = n; return net; }
            Assert.Fail("no grotto on the 60 m cliff");
            node = default; m = default;
            return net;
        }

        // The opening 2 m inside the face, on its warped axis: at least twice
        // as wide as it is high, and no higher than 9 m (+ the wall detail
        // and blend on top and bottom).
        [Test]
        public void Grotto_WideLowOpening()
        {
            var g = new CliffGround();
            var net = GrottoNet(g, out _, out var m);
            Assert.LessOrEqual(m.height, 9f);
            Assert.GreaterOrEqual(m.width, 2f * m.height);
            Vector3 o = new Vector3(m.outward.x, 0f, m.outward.z).normalized, side = Vector3.Cross(Vector3.up, o);
            Vector3 c = net.Unwarped(m.face - o * 2f, m.warpShare);
            Assert.Less(Carved(net, g, c), 0f, "no air in the opening");
            float w0 = 0f, w1 = 0f, h0 = 0f, h1 = 0f;
            for (float t = 0.25f; t < 40f && Carved(net, g, c + side * t) < 0f; t += 0.25f) w1 = t;
            for (float t = 0.25f; t < 40f && Carved(net, g, c - side * t) < 0f; t += 0.25f) w0 = t;
            for (float t = 0.25f; t < 30f && Carved(net, g, c + Vector3.up * t) < 0f; t += 0.25f) h1 = t;
            for (float t = 0.25f; t < 30f && Carved(net, g, c - Vector3.up * t) < 0f; t += 0.25f) h0 = t;
            float width = w0 + w1, height = h0 + h1;
            Debug.Log($"[CaveOpeningTests] grotto opening {width:F1} x {height:F1} m (designed {m.width:F1} x {m.height:F1}), cavern {2f * m.cavernRadii.z:F0} m");
            Assert.LessOrEqual(height, 9f + 3.5f, "the opening is too tall");
            Assert.GreaterOrEqual(width, 2f * height, "the opening is not wide and low");
        }

        // From outside the face along the opening into the cavern: air all
        // the way (the opening's warped axis, then the cavern's centre), the
        // cavern >= 40 m across with its front <= 30 m from the face; and no
        // floating rock round it.
        [Test]
        public void Grotto_OpensIntoCavern()
        {
            var g = new CliffGround();
            var net = GrottoNet(g, out _, out var m);
            Assert.IsTrue(CaveLab.MouthBreaches(net, m, q => Carved(net, g, q), q => g.SampleUncarved(q, 0f), out _, out _, out var rock),
                          $"the opening is blocked at {rock}");
            Assert.Less(Carved(net, g, net.Unwarped(m.cavernCentre, 1f)), 0f, "no air at the cavern's centre");
            Assert.GreaterOrEqual(2f * Mathf.Min(m.cavernRadii.x, m.cavernRadii.z) / 0.85f, 40f, "the cavern is not large");
            Assert.LessOrEqual(m.entryDepth, 30f, "the cavern lies too deep behind the face");
            Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
            Assert.AreEqual(0, CaveTunnelTests.Floaters(q => net.Carve(q, b(q), 1f, b, 1f), m.cavernCentre, out int air), "floating rock round the grotto");
            Assert.Greater(air, 0);
        }

        // The rock over the grotto's cavern stays whole: nothing within 4 m
        // under the cliff top is air above the cavern (away from the face).
        // The rock over every grotto's opening and cavern stays whole:
        // nothing within 4 m under the surface is air, over the opening's
        // width all the way to the cavern and over the cavern, except the
        // first 12 m in from the face over the opening's width (where the
        // opening cuts the face itself). On the
        // plain 60 m cliff and on a 30 m cliff whose plateau is cut by 60 m
        // trenches every 30 m (review I1: an ungated opening under a gully).
        [Test]
        public void Grotto_RoofIntact()
        {
            foreach (var (top, trench) in new[] { (60f, 0f), (30f, 60f) })
            {
                var g = new CliffGround { top = top, trench = trench };
                var s = AllEntrances();
                _made.Add(s);
                s.pGrotto = 1f;
                s.pSkylight = 0f;
                var net = s.Network(CaveFrame.Flat, g);
                int pts = 0, grottos = 0;
                foreach (var n in Nodes(net, 5))
                {
                    if (!net.TryGetMouth(n, out var m) || !m.grotto) continue;
                    grottos++;
                    Vector3 c = m.cavernCentre;
                    float rmax = Mathf.Max(m.cavernRadii.x, m.cavernRadii.z) + m.width;
                    for (float x = -rmax; x <= rmax; x += 2f)
                        for (float z = -rmax; z <= rmax; z += 2f)
                        {
                            var col = new Vector3(c.x + x, 0f, c.z + z);
                            // the face zone: the first 12 m in from this grotto's face, over its width
                            Vector3 o = new Vector3(m.outward.x, 0f, m.outward.z).normalized, sd = Vector3.Cross(Vector3.up, o);
                            Vector3 rel = col - new Vector3(m.face.x, 0f, m.face.z);
                            if (Vector3.Dot(rel, o) > -12f && Mathf.Abs(Vector3.Dot(rel, sd)) < 0.5f * m.width + 4f) continue;
                            if (Vector3.Dot(rel, o) > 0f) continue;   // in front of the face
                            float h = g.Height(col);
                            for (float dy = 0.5f; dy <= 4f; dy += 1f)
                            {
                                pts++;
                                Assert.GreaterOrEqual(Carved(net, g, new Vector3(col.x, h - dy, col.z)), 0f,
                                                      $"the roof is broken at {col} (ground {h:F1}, {top} m cliff, trench {trench})");
                            }
                        }
                }
                if (trench == 0f) Assert.Greater(grottos, 0, "no grotto on the plain cliff");
                Debug.Log($"[CaveOpeningTests] {top} m cliff, trench {trench}: {grottos} grottos, {pts} roof points");
            }
        }

        // Review C1: on a 20 m cliff with pGrotto = 1 a failed grotto attempt
        // leaves an ordinary mouth (narrow first segment, its own radius),
        // never a wide opening without a cavern.
        [Test]
        public void Grotto_FailedAttemptIsOrdinary()
        {
            var g = new CliffGround { top = 20f };
            var s = AllEntrances();
            _made.Add(s);
            s.pGrotto = 1f;
            var net = s.Network(CaveFrame.Flat, g);
            int mouths = 0;
            foreach (var n in Nodes(net, 12))   // 25 cells along the cliff
            {
                if (!net.TryGetMouth(n, out var m)) continue;
                mouths++;
                if (m.grotto) { Assert.Greater(m.cavernRadii.x, 0f); continue; }
                Assert.AreEqual(0f, net.MouthWidthFactor(n), $"an ordinary mouth at {m.face} has a wide grotto section");
                Assert.AreEqual(2f * m.radius, m.width, 1e-4f);
            }
            Assert.GreaterOrEqual(mouths, 3, "too few mouths on the 20 m cliff to prove anything");
        }

        [Test]
        public void Skylight_ConnectsCavernToSky()
        {
            var g = new PlaneGround { h = 30f };
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            var net = s.Network(CaveFrame.Flat, g);
            CaveNode node = default;
            Vector3 b = default;
            bool found = false;
            foreach (var n in Nodes(net, 20))
                if (net.TrySkylight(n, out b, out _, out _)) { node = n; found = true; break; }
            Assert.IsTrue(found, "no skylight within 20 cells");

            // from the cavern (the shaft's base, at the cavern's middle height)
            // through its ceiling up to 5 m above the surface, on the shaft's
            // warped axis
            int rock = 0;
            for (float y = b.y; y <= g.h + 5f; y += 0.5f)
            {
                Vector3 p = net.Unwarped(new Vector3(b.x, y, b.z), 1f);
                Assert.Less(Carved(net, g, p), 0f, $"rock in the skylight shaft at {p} (cavern {node.pos}, ceiling {node.pos.y + node.radii.y:F1})");
                if (g.SampleUncarved(p, 0f) > 0f) rock++;
            }
            Assert.Greater(rock, 0, "the shaft cut no rock");
        }

        [Test]
        public void Mouths_MatchReference_FlatAndPlanet()
        {
            // The retired ramps needed a radius-2 ring of cells on the planet;
            // mouths are kept inside the radius-1 clearance instead. Carve (the
            // cached 3x3x3 neighbourhood) equals CarveReference(radius 2)
            // around every mouth, flat and on the planet at the (1,1,1)
            // diagonal (the tightest clearance). Flat, MayCarve also keeps
            // every 6 m box round a mouth where the carve changes the sign.
            var s = AllEntrances();
            _made.Add(s);
            var rng = new System.Random(21);

            var flatG = new CliffGround();
            var flat = s.Network(CaveFrame.Flat, flatG);
            Check(flat, flatG, Nodes(flat, 4), false);

            const float R = 100000f;
            Vector3 diag = new Vector3(1f, 1f, 1f).normalized;
            CaveSdf.Basis(diag, out var t1, out _);
            var planetG = new CliffGround { planet = true, radius = R, across = t1 };
            var frame = CaveFrame.Planet(Vector3.zero, R);
            var planet = s.Network(frame, planetG);
            var nodes = new List<CaveNode>();
            var seen = new HashSet<Vector3Int>();
            for (float u = -600f; u <= 600f; u += 80f)
                for (float v = -600f; v <= 600f; v += 80f)
                {
                    CaveSdf.Basis(diag, out var a1, out var a2);
                    Vector3 q = (diag * R + a1 * u + a2 * v).normalized * (R + s.shellAlt);
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        var cell = new Vector3Int(Mathf.FloorToInt(q.x / s.cellSize), Mathf.FloorToInt(q.y / s.cellSize) + dy, Mathf.FloorToInt(q.z / s.cellSize));
                        if (seen.Add(cell) && planet.TryGetNode(cell, out var n)) nodes.Add(n);
                    }
                }
            Check(planet, planetG, nodes, true);

            void Check(CaveNetwork net, ICaveGround g, IEnumerable<CaveNode> list, bool onPlanet)
            {
                Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
                int mouths = 0, changed = 0;
                foreach (var n in list)
                {
                    if (!net.TryGetMouth(n, out var m)) continue;
                    mouths++;
                    Assert.IsTrue(net.MouthReach(n, out float reach, out float limit));
                    Assert.LessOrEqual(reach, limit, $"mouth of {n.cell} reaches {reach:F1} m > {limit:F1}");
                    for (int i = 0; i < 60; i++)
                    {
                        float t = (float)rng.NextDouble();
                        Vector3 along = Vector3.Lerp(m.start, n.pos, t);
                        var off = new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f) * 45f;
                        Vector3 p = along + off;
                        float d = b(p);
                        float got = net.Carve(p, d, 0f, b), want = net.CarveReference(p, d, 0f, b, 2);
                        Assert.AreEqual(want, got, 0f, $"mouth of {n.cell} at {p}");
                        if (got != d) changed++;

                        if (onPlanet || i % 4 != 0) continue;
                        Vector3 bmin = p - Vector3.one * 3f, bmax = p + Vector3.one * 3f;
                        bool flips = false;
                        for (int z = 0; z <= 4 && !flips; z++)
                            for (int y = 0; y <= 4 && !flips; y++)
                                for (int x = 0; x <= 4 && !flips; x++)
                                {
                                    Vector3 q = bmin + new Vector3(x, y, z) * 1.5f;
                                    flips = (net.Carve(q, b(q), 0f, b) < 0f) != (b(q) < 0f);
                                }
                        if (flips) Assert.IsTrue(net.MayCarve(bmin, bmax), $"MayCarve skips the box at {p}, which the mouth of {n.cell} opens");
                    }
                }
                Assert.Greater(mouths, 0, "no mouth, so the check proves nothing");
                Assert.Greater(changed, 0, "no sample near a mouth was carved");
            }
        }
    }
}
