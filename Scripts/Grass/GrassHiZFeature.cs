using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Grass Hi-Z (grass-ghost Task 9). A Render Graph compute pass after the opaques (BeforeRenderingTransparents: the
// camera depth texture exists there in every depth mode, prepass or copy) that reduces the camera depth into a
// farthest-depth mip atlas (GrassHiZ.compute, layout in GrassHiZCpu). The atlas is a persistent texture per camera,
// imported into the graph each frame, so the NEXT frame's CSCull -- dispatched from Update, before that frame renders
// -- can read it with the view-projection it was built with. GrassSystem.Render looks the pyramid up by camera
// (TryGet) and binds _GrassHiZ, _GrassHiZSize, _GrassHiZViewProj, _GrassHiZMips, _GrassHiZParams explicitly: not as
// shader globals, because a global would hold the pyramid of whichever camera rendered last (the Scene view), and
// testing the game camera's blades against another camera's depth is not conservative.
//
// Only Base Game cameras (not Scene view, previews, reflections, overlays or XR). Until a camera's pyramid has been
// built once, or with this feature missing from the renderer (SampleScene's Mobile renderer, say), TryGet is false and
// CSCull skips occlusion (_GrassHiZSize.x == 0). Render Graph only: the project runs with Compatibility Mode off
// (UniversalRenderPipelineGlobalSettings m_EnableRenderCompatibilityMode: 0); under Compatibility Mode this pass
// records nothing, so occlusion simply stays off.
public sealed class GrassHiZFeature : ScriptableRendererFeature
{
    [Tooltip("GrassHiZ.compute.")]
    public ComputeShader compute;
    [Tooltip("Flip the pyramid's rows when reprojecting. Off: Unity stores render textures with uv (0,0) at the bottom on every API, which matches GL.GetGPUProjectionMatrix(proj, false). Turn on only if blades vanish mirrored top-to-bottom from the occluder.")]
    public bool flipY;

    // One camera's pyramid: the atlas and the camera state of the frame it was built in.
    public sealed class Pyramid
    {
        public RenderTexture atlas;
        internal RTHandle handle;
        public int depthWidth, depthHeight, mipCount;
        public readonly Vector4[] mips = new Vector4[GrassHiZCpu.MaxMips];
        public Matrix4x4 viewProj;    // GPU projection (not render-into-texture flipped) x view
        public Vector3 camForward;
        public bool reversedZ, flipY;
        public bool valid;            // built at least once since the atlas was (re)allocated
        public int builtFrame = int.MinValue;   // Time.frameCount of the last build; TryGet accepts only frameCount - 1 or later

        internal void Release()
        {
            valid = false;
            builtFrame = int.MinValue;
            handle?.Release(); handle = null;
            if (atlas != null) { atlas.Release(); CoreUtils.Destroy(atlas); }
            atlas = null;
        }
    }

    static readonly Dictionary<Camera, Pyramid> s_pyramids = new();
    static readonly List<Camera> s_dead = new();

    // The pyramid CSCull should test this camera's blades against (last frame's), if there is one.
    public static bool TryGet(Camera cam, out Pyramid pyramid)
    {
        pyramid = null;
        if (cam == null || !s_pyramids.TryGetValue(cam, out var p)) return false;
        if (!p.valid || p.atlas == null || !p.atlas.IsCreated()) return false;
        // Fresh only: built during the previous frame's render (Execute stamps Time.frameCount there; CSCull runs from
        // Update, before this frame's pass, so it sees frameCount - 1) or this frame's. A pass that stopped running
        // (feature inactive, no depth, camera not rendering) leaves an old depth + VP that would cull visible grass.
        // F2 freeze cull (PlantCullFreeze): the frozen camera's pass stops rebuilding, and its kept pyramid stays fresh
        // only while that freeze lasts; after Release the old pyramid is refused until the pass rebuilds it.
        if (!IsFresh(p.builtFrame, Time.frameCount, PlantCullFreeze.IsFrozen(cam), PlantCullFreeze.FreezeFrame)) return false;
        pyramid = p;
        return true;
    }

    // A pyramid built in frame builtFrame may cull frame frameCount's plants: while its camera is frozen, if it was built
    // the frame before the freeze (freezeFrame) or later - the frozen view's own depth, never an older stale one (Task 3
    // review; the default freezeFrame accepts any age, the old rule) - else only if it was built last frame or this one.
    public static bool IsFresh(int builtFrame, int frameCount, bool frozen, int freezeFrame = int.MinValue) =>
        frozen ? (long)builtFrame >= (long)freezeFrame - 1L : builtFrame >= frameCount - 1;

    HiZPass _pass;

    public override void Create()
    {
        _pass = new HiZPass { renderPassEvent = RenderPassEvent.BeforeRenderingTransparents };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (compute == null || _pass == null) return;
        _pass.compute = compute;
        _pass.flipY = flipY;
        _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        renderer.EnqueuePass(_pass);
    }

    protected override void Dispose(bool disposing)
    {
        foreach (var p in s_pyramids.Values) p.Release();
        s_pyramids.Clear();
    }

    static Pyramid Acquire(Camera cam, int w, int h)
    {
        if (!s_pyramids.TryGetValue(cam, out var p))
        {
            s_dead.Clear();
            foreach (var c in s_pyramids.Keys) if (c == null) s_dead.Add(c);
            foreach (var c in s_dead) { s_pyramids[c].Release(); s_pyramids.Remove(c); }
            p = new Pyramid();
            s_pyramids.Add(cam, p);
        }
        if (p.atlas == null || !p.atlas.IsCreated() || p.depthWidth != w || p.depthHeight != h)
        {
            p.Release();   // resize: invalid until rebuilt
            p.mipCount = GrassHiZCpu.Layout(w, h, p.mips, out int aw, out int ah);
            p.depthWidth = w; p.depthHeight = h;
            p.atlas = new RenderTexture(aw, ah, 0, GraphicsFormat.R32_SFloat)
            {
                name = "GrassHiZ_" + cam.name, enableRandomWrite = true, useMipMap = false,
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };
            p.atlas.Create();
            p.handle = RTHandles.Alloc(p.atlas);
        }
        return p;
    }

    sealed class HiZPass : ScriptableRenderPass
    {
        public ComputeShader compute;
        public bool flipY;
        ComputeShader _kernelsOf;
        int _kFirst, _kReduce;

        static readonly int kDepth = Shader.PropertyToID("_HiZDepth"), kAtlas = Shader.PropertyToID("_HiZAtlas"),
            kSrc = Shader.PropertyToID("_HiZSrc"), kDst = Shader.PropertyToID("_HiZDst"), kReversed = Shader.PropertyToID("_HiZReversed");

        sealed class PassData
        {
            public ComputeShader cs;
            public int kFirst, kReduce;
            public TextureHandle depth, atlas;
            public Pyramid pyramid;
            public Matrix4x4 viewProj;
            public Vector3 camForward;
            public bool reversed, flipY;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resources = frameData.Get<UniversalResourceData>();
            Camera cam = cameraData.camera;
            if (compute == null || cam == null || cameraData.cameraType != CameraType.Game || cameraData.renderType != CameraRenderType.Base) return;
            if (cameraData.xr != null && cameraData.xr.enabled) return;
            if (PlantCullFreeze.IsFrozen(cam)) return;   // F2: keep the frozen view's pyramid and its viewProj
            TextureHandle depth = resources.cameraDepthTexture;
            if (!depth.IsValid()) return;
            int w = cameraData.cameraTargetDescriptor.width, h = cameraData.cameraTargetDescriptor.height;
            if (w <= 0 || h <= 0) return;

            var p = Acquire(cam, w, h);
            using var builder = renderGraph.AddComputePass<PassData>("Grass Hi-Z", out var data);
            data.cs = compute;
            if (_kernelsOf != compute)
            {
                _kFirst = compute.FindKernel("CSHiZFirst");
                _kReduce = compute.FindKernel("CSHiZReduce");
                _kernelsOf = compute;
            }
            data.kFirst = _kFirst;
            data.kReduce = _kReduce;
            data.depth = depth;
            data.atlas = renderGraph.ImportTexture(p.handle);
            data.pyramid = p;
            // Unjittered matrices: the jitter is sub-pixel, inside the half-texel pad of the level-0 test.
            data.viewProj = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false) * cam.worldToCameraMatrix;
            data.camForward = cam.transform.forward;
            data.reversed = SystemInfo.usesReversedZBuffer;
            data.flipY = flipY;
            builder.UseTexture(depth, AccessFlags.Read);
            builder.UseTexture(data.atlas, AccessFlags.ReadWrite);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc((PassData d, ComputeGraphContext ctx) => Execute(d, ctx.cmd));
        }

        static void Execute(PassData d, ComputeCommandBuffer cmd)
        {
            var p = d.pyramid;
            cmd.SetComputeFloatParam(d.cs, kReversed, d.reversed ? 1f : 0f);
            cmd.SetComputeTextureParam(d.cs, d.kFirst, kDepth, d.depth);
            cmd.SetComputeTextureParam(d.cs, d.kFirst, kAtlas, d.atlas);
            cmd.SetComputeTextureParam(d.cs, d.kReduce, kAtlas, d.atlas);
            for (int l = 0; l < p.mipCount; l++)
            {
                Vector4 dst = p.mips[l];
                Vector4 src = l == 0 ? new Vector4(0f, 0f, p.depthWidth, p.depthHeight) : p.mips[l - 1];
                cmd.SetComputeVectorParam(d.cs, kSrc, src);
                cmd.SetComputeVectorParam(d.cs, kDst, dst);
                cmd.DispatchCompute(d.cs, l == 0 ? d.kFirst : d.kReduce, ((int)dst.z + 7) / 8, ((int)dst.w + 7) / 8, 1);
            }
            p.viewProj = d.viewProj;
            p.camForward = d.camForward;
            p.reversedZ = d.reversed;
            p.flipY = d.flipY;
            p.builtFrame = Time.frameCount;
            p.valid = true;
        }
    }
}
