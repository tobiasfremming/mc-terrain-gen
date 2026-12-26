using UnityEngine;

// What burning has done to a log or a stick, piece by piece from the thick end to the thin one: how charred, hot and eaten each is and on which side, and how the wood bends for it (BurnShape).
// The item's chain (collisions) follows, and the shader draws the same from the arrays below. No native Unity calls: tested offline.
public sealed class BurnSkin
{
    public const int Most = 8;
    public int n; public readonly float seed; public float slip, half, radius;       // slip: m from here to where the wood's own patterns begin; half: half the length; radius: at first
    public readonly float[] charred = new float[Most], heat = new float[Most], gone = new float[Most], bare = new float[Most]; public readonly Vector3[] side = new Vector3[Most];      // bare: W/m2 that reach it, a few seconds' mean
    // for the shader. rest, now: n + 1 points on the middle line, before and after; w: radius at first / twist, rad. burn: charred, deg C, gone, where the heat comes from now (y). sides: side.xz, where the heat comes from now (x, z)
    public readonly Vector4[] rest = new Vector4[Most + 1], now = new Vector4[Most + 1], burn = new Vector4[Most], sides = new Vector4[Most];
    public Vector3 down; public float sag;                // the item's axes; sag -1 its ends hang .. 1 its middle hangs
    // What the fire measured along the wood (Tell). told: it did. near: heat of each piece as a share of the hottest one's.
    public bool told; public readonly float[] near = new float[Most]; static readonly float[] s_t0 = new float[Most], s_e = new float[Most];
    readonly Quaternion[] _turn = new Quaternion[Most];

    BurnSkin(float s) { seed = s; }
    public static BurnSkin Of(ItemCapsule[] chain, float length, uint itemSeed, int n = Most)
    {
        var k = new BurnSkin(ItemMath.Hash01(itemSeed, 77u)) { n = n, half = 0.5f * length }; float lo = chain[0].a.y, hi = chain[chain.Length - 1].b.y;
        for (int i = 0; i <= n; i++) { float y = Mathf.Lerp(lo, hi, i / (float)n); int c = 0; while (c < chain.Length - 1 && y > chain[c].b.y) c++; var p = chain[c]; float t = Mathf.Clamp01((y - p.a.y) / Mathf.Max(p.b.y - p.a.y, 1e-5f)); Vector3 m = Vector3.Lerp(p.a, p.b, t); float r = Mathf.Lerp(p.ra, p.rb, t); k.rest[i] = new Vector4(m.x, y, m.z, r); k.now[i] = new Vector4(m.x, y, m.z, 0f); k.radius = Mathf.Max(k.radius, r); }
        for (int i = 0; i < Most; i++) { k.heat[i] = 15f; k.near[i] = 1f; k._turn[i] = new Quaternion(0, 0, 0, 1); } k.Bend(); return k;
    }
    public BurnSkin Copy() { var k = new BurnSkin(seed) { n = n, slip = slip, half = half, radius = radius, down = down, sag = sag, _own = _own, _full = _full, told = told }; near.CopyTo(k.near, 0); charred.CopyTo(k.charred, 0); heat.CopyTo(k.heat, 0); gone.CopyTo(k.gone, 0); bare.CopyTo(k.bare, 0); side.CopyTo(k.side, 0); toward.CopyTo(k.toward, 0); rest.CopyTo(k.rest, 0); now.CopyTo(k.now, 0); burn.CopyTo(k.burn, 0); sides.CopyTo(k.sides, 0); _turn.CopyTo(k._turn, 0); return k; }

    static Vector3 V(in Vector4 v) => new Vector3(v.x, v.y, v.z);
    float Along(int i) => 0.5f * (rest[i].y + rest[i + 1].y) + slip; float Rad(int i) => 0.5f * (rest[i].w + rest[i + 1].w);
    public Vector3 Middle(int i) => 0.5f * (V(now[i]) + V(now[i + 1]));
    public Vector3 Way(int i) => V(now[i + 1]) - V(now[i]);
    public float RadiusNow(int i) => Rad(i) * BurnShape.Mean(gone[i]) * (1f - 0.15f * gone[i]);

    // Piece i is now so far. to: the item's axes, towards the heat, length 0..1. The bend keeps the direction it had while it charred (Melek & Keyser: the difference in the rate of pyrolysis, summed up).
    public void Set(int i, float c, float t, float g, Vector3 to)
    {
        c = Mathf.Max(charred[i], Mathf.Clamp01(c)); g = Mathf.Max(gone[i], Mathf.Clamp01(g)); side[i] = Vector3.Lerp(side[i], new Vector3(to.x, 0f, to.z), Mathf.Clamp01(2f * (c - charred[i] + g - gone[i]))); charred[i] = c; gone[i] = g; heat[i] = t;
    }
    // Pieces from .. to - 1 are one piece to the fire, which has measured heats and chars at 1/8, 3/8, 5/8, 7/8 of it. deg: its own heat; eaten: kg gone since the last time; hot: where the heat comes from, the item's axes.
    // Call it for all of them, then Eat.
    public void Tell(int from, int to, Vector4 heats, Vector4 chars, float deg, bool flaming, float eaten, Vector3 hot, Vector3 up)
    {
        float size = 0f; for (int i = from; i < to; i++) { s_t0[i] = At(heats, (i - from + 0.5f) / (to - from)); size += Size(i) * Part(s_t0[i], deg); }
        for (int i = from; i < to; i++)
        {
            float t = s_t0[i], part = Part(t, deg), c = At(chars, (i - from + 0.5f) / (to - from)); s_e[i] = eaten * part / Mathf.Max(size, 1e-9f); toward[i] = Vector3.Lerp(toward[i], Vector3.ClampMagnitude(hot - 0.45f * up, 1f), 0.4f);      // embers glow longest underneath, where wood faces wood
            // wood chars from some 260 deg C on: what stays cooler stays bark, however long the rest burns
            Set(i, Mathf.Min(c, Mathf.Max(Mathf.Clamp01((t - 260f) / 200f), 1.5f * gone[i])), Mathf.Lerp(heat[i], Seen(Mathf.Min(t, deg), flaming), 0.15f), gone[i], hot + (flaming ? 0.3f * up : Vector3.zero));
        }
    }
    // lost: share of all the wood that is gone; it goes where Tell said it burns. top: deg C of the hottest piece.
    public void Eat(float lost, float top)
    {
        told = true; float d = Mathf.Max(0f, lost - Mean(gone, 0, n)), all = 0f; for (int i = 0; i < n; i++) { all += Size(i); near[i] = Mathf.Lerp(near[i], Part(s_t0[i], top), 0.3f); }
        for (int k = 0; k < 3 && d > 1e-6f; k++)
        {
            float s = 0f, took = 0f; for (int i = 0; i < n; i++) if (gone[i] < 0.99f) s += Size(i) * (s_e[i] + 1e-9f); if (s <= 0f) break;
            for (int i = 0; i < n; i++) { if (gone[i] >= 0.99f) continue; float g = Mathf.Min(0.99f - gone[i], d * all * (s_e[i] + 1e-9f) / s); took += Size(i) * g; Set(i, charred[i], heat[i], gone[i] + g, side[i]); } d -= took / all;
        }
    }
    static float Part(float t, float top) => Mathf.Clamp01((t - 15f) / Mathf.Max(top - 15f, 1f));
    static float At(in Vector4 v, float t) { t = Mathf.Clamp(4f * t - 0.5f, 0f, 3f); int j = Mathf.Min(2, (int)t); return Mathf.Lerp(v[j], v[j + 1], t - j); }
    // The same places for pieces from .. to - 1, to hand back to the fire.
    public Vector4 Places(float[] of, int from, int to) { Vector4 v = default; for (int k = 0; k < 4; k++) { float t = Mathf.Clamp((0.125f + 0.25f * k) * (to - from) - 0.5f, 0f, to - from - 1f); int j = Mathf.Min((int)t, to - from - 1), m = Mathf.Min(j + 1, to - from - 1); v[k] = Mathf.Lerp(of[from + j], of[from + m], t - j); } return v; }
    // Char shows its glow under flames as well as in embers. Where the flames lick it a lone log is 700 to 760 deg C: that is to be seen well. Further out, below 600, hardly.
    public static float Seen(float deg, bool flaming) => Mathf.Min(deg + (flaming ? 100f * Mathf.Clamp01((deg - 540f) / 150f) : 170f * Mathf.Clamp01((deg - 370f) / 130f)), 850f);
    // Where nobody measures along it, only the whole piece: its loss, char and heat are dealt out to the eight by what reaches each (bare), so a log burns through where it lies in the embers and stays wood where it sticks out.
    public void Spread(float lost, float black, float deg, bool flaming, Vector3 up)
    {
        told = false; int from = 0, to = n; float most = Flames(flaming);
        float dg = Mathf.Max(0f, lost - Mean(gone, from, to)), dc = Mathf.Max(0f, black - Mean(charred, from, to));
        // twice: what a piece cannot take any more goes to the others
        for (int k = 0; k < 2; k++)
        {
            float all = 0f, sg = 0f, sc = 0f; for (int i = from; i < to; i++) { float w = Size(i), e = Takes(i, most); all += w; if (gone[i] < 0.99f) sg += w * e; if (charred[i] < 1f) sc += w * e; }
            float tg = 0f, tc = 0f; for (int i = from; i < to; i++) { float w = Size(i), e = Takes(i, most), g = gone[i] < 0.99f && sg > 0f ? Mathf.Min(0.99f - gone[i], dg * all * e / sg) : 0f, c = charred[i] < 1f && sc > 0f ? Mathf.Min(1f - charred[i], dc * all * e / sc) : 0f; tg += w * g; tc += w * c; _g[i] = g; _c[i] = c; }
            // what no heat reaches stays bark, whatever the fire says of the whole log
            for (int i = from; i < to; i++) Set(i, Mathf.Min(charred[i] + _c[i], Mathf.Max(charred[i], 1.3f * Reached(i) + 1.5f * gone[i])), heat[i], gone[i] + _g[i], toward[i] + (flaming ? 0.3f * up : Vector3.zero)); dg -= tg / all; dc -= tc / all;
        }
        float seen = Seen(deg, flaming); for (int i = from; i < to; i++) heat[i] = Mathf.Lerp(heat[i], 15f + (seen - 15f) * Mathf.Lerp(0.25f, 1f, Reached(i)), 0.15f);
    }
    // 0: no heat of the fire's comes to piece i .. 1: it lies in the flames or on the embers.
    public float Reached(int i) => 1f - Mathf.Exp(-(bare[i] + _own) / _full); float _own, _full = 11e3f;      // its own flames; what counts as full: less for a log that burns alone
    // How hot piece i is to the others, when the whole is deg C.
    public float Gives(int i, float deg) => told ? 15f + (deg - 15f) * near[i] : deg * Mathf.Lerp(0.6f, 1f, Reached(i));
    // What the wood a .. b (radius r, deg C) sends to piece i, added to all and sum. p: the piece's middle; world space. Near things and things below count most.
    public void Warm(int i, Vector3 p, Vector3 a, Vector3 b, float r, float deg, ref float all, ref Vector3 sum)
    {
        float h = Mathf.Clamp01((deg - 330f) / 400f); if (h <= 0f) return; Vector3 d = b - a, v = a + d * Mathf.Clamp01(Vector3.Dot(p - a, d) / Mathf.Max(d.sqrMagnitude, 1e-8f)) - p; float l = v.magnitude, gap = Mathf.Max(0f, l - RadiusNow(i) - r); if (gap > 0.3f || l < 1e-4f) return;
        float e = 4e3f * h * Mathf.Exp(-gap / 0.07f) * Mathf.Clamp(0.6f - 1.2f * v.y / (l + 0.02f), 0.3f, 1.4f); all += e; sum += v * (e / l);
    }
    // That is all that reaches it. back: from world space to the item's axes.
    public void Warmed(int i, float all, Vector3 sum, Quaternion back) { bare[i] = Mathf.Lerp(bare[i], all, 0.4f); toward[i] = Vector3.Lerp(toward[i], back * sum / (all + 800f), 0.4f); }
    public readonly Vector3[] toward = new Vector3[Most]; static readonly float[] _g = new float[Most], _c = new float[Most];      // toward: the item's axes, where the heat comes from now
    // Its own flames count too, most where no other fire is near. Returns the most that reaches a piece.
    float Flames(bool own) { float most = 1000f; for (int i = 0; i < n; i++) most = Mathf.Max(most, bare[i]); _own = own ? 2500f : 0f; _full = Mathf.Clamp(most / 1.5f, 2500f, 11e3f); return most; }
    // For wood that burns piece by piece: what piece i shows of its own deg C. Call Alight first.
    public void Alight(bool flaming) => Flames(flaming);
    public float Shows(int i, float deg, bool flaming) => 15f + ((flaming ? Seen(deg, true) : deg) - 15f) * Mathf.Lerp(0.55f, 1f, Reached(i));
    float Takes(int i, float most) => 0.2f + 0.8f * bare[i] / most;
    float Size(int i) { float r = Rad(i); return r * r; }
    float Mean(float[] of, int from, int to) { float s = 0f, all = 0f; for (int i = from; i < to; i++) { float w = Size(i); all += w; s += w * of[i]; } return s / all; }
    // Share of the wood that was in these pieces at first.
    public float Share(int from, int to) { float s = 0f, all = 0f; for (int i = 0; i < n; i++) { float w = Size(i); all += w; if (i >= from && i < to) s += w; } return s / all; }

    static readonly Vector3[] s_p = new Vector3[Most + 1]; static readonly float[] s_t = new float[Most + 1]; static readonly Quaternion[] s_q = new Quaternion[Most];      // main thread
    // The new middle line from all of that, laid over the last one as well as it goes: what has burnt least hardly moves, and nothing ever jumps.
    public void Bend()
    {
        float total = 0f; for (int i = 0; i < n; i++) total += Curve(i).magnitude * Length(i); float k = total > MostBow ? MostBow / total : 1f;
        Quaternion q = new Quaternion(0, 0, 0, 1); Vector3 p = V(rest[0]), was = Vector3.zero, is_ = Vector3.zero; Vector4 turned = Vector4.zero; float all = 0f, twist = 0f, off = 0f; s_p[0] = p; s_t[0] = 0f;
        for (int i = 0; i < n; i++)
        {
            float l = Length(i); Vector3 c = Curve(i) * k; Quaternion h = Rot(new Vector3(c.z, 0f, -c.x) * (0.5f * l)); q = ItemMath.Unit(q * h); s_q[i] = q; Vector3 a = p; p += q * (V(rest[i + 1]) - V(rest[i])) * (1f - 0.05f * charred[i]); q = ItemMath.Unit(q * h);      // y turns towards c
            twist += BurnShape.Twist(charred[i], Rad(i), Along(i), seed) * l; s_p[i + 1] = p; s_t[i + 1] = twist; float w = 1f - Mathf.Clamp01(1.5f * charred[i]); w = 0.02f + w * w; all += w; was += w * Middle(i); is_ += w * 0.5f * (a + p); off += w * 0.5f * (now[i].w + now[i + 1].w - s_t[i] - twist);
            Quaternion b = _turn[i] * new Quaternion(-s_q[i].x, -s_q[i].y, -s_q[i].z, s_q[i].w); var v4 = new Vector4(b.x, b.y, b.z, b.w); turned += (Vector4.Dot(v4, turned) < 0f ? -w : w) * v4;
        }
        Quaternion back = ItemMath.Unit(new Quaternion(turned.x, turned.y, turned.z, turned.w)); is_ /= all; was /= all; off /= all;
        for (int i = 0; i <= n; i++) { Vector3 v = was + back * (s_p[i] - is_); now[i] = new Vector4(v.x, v.y, v.z, s_t[i] + off); } for (int i = 0; i < n; i++) _turn[i] = ItemMath.Unit(back * s_q[i]);
        for (int i = 0; i < Most; i++) { int j = Mathf.Min(i, n - 1); burn[i] = new Vector4(charred[j], heat[j], gone[j], toward[j].y); sides[i] = new Vector4(side[j].x, side[j].z, toward[j].x, toward[j].z); } for (int i = n + 1; i <= Most; i++) { rest[i] = rest[n]; now[i] = now[n]; }
    }
    float Length(int i) => rest[i + 1].y - rest[i].y;
    // The skin is charred within a minute, but the bend goes on: the heart that kept it straight gets thinner. In a stick of 0.5 to 0.9 m that comes to some 5 to 15 % of its length, in a log to little.
    Vector3 Curve(int i) { float r = Rad(i) * Mathf.Sqrt(1f - 0.75f * gone[i]); Vector3 c = BurnShape.Bend(charred[i], side[i], r, Along(i), seed) * (Mathf.Max(3f - 4f * BurnShape.Supple(Rad(i)), 0.5f) * (0.5f + 2f * gone[i])) - down * (sag * BurnShape.Sag(gone[i])); c.y = 0f; return c; }      // its middle hangs: the ends turn up
    const float MostBow = 1.5f;        // rad in one stick: a bow of about a sixth of its length; rolled up it would no longer lie in a heap
    static Quaternion Rot(Vector3 v) { float a = v.magnitude; return a < 1e-7f ? new Quaternion(0, 0, 0, 1) : ItemMath.Turn(v / a, a * Mathf.Rad2Deg); }

    // Keeps the points from .. to only. Everything that is left stays exactly where it was; the item's middle moves by `shift` along Y.
    public void Keep(int from, int to, float newHalf, float shift)
    {
        n = to - from;
        for (int i = 0; i <= n; i++) { rest[i] = rest[i + from]; rest[i].y -= shift; now[i] = now[i + from]; now[i].y -= shift; } for (int i = 0; i < n; i++) { charred[i] = charred[i + from]; heat[i] = heat[i + from]; gone[i] = gone[i + from]; bare[i] = bare[i + from]; near[i] = near[i + from]; side[i] = side[i + from]; toward[i] = toward[i + from]; _turn[i] = _turn[i + from]; }
        slip += shift; half = newHalf; Bend();
    }
    // The weakest place between two pieces, at least two from either end; 0: none that would break. Short ends burn up as they are: a heap must not fall into dozens of bits.
    public int Weakest(out float left) { int at = 0; left = 1f; if (half < 0.2f) return 0; for (int i = 2; i <= n - 2; i++) { float g = 0.5f * (gone[i - 1] + gone[i]); if (1f - g < left) { left = 1f - g; at = i; } } return left < 1f - BurnShape.Through ? at : 0; }
}
