using System;
using UnityEngine;

public enum BuiltKind { Log, Plank, Straw, Clay }
public enum RoofKind { Shingles, Boards, Thatch, Flat, Dome }

// A house of wood, straw or clay as a shape, as StoneHut is for dry stone: metres inside its walls and roof, and where its room is. BuiltWork lays the pieces, ClaySkin makes the plaster. All from a seed.
// The middle of its floor is 0, the door looks along +z. Plain maths, any thread
public sealed class BuiltHouse
{
    public struct Hole { public Vector2 at; public int side; public Vector2 half; }      // a window. side: 0 +z, 1 +x, 2 -z, 3 -x; at: along the wall and up, its middle
    public struct Block { public Vector2 at, half; public float high, dome; }            // of a clay house: the walls' outer faces at the ground; the roof; how much higher a dome goes, 0: a flat roof

    public BuiltKind kind; public RoofKind roof; public uint seed; public Vector2 half; public float wall, eaves, rise, over, gable, cover;       // half: to the outer faces of the walls. eaves: under the roof there. over, gable: how far the roof stands out below and at its ends. cover: how thick it is
    public bool ridgeZ; public Vector2 door; public Hole[] holes; public Block[] blocks; public float course, foot, age, worn, rim; public bool bark; public Color wood, straw, clay; public SiteGround rock = SiteGround.Granite;       // ridgeZ: the door is in the gable. foot: how high it stands on stones. rim: of a flat roof
    public float high;      // the top

    static float U(uint s, uint k) => (TerrainNoise.Hash(s, k, 7u) >> 8) * (1f / 16777216f);
    static Color C(float r, float g, float b) => new Color(r, g, b);
    static Color Mix(Color a, Color b, float t, float light) => new Color(Mathf.Lerp(a.r, b.r, t) * light, Mathf.Lerp(a.g, b.g, t) * light, Mathf.Lerp(a.b, b.b, t) * light);

    // reach: metres from its middle its walls may go, 2.3 to 4.5
    public static BuiltHouse Of(BuiltKind kind, uint seed, float reach)
    {
        float R(uint k, float a, float b) => a + (b - a) * U(seed, k); reach = Mathf.Clamp(reach, 2.3f, 4.5f); float longer = R(1, 1.12f, 1.55f), across = reach / Mathf.Sqrt(1f + longer * longer); if (across < 1.5f) { across = Mathf.Min(1.5f, reach * 0.7f); longer = Mathf.Sqrt(Mathf.Max(1f, reach * reach / (across * across) - 1f)); }
        var h = new BuiltHouse { kind = kind, seed = seed, half = new Vector2(across * longer, across), door = new Vector2(R(2, 0.42f, 0.5f), R(3, 1.9f, 1.98f)), age = R(4, 0.25f, 1f), worn = R(5, 0f, 1f) };
        h.wood = U(seed, 6) < 0.6f ? Mix(C(0.33f, 0.31f, 0.275f), C(0.27f, 0.225f, 0.175f), U(seed, 7), R(8, 0.85f, 1.1f)) : Mix(C(0.27f, 0.165f, 0.085f), C(0.20f, 0.115f, 0.06f), U(seed, 7), R(8, 0.85f, 1.15f)); h.straw = Mix(C(0.52f, 0.38f, 0.165f), C(0.33f, 0.28f, 0.19f), h.age * R(9, 0.6f, 1f), R(10, 0.9f, 1.1f));
        float hue = U(seed, 11); h.clay = 0.70f * (hue < 0.5f ? Mix(C(0.47f, 0.33f, 0.205f), C(0.42f, 0.26f, 0.155f), hue * 2f, R(12, 0.9f, 1.1f)) : Mix(C(0.47f, 0.33f, 0.205f), C(0.53f, 0.44f, 0.33f), hue * 2f - 1f, R(12, 0.9f, 1.08f)));
        if (kind == BuiltKind.Straw) h.OfStraw(R, reach); else if (kind == BuiltKind.Clay) h.OfClay(R); else h.OfWood(R); return h;
    }
    void OfWood(Func<uint, float, float, float> R)
    {
        course = R(20, 0.20f, 0.27f); wall = kind == BuiltKind.Log ? course * 0.95f : 0.17f; foot = R(21, 0.16f, 0.30f); ridgeZ = U(seed, 22) < 0.4f; float r = U(seed, 23); roof = kind == BuiltKind.Log ? r < 0.55f ? RoofKind.Shingles : r < 0.85f ? RoofKind.Boards : RoofKind.Thatch : r < 0.4f ? RoofKind.Shingles : r < 0.7f ? RoofKind.Boards : RoofKind.Thatch;
        if (ridgeZ) { float a = half.x; half.x = Mathf.Lerp(half.y, a, 0.15f); half.y = Mathf.Lerp(a, half.y, 0.15f); } bark = kind == BuiltKind.Log && U(seed, 24) < 0.4f; if (bark) { wood = Mix(C(0.21f, 0.165f, 0.125f), C(0.25f, 0.21f, 0.17f), U(seed, 25), 1f); age *= 0.6f; }
        float slope = roof == RoofKind.Thatch ? R(26, 0.90f, 1.1f) : R(26, 0.58f, 0.78f); over = R(27, 0.32f, 0.5f); gable = R(28, 0.35f, 0.6f); cover = roof == RoofKind.Thatch ? 0.42f : 0.19f; float span = Across; rise = slope * span; eaves = Mathf.Max(door.y + 0.22f + (ridgeZ ? 0f : slope * over), R(29, 2.05f, 2.35f)); if (kind == BuiltKind.Log) { door.y = Mathf.Ceil((door.y + 0.08f) / course) * course - 0.08f; eaves = Mathf.Ceil((door.y + 0.10f + Mathf.Max(0.9f * course, ridgeZ ? 0f : slope * over)) / course) * course; } high = eaves + rise + cover + 0.1f;
        int n = U(seed, 30) < 0.6f ? 2 : 1; holes = new Hole[n]; for (int i = 0; i < n; i++) { int side = i == 0 ? U(seed, 31) < 0.5f ? 1 : 3 : 2; float len = side == 2 ? half.x : half.y; holes[i] = new Hole { side = side, at = new Vector2(R(32u + (uint)i, -0.35f, 0.35f) * len, course * 5.5f), half = new Vector2(R(34u + (uint)i, 0.17f, 0.26f), kind == BuiltKind.Log ? course * 0.98f : 0.2f) }; if (side == 2) holes[i].at.y += course * 0.5f; }
    }
    void OfStraw(Func<uint, float, float, float> R, float reach)
    {
        roof = RoofKind.Thatch; wall = 0.20f; foot = 0f; over = R(20, 0.38f, 0.55f); gable = over; cover = 0.40f; bool round = reach < 2.6f || U(seed, 21) < 0.5f; float r = round ? Mathf.Min(reach, 2.9f) : Mathf.Min(reach * 0.62f, 2.3f); r = Mathf.Max(r, 1.65f); half = new Vector2(round ? r : Mathf.Max(reach, r + 0.6f), r);
        float slope = R(22, 0.95f, 1.2f); eaves = door.y + 0.10f + slope * over * 0.75f; rise = slope * r; high = eaves + rise + cover + 0.45f; wood = Mix(C(0.20f, 0.14f, 0.09f), C(0.23f, 0.195f, 0.155f), U(seed, 23), 1f); course = 0.1f; holes = new Hole[0]; ridgeZ = false;
    }
    void OfClay(Func<uint, float, float, float> R)
    {
        wall = R(20, 0.36f, 0.46f); course = 0.115f; foot = 0.05f; rim = R(21, 0.22f, 0.42f); float hi = R(22, 2.45f, 2.8f); bool dome = U(seed, 23) < 0.3f; roof = dome ? RoofKind.Dome : RoofKind.Flat; if (dome) { float s = Mathf.Min(0.5f * (half.x + half.y), 2.5f); half = new Vector2(s * 1.04f, s * 0.98f); hi = R(24, 2.2f, 2.35f); }
        if (!dome && half.x > 2.45f && U(seed, 25) < 0.65f)       // a lower room at one side
        {
            float s = U(seed, 26) < 0.5f ? 1f : -1f, small = R(27, 0.78f, 0.95f), all = half.x, main = all - small - 0.1f; blocks = new[] { new Block { at = new Vector2(-s * (all - main), 0f), half = new Vector2(main, half.y), high = hi }, new Block { at = new Vector2(s * (all - small - 0.12f), -R(28, 0.0f, 0.45f) * half.y), half = new Vector2(small + 0.12f, half.y * R(29, 0.62f, 0.8f)), high = hi - R(30, 0.45f, 0.7f) } };
        }
        else blocks = new[] { new Block { half = half, high = hi, dome = dome ? R(31, 1.7f, 2.4f) : 0f } };
        door.x = R(32, 0.42f, 0.47f); high = hi + (dome ? blocks[0].dome : rim + 0.1f); eaves = hi; int n = 1 + (int)(U(seed, 33) * 1.99f); holes = new Hole[n]; for (int i = 0; i < n; i++) { var b = blocks[0]; int side = i == 1 ? 2 : blocks.Length > 1 ? 0 : U(seed, 34) < 0.5f ? 1 : 3; float len = side == 0 ? b.half.x : side == 2 ? b.half.x * 0.5f : b.half.y * 0.4f, along = side == 0 ? (U(seed, 35) < 0.5f ? -1f : 1f) * Mathf.Min(len - 0.55f, door.x + 0.62f) : R(36u + (uint)i, -1f, 1f) * len; if (side == 0 && b.half.x < 1.7f) side = 2; holes[i] = new Hole { side = side, at = new Vector2(along + (side == 0 || side == 2 ? b.at.x : b.at.y), R(38, 1.4f, 1.6f)), half = new Vector2(R(39, 0.15f, 0.21f), R(40, 0.17f, 0.25f)) }; }
    }

    // The poles of a clay house: those that carry its flat roof stand out at the front and the back, those of a dome are to climb on
    public struct Pole { public Vector3 a, b; public float thick; public bool through; } Pole[] _beams;
    public Pole[] Beams
    {
        get
        {
            if (_beams != null) return _beams; var o = new System.Collections.Generic.List<Pole>(); uint k = 60; float R(float a, float b) => a + (b - a) * U(seed, k++); if (blocks != null) foreach (var b in blocks)
            {
                if (b.dome <= 0f) { int n = Mathf.Max(2, Mathf.RoundToInt((2f * b.half.x - 0.9f) / 0.62f)); for (int i = 0; i <= n; i++) { float x = b.at.x + Mathf.Lerp(-b.half.x + 0.45f, b.half.x - 0.45f, i / (float)n) + R(-0.05f, 0.05f), y = b.high - 0.27f + R(-0.03f, 0.03f), t = R(0.12f, 0.17f); o.Add(new Pole { a = new Vector3(x, y, b.at.y - b.half.y - R(0.18f, 0.55f)), b = new Vector3(x + R(-0.06f, 0.06f), y + R(-0.02f, 0.02f), b.at.y + b.half.y + R(0.22f, 0.55f)), thick = t, through = true }); } continue; }
                for (int ring = 0; ring < 2; ring++) { float y = b.high + b.dome * (0.18f + 0.30f * ring); int n = 7 - 2 * ring; for (int i = 0; i < n; i++) { float a = 6.2832f * (i + 0.5f * ring + R(-0.12f, 0.12f)) / n; var f = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)); float r = 0f; while (r < 4f && Dome(b, f * r + Vector3.up * y, 0f) > 0f) r += 0.02f; var c = new Vector3(b.at.x, y, b.at.y); o.Add(new Pole { a = c + f * (r - 0.22f), b = c + f * (r + R(0.22f, 0.38f)) + Vector3.up * R(-0.02f, 0.05f), thick = R(0.075f, 0.1f) }); } }
            } return _beams = o.ToArray();
        }
    }

    // ---- the roof. Along the ridge and across it; for wooden houses
    public float Across => ridgeZ ? half.x : half.y; public float Along => ridgeZ ? half.y : half.x;
    public Vector2 Ridge(float x, float z) => ridgeZ ? new Vector2(z, x) : new Vector2(x, z);
    public float Straight => Mathf.Max(0f, half.x - half.y);       // of a straw house: half the length of its ridge; 0: round
    // Metres from the middle line of a straw house
    public float Off(float x, float z) { float a = Mathf.Max(Mathf.Abs(x) - Straight, 0f); return Mathf.Sqrt(a * a + z * z); }
    public float Slope => rise / (kind == BuiltKind.Straw ? half.y : Across);
    // Under the roof
    public float Under(float x, float z) => kind == BuiltKind.Straw ? eaves + rise * (1f - Off(x, z) / half.y) : eaves + rise * (1f - Mathf.Abs(Ridge(x, z).y) / Across);

    // The door's middle; 0 but in clay houses of two blocks
    public float DoorX => blocks != null ? blocks[0].at.x : 0f;
    public float Reach { get { float r = kind == BuiltKind.Straw ? half.x : new Vector2(half.x, half.y).magnitude; return r + 0.3f; } }
    public Bounds Box { get { float o = Mathf.Max(over, gable) + 0.7f; return new Bounds(new Vector3(0f, 0.5f * high - 0.8f, 0f), new Vector3(2f * (half.x + o), high + 1.8f, 2f * (half.y + o))); } }

    // Metres inside its outer walls, ground plan only
    float Plan(float x, float z) => kind == BuiltKind.Straw ? half.y - Off(x, z) : Mathf.Min(half.x - Mathf.Abs(x), half.y - Mathf.Abs(z));
    // Metres into an opening. grow: that much larger
    public float Opening(Vector3 p, float grow = 0f)
    {
        float o = Mathf.Min(Mathf.Min(door.x + grow - Mathf.Abs(p.x - DoorX), door.y + grow - p.y), Mathf.Min(p.y + 0.02f + grow, p.z - (kind == BuiltKind.Clay ? blocks[0].at.y + blocks[0].half.y - wall - 0.25f : half.y - wall - 0.25f)));
        foreach (var h in holes) o = Mathf.Max(o, Mathf.Min(Mathf.Min(h.half.x + grow - Mathf.Abs(Beside(h.side, p) - h.at.x), h.half.y + grow - Mathf.Abs(p.y - h.at.y)), Outward(h.side, p) - (Face(h.side) - wall - 0.25f))); return o;
    }
    public static float Beside(int side, Vector3 p) => side == 0 ? p.x : side == 1 ? p.z : side == 2 ? p.x : p.z;
    public static float Outward(int side, Vector3 p) => side == 0 ? p.z : side == 1 ? p.x : side == 2 ? -p.z : -p.x;
    // How far out the wall's face is on a side
    public float Face(int side) { if (kind != BuiltKind.Clay) return side == 0 || side == 2 ? half.y : half.x; var b = blocks[0]; return side == 0 ? b.at.y + b.half.y : side == 2 ? b.half.y - b.at.y : side == 1 ? b.at.x + b.half.x : b.half.x - b.at.x; }

    // Metres into the room from its walls, floor and roof, below 0 outside it
    public float Room(Vector3 p)
    {
        if (kind != BuiltKind.Clay) return Mathf.Min(Mathf.Min(Plan(p.x, p.z) - wall, p.y), (Under(p.x, p.z) - 0.08f - p.y) * 0.75f); float o = -9f; for (int i = 0; i < blocks.Length; i++) o = Mathf.Max(o, Hollow(i, p)); if (blocks.Length > 1) o = Mathf.Max(o, Link(p)); return o;
    }

    // Metres to the nearest surface, about; above 0 in walls, roof and floor: what stops your feet
    public float Inside(Vector3 p)
    {
        if (kind == BuiltKind.Clay) return Clay(p) + 0.02f; float plan = Plan(p.x, p.z), under = Under(p.x, p.z), tilt = 1f / Mathf.Sqrt(1f + Slope * Slope); float w = Mathf.Min(Mathf.Min(plan, wall - plan), Mathf.Min(under - p.y, p.y + 1.6f)); w = Mathf.Min(w, -Opening(p));
        float out2 = kind == BuiltKind.Straw ? plan + over : Mathf.Min(Across + over - Mathf.Abs(Ridge(p.x, p.z).y), Along + gable - Mathf.Abs(Ridge(p.x, p.z).x)), r = Mathf.Min(out2, Mathf.Min(p.y - under, under + cover / tilt - p.y) * tilt); w = Mathf.Max(w, r); return kind == BuiltKind.Straw ? w : Mathf.Max(w, Mathf.Min(plan, Mathf.Min(-p.y, p.y + 1.6f)));
    }

    // ---- clay
    static float Rounded(Vector2 q, Vector2 half, float r) { float x = Mathf.Abs(q.x) - half.x + r, y = Mathf.Abs(q.y) - half.y + r; return r - Mathf.Min(Mathf.Max(x, y), 0f) - new Vector2(Mathf.Max(x, 0f), Mathf.Max(y, 0f)).magnitude; }
    static float Least(float a, float b, float k) { float h = Mathf.Max(k - Mathf.Abs(a - b), 0f) / k; return Mathf.Min(a, b) - h * h * k * 0.25f; }
    static float Dome(in Block b, Vector3 q, float less) { float a = b.half.x - less, c = b.half.y - less, h = b.dome - less * 0.8f, y = Mathf.Max(0f, q.y - b.high + 0.12f) / h, t = Mathf.Pow(y, 1.2f), r = Mathf.Sqrt(q.x * q.x / (a * a) + q.z * q.z / (c * c)); return (1f - Mathf.Sqrt(r * r + t * t)) * Mathf.Min(a, h) * 0.85f; }
    float Hollow(int i, Vector3 p)
    {
        var b = blocks[i]; var q = new Vector3(p.x - b.at.x, p.y, p.z - b.at.y); float w = Mathf.Min(Rounded(new Vector2(q.x, q.z), b.half - Vector2.one * wall, 0.12f), p.y); return b.dome > 0f ? Mathf.Min(w, Mathf.Max(b.high - 0.36f - p.y, Dome(b, q, wall * 0.85f))) : Mathf.Min(w, b.high - 0.16f - p.y);
    }
    // The way from one room to the other
    float Link(Vector3 p) { var a = blocks[0]; var b = blocks[1]; float s = Mathf.Sign(b.at.x - a.at.x), from = a.at.x + s * (a.half.x - wall - 0.2f), to = b.at.x - s * (b.half.x - wall - 0.2f); return Mathf.Min(Mathf.Min(0.36f - Mathf.Abs(p.z - b.at.y), 1.7f - p.y), Mathf.Min(p.y, 0.5f * Mathf.Abs(to - from) + 0.12f - Mathf.Abs(p.x - 0.5f * (from + to)))); }
    // Metres into the mass of bricks: thick walls that lean in a little, corners worn round, a low rim round the roof
    public float Clay(Vector3 p)
    {
        float bumps = 0.05f * (TerrainNoise.VNoise3(p.x * 0.9f, p.y * 0.9f, p.z * 0.9f, seed) - 0.5f) + 0.024f * (TerrainNoise.VNoise3(p.x * 2.9f, p.y * 2.9f, p.z * 2.9f, seed + 1u) - 0.5f), o = -9f; for (int i = 0; i < blocks.Length; i++)
        {
            var b = blocks[i]; var q = new Vector2(p.x - b.at.x, p.z - b.at.y); float side = Rounded(q, b.half + Vector2.one * (0.055f * (1f - p.y / b.high)), 0.24f), sunk = 0.16f * (TerrainNoise.VNoise3(p.x * 0.8f + 7f, 0f, p.z * 0.8f, seed + 2u) - 0.55f), d;
            if (b.dome > 0f) d = Mathf.Max(Least(side, b.high - p.y, 0.25f), Mathf.Min(p.y - b.high + 0.12f, Dome(b, new Vector3(q.x, p.y, q.y), 0f)));
            else { d = Least(side, b.high + rim + sunk - p.y, 0.16f); d = Mathf.Min(d, -Least(side - 0.23f, p.y - b.high - 0.03f * side, 0.1f)); }
            o = Mathf.Max(o, d);
        }
        float room = Room(p); o = Mathf.Min(o, -room) + bumps * SiteRules.Smooth(-0.9f, -0.25f, -room); return Mathf.Min(Mathf.Min(o, -Least(Opening(p), 9f, 0.05f)), p.y + 1.6f);
    }
    // Above 0 where the plaster has come off: at the foot, at corners and under the poles first. About -0.7 to 0.4
    public float Flaked(Vector3 p)
    {
        float n = 0.60f * TerrainNoise.VNoise3(p.x * 0.95f, p.y * 1.15f, p.z * 0.95f, seed + 3u) + 0.27f * TerrainNoise.VNoise3(p.x * 2.7f, p.y * 3.1f, p.z * 2.7f, seed + 4u) + 0.13f * TerrainNoise.VNoise3(p.x * 8f, p.y * 8f, p.z * 8f, seed + 5u); float corner = 0f; foreach (var b in blocks) corner = Mathf.Max(corner, SiteRules.Smooth(0.5f, 0.1f, Mathf.Abs(Mathf.Abs(p.x - b.at.x) - b.half.x) + Mathf.Abs(Mathf.Abs(p.z - b.at.y) - b.half.y)));
        n += 0.13f * SiteRules.Smooth(0.7f, 0.05f, p.y) + 0.09f * corner + 0.05f * SiteRules.Smooth(0.5f, 0.1f, Mathf.Abs(p.y - eaves + 0.2f)) - 0.12f * SiteRules.Smooth(0.35f, 0f, -Opening(p)); return n - Mathf.Lerp(0.74f, 0.60f, worn);
    }
    public const float Plaster = 0.032f;
    // The surface you see: plaster over the bricks, and the mortar a little behind their faces where it is gone
    public float Skin(Vector3 p, out float flaked, out float room)
    {
        room = Room(p); float d = Clay(p); flaked = room > -wall * 0.6f || d < -0.4f || d > 0.4f ? -0.5f : Flaked(p); return d + Mathf.Lerp(Plaster, -0.012f, SiteRules.Smooth(-0.012f, 0.012f, flaked));
    }
}
