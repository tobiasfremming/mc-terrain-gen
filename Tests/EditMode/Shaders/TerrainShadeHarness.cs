using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Offscreen shading harness for SandTerrain.shader (terrain material stack
    // plan, Task 1): renders small quads with the terrain material's ForwardLit
    // pass into a float target and reads the linear colour back, with every
    // input pinned -- one-biome world globals, a fixed main light, a fixed
    // ambient probe, no shadows, no fog, no water. Used by the desert golden,
    // the style sanity tests and every later task of the plan.

    public struct ShadeProbe
    {
        public Vector3 position;
        public Vector3 normal;
        public float ridge;   // vertex colour R
        public float ao;      // vertex colour A (baked AO)
        public Vector3 view;  // direction from the probe toward the camera; zero = along the normal (head-on)
    }

    // One biome slot, published as the _BiomeSel*/_BiomeShade* globals of a
    // one-biome flat world. flat/steep are LINEAR (as MCChunkManager publishes
    // them); lines and shadeA are the published _BiomeShadeLines/_BiomeShadeA.
    public sealed class ShadeWorld
    {
        public int style;
        public Color flat, steep;
        public Vector4 lines, shadeA;
        public string source;
        public Biome biome;                          // published through TerrainMaterialStack too
        public Vector3 uvOrigin;                     // _TerrainUVOrigin (material stack Task 5)
        public Texture2DArray albedoOverride, normalOverride; // replace the published layer arrays
        public Action setupGlobals;                  // extra globals (e.g. a water body), after everything else; restored

        const string kConfig = "Assets/TerrainGen/Config";

        public static ShadeWorld Desert()
        {
            var b = AssetDatabase.LoadAssetAtPath<Biome>(kConfig + "/DesertBiome.asset");
            Assert.IsNotNull(b, kConfig + "/DesertBiome.asset");
            return FromBiome(b);
        }

        // Through the real publisher (MCChunkManager.PublishBiomeShadingGlobals)
        // on a one-biome world, read back: the same colours and lines a world
        // holding this biome would shade with.
        public static ShadeWorld FromBiome(Biome b)
        {
            Assert.IsNotNull(b, "biome");
            var world = ScriptableObject.CreateInstance<BiomeDensityField>();
            var saved = TerrainShadeHarness.GlobalState.Capture();
            try
            {
                world.biomes = new[] { b };
                MCChunkManager.PublishBiomeShadingGlobals(world, null);
                var s = new ShadeWorld
                {
                    shadeA = Shader.GetGlobalVectorArray("_BiomeShadeA")[0],
                    flat = (Color)Shader.GetGlobalVectorArray("_BiomeShadeFlat")[0],
                    steep = (Color)Shader.GetGlobalVectorArray("_BiomeShadeSteep")[0],
                    lines = Shader.GetGlobalVectorArray("_BiomeShadeLines")[0],
                    source = b.name,
                    biome = b,
                };
                s.style = Mathf.RoundToInt(s.shadeA.x);
                return s;
            }
            finally
            {
                saved.Restore();
                UnityEngine.Object.DestroyImmediate(world);
            }
        }

        // The first Config/*Biome.asset (by path) with that surface style.
        public static ShadeWorld ForStyle(int style)
        {
            var paths = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Biome", new[] { kConfig }))
                paths.Add(AssetDatabase.GUIDToAssetPath(guid));
            paths.Sort(StringComparer.Ordinal);
            foreach (string p in paths)
            {
                var b = AssetDatabase.LoadAssetAtPath<Biome>(p);
                if (b != null && (int)b.surfaceStyle == style) return FromBiome(b);
            }
            Assert.Fail($"no Biome asset under {kConfig} with surfaceStyle {style}");
            return null;
        }
    }

    public static class TerrainShadeHarness
    {
        public const int Tile = 16;               // pixels per probe tile (square)
        public const float QuadSize = 4f;         // metres
        public static readonly Vector3 LightDirection = new Vector3(0.4f, 0.8f, 0.45f).normalized;
        public const string MaterialPath = "Assets/TerrainGen/Materials/SandTerrain.mat";

        public static Material TerrainMaterial()
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            Assert.IsNotNull(m, MaterialPath);
            return m;
        }

        public static void RequireGpu()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("no graphics device (batch mode -nographics)");
        }

        // 8 normals 0, 15, 25, 33, 45, 60, 75, 90 degrees from up at mixed
        // azimuths (golden angle); positions spread over x, z in [-3000, 3000]
        // and heights 0..280 m (so height-line styles see more than one band).
        public static ShadeProbe[] StandardProbes()
        {
            float[] tilt = { 0f, 15f, 25f, 33f, 45f, 60f, 75f, 90f };
            var probes = new ShadeProbe[tilt.Length];
            for (int k = 0; k < tilt.Length; k++)
            {
                float t = tilt[k] * Mathf.Deg2Rad, az = k * 137.5f * Mathf.Deg2Rad;
                var n = new Vector3(Mathf.Sin(t) * Mathf.Cos(az), Mathf.Cos(t), Mathf.Sin(t) * Mathf.Sin(az)).normalized;
                probes[k] = new ShadeProbe
                {
                    position = new Vector3(-3000f + k * (6000f / 7f), k * 40f, 3000f - ((k * 3) % 8) * (6000f / 7f)),
                    normal = n,
                    ridge = 0f,
                    ao = 1f - 0.1f * (k % 3),
                };
            }
            return probes;
        }

        // Renders each probe as a QuadSize quad seen head-on from cameraDistance
        // into an ARGBFloat target; returns linear RGB, probes.Length * Tile *
        // Tile pixels, probe-major (row-major inside a tile). Saves and restores
        // every global and RenderSettings value it sets. The material is
        // copied, never modified.
        public static Color[] Render(Material terrainMat, ShadeWorld world, ShadeProbe[] probes, float cameraDistance)
            => Render(terrainMat, world, probes, cameraDistance, Color.white, null);

        // lightColor: the main light (white by default). configure: edits the
        // material COPY before drawing (tests that need e.g. _BackfaceDarken).
        public static Color[] Render(Material terrainMat, ShadeWorld world, ShadeProbe[] probes, float cameraDistance,
                                     Color lightColor, Action<Material> configure)
        {
            RequireGpu();
            Assert.IsNotNull(terrainMat, "terrain material");
            Assert.IsNotNull(world, "shade world");
            int count = probes.Length, W = count * Tile, H = Tile;

            var mat = new Material(terrainMat) { hideFlags = HideFlags.HideAndDontSave };
            configure?.Invoke(mat);
            int pass = mat.FindPass("ForwardLit");
            Assert.GreaterOrEqual(pass, 0, "ForwardLit pass not found");

            var saved = GlobalState.Capture();
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "TerrainShadeHarness" };
            var tex = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
            var meshes = new List<Mesh>();
            var cmd = new CommandBuffer { name = "TerrainShadeHarness" };
            // The caves' lantern (CaveLight.hlsl) runs under _CLUSTER_LIGHT_LOOP (Forward+):
            // keep it off for the draws so the result does not depend on whatever lights
            // the last camera render left in the cluster buffers; restored below.
            bool clusterWasOn = Shader.IsKeywordEnabled("_CLUSTER_LIGHT_LOOP");
            try
            {
                rt.Create();
                PublishWorld(world);
                PublishMaterialStack(world, mat);
                Shader.SetGlobalVector("_MainLightPosition", new Vector4(LightDirection.x, LightDirection.y, LightDirection.z, 0f));
                Shader.SetGlobalVector("_MainLightColor", (Vector4)lightColor);
                Shader.SetGlobalFloat("_WaterCount", 0f);
                var sh = new SphericalHarmonicsL2();
                sh.AddAmbientLight(new Color(0.3f, 0.3f, 0.3f));
                RenderSettings.ambientProbe = sh;
                // Belt and braces: a raw command-buffer draw may or may not get
                // the ambient probe in its per-draw SH; set the same L0 term as
                // globals too (L1/L2 zero).
                Shader.SetGlobalVector("unity_SHAr", new Vector4(0f, 0f, 0f, sh[0, 0]));
                Shader.SetGlobalVector("unity_SHAg", new Vector4(0f, 0f, 0f, sh[1, 0]));
                Shader.SetGlobalVector("unity_SHAb", new Vector4(0f, 0f, 0f, sh[2, 0]));
                Shader.SetGlobalVector("unity_SHBr", Vector4.zero);
                Shader.SetGlobalVector("unity_SHBg", Vector4.zero);
                Shader.SetGlobalVector("unity_SHBb", Vector4.zero);
                Shader.SetGlobalVector("unity_SHC", Vector4.zero);
                world.setupGlobals?.Invoke();

                cmd.SetRenderTarget(rt);
                cmd.ClearRenderTarget(true, true, Color.clear);
                cmd.DisableShaderKeyword("_CLUSTER_LIGHT_LOOP");
                float d = Mathf.Max(0.1f, cameraDistance);
                float fov = 2f * Mathf.Atan(0.5f * QuadSize / d) * Mathf.Rad2Deg;
                Matrix4x4 proj = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(fov, 1f, d * 0.5f, d * 2f), false);
                for (int p = 0; p < count; p++)
                {
                    ShadeProbe pr = probes[p];
                    Vector3 n = pr.normal.sqrMagnitude > 1e-8f ? pr.normal.normalized : Vector3.up;
                    Mesh quad = Quad(pr.ridge, pr.ao);
                    meshes.Add(quad);
                    Vector3 vd = pr.view.sqrMagnitude > 1e-8f ? pr.view.normalized : n;
                    Vector3 camPos = pr.position + vd * d;
                    Vector3 upHint = Mathf.Abs(vd.y) > 0.99f ? Vector3.forward : Vector3.up;
                    Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) *
                                     Matrix4x4.TRS(camPos, Quaternion.LookRotation(-vd, upHint), Vector3.one).inverse;
                    cmd.SetViewport(new Rect(p * Tile, 0, Tile, Tile));
                    cmd.SetViewProjectionMatrices(view, proj);
                    cmd.SetGlobalVector("_WorldSpaceCameraPos", camPos);
                    cmd.DrawMesh(quad, Matrix4x4.TRS(pr.position, Quaternion.FromToRotation(Vector3.forward, n), Vector3.one), mat, 0, pass);
                }
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;

                Color[] px = tex.GetPixels();
                var outPx = new Color[count * Tile * Tile];
                for (int p = 0; p < count; p++)
                    for (int y = 0; y < Tile; y++)
                        for (int x = 0; x < Tile; x++)
                            outPx[(p * Tile + y) * Tile + x] = px[y * W + p * Tile + x];
                return outPx;
            }
            finally
            {
                cmd.Release();
                if (clusterWasOn) Shader.EnableKeyword("_CLUSTER_LIGHT_LOOP");
                else Shader.DisableKeyword("_CLUSTER_LIGHT_LOOP");
                saved.Restore();
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(tex);
                UnityEngine.Object.DestroyImmediate(mat);
                foreach (var m in meshes) UnityEngine.Object.DestroyImmediate(m);
            }
        }

        // A QuadSize square in the local XY plane facing +Z, wound clockwise as
        // seen from +Z (Unity's front face), vertex colour (ridge, 0, 0, ao).
        static Mesh Quad(float ridge, float ao)
        {
            float h = 0.5f * QuadSize;
            var m = new Mesh { name = "TerrainShadeHarnessQuad", hideFlags = HideFlags.HideAndDontSave };
            m.vertices = new[] { new Vector3(-h, -h, 0f), new Vector3(-h, h, 0f), new Vector3(h, h, 0f), new Vector3(h, -h, 0f) };
            m.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward };
            var c = new Color(ridge, 0f, 0f, ao);
            m.colors = new[] { c, c, c, c };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            m.RecalculateBounds();
            return m;
        }

        // The material stack globals for a one-biome world holding the
        // ShadeWorld's biome, with the Config BiomeWorld's layer table and this
        // material (its _TexScale feeds the sand origin offsets), at
        // world.uvOrigin; then the optional array overrides.
        static void PublishMaterialStack(ShadeWorld w, Material mat)
        {
            var cfg = AssetDatabase.LoadAssetAtPath<BiomeDensityField>("Assets/TerrainGen/Config/BiomeWorld.asset");
            var tmp = ScriptableObject.CreateInstance<BiomeDensityField>();
            try
            {
                tmp.biomes = w.biome != null ? new[] { w.biome } : new Biome[0];
                tmp.layerTable = cfg != null ? cfg.layerTable : null;
                tmp.terrainMaterial = mat;
                if (cfg != null) tmp.climate = cfg.climate;
                TerrainMaterialStack.Publish(tmp, null);
                TerrainMaterialStack.SetUVOriginNow(w.uvOrigin);
            }
            finally { UnityEngine.Object.DestroyImmediate(tmp); }
            if (w.albedoOverride != null) Shader.SetGlobalTexture("_TerrainAlbedoArray", w.albedoOverride);
            if (w.normalOverride != null) Shader.SetGlobalTexture("_TerrainNormalArray", w.normalOverride);
        }

        // One-biome flat world: count 1 (weight 1 everywhere), no lab tiles.
        static void PublishWorld(ShadeWorld w)
        {
            int max = BiomeDensityField.MaxBiomes;
            Shader.SetGlobalVector("_BiomeSelParams", new Vector4(99f, 1000f, 150f, 1f));
            Shader.SetGlobalVector("_BiomeSelPlanet", Vector4.zero);
            Shader.SetGlobalVector("_BiomeSelFlags", Vector4.zero);
            Shader.SetGlobalVector("_BiomeSelBias0", new Vector4(0f, -10f, -10f, -10f));
            Shader.SetGlobalVector("_BiomeSelBias1", new Vector4(-10f, -10f, -10f, -10f));
            Shader.SetGlobalVector("_BiomeSelTiles", Vector4.zero);
            Shader.SetGlobalVector("_BiomeSelTiles0", new Vector4(-1f, -1f, -1f, -1f));
            Shader.SetGlobalVector("_BiomeSelTiles1", new Vector4(-1f, -1f, -1f, -1f));
            var a = new Vector4[max]; var flat = new Vector4[max]; var steep = new Vector4[max]; var lines = new Vector4[max];
            for (int i = 0; i < max; i++) a[i] = new Vector4(0f, 1f, 0f, 0f);
            a[0] = w.shadeA; flat[0] = w.flat; steep[0] = w.steep; lines[0] = w.lines;
            Shader.SetGlobalVectorArray("_BiomeShadeA", a);
            Shader.SetGlobalVectorArray("_BiomeShadeFlat", flat);
            Shader.SetGlobalVectorArray("_BiomeShadeSteep", steep);
            Shader.SetGlobalVectorArray("_BiomeShadeLines", lines);
        }

        // Every global and RenderSettings value the harness touches.
        public sealed class GlobalState
        {
            static readonly string[] kVectors =
            {
                "_BiomeSelParams", "_BiomeSelPlanet", "_BiomeSelFlags", "_BiomeSelBias0", "_BiomeSelBias1",
                "_BiomeSelTiles", "_BiomeSelTiles0", "_BiomeSelTiles1",
                "_MainLightPosition", "_MainLightColor", "_WorldSpaceCameraPos", "_TerrainUVOrigin",
                "_TerrainLayerFar", "_TerrainLayerMacro", "_TerrainClimate", "_TerrainClimateAxis",
                "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC",
            };
            static readonly string[] kArrays =
            {
                "_BiomeShadeA", "_BiomeShadeFlat", "_BiomeShadeSteep", "_BiomeShadeLines",
                "_TerrainLayerA", "_TerrainLayerB", "_TerrainLayerTint", "_BiomeShadeLayers", "_BiomeShadeClimate",
                "_TerrainLayerOriginUV", "_TerrainLayerHexCell", "_TerrainSandOriginUV",
            };
            static readonly string[] kTextures = { "_TerrainAlbedoArray", "_TerrainNormalArray" };
            static readonly string[] kWaterVectors = { "_WaterShoreParams", "_WaterCausticInfo2" };
            static readonly string[] kWaterArrays = { "_WaterCentres", "_WaterRadii", "_WaterUps" };
            float[] _waterLevels;
            readonly Dictionary<string, Texture> _textures = new Dictionary<string, Texture>();

            readonly Dictionary<string, Vector4> _vectors = new Dictionary<string, Vector4>();
            readonly Dictionary<string, Vector4[]> _arrays = new Dictionary<string, Vector4[]>();
            float _waterCount;
            SphericalHarmonicsL2 _ambient;

            public static GlobalState Capture()
            {
                var s = new GlobalState();
                foreach (string v in kVectors) s._vectors[v] = Shader.GetGlobalVector(v);
                foreach (string a in kArrays) s._arrays[a] = Shader.GetGlobalVectorArray(a);
                foreach (string t in kTextures) s._textures[t] = Shader.GetGlobalTexture(t);
                foreach (string v in kWaterVectors) s._vectors[v] = Shader.GetGlobalVector(v);
                foreach (string a in kWaterArrays) s._arrays[a] = Shader.GetGlobalVectorArray(a);
                s._waterLevels = Shader.GetGlobalFloatArray("_WaterLevels");
                s._waterCount = Shader.GetGlobalFloat("_WaterCount");
                s._ambient = RenderSettings.ambientProbe;
                return s;
            }

            public void Restore()
            {
                foreach (var kv in _vectors) Shader.SetGlobalVector(kv.Key, kv.Value);
                foreach (var kv in _arrays) if (kv.Value != null && kv.Value.Length > 0) Shader.SetGlobalVectorArray(kv.Key, kv.Value);
                foreach (var kv in _textures) if (kv.Value != null) Shader.SetGlobalTexture(kv.Key, kv.Value);
                if (_waterLevels != null && _waterLevels.Length > 0) Shader.SetGlobalFloatArray("_WaterLevels", _waterLevels);
                Shader.SetGlobalFloat("_WaterCount", _waterCount);
                RenderSettings.ambientProbe = _ambient;
            }
        }

        // ---- helpers shared by the tests ----

        public static float[] FlattenRgb(Color[] px)
        {
            var f = new float[px.Length * 3];
            for (int i = 0; i < px.Length; i++) { f[3 * i] = px[i].r; f[3 * i + 1] = px[i].g; f[3 * i + 2] = px[i].b; }
            return f;
        }

        public static float MaxAbsDiff(float[] a, float[] b, out int worst)
        {
            worst = -1;
            float m = 0f;
            for (int i = 0; i < Mathf.Min(a.Length, b.Length); i++)
            {
                float d = Mathf.Abs(a[i] - b[i]);
                if (!(d <= m)) { m = d; worst = i; } // NaN counts as the worst
            }
            return m;
        }

        public static float MeanLum(Color[] px)
        {
            double s = 0;
            foreach (var c in px) s += c.r + c.g + c.b;
            return (float)(s / Math.Max(1, px.Length) / 3.0);
        }

        // Unity project-relative asset path -> absolute file path.
        public static string FullPath(string assetPath) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
    }
}
