using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// The sulfur biome's life above the ground: the springs' water (yellow and
// green, every body steaming), the geysers, the fumaroles (steaming vents in
// the ground), and the toxic air.
//
// The springs are built into SulfurField's ground (SulfurMath.SpringCell /
// SpringFlat), so each basin and its water level are known exactly: no basin
// search, no flood fill. This only enumerates the spring cells around the
// viewer and registers a flat WaterSystem body per spring (the disc reaches
// the lip's crest; past the shore it is under the rock), a steam plume, and a
// WaterGeyser in each crater's vent.
//
// The air: fog and a global URP volume (colour filter, desaturation), faded in
// by the sulfur biome's weight under the viewer.
//
// Added on Play by Bootstrap when the world has a SulfurField with springs
// (flat worlds; planets are not handled yet).
public class SulfurSprings : MonoBehaviour
{
    [Tooltip("Springs within this distance (m) of the viewer get their water, steam and geysers.")]
    public float drawDistance = 350f;
    [Tooltip("Looks of the two kinds of pool. Empty: built at runtime from the colours below.")]
    public WaterPreset yellowPreset, greenPreset;
    [Tooltip("Steam over every pool: particles per second per 10 m2 of water.")]
    public float steamRate = 1.2f;

    [Tooltip("Fumaroles (steaming vents in the ground) within this distance (m) of the viewer steam.")]
    public float fumaroleDistance = 220f;

    [Header("Toxic air")]
    public Color fogColor = new Color(0.60f, 0.58f, 0.30f);
    [Tooltip("ExpSq fog density in the sulfur biome.")]
    public float fogDensity = 0.0045f;
    [Tooltip("Post-processing colour filter (multiplies the image).")]
    public Color colorFilter = new Color(1f, 0.92f, 0.60f);
    [Range(-100f, 100f)] public float saturation = -12f;
    [Range(0f, 1f)] public float airWeight = 1f;

    MCChunkManager _mgr;
    SulfurField _field;
    BiomeDensityField _world;
    int _biome = -1;
    float[] _w = new float[BiomeDensityField.MaxBiomes];

    class Site { public readonly List<int> water = new List<int>(); public GameObject go; }
    readonly Dictionary<long, Site> _sites = new Dictionary<long, Site>();
    readonly List<long> _drop = new List<long>();
    readonly HashSet<long> _seen = new HashSet<long>();
    float _nextScan;
    readonly Dictionary<long, GameObject> _vents = new Dictionary<long, GameObject>();
    readonly HashSet<long> _ventSeen = new HashSet<long>();
    Material _steamMat;
    WaterPreset _yellow, _green;
    bool _ownYellow, _ownGreen;

    GameObject _volGo;
    Volume _vol;
    VolumeProfile _profile;
    bool _fog0; FogMode _fogMode0; Color _fogCol0; float _fogDens0;
    float _air;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    internal static void Bootstrap()
    {
        var mgr = Object.FindFirstObjectByType<MCChunkManager>();
        if (mgr == null || mgr.worldConfig == null) return;
        if (Object.FindFirstObjectByType<SulfurSprings>() != null) return;
        if (!FindSulfur(mgr.worldConfig.EffectiveDensity, out _, out _, out _)) return;
        mgr.gameObject.AddComponent<SulfurSprings>();
    }

    static bool FindSulfur(DensityField f, out SulfurField sulfur, out BiomeDensityField world, out int biome)
    {
        sulfur = null; world = null; biome = -1;
        if (f is SulfurField s) { sulfur = s; return true; }
        if (f is BiomeDensityField b)
            for (int i = 0; i < b.BiomeCount; i++)
                if (b.FieldAt(i) is SulfurField sf) { sulfur = sf; world = b; biome = i; return true; }
        return false;
    }

    void Start()
    {
        _mgr = GetComponent<MCChunkManager>();
        if (_mgr == null) _mgr = Object.FindFirstObjectByType<MCChunkManager>();
        if (_mgr == null || _mgr.worldConfig == null || !FindSulfur(_mgr.worldConfig.EffectiveDensity, out _field, out _world, out _biome))
        {
            enabled = false;
            return;
        }
        _steamMat = WaterParticles.SoftMaterial("Sulfur steam");
        _yellow = yellowPreset; _green = greenPreset;
        if (_yellow == null) { _yellow = MakePreset(false); _ownYellow = true; }
        if (_green == null) { _green = MakePreset(true); _ownGreen = true; }

        _fog0 = RenderSettings.fog; _fogMode0 = RenderSettings.fogMode; _fogCol0 = RenderSettings.fogColor; _fogDens0 = RenderSettings.fogDensity;
        _volGo = new GameObject("Sulfur air (volume)");
        _volGo.transform.SetParent(transform, false);
        _vol = _volGo.AddComponent<Volume>();
        _vol.isGlobal = true;
        _vol.priority = 5f;
        _profile = ScriptableObject.CreateInstance<VolumeProfile>();
        var ca = _profile.Add<ColorAdjustments>(true);
        ca.colorFilter.Override(colorFilter);
        ca.saturation.Override(saturation);
        _vol.sharedProfile = _profile;
        _vol.weight = 0f;
    }

    // Acidic sulfur water: yellow absorbs blue (milky, sulfur in suspension);
    // green absorbs red and blue (the iron/algae pools).
    static WaterPreset MakePreset(bool green)
    {
        var p = ScriptableObject.CreateInstance<WaterPreset>();
        p.name = green ? "Sulfur pool (green, runtime)" : "Sulfur pool (yellow, runtime)";
        if (green)
        {
            p.absorption = new Vector3(1.1f, 0.22f, 0.85f);
            p.scatterColor = new Color(0.06f, 0.30f, 0.12f, 1f);
            p.turbidity = 0.6f;
            p.turbidityColor = new Color(0.12f, 0.36f, 0.15f, 1f);
            p.shallowTint = new Color(1.0f, 1.12f, 0.9f, 1f);
        }
        else
        {
            p.absorption = new Vector3(0.22f, 0.32f, 1.5f);
            p.scatterColor = new Color(0.36f, 0.29f, 0.03f, 1f);
            p.turbidity = 0.85f;
            p.turbidityColor = new Color(0.46f, 0.38f, 0.06f, 1f);
            p.shallowTint = new Color(1.12f, 1.06f, 0.8f, 1f);
        }
        p.normalStrength = 0.18f;
        p.flowSpeed = 0.04f;
        p.causticStrength = 0.3f;
        p.foamStrength = 0.25f;
        return p;
    }

    Transform Viewer()
    {
        if (_mgr != null && _mgr.target != null) return _mgr.target;
        return Camera.main != null ? Camera.main.transform : null;
    }

    float SulfurWeight(float x, float z)
    {
        if (_world == null) return 1f;
        int n = _world.BiomeCount;
        _world.ComputeWeights(x, z, _w, n);
        return _biome >= 0 && _biome < n ? _w[_biome] : 0f;
    }

    void Update()
    {
        Transform v = Viewer();
        if (v == null || _field == null) return;
        Vector3 eye = v.position;

        // the air
        float target = SulfurWeight(eye.x, eye.z) * airWeight;
        _air = Mathf.MoveTowards(_air, target, Time.deltaTime * 0.5f);
        if (_vol != null) _vol.weight = _air;
        if (_air > 0.001f)
        {
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = Color.Lerp(_fogCol0, fogColor, _air);
            RenderSettings.fogDensity = Mathf.Lerp(_fog0 ? _fogDens0 : 0f, fogDensity, _air);
        }
        else RestoreFog();

        if (Time.time >= _nextScan) { _nextScan = Time.time + 0.5f; Scan(eye); }
    }

    void Scan(Vector3 eye)
    {
        var q = _field.Params();
        if (q.springChance <= 0f) return;
        float cell = q.springCell;
        int r = Mathf.CeilToInt(drawDistance / cell) + 1;
        int cx0 = Mathf.FloorToInt(eye.x / cell), cz0 = Mathf.FloorToInt(eye.z / cell);
        _seen.Clear();
        float keep2 = drawDistance * 1.2f * drawDistance * 1.2f, add2 = drawDistance * drawDistance;
        for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++)
            {
                int cx = cx0 + dx, cz = cz0 + dz;
                long key = ((long)cx << 32) ^ (uint)cz;
                if (!SulfurMath.SpringCell(ref q, cx, cz, out SulfurMath.Spring s)) continue;
                float ex = s.x - eye.x, ez = s.z - eye.z, d2 = ex * ex + ez * ez;
                bool have = _sites.ContainsKey(key);
                if (d2 > (have ? keep2 : add2)) continue;
                if (!have)
                {
                    if (!SulfurMath.SpringFlat(ref q, s)) continue;
                    if (SulfurWeight(s.x, s.z) < 0.98f) continue;   // only where the ground is all sulfur (the basin is whole)
                    _sites[key] = Spawn(in s, ref q);
                }
                _seen.Add(key);
            }
        _drop.Clear();
        foreach (var kv in _sites) if (!_seen.Contains(kv.Key)) _drop.Add(kv.Key);
        foreach (long k in _drop) { Despawn(_sites[k]); _sites.Remove(k); }
        ScanVents(eye, ref q);
    }

    // Fumaroles: 1-5 vents per cell that has them, anywhere in the biome (rock
    // or plain), never in the water. Each gets a thin steam plume at the surface
    // found straight down from above (the topmost surface: on a ledge, not under it).
    void ScanVents(Vector3 eye, ref SulfurGpuParams q)
    {
        if (q.fumaroleChance <= 0f) return;
        DensityField field = _mgr.worldConfig.EffectiveDensity;
        float top = q.baseHeight + 200f, bottom = q.baseHeight - 200f;
        if (field.TryGetHeightBounds(out float lo, out float hi)) { top = hi + 2f; bottom = lo - 2f; }
        float cell = q.fumaroleCell;
        int r = Mathf.CeilToInt(fumaroleDistance / cell) + 1;
        int cx0 = Mathf.FloorToInt(eye.x / cell), cz0 = Mathf.FloorToInt(eye.z / cell);
        float keep2 = fumaroleDistance * 1.2f * fumaroleDistance * 1.2f, add2 = fumaroleDistance * fumaroleDistance;
        _ventSeen.Clear();
        for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++)
                for (int k = 0; k < SulfurMath.MaxVents; k++)
                {
                    int cx = cx0 + dx, cz = cz0 + dz;
                    if (!SulfurMath.Fumarole(ref q, cx, cz, k, out float vx, out float vz, out float strength)) break;
                    long key = ((((long)cx << 24) ^ (long)(cz & 0xFFFFFF)) << 3) | (long)k;
                    float ex = vx - eye.x, ez = vz - eye.z, d2 = ex * ex + ez * ez;
                    bool have = _vents.ContainsKey(key);
                    if (d2 > (have ? keep2 : add2)) continue;
                    if (!have)
                    {
                        if (SulfurWeight(vx, vz) < 0.9f) continue;
                        SulfurMath.Ground(ref q, vx, vz, SulfurMath.Region(ref q, vx, vz), out _, out float shore);
                        if (shore < 0.6f) continue;   // in or at the water: the pools steam anyway
                        if (!SurfaceDown(field, new Vector3(vx, top, vz), top - bottom, out float y)) continue;
                        var go = new GameObject("Fumarole");
                        go.transform.SetParent(transform, false);
                        go.transform.position = new Vector3(vx, y - 0.1f, vz);
                        AddPlume(go, strength);
                        _vents[key] = go;
                    }
                    _ventSeen.Add(key);
                }
        _drop.Clear();
        foreach (var kv in _vents) if (!_ventSeen.Contains(kv.Key)) _drop.Add(kv.Key);
        foreach (long k in _drop) { if (_vents[k] != null) Destroy(_vents[k]); _vents.Remove(k); }
    }

    // First solid straight down (sphere-traced, then bisected), as PlantScatter.FindSurface.
    static bool SurfaceDown(DensityField field, Vector3 origin, float length, out float y)
    {
        y = 0f;
        float t = 0f, d = field.Sample(origin, 0.5f);
        if (d > 0f) return false;
        float tAir = 0f;
        bool found = false;
        for (int i = 0; i < 200 && t < length; i++)
        {
            float tn = Mathf.Min(t + Mathf.Clamp(-d * 0.5f, 0.25f, 16f), length);
            float dn = field.Sample(origin + Vector3.down * tn, 0.5f);
            if (dn >= 0f) { tAir = t; t = tn; found = true; break; }
            t = tn; d = dn;
        }
        if (!found) return false;
        float a = tAir, b = t;
        for (int i = 0; i < 8; i++) { float m = 0.5f * (a + b); if (field.Sample(origin + Vector3.down * m, 0.5f) >= 0f) b = m; else a = m; }
        y = origin.y - 0.5f * (a + b);
        return true;
    }

    // A fumarole's plume: a thin column that billows and drifts as it rises.
    void AddPlume(GameObject go, float strength)
    {
        go.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, Vector3.up);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.maxParticles = 200;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(4f, 8f + 4f * strength);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f + 0.6f * strength, 1.2f + 1.4f * strength);
        main.startSize = new ParticleSystem.MinMaxCurve(0.4f, 0.9f + 0.6f * strength);
        main.startColor = new Color(0.95f, 0.95f, 0.9f, 0.14f + 0.12f * strength);
        main.gravityModifier = -0.02f;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 9f;
        shape.radius = 0.15f + 0.25f * strength;
        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(0.5f);
        vel.y = new ParticleSystem.MinMaxCurve(0f);
        vel.z = new ParticleSystem.MinMaxCurve(0.2f);
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.35f;
        noise.frequency = 0.4f;
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 4f + 3f * strength));
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.97f, 0.85f), 1f) },
                     new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.12f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var em = ps.emission;
        em.rateOverTime = 4f + 12f * strength;
        var rend = go.GetComponent<ParticleSystemRenderer>();
        rend.sharedMaterial = _steamMat;
        rend.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
    }

    Site Spawn(in SulfurMath.Spring s, ref SulfurGpuParams q)
    {
        var site = new Site();
        var go = new GameObject(s.kind == SulfurMath.KindGeyser ? "Sulfur geyser" : s.kind == SulfurMath.KindTerraces ? "Sulfur terraces" : "Sulfur pool");
        go.transform.SetParent(transform, false);
        go.transform.position = new Vector3(s.x, q.baseHeight, s.z);
        go.SetActive(false);   // so the components below get their settings before Awake

        System.Span<SulfurMath.Pool> pools = stackalloc SulfurMath.Pool[SulfurMath.MaxPools];
        int n = SulfurMath.SpringPools(ref q, s, pools);
        var ws = WaterSystem.GetOrCreate();
        DensityField field = _mgr.worldConfig.EffectiveDensity;
        for (int i = 0; i < n; i++)
        {
            var pl = pools[i];
            float level = q.baseHeight + pl.level;
            float reach = pl.Rc * (1f + pl.warp) + 0.5f;
            var desc = new WaterBodyDesc
            {
                centre = new Vector3(pl.x, level, pl.z),
                up = Vector3.up,
                radii = new Vector2(reach, reach),
                level = level,
                preset = s.green ? _green : _yellow,
            };
            // the water fills its organic basin: the project's flood fill on the real field
            var fp = WaterFlood.Fill(field, desc, Mathf.Clamp(pl.R * 0.06f, 0.2f, 0.4f), pl.Rt * (1f + pl.warp) + 1f, go.name);
            if (fp.leaked || fp.wetCount == 0) continue;   // never draw water that is not held
            desc.footprint = fp;
            if (ws != null) site.water.Add(ws.Register(desc));
            var steam = new GameObject("Steam");
            steam.transform.SetParent(go.transform, false);
            steam.transform.position = new Vector3(pl.x, level, pl.z);
            AddSteam(steam, pl.R, pl.geyser);
        }
        if (s.kind == SulfurMath.KindGeyser && n > 0)
        {
            var vent = new GameObject("Geyser");
            vent.transform.SetParent(go.transform, false);
            vent.transform.position = new Vector3(pools[0].x, q.baseHeight + pools[0].level, pools[0].z);
            var g = vent.AddComponent<WaterGeyser>();
            g.seed = (int)(s.hash & 0x7FFFFFFF);
            g.ventRadius = Mathf.Max(0.5f, 0.6f * pools[0].R);
            g.heightRange = new Vector2(6f, 18f);
        }
        go.SetActive(true);
        site.go = go;
        return site;
    }

    void AddSteam(GameObject parent, float radius, bool vent)
    {
        var go = new GameObject("Steam");
        go.transform.SetParent(parent.transform, false);
        go.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, Vector3.up);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.maxParticles = 300;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(4f, 9f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 0.7f);
        main.startSize = new ParticleSystem.MinMaxCurve(1.5f, 4f);
        main.startColor = new Color(0.94f, 0.94f, 0.86f, 0.16f);
        main.gravityModifier = -0.02f;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = Mathf.Max(0.3f, radius * 0.9f);
        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(0.4f);
        vel.y = new ParticleSystem.MinMaxCurve(0.25f);
        vel.z = new ParticleSystem.MinMaxCurve(0.15f);
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 2.4f));
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.97f, 0.85f), 1f) },
                     new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var em = ps.emission;
        float area = Mathf.PI * radius * radius;
        em.rateOverTime = Mathf.Clamp(steamRate * area / 10f, vent ? 3f : 1.5f, 40f);
        var rend = go.GetComponent<ParticleSystemRenderer>();
        rend.sharedMaterial = _steamMat;
        rend.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
    }

    void Despawn(Site s)
    {
        var ws = WaterSystem.GetOrCreate();
        if (ws != null) foreach (int id in s.water) ws.Unregister(id);
        if (s.go != null) Destroy(s.go);
    }

    void RestoreFog()
    {
        RenderSettings.fog = _fog0;
        RenderSettings.fogMode = _fogMode0;
        RenderSettings.fogColor = _fogCol0;
        RenderSettings.fogDensity = _fogDens0;
    }

    void OnDestroy()
    {
        foreach (var kv in _sites) Despawn(kv.Value);
        _sites.Clear();
        foreach (var kv in _vents) if (kv.Value != null) Destroy(kv.Value);
        _vents.Clear();
        if (_field != null) RestoreFog();
        if (_profile != null) Destroy(_profile);
        if (_steamMat != null) Destroy(_steamMat);
        if (_ownYellow && _yellow != null) Destroy(_yellow);
        if (_ownGreen && _green != null) Destroy(_green);
    }
}
