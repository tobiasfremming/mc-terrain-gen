using UnityEngine;
using UnityEngine.Rendering;

// The water field's real look (Shaders/Water/Field/WaterFieldSurface.shader): every frame the corner pass
// (WaterFieldCorners, Shaders/Water/Field/WaterFieldCorners.compute) turns the sim's buffers into smooth quad corners
// over a square of columns within drawRadius of the camera, then one procedural draw (Graphics.RenderPrimitives, no
// mesh, no readback) puts a quad on each cell-layer that has water. Smooth shores (dry corners sink under the terrain),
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
    bool _warned;

    public WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());

    void Awake() => _field = GetComponent<WaterField>();

    void OnDisable()
    {
        _corners?.Dispose();
        _corners = null;
        _bound = null; _boundCorners = null;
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
        _bound = null; _boundCorners = null;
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
        _corners.Run(sim, g, i0, j0, side);

        if (sim != _bound) { _mat.SetBuffer("_Flags", sim.FlagsBuffer); _bound = sim; }
        if (_corners.Buffer != _boundCorners) { _mat.SetBuffer("_Corners", _corners.Buffer); _boundCorners = _corners.Buffer; }
        _mat.SetInt("_N", g.N); _mat.SetInt("_L", L);
        _mat.SetInt("_I0", i0); _mat.SetInt("_J0", j0); _mat.SetInt("_W", side);
        _mat.SetFloat("_Cell", c); _mat.SetFloat("_WetDepth", WaterFieldCorners.WetDepth);
        _mat.SetVector("_Origin", g.Origin);
        _mat.SetVector("_DrawSquare", new Vector4(g.Origin.x + (i0 + 0.5f * side) * c, g.Origin.z + (j0 + 0.5f * side) * c,
                                                  0.5f * side * c, EdgeFadeWidth));
        SetLook();

        float y0 = g.Origin.y, y1 = g.ScanTop;
        var bounds = new Bounds(new Vector3(g.Origin.x + (i0 + 0.5f * side) * c, 0.5f * (y0 + y1), g.Origin.z + (j0 + 0.5f * side) * c),
                                new Vector3(side * c, y1 - y0 + 10f, side * c));
        var rp = new RenderParams(_mat) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
        Graphics.RenderPrimitives(rp, MeshTopology.Triangles, side * side * L * 6, 1);
    }

    public const float EdgeFadeWidth = 16f;

    // CPU mirrors of the shader's alpha factors (WFCoverAlpha, WFEdgeFade).
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
    public static float CoverAlpha(float cover) => Smooth(0.35f, 0.65f, cover);
    // dist = max(|dx|, |dz|) from the draw square's centre, half = its half side.
    public static float EdgeFade(float dist, float half) => 1f - Smooth(half - EdgeFadeWidth, half, dist);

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
        _mat.SetFloat("_BaseRoughness", baseRoughness);
        _mat.SetFloat("_SpeedRoughness", speedRoughness);
        _mat.SetFloat("_Foam", whitewater);
        _mat.SetFloat("_CaveAmbient", caveAmbient);
    }
}
