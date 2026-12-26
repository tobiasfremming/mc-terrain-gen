using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Water in the air, and air in the water: drops, torn clumps of white water, mist, and bubbles below the surface (GemsSplash.shader).
// Each is written once, when it is thrown; the shader works out its flight from there. So thousands cost nothing here, only new ones do.
// Drops that come down again are remembered (Landed): the water they fall on makes rings and foam.
public sealed class GemsSplash
{
    public enum Kind { Drop, Clump, Mist, Bubble }
    const int kMost = 16384;
    struct Bit { public Vector4 at, go, how; }   // place and birth (s); speed and life (s); size (m), kind, chance 0..1, height of the water it falls back on

    readonly Bit[] _bits = new Bit[kMost]; int _next, _fresh, _live; float _last = -1f, _now; readonly System.Random _r = new System.Random(11);
    readonly GraphicsBuffer _buffer; readonly Material _mat; readonly Mesh _mesh; readonly GameObject _go;
    readonly List<(float when, Vector4 what)> _falling = new List<(float, Vector4)>();
    static readonly int kBits = Shader.PropertyToID("_GemsBits"), kNow = Shader.PropertyToID("_GemsNow");

    public float R(float a, float b) => a + (b - a) * (float)_r.NextDouble();
    static Vector3 Flat(float turn) => new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn));

    public GemsSplash(Shader shader, Transform under)
    {
        _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, kMost, 48);
        for (int i = 0; i < kMost; i++) _bits[i].at.w = -1000f; _buffer.SetData(_bits);
        _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave }; _mat.SetBuffer(kBits, _buffer);
        var v = new Vector3[kMost * 4]; var t = new int[kMost * 6];
        for (int i = 0, k = 0; i < kMost; i++)
        {
            for (int j = 0; j < 4; j++) v[i * 4 + j] = new Vector3(j % 2 * 2 - 1, j / 2 * 2 - 1, i);
            t[k++] = i * 4; t[k++] = i * 4 + 2; t[k++] = i * 4 + 1; t[k++] = i * 4 + 1; t[k++] = i * 4 + 2; t[k++] = i * 4 + 3;
        }
        _mesh = new Mesh { name = "Gems splash", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave, vertices = v, triangles = t, bounds = new Bounds(Vector3.zero, Vector3.one * 1000f) };
        _mesh.subMeshCount = 2; Range(0, 0, 0); Range(1, 0, 0);
        _go = new GameObject("Splash") { layer = GemsWater.WaterLayer, hideFlags = HideFlags.DontSave }; _go.transform.SetParent(under, false);
        _go.AddComponent<MeshFilter>().sharedMesh = _mesh; var r = _go.AddComponent<MeshRenderer>(); r.sharedMaterials = new[] { _mat, _mat }; r.shadowCastingMode = ShadowCastingMode.Off; r.lightProbeUsage = LightProbeUsage.Off; _go.SetActive(false);
    }

    public void Throw(Kind kind, Vector3 at, Vector3 v, float size, float life, float level, float when)
    {
        // what is thrown up comes down again: it lasts until it is back in the water, and never takes the place of one still in the air
        float lands = kind == Kind.Drop || kind == Kind.Clump ? Lands(kind, at.y, v.y, level - 0.5f * size) : 0f; life = Mathf.Max(life, lands * 1.2f);
        for (int tries = 0; ; tries++) { ref var old = ref _bits[_next]; if (old.at.w + old.go.w < _now) break; if (tries == 12) return; Onwards(); }
        _bits[_next] = new Bit { at = new Vector4(at.x, at.y, at.z, when), go = new Vector4(v.x, v.y, v.z, life), how = new Vector4(size, (float)kind, R(0f, 1f), level) };
        Onwards(); _last = Mathf.Max(_last, when + life);
        if (kind == Kind.Mist || kind == Kind.Bubble || _falling.Count > 300 || R(0f, 1f) > (kind == Kind.Clump ? 0.35f : 0.12f)) return;
        float t = lands;
        _falling.Add((when + t, new Vector4(at.x + v.x * t * 0.8f, at.z + v.z * t * 0.8f, kind == Kind.Clump ? 0.13f + size * 0.5f : 0.10f, kind == Kind.Clump ? 0.05f : 0.018f)));
    }

    void Onwards() { _next = (_next + 1) % kMost; _fresh = Mathf.Min(_fresh + 1, kMost); _live = Mathf.Min(_live + 1, kMost); }

    // Seconds until it is down at `level`, with the air's drag, as GemsSplash.shader flies it.
    static float Lands(Kind kind, float y, float up, float level)
    {
        float k = kind == Kind.Drop ? 0.35f : 1.1f, end = -9.81f / k, a = Mathf.Max(up, 0f) / 9.81f, b = 8f; if (y + (up - end) * (1f - Mathf.Exp(-k * a)) / k + end * a <= level) return a;
        for (int i = 0; i < 11; i++) { float t = 0.5f * (a + b); if (y + (up - end) * (1f - Mathf.Exp(-k * t)) / k + end * t > level) a = t; else b = t; }
        return b;
    }

    // Something of this radius (m) goes through the surface at `level` with speed v (m/s).
    public void Plunge(Vector3 at, Vector3 v, float radius, float level, float now)
    {
        float fast = Mathf.Min(Mathf.Abs(v.y), 11f), big = Mathf.Clamp(radius / 0.3f, 0.35f, 2.5f), much = Mathf.Clamp01((fast - 0.8f) / 6f) * big; if (much <= 0.01f) return;
        at.y = level; Vector3 along = new Vector3(v.x, 0f, v.z) * 0.35f; float turn0 = R(0f, 6.28f);
        int n = (int)(130f * much);   // the crown: thrown up and out all round, in lobes
        for (int i = 0; i < n; i++)
        {
            float turn = turn0 + 6.283f * i / n + R(-0.1f, 0.1f), lobe = 0.65f + 0.35f * Mathf.Sin(turn * 5f + turn0) + R(-0.12f, 0.12f); Vector3 o = Flat(turn);
            Throw(Kind.Clump, at + o * (radius * R(0.8f, 1.25f)), along + o * (fast * R(0.16f, 0.32f)) + Vector3.up * (fast * R(0.35f, 0.62f) * lobe), big * R(0.06f, 0.16f) * (0.7f + 0.07f * fast), R(0.6f, 1.25f), level, now + R(0f, 0.05f));
        }
        n = (int)(280f * much);
        for (int i = 0; i < n; i++) { Vector3 o = Flat(R(0f, 6.283f)); Throw(Kind.Drop, at + o * (radius * R(0.4f, 1.3f)), along + o * (fast * R(0.05f, 0.5f)) + Vector3.up * (fast * R(0.25f, 0.85f)), R(0.006f, 0.017f), 1.7f, level, now + R(0f, 0.10f)); }
        n = (int)(45f * much); float late = 0.12f + 0.25f * radius;   // the hollow closes and throws up a jet
        for (int i = 0; i < n; i++) { Vector3 o = Flat(R(0f, 6.283f)); Throw(i % 3 == 0 ? Kind.Drop : Kind.Clump, at + along * late + o * (radius * R(0f, 0.3f)), along * 0.5f + o * R(0f, 0.4f) + Vector3.up * (fast * R(0.4f, 0.85f)), i % 3 == 0 ? 0.016f : big * R(0.04f, 0.10f), 1.3f, level, now + late + R(0f, 0.08f)); }
        n = (int)(9f * much); for (int i = 0; i < n; i++) { Vector3 o = Flat(R(0f, 6.283f)); Throw(Kind.Mist, at + o * radius + Vector3.up * 0.15f, along + o * R(0.5f, 1.8f) + Vector3.up * R(0.6f, 2f), big * R(0.25f, 0.5f), R(0.9f, 1.8f), level, now + R(0.02f, 0.2f)); }
        n = (int)(320f * much); for (int i = 0; i < n; i++) { Vector3 o = Flat(R(0f, 6.283f)); Throw(Kind.Bubble, at + o * (radius * R(0f, 1.5f)) + Vector3.down * R(0.05f, 0.5f), along * R(0.5f, 2f) + o * R(0f, 1f) + Vector3.down * (fast * R(0.1f, 0.9f)), R(0.004f, 0.02f) * R(0.6f, 1.8f), R(1.4f, 4f), level, now + R(0f, 0.15f)); }
    }

    // The spray off something that ploughs through the surface: forward and to both sides. `share` = how much of it, about its rate times the frame.
    public void Plough(Vector3 at, Vector3 v, float radius, float level, float share, float now)
    {
        Vector3 ahead = new Vector3(v.x, 0f, v.z); float fast = Mathf.Min(ahead.magnitude, 8f); if (fast < 0.1f) return;
        ahead /= ahead.magnitude; Vector3 side = new Vector3(ahead.z, 0f, -ahead.x); at.y = level;
        void Some(float rate, Kind kind) { for (float n = rate * share + R(0f, 1f); n >= 1f; n -= 1f) {
            float s = R(-1f, 1f); Vector3 from = at + ahead * (radius * Mathf.Sqrt(1f - s * s) * 1.1f) + side * (s * radius * 1.2f), go = ahead * (fast * R(0.35f, 0.95f)) + side * (s * fast * R(0.3f, 0.65f)) + Vector3.up * (fast * R(0.2f, 0.62f));
            if (kind == Kind.Bubble) Throw(kind, from - ahead * (radius * 2f) + Vector3.down * R(0.05f, 0.6f), ahead * (fast * 0.4f), R(0.004f, 0.014f), R(0.8f, 2f), level, now);
            else Throw(kind, from, go, kind == Kind.Drop ? R(0.005f, 0.014f) : R(0.05f, 0.13f) * (0.7f + 0.13f * fast), kind == Kind.Drop ? 1.4f : R(0.35f, 0.8f), level, now); } }
        Some(260f, Kind.Drop); Some(150f, Kind.Clump); Some(70f, Kind.Bubble);
    }

    // A wave that runs up a rock: one piece, `metres` wide, of the white sheet that goes up along it. The pieces of one wave have the same lobes, since those hang on the place: together they are one sheet.
    public void Wash(Vector3 at, Vector3 off, float fast, float metres, float level, float share, float size, float when)
    {
        Vector3 along = new Vector3(off.z, 0f, -off.x); float much = Mathf.Clamp01(fast / 6f) * metres * share;
        float Lobe(Vector3 p) => 0.45f + 0.8f * Mathf.PerlinNoise(p.x * 1.1f + 40f, p.z * 1.1f + 70f);
        int Some(float n) { n *= much; int k = (int)n; return R(0f, 1f) < n - k ? k + 1 : k; }
        for (int n = Some(95f); n > 0; n--) { Vector3 p = at + along * (R(-0.8f, 0.8f) * metres) + off * R(0f, 0.12f); Throw(Kind.Clump, p, off * (fast * R(0.05f, 0.22f)) + along * (fast * R(-0.07f, 0.07f)) + Vector3.up * (fast * R(0.35f, 0.8f) * Lobe(p)), size * R(0.07f, 0.16f) * (0.7f + 0.07f * fast), 0.6f, level, when + R(0f, 0.12f)); }
        for (int n = Some(190f); n > 0; n--) { Vector3 p = at + along * (R(-0.9f, 0.9f) * metres); Throw(Kind.Drop, p, off * (fast * R(0.04f, 0.38f)) + along * (fast * R(-0.12f, 0.12f)) + Vector3.up * (fast * R(0.3f, 1.0f) * Lobe(p)), R(0.004f, 0.012f), 0.6f, level, when + R(0f, 0.2f)); }
        for (int n = Some(6f); n > 0; n--) Throw(Kind.Mist, at + Vector3.up * 0.3f, Vector3.up * (fast * R(0.15f, 0.4f)) + off * R(0.3f, 1.2f), size * R(0.35f, 0.7f), R(1f, 2.2f), level, when + R(0.05f, 0.3f));
    }

    // Water that runs into something: the same splash as Plunge's, but half of it, thrown up along the wall and back off it. off: the way out from the wall (level); fast: m/s it hits with; wide: m of wall it hits.
    public void Slap(Vector3 at, Vector3 off, float fast, float wide, float share, float now)
    {
        fast = Mathf.Min(fast, 11f); float big = Mathf.Clamp(wide, 0.3f, 2.2f), much = Mathf.Clamp01(fast / 6f) * big * share; if (much <= 0.01f) return;
        Vector3 along = new Vector3(off.z, 0f, -off.x); float turn0 = R(0f, 6.28f), level = at.y - 0.05f;
        Vector3 On(float x) => at + along * (x * wide) + off * R(0f, 0.15f);
        int n = (int)(120f * much);   // the sheet: up the wall in lobes, leaning out
        for (int i = 0; i < n; i++)
        {
            float x = 2f * (i + R(0f, 1f)) / n - 1f, lobe = (0.65f + 0.35f * Mathf.Sin(x * 4f + turn0) + R(-0.12f, 0.12f)) * (1f - 0.45f * x * x);
            Throw(Kind.Clump, On(x), off * (fast * R(0.06f, 0.26f)) + along * (x * fast * R(0.05f, 0.25f)) + Vector3.up * (fast * R(0.4f, 0.85f) * lobe), big * R(0.06f, 0.15f) * (0.7f + 0.07f * fast), R(0.6f, 1.35f), level, now + R(0f, 0.10f));
        }
        n = (int)(260f * much);
        for (int i = 0; i < n; i++) { float x = R(-1f, 1f); Throw(Kind.Drop, On(x), off * (fast * R(0.05f, 0.45f)) + along * (x * fast * R(0f, 0.35f)) + Vector3.up * (fast * R(0.35f, 1.05f) * (1f - 0.4f * x * x)), R(0.004f, 0.013f), 2.0f, level, now + R(0f, 0.18f)); }
        n = (int)(9f * much);
        for (int i = 0; i < n; i++) Throw(Kind.Mist, On(R(-0.8f, 0.8f)) + Vector3.up * 0.3f, Vector3.up * (fast * R(0.15f, 0.4f)) + off * R(0.3f, 1.4f), big * R(0.3f, 0.6f), R(1f, 2.2f), level, now + R(0.05f, 0.3f));
    }

    // What Landed gives: xy where, z radius, w how deep a dent (m).
    public int Landed(float now, Vector4[] into, int from)
    {
        for (int i = _falling.Count - 1; i >= 0 && from < into.Length; i--)
            if (_falling[i].when <= now) { into[from++] = _falling[i].what; _falling[i] = _falling[_falling.Count - 1]; _falling.RemoveAt(_falling.Count - 1); }
        return from;
    }

    public void Show(float now)
    {
        _now = now; Trim(now);
        bool any = _last > now; if (_go.activeSelf != any) _go.SetActive(any);
        _mat.SetFloat(kNow, now); if (_fresh == 0) return;
        int from = _next - _fresh;
        if (from >= 0) _buffer.SetData(_bits, from, from, _fresh); else { _buffer.SetData(_bits, from + kMost, from + kMost, -from); if (_next > 0) _buffer.SetData(_bits, 0, 0, _next); }
        _fresh = 0;
    }
    // Only from the oldest that still flies to the newest is drawn: in two pieces where that goes round the end of the list.
    void Trim(float now)
    {
        for (; _live > 0; _live--) { ref var b = ref _bits[(_next - _live + kMost) % kMost]; if (b.at.w + b.go.w >= now) break; }
        int from = (_next - _live + kMost) % kMost, one = Mathf.Min(_live, kMost - from); if (from == _from && _live == _drawn) return;
        _from = from; _drawn = _live; Range(1, 0, 0); Range(0, from, one); Range(1, 0, _live - one);
    }
    int _from, _drawn;
    void Range(int piece, int from, int count) => _mesh.SetSubMesh(piece, new SubMeshDescriptor(from * 6, count * 6) { bounds = new Bounds(Vector3.zero, Vector3.one * 1000f), vertexCount = kMost * 4 },
        MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);

    public Material Look => _mat;
    public void Release()
    {
        _buffer.Release(); foreach (Object o in new Object[] { _mat, _mesh }) if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
    }
}
