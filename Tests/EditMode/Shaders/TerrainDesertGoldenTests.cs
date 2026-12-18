using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The Desert (Sand style) is the reference the terrain material stack must
    // not regress (plan 2026-12-17-terrain-material-stack, Global Constraints):
    // a pure-Desert render through TerrainShadeHarness is pinned to a golden
    // recorded from the shader as it was BEFORE Task 1, within 1/255 per channel.
    //
    // Recording: the golden must come from the pre-Task-1 shader. Task 1 adds
    // the `_RockNormalStrength` property to SandTerrain.shader, so its presence is the
    // marker that the edits have landed:
    //  - Desert_MatchesGolden with no golden file and no marker records it (first
    //    run on the pre-edit commit) and passes; with a golden it compares.
    //  - With the marker present and no golden it FAILS: recording then would pin
    //    the edited shader to itself.
    //  - RecordDesertGolden (Explicit) re-records on demand, under the same guard.
    public class TerrainDesertGoldenTests
    {
        public const string kGolden = "Assets/TerrainGen/Tests/EditMode/Shaders/Golden/DesertTerrain.golden.bytes";
        const string kShaderSource = "Assets/TerrainGen/Shaders/SandTerrain.shader";
        const string kTask1Marker = "_RockNormalStrength"; // added by Task 1 (S3), kept by later tasks
        const int kMagic = 0x3147434D; // "MCG1"
        static readonly float[] kDistances = { 10f, 120f };

        static bool ShaderHasTask1Edits()
            => File.ReadAllText(TerrainShadeHarness.FullPath(kShaderSource)).Contains(kTask1Marker);

        static float[] RenderDesert() => RenderDesert(true);

        // The glitter as it was when the v1 golden was recorded (fixed 41/m glint
        // cells; SandTerrain's _MC_GlitterReference test hook). Since T3 the
        // glint cells grow with distance, so only this render can still be held
        // against v1 -- which then pins the WHOLE desert, glitter included.
        const string kGlitterReference = "_MC_GlitterReference";

        static float[] RenderDesertReferenceGlitter()
        {
            Shader.SetGlobalFloat(kGlitterReference, 1f);
            try { return RenderDesert(true); }
            finally { Shader.SetGlobalFloat(kGlitterReference, 0f); }
        }

        static string Where(float[] golden, float[] now, int worst)
        {
            if (worst < 0) return "-";
            int px = worst / 3, tilePx = TerrainShadeHarness.Tile * TerrainShadeHarness.Tile, probes = TerrainShadeHarness.StandardProbes().Length;
            return $"distance {kDistances[px / (tilePx * probes)]} m, probe {(px / tilePx) % probes}, pixel {px % tilePx}, channel {"rgb"[worst % 3]}: {golden[worst]} -> {now[worst]}";
        }

        static float[] RenderDesert(bool glitter)
        {
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld desert = ShadeWorld.Desert();
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            var all = new System.Collections.Generic.List<float>();
            foreach (float d in kDistances)
                all.AddRange(TerrainShadeHarness.FlattenRgb(glitter
                    ? TerrainShadeHarness.Render(mat, desert, probes, d)
                    : TerrainShadeHarness.Render(mat, desert, probes, d, Color.white, m => m.SetFloat("_GlitterStrength", 0f))));
            return all.ToArray();
        }

        static void Write(float[] data) => Write(data, kGolden);

        static void Write(float[] data, string asset)
        {
            string path = TerrainShadeHarness.FullPath(asset);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(kMagic);
                w.Write(data.Length);
                foreach (float f in data) w.Write(f);
            }
            AssetDatabase.ImportAsset(asset);
            Debug.Log($"[TerrainDesertGoldenTests] recorded {data.Length} floats to {asset} -- commit it");
        }

        static float[] Load() => Load(kGolden);

        static float[] Load(string asset)
        {
            using (var r = new BinaryReader(File.OpenRead(TerrainShadeHarness.FullPath(asset))))
            {
                Assert.AreEqual(kMagic, r.ReadInt32(), "not a desert golden file");
                var f = new float[r.ReadInt32()];
                for (int i = 0; i < f.Length; i++) f[i] = r.ReadSingle();
                return f;
            }
        }

        static void Record()
        {
            Assert.IsFalse(ShaderHasTask1Edits(),
                $"SandTerrain.shader already has the Task 1 edits ({kTask1Marker}); the golden must be recorded from the " +
                "pre-Task-1 shader (check out the commit before them, record, commit the golden).");
            float[] data = RenderDesert();
            Assert.Greater(data.Length, 0);
            Write(data);
        }

        // Explicit: never part of a normal run. If a filter selects it anyway
        // (a class-name filter can) while the golden exists and the shader has
        // the Task 1 edits, it is IGNORED rather than failed: there is nothing
        // valid to record then, and nothing is wrong either.
        [Test, Explicit("records the golden from the CURRENT shader; only valid before Task 1's shader edits")]
        public void RecordDesertGolden()
        {
            TerrainShadeHarness.RequireGpu();
            if (ShaderHasTask1Edits() && File.Exists(TerrainShadeHarness.FullPath(kGolden)))
                Assert.Ignore("the golden is recorded and the shader has the Task 1 edits: nothing to record");
            Record();
        }

        [Test]
        public void Harness_IsDeterministic()
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld desert = ShadeWorld.Desert();
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            Color[] a = TerrainShadeHarness.Render(mat, desert, probes, 10f);
            Color[] b = TerrainShadeHarness.Render(mat, desert, probes, 10f);
            float diff = TerrainShadeHarness.MaxAbsDiff(TerrainShadeHarness.FlattenRgb(a), TerrainShadeHarness.FlattenRgb(b), out _);
            Assert.AreEqual(0f, diff, "two identical renders differ");
            float lum = TerrainShadeHarness.MeanLum(a);
            Debug.Log($"[TerrainDesertGoldenTests] desert mean linear luminance at 10 m: {lum:F4}");
            Assert.Greater(lum, 0.05f, "harness rendered black");
        }

        // The harness's own wiring: the quads are seen from their front (a back
        // face with _BackfaceDarken 1 has zero albedo), and the ambient term
        // reaches the shader (main light off, colour still above zero).
        [Test]
        public void Harness_FrontFacingAndAmbientLit()
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld desert = ShadeWorld.Desert();
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            // 120 m: no glitter (fades out by 45 m); head-on: no sheen
            Color[] dark = TerrainShadeHarness.Render(mat, desert, probes, 120f, Color.white, m => m.SetFloat("_BackfaceDarken", 1f));
            Assert.Greater(TerrainShadeHarness.MeanLum(dark), 0.05f, "quads rendered as back faces (winding/projection flip)");
            Color[] amb = TerrainShadeHarness.Render(mat, desert, probes, 120f, Color.black, null);
            float lum = TerrainShadeHarness.MeanLum(amb);
            Debug.Log($"[TerrainDesertGoldenTests] ambient-only mean luminance: {lum:F4}");
            Assert.Greater(lum, 0.005f, "ambient (SH) does not reach the harness draw");
        }

        // ---- v2: the desert WITHOUT the sun glitter (2026-12-18) ----
        //
        // The glitter is being made TAA-stable (user feedback T3), which changes
        // it on purpose; the rest of the desert must still not move. This golden
        // pins everything but the glitter. Recorded on its first run ONLY while
        // the v1 golden (glitter on, pre-Task-1) still matches in the same run --
        // so the chain of trust carries over -- and compared afterwards.
        public const string kGoldenNoGlitter = "Assets/TerrainGen/Tests/EditMode/Shaders/Golden/DesertTerrainNoGlitter.golden.bytes";

        [Test]
        public void DesertNoGlitter_MatchesGolden()
        {
            TerrainShadeHarness.RequireGpu();
            if (!File.Exists(TerrainShadeHarness.FullPath(kGoldenNoGlitter)))
            {
                Assert.IsTrue(File.Exists(TerrainShadeHarness.FullPath(kGolden)),
                    "no v1 golden to vouch for the desert: cannot record the glitter-free golden");
                float[] v1 = Load(), nowRef = RenderDesertReferenceGlitter();
                Assert.AreEqual(v1.Length, nowRef.Length);
                float d1 = TerrainShadeHarness.MaxAbsDiff(v1, nowRef, out int w1);
                Assert.LessOrEqual(d1, 1f / 255f, "the desert (reference glitter) no longer matches the v1 golden at " +
                    Where(v1, nowRef, w1) + ": refusing to record the glitter-free golden");
                Write(RenderDesert(false), kGoldenNoGlitter);
                Assert.Pass("recorded the glitter-free desert golden (v1 still matched) -- commit " + kGoldenNoGlitter);
            }
            float[] golden = Load(kGoldenNoGlitter), now = RenderDesert(false);
            Assert.AreEqual(golden.Length, now.Length, "probe/distance layout changed since the golden was recorded");
            float diff = TerrainShadeHarness.MaxAbsDiff(golden, now, out int worst);
            Debug.Log($"[TerrainDesertGoldenTests] no-glitter: max |now - golden| = {diff:E2} ({diff * 255f:F2}/255) at float {worst}");
            Assert.LessOrEqual(diff, 1f / 255f, "the desert (glitter excluded) drifted from its golden at " + Where(golden, now, worst));
        }

        // The v1 golden, still in force: the desert with the reference (pre-T3)
        // glitter must match it -- everything but the glint size is pinned to the
        // pre-material-stack desert. Also logs how far the live (TAA-stable)
        // glitter is from v1, for the record (it differs on purpose).
        [Test]
        public void DesertReferenceGlitter_MatchesV1Golden()
        {
            TerrainShadeHarness.RequireGpu();
            Assume.That(File.Exists(TerrainShadeHarness.FullPath(kGolden)), "no v1 golden");
            float[] golden = Load(), now = RenderDesertReferenceGlitter();
            Assert.AreEqual(golden.Length, now.Length, "probe/distance layout changed since the golden was recorded");
            float diff = TerrainShadeHarness.MaxAbsDiff(golden, now, out int worst);
            float[] liveOn = RenderDesert(true);
            float live = TerrainShadeHarness.MaxAbsDiff(golden, liveOn, out int liveWorst);
            Debug.Log($"[TerrainDesertGoldenTests] reference glitter vs v1: max {diff:E2} ({diff * 255f:F2}/255); " +
                      $"live TAA-stable glitter vs v1: max {live:E2} at {Where(golden, liveOn, liveWorst)} (expected: glints only)");
            Assert.LessOrEqual(diff, 1f / 255f, "the desert drifted from the v1 golden at " + Where(golden, now, worst));
        }

        // Retired 2026-12-18 (T3): the glitter is TAA-stable now, a deliberate change
        // to the glitter term only. DesertNoGlitter_MatchesGolden (recorded while this
        // one still matched) pins everything else.
        [Test, Ignore("v1 golden retired with the TAA-stable glitter (T3); DesertNoGlitter_MatchesGolden pins the rest")]
        public void Desert_MatchesGolden()
        {
            TerrainShadeHarness.RequireGpu();
            if (!File.Exists(TerrainShadeHarness.FullPath(kGolden)))
            {
                Record(); // fails if the Task 1 edits are already in
                Assert.Pass("no golden yet: recorded it from the pre-Task-1 shader (commit " + kGolden + ")");
            }
            float[] golden = Load();
            float[] now = RenderDesert();
            Assert.AreEqual(golden.Length, now.Length, "probe/distance layout changed since the golden was recorded");
            float diff = TerrainShadeHarness.MaxAbsDiff(golden, now, out int worst);
            int px = worst / 3, tilePx = TerrainShadeHarness.Tile * TerrainShadeHarness.Tile, probes = TerrainShadeHarness.StandardProbes().Length;
            string where = worst < 0 ? "-" :
                $"distance {kDistances[px / (tilePx * probes)]} m, probe {(px / tilePx) % probes}, pixel {px % tilePx}, channel {"rgb"[worst % 3]}: {golden[worst]} -> {now[worst]}";
            Debug.Log($"[TerrainDesertGoldenTests] max |now - golden| = {diff:E2} ({diff * 255f:F2}/255) at {where}");
            Assert.LessOrEqual(diff, 1f / 255f, "desert render drifted from the golden at " + where);
        }
    }
}
