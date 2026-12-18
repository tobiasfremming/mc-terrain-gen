using UnityEngine;

// Drips into a cave lake (water, caves round): no wind underground, so the surface lives from drops falling off the
// dripstones above it - small ripple rings (WaterRipples) at hashed points of the lake's water, each point dripping
// on its own period (1.2..5 s). Deterministic per seed; only while the camera is within `activeRange`. No allocation.
public class WaterCaveDrips : MonoBehaviour
{
    [Tooltip("A drip point drips while the camera is within this distance of it (m).")]
    public float activeRange = 45f;
    [Tooltip("Drip points: one per this many m^2 of water, clamped to [dripPointsMin, dripPoints].")]
    public float areaPerPoint = 25f;
    public int dripPointsMin = 8;
    public int dripPoints = 32;
    public float gain = 0.9f;

    WaterBodyDesc _desc;
    Vector3[] _points = new Vector3[0];
    float[] _period = new float[0], _next = new float[0];
    bool _set;

    // A plunge pool: the drops land within `radius` of the fall's foot, quickly (0.15..0.4 s): churn, not drips.
    public void SetImpact(in WaterBodyDesc desc, uint seed, Vector3 foot, float radius)
    {
        _impact = true; _impactAt = foot; _impactR = Mathf.Max(0.3f, radius);
        Set(desc, seed);
    }

    bool _impact;
    Vector3 _impactAt;
    float _impactR;

    public void Set(in WaterBodyDesc desc, uint seed)
    {
        _desc = desc;
        float area = desc.footprint != null && desc.footprint.wetCount > 0
            ? desc.footprint.wetCount * desc.footprint.cellSize * desc.footprint.cellSize : Mathf.PI * desc.radii.x * desc.radii.y;
        int n = _impact ? Mathf.Max(1, dripPoints) : Mathf.Clamp(Mathf.CeilToInt(area / Mathf.Max(1f, areaPerPoint)), Mathf.Max(1, dripPointsMin), Mathf.Max(1, dripPoints));
        _points = new Vector3[n]; _period = new float[n]; _next = new float[n];
        Vector3 c = desc.SurfaceCentre;
        float rx = desc.radii.x, rz = desc.radii.y;
        var f = desc.footprint;
        if (f != null && f.wetCount > 0)
        {
            Vector2 lo = f.boundsMin, hi = f.boundsMax;
            c = f.PlaneToWorld(0.5f * (lo.x + hi.x), 0.5f * (lo.y + hi.y));
            rx = 0.5f * (hi.x - lo.x); rz = 0.5f * (hi.y - lo.y);
        }
        int k = 0;
        for (int tries = 0; tries < 64 * n && k < n; tries++)
        {
            uint h = TerrainNoise.Hash(seed, (uint)tries, 0xD121u);
            float u = (h & 0xFFFF) / 65535f * 2f - 1f, v = (h >> 16) / 65535f * 2f - 1f;
            Vector3 p = new Vector3(c.x + u * rx, desc.level, c.z + v * rz);
            if (_impact) p = new Vector3(_impactAt.x + u * _impactR, desc.level, _impactAt.z + v * _impactR);
            if (_impact ? u * u + v * v > 1f : f != null ? !f.Contains(p) : u * u + v * v > 1f) continue;
            _points[k] = p;
            float h01 = (TerrainNoise.Hash(seed, (uint)k, 0x9E37u) & 0xFFFF) / 65535f;
            _period[k] = _impact ? 0.15f + 0.25f * h01 : 0.7f + 2.8f * h01;
            _next[k] = Time.time + _period[k] * ((h >> 8) & 0xFF) / 255f;
            k++;
        }
        if (k < n) { System.Array.Resize(ref _points, k); System.Array.Resize(ref _period, k); System.Array.Resize(ref _next, k); }
        _set = true;
    }

    void Update()
    {
        if (!_set || _points.Length == 0) return;
        var cam = Camera.main;
        if (cam == null) return;
        Vector3 c = cam.transform.position;
        float r2 = activeRange * activeRange;
        float t = Time.time;
        for (int i = 0; i < _points.Length; i++)
        {
            if (t < _next[i]) continue;
            _next[i] = t + _period[i];
            // per point, not per lake: a great lake's centre can be 90 m off while its shore is at your feet
            if ((_points[i] - c).sqrMagnitude > r2) continue;
            WaterRipples.Emit(_points[i], _impact ? 0.8f : gain);
        }
    }
}
