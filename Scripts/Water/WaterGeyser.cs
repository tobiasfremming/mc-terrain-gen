using UnityEngine;

// A geyser (water Task 13 addendum; sulfur-biome ready). World-generic: it erupts along `up` (+Y in a flat world,
// radial on a planet). A deterministic cycle per seed (period and height drawn from it):
//   quiet     nothing but a faint wisp
//   gurgle    steam puffs, small splashes in the vent pool
//   eruption  a jet of water arcing up under gravity to ~height, a broad steam plume drifting with the wind,
//             ripple impulses on the vent pool
//   decay     the column falls, the steam lingers
// The vent pool is carved by the hydrology (HydrologyAsset.pools, kind "vent") and filled by a pour.
// No allocation per frame: the particle modules are structs and only their rates change.
public class WaterGeyser : MonoBehaviour
{
    public int seed = 1;
    [Tooltip("Cycle length range (s); the seed picks one.")]
    public Vector2 periodRange = new Vector2(45f, 90f);
    [Tooltip("Jet height range (m); the seed picks one.")]
    public Vector2 heightRange = new Vector2(8f, 20f);
    public Vector3 wind = new Vector3(1.2f, 0f, 0.5f);
    [Tooltip("Vent radius (m): where the jet starts and the ripples go.")]
    public float ventRadius = 1.2f;

    public const int JetMaxParticles = 600, SteamMaxParticles = 250;

    public enum Phase { Quiet, Gurgle, Eruption, Decay }

    public float Period { get; private set; }
    public float Height { get; private set; }
    public Phase Current { get; private set; }

    ParticleSystem _jet, _steam;
    Material _mat;
    float _offset;        // shifts the cycle (Trigger)
    float _nextRipple;

    // The cycle of a seed: period and height, and the phase and intensity (0..1) at time t. Pure.
    public static void Cycle(int seed, Vector2 periodRange, Vector2 heightRange, out float period, out float height)
    {
        uint h = TerrainNoise.Hash((uint)seed, 0x6E7Bu, 0x51u);
        float u = (h & 0xFFFF) / 65535f, v = (h >> 16) / 65535f;
        period = Mathf.Lerp(periodRange.x, periodRange.y, u);
        height = Mathf.Lerp(heightRange.x, heightRange.y, v);
    }

    public static Phase PhaseAt(float t, float period, out float intensity)
    {
        float c = Mathf.Repeat(t, Mathf.Max(1f, period)) / Mathf.Max(1f, period);
        if (c < 0.55f) { intensity = 0f; return Phase.Quiet; }
        if (c < 0.70f) { intensity = (c - 0.55f) / 0.15f; return Phase.Gurgle; }
        if (c < 0.85f) { intensity = 1f; return Phase.Eruption; }
        intensity = 1f - (c - 0.85f) / 0.15f;
        return Phase.Decay;
    }

    void Awake()
    {
        Cycle(seed, periodRange, heightRange, out float p, out float hgt);
        Period = p; Height = hgt;
        _offset = (TerrainNoise.Hash((uint)seed, 0x0FF5u, 0x77u) & 0xFFFF) / 65535f * p;   // geysers do not erupt in step
        _mat = WaterParticles.SoftMaterial("Geyser");
        _jet = MakeSystem("Geyser jet", JetMaxParticles, true);
        _steam = MakeSystem("Geyser steam", SteamMaxParticles, false);
    }

    void OnDestroy() { if (_mat != null) Destroy(_mat); }

    // Erupt now (the lab's key): the cycle jumps to the start of its eruption.
    public void Trigger() => _offset = 0.7f * Period - Time.time;

    ParticleSystem MakeSystem(string name, int max, bool jet)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, Vector3.up);   // the cone points up
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.maxParticles = max;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        float vJet = Mathf.Sqrt(2f * 9.81f * Height);
        if (jet)
        {
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 2f * vJet / 9.81f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.75f * vJet, vJet);
            main.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.7f);
            main.startColor = new Color(0.92f, 0.96f, 1f, 0.55f);
            main.gravityModifier = 1f;
        }
        else
        {
            main.startLifetime = new ParticleSystem.MinMaxCurve(4f, 8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 4f);
            main.startSize = new ParticleSystem.MinMaxCurve(2f, 5f);
            main.startColor = new Color(0.95f, 0.95f, 0.95f, 0.22f);
            main.gravityModifier = -0.05f;
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(wind.x);
            vel.y = new ParticleSystem.MinMaxCurve(wind.y);
            vel.z = new ParticleSystem.MinMaxCurve(wind.z);
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 2.2f));
        }
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = jet ? 6f : 20f;
        shape.radius = Mathf.Max(0.2f, jet ? 0.35f * ventRadius : ventRadius);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var em = ps.emission;
        em.rateOverTime = 0f;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = _mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ps.Play();
        return ps;
    }

    void Update()
    {
        if (_jet == null) return;
        Current = PhaseAt(Time.time + _offset, Period, out float k);
        float jetRate = 0f, steamRate = 3f;   // a faint wisp when quiet
        switch (Current)
        {
            case Phase.Gurgle: jetRate = 15f * k; steamRate = 3f + 12f * k; break;
            case Phase.Eruption: jetRate = 260f; steamRate = 30f; break;
            case Phase.Decay: jetRate = 260f * k * k; steamRate = 8f + 22f * k; break;
        }
        var e1 = _jet.emission; e1.rateOverTime = jetRate;
        var e2 = _steam.emission; e2.rateOverTime = steamRate;
        // the vent pool ripples while it gurgles and erupts
        if (Current != Phase.Quiet && Time.time >= _nextRipple)
        {
            WaterRipples.Emit(transform.position, Current == Phase.Gurgle ? 0.35f : 1f);
            _nextRipple = Time.time + (Current == Phase.Gurgle ? 0.9f : 0.35f);
        }
    }
}
