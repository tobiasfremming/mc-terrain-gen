using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Gust particles (grass-ghost Task 5; Scripts/Wind/WIND.md). Ghost of Tsushima makes its wind visible with what the
// gusts carry: leaves, grass bits and faint streaks. 4096 particles live on the GPU (Shaders/Compute/WindParticles.compute):
// they spawn only where the WindField's gust channel is above 0.55 or inside a vorticle, within 40 m of the target, and
// ride the wind texture from there. Shaders/WindParticle.shader draws them: leaves opaque-cutout, streaks transparent.
//
// Draws: the compute counts the live particles of each kind into a Structured mirror of the indirect args, which is
// Graphics.CopyBuffer'd into the IndirectArguments buffer (D3D11: no raw/structured view on an args buffer). One
// RenderPrimitivesIndirect draw per kind reads one command of that buffer; URP needs the two because a draw has one
// material, and the leaves (AlphaTest, depth/normals/motion passes) and streaks (Transparent) sit in different queues.
//
// Needs a WindField (WindField.Instance) and WindSettings.particleCompute / particleMaterial. Disabling the component
// frees the pool (GrassLab: G).
[DefaultExecutionOrder(-50)]   // after WindField (-100) has written this frame's wind
[DisallowMultipleComponent]
public class WindGustParticles : MonoBehaviour
{
    public const int Count = 4096;
    public const int Stride = 32;

    // 32 bytes; mirrors WindParticle in Shaders/Compute/WindParticleCommon.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    public struct Particle
    {
        public Vector3 pos;
        public float life;      // s left; <= 0 dead
        public Vector3 vel;
        public uint seedKind;   // bit 0 kind (0 leaf, 1 streak), bits 1..31 seed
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
    [Tooltip("Spawn attempts per second over the whole pool (only dead slots try; most attempts land outside a gust).")]
    public float attemptsPerSecond = 1500f;
    [Range(0f, 1f), Tooltip("Share of spawns that are leaves / grass bits; the rest are streaks.")]
    public float leafFraction = 0.7f;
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
        kWindTex = Shader.PropertyToID("_WindTex"), kWindOrigin = Shader.PropertyToID("_WindOrigin"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindVorticles = Shader.PropertyToID("_WindVorticles"),
        kKind = Shader.PropertyToID("_Kind"), kSrcBlend = Shader.PropertyToID("_SrcBlend"),
        kDstBlend = Shader.PropertyToID("_DstBlend"), kZWrite = Shader.PropertyToID("_ZWrite"),
        kGrassBase = Shader.PropertyToID("_GrassBase"), kGrassTip = Shader.PropertyToID("_GrassTip");

    ComputeShader _cs;
    int _kSpawn, _kUpdate;
    GraphicsBuffer _particles, _alive, _argsMirror, _args, _ground;
    Material _srcMaterial, _leafMat, _streakMat;
    MaterialPropertyBlock _mpb;
    readonly float[] _groundData = new float[kGroundN * kGroundN];
    Vector2Int _groundCell = new Vector2Int(int.MinValue, int.MinValue);
    float _groundY0 = float.NaN;
    uint _frame;
    double _time;

    WindSettings Settings => settings != null ? settings : (WindField.Instance != null ? WindField.Instance.settings : null);

    void OnDisable() => Release();
    void OnDestroy() => Release();

    void Release()
    {
        _particles?.Dispose(); _particles = null;
        _alive?.Dispose(); _alive = null;
        _argsMirror?.Dispose(); _argsMirror = null;
        _args?.Dispose(); _args = null;
        _ground?.Dispose(); _ground = null;
        DestroyMaterial(_leafMat);
        DestroyMaterial(_streakMat);
        _leafMat = _streakMat = null;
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
            // two IndirectDrawArgs (vertexCountPerInstance, instanceCount, startVertex, startInstance): leaves, streaks
            _argsMirror = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, 8, 4);
            _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, 8, 4);
            var zero = new uint[] { 6, 0, 0, 0, 6, 0, 0, 0 };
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
            _streakMat = new Material(_srcMaterial) { name = "WindParticle (streaks)", hideFlags = HideFlags.HideAndDontSave };
            _streakMat.SetFloat(kKind, 1f);
            _streakMat.SetFloat(kSrcBlend, (float)BlendMode.One);
            _streakMat.SetFloat(kDstBlend, (float)BlendMode.OneMinusSrcAlpha);
            _streakMat.SetFloat(kZWrite, 0f);
            _streakMat.SetOverrideTag("RenderType", "Transparent");
            _streakMat.renderQueue = (int)RenderQueue.Transparent;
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

    void Update()
    {
        var wf = WindField.Instance;
        var s = Settings;
        if (wf == null || wf.WindTexture == null || wf.VorticleBuffer == null || !EnsureResources(s)) return;

        float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.1f);
        _time += dt;
        _frame++;
        Vector3 tp = TargetPosition(wf);
        Vector4 grid = UpdateGround(tp);
        float feet = groundHeight != null ? groundHeight(tp.x, tp.z) : tp.y - eyeHeight;
        float chance = Mathf.Clamp01(Mathf.Max(0f, attemptsPerSecond) * dt / Count);

        Vector2 gv = wf.GlobalVector;
        var windGlobal = new Vector4(gv.x, gv.y, s.globalSpeed, wf.WindTime);
        for (int i = 0; i < 2; i++)
        {
            int k = i == 0 ? _kSpawn : _kUpdate;
            _cs.SetBuffer(k, kParticles, _particles);
            _cs.SetBuffer(k, kArgs, _argsMirror);
            _cs.SetBuffer(k, kAlive, _alive);
            _cs.SetBuffer(k, kGround, _ground);
            _cs.SetBuffer(k, kWindVorticles, wf.VorticleBuffer);
            _cs.SetTexture(k, kWindTex, wf.WindTexture);
        }
        _cs.SetVector(kWindOrigin, wf.Origin);
        _cs.SetVector(kWindGlobal, windGlobal);
        _cs.SetVector(kGroundGrid, grid);
        _cs.SetVector(kTarget, new Vector4(tp.x, feet, tp.z, spawnRadius));
        _cs.SetVector(kSpawnParams, new Vector4(chance, gustThreshold, leafFraction, Mathf.Max(spawnRadius, killRadius)));
        _cs.SetFloat(kDt, dt);
        _cs.SetFloat(kParticleTime, (float)(_time % 3600.0));   // flutter phase only: a wrap once an hour
        _cs.SetInt(kFrame, (int)_frame);

        int groups = (Count + 63) / 64;
        _cs.Dispatch(_kSpawn, groups, 1, 1);    // also resets the mirror's instance counts
        _cs.Dispatch(_kUpdate, groups, 1, 1);   // counts and lists the live particles
        Graphics.CopyBuffer(_argsMirror, _args);

        _leafMat.SetColor(kGrassBase, grassBase);
        _leafMat.SetColor(kGrassTip, grassTip);
        _mpb.SetBuffer(kParticles, _particles);
        _mpb.SetBuffer(kAlive, _alive);
        var bounds = new Bounds(new Vector3(tp.x, feet, tp.z), Vector3.one * (2f * Mathf.Max(spawnRadius, killRadius) + 20f));
        var leaves = new RenderParams(_leafMat)
        {
            worldBounds = bounds,
            shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
            receiveShadows = true,
            layer = gameObject.layer,
            motionVectorMode = MotionVectorGenerationMode.Object,   // WindParticle.shader's MotionVectors pass
            matProps = _mpb,
        };
        var streaks = new RenderParams(_streakMat)
        {
            worldBounds = bounds,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            layer = gameObject.layer,
            matProps = _mpb,
        };
        Graphics.RenderPrimitivesIndirect(leaves, MeshTopology.Triangles, _args, 1, 0);
        Graphics.RenderPrimitivesIndirect(streaks, MeshTopology.Triangles, _args, 1, 1);
    }
}
