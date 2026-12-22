using UnityEngine;
using UnityEngine.Rendering;

// The water field's real look (Shaders/Water/Field/WaterFieldSurface.shader): every frame the corner pass
// (WaterFieldCorners, Shaders/Water/Field/WaterFieldCorners.compute) turns the sim's buffers into smooth quad corners
// over a square of columns within drawRadius of the camera and lists the cell-layers that have water (or are the rim of
// it), then one procedural draw (Graphics.RenderPrimitivesIndirect, no mesh, no readback) puts a quad on each of those.
// Smooth shores (dry corners sink under the terrain),
// Water.shader's absorption / refraction / Fresnel / glint, flow-map normals and whitewater from the field velocity,
// cave layers lit only by point lights. Rebinds by itself when the WaterField starts a new window (a new sim).
// The debug tiles (WaterFieldDebugRenderer.drawTiles) are the alternative view; the labs turn this one on.
[RequireComponent(typeof(WaterField))]
public sealed class WaterFieldSurfaceRenderer : MonoBehaviour
{
    public const string ShaderName = "MarchingCubes/Water/FieldSurface";
    public const string CornersPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldCorners.compute";

    public Shader shader;
    public ComputeShader cornersShader;
    [Tooltip("Columns within this distance (m) of the camera are drawn.")]
    public float drawRadius = 160f;
    [Tooltip("A drop between two linked cells larger than this (m) is a fall: each side keeps its own level (the fall sheet fills the gap).")]
    public float fallDrop = 1.5f;
    [Tooltip("Detail normal map (RGB = n * 0.5 + 0.5); none: WaterSystem's generated one.")]
    public Texture detailNormal;

    [Header("Look (Water.shader's terms)")]
    public Vector3 absorption = new Vector3(0.35f, 0.08f, 0.05f);
    public Color scatterColor = new Color(0.04f, 0.16f, 0.18f, 1f);
    public Color turbidityColor = new Color(0.1f, 0.2f, 0.14f, 1f);
    [Tooltip("Particle extinction per metre (0 = clear).")]
    public float turbidity = 0.05f;
    public Color shallowTint = Color.white;
    [Range(0f, 2f)] public float normalStrength = 0.35f;
    public float normalTiling = 4f;
    [Tooltip("Flow-map cycle (s): the detail normal is advected this long before it cross-fades back.")]
    public float flowCycle = 1.2f;
    [Range(0f, 1.5f)] public float reflectionStrength = 1f;
    [Range(0f, 0.1f)] public float refractionStrength = 0.025f;
    [Tooltip("Metres of view-ray thickness over which the contact line fades in.")]
    public float shoreFade = 0.15f;
    [Header("Thin water (streams and films)")]
    [Tooltip("Lift of the drawn surface over flowing thin water (m); grows to 0.10 with the surface gradient. Added to the wet corners in the corner pass, before the dry-corner clamp.")]
    [Range(0f, 0.15f)] public float thinLift = 0.05f;
    [Tooltip("Minimum optical path through thin water (m), so a film tints like the edge of a lake.")]
    [Range(0f, 2f)] public float thinMinPath = 0.8f;
    [Tooltip("Bed brightness multiplier under thin water (1 = none).")]
    [Range(0.3f, 1f)] public float thinBedDarken = 0.7f;
    [Tooltip("Flow speed (m/s) at which the thin-water look is full; slower water (lake rims) fades to the plain soft shore.")]
    [Range(0.02f, 1f)] public float thinSpeedFull = 0.15f;
    [Tooltip("Surface slope (|dh/dx, dh/dz|) under which water counts as standing: no stream look at all (lakes, pools and the jets through them). The look fades in up to thinSlopeHigh.")]
    [Range(0f, 0.05f)] public float thinSlopeLow = ThinSlopeLo;
    [Range(0.001f, 0.1f)] public float thinSlopeHigh = ThinSlopeHi;
    [Range(0.01f, 0.5f)] public float baseRoughness = 0.08f;
    [Range(0f, 0.5f)] public float speedRoughness = 0.15f;
    [Range(0f, 1f)] public float whitewater = 0.9f;
    [Tooltip("Ambient of cave water (layers without sky): the lantern does the rest.")]
    [Range(0f, 0.2f)] public float caveAmbient = 0.02f;

    WaterField _field;
    WaterFieldCorners _corners;
    Material _mat;
    Texture2D _ownNormal;
    WaterFieldSim _bound;
    ComputeBuffer _boundCorners;
    GraphicsBuffer _boundCells;
    bool _warned;

    public WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());

    void Awake()
    {
        _field = GetComponent<WaterField>();
        if (GetComponent<WaterFieldUnderwater>() == null) gameObject.AddComponent<WaterFieldUnderwater>();   // the view from under this water
        if (GetComponent<WaterFieldRipples>() == null) gameObject.AddComponent<WaterFieldRipples>();         // inflow and fall ripples
        if (GetComponent<WaterFieldCaveDrips>() == null) gameObject.AddComponent<WaterFieldCaveDrips>();       // drips from cave ceilings
    }

    void OnDisable()
    {
        _corners?.Dispose();
        _corners = null;
        _bound = null; _boundCorners = null; _boundCells = null;
    }

    void OnDestroy()
    {
        Kill(_mat);
        Kill(_ownNormal);
    }
    static void Kill(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }


    void LateUpdate() => Draw();

    bool Ensure()
    {
        if (_mat != null && _corners != null) return true;
#if UNITY_EDITOR
        if (cornersShader == null) cornersShader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(CornersPath);
#endif
        if (shader == null) shader = Shader.Find(ShaderName);
        if (shader == null || cornersShader == null)
        {
            if (!_warned) Debug.LogError($"[WaterFieldSurfaceRenderer] {(shader == null ? "shader " + ShaderName : "compute " + CornersPath)} not found");
            _warned = true;
            return false;
        }
        if (_mat == null)
        {
            _mat = new Material(shader) { name = "WaterField surface" };
            Texture n = detailNormal;
            if (n == null)
            {
                var ws = FindFirstObjectByType<WaterSystem>();
                n = ws != null ? ws.DetailNormal : (_ownNormal = WaterSystem.BuildDetailNormalMap(256, 7));
            }
            _mat.SetTexture("_WaterDetailNormal", n);
        }
        _corners ??= new WaterFieldCorners(cornersShader);
        _bound = null; _boundCorners = null; _boundCells = null;
        return true;
    }

    void Draw()
    {
        var f = Field;
        var sim = f != null ? f.Sim : null;
        var g = f != null ? f.Grid : null;
        if (sim == null || g == null || !Ensure()) return;

        var cam = Camera.main;
        Vector3 vp = cam != null ? cam.transform.position : f.Centre;
        float c = g.Cell;
        int side = Mathf.Clamp(Mathf.CeilToInt(2f * drawRadius / c), 1, g.N);
        int i0 = Mathf.Clamp(Mathf.FloorToInt((vp.x - g.Origin.x) / c) - side / 2, 0, g.N - side);
        int j0 = Mathf.Clamp(Mathf.FloorToInt((vp.z - g.Origin.z) / c) - side / 2, 0, g.N - side);
        int L = WaterColumns.Layers;

        _corners.FallDrop = fallDrop;
        _corners.ThinLift = thinLift; _corners.ThinSpeedFull = thinSpeedFull;
        _corners.ThinSlopeLo = thinSlopeLow; _corners.ThinSlopeHi = thinSlopeHigh;
        _corners.Run(sim, g, i0, j0, side);
        _corners.ListCells();

        if (sim != _bound) { _mat.SetBuffer("_Flags", sim.FlagsBuffer); _bound = sim; }
        if (_corners.Buffer != _boundCorners) { _mat.SetBuffer("_Corners", _corners.Buffer); _boundCorners = _corners.Buffer; }
        if (_corners.DrawCells != _boundCells) { _mat.SetBuffer("_DrawCells", _corners.DrawCells); _boundCells = _corners.DrawCells; }
        _mat.SetInt("_N", g.N); _mat.SetInt("_L", L);
        _mat.SetInt("_I0", i0); _mat.SetInt("_J0", j0); _mat.SetInt("_W", side);
        _mat.SetFloat("_Cell", c); _mat.SetFloat("_WetDepth", WaterFieldCorners.WetDepth);
        _mat.SetVector("_Origin", g.Origin);
        _mat.SetVector("_DrawSquare", DrawSquare(vp, new Vector2(g.Origin.x + (i0 + 0.5f * side) * c, g.Origin.z + (j0 + 0.5f * side) * c), side, c));
        SetLook();

        float y0 = g.Origin.y, y1 = g.ScanTop;
        var bounds = new Bounds(new Vector3(g.Origin.x + (i0 + 0.5f * side) * c, 0.5f * (y0 + y1), g.Origin.z + (j0 + 0.5f * side) * c),
                                new Vector3(side * c, y1 - y0 + 10f, side * c));
        var rp = new RenderParams(_mat) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
        Graphics.RenderPrimitivesIndirect(rp, MeshTopology.Triangles, _corners.DrawArgs, 1, 0);
    }

    public const float EdgeFadeWidth = 16f;

    // The edge fade's square: centred on the camera's xz (smooth as it moves; the drawn square snaps to cells), clamped
    // to within one cell of the drawn square's centre `drawn` (xz), its half side one cell inside the drawn square's, so
    // the fade always ends inside what is drawn. While the drawn square follows the camera the clamp never bites (the
    // camera is within a cell of its centre); where the square is clamped to the window's edge, the fade stays at the
    // drawn edge instead of following the camera out of the grid (water at the window's border fades, no hard line).
    public static Vector4 DrawSquare(Vector3 cam, Vector2 drawn, int side, float cell)
        => new Vector4(Mathf.Clamp(cam.x, drawn.x - cell, drawn.x + cell), Mathf.Clamp(cam.z, drawn.y - cell, drawn.y + cell),
                       Mathf.Max(cell, 0.5f * side * cell - cell), EdgeFadeWidth);

    // CPU mirrors of the shader's alpha factors (WFDepthAlpha, WFEdgeFade).
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
    // WFDepthAlpha on the quad's bilinear depth: 0 at the depth foot (1 mm), 1 from 6 mm.
    public const float DepthFull = 0.006f;
    public static float DepthAlpha(float depth) => Smooth(WaterFieldCorners.DepthFoot, DepthFull, depth);
    // dist = max(|dx|, |dz|) from the draw square's centre, half = its half side.
    public static float EdgeFade(float dist, float half) => 1f - Smooth(half - EdgeFadeWidth, half, dist);

    // Thin-water mirrors (WFThinAlpha, WFFlowing and the lift / light path / bed factor in WaterFieldSurface.shader).
    // ThinFlow (WFFlowing): the stream look only applies to FLOWING water, a sloped surface (|grad| over ThinSlopeLo,
    // full from ThinSlopeHi) that moves (full from speedFull). Standing water - a lake, a pool, the jet through it - has
    // |grad| ~ 0 and gets none, whatever its speed. The shader scales the velocity by it for the advection, normal
    // strength, roughness, glint and whitewater too.
    public const float ThinSlopeLo = 0.003f, ThinSlopeHi = 0.015f;
    public static float ThinFlow(float speed, float gradMag, float speedFull = 0.15f, float slopeLo = ThinSlopeLo, float slopeHi = ThinSlopeHi)
        => Smooth(slopeLo, Mathf.Max(slopeHi, slopeLo + 1e-4f), gradMag) * Mathf.Clamp01(speed / Mathf.Max(speedFull, 1e-4f));
    // gradMag defaults to a stream's slope (the gate open): the depth and speed terms alone.
    public static float ThinAlpha(float depth, float speed = 1f, float speedFull = 0.15f, float gradMag = 1f)
        => Mathf.Clamp01((depth - 0.01f) / 0.03f) * (1f - Smooth(0.15f, 0.35f, depth)) * ThinFlow(speed, gradMag, speedFull);
    // Lift of a corner's drawn height; 0 for a dry corner (depth <= 0) so the shore clamp is untouched.
    public static float ThinLift(float depth, float gradMag, float lift = 0.05f, float speed = 1f, float speedFull = 0.15f)
        => depth <= 0f ? 0f : Mathf.Max(lift, Mathf.Min(0.06f * gradMag, 0.10f)) * (1f - Smooth(0.10f, 0.30f, depth)) * ThinFlow(speed, gradMag, speedFull);
    // Bed light left over a film: Beer-Lambert over the minimum path times the bed darkening (default look values).
    public static Vector3 ThinTransmittance(float depth, float minPath = 0.8f, float bed = 0.7f, float speed = 1f, float speedFull = 0.15f, float gradMag = 1f)
    {
        float a = ThinAlpha(depth, speed, speedFull, gradMag);
        float path = minPath * a, k = Mathf.Lerp(1f, bed, a);
        var ext = new Vector3(0.35f, 0.08f, 0.05f) + Vector3.one * 0.05f;
        return new Vector3(Mathf.Exp(-ext.x * path), Mathf.Exp(-ext.y * path), Mathf.Exp(-ext.z * path)) * k;
    }

    void SetLook()
    {
        _mat.SetVector("_Absorption", absorption);
        _mat.SetVector("_ScatterColor", (Vector4)scatterColor);
        _mat.SetVector("_LanternScatter", (Vector4)scatterColor);
        _mat.SetVector("_Turbidity", new Vector4(turbidityColor.r, turbidityColor.g, turbidityColor.b, turbidity));
        _mat.SetVector("_ShallowTint", (Vector4)shallowTint);
        _mat.SetFloat("_NormalStrength", normalStrength);
        _mat.SetFloat("_NormalTiling", Mathf.Max(0.5f, normalTiling));
        _mat.SetFloat("_FlowCycle", Mathf.Max(0.2f, flowCycle));
        _mat.SetFloat("_ReflectionStrength", reflectionStrength);
        _mat.SetFloat("_RefractionStrength", refractionStrength);
        _mat.SetFloat("_ShoreFade", Mathf.Max(0.005f, shoreFade));
        _mat.SetFloat("_ThinMinPath", thinMinPath);
        _mat.SetFloat("_ThinBed", thinBedDarken);
        _mat.SetFloat("_ThinSpeedFull", thinSpeedFull);
        _mat.SetFloat("_ThinLift", thinLift);   // the shader rebuilds each corner's sim thickness (depth + lift)
        _mat.SetFloat("_ThinSlopeLo", Mathf.Max(0f, thinSlopeLow));
        _mat.SetFloat("_ThinSlopeHi", Mathf.Max(thinSlopeLow + 1e-4f, thinSlopeHigh));
        _mat.SetFloat("_BaseRoughness", baseRoughness);
        _mat.SetFloat("_SpeedRoughness", speedRoughness);
        _mat.SetFloat("_Foam", whitewater);
        _mat.SetFloat("_CaveAmbient", caveAmbient);
    }
}
