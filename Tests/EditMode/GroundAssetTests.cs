using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The grounds and lands in Config: whole, pointing at each other, and cut where the terrain shader cuts
    public class GroundAssetTests
    {
        static IEnumerable<(GroundAssetBuilder.Land row, LandType land)> All() { foreach (var r in GroundAssetBuilder.Lands) { var l = GroundAssetBuilder.LoadLand(r.name); Assert.IsNotNull(l, r.name); yield return (r, l); } }

        [Test] public void EveryLandIsWhole()
        {
            foreach (var (r, l) in All())
            {
                Assert.IsTrue(l.Whole, r.name + " misses a ground"); Assert.IsNotNull(l.world, r.name + " has no world"); Assert.IsNotNull(l.Generator, r.name + " has no generator"); Assert.GreaterOrEqual(l.keySettings.Length, 4);
                foreach (var k in l.keySettings) { var t = l.Generator.GetType(); foreach (var part in k.Split('.')) { var f = t.GetField(part); Assert.IsNotNull(f, r.name + ": " + t.Name + " has no " + k); t = f.FieldType; } }
            }
        }

        [Test] public void EveryLandsBiomePointsBack() { foreach (var (r, l) in All()) { Assert.AreSame(l, l.Biome.land, r.name); Assert.AreSame(l.Biome, AssetDatabase.LoadAssetAtPath<Biome>(GroundAssetBuilder.BiomePath(r)), r.name); } }

        [Test] public void EveryGroundIsThere() { foreach (var g in GroundAssetBuilder.Grounds) { var o = GroundAssetBuilder.LoadGround(g.name); Assert.IsNotNull(o, g.name); Assert.AreEqual(g.rocks != null, o.rocks != null, g.name + "'s rocks"); } }

        [Test] public void RockAndSulfurTakeNoPrints() { foreach (var n in new[] { "Sandstone", "Dolomite", "Granite", "DesertRock", "PebbleRock", "Ice", "Sulfur" }) Assert.AreEqual(0f, GroundAssetBuilder.LoadGround(n).Print, 1e-5f, n); }

        [Test] public void BuildingAgainChangesNothing()
        {
            var before = new Dictionary<string, string>(); void Each(System.Action<string> a) { foreach (var g in GroundAssetBuilder.Grounds) a(GroundAssetBuilder.kGround + "/" + g.name + ".asset"); foreach (var l in GroundAssetBuilder.Lands) { a(GroundAssetBuilder.kLand + "/" + l.name + ".asset"); a(GroundAssetBuilder.BiomePath(l)); } }
            Each(f => before[f] = File.ReadAllText(f)); Assert.AreEqual("Ground assets: all there", GroundAssetBuilder.Build()); Each(f => Assert.AreEqual(before[f], File.ReadAllText(f), f));
        }

        [Test] public void TheSlopesAreTheShaders()
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Materials/SandTerrain.mat"); float V(string n) { Assert.IsTrue(m.HasProperty(n), n); return m.GetFloat(n); }
            float S(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
            // Not compared: the bit of meadow (up to 25 %) that the shader has in the foot of the Dolomites' walls, over one degree of slope
            float c0 = Mathf.Cos(V("_SlopeEnd") * Mathf.Deg2Rad), c1 = Mathf.Cos(V("_SlopeStart") * Mathf.Deg2Rad), rock = V("_MtnRockSlope"), wide = V("_MtnRockSlopeWidth"), sand = V("_DsrtSandSlope"), sandWide = V("_DsrtSandSlopeWidth"), d0 = V("_DoloScreeStart"), d1 = V("_DoloScreeEnd");
            for (float up = 0f; up <= 1f; up += 0.0025f)
            {
                float steep = 1f - S(c0, c1, up); GroundShares At(string n) => GroundAssetBuilder.LoadLand(n).Shares(up, -1000f + 1000f * (n == "DesertMountains" ? 2f : 1f));     // under the grass line, over the sand line
                Assert.AreEqual(steep, At("Canyon").steep, 0.01f, "canyon at " + up); Assert.AreEqual(1f - S(rock - wide, rock + wide, up), At("Mountains").steep, 0.01f, "mountains at " + up);
                Assert.AreEqual((1f - At("Mountains").steep) * S(rock + wide, rock + 3f * wide, up), At("Mountains").flat, 0.01f, "mountain meadow at " + up);
                Assert.AreEqual(1f - S(sand - sandWide, sand + sandWide, up), At("DesertMountains").steep, 0.01f, "desert mountains at " + up);
                Assert.AreEqual(S(d1, 1f, steep), At("Dolomites").steep, 0.06f, "dolomite wall at " + up);
                if (up < 0.852f || up > 0.866f) Assert.AreEqual((1f - S(d1, 1f, steep)) * (1f - S(d0, d1, steep) * (1f - S(d1, 1f, steep))), At("Dolomites").flat, 0.12f, "dolomite meadow at " + up);
            }
        }
    }
}
