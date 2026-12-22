using NUnit.Framework;
using UnityEngine;

// The clouds' CPU side (SkyClouds.cs). The look and the shaders are checked against the prototype offline (Tools~/SkyHarness).
public class SkyCloudTests
{
    [Test]
    public void ShellIsHitFromBelowInsideAndAbove()
    {
        Vector2 up = SkyClouds.Interval(0.002, 1.0, 1.6, 4.8, 115.0);
        Assert.AreEqual(1.598f, up.x, 1e-3f); Assert.AreEqual(4.798f, up.y, 1e-3f);
        Vector2 inside = SkyClouds.Interval(3.0, 1.0, 1.6, 4.8, 115.0);
        Assert.AreEqual(0f, inside.x); Assert.AreEqual(1.8f, inside.y, 1e-3f);
        Vector2 above = SkyClouds.Interval(10.0, -1.0, 1.6, 4.8, 115.0);
        Assert.AreEqual(5.2f, above.x, 1e-3f); Assert.AreEqual(8.4f, above.y, 1e-3f);
        Assert.AreEqual(Vector2.zero, SkyClouds.Interval(10.0, 0.2, 1.6, 4.8, 115.0), "above, looking up");
        Assert.AreEqual(Vector2.zero, SkyClouds.Interval(0.002, -0.5, 1.6, 4.8, 115.0), "the ground is in the way");
        Assert.LessOrEqual(SkyClouds.Interval(0.002, 0.0, 1.6, 4.8, 115.0).y, 115f, "horizon");
    }

    static void Pack(int k, SkyCloudLayer l, SkyClouds.Double2 camera, SkyClouds.Double2 moved, out Vector4[] L, out Vector4[] N, out Vector4[] uv)
    {
        const int n = SkyClouds.LayerCount; L = new Vector4[4 * n]; N = new Vector4[6 * n]; uv = new Vector4[n];
        SkyClouds.Pack(k, l, 70f, 0.65f, 48.0, camera, moved, L, N, uv);
    }

    // Camera and clouds moved by the same way: the camera sees the same. Far out nothing may have lost precision.
    [Test]
    public void PhasesFollowTheDriftAndStayPrecise([Values(0, 1, 5, 6, 10)] int kind)
    {
        var l = new SkyCloudLayer { kind = kind, baseKm = 1.6f, thicknessKm = 3f, coverage = 0.4f, density = 1f, scale = 0.8f };
        Pack(1, l, new SkyClouds.Double2(3.0, -7.0), new SkyClouds.Double2(1.0, 2.0), out _, out var a, out var ua);
        Pack(1, l, new SkyClouds.Double2(500003.0, -900007.0), new SkyClouds.Double2(500001.0, -899998.0), out _, out var b, out var ub);
        for (int i = 6; i < 12; i++) Same(a[i], b[i]);
        Same(ua[1], ub[1]);
        foreach (var n in b) { Assert.That(n.z, Is.InRange(0f, 1f)); Assert.That(n.w, Is.InRange(0f, 1f)); }
    }
    static void Same(Vector4 a, Vector4 b)
    {
        Assert.AreEqual(a.x, b.x); Assert.AreEqual(a.y, b.y);
        for (int c = 2; c < 4; c++) { float d = Mathf.Abs(a[c] - b[c]); Assert.Less(Mathf.Min(d, 1f - d), 1e-4f); }     // phases wrap
    }

    [Test]
    public void LayerIsPackedWhereTheShaderReadsIt()
    {
        var l = new SkyCloudLayer { kind = 6, baseKm = 1f, thicknessKm = 9f, coverage = 1.4f, density = 0.7f, scale = 1.2f };
        Pack(2, l, default, default, out var L, out var N, out var uv);
        Assert.AreEqual(new Vector4(1f, 9f, 1f, 0.7f), L[8]);
        Assert.AreEqual(230f, L[9].w); Assert.AreEqual(6f, L[10].w); Assert.AreEqual(3f, L[11].w);
        Assert.AreEqual(1f / 460f, uv[2].x, 1e-7f);
        Assert.AreEqual(Vector4.zero, L[0]); Assert.AreEqual(Vector4.zero, N[11]);
        Assert.AreEqual(1f / 48f, N[17].x, 1e-6f, "the life read is the sixth");
    }

    // Without a weather the settings' three layers look as they always did: seeds and headings by their old places.
    [Test]
    public void EveryLayerHasAHomeInTheSettings()
    {
        Assert.AreEqual(0, SkyClouds.Home(0)); Assert.AreEqual(1, SkyClouds.Home(6)); Assert.AreEqual(2, SkyClouds.Home(3)); Assert.AreEqual(2, SkyClouds.Home(SkyClouds.StormLayer));
        var l = new SkyCloudLayer { kind = 4, baseKm = 3.8f, thicknessKm = 1f, coverage = 0.4f, density = 1f, scale = 1f };
        Pack(3, l, default, default, out var L, out _, out _);
        Assert.AreEqual(9.5f, L[14].z, 1e-6f);
    }

    [Test]
    public void HeightsFollowTheLatitude()
    {
        Assert.Greater(SkyClouds.DefaultHeights(5, 0f).x, SkyClouds.DefaultHeights(5, 80f).x);
        Assert.AreEqual(SkyClouds.DefaultHeights(1, 0f), SkyClouds.DefaultHeights(1, 80f));
    }
}
