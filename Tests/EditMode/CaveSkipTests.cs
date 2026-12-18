using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 3 of the cave plan: TryGetEmptySkip must keep chunks a cave can
    // reach, and must not give up the skip elsewhere. One seed per test (the
    // CaveSettings defaults, seed 4242), on a planet near its +Y pole whose
    // surface is a plain hills field with height bounds [-60, 60].
    public class CaveSkipTests
    {
        const float kPlanetR = 100000f;
        const float kBox = 32f;

        sealed class HillsField : DensityField
        {
            public override float Sample(Vector3 p, float fw)
                => -p.y + 30f * Mathf.Sin(p.x / 70f) * Mathf.Cos(p.z / 90f);

            public override bool TryGetHeightBounds(out float minH, out float maxH)
            {
                minH = -60f; maxH = 60f;
                return true;
            }
        }

        readonly List<Object> _made = new List<Object>();

        T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _made.Add(o);
            return o;
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) DestroyImmediate(o);
            _made.Clear();
        }

        static void DestroyImmediate(Object o) => UnityEngine.Object.DestroyImmediate(o);

        PlanetField Planet(CaveSettings caves)
        {
            var pf = Make<PlanetField>();
            pf.surface = Make<HillsField>();
            pf.radius = kPlanetR;
            pf.center = Vector3.zero;
            pf.caves = caves;
            return pf;
        }

        // A box centred near the +Y pole at altitude alt.
        static void Box(System.Random rng, float altLo, float altHi, out Vector3 bmin, out Vector3 bmax)
        {
            float x = ((float)rng.NextDouble() * 2f - 1f) * 1500f;
            float z = ((float)rng.NextDouble() * 2f - 1f) * 1500f;
            float alt = altLo + (float)rng.NextDouble() * (altHi - altLo);
            // altitude is radial; near the pole y = sqrt((R+alt)^2 - x^2 - z^2)
            float r = kPlanetR + alt;
            float y = Mathf.Sqrt(r * r - x * x - z * z);
            var c = new Vector3(x, y, z);
            bmin = c - Vector3.one * (kBox * 0.5f);
            bmax = c + Vector3.one * (kBox * 0.5f);
        }

        [Test]
        public void Skip_NeverSkipsBoxContainingCaveAir()
        {
            var caves = Make<CaveSettings>();
            var on = Planet(caves);
            var off = Planet(null);
            var rng = new System.Random(3);
            int withAir = 0;
            for (int i = 0; i < 300; i++)
            {
                Box(rng, -200f, 10f, out var bmin, out var bmax);
                bool air = false;
                for (int z = 0; z < 8 && !air; z++)
                    for (int y = 0; y < 8 && !air; y++)
                        for (int x = 0; x < 8 && !air; x++)
                        {
                            var p = bmin + new Vector3(x, y, z) * (kBox / 7f);
                            // cave air: open in the carved field, rock in the original
                            air = on.Sample(p, 0.5f) < 0f && off.Sample(p, 0.5f) > 0f;
                        }
                if (!air) continue;
                withAir++;
                Assert.IsFalse(on.TryGetEmptySkip(bmin, bmax), $"box {bmin} skipped although it holds cave air");
            }
            Assert.Greater(withAir, 0, "the sample found no cave air at all");
        }

        [Test]
        public void Skip_UnchangedAwayFromCaves()
        {
            var caves = Make<CaveSettings>();
            caves.pSkylight = 0f; // skylights are the only primitive that reaches this high
            var on = Planet(caves);
            var off = Planet(null);
            float top = caves.levels[0];
            foreach (float l in caves.levels) top = Mathf.Max(top, l);
            var rng = new System.Random(5);
            for (int i = 0; i < 300; i++)
            {
                Box(rng, top + 200f, top + 400f, out var bmin, out var bmax);
                Assert.AreEqual(off.TryGetEmptySkip(bmin, bmax), on.TryGetEmptySkip(bmin, bmax), $"box {bmin}");
            }
        }

        [Test]
        public void MayCarve_FalseInDeepRock()
        {
            var caves = Make<CaveSettings>();
            var on = Planet(caves);
            var off = Planet(null);
            var rng = new System.Random(7);
            int solid = 0, skipped = 0;
            for (int i = 0; i < 300; i++)
            {
                Box(rng, -200f, -80f, out var bmin, out var bmax);
                if (!off.TryGetEmptySkip(bmin, bmax)) continue; // not provably solid without caves
                solid++;
                if (on.TryGetEmptySkip(bmin, bmax)) skipped++;
            }
            Assert.Greater(solid, 200, "the boxes should be solid rock without caves");
            Assert.GreaterOrEqual(skipped, 0.4f * solid, $"only {skipped} of {solid} solid boxes still skip: caves disable the skip everywhere");
        }
    }
}
