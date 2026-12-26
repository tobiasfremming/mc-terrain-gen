using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public sealed class MetalTests
    {
        static MetalBar OnTwoStones(float share = 1f)
        {
            var b = new MetalBar(1.4f, 0.025f, 0.025f, 0f, false, MetalStuff.WroughtIron); for (int i = 0; i < b.n; i++) b.gap[i] = Mathf.Abs(Mathf.Abs(b.p[i].x) - 0.5f) < 0.5f * b.step + 1e-4f ? 0f : 0.4f; return b;
        }
        static MetalHit Down(float J, float x = 0f) => new MetalHit { at = new Vector3(x, 0.0125f, 0f), way = Vector3.down, energy = J, radius = 0.03f, mass = 8f };

        [Test] public void ABarBendsMoreWithEveryBlowAndKeepsItsLength()
        {
            var b = OnTwoStones(); Assert.AreEqual(0f, b.Blow(Down(8f)), "a tap only springs back"); float last = 0f;
            for (int i = 0; i < 4; i++) { float a = b.Blow(Down(300f)); Assert.Greater(a, 0.05f); Assert.Less(a, 0.8f); float low = 0f; foreach (var p in b.p) low = Mathf.Min(low, p.y); Assert.Less(low, last - 0.005f); last = low; }
            Assert.AreEqual(1.4f, b.Length(), 0.014f); int near = 0; for (int i = 0; i < b.n - 1; i++) if (b.turned[i] > 0.01f) near++; Assert.Less(near, b.n / 2, "it bends where it was struck, not all along"); Assert.Greater(near, 1);
            // twice the energy, more bend; what lies on the ground does not bend
            float one = OnTwoStones().Blow(Down(150f)), two = OnTwoStones().Blow(Down(300f)); Assert.Greater(two, 1.5f * one); var flat = OnTwoStones(); for (int i = 0; i < flat.n; i++) flat.gap[i] = 0f; Assert.AreEqual(0f, flat.Blow(Down(300f)));
        }
        [Test] public void APostFixedInTheGroundBendsAtItsFoot()
        {
            var b = new MetalBar(1.6f, 0.036f, 0.036f, 0f, false, MetalStuff.WroughtIron); for (int i = 0; i < b.n; i++) { b.gap[i] = 1f; b.fast[i] = i < b.n / 5; } Vector3 foot = b.p[0]; Assert.Greater(b.Blow(new MetalHit { at = new Vector3(0.7f, 0f, 0f), way = Vector3.forward, energy = 500f, radius = 0.03f, mass = 8f }), 0.05f); Assert.AreEqual(0f, (b.p[0] - foot).magnitude, 1e-5f); Assert.Greater(b.p[b.n - 1].z, 0.05f); Assert.Greater(b.turned[b.n / 5], b.turned[b.n / 2]); Assert.AreEqual(1.6f, b.Length(), 0.016f);
        }
        [Test] public void ADentIsDeeperWithMoreEnergyAndAThinnerSheet()
        {
            float Deep(float J, float thin, int blows, out float litres) { var s = new MetalShapes().Sheet(1.2f, 1.2f, thin, 0.05f).Skin(MetalStuff.Steel, thin); s.deepest = 0.3f; float d = 0f; for (int i = 0; i < blows; i++) { float now = s.Dent(new MetalHit { at = new Vector3(0.1f, 0.05f, -0.5f * thin), way = Vector3.forward, energy = J, radius = 0.03f, mass = 8f, room = 1f }, 0.8f, 3u); Assert.Greater(now, d); d = now; } litres = 0f; for (int t = 0; t < s.tris; t += 3) litres += Vector3.Dot(s.p[s.tri[t]], Vector3.Cross(s.p[s.tri[t + 1]], s.p[s.tri[t + 2]])) / 6f; return d; }
            float weak = Deep(80f, 0.0015f, 1, out _), strong = Deep(300f, 0.0015f, 1, out float v), thick = Deep(300f, 0.003f, 1, out _), three = Deep(300f, 0.0015f, 3, out _); Assert.Greater(strong, 1.5f * weak); Assert.Less(thick, strong); Assert.Greater(three, 1.4f * strong); Assert.Less(three, 3f * strong); Assert.Less(strong, 0.08f);
            Assert.AreEqual(1.2f * 1.2f * 0.0015f, v, 0.0006f, "the sheet has as much metal as before");
            var on = new MetalShapes().Sheet(1f, 1f, 0.002f, 0.1f).Skin(MetalStuff.Steel, 0.002f); Assert.AreEqual(0f, on.Dent(new MetalHit { at = Vector3.zero, way = Vector3.forward, energy = 300f, radius = 0.03f, mass = 8f }, 0.8f, 1u), "it lies on the ground");
        }
        [Test] public void ABlastBucklesASheetHeatSoftensABarAndTooMuchTearsBoth()
        {
            float Gone(float push, out float hole, out int bad) { var s = new MetalShapes().Sheet(1.2f, 1.2f, 0.0015f, 0.05f).Skin(MetalStuff.Steel, 0.0015f); float d = s.Buckle(new Vector3(0f, 0.1f, -1f), push, 0.7f, 3u); hole = s.Ripped(out _); bad = 0; foreach (var p in s.p) if (float.IsNaN(p.x + p.y + p.z) || p.magnitude > 1.5f) bad++; foreach (int k in s.tri) if (k >= s.count) bad++; return d; }
            Assert.AreEqual(0f, Gone(5f, out _, out _), "it only shakes"); float one = Gone(350f, out float h1, out int b1), three = Gone(800f, out float h3, out int b3); Gone(2600f, out float big, out int b9); Assert.Greater(one, 0.02f); Assert.Greater(three, 1.8f * one); Assert.AreEqual(0f, h1 + h3); Assert.Greater(big, 0.1f); Assert.AreEqual(0, b1 + b3 + b9);
            // red hot it sags under its own weight; warm it does not
            float Sags(float hot) { var b = OnTwoStones(); b.soft = new float[b.n]; for (int i = 0; i < b.n; i++) b.soft[i] = MetalStuff.WroughtIron.Creeps(hot); float a = 0f; for (int i = 0; i < 20; i++) a += b.Weigh(Vector3.down, new float[b.n], 0.05f); return a; }
            Assert.AreEqual(0f, Sags(400f)); Assert.Greater(Sags(900f), 0.1f);
            // to and fro until it parts: the two are as long and as heavy as the one
            var post = new MetalBar(1.6f, 0.036f, 0.036f, 0f, false, MetalStuff.WroughtIron); for (int i = 0; i < post.n; i++) { post.gap[i] = 1f; post.fast[i] = i < post.n / 5; } int torn = -1; for (int i = 0; i < 80 && torn < 0; i++) { post.Blow(new MetalHit { at = post.p[post.n / 2], way = i % 2 == 0 ? Vector3.forward : Vector3.back, energy = 900f, radius = 0.03f, mass = 8f }); torn = post.Torn(); }
            Assert.GreaterOrEqual(torn, 2); MetalBar low = post.Rest(torn, true), high = post.Rest(torn, false); Assert.IsTrue(low.Fast); Assert.IsFalse(high.Fast); Assert.AreEqual(1.6f, low.length + high.length + post.step, 1e-3f); Assert.AreEqual(post.mass, low.mass + high.mass, 0.05f * post.mass);
        }
    }
}
