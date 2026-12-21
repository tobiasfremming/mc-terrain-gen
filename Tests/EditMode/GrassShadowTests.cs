using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Look pass 1 Task 7: the shadow-caster list must keep blades the camera cannot see when their shadow can land in
    // view, and drop them when it cannot. GrassSystem.ShadowSlotVisible is the CPU slot test (CSCull repeats it per
    // blade with the same sweep). A camera at the origin looking down +z, 60 deg fov, square. Written offline: UNRUN.
    public class GrassShadowTests
    {
        const float kPad = 1.2f, kShadowDistance = 25f;

        static Plane[] Planes()
        {
            // view: world +z = camera-space -z (Unity cameras look down -z)
            var vp = Matrix4x4.Perspective(60f, 1f, 0.1f, 200f) * Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
            return GeometryUtility.CalculateFrustumPlanes(vp);
        }

        // A chunk off-screen to the left, near the camera.
        static readonly Bounds kLeftOfView = new Bounds(new Vector3(-8f, 0.5f, 2f), new Vector3(2f, 1f, 2f));

        static float Sweep(Vector3 dir) => GrassSystem.ShadowSweepLength(kPad, Vector3.Dot(-dir, Vector3.up), kShadowDistance);

        [Test]
        public void Shadow_OffscreenCasterKeptOnlyWhenItsShadowFallsIntoView()
        {
            var planes = Planes();
            float reach = kShadowDistance + kPad;
            Assert.IsFalse(GeometryUtility.TestPlanesAABB(planes, kLeftOfView), "setup: the chunk is off-screen");

            var intoView = new Vector3(1f, -0.3f, 1f).normalized;    // low sun behind-left: shadows fall right, ahead
            Assert.IsTrue(GrassSystem.ShadowSlotVisible(planes, kLeftOfView, Vector3.zero, reach, intoView, Sweep(intoView)),
                "its shadow sweeps into the frustum: it must cast");

            var awayFromView = new Vector3(-1f, -0.3f, -1f).normalized;  // shadows fall left and behind
            Assert.IsFalse(GrassSystem.ShadowSlotVisible(planes, kLeftOfView, Vector3.zero, reach, awayFromView, Sweep(awayFromView)),
                "its shadow falls away from the view: culled");

            Assert.IsTrue(GrassSystem.ShadowSlotVisible(planes, kLeftOfView, Vector3.zero, reach, awayFromView, 0f),
                "no sun known (sweep 0): distance only, conservative");

            var far = new Bounds(new Vector3(0f, 0.5f, 40f), new Vector3(2f, 1f, 2f));
            Assert.IsFalse(GrassSystem.ShadowSlotVisible(planes, far, Vector3.zero, reach, intoView, Sweep(intoView)),
                "beyond shadowDistance + pad: never a caster, even in view");
        }

        [Test]
        public void Shadow_SweepLength_PadOverElevation_Capped()
        {
            float m = GrassSystem.ShadowSweepMargin;
            Assert.AreEqual(m * kPad, GrassSystem.ShadowSweepLength(kPad, 1f, kShadowDistance), 1e-5f, "sun overhead: the blade's own height x the margin");
            Assert.AreEqual(2f * m * kPad, GrassSystem.ShadowSweepLength(kPad, 0.5f, kShadowDistance), 1e-5f, "30 deg sun: twice it");
            Assert.AreEqual(2f * kShadowDistance, GrassSystem.ShadowSweepLength(kPad, 0f, kShadowDistance), 1e-5f, "horizon: the cap");
            Assert.AreEqual(2f * kShadowDistance, GrassSystem.ShadowSweepLength(kPad, 0.01f, kShadowDistance), 1e-5f, "grazing: capped");
        }
    }
}
