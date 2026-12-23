using System.Collections.Generic;
using UnityEngine;

// The ground of GemsWaterLab, as a function: an island with a bay bitten out of it, a cliff with a pool on top, a stream from the pool over the cliff into a
// plunge pool and on to the bay, and a brook down the east side. The streams find their own height: they follow the ground under their course and never climb.
public static class GemsLabGround
{
    public const float PoolLevel = 9.5f, PlungeLevel = 2.6f, SeaFloor = -14f, PoolRadius = 8.6f, PlungeRadius = 3.9f;
    public static readonly Vector2 Pool = new Vector2(-4f, 66f), Plunge = new Vector2(-3f, 46.7f);
    public static readonly Vector3 Lip = new Vector3(-3f, 9.36f, 50.1f);
    public const float LipHalf = 1.15f, LipSpeed = 1.7f;
    public static readonly Vector2 Foot = new Vector2(Lip.x, Lip.z - LipSpeed * Mathf.Sqrt(2f * (Lip.y - PlungeLevel) / 9.81f));   // where the fall lands
    static readonly Vector2 kIsland = new Vector2(0f, 34f), kBay = new Vector2(6f, -26f);

    public sealed class Course
    {
        public string name; public Vector2[] at, flow; public float[] level, half, steep;   // every kStep metres: place, current (m/s), height of the water, half its width, 0..1 white water
        public float along => (at.Length - 1) * kStep;
        public bool endsAtLip; public float deep;
        public Rect box;
        public Kulp[] kulper = new Kulp[0];
    }
    // Rock pools (Norwegian: kulper): deep, calm basins the stream has scoured in its rocky bed, in the bends and below the steps. Their water is level; the
    // stream drops into each of them over a small step, and leaves it over the lip on the other side.
    public struct Kulp { public Vector2 at; public float r, level, deep; public int from, to; }   // from..to: the stretch of the course that is level with it
    const float kStep = 0.4f, kBank = 2.8f;

    struct Spot { public float r, level, half, steep; public Vector2 flow; public bool beyond; }   // the nearest bit of a course

    static Course[] _courses;
    public static Course[] Courses => _courses ??= new[]
    {
        Lay("Upper stream", PoolLevel - 0.02f, Lip.y, 1.25f, 0.35f, true, new Vector2(-4f, 59.5f), new Vector2(-3.7f, 56f), new Vector2(-3f, 53f), new Vector2(-3f, 50.1f)),
        Lay("Lower stream", PlungeLevel - 0.02f, -0.5f, 1.35f, 0.38f, false, new Vector2(-3f, 44.6f), new Vector2(-1.4f, 41f), new Vector2(-4.8f, 36.5f), new Vector2(-0.6f, 32f), new Vector2(-3.2f, 27.5f), new Vector2(1f, 23f), new Vector2(2f, 18f), new Vector2(3f, 12f)),
        Lay("Brook", 99f, -0.5f, 0.85f, 0.26f, false, new Vector2(29.5f, 54.6f), new Vector2(32.5f, 50.6f), new Vector2(38f, 45f), new Vector2(33f, 37f), new Vector2(41f, 29f), new Vector2(37f, 20f), new Vector2(42f, 11f), new Vector2(39f, 3f)),
    };

    public static float Height(Vector2 p)
    {
        float h = Base(p);
        foreach (var c in Courses) h = Carve(c, p, h);
        foreach (var c in Courses) foreach (var k in c.kulper) h = Scour(c, k, p, h);
        return Sill(p, h);
    }

    // Rock under the last of the upper stream, and a rounded ledge a little below the first of the fall: the water never hangs over nothing.
    static float Sill(Vector2 p, float h)
    {
        float past = Lip.z - p.y, x = Mathf.Abs(p.x - Lip.x) - LipHalf;
        if (past < -2.5f || past > 1.2f || x > 1.5f) return h;
        float top = Lip.y - 0.33f - 9f * Mathf.Max(0f, past) * Mathf.Max(0f, past) - 0.5f * Smooth((-past - 0.6f) / 1.9f);
        return Mathf.Max(h, top + 0.5f * Smooth((x + 0.25f) / 0.5f) - 7f * Mathf.Max(0f, x - 0.4f));
    }

    // 1 on the stone of the pools and along the streams, 0 elsewhere; `level` the height of that water (-100 = none near).
    public static float Stone(Vector2 p, out float level)
    {
        float sum = 0f, of = 0f, stone = 0f;
        // Where two waters are near, the higher one has most of the say, without a jump: the stream above the fall wets the rock below it too.
        void Near(float d, float at) { float s = 1f - Smooth(d / 1.8f), w = s * s * Mathf.Exp(0.6f * at); sum += w * at; of += w; stone = Mathf.Max(stone, s); }
        Near((p - Pool).magnitude - PoolRadius, PoolLevel); Near((p - Plunge).magnitude - PlungeRadius, PlungeLevel);
        foreach (var c in Courses) {
            foreach (var k in c.kulper) Near((p - k.at).magnitude - k.r, k.level);
            if (Inside(c, p, 2.5f) && Nearest(c, p, out Spot s)) Near(s.r - s.half + 3.5f * Smooth((0.35f - s.level) / 0.5f), s.level);   // sand again where it runs out into the bay
        }
        level = of > 1e-6f ? sum / of : -100f; return stone;
    }

    // How easily the ground gives to running water: 0 rock .. 1.7 loose sand, in patches, so that a new stream wanders.
    public static float Soft(Vector2 p)
    {
        float n = Noise(p * 0.45f + new Vector2(31f, 7f)) * 0.65f + Noise(p * 1.5f) * 0.35f; return Mathf.Lerp(1f, 0.3f, Stone(p, out _)) * Mathf.Lerp(0.25f, 1.7f, Smooth((n - 0.25f) / 0.5f));
    }

    // What feeds them (m3/s), and how rough their beds are: just so rough that this much water stands as high in them as they were laid out for.
    public const float PoolGives = 0.7f, BrookGives = 0.35f;
    public static Vector2 BrookHead => Courses[2].at[3];
    public static float Rough(Vector2 p)
    {
        float n = 0.025f;
        foreach (var c in Courses)
        {
            if (!Inside(c, p, 1f)) continue;
            foreach (var k in c.kulper) if ((p - k.at).sqrMagnitude < (k.r + 1f) * (k.r + 1f)) return 0.03f;   // scoured smooth: the water leaves over the lip without rising
            for (int i = 0; i < c.at.Length; i++)
            {
                if ((p - c.at[i]).sqrMagnitude > (c.half[i] + 0.6f) * (c.half[i] + 0.6f)) continue;
                int a = Mathf.Max(i - 4, 0), b = Mathf.Min(i + 4, c.at.Length - 1); float fall = Mathf.Max((c.level[a] - c.level[b]) / ((b - a) * kStep), 0f), h = c.deep * 0.72f, run = (c.name == "Brook" ? BrookGives : PoolGives) / (2f * c.half[i]) * 1.2f;
                n = Mathf.Max(n, Mathf.Clamp(Mathf.Sqrt(Mathf.Max((9.81f * h * fall - 0.25f * run) * Mathf.Pow(h, 7f / 3f) / (9.81f * run * run), 0f)), 0.025f, 0.25f));
            }
        }
        return n;
    }

    // Before the streams cut in.
    static float Base(Vector2 p)
    {
        float land = (p - kIsland).magnitude - 82f, bay = 52f - (p - kBay).magnitude;
        float d = SmoothMax(land, bay, 16f) + 9f * (Noise(p * 0.035f) - 0.5f) + 3f * (Noise(p * 0.11f) - 0.5f);   // metres to the shore, below 0 on land
        float h = d > 0f ? Mathf.Max(-0.12f * d - 0.0016f * d * d, SeaFloor) : 0.075f * -d + 0.0045f * d * d;
        if (d < 0f) h += Mathf.Clamp01(-d / 14f) * 3.2f * (Noise(p * 0.06f + new Vector2(9f, 4f)) - 0.35f);

        // the cliff: a low side with the plunge pool in it, a high side, and a wall between them that wanders except at the fall
        float x = Mathf.Abs(p.x + 3f), here = (1f - Smooth((x - 13f) / 16f)) * (1f - Smooth((p.y - 78f) / 24f));
        if (here > 0f)
        {
            float wall = 50f + Mathf.Clamp01((x - 2.5f) / 3f) * (3.6f * (Noise(p * 0.31f) - 0.35f) - 0.02f * x * x * 0.4f);
            wall -= 1.1f * Smooth((x - 0.95f) / 0.7f) * (1f - Smooth((x - 3.2f) / 2f));   // shoulders of rock hold the stream until it has left the edge
            float low = Mathf.Min(h, 0.12f * (p.y - 24f) + 0.5f + 0.5f * Noise(p * 0.5f)), r = (p - Plunge).magnitude;
            low = Mathf.Lerp(Mathf.Max(low, PlungeLevel + 0.4f), low, Smooth((r - 5.5f) / 4f));   // the pool's rim
            low = Mathf.Lerp(PlungeLevel - 1.6f + 1.75f * Smooth((r - 1.2f) / (PlungeRadius - 1f)), low, Smooth((r - PlungeRadius) / 2.4f));
            float high = Mathf.Max(h, PoolLevel + 0.45f + 0.5f * (Noise(p * 0.2f) - 0.5f));
            h = Mathf.Lerp(h, Mathf.Lerp(low, high, Smooth((p.y - wall + 0.6f + 0.5f * (Noise(p * 1.1f) - 0.5f)) / 1.3f)), here);
        }
        float q = (p - Pool).magnitude, bowl = Mathf.Min(PoolLevel + 0.4f, PoolLevel - 2f + 2.05f * Smooth((q - 2.5f) / (PoolRadius - 2.5f)) + Mathf.Max(0f, q - PoolRadius) * 0.25f);
        return Mathf.Lerp(bowl, h, Smooth((q - PoolRadius - 0.8f) / 3.5f));
    }

    static float Carve(Course c, Vector2 p, float h)
    {
        if (!Inside(c, p, kBank + 4f) || !Nearest(c, p, out Spot s) || s.r >= s.half + kBank + 4f) return h;
        float r = s.r - s.half, level = s.level;
        if (level < -0.2f && h < level) return h;   // out in the bay: deep enough already
        float bed = level - c.deep * (1f - s.r * s.r / (s.half * s.half)) * (0.75f + 0.5f * Noise(p * 1.4f)), bank = level + Mathf.Min(r * 0.4f, 0.4f);
        float cut = Mathf.Lerp(r < 0f ? bed : bank, h, Smooth(r / kBank));
        bool pool = (p - Plunge).magnitude < PlungeRadius + 0.8f || (p - Pool).magnitude < PoolRadius + 0.8f;
        if (pool || s.beyond && c.endsAtLip) return Mathf.Min(cut, h);   // no bank across a pool, nor in the air below the lip
        // where the land falls away beside the stream, a low bank holds the water in
        float past = Mathf.Max(0f, r - 1.2f), hold = level + Mathf.Min(r * 0.4f, 0.4f) - past * (0.38f + 0.3f * past) - 2f * Mathf.Max(0f, 0.3f - level);
        return r > 0f ? Mathf.Max(cut, hold) : cut;
    }

    // A basin with steep, uneven sides and a round floor; beside the stream a low rim of rock holds it in.
    static float Scour(Course c, Kulp k, Vector2 p, float h)
    {
        float d = (p - k.at).magnitude - k.r; if (d > 4f) return h;
        float uneven = 0.35f * (Noise(p * 1.3f + new Vector2(5f, 17f)) - 0.5f);
        if (d < 0f) return Mathf.Min(h, k.level - k.deep * Smooth((uneven - d) / (0.6f * k.r)));
        Nearest(c, p, out Spot s); float past = Mathf.Max(0f, d - 1f), rim = k.level + Mathf.Min(d * 0.5f, 0.35f) - past * (0.4f + 0.3f * past);
        return Mathf.Max(h, Mathf.Lerp(h, rim, Smooth((s.r - s.half) / 0.5f)));   // open where the stream comes in and goes out
    }

    // The still water over p: its height, and the current. Outside the pools and streams the surface dives into the ground; the sea lies under all the land.
    public static GemsStill Water(Vector2 p)
    {
        var w = new GemsStill { level = 0f, upper = -100f };
        Vector2 flow = Vector2.zero; float sum = 0.02f;
        void Add(Vector2 v, float weight) { flow += v * weight; sum += weight; }

        float q = (p - Pool).magnitude; Vector2 lip = new Vector2(Lip.x, Lip.z), to = lip - p;
        w.upper = Mathf.Max(w.upper, PoolLevel - Dive(q - PoolRadius));
        Add(to.normalized * (1.1f / (1f + 0.35f * to.magnitude)), 1f - Smooth((q - PoolRadius) / 1.5f));
        q = (p - Plunge).magnitude; w.level = Mathf.Max(w.level, PlungeLevel - Dive(q - PlungeRadius));
        w.pond = q < PlungeRadius || (p - Pool).magnitude < PoolRadius;
        Vector2 off = p - Foot; Add(off / Mathf.Max(off.magnitude, 0.3f) * (1.3f / (1f + 0.5f * off.magnitude)), 1f - Smooth((q - PlungeRadius + 0.6f) / 1.8f));
        foreach (var c in Courses)
        {
            if (!Inside(c, p, 6f) || !Nearest(c, p, out Spot s)) continue;
            float at = s.level - Dive(s.r - s.half);
            if (c.endsAtLip) w.upper = Mathf.Max(w.upper, at); else w.level = Mathf.Max(w.level, at);
            float weight = 1f - Smooth((s.r - s.half - 0.3f) / 1.6f), x = Mathf.Min(s.r / s.half, 1f);
            float calm = 0f;
            foreach (var k in c.kulper)   // slow water, turning a little on the side away from the stream
            {
                Vector2 o = p - k.at; float d = o.magnitude; if (d > k.r + 3f) continue;
                w.level = Mathf.Max(w.level, k.level - Dive(d - k.r)); w.pond |= d < k.r;
                float inside = 1f - Smooth((d - 0.55f * k.r) / (0.6f * k.r)); calm = Mathf.Max(calm, inside);
                Vector2 way = c.at[k.to] - c.at[k.from]; float turn = Mathf.Sign(way.x * (k.at.y - c.at[(k.from + k.to) / 2].y) - way.y * (k.at.x - c.at[(k.from + k.to) / 2].x));
                Add(new Vector2(o.y, -o.x) * (-turn * 0.22f / Mathf.Max(k.r, 0.5f)), inside);
            }
            Add(s.flow * (1f - 0.55f * x * x), 2f * weight * (1f - 0.75f * calm)); w.steep = Mathf.Max(w.steep, s.steep * weight * (1f - calm));
        }
        w.flow = flow / Mathf.Max(sum, 1f);
        return w;
    }
    static float Dive(float past) => Mathf.Max(0f, past - 0.9f) * 3f;

    static bool Inside(Course c, Vector2 p, float by) => p.x > c.box.xMin - by && p.x < c.box.xMax + by && p.y > c.box.yMin - by && p.y < c.box.yMax + by;

    static bool Nearest(Course c, Vector2 p, out Spot s)
    {
        float best = 1e9f; int at = 0; float f = 0f; s = default;
        for (int i = 0; i < c.at.Length - 1; i++)
        {
            Vector2 a = c.at[i], d = c.at[i + 1] - a; float t = Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude), m = (p - a - d * t).sqrMagnitude;
            if (m < best) { best = m; at = i; f = t; }
        }
        s.r = Mathf.Sqrt(best); float sum = 0f;
        for (int i = 0; i < c.at.Length; i++)   // the points around share the say: inside a bend the nearest one jumps from arm to arm
        {
            float w = 1f / ((p - c.at[i]).sqrMagnitude - best + 0.06f + 0.05f * best + 0.04f * best * best); w *= w * w;
            s.level += w * c.level[i]; s.half += w * c.half[i]; s.steep += w * c.steep[i]; s.flow += w * c.flow[i]; sum += w;
        }
        s.level /= sum; s.half /= sum; s.steep /= sum; s.flow /= sum;
        s.beyond = at == c.at.Length - 2 && f >= 1f;
        return best < 1e8f;
    }

    static Course Lay(string name, float from, float to, float half, float deep, bool lip, params Vector2[] knots)
    {
        var p = new List<Vector2>();
        for (int i = 0; i < knots.Length - 1; i++)
        {
            Vector2 a = knots[Mathf.Max(i - 1, 0)], b = knots[i], c = knots[i + 1], d = knots[Mathf.Min(i + 2, knots.Length - 1)];
            for (int s = 0; s < 40; s++)
            {
                float t = s / 40f;
                p.Add(0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t * t + (3f * b - a - 3f * c + d) * t * t * t));
            }
        }
        p.Add(knots[knots.Length - 1]);
        var at = new List<Vector2> { p[0] };   // even steps
        float left = kStep;
        for (int i = 1; i < p.Count; i++)
        {
            Vector2 a = p[i - 1]; float len = (p[i] - a).magnitude;
            while (len >= left) { a = Vector2.MoveTowards(a, p[i], left); at.Add(a); len -= left; left = kStep; }
            left -= len;
        }
        int n = at.Count; var level = new float[n]; var wide = new float[n];
        for (int i = 0; i < n; i++)
        {
            level[i] = Mathf.Max(Mathf.Min(i == 0 ? from : level[i - 1] - 0.0015f, !lip && (at[i] - Plunge).magnitude < 5.4f ? from : Base(at[i]) - 0.3f), to);   // level with the plunge pool until it is out of it
            wide[i] = half * (0.72f + 0.6f * Noise(new Vector2(i * kStep * 0.28f, half * 50f)));
        }
        if (lip) for (int i = 0; i < n; i++) level[i] = Mathf.Lerp(from, to, i / (n - 1f));
        else
            for (int pass = 0; pass < 3; pass++)   // a mean of falling heights still falls
            {
                var was = (float[])level.Clone();
                for (int i = 1; i < n - 1; i++) level[i] = (was[i - 1] + 2f * was[i] + was[i + 1]) * 0.25f;
            }
        var kulper = lip ? new Kulp[0] : Kulper(at, level, wide, deep);
        if (lip) for (int i = 0; i < n; i++) wide[i] = Mathf.Lerp(wide[i], LipHalf, Smooth(1f - (n - 1 - i) * kStep / 3f));
        var flow = new Vector2[n]; var steep = new float[n];
        for (int i = 0; i < n; i++)
        {
            int a = Mathf.Max(i - 4, 0), b = Mathf.Min(i + 4, n - 1); float fall = Mathf.Max(0f, level[a] - level[b]) / ((b - a) * kStep);
            float speed = Mathf.Clamp(0.45f + 3.4f * Mathf.Sqrt(fall), 0.45f, 2.6f);
            if (lip) speed = Mathf.Lerp(speed, 1.7f, Smooth(1f - (n - 1 - i) * kStep / 4f));   // drawn towards the edge
            else speed *= Smooth((level[i] + 0.55f) / 0.5f);   // and lost in the bay
            flow[i] = (at[b] - at[a]).normalized * speed; steep[i] = Mathf.Clamp01(fall * 3.2f - 0.25f);
        }
        var c0 = new Course { flow = flow, steep = steep, name = name, at = at.ToArray(), level = level, half = wide, deep = deep, endsAtLip = lip, kulper = kulper };
        Vector2 lo = at[0], hi = at[0]; foreach (var q in at) { lo = Vector2.Min(lo, q); hi = Vector2.Max(hi, q); }
        c0.box = Rect.MinMaxRect(lo.x - 2f, lo.y - 2f, hi.x + 2f, hi.y + 2f);
        return c0;
    }

    // Where a stream over rock digs deep: where it turns hardest and falls most. Makes the course level through each pool, so that what it falls there is
    // gathered in a step at the upper end.
    static Kulp[] Kulper(List<Vector2> at, float[] level, float[] wide, float deep)
    {
        const int turnOver = 5; int n = at.Count; var made = new List<Kulp>(); var score = new float[n]; var bend = new float[n];
        for (int i = turnOver; i < n - turnOver; i++)
        {
            Vector2 a = (at[i] - at[i - turnOver]).normalized, b = (at[i + turnOver] - at[i]).normalized;
            bend[i] = a.x * b.y - a.y * b.x; score[i] = Mathf.Abs(bend[i]) + 1.2f * (level[i - turnOver] - level[i + turnOver]);
        }
        while (made.Count < 4)
        {
            int best = -1; float r = 0f;
            for (int i = 12; i < n - 12; i++)
            {
                float r0 = 1.25f * wide[i] + 0.45f; int far = Mathf.CeilToInt((r0 + 1f) / kStep);
                if (score[i] < 0.25f || best >= 0 && score[i] <= score[best] || i - far < 0 || i + far >= n || level[i + far] < 0.35f || (at[i] - Plunge).magnitude < PlungeRadius + r0 + 2.2f) continue;
                bool free = true; foreach (var k in made) free &= i + far + 4 < k.from || i - far - 4 > k.to;   // a bit of running stream between two pools
                if (free) { best = i; r = r0; }
            }
            if (best < 0) break;
            int reach = Mathf.CeilToInt((r + 1f) / kStep), from = best - Mathf.CeilToInt(r / kStep), to = best + reach;
            Vector2 along = (at[best + 2] - at[best - 2]).normalized, outside = new Vector2(along.y, -along.x) * Mathf.Sign(bend[best]);   // the water is thrown to the outside of a bend
            float held = level[from - 1] - Mathf.Min(0.45f * (level[from - 1] - level[to]), 0.6f);   // half the fall comes in over a step, the rest leaves over the lip
            made.Add(new Kulp { at = at[best] + outside * (0.3f * r), r = r, level = held, deep = Mathf.Clamp(0.75f * r, 0.8f, 1.6f) + deep, from = from, to = to });
            for (int i = from; i < to; i++) level[i] = held;
        }
        return made.ToArray();
    }

    static float SmoothMax(float a, float b, float k) { float h = Mathf.Clamp01(0.5f + 0.5f * (a - b) / k); return Mathf.Lerp(b, a, h) + k * h * (1f - h); }
    public static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }
    static float Hash(int x, int y) { unchecked { uint h = (uint)x * 374761393u + (uint)y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u; return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f; } }
    public static float Noise(Vector2 p)
    {
        int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y); float u = Smooth(p.x - x), v = Smooth(p.y - y);
        return Mathf.Lerp(Mathf.Lerp(Hash(x, y), Hash(x + 1, y), u), Mathf.Lerp(Hash(x, y + 1), Hash(x + 1, y + 1), u), v);
    }
}
