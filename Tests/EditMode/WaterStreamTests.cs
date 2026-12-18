using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Water Task 13: river ribbons, the stream shader, geysers. One seed each.
    public class WaterStreamTests
    {
        static HydrologyAsset.RiverData Bend()
        {
            // a bending river: 20 points on a quarter circle of radius 60 m, falling 0.05 m per point, 6 m wide
            int n = 20;
            var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n] };
            for (int i = 0; i < n; i++)
            {
                float a = 0.5f * Mathf.PI * i / (n - 1);
                r.points[i] = new Vector3(60f * Mathf.Cos(a), 10f - 0.05f * i, 60f * Mathf.Sin(a));
                r.width[i] = 6f;
                r.depth[i] = 1f;
                r.surface[i] = r.points[i].y + 0.75f;
            }
            return r;
        }

        [Test]
        public void Ribbon_FollowsPolyline_WidthConstant()
        {
            var r = Bend();
            var m = WaterRivers.BuildRibbon(r, null, 0);
            try
            {
                var v = m.vertices;
                Assert.That(v.Length, Is.EqualTo(2 * r.points.Length));
                for (int i = 0; i < r.points.Length; i++)
                {
                    Vector3 l = v[2 * i], rr = v[2 * i + 1];
                    Vector3 mid = 0.5f * (l + rr);
                    Assert.That(Vector2.Distance(new Vector2(mid.x, mid.z), new Vector2(r.points[i].x, r.points[i].z)), Is.LessThan(1e-3f), "centred on the path");
                    Assert.That(mid.y, Is.EqualTo(r.surface[i]).Within(1e-4f), "at the water surface");
                    Assert.That(Vector3.Distance(l, rr), Is.EqualTo(6f).Within(1e-3f), "the river's width");
                    Assert.That(m.uv[2 * i + 1].y, Is.GreaterThanOrEqualTo(i > 0 ? m.uv[2 * i - 1].y : 0f), "uv.y runs along the flow");
                }
            }
            finally { Object.DestroyImmediate(m); }
        }

        [Test]
        public void StreamShader_Compiles()
        {
            var shader = Shader.Find("MarchingCubes/WaterStream");
            Assert.That(shader, Is.Not.Null);
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, "MarchingCubes/WaterStream has compile errors");
        }

        [Test]
        public void Geyser_CycleDeterministic_ParticleBudget()
        {
            Vector2 pr = new Vector2(45f, 90f), hr = new Vector2(8f, 20f);
            WaterGeyser.Cycle(7, pr, hr, out float p1, out float h1);
            WaterGeyser.Cycle(7, pr, hr, out float p2, out float h2);
            Assert.That(p2, Is.EqualTo(p1)); Assert.That(h2, Is.EqualTo(h1));
            Assert.That(p1, Is.InRange(pr.x, pr.y)); Assert.That(h1, Is.InRange(hr.x, hr.y));
            // every phase occurs once per cycle, in order
            var seen = new System.Collections.Generic.List<WaterGeyser.Phase>();
            for (float t = 0f; t < p1; t += 0.25f)
            {
                var ph = WaterGeyser.PhaseAt(t, p1, out float k);
                Assert.That(k, Is.InRange(0f, 1f));
                if (seen.Count == 0 || seen[seen.Count - 1] != ph) seen.Add(ph);
            }
            Assert.That(seen, Is.EqualTo(new[] { WaterGeyser.Phase.Quiet, WaterGeyser.Phase.Gurgle, WaterGeyser.Phase.Eruption, WaterGeyser.Phase.Decay }));
            Assert.That(WaterGeyser.JetMaxParticles + WaterGeyser.SteamMaxParticles, Is.LessThanOrEqualTo(1000), "particle budget");
        }
    }
}
