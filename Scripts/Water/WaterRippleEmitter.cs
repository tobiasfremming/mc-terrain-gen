using UnityEngine;

// Makes ripples where this transform touches water: a contact for the player or a creature (Fly's
// FloorRipples pacing, in metres). While the contact point (transform position + contactOffset) is over a
// water body - at most `fadeAbove` above its surface or `fadeBelow` under it - it emits a ripple on the surface
// above/below the contact every `emitInterval` seconds standing still, or every `emitDistance` metres moved,
// whichever comes first. The gain is WaterRippleEmitters.ContactGain: 1 at the surface, 0 at `fadeAbove` up or
// `fadeBelow` down. Does nothing without a WaterSystem or a live WaterRipples.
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
        var water = WaterSystem.Instance;
        if (water == null || WaterRipples.Instance == null) return;

        Vector3 contact = transform.position + contactOffset;
        if (!water.TryGetSurfacePoint(contact, fadeAbove, fadeBelow, out Vector3 surface, out float depth)) return;
        float gain = WaterRippleEmitters.ContactGain(-depth, fadeAbove, fadeBelow) * strength;
        WaterRipples.TryEmit(ref _state, surface, gain, emitInterval, emitDistance);
    }
}
