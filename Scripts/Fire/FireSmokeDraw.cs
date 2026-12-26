using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Draws FireSmoke's columns, the sparks and the small flames of far fires (Resources/Fire/FireSmoke.shader). Called by FireRenderer in its pass: Begin, Smoke(behind), fires, Smoke(before), Sparks.
public static class FireSmokeDraw
{
    [Tooltip("Rays a frame for smoke; pieces lie over each other, so this counts them all.")]
    public static int RayBudget = 420000, RiseBudget = 160000, BlastBudget = 170000;      // the smoke fluid's march is the dearer one
    [Tooltip("Steps across a radius, and most steps in one piece.")]
    public static float Fine = 4f, Most = 14f;
    [Tooltip("Pixels between two puffs, below which they are drawn as one.")]
    public static float Apart = 5f;

    static readonly List<SmokeColumn.Seen> s_puffs = new List<SmokeColumn.Seen>(); static readonly List<Vector2> s_pieces = new List<Vector2>(); static readonly SmokeTiles s_tiles = new SmokeTiles(); static float s_fire;        // s_fire: m to the nearest flames; the smoke behind them is drawn before them
    static GraphicsBuffer s_puffBuffer, s_orderBuffer, s_tileBuffer, s_sparkBuffer; static RenderTexture s_noise; static ComputeShader s_noiseShader; static Material s_mat; static MaterialPropertyBlock s_block, s_layBlock, s_sparkBlock; static bool s_noiseMade;
    static Camera s_cam; static TextureHandle s_colour, s_depth; static int s_w, s_h, s_scale; static bool s_ready; static Vector4 s_o, s_x, s_y, s_depthParams, s_sun, s_sunTo, s_sky, s_ground; static Vector3 s_eye; static float s_pixel;
    static readonly FireSparks.Spark[] s_sent = new FireSparks.Spark[FireSparks.Most + 2 * kFar + kTrees]; const int kFar = 32, kTrees = 64; static int s_sparks, s_far;
    static readonly Vector3[] s_dirs = { Vector3.up, Vector3.down }; static readonly Color[] s_amb = new Color[2]; static readonly Plane[] s_planes = new Plane[6];
    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int k_puffs = Id("_Puffs"), k_order = Id("_Order"), k_first = Id("_First"), k_noise = Id("_SmokeNoise"), k_sun = Id("_SmokeSun"), k_sunTo = Id("_SmokeSunTo"), k_sky = Id("_SmokeSky"), k_ground = Id("_SmokeGround"), k_step = Id("_SmokeStep"), k_o = Id("_RayO"), k_x = Id("_RayX"), k_y = Id("_RayY"), k_eye = Id("_SmokeEye"),
        k_params = Id("_DepthParams"), k_screen = Id("_SmokeScreen"), k_depth = Id("_FireDepth"), k_tex = Id("_SmokeTex"), k_sparks = Id("_Sparks"), k_look = Id("_SparkLook"), k_view = Id("_SmokeViewProj"), k_out = Id("_Out2"), k_tiles = Id("_Tiles"), k_tile = Id("_SmokeTile"), k_layer = Id("_SmokeLayer"), k_layerAt = Id("_SmokeLayerAt");

    // Make, a little at a time for the warming: the shader, the material, a pass, the noise's shader, the noise. False: come again in the next picture.
    static ResourceRequest s_ask, s_askNoise;
    internal static bool MakeSome()
    {
        if (s_mat == null) { s_ask ??= Resources.LoadAsync<Shader>("Fire/FireSmoke"); if (!s_ask.isDone) return false; var sh = s_ask.asset as Shader; if (sh == null || !sh.isSupported) return false; s_mat = CoreUtils.CreateEngineMaterial(sh); return false; }
#if UNITY_EDITOR
        for (int i = 0; i < 10; i++) if (!UnityEditor.ShaderUtil.IsPassCompiled(s_mat, i)) { UnityEditor.ShaderUtil.CompilePass(s_mat, i); return false; }
#endif
        if (s_noiseShader == null) { s_askNoise ??= Resources.LoadAsync<ComputeShader>("Fire/FireSmokeNoise"); if (s_askNoise.isDone) s_noiseShader = s_askNoise.asset as ComputeShader; return false; }
        return Make();
    }
    internal static bool Make()
    {
        if (s_mat == null) { var sh = Resources.Load<Shader>("Fire/FireSmoke"); if (sh == null || !sh.isSupported) return false; s_mat = CoreUtils.CreateEngineMaterial(sh); }
#if UNITY_EDITOR
        bool all = true; for (int i = 0; i < 10; i++) if (!UnityEditor.ShaderUtil.IsPassCompiled(s_mat, i)) { UnityEditor.ShaderUtil.CompilePass(s_mat, i); all = false; } if (!all) return false;
#endif
        if (s_noiseShader == null) s_noiseShader = Resources.Load<ComputeShader>("Fire/FireSmokeNoise"); if (s_noiseShader == null) return false; int k = s_noiseShader.FindKernel("CSSmokeNoise"); if (!s_noiseShader.IsSupported(k)) return false;
        if (s_noise == null || !s_noise.IsCreated())
        {
            if (s_noise == null) s_noise = new RenderTexture(64, 64, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "Smoke noise", dimension = TextureDimension.Tex3D, volumeDepth = 64, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            s_noise.Create(); s_noiseMade = false;
        }
        if (!s_noiseMade) { s_noiseShader.SetTexture(k, k_out, s_noise); s_noiseShader.Dispatch(k, 16, 16, 16); s_noiseMade = true; }
        s_block ??= new MaterialPropertyBlock(); s_layBlock ??= new MaterialPropertyBlock(); s_sparkBlock ??= new MaterialPropertyBlock(); return true;
    }
    static void Room(ref GraphicsBuffer b, int count, int stride) { if (b != null && b.count >= count && b.IsValid()) return; b?.Dispose(); b = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(Mathf.Max(64, count)), stride); }
    internal static void Release()
    {
        s_puffBuffer?.Dispose(); s_orderBuffer?.Dispose(); s_tileBuffer?.Dispose(); s_sparkBuffer?.Dispose(); s_puffBuffer = s_orderBuffer = s_tileBuffer = s_sparkBuffer = null; s_ready = false;
        if (s_noise != null) { s_noise.Release(); CoreUtils.Destroy(s_noise); s_noise = null; } CoreUtils.Destroy(s_mat); s_mat = null;
    }

    // Light on smoke in general, for the smoke inside a fire's box as well.
    static void Light(UniversalLightData lights)
    {
        s_sun = Vector4.zero; s_sunTo = new Vector4(0f, 1f, 0f, 0f);
        int m = lights.mainLightIndex; if (m >= 0 && m < lights.visibleLights.Length) { var l = lights.visibleLights[m]; Color c = l.finalColor; s_sun = new Vector4(c.r, c.g, c.b, 0f); s_sunTo = -l.localToWorldMatrix.GetColumn(2); }
        var mode = RenderSettings.ambientMode; float k = RenderSettings.ambientIntensity;
        if (mode == AmbientMode.Flat) s_amb[0] = s_amb[1] = RenderSettings.ambientLight.linear; else if (mode == AmbientMode.Trilight) { s_amb[0] = RenderSettings.ambientSkyColor.linear; s_amb[1] = RenderSettings.ambientGroundColor.linear; }
        else { RenderSettings.ambientProbe.Evaluate(s_dirs, s_amb); if (mode == AmbientMode.Skybox) { s_amb[0] *= k; s_amb[1] *= k; } }
        s_sky = Vector4.Max(Vector4.zero, (Vector4)s_amb[0]); s_ground = Vector4.Max(Vector4.zero, (Vector4)s_amb[1]);
        if (mode == AmbientMode.Flat) s_ground = 0.6f * s_ground;
    }
    // ---- lamps near by: torches, camp fires, other blasts ----
    static readonly List<SmokeLamps.Lamp> s_lamps = new List<SmokeLamps.Lamp>(); static int s_lampsAt = -9; static readonly Vector4[] s_colAt = new Vector4[kColumnLamps], s_colLight = new Vector4[kColumnLamps]; const int kColumnLamps = 8;
    internal static List<SmokeLamps.Lamp> Lamps { get { if (Time.frameCount - s_lampsAt > 3) s_lamps.Clear(); return s_lamps; } }
    internal static float LampMost => 5f / FireEye.Exposure;        // near a lamp smoke is as bright as the eye bears and no brighter
    static readonly int k_exposure = Id("_SkyExposure"); internal static float SkyExposure => Shader.GetGlobalVector(k_exposure).x;
    static void Gather(Camera cam, UniversalLightData lights)
    {
        if (cam.cameraType != CameraType.Game && Time.frameCount - s_lampsAt <= 3) return; s_lampsAt = Time.frameCount; s_lamps.Clear(); var all = lights.visibleLights;
        for (int i = 0; i < all.Length; i++)
        {
            var l = all[i]; bool spot = l.lightType == LightType.Spot; if (i == lights.mainLightIndex || !spot && l.lightType != LightType.Point || l.range < 0.1f) continue; Color c = l.finalColor; if (Mathf.Max(c.r, Mathf.Max(c.g, c.b)) * FireEye.Exposure < 0.02f) continue;
            var own = l.light; float outer = Mathf.Cos(0.5f * Mathf.Deg2Rad * l.spotAngle), inner = spot && own != null ? Mathf.Cos(0.5f * Mathf.Deg2Rad * own.innerSpotAngle) : 1f, k = 1f / Mathf.Max(0.001f, inner - outer);
            s_lamps.Add(new SmokeLamps.Lamp { at = l.localToWorldMatrix.GetColumn(3), light = new Vector3(c.r, c.g, c.b), way = l.localToWorldMatrix.GetColumn(2), reach = l.range, a = spot ? -outer * k : 1f, b = spot ? k : 0f, own = own });
        }
    }
    // What other lamps than its own fire's give each puff of the columns, and where from.
    static void Others()
    {
        Vector3 flash = SmokeLamps.Flash; float bright = SmokeLamps.Most3(flash); if (s_puffs.Count == 0 || s_lamps.Count == 0 && bright <= 0f) return; int n = 0; System.Span<float> much = stackalloc float[kColumnLamps];
        foreach (var l in s_lamps)
        {
            if (l.b > 0f) continue; float off = Mathf.Max(1f, (l.at - s_eye).magnitude - l.reach), k = SmokeLamps.Most3(l.light) * l.reach / off; int j = n; if (n < kColumnLamps) n++; else { j = 0; for (int q = 1; q < kColumnLamps; q++) if (much[q] < much[j]) j = q; if (much[j] >= k) continue; }
            much[j] = k; s_colAt[j] = new Vector4(l.at.x, l.at.y, l.at.z, l.reach); s_colLight[j] = l.light;
        }
        float most = LampMost;
        for (int i = 0; i < s_puffs.Count; i++)
        {
            var p = s_puffs[i]; Vector3 at = p.at, sum = Vector3.zero, from = Vector3.zero; float all = 0f, own = p.lamp.w > 2f ? 0f : 1f + 1.2f / Mathf.Sqrt(Mathf.Max(p.lamp.w, 0.01f));       // its own fire's lamps stand so near its place
            for (int j = 0; j < n; j++)
            {
                Vector3 to = (Vector3)s_colAt[j] - at; float reach = s_colAt[j].w, dd = to.sqrMagnitude; if (dd >= reach * reach || ((Vector3)s_colAt[j] - (Vector3)p.lamp).sqrMagnitude < own * own) continue;
                Vector3 e = (Vector3)s_colLight[j] * (SmokeLamps.Edge(dd, reach) / (dd + p.at.w * p.at.w + 0.1f)); float m = SmokeLamps.Most3(e); sum += e; all += m; from += to * (m / Mathf.Sqrt(dd + 0.01f));
            }
            if (bright > 0f) { all += bright; from += bright * SmokeLamps.ToFlash(at); }
            if (all <= 0f) continue; sum *= most / (most + SmokeLamps.Most3(sum)); if (bright > 0f) sum += flash; from /= all; p.other = sum; p.from = from; s_puffs[i] = p;
        }
    }
    static Vector3 Colour(Vector3 kind) => kind.x * SmokeColumn.Colours[0] + kind.y * SmokeColumn.Colours[1] + kind.z * SmokeColumn.Colours[2];
    internal static RenderTexture Noise => s_noise;
    internal static Vector3 ToSun => s_sunTo;
    // A big fire's lamp is strong for the sake of the ground far off; the smoke beside it is as bright as the eye bears and no brighter.
    internal static Vector3 Tame(Vector3 glow) { float g = Mathf.Max(glow.x, glow.y, glow.z) * FireEye.Exposure, most = 45f; return g <= most ? glow : glow * ((most + 12f * Mathf.Log(g / most)) / g); }
    internal static Vector4 LampInBox(Vector3 kind, Vector3 glow) => Vector3.Scale(Colour(kind), 0.23f * Tame(glow));
    internal static Vector4 InBox(Vector3 kind)
    {
        Vector3 c = Colour(kind); Vector4 e = 0.4f * (s_sky + s_ground) + 0.35f * s_sun; return new Vector4(c.x * e.x, c.y * e.y, c.z * e.z, 0f);
    }

    internal static void Begin(Camera cam, UniversalCameraData cd, UniversalResourceData res, UniversalLightData lights, float nearestFire)
    {
        Light(lights); Gather(cam, lights); s_ready = false; s_pieces.Clear(); s_rises.Clear(); s_booms.Clear(); s_tiles.Clear(); s_sparks = s_far = s_shocks = 0; if (!Make()) return;
        s_cam = cam; s_colour = res.activeColorTexture; s_depth = res.cameraDepthTexture; s_w = cd.cameraTargetDescriptor.width; s_h = cd.cameraTargetDescriptor.height;
        Matrix4x4 p = cam.projectionMatrix, c = cam.cameraToWorldMatrix; s_eye = c.GetColumn(3); s_pixel = 2f / (p.m11 * s_h);
        Vector3 right = (Vector3)c.GetColumn(0) / p.m00, up = (Vector3)c.GetColumn(1) / p.m11, forward = (Vector3)c.GetColumn(0) * (p.m02 / p.m00) + (Vector3)c.GetColumn(1) * (p.m12 / p.m11) - (Vector3)c.GetColumn(2);
        s_o = forward - right - up; s_x = right * (2f / s_w); s_y = up * (2f / s_h); s_depthParams = SkyAir.DepthParams(cam.nearClipPlane, cam.farClipPlane, SystemInfo.usesReversedZBuffer);

        s_scale = 2; s_clouds.Clear(); foreach (var b in FireBlast.All) s_clouds.Add(b); foreach (var q in FireBlast.AllPlumes) if (q.Shown > 0f) s_clouds.Add(q.boom);
        // explosions and the plumes of large fires, the furthest first
        foreach (var b in s_clouds)
        {
            if (!b.Cloud && !b.Cover) continue; Vector3 mid = b.Cloud ? FireBlast.Middle(b) : b.at; float away = (mid - s_eye).magnitude, wide = b.Cloud ? FireBlast.Across(b) : 2f * b.CoverWide; if (!GeometryUtility.TestPlanesAABB(Planes(cam), new Bounds(mid, b.plume != null ? 1.9f * wide * Vector3.one : new Vector3(wide, 1.5f * wide, wide)))) continue; int k = 0; while (k < s_booms.Count && s_booms[k].away > away) k++; s_booms.Insert(k, new Booming { boom = b, away = away, behind = away > nearestFire && !(b.plume != null && Holds(b.plume, nearestFire)) });
            if (!b.Cloud) continue; float px = 1f / (s_pixel * Mathf.Max(0.3f * wide, away - 0.4f * wide)), seen = Mathf.Min((float)s_w * s_h, 0.8f * wide * wide * px * px); s_scale = Mathf.Max(s_scale, FireRenderer.ScaleFor((long)seen, BlastBudget));
        }
        if (FireSmoke.Any || FireBlast.Any) { FireSmoke.One.Show(s_puffs, s_pieces, s_eye, Apart * s_pixel); Others(); }
        if (s_pieces.Count > 0)
        {
            // only what is in sight, and how much of the picture it takes
            GeometryUtility.CalculateFrustumPlanes(cam, s_planes); s_planes[5] = s_planes[4]; float area = 0f, all = (float)s_w * s_h; int n = 0;
            for (int i = 0; i < s_pieces.Count; i++)
            {
                int k = (int)s_pieces[i].x; Vector3 a = s_puffs[k].at, b = s_puffs[k + 1].at; float r = 1.32f * Mathf.Max(s_puffs[k].at.w, s_puffs[k + 1].at.w), away = s_pieces[i].y; var box = new Bounds(a, Vector3.zero); box.Encapsulate(b); box.Expand(2f * r); if (!GeometryUtility.TestPlanesAABB(s_planes, box)) continue;
                float px = 1f / (s_pixel * Mathf.Max(0.5f, away - r)); area += Mathf.Min(all, 2f * r * px * ((b - a).magnitude + 1.2f * r) * px); s_pieces[n++] = s_pieces[i];
            }
            s_pieces.RemoveRange(n, s_pieces.Count - n); s_scale = Mathf.Max(s_scale, FireRenderer.ScaleFor((long)area, RayBudget)); if (n > 0) Room(ref s_puffBuffer, s_puffs.Count, SmokeColumn.Seen.Stride);
        }
        // the smoke fluids of near fires: before or behind the nearest flames
        foreach (var s in FireSite.All)
        {
            var r = s.Rise; if (r == null || s_rises.Count >= 4) continue; Vector3 to = r.Middle - s_eye; float away = to.magnitude; if (s_rises.Count == s_riseBlocks.Count) s_riseBlocks.Add(new MaterialPropertyBlock());
            s_rises.Add(new Rising { site = s, block = s_riseBlocks[s_rises.Count], away = away, behind = away > nearestFire + 1f });
            float px = 1f / (s_pixel * Mathf.Max(2f, away - 2f)), seen = Mathf.Min((float)s_w * s_h, 55f * px * px); s_scale = Mathf.Max(s_scale, FireRenderer.ScaleFor((long)seen, RiseBudget));
        }
        s_rises.Sort(s_farRise);
        // which pieces each square of the picture may show, for the smoke behind the nearest flames and for that before them
        s_fire = nearestFire; s_tiles.Begin((s_w + s_scale - 1) / s_scale, (s_h + s_scale - 1) / s_scale, s_eye, c.inverse, p); for (int g = 0; g < 2; g++) { bool fluids = false; foreach (var q in s_rises) fluids |= q.behind == (g == 0); foreach (var q in s_booms) fluids |= q.behind == (g == 0); s_tiles.Fill(g, s_puffs, s_pieces, g == 0 ? s_fire : 0f, g == 0 ? 1e9f : s_fire, fluids); }
        if (s_tiles.count > 0) { Room(ref s_tileBuffer, s_tiles.count, 8); Room(ref s_orderBuffer, Mathf.Max(1, s_tiles.listed), 4); }
        // sparks, and flames too far off for a fluid: at + half height, wind + brightness
        FireEye.Look(); s_sparks = FireSparks.Count; System.Array.Copy(FireSparks.All, s_sent, s_sparks);
        foreach (var s in FireSite.All)
        {
            if (!(s.FarFlame > 0f) || s_far >= kFar) continue; float high = 0.25f + 0.55f * Mathf.Sqrt(s.FarFlame); s_sent[s_sparks + s_far++] = new FireSparks.Spark { at = s.Heart + Vector3.up * (0.8f * high), size = high, go = s.WindAtFire + FireWind.Blast(s.Heart), heat = 2f + Mathf.Repeat(s.GetInstanceID() * 0.137f, 1f) };
        }
        s_far += FireGround.Small(s_sent, s_sparks + s_far); s_far += FireBlast.FarFlames(s_sent, s_sparks + s_far, Mathf.Min(kTrees, s_sent.Length - s_sparks - s_far), s_eye);
        if (s_sparks + s_far > 0) Room(ref s_sparkBuffer, FireSparks.Most + 2 * kFar + kTrees, FireSparks.Stride);
        s_ready = true;
    }

    struct Rising { public FireSite site; public MaterialPropertyBlock block; public float away; public bool behind; }
    static readonly System.Comparison<Rising> s_farRise = (a, b) => b.away.CompareTo(a.away);
    static readonly List<Rising> s_rises = new List<Rising>(); static readonly List<MaterialPropertyBlock> s_riseBlocks = new List<MaterialPropertyBlock>();
    static readonly List<FireBlast.Boom> s_clouds = new List<FireBlast.Boom>();
    // The nearest fire is one of those in the plume: its smoke goes over it, not behind.
    static bool Holds(FireBlast.Plume q, float nearest) { foreach (var s in FireSite.All) if (Mathf.Abs((s.transform.position - s_eye).magnitude - nearest) < 1.5f) { q.Along(s.Heart, out bool inside); if (inside) return true; } return false; }
    struct Booming { public FireBlast.Boom boom; public float away; public bool behind; }
    static readonly List<Booming> s_booms = new List<Booming>(); static MaterialPropertyBlock s_boomBlock;
    static Plane[] Planes(Camera cam) { GeometryUtility.CalculateFrustumPlanes(cam, s_planes); s_planes[5] = s_planes[4]; return s_planes; }
    // The fluids of one side of the nearest flames, the furthest first: explosions, plumes, the smoke over camp fires.
    static void Fluids(RasterCommandBuffer cmd, Material mat, bool behind, RTHandle depth)
    {
        s_boomBlock ??= new MaterialPropertyBlock(); int k = 0;
        foreach (var r in s_booms) { if (r.behind != behind) continue; for (; k < s_rises.Count && s_rises[k].away >= r.away; k++) if (s_rises[k].behind == behind) Rise(cmd, mat, s_rises[k], depth); Boom(cmd, mat, r, depth); }
        for (; k < s_rises.Count; k++) if (s_rises[k].behind == behind) Rise(cmd, mat, s_rises[k], depth);
    }
    static void Rise(RasterCommandBuffer cmd, Material mat, in Rising r, RTHandle depth)
    {
        if (r.site == null || r.site.Rise == null) return; float shown = (1f - FireBlast.Taken(r.site.Rise.Middle)) * (1f - FireBlast.Covered(r.site.Heart)); if (shown < 0.01f) return;
        Fill(r.block, s_scale); r.site.Rise.Bind(r.block, r.site.look.smoke * shown, Colour(r.site.SmokeLook), r.site.LampAt, Tame(r.site.Glow)); r.block.SetTexture(k_noise, s_noise); r.block.SetTexture(k_depth, depth); cmd.DrawProcedural(Matrix4x4.identity, mat, 4, MeshTopology.Triangles, 36, 1, r.block);
    }
    static void Boom(RasterCommandBuffer cmd, Material mat, in Booming r, RTHandle depth)
    {
        if (r.boom.Cover) { Fill(s_boomBlock, s_scale); FireBlast.BindCover(r.boom, s_boomBlock); s_boomBlock.SetTexture(k_noise, s_noise); s_boomBlock.SetTexture(k_depth, depth); cmd.DrawProcedural(Matrix4x4.identity, mat, 8, MeshTopology.Triangles, 36, 1, s_boomBlock); }
        if (!r.boom.Cloud) return; Fill(s_boomBlock, s_scale); FireBlast.Bind(r.boom, s_boomBlock, s_eye); s_boomBlock.SetTexture(k_noise, s_noise); s_boomBlock.SetTexture(k_depth, depth); cmd.DrawProcedural(Matrix4x4.identity, mat, 5, MeshTopology.Triangles, 36, 1, s_boomBlock);
    }

    // A pass once (not 4), into 'the target of cmd': nothing to see, but the driver has them ready.
    internal static void Warm(CommandBuffer cmd, FireBlast.Boom b, int pass, MaterialPropertyBlock m)
    {
        m.Clear(); m.SetVector(k_x, new Vector4(0.01f, 0f, 0f, 0f)); m.SetVector(k_y, new Vector4(0f, 0.01f, 0f, 0f)); m.SetVector(k_o, new Vector4(0f, 0f, 1f, 0f)); m.SetVector(k_eye, new Vector4(0f, 0.5f, -3f, 0.01f)); m.SetVector(k_params, new Vector4(1f, 1f, 0f, -1f)); m.SetVector(k_screen, new Vector4(8f, 8f, 1f, 0f));
        m.SetMatrix(k_view, Matrix4x4.Perspective(60f, 1f, 0.1f, 100f)); m.SetTexture(k_noise, s_noise); m.SetTexture(k_depth, Texture2D.blackTexture); m.SetTexture(k_scene, Texture2D.blackTexture); m.SetTexture(k_tex, Texture2D.blackTexture); m.SetInt(k_first, 0); if (pass == 5) FireBlast.Bind(b, m, s_eye); else if (pass == 8) FireBlast.BindCover(b, m);
        if (pass == 0) { Room(ref s_puffBuffer, 2, SmokeColumn.Seen.Stride); Room(ref s_orderBuffer, 1, 4); s_puffBuffer.SetData(new SmokeColumn.Seen[2]); s_orderBuffer.SetData(new uint[1]); Room(ref s_tileBuffer, 1, 8); s_tileBuffer.SetData(new[] { new Vector2Int(0, 1) }); m.SetBuffer(k_puffs, s_puffBuffer); m.SetBuffer(k_order, s_orderBuffer); m.SetBuffer(k_tiles, s_tileBuffer); m.SetTexture(k_layer, Texture2D.blackTexture); m.SetTexture(k_layerAt, Texture2D.blackTexture); m.SetVector(k_tile, new Vector4(8f, 0f, 0f, 1e9f)); }
        if (pass == 2 || pass == 3) { Room(ref s_sparkBuffer, FireSparks.Most + 2 * kFar + kTrees, FireSparks.Stride); s_sparkBuffer.SetData(new FireSparks.Spark[1]); m.SetBuffer(k_sparks, s_sparkBuffer); }
        cmd.DrawProcedural(Matrix4x4.identity, s_mat, pass, MeshTopology.Triangles, pass == 5 || pass == 8 ? 36 : pass == 0 || pass == 2 || pass == 3 ? 6 : 3, 1, m);
    }

    // The shock: a ripple in the air (what lies behind it is seen a little aside, from a copy of the picture) and dust that jumps off the ground where it has just passed.
    static readonly Vector4[] s_shock = new Vector4[6], s_shock2 = new Vector4[6], s_shock3 = new Vector4[6]; static MaterialPropertyBlock s_copyBlock, s_shockBlock; static readonly int k_shock = Id("_Shock"), k_shock2 = Id("_Shock2"), k_shock3 = Id("_Shock3"), k_shocks = Id("_Shocks"), k_scene = Id("_ShockScene");
    // Before the smoke: the dust. After it: the ripple.
    static int s_shocks; static MaterialPropertyBlock s_dustBlock;
    static void Dust(RenderGraph graph)
    {
        int n = 0; bool any = false;
        foreach (var b in FireBlast.All)
        {
            if (n >= 6 || !b.Ring && !b.Veil) continue; float r = b.Shock; s_shock[n] = new Vector4(b.at.x, b.at.y, b.at.z, r); s_shock2[n] = new Vector4(b.L, b.Ring ? (1f - 0.6f * b.heave) * Mathf.Clamp01(3f * (1f - r / (9f * b.L + 25f))) : 0f, b.at.y - b.high * b.L, b.age); s_shock3[n++] = new Vector4(b.dust.x, b.dust.y, b.dust.z, b.Veil ? b.dusty : 0f); any |= b.Veil;
        }
        s_shocks = n; if (!any) return;
        using (var b = graph.AddRasterRenderPass<LayData>("Shock, dust", out var d))
        {
            d.block = s_dustBlock ??= new MaterialPropertyBlock(); d.count = n; d.depth = s_depth; d.mat = s_mat; b.UseTexture(d.depth); b.SetRenderAttachment(s_colour, 0, AccessFlags.ReadWrite);
            b.SetRenderFunc(static (LayData r, RasterGraphContext ctx) =>
            {
                Fill(r.block, 1); r.block.SetTexture(k_depth, (RTHandle)r.depth); r.block.SetTexture(k_noise, s_noise); r.block.SetInt(k_shocks, r.count); r.block.SetVectorArray(k_shock, s_shock); r.block.SetVectorArray(k_shock2, s_shock2); r.block.SetVectorArray(k_shock3, s_shock3);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 9, MeshTopology.Triangles, 3, 1, r.block);
            });
        }
    }
    internal static void Shock(RenderGraph graph)
    {
        int n = s_shocks; bool any = false; for (int i = 0; i < n; i++) any |= s_shock2[i].y > 0f; if (!s_ready || !any) return; var tex = graph.CreateTexture(new TextureDesc(s_w, s_h) { name = "Picture before the shock", format = GraphicsFormat.B10G11R11_UFloatPack32, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp });
        using (var b = graph.AddRasterRenderPass<LayData>("Shock, copy", out var d))
        {
            d.block = s_copyBlock ??= new MaterialPropertyBlock(); d.tex = s_colour; d.mat = s_mat; b.UseTexture(s_colour); b.SetRenderAttachment(tex, 0, AccessFlags.WriteAll);
            b.SetRenderFunc(static (LayData r, RasterGraphContext ctx) => { r.block.Clear(); r.block.SetTexture(k_scene, (RTHandle)r.tex); ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 6, MeshTopology.Triangles, 3, 1, r.block); });
        }
        using (var b = graph.AddRasterRenderPass<LayData>("Shock", out var d))
        {
            d.block = s_shockBlock ??= new MaterialPropertyBlock(); d.count = n; d.depth = s_depth; d.tex = tex; d.mat = s_mat; b.UseTexture(d.depth); b.UseTexture(tex); b.SetRenderAttachment(s_colour, 0, AccessFlags.ReadWrite);
            b.SetRenderFunc(static (LayData r, RasterGraphContext ctx) =>
            {
                Fill(r.block, 1); r.block.SetTexture(k_scene, (RTHandle)r.tex); r.block.SetTexture(k_depth, (RTHandle)r.depth); r.block.SetTexture(k_noise, s_noise); r.block.SetInt(k_shocks, r.count); r.block.SetVectorArray(k_shock, s_shock); r.block.SetVectorArray(k_shock2, s_shock2);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 7, MeshTopology.Triangles, 3, 1, r.block);
            });
        }
    }
    sealed class PieceData { public bool behind, fluids; public TextureHandle layer, layerAt; public int first, count, order; public MaterialPropertyBlock block; public TextureHandle depth; public Material mat; }
    sealed class LayData { public int count; public MaterialPropertyBlock block; public TextureHandle depth, tex; public Material mat; }
    static void Fill(MaterialPropertyBlock m, int scale)
    {
        m.Clear(); m.SetVector(k_o, s_o); m.SetVector(k_x, s_x); m.SetVector(k_y, s_y); m.SetVector(k_eye, new Vector4(s_eye.x, s_eye.y, s_eye.z, s_pixel)); m.SetVector(k_params, s_depthParams); m.SetVector(k_screen, new Vector4(s_w, s_h, scale, 0f)); m.SetMatrix(k_view, s_cam.projectionMatrix * s_cam.worldToCameraMatrix);
        m.SetVector(k_sun, s_sun); m.SetVector(k_sunTo, s_sunTo); m.SetVector(k_sky, s_sky); m.SetVector(k_ground, s_ground); m.SetVector(k_step, new Vector4(Fine, Most, 0f, Mathf.Repeat(Time.time, 1000f)));
    }

    internal static void Smoke(RenderGraph graph, bool behind)
    {
        if (!s_ready) return; if (behind) Dust(graph); int g = behind ? 0 : 1, first = s_tiles.from[g], count = s_tiles.from[g + 1] - first; if (count <= 0) return; bool fluids = s_tiles.fluids[g];
        int w = (s_w + s_scale - 1) / s_scale, h = (s_h + s_scale - 1) / s_scale; TextureHandle layer = default, layerAt = default;
        TextureHandle Small(string name, GraphicsFormat format, Color clear) => graph.CreateTexture(new TextureDesc(w, h) { name = name, format = format, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, clearBuffer = true, clearColor = clear });
        var tex = Small(behind ? "Smoke behind" : "Smoke", GraphicsFormat.R16G16B16A16_SFloat, new Color(0f, 0f, 0f, 1f));
        if (behind || s_tiles.from[1] == 0) using (var b = graph.AddUnsafePass<PieceData>("Smoke, send", out var d))
        {
            b.AllowPassCulling(false);
            b.SetRenderFunc(static (PieceData r, UnsafeGraphContext ctx) => { var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd); if (s_tiles.listed > 0) { cmd.SetBufferData(s_puffBuffer, s_puffs, 0, 0, s_puffs.Count); cmd.SetBufferData(s_orderBuffer, s_tiles.list, 0, 0, s_tiles.listed); } cmd.SetBufferData(s_tileBuffer, s_tiles.tiles, 0, 0, s_tiles.count); });
        }
        if (fluids)
        {
            layer = Small("Smoke of the fluids", GraphicsFormat.R16G16B16A16_SFloat, new Color(0f, 0f, 0f, 1f)); layerAt = Small("How far off it is", GraphicsFormat.R16_SFloat, Color.clear);
            using (var b = graph.AddRasterRenderPass<PieceData>("Smoke of the fluids", out var d))
            {
                d.behind = behind; d.depth = s_depth; d.mat = s_mat; b.UseTexture(d.depth); b.SetRenderAttachment(layer, 0, AccessFlags.ReadWrite); b.SetRenderAttachment(layerAt, 1, AccessFlags.ReadWrite); b.AllowPassCulling(false);
                b.SetRenderFunc(static (PieceData r, RasterGraphContext ctx) => Fluids(ctx.cmd, r.mat, r.behind, (RTHandle)r.depth));
            }
        }
        using (var b = graph.AddRasterRenderPass<PieceData>("Smoke", out var d))
        {
            d.behind = behind; d.first = first; d.count = count; d.fluids = fluids; d.layer = layer; d.layerAt = layerAt; d.block = s_block; d.depth = s_depth; d.mat = s_mat; b.UseTexture(d.depth); if (fluids) { b.UseTexture(layer); b.UseTexture(layerAt); } b.SetRenderAttachment(tex, 0, AccessFlags.ReadWrite); b.AllowPassCulling(false);
            b.SetRenderFunc(static (PieceData r, RasterGraphContext ctx) =>
            {
                var m = r.block; Fill(m, s_scale); m.SetInt(k_first, r.first); if (s_tiles.listed > 0) m.SetBuffer(k_puffs, s_puffBuffer); else m.SetBuffer(k_puffs, NoPuff()); m.SetBuffer(k_order, s_orderBuffer); m.SetBuffer(k_tiles, s_tileBuffer); m.SetTexture(k_noise, s_noise); m.SetTexture(k_depth, (RTHandle)r.depth);
                if (r.fluids) { m.SetTexture(k_layer, (RTHandle)r.layer); m.SetTexture(k_layerAt, (RTHandle)r.layerAt); } else { m.SetTexture(k_layer, Texture2D.blackTexture); m.SetTexture(k_layerAt, Texture2D.blackTexture); }
                m.SetVector(k_tile, new Vector4(SmokeTiles.Side, r.fluids ? 1f : 0f, r.behind ? s_fire : 0f, r.behind ? 1e9f : s_fire)); ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 0, MeshTopology.Triangles, 6, r.count, m);
            });
        }
        using (var b = graph.AddRasterRenderPass<LayData>("Smoke, laid over", out var d))
        {
            d.block = s_layBlock; d.depth = s_depth; d.tex = tex; d.mat = s_mat; b.UseTexture(d.depth); b.UseTexture(tex); b.SetRenderAttachment(s_colour, 0, AccessFlags.ReadWrite);
            b.SetRenderFunc(static (LayData r, RasterGraphContext ctx) => { Fill(r.block, s_scale); r.block.SetTexture(k_tex, (RTHandle)r.tex); r.block.SetTexture(k_depth, (RTHandle)r.depth); ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 1, MeshTopology.Triangles, 3, 1, r.block); });
        }
    }

    static GraphicsBuffer NoPuff() { Room(ref s_puffBuffer, 2, SmokeColumn.Seen.Stride); return s_puffBuffer; }

    internal static void Sparks(RenderGraph graph)
    {
        if (!s_ready || s_sparks + s_far == 0) return;
        using (var b = graph.AddUnsafePass<PieceData>("Sparks, send", out var d)) { d.count = s_sparks + s_far; b.AllowPassCulling(false); b.SetRenderFunc(static (PieceData r, UnsafeGraphContext ctx) => CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd).SetBufferData(s_sparkBuffer, s_sent, 0, 0, r.count)); }
        using (var b = graph.AddRasterRenderPass<PieceData>("Sparks", out var d))
        {
            d.count = s_sparks; d.order = s_far; d.block = s_sparkBlock; d.depth = s_depth; d.mat = s_mat; b.UseTexture(d.depth); b.SetRenderAttachment(s_colour, 0, AccessFlags.ReadWrite);
            b.SetRenderFunc(static (PieceData r, RasterGraphContext ctx) =>
            {
                Fill(r.block, 1); r.block.SetInt(k_first, 0); r.block.SetBuffer(k_sparks, s_sparkBuffer); r.block.SetTexture(k_depth, (RTHandle)r.depth); r.block.SetVector(k_look, new Vector4(1f / FireEye.Exposure, Time.time, 0f, 0f));
                if (r.count > 0) ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 2, MeshTopology.Triangles, 6, r.count, r.block);
                if (r.order > 0) { r.block.SetInt(k_first, r.count); ctx.cmd.DrawProcedural(Matrix4x4.identity, r.mat, 3, MeshTopology.Triangles, 6, r.order, r.block); }
            });
        }
    }
}

// The small picture cut into squares, and for each the pieces of columns that may be seen in it: so a ray looks at few of them, and all it meets are blended by their depth.
sealed class SmokeTiles
{
    public const int Side = 16, Most = 255;                                  // rays; pieces a square
    public Vector2Int[] tiles = new Vector2Int[256]; public uint[] list = new uint[1024]; public int count, listed; public readonly int[] from = new int[3]; public readonly bool[] fluids = new bool[2];        // from: the first square of the smoke behind the nearest flames, of that before them, the end
    int[] _n = new int[256], _at = new int[256]; readonly List<Vector4Int> _rects = new List<Vector4Int>(); struct Vector4Int { public int x0, y0, x1, y1, piece; }
    int _w, _h; Vector3 _eye; Matrix4x4 _view; Matrix4x4 _p;
    public void Clear() { count = listed = 0; from[0] = from[1] = from[2] = 0; fluids[0] = fluids[1] = false; }
    // w, h: rays; the first row lies at the bottom of the view, as in _RayO. view: world to camera, looking along -z.
    public void Begin(int w, int h, Vector3 eye, Matrix4x4 view, Matrix4x4 p) { Clear(); _w = (w + Side - 1) / Side; _h = (h + Side - 1) / Side; _wide = w; _high = h; _eye = eye; _view = view; _p = p; }
    int _wide, _high;
    // g: 0, then 1. Pieces between near and far, m from the eye. all: squares without a piece as well, for the fluids' picture goes through them too.
    public void Fill(int g, List<SmokeColumn.Seen> puffs, List<Vector2> pieces, float near, float far, bool all)
    {
        int n = _w * _h; if (_n.Length < n) { _n = new int[n]; _at = new int[n]; } System.Array.Clear(_n, 0, n); _rects.Clear(); from[g] = count; fluids[g] = all;
        foreach (var q in pieces)
        {
            int k = (int)q.x; Vector4 a = puffs[k].at, b = puffs[k + 1].at; Vector3 way = (Vector3)b - (Vector3)a; float len = way.magnitude, r = 1.32f * Mathf.Max(a.w, b.w); way /= Mathf.Max(len, 1e-3f);
            // its slanting ends reach past the two middles
            float ra = r / Mathf.Max(0.35f, Mathf.Abs(Vector3.Dot(way, puffs[k].across))), rb = r / Mathf.Max(0.35f, Mathf.Abs(Vector3.Dot(way, puffs[k + 1].across))), da = ((Vector3)a - _eye).magnitude, db = ((Vector3)b - _eye).magnitude;
            if (Mathf.Max(da + ra, db + rb) < near || Mathf.Min(da - ra, db - rb) - len > far) continue; Vector4 on = new Vector4(1f, 1f, -1f, -1f); if (!Ball(a, ra, ref on) || !Ball(b, rb, ref on)) on = new Vector4(-1f, -1f, 1f, 1f); if (on.x > 1f || on.y > 1f || on.z < -1f || on.w < -1f) continue;
            var t = new Vector4Int { piece = k, x0 = Tile(on.x, _wide, _w, -1f), x1 = Tile(on.z, _wide, _w, 1f), y0 = Tile(on.y, _high, _h, -1f), y1 = Tile(on.w, _high, _h, 1f) }; _rects.Add(t); for (int y = t.y0; y <= t.y1; y++) for (int x = t.x0; x <= t.x1; x++) _n[y * _w + x]++;
        }
        for (int i = 0; i < n; i++)
        {
            _at[i] = listed; int m = Mathf.Min(_n[i], Most); _n[i] = 0; if (m == 0 && !all) continue; if (count == tiles.Length) System.Array.Resize(ref tiles, 2 * count); tiles[count++] = new Vector2Int(i % _w | i / _w << 16, listed << 8 | m); listed += m;
        }
        if (list.Length < listed) System.Array.Resize(ref list, Mathf.NextPowerOfTwo(listed));
        foreach (var t in _rects) for (int y = t.y0; y <= t.y1; y++) for (int x = t.x0; x <= t.x1; x++) { int i = y * _w + x; if (_n[i] < Most) list[_at[i] + _n[i]++] = (uint)t.piece; }
        from[g + 1] = count; if (g == 0) from[2] = count;
    }
    static int Tile(float c, int rays, int n, float more) => Mathf.Clamp(Mathf.FloorToInt(((0.5f + 0.5f * Mathf.Clamp(c, -1f, 1f)) * rays + more) / Side), 0, n - 1);
    // Where a ball lies in the picture, -1..1, y up; false: the eye is in it or beside it.
    bool Ball(Vector3 at, float r, ref Vector4 on)
    {
        Vector3 v = _view.MultiplyPoint3x4(at); float z = -v.z; if (z < 1.05f * r + 0.05f) return false; float n = 1f / (z - r), f = 1f / (z + r), x = v.x * _p.m00, y = v.y * _p.m11, rx = r * _p.m00, ry = r * _p.m11, ox = -_p.m02, oy = -_p.m12;
        on.x = Mathf.Min(on.x, Mathf.Min((x - rx) * n, (x - rx) * f) + ox); on.z = Mathf.Max(on.z, Mathf.Max((x + rx) * n, (x + rx) * f) + ox); on.y = Mathf.Min(on.y, Mathf.Min((y - ry) * n, (y - ry) * f) + oy); on.w = Mathf.Max(on.w, Mathf.Max((y + ry) * n, (y + ry) * f) + oy); return true;
    }
}

// Which lamps near by shine on smoke.
static class SmokeLamps
{
    // Lightning (SkyLightning.Flash): stronger than on the land, so that the smoke stands out against it for that instant.
    // On from the leader, before there is light: so the cloud's shadow is ready when it comes.
    internal static bool FlashOn => SkyLightning.Flash.at != Vector3.zero;
    internal static Vector3 ToFlash(Vector3 p) { Vector3 to = SkyLightning.Flash.at - p; if (!FlashOn) return Vector3.up; to.y = Mathf.Max(to.y, 0.1f * to.magnitude); return to.normalized; }
    internal static Vector3 Flash => SkyLightning.Flash.light.z > 0f ? Shown(SkyLightning.Flash.light, FireSmokeDraw.SkyExposure, 2f * FireSmokeDraw.LampMost) : Vector3.zero;
    // Six times for a stroke within a kilometre or so, much less than once from far off: that light is in the ambient light already.
    internal static Vector3 Shown(Vector3 light, float exposure, float most) { Vector3 e = 6f * Mathf.Min(1f, Most3(light) / (0.05f * Mathf.Max(exposure, 0.01f))) * new Vector3(0.75f * light.x, light.y, 1.35f * light.z); return e * (most / (most + Most3(e))); }
    internal struct Lamp { public Vector3 at, light, way; public float reach, a, b; public Light own; }        // light: at 1 m; a, b: a spot's edge, 1 and 0 for a point
    static float[] s_much = new float[64];
    internal static float Most3(Vector3 c) => Mathf.Max(c.x, Mathf.Max(c.y, c.z));
    internal static float Edge(float dd, float reach) { float x = dd / (reach * reach), k = Mathf.Clamp01(1f - x * x); return k * k; }
    // The lamps that matter most to a cloud of so many m across, at most to.Length: how many. Those that stand close together count as one, and what is over goes to the one most nearly in the same direction: so nothing jumps when two change places.
    internal static int Choose(List<Lamp> all, Vector3 mid, float wide, float least, System.Func<Light, bool> not, Lamp[] to)
    {
        int n = 0; if (s_much.Length < all.Count) s_much = new float[Mathf.NextPowerOfTwo(all.Count)]; System.Span<float> has = stackalloc float[to.Length];
        for (int i = 0; i < all.Count; i++) { var l = all[i]; float far = (l.at - mid).magnitude, d = Mathf.Max(far - 0.35f * wide, 0.15f * wide); s_much[i] = d >= l.reach || not != null && not(l.own) ? 0f : Most3(l.light) * Edge(d * d, l.reach) / (d * d); }
        for (int round = 0; round < 16; round++)
        {
            int k = -1; for (int i = 0; i < all.Count; i++) if (s_much[i] > least && (k < 0 || s_much[i] > s_much[k])) k = i; if (k < 0) break; var l = all[k]; float m = s_much[k]; s_much[k] = 0f; int into = -1; bool close = false; float best = -2f; Vector3 way = (l.at - mid).normalized;
            for (int j = 0; j < n && !close; j++) { if (l.b > 0f || to[j].b > 0f) continue; close = (l.at - to[j].at).magnitude < 0.3f * Mathf.Max((l.at - mid).magnitude, 0.3f * wide); float c = Vector3.Dot(way, (to[j].at - mid).normalized); if (close || c > best) { best = c; into = j; } }
            if (!close && n < to.Length) { has[n] = m; to[n++] = l; continue; } if (into < 0) continue;
            var t = to[into]; if (close) { t.at = Vector3.Lerp(t.at, l.at, m / (m + has[into])); t.reach = Mathf.Max(t.reach, l.reach); t.light += l.light; } else t.light += l.light * (m / Most3(l.light) * Most3(t.light) / has[into]); has[into] += m; to[into] = t;
        }
        return n;
    }
}
