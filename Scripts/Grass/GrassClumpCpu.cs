using UnityEngine;

// CPU mirror of GrassCommon.hlsl's GrassClumpAt (the Voronoi clumps CSScatter
// assigns blades to), for the tests. The hashes are the same integer maths
// bit for bit; keep the two in sync.
public static class GrassClumpCpu
{
    public struct Clump
    {
        public Vector2 centre;     // grid-plane metres
        public uint id;
        public float heightScale;  // unit 0..1 (the scatter maps it to 1 +- clumpHeightVariation)
        public float facing;       // radians
        public float bend;
        public float colourVar;
        public float gap;          // CPU only: distance to the second-nearest point minus the nearest (m); ~0 on a border
    }

    const float TwoPi = 6.2831853f;

    public static uint Hash(uint x)
    {
        unchecked
        {
            x ^= x >> 16; x *= 0x7FEB352Du;
            x ^= x >> 15; x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }
    }

    public static uint HashInt3(int x, int y, int z)
    {
        unchecked { return Hash((uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)z * 0xCB1AB31Fu); }
    }

    public static float Hash01(uint x) => (Hash(x) & 0x00FFFFFFu) * (1f / 16777216f);

    public static int Axis(Vector3 up)
    {
        float ax = Mathf.Abs(up.x), ay = Mathf.Abs(up.y), az = Mathf.Abs(up.z);
        return (ay >= ax && ay >= az) ? 1 : (ax >= az ? 0 : 2);
    }

    public static Vector2 Plane(Vector3 p, int axis) =>
        axis == 1 ? new Vector2(p.x, p.z) : (axis == 0 ? new Vector2(p.y, p.z) : new Vector2(p.x, p.y));

    public static Clump At(Vector3 p, Vector3 up, float cell)
    {
        int axis = Axis(up);
        float cs = Mathf.Max(cell, 1e-3f);
        Vector2 q = Plane(p, axis) / cs;
        int cx = Mathf.FloorToInt(q.x), cy = Mathf.FloorToInt(q.y);
        float best = 1e30f, second = 1e30f;
        uint bestH = 0;
        Vector2 bestP = Vector2.zero;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int gx = cx + i, gy = cy + j;
            uint h = HashInt3(gx, gy, axis);
            var pt = new Vector2(gx + (h & 0xFFFFu) * (1f / 65536f), gy + (h >> 16) * (1f / 65536f));
            float d2 = (pt - q).sqrMagnitude;
            if (d2 < best) { second = best; best = d2; bestH = h; bestP = pt; }
            else if (d2 < second) second = d2;
        }
        return new Clump
        {
            centre = bestP * cs,
            id = bestH,
            heightScale = Hash01(bestH ^ 0xA511E9B3u),
            facing = Hash01(bestH ^ 0x63D83595u) * TwoPi,
            bend = Hash01(bestH ^ 0x1B873593u),
            colourVar = Hash01(bestH ^ 0xCC9E2D51u),
            gap = (Mathf.Sqrt(second) - Mathf.Sqrt(best)) * cs,
        };
    }
}
