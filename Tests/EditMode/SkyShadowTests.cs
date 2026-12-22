using NUnit.Framework;
using UnityEngine;

// Where SkyShadow looks for the shadow of a point. The texture itself: Tools~/SkyHarness.
public class SkyShadowTests
{
    static Vector2 Texel(Vector4 x, Vector4 y, Vector3 p) => new Vector2(Vector4.Dot(new Vector4(p.x, p.y, p.z, 1f), x), Vector4.Dot(new Vector4(p.x, p.y, p.z, 1f), y));

    [TestCase(60f), TestCase(10f), TestCase(2f)]
    public void PointsOnOneRayShareATexel(float degrees)
    {
        float e = degrees * Mathf.Deg2Rad;
        var light = new Vector3(0.6f * Mathf.Cos(e), Mathf.Sin(e), -0.8f * Mathf.Cos(e));
        var camera = new Vector3(5123f, 80f, -7310f);
        SkyShadow.Project(light, camera, camera.y, out Vector4 x, out Vector4 y, out _);
        Vector3 p = camera + new Vector3(900f, 0f, -400f);
        Assert.Less((Texel(x, y, p) - Texel(x, y, p + light * 300f)).magnitude, 0.02f);
        // the camera's own place is the middle of the map, to half a texel
        Vector2 d = Texel(x, y, camera) - Vector2.one * (0.5f * SkyShadow.Size - 0.5f);
        Assert.LessOrEqual(Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y)), 0.501f);
    }

    [Test]
    public void TexelsStayInTheWorldWhenTheCameraMoves()
    {
        var light = new Vector3(0.5f, 0.7f, 0.51f).normalized; var p = new Vector3(1000f, 40f, 2000f);
        SkyShadow.Project(light, new Vector3(900f, 50f, 2100f), 0f, out Vector4 x, out Vector4 y, out _);
        Vector2 a = Texel(x, y, p);
        for (float walk = 10f; walk < 400f; walk += 37f)
        {
            SkyShadow.Project(light, new Vector3(900f + walk, 50f, 2100f - walk), 0f, out x, out y, out Vector2 centre);
            Vector2 d = Texel(x, y, p) - a;
            Assert.AreEqual(Mathf.Round(d.x), d.x, 1e-3f); Assert.AreEqual(Mathf.Round(d.y), d.y, 1e-3f);
            Assert.LessOrEqual(Mathf.Abs(centre.x), 0.501f * SkyShadow.TexelKm);
        }
    }

    [TestCase(0f), TestCase(-0.05f), TestCase(1f)]
    public void AnyHeightOfTheLightGivesNumbers(float up)
    {
        SkyShadow.Project(new Vector3(Mathf.Sqrt(1f - up * up), up, 0f), new Vector3(0f, 10f, 0f), 10f, out Vector4 x, out Vector4 y, out _);
        Vector2 t = Texel(x, y, new Vector3(50f, 60f, 50f));
        Assert.Less(t.magnitude, 1e4f);       // false for NaN
    }

    [Test]
    public void NoShadowWhileTheLightIsAnother()
    {
        Assert.AreEqual(1f, SkyShadow.Same(Vector3.up * 2f, Vector3.up), 1e-5f);
        Assert.AreEqual(0f, SkyShadow.Same(Vector3.right, Vector3.up), 1e-5f);
    }
}
