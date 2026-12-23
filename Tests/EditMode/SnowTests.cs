using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The soft snow round the viewer (Scripts/Snow): where its texels belong, and that its mesh is closed.
    public class SnowTests
    {
        [Test] public void Settings_AreThere_WithTheirParts()
        {
            var s = Resources.Load<SnowSettings>("Snow/Snow");
            Assert.IsNotNull(s); Assert.IsNotNull(s.compute); Assert.IsNotNull(s.groundShader); Assert.IsNotNull(s.surfaceShader);
            foreach (var k in new[] { "CSGrain", "CSDrifts", "CSCompose", "CSPress", "CSFine", "CSPressFine", "CSMeadow" }) Assert.IsTrue(s.compute.HasKernel(k), k);
            Assert.AreEqual(-1f, s.byHand, "the asset must leave the depth to the weather");
        }

        [Test] public void Window_StandsOnWholeSteps_RoundTheViewer()
        {
            foreach (float x in new[] { -4321.7f, -1.6f, 0f, 0.4f, 77.3f, 9000f })
            {
                int a = SnowField.Axis(x);
                Assert.AreEqual(0, a % SnowField.Step);
                Assert.LessOrEqual(Mathf.Abs((a + SnowField.N / 2) * SnowField.Texel - x), 0.5f * SnowField.Step * SnowField.Texel + 1e-2f);
            }
        }

        static SnowPrint At(float x, float z, float fill = 0f) => new SnowPrint { under = new Vector3(x, 0f, z), radius = 0.05f, depth = 0.1f, fill = fill, side = 1 };

        [Test] public void Prints_AreFoundAgain_InOrder_AcrossTiles()
        {
            var s = new SnowPrints(1000); var found = new int[1000];
            for (int i = 0; i < 100; i++) s.Add(At(-15f + 0.3f * i, 0.01f));
            Assert.AreEqual(100, s.Gather(new Vector2(-40f, -5f), new Vector2(40f, 5f), found));
            for (int i = 1; i < 100; i++) Assert.Less(found[i - 1], found[i]);
            // a strip that begins where a tile ends still gets those that reach into it
            int n = s.Gather(new Vector2(0f, -3f), new Vector2(3f, 0f), found); bool before = false;
            for (int i = 0; i < n; i++) { Assert.IsTrue(s.Get(found[i], out var p)); before |= p.under.x < 0f; Assert.Greater(p.under.x, -p.Reach); }
            Assert.IsTrue(before); Assert.Less(n, 20);
        }

        [Test] public void Prints_OnOneSpot_AreOne_AndTheOldestGoFirst()
        {
            var s = new SnowPrints(50); var found = new int[100];
            for (int i = 0; i < 20; i++) s.Add(At(1f, 1f));
            Assert.AreEqual(1, s.Count);
            for (int i = 0; i < 200; i++) s.Add(At(5f + i, 1f));
            Assert.LessOrEqual(s.Count, 50); Assert.AreEqual(0, s.Gather(new Vector2(0f, 0f), new Vector2(2f, 2f), found));
            Assert.AreEqual(50, s.Gather(new Vector2(0f, 0f), new Vector2(300f, 2f), found));
            s.Fill = 1.0; for (int i = 0; i < 10; i++) s.Forget(SnowField.FadeOver);
            Assert.AreEqual(0, s.Count); Assert.AreEqual(0, s.Tiles);
        }

        // What comes into a window counts only once it is done, and nothing near is ever taken for done that is not.
        [Test] public void Tiles_ThatCameIn_AreNotShown_BeforeTheyAreDone()
        {
            var t = new SnowTiles(SnowField.FineN, SnowField.FineStep, SnowField.FineTexel); float mid = 0.5f * SnowField.FineSide;
            t.MoveTo(new Vector2Int(-768, -768)); Assert.AreEqual(0f, t.Clear(Vector2.zero)); float last = -1f;
            for (int i; (i = t.Next(Vector2.zero, out float how)) >= 0; last = how) { Assert.GreaterOrEqual(how, last); Assert.LessOrEqual(t.Clear(Vector2.zero), how + 1e-4f); t.Done(i, 0.3f, 0.0); }
            Assert.AreEqual(mid, t.Clear(Vector2.zero), 1e-3f); Assert.AreEqual(0, t.Open);
            t.MoveTo(new Vector2Int(-640, -768)); Assert.AreEqual(12, t.Open);
            Assert.AreEqual(mid - 1.5f, t.Clear(new Vector2(1.5f, 0f)), 1e-3f, "as far as the strip that came in");
            t.MoveTo(new Vector2Int(-768, -768)); Assert.AreEqual(12, t.Open, "what went out and came back is not known either");
            while (t.Open > 0) t.Done(t.Next(Vector2.zero, out _), 0.3f, 0.0);
            t.Laid(0, 0.305f, false); Assert.AreEqual(0, t.Again); t.Laid(0, 0.32f, false); t.Laid(1, 0.3f, true); Assert.AreEqual(2, t.Again); Assert.AreEqual(mid, t.Clear(Vector2.zero), 1e-3f, "pressing again hides nothing");
            Assert.IsTrue(t.Ready(t.Next(Vector2.zero, out _)));
        }

        [Test] public void Prints_OnAMuchTroddenPlace_StayFew()
        {
            var s = new SnowPrints(20000); var r = new System.Random(1);
            for (int i = 0; i < 10000; i++) s.Add(At(3f * (float)r.NextDouble(), 3f * (float)r.NextDouble()));
            Assert.Less(s.Count, 1500);
        }

        // The trail far off is the same whether one watched it being made or comes back to it.
        [Test] public void Trail_IsThere_FromAfar_AndAfterComingBack()
        {
            var s = new SnowPrints(1000); var t = new SnowTrail(s);
            try
            {
                s.Add(At(0f, 0f)); t.Tick(Vector3.zero, 1f);
                for (int i = 0; i < 100; i++) { s.Add(At(100f, 0.5f * i)); t.Tick(Vector3.zero, 0.02f); }
                float seen = t.Get(100.2f, 20.2f); Assert.Greater(seen, 0.2f); Assert.AreEqual(0f, t.Get(110f, 20.2f));
                for (int x = 0; x <= 600; x += 20) t.Tick(new Vector3(x, 0f, 0f), 0.02f);
                Assert.AreEqual(0f, t.Get(600f, 20.2f));
                for (int x = 600; x >= 0; x -= 20) t.Tick(new Vector3(x, 0f, 0f), 0.02f);
                Assert.AreEqual(seen, t.Get(100.2f, 20.2f), 0.03f);
                s.Fill += SnowField.FadeOver; t.Tick(Vector3.zero, 0.02f);
                Assert.AreEqual(seen * Mathf.Exp(-1f), t.Get(100.2f, 20.2f), 0.03f);
            }
            finally { t.Dispose(); }
        }

        [Test] public void Mesh_FacesUp_AndCoversItsGroundOnce()
        {
            var m = SnowField.BuildMesh();
            try
            {
                Assert.AreEqual(4, m.subMeshCount);
                double cells = 0; for (int q = 0; q < 4; q++) cells += m.GetIndexCount(q);
                // 192^2 cells inside, three quarters of that in each of the next three rings, the last one cut at the reach
                int last = 2 * Mathf.CeilToInt(0.5f * (SnowField.Reach + 1f) / (8f * SnowField.Texel));
                Assert.AreEqual(6.0 * (192 * 192 + 3 * 0.75 * 192 * 192 + 4 * last * last - 96 * 96), cells);
            }
            finally { Object.DestroyImmediate(m); }
        }
    }
}
