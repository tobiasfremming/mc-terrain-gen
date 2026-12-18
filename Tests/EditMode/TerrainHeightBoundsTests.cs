using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // R0 of the 2026-12-16 terrain research report (D1): TryGetHeightBounds
    // must be a TRUE band. The empty-chunk skip (DensityField.TryGetEmptySkip,
    // PlanetField's radial shell) trusts it, so a surface outside it is never
    // meshed -- MountainField's negative baseAmp once inverted its band
    // (minH > maxH), BiomeDensityField dropped it, and Mountain peaks and
    // valleys fell outside the world's band.
    //
    // Every Biome asset under Config: its terrain field's band must be ordered
    // and must hold the field over a 4 km grid. Heightfields are checked on
    // HeightAt directly; volume fields on their density, which must be solid
    // just below minH and air just above maxH in every column.
    public class TerrainHeightBoundsTests
    {
        const string kConfig = "Assets/TerrainGen/Config";
        const int N = 48;            // grid per side (heightfields)
        const int NVolume = 16;      // grid per side for volume fields (a grove builds plots per sample)
        const float Extent = 4000f;  // metres per side, centred on the origin
        const float Margin = 0.5f;   // metres outside the band the density is probed at

        // Fields whose band is knowingly not a true bound, with the reason.
        // AlienField (retired biome, only Config/Test/AlienWorld uses it): with
        // enableTunnel its tunnelReinforce term grows with the distance from
        // the tunnel path, so far from the path the field is solid well above
        // its band; the band is the clip that shapes that test scene, not a
        // sign bug. Making it honest (no band) would mesh kilometre-high walls.
        static readonly Dictionary<string, string> kKnownUnbounded = new Dictionary<string, string>
        {
            { "AlienField", "tunnel term unbounded away from the path; band is a deliberate clip" },
        };

        static List<(string biome, DensityField field)> BiomeFields()
        {
            var list = new List<(string, DensityField)>();
            var seen = new HashSet<DensityField>();
            foreach (string guid in AssetDatabase.FindAssets("t:Biome", new[] { kConfig }))
            {
                var b = AssetDatabase.LoadAssetAtPath<Biome>(AssetDatabase.GUIDToAssetPath(guid));
                if (b == null || b.terrain == null || !seen.Add(b.terrain)) continue;
                list.Add((b.name, b.terrain));
            }
            return list;
        }

        [Test]
        public void EveryBiomeField_BoundsContainItsSurface()
        {
            var fields = BiomeFields();
            Assert.Greater(fields.Count, 0, "no Biome assets under " + kConfig);
            bool sawMountain = false;
            var failures = new List<string>();
            foreach (var (biome, field) in fields)
            {
                if (!field.TryGetHeightBounds(out float lo, out float hi)) continue;
                if (field.name == "MountainField") sawMountain = true;
                if (!(lo <= hi)) { failures.Add($"{biome}/{field.name}: inverted band [{lo}, {hi}]"); continue; }
                if (kKnownUnbounded.TryGetValue(field.name, out string why))
                {
                    Debug.Log($"[TerrainHeightBoundsTests] {biome}/{field.name}: band [{lo:F1}, {hi:F1}] ordered; containment not checked ({why})");
                    continue;
                }

                float minSeen = float.MaxValue, maxSeen = float.MinValue;
                int bad = 0;
                string firstBad = null;
                bool height = field is HeightDensityField h2 && !h2.Has3D;
                int n = height ? N : NVolume;
                float step = Extent / (n - 1);
                for (int iz = 0; iz < n; iz++)
                    for (int ix = 0; ix < n; ix++)
                    {
                        float x = -0.5f * Extent + ix * step, z = -0.5f * Extent + iz * step;
                        if (height && field is HeightDensityField hf)
                        {
                            float h = hf.HeightAt(x, z, 0f);
                            minSeen = Mathf.Min(minSeen, h);
                            maxSeen = Mathf.Max(maxSeen, h);
                            if (h < lo || h > hi) { bad++; firstBad ??= $"h={h} at ({x}, {z})"; }
                        }
                        else
                        {
                            float below = field.Sample(new Vector3(x, lo - Margin, z), 0f);
                            float above = field.Sample(new Vector3(x, hi + Margin, z), 0f);
                            if (below < 0f || above > 0f) { bad++; firstBad ??= $"density below {below}, above {above} at ({x}, {z})"; }
                        }
                    }
                Debug.Log($"[TerrainHeightBoundsTests] {biome}/{field.name}: band [{lo:F1}, {hi:F1}]" +
                          (minSeen <= maxSeen ? $", heights seen [{minSeen:F1}, {maxSeen:F1}]" : ", volume field probed at the band edges"));
                if (bad > 0) failures.Add($"{biome}/{field.name}: {bad} of {(height ? N * N : NVolume * NVolume)} columns outside [{lo}, {hi}], first {firstBad}");
            }
            Assert.IsTrue(sawMountain, "MountainField was not among the biome fields under " + kConfig);
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        // The sign fix itself, independent of any asset: a negative amplitude
        // must give the same band as the positive one.
        [Test]
        public void ErodedField_NegativeBaseAmp_BandNotInverted()
        {
            var f = ScriptableObject.CreateInstance<ErodedHeightField>();
            try
            {
                f.baseAmp = 300f;
                Assert.IsTrue(f.TryGetHeightBounds(out float lo, out float hi));
                f.baseAmp = -300f;
                Assert.IsTrue(f.TryGetHeightBounds(out float nlo, out float nhi));
                Assert.LessOrEqual(nlo, nhi, "inverted band for a negative baseAmp");
                Assert.AreEqual(lo, nlo, 1e-3, "minH");
                Assert.AreEqual(hi, nhi, 1e-3, "maxH");
            }
            finally { Object.DestroyImmediate(f); }
        }
    }
}
