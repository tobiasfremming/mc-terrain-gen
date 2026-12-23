using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // A sandstorm in the wind texture, on the GPU: it reaches its wind, stays whole, and lies down again.
    public class WindStormFluidTests : IWindShapes
    {
        GameObject _go, _targetGo; WindSettings _s; WindField _f;
        public void AddWindShapes(List<WindShape> to, Vector2 centre, float half, WindFluidSettings s)
        {
            to.Add(WindShape.Solid(centre + new Vector2(-20f, 8f), 2.5f)); to.Add(WindShape.Solid(centre + new Vector2(6f, -14f), 1.5f)); to.Add(WindShape.Soft(centre + new Vector2(10f, 12f), 2.2f, s.treeDrag));
        }

        [SetUp] public void Up()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            _s = Object.Instantiate(AssetDatabase.LoadAssetAtPath<WindSettings>("Assets/TerrainGen/Config/WindSettings.asset"));
            _targetGo = new GameObject("T"); _targetGo.transform.position = new Vector3(3000f, 0f, -2000f);
            _go = new GameObject("F"); _f = _go.AddComponent<WindField>(); _f.settings = _s; _f.target = _targetGo.transform; _f.ground = (x, z) => 0f; _f.mode = WindMode.Fluid;
            WindShapes.Add(this);
        }
        [TearDown] public void Down()
        {
            WindShapes.Remove(this); if (_f != null) _f.Dispose();
            foreach (var o in new Object[] { _go, _targetGo, _s }) if (o != null) Object.DestroyImmediate(o);
        }

        void Run(float seconds, float dt) { for (int k = Mathf.RoundToInt(seconds / dt); k > 0; k--) Assert.IsTrue(_f.Step(dt)); }
        (float mean, float max) Read()
        {
            var r = AsyncGPUReadback.Request(_f.WindTexture, 0, TextureFormat.RGBAFloat); r.WaitForCompletion(); float sum = 0f, max = 0f; var w = r.GetData<Vector4>();
            foreach (var v in w) { float u = Mathf.Sqrt(v.x * v.x + v.y * v.y); Assert.IsFalse(float.IsNaN(u) || float.IsInfinity(u)); sum += u; max = Mathf.Max(max, u); }
            return (sum / w.Length, max);
        }

        [Test]
        public void Sandstorm_BlowsHard_StaysWhole_AndLiesDown()
        {
            Run(1f, 1f / 60f); float before = Read().mean; Assert.AreEqual(Vector4.zero, WindStorm.Now);
            _f.storm = StormAt.Of(0f, 0f, 0f, 1f, _s.storm);
            foreach (float dt in new[] { 1f / 30f, 1f / 60f, 1f / 144f, 0.1f }) { Run(6f, dt); var (mean, max) = Read(); TestContext.WriteLine($"dt {dt:F4} mean {mean:F1} max {max:F1}"); Assert.Greater(mean, 12f, "lulls go this low over the whole square"); Assert.Less(mean, 30f); Assert.Less(max, 70f); }
            Assert.Greater(WindStorm.Now.x, 0f, "dust devils");
            _f.storm = null; Run(40f, 1f / 30f); Assert.AreEqual(before, Read().mean, 0.45f * before); Assert.AreEqual(Vector4.zero, WindStorm.Now);
            foreach (var v in WindStorm.Devils) Assert.AreEqual(Vector4.zero, v);
        }

        [Test]
        public void ACheapScene_GetsTheFluidWhileItLasts_IfItWants()
        {
            _f.mode = WindMode.Cheap; Run(1f, 1f / 30f); _f.storm = StormAt.Of(0f, 0f, 0f, 1f, _s.storm); Run(2f, 1f / 30f); Assert.IsNull(_f.Fluid, "off by default");
            _s.storm.fluidInSandstorm = true; Run(5f, 1f / 30f); Assert.IsNotNull(_f.Fluid); Read();
            _f.storm = null; Run(5f, 1f / 30f); Assert.IsNull(_f.Fluid); Read();
        }
    }
}
