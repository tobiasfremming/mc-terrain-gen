using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// The scene's wind (Scripts/Wind/WIND.md). Ghost of Tsushima's model (Rockenbeck, GDC 2021 "Blowing from the West"):
//   Vector       one global wind (WindSettings.globalDirection x globalSpeed x strengthScale)
//   Noise        a living pressure field (two fBm octaves drifting with the wind and evolving) turned into wind with
//                World Domain's Buffer C formula: -grad p x 0.4 + Coriolis turn, then v / (1 + |v|) x globalSpeed
//   Vorticles    up to 256 invisible wind particles (vortex, straight gust, outward blast), summed by brute force; a CPU
//                spawner sends gusts across the field from upwind; gameplay adds more (AddVorticle)
//   Displacement the grass spring: a per-texel underdamped spring in a second, finer texture whose rest point is the
//                wind lean (absolute speed, WindSettings.leanMaxDeg / leanU0) + the trample; AddImpulse kicks it
// Each frame Shaders/Compute/WindField.compute writes camera-centred textures (snapped to whole texels so a fixed world
// point does not swim) and this publishes them as shader globals (WindCommon.hlsl). Textures ping-pong: the Prev
// globals are last frame's, for motion vectors.
//
// One per scene, found or made by whoever needs it (WindField.Ensure): GrassLab and TerrainGrass now, trees, water and
// the gust particles later.
[DefaultExecutionOrder(-100)]
[DisallowMultipleComponent]
public class WindField : MonoBehaviour
{
    // 48 bytes; mirrors WindVorticle in WindCommon.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    public struct Vorticle
    {
        public Vector3 pos;        // world centre
        public float radius;       // m
        public Vector3 axisOrDir;  // vortex: spin axis (+y = counter-clockwise from above); gust: push/travel direction; blast: unused
        public float strength;     // m/s at the strongest point
        public float life;         // s
        public float age;          // s (dead once age >= life)
        public int kind;           // KindVortex, KindGust, KindBlast
#pragma warning disable 0169
        float _pad;
#pragma warning restore 0169
    }
    public const int KindVortex = 0, KindGust = 1, KindBlast = 2;
    public const int VorticleStride = 48;
    public const int MaxVorticles = 256;
    public const int MaxImpulsesPerFrame = 64;

    public WindSettings settings;
    [Tooltip("The field is centred here and the trample follows it. Empty: the main camera.")]
    public Transform target;
    [Tooltip("Multiplies the global vector, the pressure-noise wind and spawned gusts (TerrainGrass: WorldConfig.windStrength). Vorticles added through the API are not scaled.")]
    public float strengthScale = 1f;
    [Tooltip("Trample radius around target.position - up x eyeHeight (m). 0 = off. Owners copy GrassSettings.trampleRadius here.")]
    public float trampleRadius = 1.1f;
    [Tooltip("The trample sits this far below the target (a camera at eye height; 0 for a player transform at the feet).")]
    public float eyeHeight = 1.6f;
    [Tooltip("The CPU gust spawner (tests turn it off).")]
    public bool spawnGusts = true;

    static WindField s_instance;
    public static WindField Instance => s_instance;

    // Finds the scene's WindField or makes one; fills in its settings if it has none.
    public static WindField Ensure(WindSettings settingsIfMissing = null)
    {
        if (s_instance == null) s_instance = FindFirstObjectByType<WindField>();
        if (s_instance == null)
        {
            var go = new GameObject("WindField");
            s_instance = go.AddComponent<WindField>();
        }
        if (s_instance.settings == null) s_instance.settings = settingsIfMissing;
        return s_instance;
    }

    static readonly int
        kWindTex = Shader.PropertyToID("_WindTex"), kWindTexPrev = Shader.PropertyToID("_WindTexPrev"),
        kWindInteract = Shader.PropertyToID("_WindInteract"), kWindInteractPrev = Shader.PropertyToID("_WindInteractPrev"),
        kWindOrigin = Shader.PropertyToID("_WindOrigin"), kWindOriginPrev = Shader.PropertyToID("_WindOriginPrev"),
        kWindInteractOrigin = Shader.PropertyToID("_WindInteractOrigin"), kWindInteractOriginPrev = Shader.PropertyToID("_WindInteractOriginPrev"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindVorticles = Shader.PropertyToID("_WindVorticles"),
        kWindVorticleCount = Shader.PropertyToID("_WindVorticleCount"), kWindGrass = Shader.PropertyToID("_WindGrass"),
        kWindGrassBob = Shader.PropertyToID("_WindGrassBob"), kWindGrassFlutter = Shader.PropertyToID("_WindGrassFlutter"),
        kWindFine = Shader.PropertyToID("_WindFine"), kWindFinePrev = Shader.PropertyToID("_WindFinePrev"),
        kWindIn = Shader.PropertyToID("_WindIn"), kLean = Shader.PropertyToID("_Lean"),
        // compute
        kWindOut = Shader.PropertyToID("_WindOut"), kInteractOut = Shader.PropertyToID("_InteractOut"),
        kInteractIn = Shader.PropertyToID("_InteractIn"), kVorticles = Shader.PropertyToID("_Vorticles"),
        kImpulses = Shader.PropertyToID("_Impulses"), kImpulseCount = Shader.PropertyToID("_ImpulseCount"),
        kRes = Shader.PropertyToID("_Res"), kInteractRes = Shader.PropertyToID("_InteractRes"),
        kOrigin = Shader.PropertyToID("_Origin"), kInteractOriginCs = Shader.PropertyToID("_InteractOriginCs"),
        kInteractShift = Shader.PropertyToID("_InteractShift"), kGlobal = Shader.PropertyToID("_Global"),
        kPressure = Shader.PropertyToID("_Pressure"), kAdvect = Shader.PropertyToID("_Advect"),
        kEvolve = Shader.PropertyToID("_Evolve"), kSpring = Shader.PropertyToID("_Spring"),
        kTrample = Shader.PropertyToID("_Trample"), kDt = Shader.PropertyToID("_Dt");

    ComputeShader _cs;
    int _kAdvect, _kWind, _kInteract;
    readonly RenderTexture[] _wind = new RenderTexture[2];
    readonly RenderTexture[] _interact = new RenderTexture[2];
    int _cur;
    int _res, _ires;
    GraphicsBuffer _vortBuf, _impulseBuf;
    readonly Vorticle[] _vort = new Vorticle[MaxVorticles];   // as last uploaded; age tracked on the CPU too (slot reuse)
    readonly float[] _cpuAge = new float[MaxVorticles];
    readonly List<int> _dirty = new();
    int _nextSlot;
    readonly Vector4[] _impulses = new Vector4[MaxImpulsesPerFrame * 2];
    int _impulseCount;
    System.Random _rng;
    float _spawnAcc;

    double _time, _advX, _advZ;                // seconds; metres the pressure field has drifted
    double _fineX, _fineZ;                     // fine-noise scroll (cells, wrapped by FinePeriod)
    Vector4 _fine, _finePrev;
    Vector2Int _windTexel, _interactTexel;      // min-corner texel index (origin / texel size)
    Vector4 _origin, _originPrev, _iorigin, _ioriginPrev;
    bool _hasPrev;
    bool _published;   // Step has set the shader globals (Dispose zeroes them)

    public float WindTime => (float)_time;
    public Vector4 Origin => _origin;
    public Vector4 InteractOrigin => _iorigin;
    public RenderTexture WindTexture => _wind[_cur];
    public RenderTexture InteractTexture => _interact[_cur];
    public GraphicsBuffer VorticleBuffer => _vortBuf;
    // The global vector after strengthScale, m/s, world x / z.
    public Vector2 GlobalVector
    {
        get
        {
            if (settings == null) return Vector2.zero;
            return GlobalDir(settings) * (settings.globalSpeed * strengthScale);
        }
    }

    static Vector2 GlobalDir(WindSettings s)
    {
        var d = new Vector2(s.globalDirection.x, s.globalDirection.z);
        return d.sqrMagnitude > 1e-8f ? d.normalized : Vector2.right;
    }

    void OnEnable()
    {
        if (s_instance == null) s_instance = this;
    }

    void OnDisable()
    {
        if (s_instance == this) s_instance = null;
        Dispose();
    }

    // Frees the GPU resources and, if this field published the wind globals, zeroes their origins (w = 0: every
    // WindSample returns 0). OnDisable calls it; EditMode tests (no OnDisable outside play mode) call it in TearDown.
    // The field rebuilds itself on the next Step.
    public void Dispose()
    {
        if (_published)
        {
            _published = false;
            Shader.SetGlobalVector(kWindOrigin, Vector4.zero);
            Shader.SetGlobalVector(kWindOriginPrev, Vector4.zero);
            Shader.SetGlobalVector(kWindInteractOrigin, Vector4.zero);
            Shader.SetGlobalVector(kWindInteractOriginPrev, Vector4.zero);
        }
        Release();
    }

    void Update()
    {
        // One field drives the globals: a second WindField in the scene stays idle instead of overwriting them.
        if (s_instance == null) s_instance = this;
        if (s_instance != this) return;
        // TODO(world-domain): replace globalDirection/globalSpeed with WorldDomainSimulator.Wind sampled at the
        // target's map uv once World Domain drives the world.
        Step(UnityEngine.Time.deltaTime);
    }

    // Adds a vorticle (its age is usually 0); returns its slot, or -1 when all 256 are alive or v.life <= 0.
    public int AddVorticle(Vorticle v)
    {
        if (!(v.life > 0f)) return -1;
        for (int n = 0; n < MaxVorticles; n++)
        {
            int i = (_nextSlot + n) % MaxVorticles;
            if (_cpuAge[i] < _vort[i].life) continue;   // alive
            _vort[i] = v;
            _cpuAge[i] = Mathf.Max(0f, v.age);
            if (!_dirty.Contains(i)) _dirty.Add(i);
            _nextSlot = (i + 1) % MaxVorticles;
            return i;
        }
        return -1;
    }

    // A one-off kick to the interaction spring: push (blade heights per second, horizontal) times a (1 - u^2)^2 falloff
    // within radius of pos. Applied on the next Step; up to 64 per frame (the rest are dropped).
    public void AddImpulse(Vector3 pos, float radius, Vector3 push)
    {
        if (_impulseCount >= MaxImpulsesPerFrame || !(radius > 0f)) return;
        _impulses[_impulseCount * 2] = new Vector4(pos.x, pos.y, pos.z, radius);
        _impulses[_impulseCount * 2 + 1] = new Vector4(push.x, push.y, push.z, 0f);
        _impulseCount++;
    }

    public int AliveVorticles
    {
        get
        {
            int n = 0;
            for (int i = 0; i < MaxVorticles; i++) if (_cpuAge[i] < _vort[i].life) n++;
            return n;
        }
    }

    Vector3 TargetPosition()
    {
        if (target != null) return target.position;
        var cam = Camera.main;
        return cam != null ? cam.transform.position : transform.position;
    }

    bool EnsureResources()
    {
        if (settings == null || settings.compute == null || !SystemInfo.supportsComputeShaders) return false;
        int res = Mathf.Clamp(settings.resolution, 8, 1024);
        int ires = Mathf.Clamp(settings.interactResolution, 8, 2048);
        if (_cs != settings.compute || res != _res || ires != _ires || _wind[0] == null || !_wind[0].IsCreated())
        {
            Release();
            _cs = settings.compute;
            _kAdvect = _cs.FindKernel("CSAdvectVorticles");
            _kWind = _cs.FindKernel("CSWind");
            _kInteract = _cs.FindKernel("CSInteract");
            _res = res; _ires = ires;
            for (int i = 0; i < 2; i++)
            {
                _wind[i] = MakeRt("WindTex" + i, res);
                _interact[i] = MakeRt("WindInteract" + i, ires);
            }
            _vortBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxVorticles, VorticleStride);
            for (int i = 0; i < MaxVorticles; i++) _vort[i].age = _cpuAge[i];   // a rebuild re-uploads the live ones
            _vortBuf.SetData(_vort);
            _impulseBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxImpulsesPerFrame * 2, 16);
            _dirty.Clear();
            _hasPrev = false;
        }
        _rng ??= new System.Random(settings.seed);
        return true;
    }

    static RenderTexture MakeRt(string name, int res)
    {
        var rt = new RenderTexture(res, res, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
        {
            name = name, enableRandomWrite = true, useMipMap = false, autoGenerateMips = false,
            filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
        };
        rt.Create();
        var active = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, Color.clear);
        RenderTexture.active = active;
        return rt;
    }

    void Release()
    {
        for (int i = 0; i < 2; i++)
        {
            if (_wind[i] != null) { _wind[i].Release(); DestroyImmediate(_wind[i]); _wind[i] = null; }
            if (_interact[i] != null) { _interact[i].Release(); DestroyImmediate(_interact[i]); _interact[i] = null; }
        }
        _vortBuf?.Dispose(); _vortBuf = null;
        _impulseBuf?.Dispose(); _impulseBuf = null;
        _cs = null;
        _res = _ires = 0;
        _hasPrev = false;
        // the GPU copy is gone: every vorticle is re-uploaded on the next EnsureResources
    }

    static int FloorToInt(double v) => (int)System.Math.Floor(v);

    // One frame of wind: spawner, vorticle advection, the wind texture, the interaction spring, the globals.
    // Update calls it with Time.deltaTime; tests call it directly (dt 0 re-renders the same instant).
    public bool Step(float dt)
    {
        if (!EnsureResources()) return false;
        var s = settings;
        dt = Mathf.Clamp(dt, 0f, 0.1f);
        _time += dt;

        Vector3 tp = TargetPosition();
        Vector2 dir = GlobalDir(s);
        float speed = s.globalSpeed * strengthScale;
        Vector2 gvec = dir * speed;
        _advX += gvec.x * (double)dt;
        _advZ += gvec.y * (double)dt;
        // fine noise: fineNoiseSpeed x the global wind, in cells, wrapped by the noise's period (seamless: the hash repeats)
        double fineStep = s.fineNoiseSpeed * (double)dt / s.fineNoiseScale;
        _fineX = WrapFine(_fineX + gvec.x * fineStep);
        _fineZ = WrapFine(_fineZ + gvec.y * fineStep);
        _finePrev = _hasPrev ? _fine : Vector4.zero;
        _fine = new Vector4(1f / s.fineNoiseScale, s.fineNoiseAmp, (float)_fineX, (float)_fineZ);
        if (!_hasPrev) _finePrev = _fine;

        // --- origins, snapped to whole texels of each texture
        float texel = s.extent / _res;
        float itexel = s.interactExtent / _ires;
        var wt = new Vector2Int(FloorToInt(tp.x / (double)texel) - _res / 2, FloorToInt(tp.z / (double)texel) - _res / 2);
        var it = new Vector2Int(FloorToInt(tp.x / (double)itexel) - _ires / 2, FloorToInt(tp.z / (double)itexel) - _ires / 2);
        Vector2Int shift = _hasPrev ? it - _interactTexel : new Vector2Int(1 << 20, 1 << 20);   // no history: read zeros
        _originPrev = _hasPrev ? _origin : Vector4.zero;
        _ioriginPrev = _hasPrev ? _iorigin : Vector4.zero;
        _windTexel = wt; _interactTexel = it;
        _origin = new Vector4(wt.x * texel, wt.y * texel, texel, s.extent);
        _iorigin = new Vector4(it.x * itexel, it.y * itexel, itexel, s.interactExtent);
        _cur ^= 1;
        int prev = _cur ^ 1;

        // --- CPU side of the vorticles: ages (slot reuse) and the gust spawner
        for (int i = 0; i < MaxVorticles; i++) if (_cpuAge[i] < _vort[i].life) _cpuAge[i] += dt;
        if (spawnGusts && speed > 0.5f && s.gustSpawnPerSecond > 0f)
        {
            _spawnAcc += s.gustSpawnPerSecond * dt;
            while (_spawnAcc >= 1f) { _spawnAcc -= 1f; SpawnGust(tp, dir, speed); }
        }
        foreach (int i in _dirty) _vortBuf.SetData(_vort, i, i, 1);
        _dirty.Clear();
        if (_impulseCount > 0) _impulseBuf.SetData(_impulses, 0, 0, _impulseCount * 2);

        // --- uniforms
        _cs.SetInt(kRes, _res);
        _cs.SetInt(kInteractRes, _ires);
        _cs.SetVector(kOrigin, _origin);
        _cs.SetVector(kInteractOriginCs, _iorigin);
        _cs.SetInts(kInteractShift, shift.x, shift.y, 0, 0);
        _cs.SetVector(kGlobal, new Vector4(gvec.x, gvec.y, s.globalSpeed, strengthScale));
        float invL = 1f / s.pressureScaleLarge, invS = 1f / s.pressureScaleSmall;
        _cs.SetVector(kPressure, new Vector4(invL, invS, s.pressureGain, s.coriolis));
        // the pattern drifts with the wind: q = (xz - drift) / scale; drift is accumulated in doubles and only cast to
        // float here (not wrapped: the integer-hashed noise has no period to wrap by). At 4 m/s and a 12 m scale the
        // small octave's offset reaches ~1.2e4 noise units after 10 h, where a float still resolves ~1e-3 units
        // (1 cm): the drift stays smooth for sessions of tens of hours; evolve (0.15 units/s) grows slower still.
        _cs.SetVector(kAdvect, new Vector4((float)(-_advX * invL), (float)(-_advZ * invL), (float)(-_advX * invS), (float)(-_advZ * invS)));
        float evolve = (float)(_time * s.pressureEvolve);
        _cs.SetVector(kEvolve, new Vector4(evolve, evolve * 1.7f, 0f, 0f));
        int substeps = Mathf.Clamp(Mathf.CeilToInt(dt * 120f), 1, 12);   // <= 1/120 s per spring step
        SpringCoefficients(s.responseHz, s.responseDamping, out float springK, out float springC);
        _cs.SetVector(kSpring, new Vector4(springK, springC, s.maxDisplacement, substeps));
        _cs.SetVector(kLean, new Vector4(s.leanMaxDeg * Mathf.Deg2Rad, 1f / (s.leanU0 * s.leanU0), 0f, 0f));
        Vector3 tr = tp - Vector3.up * eyeHeight;
        _cs.SetVector(kTrample, new Vector4(tr.x, tr.z, Mathf.Max(0f, trampleRadius), s.tramplePush));
        _cs.SetFloat(kDt, dt);
        _cs.SetInt(kImpulseCount, _impulseCount);

        // --- dispatches
        _cs.SetBuffer(_kAdvect, kVorticles, _vortBuf);
        _cs.Dispatch(_kAdvect, (MaxVorticles + 63) / 64, 1, 1);

        _cs.SetBuffer(_kWind, kVorticles, _vortBuf);
        _cs.SetTexture(_kWind, kWindOut, _wind[_cur]);
        _cs.Dispatch(_kWind, (_res + 7) / 8, (_res + 7) / 8, 1);

        _cs.SetBuffer(_kInteract, kImpulses, _impulseBuf);
        _cs.SetTexture(_kInteract, kInteractIn, _interact[prev]);
        _cs.SetTexture(_kInteract, kInteractOut, _interact[_cur]);
        _cs.SetTexture(_kInteract, kWindIn, _wind[_cur]);
        _cs.Dispatch(_kInteract, (_ires + 7) / 8, (_ires + 7) / 8, 1);
        _impulseCount = 0;

        if (!_hasPrev)
        {
            // first frame: last frame's wind = this frame's (motion vectors), last frame's interaction = this one's
            Graphics.CopyTexture(_wind[_cur], _wind[prev]);
            Graphics.CopyTexture(_interact[_cur], _interact[prev]);
            _originPrev = _origin;
            _ioriginPrev = _iorigin;
            _hasPrev = true;
        }

        // --- globals (WindCommon.hlsl)
        Shader.SetGlobalTexture(kWindTex, _wind[_cur]);
        Shader.SetGlobalTexture(kWindTexPrev, _wind[prev]);
        Shader.SetGlobalTexture(kWindInteract, _interact[_cur]);
        Shader.SetGlobalTexture(kWindInteractPrev, _interact[prev]);
        Shader.SetGlobalVector(kWindOrigin, _origin);
        Shader.SetGlobalVector(kWindOriginPrev, _originPrev);
        Shader.SetGlobalVector(kWindInteractOrigin, _iorigin);
        Shader.SetGlobalVector(kWindInteractOriginPrev, _ioriginPrev);
        Shader.SetGlobalVector(kWindGlobal, new Vector4(gvec.x, gvec.y, s.globalSpeed, (float)_time));
        Shader.SetGlobalVector(kWindGrass, new Vector4(s.leanMaxDeg * Mathf.Deg2Rad, 1f / (s.leanU0 * s.leanU0), 1f / s.leanU0, 0f));
        Shader.SetGlobalVector(kWindGrassBob, new Vector4(s.bobHz, s.bobAmp, s.bobWindAmp, s.flutterHz));
        Shader.SetGlobalVector(kWindGrassFlutter, new Vector4(s.flutterAmp, s.flutterGustAmp, s.flutterTwist, 0f));
        Shader.SetGlobalVector(kWindFine, _fine);
        Shader.SetGlobalVector(kWindFinePrev, _finePrev);
        Shader.SetGlobalBuffer(kWindVorticles, _vortBuf);
        Shader.SetGlobalInt(kWindVorticleCount, MaxVorticles);
        _published = true;
        return true;
    }

    // A straight gust upwind of the target (extent x 0.45 back, +-0.4 extent across), aimed downwind +-15 degrees,
    // living as long as it takes to cross 0.9 extent at the global speed.
    void SpawnGust(Vector3 tp, Vector2 dir, float speed)
    {
        var s = settings;
        float R() => (float)_rng.NextDouble();
        var perp = new Vector2(-dir.y, dir.x);
        Vector2 c = new Vector2(tp.x, tp.z) - dir * (s.extent * 0.45f) + perp * (Mathf.Lerp(-0.4f, 0.4f, R()) * s.extent);
        float ang = Mathf.Lerp(-15f, 15f, R()) * Mathf.Deg2Rad;
        var d = new Vector2(dir.x * Mathf.Cos(ang) - dir.y * Mathf.Sin(ang), dir.x * Mathf.Sin(ang) + dir.y * Mathf.Cos(ang));
        AddVorticle(new Vorticle
        {
            pos = new Vector3(c.x, tp.y - eyeHeight, c.y),
            radius = Mathf.Lerp(s.gustRadius.x, s.gustRadius.y, R()),
            axisOrDir = new Vector3(d.x, 0f, d.y),
            strength = Mathf.Lerp(s.gustStrength.x, s.gustStrength.y, R()) * strengthScale,
            life = Mathf.Clamp(s.extent * 0.9f / speed, 4f, 90f),
            age = 0f,
            kind = KindGust,
        });
    }

    // --- test hooks: synchronous readback + the shader's bilinear sample (texel centres at (i + 0.5) x texel, clamped)
    public Vector4 SampleWindForTest(Vector3 worldPos) => SampleReadback(_wind[_cur], _origin, worldPos);
    public Vector4 SampleInteractForTest(Vector3 worldPos) => SampleReadback(_interact[_cur], _iorigin, worldPos);

    static Vector4 SampleReadback(RenderTexture rt, Vector4 origin, Vector3 p)
    {
        if (rt == null) return Vector4.zero;
        var req = AsyncGPUReadback.Request(rt);
        req.WaitForCompletion();
        if (req.hasError) return Vector4.zero;
        var data = req.GetData<ushort>();
        int n = rt.width;
        float fx = (p.x - origin.x) / origin.z - 0.5f, fz = (p.z - origin.y) / origin.z - 0.5f;
        int x0 = Mathf.FloorToInt(fx), z0 = Mathf.FloorToInt(fz);
        float tx = fx - x0, tz = fz - z0;
        Vector4 T(int x, int z)
        {
            x = Mathf.Clamp(x, 0, n - 1); z = Mathf.Clamp(z, 0, n - 1);
            int b = (z * n + x) * 4;
            return new Vector4(Mathf.HalfToFloat(data[b]), Mathf.HalfToFloat(data[b + 1]), Mathf.HalfToFloat(data[b + 2]), Mathf.HalfToFloat(data[b + 3]));
        }
        return Vector4.Lerp(Vector4.Lerp(T(x0, z0), T(x0 + 1, z0), tx), Vector4.Lerp(T(x0, z0 + 1), T(x0 + 1, z0 + 1), tx), tz);
    }

    // --- CPU mirrors (WindCommon.hlsl)
    public const int FinePeriod = 256;   // = WIND_FINE_PERIOD

    static double WrapFine(double v)
    {
        v %= FinePeriod;
        return v < 0.0 ? v + FinePeriod : v;
    }

    // = WindLeanRad: leanMax x (1 - exp(-U^2 / U0^2)), radians.
    public static float LeanRad(float U, float leanMaxDeg, float leanU0) =>
        leanMaxDeg * Mathf.Deg2Rad * (1f - Mathf.Exp(-U * U / (leanU0 * leanU0)));

    // = WindLeanPush's magnitude: the tip push (blade heights) that leans an upright blade by LeanRad, tan(lean).
    public static float LeanPush(float U, float leanMaxDeg, float leanU0) => Mathf.Tan(LeanRad(U, leanMaxDeg, leanU0));

    // The grass spring's k and damping from its natural frequency (Hz) and damping ratio: k = omega^2, c = 2 zeta omega.
    public static void SpringCoefficients(float hz, float zeta, out float k, out float c)
    {
        float w = 2f * Mathf.PI * hz;
        k = w * w;
        c = 2f * zeta * w;
    }
}
