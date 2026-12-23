using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// The one renderer feature of the sky: lets SkySystem's parts draw in every Game and Scene view camera, after the opaques and the skybox and before
// the opaque texture is copied, so water sees the haze through it too. Without a running SkySystem nothing is enqueued, so other scenes cost nothing and look as they did.
public sealed class SkyFeature : ScriptableRendererFeature
{
    [Tooltip("Shaders/Sky/SkyAuroraAdd.shader: draws the aurora on the sky while no SkyAir composites it.")]
    public Shader auroraAdd;

    SkyPass _pass;
    MarkPass _mark;
    Material _aurora;

    public override void Create()
    {
#if UNITY_EDITOR
        if (auroraAdd == null) auroraAdd = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/TerrainGen/Shaders/Sky/SkyAuroraAdd.shader");
#endif
        _pass = new SkyPass { renderPassEvent = RenderPassEvent.AfterRenderingSkybox, requiresIntermediateTexture = true };
        _mark = new MarkPass { renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var sky = SkySystem.Active;
        if (sky == null || !sky.Running || _pass == null) return;
        ref CameraData cam = ref renderingData.cameraData;
        if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView || cam.renderType != CameraRenderType.Base) return;
        if (_aurora == null && auroraAdd != null) _aurora = CoreUtils.CreateEngineMaterial(auroraAdd);
        _pass.sky = sky; _pass.aurora = _aurora;
        _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        renderer.EnqueuePass(_pass);
        // flakes, grains and drops survive temporal anti-aliasing only if it is told where they are
        var falls = sky.Get<SkyWeather>()?.Precipitation;
        if (falls == null || !falls.Marks || cam.cameraType != CameraType.Game || !CameraAntialiasing.IsTemporal(cam.camera)) return;
        _mark.falls = falls;
        _mark.ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion);
        renderer.EnqueuePass(_mark);
    }

    protected override void Dispose(bool disposing) { CoreUtils.Destroy(_aurora); _aurora = null; }

    sealed class MarkPass : ScriptableRenderPass
    {
        public SkyPrecip falls;
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData) => falls?.Mark(graph, frameData);
    }

    sealed class SkyPass : ScriptableRenderPass
    {
        public SkySystem sky;
        public Material aurora;
        sealed class Data { public Material mat; }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            if (sky == null || !sky.Running) return;
            sky.RecordAll(graph, frameData);

            var a = sky.Get<SkyAurora>();
            if (a == null || !a.Visible || aurora == null || sky.settings.air.enabled && sky.Has("SkyAir")) return;
            var res = frameData.Get<UniversalResourceData>();
            using var b = graph.AddRasterRenderPass<Data>("Sky aurora on the sky", out var d);
            d.mat = aurora;
            b.SetRenderAttachment(res.activeColorTexture, 0);
            b.SetRenderAttachmentDepth(res.activeDepthTexture, AccessFlags.Read);
            b.UseAllGlobalTextures(true);
            b.SetRenderFunc(static (Data data, RasterGraphContext ctx) => ctx.cmd.DrawProcedural(Matrix4x4.identity, data.mat, 0, MeshTopology.Triangles, 3));
        }
    }
}
