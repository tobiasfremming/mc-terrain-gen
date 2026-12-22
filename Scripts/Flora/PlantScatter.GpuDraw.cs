using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// GPU-driven flora, step 3: the indirect draw. Each frame in LateUpdate (after
// the pool uploads in Update, after the camera has moved, before evictions) the
// GPU cull runs on the game camera (RunGpuCull) and every reachable draw entry is
// drawn with Graphics.RenderMeshIndirect: the bark/rock submesh and the leaf
// submesh of each mesh-LOD bucket, the card of each impostor bucket. The shaders'
// procedural variant (FloraIndirect.hlsl, FloraSetup) loads each instance's
// matrix from _FloraInstances[_FloraVisible[_FloraBucketOffsets[_FloraBucket] + instanceID]].
//
// The CPU RenderMeshInstanced path still runs, for exactly what the GPU path
// cannot take:
//   - plots that are not resident in the pool (full, not measurable yet, lost
//     on a grow without the copy shader): IsGpuResident == false;
//   - species whose materials lack the procedural path (no _FloraIndirect
//     marker property: a custom shader);
//   - everything, when gpuDriven is off, there is no pool or cull shader, no
//     game camera, or in edit mode.
// Gather skips exactly the (plot, species) pairs drawn here, so nothing is drawn
// twice; toggling gpuDriven live switches between the two paths next frame.
//
// Draw cost: one draw per (species, variant, LOD, submesh) entry that can hold an
// instance -- about what the CPU path issued for non-empty batches. Two filters:
//   1. by plot distance: a bucket's LOD slot must be reachable from some resident
//      plot's [dist - reach, dist + reach] (Gather sets _gpuLodMask);
//   2. by the GPU's reach marks, read back asynchronously (FloraGpuCuller): a
//      bucket no live instance can land in while the eye stays within
//      ReachMargin of the readback's eye is skipped. The marks ignore the frustum,
//      so turning never needs an unmarked bucket; they are ignored (everything
//      passing filter 1 draws) whenever they might be stale: eye moved past the
//      margin, layout or thresholds changed, or a plot near enough to matter was
//      uploaded after the readback's cull (per species, _gpuDirtySerial).
//      So no visible instance is ever skipped -- the readback only drops draws.
// Why not commandCount > 1 multi-draws: one RenderMeshIndirect call takes one
// mesh and one material, and each variant/LOD is its own mesh, so no two entries
// can share a call without merging every set's meshes into one buffer first.
//
// Cameras: each list is drawn only for the camera(s) it was culled for
// (RenderParams.camera), so no camera draws another's list.
//   - Main list: culled on the game camera (cullCamera, else Camera.main), drawn
//     for it and, in the Editor, for the last active Scene view
//     (gpuDrawInSceneView), which therefore shows the game camera's list.
//   - Reflection list: when WaterSystem renders a planar reflection it raises
//     ReflectionCameraRendering; a second culler culls with the reflection
//     camera's own frustum (mirrored, oblique near plane at the water) and
//     draws only big species (no fading pebbles/stones, nothing shorter than
//     reflectionMinHeight), without shadows. Frames without a reflection run
//     no second cull.
// Other cameras (capture/video cameras) draw no GPU flora: point cullCamera at
// them or turn gpuDriven off.
//
// Shadows: ONE list serves the main pass and the shadow pass, as on the CPU
// path. With a usable main light the cull volume is not the camera frustum but
// the frustum swept toward the light (FloraShadowVolume; its far plane at the
// farthest species cull seen from the camera, so it holds everything the camera
// can show as well as every caster whose shadow can fall into view), and the list
// draws with ShadowCastingMode.On. A tree just off-screen on the sun side is in
// the list: it costs clipped vertex work in the main pass, never an extra draw.
// Without a usable main light (none, shadows off in the URP asset or on the
// camera, shadow distance 0) the volume is just the camera frustum. Cards never
// cast, as on the CPU path.
//
// No allocation per frame after warm-up: property blocks are per bucket and
// grow only when the culler's layout grows; the species arrays only when the
// table changes.
public partial class PlantScatter
{
    [Tooltip("Draw plants and rocks with the GPU-driven path (GPU cull + Graphics.RenderMeshIndirect) when supported: compute shaders, the GPU instance pool on, a game camera, Play mode. Off, everything takes the CPU RenderMeshInstanced path. Safe to toggle live for an A/B comparison.")]
    public bool gpuDriven = true;

    [Tooltip("Camera whose frustum the GPU cull uses. Empty: Camera.main. Distances and LODs are still measured from the viewer.")]
    public Camera cullCamera;

    [Tooltip("Editor only: also draw the GPU list (the game camera's) in the last active Scene view during Play. Doubles the indirect draw submissions while on, so it is off by default; the Scene view then shows only the CPU-path leftovers during Play.")]
    public bool gpuDrawInSceneView = false;

    [Tooltip("The water's planar reflection draws only species at least this tall (prototype maxHeight x largest scale, metres); fading pebbles and stones are always left out.")]
    [Min(0f)] public float reflectionMinHeight = 1f;

    [Tooltip("Metres of viewer movement the GPU's reach marks cover. While the viewer stays this close to where the last readback was taken, buckets nothing can reach issue no draw; farther, every distance-reachable bucket draws until the next readback (a few frames).")]
    [Min(0.05f)] public float gpuReachMargin = 3f;

    [Tooltip("Log a one-line GPU/CPU breakdown every 10 s while the GPU path is active and some instances still take the CPU path.")]
    public bool logGpuStats = true;

    // Why instances took the CPU path this frame.
    public enum CpuReason { GpuOff, NoMarker, PendingRadius, PoolFull, NotUploaded }

    public struct GpuDrawStats
    {
        public bool active, reachUsable;
        public int gpuDraws, cpuDraws, skippedByReach;
        public int mainDraws, reflectionDraws;
        public bool sweptCull;
        public int cpuInstances, gpuOff, noMarker, pendingRadius, poolFull, notUploaded;
        public override string ToString() =>
            $"GPU flora: {(active ? "on" : "off")}, draws GPU {gpuDraws} (main {mainDraws}, reflection {reflectionDraws}; cull volume {(sweptCull ? "frustum swept to the sun" : "frustum")}) + CPU {cpuDraws} (skipped by reach {skippedByReach}, reach {(reachUsable ? "used" : "stale")}); " +
            $"CPU instances {cpuInstances}: gpuOff {gpuOff}, noMarker {noMarker}, pendingRadius {pendingRadius}, poolFull {poolFull}, notUploaded {notUploaded}";
    }

    GpuDrawStats _gpuStats;
    int _cpuDrawCalls;
    int[] _gpuDirtySerial = new int[0];   // per table species: culler Serial whose reach first includes its latest nearby upload
    float _gpuStatsNextLog;

    // This frame's split between the GPU and CPU paths (complete after LateUpdate).
    public GpuDrawStats GpuStats { get { _gpuStats.cpuDraws = _cpuDrawCalls; _gpuStats.gpuDraws = _gpuDrawCalls; _gpuStats.active = _gpuDrawActive; return _gpuStats; } }

    bool _gpuDrawActive;                                  // this frame: the GPU path draws resident plots
    Camera _gpuCamera;                                    // the camera this frame was culled for
    Camera _gpuSceneCamera;                               // Editor: the Scene view drawing the main list too, or null
    FloraGpuCuller _reflCuller;                           // the planar reflection's own list
    bool[] _reflInclude = new bool[0];                    // per table species: drawn in the reflection
    Entry[] _reflCullerTable;
    MaterialPropertyBlock[] _gpuReflProps = new MaterialPropertyBlock[0];
    bool[] _gpuSpecies = new bool[0];                     // per table species: its materials have the procedural path
    byte[] _gpuLodMask = new byte[0];                     // per table species: LOD slots a resident plot can fill this frame
    bool[] _gpuLodDone = new bool[0];                     // per table species: the mask holds every slot SelectLod knows for it, no plot can add one
    MaterialPropertyBlock[] _gpuProps = new MaterialPropertyBlock[0];   // per bucket
    int _gpuDrawCalls;

    static readonly int kFloraInstances = Shader.PropertyToID("_FloraInstances");
    static readonly int kFloraVisible = Shader.PropertyToID("_FloraVisible");
    static readonly int kFloraBucketOffsets = Shader.PropertyToID("_FloraBucketOffsets");
    static readonly int kFloraBucket = Shader.PropertyToID("_FloraBucket");
    // Marker property of the shaders that carry the procedural path (Plant, Rock, Plant Impostor).
    internal static readonly int kFloraIndirectMarker = Shader.PropertyToID("_FloraIndirect");

    // True when this frame's resident plots were drawn by the GPU path.
    public bool GpuDrivenActive => _gpuDrawActive;
    // Indirect draws issued this frame (also counted in DrawCalls).
    public int GpuDrawCalls => _gpuDrawCalls;

    [Tooltip("The main (sun) light whose shadow casters the GPU cull keeps (the camera frustum swept toward it). Empty: RenderSettings.sun.")]
    public Light shadowLight;

    enum GpuList { Main, Reflection }
    readonly Plane[] _cullPlanes = new Plane[FloraShadowVolume.MaxPlanes];
    bool _gpuSweptCull;   // this frame's main cull used the light-swept volume

    // A material the GPU path can draw: its shader has the procedural variant.
    // Null counts as drawable (the CPU path draws nothing for it either).
    internal static bool SupportsGpuDraw(Material m) => m == null || m.HasProperty(kFloraIndirectMarker);

    void OnEnable() { WaterSystem.ReflectionCameraRendering += OnReflectionCameraRendering; }

    // LateUpdate, after the uploads and before Gather / Draw / evictions.
    void GpuCullForDraw()
    {
        _gpuDrawActive = false;
        _gpuCamera = null;
        _gpuSceneCamera = null;
        _gpuDrawCalls = 0;
        _gpuStats = default;
        _gpuSweptCull = false;
        if (!gpuDriven || _gpuPool == null || !Application.isPlaying) return;
        Camera cam = cullCamera != null ? cullCamera : Camera.main;
        if (cam == null) return;

        int n = _table.Length;
        if (_gpuSpecies.Length != n) { _gpuSpecies = new bool[n]; _gpuLodMask = new byte[n]; _gpuLodDone = new bool[n]; }
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            PlantSpecies sp = _table[i].sp;
            PlantPrototypeSet set = sp != null ? sp.prototypes : null;
            bool ok = set == null
                || (SupportsGpuDraw(set.barkMaterial) && SupportsGpuDraw(set.leafMaterial)
                    && (!set.HasImpostor || SupportsGpuDraw(set.impostorMaterial)));
            _gpuSpecies[i] = ok;
            _gpuLodMask[i] = 0;
            _gpuLodDone[i] = false;
            any |= ok;
        }
        if (!ReferenceEquals(_noMarkerLoggedTable, _table)) { _noMarkerLoggedTable = _table; LogNoMarkerSpecies(); }
        if (!any) return;
        int planes = BuildSweptCullVolume(cam);
        if (!RunGpuCull(cam, _cullPlanes, planes)) return;
        _gpuSweptCull = planes > 0;
        _gpuStats.sweptCull = _gpuSweptCull;
        _gpuCamera = cam;
        _gpuDrawActive = true;
#if UNITY_EDITOR
        if (gpuDrawInSceneView)
        {
            UnityEditor.SceneView sv = UnityEditor.SceneView.lastActiveSceneView;
            Camera svCam = sv != null ? sv.camera : null;
            if (svCam != null && svCam != cam) _gpuSceneCamera = svCam;
        }
#endif
    }

    // Gather: true when the GPU path draws species `si` of this plot (resident,
    // drawable materials). Records which LOD slots the plot can fill, from the
    // plot's pivot-distance range [nearDist, farDist].
    bool GpuTakesPlotSpecies(bool residentPlot, int si, float nearDist, float farDist)
    {
        if (!residentPlot || !_gpuSpecies[si]) return false;
        _gpuLodMask[si] |= (byte)LodSlotsInRange(nearDist, farDist, _cull2[si], _imp2[si], _lod1sq[si], _lod2sq[si], _useLod[si], _hasImpostor[si]);
        _gpuLodDone[si] = _gpuLodMask[si] == ((_useLod[si] ? 7 : 1) | (_hasImpostor[si] ? 1 << kImpostorLod : 0));
        return true;
    }

    // Bit l set: an instance whose pivot is between nearDist and farDist from the
    // eye can land in LOD slot l (SelectLod, which is monotonic in distance).
    // 0 when the whole range is beyond the cull.
    internal static int LodSlotsInRange(float nearDist, float farDist, float cull2, float imp2, float l1, float l2, bool useLod, bool hasImpostor)
    {
        // A centimetre of slack either way: the GPU compares the same squares in float.
        float n = Mathf.Max(0f, nearDist - 0.01f), f = farDist + 0.01f;
        int lo = SelectLod(n * n, cull2, imp2, l1, l2, useLod, hasImpostor);
        if (lo < 0) return 0;
        int hi = SelectLod(f * f, cull2, imp2, l1, l2, useLod, hasImpostor);
        if (hi < 0) hi = hasImpostor ? kImpostorLod : useLod ? 2 : 0;
        int mask = 0;
        for (int l = lo; l <= hi; l++)
        {
            // SelectLod never picks mesh LOD 1/2 without useLod, nor the card without an impostor.
            if ((l == 1 || l == 2) && !useLod) continue;
            if (l == kImpostorLod && !hasImpostor) continue;
            mask |= 1 << l;
        }
        return mask;
    }

    // _gpuPool.IsResident(its key), without the lookup.
    bool GpuResidentPlot(Plot plot) => _gpuDrawActive && plot.gpuEpoch == _gpuPool.Epoch;

    Light _fallbackSun;
    bool _fallbackSunLogged;
    float _fallbackSunNextSearch;

    // shadowLight, else RenderSettings.sun, else (as URP picks its main light) the
    // brightest active directional light -- searched at most once a second while
    // none is cached, and logged once.
    Light MainLight()
    {
        if (shadowLight != null) return shadowLight;
        if (RenderSettings.sun != null) return RenderSettings.sun;
        if (_fallbackSun != null && _fallbackSun.isActiveAndEnabled && _fallbackSun.type == LightType.Directional) return _fallbackSun;
        if (Time.realtimeSinceStartup < _fallbackSunNextSearch) return null;
        _fallbackSunNextSearch = Time.realtimeSinceStartup + 1f;
        _fallbackSun = null;
        foreach (Light l in FindObjectsByType<Light>(FindObjectsSortMode.None))   // allocates; only while no sun is set
            if (l.isActiveAndEnabled && l.type == LightType.Directional && (_fallbackSun == null || l.intensity > _fallbackSun.intensity))
                _fallbackSun = l;
        if (_fallbackSun != null && !_fallbackSunLogged)
        {
            _fallbackSunLogged = true;
            Debug.Log($"[PlantScatter] RenderSettings.sun is not set; the GPU flora cull sweeps toward the brightest directional light '{_fallbackSun.name}'. Set PlantScatter.shadowLight or the Lighting window's Sun Source to choose.");
        }
        return _fallbackSun;
    }

    // The main cull volume when the main light casts: the camera frustum swept
    // toward the light, far plane at the farthest species cull as seen from the
    // camera (so it contains everything the camera frustum would keep, plus the
    // off-screen casters). 0: no usable light or shadows off -- cull the frustum.
    int BuildSweptCullVolume(Camera cam)
    {
        Light sun = MainLight();
        if (sun == null || !sun.isActiveAndEnabled || sun.type != LightType.Directional || sun.shadows == LightShadows.None) return 0;
        if (cam.TryGetComponent(out UniversalAdditionalCameraData camData) && !camData.renderShadows) return 0;
        RenderPipelineAsset rpa = QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline : GraphicsSettings.defaultRenderPipeline;
        float shadowDistance = QualitySettings.shadowDistance;
        if (rpa is UniversalRenderPipelineAsset urp)
        {
            if (!urp.supportsMainLightShadows) return 0;
            shadowDistance = urp.shadowDistance;
        }
        if (!(shadowDistance > 0f)) return 0;

        // Instances are culled by distance from the viewer; seen from the camera
        // they are at most that far plus the camera-viewer offset.
        float far = Mathf.Min(cam.farClipPlane, _maxCull + (cam.transform.position - _viewerPos).magnitude + 1f);
        return FloraShadowVolume.Build(cam, far, -sun.transform.forward, _cullPlanes);
    }

    // LateUpdate, after Draw(): the one list for the game camera's main and shadow
    // passes (and the Scene view).
    void DrawGpu()
    {
        if (_gpuDrawActive) DrawGpuList(_gpuCuller, ref _gpuProps, null, _gpuCamera, _gpuSceneCamera, GpuList.Main);
        if (logGpuStats && _gpuDrawActive && _gpuStats.cpuInstances > 0 && Time.realtimeSinceStartup >= _gpuStatsNextLog)
        {
            _gpuStatsNextLog = Time.realtimeSinceStartup + 10f;
            Debug.Log("[PlantScatter] " + GpuStats);   // allocates, once per 10 s at most
        }
    }

    Entry[] _noMarkerLoggedTable;

    // Once per species table: which species stay on the CPU path because a material's
    // shader has no procedural path, and which shader that is.
    void LogNoMarkerSpecies()
    {
        System.Text.StringBuilder sb = null;
        for (int i = 0; i < _table.Length; i++)
        {
            if (_gpuSpecies[i]) continue;
            PlantSpecies sp = _table[i].sp;
            PlantPrototypeSet set = sp.prototypes;
            sb ??= new System.Text.StringBuilder("[PlantScatter] CPU path (material shader lacks _FloraIndirect):");
            sb.Append(' ').Append(sp.label).Append(" [set ").Append(set.name);
            AppendMat(sb, "bark", set.barkMaterial);
            AppendMat(sb, "leaf", set.leafMaterial);
            if (set.HasImpostor) AppendMat(sb, "card", set.impostorMaterial);
            sb.Append(']');
        }
        if (sb != null) Debug.LogWarning(sb.Append(". Rebake the set, or run Marching Cubes/Flora/Upgrade Plant Materials.").ToString());
    }

    static void AppendMat(System.Text.StringBuilder sb, string slot, Material m)
    {
        if (SupportsGpuDraw(m)) return;
        sb.Append(", ").Append(slot).Append(" '").Append(m.name).Append("' uses '").Append(m.shader != null ? m.shader.name : "none").Append('\'');
    }

    // Gather: `count` instances of species si in plot `key` were batched for the CPU path.
    void GpuNoteCpuLeftover(long key, bool residentPlot, int si, int count)
    {
        _gpuStats.cpuInstances += count;
        if (!_gpuDrawActive) _gpuStats.gpuOff += count;
        else if (residentPlot) _gpuStats.noMarker += count;   // resident, but the species' materials lack the path
        else if (_gpuRetry.Contains(key)) _gpuStats.pendingRadius += count;
        else if (_gpuRefused.Contains(key)) _gpuStats.poolFull += count;
        else _gpuStats.notUploaded += count;
    }

    // GpuUpload succeeded: the reach readbacks taken before the next cull do not
    // know this plot. Species with instances in it that could be drawn from here
    // (near enough, margin included) draw without the reach filter until a
    // readback from a later cull arrives. Plots at the region's rim are beyond
    // every cull and mark nothing.
    void GpuMarkUploaded(Plot plot)
    {
        int n = _table.Length;
        int[] runs = plot.runStart;
        if (runs == null || runs.Length != n + 1) return;
        if (_gpuDirtySerial.Length != n) _gpuDirtySerial = new int[n];   // table changes only
        int next = (_gpuCuller != null ? _gpuCuller.Serial : 0) + 1;
        float near = (plot.centre - _viewerPos).magnitude - plot.reach - gpuReachMargin;
        for (int si = 0; si < n; si++)
        {
            if (runs[si] == runs[si + 1]) continue;
            if (si < _cull.Length && near > _cull[si]) continue;
            _gpuDirtySerial[si] = next;
        }
    }

    // WaterSystem, just before it renders the planar reflection (its LateUpdate at
    // order 10000, after this scatter's LateUpdate): cull and draw the reflection's
    // own list. Same pool state as the main cull -- no upload has happened since,
    // and the evictions only zeroed counts of plots outside the region.
    void OnReflectionCameraRendering(Camera reflCam)
    {
        if (!_gpuDrawActive || reflCam == null || _gpuPool == null || _gpuCuller == null) return;
        if (_reflCuller == null) _reflCuller = new FloraGpuCuller();
        if (!_reflCuller.IsSupported) return;

        int n = _table.Length;
        if (!ReferenceEquals(_reflCullerTable, _table))
        {
            // Allocates only when the species table is rebuilt; the main culler's species array is current.
            _reflCullerTable = _table;
            _reflInclude = new bool[n];
            _reflCuller.SetSpecies(_gpuCullerSpecies);
            _reflCuller.SetSpeciesFilter(_reflInclude);
        }
        // Re-read every time: heights, scales and sets are live-tunable.
        bool any = false;
        for (int i = 0; i < n; i++) any |= _reflInclude[i] = _gpuSpecies[i] && ReflectsInWater(_table[i].sp, reflectionMinHeight);
        if (!any) return;

        _reflCuller.ReadbackReach = false;   // its buckets are the main culler's; the main reach marks serve both
        if (!_reflCuller.Cull(_gpuPool, reflCam, _viewerPos)) return;
        DrawGpuList(_reflCuller, ref _gpuReflProps, _reflInclude, reflCam, null, GpuList.Reflection);
    }

    // Big enough to be worth reflecting: no fading pebbles/stones, at least minHeight tall at its largest scale.
    internal static bool ReflectsInWater(PlantSpecies sp, float minHeight)
    {
        PlantPrototypeSet set = sp != null ? sp.prototypes : null;
        if (set == null || set.FadeEnd > 0f) return false;
        return set.maxHeight * Mathf.Max(sp.scaleRange.x, sp.scaleRange.y) >= minHeight;
    }

    // One RenderMeshIndirect per drawable entry of culler c, for camA (and camB when set).
    // Main: meshes cast (one list feeds the main and the shadow pass). Reflection:
    // no shadows (its camera renders no shadow maps).
    void DrawGpuList(FloraGpuCuller c, ref MaterialPropertyBlock[] propsArr, bool[] include, Camera camA, Camera camB, GpuList list)
    {
        GraphicsBuffer instances = _gpuPool != null ? _gpuPool.Instances : null;
        if (c == null || instances == null || c.Args == null || c.Visible == null || camA == null) return;
        if (propsArr.Length < c.BucketCount) System.Array.Resize(ref propsArr, c.BucketCount);

        // The main culler's reach marks (same species table, so the same bucket layout).
        FloraGpuCuller rc = _gpuCuller;
        bool reach = rc != null && rc.BucketCount == c.BucketCount && rc.ReachUsable(_viewerPos);
        int reachSerial = reach ? rc.ReachSerial : 0;
        _gpuStats.reachUsable |= reach;

        for (int s = 0; s < _table.Length && s < c.SpeciesCount; s++)
        {
            int lodMask = _gpuLodMask[s];
            if (!_gpuSpecies[s] || lodMask == 0) continue;
            if (include != null && (s >= include.Length || !include[s])) continue;
            PlantSpecies sp = _table[s].sp;
            PlantPrototypeSet set = sp != null ? sp.prototypes : null;
            if (set == null || set.variants == null) continue;

            bool reachSure = reach && (s >= _gpuDirtySerial.Length || _gpuDirtySerial[s] <= reachSerial);

            // Pebbles and stones: their dither fade, as the CPU bark draw.
            float fadeEnd = set.FadeEnd > 0f ? sp.cullDistance : 0f;

            int vc = set.variants.Length;
            for (int v = 0; v < vc; v++)
            {
                PlantVariant pv = set.variants[v];
                if (pv == null) continue;
                for (int lod = 0; lod < kLodSlots; lod++)
                {
                    if ((lodMask & (1 << lod)) == 0) continue;
                    int bucket = c.BucketIndex(s, v, lod);
                    if (bucket < 0) continue;
                    int e = bucket * FloraGpuCuller.SubmeshesPerBucket;
                    if (!c.EntryHasMesh(e) && !c.EntryHasMesh(e + 1)) continue;
                    if (reachSure && !rc.BucketReachable(bucket)) { _gpuStats.skippedByReach++; continue; }
                    MaterialPropertyBlock props = BucketProps(propsArr, bucket, instances, c, fadeEnd);

                    if (lod == kImpostorLod)
                    {
                        // One quad, no shadows (as the CPU path).
                        DrawIndirect(pv.impostor, set.impostorMaterial, c, e, props, true, list, camA, camB);
                        continue;
                    }
                    Mesh mesh = pv.Lod(lod);
                    DrawIndirect(mesh, set.barkMaterial, c, e, props, false, list, camA, camB);
                    DrawIndirect(mesh, set.leafMaterial, c, e + 1, props, false, list, camA, camB);
                }
            }
        }
    }

    // Every buffer is bound on every draw: the pool's Instances, the culler's
    // Visible and BucketOffsets can all be reallocated between frames.
    MaterialPropertyBlock BucketProps(MaterialPropertyBlock[] propsArr, int bucket, GraphicsBuffer instances, FloraGpuCuller c, float fadeEnd)
    {
        MaterialPropertyBlock p = propsArr[bucket];
        if (p == null) propsArr[bucket] = p = new MaterialPropertyBlock();
        p.SetBuffer(kFloraInstances, instances);
        p.SetBuffer(kFloraVisible, c.Visible);
        p.SetBuffer(kFloraBucketOffsets, c.BucketOffsets);
        p.SetInteger(kFloraBucket, bucket);
        // As the CPU path's bark draw: the fade end (0 = none) and the viewer it is measured from.
        p.SetFloat(kFadeEndId, fadeEnd);
        p.SetVector(kFadeEyeId, _viewerPos);
        return p;
    }

    // As the CPU path: meshes cast and receive, cards do neither. The reflection
    // list never casts (its camera renders no shadow maps).
    void DrawIndirect(Mesh mesh, Material mat, FloraGpuCuller c, int entry, MaterialPropertyBlock props, bool card, GpuList list, Camera camA, Camera camB)
    {
        if (mesh == null || mat == null || !c.EntryHasMesh(entry)) return;
        var rp = new RenderParams(mat)
        {
            worldBounds = _drawBounds,
            shadowCastingMode = card || list == GpuList.Reflection ? ShadowCastingMode.Off : ShadowCastingMode.On,
            receiveShadows = !card,
            matProps = props,
            camera = camA,
        };
        // startCommand = entry: the args hold one IndirectDrawIndexedArgs per entry,
        // with this submesh's index range and the bucket's visible count.
        Graphics.RenderMeshIndirect(rp, mesh, c.Args, 1, entry);
        CountGpuDraw(list);
        if (camB == null) return;
        rp.camera = camB;
        Graphics.RenderMeshIndirect(rp, mesh, c.Args, 1, entry);
        CountGpuDraw(list);
    }

    void CountGpuDraw(GpuList list)
    {
        _drawCalls++;
        _gpuDrawCalls++;
        if (list == GpuList.Reflection) _gpuStats.reflectionDraws++;
        else _gpuStats.mainDraws++;
    }
}
