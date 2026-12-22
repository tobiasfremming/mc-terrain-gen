using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// One procedural shrub (procedural shrub plan, Task 3): builds a ShrubSpecies seed with ShrubBuild, uploads the branch
// table, leaf volumes and leaves, steps the wind every frame and draws the bark and the leaves with Shrub.shader in
// every pass. Self-contained: drop it on a GameObject with the species, the compute and both materials assigned
// (GrassLab places six in Task 4). Wind comes from the scene's WindField (none: the shrub stands still), trample from
// every enabled GrassBender within reach.
//
// Per frame (ShrubWind.compute):
//   CSStep       one thread group: segment springs, leaf-volume deformation springs, parents-first composition (one
//                pass per chain depth, group barriers between)
//   CSLeafClear / CSLeafCull   per leaf, like the grass: distance thinning per volume, frustum, Hi-Z occlusion against
//                the grass's pyramid (GrassHiZFeature.TryGet, read only), near / far LOD lists + a shadow-caster list
//                (frustum swept along the light, within the shadow distance); counts CopyBuffer'd into the args
//   draws        bark: one of three LOD meshes by distance, two over a short band with complementary dithers (both
//                cast, with the same dithers); leaves: near (18 verts) + far (10 verts) camera draws without shadows,
//                one ShadowsOnly draw of the casters (10 verts)
// The wind steps once per frame (LateUpdate); the leaf cull and the draws run per camera (beginCameraRendering, each draw
// bound to that camera by RenderParams.camera), so the Scene view and a second Game camera cull for their own view; a
// Scene view camera skips Hi-Z (the grass builds no pyramid for it). Plays only: there is no [ExecuteAlways], so the
// shrub draws nothing in Edit mode.
[DisallowMultipleComponent]
public class ShrubRenderer : MonoBehaviour
{
    [Header("Shrub")]
    public ShrubSpecies species;
    [Tooltip("Seed of this variant (species.variantSeeds holds the lab's six).")]
    public uint seed = 23u;

    [Header("Rendering")]
    public ComputeShader windCompute;
    [Tooltip("Shrub.shader without keywords (Materials/ShrubBark.mat).")]
    public Material barkMaterial;
    [Tooltip("Shrub.shader with _SHRUB_LEAF (Materials/ShrubLeaf.mat).")]
    public Material leafMaterial;
    public ShadowCastingMode shadows = ShadowCastingMode.On;
    [Tooltip("Empty: every Game camera draws the shrub (each culls, thins and LODs for its own eye). Set: only this Game camera (the Scene view always draws).")]
    public Camera targetCamera;
    [Tooltip("Skip leaves behind last frame's depth (the grass's Hi-Z pyramid, when the camera has one).")]
    public bool occlusionCulling = true;
    [Tooltip("m: Hi-Z depth margin (as the grass's occlusionDepthMargin).")]
    public float occlusionDepthMargin = 0.05f;

    [Header("Wind")]
    [Tooltip("x the wind field's speed at the shrub (1 = the scene's wind).")]
    [Range(0f, 3f)] public float windScale = 1f;
    [Tooltip("Benders (GrassBender) push branches; their push x this.")]
    [Range(0f, 3f)] public float trampleScale = 1f;
    [Tooltip("m above a bender's foot over which its push fades out (a person pushes the low branches, not the top).")]
    public float trampleHeight = 1.4f;

    [Header("Leaf distance")]
    [Tooltip("m: volumes start thinning their leaves here...")]
    public float thinStart = 12f;
    [Tooltip("...and keep keepFar of them from here (kept leaves grow to keep the cover).")]
    public float thinEnd = 45f;
    [Range(0.05f, 1f)] public float keepFar = 0.35f;
    [Tooltip("m: volumes farther than this draw the 10-vertex leaf (no petiole, 3 rows).")]
    public float lodDistance = 14f;
    [Tooltip("m: shading flattens toward the volume normals between these.")]
    public Vector2 farShading = new Vector2(4f, 30f);
    [Tooltip("m: leaves turn toward the eye between these (fixed near, so they never swim when walked around).")]
    public Vector2 billboard = new Vector2(8f, 35f);

    [Header("Bark LOD")]
    [Tooltip("m from the eye to the shrub's centre: LOD0 -> LOD1 (~1/3 triangles), LOD1 -> LOD2 (~1/10).")]
    public Vector2 barkLodDistances = new Vector2(10f, 24f);
    [Tooltip("m: width of the dithered cross-fade band around each switch.")]
    public float barkLodFade = 2f;

    [Tooltip("false: no wind step and no draws, but buffers and meshes stay (GrassLab's J toggles this, so there is no rebuild hitch).")]
    public bool drawEnabled = true;

    [Header("Debug")]
    [Tooltip("0 off, 1 colour by branch level (leaves green), 2 the wind response as heat.")]
    [Range(0, 2)] public int debugView;

    public ShrubData Data => _data;
    // Last frame's culling result (read back on demand only: ReadCounts), for the lab's stats.
    public int BarkLod0 => _barkLodA;

    const int SegStateStride = 48, SegFrameStride = 96, VolStateStride = 96;
    const int NearIndexCount = 63, FarIndexCount = 30;
    const int MaxBenders = 8, CounterWords = 17;   // 15 args words (3 x 5) + 2 stats; _args is the same size (CopyBuffer)

    ShrubData _data;
    GraphicsBuffer _segments, _depthStart, _segState, _segFrames, _volumes, _volState, _leaves, _visible, _counters, _args, _leafIndices;
    MaterialPropertyBlock _mpbNear, _mpbFar, _mpbShadow, _mpbBarkA, _mpbBarkB;
    int _kStep = -1, _kClear = -1, _kCull = -1;
    bool _reset = true;
    bool _freezeNext;   // the first step after drawEnabled comes back: dt = 0 (prev frames = current, no stale motion)
    // this frame's draw state (LateUpdate), used by every camera's OnBeginCamera
    Matrix4x4 _drawO2W, _drawW2O, _drawPrevO2W;
    Bounds _drawBounds;
    bool _hasFrame;
    int _barkLodA;
    readonly Vector4[] _benders = new Vector4[MaxBenders * 2];
    readonly Vector4[] _benderY = new Vector4[MaxBenders];
    readonly Plane[] _planes = new Plane[6];
    readonly Vector4[] _planeVec = new Vector4[6];
    readonly Vector4[] _noMips = new Vector4[GrassHiZCpu.MaxMips];
    ShrubSpecies _builtSpecies;
    uint _builtSeed;

    static readonly int
        kSegments = Shader.PropertyToID("_Segments"), kDepthStart = Shader.PropertyToID("_DepthStart"),
        kSegState = Shader.PropertyToID("_SegState"), kSegFrames = Shader.PropertyToID("_SegFrames"),
        kSegFramesRO = Shader.PropertyToID("_SegFramesRO"),
        kVolumes = Shader.PropertyToID("_Volumes"), kVolState = Shader.PropertyToID("_VolState"),
        kLeaves = Shader.PropertyToID("_Leaves"), kVisible = Shader.PropertyToID("_VisibleLeaves"),
        kCounters = Shader.PropertyToID("_LeafCounters"),
        kSegCount = Shader.PropertyToID("_SegCount"), kDepthCount = Shader.PropertyToID("_DepthCount"),
        kVolCount = Shader.PropertyToID("_VolCount"), kLeafCount = Shader.PropertyToID("_LeafCount"),
        kStep = Shader.PropertyToID("_Step"), kO2W = Shader.PropertyToID("_ShrubO2W"), kW2O = Shader.PropertyToID("_ShrubW2O"),
        kO2WPrev = Shader.PropertyToID("_ShrubO2WPrev"), kBenders = Shader.PropertyToID("_ShrubBenders"),
        kBenderY = Shader.PropertyToID("_ShrubBenderY"), kBenderCount = Shader.PropertyToID("_ShrubBenderCount"),
        kEye = Shader.PropertyToID("_ShrubEye"), kEyeObj = Shader.PropertyToID("_ShrubEyeObj"),
        kThin = Shader.PropertyToID("_ShrubThin"), kShade = Shader.PropertyToID("_ShrubShade"),
        kIndexCounts = Shader.PropertyToID("_LeafIndexCounts"), kShrubLeafCount = Shader.PropertyToID("_ShrubLeafCount"),
        kLeafRegion = Shader.PropertyToID("_ShrubLeafRegion"), kLodFade = Shader.PropertyToID("_ShrubLodFade"),
        kFrustum = Shader.PropertyToID("_ShrubFrustum"), kShadowSweep = Shader.PropertyToID("_ShrubShadowSweep"),
        kShadowDist = Shader.PropertyToID("_ShrubShadowDist"),
        kHiZ = Shader.PropertyToID("_ShrubHiZ"), kHiZViewProj = Shader.PropertyToID("_ShrubHiZViewProj"),
        kHiZSize = Shader.PropertyToID("_ShrubHiZSize"), kHiZMips = Shader.PropertyToID("_ShrubHiZMips"),
        kHiZParams = Shader.PropertyToID("_ShrubHiZParams"), kHiZCamFwd = Shader.PropertyToID("_ShrubHiZCamFwd"),
        kDebug = Shader.PropertyToID("_ShrubDebug"),
        kWindTex = Shader.PropertyToID("_WindTex"), kWindOrigin = Shader.PropertyToID("_WindOrigin"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindSwayTime = Shader.PropertyToID("_WindSwayTime"),
        kBarkTile = Shader.PropertyToID("_BarkTile"), kBarkTint = Shader.PropertyToID("_BarkTint"),
        kYoungTint = Shader.PropertyToID("_YoungBarkTint"), kLeafTop = Shader.PropertyToID("_LeafTop"),
        kLeafUnder = Shader.PropertyToID("_LeafUnder"), kLeafAutumn = Shader.PropertyToID("_LeafAutumn"),
        kTranslucency = Shader.PropertyToID("_Translucency"), kYellow = Shader.PropertyToID("_YellowFrac"),
        kDamage = Shader.PropertyToID("_DamageFrac"), kWidth = Shader.PropertyToID("_WidthRatio"),
        kTeeth = Shader.PropertyToID("_Teeth");

    // Rebuilds with another species / seed (Task 4's lab calls this, or set the fields before enabling).
    public void Rebuild(ShrubSpecies sp, uint s)
    {
        species = sp;
        seed = s;
        Release();
        if (isActiveAndEnabled) Build();
    }

    void OnEnable()
    {
        Build();
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        Release();
    }

    void OnValidate()
    {
        // a species or seed change in the inspector rebuilds on the next frame (never mid-validate)
        if (_data != null && (species != _builtSpecies || seed != _builtSeed)) _builtSpecies = null;
    }

    void Build()
    {
        if (_data != null) return;
        if (species == null || species.grammar == null) { Debug.LogWarning($"ShrubRenderer {name}: no species / grammar", this); return; }
        if (windCompute == null || barkMaterial == null || leafMaterial == null)
        {
            Debug.LogWarning($"ShrubRenderer {name}: assign windCompute, barkMaterial and leafMaterial", this);
            return;
        }
        if (!leafMaterial.IsKeywordEnabled("_SHRUB_LEAF"))
            Debug.LogWarning($"ShrubRenderer {name}: leafMaterial has no _SHRUB_LEAF keyword (its leaves draw as bark)", this);
        _data = ShrubBuild.Build(species, seed);
        _builtSpecies = species;
        _builtSeed = seed;
        if (_data == null || _data.Segments == null || _data.Segments.Length == 0) { _data = null; return; }

        int n = _data.Segments.Length, nv = Mathf.Max(1, _data.Volumes.Length), nl = Mathf.Max(1, _data.Leaves.Length);
        _segments = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, ShrubSegment.Stride);
        _segments.SetData(_data.Segments);
        _depthStart = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _data.DepthStart.Length, 4);
        _depthStart.SetData(_data.DepthStart);

        // spring state with each segment's volume ownership (the CPU mirror's ShrubWindModel.SegmentVolumes)
        ShrubWindModel.SegmentVolumes(_data, out int[] segVol, out float[] segDist);
        var st = new Vector4[n * 3];
        for (int i = 0; i < n; i++) st[3 * i + 2] = new Vector4(segVol[i], segDist[i], 0f, 0f);
        _segState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, SegStateStride);
        _segState.SetData(st);
        // frames start at the rest pose (CSStep's reset reads them for the volumes' attach points)
        var fr = new Vector4[n * 6];
        var qi = new Vector4(0f, 0f, 0f, 1f);
        for (int i = 0; i < n; i++)
        {
            Vector3 p = _data.Segments[i].Pivot;
            fr[6 * i + 0] = qi; fr[6 * i + 1] = qi; fr[6 * i + 2] = p;
            fr[6 * i + 3] = qi; fr[6 * i + 4] = qi; fr[6 * i + 5] = p;
        }
        _segFrames = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, SegFrameStride);
        _segFrames.SetData(fr);

        _volumes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nv, ShrubLeafVolume.Stride);
        _volumes.SetData(_data.Volumes.Length > 0 ? _data.Volumes : new ShrubLeafVolume[1]);
        _volState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nv, VolStateStride);
        _volState.SetData(new Vector4[nv * 6]);
        _leaves = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nl, ShrubLeaf.Stride);
        _leaves.SetData(_data.Leaves.Length > 0 ? _data.Leaves : new ShrubLeaf[1]);
        _visible = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * nl, 4);
        _counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
        // CopyBuffer needs equal sizes: the args buffer mirrors all 17 counter words (the last 2 are never read as args)
        _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
        _args.SetData(new uint[CounterWords]);
        _leafIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, NearIndexCount + FarIndexCount, 2);
        _leafIndices.SetData(LeafIndices());

        _kStep = windCompute.FindKernel("CSStep");
        _kClear = windCompute.FindKernel("CSLeafClear");
        _kCull = windCompute.FindKernel("CSLeafCull");
        _mpbNear = new MaterialPropertyBlock(); _mpbFar = new MaterialPropertyBlock(); _mpbShadow = new MaterialPropertyBlock();
        _mpbBarkA = new MaterialPropertyBlock(); _mpbBarkB = new MaterialPropertyBlock();
        _reset = true;
        _freezeNext = false;
        _hasFrame = false;
    }

    void Release()
    {
        _countsGen++; _countsPending = false; _countsCache = null;
        void R(ref GraphicsBuffer b) { b?.Release(); b = null; }
        R(ref _segments); R(ref _depthStart); R(ref _segState); R(ref _segFrames); R(ref _volumes); R(ref _volState);
        R(ref _leaves); R(ref _visible); R(ref _counters); R(ref _args); R(ref _leafIndices);
        if (_data != null)
        {
            DestroyMesh(_data.Bark);
            if (_data.BarkLods != null) foreach (var m in _data.BarkLods) DestroyMesh(m);
        }
        _data = null;
    }

    static void DestroyMesh(Mesh m)
    {
        if (m == null) return;
        if (Application.isPlaying) Destroy(m); else DestroyImmediate(m);
    }

    // The leaf strip triangles (Shrub.shader, ShrubLeafVertexXY): near 21 triangles over vertex ids 0..17, far 10 over 32..41.
    public static ushort[] LeafIndices()
    {
        var idx = new List<ushort>(NearIndexCount + FarIndexCount);
        void T(int a, int b, int c) { idx.Add((ushort)a); idx.Add((ushort)b); idx.Add((ushort)c); }
        // petiole: base pair 0, 1 into row 0 (2 left, 3 midrib, 4 right)
        T(0, 1, 3); T(0, 3, 2); T(1, 4, 3);
        for (int r = 0; r < 4; r++)
        {
            int a = 2 + 3 * r, b = a + 3;
            T(a, a + 1, b + 1); T(a, b + 1, b); T(a + 1, a + 2, b + 2); T(a + 1, b + 2, b + 1);
        }
        T(14, 15, 17); T(15, 16, 17);
        for (int r = 0; r < 2; r++)
        {
            int a = 32 + 3 * r, b = a + 3;
            T(a, a + 1, b + 1); T(a, b + 1, b); T(a + 1, a + 2, b + 2); T(a + 1, b + 2, b + 1);
        }
        T(38, 39, 41); T(39, 40, 41);
        return idx.ToArray();
    }

    void LateUpdate()
    {
        if (_data != null && _builtSpecies == null) { Release(); Build(); }   // inspector change
        if (_data == null || _segments == null) return;
        if (!drawEnabled) { _hasFrame = false; _freezeNext = true; return; }   // OnBeginCamera needs _hasFrame
        Matrix4x4 o2w = transform.localToWorldMatrix, w2o = transform.worldToLocalMatrix;
        _drawPrevO2W = _hasFrame ? _drawO2W : o2w;   // the matrix the last frame drew with (motion vectors)
        _drawO2W = o2w;
        _drawW2O = w2o;
        _hasFrame = true;

        // the farthest the wind can carry a tip (composed bends up to ~2 rad at the top): Expand grows the size, so this is 1 x reach on every side
        Bounds lb = _data.Bounds;
        float reach = 0.35f * _data.Height + 0.5f;
        lb.Expand(2f * reach);
        _drawBounds = TransformBounds(o2w, lb);
        Step(o2w, w2o);
    }

    // Per camera: cull the leaves for this view and draw (the wind already stepped this frame).
    void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
    {
        if (_data == null || _segments == null || !_hasFrame || cam == null) return;
        bool scene = cam.cameraType == CameraType.SceneView;
        if (!scene && cam.cameraType != CameraType.Game) return;   // previews, reflection probes
        if (!scene && targetCamera != null && cam != targetCamera) return;
        if ((cam.cullingMask & (1 << gameObject.layer)) == 0) return;
        Vector3 eye = cam.transform.position;
        Cull(cam, eye, _drawBounds, !scene);
        Draw(cam, eye, _drawO2W, _drawW2O, _drawBounds);
    }

    void Step(Matrix4x4 o2w, Matrix4x4 w2o)
    {
        var cs = windCompute;
        int n = _data.Segments.Length;
        // resuming after drawEnabled was off: one frozen step (no reset) so every Prev (frames, volume wind) = now
        float dt = Application.isPlaying && !_freezeNext ? Time.deltaTime : 0f;
        _freezeNext = false;
        Vector4 sway = Shader.GetGlobalVector(kWindSwayTime);
        Texture windTex = Shader.GetGlobalTexture(kWindTex);
        Vector4 windOrigin = Shader.GetGlobalVector(kWindOrigin);
        if (windTex == null) { windTex = Texture2D.blackTexture; windOrigin = Vector4.zero; }

        cs.SetInt(kSegCount, n);
        cs.SetInt(kDepthCount, _data.DepthStart.Length - 1);
        cs.SetInt(kVolCount, _data.Volumes.Length);
        cs.SetInt(kLeafCount, _data.Leaves.Length);
        cs.SetVector(kStep, new Vector4(dt, _reset ? 1f : 0f, windScale, sway.x));
        cs.SetMatrix(kO2W, o2w);
        cs.SetMatrix(kW2O, w2o);
        cs.SetVector(kWindOrigin, windOrigin);
        cs.SetVector(kWindGlobal, Shader.GetGlobalVector(kWindGlobal));
        int nb = GatherBenders();
        cs.SetVectorArray(kBenders, _benders);
        cs.SetVectorArray(kBenderY, _benderY);
        cs.SetInt(kBenderCount, nb);

        cs.SetTexture(_kStep, kWindTex, windTex);
        cs.SetBuffer(_kStep, kSegments, _segments);
        cs.SetBuffer(_kStep, kDepthStart, _depthStart);
        cs.SetBuffer(_kStep, kSegState, _segState);
        cs.SetBuffer(_kStep, kSegFrames, _segFrames);
        cs.SetBuffer(_kStep, kVolumes, _volumes);
        cs.SetBuffer(_kStep, kVolState, _volState);
        cs.Dispatch(_kStep, 1, 1, 1);
        _reset = false;
    }

    // The leaf cull for one camera (hiZ: may use the grass's pyramid; the Scene view has none).
    void Cull(Camera cam, Vector3 eye, Bounds wb, bool hiZ)
    {
        var cs = windCompute;
        cs.SetMatrix(kO2W, _drawO2W);
        cs.SetMatrix(kW2O, _drawW2O);
        cs.SetInt(kLeafCount, _data.Leaves.Length);
        cs.SetInts(kIndexCounts, NearIndexCount, FarIndexCount, NearIndexCount, 0);
        cs.SetBuffer(_kClear, kCounters, _counters);
        cs.Dispatch(_kClear, 1, 1, 1);

        bool camVisible = true;
        if (cam != null)
        {
            GeometryUtility.CalculateFrustumPlanes(cam, _planes);
            for (int i = 0; i < 6; i++) _planeVec[i] = new Vector4(_planes[i].normal.x, _planes[i].normal.y, _planes[i].normal.z, _planes[i].distance);
            camVisible = GeometryUtility.TestPlanesAABB(_planes, wb);
        }
        else
        {
            for (int i = 0; i < 6; i++) _planeVec[i] = new Vector4(0f, 0f, 0f, 1f);   // everything inside
        }
        float shadowDist = ShadowDistance();
        Vector3 sunDir = SunDirection();
        float sweep = 0f;
        if (shadows != ShadowCastingMode.Off && shadowDist > 0f && sunDir != Vector3.zero)
            sweep = Mathf.Min(30f, (_data.Height + 1f) / Mathf.Max(0.15f, -sunDir.y));
        bool shadowVisible = sweep > 0f && Vector3.Distance(wb.center, eye) < shadowDist + wb.extents.magnitude;
        if (shadowVisible && cam != null)
        {
            var sb = wb;
            sb.Encapsulate(wb.center + sunDir * sweep);
            shadowVisible = GeometryUtility.TestPlanesAABB(_planes, sb);
        }

        if (_data.Leaves.Length > 0 && (camVisible || shadowVisible))
        {
            cs.SetVector(kEye, eye);
            cs.SetVector(kThin, ThinParams());
            cs.SetVectorArray(kFrustum, _planeVec);
            cs.SetVector(kShadowSweep, new Vector4(sunDir.x, sunDir.y, sunDir.z, shadowVisible ? sweep : 0f));
            cs.SetFloat(kShadowDist, shadowDist);
            BindHiZ(cam, camVisible && hiZ);
            cs.SetBuffer(_kCull, kLeaves, _leaves);
            cs.SetBuffer(_kCull, kVolumes, _volumes);
            cs.SetBuffer(_kCull, kSegments, _segments);
            cs.SetBuffer(_kCull, kSegFramesRO, _segFrames);
            cs.SetBuffer(_kCull, kVisible, _visible);
            cs.SetBuffer(_kCull, kCounters, _counters);
            cs.Dispatch(_kCull, (_data.Leaves.Length + 63) / 64, 1, 1);
        }
        Graphics.CopyBuffer(_counters, _args);   // D3D11: the args buffer has no structured view (the first 15 words)
    }

    // The grass's Hi-Z pyramid for this camera (last frame's depth), or none: _ShrubHiZSize.x = 0 skips occlusion.
    void BindHiZ(Camera cam, bool camVisible)
    {
        var cs = windCompute;
        GrassHiZFeature.Pyramid p = null;
        if (!(occlusionCulling && camVisible && cam != null && GrassHiZFeature.TryGet(cam, out p)))
        {
            cs.SetTexture(_kCull, kHiZ, Texture2D.whiteTexture);
            cs.SetVector(kHiZSize, Vector4.zero);
            cs.SetVectorArray(kHiZMips, _noMips);
            return;
        }
        cs.SetTexture(_kCull, kHiZ, p.atlas);
        cs.SetMatrix(kHiZViewProj, p.viewProj);
        cs.SetVector(kHiZSize, new Vector4(p.depthWidth * 0.5f, p.depthHeight * 0.5f, p.mipCount, 0f));
        cs.SetVectorArray(kHiZMips, p.mips);
        cs.SetVector(kHiZParams, new Vector4(p.reversedZ ? 1f : 0f, Mathf.Max(0f, occlusionDepthMargin), p.flipY ? 1f : 0f, 0f));
        cs.SetVector(kHiZCamFwd, p.camForward);
    }

    static float ShadowDistance()
    {
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        return urp != null ? urp.shadowDistance : QualitySettings.shadowDistance;
    }

    // The direction shadows fall: the sun (RenderSettings.sun), else the brightest directional light; zero: none.
    static Vector3 SunDirection()
    {
        Light sun = RenderSettings.sun;
        if (sun == null || !sun.isActiveAndEnabled)
        {
            sun = null;
            foreach (var l in Light.GetLights(LightType.Directional, 0))
                if (l.isActiveAndEnabled && l.shadows != LightShadows.None && (sun == null || l.intensity > sun.intensity)) sun = l;
        }
        if (sun == null || sun.shadows == LightShadows.None) return Vector3.zero;
        return sun.transform.forward;
    }

    Vector4 ThinParams() => new Vector4(thinStart, Mathf.Max(thinEnd, thinStart + 0.01f), lodDistance, keepFar);

    // Enabled GrassBenders whose push reaches this shrub, in GrassBender.Gather's layout: (foot x, z, radius, push),
    // (trail x, z, drag x, z), plus the foot height. Reads the registry without stepping the benders' velocity
    // (WindField owns that).
    int GatherBenders()
    {
        for (int i = 0; i < _benders.Length; i++) _benders[i] = Vector4.zero;
        if (!(trampleScale > 0f)) return 0;
        var list = GrassBender.Active;
        Vector3 c = transform.position;
        float reachShrub = 0.5f * Mathf.Max(_data.Width, 0.5f) + 0.5f;
        int count = 0;
        for (int i = 0; i < list.Count && count < MaxBenders; i++)
        {
            var b = list[i];
            if (b == null || !b.isActiveAndEnabled || !(b.radius > 0f) || !(b.strength > 0f)) continue;
            Vector3 foot = b.Foot;
            Vector3 v = b.Velocity;
            Vector2 trail = -new Vector2(v.x, v.z) * 0.25f;
            if (trail.magnitude > 1.5f * b.radius) trail = trail.normalized * (1.5f * b.radius);
            float reach = reachShrub + b.radius + trail.magnitude;
            if (new Vector2(foot.x - c.x, foot.z - c.z).sqrMagnitude > reach * reach) continue;
            if (foot.y > c.y + _data.Height + 0.5f) continue;
            float w = b.GroundWeight();
            if (!(w > 0f)) continue;
            float speed = new Vector2(v.x, v.z).magnitude;
            float sf = Mathf.Clamp01(speed / 3f);
            Vector2 drag = speed > 1e-4f ? new Vector2(v.x, v.z) / speed * (0.4f * sf) : Vector2.zero;
            _benders[2 * count] = new Vector4(foot.x, foot.z, b.radius, b.strength * w * trampleScale * (1f + 0.5f * sf));
            _benders[2 * count + 1] = new Vector4(trail.x, trail.y, drag.x, drag.y);
            _benderY[count] = new Vector4(foot.y, trampleHeight, 0f, 0f);
            count++;
        }
        return count;
    }

    void SetCommon(MaterialPropertyBlock m, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o)
    {
        m.SetBuffer(kSegments, _segments);
        m.SetBuffer(kSegFrames, _segFrames);
        m.SetBuffer(kVolumes, _volumes);
        m.SetBuffer(kVolState, _volState);
        m.SetBuffer(kLeaves, _leaves);
        m.SetBuffer(kVisible, _visible);
        m.SetInteger(kShrubLeafCount, _data.Leaves.Length);
        m.SetMatrix(kO2W, o2w);
        m.SetMatrix(kO2WPrev, _drawPrevO2W);
        m.SetVector(kEye, eye);
        m.SetVector(kEyeObj, w2o.MultiplyPoint3x4(eye));
        m.SetVector(kThin, ThinParams());
        m.SetVector(kShade, new Vector4(farShading.x, Mathf.Max(farShading.y, farShading.x + 0.01f), billboard.x, Mathf.Max(billboard.y, billboard.x + 0.01f)));
        m.SetFloat(kDebug, debugView);
        // the species' look knobs win over the materials'
        m.SetFloat(kBarkTile, Mathf.Max(0.01f, species.barkTileMetres));
        m.SetColor(kBarkTint, species.barkTint);
        m.SetColor(kYoungTint, species.youngBarkTint);
        m.SetColor(kLeafTop, species.leafTop);
        m.SetColor(kLeafUnder, species.leafUnder);
        m.SetColor(kLeafAutumn, species.leafAutumn);
        m.SetFloat(kTranslucency, species.translucency);
        m.SetFloat(kYellow, species.yellowingFraction);
        m.SetFloat(kDamage, species.damageFraction);
        m.SetFloat(kWidth, species.bladeWidthRatio);
        m.SetFloat(kTeeth, species.teethPerSide);
        m.SetInteger(kLeafRegion, 0);
        m.SetVector(kLodFade, Vector4.zero);
    }

    // Bark LOD by distance: a, b the LODs to draw (b = -1: one), f the share of a in the dither (a keeps dither < f).
    void BarkLodPick(float d, out int a, out int b, out float f)
    {
        float half = 0.5f * Mathf.Max(0.01f, barkLodFade);
        float d1 = barkLodDistances.x, d2 = Mathf.Max(barkLodDistances.y, d1 + 2f * half);
        a = d < d1 ? 0 : d < d2 ? 1 : 2;
        b = -1;
        f = 1f;
        if (Mathf.Abs(d - d1) < half) { a = 0; b = 1; f = (d1 + half - d) / (2f * half); }
        else if (Mathf.Abs(d - d2) < half) { a = 1; b = 2; f = (d2 + half - d) / (2f * half); }
    }

    Mesh BarkMesh(int lod) =>
        lod <= 0 ? _data.Bark : (_data.BarkLods != null && lod - 1 < _data.BarkLods.Length ? _data.BarkLods[lod - 1] : _data.Bark);

    void Draw(Camera cam, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o, Bounds wb)
    {
        var rp = new RenderParams(barkMaterial)
        {
            camera = cam,   // this camera only: its own cull (the args) and LOD
            worldBounds = wb,
            shadowCastingMode = shadows,
            receiveShadows = true,
            layer = gameObject.layer,
            motionVectorMode = MotionVectorGenerationMode.Object,
        };

        // --- bark: one LOD, or two cross-fading (the nearer one casts)
        BarkLodPick(Vector3.Distance(wb.center, eye), out int la, out int lb, out float f);
        _barkLodA = la;
        SetCommon(_mpbBarkA, eye, o2w, w2o);
        Mesh ma = BarkMesh(la);
        if (lb < 0)
        {
            rp.matProps = _mpbBarkA;
            if (ma != null) Graphics.RenderMesh(rp, ma, 0, o2w, _drawPrevO2W);
        }
        else
        {
            SetCommon(_mpbBarkB, eye, o2w, w2o);
            _mpbBarkA.SetVector(kLodFade, new Vector4(f, 1f, 0f, 0f));
            _mpbBarkB.SetVector(kLodFade, new Vector4(f, 2f, 0f, 0f));
            Mesh mb = BarkMesh(lb);
            // both cast: the ShadowCaster applies the same complementary dithers (one full shadow, no pop)
            rp.matProps = _mpbBarkA;
            if (ma != null) Graphics.RenderMesh(rp, ma, 0, o2w, _drawPrevO2W);
            rp.matProps = _mpbBarkB;
            if (mb != null) Graphics.RenderMesh(rp, mb, 0, o2w, _drawPrevO2W);
        }

        // --- leaves: near + far camera lists without shadows, then the shadow casters
        if (_data.Leaves.Length == 0) return;
        int N = _data.Leaves.Length;
        SetCommon(_mpbNear, eye, o2w, w2o);
        SetCommon(_mpbFar, eye, o2w, w2o);
        _mpbFar.SetInteger(kLeafRegion, N);
        var lp = rp;
        lp.material = leafMaterial;
        lp.shadowCastingMode = ShadowCastingMode.Off;
        lp.matProps = _mpbNear;
        Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _args, 1, 0);
        lp.matProps = _mpbFar;
        Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _args, 1, 1);
        if (shadows != ShadowCastingMode.Off)
        {
            SetCommon(_mpbShadow, eye, o2w, w2o);
            _mpbShadow.SetInteger(kLeafRegion, 2 * N);
            lp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            lp.matProps = _mpbShadow;
            Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _args, 1, 2);
        }
    }

    // Counts of the last cull (a GPU readback: debug / lab stats only): near, far, shadow casters, frustum culled, occluded.
    // Asynchronous (no GPU flush): requests a readback if none is pending and returns the last completed result
    // (null until the first one lands; a few frames old).
    int[] _countsCache;
    bool _countsPending;
    int _countsGen;
    public int[] ReadCounts()
    {
        if (_counters == null) return null;
        if (!_countsPending)
        {
            _countsPending = true;
            int gen = _countsGen;
            AsyncGPUReadback.Request(_counters, req =>
            {
                if (gen != _countsGen) return;   // released / rebuilt meanwhile
                _countsPending = false;
                if (req.hasError) return;
                var c = req.GetData<uint>();
                if (c.Length < CounterWords) return;
                _countsCache = new[] { (int)c[1], (int)c[6], (int)c[11], (int)c[15], (int)c[16] };
            });
        }
        return _countsCache;
    }

    static Bounds TransformBounds(Matrix4x4 m, Bounds b)
    {
        Vector3 c = m.MultiplyPoint3x4(b.center), e = b.extents;
        var ax = new Vector3(Mathf.Abs(m.m00), Mathf.Abs(m.m10), Mathf.Abs(m.m20)) * e.x;
        var ay = new Vector3(Mathf.Abs(m.m01), Mathf.Abs(m.m11), Mathf.Abs(m.m21)) * e.y;
        var az = new Vector3(Mathf.Abs(m.m02), Mathf.Abs(m.m12), Mathf.Abs(m.m22)) * e.z;
        return new Bounds(c, 2f * (ax + ay + az));
    }
}
