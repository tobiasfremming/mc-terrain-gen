using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

// A slight softness for the grass (Shaders/GrassSoft.shader; GRASS.md, "Softness"): blades blur along the movement the WIND gives
// them, over a shutter time that does not depend on the frame rate, and their edges soften a little with distance.
// Turning or walking blurs nothing. Runs before TAA, which averages the taps' noise away. Nothing is enqueued while off or
// while no grass is drawn. The settings here hold for every scene; GrassSoftPanel tries others for one Play.
public sealed class GrassSoftFeature : ScriptableRendererFeature
{
    [System.Serializable]
    public struct Settings
    {
        public bool on;
        [Range(0f, 1f), Tooltip("How much of everything below. 0 = off, nothing runs.")]
        public float strength;
        [Range(0f, 0.125f), Tooltip("Seconds the shutter is open at strength 1.")]
        public float shutter;
        [Range(1f, 20f), Tooltip("The longest streak at strength 1, pixels at 1080p.")]
        public float longest;
        [Range(0f, 3f), Tooltip("Softening radius of blade edges 25 m away at strength 1, pixels at 1080p; 0.4 of it close by.")]
        public float edge;
        public static Settings Default => new Settings { on = true, strength = 0.5f, shutter = 1f / 15f, longest = 10f, edge = 1.2f };
    }

    public Settings settings = Settings.Default;
    [Tooltip("Shaders/GrassSoft.shader")]
    public Shader shader;

    public static GrassSoftFeature Instance { get; private set; }
    public static Settings? Live;       // this Play's values (GrassSoftPanel), null = the asset's
    public static System.Func<Camera, Settings?> PerCamera;    // to compare settings on several cameras in one frame; one with a target texture runs only through this
    public static Settings Current => Live ?? (Instance != null ? Instance.settings : Settings.Default);
    // GrassSystem renders in LateUpdate, before the cameras: this frame or, for a camera that comes first, the last one
    public static bool GrassDrawn => (uint)(Time.frameCount - GrassSystem.LastDrawnFrame) <= 1u;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Forget() { Live = null; PerCamera = null; }

    SoftPass _pass;
    Material _material;

    public override void Create()
    {
#if UNITY_EDITOR
        if (shader == null) shader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/TerrainGen/Shaders/GrassSoft.shader");
#endif
        Instance = this;
        _pass = new SoftPass { renderPassEvent = RenderPassEvent.BeforeRenderingTransparents, requiresIntermediateTexture = true };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        ref CameraData cam = ref renderingData.cameraData;
        Settings? own = PerCamera?.Invoke(cam.camera);
        var s = own ?? Current;
        if (!s.on || s.strength <= 0.001f || _pass == null || shader == null || !Application.isPlaying) return;
        if (!GrassDrawn) return;
        if (cam.cameraType != CameraType.Game || cam.renderType != CameraRenderType.Base || cam.camera.orthographic || cam.camera.targetTexture != null && own == null) return;
        if (_material == null) _material = CoreUtils.CreateEngineMaterial(shader);
        _pass.settings = s; _pass.material = _material;
        _pass.ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion);
        renderer.EnqueuePass(_pass);
    }

    protected override void Dispose(bool disposing) { CoreUtils.Destroy(_material); _material = null; }

    // Frame time -> how many frames' movement the shutter sees. The wind itself never steps more than 0.1 s (WindField.Step).
    public static float FramesOpen(float shutter, float dt) => dt > 1e-5f ? shutter / Mathf.Min(dt, 0.1f) : 0f;

    sealed class SoftPass : ScriptableRenderPass
    {
        public Settings settings;
        public Material material;

        static readonly int SceneId = Shader.PropertyToID("_SoftScene"), DepthId = Shader.PropertyToID("_SoftDepth"), MotionId = Shader.PropertyToID("_SoftMotion"),
            PackId = Shader.PropertyToID("_SoftPack"), TilesId = Shader.PropertyToID("_SoftTiles"), SizeId = Shader.PropertyToID("_SoftSize"), SetId = Shader.PropertyToID("_SoftSet");
        static readonly MaterialPropertyBlock s_block = new MaterialPropertyBlock();

        sealed class Data { public Material mat; public Vector4 size, set; public TextureHandle scene, depth, motion, pack, tiles; public int pass, count; }

        static void Draw(Data d, RasterGraphContext ctx)
        {
            var m = s_block;
            m.Clear();
            m.SetVector(SizeId, d.size); m.SetVector(SetId, d.set);
            if (d.scene.IsValid()) m.SetTexture(SceneId, (RTHandle)d.scene);
            if (d.depth.IsValid()) m.SetTexture(DepthId, (RTHandle)d.depth);
            if (d.motion.IsValid()) m.SetTexture(MotionId, (RTHandle)d.motion);
            if (d.pack.IsValid()) m.SetTexture(PackId, (RTHandle)d.pack);
            if (d.tiles.IsValid()) m.SetTexture(TilesId, (RTHandle)d.tiles);
            for (int i = 0; i < d.count; i++) ctx.cmd.DrawProcedural(Matrix4x4.identity, d.mat, d.pass + i, MeshTopology.Triangles, 3, 1, m);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var cd = frameData.Get<UniversalCameraData>();
            var res = frameData.Get<UniversalResourceData>();
            if (res.isActiveTargetBackBuffer || !res.cameraDepthTexture.IsValid() || !res.motionVectorColor.IsValid() || !res.motionVectorDepth.IsValid()) return;

            var desc = cd.cameraTargetDescriptor;
            desc.depthStencilFormat = GraphicsFormat.None; desc.msaaSamples = 1;
            int w = desc.width, h = desc.height, tw = (w + 7) / 8, th = (h + 7) / 8;
            float px = settings.strength * h / 1080f;
            var size = new Vector4(w, h, tw, th);
            var set = new Vector4(FramesOpen(settings.shutter * settings.strength, Time.deltaTime), Mathf.Max(0.25f, settings.longest * px), settings.edge * px,
                CameraAntialiasing.IsTemporal(cd.camera) ? Time.frameCount % 64 : 0);

            var small = new TextureDesc(w, h) { name = "Grass soft, movement", format = GraphicsFormat.R8G8B8A8_UNorm, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, clearBuffer = true, clearColor = Color.clear };
            TextureHandle pack = graph.CreateTexture(small);
            small.width = tw; small.height = th; small.name = "Grass soft, tiles"; small.clearBuffer = false;
            TextureHandle tiles = graph.CreateTexture(small);

            using (var b = graph.AddRasterRenderPass<Data>("Grass soft movement", out var d))
            {
                d.mat = material; d.size = size; d.set = set; d.pass = 0; d.count = 2;
                d.scene = d.pack = d.tiles = TextureHandle.nullHandle;
                d.depth = res.cameraDepthTexture; d.motion = res.motionVectorColor;
                b.UseTexture(d.depth); b.UseTexture(d.motion);
                b.SetRenderAttachment(pack, 0);
                b.SetRenderAttachmentDepth(res.motionVectorDepth, AccessFlags.Read);
                b.SetRenderFunc(static (Data x, RasterGraphContext ctx) => Draw(x, ctx));
            }
            using (var b = graph.AddRasterRenderPass<Data>("Grass soft tiles", out var d))
            {
                d.mat = material; d.size = size; d.set = set; d.pass = 2; d.count = 1;
                d.scene = d.depth = d.motion = d.tiles = TextureHandle.nullHandle;
                d.pack = pack;
                b.UseTexture(pack);
                b.SetRenderAttachment(tiles, 0, AccessFlags.WriteAll);
                b.SetRenderFunc(static (Data x, RasterGraphContext ctx) => Draw(x, ctx));
            }
            TextureHandle from = res.activeColorTexture, to = UniversalRenderer.CreateRenderGraphTexture(graph, desc, "_GrassSoft", false, FilterMode.Bilinear);
            using (var b = graph.AddRasterRenderPass<Data>("Grass soft blur", out var d))
            {
                d.mat = material; d.size = size; d.set = set; d.pass = 3; d.count = 1;
                d.motion = TextureHandle.nullHandle;
                d.scene = from; d.depth = res.cameraDepthTexture; d.pack = pack; d.tiles = tiles;
                b.UseTexture(from); b.UseTexture(d.depth); b.UseTexture(pack); b.UseTexture(tiles);
                b.SetRenderAttachment(to, 0, AccessFlags.WriteAll);
                b.SetRenderFunc(static (Data x, RasterGraphContext ctx) => Draw(x, ctx));
            }
            // as SkyAir: the last camera of a stack goes on in the new picture
            if (cd.resolveFinalTarget) res.cameraColor = to;
            else graph.AddCopyPass(to, from, "Grass soft, back");
        }
    }
}
