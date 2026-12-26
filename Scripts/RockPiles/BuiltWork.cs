using System;
using System.Collections.Generic;
using UnityEngine;
using Of = BuiltSet.Of; using Finish = BuiltSet.Finish;

// Puts a BuiltHouse together, piece by piece as people would: logs notched over each other, rafters, shingles and bundles of straw in courses from the eaves up, bricks where the plaster is gone. What does not lie in the shape is cut away or left out.
// ground: how high the land is round it, from the floor. big: for far off, fewer and bigger pieces. Any thread, the same for the same house
public sealed class BuiltWork
{
    public readonly List<BuiltSet.Piece>[] pieces = new List<BuiltSet.Piece>[BuiltSet.Kinds]; public readonly List<StoneSet.Stone> stones = new List<StoneSet.Stone>(); public Bounds box;
    public int Count { get { int n = 0; foreach (var l in pieces) n += l.Count; return n; } }
    readonly BuiltHouse h; readonly Func<float, float, float> _ground; readonly Vector3 _mid; readonly float _cos, _sin; readonly bool _big; readonly uint _seed; uint _k; float _inner = 0.24f; bool _any;

    public BuiltWork(BuiltHouse house, Func<float, float, float> ground, Vector3 mid, float turn, bool big)
    {
        h = house; _ground = ground; _mid = mid; _big = big; _seed = house.seed; float a = turn * Mathf.Deg2Rad; _cos = Mathf.Cos(a); _sin = Mathf.Sin(a); for (int i = 0; i < pieces.Length; i++) pieces[i] = new List<BuiltSet.Piece>();
        if (h.kind == BuiltKind.Straw) StrawHut(); else if (h.kind == BuiltKind.Clay) ClayHouse(); else { if (h.kind == BuiltKind.Log) LogWalls(); else PlankWalls(); Frames(); WoodRoof(); Floor(); Foot(turn); } if (h.kind != BuiltKind.Straw) Leaf();
    }

    // ---- chance and small tools
    float R() => (TerrainNoise.Hash(_seed, _k++, 11u) >> 8) * (1f / 16777216f);
    float R(float a, float b) => a + (b - a) * R();
    Color Tone(Color c, float much = 0.16f) { float l = 1f + R(-much, much), w = R(-0.05f, 0.05f) * much * 6f; return new Color(c.r * l * (1f + w), c.g * l, c.b * l * (1f - w)); }
    // Moss in patches on old roofs
    Color Moss(Color c, float side, float u, float t) { float m = 0.55f * h.age * SiteRules.Smooth(0.05f, 0.5f, TerrainNoise.Fbm(u * 0.8f + 9f * side, t * 0.9f + (_seed & 255u), 3, 21u) + 0.25f * (R() - 0.5f)); return new Color(Mathf.Lerp(c.r, 0.115f, m), Mathf.Lerp(c.g, 0.13f, m), Mathf.Lerp(c.b, 0.045f, m)); }
    Vector3 World(Vector3 p) => new Vector3(p.x * _cos + p.z * _sin, p.y, -p.x * _sin + p.z * _cos);
    static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

    // A piece from a to b that looks along 'face'. first, many: which of the shapes
    void Put(Of of, Vector3 a, Vector3 b, Vector3 face, float high, float wide, Color c, float age, Finish finish = Finish.Bare, float close = 0f, float inner = -1f, float outer = 1f, int first = 0, int many = 99)
    {
        var x = b - a; float len = x.magnitude; if (len < 0.02f) return; x /= len; var y = face - x * Vector3.Dot(face, x); if (y.sqrMagnitude < 1e-6f) y = Vector3.Cross(x, Mathf.Abs(x.y) < 0.9f ? Vector3.up : Vector3.right); y = y.normalized; int shape = first + (int)(R() * Mathf.Min(many, BuiltSet.Shapes(of) - first) * 0.9999f);
        var at = _mid + World(0.5f * (a + b)); pieces[(int)of].Add(BuiltSet.Pack(at, World(x), World(y), V(len, high, wide), c, inner < 0f ? _inner : inner, outer, shape, R(), age, finish, close)); var s = new Bounds(at, Vector3.one * (len + 0.4f)); if (_any) box.Encapsulate(s); else { box = s; _any = true; }
    }
    void Pole(Vector3 a, Vector3 b, float thick, Color c, float inner = 1f, Finish finish = Finish.Bare) => Put(Of.Log, a, b, Vector3.up, thick, thick * R(0.92f, 1.08f), c, h.age, finish, 0f, inner, 1f, BuiltSet.Poles);
    void Beam(Vector3 a, Vector3 b, float thick, Color c, float inner = 1f) => Put(Of.Log, a, b, Vector3.up, thick, thick * R(0.92f, 1.08f), c, h.age, h.bark ? Finish.Bark : Finish.Bare, 0f, inner, 1f, 0, BuiltSet.Poles);
    void Plank(Vector3 a, Vector3 b, Vector3 face, float thick, float wide, float inner = 1f) => Put(Of.Board, a, b, face, thick, wide, Tone(h.wood), Mathf.Clamp01(h.age + R(-0.2f, 0.2f)), Finish.Bare, 0f, inner);
    void Rope(Vector3 a, Vector3 b, float thick = 0.022f) => Put(Of.Log, a, b, Vector3.up, thick, thick, new Color(0.36f, 0.27f, 0.15f), 0.5f, Finish.Rope, 0f, 1f, 1f, 0, BuiltSet.Poles);

    // A line from a to b, only the parts of it where 'there' holds
    void Runs(Vector3 a, Vector3 b, Func<Vector3, bool> there, Action<Vector3, Vector3> put, float least = 0.14f)
    {
        float len = (b - a).magnitude; int n = Mathf.Max(1, Mathf.CeilToInt(len / 0.03f)); int from = -1; for (int i = 0; i <= n + 1; i++)
        {
            bool on = i <= n && there(Vector3.Lerp(a, b, i / (float)n)); if (on && from < 0) from = i; if (on || from < 0) continue; if ((i - 1 - from) * len / n >= least) put(Vector3.Lerp(a, b, from / (float)n), Vector3.Lerp(a, b, (i - 1) / (float)n)); from = -1;
        }
    }
    float Ground(Vector3 p) => _ground(p.x, p.z);

    // ---- walls of wood
    void LogWalls()
    {
        float c = h.course, w = h.wall; float hx = h.half.x - 0.5f * w, hz = h.half.y - 0.5f * w; for (int side = 0; side < 4; side++)
        {
            bool alongX = side == 0 || side == 2, isGable = alongX == h.ridgeZ; float s = side < 2 ? 1f : -1f, off = alongX ? hz : hx, len = alongX ? h.half.x : h.half.y, top = isGable ? h.eaves + h.rise : h.eaves; var face = alongX ? V(0f, 0f, s) : V(s, 0f, 0f);
            for (int i = 0; ; i++)
            {
                float y = alongX ? (i + 0.5f) * c : i == 0 ? 0.25f * c : i * c, tall = !alongX && i == 0 ? 0.62f * c : c * R(1.17f, 1.25f); if (y + 0.3f * c > top) break; bool plate = !isGable && y + c > top;
                float e0 = R(0.16f, 0.34f), e1 = R(0.16f, 0.34f), slip = R(-0.012f, 0.012f), tilt = R(-0.008f, 0.008f); if (plate) { tall = c * 1.06f; e0 = h.gable - R(0.02f, 0.10f); e1 = h.gable - R(0.02f, 0.10f); } if (i % 5 == 4 && y < h.door.y && !plate) { e0 += 0.12f; e1 += 0.12f; }
                Vector3 At(float t) => alongX ? V(t, y + tilt * t, (off + slip) * s) : V((off + slip) * s, y + tilt * t, t); var tone = Tone(h.wood); float half = 0.42f * c; float wide = w * R(0.96f, 1.16f);
                Runs(At(-len - e0), At(len + e1), p => h.Opening(p + V(0f, half, 0f), 0.045f) < 0f && h.Opening(p - V(0f, half, 0f), 0.045f) < 0f && y + 0.5f * c < h.Under(p.x, p.z) + 0.03f,
                    (a, b) => Put(Of.Log, a, b, face, wide, tall, tone, Mathf.Clamp01(h.age + R(-0.15f, 0.15f)), h.bark ? Finish.Bark : Finish.Bare, 0.85f, -1f, 1f, 0, BuiltSet.Poles));
            }
        }
    }
    // Posts on a sill, planks split from logs nailed upright outside them
    void PlankWalls()
    {
        float inner = h.wall - 0.05f, px = h.half.x - 0.05f - 0.5f * inner, pz = h.half.y - 0.05f - 0.5f * inner; for (int side = 0; side < 4; side++)
        {
            bool alongX = side == 0 || side == 2; float s = side < 2 ? 1f : -1f, off = alongX ? pz : px, len = alongX ? px : pz; var face = alongX ? V(0f, 0f, s) : V(s, 0f, 0f); Vector3 At(float t, float y, float o = 0f) => alongX ? V(t, y, (off + o) * s) : V((off + o) * s, y, t);
            Runs(At(-len - 0.10f, 0.07f), At(len + 0.10f, 0.07f), p => h.Opening(p, 0f) < 0f, (a, b) => Beam(a, b, inner * 1.15f, Tone(h.wood), _inner)); bool isGable = alongX == h.ridgeZ; if (!isGable) Beam(At(-len - h.gable + 0.05f, h.eaves - 0.04f), At(len + h.gable - 0.05f, h.eaves - 0.04f), inner * 1.05f, Tone(h.wood), _inner); else Beam(At(-len - 0.08f, h.eaves - 0.10f), At(len + 0.08f, h.eaves - 0.10f), inner, Tone(h.wood), _inner);
            int n = Mathf.Max(2, Mathf.RoundToInt(2f * len / 1.15f)); for (int i = 0; i < n + (alongX ? 1 : 0); i++) { if (!alongX && i == 0) continue; float t = Mathf.Lerp(-len, len, i / (float)n); var p = At(t, 0f); if (h.Opening(p + V(0f, 1f, 0f), 0.10f) > 0f || h.Opening(p + V(0f, 1.4f, 0f), 0.06f) > 0f) continue; float up = isGable ? h.Under(p.x, p.z) - 0.10f : h.eaves; Beam(p, V(p.x, up, p.z), inner * R(0.95f, 1.1f), Tone(h.wood), _inner); }
            float m0 = 0.95f; Runs(At(-len, m0), At(len, m0), p => h.Opening(p, 0.02f) < 0f, (a, b) => Beam(a, b, 0.09f, Tone(h.wood), _inner));
            float end = (alongX ? h.half.x : h.half.y) + 0.01f; for (float t = -end; t < end - 0.04f;)      // the planks
            {
                float wide = Mathf.Min(R(0.13f, 0.27f), end - t); float mid = t + 0.5f * wide; t += wide + R(-0.012f, 0.014f); float o = 0.5f * inner + R(0.014f, 0.028f); var p = At(mid, 0f, o); float low = Mathf.Max(-0.12f, Ground(p) + 0.10f) + R(-0.05f, 0.05f); p.y = low; float up = isGable ? h.Under(p.x, p.z) - (h.Slope * 0.25f * wide) : h.eaves + 0.02f; var q = At(mid + R(-0.01f, 0.01f), up - R(0f, 0.04f), o); float w2 = 0.42f * wide; var side1 = alongX ? V(w2, 0f, 0f) : V(0f, 0f, w2);
                Runs(p, q, r => h.Opening(r, 0.015f) < 0f && h.Opening(r + side1, 0f) < 0f && h.Opening(r - side1, 0f) < 0f, (a, b) => Plank(b, a, face, R(0.026f, 0.04f), wide, _inner), 0.1f);
            }
        }
    }
    // Boards round the door and the windows
    void Frames()
    {
        float w = h.wall + 0.05f, z = h.half.y - 0.5f * h.wall, x = h.door.x; Plank(V(-x - 0.03f, -0.04f, z), V(-x - 0.03f, h.door.y, z), V(-1f, 0f, 0f), 0.06f, w); Plank(V(x + 0.03f, -0.04f, z), V(x + 0.03f, h.door.y, z), V(1f, 0f, 0f), 0.06f, w); Plank(V(-x - 0.17f, h.door.y + 0.04f, z), V(x + 0.17f, h.door.y + 0.04f, z), Vector3.up, 0.07f, w + 0.03f); Beam(V(-x - 0.05f, -0.03f, z), V(x + 0.05f, -0.03f, z), 0.10f, Tone(h.wood));
        foreach (var o in h.holes)
        {
            bool alongX = o.side == 0 || o.side == 2; float s = o.side < 2 ? 1f : -1f, f = (h.Face(o.side) - 0.5f * h.wall) * s; Vector3 At(float t, float y, float more = 0f) => alongX ? V(o.at.x + t, o.at.y + y, f + more * s) : V(f + more * s, o.at.y + y, o.at.x + t); var along = alongX ? Vector3.right : Vector3.forward; var face = alongX ? V(0f, 0f, s) : V(s, 0f, 0f); float a = o.half.x + 0.005f, b = o.half.y;
            foreach (float e in new[] { -1f, 1f }) { Plank(At(e * a, -b), At(e * a, b), along * e, 0.045f, w); Plank(At(-a - 0.06f, e * b), At(a + 0.06f, e * b), V(0f, e, 0f), 0.045f, w + 0.02f); } if (_big) continue;
            if (R() < 0.7f) { float open = R(0.6f, 1.25f), e = R() < 0.5f ? -1f : 1f; var way = along * (e * Mathf.Sin(open)) + face * Mathf.Cos(open); var n = Vector3.Cross(way, Vector3.up); if (Vector3.Dot(n, face) < 0f) n = -n; float edge = 0.5f * w; for (int i = 0; i < 2; i++) { var q = At(e * a, 0f, edge) + way * ((i + 0.5f) * o.half.x); Plank(q + V(0f, b, 0f), q - V(0f, b, 0f), n, 0.024f, o.half.x * 0.97f); } foreach (float y in new[] { -0.55f, 0.55f }) { var q = At(e * a, y * b, edge) + n * 0.022f; Plank(q, q + way * (2f * o.half.x), n, 0.024f, 0.06f); } }       // a shutter, open
        }
    }
    // The door stands open: boards on two ledges and a brace
    void Leaf()
    {
        float face = h.kind == BuiltKind.Clay ? h.Face(0) - 0.10f : h.half.y + 0.02f, x0 = h.DoorX, side = h.DoorX > 0.1f ? 1f : h.DoorX < -0.1f ? -1f : R() < 0.5f ? -1f : 1f, open = R(108f, 150f) * Mathf.Deg2Rad, wide = 2f * h.door.x - 0.04f, tall = h.door.y - 0.09f; if (h.kind == BuiltKind.Clay) open = R(87f, 92f) * Mathf.Deg2Rad;
        var hinge = V(x0 + side * (h.door.x + (h.kind == BuiltKind.Clay ? -0.04f : 0.02f)), 0.05f, face); var way = V(-side * Mathf.Cos(open), 0f, Mathf.Sin(open)); var n = V(-side * way.z, 0f, side * way.x); if (h.kind == BuiltKind.Clay) { way.z = -way.z; n.z = -n.z; } int many = 4 + (int)(R() * 2f); float at = 0f; for (int i = 0; i < many; i++) { float w = i == many - 1 ? wide - at : wide / many * R(0.85f, 1.15f); var p = hinge + way * (at + 0.5f * w); at += w; Plank(p + V(0f, tall + R(-0.02f, 0.02f), 0f), p + V(0f, R(-0.02f, 0.03f), 0f), n, 0.032f, w * 0.985f); }
        foreach (float y in new[] { 0.17f, 0.83f }) Plank(hinge + way * 0.03f + V(0f, y * tall, 0f) + n * 0.03f, hinge + way * (wide - 0.03f) + V(0f, y * tall + R(-0.02f, 0.02f), 0f) + n * 0.03f, n, 0.032f, 0.12f); Plank(hinge + way * 0.08f + V(0f, 0.22f * tall, 0f) + n * 0.03f, hinge + way * (wide - 0.1f) + V(0f, 0.78f * tall, 0f) + n * 0.03f, n, 0.03f, 0.09f);
        if (h.kind == BuiltKind.Clay) Beam(hinge + V(0f, -0.1f, 0f) - way * 0.02f, hinge + V(0f, h.door.y - 0.02f, 0f) - way * 0.02f, 0.07f, Tone(h.wood));
    }
    void Floor()
    {
        if (_big) return; float hx = h.half.x - 0.5f * h.wall, hz = h.half.y - 0.5f * h.wall; for (float z = -hz + 0.05f; z < hz - 0.05f;) { float w = R(0.18f, 0.32f), m = z + 0.5f * w; z += w + 0.006f; if (m + 0.5f * w > hz + 0.08f) break; Plank(V(-hx, -0.022f + R(-0.004f, 0.004f), m), V(hx, -0.022f, m), Vector3.up, 0.045f, w); } foreach (float x in new[] { -0.55f, 0.55f }) Beam(V(x * hx, -0.10f, -hz), V(x * hx, -0.10f, hz), 0.13f, Tone(h.wood));
    }
    // Stones under the walls, down into the ground, and a few before the door to step on
    void Foot(float turn)
    {
        float w = 0.5f * h.wall; float hx = h.half.x - w, hz = h.half.y - w; float Off(Vector3 p) { float a = Mathf.Abs(p.x) - hx, b = Mathf.Abs(p.z) - hz; return a > 0f && b > 0f ? new Vector2(a, b).magnitude : Mathf.Abs(Mathf.Max(a, b)); } float drop = -_ground(0f, h.half.y + 0.4f);
        float In(Vector3 p) { float g = p.y - Ground(p) + 0.28f; float ring = Mathf.Min(0.24f - Off(p), Mathf.Min((Mathf.Abs(p.x) < hx - w && Mathf.Abs(p.z) < hz - w ? -0.10f : 0.015f) - p.y, g)), step = Mathf.Min(Mathf.Min(h.door.x + 0.12f - Mathf.Abs(p.x), 0.30f - Mathf.Abs(p.z - h.half.y - 0.40f)), Mathf.Min(-0.16f - p.y, g)); return drop > 0.22f ? Mathf.Max(ring, step) : ring; }
        float low = 0f; for (int k = 0; k < 16; k++) { float a = k * 0.3927f; low = Mathf.Min(low, _ground(1.2f * h.half.x * Mathf.Cos(a), 1.2f * h.half.y * Mathf.Sin(a))); } StoneSet.Get(StoneSet.Of.Field).Fill(stones, In, new Bounds(V(0f, 0.5f * low - 0.1f, 0.2f), V(2f * h.half.x + 0.6f, -low + 0.6f, 2f * h.half.y + 1.4f)), _big ? 0 : 2, h.seed, h.rock, 0.5f, 0.3f, null, p => _mid + World(p), turn);
    }

    // ---- roofs over a ridge. s: -1, 1 which side; u along the ridge; t up from the eaves; o out from under the cover
    Vector3 OnRoof(float s, float u, float t, float o) { float k = h.Slope, c = 1f / Mathf.Sqrt(1f + k * k), v = h.Across + h.over - t * c, y = h.eaves + h.rise * (1f - v / h.Across) + o * c; v += o * k * c; return h.ridgeZ ? V(s * v, y, u) : V(u, y, s * v); }
    void WoodRoof()
    {
        float k = h.Slope, c = 1f / Mathf.Sqrt(1f + k * k), T = (h.Across + h.over) / c, end = h.Along + h.gable; Vector3 Lie(float u, float v, float y) => h.ridgeZ ? V(v, y, u) : V(u, y, v); var up = Lie(1f, 0f, 0f);
        foreach (float v in new[] { 0f, -0.5f, 0.5f }) { float d = v == 0f ? R(0.17f, 0.21f) : R(0.14f, 0.18f), y = h.eaves + h.rise * (1f - Mathf.Abs(v)) - 0.5f * d - (v == 0f ? 0.02f : 0.16f * d * k); Beam(Lie(-end + R(-0.06f, 0.10f), v * h.Across, y), Lie(end - R(-0.06f, 0.10f), v * h.Across, y + R(-0.02f, 0.02f)), d, Tone(h.wood)); }
        if (h.kind == BuiltKind.Plank && !_big) foreach (float e in new[] { -1f, 1f }) foreach (float v in new[] { -0.5f, 0.5f }) { float u = e * (h.Along - 0.1f); Beam(Lie(u, v * h.Across, h.eaves - 0.15f), Lie(u, v * h.Across, h.eaves + 0.5f * h.rise - 0.1f), 0.1f, Tone(h.wood)); }
        float o0 = 0.09f; int rafters = Mathf.Max(3, Mathf.RoundToInt(2f * end / 0.72f)); foreach (float s in new[] { -1f, 1f }) for (int i = 0; i <= rafters; i++) { float u = Mathf.Lerp(-end + 0.09f, end - 0.09f, i / (float)rafters) + s * 0.05f; Pole(OnRoof(s, u, 0.05f, 0.5f * o0), OnRoof(s, u + R(-0.03f, 0.03f), T + 0.04f, 0.5f * o0), R(0.085f, 0.105f), Tone(h.wood)); }
        if (h.roof == RoofKind.Thatch)
        {
            for (float t = 0.12f; t < T && !_big; t += 0.42f) foreach (float s in new[] { -1f, 1f }) Pole(OnRoof(s, -end + 0.03f, t, o0 + 0.02f), OnRoof(s, end - 0.03f, t + R(-0.03f, 0.03f), o0 + 0.02f), 0.045f, Tone(h.wood));
            foreach (float s in new[] { -1f, 1f }) { var out1 = (OnRoof(s, 0f, 0f, 1f) - OnRoof(s, 0f, 0f, 0f)).normalized; Thatch(T - 0.05f, t => 2f * end, (q, t, o) => OnRoof(s, q - end, t, o0 + 0.02f + o), (q, t) => out1, (q, t) => 0f, (q, t) => 1f, false); } TiedRidge(u => Lie(u, 0f, h.eaves + h.rise + (o0 + 0.20f) / c), up, end, c, k);
        }
        else if (h.roof == RoofKind.Boards)
        {
            foreach (float s in new[] { -1f, 1f })
            {
                var face = (OnRoof(s, 0f, 0f, 1f) - OnRoof(s, 0f, 0f, 0f)).normalized; for (int layer = 0; layer < 2; layer++) for (float u = -end + (layer == 0 ? 0f : 0.12f); u < end - 0.05f;) { float w = R(0.17f, 0.29f) * (_big ? 1.6f : 1f), m = u + 0.5f * w; u += w + (layer == 0 ? R(0.02f, 0.07f) : R(0.0f, 0.11f)); if (m + 0.4f * w > end + 0.05f) break; float o = o0 + 0.02f + layer * 0.042f; Plank(OnRoof(s, m, T + (s > 0f ? 0.05f : -0.02f), o), OnRoof(s, m + R(-0.03f, 0.03f), -R(0f, 0.14f), o + 0.004f), face, R(0.03f, 0.042f), w); }
                foreach (float t in new[] { 0.35f, 0.72f }) Pole(OnRoof(s, -end + R(-0.1f, 0.15f), t * T, o0 + 0.13f), OnRoof(s, end + R(-0.15f, 0.1f), t * T + R(-0.05f, 0.05f), o0 + 0.13f), R(0.07f, 0.10f), Tone(h.wood));       // poles that hold them down
            }
            Ridge(o0 + 0.09f);
        }
        else
        {
            float step = _big ? 0.46f : 0.235f, len = _big ? 0.7f : 0.64f; foreach (float s in new[] { -1f, 1f })
            {
                var face = (OnRoof(s, 0f, 0f, 1f) - OnRoof(s, 0f, 0f, 0f)).normalized; for (float t = 0f; t < T - 0.10f; t += step) for (float u = -end - R(0f, 0.05f); u < end - 0.04f;)
                {
                    float w = R(0.10f, 0.23f) * (_big ? 2.2f : 1f); w = Mathf.Min(w, end + 0.05f - u); float m = u + 0.5f * w, l = Mathf.Min(len * R(0.88f, 1.1f), T - t + 0.10f), th = R(0.018f, 0.03f), low = t - R(-0.02f, 0.045f) - (R() < 0.05f ? 0.08f : 0f), lift = o0 + 3.1f * 0.024f + R(0f, 0.012f), turn = R(-0.014f, 0.014f); u += w + R(-0.004f, 0.016f); if (R() < 0.012f) continue;
                    Put(Of.Board, OnRoof(s, m + turn, low + l, o0 + 0.012f), OnRoof(s, m - turn, low, lift), face, th, w, Moss(Tone(h.wood, 0.28f), s, m, t), Mathf.Clamp01(h.age + R(-0.15f, 0.35f)), Finish.Bare, 0f, 0.5f);
                }
            }
            Ridge(o0 + 0.075f);
        }
        if (h.roof != RoofKind.Thatch) foreach (float e in new[] { -1f, 1f }) foreach (float s in new[] { -1f, 1f }) { float u = e * (end + 0.03f); Plank(OnRoof(s, u + 0.012f * s, T + 0.16f, o0 + 0.03f), OnRoof(s, u + 0.012f * s, -0.05f, o0 + 0.02f), up * e, 0.032f, 0.17f); }
    }
    // Two boards over the ridge, one side's higher
    void Ridge(float o) { float T = (h.Across + h.over) * Mathf.Sqrt(1f + h.Slope * h.Slope), end = h.Along + h.gable + 0.06f; foreach (float s in new[] { -1f, 1f }) { var face = (OnRoof(s, 0f, 0f, 1f) - OnRoof(s, 0f, 0f, 0f)).normalized; float t = T - 0.10f + (s > 0f ? 0.05f : 0.01f); for (float u = -end; u < end - 0.1f;) { float l = Mathf.Min(R(1.8f, 3.2f), end - u); if (end - u - l < 0.6f) l = end - u; Plank(OnRoof(s, u, t, o + 0.02f), OnRoof(s, u + l + 0.05f, t, o + 0.02f), face, 0.035f, 0.24f); u += l; } } }

    // ---- straw
    // Bundles in courses from the eaves up, each course over the ears of the one below. at(q, t, o): q along the course, t up from the eaves, o out; long(t): how long a course is; brow: how much higher it starts there
    void Thatch(float T, Func<float, float> along, Func<float, float, float, Vector3> at, Func<float, float, Vector3> face, Func<float, float, float> brow, Func<float, float, float> fan, bool ring)
    {
        float whole = along(0f), step = _big ? 0.50f : 0.215f, len = _big ? 1.25f : 0.88f, wide = _big ? 0.55f : 0.29f, high = _big ? 0.24f : 0.135f; int row = 0; for (float t = 0f; t < T; t += step, row++)
        {
            float all = along(t); int n = Mathf.Max(5, Mathf.RoundToInt(all / wide)); float shift = R(); int layers = row == 0 ? 2 : 1; for (int layer = 0; layer < layers; layer++) for (int i = 0; i < n; i++)
            {
                float q = (i + (ring ? shift : 0.5f) + R(-0.16f, 0.16f) + 0.5f * layer) * whole / n; if (!ring) q = Mathf.Clamp(q, 0.06f, all - 0.06f); float w = whole / n * fan(q, t) * R(1.25f, 1.75f), hi = high * R(0.85f, 1.2f), l = len * R(0.88f, 1.1f), low = t + brow(q, t) - R(-0.11f, 0.12f) - (R() < 0.05f ? 0.08f : 0f) + 0.05f * layer, lift = (row == 0 ? layer == 0 ? 0.01f : 0.12f : 0.13f) + 0.5f * hi + R(-0.02f, 0.03f), aside = R(-0.05f, 0.05f), top = Mathf.Min(low + l, T + 0.12f); if (top - low < 0.25f) continue;
                float older = Mathf.Clamp01(h.age * 0.8f + R(-0.25f, 0.3f)); Put(Of.Straw, at(q + aside, top, 0.05f + 0.02f * layer), at(q, low, lift), face(q, t), hi, w, Moss(Tone(h.straw, 0.17f), 3f, q, t), older, Finish.Bare, 0.5f, 0.35f);
            }
        }
    }
    // A thick roll along the ridge, bundles hung over it, held by poles and pairs of crossed sticks
    void TiedRidge(Func<float, Vector3> at, Vector3 way, float end, float c, float k)
    {
        var side = Vector3.Cross(way, Vector3.up); for (float u = -end; u < end; u += _big ? 0.9f : 0.5f) Put(Of.Straw, at(u) - V(0f, 0.02f, 0f), at(Mathf.Min(u + 0.95f, end + 0.10f)), Vector3.up, 0.24f, 0.34f, Tone(h.straw), h.age * 0.7f, Finish.Bare, 0f, 1f); float wide = _big ? 0.5f : 0.23f; int n = Mathf.RoundToInt(2f * end / wide);
        foreach (float s in new[] { -1f, 1f })
        {
            Vector3 Down(float u, float d, float o) => at(u) + side * (s * (d * c + o * k * c)) + Vector3.up * (0.05f - d * k * c + o * c); var face = (side * (s * k) + Vector3.up).normalized; for (int i = 0; i < n; i++) { float u = -end + (i + 0.5f + R(-0.15f, 0.15f)) * 2f * end / n; Put(Of.Straw, Down(u, -0.06f, 0.09f), Down(u + R(-0.04f, 0.04f), R(0.62f, 0.78f), 0.09f), face, 0.12f, wide * R(1.15f, 1.45f), Tone(h.straw), h.age * 0.8f, Finish.Bare, 0.4f, 1f); }
            Pole(Down(-end + 0.05f, 0.42f, 0.17f), Down(end - 0.05f, 0.42f + R(-0.03f, 0.03f), 0.17f), 0.05f, Tone(h.wood)); if (_big) continue; int pairs = Mathf.Max(3, Mathf.RoundToInt(2f * end / 0.75f)); for (int i = 0; i <= pairs; i++) { float u = Mathf.Lerp(-end + 0.15f, end - 0.15f, i / (float)pairs) + s * 0.03f; Pole(Down(u, 0.62f, 0.19f), Down(u + R(-0.05f, 0.05f), -R(0.28f, 0.42f), 0.19f), 0.055f, Tone(h.wood)); }
        }
    }
    // Outline of a straw house at a distance from its middle line: where q metres along it are, and which way is out
    static float Round(BuiltHouse h, float r) => 4f * h.Straight + 6.2832f * r;
    static Vector3 Outline(BuiltHouse h, float r, float q, out Vector3 face)
    {
        float s = h.Straight, all = Round(h, r); q = Mathf.Repeat(q, all); if (q < 2f * s) { face = Vector3.forward; return V(s - q, 0f, r); } q -= 2f * s; float arc = 3.14159f * r; if (q < arc) { float a = q / r; face = V(-Mathf.Sin(a), 0f, Mathf.Cos(a)); return V(-s, 0f, 0f) + face * r; } q -= arc;       // from x = s over the front to -s, round, along the back, round
        if (q < 2f * s) { face = Vector3.back; return V(-s + q, 0f, -r); } q -= 2f * s; if (q < arc) { float a = q / r; face = V(Mathf.Sin(a), 0f, -Mathf.Cos(a)); return V(s, 0f, 0f) + face * r; } face = Vector3.forward; return V(s, 0f, r) + Vector3.left * (q - arc);
    }
    void StrawHut()
    {
        float r0 = h.half.y, k = h.Slope, c = 1f / Mathf.Sqrt(1f + k * k), S = h.Straight; bool ridge = S > 0.35f; float R0 = r0 - 0.19f; bool Door(Vector3 p, float w) => p.z > 0f && Mathf.Abs(p.x) < h.door.x + w; Vector3 At(float r, float q, float y, out Vector3 f) { var p = Outline(h, r, q, out f); p.y = y; return p; }
        // the frame
        int posts = Mathf.RoundToInt(Round(h, R0) / 0.85f); for (int i = 0; i < posts; i++) { var p = At(R0, (i + 0.5f + R(-0.12f, 0.12f)) * Round(h, R0) / posts, 0f, out var f); if (Door(p, 0.16f)) continue; Pole(V(p.x, Ground(p) - 0.3f, p.z) + f * R(-0.03f, 0.04f), V(p.x, h.eaves + 0.12f, p.z), R(0.08f, 0.12f), Tone(h.wood), 0.4f); }
        float dz = At(r0 - 0.08f, 0f, 0f, out _).z; if (S < h.door.x) { float a = h.door.x + 0.07f - S; dz = Mathf.Sqrt(Mathf.Max(0.1f, (r0 - 0.08f) * (r0 - 0.08f) - a * a)); } foreach (float s in new[] { -1f, 1f }) { var p = V(s * (h.door.x + 0.08f), 0f, dz); Pole(V(p.x, Ground(p) - 0.3f, p.z), V(p.x, h.eaves + 0.08f, p.z), 0.12f, Tone(h.wood)); } Pole(V(-h.door.x - 0.3f, h.door.y + 0.07f, dz + 0.02f), V(h.door.x + 0.3f, h.door.y + 0.07f, dz + 0.02f), 0.10f, Tone(h.wood));
        void Hoop(float r, float y, float thick, float part, bool all) { float len = Round(h, r); int n = Mathf.Max(6, Mathf.RoundToInt(len / part)); for (int i = 0; i < n; i++) { float a = (i - 0.06f) * len / n, b = (i + 1.06f) * len / n; var p = At(r, a, y, out _); var q = At(r, b, y + R(-0.03f, 0.03f), out _); if (!all && (Door(p, 0.02f) || Door(q, 0.02f) || Door(0.5f * (p + q), 0.02f))) { if (Door(p, 0.02f) && Door(q, 0.02f)) continue; float x = h.door.x + 0.06f; if (Door(p, 0.02f)) p.x = q.x > 0f ? x : -x; else if (Door(q, 0.02f)) q.x = p.x > 0f ? x : -x; else continue; } Pole(p, q, thick, Tone(h.wood)); } }
        Hoop(R0, h.eaves + 0.05f, 0.09f, 0.95f, true); if (!_big) foreach (float t in new[] { 0.25f, 0.5f, 0.75f }) { float r = r0 * (1f - t); Hoop(r, h.eaves + h.rise * t - 0.01f, 0.04f, 0.6f, true); }
        float tip = 0.07f, re = r0 + h.over * 0.8f; int rafters = Mathf.RoundToInt(Round(h, r0) / 0.8f); for (int i = 0; i < rafters; i++) { float share = (i + 0.5f) / rafters; var p = At(re, share * Round(h, re), 0f, out _); var q = At(tip, share * Round(h, tip), 0f, out _); if (S > 0f) { p = Outline(h, r0, share * Round(h, r0), out var f); q = p - f * (r0 - tip); p += f * (re - r0); } p.y = h.Under(p.x, p.z) - 0.05f; q.y = h.Under(q.x, q.z) - 0.05f; Pole(p, q, R(0.07f, 0.10f), Tone(h.wood), 0.4f); }
        if (S > 0.2f) Pole(V(-S - 0.05f, h.eaves + h.rise - 0.13f, 0f), V(S + 0.05f, h.eaves + h.rise - 0.13f, 0f), 0.13f, Tone(h.wood), 0.4f);
        // the walls: two rows of bundles, their cut ends down, and laths that hold them
        float wide = _big ? 0.46f : 0.215f, rw = r0 - 0.07f; int n1 = Mathf.RoundToInt(Round(h, rw) / wide); for (int row = 0; row < 2; row++) for (int i = 0; i < n1; i++)
        {
            var p = At(rw, (i + 0.5f * row + R(-0.15f, 0.15f)) * Round(h, rw) / n1, 0f, out var f); if (Door(p, 0.03f + 0.45f * wide)) continue; float g = Ground(p), low = row == 0 ? g - 0.04f + R(-0.03f, 0.04f) : 0.86f + R(-0.05f, 0.06f), top = row == 0 ? 1.2f + R(0f, 0.3f) : h.eaves + 0.10f; Put(Of.Straw, V(p.x, top, p.z) + f * (row == 0 ? -0.075f : 0.0f), V(p.x, low, p.z) + f * (row == 0 ? 0.01f : 0.05f), f, R(0.13f, 0.17f), wide * (row == 0 ? 1.3f : 1.1f) * R(1.1f, 1.35f), Tone(h.straw), Mathf.Clamp01(h.age * 0.7f + R(-0.2f, 0.25f)), Finish.Bare, 0.5f, -1f, 0.92f);
        }
        foreach (float y in new[] { 0.48f, 1.38f, h.eaves - 0.22f }) if (!_big || y < 1.4f) Hoop(r0 + (y > 1f ? 0.085f : 0.045f), y, 0.042f, 1.0f, false);
        // the roof
        float T = (r0 + h.over - (ridge ? 0.05f : 0.16f)) / c, brow = Mathf.Max(0f, (h.door.y + 0.10f - (h.eaves - k * h.over)) / (k * c)) + 0.10f; float re0 = r0 + h.over; Vector3 On(float q, float t, float o) { float r = r0 + h.over - t * c; var p = Outline(h, re0, q, out var f); p += f * (Mathf.Max(r, 0.01f) - re0); p.y = h.eaves - k * h.over + t * k * c; return p + (f * k + Vector3.up) * (o * c); }
        Vector3 Face(float q, float t) { Outline(h, re0, q, out var f); return (f * k + Vector3.up).normalized; } Thatch(T, t => Round(h, Mathf.Max(0.05f, r0 + h.over - t * c)), On, Face, (q, t) => { var p = On(q, t, 0f); return p.z < 0f ? 0f : brow * SiteRules.Smooth(h.door.x + 0.7f, h.door.x, Mathf.Abs(p.x)) * Mathf.Clamp01(1f - t / 0.9f); }, (q, t) => { Outline(h, re0, q, out var f); return Mathf.Abs(f.x) < 1e-4f && S > 0f ? 1f : Mathf.Max(0.12f, 1f - t * c / re0); }, true);
        if (ridge) TiedRidge(u => V(u, h.eaves + h.rise + 0.17f / c, 0f), Vector3.right, S + 0.12f, c, k);
        foreach (float s in ridge ? new[] { -1f, 1f } : new[] { 0f })       // a cap where the bundles meet, tied round
        {
            var top = V(s * S, h.eaves + h.rise + 0.16f / c, 0f); int n = _big ? 6 : 12; for (int i = 0; i < n; i++) { float a = 6.2832f * (i + R(-0.2f, 0.2f)) / n; var f = V(Mathf.Sin(a), 0f, Mathf.Cos(a)); if (ridge && f.x * s < 0.1f) continue; Put(Of.Straw, top + f * 0.045f + V(0f, 0.30f, 0f), top + f * (0.62f * c + 0.03f) - V(0f, 0.62f * k * c - 0.13f, 0f), f + V(0f, 0.5f, 0f), 0.13f, _big ? 0.4f : 0.26f, Tone(h.straw), h.age * 0.7f, Finish.Bare, 0.4f, 1f); }
            if (ridge) continue; Put(Of.Straw, top + V(0f, 0.02f, 0f), top + V(R(-0.05f, 0.05f), 0.62f, R(-0.05f, 0.05f)), Vector3.forward, 0.22f, 0.24f, Tone(h.straw), h.age * 0.7f, Finish.Bare, 0f, 1f); if (_big) continue; foreach (float y in new[] { 0.16f, 0.20f, 0.235f }) for (int i = 0; i < 9; i++) { float a = 0.698f * i, b = 0.698f * (i + 1.05f), r = 0.215f - y * 0.35f; Rope(top + V(r * Mathf.Sin(a), y, r * Mathf.Cos(a)), top + V(r * Mathf.Sin(b), y + 0.004f, r * Mathf.Cos(b)), 0.032f); }
        }
        if (!_big && R() < 0.7f)       // a hurdle to close it with, leant on the wall
        {
            float s = R() < 0.5f ? -1f : 1f; float q = s < 0f ? S + h.door.x + 0.75f : S - h.door.x - 0.75f; var p = At(r0 + 0.07f, q, 0f, out var f); var side = V(f.z, 0f, -f.x); var foot = p + f * 0.36f; foot.y = Ground(foot); var way = (p + V(0f, 1.75f, 0f) - foot).normalized; var n = Vector3.Cross(side, way); if (Vector3.Dot(n, f) < 0f) n = -n; for (int i = 0; i < 7; i++) { var a = foot + side * (0.76f * (i / 6f - 0.5f)); Pole(a - way * R(0f, 0.04f), a + way * R(1.66f, 1.78f), 0.038f, Tone(h.wood)); } foreach (float t in new[] { 0.22f, 0.85f, 1.5f }) Pole(foot + way * t + n * 0.032f - side * 0.44f, foot + way * (t + R(-0.04f, 0.04f)) + n * 0.032f + side * 0.44f, 0.036f, Tone(h.wood));
        }
    }

    // ---- clay: the beams and bricks; the plaster is a mesh (ClaySkin)
    void ClayHouse()
    {
        var bare = h.wood; foreach (var p in h.Beams) Put(Of.Log, p.a, p.b, Vector3.up, p.thick, p.thick * R(0.9f, 1.1f), Tone(bare), h.age, Finish.Bare, 0f, p.through ? 0.8f : 1f, 1f, BuiltSet.Poles); float face = h.Face(0);
        for (int i = 0; i < 4; i++) { float z = face + 0.025f - i * 0.13f; if (z < face - h.wall) break; Beam(V(h.DoorX - h.door.x - R(0.2f, 0.36f), h.door.y + 0.07f + R(0f, 0.02f), z), V(h.DoorX + h.door.x + R(0.2f, 0.36f), h.door.y + 0.07f + R(0f, 0.02f), z), R(0.11f, 0.14f), Tone(bare), 0.6f); }
        foreach (var o in h.holes)
        {
            bool alongX = o.side == 0 || o.side == 2; float s = o.side < 2 ? 1f : -1f, f = h.Face(o.side); Vector3 At(float t, float y, float inward) => alongX ? V(o.at.x + t, o.at.y + y, (f - inward) * s) : V((f - inward) * s, o.at.y + y, o.at.x + t); for (int i = 0; i < 3; i++) Pole(At(-o.half.x - R(0.12f, 0.22f), o.half.y + 0.05f, 0.05f + 0.12f * i), At(o.half.x + R(0.12f, 0.22f), o.half.y + 0.05f, 0.05f + 0.12f * i), R(0.085f, 0.11f), Tone(bare), 0.6f);
            if (!_big) for (int i = 0; i < 3; i++) { float x = o.half.x * (i - 1) * 0.55f; Pole(At(x, -o.half.y - 0.06f, 0.14f), At(x + R(-0.02f, 0.02f), o.half.y + 0.05f, 0.14f), 0.034f, Tone(bare)); }
        }
        if (_big) return; Bricks(); if (h.blocks[0].dome <= 0f && R() < 0.75f) Ladder();
    }
    void Ladder()
    {
        var b = h.blocks[h.blocks.Length - 1]; float s = h.blocks.Length > 1 ? Mathf.Sign(b.at.x) : R() < 0.5f ? 1f : -1f; float wall = b.at.x + s * (b.half.x + 0.03f), z = b.at.y + 0.45f * b.half.y, top = b.high + h.rim; foreach (var o in h.holes) if (h.blocks.Length == 1 && (o.side == 1 && s > 0f || o.side == 3 && s < 0f)) z = o.at.x > 0f ? -0.5f * b.half.y : 0.5f * b.half.y; var foot = V(wall + s * 0.72f, 0f, z); foot.y = Ground(foot) - 0.03f; var head = V(wall + s * 0.02f, top + 0.1f, z); var way = (head - foot).normalized; float len = (head - foot).magnitude + 0.45f; var n = V(0f, 0f, 1f);
        foreach (float e in new[] { -1f, 1f }) Pole(foot + n * (0.24f * e), foot + way * (len + R(-0.1f, 0.1f)) + n * (0.19f * e), 0.07f, Tone(h.wood)); for (float t = 0.3f; t < len - 0.15f; t += R(0.28f, 0.34f)) Pole(foot + way * t - n * R(0.28f, 0.34f), foot + way * (t + R(-0.02f, 0.02f)) + n * R(0.28f, 0.34f), 0.042f, Tone(h.wood));
    }
    // From a place before the wall inward to the bricks' faces
    bool Wall(Vector3 from, Vector3 inward, float far, out Vector3 at)
    {
        at = from; float t = 0f; for (int i = 0; i < 24; i++) { float d = h.Clay(from + inward * t); if (d > -0.004f) { at = from + inward * t; return i > 0; } t += Mathf.Max(0.004f, -d * 0.8f); if (t > far) return false; } at = from + inward * t; return h.Clay(at) > -0.02f;
    }
    void Bricks()
    {
        const float kLong = 0.34f, kHigh = 0.115f, kDeep = 0.17f; Color mud = h.clay * 0.86f; void One(Vector3 from, Vector3 inward)
        {
            if (h.Flaked(from + inward * 0.3f) < -0.16f || !Wall(from, inward, 0.75f, out var p) || h.Flaked(p) < -0.05f || h.Opening(p, 0.05f) > 0f || h.Opening(p + V(-inward.z, 0f, inward.x) * 0.15f, 0.03f) > 0f || h.Opening(p - V(-inward.z, 0f, inward.x) * 0.15f, 0.03f) > 0f || p.y < Ground(p) - 0.15f) return; const float e = 0.03f; var lean = V(h.Clay(p - V(e, 0f, 0f)) - h.Clay(p + V(e, 0f, 0f)), 0.5f * (h.Clay(p - V(0f, e, 0f)) - h.Clay(p + V(0f, e, 0f))), h.Clay(p - V(0f, 0f, e)) - h.Clay(p + V(0f, 0f, e))); if (lean.sqrMagnitude < 1e-8f) return; lean = lean.normalized; if (lean.y > 0.6f) return;
            var along = Vector3.Cross(Vector3.up, lean).normalized; float len = (kLong - 0.018f) * R(0.93f, 1.02f); var m = p - lean * (0.5f * kDeep - 0.004f - R(0f, 0.014f)); Put(Of.Brick, m - along * (0.5f * len), m + along * (0.5f * len) + V(0f, R(-0.006f, 0.006f), 0f), lean, kDeep, (kHigh - 0.016f) * R(0.92f, 1.03f), Tone(mud, 0.13f), h.age, Finish.Bare, 0.6f, 0.4f, 1f);
        }
        for (int i = 0; i < h.blocks.Length; i++)
        {
            var b = h.blocks[i]; float top = b.high + (b.dome > 0f ? 0f : h.rim); for (int side = 0; side < 4; side++)
            {
                bool alongX = side == 0 || side == 2; float s = side < 2 ? 1f : -1f, len = alongX ? b.half.x : b.half.y, off = (alongX ? b.half.y : b.half.x) + 0.35f; for (int j = -9; j * kHigh < top; j++) for (float t = -len + (((j + side) & 1) == 0 ? 0.5f : 1f) * 0.5f * kLong; t < len; t += kLong) { float y = (j + 0.5f) * kHigh; var p = alongX ? V(b.at.x + t, y, b.at.y + s * off) : V(b.at.x + s * off, y, b.at.y + t); One(p, alongX ? V(0f, 0f, -s) : V(-s, 0f, 0f)); }
            }
            if (b.dome > 0f) for (int j = 0; j * kHigh < b.dome * 0.75f; j++) { float y = b.high + (j + 0.5f) * kHigh, r = Mathf.Min(b.half.x, b.half.y) * Mathf.Sqrt(Mathf.Max(0.05f, 1f - (y - b.high) / b.dome)); int n = Mathf.Max(6, Mathf.RoundToInt(6.2832f * r / kLong)); for (int q = 0; q < n; q++) { float a = 6.2832f * (q + 0.5f * (j & 1)) / n; var f = V(Mathf.Sin(a), 0f, Mathf.Cos(a)); One(V(b.at.x, y, b.at.y) + f * (Mathf.Max(b.half.x, b.half.y) + 0.35f), -f); } }
        }
    }
}
