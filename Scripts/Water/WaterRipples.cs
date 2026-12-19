using UnityEngine;

// Interactive ripples, the Fly way (port of Fly's FloorRipples + RipplePlatform.shader, mm -> m): no sim, no
// render textures. A ring buffer of 32 world-anchored sources (WaterRippleEmitters); each is an expanding
// analytic wave train whose SLOPE bends the water normal in Water.shader (ApplyRipples):
//
//   front = age * speed                       the travelling front
//   lead  = saturate((front - r) / wavelength) the train fades in behind the front
//   core  = smoothstep(0, core, r)            no singular spike at the centre
//   reach = (1 - r / reach)^2                 dies out with distance
//   life  = 1 - age / life                    and with age
//   slope = A k cos(k (r - front))            along the radial direction, A = gain * height * the envelope
// plus a second, shorter (0.55 x wavelength), faster (1.35 x speed), weaker (0.5 x height) train under the same
// envelope: real ripples disperse into a short leading train.
//
// Anyone makes ripples through the statics: WaterRipples.Emit(worldPos, gain) (a click, a drip) or
// WaterRipples.TryEmit(ref state, ...) (a paced contact: WaterRippleEmitter on the player or a creature). Safe
// with no WaterRipples alive (nothing happens). Over the live water field a source is moved onto the field's surface
// under it (within FieldSnap m: OnWater), since the field's shader keeps each ripple to the layer it was born on.
//
// Globals (every LateUpdate; positions relative to _WaterRippleOrigin, the follow camera's position, so the
// shader's floats stay small on the 1e5 m planet):
//   _WaterRipples[32]       xyz = source position - origin, w = birth time
//   _WaterRippleGain[32]    strength at birth (0 = empty or expired slot)
//   _WaterRippleNow         the clock the births are measured on
//   _WaterRippleOrigin      xyz = origin
//   _WaterRippleWave        x = wavelength, y = speed, z = reach, w = core (m, m/s)
//   _WaterRippleShape       x = life (s), y = height (m), z = normal strength, w = 1 while alive (0 = off)
//   _WaterRippleShort       x = wavelength scale, y = speed scale, z = amplitude scale of the short train
[DefaultExecutionOrder(9990)]
public class WaterRipples : MonoBehaviour
{
    public const int Slots = WaterRippleEmitters.DefaultSlots;   // MUST match MC_WATER_RIPPLES in Water.shader

    [Tooltip("Positions are published relative to this camera. Camera.main when unset.")]
    public Camera followCamera;

    [Header("Wave (metres, seconds)")]
    [Tooltip("Distance between crests of the main train (m).")]
    public float wavelength = 0.28f;
    [Tooltip("Speed of the travelling front (m/s).")]
    public float speed = 0.75f;
    [Tooltip("Distance at which a ripple has died out (m).")]
    public float reach = 3.5f;
    [Tooltip("Radius of the calm core at the source (m).")]
    public float core = 0.12f;
    [Tooltip("Seconds a ripple lives.")]
    public float life = 4.5f;
    [Tooltip("Crest height of a gain-1 ripple (m).")]
    public float height = 0.012f;
    [Tooltip("How strongly the ripple slope bends the water normal (1 = the true slope).")]
    [Range(0f, 4f)] public float normalStrength = 1f;

    [Header("Short leading train")]
    [Range(0.1f, 1f)] public float shortWavelengthScale = 0.55f;
    [Range(1f, 3f)] public float shortSpeedScale = 1.35f;
    [Range(0f, 1f)] public float shortAmplitudeScale = 0.5f;

    public static WaterRipples Instance { get; private set; }

    readonly WaterRippleEmitters _emitters = new WaterRippleEmitters(Slots);
    readonly Vector4[] _upload = new Vector4[Slots];
    readonly float[] _uploadGain = new float[Slots];

    static readonly int ID_Ripples = Shader.PropertyToID("_WaterRipples");
    static readonly int ID_Gain = Shader.PropertyToID("_WaterRippleGain");
    static readonly int ID_Now = Shader.PropertyToID("_WaterRippleNow");
    static readonly int ID_Origin = Shader.PropertyToID("_WaterRippleOrigin");
    static readonly int ID_Wave = Shader.PropertyToID("_WaterRippleWave");
    static readonly int ID_Shape = Shader.PropertyToID("_WaterRippleShape");
    static readonly int ID_SteadyCount = Shader.PropertyToID("_WaterFieldRippleCount");
    static readonly int ID_Short = Shader.PropertyToID("_WaterRippleShort");

    public WaterRippleEmitters Emitters => _emitters;

    // The clock ripple births are measured on.
    public static float Now => Time.timeSinceLevelLoad;

    // A ripple at worldPos now, at `gain` (1 = a full ripple). No-op with no WaterRipples alive.
    public static void Emit(Vector3 worldPos, float gain)
    {
        var r = Instance;
        if (r == null || !IsFinite(worldPos) || !(gain > 0f)) return;
        r._emitters.Emit(OnWater(worldPos), Now, gain);
    }

    // A paced ripple (by interval or distance moved, per source state). False when none was born.
    public static bool TryEmit(ref WaterRippleEmitters.EmitState state, Vector3 worldPos, float gain, float minInterval, float minDistance)
    {
        var r = Instance;
        if (r == null || !IsFinite(worldPos) || !(gain > 0f)) return false;
        return r._emitters.TryEmit(ref state, OnWater(worldPos), Now, gain, minInterval, minDistance);
    }

    // How far (m) a source may be moved up or down onto the water field's surface.
    public const float FieldSnap = 1.5f;

    // p on the live water field's surface under it (the layer p is in) when that is within FieldSnap; else p.
    // PeekPoint, not Sample: a ripple asks for nothing. The player, creature wakes and cave drips find their water with
    // SamplePoint, so the point answer for this column is there already (else the gather or the probe, where live);
    // stamping the gather here, on every ripple, would keep it alive for as long as anything ripples.
    // Where no query data is live, p is left as asked (the callers that need the surface have found it already).
    public static Vector3 OnWater(Vector3 p)
    {
        var f = WaterField.Instance;
        if (f == null) return p;   // Instance is cleared when the field ends
        var s = f.PeekPoint(p);
        if (s.valid && Mathf.Abs(s.surface - p.y) <= FieldSnap) p.y = s.surface;
        return p;
    }

    // Kept from the wave-equation sim's API (the cave plan's drips call it): `strength` in metres of the old
    // impulse height maps to gain strength / 0.1 (clamped 0..2); the radius is ignored - the ripple shape is
    // set on this component.
    public static void AddImpulse(Vector3 worldPos, float strength, float radius) =>
        Emit(worldPos, Mathf.Clamp(strength / 0.1f, 0f, 2f));

    static bool IsFinite(Vector3 v) =>
        !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

    void OnEnable() { if (Instance == null) Instance = this; }

    void OnDisable()
    {
        if (Instance == this) Instance = null;
        Shader.SetGlobalVector(ID_Shape, Vector4.zero);   // water shader: ripples off
    }

    void LateUpdate()
    {
        Camera cam = followCamera != null ? followCamera : Camera.main;
        Publish(cam != null ? cam.transform.position : Vector3.zero);
    }

    // Writes the globals for the current slots, positions relative to `origin`. Every frame, whether or not
    // anything was emitted: _WaterRippleNow is what ages the ripples already out there.
    public void Publish(Vector3 origin)
    {
        float now = Now;
        bool anyLive = Shader.GetGlobalFloat(ID_SteadyCount) > 0f;   // the field's steady sources use the same switch
        for (int i = 0; i < Slots; i++)
        {
            Vector4 s = _emitters.Slot(i);
            float g = _emitters.Gain(i);
            if (g > 0f && now - s.w > life) g = 0f;   // expired: the shader skips it early
            _upload[i] = new Vector4(s.x - origin.x, s.y - origin.y, s.z - origin.z, s.w);
            _uploadGain[i] = g;
            if (g > 0f) anyLive = true;
        }
        Shader.SetGlobalVectorArray(ID_Ripples, _upload);
        Shader.SetGlobalFloatArray(ID_Gain, _uploadGain);
        Shader.SetGlobalFloat(ID_Now, now);
        Shader.SetGlobalVector(ID_Origin, origin);
        Shader.SetGlobalVector(ID_Wave, new Vector4(Mathf.Max(0.01f, wavelength), Mathf.Max(0f, speed), Mathf.Max(0.01f, reach), Mathf.Max(0.001f, core)));
        Shader.SetGlobalVector(ID_Shape, new Vector4(Mathf.Max(0.01f, life), Mathf.Max(0f, height), normalStrength, anyLive ? 1f : 0f));
        Shader.SetGlobalVector(ID_Short, new Vector4(shortWavelengthScale, shortSpeedScale, shortAmplitudeScale, 0f));
    }

    // Test hook: EditMode does not run OnEnable, so a test makes its component the live one (null clears it).
    internal static void SetInstanceForTest(WaterRipples r) => Instance = r;
}
