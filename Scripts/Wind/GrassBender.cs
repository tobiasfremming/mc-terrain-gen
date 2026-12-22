using System.Collections.Generic;
using UnityEngine;

// Anything that tramples grass: the player, creatures, rolling props (look pass 1 Task 8; Scripts/Wind/WIND.md,
// "Grass benders"). Ghost of Tsushima writes a displacement from every character, not only the hero.
//
// Each enabled bender is in a static registry (OnEnable / OnDisable). Every WindField.Step gathers up to
// WindField.MaxBenders (64) of them inside the interaction texture, nearest to the field's centre first, into a
// StructuredBuffer; CSInteract (WindField.compute, InteractBenderRest) adds each one's splat to the grass spring's rest
// point: a push outward from the bender's foot, (1 - u)^2 falloff over radius, stretched back along its path by its
// velocity (the motion trail), stronger at speed and combed the way it moves (WindSettings bender knobs).
//
// The push fades out over heightAboveGroundFade above the ground (jumping, flying): the ground height comes from
// groundHeight when an owner supplies one (GrassLab), otherwise from a raycast down (the bender's own colliders are
// skipped): no ground within the fade band but ground further down = airborne (no push); no ground below at all (a scene
// without colliders) = on the ground. World up throughout (no planets yet).
//
// ExecuteAlways only so the registry follows the real enable/disable lifecycle in edit mode too (EditMode tests, a
// domain reload re-enables every bender and so rebuilds the registry); it does nothing per frame by itself. The project
// enters play mode with neither a domain nor a scene reload, so scene benders registered in edit mode stay registered
// (they get no second OnEnable): the registry is never cleared, only pruned of destroyed entries.
[ExecuteAlways]
[DisallowMultipleComponent]
public class GrassBender : MonoBehaviour
{
    [Tooltip("m. Blades within this distance of the foot bend away from it. 0 = off.")]
    public float radius = 1.1f;
    [Tooltip("x WindSettings.tramplePush (blade heights of push at the centre).")]
    public float strength = 1f;
    [Tooltip("m. The foot (where the trample is) sits this far below the transform (a camera rig: its eye height; a character root at the feet: 0).")]
    public float footOffset = 0f;
    [Tooltip("m. The push fades out over this height of the foot above the ground (jump, fly). 0 = never fades.")]
    public float heightAboveGroundFade = 0.75f;
    [Tooltip("Layers the ground raycast hits (only used when no groundHeight function is supplied).")]
    public LayerMask groundMask = Physics.DefaultRaycastLayers;

    // Ground height at world (x, z), supplied by an owner that knows it (GrassLab.GroundHeight). Empty: raycast.
    [System.NonSerialized] public System.Func<float, float, float> groundHeight;

    static readonly List<GrassBender> s_active = new();
    public static IReadOnlyList<GrassBender> Active => s_active;

    Vector3 _lastPos;
    bool _hasLast;
    int _lastFrame;
    Vector3 _velocity;   // horizontal, m/s, smoothed

    public Vector3 Velocity => _velocity;
    public Vector3 Foot => transform.position - Vector3.up * footOffset;

    void OnEnable()
    {
        if (!s_active.Contains(this)) s_active.Add(this);
        _hasLast = false;
        _velocity = Vector3.zero;
    }

    void OnDisable() => s_active.Remove(this);

    // Play mode entered without a domain reload keeps statics. Not cleared (scene benders would not enable again with
    // scene reload off too): only entries destroyed with the edit-mode scene objects are dropped.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void PruneRegistry() => s_active.RemoveAll(b => b == null);

    const float kVelocitySmoothing = 0.08f;   // s
    const float kTeleportSpeed = 40f;         // m/s: faster than this between two steps is a teleport, not motion
    const float kRayUp = 0.25f, kRayLength = 50f;
    static readonly RaycastHit[] s_hits = new RaycastHit[8];

    void Track(float dt)
    {
        Vector3 p = transform.position;
        int frame = Time.frameCount;
        // a frame gap (no WindField stepping meanwhile) would turn the whole move into one velocity spike: restart
        if (_hasLast && frame - _lastFrame > 1) _hasLast = false;
        _lastFrame = frame;
        if (!_hasLast) { _hasLast = true; _lastPos = p; _velocity = Vector3.zero; return; }
        if (!(dt > 0f)) return;
        if (Application.isPlaying) dt = Mathf.Max(dt, Time.deltaTime);   // the field caps dt after a hitch; the move was the whole frame's
        Vector3 raw = (p - _lastPos) / dt;
        raw.y = 0f;
        if (raw.sqrMagnitude > kTeleportSpeed * kTeleportSpeed) raw = Vector3.zero;
        _velocity = Vector3.Lerp(_velocity, raw, 1f - Mathf.Exp(-dt / kVelocitySmoothing));
        _lastPos = p;
    }

    // 1 on the ground, 0 at heightAboveGroundFade above it or higher.
    public float GroundWeight()
    {
        if (!(heightAboveGroundFade > 0f)) return 1f;
        Vector3 foot = Foot;
        float ground;
        if (groundHeight != null) ground = groundHeight(foot.x, foot.z);
        else
        {
            // the fade band first (the common case: one short ray); a miss there with ground further down is airborne
            if (!RaycastGround(foot, kRayUp + heightAboveGroundFade, out ground))
                return RaycastGround(foot, kRayUp + kRayLength, out _) ? 0f : 1f;   // no ground below at all: grounded
        }
        return Mathf.Clamp01(1f - (foot.y - ground) / heightAboveGroundFade);
    }

    // Nearest ground hit straight down from just above the foot; our own colliders are skipped (the filter loop only
    // runs when the nearest hit is one of them).
    bool RaycastGround(Vector3 foot, float length, out float ground)
    {
        ground = 0f;
        Vector3 o = foot + Vector3.up * kRayUp;
        if (!Physics.Raycast(o, Vector3.down, out var first, length, groundMask, QueryTriggerInteraction.Ignore)) return false;
        if (first.collider == null || !first.collider.transform.IsChildOf(transform)) { ground = first.point.y; return true; }
        int n = Physics.RaycastNonAlloc(o, Vector3.down, s_hits, length, groundMask, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var h = s_hits[i];
            if (h.collider == null || h.collider.transform.IsChildOf(transform)) continue;   // not our own body
            if (h.distance < best) { best = h.distance; ground = h.point.y; }
        }
        return best < float.MaxValue;
    }

    struct Candidate { public float d2; public Vector4 a, b; }
    static readonly List<Candidate> s_scratch = new();

    // Fills dst with up to max splats, two float4 each (the layout of _Benders in WindField.compute):
    //   (foot x, foot z, radius, push), (trail x, trail z, drag x, drag z)
    // for the enabled benders whose splat touches the square of halfExtent around centre, nearest first when more than
    // max qualify. dt advances each bender's velocity (0: same instant, velocity kept). Drops destroyed entries.
    // Returns the count.
    public static int Gather(WindSettings s, Vector2 centre, float halfExtent, float dt, Vector4[] dst, int max)
    {
        s_scratch.Clear();
        max = Mathf.Min(max, dst.Length / 2);
        float speedRef = Mathf.Max(0.1f, s.benderSpeedRef);
        for (int i = s_active.Count - 1; i >= 0; i--)
        {
            var bd = s_active[i];
            if (bd == null) { s_active.RemoveAt(i); continue; }   // destroyed without OnDisable: never upload it
            if (!bd.isActiveAndEnabled) continue;
            bd.Track(dt);
            if (!(bd.radius > 0f) || !(bd.strength > 0f)) continue;
            float w = bd.GroundWeight();
            if (!(w > 0f)) continue;

            Vector3 foot = bd.Foot;
            var f = new Vector2(foot.x, foot.z);
            var v = new Vector2(bd._velocity.x, bd._velocity.z);
            float speed = v.magnitude;
            float sf = Mathf.Clamp01(speed / speedRef);
            Vector2 trail = -v * Mathf.Max(0f, s.benderTrailSeconds);
            float maxTrail = Mathf.Max(0f, s.benderTrailMaxRadii) * bd.radius;
            if (trail.sqrMagnitude > maxTrail * maxTrail) trail *= maxTrail / trail.magnitude;
            Vector2 drag = speed > 1e-4f ? v / speed * (s.benderDrag * sf) : Vector2.zero;

            float reach = bd.radius + trail.magnitude;
            Vector2 off = f - centre;
            if (Mathf.Abs(off.x) > halfExtent + reach || Mathf.Abs(off.y) > halfExtent + reach) continue;

            float push = s.tramplePush * bd.strength * w * (1f + s.benderSpeedBoost * sf);
            s_scratch.Add(new Candidate
            {
                d2 = off.sqrMagnitude,
                a = new Vector4(f.x, f.y, bd.radius, push),
                b = new Vector4(trail.x, trail.y, drag.x, drag.y),
            });
        }
        if (s_scratch.Count > max) s_scratch.Sort((x, y) => x.d2.CompareTo(y.d2));
        int n = Mathf.Min(max, s_scratch.Count);
        for (int i = 0; i < n; i++)
        {
            dst[2 * i] = s_scratch[i].a;
            dst[2 * i + 1] = s_scratch[i].b;
        }
        s_scratch.Clear();
        return n;
    }
}
