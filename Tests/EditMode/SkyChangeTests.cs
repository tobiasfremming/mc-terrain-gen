using NUnit.Framework;
using UnityEngine;

// Another weather by a button (SkyWeather.Hurry): in about two seconds, and nothing in one step.
public class SkyChangeTests
{
    [Test]
    public void Dissolve_IsOverInTimeAndNeverAJump([Values(30, 60, 144)] int fps)
    {
        float dt = 1f / fps, left = 1f, most = 0f;
        for (float t = 0f; t < 1.4f; t += dt) { float share = SkyClouds.DissolveShare(dt, 1.4f); most = Mathf.Max(most, left * share); left *= 1f - share; }
        Assert.Less(left, 0.02f, "of the old picture when the ordinary averaging takes over"); Assert.Less(most, 0.15f, "in one frame: an eighth at 30 a second");
    }

    [Test]
    public void HurriedDust_GoesInTwoSecondsWithoutAStep()
    {
        const float dt = 1f / 60f;
        var s = new DustStorm(); s.ByHand(1f, Vector2.zero, Vector2.right);
        for (int i = 0; i < 600; i++) s.Tick(0.2f, Vector2.zero);
        Assert.Greater(s.Strength, 0.9f);
        s.ByHand(0f, Vector2.zero, Vector2.right); float last = s.Strength;
        for (float t = 0f; t < 2f; t += dt) { s.Fade(dt / 1.5f); s.Tick(dt, Vector2.zero); Assert.Less(last - s.Strength, 0.05f); last = s.Strength; }
        Assert.IsFalse(s.Any);
    }

    [Test]
    public void Dust_ThatIsWanted_DoesNotFade()
    {
        var s = new DustStorm(); s.ByHand(0.7f, Vector2.zero, Vector2.right);
        for (int i = 0; i < 600; i++) { s.Fade(0.02f); s.Tick(0.2f, Vector2.zero); }
        Assert.AreEqual(0.7f, s.Strength, 1e-3f);
    }
}
