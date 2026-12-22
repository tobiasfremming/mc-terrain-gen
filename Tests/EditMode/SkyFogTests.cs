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
        Assert.AreEqual(0.1f, fog.Near(there), 1e-5f);
        // the camera has gone two cells east and one south: the same place is another cell
        var moved = corner + new Vector2(2f * cell, -cell);
        fog.Follow(One(28, 21, 1f), moved, size, 0.1f);
        Assert.AreEqual(0.2f, fog.Near(there), 1e-5f);
        Assert.AreEqual(0f, fog.Near(there + new Vector3(12000f, 0f, 0f)), 1e-5f);     // out of sight
        fog.Follow(new Vector4[N * N], moved, size, 1f);
        Assert.AreEqual(0f, fog.Near(there), 1e-5f);
        fog.Dispose();
    }
}
