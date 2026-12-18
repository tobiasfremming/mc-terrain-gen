using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // W1: after digging, a body flooded again at its level fills the new space next to it. One seed.
    public class WaterRepourTests
    {
        // A bowl (floor 1 + 3 r^2 / 144 inside r = 12, else 4) in open ground; `dug`: a pit dug next to it, from
        // x = 10 to 16, |z| < 1.5, down to y = 2.5 (below the 3.6 level, closed). Positive = solid.
        class Dug : DensityField
        {
            public bool dug;
            public override float Sample(Vector3 p, float fw)
            {
                float r2 = p.x * p.x + p.z * p.z;
                float d = (r2 < 144f ? 1f + 3f * r2 / 144f : 4f) - p.y;
                if (dug && p.x > 10f && p.x < 16f && Mathf.Abs(p.z) < 1.5f && p.y > 2.5f) d = Mathf.Min(d, -0.3f);
                return d;
            }
            protected override void OnValidate() { }
        }

        [Test]
        public void Repour_AfterDigging_FillsTheNewSpace()
        {
            var field = ScriptableObject.CreateInstance<Dug>();
            try
            {
                var first = WaterCaveLakes.Pour(field, new WaterCaveLakes.Request { seed = Vector3.zero, targetLevel = 3.6f, boxSize = 40f, cell = 0.5f, layer = 0.5f });
                Assert.IsTrue(first.ok, first.why);
                Assert.IsFalse(first.desc.footprint.Contains(new Vector3(14f, 3.6f, 0f)));

                field.dug = true;
                var edit = new Bounds(new Vector3(13f, 3f, 0f), new Vector3(6f, 2f, 3f));
                Assert.IsTrue(WaterRepour.RepourRequest(first.desc, edit, out var q));
                var again = WaterCaveLakes.Pour(field, q);
                Assert.IsTrue(again.ok, again.why);
                Assert.That(again.desc.level, Is.EqualTo(3.6f).Within(0.01f), "same level (the pit is closed)");
                Assert.IsTrue(again.desc.footprint.Contains(new Vector3(14f, 3.6f, 0f)), "the water runs into the dug pit");
                Assert.IsTrue(again.desc.footprint.Contains(Vector3.zero));
            }
            finally { Object.DestroyImmediate(field); }
        }
    }
}
