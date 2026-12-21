using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 4 (grass-ghost): the WindField (Scripts/Wind). GPU tests: the compute runs, results come back by synchronous
    // readback (WindField.Sample*ForTest, the shader's bilinear sample). One seed (WindSettings.seed = 1, spawner off).
    // Written offline: UNRUN in Unity so far.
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
            _field.trampleRadius = 0f;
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
    }
}
