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

        // FNV-1a over the bits of everything the solver before Task 3 produced (the fields, rivers, lakes, falls, rocks).
        public static ulong LegacyHash(HydrologySolver.Result r)
        {
            ulong h = 14695981039346656037UL;
            void I(int v) { unchecked { for (int b = 0; b < 4; b++) { h ^= (byte)(v >> (8 * b)); h *= 1099511628211UL; } } }
            void F(float v) => I(System.BitConverter.SingleToInt32Bits(v));
            void V2(Vector2 v) { F(v.x); F(v.y); }
            void V3(Vector3 v) { F(v.x); F(v.y); F(v.z); }
            void FA(float[] a) { I(a.Length); foreach (var v in a) F(v); }
            void IA(int[] a) { I(a.Length); foreach (var v in a) I(v); }
            FA(r.filled); FA(r.accumulation); IA(r.receiver); IA(r.lakeOf); IA(r.sinkOf);
            I(r.rivers.Count);
            foreach (var v in r.rivers)
            {
                I(v.points.Length); foreach (var p in v.points) V3(p);
                FA(v.width); FA(v.depth); FA(v.ground); FA(v.surface);
                I(v.fromLake); I(v.toLake); I(v.toRiver); I(v.leavesGrid ? 1 : 0);
            }
            I(r.lakes.Count);
            foreach (var l in r.lakes) { V3(l.pit); F(l.spill); F(l.area); F(l.volume); F(l.maxDepth); V2(l.centre); V2(l.axis); V2(l.radii); I(l.full ? 1 : 0); }
            I(r.falls.Count);
            foreach (var f in r.falls) { I(f.river); I(f.from); I(f.to); V3(f.top); V3(f.foot); F(f.drop); }
            I(r.rocks.Count);
            foreach (var k in r.rocks) { V3(k.position); F(k.size); I((int)k.seed); I(k.river); }
            return h;
        }

        // The legacy mode (sizeFromDischarge false) is bit-identical to the solver before Task 3 (3f1031c). The golden
        // hashes were produced by that solver in the offline .NET harness and match this one there. Mathf rounds its
        // double-precision transcendentals to float, so the hash should not depend on the runtime; if it fails here but
        // the harness passes, regenerate the goldens from the pre-Task-3 solver in the Editor before suspecting the code.
        [Test]
        public void Legacy_GoldenHash()
        {
            var s = Mode(false);
            ulong valley = LegacyHash(HydrologySolver.Solve(ValleyGrid(), s)), basin = LegacyHash(HydrologySolver.Solve(DeepBasinGrid(), s));
            Assert.That(valley, Is.EqualTo(kGoldenValley), $"valley hash 0x{valley:X16}");
            Assert.That(basin, Is.EqualTo(kGoldenBasin), $"deep basin hash 0x{basin:X16}");
        }
        const ulong kGoldenValley = 0x05D9C18D3A67557FUL, kGoldenBasin = 0x64B21080CA153B6BUL;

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
