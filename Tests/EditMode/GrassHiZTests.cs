using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 9 (grass-ghost): Hi-Z occlusion must be conservative (Review Focus 4). GrassHiZCpu mirrors GrassHiZ.compute
    // (pyramid) and CSCull's GrassHiZOccluded line for line. A synthetic 64x64 depth: a camera at the origin looking
    // down +z (60 deg fov), a 4 m x 3 m wall at z = 10, sky elsewhere. Written offline: UNRUN in Unity so far.
    public class GrassHiZTests
    {
        const int kSize = 64;
        const float kNear = 0.1f, kFar = 200f, kWallZ = 10f, kWallHalfX = 2f, kWallHalfY = 1.5f, kMargin = 1f;
        static readonly float kTan = Mathf.Tan(30f * Mathf.Deg2Rad);

        // GPU-style view-projection built by hand (no native Matrix4x4.Perspective): view = Unity's camera space
        // (looks down -z, so z is negated), then a D3D projection with z in [0, 1], or [1, 0] when reversed.
        static Matrix4x4 ViewProj(bool reversed)
        {
            float f = 1f / kTan;
            float a = kFar / (kFar - kNear), b = -kNear * kFar / (kFar - kNear);   // d = a + b / z  (z = view depth)
            var proj = new Matrix4x4();
            proj.m00 = f; proj.m11 = f;
            // clip.z = A z + B with z the view depth (= -camera-space z); w = z.
            float A = reversed ? 1f - a : a, B = reversed ? -b : b;
            proj.m22 = -A; proj.m23 = B; proj.m32 = -1f;
            var view = Matrix4x4.identity;
            view.m22 = -1f;   // world +z = camera-space -z
            return proj * view;
        }

        static float Raw(Matrix4x4 vp, Vector3 p)
        {
            Vector4 h = vp * new Vector4(p.x, p.y, p.z, 1f);
            return h.z / h.w;
        }

        // View ray through the centre of depth pixel (x, y): direction with z = 1 (row 0 = the bottom, Unity's
        // render-texture convention, which uv = ndc * 0.5 + 0.5 indexes).
        static Vector3 Ray(int x, int y) => new Vector3(((x + 0.5f) / kSize * 2f - 1f) * kTan, ((y + 0.5f) / kSize * 2f - 1f) * kTan, 1f);

        static bool HitsWall(Vector3 dir) => Mathf.Abs(dir.x * kWallZ) <= kWallHalfX && Mathf.Abs(dir.y * kWallZ) <= kWallHalfY;

        static float[] WallDepth(Matrix4x4 vp, bool reversed)
        {
            var d = new float[kSize * kSize];
            for (int y = 0; y < kSize; y++)
                for (int x = 0; x < kSize; x++)
                {
                    Vector3 r = Ray(x, y);
                    d[y * kSize + x] = HitsWall(r) ? Raw(vp, r * kWallZ) : (reversed ? 0f : 1f);
                }
            return d;
        }

        static bool Occluded(GrassHiZCpu.Pyramid p, Matrix4x4 vp, bool reversed, Vector3 c, float r) =>
            GrassHiZCpu.IsOccluded(p, vp, Vector3.forward, reversed, false, c, r, kMargin);

        [Test]
        public void HiZ_NeverCullsVisibleBounds()
        {
            foreach (bool reversed in new[] { false, true })
            {
                var vp = ViewProj(reversed);
                Assert.Less(Mathf.Abs(Raw(vp, new Vector3(0f, 0f, kNear)) - (reversed ? 1f : 0f)), 1e-4f, "near plane depth");
                Assert.Less(Mathf.Abs(Raw(vp, new Vector3(0f, 0f, kFar)) - (reversed ? 0f : 1f)), 1e-4f, "far plane depth");
                var pyr = GrassHiZCpu.Build(WallDepth(vp, reversed), kSize, kSize, reversed);
                string tag = reversed ? " (reversed-Z)" : " (forward Z)";

                Assert.IsTrue(Occluded(pyr, vp, reversed, new Vector3(0f, 0f, 20f), 0.3f), "fully behind the wall" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(0f, 0f, 5f), 0.3f), "in front of the wall" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(0f, 0f, 10f), 0.5f), "through the wall" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(0f, 0f, 10.8f), 0.1f), "behind by less than the margin" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(4f, 0f, 20f), 0.3f), "straddling the wall's edge" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(0f, 3f, 20f), 0.3f), "straddling the top edge" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(0f, 0f, -5f), 0.3f), "behind the camera" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(0f, 0f, 0.2f), 0.5f), "through the near plane" + tag);
                Assert.IsFalse(Occluded(pyr, vp, reversed, new Vector3(11.4f, 0f, 20f), 0.5f), "partly off-screen" + tag);
                Assert.IsFalse(GrassHiZCpu.IsOccluded(null, vp, Vector3.forward, reversed, false, new Vector3(0f, 0f, 20f), 0.3f, kMargin), "no pyramid (first frame)" + tag);

                // Property, one seed: whenever a sphere is culled, no depth pixel whose ray reaches the sphere sees it
                // in front of the wall (or past the wall's edge).
                var rng = new System.Random(9);
                int culled = 0;
                for (int i = 0; i < 400; i++)
                {
                    var c = new Vector3((float)(rng.NextDouble() * 12.0 - 6.0), (float)(rng.NextDouble() * 9.0 - 4.5), (float)(rng.NextDouble() * 30.0 + 1.0));
                    float r = (float)(rng.NextDouble() * 0.8 + 0.05);
                    if (!Occluded(pyr, vp, reversed, c, r)) continue;
                    culled++;
                    for (int y = 0; y < kSize; y++)
                        for (int x = 0; x < kSize; x++)
                        {
                            Vector3 d = Ray(x, y);
                            // Ray-sphere: |t d - c|^2 = r^2, nearest t (t = view depth since d.z = 1).
                            float qa = Vector3.Dot(d, d), qb = -2f * Vector3.Dot(d, c), qc = Vector3.Dot(c, c) - r * r;
                            float disc = qb * qb - 4f * qa * qc;
                            if (disc < 0f) continue;
                            float t = (-qb - Mathf.Sqrt(disc)) / (2f * qa);
                            Assert.IsTrue(HitsWall(d) && t > kWallZ, $"culled sphere {c} r {r} is visible at pixel ({x}, {y}){tag}");
                        }
                }
                Assert.Greater(culled, 10, "some spheres are culled at all" + tag);
            }
        }
    }
}
