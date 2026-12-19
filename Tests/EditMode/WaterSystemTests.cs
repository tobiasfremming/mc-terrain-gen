using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class WaterSystemTests
    {
        static WaterBodyDesc Body(Vector3 centre, float level, float radius) => new WaterBodyDesc
        {
            centre = centre, up = Vector3.up, radii = new Vector2(radius, radius), level = level,
        };

        [Test]
        public void Register_Unregister_NoLeaks()
        {
            var go = new GameObject("WaterSystemTest");
            try
            {
                var ws = go.AddComponent<WaterSystem>();
                int previous = -1;
                for (int i = 0; i < 100; i++)
                {
                    int id = ws.Register(Body(new Vector3(i, 0f, 0f), 1f, 5f));
                    Assert.That(ws.Count, Is.EqualTo(1));
                    Assert.That(ws.TryGet(id, out _), Is.True);
                    Assert.That(id, Is.Not.EqualTo(previous), "a reused slot must get a fresh id");
                    Assert.That(ws.Unregister(id), Is.True);
                    Assert.That(ws.Unregister(id), Is.False, "a stale id is ignored");
                    previous = id;
                }
                Assert.That(ws.Count, Is.EqualTo(0));
                Assert.That(ws.SlotCapacity, Is.EqualTo(1), "freed slots are reused");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void ReflectionPlane_PicksNearestVisible()
        {
            // camera 10 m up at the origin, looking along +Z
            Vector3 camPos = new Vector3(0f, 10f, 0f);
            Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(camPos, Quaternion.identity, Vector3.one).inverse;
            Matrix4x4 proj = Matrix4x4.Perspective(60f, 1.5f, 0.1f, 1000f);
            Plane[] frustum = GeometryUtility.CalculateFrustumPlanes(proj * view);

            var bodies = new List<WaterBodyDesc>
            {
                Body(new Vector3(0f, 0f, -30f), 0f, 10f),   // 0: nearest, but behind the camera
                Body(new Vector3(0f, 0f, 150f), 0f, 10f),   // 1: visible, farther
                Body(new Vector3(0f, 0f, 60f), 0f, 10f),    // 2: visible, nearest visible  <- expected
                Body(new Vector3(0f, 20f, 40f), 20f, 10f),  // 3: in view but the camera is below its surface
                Body(new Vector3(0f, 0f, 400f), 0f, 10f),   // 4: visible but beyond the cull distance
            };
            Assert.That(WaterSystem.PickReflectionBody(bodies, camPos, frustum, WaterSystem.DefaultCullDistance), Is.EqualTo(2));

            bodies.RemoveAt(2);
            Assert.That(WaterSystem.PickReflectionBody(bodies, camPos, frustum, WaterSystem.DefaultCullDistance), Is.EqualTo(1));

            bodies.RemoveAt(1);
            Assert.That(WaterSystem.PickReflectionBody(bodies, camPos, frustum, WaterSystem.DefaultCullDistance), Is.EqualTo(-1));
        }

        [Test]
        public void WaterShader_Compiles()
        {
            AssertShaderCompiles("MarchingCubes/Water");
            AssertShaderCompiles("MarchingCubes/WaterUnderwater");

            // the terrain gets the caustics through WaterCaustics.hlsl (its compile is covered by RockShaderTests)
            string terrainSource = System.IO.File.ReadAllText(System.IO.Path.Combine(Application.dataPath, "TerrainGen/Shaders/SandTerrain.shader"));
            StringAssert.Contains("Water/WaterCaustics.hlsl", terrainSource);
            // the caustics and the wetness in one call (85dff9b: one WaterWetness per terrain pixel)
            StringAssert.Contains("WaterApplyCausticsWet(", terrainSource);
        }

        static void AssertShaderCompiles(string name)
        {
            var shader = Shader.Find(name);
            Assert.That(shader, Is.Not.Null, name + " not found");
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, name + " has compile errors");
            foreach (var m in ShaderUtil.GetShaderMessages(shader))
                Assert.That(m.severity, Is.Not.EqualTo(UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error), name + ": " + m.message);
        }

        [Test]
        public void PresetEdit_ReappliesProperties()
        {
            var go = new GameObject("WaterSystemTest");
            var preset = ScriptableObject.CreateInstance<WaterPreset>();
            try
            {
                var ws = go.AddComponent<WaterSystem>();
                preset.absorption = new Vector3(0.1f, 0.2f, 0.3f);
                var d = Body(Vector3.zero, 0f, 5f); d.preset = preset;
                int id = ws.Register(d);
                ws.RefreshAllPropsForTest();
                Assert.That((Vector3)ws.PropsForTest(id).GetVector("_Absorption"), Is.EqualTo(new Vector3(0.1f, 0.2f, 0.3f)));

                preset.absorption = new Vector3(1.5f, 1.1f, 0.9f);
                preset.MarkChanged();   // what OnValidate does on an inspector edit
                ws.RefreshAllPropsForTest();
                Assert.That((Vector3)ws.PropsForTest(id).GetVector("_Absorption"), Is.EqualTo(new Vector3(1.5f, 1.1f, 0.9f)));
            }
            finally { Object.DestroyImmediate(go); Object.DestroyImmediate(preset); }
        }

        [Test]
        public void Underwater_ActiveOnlyInsideFootprintBelowLevel()
        {
            var go = new GameObject("WaterSystemTest");
            try
            {
                var ws = go.AddComponent<WaterSystem>();
                // a 4 x 4 m wet square (cells 1..4 of a 6 x 6 grid of 1 m cells) on the plane y = 10, centred on x = z = 0
                var f = new WaterFootprint
                {
                    centre = new Vector3(0f, 10f, 0f), up = Vector3.up, tangent = Vector3.right, bitangent = Vector3.forward,
                    cellSize = 1f, width = 6, height = 6, wet = new bool[36], origin = new Vector3(-3f, 10f, -3f),
                };
                for (int y = 1; y <= 4; y++)
                    for (int x = 1; x <= 4; x++) { f.wet[y * 6 + x] = true; f.wetCount++; }
                var d = Body(new Vector3(0f, 10f, 0f), 10f, 50f);   // the ellipse alone would contain everything below
                d.footprint = f;
                int id = ws.Register(d);

                Assert.That(ws.FindUnderwaterBody(new Vector3(0.5f, 9f, -0.5f)), Is.EqualTo(id), "inside, 1 m under");
                Assert.That(ws.FindUnderwaterBody(new Vector3(0.5f, 2f, -0.5f)), Is.EqualTo(id), "inside, 8 m under: any depth");
                Assert.That(ws.FindUnderwaterBody(new Vector3(0.5f, 10.5f, -0.5f)), Is.EqualTo(-1), "inside, above the level");
                Assert.That(ws.FindUnderwaterBody(new Vector3(2.5f, 9f, 0f)), Is.EqualTo(-1), "outside the footprint, under the level");
                Assert.That(ws.FindUnderwaterBody(new Vector3(0.5f, 10.05f, -0.5f), 0.1f), Is.EqualTo(id), "eye just above, within the near-plane margin");

                ws.PublishUnderwater(ws.FindUnderwaterBody(new Vector3(0.5f, 9f, -0.5f)));
                Assert.That(ws.UnderwaterBodyId, Is.EqualTo(id));
                Assert.That(Shader.GetGlobalFloat("_UnderwaterActive"), Is.EqualTo(1f));
                Assert.That(Shader.GetGlobalVector("_UnderwaterPlane"), Is.EqualTo(new Vector4(0f, 1f, 0f, 10f)));
                ws.PublishUnderwater(-1);
                Assert.That(Shader.GetGlobalFloat("_UnderwaterActive"), Is.EqualTo(0f));
            }
            finally { go.GetComponent<WaterSystem>().ReleaseResources(); Object.DestroyImmediate(go); }
        }

        [Test]
        public void ReflectionRequest_Reused()
        {
            var go = new GameObject("WaterSystemTest");
            var ws = go.AddComponent<WaterSystem>();
            try
            {
                ws.EnsureReflectionTarget(64, 32);
                object first = ws.ReflectionRequestForTest;
                Assert.That(first, Is.Not.Null);
                ws.EnsureReflectionTarget(64, 32);
                Assert.That(ws.ReflectionRequestForTest, Is.SameAs(first), "same size: same request");
                ws.EnsureReflectionTarget(128, 64);   // a resize recreates the texture, not the request
                Assert.That(ws.ReflectionRequestForTest, Is.SameAs(first), "resize: same request");
                Assert.That(ws.ReflectionRequestTargetsCurrentTexture, Is.True, "the request points at the new texture");
            }
            finally { ws.ReleaseResources(); Object.DestroyImmediate(go); }
        }
    
        // Caves Task 7: a body with darkness 1 (a cave lake) scatters no sky light, above or below its surface.
        [Test]
        public void CaveDarkness_RemovesTheSkyLight()
        {
            var go = new GameObject("WaterSystemTest");
            var ws = go.AddComponent<WaterSystem>();
            try
            {
                var lit = Body(Vector3.zero, 0f, 10f);
                var dark = Body(new Vector3(100f, -50f, 0f), -50f, 10f);
                dark.darkness = 1f;
                int a = ws.Register(lit), b = ws.Register(dark);
                ws.RefreshAllPropsForTest();
                Assert.That(ws.PropsForTest(a).GetFloat("_CaveDark"), Is.EqualTo(0f));
                Assert.That(ws.PropsForTest(b).GetFloat("_CaveDark"), Is.EqualTo(1f));
                Vector4 sa = ws.PropsForTest(a).GetVector("_ScatterColor"), sb = ws.PropsForTest(b).GetVector("_ScatterColor");
                Assert.That(new Vector3(sa.x, sa.y, sa.z).magnitude, Is.GreaterThan(0f), "open-sky scatter");
                Assert.That(new Vector3(sb.x, sb.y, sb.z).magnitude, Is.EqualTo(0f), "a dark body scatters no sky light");
                ws.PublishUnderwater(b);
                Vector4 u = Shader.GetGlobalVector("_UnderwaterScatter");
                Assert.That(new Vector3(u.x, u.y, u.z).magnitude, Is.EqualTo(0f), "the underwater fog of a dark body");
                ws.PublishUnderwater(-1);
            }
            finally { ws.ReleaseResources(); Object.DestroyImmediate(go); }
        }
}
}
