using System;
using System.Collections.Generic;
using UnityEngine;

// The wind for smoke and sparks: the scene's (WindField, WindSystem) with its gusts where they are, and one of the fire's own (FireSite.wind). Higher up it is stronger.
// Not in it: the whirls of the wind texture and the way round trees and walls (WindField in Fluid mode); those are on the graphics card only, where the flames read them.
public static class FireWind
{
    // m/s: a wind besides the scene's for fires that are no FireSite (FireSmoke.Feed). A lab sets it.
    public static Vector3 Lab;

    public static float Rise(float high) => Mathf.Pow(Mathf.Clamp(high, 0.15f, 60f) * 0.5f, high < 2f ? 0.25f : 0.17f);

    // Without a WindField. ten: the wind 2 m up, with its changes in time already in it. went: m that the gusts have gone with it. gusts 0..1.
    public static Vector3 Of(Vector3 ten, Vector3 went, float gusts, Vector3 at, float ground, float time)
    {
        ten.y = 0f; float speed = ten.magnitude, high = at.y - ground, k = Rise(high); Vector3 to = speed > 0.01f ? ten / speed : Vector3.right, across = new Vector3(-to.z, 0f, to.x), p = at - went;
        float g = FireNoise.At(p.x * 0.045f, high * 0.02f, p.z * 0.045f) + 0.5f * FireNoise.At(p.x * 0.13f + 5f, high * 0.05f, p.z * 0.13f), side = FireNoise.At(p.x * 0.03f + 31f, high * 0.015f, p.z * 0.03f + time * 0.01f);
        // even still air is never quite still higher up
        float idle = 0.25f * Mathf.Clamp01(high / 12f); Vector3 drift = new Vector3(Mathf.Cos(time * 0.004f + 1f), 0f, Mathf.Sin(time * 0.004f + 1f)) * idle;
        return to * (speed * k * Mathf.Max(0.1f, 1f + 0.4f * gusts * g)) + across * (speed * k * 0.30f * gusts * side) + drift;
    }
    // The scene's wind here, 2 m up, without the gusts.
    public static Vector3 Scene(Vector3 at)
    {
        var f = WindField.Instance; if (f == null) return Vector3.zero; Vector2 g = f.GlobalVector;
        if (WindSystem.Active != null) { Vector2 s = WindSystem.Active.StormWindAt(at); if (s.sqrMagnitude > 0.01f) g = s; }
        return new Vector3(g.x, 0f, g.y);
    }
    // The shockwave of explosions, for smoke and sparks: held to 15 m/s, or they would be gone at once. Not in At: a blast's own cloud reads that as it goes off.
    public static Vector3 Blast(Vector3 at) => Vector3.ClampMagnitude(BlastWind.At(at, Time.time), 15f);
    // All of it. own: see Of. scene: from Scene, for a place nearby.
    public static Vector3 At(Vector3 scene, Vector3 own, Vector3 went, float gusts, Vector3 at, float ground, float time)
    {
        Vector3 w = Of(own, went, gusts, at, ground, time); var f = WindField.Instance; if (f == null || f.settings == null || scene.sqrMagnitude < 1e-4f) return w;
        float g = WindField.GustAt(new Vector2(at.x, at.z), f.GustNow); return w + scene * (Rise(at.y - ground) * (1f + f.settings.gustStrength * g));
    }
}

// Heat of all fires at a point, W/m^2 on a small thing there: in the flames, in the hot air over them (which leans with the wind), and by their glow from the side.
public static class FireHeat
{
    // Burning things that are no FireSite (a tree) add what they give. Take your entry out again in OnDisable.
    public static readonly List<Func<Vector3, float>> Others = new List<Func<Vector3, float>>();

    // others: with those from Others. FireSite.flames never count: whoever sets them knows better what burns there.
    public static float At(Vector3 point, bool others = false)
    {
        float sum = 0f; var all = FireSite.All;
        for (int i = 0; i < all.Count; i++)
        {
            var s = all[i]; float kw = s.Power; if (kw < 0.05f) continue; Vector3 from = s.Heart; float away = (point - from).sqrMagnitude; if (away > 900f) continue;
            sum += Mathf.Max(s.HeatAt(point), Plume(point - from, kw, s.WindAtFire)) + Glow(away, kw);
        }
        if (others) for (int i = 0; i < Others.Count; i++) sum += Others[i](point);
        return Mathf.Min(sum, 60e3f);
    }
    public static float Glow(float awaySquared, float kilowatt) => 300f * kilowatt / (4f * Mathf.PI * Mathf.Max(0.25f, awaySquared));
    // Hot air over a fire (Heskestad: 25 Q^(2/3) z^(-5/3) K above the air in the middle, Q kW that goes up, z m), 22 W/m^2 K to what stands in it.
    public static float Plume(Vector3 to, float kilowatt, Vector3 wind)
    {
        float q = 0.67f * kilowatt, z = to.y + 0.25f; if (z < 0.2f || z > 25f) return 0f;
        float rises = 1.03f * Mathf.Pow(q, 1f / 3f) * Mathf.Pow(z, -1f / 3f), speed = new Vector2(wind.x, wind.z).magnitude, lean = speed > 0.01f ? Mathf.Min(3f, 0.55f * speed / Mathf.Max(0.2f, rises)) : 0f;
        Vector3 mid = speed > 0.01f ? wind * (lean * z / speed) : Vector3.zero; mid.y = 0f; float path = z * Mathf.Sqrt(1f + lean * lean), wide = 0.13f * path + 0.12f, dx = to.x - mid.x, dz = to.z - mid.z, off = (dx * dx + dz * dz) / (wide * wide * (1f + lean * lean * 0.5f)); if (off > 9f) return 0f;
        return 22f * Mathf.Min(850f, 25f * Mathf.Pow(q, 2f / 3f) * Mathf.Pow(path, -5f / 3f)) * Mathf.Exp(-off);
    }
}
