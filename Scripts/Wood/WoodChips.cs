using System;
using UnityEngine;

// Splinters, bark strips and twigs that fly off a break and lie on the ground for a while. A fixed number, oldest reused. They touch nothing but the ground.
public sealed class WoodChips
{
    public const int Strips = 40, Splinters = 240, Twigs = 40, Green = Splinters + 3 * Twigs, Brown = Green + 200, Needles = Brown + 130, Lumps = Needles + 90, Powder = Lumps + 200, Count = Powder + 260;   // long strips of bark, splinters; twigs of oak, of pine, bare; from Green on single leaves: green, brown, needles; lumps of snow, puffs of its powder
    public readonly ShrubSegFrame[] poses = new ShrubSegFrame[Count];   // world space
    public readonly Vector4[] shown = new Vector4[Count];               // w 0: drawn, 2: not
    public int moving; public bool changed = true;
    readonly Vector3[] _at = new Vector3[Count], _speed = new Vector3[Count], _spin = new Vector3[Count]; readonly Quaternion[] _turn = new Quaternion[Count]; readonly float[] _left = new float[Count], _size = new float[Count]; readonly bool[] _lies = new bool[Count];
    int _strip, _chip, _twig, _leaf; uint _n = 1;

    public WoodChips() { for (int i = 0; i < Count; i++) { shown[i] = new Vector4(0f, 0f, 0f, 2f); poses[i].q0 = poses[i].q1 = new Vector4(0f, 0f, 0f, 1f); _turn[i] = new Quaternion(0f, 0f, 0f, 1f); } }

    public void Clear() { for (int i = 0; i < Count; i++) shown[i].w = 2f; changed = true; }

    float R() => WoodMath.Hash01(_n++, 3u);
    Vector3 Any() { Vector3 v; do v = new Vector3(R() * 2f - 1f, R() * 2f - 1f, R() * 2f - 1f); while (v.sqrMagnitude > 1f); return v; }

    public void Throw(Vector3 at, Vector3 speed, float spread, bool strip)
    {
        int i = strip ? _strip = (_strip + 1) % Strips : Strips + (_chip = (_chip + 1) % (Splinters - Strips)); Put(i, at, speed, spread, strip);
    }
    // A twig off a crown, sailing down.
    public void Twig(in WoodTwig t, Vector3 wind) => Put(Splinters + (t.bare ? 2 * Twigs : t.needles ? Twigs : 0) + (_twig = (_twig + 1) % Twigs), t.point, wind * 0.25f, 0.8f, true);
    // Leaves shaken loose, a few dozen at a time at most.
    public void Leaves(WoodLeaves l)
    {
        int first = l.brown ? l.needles ? Needles : Brown : l.needles ? Needles : Green, last = first == Green ? Brown : first == Brown ? Needles : Lumps;
        for (int k = Mathf.Min(l.count, 12); k > 0; k--) { int i = first + (_leaf = (_leaf + 1) % 9973) % (last - first); Put(i, l.point + Any() * l.spread, l.speed * 0.3f, 1f, true); _left[i] = 100f + 60f * R(); }
    }
    // Snow off a limb: lumps fall straight, powder hangs in the air and drifts off.
    int _lump, _puff; float _more = kMost; const float kMost = 90f, kRate = 120f;     // no more than that at once, and a second: snow off many limbs shows as fewer pieces
    public void Snow(WoodSnow s)
    {
        float n = 0.4f + s.kg * (1.2f + 1.2f * s.wet), m = 0.6f + s.kg * (1.6f - s.wet); int a = Mathf.Min((int)(n + R()), 5), b = Mathf.Min((int)(m + R()), 4); a = Mathf.Min(a, (int)_more); _more -= a; b = Mathf.Min(b, (int)_more); _more -= b;
        for (int k = 0; k < a; k++) { int i = Lumps + (_lump = (_lump + 1) % (Powder - Lumps)); Put(i, s.point + Any() * s.spread, s.speed, 0.5f, true); _left[i] = 9f + 8f * R(); }
        for (int k = 0; k < b; k++) { int i = Powder + (_puff = (_puff + 1) % (Count - Powder)); Put(i, s.point + Any() * s.spread, s.speed + Vector3.down * 0.8f, 0.5f, true); _spin[i] *= 0.12f; _left[i] = 5f + 3f * R(); }
    }
    // The ground there is another now: what lies in b falls, or is lifted.
    public void Moved(Bounds b) { b.Expand(0.2f); for (int i = 0; i < Count; i++) if (_lies[i] && shown[i].w < 1f && b.Contains(_at[i])) { _lies[i] = false; _speed[i] = Vector3.zero; } }
    void Put(int i, Vector3 at, Vector3 speed, float spread, bool strip)
    {
        _at[i] = at; _speed[i] = speed + Any() * spread; _spin[i] = Any() * (strip ? 7f : 22f); _turn[i] = WoodMath.FromRotVec(Any() * 3f); _left[i] = 25f + 20f * R(); _lies[i] = false; shown[i].w = 0f; changed = true;
    }

    // What a break throws: more from thick, dry wood.
    public void Burst(in WoodEvent e)
    {
        if (e.blast != Vector3.zero) { Vector3 along = Vector3.Cross(Vector3.up, e.blast); for (int i = 0; i < 40; i++) { Vector3 a = Any(); Throw(e.point + along * (a.x * e.radius) + Vector3.up * (a.y * e.radius), -0.9f * e.blast + 0.6f * Vector3.up + 0.9f * along * a.x, 3f + 5f * Mathf.Abs(a.z), false); } return; }   // splinters and bark off the side of the charge
        int n = Mathf.Clamp((int)(e.radius * (e.green ? 60f : 130f)) + 2, 2, 40); if (e.kind == WoodEventKind.Crack) n = (n + 3) / 4; for (int i = 0; i < n; i++) Throw(e.point + Any() * e.radius, Vector3.up * 0.8f, 1.2f + 6f * Mathf.Min(e.radius, 0.4f), false);
    }

    // Lightning: strips of bark all the way up, away from the trunk.
    public void Lightning(WoodTree t)
    {
        for (int k = t.shape.count; k < t.count; k++) for (int j = 0; j < 9; j++)
        {
            int i = R() < 0.5f ? k : t.twin[k]; float w = R() * 6.28f; Vector3 way = new Vector3(Mathf.Cos(w), 0f, Mathf.Sin(w)), p = t.ShownAt(i, R()) + way * t.rods[i].radius; Throw(p, way * (5f + 9f * R()) + Vector3.up * (2f * R()), 1.5f, j < 4);
        }
    }

    public void Step(float dt, Func<float, float, float> ground, Func<Vector3, Vector3> wind)
    {
        moving = 0; _more = Mathf.Min(kMost, _more + kRate * dt);
        for (int i = 0; i < Count; i++)
        {
            if (shown[i].w > 1f) continue; _left[i] -= dt; if (_left[i] < 0f || i >= Powder && _lies[i]) { shown[i].w = 2f; changed = true; continue; } if (_lies[i]) continue; moving++;
            Vector3 v = _speed[i], air = wind(_at[i]) - v; float drag = (i < Strips ? 0.35f : i < Splinters ? 0.12f : i < Green ? 0.22f : i < Needles ? 5f : i < Lumps ? 2f : i < Powder ? 0.06f : 4f) * air.magnitude; if (i >= Green && i < Lumps) { float w = _left[i] * (3f + i % 7 * 0.4f); air += new Vector3(Mathf.Sin(w), 0.3f * Mathf.Sin(2f * w), Mathf.Cos(w * 0.83f)) * 0.9f; }   /* a leaf sails to and fro */ v += (new Vector3(0f, -9.81f, 0f) + air * Mathf.Min(drag, 0.5f / dt)) * dt; Vector3 p = _at[i] + v * dt; float y = ground(p.x, p.z) + 0.015f;
            _turn[i] = WoodMath.Unit(WoodMath.FromRotVec(_spin[i] * dt) * _turn[i]);
            if (p.y < y)
            {
                p.y = y; if (v.magnitude < 0.8f || v.y > -0.8f) { _lies[i] = true; Vector3 a = _turn[i] * Vector3.up; a.y = 0f; a = a.sqrMagnitude > 1e-4f ? a.normalized : Vector3.right; const float e = 0.3f; a.y = (ground(p.x + a.x * e, p.z + a.z * e) - ground(p.x, p.z)) / e; a = a.normalized; Vector3 ax = Vector3.Cross(Vector3.up, a); _turn[i] = WoodMath.FromRotVec(ax.normalized * Mathf.Acos(Mathf.Clamp(a.y, -1f, 1f))); }   // flat on the ground
                v = new Vector3(v.x * 0.45f, -0.25f * v.y, v.z * 0.45f); _spin[i] *= 0.4f;
            }
            _at[i] = p; _speed[i] = v; ref ShrubSegFrame f = ref poses[i]; f.q0Prev = f.q0; f.q1Prev = f.q1; f.pivotPrev = f.pivot; f.q0 = f.q1 = new Vector4(_turn[i].x, _turn[i].y, _turn[i].z, _turn[i].w); f.pivot = p;
        }
    }

    // Lumps: rough stones of snow; a puff: a few dozen grains, far apart.
    static void Snows(WoodSkin m)
    {
        for (int i = Lumps; i < Count; i++)
        {
            float R(uint q) => WoodMath.Hash01((uint)i, 900u + q); bool lump = i < Powder; int many = lump ? 1 : 40;
            for (int k = 0; k < many; k++)
            {
                uint u = (uint)k * 9u; float r = lump ? Mathf.Lerp(0.03f, 0.15f, R(0u) * R(1u)) : Mathf.Lerp(0.007f, 0.035f, R(u + 2u) * R(u + 2u) * R(u + 2u)); Vector3 mid = lump ? Vector3.zero : new Vector3(R(u + 3u) + R(u + 4u) - 1f, R(u + 5u) + R(u + 6u) - 1f, R(u + 7u) + R(u + 8u) - 1f) * 0.42f; int f = m.points; Color c = Dark(new Color(0.86f, 0.88f, 0.90f), 0.95f + 0.1f * R(u + 1u));
                if (!lump) { float w = 6.28f * R(u + 9u); Vector3 x = new Vector3(Mathf.Cos(w), 0.4f, Mathf.Sin(w)), y = Vector3.Cross(x, Vector3.up).normalized + Vector3.up * 0.7f; m.Point(mid + x * r, Vector3.up, i, 0f, c); m.Point(mid + (y - 0.5f * x) * r, Vector3.up, i, 0f, c); m.Point(mid - (y + 0.5f * x) * r, Vector3.up, i, 0f, c); m.Tri(f, f + 1, f + 2); continue; }
                for (int a = 0; a < 6; a++) { Vector3 d = a == 0 ? Vector3.up : a == 1 ? Vector3.down : a == 2 ? Vector3.right : a == 3 ? Vector3.forward : a == 4 ? Vector3.left : Vector3.back; m.Point(mid + d * (r * Mathf.Lerp(0.7f, 1.2f, WoodMath.Hash01((uint)(i * 40 + k), 950u + (uint)a))), d, i, 0f, c); }
                for (int a = 0; a < 4; a++) { int x = f + 2 + a, y = f + 2 + (a + 1) % 4; m.Tri(f, y, x); m.Tri(f + 1, x, y); }
            }
        }
    }

    // One mesh for all: slab i rides on frame i.
    public static void Build(WoodSkin m, in WoodKind k)
    {
        m.Clear();
        for (int i = 0; i < Splinters; i++)
        {
            float R(uint q) => WoodMath.Hash01((uint)i, 700u + q); bool strip = i < Strips; float L = strip ? Mathf.Lerp(0.35f, 1.5f, R(0u)) : Mathf.Lerp(0.03f, 0.16f, R(0u) * R(1u)), W = strip ? Mathf.Lerp(0.03f, 0.09f, R(2u)) : L * Mathf.Lerp(0.12f, 0.35f, R(2u)), H = strip ? 0.008f : W * 0.35f; int rows = strip ? 6 : 1; float curl = strip ? (R(3u) - 0.5f) * 0.5f : 0f;
            Color inner = Color.Lerp(k.wood, k.heart, 0.4f * R(4u)), outer = strip || R(5u) < 0.3f ? k.bark : inner;
            for (int s = 0; s < 2; s++)
            {
                int first = m.points; for (int j = 0; j <= rows; j++) { float u = j / (float)rows * 2f - 1f, w = W * (1f - 0.75f * u * u * (0.6f + 0.4f * R(6u))); var c = new Vector3(0f, u * L * 0.5f, curl * L * u * u + (s == 0 ? H : -H) * 0.5f); for (int q = -1; q <= 1; q += 2) m.Point(c + Vector3.right * (q * w * 0.5f), s == 0 ? Vector3.forward : Vector3.back, i, 0f, s == 0 ? outer : inner); }
                for (int j = 0; j < rows; j++) { int a = first + 2 * j; m.Quad(a, a + 1, a + 3, a + 2); }
            }
        }
        for (int i = Splinters; i < Green; i++) Twig(m, i, i >= Splinters + Twigs && i < Splinters + 2 * Twigs, i >= Splinters + 2 * Twigs);
        Snows(m); for (int i = Green; i < Lumps; i++)
        {
            float R(uint q) => WoodMath.Hash01((uint)i, 800u + q); bool pine = i >= Needles; Color c = i < Brown ? new Color(0.11f, 0.18f, 0.04f) : pine ? new Color(0.10f, 0.10f, 0.035f) : new Color(0.16f, 0.085f, 0.035f); c = Dark(c, 0.7f + 0.6f * R(0u)); float L = pine ? 0.07f : 0.08f + 0.05f * R(1u), w = pine ? 0.004f : 0.32f * L, up = pine ? 0f : (0.1f + 0.35f * R(2u)) * L; int f = m.points;
            // y along it; two halves folded up from the rib
            m.Point(new Vector3(0f, -0.5f * L, 0f), Vector3.forward, i, 0f, c); m.Point(new Vector3(w, 0f, up), Vector3.forward, i, 0f, c); m.Point(new Vector3(0f, 0.5f * L, 0.5f * up), Vector3.forward, i, 0f, c); m.Point(new Vector3(-w, 0f, up), Vector3.forward, i, 0f, c); m.Quad(f, f + 1, f + 2, f + 3);
        }
    }

    static Color Dark(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);

    // A crooked little stick along y with a few shoots and its leaves, or tufts of needles.
    static void Twig(WoodSkin m, int i, bool needles, bool bare)
    {
        uint n = 0; float R() => WoodMath.Hash01((uint)i, 900u + n++); Vector3 Any() => new Vector3(R() - 0.5f, R() - 0.5f, R() - 0.5f) * 2f; Color bark = needles ? new Color(0.34f, 0.22f, 0.15f) : new Color(0.27f, 0.23f, 0.18f), green = needles ? new Color(0.06f, 0.12f, 0.045f) : new Color(0.11f, 0.18f, 0.04f);
        float L = Mathf.Lerp(0.25f, 0.6f, R()), r = Mathf.Lerp(0.003f, 0.006f, R()); Vector3 p = Vector3.up * (-0.5f * L), d = Vector3.up;
        for (int k = 0; k < 4; k++)
        {
            Vector3 q = p + d * (L * 0.25f); Stick(p, q, r * (1f - 0.2f * k), r * (0.8f - 0.2f * k)); p = q; Vector3 to = (d + Any() * 0.7f).normalized; float l = L * Mathf.Lerp(0.15f, 0.35f, R()); if (k > 0) { Stick(p, p + to * l, r * 0.5f, r * 0.25f); Green(p + to * l, to); } d = (d + Any() * 0.22f).normalized;
        }
        Green(p, d);
        void Stick(Vector3 a, Vector3 b, float ra, float rb)
        {
            Vector3 y = (b - a).normalized, x = WoodMath.Side(y), z = Vector3.Cross(x, y); int f = m.points;
            for (int c = 0; c <= 4; c++) { float w = c * 0.5f * Mathf.PI; Vector3 o = x * Mathf.Cos(w) + z * Mathf.Sin(w); m.Point(a + o * ra, o, i, 0f, bark); m.Point(b + o * rb, o, i, 0f, bark); } for (int c = 0; c < 4; c++) m.Quad(f + 2 * c, f + 2 * c + 1, f + 2 * c + 3, f + 2 * c + 2);
        }
        void Green(Vector3 at, Vector3 way)
        {
            if (!bare) for (int k = needles ? 9 : 3; k > 0; k--)
            {
                Vector3 y = (way * 0.6f + Any()).normalized, x = Vector3.Cross(y, Any()).normalized; float l = needles ? 0.06f + 0.03f * R() : 0.07f + 0.05f * R(), w = needles ? 0.0025f : 0.28f * l; Color c = green * (0.8f + 0.5f * R()); Vector3 nn = Vector3.Cross(x, y), o = at - y * (needles ? 0.03f * R() : 0f); int f = m.points;
                m.Point(o, nn, i, 0f, c); m.Point(o + y * (0.55f * l) + x * w, nn, i, 0f, c); m.Point(o + y * l, nn, i, 0f, c); m.Point(o + y * (0.55f * l) - x * w, nn, i, 0f, c); m.Quad(f, f + 1, f + 2, f + 3);
            }
        }
    }
}
