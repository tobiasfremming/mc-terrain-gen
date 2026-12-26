using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Gust particles (grass-ghost Task 5; Scripts/Wind/WIND.md). Ghost of Tsushima makes its wind visible with what the
// gusts carry: leaves, grass bits and faint ribbons. 4096 particles live on the GPU (Shaders/Compute/WindParticles.compute):
// they spawn only where the WindField's gust channel is above 0.55 or inside a vorticle, within 40 m of the target, and
// ride the wind texture from there; fast bodies kick leaves up too. Slots 0..159 are ribbons, drawn along where they have been.
// Shaders/WindParticle.shader draws them: leaves opaque-cutout, ribbons transparent.
//
// Draws: the compute counts the live particles of each kind into a Structured mirror of the indirect args, which is
// Graphics.CopyBuffer'd into the IndirectArguments buffer (D3D11: no raw/structured view on an args buffer). One
// RenderPrimitivesIndirect draw per kind reads one command of that buffer; URP needs the two because a draw has one
// material, and the leaves (AlphaTest, depth/normals/motion passes) and ribbons (Transparent) sit in different queues.
//
// Needs a WindField (WindField.Instance) and WindSettings.particleCompute / particleMaterial. Disabling the component
// frees the pool (GrassLab: G).
[DefaultExecutionOrder(-50)]   // after WindField (-100) has written this frame's wind
[DisallowMultipleComponent]
public class WindGustParticles : MonoBehaviour
{
    public const int Count = 4096;
    public const int Stride = 32;
    public const int RibbonCount = 160, TrailPoints = 24;   // mirror WindParticleCommon.hlsl

    // 32 bytes; mirrors WindParticle in Shaders/Compute/WindParticleCommon.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    public struct Particle
    {
        public Vector3 pos;
        public float life;      // s left; <= 0 dead
        public Vector3 vel;
        public uint seedKind;   // bit 0 kind (0 leaf, 1 ribbon), bits 1..31 seed
    }

    [Tooltip("Empty: the WindField's settings.")]
    public WindSettings settings;
    [Tooltip("Particles spawn around this. Empty: the WindField's target, else the main camera.")]
    public Transform target;
    [Tooltip("The target sits this far above the ground (a camera at eye height) when no groundHeight is given.")]
    public float eyeHeight = 1.6f;
    [Tooltip("Ground height at world (x, z); GrassLab sets it. Null: flat at the target's feet.")]
    public Func<float, float, float> groundHeight;

    [Header("Spawn")]
    [Tooltip("m around the target.")]
    public float spawnRadius = 40f;
    [Tooltip("Spawn where the wind's gust channel (0..1) is above this, or inside a vorticle.")]
    public float gustThreshold = 0.55f;
    [Tooltip("Leaf spawn attempts per second over the whole pool (only dead slots try; most attempts land outside a gust).")]
    public float attemptsPerSecond = 1500f;
    [Tooltip("The same for ribbons.")]
    public float ribbonAttemptsPerSecond = 300f;
    [Tooltip("Leaves a second kicked up by a body at full speed (kickSpeed).")]
    public float kicksPerSecond = 90f;
    [Tooltip("m/s: from when a body kicks leaves up, and when it kicks them fully.")]
    public Vector2 kickSpeed = new Vector2(2f, 6f);
    [Tooltip("Seconds a ribbon's tail reaches back.")]
    [Range(0.3f, 3f)] public float ribbonSeconds = 1.4f;
    [Tooltip("Particles farther than this from the target (m, horizontal) die.")]
    public float killRadius = 48f;

    [Header("Look (copied to the runtime materials)")]
    public Color grassBase = new Color(0.13f, 0.30f, 0.06f);
    public Color grassTip = new Color(0.58f, 0.74f, 0.27f);
    public bool castShadows = true;

    const int kGroundN = 33;   // ground height samples per side, covering the kill radius + a margin

    static readonly int
        kParticles = Shader.PropertyToID("_Particles"), kArgs = Shader.PropertyToID("_Args"),
        kAlive = Shader.PropertyToID("_Alive"), kGround = Shader.PropertyToID("_Ground"),
        kGroundGrid = Shader.PropertyToID("_GroundGrid"), kTarget = Shader.PropertyToID("_Target"),
        kSpawnParams = Shader.PropertyToID("_SpawnParams"), kDt = Shader.PropertyToID("_Dt"),
        kParticleTime = Shader.PropertyToID("_ParticleTime"), kFrame = Shader.PropertyToID("_Frame"),
        kTrail = Shader.PropertyToID("_Trail"), kTrailHead = Shader.PropertyToID("_TrailHead"), kTrailNow = Shader.PropertyToID("_TrailNow"),
        kKick = Shader.PropertyToID("_Kick"), kMovers = Shader.PropertyToID("_Movers"), kMoverVel = Shader.PropertyToID("_MoverVel"),
        kWindTex = Shader.PropertyToID("_WindTex"), kWindOrigin = Shader.PropertyToID("_WindOrigin"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindVorticles = Shader.PropertyToID("_WindVorticles"),
        kKind = Shader.PropertyToID("_Kind"), kSrcBlend = Shader.PropertyToID("_SrcBlend"),
        kDstBlend = Shader.PropertyToID("_DstBlend"), kZWrite = Shader.PropertyToID("_ZWrite"),
        kGrassBase = Shader.PropertyToID("_GrassBase"), kGrassTip = Shader.PropertyToID("_GrassTip");

    // Empty: WindField.Instance.
    [NonSerialized] public WindField field;
    public GraphicsBuffer ParticleBuffer => _particles;
    public GraphicsBuffer TrailBuffer => _trail;   // xyz position, w speed; RibbonCount x TrailPoints, a ring whose newest point is TrailHead
    public int TrailHead => _trailHead;
    GraphicsBuffer _trail; int _trailHead; float _trailAge;
    const int kMaxMovers = 16;   // MAX_MOVERS in WindParticles.compute
    readonly Vector4[] _movers = new Vector4[kMaxMovers], _moverVel = new Vector4[kMaxMovers];
    readonly List<WindShape> _moving = new List<WindShape>();

    ComputeShader _cs;
    int _kSpawn, _kUpdate;
    GraphicsBuffer _particles, _alive, _argsMirror, _args, _ground;
    Material _srcMaterial, _leafMat, _ribbonMat; bool _dusty;
    static readonly int kStreakAlpha = Shader.PropertyToID("_StreakAlpha"), kStreakTint = Shader.PropertyToID("_StreakTint");
    MaterialPropertyBlock _mpb;
    readonly float[] _groundData = new float[kGroundN * kGroundN];
    Vector2Int _groundCell = new Vector2Int(int.MinValue, int.MinValue);
    float _groundY0 = float.NaN;
    uint _frame;
    double _time;

    WindSettings Settings => settings != null ? settings : (Field != null ? Field.settings : null);
    WindField Field => field != null ? field : WindField.Instance;

    void OnDisable() => Release();
    void OnDestroy() => Release();
    // Frees the pool; the next Step starts an empty one and reads the ground again. For when the ground has changed (WindLab), and tests.
    public void Dispose() => Release();

    void Release()
    {
        _particles?.Dispose(); _particles = null;
        _alive?.Dispose(); _alive = null;
        _trail?.Dispose(); _trail = null;
        _argsMirror?.Dispose(); _argsMirror = null;
        _args?.Dispose(); _args = null;
        _ground?.Dispose(); _ground = null;
        DestroyMaterial(_leafMat);
        DestroyMaterial(_ribbonMat);
        _leafMat = _ribbonMat = null;
        _srcMaterial = null;
        _cs = null;
        _groundCell = new Vector2Int(int.MinValue, int.MinValue);
        _groundY0 = float.NaN;
    }

    static void DestroyMaterial(Material m)
    {
        if (m == null) return;
        if (Application.isPlaying) Destroy(m); else DestroyImmediate(m);
    }

    bool EnsureResources(WindSettings s)
    {
        if (s == null || s.particleCompute == null || s.particleMaterial == null || !SystemInfo.supportsComputeShaders) return false;
        if (_cs != s.particleCompute || _srcMaterial != s.particleMaterial || _particles == null)
        {
            Release();
            _cs = s.particleCompute;
            _kSpawn = _cs.FindKernel("CSSpawn");
            _kUpdate = _cs.FindKernel("CSUpdate");
            _particles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Count, Stride);
            _particles.SetData(new Particle[Count]);   // all dead
            _alive = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Count, 4);
            // two IndirectDrawArgs (vertexCountPerInstance, instanceCount, startVertex, startInstance): leaves, ribbons
            _argsMirror = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, 8, 4);
            _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, 8, 4);
            _trail = new GraphicsBuffer(GraphicsBuffer.Target.Structured, RibbonCount * TrailPoints, 16);
            _trail.SetData(new Vector4[RibbonCount * TrailPoints]);
            var zero = new uint[] { 6, 0, 0, 0, (TrailPoints - 1) * 6, 0, 0, 0 };
            _argsMirror.SetData(zero);
            _args.SetData(zero);   // a CPU upload, no view: fine on an args buffer
            _ground = new GraphicsBuffer(GraphicsBuffer.Target.Structured, kGroundN * kGroundN, 4);

            _srcMaterial = s.particleMaterial;
            _leafMat = new Material(_srcMaterial) { name = "WindParticle (leaves)", hideFlags = HideFlags.HideAndDontSave };
            _leafMat.SetFloat(kKind, 0f);
            _leafMat.SetFloat(kSrcBlend, (float)BlendMode.One);
            _leafMat.SetFloat(kDstBlend, (float)BlendMode.Zero);
            _leafMat.SetFloat(kZWrite, 1f);
            _leafMat.renderQueue = (int)RenderQueue.AlphaTest;
            _ribbonMat = new Material(_srcMaterial) { name = "WindParticle (ribbons)", hideFlags = HideFlags.HideAndDontSave };
            _ribbonMat.SetFloat(kKind, 1f);
            _ribbonMat.SetFloat(kSrcBlend, (float)BlendMode.One);
            _ribbonMat.SetFloat(kDstBlend, (float)BlendMode.OneMinusSrcAlpha);
            _ribbonMat.SetFloat(kZWrite, 0f);
            _ribbonMat.SetOverrideTag("RenderType", "Transparent");
            _ribbonMat.renderQueue = (int)RenderQueue.Transparent;
            _mpb ??= new MaterialPropertyBlock();
        }
        return true;
    }

    Vector3 TargetPosition(WindField wf)
    {
        if (target != null) return target.position;
        if (wf != null && wf.target != null) return wf.target.position;
        var cam = Camera.main;
        return cam != null ? cam.transform.position : transform.position;
    }

    // Ground heights on a grid snapped to whole cells around the target (refilled when the target changes cell).
    Vector4 UpdateGround(Vector3 tp)
    {
        float half = killRadius + 4f;
        float spacing = 2f * half / (kGroundN - 1);
        var cell = new Vector2Int(Mathf.FloorToInt(tp.x / spacing), Mathf.FloorToInt(tp.z / spacing));
        float x0 = (cell.x - (kGroundN - 1) / 2) * spacing, z0 = (cell.y - (kGroundN - 1) / 2) * spacing;
        bool flat = groundHeight == null;
        float feet = tp.y - eyeHeight;
        if (cell != _groundCell || (flat && !Mathf.Approximately(feet, _groundY0)))
        {
            _groundCell = cell;
            _groundY0 = feet;
            for (int z = 0; z < kGroundN; z++)
                for (int x = 0; x < kGroundN; x++)
                    _groundData[z * kGroundN + x] = flat ? feet : groundHeight(x0 + x * spacing, z0 + z * spacing);
            _ground.SetData(_groundData);
        }
        return new Vector4(x0, z0, spacing, kGroundN);
    }

    // Fills _movers with the bodies that kick leaves up; the _Kick vector.
    Vector4 Movers(WindField wf, Vector3 tp, float dt)
    {
        WindShapes.Movers(_moving, wf, new Vector2(tp.x, tp.z), killRadius, kickSpeed.x, kMaxMovers);
        int n = _moving.Count;
        for (int i = 0; i < n; i++)
        {
            var m = _moving[i];
            _movers[i] = new Vector4(m.at.x, m.at.y, m.radius, Mathf.InverseLerp(kickSpeed.x, Mathf.Max(kickSpeed.y, kickSpeed.x + 0.1f), m.velocity.magnitude) * (1f - m.high));
            _moverVel[i] = m.velocity;
        }
        return new Vector4(Mathf.Clamp01(kicksPerSecond * n * dt / (Count - RibbonCount)), n, 0f, 0f);
    }

    void Update() { if (Step(Time.deltaTime)) Draw(); }

    // Moves everything on by dt; false when there is no wind or no compute.
    public bool Step(float dt)
    {
        var wf = Field;
        var s = Settings;
        if (wf == null || wf.WindTexture == null || wf.VorticleBuffer == null || !EnsureResources(s)) return false;

        dt = Mathf.Clamp(dt, 0f, 0.1f);
        _time += dt;
        _frame++;
        Vector3 tp = TargetPosition(wf);
        Vector4 grid = UpdateGround(tp);
        float feet = groundHeight != null ? groundHeight(tp.x, tp.z) : tp.y - eyeHeight;
        float chance = Mathf.Clamp01(Mathf.Max(0f, attemptsPerSecond) * dt / (Count - RibbonCount));
        float ribbonChance = Mathf.Clamp01(Mathf.Max(0f, ribbonAttemptsPerSecond) * dt / RibbonCount);
        Vector4 kick = Movers(wf, tp, dt);
        _trailAge += dt;
        float trailStep = ribbonSeconds / (TrailPoints - 1);
        if (_trailAge >= trailStep) { _trailAge = Mathf.Min(_trailAge - trailStep, 0.99f * trailStep); _trailHead = (_trailHead + 1) % TrailPoints; }

        Vector2 gv = wf.GlobalVector;
        var windGlobal = new Vector4(gv.x, gv.y, wf.BaseSpeed, wf.WindTime);
        for (int i = 0; i < 2; i++)
        {
            int k = i == 0 ? _kSpawn : _kUpdate;
            _cs.SetBuffer(k, kParticles, _particles);
            _cs.SetBuffer(k, kArgs, _argsMirror);
            _cs.SetBuffer(k, kTrail, _trail);
            _cs.SetBuffer(k, kAlive, _alive);
            _cs.SetBuffer(k, kGround, _ground);
            _cs.SetBuffer(k, kWindVorticles, wf.VorticleBuffer);
            _cs.SetTexture(k, kWindTex, wf.WindTexture);
        }
        _cs.SetVector(kWindOrigin, wf.Origin);
        _cs.SetVector(kWindGlobal, windGlobal);
        _cs.SetVector(kGroundGrid, grid);
        _cs.SetVector(kTarget, new Vector4(tp.x, feet, tp.z, spawnRadius));
        _cs.SetVector(kSpawnParams, new Vector4(chance, gustThreshold, ribbonChance, Mathf.Max(spawnRadius, killRadius)));
        _cs.SetFloat(kDt, dt);
        _cs.SetFloat(kParticleTime, (float)(_time % 3600.0));   // flutter phase only: a wrap once an hour
        _cs.SetInt(kFrame, (int)_frame);
        _cs.SetInt(kTrailHead, _trailHead);
        _cs.SetVector(kKick, kick);
        _cs.SetVectorArray(kMovers, _movers);
        _cs.SetVectorArray(kMoverVel, _moverVel);

        int groups = (Count + 63) / 64;
        _cs.Dispatch(_kSpawn, groups, 1, 1);    // also resets the mirror's instance counts
        _cs.Dispatch(_kUpdate, groups, 1, 1);   // counts and lists the live particles
        Graphics.CopyBuffer(_argsMirror, _args);
        _bounds = new Bounds(new Vector3(tp.x, feet, tp.z), Vector3.one * (2f * Mathf.Max(spawnRadius, killRadius) + 20f));
        return true;
    }

    Bounds _bounds;

    // dust: how thick the storm is, 0..1; white: 0 sand .. 1 snow
    public static Color StormTint(Color plain, float dust, float white) => Color.Lerp(plain, Color.Lerp(new Color(0.50f, 0.32f, 0.16f), new Color(0.74f, 0.77f, 0.82f), white), dust);

    void Draw()
    {
        _leafMat.SetColor(kGrassBase, grassBase);
        _leafMat.SetColor(kGrassTip, grassTip);
        // ribbons are drawn after the dust of a storm: they take its colour and nearly go
        float dust = SkyDust.AnyCover;
        if (dust > 0f || _dusty) { _dusty = dust > 0f; _ribbonMat.SetFloat(kStreakAlpha, _srcMaterial.GetFloat(kStreakAlpha) * (1f - 0.85f * dust)); _ribbonMat.SetColor(kStreakTint, StormTint(_srcMaterial.GetColor(kStreakTint), dust, SkyDust.Strength > 0f ? 0f : 1f)); }
        _mpb.SetBuffer(kParticles, _particles);
        _mpb.SetBuffer(kAlive, _alive);
        _mpb.SetBuffer(kTrail, _trail);
        _mpb.SetVector(kTrailNow, new Vector4(_trailHead, _trailAge * (TrailPoints - 1) / ribbonSeconds, 0f, 0f));
        var leaves = new RenderParams(_leafMat)
        {
            worldBounds = _bounds,
            shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
            receiveShadows = true,
            layer = gameObject.layer,
            motionVectorMode = MotionVectorGenerationMode.Object,   // WindParticle.shader's MotionVectors pass
            matProps = _mpb,
        };
        var ribbons = new RenderParams(_ribbonMat)
        {
            worldBounds = _bounds,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            layer = gameObject.layer,
            matProps = _mpb,
        };
        Graphics.RenderPrimitivesIndirect(leaves, MeshTopology.Triangles, _args, 1, 0);
        Graphics.RenderPrimitivesIndirect(ribbons, MeshTopology.Triangles, _args, 1, 1);
    }
}
