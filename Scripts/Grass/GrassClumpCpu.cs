using UnityEngine;

// CPU mirror of GrassCommon.hlsl's GrassClumpAt (the domain-warped Voronoi
// clumps CSScatter assigns blades to) and its pull / height helpers, for the
// tests. The hashes are the same integer maths bit for bit, the floats in the
// same order; keep the two in sync.
public static class GrassClumpCpu
{
    public struct Clump
    {
        public Vector2 centre;     // warped grid-plane metres
        public Vector2 offset;     // the point's warped grid-plane position minus centre (m)
        public float gap;          // F2 - F1 (m): distance to the second-nearest point minus the nearest; 0 on a border
        public uint id;
        public uint secondId;      // CPU only: the second-nearest cell's hash (which border a point is near)
        public float heightScale;  // unit 0..1 (the scatter maps it to 1 +- clumpHeightVariation)
        public float heightFeathered; // gap-weighted mean of the 3x3 neighbours' heightScale (= GrassClumpHeightUnit)
        public float facing;       // radians
        public float bend;
        public float colourVar;
        public float pullVar;      // hash cubed
    }

    public const float WarpPeriod = 1.5f, PullBand = 0.35f, Feather = 0.35f, EdgeBand = 0.5f;   // = GRASS_CLUMP_*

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

    // = GrassLattice01 / GrassValueNoise
    public static float Lattice01(int x, int y, int salt) => (HashInt3(x, y, salt) & 0x00FFFFFFu) * (1f / 16777216f);

    public static float ValueNoise(Vector2 p, int salt)
    {
        float flx = Mathf.Floor(p.x), fly = Mathf.Floor(p.y);
        int x = (int)flx, y = (int)fly;
        float fx = p.x - flx, fy = p.y - fly;
        float ux = fx * fx * (3f - 2f * fx), uy = fy * fy * (3f - 2f * fy);
        float a = Lattice01(x, y, salt), b = Lattice01(x + 1, y, salt);
        float c = Lattice01(x, y + 1, salt), d = Lattice01(x + 1, y + 1, salt);
        float ab = a + (b - a) * ux, cd = c + (d - c) * ux;
        float v = ab + (cd - ab) * uy;
        return v * 2f - 1f;
    }

    // = GrassClumpAt. warp: clumpWarp in cells (0 = the plain Voronoi).
    public static Clump At(Vector3 p, Vector3 up, float cell, float warp = 0f)
    {
        int axis = Axis(up);
        float cs = Mathf.Max(cell, 1e-3f);
        Vector2 q = Plane(p, axis) / cs;
        Vector2 wq = q * (1f / WarpPeriod);
        q += warp * new Vector2(ValueNoise(wq, axis + 0x100), ValueNoise(wq, axis + 0x200));
        int cx = Mathf.FloorToInt(q.x), cy = Mathf.FloorToInt(q.y);
        float best = 1e30f, second = 1e30f;
        uint bestH = 0, secondH = 0;
        Vector2 bestP = Vector2.zero;
        var dd = new float[9];
        var hh = new uint[9];
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int gx = cx + i, gy = cy + j;
            uint h = HashInt3(gx, gy, axis);
            var pt = new Vector2(gx + (h & 0xFFFFu) * (1f / 65536f), gy + (h >> 16) * (1f / 65536f));
            float d2 = (pt - q).sqrMagnitude;
            dd[(j + 1) * 3 + (i + 1)] = d2;
            hh[(j + 1) * 3 + (i + 1)] = h;
            if (d2 < best) { second = best; secondH = bestH; best = d2; bestH = h; bestP = pt; }
            else if (d2 < second) { second = d2; secondH = h; }
        }
        // = GrassClumpAt's height feather: neighbour k weighted 1 - smoothstep(0, Feather, d_k - F1) (cell units).
        float f1 = Mathf.Sqrt(best);
        float wSum = 0f, hSum = 0f;
        for (int k = 0; k < 9; k++)
        {
            float wk = 1f - SmoothStep(0f, Feather, Mathf.Sqrt(dd[k]) - f1);
            wSum += wk;
            hSum += wk * Hash01(hh[k] ^ 0xA511E9B3u);
        }
        float pv = Hash01(bestH ^ 0x85EBCA6Bu);
        return new Clump
        {
            centre = bestP * cs,
            offset = (q - bestP) * cs,
            gap = (Mathf.Sqrt(second) - Mathf.Sqrt(best)) * cs,
            id = bestH,
            secondId = secondH,
            heightScale = Hash01(bestH ^ 0xA511E9B3u),
            heightFeathered = hSum / wSum,
            facing = Hash01(bestH ^ 0x63D83595u) * TwoPi,
            bend = Hash01(bestH ^ 0x1B873593u),
            colourVar = Hash01(bestH ^ 0xCC9E2D51u),
            pullVar = pv * pv * pv,
        };
    }

    // = HLSL smoothstep
    static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // = GrassClumpPull: the fraction of the way to the centre a root moves (CSScatter: dq = -offset x this).
    public static float Pull(in Clump c, float clumpPull, float cell) =>
        clumpPull * c.pullVar * SmoothStep(0f, PullBand * cell, c.gap);

    // = GrassClumpHeightUnit (the feather is computed in At, over every 3x3 neighbour)
    public static float HeightUnit(in Clump c) => c.heightFeathered;

    // = GrassClumpEdgeScale
    public static float EdgeScale(in Clump c, float cell, float edgeHeight) =>
        edgeHeight + (1f - edgeHeight) * SmoothStep(0f, EdgeBand * cell, c.gap);

    // CSScatter's root pull on a flat (axis-1) world: the pulled grid-plane position.
    public static Vector2 PulledPlane(Vector3 p, Vector3 up, float cell, float warp, float clumpPull)
    {
        var c = At(p, up, cell, warp);
        return Plane(p, Axis(up)) - c.offset * Pull(c, clumpPull, cell);
    }
}
