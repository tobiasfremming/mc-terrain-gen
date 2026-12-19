using UnityEngine;

// Makes ripples where this transform touches water: a contact for the player or a creature (Fly's
// FloorRipples pacing, in metres). While the contact point (transform position + contactOffset) is over a
// water body - at most `fadeAbove` above its surface or `fadeBelow` under it - it emits a ripple on the surface
// above/below the contact every `emitInterval` seconds standing still, or every `emitDistance` metres moved,
// whichever comes first. The gain is WaterRippleEmitters.ContactGain: 1 at the surface, 0 at `fadeAbove` up or
// `fadeBelow` down. Water is a WaterSystem body or, where there is none, the live water field (WaterField.SamplePoint:
// the layer the contact is in). Does nothing without a live WaterRipples.
public class WaterRippleEmitter : MonoBehaviour
{
    [Tooltip("Contact point relative to the transform (the feet of a player whose pivot is at its feet).")]
    public Vector3 contactOffset = Vector3.zero;
    [Tooltip("Seconds between ripples while the contact stands still.")]
    public float emitInterval = 0.6f;
    [Tooltip("Movement (m) that earns a ripple regardless of the interval: this is what leaves a wake.")]
    public float emitDistance = 0.35f;
    [Tooltip("Height above the surface (m) at which the contact stops disturbing it.")]
    public float fadeAbove = 0.5f;
    [Tooltip("Depth under the surface (m) at which the contact stops disturbing it.")]
    public float fadeBelow = 1.5f;
    [Tooltip("Scale on the gain (1 = a full ripple at the surface).")]
    public float strength = 1f;

    WaterRippleEmitters.EmitState _state;
    FieldHold _hold;

    // The last field surface the contact had an answer for: held for HoldSeconds while the contact stays within
    // HoldRadius of where it was (horizontally), so a column whose point answer has not landed yet is no gap in the wake
    // (the surface is continuous within a layer). A "dry" answer ends the hold at once.
    public struct FieldHold { public bool has; public float surfaceY, at; public Vector2 xz; }
    public const float HoldSeconds = 0.25f, HoldRadius = 1.5f;

    // The surface height to use for p: the field's answer when it has one (known), else the held one. False: none.
    public static bool HeldSurface(ref FieldHold h, bool known, in WaterField.WaterSample s, Vector3 p, float now, out float surfaceY)
    {
        var xz = new Vector2(p.x, p.z);
        if (known)
        {
            h.has = s.valid; surfaceY = s.surface;
            if (s.valid) { h.surfaceY = s.surface; h.at = now; h.xz = xz; }
            return s.valid;
        }
        surfaceY = h.surfaceY;
        return h.has && now - h.at <= HoldSeconds && now >= h.at && (xz - h.xz).sqrMagnitude <= HoldRadius * HoldRadius;
    }

    void Update()
    {
        if (WaterRipples.Instance == null) return;
        var water = WaterSystem.Instance;
        Vector3 contact = transform.position + contactOffset;
        Vector3 surface;
        float depth;
        if (water == null || !water.TryGetSurfacePoint(contact, fadeAbove, fadeBelow, out surface, out depth))
            if (!FieldSurfacePoint(contact, fadeAbove, fadeBelow, ref _hold, Time.realtimeSinceStartup, out surface, out depth)) return;
        float gain = WaterRippleEmitters.ContactGain(-depth, fadeAbove, fadeBelow) * strength;
        WaterRipples.TryEmit(ref _state, surface, gain, emitInterval, emitDistance);
    }

    // The live water field's surface over p (the layer p is in), with p at most maxAbove over it and maxBelow under
    // it; depth = how far p is under it (negative: above).
    // SamplePoint, not Sample: this runs every frame for the player, and Sample kept the 129 x 129 query gather (~1 MB
    // read back a frame) alive in every scene with a player. The point query reads back 16 B for the contact's
    // cell-layer; its answer lags 1-3 frames (a contact stepping into a new column waits that long for its ripple).
    // The contact's column and the 8 around it are asked every frame (served before one-off asks), and `hold` bridges a
    // column whose answer has not landed yet (HeldSurface).
    public static bool FieldSurfacePoint(Vector3 p, float maxAbove, float maxBelow, ref FieldHold hold, float now,
                                         out Vector3 surface, out float depth)
    {
        surface = default; depth = 0f;
        var f = WaterField.Instance;
        if (f == null) { hold.has = false; return false; }   // Instance is cleared when the field ends
        f.PrefetchPointsAround(p);
        bool known = f.TrySamplePoint(p, out var s, WaterField.PointAsk.EveryFrame);
        if (!HeldSurface(ref hold, known, s, p, now, out float sy)) return false;
        depth = sy - p.y;
        if (depth < -maxAbove || depth > maxBelow) return false;
        surface = new Vector3(p.x, sy, p.z);
        return true;
    }

    // As above without a hold (one-off callers, tests).
    public static bool FieldSurfacePoint(Vector3 p, float maxAbove, float maxBelow, out Vector3 surface, out float depth)
    {
        var h = new FieldHold();
        return FieldSurfacePoint(p, maxAbove, maxBelow, ref h, 0f, out surface, out depth);
    }

    // A wake on the player (SimplePlayerController) if it has none: feet as the contact (as WaterLab sets it up).
    public static void EnsureOnPlayer()
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null || ctrl.GetComponent<WaterRippleEmitter>() != null) return;
        var emitter = ctrl.gameObject.AddComponent<WaterRippleEmitter>();
        var cc = ctrl.GetComponent<CharacterController>();
        if (cc != null) emitter.contactOffset = cc.center + Vector3.down * (0.5f * cc.height);   // the feet
    }
}
