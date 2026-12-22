using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // The GPU fluid (Scripts/Fluid) against what the equations promise.
    public class FluidSim2DTests
    {
        const int N = 64; const float Dt = 1f / 60f;
        FluidSim2D _f; FluidSim2D.Settings _s;

        [SetUp] public void Up()
        {
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/Fluid2D.compute");
            if (cs == null || !SystemInfo.supportsComputeShaders) Assert.Ignore("needs compute shaders");
            _s = new FluidSim2D.Settings { vorticity = 0f, dyeLoss = 0f };
            _f = new FluidSim2D(cs, N, N, 0.1f, _s);
        }
        [TearDown] public void Down() { _f?.Dispose(); _f = null; }

        static Vector4[] Read(RenderTexture rt)
        {
            var r = AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBAFloat); r.WaitForCompletion();
            Assert.IsFalse(r.hasError); var a = r.GetData<Vector4>().ToArray();
            if (rt.format == RenderTextureFormat.RFloat) for (int i = 0; i < a.Length; i++) a[i].y = 0f;   // channels a texture lacks read as 1
            return a;
        }
        static float Rms(Vector4[] a) { double s = 0; foreach (var v in a) s += v.x * v.x + v.y * v.y; return Mathf.Sqrt((float)(s / a.Length)); }
        static float Sum(Vector4[] a) { double s = 0; foreach (var v in a) s += v.x; return (float)s; }
        static Vector2 Centre(Vector4[] a)
        {
            double sx = 0, sy = 0, s = 0;
            for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) { float d = a[j * N + i].x; s += d; sx += d * (i + 0.5); sy += d * (j + 0.5); }
            return new Vector2((float)(sx / s), (float)(sy / s)) * 0.1f;
        }

        [Test]
        public void StillStaysStill()
        {
            for (int k = 0; k < 10; k++) _f.Step(Dt);
            Assert.AreEqual(0f, Rms(Read(_f.Velocity))); Assert.AreEqual(0f, Rms(Read(_f.Dye)));
        }

        [Test]
        public void Projection_TakesOutThePilingUp_MoreIterationsMore()
        {
            float Left(int iterations)
            {
                _f.Clear(); _s.pressureIterations = iterations;
                _f.Add(new Vector2(3.2f, 3.2f), 0.8f, new Vector2(2f, 0f));
                _f.Step(Dt);
                float before = Rms(Read(_f.Divergence)); _f.MeasureDivergence();
                return Rms(Read(_f.Divergence)) / before;
            }
            float few = Left(5), chapter = Left(40), many = Left(200);
            TestContext.WriteLine($"divergence left: 5 it {few:F3}, 40 it {chapter:F3}, 200 it {many:F3}");
            // the same step worked out separately in double precision (numpy)
            Assert.AreEqual(0.929f, few, 0.005f); Assert.AreEqual(0.620f, chapter, 0.005f); Assert.AreEqual(0.248f, many, 0.005f);
            Assert.AreEqual(1.2446f, Read(_f.Velocity)[32 * N + 32].x, 0.001f); Assert.AreEqual(0.3286f, Read(_f.Pressure)[32 * N + 38].x, 0.001f);
        }

        [Test]
        public void Dye_IsCarriedAtTheSpeedOfTheWind()
        {
            _s.openEdges = true; _s.inflow = new Vector2(2f, 0f);
            for (int k = 0; k < 60; k++) _f.Step(Dt);
            Assert.Greater(Read(_f.Velocity)[32 * N + 32].x, 0.3f, "blows still air along");
            _f.Clear(_s.inflow);
            for (int k = 0; k < 60; k++) _f.Step(Dt);
            Assert.AreEqual(2f, Read(_f.Velocity)[32 * N + 32].x, 0.05f);
            _f.Add(new Vector2(1.5f, 3.2f), 0.4f, Vector2.zero, new Color(1f, 0f, 0f));
            _f.Step(Dt);
            var a = Read(_f.Dye);
            for (int k = 0; k < 60; k++) _f.Step(Dt);
            var b = Read(_f.Dye);
            Assert.AreEqual(2f, Centre(b).x - Centre(a).x, 0.1f, "one second at 2 m/s");
            Assert.AreEqual(Sum(a), Sum(b), 0.03f * Sum(a), "none is lost on the way");
        }

        [Test]
        public void Walls_LetNothingThrough()
        {
            var mask = new Texture2D(N, N, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Point };
            var px = new Color[N * N];
            for (int j = 0; j < N; j++) for (int i = 30; i < 34; i++) px[j * N + i] = Color.red;
            mask.SetPixels(px); mask.Apply(); _f.SetSolid(mask);
            for (int k = 0; k < 120; k++) { _f.Add(new Vector2(1.5f, 3.2f), 0.5f, new Vector2(0.4f, 0f), new Color(0.1f, 0f, 0f)); _f.Step(Dt); }
            var d = Read(_f.Dye); var v = Read(_f.Velocity); float here = 0f, there = 0f, fast = 0f;
            for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) { if (i < 30) here += d[j * N + i].x; if (i >= 34) { there += Mathf.Abs(d[j * N + i].x); fast = Mathf.Max(fast, ((Vector2)v[j * N + i]).magnitude); } }
            Object.DestroyImmediate(mask);
            Assert.Greater(here, 1f); Assert.Less(there, 1e-4f * here); Assert.Less(fast, 1e-3f, "the air behind the wall does not stir");
        }

        [Test]
        public void ThickFluidSlowsDown_ClosedBoxStaysFinite()
        {
            float After(float viscosity)
            {
                _f.Clear(); _s.viscosity = viscosity;
                _f.Add(new Vector2(3.2f, 3.2f), 0.6f, new Vector2(3f, 1f));
                for (int k = 0; k < 60; k++) _f.Step(Dt);
                return Rms(Read(_f.Velocity));
            }
            float thin = After(0f), thick = After(0.2f);
            Assert.IsFalse(float.IsNaN(thin)); Assert.Greater(thin, 0f); Assert.Less(thick, 0.6f * thin);
        }

        [Test]
        public void WarmAirRises_AndSwirlForceKeepsItLively()
        {
            float Energy(float vorticity, out float up)
            {
                _f.Clear(); _s.vorticity = vorticity; _s.buoyancy = 0.5f;
                _f.Add(new Vector2(3.2f, 1.2f), 0.5f, Vector2.zero, new Color(1f, 0f, 0f), 5f);
                _f.Step(Dt); float y = Centre(Read(_f.Dye)).y;
                for (int k = 0; k < 60; k++) _f.Step(Dt);
                up = Centre(Read(_f.Dye)).y - y; return Rms(Read(_f.Velocity));
            }
            float plain = Energy(0f, out float rise); float swirly = Energy(1f, out _);
            Assert.Greater(rise, 0.2f); Assert.Greater(swirly, plain);
        }
    }
}
