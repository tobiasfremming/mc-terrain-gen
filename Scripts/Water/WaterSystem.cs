using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Every flat water body in the world: a registry (Register -> id, Unregister, UpdateBody) plus the renderer.
// World-generic: bodies come from anyone (WaterBodyAuthoring, WaterLab, a cave spawner); this class knows
// nothing of where they came from.
//
// Rendering, once per frame in LateUpdate (execution order 10000: after the camera rig has moved, so the
// reflection never lags a frame):
//   1. Pick the reflection body: the nearest body within cullDistance whose bounds are in the view frustum
//      and whose plane the camera is above (PickReflectionBody, pure and tested).
//   2. Render that plane's planar reflection: a mirrored copy of the view camera with an oblique near plane
//      on the water, at reflectionScale (1/2) of the screen, submitted with
//      RenderPipeline.SubmitRenderRequest(UniversalRenderPipeline.SingleCameraRequest). On 6000.2.6f2 the
//      request type exists and UniversalRenderPipeline.RenderSingleCamera is [Obsolete] (checked against the
//      URP runtime DLL), so this is the only path. The request must NOT be submitted from inside
//      beginCameraRendering (it throws there); LateUpdate is outside any camera render.
//   0. Underwater: the body whose shape contains the camera with its plane above it, at any depth, or at most
//      the near plane's half-height below it (FindUnderwaterBody) turns on the camera's WaterUnderwater fog and publishes its globals; with none the
//      fog component is disabled (no cost above water).
//   3. Draw every body within cullDistance with Graphics.RenderMesh: its flood-filled footprint mesh
//      (BuildFootprintMesh, cached per slot, rebuilt on UpdateBody) or, without a footprint, a unit-disc mesh
//      scaled to the body's ellipse, on the `waterLayer` layer (which the reflection camera does not render, so water never
//      reflects itself). The reflection body samples the planar texture; every other body falls back to the
//      nearest reflection probe or the sky (_PlanarWeight 0 in its property block).
//   Swell (Task 12c): a body whose preset has swellHeight > 0 is drawn instead with the shared camera-centred
//      LOD grid (BuildSwellGrid) and a second material with MC_WATER_SWELL on; the grid follows the camera in
//      steps of its coarsest cell (no swimming) and its body's WaterSwellMask clips it to the footprint and
//      tapers the swell at the shore. The CPU swell (WaterOcean.SampleHeight x the mask taper, SwellOffset) lifts
//      the underwater test and wading contacts. One clock: _WaterOceanTime = WaterOcean.Now, published here.
//      The planar reflection stays a flat mirror on the level (distorted by N): approximate under a big swell.
[DefaultExecutionOrder(10000)]
public class WaterSystem : MonoBehaviour
{
    public const float DefaultCullDistance = 250f;

    [Tooltip("The water shader (MarchingCubes/Water). Found by name when unset.")]
    public Shader waterShader;
    [Tooltip("Tiling detail normal map (RGB = normal * 0.5 + 0.5, linear). Generated procedurally when unset.")]
    public Texture2D detailNormalMap;

    // The detail normal map every water surface uses (the assigned one, else a generated one; streams too).
    public Texture DetailNormal
    {
        get
        {
            if (detailNormalMap != null) return detailNormalMap;
            if (_generatedNormal == null) _generatedNormal = BuildDetailNormalMap(256, 7);
            return _generatedNormal;
        }
    }
    [Tooltip("Camera the water is drawn and reflected for. Camera.main when unset.")]
    public Camera viewCamera;

    [Tooltip("Bodies farther than this from the camera are neither drawn nor reflected (m).")]
    public float cullDistance = DefaultCullDistance;
    [Tooltip("Layer the water meshes are drawn on. The reflection camera leaves it out (4 = Unity's built-in Water layer).")]
    [Range(0, 31)] public int waterLayer = 4;
    [Tooltip("Render a planar reflection for the most important visible body.")]
    public bool planarReflection = true;
    [Tooltip("Planar reflection resolution as a fraction of the screen.")]
    [Range(0.25f, 1f)] public float reflectionScale = 0.5f;
    [Tooltip("Layers the planar reflection renders (the water layer is always left out).")]
    public LayerMask reflectionLayers = ~0;
    [Tooltip("Oblique clip plane offset above the water (m): hides seams where the terrain meets the water.")]
    public float clipPlaneOffset = 0.05f;

    [Header("Debug")]
    [Tooltip("Water.shader debug output: 0 off, 1 Fresnel (grey), 2 perceptual roughness (grey), 3 the reflection only.")]
    [Range(0, 3)] public int debugView = 0;

    [Header("Caustics (terrain under the nearest 8 bodies)")]
    [Tooltip("The baked caustics flipbook (Editor: Marching Cubes/Build/Water Caustics -> Config/Water/WaterCaustics.asset). Loaded from there in the Editor when unset; none = no caustics (the wet shore band still shows).")]
    public Texture2DArray causticTexture;
    [Tooltip("World metres per caustic tile (the first layer; the second is 1.63x larger, rotated 37 deg).")]
    public float causticScale = 4.5f;
    [Tooltip("Animation speed: 1 = one loop of the flipbook every causticLoopSeconds.")]
    public float causticSpeed = 1f;
    [Tooltip("Seconds per loop of the flipbook at speed 1.")]
    public float causticLoopSeconds = 12f;   // with 128 frames: ~10.7 key frames a second, each 0.9-correlated with the next
    [Tooltip("Global caustic contrast (times each preset's causticStrength).")]
    [Range(0f, 3f)] public float causticStrength = 0.9f;
    [Tooltip("Depth (m) over which the caustics fade out below their peak band (e-folding).")]
    public float causticDepthFade = 2.5f;

    [Header("Shore (terrain and rocks near the nearest 8 bodies)")]
    [Tooltip("Height (m) above the water level the wet band on the ground reaches (it is wet everywhere under the water).")]
    public float wetBandHeight = 0.45f;
    [Tooltip("Albedo multiplier of fully wet ground (lower = darker).")]
    [Range(0f, 1f)] public float wetDarkening = 0.62f;

    public const string CausticTexturePath = "Assets/TerrainGen/Config/Water/WaterCaustics.asset";

    [Header("Underwater")]
    [Tooltip("The underwater fog shader (MarchingCubes/WaterUnderwater). Found by name when unset.")]
    public Shader underwaterShader;

    [Header("Ocean swell grid (bodies with swellHeight > 0)")]
    [Tooltip("Cells per side of each LOD level (multiple of 4). Level 0 is a full square, each further level a ring around it.")]
    public int swellGridCells = 128;
    [Tooltip("Cell size (m) of the finest level; each further level doubles it.")]
    public float swellGridStep = 0.5f;
    [Tooltip("LOD rings around the finest level. Reach = cells * step * 2^levels / 2 from the camera.")]
    [Range(0, 8)] public int swellGridLevels = 5;
    [Tooltip("Distance (m) from the shore over which the swell rises to full height.")]
    public float swellShoreTaper = 20f;

    public static WaterSystem Instance { get; private set; }

    // Raised once per planar-reflection render, with the reflection camera fully set up (mirrored view,
    // oblique projection) and just before it renders, so systems that cull per camera (PlantScatter's GPU
    // flora) can cull for it and queue draws with RenderParams.camera = that camera. Not raised on frames
    // without a reflection.
    public static event System.Action<Camera> ReflectionCameraRendering;

    // ---- registry -------------------------------------------------------------------------------------------

    const int kIndexBits = 16;
    const int kIndexMask = (1 << kIndexBits) - 1;
    const int kGenerationMask = 0x7FFF;   // ids stay positive; -1 means "none"

    struct Slot
    {
        public WaterBodyDesc desc;
        public int generation;
        public bool used;
        public MaterialPropertyBlock props;
        public bool propsDirty;
        public WaterPreset appliedPreset;   // the preset and its Version last written into props
        public int appliedVersion;
        public Mesh mesh;                   // the footprint mesh (null: the shared disc)
        public bool meshDirty;
        public WaterSwellMask swellMask;    // swell bodies only (built on first use, rebuilt on UpdateBody)
        public Texture2D swellMaskTex;
        public bool swellDirty;
    }

    readonly List<Slot> _slots = new List<Slot>();
    readonly Stack<int> _free = new Stack<int>();
    int _count;

    // Live bodies.
    public int Count => _count;
    // Slots ever allocated: freed slots are reused, so this stays at the peak number of simultaneous bodies.
    public int SlotCapacity => _slots.Count;
    // Id of the body that got the planar reflection last frame, or -1.
    public int ReflectionBodyId { get; private set; } = -1;

    // Registers a body; the id stays valid until Unregister. A stale id (already unregistered) is never reused
    // for a different body: the slot's generation is part of the id.
    // A body was registered or changed (rivers conform again to the lakes as poured).
    public static event System.Action BodiesChanged;

    public int Register(WaterBodyDesc desc)
    {
        BodiesChanged?.Invoke();
        int index;
        if (_free.Count > 0) index = _free.Pop();
        else { index = _slots.Count; _slots.Add(new Slot { generation = 1 }); }
        if (index > kIndexMask) throw new System.InvalidOperationException("WaterSystem: too many water bodies");
        var s = _slots[index];
        s.desc = Sanitise(desc);
        s.used = true;
        s.propsDirty = true;
        s.meshDirty = true;
        s.swellDirty = true;
        _slots[index] = s;
        _count++;
        return (s.generation << kIndexBits) | index;
    }

    // Every live body's description, appended to `into` (a snapshot, e.g. for a worker).
    public void CopyBodies(List<WaterBodyDesc> into)
    {
        for (int i = 0; i < _slots.Count; i++) if (_slots[i].used) into.Add(_slots[i].desc);
    }

    // Every live body's id, appended to `into`.
    public void CopyBodyIds(List<int> into)
    {
        for (int i = 0; i < _slots.Count; i++) if (_slots[i].used) into.Add((_slots[i].generation << kIndexBits) | i);
    }

    // False (and nothing happens) for an unknown or stale id.
    public bool Unregister(int id)
    {
        if (!Resolve(id, out int index)) return false;
        var s = _slots[index];
        s.used = false;
        s.desc = default;
        if (s.mesh != null) { SafeDestroy(s.mesh); s.mesh = null; }
        if (s.swellMaskTex != null) { SafeDestroy(s.swellMaskTex); s.swellMaskTex = null; }
        s.swellMask = null;
        s.generation = (s.generation % kGenerationMask) + 1;   // 1..kGenerationMask, never 0
        _slots[index] = s;
        _free.Push(index);
        _count--;
        if (ReflectionBodyId == id) ReflectionBodyId = -1;
        return true;
    }

    public bool UpdateBody(int id, WaterBodyDesc desc)
    {
        if (!Resolve(id, out int index)) return false;
        var s = _slots[index];
        s.desc = Sanitise(desc);
        s.propsDirty = true;
        s.meshDirty = true;
        s.swellDirty = true;
        _slots[index] = s;
        return true;
    }

    public bool TryGet(int id, out WaterBodyDesc desc)
    {
        desc = default;
        if (!Resolve(id, out int index)) return false;
        desc = _slots[index].desc;
        return true;
    }

    bool Resolve(int id, out int index)
    {
        index = id & kIndexMask;
        if (id < 0 || index >= _slots.Count) return false;
        var s = _slots[index];
        return s.used && s.generation == (id >> kIndexBits);
    }

    static WaterBodyDesc Sanitise(WaterBodyDesc d)
    {
        d.up = d.up.sqrMagnitude > 1e-8f ? d.up.normalized : Vector3.up;
        d.radii = new Vector2(Mathf.Max(0.01f, d.radii.x), Mathf.Max(0.01f, d.radii.y));
        return d;
    }

    // The system in the scene, created on first use.
    public static WaterSystem GetOrCreate()
    {
        if (Instance != null) return Instance;
        var found = FindFirstObjectByType<WaterSystem>();
        if (found != null) { Instance = found; return found; }
        var go = new GameObject("WaterSystem");
        Instance = go.AddComponent<WaterSystem>();
        return Instance;
    }

    // ---- geometry (pure; used by the renderer and the tests) ------------------------------------------------

    // Tangent (radii.x) and bitangent (radii.y) of a plane with normal `up`: the projection of world X, so a
    // flat-world body's axes are world X and Z. Matches WaterTangentFrame in WaterCommon.hlsl.
    public static void TangentFrame(Vector3 up, out Vector3 tangent, out Vector3 bitangent)
    {
        tangent = Vector3.ProjectOnPlane(Vector3.right, up);
        if (tangent.sqrMagnitude < 1e-4f) tangent = Vector3.ProjectOnPlane(Vector3.forward, up);
        tangent.Normalize();
        bitangent = Vector3.Cross(tangent, up);
    }

    // Body-local -> world: local X = tangent, local Z = bitangent, local Y = up, origin at SurfaceCentre.
    // Without a footprint the local frame is scaled by the radii (unit disc -> ellipse); with one it is in
    // metres (the footprint mesh is built in plane metres).
    public static Matrix4x4 BodyMatrix(in WaterBodyDesc d)
    {
        TangentFrame(d.up, out _, out Vector3 b);
        Vector3 scale = d.footprint != null ? Vector3.one : new Vector3(d.radii.x, 1f, d.radii.y);
        return Matrix4x4.TRS(d.SurfaceCentre, Quaternion.LookRotation(b, d.up), scale);
    }

    // World AABB of the body's shape (padded by `thickness` along every axis): the footprint's wet bounds
    // (plus the one-cell dilation of its mesh), else the ellipse.
    public static Bounds BodyBounds(in WaterBodyDesc d, float thickness = 0.25f)
    {
        TangentFrame(d.up, out Vector3 t, out Vector3 b);
        Vector3 centre = d.SurfaceCentre;
        Vector2 half = d.radii;
        if (d.footprint != null && d.footprint.wetCount > 0)
        {
            var f = d.footprint;
            Vector2 mid = 0.5f * (f.boundsMin + f.boundsMax);
            half = 0.5f * (f.boundsMax - f.boundsMin) + Vector2.one * f.cellSize;
            centre = f.PlaneToWorld(mid.x, mid.y);
        }
        Vector3 ta = t * half.x, ba = b * half.y;
        var ext = new Vector3(
            Mathf.Sqrt(ta.x * ta.x + ba.x * ba.x),
            Mathf.Sqrt(ta.y * ta.y + ba.y * ba.y),
            Mathf.Sqrt(ta.z * ta.z + ba.z * ba.z)) + Vector3.one * thickness;
        return new Bounds(centre, ext * 2f);
    }

    // Whether p (projected along the body's up) lies inside the body: its footprint's wet cells, or the ellipse.
    public static bool InsideBody(in WaterBodyDesc d, Vector3 p) =>
        d.footprint != null ? d.footprint.Contains(p) : InsideEllipse(d, p);

    // The ellipse WaterCaustics.hlsl gets for a body: the footprint's wet bounds (centre = their centre, radii =
    // half extents * 1.1), else the body's own ellipse. Known limitation: terrain below the level inside these
    // bounds but outside the fill (a neighbouring dry basin) also gets caustics.
    public static void CausticEllipse(in WaterBodyDesc d, out Vector3 centre, out Vector2 radii)
    {
        centre = d.SurfaceCentre;
        radii = d.radii;
        var f = d.footprint;
        if (f == null || f.wetCount == 0) return;
        Vector2 mid = 0.5f * (f.boundsMin + f.boundsMax);
        centre = f.PlaneToWorld(mid.x, mid.y);
        radii = 0.5f * (f.boundsMax - f.boundsMin) * 1.1f;
    }

    // Whether p (projected along the body's up) lies inside the body's ellipse.
    public static bool InsideEllipse(in WaterBodyDesc d, Vector3 p)
    {
        TangentFrame(d.up, out Vector3 t, out Vector3 b);
        Vector3 r = p - d.SurfaceCentre;
        float u = Vector3.Dot(r, t) / d.radii.x, v = Vector3.Dot(r, b) / d.radii.y;
        return u * u + v * v <= 1f;
    }

    // A body whose ellipse contains p, with p at most `maxAbove` metres above its surface and at most `maxBelow`
    // below it; gives the point on that surface over p. Used for wading contacts (a foot under the surface).
    public bool TryGetSurfacePoint(Vector3 p, float maxAbove, float maxBelow, out Vector3 surfacePoint) =>
        TryGetSurfacePoint(p, maxAbove, maxBelow, out surfacePoint, out _);

    // The same, plus p's depth under that surface (negative: above it).
    public bool TryGetSurfacePoint(Vector3 p, float maxAbove, float maxBelow, out Vector3 surfacePoint, out float depth)
    {
        surfacePoint = default;
        depth = 0f;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (!_slots[i].used) continue;
            var d = _slots[i].desc;
            float dp = d.level + SwellOffset(i, p) - Vector3.Dot(d.up, p);   // > 0: p is under the surface
            if (dp < -maxAbove || dp > maxBelow || !InsideBody(d, p)) continue;
            surfacePoint = p + d.up * dp;
            depth = dp;
            return true;
        }
        return false;
    }

    // Nearest hit of a ray with any body's surface (inside its ellipse), within maxDistance. Terrain is not
    // considered: compare with a physics raycast when it matters.
    public bool Raycast(Ray ray, float maxDistance, out Vector3 point)
    {
        point = default;
        float best = maxDistance;
        bool hit = false;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (!_slots[i].used) continue;
            var d = _slots[i].desc;
            float denom = Vector3.Dot(d.up, ray.direction);
            if (Mathf.Abs(denom) < 1e-5f) continue;
            float t = (d.level - Vector3.Dot(d.up, ray.origin)) / denom;
            if (t <= 0f || t >= best) continue;
            Vector3 q = ray.origin + ray.direction * t;
            if (!InsideBody(d, q)) continue;
            best = t; point = q; hit = true;
        }
        return hit;
    }

    // Index (into `bodies`) of the body that gets the planar reflection: the nearest one, by distance from the
    // camera to its bounds, that lies within maxDistance, intersects the frustum and has the camera above its
    // plane (a mirror seen from below reflects nothing useful). -1 when none qualifies.
    public static int PickReflectionBody(IReadOnlyList<WaterBodyDesc> bodies, Vector3 cameraPos, Plane[] frustum, float maxDistance)
    {
        int best = -1;
        float bestSq = maxDistance * maxDistance;
        for (int i = 0; i < bodies.Count; i++)
        {
            var d = bodies[i];
            Vector3 up = d.up.sqrMagnitude > 1e-8f ? d.up.normalized : Vector3.up;
            if (Vector3.Dot(up, cameraPos) - d.level <= 0f) continue;   // camera at or below the surface
            var bounds = BodyBounds(d);
            float sq = bounds.SqrDistance(cameraPos);
            if (sq > bestSq) continue;
            if (frustum != null && !GeometryUtility.TestPlanesAABB(frustum, bounds)) continue;
            best = i; bestSq = sq;
        }
        return best;
    }

    // ---- rendering ------------------------------------------------------------------------------------------

    static readonly int ID_ReflectionTex = Shader.PropertyToID("_WaterReflectionTex");
    static readonly int ID_DetailNormal = Shader.PropertyToID("_WaterDetailNormal");
    static readonly int ID_Absorption = Shader.PropertyToID("_Absorption");
    static readonly int ID_ScatterColor = Shader.PropertyToID("_ScatterColor");
    static readonly int ID_NormalStrength = Shader.PropertyToID("_NormalStrength");
    static readonly int ID_ReflectionStrength = Shader.PropertyToID("_ReflectionStrength");
    static readonly int ID_RefractionStrength = Shader.PropertyToID("_RefractionStrength");
    static readonly int ID_ShoreFade = Shader.PropertyToID("_ShoreFade");
    static readonly int ID_NormalTiling = Shader.PropertyToID("_NormalTiling");
    static readonly int ID_FlowSpeed = Shader.PropertyToID("_FlowSpeed");
    static readonly int ID_PlanarWeight = Shader.PropertyToID("_PlanarWeight");
    static readonly int ID_WaterCount = Shader.PropertyToID("_WaterCount");
    static readonly int ID_WaterLevels = Shader.PropertyToID("_WaterLevels");
    static readonly int ID_WaterCentres = Shader.PropertyToID("_WaterCentres");
    static readonly int ID_WaterRadii = Shader.PropertyToID("_WaterRadii");
    static readonly int ID_WaterUps = Shader.PropertyToID("_WaterUps");
    static readonly int ID_CausticParams = Shader.PropertyToID("_WaterCausticParams");
    static readonly int ID_WaterDebugView = Shader.PropertyToID("_WaterDebugView");
    static readonly int ID_CausticTex = Shader.PropertyToID("_WaterCausticTex");
    static readonly int ID_CausticInfo = Shader.PropertyToID("_WaterCausticInfo");
    static readonly int ID_CausticInfo2 = Shader.PropertyToID("_WaterCausticInfo2");
    static readonly int ID_UnderwaterActive = Shader.PropertyToID("_UnderwaterActive");
    static readonly int ID_UnderwaterPlane = Shader.PropertyToID("_UnderwaterPlane");
    static readonly int ID_UnderwaterAbsorption = Shader.PropertyToID("_UnderwaterAbsorption");
    static readonly int ID_UnderwaterScatter = Shader.PropertyToID("_UnderwaterScatter");
    static readonly int ID_UnderwaterTurbidity = Shader.PropertyToID("_UnderwaterTurbidity");
    static readonly int ID_Turbidity = Shader.PropertyToID("_Turbidity");
    static readonly int ID_Foam = Shader.PropertyToID("_Foam");
    static readonly int ID_ShallowTint = Shader.PropertyToID("_ShallowTint");
    static readonly int ID_ShoreParams = Shader.PropertyToID("_WaterShoreParams");

    // float4(particle colour, extinction per metre): raw (linear), as the scatter colour.
    static Vector4 Turbidity(WaterPreset p) => new Vector4(p.turbidityColor.r, p.turbidityColor.g, p.turbidityColor.b, Mathf.Max(0f, p.turbidity));
    // Caves Task 7: the in-scattered light's scale in a body of the given darkness (the sky ambient's V^2)
    static float CaveLit(in WaterBodyDesc d) { float v = 1f - Mathf.Clamp01(d.darkness); return v * v; }
    static Vector4 ScaleRgb(Vector4 c, float k) => new Vector4(c.x * k, c.y * k, c.z * k, c.w);
    static readonly int ID_CaveDark = Shader.PropertyToID("_CaveDark");
    static readonly int ID_LanternScatter = Shader.PropertyToID("_LanternScatter");
    static readonly int ID_OceanParams = Shader.PropertyToID("_OceanParams");
    static readonly int ID_OceanParams2 = Shader.PropertyToID("_OceanParams2");
    static readonly int ID_OceanGrid = Shader.PropertyToID("_OceanGrid");
    static readonly int ID_OceanView = Shader.PropertyToID("_OceanView");
    static readonly int ID_OceanLod = Shader.PropertyToID("_OceanLod");
    static readonly int ID_WaterCull = Shader.PropertyToID("_WaterCull");
    static readonly int ID_WaterZWrite = Shader.PropertyToID("_WaterZWrite");
    static readonly int ID_WaterColorMask = Shader.PropertyToID("_WaterColorMask");
    static readonly int ID_WaterDepthOnly = Shader.PropertyToID("_WaterDepthOnly");
    public const int SwellDepthQueue = 2989;    // Transparent-11: before every water colour draw (Transparent-10)
    public const int SwellColorQueue = 2990;
    static readonly int ID_OceanMaskRect = Shader.PropertyToID("_OceanMaskRect");
    static readonly int ID_OceanMask = Shader.PropertyToID("_OceanMask");
    static readonly int ID_OceanTime = Shader.PropertyToID("_WaterOceanTime");
    public const string SwellKeyword = "MC_WATER_SWELL";

    // Caustic globals: the <= 8 bodies nearest the camera (WaterCaustics.hlsl). Preallocated and always passed
    // at full length (a global array's size is fixed by its first upload).
    public const int MaxCausticBodies = 8;
    readonly float[] _cLevels = new float[MaxCausticBodies];
    readonly Vector4[] _cCentres = new Vector4[MaxCausticBodies];
    readonly Vector4[] _cRadii = new Vector4[MaxCausticBodies];
    readonly Vector4[] _cUps = new Vector4[MaxCausticBodies];
    readonly float[] _cDistSq = new float[MaxCausticBodies];
    readonly int[] _cSlot = new int[MaxCausticBodies];
    // Bodies in the caustic globals after the last LateUpdate.
    public int CausticBodyCount { get; private set; }

    Material _material;
    // MC_WATER_SWELL materials, [0] camera above the surface (Cull Back), [1] below (Cull Front). Render state is
    // read from the material, not the property block, hence one material per state.
    readonly Material[] _swellColor = new Material[2];
    readonly Material[] _swellDepth = new Material[2];
    Mesh _swellGrid;
    Vector3Int _swellGridKey;  // (cells, step in mm, levels) the grid was built with
    bool _hasCam;
    Vector3 _lastCamPos;
    Mesh _disc;
    Texture2D _generatedNormal;
    WaterPreset _fallbackPreset;
    Camera _reflCam;
    RenderTexture _reflRT;
    UniversalRenderPipeline.SingleCameraRequest _reflRequest;
    bool _warnedNoShader;
    readonly List<WaterBodyDesc> _visible = new List<WaterBodyDesc>();
    readonly List<int> _visibleIds = new List<int>();
    readonly Plane[] _frustum = new Plane[6];

    // Id of the body the camera was under after the last LateUpdate, or -1.
    public int UnderwaterBodyId { get; private set; } = -1;
    WaterUnderwater _underwater;

    void OnEnable()
    {
        if (Application.isPlaying && GetComponent<WaterRepour>() == null) gameObject.AddComponent<WaterRepour>();   // water follows digging
        if (Instance == null) Instance = this;
#if UNITY_EDITOR
        if (causticTexture == null) causticTexture = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2DArray>(CausticTexturePath);
#endif
    }
    void OnDisable()
    {
        if (Instance == this) Instance = null;
        CausticBodyCount = 0;
        Shader.SetGlobalFloat(ID_WaterCount, 0f);   // terrain: no caustics
        PublishUnderwater(-1);
        if (_underwater != null) _underwater.enabled = false;
    }

    void OnDestroy() => ReleaseResources();

    internal void ReleaseResources()
    {
        if (_reflCam != null) SafeDestroy(_reflCam.gameObject);
        if (_reflRT != null) { _reflRT.Release(); SafeDestroy(_reflRT); }
        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            if (s.mesh == null) continue;
            SafeDestroy(s.mesh); s.mesh = null; s.meshDirty = true; _slots[i] = s;
        }
        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            if (s.swellMaskTex != null) SafeDestroy(s.swellMaskTex);
            s.swellMaskTex = null; s.swellMask = null; s.swellDirty = true; _slots[i] = s;
        }
        for (int k = 0; k < 2; k++)
        {
            if (_swellColor[k] != null) SafeDestroy(_swellColor[k]);
            if (_swellDepth[k] != null) SafeDestroy(_swellDepth[k]);
            _swellColor[k] = null; _swellDepth[k] = null;
        }
        if (_swellGrid != null) SafeDestroy(_swellGrid);
        _swellGrid = null;
        if (_material != null) SafeDestroy(_material);
        if (_disc != null) SafeDestroy(_disc);
        if (_generatedNormal != null) SafeDestroy(_generatedNormal);
        if (_fallbackPreset != null) SafeDestroy(_fallbackPreset);
        _reflCam = null; _reflRT = null; _material = null; _disc = null; _generatedNormal = null; _fallbackPreset = null;
        _reflRequest = null;
    }

    static void SafeDestroy(Object o) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }

    void LateUpdate()
    {
        Camera cam = viewCamera != null ? viewCamera : Camera.main;
        Shader.SetGlobalFloat(ID_OceanTime, WaterOcean.Now);   // the swell's one clock (CPU SampleHeight uses Now too)
        _hasCam = cam != null;
        if (_hasCam) _lastCamPos = cam.transform.position;   // the swell LOD's centre for the CPU samples
        PublishCaustics(cam != null ? cam.transform.position : Vector3.zero, cam != null);
        UpdateUnderwater(cam);
        if (_count == 0) return;
        if (cam == null || !EnsureMaterial()) return;

        Vector3 camPos = cam.transform.position;
        float cullSq = cullDistance * cullDistance;
        _visible.Clear(); _visibleIds.Clear();
        for (int i = 0; i < _slots.Count; i++)
        {
            if (!_slots[i].used) continue;
            var d = _slots[i].desc;
            if (BodyBounds(d).SqrDistance(camPos) > cullSq) continue;
            _visible.Add(d);
            _visibleIds.Add((_slots[i].generation << kIndexBits) | i);
        }

        // 1 + 2: the planar reflection, before any water is queued
        int pick = -1;
        if (planarReflection && _visible.Count > 0)
        {
            GeometryUtility.CalculateFrustumPlanes(cam, _frustum);
            pick = PickReflectionBody(_visible, camPos, _frustum, cullDistance);
            if (pick >= 0 && !RenderReflection(cam, _visible[pick])) pick = -1;
        }
        ReflectionBodyId = pick >= 0 ? _visibleIds[pick] : -1;
        Shader.SetGlobalTexture(ID_ReflectionTex, pick >= 0 ? (Texture)_reflRT : Texture2D.blackTexture);

        // 3: draw
        for (int v = 0; v < _visible.Count; v++)
        {
            int index = _visibleIds[v] & kIndexMask;
            RefreshProps(index);
            bool swell = WaterOcean.HasSwell(_slots[index].desc) && EnsureSwellResources(index);
            Mesh mesh = swell ? _swellGrid : MeshFor(index);
            var s = _slots[index];
            s.props.SetFloat(ID_PlanarWeight, v == pick ? 1f : 0f);
            Matrix4x4 matrix;
            int side = 0;
            if (swell)
            {
                matrix = SwellGridMatrix(s.desc, camPos, out Vector2 gridOffset);
                side = CameraBelowSwell(index, camPos) ? 1 : 0;
                Vector2 camPlane = WaterOcean.PlaneCoords(s.desc, camPos);
                s.props.SetVector(ID_OceanGrid, new Vector4(gridOffset.x, gridOffset.y, 0f, 0f));
                s.props.SetVector(ID_OceanView, new Vector4(camPlane.x, camPlane.y, side, 0f));
                SwellLod(out float step0, out int halfCells, out float snapHalf);
                s.props.SetVector(ID_OceanLod, new Vector4(step0, 2f / halfCells, snapHalf, 0f));
                s.props.SetVector(ID_OceanMaskRect, s.swellMask.Rect);
                s.props.SetTexture(ID_OceanMask, s.swellMaskTex);
            }
            else matrix = BodyMatrix(s.desc);

            if (swell)   // the depth-only draw first (queue SwellDepthQueue): the colour draw keeps the nearest layer
            {
                var depth = new RenderParams(_swellDepth[side])
                {
                    layer = waterLayer,
                    matProps = s.props,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    lightProbeUsage = LightProbeUsage.Off,
                    worldBounds = BodyBounds(s.desc, 1f + WaterOcean.Amplitude(s.desc)),
                };
                Graphics.RenderMesh(depth, mesh, 0, matrix);
            }

            var rp = new RenderParams(swell ? _swellColor[side] : _material)
            {
                layer = waterLayer,
                matProps = s.props,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                reflectionProbeUsage = ReflectionProbeUsage.BlendProbes,
                lightProbeUsage = LightProbeUsage.Off,   // the ambient probe: the same SH as the underwater fog
                worldBounds = BodyBounds(s.desc, swell ? 1f + WaterOcean.Amplitude(s.desc) : 1f),
            };
            Graphics.RenderMesh(rp, mesh, 0, matrix);
        }
    }

    // Fills the caustic globals with the <= 8 live bodies nearest `camPos` (by distance to their bounds, within
    // cullDistance). No allocation. With none (or no camera) _WaterCount is 0 and the terrain is unchanged.
    internal void PublishCaustics(Vector3 camPos, bool hasCamera)
    {
        int n = 0;
        if (hasCamera && _count > 0)
        {
            float cullSq = cullDistance * cullDistance;
            for (int i = 0; i < _slots.Count; i++)
            {
                if (!_slots[i].used) continue;
                float sq = BodyBounds(_slots[i].desc).SqrDistance(camPos);
                if (sq > cullSq) continue;
                if (n == MaxCausticBodies && sq >= _cDistSq[n - 1]) continue;
                int j = n < MaxCausticBodies ? n++ : n - 1;   // insertion sort into the nearest 8
                while (j > 0 && _cDistSq[j - 1] > sq) { _cDistSq[j] = _cDistSq[j - 1]; _cSlot[j] = _cSlot[j - 1]; j--; }
                _cDistSq[j] = sq; _cSlot[j] = i;
            }
        }
        for (int k = 0; k < MaxCausticBodies; k++)
        {
            if (k < n)
            {
                var d = _slots[_cSlot[k]].desc;
                float strength = (d.preset != null ? d.preset.causticStrength : 1f) * CaveLit(d);   // no sun underground: no caustics
                CausticEllipse(d, out Vector3 c, out Vector2 radii);
                _cLevels[k] = d.level;
                _cCentres[k] = new Vector4(c.x, c.y, c.z, 0f);
                float chroma = d.preset != null ? d.preset.causticChroma : 0f;
                _cRadii[k] = new Vector4(radii.x, radii.y, strength, chroma);
                _cUps[k] = new Vector4(d.up.x, d.up.y, d.up.z, 0f);
            }
            else { _cLevels[k] = 0f; _cCentres[k] = Vector4.zero; _cRadii[k] = Vector4.zero; _cUps[k] = Vector4.zero; }
        }
        CausticBodyCount = n;
        Shader.SetGlobalFloat(ID_WaterCount, n);
        Shader.SetGlobalFloatArray(ID_WaterLevels, _cLevels);
        Shader.SetGlobalVectorArray(ID_WaterCentres, _cCentres);
        Shader.SetGlobalVectorArray(ID_WaterRadii, _cRadii);
        Shader.SetGlobalVectorArray(ID_WaterUps, _cUps);
        Shader.SetGlobalFloat(ID_WaterDebugView, debugView);
        PublishCausticTexture();
        Shader.SetGlobalVector(ID_ShoreParams, new Vector4(Mathf.Max(0.01f, wetBandHeight), Mathf.Clamp01(wetDarkening), 0f, 0f));
        Shader.SetGlobalVector(ID_CausticParams, new Vector4(Mathf.Max(0.01f, causticScale), causticSpeed, causticStrength, Mathf.Max(0.01f, causticDepthFade)));
    }

    // The caustics flipbook and where in it each layer is: layer 1 at causticSpeed / causticLoopSeconds loops per
    // second, layer 2 at 0.77x that, a third of a loop apart. Slices = depths x frames (WaterCausticsBake layout).
    void PublishCausticTexture()
    {
        var tex = causticTexture;
        int depths = WaterCausticsBake.Settings.Default.depths.Length;
        if (tex == null || tex.depth < depths)
        {
            Shader.SetGlobalVector(ID_CausticInfo2, Vector4.zero);   // no flipbook: no caustics (the shader checks z)
            return;
        }
        int frames = tex.depth / depths;
        float loops = Time.timeSinceLevelLoad * causticSpeed / Mathf.Max(0.1f, causticLoopSeconds);
        float f1 = Mathf.Repeat(loops, 1f) * frames, f2 = Mathf.Repeat(loops * 0.77f + 0.33f, 1f) * frames;
        var d = WaterCausticsBake.Settings.Default.depths;
        Shader.SetGlobalTexture(ID_CausticTex, tex);
        Shader.SetGlobalVector(ID_CausticInfo, new Vector4(frames, f1, f2, tex.width));
        Shader.SetGlobalVector(ID_CausticInfo2, new Vector4(d[0], d[1], 1f, 0f));
    }

    // The body whose shape (footprint, else ellipse) contains camPos with camPos below its surface at ANY depth,
    // or at most `aboveMargin` above it (the near plane's half-height: with the eye just above the water the
    // lower part of the near plane is already under it, and the fog shader splits the screen per pixel). The
    // shallowest such body when several qualify. -1 when none.
    //
    // The footprint is 2D: a camera in a cave far beneath a surface lake's footprint also counts as under that
    // lake. No such case exists in WaterLab (caves off); the W-join (cave water) must bound the depth, e.g. by
    // the basin floor under the cell, before caves and surface lakes share a world.
    // Whether rock lies between p and the water surface `depth` metres above it along `up` (the physics density; none:
    // false). The footprint is 2D, so without this a cave under a lake - or under a higher cave's lake - counted as
    // under that lake's water: flooded halls lit by the lake's sky fog. Samples every ~1 m (at most 64).
    static bool RockAbove(Vector3 p, Vector3 up, float depth)
    {
        if (depth < 1f) return false;
        var m = MCChunkManager.Instance;
        var field = m != null ? m.PhysicsField : null;
        if (field == null) return false;
        int steps = Mathf.Clamp(Mathf.CeilToInt(depth), 2, 64);
        for (int k = 1; k < steps; k++)
            if (field.Sample(p + up * (depth * k / steps), 0f) > 0f) return true;
        return false;
    }

    public int FindUnderwaterBody(Vector3 camPos, float aboveMargin = 0f)
    {
        int best = -1;
        float bestDepth = float.MaxValue;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (!_slots[i].used) continue;
            var d = _slots[i].desc;
            float depth = d.level + SwellOffset(i, camPos) - Vector3.Dot(d.up, camPos);   // swell: the waves' height there
            if (depth < -aboveMargin || depth >= bestDepth || !InsideBody(d, camPos)) continue;
            if (RockAbove(camPos, d.up, depth)) continue;   // a cave under the lake, not the lake: rock between
            best = (_slots[i].generation << kIndexBits) | i;
            bestDepth = depth;
        }
        return best;
    }

    int _lastUnderwaterLogged = -1;

    // Picks the body the camera is under, publishes its globals and switches the camera's fog on or off.
    void UpdateUnderwater(Camera cam)
    {
        int id = cam != null ? FindUnderwaterBody(cam.transform.position, NearPlaneHalfHeight(cam)) : -1;
        // no body: the live water field's (WaterFieldUnderwater decided it earlier this frame; it publishes here, since
        // this runs after it and would otherwise clear the globals)
        var fu = id < 0 ? WaterFieldUnderwater.Active : null;
        bool field = fu != null && fu.isActiveAndEnabled && fu.Current.active;
        if (id != _lastUnderwaterLogged)
        {
            // which body the camera is under (diagnosis: a flooded hall is one line in the log)
            _lastUnderwaterLogged = id;
            if (id >= 0 && TryGet(id, out var ud))
                Debug.Log($"[WaterSystem] Camera under body {id}: level {ud.level:F2}, centre {ud.SurfaceCentre}, darkness {ud.darkness:F1}, " +
                          $"preset {(ud.preset != null ? ud.preset.name : "-")}, footprint {(ud.footprint != null ? ud.footprint.wetCount + " cells" : "ellipse")}, camera {cam.transform.position}");
        }
        // with swell, the fog's per-pixel waterline is the flat plane lifted by the swell at the camera's xz
        float lift = id >= 0 ? SwellOffset(id & kIndexMask, cam.transform.position) : 0f;
        PublishUnderwater(id, lift);
        if (field) fu.PublishNow();
        if ((id >= 0 || field) && cam != null)
        {
            if (_underwater == null || _underwater.gameObject != cam.gameObject)
            {
                if (_underwater != null) _underwater.enabled = false;
                _underwater = cam.GetComponent<WaterUnderwater>();
                if (_underwater == null) _underwater = cam.gameObject.AddComponent<WaterUnderwater>();
            }
            if (_underwater.shader == null) _underwater.shader = underwaterShader;
            _underwater.enabled = true;
        }
        else if (_underwater != null) _underwater.enabled = false;
    }

    // Distance from the camera to a corner of its near plane: the most the near plane reaches below the eye.
    public static float NearPlaneHalfHeight(Camera cam)
    {
        float n = cam.nearClipPlane;
        if (cam.orthographic) return Mathf.Sqrt(1f + cam.aspect * cam.aspect) * cam.orthographicSize;
        float h = n * Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad);
        return Mathf.Sqrt(n * n + h * h * (1f + cam.aspect * cam.aspect));
    }

    // The underwater globals from raw values (the water field's path, WaterFieldUnderwater): plane = (up, level).
    public static void PublishUnderwaterGlobals(bool active, Vector4 plane, Vector4 absorption, Vector4 scatter, Vector4 turbidity)
    {
        Shader.SetGlobalFloat(ID_UnderwaterActive, active ? 1f : 0f);
        if (!active) return;
        Shader.SetGlobalVector(ID_UnderwaterPlane, plane);
        Shader.SetGlobalVector(ID_UnderwaterAbsorption, absorption);
        Shader.SetGlobalVector(ID_UnderwaterScatter, scatter);
        Shader.SetGlobalVector(ID_UnderwaterTurbidity, turbidity);
    }

    // Writes the underwater globals for body `id` (-1: inactive). Test hook as well as the per-frame path.
    internal void PublishUnderwater(int id) => PublishUnderwater(id, 0f);

    // `lift`: metres added to the body's level for the fog's plane (the swell at the camera; 0 without swell).
    internal void PublishUnderwater(int id, float lift)
    {
        UnderwaterBodyId = -1;
        if (id >= 0 && Resolve(id, out int index))
        {
            var d = _slots[index].desc;
            WaterPreset preset = d.preset != null ? d.preset : FallbackPreset();
            UnderwaterBodyId = id;
            Shader.SetGlobalFloat(ID_UnderwaterActive, 1f);
            Shader.SetGlobalVector(ID_UnderwaterPlane, new Vector4(d.up.x, d.up.y, d.up.z, d.level + lift));
            Shader.SetGlobalVector(ID_UnderwaterAbsorption, preset.absorption);
            Shader.SetGlobalVector(ID_UnderwaterScatter, ScaleRgb(preset.scatterColor, CaveLit(d)));
            Shader.SetGlobalVector(ID_UnderwaterTurbidity, ScaleRgb(Turbidity(preset), CaveLit(d)));
            return;
        }
        Shader.SetGlobalFloat(ID_UnderwaterActive, 0f);
    }

    // Rewrites a body's property block when it is new, its desc changed, or its preset was edited (the preset's
    // Version moved on: WaterPreset.OnValidate bumps it, so inspector edits in Play mode show up live).
    // No allocation once the block exists.
    void RefreshProps(int index)
    {
        var s = _slots[index];
        if (s.props == null) { s.props = new MaterialPropertyBlock(); s.propsDirty = true; }
        WaterPreset preset = s.desc.preset != null ? s.desc.preset : FallbackPreset();
        if (s.propsDirty || preset != s.appliedPreset || preset.Version != s.appliedVersion)
        {
            WriteProps(s.props, s.desc, preset);
            s.propsDirty = false;
            s.appliedPreset = preset;
            s.appliedVersion = preset.Version;
        }
        _slots[index] = s;
    }

    // The mesh a body is drawn with: its footprint mesh (built on first use and after UpdateBody), else the disc.
    Mesh MeshFor(int index)
    {
        var s = _slots[index];
        if (s.desc.footprint == null)
        {
            if (s.mesh != null) { SafeDestroy(s.mesh); s.mesh = null; _slots[index] = s; }
            return _disc;
        }
        if (s.mesh == null || s.meshDirty)
        {
            if (s.mesh != null) SafeDestroy(s.mesh);
            s.mesh = BuildFootprintMesh(s.desc.footprint);
            s.meshDirty = false;
            _slots[index] = s;
        }
        return s.mesh;
    }

    // Test hooks: what LateUpdate does to every live body's property block, without a camera or a shader.
    internal void RefreshAllPropsForTest() { for (int i = 0; i < _slots.Count; i++) if (_slots[i].used) RefreshProps(i); }
    internal MaterialPropertyBlock PropsForTest(int id) => Resolve(id, out int index) ? _slots[index].props : null;

    static void WriteProps(MaterialPropertyBlock p, in WaterBodyDesc d, WaterPreset preset)
    {
        WriteSwellProps(p, d, preset);
        p.SetVector(ID_Absorption, preset.absorption);
        // a raw vector, as _UnderwaterScatter (SetGlobalVector): SetColor would convert sRGB -> linear in a linear
        // project and the surface would get a ~10x darker scatter than the fog (the near-black underside)
        p.SetVector(ID_ScatterColor, ScaleRgb(preset.scatterColor, CaveLit(d)));
        p.SetVector(ID_LanternScatter, (Vector4)preset.scatterColor);   // point lights light the water in caves too
        p.SetVector(ID_Turbidity, ScaleRgb(Turbidity(preset), CaveLit(d)));
        p.SetFloat(ID_CaveDark, Mathf.Clamp01(d.darkness));
        p.SetVector(ID_Foam, new Vector4(preset.foamStrength, Mathf.Max(0.02f, preset.foamWidth), 0f, 0f));
        p.SetVector(ID_ShallowTint, (Vector4)preset.shallowTint);
        p.SetFloat(ID_NormalStrength, preset.normalStrength);
        p.SetFloat(ID_ReflectionStrength, preset.reflectionStrength);
        p.SetFloat(ID_RefractionStrength, preset.refractionStrength);
        p.SetFloat(ID_ShoreFade, Mathf.Max(0.01f, preset.shoreFade));
        p.SetFloat(ID_NormalTiling, Mathf.Max(0.01f, preset.normalTiling));
        p.SetFloat(ID_FlowSpeed, preset.flowSpeed);
    }

    // The per-body swell constants (unused by the flat material). Amplitude 0 without swell.
    static void WriteSwellProps(MaterialPropertyBlock p, in WaterBodyDesc d, WaterPreset preset)
    {
        var body = d; body.preset = preset;
        p.SetVector(ID_OceanParams, new Vector4(WaterOcean.Amplitude(body), WaterOcean.Scale(preset.swellWavelength), preset.swellDrag, preset.swellSpeed));
        p.SetVector(ID_OceanParams2, new Vector4(Mathf.Clamp(preset.swellIterVertex, 1, 64), Mathf.Clamp(preset.swellIterNormal, 1, 64), WaterOcean.BodyPhase(body), 0f));
    }

    // ---- swell ---------------------------------------------------------------------------------------------

    // The swell (m along up, above the flat level) of slot `index` at p: WaterOcean.SampleHeight at WaterOcean.Now
    // times the mask's shore taper - what the vertex stage displaces by. 0 without swell (bit-identical paths).
    float SwellOffset(int index, Vector3 p)
    {
        var d = _slots[index].desc;
        if (!WaterOcean.HasSwell(d)) return 0f;
        EnsureSwellMask(index);
        float taper = _slots[index].swellMask.SampleTaper(WaterOcean.PlaneCoords(d, p));
        if (taper <= 0f) return 0f;
        // the same band limit as the vertex stage at p (none without a camera: full detail)
        float minLambda = 0f;
        if (_hasCam)
        {
            Vector2 r = WaterOcean.PlaneCoords(d, p) - WaterOcean.PlaneCoords(d, _lastCamPos);
            SwellLod(out float step0, out int halfCells, out float snapHalf);
            minLambda = WaterOcean.VertexMinLambda(Mathf.Max(Mathf.Abs(r.x), Mathf.Abs(r.y)), step0, halfCells, snapHalf);
        }
        return taper * WaterOcean.SampleHeight(d, p, WaterOcean.Now, minLambda);
    }

    // The swell grid's LOD constants, as BuildSwellGrid / SwellGridMatrix use them: finest step, half the cells
    // per side, and half the snap (the most the grid's centre is off the camera, per axis).
    void SwellLod(out float step0, out int halfCells, out float snapHalf)
    {
        int cells = Mathf.Max(4, swellGridCells / 4 * 4);
        int levels = Mathf.Clamp(swellGridLevels, 0, 8);
        step0 = Mathf.RoundToInt(Mathf.Max(0.01f, swellGridStep) * 1000f) / 1000f;
        halfCells = cells / 2;
        snapHalf = 0.5f * step0 * (1 << levels);
    }

    void EnsureSwellMask(int index)
    {
        var s = _slots[index];
        if (s.swellMask != null && !s.swellDirty) return;
        if (s.swellMaskTex != null) { SafeDestroy(s.swellMaskTex); s.swellMaskTex = null; }
        s.swellMask = WaterSwellMask.Build(s.desc, swellShoreTaper);
        s.swellDirty = false;
        _slots[index] = s;
    }

    // The swell material, the shared grid and this body's mask texture. False when the material is missing.
    bool EnsureSwellResources(int index)
    {
        if (_material == null) return false;
        for (int k = 0; k < 2; k++)
        {
            var cull = k == 0 ? CullMode.Back : CullMode.Front;
            if (_swellColor[k] == null) _swellColor[k] = SwellMaterial("Water swell " + (k == 0 ? "above" : "below"), cull, false);
            if (_swellDepth[k] == null) _swellDepth[k] = SwellMaterial("Water swell depth " + (k == 0 ? "above" : "below"), cull, true);
        }
        int cells = Mathf.Max(4, swellGridCells / 4 * 4);
        var key = new Vector3Int(cells, Mathf.RoundToInt(Mathf.Max(0.01f, swellGridStep) * 1000f), Mathf.Clamp(swellGridLevels, 0, 8));
        if (_swellGrid == null || key != _swellGridKey)
        {
            if (_swellGrid != null) SafeDestroy(_swellGrid);
            _swellGrid = BuildSwellGrid(key.x, key.y / 1000f, key.z);
            _swellGridKey = key;
        }
        EnsureSwellMask(index);
        var s = _slots[index];
        if (s.swellMaskTex == null) { s.swellMaskTex = s.swellMask.ToTexture(); _slots[index] = s; }
        return true;
    }

    Material SwellMaterial(string name, CullMode cull, bool depthOnly)
    {
        var m = new Material(_material) { name = name + " (runtime)", hideFlags = HideFlags.DontSave };
        m.EnableKeyword(SwellKeyword);
        m.SetFloat(ID_WaterCull, (float)cull);
        m.SetFloat(ID_WaterZWrite, depthOnly ? 1f : 0f);
        m.SetFloat(ID_WaterColorMask, depthOnly ? 0f : 15f);
        m.SetFloat(ID_WaterDepthOnly, depthOnly ? 1f : 0f);
        m.renderQueue = depthOnly ? SwellDepthQueue : SwellColorQueue;
        return m;
    }

    // Whether the camera's eye is under body `index`'s swelled surface (inside its shape, below level + the swell
    // there): the swell draw's side. Strict (no near-plane margin, unlike the fog): with the eye just above the
    // waves the surface is drawn from above.
    bool CameraBelowSwell(int index, Vector3 camPos)
    {
        var d = _slots[index].desc;
        if (!InsideBody(d, camPos)) return false;
        return d.level + SwellOffset(index, camPos) - Vector3.Dot(d.up, camPos) > 0f;
    }

    // Body frame at the camera, snapped to the grid's coarsest cell (cells move in whole coarse steps, so the
    // vertices never swim). gridOffset = the grid origin's plane coords relative to SurfaceCentre (_OceanGrid).
    Matrix4x4 SwellGridMatrix(in WaterBodyDesc d, Vector3 camPos, out Vector2 gridOffset)
    {
        float snap = _swellGridKey.y / 1000f * (1 << _swellGridKey.z);
        Vector2 c = WaterOcean.PlaneCoords(d, camPos);
        gridOffset = new Vector2(Mathf.Round(c.x / snap) * snap, Mathf.Round(c.y / snap) * snap);
        TangentFrame(d.up, out Vector3 t, out Vector3 b);
        return Matrix4x4.TRS(d.SurfaceCentre + t * gridOffset.x + b * gridOffset.y, Quaternion.LookRotation(b, d.up), Vector3.one);
    }

    // Test hooks.
    internal bool UsesSwellForTest(int id) => Resolve(id, out int index) && WaterOcean.HasSwell(_slots[index].desc);
    internal Mesh FlatMeshForTest(int id) { if (!Resolve(id, out int index)) return null; EnsureDisc(); return MeshFor(index); }
    void EnsureDisc() { if (_disc == null) _disc = BuildDiscMesh(16, 64); }

    // The swell grid in body-local metres (local X = tangent, Z = bitangent, normal +Y): level 0 a full square of
    // cells x cells at `step`, each level k >= 1 a ring of cells x cells at step * 2^k around level k - 1 (its hole
    // is exactly level k - 1). Vertices on the outer edge of level k - 1 that the coarser ring does not share (odd
    // fine positions) get uv1 = the half-span to their two coarse neighbours along the edge; the vertex stage
    // averages the swell there, so the edge matches the coarse triangle and the rings do not crack.
    public static Mesh BuildSwellGrid(int cells, float step, int levels)
    {
        cells = Mathf.Max(4, cells / 4 * 4);
        int half = cells / 2;
        var index = new Dictionary<long, int>();
        var verts = new List<Vector3>();
        var morph = new List<Vector2>();
        var tris = new List<int>();

        int Vert(int ix, int iz)   // fine-unit coordinates
        {
            long k = ((long)ix << 32) ^ (uint)iz;
            if (index.TryGetValue(k, out int v)) return v;
            v = verts.Count;
            index[k] = v;
            verts.Add(new Vector3(ix * step, 0f, iz * step));
            Vector2 m = Vector2.zero;
            for (int lv = 0; lv < levels; lv++)   // the outer edge of level lv meets level lv + 1
            {
                int u = 1 << lv, edge = half * u;
                if (System.Math.Abs(ix) == edge && System.Math.Abs(iz) < edge && iz % u == 0 && ((iz / u) & 1) != 0) { m = new Vector2(0f, u * step); break; }
                if (System.Math.Abs(iz) == edge && System.Math.Abs(ix) < edge && ix % u == 0 && ((ix / u) & 1) != 0) { m = new Vector2(u * step, 0f); break; }
            }
            morph.Add(m);
            return v;
        }

        for (int lv = 0; lv <= levels; lv++)
        {
            int u = 1 << lv, inner = half / 2;
            for (int cz = -half; cz < half; cz++)
                for (int cx = -half; cx < half; cx++)
                {
                    if (lv > 0 && cx >= -inner && cx < inner && cz >= -inner && cz < inner) continue;   // level lv - 1
                    int x0 = cx * u, z0 = cz * u, x1 = x0 + u, z1 = z0 + u;
                    int v00 = Vert(x0, z0), v10 = Vert(x1, z0), v01 = Vert(x0, z1), v11 = Vert(x1, z1);
                    // clockwise seen from +Y (Unity front faces), as the footprint mesh
                    tris.Add(v00); tris.Add(v01); tris.Add(v11);
                    tris.Add(v00); tris.Add(v11); tris.Add(v10);
                }
        }

        var mesh = new Mesh { name = "WaterSwellGrid", hideFlags = HideFlags.DontSave };
        if (verts.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
        var normals = new Vector3[verts.Count];
        var uv0 = new Vector2[verts.Count];   // uv.x = 0: no rim fade (the mask clips the grid)
        for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
        mesh.SetVertices(verts);
        mesh.normals = normals;
        mesh.uv = uv0;
        mesh.SetUVs(1, morph);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // Presets edited in play mode show up without re-registering.
    void OnValidate() { for (int i = 0; i < _slots.Count; i++) { var s = _slots[i]; s.propsDirty = true; _slots[i] = s; } }

    WaterPreset FallbackPreset()
    {
        if (_fallbackPreset == null)
        {
            _fallbackPreset = ScriptableObject.CreateInstance<WaterPreset>();
            _fallbackPreset.hideFlags = HideFlags.DontSave;
        }
        return _fallbackPreset;
    }

    bool EnsureMaterial()
    {
        if (_material != null) return true;
        Shader sh = waterShader != null ? waterShader : Shader.Find("MarchingCubes/Water");
        if (sh == null)
        {
            if (!_warnedNoShader) Debug.LogWarning("[WaterSystem] Shader 'MarchingCubes/Water' not found; water is not drawn.");
            _warnedNoShader = true;
            return false;
        }
        _material = new Material(sh) { name = "Water (runtime)", hideFlags = HideFlags.DontSave };
        if (detailNormalMap == null && _generatedNormal == null) _generatedNormal = BuildDetailNormalMap(256, 7);
        _material.SetTexture(ID_DetailNormal, detailNormalMap != null ? detailNormalMap : _generatedNormal);
        EnsureDisc();
        return true;
    }

    // The reflection target and the render request that points at it. The request (a class) is made once and
    // reused every frame; only its destination changes, when the texture is recreated at a new size.
    internal void EnsureReflectionTarget(int w, int h)
    {
        if (_reflRT == null || _reflRT.width != w || _reflRT.height != h)
        {
            if (_reflRT != null) { _reflRT.Release(); SafeDestroy(_reflRT); }
            var fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.DefaultHDR) ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default;
            // mipmapped: the water blurs the planar image by its roughness (distant water, Water.shader planarLod)
            _reflRT = new RenderTexture(w, h, 24, fmt) { name = "WaterPlanarReflection", hideFlags = HideFlags.DontSave, useMipMap = true, autoGenerateMips = true };
            _reflRT.Create();
        }
        if (_reflRequest == null) _reflRequest = new UniversalRenderPipeline.SingleCameraRequest();
        _reflRequest.destination = _reflRT;
    }

    // Test hooks. The test assembly does not reference URP: no URP type may appear in any signature it calls.
    internal object ReflectionRequestForTest => _reflRequest;
    internal bool ReflectionRequestTargetsCurrentTexture => _reflRequest != null && _reflRequest.destination == _reflRT && _reflRT != null;

    // The planar reflection camera: rendered only by request, no shadows, no post, and no anti-aliasing (it has no
    // TAA history and the jitter would shimmer the reflection; CameraAntialiasing.ConfigureHelper).
    internal static Camera CreateReflectionCamera()
    {
        var go = new GameObject("WaterReflectionCamera") { hideFlags = HideFlags.HideAndDontSave };
        var cam = go.AddComponent<Camera>();
        cam.enabled = false;   // rendered only by request
        cam.allowMSAA = false;
        var data = cam.GetUniversalAdditionalCameraData();
        data.renderShadows = false;
        data.renderPostProcessing = false;
        data.requiresColorOption = CameraOverrideOption.Off;
        data.requiresDepthOption = CameraOverrideOption.Off;
        CameraAntialiasing.ConfigureHelper(cam);
        return cam;
    }

    bool RenderReflection(Camera cam, in WaterBodyDesc body)
    {
        int w = Mathf.Max(16, Mathf.RoundToInt(cam.pixelWidth * reflectionScale));
        int h = Mathf.Max(16, Mathf.RoundToInt(cam.pixelHeight * reflectionScale));
        EnsureReflectionTarget(w, h);
        var req = _reflRequest;
        if (_reflCam == null) _reflCam = CreateReflectionCamera();

        if (!RenderPipeline.SupportsRenderRequest(_reflCam, req)) return false;

        Vector3 n = body.up;
        Vector3 p = body.SurfaceCentre;
        var plane = new Vector4(n.x, n.y, n.z, -Vector3.Dot(n, p));
        Matrix4x4 mirror = ReflectionMatrix(plane);

        // a cave (dark) body: there is no sky to reflect - where a reflected ray meets nothing it is black, not the
        // camera's sky (that showed as a white line along the far shore, where grazing rays pass under the clip)
        bool dark = body.darkness > 0.5f;
        _reflCam.clearFlags = dark ? CameraClearFlags.SolidColor : cam.clearFlags;
        _reflCam.backgroundColor = dark ? Color.black : cam.backgroundColor;
        _reflCam.orthographic = cam.orthographic;
        _reflCam.orthographicSize = cam.orthographicSize;
        _reflCam.fieldOfView = cam.fieldOfView;
        _reflCam.aspect = cam.aspect;
        _reflCam.nearClipPlane = cam.nearClipPlane;
        _reflCam.farClipPlane = cam.farClipPlane;
        _reflCam.cullingMask = cam.cullingMask & reflectionLayers & ~(1 << waterLayer);

        Transform ct = cam.transform;
        _reflCam.transform.SetPositionAndRotation(mirror.MultiplyPoint(ct.position),
            Quaternion.LookRotation(Vector3.Reflect(ct.forward, n), Vector3.Reflect(ct.up, n)));
        _reflCam.worldToCameraMatrix = cam.worldToCameraMatrix * mirror;
        // dark bodies clip a little UNDER the level: the shore rock down to the waterline is in the reflection, so the
        // contact line reflects rock, not the background (a cave lake has nothing just under its surface to leak)
        Vector4 clip = CameraSpacePlane(_reflCam.worldToCameraMatrix, p, n, dark ? -0.03f : clipPlaneOffset);
        _reflCam.projectionMatrix = cam.CalculateObliqueMatrix(clip);

        ReflectionCameraRendering?.Invoke(_reflCam);

        bool invert = GL.invertCulling;
        GL.invertCulling = !invert;   // a mirror flips the winding
        try { RenderPipeline.SubmitRenderRequest(_reflCam, req); }
        finally { GL.invertCulling = invert; }
        return true;
    }

    // Mirror across plane (n, d) with |n| = 1: x' = x - 2 (n.x + d) n.
    public static Matrix4x4 ReflectionMatrix(Vector4 p)
    {
        var m = Matrix4x4.identity;
        m.m00 = 1f - 2f * p.x * p.x; m.m01 = -2f * p.x * p.y;      m.m02 = -2f * p.x * p.z;      m.m03 = -2f * p.w * p.x;
        m.m10 = -2f * p.y * p.x;      m.m11 = 1f - 2f * p.y * p.y; m.m12 = -2f * p.y * p.z;      m.m13 = -2f * p.w * p.y;
        m.m20 = -2f * p.z * p.x;      m.m21 = -2f * p.z * p.y;      m.m22 = 1f - 2f * p.z * p.z; m.m23 = -2f * p.w * p.z;
        return m;
    }

    // The water plane in camera space, for the oblique near plane: only what lies above the water reflects.
    static Vector4 CameraSpacePlane(Matrix4x4 worldToCamera, Vector3 pos, Vector3 normal, float offset)
    {
        Vector3 cpos = worldToCamera.MultiplyPoint(pos + normal * offset);
        Vector3 cnormal = worldToCamera.MultiplyVector(normal).normalized;
        return new Vector4(cnormal.x, cnormal.y, cnormal.z, -Vector3.Dot(cpos, cnormal));
    }

    // Unit disc in local XZ (normal +Y). uv.x = radial distance 0..1 (the shader fades the rim with it).
    public static Mesh BuildDiscMesh(int rings, int segments)
    {
        int vCount = 1 + rings * segments;
        var verts = new Vector3[vCount];
        var normals = new Vector3[vCount];
        var uvs = new Vector2[vCount];
        verts[0] = Vector3.zero; normals[0] = Vector3.up; uvs[0] = Vector2.zero;
        for (int r = 1; r <= rings; r++)
        {
            float rad = (float)r / rings;
            for (int s = 0; s < segments; s++)
            {
                float a = s * Mathf.PI * 2f / segments;
                int i = 1 + (r - 1) * segments + s;
                verts[i] = new Vector3(Mathf.Cos(a) * rad, 0f, Mathf.Sin(a) * rad);
                normals[i] = Vector3.up;
                uvs[i] = new Vector2(rad, (float)s / segments);
            }
        }
        var tris = new List<int>(segments * 3 + (rings - 1) * segments * 6);
        // winding: clockwise seen from +Y (Unity front faces)
        for (int s = 0; s < segments; s++)
        {
            int a = 1 + s, b = 1 + (s + 1) % segments;
            tris.Add(0); tris.Add(b); tris.Add(a);
        }
        for (int r = 1; r < rings; r++)
        {
            int inner = 1 + (r - 1) * segments, outer = 1 + r * segments;
            for (int s = 0; s < segments; s++)
            {
                int s1 = (s + 1) % segments;
                int i0 = inner + s, i1 = inner + s1, o0 = outer + s, o1 = outer + s1;
                tris.Add(i0); tris.Add(i1); tris.Add(o0);
                tris.Add(i1); tris.Add(o1); tris.Add(o0);
            }
        }
        var mesh = new Mesh { name = "WaterDisc", hideFlags = HideFlags.DontSave };
        mesh.vertices = verts; mesh.normals = normals; mesh.uv = uvs;
        mesh.SetTriangles(tris, 0);
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(2f, 0.5f, 2f));
        return mesh;
    }

    // The footprint as a mesh in body-local metres (local X = tangent, Z = bitangent, origin = the footprint's
    // centre; BodyMatrix places it): one quad per wet cell dilated by one cell (8-neighbourhood, clipped to the
    // grid) so the edge tucks under the shore - the depth test and the shore fade hide the overlap. Vertices
    // are shared (grid corners). uv.x is the rim-fade input (the shader's rim = saturate((1 - uv.x) / _RimFade)):
    // 0 everywhere, except on a leaked fill, which fades out over the outer two rings of cells instead of ending
    // in a hard line: uv.x runs from 1 on the grid border to 1 - RimFade two cells in (and 0 beyond).
    public const float FootprintRimFade = 0.08f;   // = the Water.shader _RimFade default (no body overrides it)
    // The footprint mesh's data (thread-safe, pure, no garbage: pooled arrays, f.meshVertexData / meshIndices,
    // returned to WaterPools once uploaded). Cave lakes build it on their worker; the main thread only uploads,
    // in steps (UploadFootprintMeshStep) so a big lake does not hitch a frame.
    public static void PrecomputeFootprintMesh(WaterFootprint f)
    {
        if (f == null || f.wet == null || f.wetCount == 0 || f.meshVertexData != null) return;
        int w = f.width, h = f.height, cw = w + 1;
        var quad = WaterPools.Bytes.Rent(w * h);
        var vIndex = WaterPools.Ints.Rent(cw * (h + 1));
        try
        {
            System.Array.Clear(quad, 0, w * h);
            for (int i = 0; i < cw * (h + 1); i++) vIndex[i] = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!f.wet[y * w + x]) continue;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int qx = x + dx, qy = y + dy;
                            if (qx >= 0 && qy >= 0 && qx < w && qy < h) quad[qy * w + qx] = 1;
                        }
                }
            if (!f.leaked)
            {
                // runs: one quad per run of covered cells in a row (a flat sheet needs no inner vertices; a big
                // lake's mesh shrinks from a quad per cell to a few per row, so its upload fits in a frame)
                int runs = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (quad[y * w + x] != 0 && (x == 0 || quad[y * w + x - 1] == 0)) runs++;
                var rv = WaterPools.Vertices.Rent(4 * runs);
                var ri = WaterPools.Ints.Rent(6 * runs);
                Vector2 ro = f.OriginPlane;
                Vector3 rlo = new Vector3(float.MaxValue, 0f, float.MaxValue), rhi = new Vector3(float.MinValue, 0f, float.MinValue);
                int rvc = 0, rt = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        if (quad[y * w + x] == 0 || (x > 0 && quad[y * w + x - 1] != 0)) continue;
                        int x1 = x;
                        while (x1 + 1 < w && quad[y * w + x1 + 1] != 0) x1++;
                        float u0 = ro.x + x * f.cellSize, u1 = ro.x + (x1 + 1) * f.cellSize, v0 = ro.y + y * f.cellSize, v1 = ro.y + (y + 1) * f.cellSize;
                        int b0 = rvc;
                        rv[rvc++] = new FootprintVertex { position = new Vector3(u0, 0f, v0), normal = Vector3.up };   // 00
                        rv[rvc++] = new FootprintVertex { position = new Vector3(u1, 0f, v0), normal = Vector3.up };   // 10
                        rv[rvc++] = new FootprintVertex { position = new Vector3(u0, 0f, v1), normal = Vector3.up };   // 01
                        rv[rvc++] = new FootprintVertex { position = new Vector3(u1, 0f, v1), normal = Vector3.up };   // 11
                        // clockwise seen from +Y (Unity front faces), as the disc
                        ri[rt++] = b0; ri[rt++] = b0 + 2; ri[rt++] = b0 + 3;
                        ri[rt++] = b0; ri[rt++] = b0 + 3; ri[rt++] = b0 + 1;
                        rlo = Vector3.Min(rlo, new Vector3(u0, 0f, v0)); rhi = Vector3.Max(rhi, new Vector3(u1, 0f, v1));
                        x = x1;
                    }
                var rb = new Bounds(); rb.SetMinMax(rlo, rhi); rb.Expand(new Vector3(0f, 1f, 0f));
                f.meshBounds = rb;
                f.meshVertexCount = rvc; f.meshIndexCount = rt;
                f.meshIndices = ri;
                f.meshVertexData = rv;
                return;
            }
            // pass 1: vertex indices (grid corners in first-use order) and counts
            int vc = 0, qc = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (quad[y * w + x] == 0) continue;
                    qc++;
                    int a = y * cw + x;
                    if (vIndex[a] < 0) vIndex[a] = vc++;
                    if (vIndex[a + cw] < 0) vIndex[a + cw] = vc++;
                    if (vIndex[a + 1] < 0) vIndex[a + 1] = vc++;
                    if (vIndex[a + cw + 1] < 0) vIndex[a + cw + 1] = vc++;
                }
            var verts = WaterPools.Vertices.Rent(vc);
            var idx = WaterPools.Ints.Rent(6 * qc);
            Vector2 o = f.OriginPlane;
            Vector3 lo = new Vector3(float.MaxValue, 0f, float.MaxValue), hi = new Vector3(float.MinValue, 0f, float.MinValue);
            for (int cy = 0; cy <= h; cy++)
                for (int cx = 0; cx <= w; cx++)
                {
                    int vi = vIndex[cy * cw + cx];
                    if (vi < 0) continue;
                    var pos = new Vector3(o.x + cx * f.cellSize, 0f, o.y + cy * f.cellSize);
                    int ring = Mathf.Min(Mathf.Min(cx, cy), Mathf.Min(w - cx, h - cy));   // corner rings in from the border
                    verts[vi] = new FootprintVertex
                    {
                        position = pos, normal = Vector3.up,
                        uv = new Vector2(f.leaked && ring <= 2 ? 1f - FootprintRimFade * 0.5f * ring : 0f, 0f),
                    };
                    lo = Vector3.Min(lo, pos); hi = Vector3.Max(hi, pos);
                }
            int t = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (quad[y * w + x] == 0) continue;
                    int a = y * cw + x;
                    int v00 = vIndex[a], v10 = vIndex[a + 1], v01 = vIndex[a + cw], v11 = vIndex[a + cw + 1];
                    // clockwise seen from +Y (Unity front faces), as the disc
                    idx[t++] = v00; idx[t++] = v01; idx[t++] = v11;
                    idx[t++] = v00; idx[t++] = v11; idx[t++] = v10;
                }
            var b = new Bounds(); b.SetMinMax(lo, hi); b.Expand(new Vector3(0f, 1f, 0f));
            f.meshBounds = b;
            f.meshVertexCount = vc; f.meshIndexCount = t;
            f.meshIndices = idx;
            f.meshVertexData = verts;
        }
        finally { WaterPools.Bytes.Return(quad); WaterPools.Ints.Return(vIndex); }
    }

    static readonly VertexAttributeDescriptor[] kFootprintLayout =
    {
        new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
        new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
        new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2),
    };
    const MeshUpdateFlags kQuietUpdate = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers |
                                         MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontResetBoneBounds;
    public const int FootprintUploadChunk = 2048;   // vertices (indices: 3x): the most per SetVertexBufferData / SetIndexBufferData call

    // Adaptive upload chunks: the measured cost per element (Stopwatch ticks, a moving average, pessimistic start)
    // sizes each chunk to end before the deadline (80 % of the time left); none when even 128 would not fit.
    static double s_ticksPerVertex = 0.5e-6 * System.Diagnostics.Stopwatch.Frequency, s_ticksPerIndex = 0.2e-6 * System.Diagnostics.Stopwatch.Frequency;
    static int ChunkFor(long deadline, double ticksPer, int remaining, int max)
    {
        if (deadline == long.MaxValue) return Mathf.Min(remaining, max);
        long left = deadline - System.Diagnostics.Stopwatch.GetTimestamp();
        if (left <= 0) return 0;
        int n = (int)System.Math.Min(max, 0.8 * left / System.Math.Max(1e-3, ticksPer));
        if (n < System.Math.Min(128, remaining)) return 0;
        return Mathf.Min(n, remaining);
    }
    static void Learn(ref double ticksPer, long ticks, int n)
    {
        if (n < 64) return;
        double v = (double)ticks / n;
        ticksPer = v > ticksPer ? v : 0.8 * ticksPer + 0.2 * v;   // up at once, down slowly
    }

    // Uploads the precomputed footprint mesh into f.prebuilt, a chunk at a time until `deadline` (Stopwatch ticks;
    // long.MaxValue: all of it). True when done: the pooled arrays are returned and f.prebuilt is complete
    // (BuildFootprintMesh hands it to the body). Main thread.
    // What the last upload step did (diagnosis: the lab test's worst tick names it; no allocation).
    public static int LastUploadPhase, LastUploadVerts, LastUploadIndices;
    static readonly string[] kUploadPhases = { "-", "vertex buffer allocation", "vertex chunks", "index buffer allocation", "index chunks", "sub-mesh and finish" };
    public static string LastUploadStep => $"{kUploadPhases[LastUploadPhase]} ({LastUploadVerts} verts, {LastUploadIndices} indices)";

    public static bool UploadFootprintMeshStep(WaterFootprint f, long deadline)
    {
        LastUploadPhase = 0;
        if (f == null || f.wetCount == 0) return true;
        LastUploadVerts = f.meshVertexCount; LastUploadIndices = f.meshIndexCount;
        if (f.meshVertexData == null)
        {
            if (f.prebuilt != null) return true;
            PrecomputeFootprintMesh(f);
            if (f.meshVertexData == null) return true;
        }
        // each step of its own: the buffer allocations (not divisible) each start a call, and a chunk only starts
        // while the deadline is ahead
        bool unbounded = deadline == long.MaxValue;
        if (f.prebuilt == null)
        {
            f.prebuilt = new Mesh { name = "WaterFootprint", hideFlags = HideFlags.DontSave };
            f.prebuilt.SetVertexBufferParams(f.meshVertexCount, kFootprintLayout);
            f.uploadVerts = 0; f.uploadIndices = -1;
            LastUploadPhase = 1;
            if (!unbounded) return false;
        }
        bool didWork = false;
        var m = f.prebuilt;
        while (f.uploadVerts < f.meshVertexCount)
        {
            int n = ChunkFor(deadline, s_ticksPerVertex, f.meshVertexCount - f.uploadVerts, FootprintUploadChunk);
            if (n == 0) return false;
            long c0 = System.Diagnostics.Stopwatch.GetTimestamp();
            m.SetVertexBufferData(f.meshVertexData, f.uploadVerts, f.uploadVerts, n, 0, kQuietUpdate);
            Learn(ref s_ticksPerVertex, System.Diagnostics.Stopwatch.GetTimestamp() - c0, n);
            f.uploadVerts += n;
            didWork = true;
            LastUploadPhase = 2;
        }
        if (f.uploadIndices < 0)
        {
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) return false;
            if (didWork && !unbounded) return false;   // an allocation starts its own frame
            m.SetIndexBufferParams(f.meshIndexCount, IndexFormat.UInt32);
            f.uploadIndices = 0;
            LastUploadPhase = 3;
            if (!unbounded) return false;
        }
        while (f.uploadIndices < f.meshIndexCount)
        {
            int n = ChunkFor(deadline, s_ticksPerIndex, f.meshIndexCount - f.uploadIndices, 3 * FootprintUploadChunk);
            if (n == 0) return false;
            long c0 = System.Diagnostics.Stopwatch.GetTimestamp();
            m.SetIndexBufferData(f.meshIndices, f.uploadIndices, f.uploadIndices, n, kQuietUpdate);
            Learn(ref s_ticksPerIndex, System.Diagnostics.Stopwatch.GetTimestamp() - c0, n);
            f.uploadIndices += n;
            didWork = true;
            LastUploadPhase = 4;
        }
        // the sub-mesh (and the pooled arrays' return) in a frame of its own too
        if (!unbounded && (didWork || System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)) return false;
        LastUploadPhase = 5;
        m.subMeshCount = 1;
        m.SetSubMesh(0, new SubMeshDescriptor(0, f.meshIndexCount, MeshTopology.Triangles)
        {
            bounds = f.meshBounds, firstVertex = 0, vertexCount = f.meshVertexCount,
        }, kQuietUpdate);
        m.bounds = f.meshBounds;
        WaterPools.Vertices.Return(f.meshVertexData); f.meshVertexData = null;
        WaterPools.Ints.Return(f.meshIndices); f.meshIndices = null;
        return true;
    }

    // The upload's first use in a process costs milliseconds of its own whatever the mesh (2026-12-19 lab test: a 4180-
    // vertex step 7 ms, an apply 19 ms): the JIT of the generic SetVertexBufferData / SetIndexBufferData instantiations
    // and of this path, and the first native mesh setup. WaterCaveLakeQueue warms it once when it is made (main thread,
    // before any lake lands), on a 4 x 4 footprint through the same bounded steps Tick takes, so no frame pays it.
    // The learnt per-element costs are kept as they were.
    static bool s_uploadWarm;
    public static void WarmFootprintUpload()
    {
        if (s_uploadWarm) return;
        s_uploadWarm = true;
        double tv = s_ticksPerVertex, ti = s_ticksPerIndex;
        var f = new WaterFootprint
        {
            origin = Vector3.zero, centre = new Vector3(2f, 0f, 2f), tangent = Vector3.right, bitangent = Vector3.forward,
            up = Vector3.up, cellSize = 1f, width = 4, height = 4, wet = new bool[16],
        };
        f.wet[5] = f.wet[6] = f.wet[9] = f.wet[10] = true;
        f.wetCount = 4;
        PrecomputeFootprintMesh(f);
        long far = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency;
        for (int step = 0; step < 16 && !UploadFootprintMeshStep(f, far); step++) { }
        var m = BuildFootprintMesh(f);
        if (m != null) { if (Application.isPlaying) Object.Destroy(m); else Object.DestroyImmediate(m); }
        s_ticksPerVertex = tv; s_ticksPerIndex = ti;
    }

    public static Mesh BuildFootprintMesh(WaterFootprint f)
    {
        if (f == null || f.wet == null || f.wetCount == 0) return new Mesh { name = "WaterFootprint", hideFlags = HideFlags.DontSave };
        if (f.prebuilt == null || f.meshVertexData != null) UploadFootprintMeshStep(f, long.MaxValue);
        var mesh = f.prebuilt;
        f.prebuilt = null;   // the body owns it now; a rebuild (UpdateBody, reset) recomputes from the wet cells
        return mesh;
    }

    // Seamlessly tiling detail normal map: a sum of sine waves with integer wave vectors (so it repeats exactly
    // over the unit square), amplitude falling with frequency. Deterministic for a seed.
    public static Texture2D BuildDetailNormalMap(int size, int seed)
    {
        const int kWaves = 24;
        var rng = new System.Random(seed);
        var kx = new float[kWaves]; var ky = new float[kWaves]; var amp = new float[kWaves]; var phase = new float[kWaves];
        for (int w = 0; w < kWaves; w++)
        {
            int ix, iy;
            do { ix = rng.Next(-12, 13); iy = rng.Next(-12, 13); } while (ix * ix + iy * iy < 4);
            kx[w] = ix; ky[w] = iy;
            amp[w] = 1f / Mathf.Pow(ix * ix + iy * iy, 0.75f);
            phase[w] = (float)(rng.NextDouble() * Mathf.PI * 2f);
        }
        var gx = new float[size * size]; var gy = new float[size * size];
        double sumSq = 0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size, v = (float)y / size, dx = 0f, dy = 0f;
                for (int w = 0; w < kWaves; w++)
                {
                    float c = Mathf.Cos(2f * Mathf.PI * (kx[w] * u + ky[w] * v) + phase[w]) * amp[w];
                    dx += c * kx[w]; dy += c * ky[w];
                }
                int i = y * size + x;
                gx[i] = dx; gy[i] = dy;
                sumSq += dx * dx + dy * dy;
            }
        float norm = 0.6f / Mathf.Max(1e-6f, Mathf.Sqrt((float)(sumSq / (size * size))));   // RMS slope 0.6
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
        {
            name = "WaterDetailNormal (generated)", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear,
            anisoLevel = 4, hideFlags = HideFlags.DontSave,
        };
        var px = new Color32[size * size];
        for (int i = 0; i < px.Length; i++)
        {
            var nrm = new Vector3(-gx[i] * norm, -gy[i] * norm, 1f).normalized;
            px[i] = new Color32((byte)Mathf.RoundToInt((nrm.x * 0.5f + 0.5f) * 255f), (byte)Mathf.RoundToInt((nrm.y * 0.5f + 0.5f) * 255f),
                                (byte)Mathf.RoundToInt((nrm.z * 0.5f + 0.5f) * 255f), 255);
        }
        tex.SetPixels32(px);
        tex.Apply(true, false);
        return tex;
    }
}
