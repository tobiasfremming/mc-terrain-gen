using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Draws what lies on the ground as a layer (ash, the dirt of a crater) after all solid things and before the sky and the fire, so that flames and smoke go over it.
// Every shader pass with "LightMode" = "GroundLayer" belongs to it, low queues first. A queue in the solid range would not do: with depth priming URP draws that range with ZTest Equal,
// and what is not in the depth prepass vanishes. _CameraDepthTexture is ready, and the camera's depth is bound to be tested against, not written.
public static class GroundLayer
{
    static LayerPass s_pass; static bool s_on; static int s_until;
    // To be called in each frame in which there is something to draw.
    public static void Show()
    {
        s_until = Time.frameCount + 2; if (s_on) return; s_on = true;
        s_pass = new LayerPass { renderPassEvent = RenderPassEvent.BeforeRenderingSkybox, requiresIntermediateTexture = true }; s_pass.ConfigureInput(ScriptableRenderPassInput.Depth); RenderPipelineManager.beginCameraRendering += OnCamera;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { RenderPipelineManager.beginCameraRendering -= OnCamera; s_on = false; s_pass = null; s_until = 0; }      // Play without a domain reload
    static void OnCamera(ScriptableRenderContext _, Camera c)
    {
        if (Time.frameCount > s_until || c.cameraType != CameraType.Game && c.cameraType != CameraType.SceneView) return; var data = c.GetUniversalAdditionalCameraData(); if (data.renderType == CameraRenderType.Base) data.scriptableRenderer.EnqueuePass(s_pass);
    }

    sealed class LayerPass : ScriptableRenderPass
    {
        sealed class Data { public RendererListHandle list; }
        static readonly ShaderTagId s_tag = new ShaderTagId("GroundLayer");
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var res = frame.Get<UniversalResourceData>(); if (!res.cameraDepthTexture.IsValid()) return; var rd = frame.Get<UniversalRenderingData>(); var draw = RenderingUtils.CreateDrawingSettings(s_tag, rd, frame.Get<UniversalCameraData>(), frame.Get<UniversalLightData>(), SortingCriteria.CommonTransparent);
            using var b = graph.AddRasterRenderPass<Data>("Ground layer", out var d); d.list = graph.CreateRendererList(new RendererListParams(rd.cullResults, draw, new FilteringSettings(RenderQueueRange.all)));
            b.UseRendererList(d.list); b.UseAllGlobalTextures(true); b.UseTexture(res.cameraDepthTexture); b.SetRenderAttachment(res.activeColorTexture, 0); b.SetRenderAttachmentDepth(res.activeDepthTexture, AccessFlags.Read);
            b.SetRenderFunc(static (Data o, RasterGraphContext x) => x.cmd.DrawRendererList(o.list));
        }
    }
}
