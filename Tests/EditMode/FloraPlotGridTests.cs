using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // FloraPlotGrid against what it replaced: a walk over a Dictionary of every plot. Same hits, same order, through
    // additions, replacements and removals.
    public class FloraPlotGridTests
    {
        sealed class P { public Vector3 c; public float r; }

        [Test]
        public void Query_IsTheDictionaryWalk()
        {
            var rnd = new System.Random(7);
            float U(float a, float b) => a + (float)rnd.NextDouble() * (b - a);
            var dict = new Dictionary<long, P>();
            var grid = new FloraPlotGrid<P>();
            int hits = 0;
            for (int step = 0; step < 400; step++)
            {
                for (int i = 0; i < 12; i++)
                {
                    long key = rnd.Next(600);
                    if (rnd.Next(3) == 0) { dict.Remove(key); grid.Remove(key); continue; }
                    // every eighth reaches far (over a cliff); every ninth is empty: in the order, never found
                    var p = new P { c = new Vector3(U(-500f, 500f), U(-40f, 40f), U(-500f, 500f)), r = rnd.Next(8) == 0 ? U(48f, 300f) : U(0f, 48f) };
                    bool findable = rnd.Next(9) != 0;
                    if (!findable) p.r = -1f;
                    dict[key] = p;
                    grid.Set(key, p, p.c, p.r, findable);
                }
                float pad = U(0f, 30f);
                var box = new Bounds(new Vector3(U(-500f, 500f), 0f, U(-500f, 500f)), Vector3.one * (step % 20 == 0 ? 3000f : U(1f, 200f)));
                Vector3 lo = box.min, hi = box.max;
                var want = new List<P>();
                foreach (var kv in dict)
                {
                    P p = kv.Value;
                    float pr = p.r + pad;
                    if (p.r < 0f || p.c.x + pr < lo.x || p.c.x - pr > hi.x || p.c.y + pr < lo.y || p.c.y - pr > hi.y || p.c.z + pr < lo.z || p.c.z - pr > hi.z) continue;
                    want.Add(p);
                }
                CollectionAssert.AreEqual(want, grid.Query(lo, hi, pad), $"step {step}");
                hits += want.Count;
            }
            Assert.AreEqual(dict.Count, grid.Count);
            Assert.Greater(hits, 1000);
        }
    }
}
