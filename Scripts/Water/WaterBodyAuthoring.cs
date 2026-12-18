using UnityEngine;

// A hand-placed water body (a lake above ground): the transform's position is the surface centre, its up the
// surface normal. Registers with the WaterSystem (created on demand) while enabled in Play mode and follows
// the transform if it moves. With the scene's chunk manager field available (and floodFill on) the water
// fills its basin (WaterFlood.Fill, out to 3 x the radii); otherwise it is the ellipse.
public class WaterBodyAuthoring : MonoBehaviour
{
    [Tooltip("Ellipse half-axes in metres: x along world X projected onto the plane, y across (WaterSystem.TangentFrame). " +
             "With flood fill they only bound it (3 x the larger radius).")]
    public Vector2 radii = new Vector2(20f, 14f);
    public WaterPreset preset;
    [Tooltip("Fill the basin from the centre through the terrain field (MCChunkManager) instead of the ellipse.")]
    public bool floodFill = true;
    [Tooltip("Flood-fill cell size (m).")]
    public float cellSize = WaterFlood.DefaultCellSize;

    WaterFootprint _footprint;
    DensityField _footprintField;
    float _lastFillTime = float.NegativeInfinity;
    bool _refillPending;

    // While the transform moves the fill reruns at most this often (s), plus once after it stops.
    public const float RefillInterval = 0.25f;

    int _id = -1;
    Vector3 _lastPos;
    Quaternion _lastRot;
    Vector2 _lastRadii;
    WaterPreset _lastPreset;

    public int BodyId => _id;

    public WaterBodyDesc Desc
    {
        get
        {
            var d = EllipseDesc;
            d.footprint = _footprint;
            return d;
        }
    }

    WaterBodyDesc EllipseDesc
    {
        get
        {
            Vector3 up = transform.up;
            return new WaterBodyDesc
            {
                centre = transform.position,
                up = up,
                radii = radii,
                level = Vector3.Dot(up, transform.position),
                preset = preset,
            };
        }
    }

    // `search`: also look for a manager that has not set its Instance yet (not every frame: FindFirstObjectByType).
    static DensityField SceneField(bool search = false)
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : search ? FindFirstObjectByType<MCChunkManager>() : null;
        return m != null ? m.PhysicsField : null;
    }

    // Re-runs the fill (or drops it) for the current transform/radii. True when the footprint changed.
    bool RefreshFootprint()
    {
        DensityField field = floodFill ? SceneField(search: true) : null;
        if (field == null) { bool had = _footprint != null; _footprint = null; _footprintField = null; return had; }
        var d = EllipseDesc;
        _footprint = WaterFlood.Fill(field, d, cellSize, WaterFlood.DefaultMaxExtent(d), name);
        _footprintField = field;
        _lastFillTime = Time.unscaledTime;
        _refillPending = false;
        return true;
    }

    void OnEnable()
    {
        if (!Application.isPlaying) return;
        RefreshFootprint();
        _id = WaterSystem.GetOrCreate().Register(Desc);
        Remember();
    }

    void OnDisable()
    {
        if (_id >= 0 && WaterSystem.Instance != null) WaterSystem.Instance.Unregister(_id);
        _id = -1;
    }

    void Update()
    {
        if (_id < 0 || WaterSystem.Instance == null) return;
        bool moved = transform.position != _lastPos || transform.rotation != _lastRot || radii != _lastRadii;
        // the chunk manager may publish its field after this enabled (or swap it): fill once it is there
        DensityField current = floodFill ? SceneField() : null;
        bool fieldChanged = floodFill ? current != null && current != _footprintField : _footprint != null;
        // throttled: a fill is up to ~40k field samples plus a mesh rebuild
        bool settle = !moved && _refillPending;   // stopped: one last fill at the final position
        if (!moved && !fieldChanged && !settle && preset == _lastPreset) return;
        if (fieldChanged || settle || (moved && Time.unscaledTime - _lastFillTime >= RefillInterval)) RefreshFootprint();
        else if (moved && floodFill) _refillPending = true;   // meanwhile the old footprint moves with the body
        WaterSystem.Instance.UpdateBody(_id, Desc);
        Remember();
    }

    void Remember() { _lastPos = transform.position; _lastRot = transform.rotation; _lastRadii = radii; _lastPreset = preset; }

    void OnDrawGizmosSelected()
    {
        var d = Desc;
        Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.8f);
        if (d.footprint != null) { d.footprint.DrawGizmoOutline(); return; }
        Gizmos.matrix = WaterSystem.BodyMatrix(d);
        const int kSeg = 48;
        for (int s = 0; s < kSeg; s++)
        {
            float a0 = s * Mathf.PI * 2f / kSeg, a1 = (s + 1) * Mathf.PI * 2f / kSeg;
            Gizmos.DrawLine(new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)), new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1)));
        }
        Gizmos.matrix = Matrix4x4.identity;
    }
}
