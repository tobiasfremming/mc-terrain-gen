using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// The far plants of a lab: beyond a few times its height a plant is one card with a picture of itself, and its ShrubSystem does nothing for it (SetFar).
// The way of the World scene's WorldTreePictures (8 sides, level and from above, by the same shaders), for any number of ShrubSystems that come and go: albums of 16 plants, made when needed, small pictures for small plants.
public sealed class PlantPictures : IDisposable
{
    public const int Layers = 16, Views = 8, Rows = 2, Finer = 4; const float kTall = 5f; static readonly float[] kPitch = { 6f, 40f }; static readonly Vector3 kStudio = new Vector3(0f, -4000f, 0f);
    // Metres from the eye where the card takes over. Never within the sun's shadows (50 m): a card casts none
    public static float From(float high) => Mathf.Clamp(8f * high, 55f, 130f);

    struct Spot { public Vector3 at; public float scale; public uint what; }        // as WorldTree.shader reads it: layer | yaw << 16 (256 to the round) | hidden << 31
    sealed class Album
    {
        public bool tall; public Vector2Int cell; public Material card; public RenderTexture film, pictures; public readonly Vector4[] frame = new Vector4[64]; public readonly bool[] used = new bool[Layers];
        public Spot[] spots = new Spot[64]; public int count; public GraphicsBuffer buffer; public bool changed; public readonly Stack<int> free = new Stack<int>();
        public void Dispose() { buffer?.Dispose(); foreach (var t in new[] { film, pictures }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); } UnityEngine.Object.Destroy(card); }
    }
    sealed class Shape { public ShrubSystem system; public object owner; public bool shown = true; public int variant, layer, taken; public Album album; public bool ready; }      // no system: asleep
    sealed class Plant { public Shape shape; public int id, spot; public Vector3 middle; public float from; public bool away; }

    readonly Shader _far, _lay; readonly Material _laying; readonly Camera _cam, _eye; readonly Pass _pass; bool _taking; int _standing = -1; Shape _now;
    readonly List<Album> _albums = new List<Album>(); readonly List<Shape> _shapes = new List<Shape>(); readonly List<Plant> _plants = new List<Plant>();
    [Tooltip("Off: every plant is drawn in full, however far.")] public bool on = true;
    public int Away { get; private set; } public int Waiting { get; private set; } public int Plants => _plants.Count;

    // Null when the two shaders are not in the project
    public static PlantPictures Make(Camera cam) { var far = Shader.Find("MarchingCubes/World Tree"); var lay = Shader.Find("Hidden/MarchingCubes/World Tree Picture"); return far == null || lay == null || cam == null ? null : new PlantPictures(far, lay, cam); }
    PlantPictures(Shader far, Shader lay, Camera cam)
    {
        _far = far; _lay = lay; _cam = cam; _laying = new Material(_lay) { hideFlags = HideFlags.HideAndDontSave };
        var g = new GameObject("Plant picture camera") { hideFlags = HideFlags.HideAndDontSave }; _eye = g.AddComponent<Camera>(); _eye.enabled = false; _eye.orthographic = true; _eye.clearFlags = CameraClearFlags.SolidColor; _eye.backgroundColor = Color.clear; _eye.allowMSAA = false; _eye.allowHDR = true; _eye.nearClipPlane = 0.5f;
        var u = _eye.GetUniversalAdditionalCameraData(); u.renderPostProcessing = false; u.renderShadows = false; u.antialiasing = AntialiasingMode.None;
        _pass = new Pass { renderPassEvent = RenderPassEvent.AfterRenderingOpaques, requiresIntermediateTexture = true, lay = _laying }; _pass.ConfigureInput(ScriptableRenderPassInput.Depth); RenderPipelineManager.beginCameraRendering += Begin;
    }

    // ---- who stands where
    public void Stand(ShrubSystem system, int id, int variant, Vector3 at, Quaternion rot, float scale)
    {
        if (system == null || id < 0) return; var s = _shapes.Find(q => q.system == system && q.variant == variant); var d = system.Variant(variant); if (d == null) return;
        if (s == null) { s = new Shape { system = system, variant = variant }; Place(s, d.Bounds, d.Height); _shapes.Add(s); }
        var a = s.album; int k = a.free.Count > 0 ? a.free.Pop() : a.count++; if (k >= a.spots.Length) Array.Resize(ref a.spots, 2 * a.spots.Length); float yaw = rot.eulerAngles.y;
        a.spots[k] = new Spot { at = at, scale = scale, what = (uint)s.layer | ((uint)Mathf.RoundToInt(Mathf.Repeat(yaw, 360f) * 256f / 360f) & 255u) << 16 | 0x80000000u }; a.changed = true;
        _plants.Add(new Plant { shape = s, id = id, spot = k, middle = at + new Vector3(0f, 0.5f * d.Height * scale, 0f), from = From(d.Height * scale) });
    }
    // All of them are gone (the owner removes the instances); the pictures stay
    public void Clear() { foreach (var p in _plants) Leave(p); _plants.Clear(); }
    // The system is about to be disposed of
    public void Drop(ShrubSystem system)
    {
        for (int i = _plants.Count - 1; i >= 0; i--) if (_plants[i].shape.system == system) { Leave(_plants[i]); _plants.RemoveAt(i); }
        for (int i = _shapes.Count - 1; i >= 0; i--) if (_shapes[i].system == system) { if (_shapes[i] == _now) { _standing = -1; _now = null; } _shapes[i].album.used[_shapes[i].layer] = false; _shapes.RemoveAt(i); }
    }
    // Every plant of the system is a picture now
    public bool AllAway(ShrubSystem system)
    {
        bool any = false; foreach (var s in _shapes) if (s.system == system) { if (!s.ready) return false; any = true; }
        if (any) foreach (var p in _plants) if (p.shape.system == system && !p.away) return false; return any && on;
    }
    // The system goes, its plants stay as pictures until owner wakes them with another one: the same variants in the same order, ids in the order
    // the plants were given to Stand
    public void Sleep(ShrubSystem system, object owner) { foreach (var s in _shapes) if (s.system == system) { s.system = null; s.owner = owner; s.shown = true; } }
    public void Show(object owner, bool shown) { foreach (var s in _shapes) if (s.system == null && s.owner == owner) s.shown = shown; }
    public void Wake(object owner, ShrubSystem system, List<int> ids)
    {
        int n = 0; foreach (var p in _plants) if (p.shape.system == null && p.shape.owner == owner && n < ids.Count) p.id = ids[n++];
        foreach (var s in _shapes) if (s.system == null && s.owner == owner) { s.system = system; s.owner = null; }
    }
    static void Leave(Plant p) { var a = p.shape.album; a.spots[p.spot] = default; a.free.Push(p.spot); a.changed = true; }

    void Place(Shape s, Bounds b, float high)
    {
        bool tall = high >= kTall; var a = _albums.Find(q => q.tall == tall && Array.IndexOf(q.used, false) >= 0);
        if (a == null)
        {
            a = new Album { tall = tall, cell = tall ? new Vector2Int(128, 176) : new Vector2Int(64, 88), card = new Material(_far) { hideFlags = HideFlags.HideAndDontSave } }; a.card.SetFloat("_Cut", tall ? 0.3f : 0.18f);      // small in the picture, their alpha is thin
            var d = new RenderTextureDescriptor(a.cell.x * Views, a.cell.y * Rows, RenderTextureFormat.ARGB32, 0, 5) { dimension = TextureDimension.Tex2DArray, volumeDepth = Layers, sRGB = true, useMipMap = true, autoGenerateMips = false }; a.pictures = new RenderTexture(d) { name = "Plant pictures", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave }; a.pictures.Create(); _albums.Add(a);
        }
        s.album = a; s.layer = Array.IndexOf(a.used, false); a.used[s.layer] = true; float r = 0f; foreach (float x in new[] { b.min.x, b.max.x }) foreach (float z in new[] { b.min.z, b.max.z }) r = Mathf.Max(r, new Vector2(x, z).magnitude); r = Mathf.Min(r, 1.15f * Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x), Mathf.Abs(b.min.z), Mathf.Abs(b.max.z))); float low = Mathf.Min(0f, Mathf.Max(b.min.y, -0.5f)); a.frame[s.layer] = new Vector4(r, 0.5f * (low + b.max.y), b.max.y - low, 0f);
    }

    // ---- each frame, before the systems tick
    public void Update()
    {
        if (_cam == null) return; Waiting = 0; Shape next = null; foreach (var s in _shapes) if (!s.ready) { Waiting++; if (next == null || s == _now) next = s; } if (on && next != null) Picture(next);
        Vector3 you = _cam.transform.position; Away = 0;
        foreach (var p in _plants)
        {
            if (p.shape.system == null)      // asleep: a picture however near, until its owner has built it again
            {
                bool seen = p.shape.shown; if (seen) Away++; if (seen == p.away) continue; p.away = seen; ref var v = ref p.shape.album.spots[p.spot].what; v = seen ? v & 0x7fffffffu : v | 0x80000000u; p.shape.album.changed = true; continue;
            }
            float d = (p.middle - you).sqrMagnitude, f = p.away ? 0.96f * p.from : p.from; bool there = p.shape.system.Stands(p.id), away = there && on && p.shape.ready && p.shape.system.drawEnabled && d > f * f;      // a little nearer on the way back: no flicker at the edge
            if (there) away = p.shape.system.SetFar(p.id, away); if (away) Away++; if (away == p.away) continue; p.away = away; ref var w = ref p.shape.album.spots[p.spot].what; w = away ? w & 0x7fffffffu : w | 0x80000000u; p.shape.album.changed = true;
        }
        if (on && Away > 0) Draw(you);
    }
    const float kReach = 2000f;
    void Draw(Vector3 you)
    {
        foreach (var a in _albums)
        {
            if (a.count == 0) continue; if (a.buffer == null || a.buffer.count < a.spots.Length) { a.buffer?.Dispose(); a.buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, a.spots.Length, 20); a.changed = true; } if (a.changed) { a.buffer.SetData(a.spots); a.changed = false; }
            a.card.SetTexture("_Pictures", a.pictures); a.card.SetBuffer("_Spots", a.buffer); a.card.SetVectorArray("_Frame", a.frame); a.card.SetFloat("_Reach", kReach);
            Graphics.RenderPrimitives(new RenderParams(a.card) { worldBounds = new Bounds(you, new Vector3(2f * kReach, 1500f, 2f * kReach)), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, lightProbeUsage = LightProbeUsage.BlendProbes }, MeshTopology.Triangles, 6, a.count);
        }
    }

    // ---- taking the pictures: one plant after the other is set up far below the ground, eight sides a frame
    void Picture(Shape s)
    {
        var sys = s.system; bool drew = sys.drawEnabled, blobs = sys.drawBlobs, extra = ShrubRenderer.ExtraCameras; sys.drawEnabled = true; sys.drawBlobs = false;      // of the leaves themselves
        ShrubRenderer.ExtraCameras = true;
        try
        {
            if (_standing < 0) { _standing = sys.AddInstance(s.variant, kStudio, Quaternion.identity, 1f); s.taken = 0; if (_standing < 0) { _shapes.Remove(s); _shapes.Add(s); return; } _now = s; sys.Tick(0f); }
            else Take(s, 8);
            if (s.taken < Views * Rows) return; sys.RemoveInstance(_standing); _standing = -1; _now = null; sys.Tick(0f); s.album.pictures.GenerateMips(); s.ready = true;
            if (Waiting == 1) foreach (var a in _albums) if (a.film != null) { a.film.Release(); UnityEngine.Object.Destroy(a.film); a.film = null; }      // large, and only for this
        }
        finally { sys.drawEnabled = drew; sys.drawBlobs = blobs; ShrubRenderer.ExtraCameras = extra; }
    }
    static readonly string[] kStill = { "_SkyWet", "_SkyWetArea", "_SnowHere", "_SnowArea" };
    void Take(Shape s, int many)
    {
        var a = s.album; if (a.film == null) { a.film = new RenderTexture(a.cell.x * Finer, a.cell.y * Finer, 24, RenderTextureFormat.ARGBHalf) { name = "Plant film", hideFlags = HideFlags.HideAndDontSave }; a.film.Create(); } _eye.targetTexture = a.film;
        var sun = RenderSettings.sun; var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None); var lit = Array.ConvertAll(lights, l => l.enabled); foreach (var l in lights) l.enabled = false; var probe = RenderSettings.ambientProbe; var mode = RenderSettings.ambientMode; bool fog = RenderSettings.fog; var even = new SphericalHarmonicsL2(); even.AddAmbientLight(Color.white); var was = Array.ConvertAll(kStill, q => Shader.GetGlobalVector(q)); float load = Shader.GetGlobalFloat("_TreeSnow");
        try
        {
            RenderSettings.ambientMode = AmbientMode.Custom; RenderSettings.ambientProbe = even; RenderSettings.fog = false; foreach (var q in kStill) Shader.SetGlobalVector(q, Vector4.zero); Shader.SetGlobalFloat("_TreeSnow", 0f); _taking = true; _pass.album = a.pictures; _pass.layer = s.layer; var f = a.frame[s.layer];
            for (int i = 0; i < many && s.taken < Views * Rows; i++, s.taken++)
            {
                int view = s.taken % Views, row = s.taken / Views; float yaw = view * 2f * Mathf.PI / Views, p = kPitch[row] * Mathf.Deg2Rad; var to = new Vector3(Mathf.Cos(p) * Mathf.Sin(yaw), Mathf.Sin(p), Mathf.Cos(p) * Mathf.Cos(yaw)); var half = 1.05f * new Vector2(f.x, 0.5f * f.z * Mathf.Cos(p) + f.x * Mathf.Sin(p)); float back = f.x + f.z + 12f;      // half: as WorldTree.shader's half2
                _eye.transform.SetPositionAndRotation(kStudio + new Vector3(0f, f.y, 0f) + to * back, Quaternion.LookRotation(-to, Vector3.up)); _eye.orthographicSize = half.y; _eye.aspect = half.x / half.y; _eye.farClipPlane = 2f * back; _pass.cell = new Vector4(view * a.cell.x, row * a.cell.y, a.cell.x, a.cell.y); _eye.Render();
            }
        }
        finally { _taking = false; for (int i = 0; i < kStill.Length; i++) Shader.SetGlobalVector(kStill[i], was[i]); Shader.SetGlobalFloat("_TreeSnow", load); RenderSettings.ambientMode = mode; RenderSettings.ambientProbe = probe; RenderSettings.fog = fog; for (int i = 0; i < lights.Length; i++) lights[i].enabled = lit[i]; RenderSettings.sun = sun; _eye.targetTexture = null; }
    }
    void Begin(ScriptableRenderContext _, Camera c) { if (_taking && c == _eye) c.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(_pass); }

    sealed class Pass : ScriptableRenderPass
    {
        public Material lay; public RenderTexture album; public int layer; public Vector4 cell; sealed class Data { public Material lay; public RenderTexture album; public int layer; public Vector4 cell; public TextureHandle colour, depth; }
        static readonly int kColour = Shader.PropertyToID("_Colour"), kDepth = Shader.PropertyToID("_Deep"), kCell = Shader.PropertyToID("_Cell");
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var r = frame.Get<UniversalResourceData>(); using var b = graph.AddUnsafePass<Data>("Plant picture", out var d); d.lay = lay; d.album = album; d.layer = layer; d.cell = cell; d.colour = r.activeColorTexture; d.depth = r.activeDepthTexture; b.UseTexture(d.colour); b.UseTexture(d.depth); b.AllowPassCulling(false);
            b.SetRenderFunc(static (Data a, UnsafeGraphContext c) => { var cmd = CommandBufferHelpers.GetNativeCommandBuffer(c.cmd); cmd.SetRenderTarget(new RenderTargetIdentifier(a.album, 0, CubemapFace.Unknown, a.layer)); cmd.SetGlobalTexture(kColour, a.colour); cmd.SetGlobalTexture(kDepth, a.depth); cmd.SetGlobalVector(kCell, a.cell); cmd.DrawProcedural(Matrix4x4.identity, a.lay, 0, MeshTopology.Triangles, 3); });
        }
    }

    public void Dispose()
    {
        RenderPipelineManager.beginCameraRendering -= Begin; foreach (var a in _albums) a.Dispose(); _albums.Clear(); _shapes.Clear(); _plants.Clear(); if (_eye != null) { _eye.targetTexture = null; UnityEngine.Object.Destroy(_eye.gameObject); } UnityEngine.Object.Destroy(_laying);
    }
}
