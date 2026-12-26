using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// GemsWater, what need not be done: maps nobody sees, tiles of the sea that lie under land; and the light off the water at half resolution.
public sealed partial class GemsWater
{
    [Header("Speed")]
    [Tooltip("Do not renew the water's maps while no water is in sight.")]
    public bool restUnseen = true;
    public bool InSight => _seen; public bool LightInSight => _lightSeen;   // the water itself; what it throws light on

    GemsSight _sight; bool _seen = true, _lightSeen = true, _stirRests; float _unseen; readonly Vector4[] _planes = new Vector4[6]; static readonly Plane[] s_planes = new Plane[6]; static readonly Vector3[] s_corners = new Vector3[4];
    GemsSight.Depths _depths; bool _asking; int _depthsAt = -1000; Vector3 _depthsFrom, _depthsWay; MeshRenderer[] _seaTiles; float _tilesDue;

    void LookOut(float dt)
    {
        var c = Camera.main; if (!restUnseen || c == null || _sight == null) { _seen = _lightSeen = true; _unseen = 0f; return; }
        AskDepths(c); var from = c.transform; GemsSight.Depths d = _depths;
        if (d != null && (Time.frameCount - _depthsAt > 12 || (from.position - _depthsFrom).sqrMagnitude > 1f || Vector3.Dot(from.forward, _depthsWay) < 0.97f)) d = null;   // too old to go by
        GeometryUtility.CalculateFrustumPlanes(c, s_planes); for (int i = 0; i < 6; i++) { var n = s_planes[i].normal; _planes[i] = new Vector4(n.x, n.y, n.z, s_planes[i].distance); }
        var view = new Bounds(from.position, Vector3.zero); c.CalculateFrustumCorners(new Rect(0f, 0f, 1f, 1f), c.farClipPlane, Camera.MonoOrStereoscopicEye.Mono, s_corners); foreach (var v in s_corners) view.Encapsulate(from.TransformPoint(v));
        bool was = _seen || _lightSeen; _seen = _close || _sight.Any(_planes, 0f, 1.5f, d, view);
        if (_seen) _lightSeen = true;
        else
        {
            // the light off it falls on what stands beside it, the further away the lower the sun
            var sun = RenderSettings.sun; float up = sun == null ? 0.5f : Mathf.Max(-sun.transform.forward.y, 0.05f), side = Mathf.Min(7f * Mathf.Sqrt(1f - Mathf.Min(up * up, 1f)) / up, 40f);
            _lightSeen = bounce > 0f && caustics > 0f && _sight.Any(_planes, side, 7f, d, view);
        }
        if (_overAt != null && _overAt.enabled && _overAt.isVisible) _seen = true;
        _unseen = _seen ? 0f : _unseen + dt; if (!was && (_seen || _lightSeen)) _causticTurn = 2;   // all three depths at once, they are old
    }

    // The farthest depths of the last frame, from the pyramid that the grass is culled with; if the renderer has none, nothing is taken to be hidden.
    void AskDepths(Camera c)
    {
        if (_asking || Time.frameCount % 3 != 0 || !SystemInfo.supportsAsyncGPUReadback || !GrassHiZFeature.TryGet(c, out var p)) return;
        int k = 0; while (k < p.mipCount - 1 && p.mips[k].z > 48f) k++;
        Vector4 m = p.mips[k]; float per = 2 << k;   // pixels per texel
        var d = new GemsSight.Depths { wide = (int)m.z, high = (int)m.w, viewProj = p.viewProj, reversed = p.reversedZ, flip = p.flipY, texelsWide = p.depthWidth / per, texelsHigh = p.depthHeight / per, far = new float[(int)m.z * (int)m.w] };
        int at = Time.frameCount; Vector3 from = c.transform.position, way = c.transform.forward; _asking = true;
        AsyncGPUReadback.Request(p.atlas, 0, (int)m.x, d.wide, (int)m.y, d.high, 0, 1, TextureFormat.RFloat, r =>
        {
            _asking = false; if (r.hasError) return;
            r.GetData<float>().CopyTo(d.far); _depths = d; _depthsAt = at; _depthsFrom = from; _depthsWay = way;
        });
    }

    // The sea lies under all the land too: its tiles are only drawn where some of it is above the ground.
    void HideTiles(Vector3 eye, bool moved, float dt)
    {
        _tilesDue -= dt; if (_sight == null || !moved && _tilesDue > 0f) return; _tilesDue = 0.5f;
        if (_seaTiles == null) _seaTiles = _sea.GetComponentsInChildren<MeshRenderer>(true);
        foreach (var t in _seaTiles) { Bounds b = t.bounds; bool off = !_sight.Sea(b.min.x, b.min.z, b.max.x, b.max.z); if (t.forceRenderingOff != off) t.forceRenderingOff = off; }
        bool dry = !_sight.Near(new Vector2(eye.x, eye.z), kNearHalf + 1f); if (_near.gameObject.activeSelf == dry) _near.gameObject.SetActive(!dry);
    }

    // No water within reach of the square that ripples: it waits, still.
    void RestStir()
    {
        if (!_stirRests) { _stirRests = true; Wipe(_stir[0]); }
        foreach (var b in _bodies) if (Time.frameCount - b.Value.seen > 3) _gone.Add(b.Key); else b.Value.was = b.Value.now;
        foreach (var k in _gone) _bodies.Remove(k); _gone.Clear();
        _splash?.Landed(_time, _drips, 0); _dripCount = 0; _stirDue = 0f;
    }

    // ---- the light off the water (GemsCaustics.shader, passes 1 and 2): worked out for every fourth pixel, then laid on all of them, each taking it from those at its own depth
    BouncePass _bouncePass; bool _bouncing;
    sealed class BouncePass : ScriptableRenderPass
    {
        public Material material;
        static readonly int kHalf = Shader.PropertyToID("_GemsHalf"), kHalfSize = Shader.PropertyToID("_GemsHalfSize"); static readonly MaterialPropertyBlock s_with = new MaterialPropertyBlock();
        sealed class Data { public Material material; public TextureHandle half; public Vector4 size; }
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var res = frame.Get<UniversalResourceData>(); if (material == null || res.isActiveTargetBackBuffer) return;
            var desc = frame.Get<UniversalCameraData>().cameraTargetDescriptor; int w = (desc.width + 1) / 2, h = (desc.height + 1) / 2;
            var half = graph.CreateTexture(new TextureDesc(w, h) { name = "Gems light off the water", format = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16_SFloat, clearBuffer = true, clearColor = Color.clear, filterMode = FilterMode.Point });
            var size = new Vector4(desc.width, desc.height, w, h);
            using (var b = graph.AddRasterRenderPass<Data>("Gems light off the water", out var d))
            {
                d.material = material; d.size = size; b.SetRenderAttachment(half, 0); b.UseAllGlobalTextures(true);
                b.SetRenderFunc(static (Data d, RasterGraphContext c) => { s_with.Clear(); s_with.SetVector(kHalfSize, d.size); c.cmd.DrawProcedural(Matrix4x4.identity, d.material, 1, MeshTopology.Triangles, 3, 1, s_with); });
            }
            using (var b = graph.AddRasterRenderPass<Data>("Gems light laid on", out var d))
            {
                d.material = material; d.size = size; d.half = half; b.UseTexture(half); b.SetRenderAttachment(res.activeColorTexture, 0, AccessFlags.ReadWrite); b.UseAllGlobalTextures(true);
                b.SetRenderFunc(static (Data d, RasterGraphContext c) => { s_with.Clear(); s_with.SetVector(kHalfSize, d.size); s_with.SetTexture(kHalf, d.half); c.cmd.DrawProcedural(Matrix4x4.identity, d.material, 2, MeshTopology.Triangles, 3, 1, s_with); });
            }
        }
    }
    static readonly int kAround = Shader.PropertyToID("_GemsAround"); readonly Vector4[] _around = new Vector4[6]; static readonly Color[] s_around = new Color[6];
    static readonly Vector3[] s_ways = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
    void Bounce(Camera c)
    {
        if (!_bouncing || _bouncePass == null || c == _eye || c.cameraType != CameraType.Game && c.cameraType != CameraType.SceneView || (c.cullingMask & 1 << WaterLayer) == 0) return;
        RenderSettings.ambientProbe.Evaluate(s_ways, s_around); for (int i = 0; i < 6; i++) _around[i] = s_around[i];
        _bounceMat.SetVectorArray(kAround, _around); c.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(_bouncePass);
    }
}
