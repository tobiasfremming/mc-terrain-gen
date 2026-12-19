using UnityEngine;

// Makes ripples where this transform touches water: a contact for the player or a creature (Fly's
// FloorRipples pacing, in metres). While the contact point (transform position + contactOffset) is over a
// water body - at most `fadeAbove` above its surface or `fadeBelow` under it - it emits a ripple on the surface
// above/below the contact every `emitInterval` seconds standing still, or every `emitDistance` metres moved,
// whichever comes first. The gain is WaterRippleEmitters.ContactGain: 1 at the surface, 0 at `fadeAbove` up or
// `fadeBelow` down. Water is a WaterSystem body or, where there is none, the live water field (WaterField.Sample: the
// layer the contact is in). Does nothing without a live WaterRipples.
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

    void Update()
    {
        if (WaterRipples.Instance == null) return;
        var water = WaterSystem.Instance;
        Vector3 contact = transform.position + contactOffset;
        Vector3 surface;
        float depth;
        if (water == null || !water.TryGetSurfacePoint(contact, fadeAbove, fadeBelow, out surface, out depth))
            if (!FieldSurfacePoint(contact, fadeAbove, fadeBelow, out surface, out depth)) return;
        float gain = WaterRippleEmitters.ContactGain(-depth, fadeAbove, fadeBelow) * strength;
        WaterRipples.TryEmit(ref _state, surface, gain, emitInterval, emitDistance);
    }

    // The live water field's surface over p (the layer p is in), with p at most maxAbove over it and maxBelow under
    // it; depth = how far p is under it (negative: above).
    public static bool FieldSurfacePoint(Vector3 p, float maxAbove, float maxBelow, out Vector3 surface, out float depth)
    {
        surface = default; depth = 0f;
        var f = WaterField.Instance;
        if (f == null) return false;   // Instance is cleared when the field ends
        var s = f.Sample(p);
        if (!s.valid) return false;
        depth = s.surface - p.y;
        if (depth < -maxAbove || depth > maxBelow) return false;
        surface = new Vector3(p.x, s.surface, p.z);
        return true;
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
