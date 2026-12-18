using UnityEngine;
using UnityEngine.Rendering;

// The underwater fog for one camera (Shaders/Water/WaterUnderwater.shader). Added to the view camera by
// WaterSystem the first time the camera goes under a water body, and enabled only while it is under one, so
// above water it costs nothing. While enabled it draws one screen quad twice per frame (two materials of the
// same shader: transmittance multiply at Transparent+100, scatter add at Transparent+101 - the queue order
// fixes the draw order), for this camera only. No URP renderer asset edits.
[DefaultExecutionOrder(10010)]   // after WaterSystem (10000), which enables/disables this and sets the globals
[RequireComponent(typeof(Camera))]
public class WaterUnderwater : MonoBehaviour
{
    [Tooltip("The fog shader (MarchingCubes/WaterUnderwater). Found by name when unset.")]
    public Shader shader;

    Camera _cam;
    Mesh _quad;
    Material _multiply, _add;
    bool _warned;

    static readonly int ID_SrcBlend = Shader.PropertyToID("_SrcBlend");
    static readonly int ID_DstBlend = Shader.PropertyToID("_DstBlend");
    static readonly int ID_Pass = Shader.PropertyToID("_UnderwaterPass");

    void LateUpdate()
    {
        if (_cam == null) _cam = GetComponent<Camera>();
        if (_cam == null || !Ensure()) return;
        var bounds = new Bounds(_cam.transform.position, Vector3.one * 1e4f);   // never culled
        Draw(_multiply, bounds);
        Draw(_add, bounds);
    }

    void Draw(Material m, Bounds bounds)
    {
        var rp = new RenderParams(m)
        {
            camera = _cam,
            layer = FirstLayer(_cam.cullingMask),
            shadowCastingMode = ShadowCastingMode.Off,
            lightProbeUsage = LightProbeUsage.Off,   // the ambient probe: the same SH as the water surface
            receiveShadows = false,
            worldBounds = bounds,
        };
        Graphics.RenderMesh(rp, _quad, 0, Matrix4x4.identity);
    }

    static int FirstLayer(int mask)
    {
        for (int l = 0; l < 32; l++) if ((mask & (1 << l)) != 0) return l;
        return 0;
    }

    bool Ensure()
    {
        if (_multiply != null && _add != null && _quad != null) return true;
        Shader sh = shader != null ? shader : Shader.Find("MarchingCubes/WaterUnderwater");
        if (sh == null)
        {
            if (!_warned) Debug.LogWarning("[WaterUnderwater] Shader 'MarchingCubes/WaterUnderwater' not found; no underwater fog.");
            _warned = true;
            return false;
        }
        _multiply = MakeMaterial(sh, "Underwater transmittance", BlendMode.DstColor, BlendMode.Zero, 0f, 3100);
        _add = MakeMaterial(sh, "Underwater scatter", BlendMode.One, BlendMode.One, 1f, 3101);
        _quad = BuildQuad();
        return true;
    }

    static Material MakeMaterial(Shader sh, string name, BlendMode src, BlendMode dst, float pass, int queue)
    {
        var m = new Material(sh) { name = name, hideFlags = HideFlags.DontSave, renderQueue = queue };
        m.SetFloat(ID_SrcBlend, (float)src);
        m.SetFloat(ID_DstBlend, (float)dst);
        m.SetFloat(ID_Pass, pass);
        return m;
    }

    // uv 0..1 is all the vertex shader reads (it maps uv straight to clip space).
    static Mesh BuildQuad()
    {
        var mesh = new Mesh { name = "UnderwaterQuad", hideFlags = HideFlags.DontSave };
        mesh.vertices = new[] { new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f) };
        mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
        mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e4f);
        return mesh;
    }

    void OnDestroy()
    {
        SafeDestroy(_multiply); SafeDestroy(_add); SafeDestroy(_quad);
        _multiply = _add = null; _quad = null;
    }

    static void SafeDestroy(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }
}
