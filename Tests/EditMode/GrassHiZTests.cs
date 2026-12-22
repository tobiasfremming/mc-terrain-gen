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

        // ---- Shrub GPU system plan, Task 4: the blade box, the box test and the per-slot test ----

        static bool OccludedBox(GrassHiZCpu.Pyramid p, Matrix4x4 vp, bool reversed, Vector3 c, Vector3 e) =>
            GrassHiZCpu.IsOccludedBox(p, vp, Vector3.forward, reversed, false, c, e, kMargin);

        // The tip push (blade heights) the grass shader gives a horizontal wind of U m/s along dir (WindGrassLean:
        // WindLeanPush at WindSettings' defaults leanMaxDeg 65, leanU0 8, made perpendicular to up).
        static Vector3 WindPush(float U, Vector3 dir, Vector3 up)
        {
            if (U <= 0f) return Vector3.zero;
            float lean = 65f * Mathf.Deg2Rad * (1f - Mathf.Exp(-U * U / 64f));
            Vector3 w = new Vector3(dir.x, 0f, dir.z).normalized * Mathf.Tan(lean);
            return w - up * Vector3.Dot(w, up);
        }

        [Test]
        public void BladeBox_ContainsBlade()
        {
            const float halfWidth = 0.03f, slack = 1e-5f;
            Vector3 tiltedUp = new Vector3(Mathf.Sin(30f * Mathf.Deg2Rad), Mathf.Cos(30f * Mathf.Deg2Rad), 0f);
            var root = new Vector3(3.5f, 1.25f, -7f);
            foreach (Vector3 up in new[] { Vector3.up, tiltedUp })
            {
                // The ground under tiltedUp rises toward -x: "up the slope" is -x (the shader leans by the wind's
                // horizontal part only, made perpendicular to up); on flat ground the same -x.
                Vector3 upSlope = Vector3.left;
                var winds = new[] { (0f, Vector3.right), (6f, Vector3.right), (6f, upSlope) };
                foreach (float h in new[] { 0.1f, 0.55f, 1.4f })
                foreach (float tiltSin in new[] { 0f, 0.5f, 1f })
                foreach (float bend in new[] { 0f, 1f })
                foreach (var (U, dir) in winds)
                for (int az = 0; az < 4; az++)
                {
                    // facing / tilt azimuths round the blade (the tilt with and against the wind, and across it)
                    Vector3 facing = GrassBladeCpu.TangentDir(up, az * 0.5f * Mathf.PI + 0.3f);
                    Vector3 tiltDir = GrassBladeCpu.TangentDir(up, az * 0.5f * Mathf.PI);
                    var b = new GrassBladeCpu.Params
                    {
                        root = root, up = up, facingDir = facing, tiltDir = tiltDir,
                        sideDir = Vector3.Cross(up, facing).normalized,
                        height = h, tilt = Mathf.Asin(tiltSin), bend = bend, sideCurve = 1f,
                    };
                    var sw = GrassBladeCpu.Sway.Default(0.37f + 0.11f * az, 0.62f, 0.27f, Mathf.Clamp01(U / 8f), U > 0f ? 1f : 0f);
                    Vector3 wind = WindPush(U, dir, up);
                    GrassHiZCpu.BladeBox(root, up, h, 2f * halfWidth, out var c, out var e);
                    for (int i = 0; i <= 14; i++)
                        foreach (float side in new[] { -1f, 1f })
                        {
                            Vector3 q = GrassBladeCpu.Point(b, wind, sw, halfWidth, i / 14f, side) - c;
                            Assert.IsTrue(Mathf.Abs(q.x) <= e.x + slack && Mathf.Abs(q.y) <= e.y + slack && Mathf.Abs(q.z) <= e.z + slack,
                                $"h {h} tilt {tiltSin} bend {bend} wind {U} {dir} az {az} up {up}: point t {i / 14f} side {side} off {q} outside extents {e}");
                        }
                }
            }
        }

        [Test]
        public void HiZBox_NeverCullsVisibleBounds()
        {
            foreach (bool reversed in new[] { false, true })
            {
                var vp = ViewProj(reversed);
                var pyr = GrassHiZCpu.Build(WallDepth(vp, reversed), kSize, kSize, reversed);
                string tag = reversed ? " (reversed-Z)" : " (forward Z)";
                var small = new Vector3(0.3f, 0.3f, 0.3f);
                Assert.IsTrue(OccludedBox(pyr, vp, reversed, new Vector3(0f, 0f, 20f), small), "box behind the wall" + tag);
                Assert.IsFalse(OccludedBox(pyr, vp, reversed, new Vector3(0f, 0f, 5f), small), "box in front of the wall" + tag);
                // fix round 1: a thin tall box whose top really rises over the wall's top edge on screen
                var tall = new Vector3(0.2f, 3.5f, 0.2f);
                Assert.Less(kWallHalfY / kWallZ, tall.y / (20f - tall.z), "the tall box's top is over the wall's edge on screen" + tag);
                Assert.IsFalse(OccludedBox(pyr, vp, reversed, new Vector3(0f, 0f, 20f), tall), "thin tall box" + tag);
                Assert.IsFalse(GrassHiZCpu.IsOccludedBox(null, vp, Vector3.forward, reversed, false, new Vector3(0f, 0f, 20f), small, kMargin), "no pyramid" + tag);

                // The property loop of HiZ_NeverCullsVisibleBounds for random boxes (seed 11): a culled box has no
                // depth pixel whose ray reaches it in front of the wall or past the wall's edge.
                var rng = new System.Random(11);
                int culled = 0;
                for (int i = 0; i < 400; i++)
                {
                    var c = new Vector3((float)(rng.NextDouble() * 12.0 - 6.0), (float)(rng.NextDouble() * 9.0 - 4.5), (float)(rng.NextDouble() * 30.0 + 1.0));
                    var e = new Vector3((float)(rng.NextDouble() * 0.8 + 0.05), (float)(rng.NextDouble() * 1.6 + 0.05), (float)(rng.NextDouble() * 0.8 + 0.05));
                    if (!OccludedBox(pyr, vp, reversed, c, e)) continue;
                    culled++;
                    for (int y = 0; y < kSize; y++)
                        for (int x = 0; x < kSize; x++)
                        {
                            Vector3 d = Ray(x, y);
                            // Ray-box slab test, nearest entry t (t = view depth since d.z = 1).
                            float t0 = 0f, t1 = float.MaxValue;
                            bool hit = true;
                            for (int a = 0; a < 3 && hit; a++)
                            {
                                float lo = c[a] - e[a], hi = c[a] + e[a];
                                if (Mathf.Abs(d[a]) < 1e-9f) { if (0f < lo || 0f > hi) hit = false; continue; }
                                float ta = lo / d[a], tb = hi / d[a];
                                if (ta > tb) { float tmp = ta; ta = tb; tb = tmp; }
                                t0 = Mathf.Max(t0, ta); t1 = Mathf.Min(t1, tb);
                                if (t0 > t1) hit = false;
                            }
                            if (!hit) continue;
                            Assert.IsTrue(HitsWall(d) && t0 > kWallZ, $"culled box {c} e {e} is visible at pixel ({x}, {y}){tag}");
                        }
                }
                Assert.Greater(culled, 10, "some boxes are culled at all" + tag);
            }
        }

        // Review Focus 1: a slot whose box pokes over the wall's top edge on screen keeps its grass. (The brief's slots,
        // size (4, 1, 4) at z 30, cannot be culled by this 64 px fixture at all - their 2x2 footprint needs mip 3, whose
        // texels reach past the wall's sides - and the raised one's top, 2.2 m at z 27.5, is still under the wall's edge
        // on screen; so the slots are smaller and nearer, and the test checks its own screen geometry first.)
        [Test]
        public void SlotBox_StraddlingCrestNotCulled()
        {
            const float pad = 0.25f;
            var size = new Vector3(1f, 0.5f, 1f);
            var hidden = new Bounds(new Vector3(0f, 0f, 20f), size);
            var raised = new Bounds(new Vector3(0f, 2.7f, 20f), size);
            float wallTop = kWallHalfY / kWallZ;   // tan of the wall's top edge seen from the camera
            float nearZ = 20f - size.z * 0.5f - pad;
            Assert.Less(raised.center.y / nearZ, wallTop, "the raised slot's centre is under the wall's edge on screen");
            Assert.Less(wallTop, (raised.max.y + pad) / nearZ, "the raised slot's padded top is over the wall's edge on screen");
            foreach (bool reversed in new[] { false, true })
            {
                var vp = ViewProj(reversed);
                var pyr = GrassHiZCpu.Build(WallDepth(vp, reversed), kSize, kSize, reversed);
                string tag = reversed ? " (reversed-Z)" : " (forward Z)";
                Assert.IsTrue(GrassHiZCpu.IsSlotOccluded(pyr, vp, Vector3.forward, reversed, false, hidden, pad, kMargin), "slot wholly behind the wall" + tag);
                Assert.IsFalse(GrassHiZCpu.IsSlotOccluded(pyr, vp, Vector3.forward, reversed, false, raised, pad, kMargin), "slot over the wall's top edge" + tag);
                Assert.IsFalse(GrassHiZCpu.IsSlotOccluded(null, vp, Vector3.forward, reversed, false, hidden, pad, kMargin), "no pyramid" + tag);
            }
        }
    }
}
