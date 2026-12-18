using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The drainage solver (water Task 13): a valley falling along +x with a closed bowl on its floor. One seed.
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

        static HydrologySolver.Result Solve() => HydrologySolver.Solve(ValleyGrid(), HydrologySolver.Settings.Default);

        [Test]
        public void Rivers_FlowDownhillMonotonically()
        {
            var r = Solve();
            Assert.That(r.rivers.Count, Is.GreaterThan(0));
            foreach (var river in r.rivers)
            {
                for (int i = 1; i < river.points.Length; i++)
                    Assert.That(river.points[i].y, Is.LessThan(river.points[i - 1].y), "the bed falls at every step");
                for (int i = 0; i < river.points.Length; i++)
                    Assert.That(river.ground[i] - river.points[i].y, Is.LessThanOrEqualTo(river.depth[i] + 1e-3f), "the cut is at most the depth");
            }
        }

        [Test]
        public void Rivers_EndInLakeRiverOrEdge()
        {
            var r = Solve();
            foreach (var river in r.rivers)
                Assert.That(river.leavesGrid || river.toLake >= 0 || river.toRiver >= 0, Is.True, "a river ends somewhere");
            Assert.That(r.rivers.Exists(v => v.fromLake >= 0 && v.leavesGrid), Is.True, "the lake's outlet runs on to the edge");
        }

        [Test]
        public void Lakes_AtDepressions()
        {
            var r = Solve();
            Assert.That(r.lakes.Count, Is.EqualTo(1));
            var lake = r.lakes[0];
            Assert.That(Vector2.Distance(lake.centre, new Vector2(400f, 300f)), Is.LessThan(30f), "at the bowl");
            Assert.That(lake.maxDepth, Is.GreaterThan(3f));
            Assert.That(lake.spill, Is.GreaterThan(lake.pit.y + 3f));
        }

        [Test]
        public void Lakes_DeepBasinCapped()
        {
            // the same valley with a 60 m deep pit: its lake is capped at maxLakeDepth, closed, with no outlet
            var g = ValleyGrid();
            for (int i = 0; i < g.h.Length; i++)
            {
                float x = (i % g.nx + 0.5f) * g.cell, z = (i / g.nx + 0.5f) * g.cell;
                float r = Vector2.Distance(new Vector2(x, z), new Vector2(400f, 300f));
                g.h[i] -= 52f * Mathf.Max(0f, 1f - (r / 60f) * (r / 60f));
            }
            var st = HydrologySolver.Settings.Default;
            var r2 = HydrologySolver.Solve(g, st);
            Assert.That(r2.lakes.Count, Is.EqualTo(1));
            var lake = r2.lakes[0];
            Assert.That(lake.maxDepth, Is.LessThanOrEqualTo(st.maxLakeDepth + 0.01f));
            Assert.That(lake.full, Is.False);
            Assert.That(r2.rivers.Exists(v => v.fromLake == 0), Is.False, "a closed basin has no outlet");
        }

        [Test]
        public void Hydrology_Deterministic()
        {
            var a = Solve();
            var b = Solve();
            Assert.That(b.rivers.Count, Is.EqualTo(a.rivers.Count));
            for (int i = 0; i < a.rivers.Count; i++) Assert.That(b.rivers[i].points, Is.EqualTo(a.rivers[i].points));
            Assert.That(b.accumulation, Is.EqualTo(a.accumulation));
        }
    }
}
