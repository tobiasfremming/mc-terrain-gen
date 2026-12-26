using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Scripts/World: which tree stands where, and which of its pictures is shown
    public class WorldTreesTests
    {
        static PlantSpot Pine(uint seed, float strong, float fit) => new PlantSpot { seed = seed, strong = strong, fit = fit, height = 18f };

        [Test] public void NoPineIsTheOneWhoseCrownIsNotDoneYet()
        {
            var seen = new HashSet<string>(); for (uint s = 0; s < 4000; s += 7) foreach (float w in new[] { 3f, 7f, 9f, 13f }) foreach (float fit in new[] { 0.2f, 0.8f }) seen.Add(WorldTrees.Species("Pine", Pine(s, w, fit)));
            Assert.IsFalse(seen.Contains("PineHighCrown")); Assert.IsFalse(seen.Contains(null)); Assert.GreaterOrEqual(seen.Count, 5);
        }

        [Test] public void EveryKindHasItsSpeciesAndAnUnknownOneNone()
        {
            foreach (var k in new[] { "Oak", "Olive", "Hazel", "Bramble" }) Assert.IsNotNull(WorldTrees.Species(k, Pine(99, 5f, 0.5f)), k); Assert.IsNull(WorldTrees.Species("Palm", Pine(99, 5f, 0.5f)));
        }

        [Test] public void TheGrownTreeNearestInHeightIsTaken()
        {
            var h = new[] { 8f, 16f, 30f }; for (uint s = 0; s < 9; s++) { Assert.AreEqual(0, WorldTrees.Variant(h, 7f, s)); Assert.AreEqual(1, WorldTrees.Variant(h, 17f, s)); Assert.AreEqual(2, WorldTrees.Variant(h, 40f, s)); }
            var same = new HashSet<int>(); for (uint s = 0; s < 9; s++) same.Add(WorldTrees.Variant(new[] { 15f, 15.5f }, 15f, s)); Assert.AreEqual(2, same.Count, "two of about the same height take turns");
        }

        [Test] public void ThePictureTakenFromWhereYouStandIsTheOneShown()
        {
            for (int row = 0; row < WorldTreePictures.Rows; row++) for (int v = 0; v < WorldTreePictures.Views; v++) foreach (float yaw in new[] { 0f, 33f, 181f, 359f })
            {
                Vector3 s = WorldTreePictures.Side(v, row); float a = yaw * Mathf.Deg2Rad; var turned = new Vector3(s.x * Mathf.Cos(a) + s.z * Mathf.Sin(a), s.y, -s.x * Mathf.Sin(a) + s.z * Mathf.Cos(a));     // as Quaternion.AngleAxis(yaw, up) turns it
                Assert.AreEqual((v, row), WorldTreePictures.Nearest(turned * 70f, yaw), $"view {v}, row {row}, yaw {yaw}");
            }
        }

        [Test] public void NothingOfATreeLiesOutsideItsPicture()
        {
            const float r = 6f, high = 21f; for (int row = 0; row < WorldTreePictures.Rows; row++)
            {
                var half = WorldTreePictures.Half(r, high, row); Vector3 to = WorldTreePictures.Side(3, row), right = Vector3.Cross(Vector3.up, -to).normalized, up = Vector3.Cross(-to, right);
                for (int k = 0; k < 64; k++) foreach (float y in new[] { -high / 2f, high / 2f }) { float a = k * Mathf.PI / 32f; var p = new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a)); Assert.LessOrEqual(Mathf.Abs(Vector3.Dot(p, right)), half.x); Assert.LessOrEqual(Mathf.Abs(Vector3.Dot(p, up)), half.y); }
            }
        }

        [Test] public void AFootIsAsWideAsTheTrunkAtTheGround()
        {
            var bark = new[] { new Vector3(1.8f, 0.1f, 0f), new Vector3(0f, -0.1f, -1.5f), new Vector3(0.6f, 3f, 0f), new Vector3(7f, 9f, 0f) }; Assert.AreEqual(1.8f, WorldTrees.Foot(bark), 1e-4f); Assert.AreEqual(0.6f, WorldTrees.Foot(new Vector3[0]), 1e-4f);
        }

        [Test] public void NoTrunkHangsOverASlope()
        {
            float Ground(float x, float z) => 100f + 0.9f * x - 0.3f * z; const float r = 1.8f; float y = WorldTrees.Stand(Ground, 12f, -7f, r); for (int k = 0; k < 24; k++) { float a = k * Mathf.PI / 12f; Assert.LessOrEqual(y, Ground(12f + r * Mathf.Cos(a), -7f + r * Mathf.Sin(a)) + 0.08f); }
            Assert.AreEqual(5f, WorldTrees.Stand((x, z) => 5f, 0f, 0f, r), 1e-5f);
        }

        [Test] public void LayerAndTurnFitInOneNumber()
        {
            foreach (int layer in new[] { 0, 5, 63 }) foreach (float yaw in new[] { 0f, 90f, 359.9f, 720f }) { uint w = WorldTreePictures.What(layer, yaw); Assert.AreEqual(layer, (int)(w & 0xffff)); Assert.AreEqual(0u, w >> 24, "the hidden bit is free"); float got = ((w >> 16) & 255) * 360f / 256f; Assert.LessOrEqual(Mathf.Abs(Mathf.DeltaAngle(got, yaw)), 0.8f); }
        }
    }
}
