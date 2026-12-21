using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GrassLab walk/fly controller (pure Step function). Written offline: UNRUN in Unity so far.
    public class GrassLabControllerTests
    {
        const float dt = 1f / 60f;
        static readonly GrassLabController.Settings K = GrassLabController.Settings.Default;

        [Test]
        public void Walk_FollowsGround()
        {
            var s = new GrassLabController.State();
            var inp = new GrassLabController.Input { move = new Vector2(0, 1) };
            for (int n = 0; n < 120; n++) s = GrassLabController.Step(s, inp, dt, (x, z) => 2f, 1000f, K);
            Assert.AreEqual(2f + K.eyeHeight, s.pos.y, 1e-3f);
            Assert.IsTrue(s.grounded);
            Assert.Greater(s.pos.z, 0f);
        }

        [Test]
        public void Fly_EUpQDown()
        {
            var s = new GrassLabController.State { pos = new Vector3(0, 10, 0), flying = true };
            var up = new GrassLabController.Input { vertical = 1f };
            for (int n = 0; n < 60; n++) s = GrassLabController.Step(s, up, dt, (x, z) => 0f, 1000f, K);
            Assert.AreEqual(10f + K.flySpeed, s.pos.y, 1e-2f);

            var down = new GrassLabController.Input { vertical = -1f };
            for (int n = 0; n < 300; n++) s = GrassLabController.Step(s, down, dt, (x, z) => 0f, 1000f, K);
            Assert.GreaterOrEqual(s.pos.y, 0.3f - 1e-4f);
        }

        [Test]
        public void Jump_ReachesJumpHeight()
        {
            var s = new GrassLabController.State();
            var idle = new GrassLabController.Input();
            s = GrassLabController.Step(s, idle, dt, (x, z) => 0f, 1000f, K);
            float start = s.pos.y, peak = start;
            var jump = new GrassLabController.Input { jump = true };
            for (int n = 0; n < 120; n++)
            {
                s = GrassLabController.Step(s, jump, dt, (x, z) => 0f, 1000f, K);
                peak = Mathf.Max(peak, s.pos.y);
            }
            Assert.AreEqual(K.jumpHeight, peak - start, 0.05f);
        }

        [Test]
        public void Walk_StaysOnGroundAtFieldEdge()
        {
            float half = 50f;
            System.Func<float, float, float> ground = (x, z) => Mathf.Sin(x * 0.3f);
            var s = new GrassLabController.State { pos = new Vector3(half - 0.1f, 5f, 0f) };
            var inp = new GrassLabController.Input { move = new Vector2(1, 0), yaw = 90f };
            // yaw 90 degrees: forward is +x.
            inp.move = new Vector2(0, 1);
            for (int n = 0; n < 120; n++)
            {
                s = GrassLabController.Step(s, inp, dt, ground, half, K);
                Assert.LessOrEqual(Mathf.Abs(s.pos.x), half + 1e-4f);
                if (n > 0) Assert.GreaterOrEqual(s.pos.y, ground(s.pos.x, s.pos.z) + K.eyeHeight - 1e-3f);
            }
        }
    }
}
