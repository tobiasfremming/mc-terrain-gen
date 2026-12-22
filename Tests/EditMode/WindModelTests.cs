using System;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The layered wind's maths (Scripts/WindSystem). Unity-free: also runs offline, Tools~/WindHarness. One seed.
    public class WindModelTests
    {
        sealed class Terrain : IWindTerrain
        {
            public Func<double, double, float> f;
            public float Height(double mx, double mz, float filter) => f(mx, mz);
        }

        // A map from a height function (0..1, sea 0.67) and an optional pressure function; all land by default.
        static WindMapData Map(Func<float, float, float> height = null, Func<float, float, float> pressure = null, float vapour = 0.5f)
        {
            const int w = 160, h = 90;
            var m = new WindMapData
            {
                width = w, height = h, seaLevel = 0.67f, worldScale = 1.75f, maxCoastDistance = 0.35f, settingsHash = 7,
                elevation = new float[w * h], coast = new float[w * h], pressure = new float[w * h],
                temperature = new float[w * h], precipitation = new float[w * h], vapour = new float[w * h],
            };
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    float u = (i + 0.5f) / w, v = (j + 0.5f) / h; int c = j * w + i;
                    m.elevation[c] = height != null ? height(u, v) : 0.69f;
                    m.pressure[c] = pressure != null ? pressure(u, v) : 0.5f + 0.2f * Mathf.Cos(9f * v);
                    m.coast[c] = 1f; m.temperature[c] = 0.5f; m.precipitation[c] = 0.4f; m.vapour[c] = vapour;
                }
            return m;
        }

        static WindParams P() => new WindParams();

        static WindWorldState Uniform(WindModel m, Vector2 v)
        {
            var s = m.NewState();
            for (int i = 0; i < s.wind.Length; i++) s.wind[i] = v;
            return s;
        }

        // The centre of a local tile near the middle of the map, so test terrain can be placed in it.
        static void Centre(WindModel m, out double x, out double z)
        {
            x = Math.Round(m.frame.WidthM * 0.5 / m.local.Spacing) * m.local.Spacing;
            z = Math.Round(m.frame.HeightM * 0.7 / m.local.Spacing) * m.local.Spacing;
        }

        static (WindModel m, double x, double z) Local(Func<double, double, float> f, Action<WindParams> tune = null)
        {
            var p = P(); tune?.Invoke(p);
            var map = Map();
            Centre(new WindModel(map, p), out double x, out double z);
            return (new WindModel(map, p, new Terrain { f = (a, b) => f(a - x, b - z) }), x, z);
        }

        const WindTerms kFlow = WindTerms.TerrainFlow;

        // ---- world

        [Test]
        public void Grass_CalmStirsStormDoesNotPin()
        {
            float Felt(float u) => u * WindTimeline.GrassFactor(u, 4f, 0.5f);
            Assert.AreEqual(4f, Felt(4f), 1e-4f, "the tuned wind is untouched");
            Assert.Greater(Felt(1.4f), 2.2f); Assert.Less(Felt(9f), 6.1f); Assert.Less(Felt(0f), 0.5f);
            for (float u = 0f; u < 20f; u += 0.5f) Assert.Greater(Felt(u + 0.5f), Felt(u), "more wind is always more");
            Assert.AreEqual(9f, 9f * WindTimeline.GrassFactor(9f, 4f, 1f), 1e-4f, "response 1 is the real wind");
        }

        [Test]
        public void World_IsPureFunctionOfTime()
        {
            var m = new WindModel(Map(), P());
            var a = m.NewState(); var b = m.NewState();
            m.world.Evaluate(5000, a);
            m.world.Evaluate(91234, b); m.world.Evaluate(12, b); m.world.Evaluate(5000, b);
            CollectionEqual(a.wind, b.wind);
        }

        static void CollectionEqual(Vector2[] a, Vector2[] b)
        {
            for (int i = 0; i < a.Length; i++) Assert.IsTrue(a[i].x == b[i].x && a[i].y == b[i].y, "cell " + i);
        }

        [Test]
        public void World_ChangesSmoothly()
        {
            var m = new WindModel(Map(), P());
            var a = m.NewState(); var b = m.NewState();
            float worst = 0f, moved = 0f;
            for (int k = 0; k < 40; k++)
            {
                double t = 300.0 + k * 997.0;
                m.world.Evaluate(t, a); m.world.Evaluate(t + 0.5, b);
                for (int i = 0; i < a.wind.Length; i++) worst = Mathf.Max(worst, (a.wind[i] - b.wind[i]).magnitude);
                m.world.Evaluate(t + 60.0, b);
                for (int i = 0; i < a.wind.Length; i++) moved += (a.wind[i] - b.wind[i]).magnitude / a.wind.Length / 40f;
            }
            Assert.Less(worst, 0.5f, "largest change in half a second, m/s");
            Assert.Greater(moved, 0.02f, "mean change in a minute, m/s");
        }

        [Test]
        public void World_StormsBornAndDieAtZero()
        {
            var p = P();
            float grownMax = 0f;
            for (int slot = 0; slot < p.stormSlots; slot++)
            {
                var prev = WindWorldLayer.StormAt(slot, 0, p, 1.78f);
                for (double t = 5; t < 40000; t += 5)
                {
                    var s = WindWorldLayer.StormAt(slot, t, p, 1.78f);
                    if ((s.pos - prev.pos).magnitude > 0.05f) Assert.Less(Mathf.Max(s.grown, prev.grown), 1e-3f, $"slot {slot} jumped at {t} while visible");
                    grownMax = Mathf.Max(grownMax, s.grown);
                    prev = s;
                }
            }
            Assert.Greater(grownMax, 0.99f);
        }

        [Test]
        public void World_SeasonFlipsHemispheres()
        {
            // land in the west half, sea in the east
            var p = P();
            var m = new WindModel(Map((u, v) => u < 0.5f ? 0.72f : 0.6f, (u, v) => 0.5f), p);
            var s = m.NewState();
            double quarter = p.yearDays * p.DaySeconds * 0.25;
            float LandMinusSea(float v)
            {
                int j = (int)(v * s.h);
                return s.pressure[j * s.w + s.w / 5] - s.pressure[j * s.w + s.w * 4 / 5];
            }
            m.world.Evaluate(quarter, s, WindTerms.Season);
            Assert.Less(LandMinusSea(0.8f), -0.05f, "northern summer: low over northern land");
            Assert.Greater(LandMinusSea(0.2f), 0.05f, "southern winter: high over southern land");
            m.world.Evaluate(3 * quarter, s, WindTerms.Season);
            Assert.Greater(LandMinusSea(0.8f), 0.05f, "half a year later it is the other way round");
        }

        [Test]
        public void World_OutsideMapIsFinite()
        {
            var m = new WindModel(Map(), P());
            var s = m.NewState(); m.world.Evaluate(100, s);
            foreach (var q in new[] { new Vector2(-50000f, -50000f), new Vector2(1e7f, 1000f), new Vector2(0f, 0f), new Vector2((float)m.frame.WidthM, (float)m.frame.HeightM) })
            {
                var w = m.Sample(s, q.x, q.y, 2f);
                Assert.IsTrue(IsFinite(w.velocity) && w.Speed < 60f, $"{q}: {w.velocity}");
            }
        }

        static bool IsFinite(Vector3 v) => !(float.IsNaN(v.x + v.y + v.z) || float.IsInfinity(v.x + v.y + v.z));

        [Test]
        public void MapData_BytesRoundTrip()
        {
            var a = Map((u, v) => 0.5f + 0.4f * u * v);
            var b = WindMapData.FromBytes(a.ToBytes());
            Assert.IsNotNull(b);
            Assert.AreEqual(a.settingsHash, b.settingsHash);
            for (int i = 0; i < a.elevation.Length; i += 97)
            {
                Assert.AreEqual(a.elevation[i], b.elevation[i], 0f);
                Assert.AreEqual(a.pressure[i], b.pressure[i], 1e-4f);
            }
            Assert.IsNull(WindMapData.FromBytes(new byte[] { 1, 2, 3 }), "junk is refused");
            Assert.IsNull(WindMapData.FromBytes(null));
        }

        [Test]
        public void Moisture_SurvivesTimeJumps()
        {
            var m = new WindModel(Map(), P());
            var s = m.NewState(); var q = new WindMoisture(m);
            foreach (double t in new[] { 0.0, 0.5, 1.0, 1.0, 500000.0, 3.0, 63.0 })
            {
                m.world.Evaluate(t, s); q.Advance(s);
                foreach (float v in s.moisture) Assert.IsTrue(v >= 0f && v <= 1f, "t " + t);
            }
        }

        // ---- the solve

        static float[] Layer(int n, Func<int, int, float> h)
        {
            var a = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) a[j * n + i] = h(i, j);
            return a;
        }

        [Test]
        public void Solve_FlatReturnsInput()
        {
            var r = new float[64 * 64 * 4];
            WindFlowSolver.Solve(Layer(64, (i, j) => 400f), 64, 64, r);
            for (int c = 0; c < 64 * 64; c += 31)
            {
                Assert.AreEqual(1f, r[c * 4], 1e-4f); Assert.AreEqual(0f, r[c * 4 + 1], 1e-4f);
                Assert.AreEqual(0f, r[c * 4 + 2], 1e-4f); Assert.AreEqual(1f, r[c * 4 + 3], 1e-4f);
            }
        }

        [Test]
        public void Solve_ConservesFlow()
        {
            var r = new float[128 * 128 * 4];
            float err = WindFlowSolver.Solve(Layer(128, (i, j) => 400f - 260f * Mathf.Exp(-((i - 64) * (i - 64) + (j - 50) * (j - 50)) / 200f)), 128, 128, r);
            Assert.Less(err, 0.02f);
        }

        [Test]
        public void Solve_CrestAndPassFasterThanOpen()
        {
            // a north-south ridge across an east wind, with a gap in it
            var r = new float[128 * 128 * 4];
            WindFlowSolver.Solve(Layer(128, (i, j) => 400f - 250f * Mathf.Exp(-(i - 64) * (i - 64) / 40f) * (1f - Mathf.Exp(-(j - 64) * (j - 64) / 60f))), 128, 128, r);
            float open = r[(64 * 128 + 12) * 4], pass = r[(64 * 128 + 64) * 4], crest = r[(24 * 128 + 64) * 4];
            Assert.Greater(pass, 1.15f * open, "pass");
            Assert.Greater(crest, 1.15f * open, "crest");
        }

        // ---- terrain

        [Test]
        public void Terrain_LeeCalmerThanWindward()
        {
            var (m, x, z) = Local((a, b) => 350f * (float)Math.Exp(-a * a / (2 * 250.0 * 250.0)));
            var s = Uniform(m, new Vector2(10f, 0f));
            const WindTerms noHeat = WindTerms.All & ~(WindTerms.Slope | WindTerms.Coast);   // t = 0 is midnight: downslope wind in the lee
            float lee = m.Sample(s, x + 450, z, 2f, true, noHeat).Speed, windward = m.Sample(s, x - 450, z, 2f, true, noHeat).Speed, crest = m.Sample(s, x, z, 2f, true, noHeat).Speed;
            Assert.Less(lee, 0.7f * windward, $"lee {lee}, windward {windward}");
            Assert.Greater(crest, windward, $"crest {crest}");
        }

        [Test]
        public void Terrain_ValleyTurnsObliqueWind()
        {
            // a valley running north, wind from the south-west at 45 degrees
            var (m, x, z) = Local((a, b) => 300f * (1f - (float)Math.Exp(-a * a / (2 * 300.0 * 300.0))));
            var s = Uniform(m, new Vector2(7f, 7f));
            Vector2 v = m.Sample(s, x, z, 2f, true, WindTerms.TerrainFlow | WindTerms.Valley).Horizontal;
            float toAxis = Mathf.Atan2(Mathf.Abs(v.x), Mathf.Abs(v.y)) * Mathf.Rad2Deg;
            Assert.Less(toAxis, 45f * 0.7f, $"degrees from the valley axis, wind {v}");
            Vector2 solved = m.Sample(s, x, z, 2f, true, WindTerms.TerrainFlow).Horizontal;
            Assert.Less(toAxis, Mathf.Atan2(Mathf.Abs(solved.x), Mathf.Abs(solved.y)) * Mathf.Rad2Deg - 3f, "the valley rule turns it further than the solve alone");
            Vector2 across = m.Sample(Uniform(m, new Vector2(10f, 0f)), x, z, 2f, true, WindTerms.Valley).Horizontal;
            Assert.Greater(across.magnitude, 5f, "a wind straight across does not die");
        }

        [Test]
        public void Terrain_ShelterFloor()
        {
            var p = P();
            var (m, x, z) = Local((a, b) => a < 0 ? 900f : 0f);   // a cliff upwind
            float v = m.Sample(Uniform(m, new Vector2(10f, 0f)), x + 60, z, 2f, true, WindTerms.Shelter).Speed;
            Assert.AreEqual(10f * p.shelterFloor, v, 0.4f);
        }

        static float Hills(double a, double b) => 120f * (float)(Math.Sin(a / 310.0) * Math.Cos(b / 270.0) + 0.5 * Math.Sin(a / 130.0 + b / 170.0));

        [Test]
        public void Tiles_Seamless()
        {
            var (m, x, z) = Local(Hills);
            var s = Uniform(m, new Vector2(8f, 5f));
            float worst = 0f; Vector3 prev = default;
            for (int i = 0; i <= 3000; i++)   // 6 km in 2 m steps, over several tile edges
            {
                Vector3 v = m.Sample(s, x - 3000 + i * 2.0, z + 13, 2f).velocity;
                if (i > 0) worst = Mathf.Max(worst, (v - prev).magnitude);
                prev = v;
            }
            Assert.Less(worst, 0.6f, "largest change over 2 m, m/s");
        }

        [Test]
        public void Tiles_OrderIndependent()
        {
            var (a, x, z) = Local(Hills); var (b, _, _) = Local(Hills);
            var sa = Uniform(a, new Vector2(8f, 5f));
            for (int i = 0; i < 6; i++) a.Sample(sa, x + 9000 - 3000 * i, z + 2500 * i, 2f);   // arrive from far away
            Vector3 va = a.Sample(sa, x + 77, z - 33, 2f).velocity, vb = b.Sample(sa, x + 77, z - 33, 2f).velocity;
            Assert.IsTrue(va.x == vb.x && va.y == vb.y && va.z == vb.z, $"{va} / {vb}");
        }

        [Test]
        public void Tiles_EvictionKeepsAnswer()
        {
            var (m, x, z) = Local(Hills, p => p.maxTiles = 9);
            var s = Uniform(m, new Vector2(8f, 5f));
            Vector3 a = m.Sample(s, x, z, 2f).velocity;
            for (int i = 0; i < 8; i++) m.Sample(s, x + 6000 + 5000 * i, z, 2f);
            Vector3 b = m.Sample(s, x, z, 2f).velocity;
            Assert.IsTrue(a.x == b.x && a.z == b.z);
        }

        [Test]
        public void Grid_MatchesSample()
        {
            var (m, x, z) = Local(Hills);
            var s = Uniform(m, new Vector2(8f, 5f));
            var g = new WindGrid(m, WindLayer.Local, x, z, 40, 20, 10);
            var d = new WindSample[200];
            g.Compose(s, 2f, d);
            for (int k = 0; k < 200; k += 7)
            {
                Vector3 v = m.Sample(s, x + (k % 20 + 0.5) * 40, z + (k / 20 + 0.5) * 40, 2f).velocity;
                Assert.IsTrue(v.x == d[k].velocity.x && v.z == d[k].velocity.z);
            }
        }

        [Test]
        public void Prewarm_SameAnswerAndBakesOnce()
        {
            var (a, x, z) = Local(Hills); var (b, _, _) = Local(Hills);
            a.Prewarm(x - 1500, z - 1500, x + 1500, z + 1500, WindLayer.Local, true);
            int baked = a.local.Baked;
            var s = Uniform(a, new Vector2(8f, 5f));
            foreach (float o in new[] { -1400f, 3f, 1450f })
            {
                Vector3 va = a.Sample(s, x + o, z - o, 2f, false).velocity, vb = b.Sample(s, x + o, z - o, 2f).velocity;
                Assert.IsTrue(va.x == vb.x && va.z == vb.z, $"{va} / {vb}");
                Assert.IsTrue(a.LongTermWind(x + o, z - o) == b.LongTermWind(x + o, z - o));
            }
            Assert.AreEqual(baked, a.local.Baked, "nothing left to bake");
        }

        [Test]
        public void MapSize_FlatWindUnchanged()
        {
            var a = P(); var b = P(); b.mapHeightKm = 100f;
            var ma = new WindModel(Map(), a); var mb = new WindModel(Map(), b);
            var sa = ma.NewState(); var sb = mb.NewState();
            ma.world.Evaluate(4000, sa); mb.world.Evaluate(4000, sb);
            foreach (float v in new[] { 0.2f, 0.45f, 0.8f })
            {
                float va = ma.Sample(sa, ma.frame.WidthM * 0.4, ma.frame.HeightM * v, 2f).Speed, vb = mb.Sample(sb, mb.frame.WidthM * 0.4, mb.frame.HeightM * v, 2f).Speed;
                Assert.AreEqual(va, vb, 0.05f * va + 0.05f, $"at {v}");
            }
        }

        [Test]
        public void Height_ApproachesWorldWind()
        {
            var (m, x, z) = Local((a, b) => 350f * (float)Math.Exp(-a * a / (2 * 250.0 * 250.0)));
            var s = Uniform(m, new Vector2(10f, 3f));
            var hi = m.Sample(s, x + 400, z, 2000f);
            Assert.Less((hi.Horizontal - hi.world).magnitude, 0.1f * hi.world.magnitude);
            Assert.Less(m.Sample(s, x + 400, z, 2f).Speed, 0.7f * hi.Speed, "slower near the ground");
        }

        // ---- the worker

        static WindWorker.Result Wait(WindWorker w)
        {
            for (int i = 0; i < 3000; i++) { if (w.TryTake(out var r)) return r; Thread.Sleep(10); }
            Assert.Fail("the worker never answered"); return null;
        }

        // ---- the live levels

        static WindWorker.Result Grid(WindWorker w, WindModel m, double x, double z, double t, WindTerms terms = WindTerms.All)
        {
            double cell = m.p.localCell;
            w.Post(new WindWorker.Request { model = m, layer = WindLayer.Local, x0 = x - 64 * cell, z0 = z - 64 * cell, cell = cell, nx = 128, nz = 128, time = t, height = 2f, terms = terms });
            return Wait(w);
        }

        static float Alike(float[] a, float[] b, int shift = 0)
        {
            double ma = 0, mb = 0, ab = 0, aa = 0, bb = 0; int n = 0;
            for (int j = 16; j < 112; j++) for (int i = 24; i < 104; i++) { ma += a[j * 128 + i]; mb += b[j * 128 + i + shift]; n++; }
            ma /= n; mb /= n;
            for (int j = 16; j < 112; j++) for (int i = 24; i < 104; i++) { double p = a[j * 128 + i] - ma, q = b[j * 128 + i + shift] - mb; ab += p * q; aa += p * p; bb += q * q; }
            return (float)(ab / Math.Sqrt(aa * bb + 1e-12));
        }

        static float[] Speeds(WindWorker.Result r) => Array.ConvertAll(r.samples, s => s.Speed);

        [Test]
        public void Eddies_LocalMapChangesWithinTwoMinutes_AndStaysBounded()
        {
            var (m, x, z) = Local(Hills);
            using (var w = new WindWorker())
            {
                float[] start = null; float most = 0f, mean = 0f;
                for (int k = 0; k <= 60; k++)
                {
                    var v = Speeds(Grid(w, m, x, z, 900 + 8 * k));
                    if (k == 45) start = v;
                    if (k >= 45) foreach (float s in v) { Assert.IsFalse(float.IsNaN(s)); most = Mathf.Max(most, s); mean += s / (v.Length * 16); }
                    if (k == 60) Assert.Less(Alike(start, v), 0.8f, "the pattern moves on in two minutes of world time");
                }
                var calm = Speeds(Grid(w, m, x, z, 1320, WindTerms.All & ~WindTerms.Eddies)); float before = 0f; foreach (float s in calm) before += s / calm.Length;
                Assert.Less(Mathf.Abs(mean - before), 0.35f * before, "gusts come and go; the general wind stays what the level above says");
                Assert.Less(most, 5f * before);
            }
        }

        [Test]
        public void Eddies_RegionWindReachesTheLocalLevel()
        {
            var (m, x, z) = Local((a, b) => 0f);
            var s = m.NewState(); m.world.Evaluate(900, s);
            Vector2 alone = m.Sample(s, x, z, 2f).Horizontal;
            s.region.on = true; s.region.cell = 250; s.region.x0 = x - 64 * 250; s.region.z0 = z - 64 * 250;
            for (int c = 0; c < s.region.wind.Length; c++) s.region.wind[c] = new Vector2(0f, 3f);
            Vector2 pushed = m.Sample(s, x, z, 2f).Horizontal;
            Assert.Greater(pushed.y - alone.y, 0.8f, "a gust of the region is felt at the ground of the local level");
        }

        [Test]
        public void Eddies_DriftDownwindAndSurviveTheViewerMoving()
        {
            var p = P(); var given = new Vector2(6f, 0f); const double cell = 32;
            var e = new WindEddies(cell, 380f, 0.8f, p, 5);
            for (int k = 0; k <= 40; k++) e.Advance(8 * k, 0, 0, 0.5f, (a, b) => given);
            var a0 = (float[])e.now.pressure.Clone();
            for (int k = 1; k <= 4; k++) e.Advance(320 + 8 * k, 0, 0, 0.5f, (a, b) => given);
            Assert.Greater(Alike(a0, e.now.pressure, 6), Alike(a0, e.now.pressure, -6) + 0.2f, "32 s at 6 m/s: six cells downwind");
            var b0 = (Vector2[])e.now.wind.Clone();
            e.Advance(352, 10 * cell, 0, 0.5f, (a, b) => given);
            Assert.IsTrue(e.now.wind[64 * 128 + 50] == b0[64 * 128 + 60], "the air stays where it is on the map");
        }

        [Test]
        public void Worker_MatchesDirectSample_AndRecyclesSafely()
        {
            var (m, x, z) = Local(Hills);
            using (var w = new WindWorker())
            {
                var q = new WindWorker.Request { model = m, layer = WindLayer.Local, x0 = x, z0 = z, cell = 64, nx = 24, nz = 24, time = 900, height = 2f, terms = WindTerms.All };
                w.Post(q);
                var a = Wait(w);
                Vector3 keep = a.samples[100].velocity;
                q.time = 40000; w.Post(q);
                var b = Wait(w);
                Assert.IsTrue(a.samples[100].velocity == keep, "a result still in use is not overwritten");
                w.Recycle(a);
                q.time = 900; w.Post(q);
                var c = Wait(w);
                Assert.IsTrue(c.samples[100].velocity == keep, "same moment, same wind");
                Assert.IsTrue((b.samples[100].velocity - keep).magnitude > 1e-3f, "another moment, another wind");
                Vector3 d = m.Sample(c.state, x + (100 % 24 + 0.5) * 64, z + (100 / 24 + 0.5) * 64, 2f).velocity;
                Assert.IsTrue(d == keep, "as asked directly");
            }
        }

        [Test]
        public void Worker_ReportsErrorsAndGoesOn()
        {
            bool broken = true;
            var (m, x, z) = Local((a, b) => broken ? throw new InvalidOperationException("no terrain") : 0f);
            using (var w = new WindWorker())
            {
                var q = new WindWorker.Request { model = m, layer = WindLayer.Local, x0 = x, z0 = z, cell = 64, nx = 8, nz = 8, height = 2f, terms = WindTerms.All };
                w.Post(q);
                bool threw = false;
                try { Wait(w); } catch (InvalidOperationException) { threw = true; }
                Assert.IsTrue(threw);
                broken = false;
                w.Post(q);
                Assert.IsNotNull(Wait(w));
            }
        }

        // The terrain under a grid changed: the same request with a new terrain revision must not reuse the worker's old grid.
        [Test]
        public void Worker_SeesInvalidatedTerrain()
        {
            float lift = 0f;
            var (m, x, z) = Local((a, b) => 100f + lift);
            using (var w = new WindWorker())
            {
                var q = new WindWorker.Request { model = m, layer = WindLayer.Local, x0 = x, z0 = z, cell = 64, nx = 8, nz = 8, height = 2f, terms = WindTerms.All };
                w.Post(q);
                var r = Wait(w); float before = r.samples[20].ground; w.Recycle(r);
                lift = 50f;
                m.InvalidateLocal(x - 5000, z - 5000, x + 5000, z + 5000);
                q.terrainRevision++;
                w.Post(q);
                Assert.AreEqual(before + 50f, Wait(w).samples[20].ground, 0.5f);
            }
        }

        [Test]
        public void Worker_PaintsAsAskedDirectly()
        {
            var (m, x, z) = Local(Hills);
            using (var w = new WindWorker())
            {
                w.Post(new WindWorker.Request { model = m, layer = WindLayer.Local, x0 = x, z0 = z, cell = 64, nx = 16, nz = 16, height = 2f, terms = WindTerms.All,
                    paint = new WindMapPaint { scale = 3, view = WindMapView.Speed } });
                var r = Wait(w);
                var direct = new Color32[48 * 48];
                WindMapPainter.Paint(r, WindMapView.Speed, 3, direct);
                Assert.AreEqual(direct.Length, r.pixels.Length);
                for (int i = 0; i < direct.Length; i++) Assert.IsTrue(direct[i].r == r.pixels[i].r && direct[i].g == r.pixels[i].g && direct[i].b == r.pixels[i].b);
            }
        }

        // ---- clock

        // Plays the runtime's loop (WindSystem.Update) with a worker that answers after `lag` s. The value of a grid is its time. Returns the largest
        // step of the shown value per second of play, and checks no request runs away from the clock.
        static double Play(Func<double, double> scale, double seconds, Func<double, double> lag, Action<double, WindTimeline> at = null)
        {
            const double dt = 1.0 / 60.0, tick = 1.0;
            var t = new WindTimeline { Clock = 1000 };
            double prev = 1000, next = 1000, ready = double.NaN, pending = double.NaN, due = 0, shown = 1000, worst = 0;
            for (double now = 0; now < seconds; now += dt)
            {
                double k = scale(now);
                at?.Invoke(now, t);
                t.Advance(dt, tick);
                t.Clock += dt * k;
                if (!double.IsNaN(pending) && now >= due) { ready = pending; pending = double.NaN; }
                if (!double.IsNaN(ready) && t.CanSwap) { prev = next; next = ready; ready = double.NaN; t.Swapped(); }
                if (double.IsNaN(ready) && double.IsNaN(pending))
                {
                    pending = t.PostTime(k, tick); due = now + lag(now);
                    Assert.LessOrEqual(Math.Abs(pending - t.Clock), 2.0 * tick * k + 1e-6, $"request beside the clock at {now:F1} s");
                }
                double v = prev + (next - prev) * t.Blend;
                worst = Math.Max(worst, Math.Abs(v - shown) / dt);
                shown = v;
                if (now > seconds - 1) Assert.Less(Math.Abs(shown - t.Clock), 2.5 * Math.Max(k, 0.01) + 1e-6, "shown wind belongs to the clock's moment");
            }
            return worst;
        }

        [Test]
        public void Timeline_SlowDownPauseAndLateGridsNeverRunAwayOrStep()
        {
            Assert.Less(Play(n => n < 10 ? 8 : 1, 30, n => 0.033), 20, "x8 to x1");
            Assert.Less(Play(n => n < 10 ? 64 : 1, 30, n => 0.033), 200, "x64 to x1");
            Assert.Less(Play(n => n > 5 && n < 15 ? 0 : 1, 30, n => 0.033), 4, "paused and on");
            Assert.Less(Play(n => 64, 30, n => n > 8 && n < 12 ? 2.5 : 0.033), 64 * 5, "late grids at x64: a faster blend, not a step");
        }

        [Test]
        public void Timeline_BackwardJumpArrives()
        {
            bool done = false;
            Play(n => 1, 20, n => 0.033, (n, t) => { if (n > 8 && !done) { done = true; t.Clock = 100; } });
        }

        // ---- place

        [Test]
        public void Place_StaysOnTheMapAtAnySize()
        {
            var map = Map();
            foreach (float km in new[] { 314f, 100f })
            {
                var p = P(); p.mapHeightKm = km;
                var at = WindSite.Place(new Vector2(0.4f, 0.85f), p, map);
                Assert.AreEqual(0.85f * km * 1000f, at.y, 1f);
                Assert.AreEqual(0.4f * km * 1000f * map.Aspect, at.x, 1f);
                var auto = WindSite.Place(Vector2.zero, p, map);
                Assert.Less(auto.y, km * 1000f); Assert.Greater(auto.y, 0f);
            }
        }

        // ---- heat

        [Test]
        public void Slope_DayUpNightDown()
        {
            var (m, x, z) = Local((a, b) => (float)Math.Max(0.0, Math.Min(500.0, 250.0 + 0.3 * a)));   // rises to the east
            var s = Uniform(m, Vector2.zero);
            s.time = m.p.DaySeconds * 15 / 24.0;
            Assert.Greater(m.Sample(s, x, z, 2f).velocity.x, 0.3f, "afternoon: upslope");
            s.time = m.p.DaySeconds * 2.5 / 24.0;
            Assert.Less(m.Sample(s, x, z, 2f).velocity.x, -0.3f, "night: downslope");
            float worst = 0f, prev = 0f;
            for (int i = 0; i <= 2880; i++)
            {
                s.time = m.p.DaySeconds * i / 2880.0;
                float v = m.Sample(s, x, z, 2f).velocity.x;
                if (i > 0) worst = Mathf.Max(worst, Mathf.Abs(v - prev));
                prev = v;
            }
            Assert.Less(worst, 0.05f, "no flip at sunrise (change per half minute of the day)");
        }

        [Test]
        public void Coast_DayInlandNightSeaward()
        {
            // land in the east half; the coast distance is |u - 0.5| in noise units / maxCoastDistance
            var map = Map((u, v) => 0.67f + 0.3f * (u - 0.5f));
            for (int j = 0; j < map.height; j++)
                for (int i = 0; i < map.width; i++)
                    map.coast[j * map.width + i] = Mathf.Min(1f, Mathf.Abs((i + 0.5f) / map.width - 0.5f) * map.Aspect * map.worldScale / map.maxCoastDistance);
            var m = new WindModel(map, P());
            var s = Uniform(m, Vector2.zero);
            double x = m.frame.WidthM * 0.5, z = m.frame.HeightM * 0.6;
            foreach (double off in new[] { 6000.0, -6000.0 })
            {
                s.time = m.p.DaySeconds * 15 / 24.0;
                Assert.Greater(m.Sample(s, x + off, z, 2f, true, WindTerms.Coast).velocity.x, 0.3f, $"day, {off} m from the coast: toward land");
                s.time = m.p.DaySeconds * 2.5 / 24.0;
                Assert.Less(m.Sample(s, x + off, z, 2f, true, WindTerms.Coast).velocity.x, -0.3f, "night: toward the sea");
            }
        }

        // ---- trees

        [Test]
        public void Exposure_IndependentOfTimeAndOrder()
        {
            var (a, x, z) = Local(Hills); var (b, _, _) = Local(Hills);
            var s = a.NewState();
            a.world.Evaluate(77777, s); a.Sample(s, x + 5000, z, 2f); a.LongTermWind(x + 9000, z + 300);
            Vector2 ea = a.LongTermWind(x + 10, z + 20), eb = b.LongTermWind(x + 10, z + 20);
            Assert.IsTrue(ea.x == eb.x && ea.y == eb.y, $"{ea} / {eb}");
            Assert.Greater(ea.x, ea.y, "strong above mean");
        }

        [Test]
        public void Exposure_CrestAboveValley()
        {
            var (m, x, z) = Local((a, b) => 150f * (float)Math.Cos(a / 200.0));   // ridges 1.26 km apart
            float crest = m.LongTermWind(x, z).x, valley = m.LongTermWind(x + Math.PI * 200.0, z).x;
            Assert.Greater(crest, 1.4f * valley, $"crest {crest}, valley {valley}");
            float limit = 0.5f * (crest + valley);
            Assert.Greater(m.Suitability(x + Math.PI * 200.0, z, limit, 1f), 0.9f);
            Assert.Less(m.Suitability(x, z, limit, 1f), 0.1f);
            Assert.AreEqual(1f, m.Suitability(x, z, 0f, 1f), 0f, "0 = rule off");
        }

        [Test]
        public void Exposure_ParallelCallersAgree()
        {
            var (m, x, z) = Local(Hills);
            var got = new Vector2[8]; var threads = new Thread[8];
            for (int i = 0; i < 8; i++) { int k = i; threads[k] = new Thread(() => got[k] = m.LongTermWind(x + 5, z + 5)); }
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            for (int i = 1; i < 8; i++) Assert.IsTrue(got[i].x == got[0].x && got[i].y == got[0].y);
            Assert.AreEqual(4, m.local.Baked, "each tile baked once");
        }
    }
}
