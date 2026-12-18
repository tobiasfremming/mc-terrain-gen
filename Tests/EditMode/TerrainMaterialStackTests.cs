using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Terrain material stack plan, Task 4: TerrainMaterialStack publishes the
    // layer arrays and table, per-biome layer sets and climate, the climate
    // settings and the UV origin as shader globals. Run the menu
    // Marching Cubes/Build/Terrain Layers first (it builds the table and
    // assigns it to Config/BiomeWorld.asset).
    public class TerrainMaterialStackTests
    {
        const string kWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";

        static BiomeDensityField LoadWorld()
        {
            var w = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorld);
            Assert.IsNotNull(w, kWorld);
            return w;
        }

        // leave the globals as the real world publishes them
        [TearDown]
        public void Republish() => TerrainMaterialStack.Publish(LoadWorld(), null);

        [Test]
        public void Publish_BindsArraysAndTable()
        {
            var w = LoadWorld();
            Assert.IsNotNull(w.layerTable, "BiomeWorld has no layer table: run Marching Cubes/Build/Terrain Layers");
            TerrainMaterialStack.Publish(w, null);
            // the same ASSET, not the same managed wrapper: Unity can hand back a
            // different C# object for the same native texture after a re-import
            AssertSameAsset(w.layerTable.albedoArray, Shader.GetGlobalTexture("_TerrainAlbedoArray"));
            AssertSameAsset(w.layerTable.normalArray, Shader.GetGlobalTexture("_TerrainNormalArray"));
            var a = Shader.GetGlobalVectorArray("_TerrainLayerA");
            var granite = w.layerTable.Get(TerrainLayerId.Granite);
            Assert.AreEqual(1f / granite.tileMetres, a[(int)TerrainLayerId.Granite].x, 1e-6f);
            Assert.AreEqual(granite.roughness, a[(int)TerrainLayerId.Granite].y, 1e-6f);
            Vector4 macro = Shader.GetGlobalVector("_TerrainLayerMacro");
            Assert.AreEqual(w.layerTable.layers.Length, (int)macro.z);
            Assert.AreEqual((int)TerrainLayerId.Snow, (int)macro.w);
        }

        static void AssertSameAsset(Texture expected, Texture actual)
        {
            Assert.IsNotNull(expected, "the table has no array");
            Assert.IsNotNull(actual, "no global bound");
            string pe = AssetDatabase.GetAssetPath(expected), pa = AssetDatabase.GetAssetPath(actual);
            Assert.IsNotEmpty(pe, expected.name + " is not an asset");
            Assert.AreEqual(pe, pa, "the published global is not the table's array asset");
            Assert.AreEqual(expected.GetInstanceID(), actual.GetInstanceID(), "same path, different native object");
        }

        [Test]
        public void MissingArrays_BindFallbackArray()
        {
            var w = Object.Instantiate(LoadWorld());
            try
            {
                w.layerTable = null;
                TerrainMaterialStack.Publish(w, null);
                var alb = Shader.GetGlobalTexture("_TerrainAlbedoArray") as Texture2DArray;
                var nrm = Shader.GetGlobalTexture("_TerrainNormalArray") as Texture2DArray;
                Assert.IsNotNull(alb); Assert.IsNotNull(nrm);
                Assert.AreEqual(1, alb.depth); Assert.AreEqual(1, nrm.depth);
                Assert.AreEqual(1f, Shader.GetGlobalVector("_TerrainLayerMacro").z);
                foreach (Vector4 l in Shader.GetGlobalVectorArray("_BiomeShadeLayers"))
                    Assert.AreEqual(Vector3.zero, (Vector3)l);
            }
            finally { Object.DestroyImmediate(w); }
        }

        [Test]
        public void Publish_NullAndDefaultSlots_InRange()
        {
            var src = LoadWorld();
            var desert = src.biomes.First(b => b != null && b.surfaceStyle == Biome.SurfaceStyle.Sand);
            var mountain = src.biomes.First(b => b != null && b.surfaceStyle == Biome.SurfaceStyle.Mountain);
            var w = Object.Instantiate(src);
            try
            {
                w.biomes = new[] { desert, null, mountain };
                TerrainMaterialStack.Publish(w, null);
                int count = (int)Shader.GetGlobalVector("_TerrainLayerMacro").z;
                Assert.GreaterOrEqual(count, 1);
                var layers = Shader.GetGlobalVectorArray("_BiomeShadeLayers");
                var climate = Shader.GetGlobalVectorArray("_BiomeShadeClimate");
                for (int i = 0; i < TerrainMaterialStack.MaxBiomes; i++)
                {
                    for (int k = 0; k < 3; k++)
                        Assert.That(layers[i][k] >= 0f && layers[i][k] <= count - 1 && layers[i][k] == Mathf.Round(layers[i][k]),
                                    $"slot {i} layer index {k} = {layers[i][k]} out of [0, {count - 1}]");
                    for (int k = 0; k < 4; k++)
                        Assert.IsFalse(float.IsNaN(climate[i][k]) || float.IsInfinity(climate[i][k]), $"slot {i} climate {k}");
                }
                Vector4 c = Shader.GetGlobalVector("_TerrainClimate");
                for (int k = 0; k < 4; k++) Assert.IsFalse(float.IsNaN(c[k]) || float.IsInfinity(c[k]));
            }
            finally { Object.DestroyImmediate(w); }
        }

        [Test]
        public void MountainFreezingAltitude_MatchesSnowLine()
        {
            var w = LoadWorld();
            var m = w.biomes.First(b => b != null && b.surfaceStyle == Biome.SurfaceStyle.Mountain);
            var ero = (ErodedHeightField)m.terrain;
            Assert.AreEqual(ero.baseHeight + ero.snowLine - w.edgeHeight, TerrainClimate.FreezingAltitude(m.climate, w.climate), 1f);
        }

        [Test]
        public void UVOrigin_SnapsToMultiples()
        {
            Assert.AreEqual(Vector3.zero, TerrainMaterialStack.SnapOrigin(new Vector3(4000f, -4000f, 100f)));
            Assert.AreEqual(new Vector3(0f, 98304f, 8192f), TerrainMaterialStack.SnapOrigin(new Vector3(10f, 100000f, 12000f)));
        }

        // The origin-relative uv (CPU mirror of MC_OriginUV) equals the absolute
        // uv (double precision) modulo whole tiles, for the plain and the detile
        // (rotation * 1.37 + offset) transforms, on all three projections, at a
        // point ~100 km out where the origin snaps to 98304 m.
        [Test]
        public void UVOrigin_AffineUVsContinuousAcrossSnap()
        {
            var p = new Vector3(8191.7f, 100003.2f, 5.0f);
            const float invS = 1f / 3.5f;
            Vector3 o3 = TerrainMaterialStack.SnapOrigin(p);
            foreach (bool detile in new[] { false, true })
                foreach (int proj in new[] { 0, 1, 2 })
                {
                    Vector2 P = TerrainMaterialStack.Projection(p, proj), O = TerrainMaterialStack.Projection(o3, proj);
                    Vector2 uv = TerrainMaterialStack.OriginUV(P, O, invS, detile);
                    double x = P.x * (double)invS, y = P.y * (double)invS;
                    if (detile)
                    {
                        double rx = (TerrainMaterialStack.DetileC * x - TerrainMaterialStack.DetileS * y) * TerrainMaterialStack.DetileScale + TerrainMaterialStack.DetileOffX;
                        double ry = (TerrainMaterialStack.DetileS * x + TerrainMaterialStack.DetileC * y) * TerrainMaterialStack.DetileScale + TerrainMaterialStack.DetileOffY;
                        x = rx; y = ry;
                    }
                    double dx = uv.x - x, dy = uv.y - y;
                    Assert.LessOrEqual(System.Math.Abs(dx - System.Math.Round(dx)), 1e-3, $"detile {detile}, projection {proj}: u off the tile lattice by {dx}");
                    Assert.LessOrEqual(System.Math.Abs(dy - System.Math.Round(dy)), 1e-3, $"detile {detile}, projection {proj}: v off the tile lattice by {dy}");
                }
        }
    }
}
