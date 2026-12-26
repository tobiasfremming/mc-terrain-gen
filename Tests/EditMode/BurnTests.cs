using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Burnt wood changes its shape: BurnShape, BurnSkin, Item.BreakOff. Plain sums, no scene.
    public class BurnTests
    {
        static readonly Quaternion kStill = new Quaternion(0, 0, 0, 1);
        static Item Log(float l = 1.2f, float r = 0.06f) { var it = Item.Wood(l, r, 0.85f * r, 0.12f, 5); it.Skin(); return it; }
        static float Turned(Item it) => Mathf.Acos(Mathf.Clamp(Vector3.Dot(it.skin.Way(0).normalized, it.skin.Way(it.skin.n - 1).normalized), -1f, 1f)) * Mathf.Rad2Deg;

        [Test] public void Skin_OfFreshWoodChangesNothing()
        {
            var it = Log(); for (int i = 0; i <= 8; i++) { Assert.Less((it.skin.now[i] - new Vector4(it.skin.rest[i].x, it.skin.rest[i].y, it.skin.rest[i].z, 0f)).magnitude, 1e-5f); } Assert.AreEqual(1f, it.Thin); Assert.AreEqual(8, it.chain.Length);
        }
        [Test] public void Bend_ThinWoodCurlsTowardsTheHeatALogHardly()
        {
            foreach (float r in new[] { 0.004f, 0.012f, 0.06f })
            {
                var it = Log(0.5f, r); Vector3 was = it.skin.Middle(4); for (int k = 1; k <= 50; k++) for (int i = 0; i < 8; i++) it.skin.Set(i, k * 0.02f, 600f, k * 0.008f, Vector3.right); it.Follow();
                float deg = Turned(it), to = 0.5f * (it.skin.now[0].x + it.skin.now[8].x) - it.skin.now[4].x; System.Console.WriteLine($"radius {1000f * r:F0} mm: ends turned {deg:F0} deg, {100f * to:F1} cm towards the heat"); if (r < 0.02f) Assert.Greater(to, 0f); if (r > 0.05f) Assert.Less(deg, 6f); else Assert.Greater(deg, 25f);
            }
        }
        // Sticks of 1 to 3 cm bow visibly once charred, before half of the wood is gone.
        [Test] public void Sticks_BowBeforeTheyAreHalfGone()
        {
            foreach (float r in new[] { 0.005f, 0.01f, 0.015f })
            {
                var it = Log(0.6f, r); for (int k = 1; k <= 40; k++) for (int i = 0; i < 8; i++) it.skin.Set(i, k * 0.025f, 650f, k * 0.01f, Vector3.right); it.Follow();
                Vector3 a = it.skin.now[0], b = it.skin.now[8], m = it.skin.now[4]; Assert.Greater((m - 0.5f * (a + b)).magnitude / 0.6f, 0.05f, "radius " + r);
            }
        }
        // A log over embers in its middle: gets thin there, breaks there, and both halves stay where they were.
        [Test] public void Log_BurnsThroughWhereItIsHotAndBreaksInPlace()
        {
            var it = Log(); it.skin.down = Vector3.right; it.skin.sag = 1f; for (int i = 0; i < 8; i++) { it.skin.bare[i] = i == 3 || i == 4 ? 40e3f : i == 2 || i == 5 ? 12e3f : 0f; it.skin.toward[i] = Vector3.right; }
            float worst = 0f; int at = 0, steps = 0; var was = new Vector4[9]; float full = it.woodAtFirst; while (at == 0 && ++steps < 2000)
            {
                it.skin.now.CopyTo(was, 0); it.state.wood = full * (1f - 0.0005f * steps); it.skin.Spread(0.0005f * steps, Mathf.Min(1f, 0.004f * steps), 800f, true, Vector3.up); it.Follow(); for (int i = 0; i <= 8; i++) worst = Mathf.Max(worst, ((Vector3)(it.skin.now[i] - was[i])).magnitude); at = it.skin.Weakest(out _);
            }
            float sum = 0f; for (int i = 0; i < 8; i++) sum += it.skin.gone[i] * it.skin.Share(i, i + 1); Assert.AreEqual(0.0005f * steps, sum, 0.002f, "no wood lost in the books"); Assert.That(at, Is.InRange(3, 5)); Assert.Less(it.skin.gone[0], 0.45f); Assert.Less(worst, 0.004f, "no jump");
            System.Console.WriteLine($"breaks before piece {at} with {100f * it.Left:F0} % of the wood left; ends turned {Turned(it):F0} deg; most in one step {1000f * worst:F1} mm");
            var before = (ItemCapsule[])it.chain.Clone(); float wood = it.state.wood; var o = it.BreakOff(at, out _, out _, out _, out float s0, out float s1); Assert.AreEqual(wood, it.state.wood + o.state.wood, 1e-4f); Assert.AreEqual(1.2f, it.length + o.length, 1e-4f);
            for (int i = 0; i < 8; i++) { var now = i < at ? it.chain[i] : o.chain[i - at]; Vector3 s = Vector3.up * (i < at ? s0 : s1); Assert.Less((now.a + s - before[i].a).magnitude + (now.b + s - before[i].b).magnitude, 1e-3f, "piece " + i); Assert.AreEqual(before[i].ra, now.ra, 1e-4f); }
            o.Follow(); Assert.Less((o.chain[0].a + Vector3.up * s1 - before[at].a).magnitude, 1e-3f, "and stay so");
        }
        // The fire has measured: hot at the thick end, cool at the thin one.
        [Test] public void Log_StaysBarkWhereTheFireMeasuresItCool()
        {
            var it = Log(); float full = it.woodAtFirst; for (int k = 1; k <= 800; k++) { it.state.wood = full * (1f - 0.0005f * k); it.state.heat = 700f; it.Burnt(new Vector4(760f, 700f, 300f, 150f), Mathf.Min(1f, 0.01f * k) * Vector4.one, true, Vector3.right, Vector3.up); }
            var s = it.skin; float sum = 0f; for (int i = 0; i < 8; i++) sum += s.gone[i] * s.Share(i, i + 1); Assert.AreEqual(0.4f, sum, 0.002f, "no wood lost in the books"); System.Console.WriteLine($"measured: gone {s.gone[0]:F2} .. {s.gone[7]:F2}, charred {s.charred[0]:F2} .. {s.charred[7]:F2}, heat {s.heat[0]:F0} .. {s.heat[7]:F0}");
            Assert.Greater(s.charred[0], 0.95f); Assert.Less(s.charred[7], 0.35f); Assert.Greater(s.gone[0], 3f * s.gone[7]); Assert.Greater(s.heat[0], 550f); Assert.Less(s.heat[7], 200f); Assert.Greater(s.toward[0].x, 0.9f);
        }
        // Its far end chars at last too: it keeps its shape and place, and does not swing round.
        [Test] public void Stick_DoesNotSwingRoundWhenAllOfItHasCharred()
        {
            var it = Log(0.9f, 0.009f); float worst = 0f; var was = new Vector4[9]; for (int k = 0; k < 800; k++) { it.skin.now.CopyTo(was, 0); for (int i = 0; i < 8; i++) { float c = Mathf.Clamp01((k - 90f * (7 - i)) / 100f); it.skin.Set(i, c, 600f, 0.4f * c, Vector3.right); } it.Follow(); for (int i = 0; i <= 8; i++) worst = Mathf.Max(worst, ((Vector3)(it.skin.now[i] - was[i])).magnitude); }
            System.Console.WriteLine($"long stick: most in one step {1000f * worst:F1} mm"); Assert.Less(worst, 0.012f); var end = it.skin.now[8]; for (int k = 0; k < 2000; k++) it.Follow(); Assert.Less((it.skin.now[8] - end).magnitude, 2e-3f, "and lies still afterwards");
        }
        [Test] public void Torch_ItsTipBendsUpAndTheRestStays()
        {
            var it = Log(0.8f, 0.008f); it.Split(); for (int k = 1; k <= 60; k++) { for (int i = 5; i < 8; i++) { it.along[i].charred = k / 60f; it.along[i].heat = 700f; it.along[i].wood = it.first[i] * (1f - 0.4f * k / 60f); } it.Weather(Vector3.right); }
            Assert.Greater(it.chain[7].b.x, 0.01f); Assert.Less(Mathf.Abs(it.chain[0].a.x) + Mathf.Abs(it.chain[2].a.x), 0.01f); System.Console.WriteLine($"torch tip {100f * it.chain[7].b.x:F0} cm up, the hand's end moved {1000f * ((Vector3)it.chain[0].a - (Vector3)it.skin.rest[0]).magnitude:F1} mm");
        }
        // Ash comes from what is charred through, not from a fire that has only just begun; and two squares agree on the edge they share.
        [Test] public void AshFollowsTheWoodThatIsGone()
        {
            Assert.AreEqual(0f, AshTile.Falls(0.3f)); Assert.Greater(AshTile.Falls(0.9f), 0.8f); var a = new AshTile(); var b = new AshTile(); a.Clear(0, 0, 0f); b.Clear(1, 0, 0f); a.Add(1.15f, 0.6f, 0.3f, 0f, 0.1f, 700f); b.Add(1.15f, 0.6f, 0.3f, 0f, 0.1f, 700f);
            float sum = 0f; const int n = AshTile.N; for (int z = 0; z < n; z++) { Assert.AreEqual(a.kg[z * n + n - 1], b.kg[z * n], 1e-4f); Assert.AreEqual(a.burnt[z * n + n - 1], b.burnt[z * n], 1e-4f); for (int x = 0; x < n; x++) sum += a.kg[z * n + x] + (x > 0 ? b.kg[z * n + x] : 0f); }
            Assert.AreEqual(0.1f, sum * AshTile.Cell * AshTile.Cell, 0.01f);
        }
        // Where flames lick a lone log it is 700 to 760 deg C: that must be seen (it was not); what is below 600 further out stays dark.
        [Test] public void FlamingCharShowsItsGlow() { Assert.Greater(BurnSkin.Seen(715f, true), 800f); Assert.Less(BurnSkin.Seen(560f, true), 590f); Assert.AreEqual(850f, BurnSkin.Seen(950f, true)); }
    }
}
