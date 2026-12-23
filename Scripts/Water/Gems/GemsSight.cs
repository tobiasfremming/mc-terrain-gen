using UnityEngine;

// Where there is water to be seen: the maps of GemsWater.cs are only drawn when there is. The ground is cut into blocks of 16 x 16 cells; each knows between which heights its water stands.
// A block is in sight when its box is inside the camera's view and not behind something nearer: the last is asked of a coarse picture of the farthest depths (GrassHiZFeature's pyramid),
// some frames old. So "hidden" may be late, and nothing that is DRAWN may hang on it, only how often the maps are renewed.
public sealed class GemsSight
{
    public const int Block = GemsFlow.Block;
    public readonly int blocks; readonly int _n; readonly float _x, _z, _cell, _sea; readonly float[] _low, _high; readonly bool[] _salt; bool _beyond; int _last;
    public const float Reach = 2000f;   // m of open sea past the maps that count

    public GemsSight(int n, float cell, Vector2 corner, float sea)
    {
        _n = n; _cell = cell; _x = corner.x; _z = corner.y; _sea = sea; blocks = (n + Block - 1) / Block; _low = new float[blocks * blocks]; _high = new float[blocks * blocks]; _salt = new bool[blocks * blocks];
        for (int k = 0; k < _low.Length; k++) { _low[k] = 1f; _high[k] = 0f; }
    }

    // ground, levels: the maps of GemsWaterLive.cs (x the ground; x the lower storey's water, y the upper one's).
    public void Look(int block, Vector2[] ground, Vector2[] levels)
    {
        int bx = block % blocks, bz = block / blocks, x1 = Mathf.Min(bx * Block + Block, _n - 1), z1 = Mathf.Min(bz * Block + Block, _n - 1); float low = float.MaxValue, high = float.MinValue; bool salt = false;
        for (int j = bz * Block; j <= z1; j++)
            for (int i = bx * Block; i <= x1; i++)
            {
                int q = j * _n + i; float g = ground[q].x, top = Mathf.Max(levels[q].x, levels[q].y); if (top < g - 0.6f) continue;   // the waves lap up the shore
                if (g < low) low = g; if (top > high) high = top; salt |= Mathf.Abs(levels[q].x - _sea) < 0.08f;
            }
        _low[block] = low; _high[block] = high; _salt[block] = salt;
    }
    public void LookAll(Vector2[] ground, Vector2[] levels)
    {
        for (int k = 0; k < _low.Length; k++) Look(k, ground, levels);
        _beyond = false; for (int k = 0; k < blocks; k++) _beyond |= _salt[k] || _salt[(blocks - 1) * blocks + k] || _salt[k * blocks] || _salt[k * blocks + blocks - 1];
    }
    public bool Wet(int block) => _high[block] >= _low[block];

    // Is there water within `metres` of p, along x and z?
    public bool Near(Vector2 p, float metres) => In(p.x - metres, p.y - metres, p.x + metres, p.y + metres, false);
    // Is there any of the sea in this rectangle?
    public bool Sea(float x0, float z0, float x1, float z1) => In(x0, z0, x1, z1, true);
    bool In(float x0, float z0, float x1, float z1, bool salt)
    {
        float s = Block * _cell, end = _n * _cell; if (_beyond && (x0 < _x || z0 < _z || x1 > _x + end || z1 > _z + end)) return true;
        int a0 = Mathf.Max(Mathf.FloorToInt((x0 - _x) / s), 0), b0 = Mathf.Max(Mathf.FloorToInt((z0 - _z) / s), 0), a1 = Mathf.Min(Mathf.FloorToInt((x1 - _x) / s), blocks - 1), b1 = Mathf.Min(Mathf.FloorToInt((z1 - _z) / s), blocks - 1);
        for (int b = b0; b <= b1; b++) for (int a = a0; a <= a1; a++) if (Wet(b * blocks + a) && (!salt || _salt[b * blocks + a])) return true;
        return false;
    }

    // Is any water in view, or anything within `side` metres beside it and `up` metres over it? planes: xyz inwards, w. depths: null = nothing hides anything.
    // view: a box round all that the camera can see. Without it the planes let through long boxes that lie beside or behind the camera, as the open sea does.
    public bool Any(Vector4[] planes, float side, float up, Depths depths, Bounds? view = null)
    {
        int m = _low.Length;
        for (int o = 0; o < m; o++)   // the one that was seen last is most likely seen again
        {
            int k = _last + o; if (k >= m) k -= m; if (!Wet(k)) continue;
            float s = Block * _cell, x = _x + k % blocks * s, z = _z + k / blocks * s; Vector3 min = new Vector3(x - side, _low[k], z - side), max = new Vector3(x + s + side, _high[k] + up, z + s + side);
            if (Meets(view, min, max) && Inside(planes, min, max) && (depths == null || !depths.Hides(min, max))) { _last = k; return true; }
        }
        if (!_beyond) return false;
        float e = _n * _cell, y0 = _sea - 5f, y1 = _sea + up;
        return Out(_x - Reach, _z - Reach, _x, _z + e + Reach) || Out(_x + e, _z - Reach, _x + e + Reach, _z + e + Reach) || Out(_x, _z - Reach, _x + e, _z) || Out(_x, _z + e, _x + e, _z + e + Reach);
        bool Out(float x0, float z0, float x1, float z1) { Vector3 min = new Vector3(x0, y0, z0), max = new Vector3(x1, y1, z1); return Meets(view, min, max) && Inside(planes, min, max) && (depths == null || !depths.Hides(min, max)); }
    }
    static bool Meets(Bounds? view, Vector3 min, Vector3 max)
    {
        if (view == null) return true; Vector3 a = view.Value.min, b = view.Value.max;
        return a.x <= max.x && b.x >= min.x && a.y <= max.y && b.y >= min.y && a.z <= max.z && b.z >= min.z;
    }
    static bool Inside(Vector4[] planes, Vector3 min, Vector3 max)
    {
        for (int i = 0; i < planes.Length; i++) { var p = planes[i]; if (p.x * (p.x > 0f ? max.x : min.x) + p.y * (p.y > 0f ? max.y : min.y) + p.z * (p.z > 0f ? max.z : min.z) + p.w < 0f) return false; }
        return true;
    }

    // A coarse picture of how far one can see: in each square of the screen the farthest depth.
    public sealed class Depths
    {
        public int wide, high; public float[] far; public Matrix4x4 viewProj; public bool reversed, flip;
        public float texelsWide, texelsHigh;   // of the whole screen: the last column and row may be only partly on it
        public bool Hides(Vector3 min, Vector3 max)
        {
            float x0 = float.MaxValue, y0 = x0, x1 = float.MinValue, y1 = x1, near = reversed ? 0f : 1f;
            for (int k = 0; k < 8; k++)
            {
                Vector4 c = viewProj * new Vector4((k & 1) == 0 ? min.x : max.x, (k & 2) == 0 ? min.y : max.y, (k & 4) == 0 ? min.z : max.z, 1f); if (c.w < 0.05f) return false;   // round the camera, or behind it in part
                float x = c.x / c.w, y = c.y / c.w, z = c.z / c.w; if (flip) y = -y; near = reversed ? Mathf.Max(near, z) : Mathf.Min(near, z);
                x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y);
            }
            if (x1 < -1f || y1 < -1f || x0 > 1f || y0 > 1f) return false;   // off this picture: it cannot tell
            int a0 = Cell(x0, texelsWide, wide), a1 = Cell(x1, texelsWide, wide), b0 = Cell(y0, texelsHigh, high), b1 = Cell(y1, texelsHigh, high);
            for (int b = b0; b <= b1; b++) for (int a = a0; a <= a1; a++) { float d = far[b * wide + a]; if (reversed ? near >= d : near <= d) return false; }
            return true;
        }
        static int Cell(float ndc, float texels, int count) => Mathf.Clamp(Mathf.FloorToInt((Mathf.Clamp(ndc, -1f, 1f) * 0.5f + 0.5f) * texels), 0, count - 1);
    }
}
