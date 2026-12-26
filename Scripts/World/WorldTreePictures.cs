using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Pictures of the trees for afar: each grown tree is taken once from 8 sides, level and from above, by the very shader that draws it near you, in an even light and before the sky is laid over it.
// WorldTree.shader stands them up, all in one draw, and lights them with the sun of the moment.
// With a WorldPick.compute only those in the view are drawn, and no empty places; a picture has never thrown a shadow
public sealed class WorldTreePictures : IDisposable
{
    public const int Views = 8, Rows = 2, CellWide = 192, CellHigh = 256, Finer = 4; public static readonly float[] Pitch = { 6f, 40f }; public static readonly Vector3 Studio = new Vector3(0f, -4000f, 0f);
    public struct Spot { public Vector3 at; public float scale; public uint what; }        // what: layer | yaw << 16 (256 to the round) | hidden << 31
    readonly Material _far, _lay; readonly Camera _eye, _cam; readonly RenderTexture _film, _album; readonly GraphicsBuffer _spots; readonly Spot[] _all; readonly Vector4[] _frame = new Vector4[64]; readonly Pass _pass; bool _taking; int _count; readonly Spot[] _one = new Spot[1];
    public readonly int Tiles = 640; public bool Ready { get; private set; } public string Wrong { get; private set; }

    static class Id { public static readonly int Pics = Shader.PropertyToID("_Pictures"), Spots = Shader.PropertyToID("_Spots"), Frame = Shader.PropertyToID("_Frame"), Reach = Shader.PropertyToID("_Reach"); }       // apart, so that the sums above can be tested outside Unity
    // To turn off and on while you look; off: all places of the buffer are drawn, as before 27 December 2026
    public static bool Card = true; readonly Chosen _treesOn, _lowOn; public int Drawn => _treesOn?.Pick.Got(0) ?? 0; public int Outside => _treesOn?.Pick.Outside ?? 0; public int DrawnLow => _lowOn?.Pick.Got(0) ?? 0; public int OutsideLow => _lowOn?.Pick.Outside ?? 0;
    // choose: WorldPick.compute; none: all are drawn
    public WorldTreePictures(Shader far, Shader lay, int layers, Camera cam, ComputeShader choose = null)
    {
        if (WorldPick<Spot>.Can(choose, "PickPictures")) { _treesOn = new Chosen(choose, Tiles); _lowOn = new Chosen(choose, BushTiles); } _cam = cam; if (layers > _frame.Length) { Wrong = "too many trees for the pictures"; layers = _frame.Length; } _far = new Material(far) { hideFlags = HideFlags.HideAndDontSave }; _lay = new Material(lay) { hideFlags = HideFlags.HideAndDontSave };
        _film = new RenderTexture(CellWide * Finer, CellHigh * Finer, 24, RenderTextureFormat.ARGBHalf) { name = "World tree film", hideFlags = HideFlags.HideAndDontSave }; _film.Create();
        var d = new RenderTextureDescriptor(CellWide * Views, CellHigh * Rows, RenderTextureFormat.ARGB32, 0, 5) { dimension = TextureDimension.Tex2DArray, volumeDepth = Mathf.Max(1, layers), sRGB = true, useMipMap = true, autoGenerateMips = false }; _album = new RenderTexture(d) { name = "World tree pictures", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave }; _album.Create();
        var g = new GameObject("World tree camera") { hideFlags = HideFlags.HideAndDontSave }; _eye = g.AddComponent<Camera>(); _eye.enabled = false; _eye.orthographic = true; _eye.clearFlags = CameraClearFlags.SolidColor; _eye.backgroundColor = Color.clear; _eye.targetTexture = _film; _eye.allowMSAA = false; _eye.allowHDR = true; _eye.nearClipPlane = 0.5f; var u = _eye.GetUniversalAdditionalCameraData(); u.renderPostProcessing = false; u.renderShadows = false; u.antialiasing = AntialiasingMode.None;
        _all = new Spot[Tiles * WorldTrees.Slots]; _spots = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _all.Length, 20); _spots.SetData(_all); _pass = new Pass { renderPassEvent = RenderPassEvent.AfterRenderingOpaques, requiresIntermediateTexture = true, lay = _lay, album = _album }; _pass.ConfigureInput(ScriptableRenderPassInput.Depth); RenderPipelineManager.beginCameraRendering += Begin;
    }

    // ---- taking them
    // From the tree towards the camera, the tree's own axes
    public static Vector3 Side(int view, int row) => Side(view * 360f / Views, Pitch[row]);
    static Vector3 Side(float yaw, float pitch) { float a = yaw * Mathf.Deg2Rad, p = pitch * Mathf.Deg2Rad; return new Vector3(Mathf.Cos(p) * Mathf.Sin(a), Mathf.Sin(p), Mathf.Cos(p) * Mathf.Cos(a)); }
    // Half of what a picture shows, across and up, of a tree so wide (radius) and high
    public static Vector2 Half(float radius, float high, int row) { float p = Pitch[row] * Mathf.Deg2Rad; return 1.05f * new Vector2(radius, 0.5f * high * Mathf.Cos(p) + radius * Mathf.Sin(p)); }
    // Which picture is nearest to what the eye sees; yaw: the tree's, degrees. As in WorldTree.shader
    public static (int view, int row) Nearest(Vector3 fromTree, float yaw)
    {
        float a = Mathf.Atan2(fromTree.x, fromTree.z) * Mathf.Rad2Deg - yaw; int v = ((Mathf.RoundToInt(a * Views / 360f) % Views) + Views) % Views; return (v, fromTree.y > 0.4245f * new Vector2(fromTree.x, fromTree.z).magnitude ? 1 : 0);      // 23 degrees
    }

    public void Frame(int layer, Bounds b)
    {
        float r = 0f; foreach (float x in new[] { b.min.x, b.max.x }) foreach (float z in new[] { b.min.z, b.max.z }) r = Mathf.Max(r, new Vector2(x, z).magnitude); r = Mathf.Min(r, 1.15f * Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x), Mathf.Abs(b.min.z), Mathf.Abs(b.max.z))); float low = Mathf.Min(0f, Mathf.Max(b.min.y, -0.5f)); _frame[layer] = new Vector4(r, 0.5f * (low + b.max.y), b.max.y - low, 0f);
    }

    static readonly string[] kStill = { "_SkyWet", "_SkyWetArea", "_SnowHere", "_SnowArea" };
    public void Take(int layer, int view, int row)
    {
        var f = _frame[layer]; var half = Half(f.x, f.z, row); Vector3 to = Side(view, row), middle = Studio + new Vector3(0f, f.y, 0f); float back = f.x + f.z + 12f; _eye.transform.SetPositionAndRotation(middle + to * back, Quaternion.LookRotation(-to, Vector3.up)); _eye.orthographicSize = half.y; _eye.aspect = half.x / half.y; _eye.farClipPlane = 2f * back; _eye.nearClipPlane = 0.5f;
        var sun = RenderSettings.sun; var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None); var on = Array.ConvertAll(lights, l => l.enabled); foreach (var l in lights) l.enabled = false; var probe = RenderSettings.ambientProbe; var mode = RenderSettings.ambientMode; bool fog = RenderSettings.fog; var even = new SphericalHarmonicsL2(); even.AddAmbientLight(Color.white); var was = Array.ConvertAll(kStill, s => Shader.GetGlobalVector(s)); float load = Shader.GetGlobalFloat("_TreeSnow");
        try { RenderSettings.ambientMode = AmbientMode.Custom; RenderSettings.ambientProbe = even; RenderSettings.fog = false; foreach (var s in kStill) Shader.SetGlobalVector(s, Vector4.zero); Shader.SetGlobalFloat("_TreeSnow", 0f); _pass.layer = layer; _pass.cell = new Vector4(view * CellWide, row * CellHigh, CellWide, CellHigh); _pass.took = false; _taking = true; _eye.Render(); }
        finally { _taking = false; for (int i = 0; i < kStill.Length; i++) Shader.SetGlobalVector(kStill[i], was[i]); Shader.SetGlobalFloat("_TreeSnow", load); RenderSettings.ambientMode = mode; RenderSettings.ambientProbe = probe; RenderSettings.fog = fog; for (int i = 0; i < lights.Length; i++) lights[i].enabled = on[i]; RenderSettings.sun = sun; }
    }
    void Begin(ScriptableRenderContext _, Camera c) { if (_taking && c == _eye) c.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(_pass); }
    public void Finish() { _album.GenerateMips(); _film.Release(); Ready = true; }

    sealed class Pass : ScriptableRenderPass
    {
        public Material lay; public RenderTexture album; public int layer; public Vector4 cell; public bool took; sealed class Data { public Material lay; public RenderTexture album; public int layer; public Vector4 cell; public TextureHandle colour, depth; }
        static readonly int kColour = Shader.PropertyToID("_Colour"), kDepth = Shader.PropertyToID("_Deep"), kCell = Shader.PropertyToID("_Cell");
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var r = frame.Get<UniversalResourceData>(); using var b = graph.AddUnsafePass<Data>("World tree picture", out var d); d.lay = lay; d.album = album; d.layer = layer; d.cell = cell; d.colour = r.activeColorTexture; d.depth = r.activeDepthTexture; b.UseTexture(d.colour); b.UseTexture(d.depth); b.AllowPassCulling(false); took = true;
            b.SetRenderFunc(static (Data a, UnsafeGraphContext c) => { var cmd = CommandBufferHelpers.GetNativeCommandBuffer(c.cmd); cmd.SetRenderTarget(new RenderTargetIdentifier(a.album, 0, CubemapFace.Unknown, a.layer)); cmd.SetGlobalTexture(kColour, a.colour); cmd.SetGlobalTexture(kDepth, a.depth); cmd.SetGlobalVector(kCell, a.cell); cmd.DrawProcedural(Matrix4x4.identity, a.lay, 0, MeshTopology.Triangles, 3); });
        }
    }

    // ---- standing them up: each piece of land has its own places in the buffer
    public void Set(int tile, WorldTrees.Tree[] trees, Func<WorldTrees.Tree, int> layer)
    {
        int o = tile * WorldTrees.Slots; for (int i = 0; i < WorldTrees.Slots; i++) _all[o + i] = i < trees.Length ? new Spot { at = trees[i].at, scale = trees[i].scale, what = What(layer(trees[i]), trees[i].yaw) } : default; _spots.SetData(_all, o, o, WorldTrees.Slots); _treesOn?.Set(tile, _all, o, Mathf.Min(trees.Length, WorldTrees.Slots)); _count = Mathf.Max(_count, o + WorldTrees.Slots);
    }
    public static uint What(int layer, float yaw) => (uint)layer | ((uint)Mathf.RoundToInt(Mathf.Repeat(yaw, 360f) * 256f / 360f) & 255u) << 16;
    public void Clear(int tile) { int o = tile * WorldTrees.Slots; Array.Clear(_all, o, WorldTrees.Slots); _spots.SetData(_all, o, o, WorldTrees.Slots); _treesOn?.Set(tile, _all, o, 0); }
    public void Hide(int tile, int i, bool hide) { int o = tile * WorldTrees.Slots + i; _all[o].what = hide ? _all[o].what | 0x80000000u : _all[o].what & 0x7fffffffu; _one[0] = _all[o]; _spots.SetData(_one, 0, o, 1); _treesOn?.Change(tile, i, _all[o]); }

    public void Draw(Vector3 you, float reach)
    {
        if (_count == 0) return; _far.SetTexture(Id.Pics, _album); _far.SetBuffer(Id.Spots, _spots); _far.SetVectorArray(Id.Frame, _frame); _far.SetFloat(Id.Reach, reach);
        var with = new RenderParams(_far) { worldBounds = new Bounds(you, new Vector3(2f * reach + 300f, 4000f, 2f * reach + 300f)), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, lightProbeUsage = LightProbeUsage.BlendProbes }; if (Card && _treesOn != null) _treesOn.Draw(_cam, _far, with, _frame, reach); else Graphics.RenderPrimitives(with, MeshTopology.Triangles, 6, _count);
    }
    public RenderTexture Album => _album;

    // ---- the same for low scrub, which there is far more of and only near you
    public const int Bushes = 800, BushTiles = 112; public const float BushReach = 560f; Material _lows; GraphicsBuffer _bushes; Spot[] _allLow;
    public void SetBushes(int tile, WorldTrees.Tree[] of, Func<WorldTrees.Tree, int> layer)
    {
        if (_bushes == null) { _allLow = new Spot[Bushes * BushTiles]; _bushes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _allLow.Length, 20); _bushes.SetData(_allLow); _lows = new Material(_far) { hideFlags = HideFlags.HideAndDontSave }; }
        int o = tile * Bushes; for (int i = 0; i < Bushes; i++) _allLow[o + i] = of != null && i < of.Length ? new Spot { at = of[i].at, scale = of[i].scale, what = What(layer(of[i]), of[i].yaw) } : default; _bushes.SetData(_allLow, o, o, Bushes); _lowOn?.Set(tile, _allLow, o, of != null ? Mathf.Min(of.Length, Bushes) : 0);
    }
    public void HideBush(int tile, int i, bool hide) { if (i >= Bushes) return; int o = tile * Bushes + i; _allLow[o].what = hide ? _allLow[o].what | 0x80000000u : _allLow[o].what & 0x7fffffffu; _one[0] = _allLow[o]; _bushes.SetData(_one, 0, o, 1); _lowOn?.Change(tile, i, _allLow[o]); }
    public void DrawBushes(Vector3 you)
    {
        if (_bushes == null) return; _lows.SetTexture(Id.Pics, _album); _lows.SetBuffer(Id.Spots, _bushes); _lows.SetVectorArray(Id.Frame, _frame); _lows.SetFloat(Id.Reach, BushReach); _lows.SetFloat("_Cut", 0.14f);      // small in the picture, its alpha is thin: at the cut of the trees they would be gone from 150 m on
        var with = new RenderParams(_lows) { worldBounds = new Bounds(you, new Vector3(2f * BushReach + 100f, 2000f, 2f * BushReach + 100f)), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, lightProbeUsage = LightProbeUsage.BlendProbes }; if (Card && _lowOn != null) _lowOn.Draw(_cam, _lows, with, _frame, BushReach); else Graphics.RenderPrimitives(with, MeshTopology.Triangles, 6, _allLow.Length);
    }

    // The same spots on the graphics card, without the empty places; sent when a piece of land comes, and one alone when it is hidden or shown
    sealed class Chosen : IDisposable
    {
        public readonly WorldPick<Spot> Pick; readonly int[][] _blocks; readonly int[] _n; readonly GraphicsBuffer _six; readonly Plane[] _view = new Plane[6]; bool _other = true; Vector4[] _frame; float _reach; readonly Action<CommandBuffer, ComputeShader, int> _set; static readonly Func<int, int> s_six = g => 6;
        public Chosen(ComputeShader c, int tiles) { Pick = new WorldPick<Spot>(c, "PickPictures", 20, 1, "Spot"); _blocks = new int[tiles][]; _n = new int[tiles]; _six = new GraphicsBuffer(GraphicsBuffer.Target.Index, 6, 4); _six.SetData(new[] { 0, 1, 2, 3, 4, 5 }); _set = (cmd, s, k) => { cmd.SetComputeVectorArrayParam(s, Id.Frame, _frame); cmd.SetComputeFloatParam(s, Id.Reach, _reach); }; }
        public void Set(int tile, Spot[] of, int from, int n) { if (_blocks[tile] != null) Pick.Drop(_blocks[tile]); _blocks[tile] = n > 0 ? Pick.Put(of, from, n, s => new Vector4(s.at.x, s.at.y, s.at.z, 0f)) : null; _n[tile] = n; _other = true; }
        public void Change(int tile, int i, Spot now) { if (_blocks[tile] != null && i < _n[tile]) Pick.Change(_blocks[tile], i, now); }
        public void Draw(Camera cam, Material m, RenderParams with, Vector4[] frame, float reach)
        {
            if (_other) { _other = false; Pick.Begin(); for (int t = 0; t < _blocks.Length; t++) if (_blocks[t] != null && !Pick.Full(_blocks[t])) { Pick.Ask(_blocks[t], 0u); Pick.Make(0, _n[t]); } }
            _frame = frame; _reach = reach; PlantCullFreeze.CullPlanes(cam, _view); if (!Pick.Pick(cam, PlantCullFreeze.CullEye(cam, cam.transform.position), _view, false, 0f, s_six, _set)) return; m.SetBuffer(Id.Spots, Pick.Out); Graphics.RenderPrimitivesIndexedIndirect(with, MeshTopology.Triangles, _six, Pick.Args, 1, 0);
        }
        public void Dispose() { Pick.Dispose(); _six.Dispose(); }
    }

    public void Dispose()
    {
        RenderPipelineManager.beginCameraRendering -= Begin; _spots.Dispose(); _bushes?.Dispose(); _treesOn?.Dispose(); _lowOn?.Dispose(); if (_lows != null) UnityEngine.Object.Destroy(_lows); if (_eye != null) { _eye.targetTexture = null; UnityEngine.Object.Destroy(_eye.gameObject); } foreach (var t in new[] { _film, _album }) { t.Release(); UnityEngine.Object.Destroy(t); } UnityEngine.Object.Destroy(_far); UnityEngine.Object.Destroy(_lay);
    }
}
