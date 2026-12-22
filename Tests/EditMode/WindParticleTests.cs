using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // What the wind carries (WindGustParticles), in a steady 5 m/s wind from the west without gusts.
    public class WindParticleTests : IWindShapes
    {
        const float U = 5f, X = 3000f, Z = -2000f, Dt = 1f / 30f;
        GameObject _go, _targetGo; WindSettings _s; WindField _f; WindGustParticles _p;
        readonly List<WindShape> _things = new List<WindShape>();
        public void AddWindShapes(List<WindShape> to, Vector2 centre, float half, WindFluidSettings s) => to.AddRange(_things);

        [SetUp] public void Up()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            _s = Object.Instantiate(AssetDatabase.LoadAssetAtPath<WindSettings>("Assets/TerrainGen/Config/WindSettings.asset"));
            _s.globalDirection = Vector3.right; _s.globalSpeed = U; _s.pressureGain = 0f; _s.coriolis = 0f; _s.gustStrength = 0f; _s.fluid.eddies = 0f;
            _targetGo = new GameObject("T"); _targetGo.transform.position = new Vector3(X, 0f, Z);
            _go = new GameObject("F"); _f = _go.AddComponent<WindField>();
            _f.settings = _s; _f.target = _targetGo.transform; _f.spawnGusts = false; _f.mode = WindMode.Fluid; _f.ground = (x, z) => 0f;
            _p = _go.AddComponent<WindGustParticles>();
            _p.settings = _s; _p.field = _f; _p.target = _targetGo.transform; _p.groundHeight = (x, z) => 0f;
            _things.Clear(); WindShapes.Add(this);
        }
        [TearDown] public void Down()
        {
            WindShapes.Remove(this);
            if (_p != null) { _p.Dispose(); Object.DestroyImmediate(_p); }
            if (_f != null) _f.Dispose();
            foreach (var o in new Object[] { _go, _targetGo, _s }) if (o != null) Object.DestroyImmediate(o);
        }

        void Step() { Assert.IsTrue(_f.Step(Dt)); Assert.IsTrue(_p.Step(Dt)); }
        WindGustParticles.Particle[] Particles() { var a = new WindGustParticles.Particle[WindGustParticles.Count]; _p.ParticleBuffer.GetData(a); return a; }

        [Test]
        public void Ribbons_AreLongAndJoined_AndGoRoundARock()
        {
            const float R = 4f;
            _p.gustThreshold = -1f;   // anywhere
            _things.Add(WindShape.Solid(new Vector2(X, Z), R));
            for (int k = 0; k < 240; k++) Step();
            Assert.IsNotNull(_p.TrailBuffer, "no trails");
            const int N = WindGustParticles.RibbonCount, P = WindGustParticles.TrailPoints;
            var t = new Vector4[N * P]; _p.TrailBuffer.GetData(t);
            var all = Particles(); int live = 0, inside = 0; float longest = 0f, gap = 0f;
            for (int i = 0; i < N; i++)
            {
                if (all[i].life <= 0f) continue;
                live++; float length = 0f;
                for (int k = 0; k < P; k++)
                {
                    Vector4 a = t[i * P + (_p.TrailHead - k + P) % P];
                    Assert.IsFalse(float.IsNaN(a.x + a.y + a.z + a.w));
                    if (a.w > 1f && new Vector2(a.x - X, a.z - Z).magnitude < 0.7f * R) inside++;
                    if (k == 0) continue;
                    float d = ((Vector3)a - (Vector3)t[i * P + (_p.TrailHead - k + 1 + P) % P]).magnitude;
                    length += d; gap = Mathf.Max(gap, d);
                }
                longest = Mathf.Max(longest, length);
            }
            TestContext.WriteLine($"ribbons {live} longest {longest:F1} m gap {gap:F2} m points inside the rock {inside}");
            Assert.GreaterOrEqual(live, 10); Assert.Greater(longest, 3f); Assert.Less(gap, 1.5f); Assert.AreEqual(0, inside);
        }

        [Test]
        public void Ribbons_ClimbASlope()
        {
            float Hill(float x, float z) => 0.3f * (x - X);   // the wind blows up it
            _p.groundHeight = Hill; _p.gustThreshold = -1f;
            int low = 0, seen = 0;
            for (int k = 0; k < 240; k++)
            {
                Step();
                if (k < 120 || k % 20 != 0) continue;
                var all = Particles();
                for (int i = 0; i < WindGustParticles.RibbonCount; i++)
                    if (all[i].life > 0f) { seen++; if (all[i].pos.y - Hill(all[i].pos.x, all[i].pos.z) < 0.1f) low++; }
            }
            TestContext.WriteLine($"slope: ribbons seen {seen}, on the ground {low}");
            Assert.Greater(seen, 60); Assert.AreEqual(0, low);
        }

        [Test]
        public void Runner_KicksUpLeaves_StandingAndFlyingDoNot()
        {
            _p.gustThreshold = 2f;   // gusts bring nothing
            int Leaves(float speed, float high, out float far)
            {
                for (int k = 0; k < 60; k++)
                {
                    var body = WindShape.Soft(new Vector2(X - 6f + speed * k * Dt, Z), 0.6f, _s.fluid.bodyDrag, new Vector2(speed, 0f));
                    body.high = high; _things.Clear(); _things.Add(body);
                    Step();
                }
                int n = 0; far = 0f;
                foreach (var p in Particles()) if (p.life > 0f) { n++; far = Mathf.Max(far, Mathf.Abs(p.pos.z - Z)); }
                return n;
            }
            int still = Leaves(0f, 0f, out _), fly = Leaves(6f, 1f, out _), run = Leaves(6f, 0f, out float off);
            TestContext.WriteLine($"standing {still} flying {fly} running {run}, farthest from the path {off:F1} m");
            Assert.AreEqual(0, still); Assert.AreEqual(0, fly); Assert.Greater(run, 10); Assert.Less(off, 12f);
        }

        [Test]
        public void Movers_AreTheNearest()
        {
            for (int i = 20; i >= 1; i--) _things.Add(WindShape.Soft(new Vector2(X + i, Z), 0.3f, 0.1f, new Vector2(5f, 0f)));
            _things.Add(WindShape.Soft(new Vector2(X, Z), 0.3f, 0.1f));   // stands
            Step();
            var near = new List<WindShape>(); WindShapes.Movers(near, _f, new Vector2(X, Z), 48f, 2f, 16);
            Assert.AreEqual(16, near.Count);
            foreach (var m in near) { Assert.LessOrEqual(m.at.x - X, 16.01f); Assert.Greater(m.velocity.x, 2f); }
        }
    }
}
