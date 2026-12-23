using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The sand a storm brings (Scripts/WindSystem/WeatherSand.cs, Scripts/Snow/SandCover.cs): as fast as agreed, whatever the step; what came last lies on top; open ground keeps a film.
    public class SandCoverTests
    {
        // Sand drifts behind a stone that is only drawn: a long one stands there as two circles along its length, a low one not at all
        [Test] public void AStoneWithoutAColliderStandsInTheWind()
        {
            var v = new System.Collections.Generic.List<Vector3>(); var to = new System.Collections.Generic.List<SoftStands.Stand>();
            for (int j = 0; j <= 12; j++) for (int i = 0; i < 24; i++) { float a = i * Mathf.PI / 12f, b = j * Mathf.PI / 24f; v.Add(new Vector3(5f + 2f * Mathf.Cos(a) * Mathf.Cos(b), 1f + 1.2f * Mathf.Sin(b), 3f + Mathf.Sin(a) * Mathf.Cos(b))); }
            SoftStands.Stone(to, v, (x, z) => 1f);
            Assert.AreEqual(2, to.Count); Assert.AreEqual(3f, to[0].at.y, 0.05f); Assert.AreEqual(5f, 0.5f * (to[0].at.x + to[1].at.x), 0.05f); Assert.Greater(Mathf.Abs(to[0].at.x - to[1].at.x), 1f);
            Assert.AreEqual(0.95f, to[0].radius, 0.15f); Assert.AreEqual(0.9f, to[0].high, 0.02f);
            to.Clear(); SoftStands.Stone(to, v, (x, z) => 2.15f); Assert.AreEqual(0, to.Count);
        }

        [Test] public void Storm_BringsIt_SnowHidesIt_AndItGoes()
        {
            foreach (float step in new[] { 1f / 3600f, 0.05f, 0.5f })
            {
                float cm = 0f, top = 0f; for (float h = 0f; h < 0.999f; h += step) { float was = top; WeatherSand.Step(ref cm, ref top, 1f, 14f, 0f, 10f, 0f, step); if (step < 0.01f) Assert.Less(top - was, 0.01f); }
                Assert.Greater(cm, 1.9f); Assert.Less(cm, 2.6f); Assert.Greater(top, 0.99f);
                WeatherSand.Step(ref cm, ref top, 0f, 0f, 0f, 11f, 1f, step); Assert.Less(top, 0.01f, "new snow hides it");
                for (float h = 0f; h < 24f; h += step) WeatherSand.Step(ref cm, ref top, 0f, 0f, 0f, 0f, 0f, step);
                Assert.AreEqual(0f, cm); Assert.AreEqual(0f, top);
            }
        }
        [Test] public void Haze_BringsNone()
        {
            float cm = 0f, top = 0f; for (int i = 0; i < 100; i++) WeatherSand.Step(ref cm, ref top, 0.1f, 5f, 0f, 0f, 0f, 1f); Assert.AreEqual(0f, cm);
        }
        [Test] public void OpenGround_KeepsAFilm() { Assert.AreEqual(0f, SandCover.Film(0f)); Assert.Less(SandCover.Film(100f), 0.61f); Assert.Greater(SandCover.Film(2f), 0.4f); }
    }
}
