using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Carve at generation, Task 3: discharge, sizing from discharge (Manning on the carve's own profile), edge inflow,
    // the coarse boundary's seeds and sinks, and core ownership (RegionHydrology). On HydrologyTests.ValleyGrid and a
    // uniform plane. One seed; pure CPU.
    public class HydrologyDischargeTests
    {
        static HydrologySolver.Settings S => HydrologySolver.Settings.Default;

        static int CellOf(HydrologySolver.Grid g, Vector3 p) =>
            Mathf.FloorToInt((p.z - g.origin.y) / g.cell) * g.nx + Mathf.FloorToInt((p.x - g.origin.x) / g.cell);

        static float Incise(float slope) => Mathf.Lerp(1f, 0.25f, Mathf.Clamp01((slope - 0.05f) / 0.35f));

        [Test]
        public void Discharge_EqualsRunoffTimesArea()
        {
            var g = HydrologyTests.ValleyGrid();
            var r = HydrologySolver.Solve(g, S);
            Assert.That(r.rivers.Count, Is.GreaterThan(0));
            foreach (var v in r.rivers)
            {
                Assert.That(v.discharge.Length, Is.EqualTo(v.points.Length));
                for (int i = 0; i < v.points.Length; i++)
                    Assert.That(Mathf.Abs(v.discharge[i] - S.runoff * v.area[i]), Is.LessThanOrEqualTo(1e-3f * v.discharge[i]), "Q = runoff A");
                // the first point is the source cell's centre (Chaikin keeps it; the meander does not move a true source)
                float a0 = r.accumulation[CellOf(g, v.points[0])];
                Assert.That(Mathf.Abs(v.discharge[0] - S.runoff * a0), Is.LessThanOrEqualTo(1e-3f * v.discharge[0]), "Q at the source = runoff x its catchment");
            }
        }

        // A plane falling 0.02 per metre towards x = 0, with rivers fed by edge inflow on its upstream edge (x = nx - 1).
        static HydrologySolver.Grid Plane(float[] inflows, int[] rows)
        {
            var g = new HydrologySolver.Grid { origin = Vector2.zero, cell = 6f, nx = 200, nz = 48 };
            g.h = new float[g.nx * g.nz];
            for (int i = 0; i < g.h.Length; i++) g.h[i] = 0.02f * (i % g.nx + 0.5f) * g.cell;
            g.inflowArea = new float[g.h.Length];
            for (int k = 0; k < rows.Length; k++) g.inflowArea[rows[k] * g.nx + g.nx - 1] = inflows[k];
            return g;
        }

        // An independent Manning normal depth on the same profile: dense trapezoid integration, 50-step bisection.
        static double RefNormalDepth(double Q, double S, double w, double kd)
        {
            double lo = 1e-5, hi = 8.0;
            for (int it = 0; it < 50; it++)
            {
                double h = 0.5 * (lo + hi), d = Math.Min(Math.Max(kd * h, 0.4), 4.0);
                double q;
                if (h > d) q = double.PositiveInfinity;
                else
                {
                    double L = 0.8 * w, A = 0, P = 0, zPrev = 0, rPrev = 0;
                    const int N = 800;
                    for (int j = 1; j <= N; j++)
                    {
                        double r = L * j / N, u = r / L, z = d * u * u * u * (u * (u * 6 - 15) + 10);
                        if (zPrev >= h) break;
                        double zc = Math.Min(z, h), rc = z > h ? rPrev + (r - rPrev) * (h - zPrev) / (z - zPrev) : r;
                        A += (rc - rPrev) * (h - 0.5 * (zPrev + zc));
                        P += Math.Sqrt((rc - rPrev) * (rc - rPrev) + (zc - zPrev) * (zc - zPrev));
                        zPrev = z; rPrev = r;
                    }
                    A *= 2; P *= 2;
                    q = A * Math.Pow(A / P, 2.0 / 3.0) * Math.Sqrt(S) / 0.035;
                }
                if (q > Q) hi = h; else lo = h;
            }
            return 0.5 * (lo + hi);
        }

        [Test]
        public void Sizing_ManningNormalDepth_WithinTenPercent()
        {
            var s = S;
            float[] inflow = { 6e5f, 2e6f, 4e6f };   // Q 3, 10, 20 m^3/s: neither the width nor the depth is capped
            var g = Plane(inflow, new[] { 8, 24, 40 });
            var r = HydrologySolver.Solve(g, s);
            int checkedPts = 0;
            foreach (var v in r.rivers)
            {
                Assert.That(v.entersGrid, Is.True, "each river enters from the inflow edge");
                for (int i = 3; i < v.points.Length - 3; i++)
                {
                    double Q = v.discharge[i], slope = Math.Max(v.slope[i], s.minSlope);
                    double w = s.widthCoef * Math.Sqrt(Q);
                    double hn = RefNormalDepth(Q, slope, w, s.depthFactor), d = s.depthFactor * hn;
                    if (w <= s.widthRange.x || w >= s.widthRange.y || d <= s.depthRange.x || d >= s.depthRange.y || v.slope[i] > 0.05f) continue;
                    Assert.That(Math.Abs(v.depth[i] - d), Is.LessThanOrEqualTo(0.1 * d), $"depth {v.depth[i]} vs kd h_n {d} at Q {Q:F2} S {slope:F4}");
                    checkedPts++;
                }
            }
            Assert.That(checkedPts, Is.GreaterThan(300));
        }

        // Parity with the Task 2 prototype (docs/water-research/carve-proto/channel_section_table.md, kw 8.6, kd 1.5):
        // Q, S, w, d, h_n as printed there.
        static readonly float[,] kProtoTable =
        {
            { 0.3f, 0.002f, 4.71f, 0.40f, 0.259f }, { 0.3f, 0.01f, 4.71f, 0.40f, 0.176f }, { 0.3f, 0.05f, 4.71f, 0.40f, 0.119f }, { 0.3f, 0.2f, 4.71f, 0.40f, 0.085f },
            { 1f, 0.002f, 8.60f, 0.55f, 0.369f }, { 1f, 0.01f, 8.60f, 0.40f, 0.235f }, { 1f, 0.05f, 8.60f, 0.40f, 0.159f }, { 1f, 0.2f, 8.60f, 0.40f, 0.113f },
            { 3f, 0.002f, 14.90f, 0.77f, 0.513f }, { 3f, 0.01f, 14.90f, 0.47f, 0.316f }, { 3f, 0.05f, 14.90f, 0.40f, 0.207f }, { 3f, 0.2f, 14.90f, 0.40f, 0.148f },
            { 10f, 0.002f, 27.20f, 1.10f, 0.735f }, { 10f, 0.01f, 27.20f, 0.68f, 0.453f }, { 10f, 0.05f, 27.20f, 0.42f, 0.280f }, { 10f, 0.2f, 27.20f, 0.40f, 0.198f },
            { 50f, 0.002f, 40.00f, 2.30f, 1.533f }, { 50f, 0.01f, 40.00f, 1.42f, 0.945f }, { 50f, 0.05f, 40.00f, 0.87f, 0.583f }, { 50f, 0.2f, 40.00f, 0.58f, 0.385f },
        };

        [Test]
        public void Sizing_ParityWithPrototypeTable()
        {
            for (int row = 0; row < kProtoTable.GetLength(0); row++)
            {
                float Q = kProtoTable[row, 0], Sl = kProtoTable[row, 1];
                HydrologySolver.ChannelSize(S, Q, Sl, 1f, out float w, out float d, out float hn);
                string at = $"Q {Q} S {Sl}";
                Assert.That(Mathf.Abs(w - kProtoTable[row, 2]), Is.LessThanOrEqualTo(0.006f), "width " + at);
                Assert.That(Mathf.Abs(hn - kProtoTable[row, 4]), Is.LessThanOrEqualTo(0.0006f + 0.002f * hn), $"normal depth {hn} " + at);
                Assert.That(Mathf.Abs(d - kProtoTable[row, 3]), Is.LessThanOrEqualTo(0.006f + 0.002f * d), $"carve depth {d} " + at);
            }
        }

        [Test]
        public void Sizing_CapsHold()
        {
            var s = S;
            // the sizing itself over a sweep: the carve depth is in [0.4, 4] x incise, or deeper only to keep the water <= 0.85 d
            foreach (float Q in new[] { 0.05f, 0.3f, 1f, 3f, 10f, 50f, 300f })
                foreach (float Sl in new[] { 0f, 1e-4f, 0.002f, 0.02f, 0.1f, 0.3f, 0.8f })
                {
                    float inc = Incise(Sl);
                    HydrologySolver.ChannelSize(s, Q, Sl, inc, out float w, out float d, out float hn);
                    Assert.That(w, Is.InRange(3.5f, 40f));
                    Assert.That(d, Is.GreaterThanOrEqualTo(0.4f * inc - 1e-5f));
                    Assert.That(d, Is.LessThanOrEqualTo(Mathf.Max(4f * inc, hn / 0.85f) + 1e-5f));
                    Assert.That(hn, Is.LessThanOrEqualTo(0.85f * d + 1e-5f), "the water stays under 0.85 of the carve depth");
                }
            // the rivers: every width in the range; every depth (away from a natural source's taper) in [0.4, 4] x incise
            var r = HydrologySolver.Solve(HydrologyTests.ValleyGrid(), s);
            foreach (var v in r.rivers)
            {
                bool natural = v.fromLake < 0 && !v.entersGrid;
                float arc = 0f;
                for (int i = 0; i < v.points.Length; i++)
                {
                    if (i > 0) arc += new Vector2(v.points[i].x - v.points[i - 1].x, v.points[i].z - v.points[i - 1].z).magnitude;
                    Assert.That(v.width[i], Is.InRange(3.5f, 40f));
                    if (natural && arc < 30f) continue;
                    float inc = Incise(v.slope[i]);
                    Assert.That(v.depth[i], Is.InRange(0.4f * inc - 1e-4f, 4f * inc + 1e-4f), $"depth at point {i}");
                }
            }
        }

        static float OutletDischarge(HydrologySolver.Result r)
        {
            float q = 0f;
            foreach (var v in r.rivers) if (v.leavesGrid) q = Mathf.Max(q, v.discharge[v.discharge.Length - 1]);
            return q;
        }

        [Test]
        public void Inflow_AddsUpstreamDischarge()
        {
            var g = HydrologyTests.ValleyGrid();
            var r0 = HydrologySolver.Solve(g, S);
            float q0 = OutletDischarge(r0);
            // the upstream edge (x = 0) cell nearest the valley's axis whose flow reaches the outlet edge (some edge cells
            // on the bumpy floor drain straight off the grid)
            int edge = -1;
            for (int dz = 0; dz < 20 && edge < 0; dz++)
                foreach (int z in new[] { 49 - dz, 50 + dz })
                {
                    int c = z * g.nx, steps = 0;
                    while (r0.receiver[c] >= 0 && steps++ < g.nx * g.nz) c = r0.receiver[c];
                    if (c % g.nx == g.nx - 1 && r0.receiver[z * g.nx] >= 0) { edge = z * g.nx; break; }
                }
            Assert.That(edge, Is.GreaterThanOrEqualTo(0), "an upstream edge cell drains to the outlet");
            g.inflowArea = new float[g.nx * g.nz];
            g.inflowArea[edge] = 1e6f;
            float q1 = OutletDischarge(HydrologySolver.Solve(g, S));
            float want = S.runoff * 1e6f;
            Assert.That(q0, Is.GreaterThan(0f));
            Assert.That(Mathf.Abs((q1 - q0) - want), Is.LessThanOrEqualTo(0.01f * want), $"outlet {q0} -> {q1}");
        }

        [Test]
        public void CoarseBoundary_SeedRaisesFill_ForcedSinkClosesBasin()
        {
            // the outlet edge (x = nx - 1) seeded 3 m above the valley floor there, as a wet coarse cell would seed it
            var g = HydrologyTests.ValleyGrid();
            int edge = 49 * g.nx + g.nx - 1;
            float level = g.h[edge] + 3f;
            g.fillSeed = new float[g.nx * g.nz];
            for (int i = 0; i < g.fillSeed.Length; i++) g.fillSeed[i] = i % g.nx == g.nx - 1 ? level : float.NaN;
            var r = HydrologySolver.Solve(g, S);
            Assert.That(r.filled[edge], Is.EqualTo(level), "a seeded border cell starts the fill at its seed");
            Assert.That(r.filled[edge - 1], Is.GreaterThan(level), "and the fill behind it rises over it");
            Assert.That(r.filled[edge - 1] - g.h[edge - 1], Is.GreaterThan(2f), "the valley floor behind is under water");

            // the bowl's lake is full (it has an outlet); a forced sink at its centre closes it
            var g2 = HydrologyTests.ValleyGrid();
            var open = HydrologySolver.Solve(g2, S);
            Assert.That(open.lakes.Count, Is.EqualTo(1));
            Assert.That(open.lakes[0].full, Is.True);
            g2.forceSink = new bool[g2.nx * g2.nz];
            g2.forceSink[CellOf(g2, new Vector3(400f, 0f, 300f))] = true;
            var closed = HydrologySolver.Solve(g2, S);
            Assert.That(closed.lakes.Count, Is.EqualTo(1));
            Assert.That(closed.lakes[0].full, Is.False);
            Assert.That(closed.rivers.Exists(v => v.fromLake == 0), Is.False, "a closed basin has no outlet");
        }

        [Test]
        public void Core_OwnsOnlyItsSegments()
        {
            var full = HydrologySolver.Solve(HydrologyTests.ValleyGrid(), S);
            const float cut = 600f;   // the two halves of the grid along x, open towards the outside (meandered end points)
            var gA = HydrologyTests.ValleyGrid(); gA.core = new RectInt(0, 0, 100, 100);
            var gB = HydrologyTests.ValleyGrid(); gB.core = new RectInt(100, 0, 100, 100);
            var A = RegionHydrology.FromResult(HydrologySolver.Solve(gA, S), gA, new Rect(-1e5f, -1e5f, 1e5f + cut, 2e5f));
            var B = RegionHydrology.FromResult(HydrologySolver.Solve(gB, S), gB, new Rect(cut, -1e5f, 1e5f, 2e5f));
            Assert.That(full.falls.Count, Is.EqualTo(0), "no waterfall straddles the cut on this grid");

            var fullPts = new HashSet<Vector3>();
            int fullCount = 0, crossings = 0;
            foreach (var v in full.rivers)
            {
                for (int i = 0; i < v.points.Length; i++)
                {
                    fullPts.Add(v.points[i]); fullCount++;
                    if (i > 0 && (v.points[i - 1].x < cut) != (v.points[i].x < cut)) crossings++;
                }
            }
            Assert.That(crossings, Is.GreaterThan(0), "a river crosses the cut");
            var regPts = new HashSet<Vector3>();
            int regCount = 0;
            foreach (var reg in new[] { A, B })
                foreach (var v in reg.rivers)
                {
                    Assert.That(v.discharge, Is.Not.Null);
                    for (int i = 0; i < v.points.Length; i++)
                    {
                        Assert.That(fullPts.Contains(v.points[i]), Is.True, "a region point is a point of the full solve");
                        bool inOwn = reg == A ? v.points[i].x < cut : v.points[i].x >= cut;
                        if (i < v.points.Length - 1) Assert.That(inOwn, Is.True, "all but a piece's last point lie in its core");
                        regPts.Add(v.points[i]); regCount++;
                    }
                }
            Assert.That(regPts.SetEquals(fullPts), Is.True, "the union of the regions' points is the full solve's");
            Assert.That(regCount, Is.EqualTo(fullCount + crossings), "pieces overlap by exactly one point per cut crossing");
            // at each crossing, one region's piece ends on the point the other's starts with
            var starts = new HashSet<Vector3>(); var ends = new HashSet<Vector3>();
            foreach (var reg in new[] { A, B }) foreach (var v in reg.rivers) { starts.Add(v.points[0]); ends.Add(v.points[v.points.Length - 1]); }
            foreach (var v in full.rivers)
                for (int i = 1; i < v.points.Length; i++)
                    if ((v.points[i - 1].x < cut) != (v.points[i].x < cut))
                        Assert.That(starts.Contains(v.points[i]) && ends.Contains(v.points[i]), Is.True, "the cut point is shared");
            // lakes by centroid: the bowl (x = 400) belongs to A only
            Assert.That(A.lakes.Count + B.lakes.Count, Is.EqualTo(full.lakes.Count));
            Assert.That(A.lakes.Count, Is.EqualTo(1));
        }

        // A gentle valley (0.3 % along x, 3 % sides): flat enough that rivers meander at full amplitude.
        public static HydrologySolver.Grid FlatValleyGrid()
        {
            var g = new HydrologySolver.Grid { origin = Vector2.zero, cell = 6f, nx = 200, nz = 100 };
            g.h = new float[g.nx * g.nz];
            for (int i = 0; i < g.h.Length; i++)
            {
                float x = (i % g.nx + 0.5f) * g.cell, z = (i / g.nx + 0.5f) * g.cell;
                g.h[i] = 20f - 0.003f * x + 0.03f * Mathf.Abs(z - 300f) + 0.05f * Mathf.Sin(x * 0.031f) * Mathf.Sin(z * 0.047f);
            }
            return g;
        }

        // A gentle valley along a diagonal axis (from cell (0, 10), 0.4 cells of z per cell of x; 0.3 % along it, 3 %
        // across) with a tributary fed by inflow at an interior cell on its flank (row 30), joining the trunk near x = 100
        // cells. In the full grid the trunk's natural source (row ~25) is traced before the tributary; cropped at x = 60
        // the trunk enters at row ~34, after the tributary's head: the trace order of the two flips.
        public static HydrologySolver.Grid ConfluenceGrid()
        {
            var g = new HydrologySolver.Grid { origin = Vector2.zero, cell = 6f, nx = 200, nz = 100 };
            g.h = new float[g.nx * g.nz];
            g.inflowArea = new float[g.h.Length];
            Vector2 o = new Vector2(3f, 63f), u = new Vector2(1f, 0.4f).normalized;
            for (int i = 0; i < g.h.Length; i++)
            {
                var p = new Vector2((i % g.nx + 0.5f) * g.cell, (i / g.nx + 0.5f) * g.cell) - o;
                float along = Vector2.Dot(p, u), across = Mathf.Abs(p.x * -u.y + p.y * u.x);
                g.h[i] = 20f - 0.003f * along + 0.03f * across + 0.05f * Mathf.Sin(p.x * 0.031f) * Mathf.Sin(p.y * 0.047f);
            }
            g.inflowArea[10 * g.nx + 0] = 3e5f;     // the trunk's head
            g.inflowArea[30 * g.nx + 100] = 1e5f;   // the tributary's head
            return g;
        }

        // The grid without its first x0 columns, fed by the full solve's flow across the cut as edge inflow (plus the
        // grid's own inflow) and seeded with its fill along the cut; returns (points compared, points more than 5 cm from any of the full solve's river points,
        // the largest bed step to the nearest full point among the rest) beyond `skip` m of the cut.
        public static (int n, int far, float bedStep) CropVersusFull(HydrologySolver.Grid gF, HydrologySolver.Settings s, int x0, float skip)
        {
            var full = HydrologySolver.Solve(gF, s);
            var gC = new HydrologySolver.Grid { origin = new Vector2(gF.origin.x + x0 * gF.cell, gF.origin.y), cell = gF.cell, nx = gF.nx - x0, nz = gF.nz };
            gC.h = new float[gC.nx * gC.nz];
            gC.inflowArea = new float[gC.h.Length];
            for (int z = 0; z < gC.nz; z++)
                for (int x = 0; x < gC.nx; x++)
                {
                    gC.h[z * gC.nx + x] = gF.h[z * gF.nx + x + x0];
                    if (gF.inflowArea != null) gC.inflowArea[z * gC.nx + x] = gF.inflowArea[z * gF.nx + x + x0];
                }
            for (int i = 0; i < gF.h.Length; i++)
            {
                int rc = full.receiver[i];
                if (i % gF.nx >= x0 || rc < 0 || rc % gF.nx < x0) continue;
                gC.inflowArea[(rc / gF.nx) * gC.nx + rc % gF.nx - x0] += full.accumulation[i];
            }
            // the cut column starts the fill at the full solve's level (as the coarse boundary seeds a region's border),
            // so a shallow depression the cut clips does not drain out of it
            gC.fillSeed = new float[gC.h.Length];
            for (int i = 0; i < gC.fillSeed.Length; i++) gC.fillSeed[i] = i % gC.nx == 0 ? full.filled[(i / gC.nx) * gF.nx + x0] : float.NaN;
            var crop = HydrologySolver.Solve(gC, s);
            var fullP = new List<Vector3>();
            foreach (var v in full.rivers) fullP.AddRange(v.points);
            int n = 0, far = 0;
            float bedStep = 0f;
            foreach (var v in crop.rivers)
                for (int i = 0; i < v.points.Length; i++)
                {
                    var p = v.points[i];
                    if (p.x < gC.origin.x + skip) continue;
                    float best = float.MaxValue, bed = 0f;
                    foreach (var q in fullP)
                    {
                        float dd = (new Vector2(q.x - p.x, q.z - p.z)).sqrMagnitude;
                        if (dd < best) { best = dd; bed = Mathf.Abs(q.y - p.y); }
                    }
                    n++;
                    if (best > 0.05f * 0.05f) far++;
                    else bedStep = Mathf.Max(bedStep, bed);
                }
            return (n, far, bedStep);
        }

        [Test]
        public void Meander_WorldAnchored_CropMatchesFull()
        {
            // away from the cut (and from confluences) a river lies where the full solve put it: its meander does not
            // depend on where the solve found its source (the legacy meander, phased from the source, fails this)
            var (n, far, bed) = CropVersusFull(FlatValleyGrid(), S, 40, 180f);
            Assert.That(n, Is.GreaterThan(100));
            Assert.That(far, Is.LessThanOrEqualTo(n / 50), $"{far} of {n} points more than 5 cm from the full solve's rivers");
            Assert.That(bed, Is.LessThanOrEqualTo(0.25f), "bed step");
        }

        [Test]
        public void Confluence_MainStemIsWorldData_CropMatchesFull()
        {
            // the trace order of the trunk and its tributary flips between the full grid and the crop; the main stem
            // (the larger catchment) and so the side branch's end taper and the bed are the same in both
            var g = ConfluenceGrid();
            var full = HydrologySolver.Solve(g, S);
            int joins = 0;
            foreach (var v in full.rivers) if (v.toRiver >= 0 && v.entersGrid) joins++;
            Assert.That(joins, Is.GreaterThanOrEqualTo(1), "the tributary joins the trunk");
            var (n, far, bed) = CropVersusFull(ConfluenceGrid(), S, 60, 120f);
            Assert.That(n, Is.GreaterThan(100));
            Assert.That(far, Is.LessThanOrEqualTo(n / 50), $"{far} of {n} points more than 5 cm from the full solve's rivers");
            Assert.That(bed, Is.LessThanOrEqualTo(0.25f), "bed step at matched points");
        }

        [Test]
        public void Hydrology_Deterministic_WithInflow()
        {
            HydrologySolver.Result Run()
            {
                var g = HydrologyTests.ValleyGrid();
                g.inflowArea = new float[g.nx * g.nz];
                g.inflowArea[49 * g.nx] = 1e6f;
                g.inflowArea[10 * g.nx] = 2.5e5f;
                return HydrologySolver.Solve(g, S);
            }
            var a = Run();
            var b = Run();
            Assert.That(b.accumulation, Is.EqualTo(a.accumulation));
            Assert.That(b.filled, Is.EqualTo(a.filled));
            Assert.That(b.rivers.Count, Is.EqualTo(a.rivers.Count));
            for (int i = 0; i < a.rivers.Count; i++)
            {
                Assert.That(b.rivers[i].points, Is.EqualTo(a.rivers[i].points));
                Assert.That(b.rivers[i].width, Is.EqualTo(a.rivers[i].width));
                Assert.That(b.rivers[i].depth, Is.EqualTo(a.rivers[i].depth));
                Assert.That(b.rivers[i].discharge, Is.EqualTo(a.rivers[i].discharge));
            }
        }
    }
}
