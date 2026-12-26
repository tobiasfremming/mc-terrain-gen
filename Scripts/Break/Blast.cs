using System;
using System.Collections.Generic;
using UnityEngine;

// What a blast does to those who are no BreakThing: how much of it gets past what stands between, and the push on the player.
public static class Blast
{
    static readonly RaycastHit[] s_hits = new RaycastHit[32]; static readonly List<BreakThing> s_seen = new List<BreakThing>();

    // Share of the push (N s a square metre) that arrives, 1 with nothing between. A wall takes most of it, a thing so light that it flies off itself takes little. own: belongs to the one that is hit.
    public static float Open(Vector3 from, Vector3 to, float push, Transform own)
    {
        Vector3 d = to - from; float far = d.magnitude; if (far < 0.05f) return 1f; int n = Physics.RaycastNonAlloc(from, d / far, s_hits, far - 0.02f, ~0, QueryTriggerInteraction.Ignore); float open = 1f; s_seen.Clear();
        for (int i = 0; i < n; i++)
        {
            var c = s_hits[i].collider; if (c is CharacterController || own != null && c.transform.IsChildOf(own)) continue; float heavy = 1e5f;       // kg a square metre
            var t = BreakThing.Of(c); if (t != null) { if (s_seen.Contains(t) && t.loose) continue; s_seen.Add(t); heavy = t.loose ? 2200f * Mathf.Pow(Mathf.Max(t.weight, 0.01f) / 2200f, 1f / 3f) : 300f; } else if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) { var b = c.attachedRigidbody; Vector3 e = c.bounds.size; heavy = b.mass / Mathf.Max(e.x * e.y + e.y * e.z + e.z * e.x, 0.01f) * 3f; }
            open *= 1f - 0.7f * Mathf.Clamp01(8f * heavy / Mathf.Max(push, 1f));
        }
        return Mathf.Max(open, 0.08f);
    }
    // The same for something wide: the mean over a few places on it.
    public static float Open(Vector3 from, Bounds b, float push, Transform own)
    {
        Vector3 m = b.center, e = 0.35f * b.size; float s = 0f; for (int i = 0; i < 5; i++) s += Open(from, m + (i == 0 ? Vector3.zero : new Vector3((i & 1) == 0 ? e.x : -e.x, i < 3 ? e.y : -e.y, (i & 1) == 0 ? e.z : -e.z)), push, own); return 0.2f * s;
    }

    // The one place that knows about water. The Gems water sets it: p => GemsWater.DepthAt(p) > 0. Who has the feet under water is left to the water's own push.
    public static Func<Vector3, bool> Wet; public static bool Dry(Vector3 feet) => Wet == null || !Wet(feet);

    // m/s that somebody of this weight and size gets.
    public static float Speed(float push, float heave, float mass, float area) => Mathf.Min(push * (1f + 0.6f * heave) * area / mass, 14f);
}
