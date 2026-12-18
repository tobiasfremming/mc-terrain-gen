using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The ocean swell (Task 12c): the CPU mirror WaterOcean.SampleHeight, and that the existing presets keep the
    // flat footprint path.
    public class WaterOceanTests
    {
        static WaterPreset OceanPreset()
        {
            var p = ScriptableObject.CreateInstance<WaterPreset>();
            p.swellHeight = 1.2f;
            p.swellWavelength = 12f;
            return p;
        }

        // A 300 m wide body (wider than WaterOcean.FullSwellExtent: the full swellHeight).
        static WaterBodyDesc Sea(WaterPreset preset) => new WaterBodyDesc
        {
            centre = new Vector3(812f, 3f, -40f), up = Vector3.up, radii = new Vector2(150f, 150f), level = 3f, preset = preset,
        };

        [Test]
        public void SampleHeight_Deterministic()
        {
            var preset = OceanPreset();
            try
            {
                var sea = Sea(preset);
                var p = new Vector3(830.5f, 3f, -12.25f);
                float a = WaterOcean.SampleHeight(sea, p, 17.3f);
                float b = WaterOcean.SampleHeight(Sea(preset), p, 17.3f);
                Assert.That(b, Is.EqualTo(a), "same body, point and time");
                Assert.That(WaterOcean.SampleHeight(sea, p + Vector3.up * 5f, 17.3f), Is.EqualTo(a), "height does not depend on the point's height");
                Assert.That(WaterOcean.SampleHeight(sea, p, 18.3f), Is.Not.EqualTo(a), "the swell moves with time");
            }
            finally { Object.DestroyImmediate(preset); }
        }

        [Test]
        public void SampleHeight_WithinBounds()
        {
            var preset = OceanPreset();
            try
            {
                var sea = Sea(preset);
                Assert.That(WaterOcean.Amplitude(sea), Is.EqualTo(preset.swellHeight).Within(1e-5f), "300 m body: full swell");
                float min = float.MaxValue, max = float.MinValue;
                for (int t = 0; t < 3; t++)
                    for (int z = 0; z < 24; z++)
                        for (int x = 0; x < 24; x++)
                        {
                            var p = sea.centre + new Vector3(x * 2.7f - 30f, 0f, z * 2.7f - 30f);
                            float h = WaterOcean.SampleHeight(sea, p, 5f + t * 3.1f);
                            Assert.That(h, Is.InRange(0f, preset.swellHeight), $"at {p}, t {t}");
                            min = Mathf.Min(min, h); max = Mathf.Max(max, h);
                        }
                Assert.That(max - min, Is.GreaterThan(0.2f * preset.swellHeight), "a swell, not a flat offset");

                var pond = sea; pond.radii = new Vector2(10f, 10f);   // 20 m wide: a tenth of the swell
                Assert.That(WaterOcean.Amplitude(pond), Is.EqualTo(0.1f * preset.swellHeight).Within(1e-5f));
            }
            finally { Object.DestroyImmediate(preset); }
        }

        [Test]
        public void SwellOff_PresetsUnchanged()
        {
            var surface = AssetDatabase.LoadAssetAtPath<WaterPreset>("Assets/TerrainGen/Config/Water/SurfaceLake.asset");
            var cave = AssetDatabase.LoadAssetAtPath<WaterPreset>("Assets/TerrainGen/Config/Water/CaveLake.asset");
            Assert.That(surface, Is.Not.Null);
            Assert.That(cave, Is.Not.Null);
            Assert.That(surface.swellHeight, Is.EqualTo(0f));
            Assert.That(cave.swellHeight, Is.EqualTo(0f));

            var ocean = OceanPreset();
            var go = new GameObject("WaterOceanTest");
            try
            {
                var ws = go.AddComponent<WaterSystem>();
                // a 4 x 4 m wet square on y = 10 (as WaterSystemTests)
                var f = new WaterFootprint
                {
                    centre = new Vector3(0f, 10f, 0f), up = Vector3.up, tangent = Vector3.right, bitangent = Vector3.forward,
                    cellSize = 1f, width = 6, height = 6, wet = new bool[36], origin = new Vector3(-3f, 10f, -3f),
                    boundsMin = new Vector2(-2f, -2f), boundsMax = new Vector2(2f, 2f),
                };
                for (int y = 1; y <= 4; y++)
                    for (int x = 1; x <= 4; x++) { f.wet[y * 6 + x] = true; f.wetCount++; }
                var lake = new WaterBodyDesc { centre = f.centre, up = Vector3.up, radii = new Vector2(3f, 3f), level = 10f, preset = surface, footprint = f };
                int lakeId = ws.Register(lake);
                Assert.That(WaterOcean.SampleHeight(lake, new Vector3(0.5f, 10f, 0.5f), 3f), Is.EqualTo(0f));
                Assert.That(ws.UsesSwellForTest(lakeId), Is.False);
                var mesh = ws.FlatMeshForTest(lakeId);
                Assert.That(mesh, Is.Not.Null);
                Assert.That(mesh.name, Is.EqualTo("WaterFootprint"), "flat presets keep the footprint mesh");
                Assert.That(ws.FindUnderwaterBody(new Vector3(0.5f, 9.99f, 0.5f)), Is.EqualTo(lakeId), "flat level unchanged");

                var sea = lake; sea.preset = ocean;
                int seaId = ws.Register(sea);
                Assert.That(ws.UsesSwellForTest(seaId), Is.True, "swellHeight > 0: the swell grid");
            }
            finally
            {
                go.GetComponent<WaterSystem>().ReleaseResources();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(ocean);
            }
        }
    }
}
