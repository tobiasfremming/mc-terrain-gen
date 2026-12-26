using NUnit.Framework;
using UnityEngine;

// The waves on a beach (GemsShore).
public class GemsShoreTests
{
    const int kN = 160; const float kCell = 0.3125f; static readonly Vector3 kLook = new Vector3(0.25f, 0.2f, 0f);
    // The sea lies at x < 30, the beach rises 1 in 12. cliff: from there on up steeply.
    static GemsShore Beach(bool cliff, out float[] g)
    {
        g = new float[kN * kN]; var sea = new bool[kN * kN]; for (int q = 0; q < g.Length; q++) { float x = (q % kN + 0.5f) * kCell - 30f; g[q] = cliff ? (x > 0f ? 5f : -3f) : x / 12f; sea[q] = g[q] < 0f; }
        return new GemsShore(g, sea, 0f, kN, kCell, Vector2.zero);
    }
    static Vector2 P(float x) => new Vector2(x, 25f);

    [Test] public void Further_out_is_longer_to_the_shore_and_a_cliff_is_no_beach()
    {
        var s = Beach(false, out _); float was = -9f; for (float x = 34f; x > 8f; x -= 1f) { float t = s.At(P(x)).x; Assert.Greater(t, was - 1e-3f, $"at {x}"); was = t; }
        // to the shore over a 1 in 12 slope: 2 sqrt(12 x / g), but the last 0.12 m of depth at one speed takes half as long
        Assert.AreEqual(2f * Mathf.Sqrt(12f * 12f / 9.81f) - Mathf.Sqrt(12f * 1.44f / 9.81f), s.At(P(18f)).x, 0.3f); Assert.Greater(s.At(P(27f)).y, 0.9f); Assert.Less(Beach(true, out _).At(P(27f)).y, 0.1f);
    }

    [Test] public void Crests_run_to_the_shore_and_break_there()
    {
        var s = Beach(false, out _); float Crest(float seconds) { float best = 0.3f, at = 0f; for (float x = 24f; x < 29.8f; x += 0.05f) { var look = kLook; look.z = seconds * look.y; GemsShore.Surf(P(x), (30f - x) / 12f, s.At(P(x)), look, out float r); if (r > best) { best = r; at = x; } } return at; }
        int on = 0, all = 0; for (float t = 0f; t < 10f; t += 0.2f) { float a = Crest(t), b = Crest(t + 0.2f); if (Mathf.Abs(b - a) > 1.5f || Mathf.Min(a, b) < 24.1f || Mathf.Max(a, b) > 29.6f) continue; all++; if (b > a) on++; } Assert.Greater(all, 15); Assert.Greater(on, all * 0.85f, $"{on} of {all}");
        float foam = 0f, deep = 0f; for (float t = 0f; t < 20f; t += 0.1f) { var look = kLook; look.z = t * look.y; GemsShore.Surf(P(27.5f), 0.21f, s.At(P(27.5f)), look, out float w); foam = Mathf.Max(foam, w); GemsShore.Surf(P(6f), 2f, s.At(P(6f)), look, out w); deep = Mathf.Max(deep, w); }
        Assert.Greater(foam, 0.6f); Assert.Less(deep, 0.05f, "no white out where it is deep");
    }

    [Test] public void The_sheet_runs_up_the_sand_and_back_and_has_no_steps_in_it()
    {
        var s = Beach(false, out _); float far = 0f, near = 99f;
        for (float t = 0f; t < 40f; t += 0.05f)
        {
            var look = kLook; look.z = t * look.y; float edge = 25f, was = float.NaN;
            for (float x = 20f; x < 37f; x += 0.02f) { float g = (x - 30f) / 12f, r = GemsShore.Surf(P(x), -g, s.At(P(x)), look, out _); if (r > g + 0.002f) edge = x; if (!float.IsNaN(was)) Assert.Less(Mathf.Abs(r - was), 0.05f, $"a step at {x}, {t} s"); was = r; }
            far = Mathf.Max(far, edge); near = Mathf.Min(near, edge);
        }
        Assert.Greater(far, 32.5f); Assert.Less(near, 30.6f); Assert.Less(far, 37f);
    }
}
