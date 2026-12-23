using NUnit.Framework;
using UnityEngine;

public class GemsSightTests
{
    const int N = 64; const float Cell = 0.5f;   // 32 m square, blocks of 8 m, its corner at 0, 0
    // Land 3 m over a sea at `sea`, and a pool in the block that holds (20, 20).
    static GemsSight Land(float sea, bool coast = false)
    {
        var g = new Vector2[N * N]; var l = new Vector2[N * N];
        for (int j = 0, q = 0; j < N; j++) for (int i = 0; i < N; i++, q++)
        {
            bool pool = i > 34 && i < 46 && j > 34 && j < 46, wet = coast && i < 10; float h = wet ? sea - 2f : pool ? sea + 2f : sea + 3f;
            g[q] = new Vector2(h, h); l[q] = new Vector2(pool ? sea + 2.8f : sea, -1000f);
        }
        var s = new GemsSight(N, Cell, Vector2.zero, sea); s.LookAll(g, l); return s;
    }
    // A camera at `at` that looks along +z or -z, 60 degrees high and wide.
    static Matrix4x4 See(Vector3 at, float way)
    {
        const float n = 0.3f, f = 1000f; float t = 1f / Mathf.Tan(30f * Mathf.Deg2Rad); var m = new Matrix4x4();   // clip z / w: 1 near .. 0 far
        m.m00 = t; m.m03 = -t * at.x; m.m11 = t; m.m13 = -t * at.y; m.m22 = -way * n / (f - n); m.m23 = n * f / (f - n) + way * at.z * n / (f - n); m.m32 = way; m.m33 = -way * at.z; return m;
    }
    static Vector4[] Planes(Matrix4x4 m) { Vector4 x = m.GetRow(0), y = m.GetRow(1), z = m.GetRow(2), w = m.GetRow(3); return new[] { w + x, w - x, w + y, w - y, z, w - z }; }
    static GemsSight.Depths Wall(Matrix4x4 m, float metres) { var d = new GemsSight.Depths { wide = 16, high = 9, texelsWide = 16f, texelsHigh = 9f, viewProj = m, reversed = true, far = new float[16 * 9] }; System.Array.Fill(d.far, 0.3f / metres); return d; }

    [Test] public void A_pool_is_in_sight_only_when_looked_at() { Looked(0f); Looked(-140f); }
    static void Looked(float sea)
    {
        var s = Land(sea); var eye = new Vector3(20f, sea + 4f, 5f);
        Assert.IsTrue(s.Any(Planes(See(eye, 1f)), 0f, 1.5f, null)); Assert.IsFalse(s.Any(Planes(See(eye, -1f)), 0f, 1.5f, null));
        Assert.IsTrue(s.Any(Planes(See(new Vector3(20f, sea + 4f, 30f), 1f)), 15f, 7f, null));   // what it throws light on: beside it
    }

    [Test] public void A_wall_hides_it_and_one_behind_it_does_not()
    {
        var s = Land(0f); var m = See(new Vector3(20f, 4f, 5f), 1f);
        Assert.IsFalse(s.Any(Planes(m), 0f, 1.5f, Wall(m, 6f))); Assert.IsTrue(s.Any(Planes(m), 0f, 1.5f, Wall(m, 60f)));
        var d = Wall(m, 6f); for (int b = 0; b < 9; b++) d.far[b * 16 + 8] = 0f;   // a gap in the wall
        Assert.IsTrue(s.Any(Planes(m), 0f, 1.5f, d));
    }

    [Test] public void Looking_at_the_sky_no_sea_is_in_sight()   // seen in GemsWaterLab: the long boxes of the open sea got past the planes
    {
        var eye = new Vector3(-10f, 14f, 75f); var planes = new[] { new Vector4(0.698f, 0.714f, 0.062f, -7.693f), new Vector4(-0.698f, 0.714f, 0.062f, -21.65f), new Vector4(0f, 0.574f, -0.819f, 53.406f), new Vector4(0f, 0.423f, 0.906f, -73.89f), new Vector4(0f, 0.996f, 0.087f, -20.583f), new Vector4(0f, -0.996f, -0.087f, 12087.89f) };
        var view = new Bounds(eye, Vector3.zero); foreach (float x in new[] { -12300f, 12300f }) { view.Encapsulate(eye + new Vector3(x, 11350f, 7950f)); view.Encapsulate(eye + new Vector3(x, 12550f, -5850f)); }
        Assert.IsFalse(Land(0f, true).Any(planes, 0f, 1.5f, null, view)); view.Encapsulate(new Vector3(-10f, -5f, 75f)); Assert.IsTrue(Land(0f, true).Any(planes, 0f, 1.5f, null, view));
    }

    [Test] public void The_sea_under_the_land_is_not_seen()
    {
        var inland = Land(0f); Assert.IsFalse(inland.Sea(-50f, -50f, 80f, 80f)); Assert.IsFalse(inland.Near(new Vector2(5f, 5f), 6f)); Assert.IsTrue(inland.Near(new Vector2(14f, 20f), 6f));
        var coast = Land(0f, true); Assert.IsTrue(coast.Sea(-50f, 0f, -20f, 10f)); Assert.IsTrue(coast.Sea(1f, 1f, 6f, 6f)); Assert.IsFalse(coast.Sea(17f, 1f, 30f, 14f));
        Assert.IsTrue(coast.Any(Planes(See(new Vector3(-20f, 2f, -50f), -1f)), 0f, 1.5f, null));   // open sea past the maps
    }
}
