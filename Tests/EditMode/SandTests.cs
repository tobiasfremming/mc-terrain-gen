using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Prints in sand (Scripts/Snow/Sand*.cs): only on sand, what is pushed away lies round them, and what is remembered is what was there.
    public class SandTests
    {
        static SandShape.Print Foot(float x, float z, SnowShape shape = SnowShape.Boot, float wet = 0f) => new SandShape.Print
        {
            at = new Vector2(x, z), along = shape == SnowShape.Boot ? new Vector2(0.01f, 0.098f) : new Vector2(0.001f, 0.02f), radius = shape == SnowShape.Boot ? 0.058f : 0.09f, shape = shape, side = 1, toes = shape == SnowShape.Paw ? 5 : 0, wet = wet,
            sink = shape == SnowShape.Drag ? 0.025f : 0.035f,
        };
        static SnowPrint Kept(in SandShape.Print p, double fill) => new SnowPrint
        {
            under = new Vector3(p.at.x, 0f, p.at.y), radius = p.radius, along = p.along, shape = (sbyte)p.shape, side = (sbyte)p.side, toes = (byte)p.toes, own = (byte)Mathf.RoundToInt(255f * p.wet), leave = p.round, depth = p.round - p.bottom, rim = p.wall, fill = (float)fill,
        };

        [Test] public void Settings_AreThere_WithTheirParts()
        {
            var s = Resources.Load<SandSettings>("Snow/Sand"); Assert.IsNotNull(s); Assert.IsNotNull(s.compute); Assert.IsNotNull(s.shader);
            foreach (var k in new[] { "CSPrint", "CSPrintWide", "CSAge", "CSAgeShown", "CSLift", "CSSettle", "CSLay" }) Assert.IsTrue(s.compute.HasKernel(k), k);
        }

        [Test] public void OnRock_AndWhereOtherGroundMixesIn_ThereAreNone()
        {
            Biome B(Biome.SurfaceStyle style, float hard) { var b = ScriptableObject.CreateInstance<Biome>(); b.surfaceStyle = style; b.hardness = hard; return b; }
            var f = ScriptableObject.CreateInstance<BiomeDensityField>(); Assert.AreEqual(0f, SandSystem.Softness(null, Vector3.zero));
            var other = Biome.SurfaceStyle.Sand; foreach (Biome.SurfaceStyle s in System.Enum.GetValues(typeof(Biome.SurfaceStyle))) if (s != Biome.SurfaceStyle.Sand) { other = s; break; }
            f.biomes = new[] { B(Biome.SurfaceStyle.Sand, 0.1f) }; Assert.AreEqual(0.9f, SandSystem.Softness(f, Vector3.zero), 1e-3f);
            f.biomes = new[] { B(Biome.SurfaceStyle.Sand, 1f) }; Assert.AreEqual(0f, SandSystem.Softness(f, Vector3.zero), 1e-3f);
            f.biomes = new[] { B(other, 0f) }; Assert.AreEqual(0f, SandSystem.Softness(f, Vector3.zero));
            var sand = GroundTypeTests.G(0.05f, 0.5f); var b = B(Biome.SurfaceStyle.Sand, 0.1f); b.land = GroundTypeTests.L(sand, sand, sand); f.biomes = new[] { b }; Assert.AreEqual(0.5f, SandSystem.Softness(f, Vector3.zero), 1e-3f, "the ground's own number");
        }

        [Test] public void WhatIsPushedAway_StandsRoundIt()
        {
            foreach (var shape in new[] { SnowShape.Boot, SnowShape.Paw, SnowShape.Round })
            {
                var s = new SandShape(); var p = Foot(3f, -2f, shape); Assert.IsTrue(s.Press(ref p, 0.85f, 0, 1f)); Assert.Less(p.bottom, -0.01f); Assert.Greater(p.wall, 0.001f);
                double low = 0, up = 0; for (float z = -3f; z < -1f; z += 0.02f) for (float x = 2f; x < 4f; x += 0.02f) { float h = s.HeightAt(x, z, 0, 1f); if (h < 0f) low -= h; else up += h; }
                Assert.Greater(up, (shape == SnowShape.Paw ? 0.15 : 0.4) * low, shape.ToString());      // toes are thinner than its cells Assert.Less(up, 1.05 * low, shape.ToString());
            }
        }

        [Test] public void APrint_MakesNoGarbage()
        {
            var s = new SandShape(); for (int i = 0; i < 20; i++) { var p = Foot(0.3f * i, 0f, i % 2 == 0 ? SnowShape.Boot : SnowShape.Paw); s.Press(ref p, 0.85f, 0, 1f); }
            System.Action more = () => { for (int i = 0; i < 20; i++) { var p = Foot(0.3f * i, 0.5f, i % 2 == 0 ? SnowShape.Boot : SnowShape.Paw); s.Press(ref p, 0.85f, 0, 1f); } }; GcAllocs.AssertCounterWorks(); Assert.AreEqual(0, GcAllocs.Count(more));
        }

        [Test] public void Prints_OnEachOther_StayApart_AndTheWindTakesThem()
        {
            var m = new SnowPrints(200, true); for (int i = 0; i < 6; i++) m.Add(Kept(Foot(1f, 1f), 0)); Assert.AreEqual(6, m.Count);       // sand works on sand: each counts
            for (int i = 0; i < 60; i++) m.Add(Kept(Foot(1f, 1f), 0)); Assert.LessOrEqual(m.Count, 30);
            Assert.Greater(SandSystem.WindWear(12f), 5f * SandSystem.WindWear(3f));
            m.Fill = 40; for (int i = 0; i < 40; i++) m.Forget(2.5f, null, 0.001f); Assert.AreEqual(0, m.Count);
        }

        static float[] Seen(SandField f, Vector3 viewer)
        {
            var cmd = new CommandBuffer(); for (int i = 0; i < 400; i++) { cmd.Clear(); f.Tick(cmd, viewer, 28f, true, 0.05f); Graphics.ExecuteCommandBuffer(cmd); if (i > 12 && f.Waiting == 0) break; }
            cmd.Release(); Assert.AreEqual(0, f.Waiting); var r = AsyncGPUReadback.Request(Shader.GetGlobalTexture("_SandNear")); r.WaitForCompletion(); Assert.IsFalse(r.hasError); return r.GetData<float>().ToArray();
        }
        [Test] public void WhatIsRemembered_IsWhatWasThere_AndKeepsItsSand()
        {
            var s = Resources.Load<SandSettings>("Snow/Sand"); if (!SystemInfo.supportsComputeShaders) Assert.Ignore();
            var m = new SnowPrints(500, true); var shape = new SandShape(); float[] live, again; var viewer = new Vector3(0f, 1f, 0f);
            var a = new SandField(s.compute, m, (x, z) => 1f);
            try
            {
                Seen(a, viewer); var cmd = new CommandBuffer();
                for (int i = 0; i < 12; i++) { var p = Foot(0.12f * (i % 2), 0.2f * i - 1f); shape.Press(ref p, 0.85f, m.Fill, 1f); a.Add(m.Add(Kept(p, m.Fill))); cmd.Clear(); a.Tick(cmd, viewer, 28f, true, 0.05f); Graphics.ExecuteCommandBuffer(cmd); m.Fill += 0.03; }
                cmd.Release(); live = Seen(a, viewer);
            }
            finally { a.Dispose(); }
            m.Fill = 0.36; var b = new SandField(s.compute, m, (x, z) => 1f); try { again = Seen(b, viewer); } finally { b.Dispose(); }
            float scale = Mathf.Exp(-0.36f), off = 0f; double low = 0, up = 0; for (int i = 0; i < live.Length; i++) { off = Mathf.Max(off, Mathf.Abs(live[i] * scale - again[i])); if (again[i] < 0f) low -= again[i]; else up += again[i]; }
            Assert.Less(off, 0.004f); Assert.Greater(up, 0.65 * low); Assert.Less(up, 1.05 * low);
        }
    }
}
