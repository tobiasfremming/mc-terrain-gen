using System;
using System.Security.Cryptography;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Terrain material stack plan, Task 2: the layer table and its texture
    // arrays (Editor/TerrainLayerBuilder, Editor/TerrainLayerProcedural).
    // Build() writes into Config/TerrainLayers -- the real assets, by design:
    // the builder must be idempotent and non-destructive on them.
    public class TerrainLayerBuilderTests
    {
        static readonly int LayerCount = Enum.GetValues(typeof(TerrainLayerId)).Length;

        static string AssetGuid(UnityEngine.Object o) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(o));

        static byte[] Hash(Texture2DArray a)
        {
            using (var sha = SHA256.Create())
            {
                for (int s = 0; s < a.depth; s++)
                    for (int m = 0; m < a.mipmapCount; m++)
                    {
                        byte[] b = a.GetPixelData<byte>(m, s).ToArray();
                        sha.TransformBlock(b, 0, b.Length, null, 0);
                    }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return sha.Hash;
            }
        }

        [Test]
        public void Build_ProducesArraysWithOneSlicePerLayer()
        {
            var t = TerrainLayerBuilder.Build();
            Assert.AreEqual(LayerCount, t.layers.Length);
            Assert.AreEqual(7, LayerCount, "the plan's seven layers");
            Assert.IsNotNull(t.albedoArray); Assert.IsNotNull(t.normalArray);
            Assert.AreEqual(LayerCount, t.albedoArray.depth);
            Assert.AreEqual(LayerCount, t.normalArray.depth);
            Assert.AreEqual(TextureFormat.BC7, t.albedoArray.format);
            Assert.AreEqual(TextureFormat.BC5, t.normalArray.format);
            Assert.AreEqual(TerrainLayerBuilder.Resolution, t.albedoArray.width);
            Assert.AreEqual(TerrainLayerBuilder.Resolution, t.normalArray.width);
            Assert.Greater(t.albedoArray.mipmapCount, 1);
            Assert.Greater(t.normalArray.mipmapCount, 1);
            Assert.AreEqual(TextureWrapMode.Repeat, t.albedoArray.wrapMode);
            for (int i = 0; i < t.layers.Length; i++)
            {
                Assert.AreEqual(i, (int)t.layers[i].id, "row order = slice order");
                Assert.IsNotEmpty(t.layers[i].provider, t.layers[i].id + ": source record");
                Assert.IsNotEmpty(t.layers[i].license, t.layers[i].id + ": licence record");
            }
            Assert.AreEqual(TerrainLayerBuilder.ProviderProject, t.Get(TerrainLayerId.Sandstone).provider, "Sandstone from Textures/Rock*");
            Assert.AreEqual("ambientCG", t.Get(TerrainLayerId.Scree).provider, "Scree from the CC0 import (Textures/Pebble* is not seamless)");
        }

        // 2026-12-18 T4: the "grid" on flat mountain ground was Scree's project
        // texture (Textures/PebbleAlbedo.png): its wrap seam stepped 0.148 in
        // luminance against 0.056 inside, so every tile edge drew a line. Every
        // source the builder takes must wrap like its own interior.
        [Test]
        public void EveryLayerSource_TilesSeamlessly()
        {
            int res = TerrainLayerBuilder.Resolution; // the bytes as built: no resampling to blur a seam
            foreach (TerrainLayerId id in TerrainLayerBuilder.Ids)
            {
                Color32[] px = TerrainLayerBuilder.SourceFor(id, res).albedoHeight;
                float L(int x, int y) { Color32 c = px[y * res + x]; return (0.299f * c.r + 0.587f * c.g + 0.114f * c.b) / 255f; }
                double seam = 0, inner = 0;
                for (int i = 0; i < res; i++)
                {
                    seam += Math.Abs(L(0, i) - L(res - 1, i)) + Math.Abs(L(i, 0) - L(i, res - 1));
                    inner += Math.Abs(L(res / 2, i) - L(res / 2 - 1, i)) + Math.Abs(L(i, res / 2) - L(i, res / 2 - 1));
                }
                seam /= 2 * res; inner /= 2 * res;
                Debug.Log($"[TerrainLayerBuilderTests] {id}: wrap seam step {seam:F4}, interior step {inner:F4}");
                Assert.LessOrEqual(seam, inner * 1.6 + 0.004, id + ": the texture's wrap seam stands out (a grid at every tile edge)");
            }
        }

        [Test]
        public void Build_IsIdempotent()
        {
            var t1 = TerrainLayerBuilder.Build();
            string g1 = AssetGuid(t1.albedoArray), gn1 = AssetGuid(t1.normalArray), gt1 = AssetGuid(t1);
            byte[] h1 = Hash(t1.albedoArray), hn1 = Hash(t1.normalArray);
            var t2 = TerrainLayerBuilder.Build();
            Assert.AreEqual(gt1, AssetGuid(t2), "table GUID");
            Assert.AreEqual(g1, AssetGuid(t2.albedoArray), "albedo array GUID");
            Assert.AreEqual(gn1, AssetGuid(t2.normalArray), "normal array GUID");
            CollectionAssert.AreEqual(h1, Hash(t2.albedoArray), "albedo bytes");
            CollectionAssert.AreEqual(hn1, Hash(t2.normalArray), "normal bytes");
        }

        [Test]
        public void Rebuild_KeepsUserTuning()
        {
            var t = TerrainLayerBuilder.Build();
            var granite = t.Get(TerrainLayerId.Granite);
            float oldRough = granite.roughness, oldFar = t.farMultiplier;
            Color oldTint = granite.tint;
            try
            {
                granite.roughness = 0.42f;
                granite.tint = new Color(0.9f, 0.8f, 0.7f, 1f);
                t.farMultiplier = 7.5f;
                EditorUtility.SetDirty(t);
                AssetDatabase.SaveAssets();

                t = TerrainLayerBuilder.Build();
                Assert.AreEqual(0.42f, t.Get(TerrainLayerId.Granite).roughness);
                Assert.AreEqual(new Color(0.9f, 0.8f, 0.7f, 1f), t.Get(TerrainLayerId.Granite).tint);
                Assert.AreEqual(7.5f, t.farMultiplier);
            }
            finally
            {
                // restore by editing the values back, never by deleting the asset
                t = AssetDatabase.LoadAssetAtPath<TerrainLayerTable>(TerrainLayerBuilder.TablePath);
                t.Get(TerrainLayerId.Granite).roughness = oldRough;
                t.Get(TerrainLayerId.Granite).tint = oldTint;
                t.farMultiplier = oldFar;
                EditorUtility.SetDirty(t);
                AssetDatabase.SaveAssets();
            }
        }

        // ---- imported CC0 sources (Task 3) ----

        // Moves Textures/TerrainLayers/Sources aside (outside Assets) for the
        // duration and puts it back on Dispose. The builder reads the files
        // through the file system, so no AssetDatabase refresh is involved.
        sealed class SourcesMovedAside : IDisposable
        {
            readonly string _from, _to;
            public SourcesMovedAside()
            {
                _from = System.IO.Path.GetFullPath(TerrainLayerBuilder.SourcesFolder);
                _to = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TerrainLayerSources_" + Guid.NewGuid().ToString("N"));
                if (System.IO.Directory.Exists(_from)) System.IO.Directory.Move(_from, _to);
            }
            public void Dispose()
            {
                if (System.IO.Directory.Exists(_to)) System.IO.Directory.Move(_to, _from);
            }
        }

        [Test]
        public void MissingSources_FallBackToProcedural()
        {
            try
            {
                using (new SourcesMovedAside())
                {
                    var t = TerrainLayerBuilder.Build();
                    Assert.AreEqual(TerrainLayerBuilder.ProviderProcedural, t.Get(TerrainLayerId.Granite).provider);
                    Assert.AreEqual(TerrainLayerBuilder.ProviderProject, t.Get(TerrainLayerId.Sandstone).provider);
                    Assert.AreEqual(LayerCount, t.albedoArray.depth);
                    Assert.AreEqual(LayerCount, t.normalArray.depth);
                }
            }
            finally
            {
                TerrainLayerBuilder.Build(); // leave the assets built from the real sources
            }
        }

        [Test]
        public void EveryImportedLayer_RecordsLicence()
        {
            var t = TerrainLayerBuilder.Build();
            foreach (var l in t.layers)
            {
                if (l.provider == TerrainLayerBuilder.ProviderProcedural || l.provider == TerrainLayerBuilder.ProviderProject) continue;
                Assert.IsNotEmpty(l.assetId, l.id + ": asset id");
                StringAssert.StartsWith("https://", l.url, l.id + ": url");
                Assert.AreEqual("CC0 1.0", l.license, l.id + " must be CC0");
            }
        }

        [Test]
        public void Manifest_EntriesNameKnownLayers()
        {
            Assert.IsTrue(System.IO.File.Exists(System.IO.Path.GetFullPath(TerrainLayerBuilder.ManifestPath)), TerrainLayerBuilder.ManifestPath);
            var m = TerrainLayerBuilder.ReadManifest();
            var seen = new System.Collections.Generic.HashSet<TerrainLayerId>();
            foreach (var e in m.layers)
            {
                Assert.IsNotNull(e, "null manifest entry");
                Assert.IsTrue(Enum.TryParse(e.layer, false, out TerrainLayerId id) && Enum.IsDefined(typeof(TerrainLayerId), id), $"unknown layer '{e.layer}'");
                Assert.IsTrue(seen.Add(id), $"duplicate entry for {id}");
                Assert.AreEqual("CC0 1.0", e.license, id + " must be CC0");
                StringAssert.StartsWith("https://", e.url, id + ": url");
                Assert.IsNotEmpty(e.assetId, id + ": asset id");
                Assert.IsNotNull(e.files, id + ": files");
                Assert.IsNotEmpty(e.files.albedo, id + ": albedo file");
                Assert.IsNotEmpty(e.files.normal, id + ": normal file");
                Assert.That(e.files.normalConvention == "OpenGL" || e.files.normalConvention == "DirectX", id + ": normalConvention OpenGL or DirectX");
            }
        }

        // ---- procedural generator ----

        static Color32[] Gen(TerrainLayerId id, int res, out Color32[] normal)
        {
            var a = new Color32[res * res];
            normal = new Color32[res * res];
            TerrainLayerProcedural.Generate(id, res, TerrainLayerBuilder.Seed + (int)id * 101, a, normal);
            return a;
        }

        static float Lum(Color32 c) => (0.299f * c.r + 0.587f * c.g + 0.114f * c.b) / 255f;

        // Mean |luminance step| across the wrap seam (column res-1 -> 0, row
        // res-1 -> 0) and between interior neighbours. A tiling texture's seam
        // is no rougher than its interior.
        static void SeamAndInterior(Color32[] px, int res, out float seam, out float interior)
        {
            double s = 0, inn = 0;
            int ns = 0, ni = 0;
            for (int i = 0; i < res; i++)
            {
                s += Mathf.Abs(Lum(px[i * res + res - 1]) - Lum(px[i * res])); ns++;          // across x wrap
                s += Mathf.Abs(Lum(px[(res - 1) * res + i]) - Lum(px[i])); ns++;              // across y wrap
                for (int j = 0; j + 1 < res; j++)
                {
                    inn += Mathf.Abs(Lum(px[i * res + j + 1]) - Lum(px[i * res + j])); ni++;
                    inn += Mathf.Abs(Lum(px[(j + 1) * res + i]) - Lum(px[j * res + i])); ni++;
                }
            }
            seam = (float)(s / ns);
            interior = (float)(inn / ni);
        }

        [Test]
        public void Procedural_IsDeterministicAndSeamless()
        {
            const int res = 64;
            foreach (TerrainLayerId id in Enum.GetValues(typeof(TerrainLayerId)))
            {
                Color32[] a = Gen(id, res, out Color32[] na), b = Gen(id, res, out Color32[] nb);
                CollectionAssert.AreEqual(a, b, id + ": albedo/height not deterministic");
                CollectionAssert.AreEqual(na, nb, id + ": normal not deterministic");
                SeamAndInterior(a, res, out float seam, out float interior);
                Debug.Log($"[TerrainLayerBuilderTests] {id}: seam step {seam:F4}, interior step {interior:F4}");
                Assert.LessOrEqual(seam, Mathf.Max(0.08f, 1.5f * interior + 0.01f), id + ": left/right and top/bottom edges must continue");
                foreach (Color32 n in na)
                    Assert.Greater(n.b, 127, id + ": normal z must point out of the surface");
            }
        }
    }
}
