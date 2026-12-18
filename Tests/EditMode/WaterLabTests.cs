using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class WaterLabTests
    {
        const string kBiomeWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";

        // The lab world is a copy of BiomeWorld; use the copy once the builder has made it.
        static DensityField LabWorld()
        {
            var f = AssetDatabase.LoadAssetAtPath<DensityField>(WaterLabSceneBuilder.WorldPath);
            return f != null ? f : AssetDatabase.LoadAssetAtPath<DensityField>(kBiomeWorld);
        }

        [Test]
        public void Lab_LakeLevelAboveLocalGround()
        {
            var field = LabWorld();
            Assert.That(field, Is.Not.Null, "no lab world (" + kBiomeWorld + ")");

            var sites = WaterLab.FindSites(field, Vector3.zero, seed: 1);
            Assert.That(sites.valid, Is.True, "no ground found in the 400 m square");

            Vector3 c = sites.lakeGround;
            Assert.That(WaterLab.GroundAt(field, c.x, c.z, out float ground), Is.True);
            Assert.That(sites.lakeLevel, Is.GreaterThan(ground), "lake surface below the ground at its centre");
            Assert.That(sites.lakeLevel - ground, Is.InRange(1f - 0.05f, 3f + 0.05f), "level = min(ground + 3 m, spill - 0.15 m), at least 1 m deep");
            Assert.That(sites.lakeLevel, Is.LessThanOrEqualTo(sites.lakeSpill - WaterLab.SpillMargin + 1e-4f), "under the spill level");
            Assert.That(sites.lakeFootprint, Is.Not.Null);
            Assert.That(sites.lakeFootprint.leaked, Is.False, "the lake stays in its basin");
        }
    }
}
