using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Scripts/World: the ground of the World scene, as the terrain's chunks ask for it
    public class WorldGroundTests
    {
        // a coast that was under the sea after the ice age, hills behind it
        internal static SiteModel Coast(float atSea = 5f)
        {
            float Rise(int x, int z) => -10f + 6f * x + 6f * Mathf.Sin(x * 0.9f) * Mathf.Cos(z * 0.8f); var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f;
            return new SiteModel(SiteTests.World(Rise, 0.4f), SiteTests.Water(Rise, (x, z) => (byte)(x == 0 ? 1 : 0)), new SiteTests.Climate { atSea = atSea }, SoilTraits.FirstGuesses(), steepest, new SiteParams());
        }
        static WorldGround Ground(SiteModel m = null) => new WorldGround(m ?? Coast(), 600.3, 640.8, 0.5f);

        [Test] public void ARiverCutsThroughSvaberg()
        {
            float Rise(int x, int z) => 6f + 0.5f * x; var land = SiteTests.World(Rise, 0.4f); int w = land.width, d = land.depth; float c = land.cell; int row = (int)(640.8f / c); var kind = new byte[w * d]; for (int x = 1; x < w - 1; x++) kind[row * w + x] = 4;
            var r = new Rivers(w, d, c, kind, i => Rise(i % w, 0) - 1f, i => Rise(i % w, 0) - 2.5f, i => new Vector2(-1f, 0f), i => 24f); var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f;
            var m = new SiteModel(land.With(r), SiteTests.Water(Rise, (x, z) => (byte)(x == 0 ? 1 : 0)), new SiteTests.Climate { atSea = 5f }, SoilTraits.FirstGuesses(), steepest, new SiteParams()); var g = Ground(m); int rock = 0;
            for (int k = 0; k < 2000; k++) { float x = 3.1f * (k % 50 - 25), z = 3.7f * (k / 50 - 20); var p = r.At(g.x + x, g.z + z); if (p.edge > -1.5f) continue; if (m.RockAt(g.x + x, g.z + z).washed > 0.5f) rock++; Assert.Less(g.Height(x, z), p.level, $"{x}, {z}"); } Assert.Greater(rock, 50);
        }

        [Test] public void OnlyTheRockOfAPlaceIsTheRockOfThePlace()
        {
            var m = Coast(); int washed = 0; for (int k = 0; k < 60; k++) { double x = 420 + 17.3 * k, z = 500 + 11.1 * (k * 7 % 60); var s = m.At(x, z); var q = m.RockAt(x, z); Assert.AreEqual(s.height, q.height); Assert.AreEqual(s.raised.washed, q.washed); if (q.washed <= 0f) continue; washed++; Assert.AreEqual(s.raised.clay, q.clay); Assert.AreEqual(s.hollow, q.hollow); Assert.AreEqual(s.degrees, q.degrees); }
            Assert.Greater(washed, 5);
        }

        [Test] public void ItIsTheLandOfTheWorldWithItsSvaberg()
        {
            var m = Coast(); var g = Ground(m); float rock = 0f; for (int k = 0; k < 200; k++) { float x = 4f * (k % 20 - 10), z = 4f * (k / 20 - 5); double mx = g.x + x, mz = g.z + z; var q = m.RockAt(mx, mz); float land = m.world.Height(mx, mz), want = q.washed > 0f ? Mathf.Lerp(land, q.height, q.washed) + Svaberg.At(mx, mz, q).surface : land; Assert.AreEqual(want, g.Height(x, z), 1e-3f); rock = Mathf.Max(rock, Mathf.Abs(want - land)); }
            Assert.Greater(rock, 0.5f);
        }

        [Test] public void EveryThreadAndEveryOrderGetsTheSameGround()
        {
            var a = Ground(); var b = Ground(); var got = new float[4][]; var t = new Thread[4]; Vector2 At(int k) => new Vector2((k * 37 % 211) - 105.3f, (k * 53 % 197) - 98.7f);
            for (int w = 0; w < 4; w++) { int me = w; t[w] = new Thread(() => { var o = new float[600]; for (int k = 0; k < 600; k++) { int i = me % 2 == 0 ? k : 599 - k; var p = At(i); o[i] = a.Height(p.x, p.y, 0.5f * (1 << i % 5)); } got[me] = o; }); t[w].Start(); } foreach (var k in t) k.Join();
            for (int k = 0; k < 600; k++) { var p = At(k); float h = b.Height(p.x, p.y, 0.5f * (1 << k % 5)); for (int w = 0; w < 4; w++) Assert.AreEqual(h, got[w][k]); }
        }

        [Test] public void ChunksBesideEachOtherMeet()
        {
            var f = ScriptableObject.CreateInstance<WorldGroundField>(); f.ground = Ground(); foreach (float step in new[] { 0.5f, 1f, 4f }) { float[] a = new float[33 * 2 * 33], b = new float[33 * 2 * 33]; float w = 32f * step; f.SampleGrid(new Vector3(-w, 0f, 0f), 33, 2, 33, step, a); f.SampleGrid(new Vector3(0f, 0f, 0f), 33, 2, 33, step, b); for (int z = 0; z < 33; z++) Assert.AreEqual(a[z * 66 + 32], b[z * 66]); }
        }

        [Test] public void AChunkThatIsLeftOutHadNoGroundInIt()
        {
            var g = Ground(); int left = 0, kept = 0; var from = new Thread(() =>
            {
                foreach (int level in new[] { 0, 2, 4 }) { float step = 0.5f * (1 << level), w = 32f * step; for (int i = -2; i < 2; i++) for (int j = -2; j < 2; j++) for (int y = -4; y < 6; y++) { var low = new Vector3(i * w, y * w, j * w); if (!g.Misses(low, low + Vector3.one * w)) { kept++; continue; } left++;
                    foreach (float s in new[] { step, 0.5f * step }) { bool over = false, under = false; int n = Mathf.RoundToInt(w / s); for (int k = 0; k <= n * 3; k++) { float a = g.Height(low.x + (k * 7 % (n + 1)) * s, low.z + (k * 5 % (n + 1)) * s, s); over |= a > low.y; under |= a < low.y + w; } if (over && under) { left = -100000; } } } }
            }); from.Start(); from.Join(); Assert.Greater(left, 50); Assert.Greater(kept, 20);
        }

        [Test] public void FarOffItIsSmootherButAsHigh()
        {
            var g = Ground(); float H(float x, float z, float fine) => g.Exact(x, z, fine); float Rough(float fine) { float sum = 0f; for (int k = 0; k < 300; k++) { float x = 16f * (k % 20) - 160f, z = 16f * (k / 20) - 120f; sum += Mathf.Abs(H(x + 8f, z, fine) - 2f * H(x, z, fine) + H(x - 8f, z, fine)); } return sum / 300f; } float Mean(float fine) { float sum = 0f; for (int k = 0; k < 900; k++) sum += H(16f * (k % 30) - 240f, 16f * (k / 30) - 240f, fine); return sum / 900f; }
            Assert.Less(Rough(8f), Rough(0f)); Assert.AreEqual(Mean(0f), Mean(8f), 0.6f);
        }

        [Test] public void BareRockIsRockAndWhatLiesInItsCracksIsNot()
        {
            var m = Coast(); var g = Ground(m); int bare = 0, soft = 0; for (int k = 0; k < 900; k++)
            {
                float x = 7f * (k % 30 - 15), z = 7f * (k / 30 - 15); var q = m.RockAt(g.x + x, g.z + z); if (q.washed < 0.95f) continue; float soil = Svaberg.At(g.x + x, g.z + z, q).soil, h = g.Height(x, z); if (soil == 0f) { bare++; Assert.IsTrue(WorldGround.Hard(g.KindAt(new Vector3(x, h, z)))); } else if (soil > 0.4f) { soft++; Assert.IsFalse(WorldGround.Hard(g.KindAt(new Vector3(x, h, z)))); Assert.IsTrue(WorldGround.Hard(g.KindAt(new Vector3(x, h - soil - 0.5f, z)))); }
            }
            Assert.Greater(bare, 20); Assert.Greater(soft, 5);
        }

        [Test] public void UnderTheSoilThereIsRock()
        {
            var m = Coast(25f); var g = Ground(m); int soft = 0; for (int k = 0; k < 400; k++) { float x = 7f * (k % 20 - 10), z = 7f * (k / 20 - 10), h = g.Height(x, z); if (m.RockAt(g.x + x, g.z + z).washed > 0f || WorldGround.Hard(g.KindAt(new Vector3(x, h, z)))) continue; soft++; Assert.IsTrue(WorldGround.Hard(g.KindAt(new Vector3(x, h - 12f, z)))); }
            Assert.Greater(soft, 20);
        }

        [Test] public void DiggingIsEasyInSandAndNextToNothingInRock()
        {
            var f = ScriptableObject.CreateInstance<WorldGroundField>(); f.ground = Ground(); f.types = new GroundType[GroundMix.Count]; for (int i = 0; i < f.types.Length; i++) { f.types[i] = ScriptableObject.CreateInstance<GroundType>(); f.types[i].hardness = WorldGround.Hard((SiteGround)i) ? 1f : 0.05f; }
            var p = Vector3.zero; bool rock = false, loose = false; for (int k = 0; k < 900; k++) { p = new Vector3(7f * (k % 30 - 15), 0f, 7f * (k / 30 - 15)); p.y = f.ground.Height(p.x, p.z); bool hard = WorldGround.Hard(f.ground.KindAt(p)); rock |= hard; loose |= !hard; Assert.AreEqual(hard ? 1f : 0.05f, f.SurfaceHardness(p)); Assert.AreSame(f.types[(int)f.ground.KindAt(p)], f.GroundAt(p, Vector3.up)); } Assert.IsTrue(rock && loose);
            Assert.Greater(WorldScene.Ease(0.05f), WorldScene.Ease(0.3f)); Assert.AreEqual(1f, WorldScene.Ease(0.3f), 0.01f); Assert.Less(WorldScene.Ease(1f), 0.1f); Assert.Greater(WorldScene.Ease(1f), 0f);
        }

        // where nearer land lies over the far land, that is sunk below the lowest of its neighbours, so it never hangs outside a wall
        [Test] public void FarLandHangsOnNoWall()
        {
            var g = Ground(); var m = WorldFarLand.Middle(0, new Vector2(333f, -120f)); var p = WorldFarLand.Points(g, 0, m); var u = WorldFarLand.Under(g, 0, m); int n = 2 * WorldFarLand.Half + 1; float most = 0f;
            for (int j = 1; j < n - 1; j++) for (int i = 1; i < n - 1; i++) { int k = j * n + i; most = Mathf.Max(most, u[k]); float y = p[k].y - u[k] - 0.01f; for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) if (y > p[k + b * n + a].y) Assert.Fail("hangs over its neighbour"); } Assert.Greater(most, 0.5f);
        }
        [Test] public void TheFarLandIsTheSameGround()
        {
            var g = Ground(); foreach (int ring in new[] { 0, 2 }) { var m = WorldFarLand.Middle(ring, new Vector2(333f, -120f)); var p = WorldFarLand.Points(g, ring, m); int side = 2 * WorldFarLand.Half + 1; float c = WorldFarLand.Cell(ring); Assert.AreEqual(side * side + 4 * side, p.Length); for (int k = 0; k < side * side; k += 997) { Assert.AreEqual((k % side - WorldFarLand.Half) * c, p[k].x); Assert.AreEqual(g.Height(m.x + p[k].x, m.y + p[k].z, c), p[k].y, 1e-3f); } }
        }

        [Test] public void TheFarLandComesRoughlyFirst()
        {
            var g = Ground(); int side = 2 * WorldFarLand.Half + 1; var m = WorldFarLand.Middle(1, new Vector2(333f, -120f)); var p = WorldFarLand.Points(g, 1, m, true); Assert.AreEqual(side * side + 4 * side, p.Length); float c = WorldFarLand.Cell(1);
            for (int j = 0; j < side; j += 32) for (int i = 0; i < side; i += 32) { var q = p[j * side + i]; Assert.AreEqual((i - WorldFarLand.Half) * c, q.x); Assert.AreEqual((j - WorldFarLand.Half) * c, q.z); Assert.AreEqual(g.Height(m.x + q.x, m.y + q.z, 4f * c), q.y, 1e-3f); }
            // all roughly, then the nearest, the others when the chunks are there or you have moved, from near to far
            var there = new bool[WorldFarLand.Rings]; var fine = new bool[WorldFarLand.Rings]; for (int i = 0; i < there.Length; i++) { Assert.AreEqual(i, WorldFarLand.Next(there, fine, _ => false, false, out bool rough)); Assert.IsTrue(rough); there[i] = true; }
            Assert.AreEqual(0, WorldFarLand.Next(there, fine, _ => false, false, out _)); fine[0] = true; Assert.AreEqual(-1, WorldFarLand.Next(there, fine, _ => false, false, out _)); Assert.AreEqual(2, WorldFarLand.Next(there, fine, i => i == 2, false, out _)); fine[0] = false; for (int i = 0; i < there.Length; i++) { Assert.AreEqual(i, WorldFarLand.Next(there, fine, _ => false, true, out bool rough)); Assert.IsFalse(rough); fine[i] = true; }
            Assert.AreEqual(-1, WorldFarLand.Next(there, fine, _ => false, true, out _)); Assert.AreEqual(3, WorldFarLand.Next(there, fine, i => i == 3, true, out _));
        }
        // the far land makes room only for chunks that are made
        [Test] public void TheGroundKnowsWhenItsChunksAreMade()
        {
            var g = Ground(); Assert.IsFalse(g.Quiet(0)); g.Filling(1); System.Threading.Thread.Sleep(40); Assert.IsFalse(g.Quiet(10)); g.Filling(-1); Assert.IsFalse(g.Quiet(5000)); System.Threading.Thread.Sleep(40); Assert.IsTrue(g.Quiet(10));
        }
        [Test] public void PaintingStopsWhenYouHaveLeft()
        {
            var g = Ground(); int asked = 0; WorldGroundPaint.Paint(g, new Color32[GroundMix.Count], Vector2.zero, 128f, 16f, 64, () => { System.Threading.Interlocked.Increment(ref asked); return true; }); Assert.LessOrEqual(asked, 8);
        }

        [Test] public void NoHoleOfTheFarLandIsEverOpen()
        {
            var r = new System.Random(3); var middle = new Vector2[WorldFarLand.Rings]; var you = Vector2.zero; for (int i = 0; i < middle.Length; i++) middle[i] = WorldFarLand.Middle(i, you);
            for (int step = 0; step < 20000; step++)
            {
                you += new Vector2((float)r.NextDouble() - 0.45f, (float)r.NextDouble() - 0.52f) * 300f; for (int i = 0; i < middle.Length; i++) if (WorldFarLand.Moved(i, middle[i], you)) middle[i] = WorldFarLand.Middle(i, you);
                for (int i = 1; i < middle.Length; i++) { float hole = 56 * WorldFarLand.Cell(i), over = WorldFarLand.Half * WorldFarLand.Cell(i - 1); var d = middle[i] - middle[i - 1]; Assert.LessOrEqual(Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y)) + hole, over); }
                var c = WorldFarLand.Chunks(new Vector3(you.x, 0f, you.y), 6, 6, 16f); Assert.AreEqual(1536f, c.z); Assert.Less(Mathf.Max(Mathf.Abs(you.x - c.x), Mathf.Abs(you.y - c.y)), 529f);      // a chunk of each size on every side: 16 + 32 + ... + 512 of the 1536 m
            }
        }

        [Test] public void ThePicturesKnowHowDeepTheSeaIs()
        {
            Assert.AreEqual(0, WorldGroundPaint.Deep(3f)); Assert.AreEqual(255, WorldGroundPaint.Deep(-64f)); Assert.AreEqual(128, WorldGroundPaint.Deep(-16f));
            var g = Ground(); var o = WorldGroundPaint.Paint(g, new Color32[GroundMix.Count], new Vector2(-560f, 0f), 128f, 16f, 64); bool sea = false, land = false; foreach (var c in o) { sea |= c.a > 20; land |= c.a == 0; } Assert.IsTrue(sea); Assert.IsTrue(land);
        }

        // Asked millions of times while land loads: what is there already must cost no memory, or cleaning up stops the game
        [Test] public void AskingForKnownGroundTakesNoMemory()
        {
            var g = Ground(); float sum = 0f; void Ask() { for (int k = 0; k < 10000; k++) sum += g.Height(5f + 16f * (k & 1), 5f); } Ask(); long from = System.GC.GetAllocatedBytesForCurrentThread(); Ask(); long took = System.GC.GetAllocatedBytesForCurrentThread() - from;
            Assert.Less(took / 10000f, 1f, "bytes for each time it was asked, " + sum);
        }

        // While land is loading, more is worked out than is kept. What you stand on must not go: the main thread would have to make it again, and the game stands still
        [Test] public void TheGroundYouStandOnIsKept() { Assert.IsTrue(StaysUnder(true)); Assert.IsFalse(StaysUnder(false), "without the rule it is thrown away: or this shows nothing"); }
        static bool StaysUnder(bool keep)
        {
            bool was = WorldGround.KeepsAhead; WorldGround.KeepsAhead = keep;
            try
            {
                var g = Ground(); g.keeps = 60; g.Height(5f, 5f); int next = 0; var all = new Thread[2];
                for (int k = 0; k < all.Length; k++) { all[k] = new Thread(() => { int n; while ((n = Interlocked.Increment(ref next)) < 200) g.Height(100f + 16f * (n % 14) + 1f, 100f + 16f * (n / 14) + 1f); }) { IsBackground = true }; all[k].Start(); } foreach (var t in all) t.Join();
                var tiles = (System.Collections.IDictionary)typeof(WorldGround).GetField("_tiles", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(g); return tiles.Contains((0, 0, 0));
            }
            finally { WorldGround.KeepsAhead = was; }
        }

        [Test] public void OnlyWhatIsWorkedOutIsKnown()
        {
            var g = Ground(); Assert.IsFalse(g.Known(5f, 5f, out _)); float far = g.Height(5f, 5f, 8f); Assert.IsTrue(g.Known(5f, 5f, out float h)); Assert.AreEqual(far, h); float near = g.Height(5f, 5f); Assert.IsTrue(g.Known(5f, 5f, out h)); Assert.AreEqual(near, h);
        }

        [Test] public void AimingMeetsTheGroundYouSee()
        {
            float Hill(float x, float z, float s) => x > 4000f ? 300f : x > 3000f ? 0.3f * (x - 3000f) : -20f; var eye = new Vector3(0f, 10f, 0f);
            Assert.IsTrue(WorldAim.Meets(Hill, eye, new Vector3(1f, 0.02f, 0f), 48000f, out var hit)); Assert.AreEqual(0.3f * (hit.x - 3000f), hit.y, 0.5f); Assert.AreEqual(3250f, hit.x, 5f);
            Assert.IsTrue(WorldAim.Meets(Hill, eye, new Vector3(1f, -0.1f, 0f), 48000f, out hit)); Assert.AreEqual(0f, hit.y, 0.05f); Assert.AreEqual(100f, hit.x, 0.5f);      // the sea, not its bed
            Assert.IsFalse(WorldAim.Meets(Hill, eye, new Vector3(-1f, 0.01f, 0f), 48000f, out _)); Assert.IsFalse(WorldAim.Meets(Hill, eye, Vector3.up, 48000f, out _));
            var g = Ground(); float h = g.Height(0f, 0f); Assert.IsTrue(WorldAim.Meets(g.Height, new Vector3(0f, Mathf.Max(h, 0f) + 30f, 0f), new Vector3(0.4f, -1f, 0.2f), 5000f, out hit)); Assert.AreEqual(Mathf.Max(0f, g.Height(hit.x, hit.z)), hit.y, 0.3f);
        }

        [Test] public void TheMapGoesWhereItIsClicked()
        {
            var world = new Vector2(133000f, 75000f); var frame = new Rect(20f, 44f, 1330f, 750f); var view = new Rect(0f, 0f, world.x, world.y); var spot = new Vector2(90000f, 20000f);
            var gui = WorldMap.On(view, frame, spot); Assert.Less((WorldMap.At(view, frame, gui) - spot).magnitude, 1f); var near = WorldMap.Zoomed(view, spot, 0.2f, world); Assert.Less((WorldMap.On(near, frame, spot) - gui).magnitude, 0.1f); Assert.AreEqual(0.2f * world.x, near.width, 1f);
            var o = WorldMap.Zoomed(new Rect(-5000f, 70000f, 20000f, 11278f), Vector2.zero, 1f, world); Assert.GreaterOrEqual(o.x, 0f); Assert.LessOrEqual(o.yMax, world.y + 1f);
        }

        // The sky's day and the weather's clock are of one season: a day of the world is 7.6 of the sky's
        [Test] public void TheWeatherHasTheDateOfTheSky()
        {
            foreach (float day in new[] { 1f, 60f, 79.6f, 80f, 171f, 266f, 355f, 366f }) foreach (float hour in new[] { 0f, 6.5f, 11.72f, 23.9f })
            {
                double c = WorldScene.ClockAt(day, hour, 1440.0, 48.0); Assert.GreaterOrEqual(c, 0.0); var m = SkyCelestial.FromClock(c, 1440.0, 48.0, 0.0);
                Assert.Less(Mathf.Abs(Mathf.DeltaAngle((float)SkyCelestial.DayOfYear(m) / 365.2425f * 360f, day / 365.2425f * 360f)), 4.8f, $"day {day}"); Assert.AreEqual(hour, SkyCelestial.HourOf(c, 1440.0), 0.01, $"hour {hour}");
            }
            Assert.IsFalse(WorldScene.OtherDay(171f, 171.4f)); Assert.IsFalse(WorldScene.OtherDay(366f, 1f)); Assert.IsFalse(WorldScene.OtherDay(171f, 172f)); Assert.IsTrue(WorldScene.OtherDay(171f, 20f)); Assert.IsTrue(WorldScene.OtherDay(5f, 360f));
        }

        [Test] public void BeyondTheMapThereIsDeepSea()
        {
            var g = Ground(); float w = (float)(g.sites.world.SizeX - g.x); Assert.Less(g.Height(w + 4000f, 0f, 8f), -200f); Assert.Less(g.Height(0f, (float)-g.z - 4000f, 8f), -200f); Assert.AreEqual(g.Beyond(g.x, g.z), 0f);
            var o = WorldGroundPaint.Paint(g, new Color32[GroundMix.Count], new Vector2(w + 4000f, 0f), 128f, 16f, 32); foreach (var c in o) Assert.AreEqual(255, c.a);
        }
    }
}
