using System.Collections.Generic;
using UnityEngine;

// Creature wakes: the ripples a creature leaves where its body touches water (water-look-fixes, W6).
//
// One central scan, not a component per creature. CreatureWorld hands this class its spine sims every frame; the
// scan runs at ScanRate Hz, keeps the MaxScanned creatures nearest the camera that are inside GatherRadius (a bound on
// the work: the water field's point query answers anywhere in its window), tests each one's contact points (feet, then body joints) against
// the water surface under them, and emits through WaterRipples.Emit, which snaps onto the field. No raycasts, no
// per-frame allocation (candidate and contact arrays are reused; a creature's state object is made once, when it is
// first seen).
//
// What it emits, per creature that touches water:
//   wake    moving: one ripple per WakeSpacing metres moved (idle: one per IdleInterval s), gain from speed x size
//   splash  the first contact after being dry (landing, a flyer dipping) and the last one on leaving: a stronger ripple
//
// Budget: a creature ripple is only born while fewer than MaxCreatureSlots creature ripples are alive (born in the last
// ripple life), so creatures can never hold more than that many of WaterRipples' 32 transient slots; the nearest
// creature is served first, so under pressure it is the far ones that go quiet. Every emitted contact lies within
// BandMax (0.7 m) of the surface of the layer it is in, inside the 0.75 m layer guard of the field shader.
public sealed class CreatureWakes
{
    // ---- tunables
    public const float ScanRate = 10f;            // scans a second
    public const float GatherRadius = 60f;        // m from the camera (the wakes anyone would see)
    public const int MaxScanned = 8;              // creatures tested per scan (nearest first)
    public const int MaxContacts = 8;             // contact points a creature offers
    public const int MaxCreatureSlots = 12;       // of WaterRipples' 32 slots
    public const int MaxPerCreatureEmit = 2;      // ripples one creature makes per emission
    public const float MinGap = 0.15f;            // s between a creature's ripples
    public const float IdleInterval = 0.9f;       // s between ripples while it stands in water
    public const float BandMax = 0.7f;            // m: contact band above/below the surface; under the 0.75 m layer guard
    public const float SplashDebounce = 0.3f;     // s a creature must be dry (wet) before the next entry (exit) splash
    public const float Strength = 1f;             // scale on every gain

    // What the scan asks of the water: the surface height of the layer p is in (false: no water there).
    public interface IWaterQuery { bool TrySurface(Vector3 p, out float surfaceY); }
    // Optional on an IWaterQuery: told before each creature's contacts whether to renew their answers (a creature last
    // seen wet, or not seen yet) or only ask where there is none (one last seen dry: its stale "dry" answers are reused,
    // so dry creatures do not flood the field's point query).
    public interface IRefreshHint { bool Refresh { set; } }
    // Where a wake ripple goes (the world position is on the water surface).
    public interface ISink { void Emit(Vector3 surfacePoint, float gain); }

    // One creature as the scan sees it. contactStart indexes the shared contact array.
    public struct Candidate
    {
        public object key;           // identity (the CreatureSim)
        public Vector3 centre;       // for the distance to the camera
        public float sizeScale;
        public float speed;          // m/s
        public int contactStart, contactCount;
    }

    sealed class State
    {
        public bool init, wasWet;
        public float lastWetTime = -1e9f, lastEmitTime = -1e9f, lastIdleTime = -1e9f;
        public Vector3 lastEmitPos, lastWetPoint;
        public float lastWetSize, lastWetSpeed;
        public int lastSeenScan;
    }

    readonly Dictionary<object, State> _state = new Dictionary<object, State>();
    readonly List<object> _scratchKeys = new List<object>();
    readonly float[] _born = new float[MaxCreatureSlots];   // birth times of creature ripples (-inf = free)
    readonly int[] _pick = new int[MaxScanned];
    readonly float[] _pickD2 = new float[MaxScanned];
    float _accum;
    int _scan;

    public int ScansRun => _scan;

    public CreatureWakes() { for (int i = 0; i < _born.Length; i++) _born[i] = float.NegativeInfinity; }

    // ---------------------------------------------------------------- pure gain functions (tested)

    // Disturbance of a creature of this size: sqrt, clamped (a mouse barely marks the water, a giant is no more than 2x).
    public static float SizeFactor(float sizeScale) => Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0f, sizeScale)), 0.35f, 2f);

    // 0..1: speed against what is brisk for that size (bigger animals are brisk faster).
    public static float SpeedFactor(float speed, float sizeScale) =>
        Mathf.Clamp01(Mathf.Max(0f, speed) / (1.2f * Mathf.Sqrt(Mathf.Max(0.05f, sizeScale))));

    // A wake ripple: standing still gives 25 % of the gain, a brisk pace 100 %; contact = ContactGain (1 at the surface).
    public static float WakeGain(float speed, float sizeScale, float contact) =>
        Mathf.Clamp(contact * SizeFactor(sizeScale) * (0.25f + 0.75f * SpeedFactor(speed, sizeScale)) * Strength, 0f, 2f);

    // A splash ring (landing, leaving): stronger than any wake, up to the 2.0 WaterRipples.AddImpulse allows.
    public static float SplashGain(float speed, float sizeScale) =>
        Mathf.Clamp(SizeFactor(sizeScale) * (0.9f + 0.6f * SpeedFactor(speed, sizeScale)) * Strength, 0f, 2f);

    // Metres a creature moves between wake ripples.
    public static float WakeSpacing(float sizeScale) => Mathf.Clamp(0.35f * sizeScale, 0.2f, 1.5f);

    // The band (m) above and below the surface in which a contact disturbs it; both stay under BandMax.
    public static float FadeAbove(float sizeScale) => Mathf.Clamp(0.1f + 0.1f * sizeScale, 0.1f, BandMax);
    public static float FadeBelow(float sizeScale) => Mathf.Clamp(0.3f + 0.4f * sizeScale, 0.3f, BandMax);

    // ---------------------------------------------------------------- the scan

    // Call every frame. Runs a scan when ScanRate says one is due; `candidates[0..n)` and `contacts` are read only then
    // (so a caller may skip filling them on frames this returns false for: see Due).
    public bool Due(float dt)
    {
        _accum += dt;
        if (_accum < 1f / ScanRate) return false;
        _accum = Mathf.Min(_accum - 1f / ScanRate, 1f / ScanRate);
        return true;
    }

    // Number of the creature-owned ripples alive at `now` (born within `life`).
    public int AliveCreatureRipples(float now, float life)
    {
        int n = 0;
        for (int i = 0; i < _born.Length; i++) if (now - _born[i] < life) n++;
        return n;
    }

    // One scan. Returns the number of ripples emitted. `life` = WaterRipples.life (a ripple's lifetime).
    public int Scan(float now, float life, Vector3 camera, Candidate[] candidates, int n, Vector3[] contacts,
                    IWaterQuery water, ISink sink)
    {
        _scan++;
        // the nearest MaxScanned inside the gather radius (insertion into a small sorted array)
        int picked = 0;
        float r2 = GatherRadius * GatherRadius;
        for (int i = 0; i < n; i++)
        {
            float d2 = (candidates[i].centre - camera).sqrMagnitude;
            if (d2 > r2 || candidates[i].contactCount <= 0) continue;
            if (picked == MaxScanned && d2 >= _pickD2[picked - 1]) continue;
            int at = picked < MaxScanned ? picked++ : picked - 1;
            while (at > 0 && _pickD2[at - 1] > d2) { _pick[at] = _pick[at - 1]; _pickD2[at] = _pickD2[at - 1]; at--; }
            _pick[at] = i; _pickD2[at] = d2;
        }

        int emitted = 0;
        for (int k = 0; k < picked; k++)
            emitted += ScanOne(now, life, ref candidates[_pick[k]], contacts, water, sink);

        if ((_scan & 63) == 0) Prune();
        return emitted;
    }

    int ScanOne(float now, float life, ref Candidate c, Vector3[] contacts, IWaterQuery water, ISink sink)
    {
        if (!_state.TryGetValue(c.key, out State st)) { st = new State(); _state[c.key] = st; }
        if (st.init && _scan - st.lastSeenScan > 1) st = _state[c.key] = new State();   // fell out of the nearest few and came back: stale
        st.lastSeenScan = _scan;

        if (water is IRefreshHint hint) hint.Refresh = !st.init || st.wasWet;
        float above = FadeAbove(c.sizeScale), below = FadeBelow(c.sizeScale);
        float wake = 0f;
        int touching = 0;
        // the contacts touching water: remember the two strongest (feet first in the array, so ties go to feet)
        Vector3 p0 = default, p1 = default; float g0 = 0f, g1 = 0f;
        for (int j = 0; j < c.contactCount; j++)
        {
            Vector3 p = contacts[c.contactStart + j];
            if (!water.TrySurface(p, out float sy)) continue;
            float height = p.y - sy;
            float cg = WaterRippleEmitters.ContactGain(height, above, below);
            if (cg <= 0f) continue;
            touching++;
            Vector3 sp = new Vector3(p.x, sy, p.z);
            if (cg > g0) { p1 = p0; g1 = g0; p0 = sp; g0 = cg; }
            else if (cg > g1) { p1 = sp; g1 = cg; }
        }
        bool wet = touching > 0;

        if (!st.init)
        {
            st.init = true; st.wasWet = wet;
            if (wet) { st.lastWetTime = now; st.lastWetPoint = p0; st.lastEmitPos = p0; st.lastWetSize = c.sizeScale; st.lastWetSpeed = c.speed; }
            return 0;
        }

        int emitted = 0;
        if (wet)
        {
            bool entering = !st.wasWet && now - st.lastWetTime >= SplashDebounce;
            st.wasWet = true;
            st.lastWetTime = now; st.lastWetPoint = p0; st.lastWetSize = c.sizeScale; st.lastWetSpeed = c.speed;
            if (entering)
            {
                if (TryBirth(now, life, p0, SplashGain(c.speed, c.sizeScale), sink)) { emitted++; st.lastEmitTime = now; st.lastEmitPos = p0; }
                return emitted;
            }
            if (now - st.lastEmitTime < MinGap) return 0;
            bool moving = c.speed > 0.1f;
            float spacing = WakeSpacing(c.sizeScale);
            bool moved = (p0 - st.lastEmitPos).sqrMagnitude >= spacing * spacing;
            bool idleDue = now - st.lastEmitTime >= IdleInterval;
            if (!(moving ? moved || idleDue : idleDue)) return 0;
            wake = WakeGain(c.speed, c.sizeScale, g0);
            if (TryBirth(now, life, p0, wake, sink)) emitted++;
            if (touching > 1 && (p1 - p0).sqrMagnitude > 0.25f * spacing * spacing
                && TryBirth(now, life, p1, WakeGain(c.speed, c.sizeScale, g1), sink)) emitted++;
            if (emitted > 0) { st.lastEmitTime = now; st.lastEmitPos = p0; }
        }
        else if (st.wasWet && now - st.lastWetTime >= SplashDebounce)
        {
            st.wasWet = false;   // left the water: a softer ring where it last touched
            if (TryBirth(now, life, st.lastWetPoint, 0.6f * SplashGain(st.lastWetSpeed, st.lastWetSize), sink)) { emitted++; st.lastEmitTime = now; }
        }
        return emitted;
    }

    // Emits if a creature slot is free (fewer than MaxCreatureSlots alive); records its birth. False: capped or gain 0.
    bool TryBirth(float now, float life, Vector3 surfacePoint, float gain, ISink sink)
    {
        if (!(gain > 0f)) return false;
        int free = -1;
        for (int i = 0; i < _born.Length; i++) if (!(now - _born[i] < life)) { free = i; break; }
        if (free < 0) return false;
        _born[free] = now;
        sink.Emit(surfacePoint, gain);
        return true;
    }

    // Forget creatures not seen for a while (despawned, or far away).
    void Prune()
    {
        _scratchKeys.Clear();
        foreach (var kv in _state) if (_scan - kv.Value.lastSeenScan > 128) _scratchKeys.Add(kv.Key);
        for (int i = 0; i < _scratchKeys.Count; i++) _state.Remove(_scratchKeys[i]);
        _scratchKeys.Clear();
    }

    public int TrackedCreatures => _state.Count;

    // ---------------------------------------------------------------- the live adapters

    sealed class FieldWater : IWaterQuery, IRefreshHint
    {
        public bool Refresh { get; set; } = true;
        public bool TrySurface(Vector3 p, out float surfaceY)
        {
            var f = WaterField.Instance;
            surfaceY = 0f;
            if (f == null) return false;
            // the point query (16 B a contact, answered 1-3 frames later): never the 129 x 129 query gather, so the
            // wakes work in a scene where nothing else keeps that gather alive; a contact without an answer yet is dry
            var s = f.SamplePoint(p, Refresh ? WaterField.PointAsk.Refresh : WaterField.PointAsk.IfUnknown);
            surfaceY = s.surface;
            return s.valid;
        }
    }

    sealed class RippleSink : ISink
    {
        public void Emit(Vector3 surfacePoint, float gain) => WaterRipples.Emit(surfacePoint, gain);
    }

    static readonly IWaterQuery LiveWater = new FieldWater();
    internal static IWaterQuery LiveWaterForTests => LiveWater;
    static readonly ISink LiveSink = new RippleSink();

    Candidate[] _cands = new Candidate[16];
    Vector3[] _contacts = new Vector3[16 * MaxContacts];

    // CreatureWorld's per-frame call. Does nothing (and touches nothing) unless there is a live WaterRipples, a live water
    // field and a camera; fills and scans only on the frames a scan is due.
    public void Frame(float dt, IReadOnlyList<CreatureSim> sims)
    {
        if (WaterRipples.Instance == null || WaterField.Instance == null) return;
        if (!Due(dt)) return;
        Camera cam = Camera.main;
        if (cam == null) return;
        Vector3 camPos = cam.transform.position;

        int n = 0;
        float r2 = GatherRadius * GatherRadius;
        for (int i = 0; i < sims.Count; i++)
        {
            CreatureSim sim = sims[i];
            if (sim.Joints.Length == 0 || (sim.Joints[0] - camPos).sqrMagnitude > r2) continue;
            if (n == _cands.Length)
            {
                System.Array.Resize(ref _cands, n * 2);
                System.Array.Resize(ref _contacts, n * 2 * MaxContacts);
            }
            _cands[n] = new Candidate
            {
                key = sim, centre = sim.Joints[0], sizeScale = sim.SizeScale, speed = sim.Speed,
                contactStart = n * MaxContacts, contactCount = FillContacts(sim, _contacts, n * MaxContacts)
            };
            n++;
        }
        Scan(WaterRipples.Now, WaterRipples.Instance.life, camPos, _cands, n, _contacts, LiveWater, LiveSink);
    }

    // The body's contact points: the feet (up to 5 legs, the ground point), then spine joints spread along the body
    // (head, middle, tail: a swimmer or a flyer's belly). Returns the count written at dst[at..].
    public static int FillContacts(CreatureSim sim, Vector3[] dst, int at)
    {
        int k = 0;
        LegState[] legs = sim.Legs;
        int nl = legs != null ? Mathf.Min(legs.Length, 5) : 0;
        // spread over the legs when there are more than 5 (a centipede): every (len/5)-th
        for (int i = 0; i < nl; i++) dst[at + k++] = legs[legs.Length > 5 ? i * legs.Length / 5 : i].foot;
        Vector3[] j = sim.Joints;
        int want = MaxContacts - k;
        if (want > 3) want = 3;
        for (int i = 0; i < want && j.Length > 0; i++)
            dst[at + k++] = j[want == 1 ? 0 : i * (j.Length - 1) / (want - 1)];
        return k;
    }
}
