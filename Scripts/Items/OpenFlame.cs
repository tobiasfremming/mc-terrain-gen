using System.Collections.Generic;
using UnityEngine;

// An open flame as somebody with a bottle sees it: it stands over a burning piece a-b and leans with the wind. For lighting by nearness (Wick); how hot it is there is ICampFire.Around. Plain sums, no Unity calls: tested offline.
public struct OpenFlame
{
    public Vector3 a, b, up; public float radius;       // world; up: how far the flame reaches from the piece, and which way

    public static float High(float kilowatt) => Mathf.Clamp(0.2f * Mathf.Pow(Mathf.Max(kilowatt, 0f), 0.4f), 0.15f, 1.6f);     // m, over a heap of wood: a good campfire 0.8
    public static float Small(float radius) => 0.1f + 3.5f * radius;                                                          // m, over a torch, a stick, a cloth
    public static OpenFlame Over(Vector3 a, Vector3 b, float radius, float high, Vector3 wind) { wind.y = 0f; return new OpenFlame { a = a, b = b, radius = radius, up = (Vector3.up + Vector3.ClampMagnitude(0.12f * wind, 1f)).normalized * high }; }

    // The nearest place in the middle of the flame. most: only this share of its height.
    public Vector3 Nearest(Vector3 p, float most = 1f)
    {
        Vector3 d = b - a, at = a; float h = 0f, dd = Mathf.Max(d.sqrMagnitude, 1e-8f), uu = Mathf.Max(up.sqrMagnitude, 1e-8f);
        for (int i = 0; i < 6; i++) { at = a + d * Mathf.Clamp01(Vector3.Dot(p - up * h - a, d) / dd); h = Mathf.Clamp(Vector3.Dot(p - at, up) / uu, 0f, most); } return at + up * h;
    }
    public float Gap(Vector3 p) => Mathf.Max(0f, (p - Nearest(p)).magnitude - radius);        // m from the flame, 0 in it

    // W/m2 on a cloth there, by nearness alone: full up to 0.1 m from the flame, nothing from `near` on.
    public static float Heat(List<OpenFlame> all, Vector3 p, float near)
    {
        float gap = 1e9f; for (int i = 0; i < all.Count; i++) gap = Mathf.Min(gap, all[i].Gap(p)); return gap > near ? 0f : 50e3f * Mathf.Lerp(1f, 0.3f, Mathf.InverseLerp(0.1f, 0.25f, gap));
    }
    // Is there one where the eye looks?
    public static bool Seen(List<OpenFlame> all, Vector3 eye, Vector3 way, float far) { if (all.Count > 0) for (float t = 0.2f; t <= far; t += 0.08f) { Vector3 p = eye + way * t; for (int i = 0; i < all.Count; i++) if (all[i].Gap(p) < 0.1f) return true; } return false; }
    // Where to hold the cloth: in the nearest flame, as high as it is handy, on the side of the one who holds it, so that the bottle itself stays clear of the wood.
    public static bool Goal(List<OpenFlame> all, Vector3 cloth, Vector3 eye, out Vector3 goal)
    {
        goal = default; float best = 1e9f; for (int i = 0; i < all.Count; i++) { Vector3 q = all[i].Nearest(cloth, 0.8f), to = eye - q; to.y = 0f; q += Vector3.ClampMagnitude(to * 1e3f, 0.09f); float d = (q - cloth).sqrMagnitude; if (d < best) { best = d; goal = q; } } return best < 1e9f;
    }
    // Leaves out the flame of one's own cloth.
    public static void Without(List<OpenFlame> all, Vector3 cloth, float near) { for (int i = all.Count - 1; i >= 0; i--) if (all[i].Gap(cloth) < near && all[i].radius < 0.03f) all.RemoveAt(i); }
}
