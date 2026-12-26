using System;
using UnityEngine;

// Waves that come in on a beach. The big waves (GemsWaves) know nothing of the shore; here a second set of long waves runs towards it: for every place in the sea it is worked out how many
// seconds a wave from there still needs to the shore (a wave in shallow water runs at sqrt(g x depth), so crests turn until they lie along the beach and crowd together). From that alone comes
// where each crest is now. In shallow water it grows, its front steepens, it breaks to a white step, and at the shore it runs up the sand as a thin sheet and slides back.
// Plain maths. GPU mirror: Shaders/Water/Gems/GemsShore.hlsl (keep Surf in step).
public sealed class GemsShore
{
    public const float Far = 20f, Inland = 8f;   // s, m: further away than this from the shore there is nothing
    const float kLeast = 0.12f;                  // m: no water runs slower than at this depth

    readonly int _n; readonly float _cell; readonly Vector2 _corner; readonly Vector2[] _map;
    public Vector2[] Map => _map;                // x: seconds to the shore; on land, below 0: metres from it. y: 0..1 how much of a beach the shore there is (not a cliff)

    // ground: heights (m) of n x n cells, the first one's corner at `corner`. sea: which cells the sea covers. runs: how fast the water there runs by itself (m/s), null = nowhere.
    public GemsShore(float[] ground, bool[] sea, float level, int n, float cell, Vector2 corner, float[] runs = null)
    {
        _n = n; _cell = cell; _corner = corner; _map = new Vector2[n * n]; var t = new float[n * n]; var beach = new float[n * n]; var set = new bool[n * n];
        for (int q = 0; q < t.Length; q++) t[q] = sea[q] ? Far : Inland;
        for (int z = 3; z < n - 3; z++)
            for (int x = 3; x < n - 3; x++)
            {
                int q = z * n + x; float g = ground[q] - level, near = 9f;
                for (int k = 0; k < 4; k++) { int o = q + (k == 0 ? 1 : k == 1 ? -1 : k == 2 ? n : -n); if (sea[o] == sea[q]) continue; float h = ground[o] - level; near = Mathf.Min(near, Mathf.Clamp01(g / (Mathf.Abs(g - h) < 1e-4f ? 1e-4f : g - h))); }
                if (near > 1f) continue;
                float sx = ground[q + 3] - ground[q - 3], sz = ground[q + 3 * n] - ground[q - 3 * n], steep = Mathf.Sqrt(sx * sx + sz * sz) / (6f * cell); set[q] = true; t[q] = near * cell / Speed(sea[q], g); beach[q] = 1f - Smooth((steep - 0.3f) / 0.4f);
            }
        for (int turn = 0; turn < 8; turn++)     // the shortest way there, swept over the map from each corner
        {
            bool right = (turn & 1) == 0, up = (turn & 2) == 0;
            for (int j = 1; j < n - 1; j++)
                for (int i = 1; i < n - 1; i++)
                {
                    int x = right ? i : n - 1 - i, z = up ? j : n - 1 - j, q = z * n + x; if (set[q]) continue; bool s = sea[q];
                    int a = sea[q - 1] == s && (sea[q + 1] != s || t[q - 1] < t[q + 1]) ? q - 1 : q + 1, b = sea[q - n] == s && (sea[q + n] != s || t[q - n] < t[q + n]) ? q - n : q + n; float ta = sea[a] == s ? t[a] : 1e6f, tb = sea[b] == s ? t[b] : 1e6f, lo = Mathf.Min(ta, tb); if (lo >= t[q]) continue;
                    float step = cell / Speed(s, ground[q] - level), d = ta - tb, now = Mathf.Abs(d) >= step ? lo + step : 0.5f * (ta + tb + Mathf.Sqrt(2f * step * step - d * d)); if (now >= t[q]) continue;
                    t[q] = now; beach[q] = Mathf.Abs(d) >= step ? beach[ta < tb ? a : b] : 0.5f * (beach[a] + beach[b]);
                }
        }
        if (runs != null) for (int q = 0; q < t.Length; q++) beach[q] *= 1f - 0.8f * Step(0.12f, 0.5f, runs[q]);   // a stream that comes out holds the waves up: its mouth is no beach
        for (int k = 0; k < 2; k++) { Blur(beach, 1); Blur(beach, n); }
        for (int q = 0; q < t.Length; q++) _map[q] = new Vector2(sea[q] ? t[q] : -t[q], beach[q] * (sea[q] ? 1f : 1f - Smooth(t[q] / Inland * 2f - 1f)));
    }
    static float Speed(bool sea, float ground) => sea ? Mathf.Sqrt(GemsWaves.Gravity * Mathf.Max(-ground, kLeast)) : 1f;
    void Blur(float[] v, int step)
    {
        const int r = 4; var was = (float[])v.Clone(); int edge = r * step;
        for (int q = edge; q < v.Length - edge; q++) { float sum = 0f; for (int k = -r; k <= r; k++) sum += was[q + k * step]; v[q] = sum / (2 * r + 1); }
    }
    static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }
    static float Step(float a, float b, float x) => Smooth((x - a) / (b - a));

    public Vector2 At(Vector2 p)
    {
        float x = Mathf.Clamp((p.x - _corner.x) / _cell - 0.5f, 0f, _n - 1.001f), z = Mathf.Clamp((p.y - _corner.y) / _cell - 0.5f, 0f, _n - 1.001f); int i = (int)x, j = (int)z, q = j * _n + i;
        return Vector2.Lerp(Vector2.Lerp(_map[q], _map[q + 1], x - i), Vector2.Lerp(_map[q + _n], _map[q + _n + 1], x - i), z - j);
    }

    // ---- as in GemsShore.hlsl
    static float Frac(float x) => x - Mathf.Floor(x);
    static float Hash(float x, float y) { float a = Frac(x * 0.1031f), b = Frac(y * 0.1031f), c = a, d = a * (b + 33.33f) + b * (c + 33.33f) + c * (a + 33.33f); a += d; b += d; c += d; return Frac((a + b) * c); }
    public static float Noise(Vector2 p)
    {
        float i = Mathf.Floor(p.x), j = Mathf.Floor(p.y), x = p.x - i, y = p.y - j; x = x * x * (3f - 2f * x); y = y * y * (3f - 2f * y);
        return Mathf.Lerp(Mathf.Lerp(Hash(i, j), Hash(i + 1f, j), x), Mathf.Lerp(Hash(i, j + 1f), Hash(i + 1f, j + 1f), x), y);
    }
    // How much of the big waves is left where these take over.
    public static float Hush(Vector2 shore, float deep) => 1f - 0.9f * shore.y * Step(1.6f, 0.2f, deep);

    // How far (m) the water stands over its still level at p, deep: metres of still water there, below 0 on land. shore: the map there. look: x height of the waves at sea (m), y waves a second, z how many have come.
    // white: 0..1 foam that is being made there.
    public static float Surf(Vector2 p, float deep, Vector2 shore, Vector3 look, out float white)
    {
        white = 0f; float there = shore.y * Step(13f, 8f, shore.x); if (there <= 0.001f || look.x <= 0f || deep < -1f) return 0f;
        float u = look.z + Mathf.Max(shore.x, 0f) * look.y + 0.9f * Noise(p * 0.03f), wave = Mathf.Floor(u), w = u - wave, big = 0.45f + 0.75f * Noise(new Vector2(p.x * 0.07f + wave * 5.3f, p.y * 0.07f + wave * 9.1f)), h = Mathf.Max(deep, 0f);
        float free = look.x * big * Mathf.Pow(3f / Mathf.Clamp(h, 0.3f, 3f), 0.25f), most = 0.55f * h, high = Mathf.Min(free, most), broken = Step(0.7f, 1.3f, free / Mathf.Max(most, 0.01f)), front = Mathf.Lerp(0.42f, 0.10f, broken);
        float s = w < front ? Smooth(w / front) : Mathf.Pow(1f - (w - front) / (1f - front), Mathf.Lerp(1.6f, 2.6f, broken));
        float q = Mathf.Pow(Mathf.Clamp01(w / 0.88f), 0.65f), run = 4f * q * (1f - q), film = Mathf.Max(run, 0.6f * Step(0f, 0.2f, run)), top = Mathf.Min(1.6f * look.x * big, 0.5f), line = top * run, sheet = 0.30f * top, land = Mathf.Max(-deep, 0f), rise;
        if (deep >= 0f) { rise = high * s + sheet * film * Mathf.Exp(-h / 0.12f); white = broken * Step(0f, 0.6f * front, w) * Step(front + 0.20f, front, w); }
        else { rise = line > land ? land + sheet * film * Mathf.Sqrt(1f - land / Mathf.Max(line, 1e-4f)) : line - 0.02f;   // sliding back it stays a sheet: its edge draws back, it does not thin out all over
            float in_ = (line - land) / Mathf.Max(top, 1e-3f); white = line >= land ? Mathf.Max(0.8f * Step(0.45f, 0.1f, in_) * Step(0.55f, 0.3f, w), 0.45f * Step(0.22f, 0.03f, in_) * Step(0.88f, 0.7f, w)) : 0f; }
        white *= there; return rise * there - (deep < 0f ? (1f - there) * 0.1f : 0f);
    }
}
