using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The drainage solver (water Task 13): a valley falling along +x with a closed bowl on its floor. One seed.
    // Every test runs in both modes: the discharge sizing (Settings.Default, carve at generation Task 3) and the legacy
    // sizing (sizeFromDischarge false), which must stay bit-identical to the solver before Task 3 (Legacy_GoldenHash).
    public class HydrologyTests
    {
        // 1.2 km x 0.6 km at 6 m: h = 60 - 0.04 x + 0.15 |z - 300| (a valley along z = 300, falling to +x), minus a
        // bowl 8 m deep, r 60 m at x = 400 on the valley floor.
        public static HydrologySolver.Grid ValleyGrid()
        {
            var g = new HydrologySolver.Grid { origin = Vector2.zero, cell = 6f, nx = 200, nz = 100 };
            g.h = new float[g.nx * g.nz];
            for (int i = 0; i < g.h.Length; i++)
            {
                float x = (i % g.nx + 0.5f) * g.cell, z = (i / g.nx + 0.5f) * g.cell;
                float h = 60f - 0.04f * x + 0.15f * Mathf.Abs(z - 300f) + 2f * Mathf.Sin(x * 0.031f) * Mathf.Sin(z * 0.047f);
                float r = Vector2.Distance(new Vector2(x, z), new Vector2(400f, 300f));
                h -= 8f * Mathf.Max(0f, 1f - (r / 60f) * (r / 60f));
                g.h[i] = h;
            }
            return g;
        }

        public static HydrologySolver.Settings Mode(bool discharge)
        {
            var s = HydrologySolver.Settings.Default;
            s.sizeFromDischarge = discharge;
            return s;
        }

        static HydrologySolver.Result Solve(bool discharge) => HydrologySolver.Solve(ValleyGrid(), Mode(discharge));

        [TestCase(true), TestCase(false)]
        public void Rivers_FlowDownhillMonotonically(bool discharge)
        {
            var r = Solve(discharge);
            Assert.That(r.rivers.Count, Is.GreaterThan(0));
            foreach (var river in r.rivers)
            {
                for (int i = 1; i < river.points.Length; i++)
                    Assert.That(river.points[i].y, Is.LessThan(river.points[i - 1].y), "the bed falls at every step");
                for (int i = 0; i < river.points.Length; i++)
                    Assert.That(river.ground[i] - river.points[i].y, Is.LessThanOrEqualTo(river.depth[i] + 1e-3f), "the cut is at most the depth");
            }
        }

        [TestCase(true), TestCase(false)]
        public void Rivers_EndInLakeRiverOrEdge(bool discharge)
        {
            var r = Solve(discharge);
            foreach (var river in r.rivers)
                Assert.That(river.leavesGrid || river.toLake >= 0 || river.toRiver >= 0, Is.True, "a river ends somewhere");
            Assert.That(r.rivers.Exists(v => v.fromLake >= 0 && v.leavesGrid), Is.True, "the lake's outlet runs on to the edge");
        }

        [TestCase(true), TestCase(false)]
        public void Lakes_AtDepressions(bool discharge)
        {
            var r = Solve(discharge);
            Assert.That(r.lakes.Count, Is.EqualTo(1));
            var lake = r.lakes[0];
            Assert.That(Vector2.Distance(lake.centre, new Vector2(400f, 300f)), Is.LessThan(30f), "at the bowl");
            Assert.That(lake.maxDepth, Is.GreaterThan(3f));
            Assert.That(lake.spill, Is.GreaterThan(lake.pit.y + 3f));
        }

        // the same valley with a 60 m deep pit
        public static HydrologySolver.Grid DeepBasinGrid()
        {
            var g = ValleyGrid();
            for (int i = 0; i < g.h.Length; i++)
            {
                float x = (i % g.nx + 0.5f) * g.cell, z = (i / g.nx + 0.5f) * g.cell;
                float r = Vector2.Distance(new Vector2(x, z), new Vector2(400f, 300f));
                g.h[i] -= 52f * Mathf.Max(0f, 1f - (r / 60f) * (r / 60f));
            }
            return g;
        }

        [TestCase(true), TestCase(false)]
        public void Lakes_DeepBasinCapped(bool discharge)
        {
            // the same valley with a 60 m deep pit: its lake is capped at maxLakeDepth, closed, with no outlet
            var g = ValleyGrid();
            for (int i = 0; i < g.h.Length; i++)
            {
                float x = (i % g.nx + 0.5f) * g.cell, z = (i / g.nx + 0.5f) * g.cell;
                float r = Vector2.Distance(new Vector2(x, z), new Vector2(400f, 300f));
                g.h[i] -= 52f * Mathf.Max(0f, 1f - (r / 60f) * (r / 60f));
            }
            var st = Mode(discharge);
            var r2 = HydrologySolver.Solve(g, st);
            Assert.That(r2.lakes.Count, Is.EqualTo(1));
            var lake = r2.lakes[0];
            Assert.That(lake.maxDepth, Is.LessThanOrEqualTo(st.maxLakeDepth + 0.01f));
            Assert.That(lake.full, Is.False);
            Assert.That(r2.rivers.Exists(v => v.fromLake == 0), Is.False, "a closed basin has no outlet");
        }

        // A runtime-stable summary of everything the solver before Task 3 produced: the structure (counts, links,
        // flags) exactly, the values as sums. Mono (the Editor) and .NET round float expressions differently (even
        // ValleyGrid's heights differ in the last bit), so a bit hash is runtime-specific; the bit-identity guarantee
        // is HydrologyLegacyParityTests, against a frozen copy of the old solver in the same runtime.
        public static void LegacyStats(HydrologySolver.Result r, List<double> v, List<bool> exact)
        {
            void N(double x) { v.Add(x); exact.Add(true); }
            void F(double x) { v.Add(x); exact.Add(false); }
            double Sum(float[] a) { double t = 0; foreach (var x in a) t += x; return t; }
            N(r.rivers.Count); N(r.lakes.Count); N(r.falls.Count); N(r.rocks.Count);
            F(Sum(r.filled)); F(Sum(r.accumulation));
            foreach (var rv in r.rivers)
            {
                N(rv.points.Length); N(rv.fromLake); N(rv.toLake); N(rv.toRiver); N(rv.leavesGrid ? 1 : 0);
                double sx = 0, sy = 0, sz = 0;
                foreach (var p in rv.points) { sx += p.x; sy += p.y; sz += p.z; }
                F(sx); F(sy); F(sz); F(Sum(rv.width)); F(Sum(rv.depth)); F(Sum(rv.surface));
            }
            foreach (var l in r.lakes) { N(l.full ? 1 : 0); F(l.spill); F(l.area); F(l.volume); F(l.maxDepth); F(l.centre.x); F(l.centre.y); }
            foreach (var f in r.falls) { N(f.river); N(f.from); N(f.to); F(f.drop); }
            double rs = 0; foreach (var k in r.rocks) rs += k.position.x + k.position.y + k.position.z + k.size;
            F(rs);
        }

        static void CheckGolden(string name, HydrologySolver.Result r, double[] golden)
        {
            var v = new List<double>(); var exact = new List<bool>();
            LegacyStats(r, v, exact);
            string dump = name + " = { " + string.Join(", ", v.ConvertAll(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + " }";
            Assert.That(v.Count, Is.EqualTo(golden.Length), "structure changed: " + dump);
            for (int i = 0; i < v.Count; i++)
            {
                double tol = exact[i] ? 0.0 : 1e-5 * Math.Abs(golden[i]) + 1e-3;
                Assert.That(Math.Abs(v[i] - golden[i]), Is.LessThanOrEqualTo(tol), $"entry {i}: {v[i]} vs {golden[i]}; " + dump);
            }
        }

        // The legacy mode (sizeFromDischarge false) against the pre-Task-3 solver's output (3f1031c, produced on Unity's
        // Mono; .NET 8 agrees within the tolerance): structure exact, values to 1e-5 relative + 1 mm.
        [Test]
        public void Legacy_GoldenStats()
        {
            var s = Mode(false);
            CheckGolden("kGoldenValley", HydrologySolver.Solve(ValleyGrid(), s), kGoldenValley);
            CheckGolden("kGoldenBasin", HydrologySolver.Solve(DeepBasinGrid(), s), kGoldenBasin);
        }
        static readonly double[] kGoldenValley = { 2, 1, 0, 41, 1169374.1902017593, 79587180, 80, -1, 0, -1, 0, 23040, 3903.7274055480957, 23757.490142822266, 534.20257520675659, 45.619976043701172, 3942.5043716430664, 496, 0, -1, -1, 1, 410687.12646484375, 12972.968331336975, 147663.69125366211, 6747.7624998092651, 618.6996021270752, 13498.012130737305, 1, 43.824588775634766, 6012, 20644.8828125, 7.7097663879394531, 402.19760131835938, 300.19760131835938, 42285.634214401245 };
        static readonly double[] kGoldenBasin = { 2, 1, 0, 29, 1168910.4231615067, 47383524, 76, -1, 0, -1, 0, 21660, 3729.9607086181641, 22569.490142822266, 503.84119033813477, 44.08831787109375, 3767.4357719421387, 380, -1, -1, -1, 1, 347699.65869140625, 8742.9579381942749, 112777.49887084961, 3906.3926758766174, 365.4134407043457, 9053.3067350387573, 0, -0.73340606689453125, 2376, 17824.015625, 15, 401.18182373046875, 300, 32468.589745938778 };

        [TestCase(true), TestCase(false)]
        public void Hydrology_Deterministic(bool discharge)
        {
            var a = Solve(discharge);
            var b = Solve(discharge);
            Assert.That(b.rivers.Count, Is.EqualTo(a.rivers.Count));
            for (int i = 0; i < a.rivers.Count; i++) Assert.That(b.rivers[i].points, Is.EqualTo(a.rivers[i].points));
            Assert.That(b.accumulation, Is.EqualTo(a.accumulation));
        }
    }
}
