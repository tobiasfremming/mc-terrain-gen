using UnityEngine;

// The live ripple sources on the water, as a fixed ring buffer (a port of the Fly project's RippleEmitters,
// millimetres -> metres, XZ -> world xyz). Pure C#: the decisions live here - when a ripple is worth making and
// which older one it displaces - and they are testable; WaterRipples only publishes the slots to the shader.
//
// Each ripple is born at a fixed world position and stays there (world anchored), which is what leaves a wake
// behind a walking wader instead of a pattern dragged along under it.
//
// Round-robin is oldest-first: birth times only increase, so the slot written longest ago holds the oldest
// ripple.
public sealed class WaterRippleEmitters
{
    public const int DefaultSlots = 32;

    // Pacing state of one source (a wader, the lab's click): when and where it last emitted.
    public struct EmitState
    {
        public bool hasEmitted;
        public float lastTime;
        public Vector3 lastPos;
    }

    readonly Vector4[] _slots;   // xyz = world position, w = birth time
    readonly float[] _gain;      // strength at birth (0 = empty slot)
    int _next;
    EmitState _own;

    public WaterRippleEmitters(int slots = DefaultSlots)
    {
        _slots = new Vector4[Mathf.Max(1, slots)];
        _gain = new float[_slots.Length];
    }

    public int SlotCount => _slots.Length;
    public Vector4 Slot(int index) => _slots[index];
    public float Gain(int index) => _gain[index];

    // How strongly a contact at `height` metres above the surface disturbs it: 1 at the surface, 0 once it is
    // `fadeAbove` up. Below the surface (height < 0) it falls to 0 at `fadeBelow` deep (0: nothing below).
    public static float ContactGain(float height, float fadeAbove, float fadeBelow = 0f)
    {
        if (height >= 0f)
        {
            if (fadeAbove <= 0f) return height <= 0f ? 1f : 0f;
            return Mathf.Clamp01(1f - height / fadeAbove);
        }
        if (fadeBelow <= 0f) return 0f;
        return Mathf.Clamp01(1f + height / fadeBelow);
    }

    // Makes a ripple if one is due for this source: it moved `minDistance` since its last one, or
    // `minInterval` seconds passed standing still. Gain <= 0 (nothing touching the water) emits nothing; the
    // ripples already spreading keep the strength they were born with. True when a ripple was born.
    public bool TryEmit(ref EmitState state, Vector3 pos, float now, float gain, float minInterval, float minDistance)
    {
        if (gain <= 0f) return false;
        if (state.hasEmitted)
        {
            bool waited = now - state.lastTime >= minInterval;
            bool moved = (pos - state.lastPos).sqrMagnitude >= minDistance * minDistance;
            if (!waited && !moved) return false;
        }
        Emit(pos, now, gain);
        state.hasEmitted = true;
        state.lastTime = now;
        state.lastPos = pos;
        return true;
    }

    // Single-source convenience (the buffer's own pacing state).
    public bool TryEmit(Vector3 pos, float now, float gain, float minInterval, float minDistance) =>
        TryEmit(ref _own, pos, now, gain, minInterval, minDistance);

    // A ripple now, unconditionally, over the oldest slot.
    public void Emit(Vector3 pos, float now, float gain)
    {
        _slots[_next] = new Vector4(pos.x, pos.y, pos.z, now);
        _gain[_next] = Mathf.Max(0f, gain);
        _next = (_next + 1) % _slots.Length;
    }

    public void Clear()
    {
        for (int i = 0; i < _slots.Length; i++) { _slots[i] = Vector4.zero; _gain[i] = 0f; }
        _next = 0;
        _own = default;
    }
}
