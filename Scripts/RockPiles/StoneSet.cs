using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

// The stones all dry stone work is laid of. RockTiles whose pattern comes again after 12 x 6 x 12 cells: 864 stones, each made once, and every stone of every wall is one of them, moved. They still lie against each other as they were made to.
// So a wall is only a list of 32 bytes a stone, and the graphics card draws as many as it likes. Any thread
public sealed class StoneSet
{
    public const int Side = 12, High = Side / 2, Count = Side * High * Side, Details = 3;
    [StructLayout(LayoutKind.Sequential)] public struct Corner { public Vector3 p; public uint n; }       // in the stone's own frame, y across its layers
    // at: its middle in the scene. lean: which way it gets deeper into the wall (3 x snorm 8), and how clear of the room behind (8). turn: from its own frame, 4 x snorm 16. tint: roots of the colour, and how deep its middle lies (8). what: shape (10), its own number (8), size (2)
    [StructLayout(LayoutKind.Sequential)] public struct Stone { public Vector3 at; public uint lean, turnA, turnB, tint, what; }
    public sealed class Look { public Corner[] corners; public uint[] tris; public int each; public float mean; public uint[] strips; public int[] runs; public byte[] sort; }      // each: corners drawn for a stone; those with fewer triangles end on one spot. strips: the same as one strip a stone (StoneStrips), as many corners as the last of runs; sort: which of runs is enough for it. Not for the simplest
    public static readonly float[] Sizes = { 1f, 2f, 0.75f };

    public readonly StoneForm kind; public readonly Vector3 cell; public readonly float reach; readonly bool _ragged;       // laid slabs: some stand out further than others, and few places in the face stay empty
    readonly RockTiles _tiles; readonly Vector3[] _at; readonly Vector3[][] _rough; readonly Vector4[] _bed; readonly Look[] _looks = new Look[Details]; readonly object[] _locks = { new object(), new object(), new object() };

    public enum Of { Field, Slab, Paving } static readonly StoneSet[] s_all = new StoneSet[3]; static readonly object[] s_making = { new object(), new object(), new object() };
    public static StoneSet Get(Of w) { var s = Known(w); if (s != null) return s; lock (s_making[(int)w]) { s = Known(w); if (s == null) Volatile.Write(ref s_all[(int)w], s = new StoneSet(w)); return s; } }
    public static StoneSet Known(Of w) => Volatile.Read(ref s_all[(int)w]);       // without making it, and without waiting for the one who is (that takes seconds)
    StoneSet(Of w)
    {
        var p = RockTileParams.Of(w == Of.Field ? StoneForm.Fieldstone : StoneForm.Slab, 5u + (uint)w, w == Of.Field ? 0.36f : w == Of.Slab ? 0.42f : 0.55f); if (w == Of.Paving) { p.cell = new Vector3(0.55f, 0.15f, 0.75f * 0.55f); p.fitted = false; p.gap = 0.04f; p.rough = 0.05f; }      // a path has grass between its stones
        p.repeat = Side; kind = p.kind; _ragged = p.fitted && kind == StoneForm.Slab; cell = p.cell; _tiles = new RockTiles(p); _at = new Vector3[Count]; _rough = new Vector3[Count][]; _bed = new Vector4[Count]; var far = new float[Count];
        Made(0, (i, r, x, y, z) => { _at[i] = r.at - Vector3.Scale(new Vector3(x, y, z), cell); _rough[i] = r.points; _bed[i] = Lay(r.bedX, r.bedY); far[i] = r.reach; }); foreach (float f in far) reach = Mathf.Max(reach, f);
    }
    public bool Has(int detail) => Volatile.Read(ref _looks[detail]) != null;
    public Look At(int detail) => Has(detail) ? _looks[detail] : Made(detail, null);
    Look Made(int detail, Action<int, RockTiles.Rock, int, int, int> seen)
    {
        lock (_locks[detail])
        {
            if (_looks[detail] != null) return _looks[detail]; var made = new RockTiles.Rock[Count]; int next = -1; Exception wrong = null; void Go() { try { int i; while ((i = Interlocked.Increment(ref next)) < Count) { int x = i % Side, y = i / Side % High, z = i / (Side * High); made[i] = _tiles.Make(x, y, z, 0, detail); seen?.Invoke(i, made[i], x, y, z); } } catch (Exception e) { wrong = e; } }
            var t = new Thread[3]; for (int k = 0; k < t.Length; k++) { t[k] = new Thread(Go) { IsBackground = true, Name = "Stones" }; t[k].Start(); } Go(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("stones: " + wrong.Message, wrong);
            int most = 0; long all = 0; foreach (var r in made) { most = Mathf.Max(most, r.triangles.Length); all += r.triangles.Length; } var c = new List<Corner>(); var o = new Look { each = most, mean = all / (float)Count, tris = new uint[Count * most] };
            for (int i = 0; i < Count; i++) { var r = made[i]; uint from = (uint)c.Count; var bz = Vector3.Cross(r.bedX, r.bedY); Vector3 Own(Vector3 v) => new Vector3(Vector3.Dot(v, r.bedX), Vector3.Dot(v, r.bedY), Vector3.Dot(v, bz)); for (int k = 0; k < r.points.Length; k++) c.Add(new Corner { p = Own(r.points[k]), n = Ten(Own(r.normals[k])) }); for (int k = 0; k < most; k++) o.tris[i * most + k] = from + (k < r.triangles.Length ? (uint)r.triangles[k] : 0u); }
            o.corners = c.ToArray(); if (detail > 0) StoneStrips.Lay(o, Count); Volatile.Write(ref _looks[detail], o); return o;
        }
    }

    static int Mod(int a, int n) { a %= n; return a < 0 ? a + n : a; }
    public static int Shape(int x, int y, int z) => (Mod(z, Side) * High + Mod(y, High)) * Side + Mod(x, Side);
    static float U(uint a, uint b) => (TerrainNoise.Hash(a, b, 1u) >> 8) * (1f / 16777216f);

    // The stones of a shape, as RockTiles.Fill. inside: metres to its surface, above 0 in it; size: which of Sizes; share: how much of a stone has to be in it; skin: what lies deeper is left out.
    // between: from where to where the shape can be at a place (x, z), so that only a wall is looked through and not the air over it. put: from here to the scene; clear: how much light its outer side gets, 0..1
    public void Fill(List<Stone> to, Func<Vector3, float> inside, Bounds box, int size, uint seed, SiteGround rock, float share, float skin, Func<float, float, Vector2> between = null, Func<Vector3, Vector3> put = null, float turn = 0f, Func<Vector3, float> clear = null, Func<Vector3, bool> mine = null)
    {
        float s = Sizes[size]; var c = cell * s; int ox = (int)(seed * 7u % 997u), oy = (int)(seed % 499u) * 2, oz = (int)(seed * 3u % 991u);      // another part of the pattern for each
        int x0 = Mathf.FloorToInt(box.min.x / c.x) - 1, y0 = Mathf.FloorToInt(box.min.y / c.y) - 1, z0 = Mathf.FloorToInt(box.min.z / c.z) - 1, x1 = Mathf.CeilToInt(box.max.x / c.x), y1 = Mathf.CeilToInt(box.max.y / c.y), z1 = Mathf.CeilToInt(box.max.z / c.z); float half = 0.5f * turn * Mathf.Deg2Rad; var yaw = new Vector4(0f, Mathf.Sin(half), 0f, Mathf.Cos(half));
        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
        {
            int from = y0, until = y1; if (between != null) { var b = between((x + 0.5f) * c.x, (z + 0.5f) * c.z); if (b.y <= b.x) continue; from = Mathf.Max(y0, Mathf.FloorToInt(b.x / c.y) - 1); until = Mathf.Min(y1, Mathf.CeilToInt(b.y / c.y)); }
            for (int y = from; y <= until; y++)
            {
                int i = Shape(x + ox, y + oy, z + oz); var at = _at[i] * s + new Vector3(x * c.x, y * c.y, z * c.z); if (mine != null && !mine(at)) continue; float d = inside(at); if (d < 0f && share > 0.45f || d > skin) continue;
                int n = 1, hit = d > 0f ? 1 : 0; foreach (var p in _rough[i]) { n += 2; if (inside(at + 0.5f * s * p) > 0f) hit++; if (inside(at + 0.92f * s * p) > 0f) hit++; } if (hit < (_ragged ? share * (0.6f + 0.35f * U((uint)i, 11u)) : share) * n) continue;
                const float e = 0.04f; var lean = new Vector3(inside(at + Vector3.right * e) - d, inside(at + Vector3.up * e) - d, inside(at + Vector3.forward * e) - d) / e; if (lean.sqrMagnitude > 1f) lean = lean.normalized; if (hit < share * n && inside(at - 1.1f * lean.normalized) > 0f) continue;      // ragged, but not into a door or window: there is wall again on its other side
                float light = clear != null ? Mathf.Clamp01(clear(at - 0.2f * lean)) : 1f; uint id = TerrainNoise.Hash(unchecked((uint)x), unchecked((uint)y), TerrainNoise.Hash(unchecked((uint)z), seed, 9u));
                to.Add(Pack(put != null ? put(at) : at, Turned(turn, lean), light, Times(yaw, _bed[i]), WorldVillages.Tint(rock, id), d, (uint)i, (uint)(255f * U(id, 7)), (uint)size));
            }
        }
    }
    static Vector3 Turned(float turn, Vector3 p) { if (turn == 0f) return p; float a = turn * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a); return new Vector3(p.x * c + p.z * s, p.y, -p.x * s + p.z * c); }
    static Vector4 Times(Vector4 a, Vector4 b) => new Vector4(a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x, a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
    const float kDeepFrom = -0.2f, kDeepOver = 0.8f;      // as in WorldStone.shader
    static Stone Pack(Vector3 at, Vector3 lean, float light, Vector4 q, Color c, float deep, uint shape, uint number, uint size)
    {
        uint R(float v) => (uint)Mathf.RoundToInt(255f * Mathf.Sqrt(Mathf.Clamp01(v))); uint B(float v) => (uint)Mathf.RoundToInt(255f * Mathf.Clamp01(v)); uint S(float v) => (uint)(byte)(sbyte)Mathf.RoundToInt(127f * Mathf.Clamp(v, -1f, 1f)); uint W(float v) => (uint)(ushort)(short)Mathf.RoundToInt(32767f * Mathf.Clamp(v, -1f, 1f));
        return new Stone { at = at, lean = S(lean.x) | S(lean.y) << 8 | S(lean.z) << 16 | B(light) << 24, turnA = W(q.x) | W(q.y) << 16, turnB = W(q.z) | W(q.w) << 16, tint = R(c.r) | R(c.g) << 8 | R(c.b) << 16 | B((deep - kDeepFrom) / kDeepOver) << 24, what = shape | number << 10 | size << 18 };
    }
    static uint Ten(Vector3 n) { uint P(float v) => (uint)Mathf.RoundToInt((Mathf.Clamp(v, -1f, 1f) * 0.5f + 0.5f) * 1023f); return P(n.x) | P(n.y) << 10 | P(n.z) << 20; }
    // The turn whose columns are x, y and x cross y
    static Vector4 Lay(Vector3 x, Vector3 y)
    {
        var z = Vector3.Cross(x, y); float t = x.x + y.y + z.z; Vector4 q; if (t > 0f) q = new Vector4(y.z - z.y, z.x - x.z, x.y - y.x, t + 1f); else if (x.x > y.y && x.x > z.z) q = new Vector4(1f + x.x - y.y - z.z, y.x + x.y, z.x + x.z, y.z - z.y); else if (y.y > z.z) q = new Vector4(y.x + x.y, 1f + y.y - x.x - z.z, z.y + y.z, z.x - x.z); else q = new Vector4(z.x + x.z, z.y + y.z, 1f + z.z - x.x - y.y, x.y - y.x); return q.normalized;
    }
}
