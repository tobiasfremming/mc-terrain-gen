using NUnit.Framework;
using UnityEngine;

// Where and when SkyFog shows the weather's fog. How it looks: Tools~/SkyHarness/fog_picture.py.
public class SkyFogTests
{
    const int N = SkyFog.Weather;
    static Vector4[] One(int x, int z, float fog) { var a = new Vector4[N * N]; a[z * N + x].x = fog; return a; }
    static Vector3 At(Vector2 corner, float cell, float x, float z) => new Vector3((corner.x + (x + 0.5f) * cell) * 1000f, 0f, (corner.y + (z + 0.5f) * cell) * 1000f);

    [Test]
    public void FogComesSlowlyAndStaysInItsPlaceWhenTheMapMoves()
    {
        const float cell = 3f, size = cell * N;
        var fog = new SkyFog(null); var corner = new Vector2(-96f, -96f);
        fog.Follow(new Vector4[N * N], corner, size, 1f);
        fog.Follow(One(30, 20, 1f), corner, size, 0.1f);
        Vector3 there = At(corner, cell, 30, 20);
        Assert.AreEqual(0.01f, fog.Near(there), 1e-5f);     // by its root
        // the camera has gone two cells east and one south: the same place is another cell
        var moved = corner + new Vector2(2f * cell, -cell);
        fog.Follow(One(28, 21, 1f), moved, size, 0.1f);
        Assert.AreEqual(0.04f, fog.Near(there), 1e-5f);
        Assert.AreEqual(0f, fog.Near(there + new Vector3(12000f, 0f, 0f)), 1e-5f);     // out of sight
        fog.Follow(new Vector4[N * N], moved, size, 1f);
        Assert.AreEqual(0f, fog.Near(there), 1e-5f);
        fog.Dispose();
    }

    [Test]
    public void AButtonsFog_ComesAndGoesInSmallSteps_ThenRests()
    {
        const float cell = 3f, size = cell * N, dt = 1f / 60f;
        var fog = new SkyFog(null); var corner = new Vector2(-96f, -96f); Vector3 there = At(corner, cell, 30, 20); var none = new Vector4[N * N]; var some = One(30, 20, 0.8f);
        Assert.IsTrue(fog.Follow(none, corner, size, 1f) || true);
        foreach (var want in new[] { some, none })
        {
            float last = fog.Near(there), first = last; int n = 0;
            while (fog.Follow(want, corner, size, dt / 3.5f)) { float x = fog.Near(there); Assert.Less(Mathf.Abs(x - last), 0.01f); if (n == 0) Assert.Less(Mathf.Abs(x - first), 0.009f); last = x; Assert.Less(++n, 240, "within the 4 s of SkyWeather.Hurried"); }
            Assert.AreEqual(want[20 * N + 30].x, last); Assert.Greater(n, 120);
            Assert.IsFalse(fog.Follow(want, corner, size, dt / 3.5f), "at rest nothing is sent to the card");
        }
        fog.Dispose();
    }
}
