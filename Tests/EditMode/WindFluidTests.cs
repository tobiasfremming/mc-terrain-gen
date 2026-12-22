using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Fluid mode of WindField: a steady 5 m/s wind from the west (no noise, no gusts), things put into it.
    public class WindFluidTests : IWindShapes
    {
        const float U = 5f;
        GameObject _go, _targetGo; WindSettings _s; WindField _f;
        readonly List<WindShape> _things = new List<WindShape>();
        public void AddWindShapes(List<WindShape> to, Vector2 centre, float half, WindFluidSettings s) => to.AddRange(_things);

        [SetUp] public void Up()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            _s = Object.Instantiate(AssetDatabase.LoadAssetAtPath<WindSettings>("Assets/TerrainGen/Config/WindSettings.asset"));
            Assert.IsNotNull(_s.windFluidCompute); Assert.IsNotNull(_s.fluidCompute);
            _s.globalDirection = Vector3.right; _s.globalSpeed = U; _s.pressureGain = 0f; _s.coriolis = 0f; _s.gustStrength = 0f; _s.fluid.eddies = 0f;
            _targetGo = new GameObject("T"); _targetGo.transform.position = new Vector3(3000f, 0f, -2000f);   // away from an open scene's things
            _go = new GameObject("F"); _f = _go.AddComponent<WindField>();
            _f.settings = _s; _f.target = _targetGo.transform; _f.spawnGusts = false; _f.mode = WindMode.Fluid; _f.ground = (x, z) => 0f;
            _things.Clear(); WindShapes.Add(this);
        }
        [TearDown] public void Down()
        {
            WindShapes.Remove(this);
            if (_f != null) _f.Dispose();
            foreach (var o in new Object[] { _go, _targetGo, _s }) if (o != null) Object.DestroyImmediate(o);
        }

        void Run(float seconds) { for (int k = Mathf.RoundToInt(seconds * 30f); k > 0; k--) Assert.IsTrue(_f.Step(1f / 30f)); }
        Vector2 At(float x, float z) { var v = _f.SampleWindForTest(new Vector3(3000f + x, 0f, -2000f + z)); return new Vector2(v.x, v.y); }
        static Vector2 P(float x, float z) => new Vector2(3000f + x, -2000f + z);

        [Test]
        public void NothingInTheWay_IsTheCheapWind()
        {
            _s.pressureGain = 1f; _s.gustStrength = 0.8f;   // with everything it has
            Run(2f); var fluid = new[] { At(0, 0), At(21, -13), At(-40, 30) };
            Assert.IsNotNull(_f.Fluid);
            var r = UnityEngine.Rendering.AsyncGPUReadback.Request(_f.Fluid.Sim.Velocity, 0, TextureFormat.RGBAFloat); r.WaitForCompletion();
            foreach (var v in r.GetData<Vector4>()) if (v.x != 0f || v.y != 0f) Assert.Fail("the fluid adds wind of its own: " + v);
            _f.mode = WindMode.Cheap; Assert.IsTrue(_f.Step(0f));
            Assert.IsNull(_f.Fluid);
            for (int i = 0; i < 3; i++) Assert.Less((fluid[i] - new[] { At(0, 0), At(21, -13), At(-40, 30) }[i]).magnitude, 0.05f);   // the finer texture rounds the coarse one's corners a little
        }

        [Test]
        public void Eddies_SwirlBothWays_AndTheWindStaysAsStrong()
        {
            _s.fluid.eddies = 21f; Run(12f);   // "lots"
            var r = UnityEngine.Rendering.AsyncGPUReadback.Request(_f.WindTexture, 0, TextureFormat.RGBAFloat); r.WaitForCompletion();
            var w = r.GetData<Vector4>(); int n = _f.WindTexture.width; float across = 0f, sum = 0f, max = 0f, left = 0f, right = 0f; int c = 0;
            for (int j = 32; j < n - 32; j++)
                for (int i = 32; i < n - 32; i++, c++)
                {
                    Vector4 v = w[j * n + i]; sum += v.x; across += v.y * v.y; max = Mathf.Max(max, new Vector2(v.x, v.y).magnitude);
                    float turn = w[j * n + i + 1].y - w[j * n + i - 1].y - w[(j + 1) * n + i].x + w[(j - 1) * n + i].x;
                    if (turn > 0f) left += turn; else right -= turn;
                }
            TestContext.WriteLine($"mean {sum / c:F2} across rms {Mathf.Sqrt(across / c):F2} max {max:F2} left/right {left / right:F2}");
            Assert.AreEqual(U, sum / c, 0.15f * U); Assert.Greater(Mathf.Sqrt(across / c), 0.12f * U); Assert.Less(max, 4f * U);
            Assert.Greater(left / right, 0.4f); Assert.Less(left / right, 2.5f);
        }

        [Test]
        public void Tree_ShelteredBehind_FasterBeside()
        {
            _things.Add(WindShape.Soft(P(0, 0), 5f, _s.fluid.treeDrag)); Run(12f);
            float front = At(-25, 0).x, behind = At(9, 0).x, beside = Mathf.Max(At(0, 8).x, At(0, -8).x), away = At(0, 55).x;
            TestContext.WriteLine($"front {front:F2} behind {behind:F2} beside {beside:F2} away {away:F2}");
            Assert.AreEqual(U, front, 0.35f); Assert.Less(behind, 0.75f * U); Assert.Greater(beside, 1.02f * U); Assert.AreEqual(U, away, 0.3f);
        }

        [Test]
        public void Rock_TheWindGoesRound()
        {
            _things.Add(WindShape.Solid(P(0, 0), 4f)); Run(12f);
            Assert.Less(At(0, 0).magnitude, 0.05f, "no wind inside");
            Assert.Less(Mathf.Abs(At(5.5f, 0).x), 0.6f * U, "calm behind");
            Assert.Greater(At(0, 6.5f).x, 1.05f * U); Assert.Greater(At(0, -6.5f).x, 1.05f * U);
            Assert.Greater(At(-4f, 4f).y, 0.3f, "turned north on the north side"); Assert.Less(At(-4f, -4f).y, -0.3f);
        }

        [Test]
        public void ABodyRunningThroughCalmAir_DragsItAlong()
        {
            _s.globalSpeed = 0.01f; float x = -10f;
            for (int k = 0; k < 60; k++, x += 4f / 30f) { _things.Clear(); _things.Add(WindShape.Soft(P(x, 0), 0.6f, _s.fluid.bodyDrag, new Vector2(4f, 0f))); _f.Step(1f / 30f); }
            float here = At(x, 0).x, wake = At(x - 2.5f, 0).x, far = At(x, 25f).magnitude;
            TestContext.WriteLine($"body {here:F2} wake {wake:F2} far {far:F3}");
            Assert.Greater(here, 1f); Assert.Greater(wake, 0.25f); Assert.Less(far, 0.1f);
        }

        [Test]
        public void TheWakeStaysWhereItIs_WhenTheViewerMoves()
        {
            _things.Add(WindShape.Soft(P(0, 0), 5f, _s.fluid.treeDrag)); Run(12f);
            var before = new[] { At(9, 0), At(0, 8), At(20, 3) };
            _targetGo.transform.position += new Vector3(6.3f, 0f, -4.1f); _f.Step(0f);
            var after = new[] { At(9, 0), At(0, 8), At(20, 3) };
            for (int i = 0; i < 3; i++) Assert.Less((after[i] - before[i]).magnitude, 0.05f * U, "point " + i);
        }

        [Test]
        public void ABankTurnsTheWind_ItsLeeIsCalm()
        {
            _f.ground = (x, z) => 6f * Mathf.Exp(-((x - 3000f) * (x - 3000f) + (z + 2000f) * (z + 2000f)) / 100f);   // a 6 m knoll
            Run(12f);
            Assert.Less(At(10, 0).x, 0.85f * U); Assert.Greater(At(0, 17).x, U);
            for (int i = -70; i <= 70; i += 20) { var v = At(i, 5); Assert.IsFalse(float.IsNaN(v.x)); Assert.Less(v.magnitude, 3f * U); }
        }
    }
}
