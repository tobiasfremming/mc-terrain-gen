using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GPU Gems 1, chapter 1: the wave rules (GemsWaves).
    public class GemsWavesTests
    {
        static GemsWaveSettings S(float q = 1f) => new GemsWaveSettings { steepness = q, ampOverLen = 0.02f };

        [Test]
        public void BigWaves_KeepTheChaptersRanges()
        {
            var s = S(); var r = new System.Random(3);
            for (int i = 0; i < 500; i++)
            {
                var w = GemsWaves.BirthBig(s, r, i % GemsWaves.BigCount);
                Assert.That(w.length, Is.InRange(s.medianLength * 0.25f, s.medianLength * 2f));
                Assert.That(Vector2.Angle(w.dir, new Vector2(Mathf.Cos(s.windAngle * Mathf.Deg2Rad), Mathf.Sin(s.windAngle * Mathf.Deg2Rad))), Is.LessThanOrEqualTo(s.spread * 1.7f + 0.1f));
            }
        }

        [Test]
        public void SmallWaves_RepeatOverTheTile()
        {
            var s = S(); var r = new System.Random(3);
            for (int i = 0; i < 500; i++)
            {
                var w = GemsWaves.BirthSmall(s, r);
                float k = GemsWaves.K(w.length) * s.tileMetres / GemsWaves.TwoPi;
                Assert.That(k * w.dir.x, Is.EqualTo(w.cycles.x).Within(1e-3f));
                Assert.That(k * w.dir.y, Is.EqualTo(w.cycles.y).Within(1e-3f));
                Assert.That(w.length / s.tileMetres * GemsWaves.TexSize, Is.InRange(3.999f, 32.001f));
            }
        }

        [Test]
        public void Normal_MatchesTheSurface()
        {
            var s = S(0.8f); var w = GemsWaves.Begin(s, new System.Random(5), false);
            const float e = 0.02f;
            for (int i = 0; i < 200; i++)
            {
                var p = new Vector2(i * 1.37f - 100f, i * 0.73f);
                GemsWaves.Displace(w, s, p, 1f, 0f, out var n);
                Vector3 At(float x, float z) => GemsWaves.Displace(w, s, p + new Vector2(x, z), 1f, 0f, out _);
                var expected = Vector3.Cross(At(0f, e) - At(0f, -e), At(e, 0f) - At(-e, 0f)).normalized;
                Assert.That((n - expected).magnitude, Is.LessThan(0.01f), $"at {p}");
            }
        }

        [Test]
        public void FullSteepness_NeverLoops()
        {
            var s = S(1f);
            for (int seed = 0; seed < 5; seed++)
            {
                var w = GemsWaves.Begin(s, new System.Random(seed), false);
                for (int i = 0; i < 3000; i++)
                {
                    GemsWaves.Displace(w, s, new Vector2(i * 0.31f, i * 0.17f), 1f, 0f, out var n);
                    Assert.That(n.y, Is.GreaterThanOrEqualTo(-1e-4f));
                }
            }
        }

        [Test]
        public void Waves_TravelAlongTheirDirection_AtTheDispersionSpeed()
        {
            var s = S(0f); var r = new System.Random(1);
            var w = new[] { GemsWaves.BirthBig(s, r, 6) }; w[0].age = s.life * 0.5f;
            var p = new Vector2(4f, 9f);
            float before = GemsWaves.Displace(w, s, p, 1f, 0f, out _).y;
            const float dt = 0.01f; float speed = Mathf.Sqrt(GemsWaves.Gravity * w[0].length / GemsWaves.TwoPi);
            Vector2 moved = p + w[0].dir * speed * dt;
            GemsWaves.Step(w, s, r, false, dt);
            Assert.That(GemsWaves.Displace(w, s, moved, 1f, 0f, out _).y, Is.EqualTo(before).Within(1e-3f));
        }

        [Test]
        public void Rebirth_IsInvisible_AndFewAtATime()
        {
            var s = S(); var r = new System.Random(2); var w = GemsWaves.Begin(s, r, false);
            var last = new float[w.Length]; for (int i = 0; i < w.Length; i++) last[i] = w[i].Envelope(s.fade);
            int births = 0;
            for (int f = 0; f < 60 * 60; f++)
            {
                var old = (GemsWave[])w.Clone();
                GemsWaves.Step(w, s, r, false, 1f / 60f);
                int fading = 0;
                for (int i = 0; i < w.Length; i++)
                {
                    float e = w[i].Envelope(s.fade);
                    if (w[i].length != old[i].length) { births++; Assert.That(last[i], Is.LessThan(0.01f), "faded out before it changes"); }
                    Assert.That(Mathf.Abs(e - last[i]), Is.LessThan(0.02f), "no jump");
                    if (e < 0.5f) fading++;
                    last[i] = e;
                }
                Assert.That(fading, Is.LessThanOrEqualTo(2));
            }
            Assert.That(births, Is.GreaterThan(4));
        }

        [Test]
        public void HeightAt_FindsTheSurfaceOverAPoint()
        {
            var s = S(0.7f); var w = GemsWaves.Begin(s, new System.Random(8), false);
            for (int i = 0; i < 100; i++)
            {
                var at = GemsWaves.Displace(w, s, new Vector2(i * 0.9f, -i * 0.4f), 1f, 0f, out _);
                Assert.That(GemsWaves.HeightAt(w, s, new Vector2(at.x, at.z), _ => 1f), Is.EqualTo(at.y).Within(0.02f));
            }
        }

        [Test]
        public void CalmSettings_StayFlatAndFinite()
        {
            var s = S(1f); s.ampOverLen = 0f; var w = GemsWaves.Begin(s, new System.Random(1), false);
            var at = GemsWaves.Displace(w, s, new Vector2(3f, 4f), 1f, 0f, out var n);
            Assert.That(at, Is.EqualTo(new Vector3(3f, 0f, 4f))); Assert.That(n.y, Is.EqualTo(1f).Within(1e-6f));
        }

        // Ten minutes: the water never comes to a standstill on its own.
        [Test]
        public void Surface_NeverStandsStill()
        {
            var s = S(0.5f); var r = new System.Random(4); var w = GemsWaves.Begin(s, r, false); var last = new float[9];
            for (int f = 0; f < 600 * 10; f++)
            {
                GemsWaves.Step(w, s, r, false, 0.1f);
                float moved = 0f;
                for (int i = 0; i < last.Length; i++)
                {
                    float y = GemsWaves.Displace(w, s, new Vector2(i % 3 * 9f, i / 3 * 9f), 1f, 0f, out _).y;
                    moved += Mathf.Abs(y - last[i]); last[i] = y;
                }
                if (f > 0) Assert.That(moved / last.Length / 0.1f, Is.GreaterThan(0.03f), $"m/s after {f / 10f} s");
            }
        }

        [Test]
        public void EdgeFilter_FourEdgesFull_TwoNone()
        {
            Assert.That(GemsWaves.EdgeFilter(4f, 1f), Is.EqualTo(1f)); Assert.That(GemsWaves.EdgeFilter(2f, 1f), Is.EqualTo(0f));
        }

        [Test]
        public void SphereEye_EndsOnTheSphere()
        {
            Vector3 c = new Vector3(5f, 1f, -3f), eye = new Vector3(20f, 6f, 4f), p = new Vector3(-10f, 0f, 9f);
            var a = GemsWaves.SphereEye(eye, p, c, 80f);
            Assert.That(a.magnitude, Is.EqualTo(80f).Within(1e-2f), "A - C is as long as the radius");
            Vector3 hit = c + a - eye, d = p - eye;
            Assert.That(Vector3.Angle(hit, d), Is.LessThan(0.05f), "A lies on the eye ray, ahead of the eye");
        }
    }
}
