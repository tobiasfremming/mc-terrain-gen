using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

// The pieces that wooden, straw and clay houses are put together from, as StoneSet is for dry stone: a few shapes of each, made once at three levels of detail, and every piece of every house is one of them, stretched and turned.
// So a house is only a list of 32 bytes a piece, and the graphics card draws as many as it likes. Any thread, always the same shapes.
// A piece's own frame: x along it, y out of the house, z across. It fills -0.5..0.5 each way and is stretched to its size; what reaches over an end in x is stretched by its thickness instead, so that long logs have the same ends as short ones
public sealed class BuiltSet
{
    public enum Of { Log, Board, Straw, Brick }       // Log: also poles, laths and ropes
    public enum Finish { Bare, Bark, Rope }
    public const int Kinds = 4, Details = 3, Poles = 12;     // logs from this shape on are thin and crooked
    static readonly int[] kShapes = { 24, 24, 16, 24 };
    [StructLayout(LayoutKind.Sequential)] public struct Corner { public Vector3 p; public uint n; }       // n: 3 x unorm 10, and 2 bits what it belongs to: 0 the piece, 1 a loose straw, 2 the cord round a bundle
    // turn: 4 x snorm 16. size: length (12, 2 mm), height (10, 1 mm), width (10, 1 mm). tint: roots of the colour, and how much light its inner side gets (8). what: shape (6), its own number (8), age (8), finish (3), how close it lies to those beside it (3), light on its outer side (4)
    [StructLayout(LayoutKind.Sequential)] public struct Piece { public Vector3 at; public uint turnA, turnB, size, tint, what; }
    public sealed class Look { public Corner[] corners; public uint[] tris; public int each; public float reach; }       // tris: of the first shape, the others have the same; each: corners of a shape

    static readonly Look[] s_looks = new Look[Kinds * Details]; static readonly object[] s_locks = { new object(), new object(), new object(), new object() };
    public static int Shapes(Of w) => kShapes[(int)w];
    public static bool Has(Of w, int detail) => Volatile.Read(ref s_looks[(int)w * Details + detail]) != null;
    public static Look At(Of w, int detail)
    {
        int k = (int)w * Details + detail; var o = Volatile.Read(ref s_looks[k]); if (o != null) return o;
        lock (s_locks[(int)w])
        {
            if (s_looks[k] != null) return s_looks[k]; o = new Look(); var c = new List<Corner>();
            for (int i = 0; i < Shapes(w); i++)
            {
                var m = new Shape((uint)(i + 1) * 977u + (uint)w * 31u); switch (w) { case Of.Log: m.Log(detail, i >= Poles); break; case Of.Board: m.Board(detail); break; case Of.Straw: m.Straw(detail); break; default: m.Brick(detail); break; }
                m.Shade(); if (i == 0) { o.each = m.p.Count; o.tris = m.t.ToArray(); } else if (m.p.Count != o.each || m.t.Count != o.tris.Length) throw new Exception("built: the shapes of " + w + " are not alike");
                for (int v = 0; v < m.p.Count; v++) c.Add(new Corner { p = m.p[v], n = Ten(m.n[v]) | m.part[v] << 30 });
            }
            o.corners = c.ToArray(); Volatile.Write(ref s_looks[k], o); return o;
        }
    }

    // ---- packing
    public static Piece Pack(Vector3 at, Vector3 x, Vector3 y, Vector3 size, Color c, float inner, float outer, int shape, float number, float age, Finish finish, float close)
    {
        uint R(float v) => (uint)Mathf.RoundToInt(255f * Mathf.Sqrt(Mathf.Clamp01(v))); uint B(float v, float most) => (uint)Mathf.RoundToInt(most * Mathf.Clamp01(v)); uint W(float v) => (uint)(ushort)(short)Mathf.RoundToInt(32767f * Mathf.Clamp(v, -1f, 1f)); uint M(float v, float step, int most) => (uint)Mathf.Clamp(Mathf.RoundToInt(v / step), 1, most);
        var q = Lay(x, y); return new Piece { at = at, turnA = W(q.x) | W(q.y) << 16, turnB = W(q.z) | W(q.w) << 16, size = M(size.x, 0.002f, 4095) | M(size.y, 0.001f, 1023) << 12 | M(size.z, 0.001f, 1023) << 22, tint = R(c.r) | R(c.g) << 8 | R(c.b) << 16 | B(inner, 255f) << 24, what = (uint)shape | B(number, 255f) << 6 | B(age, 255f) << 14 | (uint)finish << 22 | B(close, 7f) << 25 | B(outer, 15f) << 28 };
    }
    // Back again: its axes and size, and where a corner of its shape lies. As in WorldBuilt.shader
    public static Vector3 Size(in Piece p) => new Vector3((p.size & 4095u) * 0.002f, (p.size >> 12 & 1023u) * 0.001f, (p.size >> 22) * 0.001f);
    public static void Axes(in Piece p, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        float S(uint v) => (short)(ushort)v / 32767f; var q = new Vector4(S(p.turnA), S(p.turnA >> 16), S(p.turnB), S(p.turnB >> 16)).normalized;
        x = new Vector3(1f - 2f * (q.y * q.y + q.z * q.z), 2f * (q.x * q.y + q.w * q.z), 2f * (q.x * q.z - q.w * q.y)); y = new Vector3(2f * (q.x * q.y - q.w * q.z), 1f - 2f * (q.x * q.x + q.z * q.z), 2f * (q.y * q.z + q.w * q.x)); z = Vector3.Cross(x, y);
    }
    public static Vector3 Stretch(Vector3 c, Vector3 size) { float x = Mathf.Clamp(c.x, -0.5f, 0.5f); return new Vector3(x * size.x + (c.x - x) * 0.5f * (size.y + size.z), c.y * size.y, c.z * size.z); }
    static uint Ten(Vector3 n) { uint P(float v) => (uint)Mathf.RoundToInt((Mathf.Clamp(v, -1f, 1f) * 0.5f + 0.5f) * 1023f); return P(n.x) | P(n.y) << 10 | P(n.z) << 20; }
    // The turn whose columns are x, y and x cross y
    static Vector4 Lay(Vector3 x, Vector3 y)
    {
        var z = Vector3.Cross(x, y); float t = x.x + y.y + z.z; Vector4 q; if (t > 0f) q = new Vector4(y.z - z.y, z.x - x.z, x.y - y.x, t + 1f); else if (x.x > y.y && x.x > z.z) q = new Vector4(1f + x.x - y.y - z.z, y.x + x.y, z.x + x.z, y.z - z.y); else if (y.y > z.z) q = new Vector4(y.x + x.y, 1f + y.y - x.x - z.z, z.y + y.z, z.x - x.z); else q = new Vector4(z.x + x.z, z.y + y.z, 1f + z.z - x.x - y.y, x.y - y.x); return q.normalized;
    }

    // One shape while it is made
    sealed class Shape
    {
        public readonly List<Vector3> p = new List<Vector3>(), n = new List<Vector3>(); public readonly List<uint> t = new List<uint>(), part = new List<uint>(); readonly uint _seed; uint _k;
        public Shape(uint seed) { _seed = seed; }
        float R() => (TerrainNoise.Hash(_seed, _k++, 5u) >> 8) * (1f / 16777216f);
        float R(float a, float b) => a + (b - a) * R();
        float N(float x, float y, uint s) => TerrainNoise.GNoise(x + (_seed & 1023u) * 3.7f, y, s);
        int Put(Vector3 v, uint of = 0u) { p.Add(v); n.Add(Vector3.zero); part.Add(of); return p.Count - 1; }
        void Tri(int a, int b, int c) { t.Add((uint)a); t.Add((uint)b); t.Add((uint)c); }
        void Quad(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }
        public void Shade()
        {
            for (int i = 0; i < t.Count; i += 3) { int a = (int)t[i], b = (int)t[i + 1], c = (int)t[i + 2]; var m = Vector3.Cross(p[b] - p[a], p[c] - p[a]); n[a] += m; n[b] += m; n[c] += m; }
            for (int i = 0; i < n.Count; i++) { var m = n[i]; float l = m.magnitude; n[i] = l > 1e-12f ? m / l : Vector3.up; }
        }
        // A skin of (m + 1) x (k + 1) points; f gets shares along and across. Its front is where along x across looks
        void Sheet(int m, int k, Func<float, float, Vector3> f, uint of = 0u)
        {
            int o = p.Count; for (int i = 0; i <= m; i++) for (int j = 0; j <= k; j++) Put(f(i / (float)m, j / (float)k), of);
            for (int i = 0; i < m; i++) for (int j = 0; j < k; j++) { int a = o + i * (k + 1) + j; Quad(a, a + k + 1, a + k + 2, a + 1); }
        }
        // A closed tube round x with k sides; f gets the share along and the angle
        int Tube(int m, int k, Func<int, float, Vector3> f, uint of = 0u)
        {
            int o = p.Count; for (int i = 0; i <= m; i++) for (int j = 0; j < k; j++) Put(f(i, 6.2832f * j / k), of);
            for (int i = 0; i < m; i++) for (int j = 0; j < k; j++) { int a = o + i * k + j, b = o + i * k + (j + 1) % k; Quad(a, b, b + k, a + k); } return o;
        }
        // An end: the last ring again with a sharp edge, worn off a little, then its middle
        void End(int ring, int k, float side, Vector3 mid, float worn, Vector2 slant)
        {
            int o = p.Count; for (int j = 0; j < k; j++) { var q = p[ring + j]; Put(q); } for (int j = 0; j < k && worn > 0f; j++) { var q = mid + (p[ring + j] - mid) * 0.86f; q.x = side * (0.5f + worn + slant.x * (q.y - mid.y) + slant.y * (q.z - mid.z)); Put(q); }
            int c = Put(new Vector3(side * (0.5f + worn * 1.1f), mid.y, mid.z)); int last = worn > 0f ? o + k : o; for (int j = 0; j < k; j++)
            {
                int q = (j + 1) % k; if (side > 0f) { if (worn > 0f) Quad(o + j, o + q, last + q, last + j); Tri(last + j, last + q, c); } else { if (worn > 0f) Quad(o + q, o + j, last + j, last + q); Tri(last + q, last + j, c); }
            }
        }

        // A trunk, axed off at both ends: never quite round, thicker here and there, a little bent. Poles are thin, and bend this way and that
        public void Log(int detail, bool pole)
        {
            int m = detail == 2 ? 18 : detail == 1 ? 8 : 3, k = detail == 2 ? 14 : detail == 1 ? 8 : 5; const int kKinks = 48; var bend = new Vector2[kKinks + 1]; Vector2 way = default, at = default; float wild = pole ? 0.045f : 0.006f;
            for (int i = 1; i <= kKinks; i++) { if (i % 6 == 1) { float a = R(0f, 6.2832f), l = R() < 0.25f ? 2.2f : R(0.3f, 1.2f); way = 0.35f * way + l * wild * new Vector2(Mathf.Cos(a), Mathf.Sin(a)); } at += way; bend[i] = at; }
            for (int i = 0; i <= kKinks; i++) bend[i] -= at * (i / (float)kKinks);        // both ends stay where they belong
            float taper = R(-1f, 1f) * (pole ? 0.16f : 0.045f), lump = pole ? 0.13f : 0.055f, flat = R(0.0f, 0.05f), turn = R(0f, 6.2832f);
            float Thick(float x, float a) => 0.485f * (1f + taper * x * 2f) * (1f + lump * N(x * 7f, 0f, 1u) + lump * 0.8f * N(x * 5f, 2.2f + Mathf.Cos(a), 2u) + 0.5f * lump * N(x * 11f, 5f + 1.3f * Mathf.Sin(a), 3u) - flat * Mathf.Cos(2f * a + turn));
            Vector3 On(float x, float a) { var b = bend[Mathf.Clamp(Mathf.RoundToInt((x + 0.5f) * kKinks), 0, kKinks)]; float r = Thick(x, a); return new Vector3(x, b.x + r * Mathf.Cos(a), b.y + r * Mathf.Sin(a)); }
            float At(int i) { float x = i / (float)m; return x - 0.5f; }
            int o = Tube(m, k, (i, a) => On(At(i), a)); float worn = detail > 0 ? R(0.03f, 0.11f) : 0f; End(o, k, -1f, Vector3.zero, worn, new Vector2(R(-0.2f, 0.2f), R(-0.2f, 0.2f))); worn = detail > 0 ? R(0.03f, 0.11f) : 0f; End(o + m * k, k, 1f, Vector3.zero, worn, new Vector2(R(-0.2f, 0.2f), R(-0.2f, 0.2f)));
        }

        // A plank or shingle split from a log: thicker at one side, its faces follow the grain in waves, its sides and ends are not straight
        public void Board(int detail)
        {
            int m = detail == 2 ? 12 : detail == 1 ? 4 : 1, k = detail == 2 ? 6 : detail == 1 ? 2 : 1; float thin = R(0.45f, 0.8f), side = R() < 0.5f ? 1f : -1f, bow = R(-0.5f, 0.5f), twist = R(-0.5f, 0.5f), rag = R(0.15f, 0.6f), slant = R(-0.12f, 0.12f), narrow = R(-0.05f, 0.05f);
            float Rim(float u, float s) => s * (0.47f + narrow * (u - 0.5f) * 2f + 0.030f * N(u * 3.1f, s * 7f, 4u) + 0.022f * N(u * 9f, s * 9f, 5u));
            float Over(float v, float s) => (0.10f + rag * 0.16f * N(v * 5f, s * 3f, 6u) + rag * 0.10f * N(v * 14f, s * 5f, 7u) + slant * s * (v - 0.5f)) * (detail == 0 ? 0f : 1f);
            Vector3 On(float u, float v, float top)
            {
                float z = Mathf.Lerp(Rim(u, -1f), Rim(u, 1f), v), x = u - 0.5f, th = Mathf.Lerp(1f, thin, side > 0f ? v : 1f - v), wave = detail > 0 ? 0.10f * N(v * 6f + top, u * 1.3f, 8u) + 0.14f * N(v * 2f, u * 2.4f, 9u) : 0f; if (u <= 0f) x -= Over(v, -1f); if (u >= 1f) x += Over(v, 1f);
                return new Vector3(x, top * (0.46f * th + wave * 0.6f) + bow * (u - u * u) * 1.6f - bow * 0.27f + twist * (u - 0.5f) * (v - 0.5f), z);
            }
            Sheet(m, k, (u, v) => On(u, 1f - v, 1f)); Sheet(m, k, (u, v) => On(u, v, -1f)); int e = detail == 2 ? 2 : 1; Vector3 Edge(float u, float v, float s) { var a = On(u, v, -1f); var b = On(u, v, 1f); return Vector3.Lerp(a, b, s); }
            Sheet(m, 1, (u, s) => Edge(u, 1f, s)); Sheet(m, 1, (u, s) => Edge(u, 0f, 1f - s)); Sheet(1, k, (s, v) => Edge(0f, v, s)); Sheet(1, k, (s, v) => Edge(1f, v, 1f - s));
        }

        // A bundle of straw or reed, tied once: x runs from the ears, which lie under the next course, to the cut ends. Close by it has straws of its own round it and over its end
        public void Straw(int detail)
        {
            int m = detail == 2 ? 7 : detail == 1 ? 4 : 1, k = detail == 2 ? 12 : detail == 1 ? 8 : 4; float neck = R(-0.12f, 0.02f), bow = R(-0.10f, 0.10f), sway = R(-0.09f, 0.09f); var far = new float[k]; for (int j = 0; j < k; j++) far[j] = R(-0.24f, 0.20f);
            float Wide(float x) { float y = Mathf.Clamp01((x + 0.5f) / (neck + 0.5f)); return x < neck ? Mathf.Lerp(0.55f, 0.80f, y) : Mathf.Lerp(0.80f, 1f, Mathf.Sqrt(Mathf.Clamp01((x - neck) / 0.3f))); }
            Vector3 Mid(float x) => new Vector3(0f, bow * (0.25f - x * x) * 2f, sway * x * 2f + 0.05f * N(x * 4f, 0f, 11u));
            Vector3 On(float x, float a, float more) { if (detail == 0) a += 0.7854f; float c = Mathf.Cos(a), s = Mathf.Sin(a), r = 0.47f * Wide(x) * (1f + 0.10f * N(a * 1.6f, x * 1.5f, 12u) * (detail > 0 ? 1f : 0f)) + more, f = Mathf.Pow(Mathf.Pow(Mathf.Abs(c), 2.6f) + Mathf.Pow(Mathf.Abs(s), 2.6f), -1f / 2.6f); var o = Mid(x); return new Vector3(x, o.y + r * f * c, o.z + r * f * s); }
            float At(int i) => i / (float)m - 0.5f;
            int tube = Tube(m, k, (i, a) => { float x = At(i); var q = On(x, a, 0f); if (i == m) q.x += far[Mathf.RoundToInt(a / 6.2832f * k) % k] * (detail == 0 ? 0.2f : 1f) - (detail == 0 ? 0f : 0.32f) * Mathf.Cos(a); return q; }); var end = Mid(0.5f); int o = p.Count; for (int j = 0; j < k; j++) Put(p[tube + m * k + j]); end.x = 0.5f + 0.02f; int c0 = Put(end); for (int j = 0; j < k; j++) Tri(o + j, o + (j + 1) % k, c0);
            end = Mid(-0.5f); end.x = -0.55f; o = p.Count; for (int j = 0; j < k; j++) Put(p[tube + j]); c0 = Put(end); for (int j = 0; j < k; j++) Tri(o + (j + 1) % k, o + j, c0); if (detail == 0) return;
            if (detail == 2) Tube(2, k, (i, a) => { var q = On(neck + (i - 1) * 0.012f, a, i == 1 ? 0.035f : -0.01f); return q; }, 2u);
            int straws = detail == 2 ? 46 : 12; float thick = detail == 2 ? 0.017f : 0.030f; for (int i = 0; i < straws; i++)
            {
                float a = 6.2832f * (i + R(-0.4f, 0.4f)) / straws, from = R(-0.42f, 0.25f), to = R() < 0.72f ? 0.5f : R(from + 0.15f, 0.5f), astray = R(-0.22f, 0.22f) * (R() < 0.2f ? 2.4f : 1f), lift = R() < 0.25f ? R(0.02f, 0.13f) : R(-0.005f, 0.025f), past = R(-0.05f, 0.75f); past = to >= 0.5f ? past * past * 1.2f : 0f; var ring = new Vector3[3];
                for (int s = 0; s < 3; s++) { float x = Mathf.Lerp(from, to, s * 0.5f), u = s * 0.5f; ring[s] = On(x, a + astray * u, (s == 0 ? -0.02f : 0.006f) + lift * u * u); if (s == 2) ring[s].x += past; }
                float turn = R(0f, 2.1f), th = thick * R(0.75f, 1.35f); int q0 = p.Count; for (int s = 0; s < 3; s++) for (int j = 0; j < 3; j++) { float b = turn + 2.0944f * j; Put(ring[s] + new Vector3(0f, th * 1.35f * Mathf.Cos(b), th * Mathf.Sin(b)), 1u); }
                for (int s = 0; s < 2; s++) for (int j = 0; j < 3; j++) { int v = q0 + s * 3 + j, w = q0 + s * 3 + (j + 1) % 3; Quad(v, w, w + 3, v + 3); }
            }
            int cut = detail == 2 ? 30 : 12; for (int i = 0; i < cut; i++)       // cut ends that stand out between the others
            {
                float a = 6.2832f * R(), r = 0.45f * Mathf.Sqrt(R(0.05f, 1f)), th = thick * R(0.8f, 1.4f); var from = Mid(0.5f) + new Vector3(0f, r * Mathf.Cos(a), r * Mathf.Sin(a)); from.x = 0.42f; var to = from + new Vector3(0f, R(-0.03f, 0.03f), R(-0.03f, 0.03f)); to.x = 0.5f + R(0.05f, 0.55f) * (detail == 2 ? 1f : 0.7f);
                int q0 = p.Count; for (int s = 0; s < 2; s++) for (int j = 0; j < 3; j++) { float b = 2.0944f * j; Put((s == 0 ? from : to) + new Vector3(0f, th * 1.35f * Mathf.Cos(b), th * Mathf.Sin(b)), 1u); } for (int j = 0; j < 3; j++) { int v = q0 + j, w = q0 + (j + 1) % 3; Quad(v, w, w + 3, v + 3); }
            }
        }

        // A brick of mud and straw, dried in the sun: its corners rubbed off, its sides a little sunk
        public void Brick(int detail)
        {
            int m = detail == 2 ? 6 : detail == 1 ? 3 : 1; float full = R(5f, 9f); var lean = new Vector2(R(-0.05f, 0.05f), R(-0.05f, 0.05f)); if (detail == 0) full = 40f;
            Vector3 On(Vector3 q)
            {
                float a = Mathf.Pow(Mathf.Abs(q.x), full) + Mathf.Pow(Mathf.Abs(q.y), full) + Mathf.Pow(Mathf.Abs(q.z), full); q *= Mathf.Pow(a, -1f / full); if (detail > 0) q *= 1f + 0.05f * N(q.x * 1.7f + 3f * q.y, q.z * 1.9f - 2f * q.y, 13u) + 0.03f * N(q.x * 4f - q.z, q.y * 4f + 2f * q.z, 14u);
                return new Vector3(q.x * 0.5f + lean.x * q.z, q.y * 0.5f, q.z * 0.5f + lean.y * q.x);
            }
            for (int f = 0; f < 6; f++) { int ax = f >> 1; float s = (f & 1) == 0 ? 1f : -1f; Sheet(m, m, (u, v) => { float a = Spread(2f * u - 1f), b = Spread(2f * v - 1f) * s; var q = ax == 0 ? new Vector3(s, a, b) : ax == 1 ? new Vector3(b, s, a) : new Vector3(a, b, s); return On(q); }); }
        }
        static float Spread(float x) => Mathf.Sign(x) * (1f - (1f - Mathf.Abs(x)) * (1f - 0.35f * Mathf.Abs(x)));      // more points where it is round
    }
}
