using UnityEngine;

// Heights of dug ground kept at hand: a grid a quarter of a metre wide, each place looked up in the density field when it is first asked for, smooth in between. For those who ask hundreds of times a frame
// (WoodWorld.ground). Main thread. Whoever hears that the ground changed calls Forget, before anybody asks again.
public sealed class GroundHeights
{
    const float kCell = 0.25f; readonly DensityField _field; readonly Vector3 _low; readonly float _level; readonly int _nx, _nz; readonly float[] _at;
    // middle: of the top of the ground; outside of wide (x) and length (z) it is level
    public GroundHeights(DensityField field, Vector3 middle, float wide, float length) { _field = field; _level = middle.y; _low = middle - new Vector3(0.5f * wide, 0f, 0.5f * length); _nx = Mathf.CeilToInt(wide / kCell) + 1; _nz = Mathf.CeilToInt(length / kCell) + 1; _at = new float[_nx * _nz]; Forget(); }

    public float At(float x, float z)
    {
        x = (x - _low.x) / kCell; z = (z - _low.z) / kCell; int i = Mathf.FloorToInt(x), k = Mathf.FloorToInt(z); if (i < 0 || k < 0 || i >= _nx - 1 || k >= _nz - 1) return _level; x -= i; z -= k;
        return Mathf.Lerp(Mathf.Lerp(One(i, k), One(i + 1, k), x), Mathf.Lerp(One(i, k + 1), One(i + 1, k + 1), x), z);
    }
    public void Forget() { for (int i = 0; i < _at.Length; i++) _at[i] = float.NaN; }
    public void Forget(Bounds b)
    {
        int x0 = Mathf.Max(0, Mathf.FloorToInt((b.min.x - 1f - _low.x) / kCell)), x1 = Mathf.Min(_nx - 1, Mathf.CeilToInt((b.max.x + 1f - _low.x) / kCell)), z0 = Mathf.Max(0, Mathf.FloorToInt((b.min.z - 1f - _low.z) / kCell)), z1 = Mathf.Min(_nz - 1, Mathf.CeilToInt((b.max.z + 1f - _low.z) / kCell));
        for (int k = z0; k <= z1; k++) for (int i = x0; i <= x1; i++) _at[k * _nx + i] = float.NaN;
    }

    // From above down to the ground, then closer in
    float One(int i, int k)
    {
        ref float h = ref _at[k * _nx + i]; if (!float.IsNaN(h)) return h; var p = new Vector3(_low.x + i * kCell, _level + 4f, _low.z + k * kCell); float up = p.y;
        for (int n = 0; n < 150; n++) { float d = _field.Sample(p); if (d > 0f) { float lo = p.y, hi = up; for (int j = 0; j < 6; j++) { p.y = 0.5f * (lo + hi); if (_field.Sample(p) > 0f) lo = p.y; else hi = p.y; } return h = lo; } up = p.y; p.y -= Mathf.Clamp(-d * 0.7f, 0.05f, 1f); }
        return h = p.y;
    }
}
