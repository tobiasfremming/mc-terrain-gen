using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 4 (grass-ghost): the WindField (Scripts/Wind). GPU tests: the compute runs, results come back by synchronous
    // readback (WindField.Sample*ForTest, the shader's bilinear sample). One seed (WindSettings.seed = 1, spawner off).
    // Written offline: UNRUN in Unity so far (look pass 1 Task 5 added the gust tests, also UNRUN).
    public class WindFieldTests
    {
        const string kSettingsPath = "Assets/TerrainGen/Config/WindSettings.asset";

        GameObject _go, _targetGo;
        WindSettings _settings;
        WindField _field;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<WindSettings>(kSettingsPath);
            Assert.IsNotNull(asset, kSettingsPath);
            Assert.IsNotNull(asset.compute, "WindSettings.compute (WindField.compute) is not assigned");
            _settings = Object.Instantiate(asset);
            _targetGo = new GameObject("WindTestTarget");
            _go = new GameObject("WindTestField");
            _field = _go.AddComponent<WindField>();
            _field.settings = _settings;
            _field.target = _targetGo.transform;
            _field.spawnGusts = false;
            _field.eyeHeight = 0f;
        }

        [TearDown]
        public void TearDown()
        {
            // EditMode: WindField is not ExecuteAlways, so OnDisable never runs. Free its textures and buffers and zero
            // the origin globals it published, so later tests (and the Scene view) see no wind.
            if (_field != null) _field.Dispose();
            if (_go != null) Object.DestroyImmediate(_go);
            if (_targetGo != null) Object.DestroyImmediate(_targetGo);
            if (_settings != null) Object.DestroyImmediate(_settings);
        }

        static Vector2 Rg(Vector4 v) => new Vector2(v.x, v.y);

        static GrassBender MakeBender(List<GameObject> owned, Vector3 pos, float radius = 1.1f)
        {
            var go = new GameObject("WindTestBender");
            go.transform.position = pos;
            owned.Add(go);
            var b = go.AddComponent<GrassBender>();   // ExecuteAlways: OnEnable registers it in edit mode too
            b.radius = radius;
            b.heightAboveGroundFade = 0f;               // no raycast, never fades
            return b;
        }

        // Look pass 1 Task 8 (Review Focus 5): enabling, disabling, re-enabling and destroying benders while running
        // never leaves a stale or duplicate entry, and the upload holds only live benders, capped at MaxBenders.
        [Test]
        public void Benders_RegisterUnregister()
        {
            var owned = new List<GameObject>();
            var buf = new Vector4[WindField.MaxBenders * 2];
            var far = new Vector2(5000f, -7000f);   // away from anything an open scene might hold
            try
            {
                int baseCount = GrassBender.Active.Count;
                var b = new GrassBender[3];
                for (int i = 0; i < 3; i++) b[i] = MakeBender(owned, new Vector3(far.x + 2f * i, 0f, far.y));
                Assert.AreEqual(baseCount + 3, GrassBender.Active.Count, "three registered");
                Assert.AreEqual(3, GrassBender.Gather(_settings, far, 16f, 0f, buf, WindField.MaxBenders));

                owned[0].SetActive(false);
                Assert.AreEqual(baseCount + 2, GrassBender.Active.Count, "a deactivated object unregisters");
                owned[0].SetActive(true);
                b[1].enabled = false;
                b[1].enabled = true;
                b[1].enabled = true;
                Assert.AreEqual(baseCount + 3, GrassBender.Active.Count, "re-enabling never duplicates");

                b[2].enabled = false;
                Assert.AreEqual(2, GrassBender.Gather(_settings, far, 16f, 0f, buf, WindField.MaxBenders), "a disabled bender is not uploaded");
                b[2].enabled = true;

                Object.DestroyImmediate(owned[1]);
                Assert.AreEqual(baseCount + 2, GrassBender.Active.Count, "destroyed unregisters");
                foreach (var a in GrassBender.Active) Assert.IsTrue(a != null, "no destroyed entry left");
                int n = GrassBender.Gather(_settings, far, 16f, 0f, buf, WindField.MaxBenders);
                Assert.AreEqual(2, n);
                for (int i = 0; i < n; i++) Assert.AreNotEqual(far.x + 2f, buf[2 * i].x, "the destroyed bender is not uploaded");

                // more than MaxBenders: the MaxBenders nearest the centre are uploaded, nearest first
                for (int i = 0; i < WindField.MaxBenders + 6; i++) MakeBender(owned, new Vector3(far.x + 0.1f * i, 0f, far.y + 3f));
                n = GrassBender.Gather(_settings, far, 16f, 0f, buf, WindField.MaxBenders);
                Assert.AreEqual(WindField.MaxBenders, n, "capped");
                Assert.AreEqual(far.x, buf[0].x, 1e-3f, "nearest first");
                Assert.AreEqual(far.y, buf[0].y, 1e-3f, "nearest first");

                // outside the spring texture: not uploaded
                Assert.AreEqual(0, GrassBender.Gather(_settings, far + new Vector2(200f, 0f), 16f, 0f, buf, WindField.MaxBenders));

                foreach (var go in owned) if (go != null) Object.DestroyImmediate(go);
                owned.Clear();
                Assert.AreEqual(baseCount, GrassBender.Active.Count, "all gone");
                Assert.AreEqual(0, GrassBender.Gather(_settings, far, 16f, 0f, buf, WindField.MaxBenders));
            }
            finally
            {
                foreach (var go in owned) if (go != null) Object.DestroyImmediate(go);
            }
        }

        // A standing bender's splat reaches the spring's rest: outward, (1 - u)^2 x tramplePush (no wind); once it is
        // destroyed the blades spring back (the GPU sees no stale bender).
        [Test]
        public void Bender_PushesOutwardThenReleases()
        {
            var owned = new List<GameObject>();
            try
            {
                _field.strengthScale = 0f;   // no wind: the rest point is the bender alone
                _targetGo.transform.position = Vector3.zero;
                var c = new Vector3(0.1f, 0f, 0.2f);
                MakeBender(owned, c, 1.5f);
                const float dt = 1f / 60f;
                for (int i = 0; i < 60; i++) Assert.IsTrue(_field.Step(dt));
                Assert.GreaterOrEqual(_field.BenderCount, 1);
                var p = c + new Vector3(0.6f, 0f, 0f);
                Vector2 push = Rg(_field.SampleInteractForTest(p));
                float want = (1f - 0.6f / 1.5f) * (1f - 0.6f / 1.5f) * _settings.tramplePush;
                Assert.AreEqual(want, push.x, 0.15f * want, $"push {push}");
                Assert.Less(Mathf.Abs(push.y), 0.1f * want, $"push {push}");

                Object.DestroyImmediate(owned[0]);
                for (int i = 0; i < 180; i++) Assert.IsTrue(_field.Step(dt));   // 3 s
                Assert.Less(Rg(_field.SampleInteractForTest(p)).magnitude, 0.02f * want, "springs back once the bender is gone");
            }
            finally
            {
                foreach (var go in owned) if (go != null) Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void WindField_SnapKeepsWorldSampleStable()
        {
            _targetGo.transform.position = new Vector3(13.3f, 0f, -7.1f);
            Assert.IsTrue(_field.Step(0.05f));
            var p = new Vector3(16.67f, 0f, -1.29f);   // between texel centres
            Vector2 before = Rg(_field.SampleWindForTest(p));

            float texel = _settings.extent / _settings.resolution;
            Vector4 o0 = _field.Origin;
            _targetGo.transform.position += new Vector3(texel, 0f, 0f);
            Assert.IsTrue(_field.Step(0f));             // same instant, origin one texel over
            Assert.AreEqual(o0.x + texel, _field.Origin.x, 1e-3f, "origin should snap by exactly one texel");
            Vector2 after = Rg(_field.SampleWindForTest(p));

            Assert.Greater(before.magnitude, 0.1f, "the global wind should be present");
            Assert.Less((after - before).magnitude, 0.05f * _settings.globalSpeed,
                $"before {before} after {after}");
        }

        [Test]
        public void Vorticle_GustPushesAlongDir()
        {
            var c = new Vector3(5.2f, 0f, 3.9f);
            _targetGo.transform.position = c;
            Assert.IsTrue(_field.Step(0.05f));
            Vector2 baseWind = Rg(_field.SampleWindForTest(c));

            var dir = new Vector3(0.6f, 0f, 0.8f);
            int slot = _field.AddVorticle(new WindField.Vorticle
            {
                pos = c, radius = 10f, axisOrDir = dir, strength = 5f, life = 10f, age = 5f, kind = WindField.KindGust,
            });
            Assert.GreaterOrEqual(slot, 0);
            Assert.IsTrue(_field.Step(0f));
            Vector2 diff = Rg(_field.SampleWindForTest(c)) - baseWind;

            Assert.Greater(diff.magnitude, 1f, $"gust adds {diff}");
            float cos = Vector2.Dot(diff.normalized, new Vector2(dir.x, dir.z).normalized);
            Assert.Greater(cos, 0.95f, $"gust adds {diff}, dir {dir}");
        }

        [Test]
        public void Interaction_SpringReturnsToRest()
        {
            _field.strengthScale = 0f;   // no wind: the spring's rest point (wind lean + trample) is 0
            _targetGo.transform.position = Vector3.zero;
            const float dt = 1f / 60f;
            Assert.IsTrue(_field.Step(dt));
            var p = new Vector3(2.1f, 0f, -1.3f);
            _field.AddImpulse(p, 3f, new Vector3(4f, 0f, 0f));

            float peak = 0f, last = 0f;
            int flips = 0, sign = 0;
            for (int i = 0; i < 180; i++)   // 3 s
            {
                Assert.IsTrue(_field.Step(dt));
                Vector4 s = _field.SampleInteractForTest(p);
                float x = s.x;
                last = new Vector2(s.x, s.y).magnitude;
                peak = Mathf.Max(peak, last);
                if (Mathf.Abs(x) > 0.01f * peak && peak > 0f)
                {
                    int sg = x > 0f ? 1 : -1;
                    if (sign != 0 && sg != sign) flips++;
                    sign = sg;
                }
            }
            Assert.Greater(peak, 0.05f, "the impulse should move the spring");
            Assert.Less(last, 0.02f * peak, $"peak {peak}, after 3 s {last}");
            Assert.GreaterOrEqual(flips, 1, "an underdamped spring overshoots");
        }

        // Look pass 1 Task 4: the wind lean drives the spring. A uniform wind (pressure noise off, no gusts) that jumps from
        // 4 to 12 m/s: the push settles at LeanPush(12) and overshoots it on the way (responseHz 1.2, damping 0.35).
        [Test]
        public void Interaction_WindLeanOvershootsAndSettles()
        {
            _settings.pressureGain = 0f;
            _settings.coriolis = 0f;
            _settings.gustStrength = 0f;   // no gust layer: a uniform wind
            _targetGo.transform.position = Vector3.zero;
            var p = new Vector3(1.3f, 0f, 2.2f);
            const float dt = 1f / 60f;
            Vector2 dir = new Vector2(_settings.globalDirection.x, _settings.globalDirection.z).normalized;
            float Along() => Vector2.Dot(Rg(_field.SampleInteractForTest(p)), dir);

            _field.strengthScale = 1f;
            for (int i = 0; i < 60; i++) Assert.IsTrue(_field.Step(dt));
            float lo = WindField.LeanPush(_settings.globalSpeed, _settings.leanMaxDeg, _settings.leanU0);
            Assert.AreEqual(lo, Along(), 0.03f * lo + 1e-3f, "at rest in the 4 m/s lean (started at rest)");

            _field.strengthScale = 3f;
            float hi = WindField.LeanPush(3f * _settings.globalSpeed, _settings.leanMaxDeg, _settings.leanU0);
            float peak = 0f;
            for (int i = 0; i < 240; i++)   // 4 s
            {
                Assert.IsTrue(_field.Step(dt));
                peak = Mathf.Max(peak, Along());
            }
            float final = Along();
            Assert.AreEqual(hi, final, 0.03f * hi, $"settles at the 12 m/s lean (lo {lo}, peak {peak})");
            Assert.Greater(peak - hi, 0.1f * (hi - lo), $"overshoots: lo {lo}, hi {hi}, peak {peak}");
        }

        static float Correlation(float[] a, float[] b)
        {
            double ma = 0, mb = 0;
            for (int i = 0; i < a.Length; i++) { ma += a[i]; mb += b[i]; }
            ma /= a.Length; mb /= b.Length;
            double ab = 0, aa = 0, bb = 0;
            for (int i = 0; i < a.Length; i++) { double x = a[i] - ma, y = b[i] - mb; ab += x * y; aa += x * x; bb += y * y; }
            return (float)(ab / System.Math.Sqrt(aa * bb + 1e-12));
        }

        // Look pass 1 Task 5 (Review Focus 3): gust fronts move at the scroll speed. The CPU mirror of the gust layer 3 s
        // later, sampled speed x dt downwind, correlates > 0.9 with now (the pattern also evolves); in place it does not.
        [Test]
        public void Gust_FrontTravelsWithWind()
        {
            var s = _settings;
            Vector2 dir = new Vector2(s.globalDirection.x, s.globalDirection.z).normalized;
            const double t0 = 50.0, dt = 3.0;
            double d0 = 100.0, d1 = d0 + s.globalSpeed * dt;   // the scroll: the integral of the speed
            WindField.GustParams p0 = WindField.GustParamsFor(s, d0, t0), p1 = WindField.GustParamsFor(s, d1, t0 + dt);
            Vector2 shift = dir * (float)(s.globalSpeed * dt);
            const int n = 48;
            var now = new float[n * n]; var moved = new float[n * n]; var inPlace = new float[n * n];
            double mean = 0, sq = 0;
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var xz = new Vector2(-60f + i * 2.5f + 0.3f, -60f + j * 2.5f + 0.7f);
                int k = j * n + i;
                now[k] = WindField.GustAt(xz, p0);
                moved[k] = WindField.GustAt(xz + shift, p1);
                inPlace[k] = WindField.GustAt(xz, p1);
                mean += now[k]; sq += now[k] * now[k];
            }
            mean /= now.Length;
            double sd = System.Math.Sqrt(sq / now.Length - mean * mean);
            Assert.Greater(sd, 0.1, $"the gust layer should have fronts (mean {mean:F3}, sd {sd:F3})");
            float cMoved = Correlation(now, moved), cInPlace = Correlation(now, inPlace);
            Assert.Greater(cMoved, 0.9f, $"moved {cMoved:F3}, in place {cInPlace:F3}");
            Assert.Greater(cMoved - cInPlace, 0.05f, $"moved {cMoved:F3}, in place {cInPlace:F3}");
        }

        // The same through WindField's own accumulation: Step the field 3 s and the gust it reports (GustNow, from its
        // _gustScroll and time) sampled speed x 3 s downwind correlates with the one before (catches a scroll sign or rate bug).
        [Test]
        public void Gust_FieldScrollTravelsWithWind()
        {
            _targetGo.transform.position = Vector3.zero;
            Assert.IsTrue(_field.Step(0.1f));
            WindField.GustParams before = _field.GustNow;
            for (int i = 0; i < 30; i++) Assert.IsTrue(_field.Step(0.1f));   // 3 s
            WindField.GustParams after = _field.GustNow;
            Vector2 shift = _field.GlobalVector * 3f;
            const int n = 48;
            var a = new float[n * n]; var moved = new float[n * n]; var inPlace = new float[n * n];
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var xz = new Vector2(-60f + i * 2.5f + 0.3f, -60f + j * 2.5f + 0.7f);
                int k = j * n + i;
                a[k] = WindField.GustAt(xz, before);
                moved[k] = WindField.GustAt(xz + shift, after);
                inPlace[k] = WindField.GustAt(xz, after);
            }
            float cMoved = Correlation(a, moved), cInPlace = Correlation(a, inPlace);
            Assert.Greater(cMoved, 0.9f, $"moved {cMoved:F3}, in place {cInPlace:F3}");
            Assert.Greater(cMoved - cInPlace, 0.05f, $"moved {cMoved:F3}, in place {cInPlace:F3}");
        }

        // The wind texture's b channel is the CPU mirror's gust (no vorticles), so tests and gameplay can trust GustAt.
        [Test]
        public void Gust_TextureMatchesCpuMirror()
        {
            _targetGo.transform.position = new Vector3(3.1f, 0f, -4.7f);
            for (int i = 0; i < 10; i++) Assert.IsTrue(_field.Step(0.1f));
            WindField.GustParams p = _field.GustNow;
            float texel = _settings.extent / _settings.resolution;
            float worst = 0f;
            for (int i = 0; i < 6; i++)
            {
                // texel centres (no bilinear blur), well inside the edge fade
                var xz = new Vector2(_field.Origin.x + (40 + 9 * i + 0.5f) * texel, _field.Origin.y + (70 - 7 * i + 0.5f) * texel);
                float gpu = _field.SampleWindForTest(new Vector3(xz.x, 0f, xz.y)).z;
                worst = Mathf.Max(worst, Mathf.Abs(gpu - WindField.GustAt(xz, p)));
            }
            Assert.Less(worst, 0.01f, "GPU gust vs WindField.GustAt");
        }

        // A layered wind turns all the time: the gust at the viewer must not jump when it does.
        [Test]
        public void Gust_RebaseKeepsPatternAtPivot()
        {
            var s = ScriptableObject.CreateInstance<WindSettings>();
            try
            {
                var pivot = new Vector2(830f, -412f);
                Vector2 d0 = new Vector2(1f, 0.3f).normalized, d1 = new Vector2(d0.x * 0.8660254f - d0.y * 0.5f, d0.x * 0.5f + d0.y * 0.8660254f);
                double scroll = 5123.0, across = 77.0;
                float before = WindField.GustAt(pivot, WindField.GustParamsFor(s, d0, scroll, across, 40.0));
                WindField.RebaseGust(pivot, d0, d1, ref scroll, ref across);
                float after = WindField.GustAt(pivot, WindField.GustParamsFor(s, d1, scroll, across, 40.0));
                Assert.AreEqual(before, after, 1e-3f);
            }
            finally { Object.DestroyImmediate(s); }
        }
    }
}
