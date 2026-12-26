using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// How a fire looks (FireMarch.compute).
[Serializable]
public class FireLook
{
    [Tooltip("Scene brightness of a metre of the hottest flame.")]
    [Min(0f)] public float brightness = 700f;
    [Tooltip("x brightness and lamp: how far the eye has opened (1 as made; the scene's post exposure is taken out by itself).")]
    [Min(0f)] public float eye = 1f;
    [Tooltip("K of the coolest and of the hottest glow.")]
    public float coolest = 1010f, hottest = 1700f;
    [Tooltip("How thin the bright sheets are.")]
    [Range(0f, 1f)] public float thin = 0.7f;
    [Tooltip("How much flame hides what is behind it, and smoke, 1/m.")]
    [Min(0f)] public float hides = 5f, smoke = 3f;
    [Range(0f, 1f)] public float blueBase = 0.007f;
    [Header("Fine detail, carried by the gas")]
    [Tooltip("How much it tears the edges; m it moves them; 1 / its size.")]
    [Range(0f, 1f)] public float detail = 0.32f;
    [Range(0f, 0.1f)] public float detailMove = 0.03f;
    [Min(0.1f)] public float detailFineness = 2.2f;
    [Header("Cost")]
    [Tooltip("Step of the march, in cells of the gas (half of it in the flame).")]
    [Range(0.5f, 3f)] public float stride = 0.9f;
    [Range(16, 256)] public int mostSteps = 160;
    [Tooltip("Reads the gas smoothly (8 reads instead of 1). Off, the grid shows as square corners when near.")]
    public bool smooth = true;

    // _Look and _Colours of FireCommon.hlsl
    public Vector4 Light(float exposure) => new Vector4(brightness * eye * exposure, hides, smoke, blueBase);
    public Vector4 Colours => new Vector4(coolest, Mathf.Max(coolest + 1f, hottest), 0.10f, thin);
}

// Draws every FireSite that a camera sees: a march at full, half or third size, by a budget of rays, laid over the picture after the sky and before
// the transparent things. Needs no renderer feature: it enqueues itself while there are fires.
public static class FireRenderer
{
    [Tooltip("Rays a frame for all fires of a camera together.")]
    public static int RayBudget = 120000;

    sealed class Drawn { public RenderTexture table; public int look; public MaterialPropertyBlock block = new MaterialPropertyBlock(); }
    static readonly Dictionary<FireSite, Drawn> s_drawn = new Dictionary<FireSite, Drawn>();
    static readonly List<(FireSite site, float away, RectInt rect)> s_seen = new List<(FireSite, float, RectInt)>();
    static readonly Comparison<(FireSite site, float away, RectInt rect)> s_farFirst = (a, b) => b.away.CompareTo(a.away);
    static Material s_mat; static FirePass s_pass; static bool s_on;

    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int s_table = Id("_Table"), s_tableOut = Id("_TableOut"), s_lookId = Id("_Look"), s_look2 = Id("_Look2"), s_colours = Id("_Colours"), s_detail = Id("_Detail"), s_detailAt = Id("_DetailAt"), s_smokeLight = Id("_SmokeLight"), s_smokeLamp = Id("_SmokeLamp"), s_smokeLampLight = Id("_SmokeLampLight"), s_eye = Id("_Eye"),
        s_o = Id("_RayO"), s_x = Id("_RayX"), s_y = Id("_RayY"), s_depthParams = Id("_DepthParams"), s_rect = Id("_Rect"), s_scale = Id("_Scale"), s_move = Id("_DetailMove"), s_smooth = Id("_Smooth"), s_seenTiles = Id("_Seen"), s_leap = Id("_Leap"),
        s_gas = Id("_Gas"), s_vel = Id("_Vel"), s_rest0 = Id("_Rest0"), s_rest1 = Id("_Rest1"), s_noise = Id("_Noise"), s_depth = Id("_FireDepth"), s_out = Id("_FireOut"), s_farOut = Id("_FireFarOut"),
        s_tex = Id("_FireTex"), s_far = Id("_FireFar"), s_fireRect = Id("_FireRect"), s_screen = Id("_FireScreen");

    internal static void Attach()
    {
        if (s_on) return; s_on = true;
        s_pass = new FirePass { renderPassEvent = RenderPassEvent.AfterRenderingSkybox + 1, requiresIntermediateTexture = true }; s_pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        RenderPipelineManager.beginCameraRendering += OnCamera;
    }
    internal static void Detach()
    {
        if (!s_on) return; s_on = false; RenderPipelineManager.beginCameraRendering -= OnCamera; s_pass = null; CoreUtils.Destroy(s_mat); s_mat = null;
        foreach (var d in s_drawn.Values) Kill(d); s_drawn.Clear();
    }
    static void Kill(Drawn d) { if (d.table != null) { d.table.Release(); CoreUtils.Destroy(d.table); d.table = null; } }
#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { Detach(); FireSite.All.Clear(); }      // Play without a domain reload
#endif

    static void OnCamera(ScriptableRenderContext _, Camera c)
    {
        if (c.cameraType != CameraType.Game && c.cameraType != CameraType.SceneView || c.orthographic || FireSite.All.Count == 0 && !FireSmoke.Any && !FireBlast.Any && !FireGround.Any) return;
        var data = c.GetUniversalAdditionalCameraData(); if (data.renderType != CameraRenderType.Base) return;
        if (FireSmoke.Any || FireBlast.Any || FireGround.Any) { data.scriptableRenderer.EnqueuePass(s_pass); return; }
        foreach (var s in FireSite.All) if (s.Fluid != null && s.marchShader != null || s.FarFlame > 0f) { data.scriptableRenderer.EnqueuePass(s_pass); return; }
    }

    // For FireGround.Warm: 0 the table, 1 the march, 2 the picture laid over 'to' (8 x 8). Nothing to see, but the driver has them ready. False: not compiled yet.
    internal static bool Warm(CommandBuffer cmd, ComputeShader cs, Shader over, FireFluid3D f, RenderTexture to, RenderTexture table, RenderTexture fire, RenderTexture far, int what)
    {
        if (!Composite(over)) return false; if (what == 2) { var m = new MaterialPropertyBlock(); m.SetTexture(s_tex, Texture2D.blackTexture); m.SetTexture(s_far, Texture2D.blackTexture); m.SetTexture(s_depth, Texture2D.blackTexture); m.SetVector(s_fireRect, new Vector4(0f, 0f, 8f, 8f)); m.SetVector(s_screen, new Vector4(8f, 8f, 1f, 0f)); m.SetVector(s_depthParams, new Vector4(1f, 1f, 0f, -1f)); cmd.SetRenderTarget(to); cmd.DrawProcedural(Matrix4x4.identity, s_mat, 0, MeshTopology.Triangles, 6, 1, m); return true; }
        int t = cs.FindKernel("CSTable"), k = cs.FindKernel("CSMarch"); if (!cs.IsSupported(t) || !cs.IsSupported(k)) return false; f.SetGrid(cmd, cs); if (what == 0) { cmd.SetComputeTextureParam(cs, t, s_tableOut, table); cmd.DispatchCompute(cs, t, 1, 1, 1); return true; }
        cmd.SetComputeVectorParam(cs, s_eye, new Vector4(0f, 0f, -1f, 1f)); cmd.SetComputeVectorParam(cs, s_o, Vector3.back); cmd.SetComputeVectorParam(cs, s_x, Vector4.zero); cmd.SetComputeVectorParam(cs, s_y, Vector4.zero); s_four[0] = s_four[1] = 0; s_four[2] = s_four[3] = 8; cmd.SetComputeIntParams(cs, s_rect, s_four); cmd.SetComputeIntParam(cs, s_scale, 1);
        cmd.SetComputeTextureParam(cs, k, s_seenTiles, f.Seen); cmd.SetComputeTextureParam(cs, k, s_gas, f.Gas); cmd.SetComputeTextureParam(cs, k, s_vel, f.Velocity); cmd.SetComputeTextureParam(cs, k, s_rest0, f.Rest0); cmd.SetComputeTextureParam(cs, k, s_rest1, f.Rest1); cmd.SetComputeTextureParam(cs, k, s_noise, f.Noise); cmd.SetComputeTextureParam(cs, k, s_table, table); cmd.SetComputeTextureParam(cs, k, s_depth, Texture2D.blackTexture); cmd.SetComputeTextureParam(cs, k, s_out, fire); cmd.SetComputeTextureParam(cs, k, s_farOut, far); cmd.DispatchCompute(cs, k, 1, 1, 1); return true;
    }
    static readonly int[] s_four = new int[4];
    static bool Composite(Shader shader)
    {
        if (s_mat == null) { if (shader == null || !shader.isSupported) return false; s_mat = CoreUtils.CreateEngineMaterial(shader); }
#if UNITY_EDITOR
        // still compiling: draw nothing rather than the Editor's blue stand-in
        if (!UnityEditor.ShaderUtil.IsPassCompiled(s_mat, 0)) { UnityEditor.ShaderUtil.CompilePass(s_mat, 0); return false; }
#endif
        return true;
    }

    // Whole pixels its box covers; false: out of sight. The rays' signs are those of uv 0..1 upwards, as the camera's texture lies.
    public static bool RectOf(Vector3 corner, Vector3 size, in Matrix4x4 worldToClip, int w, int h, out RectInt rect)
    {
        Vector2 lo = Vector2.one * 9f, hi = -lo; bool behind = false, front = false;
        for (int i = 0; i < 8; i++)
        {
            Vector3 p = corner + Vector3.Scale(size, new Vector3(i & 1, i >> 1 & 1, i >> 2)); Vector4 q = worldToClip * new Vector4(p.x, p.y, p.z, 1f);
            if (q.w < 0.02f) { behind = true; continue; }
            front = true; var s = new Vector2(q.x, q.y) / q.w; lo = Vector2.Min(lo, s); hi = Vector2.Max(hi, s);
        }
        rect = default; if (!front) return false; if (behind) { lo = -Vector2.one; hi = Vector2.one; }
        lo = Vector2.Max(lo, -Vector2.one); hi = Vector2.Min(hi, Vector2.one); if (lo.x >= hi.x || lo.y >= hi.y) return false;
        int x0 = Mathf.FloorToInt((lo.x * 0.5f + 0.5f) * w), y0 = Mathf.FloorToInt((lo.y * 0.5f + 0.5f) * h), x1 = Mathf.CeilToInt((hi.x * 0.5f + 0.5f) * w), y1 = Mathf.CeilToInt((hi.y * 0.5f + 0.5f) * h);
        rect = new RectInt(x0, y0, Mathf.Min(w, x1) - x0, Mathf.Min(h, y1) - y0); return rect.width > 1 && rect.height > 1;
    }

    // Pixels a ray, each way, so that 'pixels' stay within the budget.
    public static int ScaleFor(long pixels, int budget) { for (int s = 1; s < 4; s++) if (pixels <= (long)budget * s * s) return s; return 4; }

    sealed class FirePass : ScriptableRenderPass
    {
        sealed class MarchData
        {
            public ComputeShader cs; public FireSite site; public RenderTexture table; public bool bake; public int kTable, kMarch, scale; public Vector4 o, x, y, eye, depthParams, look, look2, colours, detail, detailAt, smoke, lamp, lampLight; public float move, smooth;
            public RectInt rect; public int w, h; public TextureHandle depth, fire, far;
        }
        sealed class LayData { public Material mat; public MaterialPropertyBlock block; public TextureHandle depth, fire, far; public Vector4 rect, screen, depthParams; }
        static readonly int[] s_four = new int[4];

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var cd = frame.Get<UniversalCameraData>(); var res = frame.Get<UniversalResourceData>(); if (res.isActiveTargetBackBuffer || !res.cameraDepthTexture.IsValid()) return;
            Camera cam = cd.camera; int w = cd.cameraTargetDescriptor.width, h = cd.cameraTargetDescriptor.height; Matrix4x4 p = cam.projectionMatrix, c = cam.cameraToWorldMatrix, clip = p * cam.worldToCameraMatrix; Vector3 at = c.GetColumn(3);
            s_seen.Clear(); long all = 0;
            foreach (var s in FireSite.All)
            {
                var f = s.Fluid; if (f == null || s.marchShader == null || !Composite(s.compositeShader) || !RectOf(f.Corner, f.size, clip, w, h, out RectInt r)) continue;
                int k = s.marchShader.FindKernel("CSMarch"); if (!s.marchShader.IsSupported(k)) continue;
                s.Visible = true; s_seen.Add((s, Vector3.Distance(at, f.Corner + 0.5f * f.size), r)); all += (long)r.width * r.height;
            }
            // smoke behind the nearest fire goes under the flames, the rest over them
            float nearest = float.MaxValue; foreach (var s in s_seen) nearest = Mathf.Min(nearest, s.away); FireSmokeDraw.Begin(cam, cd, res, frame.Get<UniversalLightData>(), nearest); FireSmokeDraw.Smoke(graph, true);
            if (s_seen.Count == 0) { FireSmokeDraw.Smoke(graph, false); FireSmokeDraw.Shock(graph); FireSmokeDraw.Sparks(graph); return; }
            s_seen.Sort(s_farFirst); int scale = Mathf.Max(FireCost.HalfRays ? 2 : 1, ScaleFor(all, RayBudget));
            // a pixel's ray, 1 along the view axis; the same as SkyAir's
            Vector3 right = (Vector3)c.GetColumn(0) / p.m00, up = (Vector3)c.GetColumn(1) / p.m11, forward = (Vector3)c.GetColumn(0) * (p.m02 / p.m00) + (Vector3)c.GetColumn(1) * (p.m12 / p.m11) - (Vector3)c.GetColumn(2);
            Vector4 depthParams = SkyAir.DepthParams(cam.nearClipPlane, cam.farClipPlane, SystemInfo.usesReversedZBuffer);
            foreach (var (site, _, rect) in s_seen)
            {
                var f = site.Fluid; var l = site.look; int rw = (rect.width + scale - 1) / scale, rh = (rect.height + scale - 1) / scale;
                if (!s_drawn.TryGetValue(site, out var drawn)) { Forget(); s_drawn.Add(site, drawn = new Drawn()); }
                int hash = HashCode.Combine(l.coolest, l.hottest, l.thin, l.blueBase); bool bake = false;
                if (drawn.table == null || !drawn.table.IsCreated())
                {
                    if (drawn.table == null) drawn.table = new RenderTexture(256, 16, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "Fire colours", enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                    drawn.table.Create(); bake = true;
                }
                if (hash != drawn.look) { drawn.look = hash; bake = true; }
                TextureDesc T(string name, GraphicsFormat format) => new TextureDesc(rw, rh) { name = name, format = format, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                TextureHandle fire = graph.CreateTexture(T("Fire", GraphicsFormat.R16G16B16A16_SFloat)), far = graph.CreateTexture(T("Fire, far", GraphicsFormat.R32_SFloat));
                using (var b = graph.AddUnsafePass<MarchData>("Fire march", out var d))
                {
                    d.cs = site.marchShader; d.site = site; d.table = drawn.table; d.bake = bake; d.kTable = d.cs.FindKernel("CSTable"); d.kMarch = d.cs.FindKernel("CSMarch"); d.scale = scale; d.rect = rect; d.w = rw; d.h = rh;
                    d.o = forward - right - up; d.x = right * (2f / w); d.y = up * (2f / h); Vector3 from = at - f.Corner; d.eye = new Vector4(from.x, from.y, from.z, l.mostSteps); d.depthParams = depthParams;
                    FireEye.Look(); d.look = l.Light(1f / FireEye.Exposure); d.look.y *= site.Shown; d.look.z *= site.Shown; d.look2 = new Vector4(l.stride, 0.2f, 0f, 0f); d.colours = l.Colours;
                    Vector2 weights = f.DetailWeights; d.detail = new Vector4(l.detail, l.detailFineness, weights.x, weights.y); d.detailAt = new Vector4(f.Corner.x, f.Corner.y, f.Corner.z, site.Late); d.move = l.detailMove; d.smooth = l.smooth ? 1f : 0f;
                    // smoke: the colour and light of the column it goes over into
                    d.smoke = FireSmokeDraw.InBox(site.SmokeLook); d.lamp = site.LampAt - f.Corner; d.lampLight = FireSmokeDraw.LampInBox(site.SmokeLook, site.Glow);
                    d.depth = res.cameraDepthTexture; d.fire = fire; d.far = far;
                    b.UseTexture(d.depth); b.UseTexture(fire, AccessFlags.WriteAll); b.UseTexture(far, AccessFlags.WriteAll);
                    b.SetRenderFunc(static (MarchData r, UnsafeGraphContext ctx) =>
                    {
                        var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd); var cs = r.cs; var f = r.site.Fluid; if (f == null) return; int k = r.kMarch;
                        cmd.SetComputeVectorParam(cs, s_lookId, r.look); cmd.SetComputeVectorParam(cs, s_colours, r.colours);
                        if (r.bake) { cmd.SetComputeTextureParam(cs, r.kTable, s_tableOut, r.table); cmd.DispatchCompute(cs, r.kTable, 1, 1, 1); }
                        f.SetGrid(cmd, cs); cmd.SetComputeVectorParam(cs, s_look2, r.look2); cmd.SetComputeVectorParam(cs, s_detail, r.detail); cmd.SetComputeVectorParam(cs, s_detailAt, r.detailAt); cmd.SetComputeVectorParam(cs, s_smokeLight, r.smoke); cmd.SetComputeVectorParam(cs, s_smokeLamp, r.lamp); cmd.SetComputeVectorParam(cs, s_smokeLampLight, r.lampLight); cmd.SetComputeVectorParam(cs, s_eye, r.eye);
                        cmd.SetComputeVectorParam(cs, s_o, r.o); cmd.SetComputeVectorParam(cs, s_x, r.x); cmd.SetComputeVectorParam(cs, s_y, r.y); cmd.SetComputeVectorParam(cs, s_depthParams, r.depthParams);
                        s_four[0] = r.rect.x; s_four[1] = r.rect.y; s_four[2] = r.w; s_four[3] = r.h; cmd.SetComputeIntParams(cs, s_rect, s_four); cmd.SetComputeIntParam(cs, s_scale, r.scale); cmd.SetComputeFloatParam(cs, s_move, r.move); cmd.SetComputeFloatParam(cs, s_smooth, r.smooth); cmd.SetComputeFloatParam(cs, s_leap, FireCost.Leap ? 1f : 0f); cmd.SetComputeTextureParam(cs, k, s_seenTiles, f.Seen);
                        cmd.SetComputeTextureParam(cs, k, s_gas, f.Gas); cmd.SetComputeTextureParam(cs, k, s_vel, f.Velocity); cmd.SetComputeTextureParam(cs, k, s_rest0, f.Rest0); cmd.SetComputeTextureParam(cs, k, s_rest1, f.Rest1);
                        cmd.SetComputeTextureParam(cs, k, s_noise, f.Noise); cmd.SetComputeTextureParam(cs, k, s_table, r.table); cmd.SetComputeTextureParam(cs, k, s_depth, (RTHandle)r.depth); cmd.SetComputeTextureParam(cs, k, s_out, (RTHandle)r.fire); cmd.SetComputeTextureParam(cs, k, s_farOut, (RTHandle)r.far);
                        cmd.DispatchCompute(cs, k, (r.w + 7) / 8, (r.h + 7) / 8, 1);
                    });
                }
                using (var b = graph.AddRasterRenderPass<LayData>("Fire composite", out var d))
                {
                    d.mat = s_mat; d.block = drawn.block; d.depth = res.cameraDepthTexture; d.fire = fire; d.far = far; d.rect = new Vector4(rect.x, rect.y, rw, rh); d.screen = new Vector4(w, h, scale, 0f); d.depthParams = depthParams;
                    b.UseTexture(d.depth); b.UseTexture(fire); b.UseTexture(far); b.SetRenderAttachment(res.activeColorTexture, 0, AccessFlags.ReadWrite);
                    b.SetRenderFunc(static (LayData r, RasterGraphContext ctx) =>
                    {
                        var m = r.block; m.Clear(); m.SetTexture(s_tex, (RTHandle)r.fire); m.SetTexture(s_far, (RTHandle)r.far); m.SetTexture(s_depth, (RTHandle)r.depth); m.SetVector(s_fireRect, r.rect); m.SetVector(s_screen, r.screen); m.SetVector(s_depthParams, r.depthParams);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 0, MeshTopology.Triangles, 6, 1, m);
                    });
                }
            }
            FireSmokeDraw.Smoke(graph, false); FireSmokeDraw.Shock(graph); FireSmokeDraw.Sparks(graph);
        }
        static readonly List<FireSite> s_gone = new List<FireSite>();
        static void Forget() { s_gone.Clear(); foreach (var k in s_drawn.Keys) if (k == null || !k.isActiveAndEnabled) s_gone.Add(k); foreach (var k in s_gone) { Kill(s_drawn[k]); s_drawn.Remove(k); } }
    }
}
