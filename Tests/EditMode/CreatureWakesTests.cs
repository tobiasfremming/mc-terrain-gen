using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // CreatureWakes (W6), CPU-only: a flat water plane and a recording sink stand in for the field and WaterRipples. UNRUN.
    public class CreatureWakesTests
    {
        sealed class Plane : CreatureWakes.IWaterQuery
        {
            public float y = 0f, minX = -1e9f, maxX = 1e9f;
            public bool TrySurface(Vector3 p, out float s) { s = y; return p.x >= minX && p.x <= maxX; }
        }
        sealed class Rec : CreatureWakes.ISink
        {
            public int n; public Vector3 last; public float lastGain; public float maxGain;
            public void Emit(Vector3 p, float g) { n++; last = p; lastGain = g; maxGain = Mathf.Max(maxGain, g); }
        }

        const float Life = 4.5f;

        static CreatureWakes.Candidate Cand(object key, Vector3 at, float size, float speed, Vector3[] contacts, int slot)
        {
            contacts[slot * 8] = at;   // one contact: the creature's centre
            return new CreatureWakes.Candidate { key = key, centre = at, sizeScale = size, speed = speed, contactStart = slot * 8, contactCount = 1 };
        }

        [Test]
        public void Scan_SelectsNearestInsideRadius()
        {
            var w = new CreatureWakes(); var water = new Plane(); var rec = new Rec();
            int n = 12; var c = new CreatureWakes.Candidate[n]; var pts = new Vector3[n * 8];
            for (int i = 0; i < n; i++) c[i] = Cand(new object(), new Vector3(5f + 4f * i, 0f, 0f), 1f, 1f, pts, i);
            c[n - 1] = Cand(new object(), new Vector3(CreatureWakes.GatherRadius + 5f, 0f, 0f), 1f, 1f, pts, n - 1);   // outside
            w.Scan(10f, Life, Vector3.zero, c, n, pts, water, rec);    // first sight: only registers
            Assert.AreEqual(CreatureWakes.MaxScanned, w.TrackedCreatures);   // nearest 8 only
            w.Scan(10.3f, Life, Vector3.zero, c, n, pts, water, rec);
            Assert.LessOrEqual(w.TrackedCreatures, CreatureWakes.MaxScanned);
        }

        [Test]
        public void Scan_DryCreatureEmitsNothing()
        {
            var w = new CreatureWakes(); var water = new Plane { minX = 100f }; var rec = new Rec();
            var c = new CreatureWakes.Candidate[1]; var pts = new Vector3[8];
            c[0] = Cand("a", new Vector3(3f, 0f, 0f), 1f, 2f, pts, 0);
            for (int i = 0; i < 10; i++) w.Scan(i * 0.3f, Life, Vector3.zero, c, 1, pts, water, rec);
            Assert.AreEqual(0, rec.n);
        }

        [Test]
        public void Scan_AboveBandEmitsNothing_InsideBandEmitsOnSurface()
        {
            var w = new CreatureWakes(); var water = new Plane(); var rec = new Rec();
            var c = new CreatureWakes.Candidate[1]; var pts = new Vector3[8];
            float size = 1f, high = CreatureWakes.FadeAbove(size) + 0.05f;
            for (int i = 0; i < 6; i++) { c[0] = Cand("a", new Vector3(i, high, 0f), size, 2f, pts, 0); w.Scan(i * 0.3f, Life, Vector3.zero, c, 1, pts, water, rec); }
            Assert.AreEqual(0, rec.n);
            for (int i = 0; i < 6; i++) { c[0] = Cand("a", new Vector3(i, 0.02f, 0f), size, 2f, pts, 0); w.Scan(2f + i * 0.3f, Life, Vector3.zero, c, 1, pts, water, rec); }
            Assert.Greater(rec.n, 0);
            Assert.AreEqual(0f, rec.last.y, 1e-5f, "ripples land on the surface");
        }

        [Test]
        public void Bands_StayInsideLayerGuard()
        {
            foreach (float s in new[] { 0.1f, 1f, 5f, 50f })
            {
                Assert.LessOrEqual(CreatureWakes.FadeAbove(s), CreatureWakes.BandMax);
                Assert.LessOrEqual(CreatureWakes.FadeBelow(s), CreatureWakes.BandMax);
            }
            Assert.Less(CreatureWakes.BandMax, 0.75f);
        }

        [Test]
        public void Scan_RateLimit_NoFasterThanMinGap()
        {
            var w = new CreatureWakes(); var water = new Plane(); var rec = new Rec();
            var c = new CreatureWakes.Candidate[1]; var pts = new Vector3[8];
            float t = 0f; float prev = -1f; int births = 0;
            for (int i = 0; i < 100; i++)   // scans every 0.05 s, the creature racing along
            {
                t += 0.05f;
                c[0] = Cand("a", new Vector3(i * 1f, 0f, 0f), 1f, 5f, pts, 0);
                int before = rec.n; w.Scan(t, Life, Vector3.zero, c, 1, pts, water, rec);
                if (rec.n > before) { if (prev >= 0f) Assert.GreaterOrEqual(t - prev, CreatureWakes.MinGap - 1e-4f); prev = t; births++; }
            }
            Assert.Greater(births, 2);
        }

        [Test]
        public void Scan_Cap_CreaturesNeverExceedTheirSlots_AndNearestGoesFirst()
        {
            var w = new CreatureWakes(); var water = new Plane(); var rec = new Rec();
            int n = 8; var c = new CreatureWakes.Candidate[n]; var pts = new Vector3[n * 8];
            float t = 0f;
            for (int s = 0; s < 40; s++)   // 8 fast creatures in the water, 4 s of scans inside one ripple life
            {
                t += 0.1f;
                for (int i = 0; i < n; i++) c[i] = Cand("c" + i, new Vector3(3f * (i + 1) + s * 0.5f, 0f, 0f), 1f, 4f, pts, i);
                w.Scan(t, Life, Vector3.zero, c, n, pts, water, rec);
                Assert.LessOrEqual(w.AliveCreatureRipples(t, Life), CreatureWakes.MaxCreatureSlots);
            }
            Assert.LessOrEqual(rec.n, CreatureWakes.MaxCreatureSlots, "no more than the cap are born within one ripple life");
            Assert.Greater(rec.n, 0);
            // once a life has passed, slots free up again
            t += Life + 0.1f;
            for (int i = 0; i < n; i++) c[i] = Cand("c" + i, new Vector3(3f * (i + 1) + 40f, 0f, 0f), 1f, 4f, pts, i);
            int before = rec.n; w.Scan(t, Life, Vector3.zero, c, n, pts, water, rec);
            Assert.Greater(rec.n, before);
        }

        [Test]
        public void Scan_Priority_NearestCreatureServedWhenOneSlotLeft()
        {
            var w = new CreatureWakes(); var water = new Plane { minX = 10f }; var rec = new Rec();
            var c = new CreatureWakes.Candidate[2]; var pts = new Vector3[16];
            float t = 0f;
            // "hog" (far, fast, in water) burns 11 of the 12 slots; "near" stands dry at x = 2
            for (int s = 0; s <= 11; s++)
            {
                c[0] = Cand("hog", new Vector3(30f + s, 0f, 0f), 1f, 5f, pts, 0);
                c[1] = Cand("near", new Vector3(2f, 0f, 0f), 1f, 0f, pts, 1);
                w.Scan(t, Life, Vector3.zero, c, 2, pts, water, rec);
                t += 0.2f;
            }
            Assert.AreEqual(11, rec.n);
            // near steps into the water (an entry splash) in the same scan the hog wants another wake: near is nearer, so it is served first
            c[0] = Cand("hog", new Vector3(42f, 0f, 0f), 1f, 5f, pts, 0);
            c[1] = Cand("near", new Vector3(12f, 0f, 0f), 1f, 0f, pts, 1);
            w.Scan(t, Life, Vector3.zero, c, 2, pts, water, rec);
            Assert.AreEqual(12, rec.n, "capped at 12 in all");
            Assert.AreEqual(12f, rec.last.x, 1e-3f, "the nearer creature took the last slot");
        }

        [Test]
        public void Scan_SplashOnEntry_WakeAfter_ExitRing()
        {
            var w = new CreatureWakes(); var water = new Plane { minX = 10f, maxX = 20f }; var rec = new Rec();
            var c = new CreatureWakes.Candidate[1]; var pts = new Vector3[8];
            float t = 0f;
            c[0] = Cand("a", new Vector3(5f, 0f, 0f), 1f, 3f, pts, 0); w.Scan(t, Life, Vector3.zero, c, 1, pts, water, rec);   // dry, registered
            t += 0.5f; c[0] = Cand("a", new Vector3(12f, 0f, 0f), 1f, 3f, pts, 0); w.Scan(t, Life, Vector3.zero, c, 1, pts, water, rec);
            Assert.AreEqual(1, rec.n, "landing splash");
            Assert.AreEqual(CreatureWakes.SplashGain(3f, 1f), rec.lastGain, 1e-4f);
            // out of the water: the exit ring waits SplashDebounce (0.3 s) after the last wet scan (t = 0.5)
            t += 0.2f; c[0] = Cand("a", new Vector3(30f, 0f, 0f), 1f, 3f, pts, 0); int before = rec.n; w.Scan(t, Life, Vector3.zero, c, 1, pts, water, rec);
            Assert.AreEqual(before, rec.n, "0.2 s dry: debounce pending");
            t += 0.2f; c[0] = Cand("a", new Vector3(31f, 0f, 0f), 1f, 3f, pts, 0); w.Scan(t, Life, Vector3.zero, c, 1, pts, water, rec);
            Assert.AreEqual(before + 1, rec.n, "0.4 s dry: leaving ring");
            Assert.Less(rec.lastGain, CreatureWakes.SplashGain(3f, 1f));
        }

        [Test]
        public void Gains_ScaleWithSpeedAndSize()
        {
            Assert.Greater(CreatureWakes.WakeGain(2f, 1f, 1f), CreatureWakes.WakeGain(0.1f, 1f, 1f));
            Assert.Greater(CreatureWakes.WakeGain(1f, 2f, 1f), CreatureWakes.WakeGain(1f, 0.5f, 1f));
            Assert.Greater(CreatureWakes.WakeGain(1f, 1f, 1f), CreatureWakes.WakeGain(1f, 1f, 0.3f));
            Assert.AreEqual(0f, CreatureWakes.WakeGain(3f, 1f, 0f), 1e-6f);
            Assert.Greater(CreatureWakes.SplashGain(3f, 1f), CreatureWakes.WakeGain(3f, 1f, 1f));
            Assert.LessOrEqual(CreatureWakes.SplashGain(50f, 100f), 2f);
            Assert.Greater(CreatureWakes.WakeSpacing(3f), CreatureWakes.WakeSpacing(0.5f));
        }

        [Test]
        public void Due_RunsAtScanRate()
        {
            var w = new CreatureWakes(); int scans = 0;
            for (int i = 0; i < 600; i++) if (w.Due(1f / 60f)) scans++;
            Assert.AreEqual(CreatureWakes.ScanRate * 10f, scans, 2);
        }

        [Test]
        public void Publish_ShapeW_FollowsLiveSources()
        {
            var go = new GameObject("rip"); 
            try
            {
                var r = go.AddComponent<WaterRipples>();
                WaterRipples.SetInstanceForTest(r);
                int shape = Shader.PropertyToID("_WaterRippleShape"), cnt = Shader.PropertyToID("_WaterFieldRippleCount");
                Shader.SetGlobalFloat(cnt, 0f);
                r.Publish(Vector3.zero);
                Assert.AreEqual(0f, Shader.GetGlobalVector(shape).w, "nothing live: off");
                Shader.SetGlobalFloat(cnt, 2f);
                r.Publish(Vector3.zero);
                Assert.Greater(Shader.GetGlobalVector(shape).w, 0f, "only steady sources: on");
                Shader.SetGlobalFloat(cnt, 0f);
                WaterRipples.Emit(Vector3.zero, 1f);
                r.Publish(Vector3.zero);
                Assert.Greater(Shader.GetGlobalVector(shape).w, 0f, "a live transient slot: on");
            }
            finally { Shader.SetGlobalFloat(Shader.PropertyToID("_WaterFieldRippleCount"), 0f); WaterRipples.SetInstanceForTest(null); Object.DestroyImmediate(go); }
        }

        [Test]
        public void EditPacer_CapsAliveAndPacesBursts_AndSurvivesAClockReset()
        {
            var p = new WaterFieldRipples.EditPacer();
            Vector3 a = Vector3.zero, far = new Vector3(10f, 0f, 0f);
            Assert.AreEqual(WaterFieldRipples.EditSlots, p.Free(100f, 4.5f, a));
            for (int i = 0; i < 3; i++) p.Born(100f, 4.5f);
            p.Done(100f, a);
            Assert.AreEqual(0, p.Free(100.1f, 4.5f, a), "same place, too soon");
            Assert.AreEqual(1, p.Free(100.1f, 4.5f, far), "elsewhere: one slot left");
            p.Born(100.1f, 4.5f);
            Assert.AreEqual(0, p.Free(100.4f, 4.5f, far), "all four alive");
            Assert.AreEqual(WaterFieldRipples.EditSlots, p.Free(105f, 4.5f, far), "a life later they are free");
            // the clock restarts (a longer earlier session): no stale suppression
            Assert.AreEqual(WaterFieldRipples.EditSlots, p.Free(1f, 4.5f, far));
        }
    }
}
