using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// The water plants, drawn the way GrassSystem draws the grass: a compute scatters 32-byte records once (or the records are
// set from code, for what sits on rocks or floats), then per frame a compute thins, culls (frustum, last frame's Hi-Z) and
// sorts them into three levels of detail and a shadow bin, a second one works out how the water has each plant that is left
// (Pose, once the water has moved: SeaLight), and each bin is one indirect draw of the kind's mesh (WaterPlantMeshes). A sibling of GrassSystem and not a layer of it: Grass.shader is built on the wind and on blades, and
// its variants stay byte for byte as they are. How the water moves them: SeaSurge. A stand further away than its plants are drawn costs nothing.
public sealed class WaterPlantSystem : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Plant { public Vector3 pos; public float height; public uint up, yawSize, seed, pad; }
    const int kStride = 32, kBins = 4, kArgs = kBins * 5, kWords = kArgs + 4;

    // What CSScatter needs of the ground: heights on a grid (row-major, x fastest).
    public sealed class Ground
    {
        public Vector2 min; public float spacing; public int width, height; public float[] y;
        internal GraphicsBuffer buffer;
    }

    // One kind in one stand.
    public sealed class Bed
    {
        public string label;
        public GpuFloraLayout.WaterKind kind;
        public WaterPlantSettings.Kind look;
        public int variant;                  // which of the kind's meshes (WaterPlantMeshes.Variants)
        public Bounds bounds;
        public float level;                  // the water's flat level over it
        public int capacity, drawn;          // drawn: only counted while countDrawn is on
        public bool visible;                 // dispatched this frame
        internal float near, far;            // from the eye to its box (m)
        internal GraphicsBuffer plants, count, visibleIds, counters, args, pose;
        internal readonly MaterialPropertyBlock[] props = new MaterialPropertyBlock[kBins];
        internal bool counting;
    }

    sealed class Mesh3 { public GraphicsBuffer verts, indices; public readonly int[] first = new int[WaterPlantMeshes.Lods], count = new int[WaterPlantMeshes.Lods]; public int vertices, words; public Vector4 how; public readonly Vector4[] strands = new Vector4[WaterPlantMeshes.MostStrands], across = new Vector4[WaterPlantMeshes.MostStrands], foot = new Vector4[3 * WaterPlantMeshes.StemNodes]; }

    static readonly int ID_Plants = Shader.PropertyToID("_Plants"), ID_PlantsIn = Shader.PropertyToID("_PlantsIn"), ID_Count = Shader.PropertyToID("_Count"), ID_CountIn = Shader.PropertyToID("_CountIn"),
        ID_Visible = Shader.PropertyToID("_Visible"), ID_Counters = Shader.PropertyToID("_Counters"), ID_Heights = Shader.PropertyToID("_Heights"), ID_HeightRect = Shader.PropertyToID("_HeightRect"),
        ID_HeightSize = Shader.PropertyToID("_HeightSize"), ID_Grid = Shader.PropertyToID("_Grid"), ID_Scatter = Shader.PropertyToID("_Scatter"), ID_Stand = Shader.PropertyToID("_Stand"),
        ID_Depths = Shader.PropertyToID("_Depths"), ID_Patches = Shader.PropertyToID("_Patches"), ID_Stalk = Shader.PropertyToID("_Stalk"), ID_Capacity = Shader.PropertyToID("_Capacity"), ID_Salt = Shader.PropertyToID("_Salt"),
        ID_Pose = Shader.PropertyToID("_Pose"), ID_PoseOut = Shader.PropertyToID("_PoseOut"), ID_PoseHow = Shader.PropertyToID("_PoseHow"), ID_Shown = Shader.PropertyToID("_Shown"), ID_ShownCount = Shader.PropertyToID("_ShownCount"),
        ID_Strands = Shader.PropertyToID("_Strands"), ID_Across = Shader.PropertyToID("_StrandAcross"), ID_Foot = Shader.PropertyToID("_StrandFoot"), ID_Sway = Shader.PropertyToID("_Sway"), ID_Shape = Shader.PropertyToID("_Shape"),
        ID_BinIndex = Shader.PropertyToID("_BinIndex"), ID_Eye = Shader.PropertyToID("_Eye"), ID_Planes = Shader.PropertyToID("_Planes"), ID_Lod = Shader.PropertyToID("_Lod"), ID_Fade = Shader.PropertyToID("_Fade"),
        ID_LightDir = Shader.PropertyToID("_LightDir"), ID_HiZ = Shader.PropertyToID("_GrassHiZ"), ID_HiZSize = Shader.PropertyToID("_GrassHiZSize"), ID_HiZMips = Shader.PropertyToID("_GrassHiZMips"),
        ID_Bend = Shader.PropertyToID("_Bend"), ID_HiZParams = Shader.PropertyToID("_GrassHiZParams"), ID_HiZFwd = Shader.PropertyToID("_GrassHiZCamFwd"), ID_HiZViewProj = Shader.PropertyToID("_GrassHiZViewProj"), ID_MainLight = Shader.PropertyToID("_MainLightPosition");

    readonly WaterPlantSettings _settings;
    readonly ComputeShader _cs;
    readonly Material _material;
    readonly int _kScatter, _kClear, _kCull, _kPose;
    readonly Mesh3[] _meshes = new Mesh3[GpuFloraLayout.WaterKindCount * WaterPlantMeshes.MostVariants];
    readonly List<Bed> _beds = new();
    readonly CommandBuffer _cmd = new() { name = "Water plants" };
    readonly Plane[] _planes = new Plane[6];
    readonly Vector4[] _planeV = new Vector4[6], _bins = new Vector4[kBins];
    Ground _ground;
    bool _disposed;

    public bool occlusionEnabled = true, countDrawn;
    public IReadOnlyList<Bed> Beds => _beds;
    public Material Material => _material;               // GemsWater.FillGround puts its light into it
    public bool InSight { get; private set; }            // any stand drawn this frame

    static bool Floats(GpuFloraLayout.WaterKind k) => k == GpuFloraLayout.WaterKind.LilyPad || k == GpuFloraLayout.WaterKind.LilyFlower || k == GpuFloraLayout.WaterKind.GiantPad;
    // How far a plant of this kind gets to a side past its own size x reach (m), 'height' tall (0: a low plant, which bends within its own length). As CSCull.
    public static float Swing(WaterPlantSettings.Kind k, bool floats, float height) =>
        floats ? 0.3f : (height > 0f ? 0.35f * height + 1f : 0f) + (k.sway > 0f ? 0.15f * k.size.y : 0f);

    public static bool Supported(WaterPlantSettings s) => s != null && s.compute != null && s.shader != null && SystemInfo.supportsComputeShaders;

    public WaterPlantSystem(WaterPlantSettings settings, Ground ground)
    {
        _settings = settings;
        _cs = UnityEngine.Object.Instantiate(settings.compute);
        _material = new Material(settings.shader) { hideFlags = HideFlags.HideAndDontSave };
        _kScatter = _cs.FindKernel("CSScatter"); _kClear = _cs.FindKernel("CSClear"); _kCull = _cs.FindKernel("CSCull"); _kPose = _cs.FindKernel("CSPose");
        _ground = ground;
        _ground.buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, ground.y.Length, 4);
        _ground.buffer.SetData(ground.y);
    }

    Mesh3 MeshOf(GpuFloraLayout.WaterKind kind, int variant)
    {
        ref var m = ref _meshes[(int)kind * WaterPlantMeshes.MostVariants + variant];
        if (m != null) return m;
        m = new Mesh3();
        var v = new List<WaterPlantMeshes.Vertex>();
        var t = new List<int>();
        var lods = new WaterPlantMeshes.Shape[WaterPlantMeshes.Lods];
        for (int l = 0; l < WaterPlantMeshes.Lods; l++)
        {
            var s = lods[l] = WaterPlantMeshes.Build(kind, l, variant);
            m.first[l] = t.Count; m.count[l] = s.t.Count;
            int b = v.Count;
            foreach (int i in s.t) t.Add(b + i);
            v.AddRange(s.v);
        }
        m.vertices = v.Count;
        var strands = WaterPlantMeshes.Strands(kind, lods);
        for (int i = 0; i < strands.Length; i++)
        {
            var s = strands[i];
            m.strands[i] = new Vector4(s.axis.x, s.axis.y, s.axis.z, s.off != null ? s.top : s.longest);
            m.across[i] = s.across;
            for (int k = 0; s.off != null && k < s.off.Length; k++) m.foot[i * WaterPlantMeshes.StemNodes + k] = s.off[k];
        }
        bool stems = strands.Length > 0 && strands[0].off != null;
        int nodes = stems ? WaterPlantMeshes.StemNodes : WaterPlantMeshes.FrondNodes;
        m.words = 3 + strands.Length * (1 + nodes);
        m.how = new Vector4(strands.Length, strands.Length == 0 ? 0f : stems ? 1f : 2f, m.words, nodes);
        m.verts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, v.Count, WaterPlantMeshes.Stride);
        m.verts.SetData(v);
        m.indices = new GraphicsBuffer(GraphicsBuffer.Target.Index, t.Count, 4);
        m.indices.SetData(t);
        return m;
    }

    Bed NewBed(string label, GpuFloraLayout.WaterKind kind, int capacity, Bounds bounds, float level, int variant)
    {
        var b = new Bed { label = label, kind = kind, variant = variant, look = _settings.Of(kind), capacity = Mathf.Max(1, capacity), bounds = bounds, level = level };
        b.plants = new GraphicsBuffer(GraphicsBuffer.Target.Structured, b.capacity, kStride);
        b.count = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
        b.visibleIds = new GraphicsBuffer(GraphicsBuffer.Target.Structured, b.capacity * (kBins + 1), 4);
        b.counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, kWords, 4);
        b.args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, kWords, 4);
        b.args.SetData(new uint[kWords]);
        var mesh = MeshOf(kind, variant);
        b.pose = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2 * b.capacity * mesh.words, 16);
        for (int k = 0; k < kBins; k++)
        {
            var p = b.props[k] = new MaterialPropertyBlock();
            p.SetBuffer("_Plants", b.plants);
            p.SetBuffer("_Verts", mesh.verts);
            p.SetBuffer("_Visible", b.visibleIds);
            p.SetInteger("_VisibleBase", k * b.capacity);
            p.SetBuffer(ID_Pose, b.pose);
            p.SetVector(ID_PoseHow, mesh.how);
            Look(p, b, k);
        }
        _beds.Add(b);
        return b;
    }

    static Vector4 Sway(WaterPlantSettings.Kind k) => new(k.sway, Mathf.Max(0.01f, k.swayHeight), k.lag, k.flutter);
    static Vector4 Shape(Bed b, int bin) => new(Floats(b.kind) ? 1f : 0f, b.level, bin == 2 ? 3f : 6f, b.look.rootShade);     // far away a leaf is walked in fewer steps

    static void Look(MaterialPropertyBlock p, Bed b, int bin)
    {
        var k = b.look;
        p.SetVector(ID_Sway, Sway(k));
        p.SetVector(ID_Shape, Shape(b, bin));
        p.SetVector("_Look", new Vector4(k.tipShare, k.translucency, k.gloss, k.grainScale));
        p.SetVector("_Look2", new Vector4(k.grain, k.pick ? 1f : 0f, k.midrib, 0f));
        var c = new Vector4[4];
        for (int i = 0; i < 4; i++) c[i] = k.colors != null && k.colors.Length > 0 ? k.colors[i % k.colors.Length].linear : Color.white;
        p.SetVectorArray("_Palette", c);
        p.SetVector("_TipColor", k.tip.linear);
        p.SetVector("_StemColor", k.stem.linear);
    }

    // A stand on the ground, scattered on the GPU now. Of a kind with several meshes this is the share of one of them.
    public Bed AddScatter(in GpuFloraLayout.WaterStand s, GpuFloraLayout.WaterKind kind, float level, int salt, int variant = 0)
    {
        int variants = WaterPlantMeshes.Variants(kind);
        var k = _settings.Of(kind);
        float cell = Mathf.Max(0.05f, k.spacing);
        int x0 = Mathf.FloorToInt((s.centre.x - s.halfX) / cell), z0 = Mathf.FloorToInt((s.centre.y - s.halfZ) / cell);
        int nx = Mathf.CeilToInt((s.centre.x + s.halfX) / cell) - x0, nz = Mathf.CeilToInt((s.centre.y + s.halfZ) / cell) - z0;
        float top = level + 1f, low = level - s.depthMax - 0.5f;
        var bounds = new Bounds();
        bounds.SetMinMax(new Vector3(s.centre.x - s.halfX, low, s.centre.y - s.halfZ), new Vector3(s.centre.x + s.halfX, top, s.centre.y + s.halfZ));
        bounds.Expand(new Vector3(2f, 0f, 2f) * (k.size.y * k.reach + Swing(k, false, k.toSurface ? s.depthMax : k.stalk.y)));
        // the cells inside the ellipse: never more plants than that
        var b = NewBed(s.name, kind, Mathf.CeilToInt(nx * nz * 0.7854f * (variants > 1 ? 1.25f / variants : 1.06f)) + 64, bounds, level, variant);
        _cmd.Clear();
        _cmd.SetBufferData(b.count, new uint[1]);
        _cmd.SetComputeBufferParam(_cs, _kScatter, ID_Plants, b.plants);
        _cmd.SetComputeBufferParam(_cs, _kScatter, ID_Count, b.count);
        _cmd.SetComputeBufferParam(_cs, _kScatter, ID_Heights, _ground.buffer);
        _cmd.SetComputeVectorParam(_cs, ID_HeightRect, new Vector4(_ground.min.x, _ground.min.y, _ground.spacing, 0f));
        _cmd.SetComputeIntParams(_cs, ID_HeightSize, _ground.width, _ground.height, 0, 0);
        _cmd.SetComputeIntParams(_cs, ID_Grid, x0, z0, nx, nz);
        _cmd.SetComputeVectorParam(_cs, ID_Scatter, new Vector4(cell, k.size.x, k.size.y, k.lean));
        _cmd.SetComputeVectorParam(_cs, ID_Stand, new Vector4(s.centre.x, s.centre.y, s.halfX, s.halfZ));
        _cmd.SetComputeVectorParam(_cs, ID_Depths, new Vector4(s.depthMin, s.depthMax, level, k.toSurface ? 1f : k.stalk.y > 0f ? 2f : 0f));
        _cmd.SetComputeVectorParam(_cs, ID_Stalk, new Vector4(k.stalk.x, k.stalk.y, variant, variants));
        // value noise lies mostly in 0.25 .. 0.75: the threshold that leaves patchShare of the ground to the patches
        float cut = Mathf.Lerp(0.72f, 0.28f, k.patchShare);
        _cmd.SetComputeVectorParam(_cs, ID_Patches, new Vector4(1f / Mathf.Max(0.2f, k.patchSize), cut - 0.07f, cut + 0.07f, k.between));
        _cmd.SetComputeIntParam(_cs, ID_Capacity, b.capacity);
        _cmd.SetComputeIntParam(_cs, ID_Salt, salt);
        _cmd.DispatchCompute(_cs, _kScatter, (nx + 7) / 8, (nz + 7) / 8, 1);
        Graphics.ExecuteCommandBuffer(_cmd);
        return b;
    }

    // Plants placed by code (on rocks, on the pond's surface).
    public Bed AddPlaced(string label, GpuFloraLayout.WaterKind kind, List<Plant> plants, float level, int variant = 0)
    {
        if (plants.Count == 0) return null;
        var k = _settings.Of(kind);
        var bounds = new Bounds(plants[0].pos, Vector3.zero);
        foreach (var p in plants) bounds.Encapsulate(p.pos);
        bounds.Expand(2f * (k.size.y * k.reach + Swing(k, Floats(kind), 0f)) + 0.2f);
        var b = NewBed(label, kind, plants.Count, bounds, level, variant);
        b.plants.SetData(plants);
        b.count.SetData(new[] { (uint)plants.Count });
        return b;
    }

    public static Plant Make(Vector3 pos, Vector3 up, float yaw01, float size, float height, uint seed) => new()
    {
        pos = pos, height = height, up = Oct(up), seed = seed,
        yawSize = (uint)Mathf.Clamp(Mathf.RoundToInt(yaw01 * 65535f), 0, 65535) | (uint)Mathf.RoundToInt(Mathf.Clamp01(size / 4f) * 65535f) << 16,
    };

    static uint Oct(Vector3 n)
    {
        n /= Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z);
        float x = n.x, z = n.z;
        if (n.y < 0f) { x = (1f - Mathf.Abs(n.z)) * (n.x >= 0f ? 1f : -1f); z = (1f - Mathf.Abs(n.x)) * (n.z >= 0f ? 1f : -1f); }
        return (uint)Mathf.RoundToInt(Mathf.Clamp01(x * 0.5f + 0.5f) * 65535f) | (uint)Mathf.RoundToInt(Mathf.Clamp01(z * 0.5f + 0.5f) * 65535f) << 16;
    }

    public void Render(Camera cam)
    {
        InSight = false;
        if (_disposed || cam == null || _beds.Count == 0) return;
        Vector3 eye = PlantCullFreeze.CullEye(cam, cam.transform.position);
        PlantCullFreeze.CullPlanes(cam, _planes);
        bool any = false;
        foreach (var b in _beds)
        {
            // near enough for its plants, and in view or close enough to throw a shadow into it
            float d = Mathf.Sqrt(b.bounds.SqrDistance(eye));
            Vector3 off = eye - b.bounds.center; off = new Vector3(Mathf.Abs(off.x), Mathf.Abs(off.y), Mathf.Abs(off.z)) + b.bounds.extents;
            b.near = d; b.far = off.magnitude;
            b.visible = d < b.look.fadeEnd && (d < b.look.shadowTo || GeometryUtility.TestPlanesAABB(_planes, b.bounds));
            any |= b.visible;
            if (!b.visible) b.drawn = 0;
        }
        InSight = any;
        if (!any) return;

        for (int i = 0; i < 6; i++) _planeV[i] = new Vector4(_planes[i].normal.x, _planes[i].normal.y, _planes[i].normal.z, _planes[i].distance);
        Vector4 sun = Shader.GetGlobalVector(ID_MainLight);      // last frame's; toward the sun
        var light = new Vector3(-sun.x, -sun.y, -sun.z);
        if (light.sqrMagnitude < 0.01f || light.y > -0.05f) light = new Vector3(0.3f, -0.9f, 0.3f);
        light.Normalize();

        _cmd.Clear();
        GrassHiZFeature.Pyramid hiz = null;
        bool hidden = occlusionEnabled && GrassHiZFeature.TryGet(cam, out hiz);
        _cmd.SetComputeTextureParam(_cs, _kCull, ID_HiZ, hidden ? (Texture)hiz.atlas : Texture2D.whiteTexture);
        _cmd.SetComputeVectorParam(_cs, ID_HiZSize, hidden ? new Vector4(hiz.depthWidth * 0.5f, hiz.depthHeight * 0.5f, hiz.mipCount, 1f) : Vector4.zero);
        if (hidden)
        {
            _cmd.SetComputeMatrixParam(_cs, ID_HiZViewProj, hiz.viewProj);
            _cmd.SetComputeVectorArrayParam(_cs, ID_HiZMips, hiz.mips);
            _cmd.SetComputeVectorParam(_cs, ID_HiZParams, new Vector4(hiz.reversedZ ? 1f : 0f, 0.15f, hiz.flipY ? 1f : 0f, 0f));
            _cmd.SetComputeVectorParam(_cs, ID_HiZFwd, hiz.camForward);
        }
        _cmd.SetComputeVectorParam(_cs, ID_Eye, new Vector4(eye.x, eye.y, eye.z, hidden ? 1f : 0f));
        _cmd.SetComputeVectorArrayParam(_cs, ID_Planes, _planeV);
        _cmd.SetComputeVectorParam(_cs, ID_LightDir, light);
        foreach (var b in _beds)
        {
            if (!b.visible) continue;
            var k = b.look;
            var m = MeshOf(b.kind, b.variant);
            for (int l = 0; l < 3; l++) _bins[l] = new Vector4(m.count[l], m.first[l], 0f, 0f);
            _bins[3] = k.shadowTo > 0f ? new Vector4(m.count[1], m.first[1], 0f, 0f) : Vector4.zero;    // shadows from the middle mesh
            _cmd.SetComputeVectorArrayParam(_cs, ID_BinIndex, _bins);
            _cmd.SetComputeVectorParam(_cs, ID_Lod, new Vector4(k.fullTo, k.middleTo, k.shadowTo, 0f));
            _cmd.SetComputeVectorParam(_cs, ID_Fade, new Vector4(k.thinFrom, k.fadeEnd, k.keepFar, k.reach));
            _cmd.SetComputeVectorParam(_cs, ID_Bend, new Vector4(Floats(b.kind) ? 1f : 0f, k.sway > 0f ? 1f : 0f, b.level, 0f));
            _cmd.SetComputeIntParam(_cs, ID_Capacity, b.capacity);
            _cmd.SetComputeBufferParam(_cs, _kClear, ID_Counters, b.counters);
            _cmd.DispatchCompute(_cs, _kClear, 1, 1, 1);
            _cmd.SetComputeBufferParam(_cs, _kCull, ID_PlantsIn, b.plants);
            _cmd.SetComputeBufferParam(_cs, _kCull, ID_CountIn, b.count);
            _cmd.SetComputeBufferParam(_cs, _kCull, ID_Visible, b.visibleIds);
            _cmd.SetComputeBufferParam(_cs, _kCull, ID_Counters, b.counters);
            _cmd.DispatchCompute(_cs, _kCull, (b.capacity + 63) / 64, 1, 1);
            _cmd.CopyBuffer(b.counters, b.args);
        }
        Graphics.ExecuteCommandBuffer(_cmd);

        var rp = new RenderParams(_material) { camera = cam, receiveShadows = true, motionVectorMode = MotionVectorGenerationMode.Object, layer = 0 };
        foreach (var b in _beds)
        {
            if (!b.visible) continue;
            var m = MeshOf(b.kind, b.variant);
            rp.worldBounds = b.bounds;
            for (int k = 0; k < kBins; k++)
            {
                // CSCull's own limits, its +-12 % and a little more: a level none of its plants can be in is not drawn
                if (k == 3 && b.look.shadowTo <= Mathf.Max(b.near - 0.5f, 0f)) break;
                float near = 0.87f * b.near - 0.5f, far = 1.13f * b.far + 0.5f;
                if (k < 3 && ((k > 0 && far < (k == 1 ? b.look.fullTo : b.look.middleTo)) || (k < 2 && near > (k == 0 ? b.look.fullTo : b.look.middleTo)))) continue;
                rp.shadowCastingMode = k == 3 ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.Off;
                rp.matProps = b.props[k];
                Graphics.RenderPrimitivesIndexedIndirect(rp, MeshTopology.Triangles, m.indices, b.args, 1, k);
            }
            if (countDrawn && !b.counting)
            {
                b.counting = true;
                var bed = b;
                AsyncGPUReadback.Request(b.counters, r =>
                {
                    bed.counting = false;
                    if (r.hasError || _disposed) return;
                    var c = r.GetData<uint>();
                    bed.drawn = (int)(c[1] + c[6] + c[11]);
                });
            }
        }
    }

    // How the water has every plant Render left in sight, now and last frame, for all its vertices in all passes (CSPose). After the
    // water's step of this frame and before the cameras draw; sea: GemsWater's material.
    public void Pose(SeaSurge water, Material sea)
    {
        if (_disposed || !InSight) return;
        _cmd.Clear();
        water.Bind(_cmd, _cs, _kPose, sea);
        foreach (var b in _beds)
        {
            if (!b.visible) continue;
            var k = b.look;
            var m = MeshOf(b.kind, b.variant);
            _cmd.SetComputeVectorParam(_cs, ID_PoseHow, m.how);
            _cmd.SetComputeVectorArrayParam(_cs, ID_Strands, m.strands);
            _cmd.SetComputeVectorArrayParam(_cs, ID_Across, m.across);
            _cmd.SetComputeVectorArrayParam(_cs, ID_Foot, m.foot);
            _cmd.SetComputeVectorParam(_cs, ID_Sway, Sway(k));
            _cmd.SetComputeVectorParam(_cs, ID_Shape, Shape(b, 0));
            _cmd.SetComputeVectorParam(_cs, ID_Lod, new Vector4(k.fullTo, k.middleTo, k.shadowTo, 0f));
            _cmd.SetComputeIntParam(_cs, ID_Capacity, b.capacity);
            _cmd.SetComputeBufferParam(_cs, _kPose, ID_PlantsIn, b.plants);
            _cmd.SetComputeBufferParam(_cs, _kPose, ID_Shown, b.visibleIds);
            _cmd.SetComputeBufferParam(_cs, _kPose, ID_ShownCount, b.counters);
            _cmd.SetComputeBufferParam(_cs, _kPose, ID_PoseOut, b.pose);
            _cmd.DispatchCompute(_cs, _kPose, b.args, kArgs * 4);
        }
        Graphics.ExecuteCommandBuffer(_cmd);
    }

    // What the poses of all stands take on the graphics card (bytes).
    public long PoseBytes { get { long n = 0; foreach (var b in _beds) n += (long)b.pose.count * b.pose.stride; return n; } }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var b in _beds) { b.plants?.Dispose(); b.count?.Dispose(); b.visibleIds?.Dispose(); b.counters?.Dispose(); b.args?.Dispose(); b.pose?.Dispose(); }
        _beds.Clear();
        foreach (var m in _meshes) { m?.verts?.Dispose(); m?.indices?.Dispose(); }
        _ground?.buffer?.Dispose();
        _ground = null;
        _cmd.Dispose();
        if (_material != null) UnityEngine.Object.Destroy(_material);
        if (_cs != null) UnityEngine.Object.Destroy(_cs);
    }
}
