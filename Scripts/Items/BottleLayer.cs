using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Flames are laid over the picture before the transparent things. A bottle with a flame between it and the eye must come before them: it is drawn here, right before FireRenderer's pass
// (the same event; what joins first runs first, and this joins before any scene is loaded). All other bottles are ordinary transparent things, sorted by distance.
public static class BottleLayer
{
    static LayerPass s_pass; static int s_until;
    public static void Show() => s_until = Time.frameCount + 2;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Join() { s_pass = null; s_until = 0; RenderPipelineManager.beginCameraRendering -= OnCamera; RenderPipelineManager.beginCameraRendering += OnCamera; }
    static void OnCamera(ScriptableRenderContext _, Camera c)
    {
        if (Time.frameCount > s_until || c.cameraType != CameraType.Game && c.cameraType != CameraType.SceneView) return; var data = c.GetUniversalAdditionalCameraData(); if (data.renderType != CameraRenderType.Base) return;
        if (s_pass == null) { s_pass = new LayerPass { renderPassEvent = RenderPassEvent.AfterRenderingSkybox + 1, requiresIntermediateTexture = true }; s_pass.ConfigureInput(ScriptableRenderPassInput.Depth); } data.scriptableRenderer.EnqueuePass(s_pass);
    }

    // How much a flame stands between the eye and the bottle: 0 not at all .. 1 it does. On the way there the bending fades: before the flames there is no picture yet to bend.
    public static float FlameBefore(Vector3 eye, Vector3 at)
    {
        Vector3 d = at - eye; float far = d.magnitude, most = 0f; if (far < 0.05f) return 0f; d /= far;
        foreach (var s in FireSite.All)
        {
            var f = s.Fluid; if (f == null || !s.Burns) continue; Vector3 foot = f.Corner + new Vector3(0.5f * f.size.x, 0.05f, 0.5f * f.size.z); float high = 0.6f * f.size.y, wide = 0.5f * Mathf.Min(f.size.x, f.size.z);
            // the place on the flame's axis that is nearest to the line of sight
            Vector3 w = foot - eye; float b = d.y, e = Vector3.Dot(d, w), g = w.y, den = 1f - b * b, up = den > 1e-4f ? Mathf.Clamp((b * e - g) / den, 0f, high) : 0f; Vector3 p = w + Vector3.up * up; float t = Vector3.Dot(p, d); if (t <= 0f) continue;
            most = Mathf.Max(most, Mathf.Min((far - t) / 0.12f, (wide - (p - d * t).magnitude) / 0.1f));
        }
        return Mathf.Clamp01(most);
    }

    sealed class LayerPass : ScriptableRenderPass
    {
        sealed class Data { public RendererListHandle list; }
        static readonly ShaderTagId s_tag = new ShaderTagId("BottleLayer");
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var res = frame.Get<UniversalResourceData>(); if (!res.cameraDepthTexture.IsValid()) return; var rd = frame.Get<UniversalRenderingData>(); var draw = RenderingUtils.CreateDrawingSettings(s_tag, rd, frame.Get<UniversalCameraData>(), frame.Get<UniversalLightData>(), SortingCriteria.CommonTransparent);
            using var b = graph.AddRasterRenderPass<Data>("Bottles behind flames", out var d); d.list = graph.CreateRendererList(new RendererListParams(rd.cullResults, draw, new FilteringSettings(RenderQueueRange.all)));
            b.UseRendererList(d.list); b.UseAllGlobalTextures(true); b.UseTexture(res.cameraDepthTexture); b.SetRenderAttachment(res.activeColorTexture, 0); b.SetRenderAttachmentDepth(res.activeDepthTexture, AccessFlags.Read);
            b.SetRenderFunc(static (Data o, RasterGraphContext x) => x.cmd.DrawRendererList(o.list));
        }
    }
}
