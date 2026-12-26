using UnityEngine;
using UnityEngine.Rendering;

// A waterfall, wherever water goes over an edge (GemsFalls.cs). It is the stream's own surface that goes on: this mesh begins on the stream a little before the lip, leaves the ground there strip by strip as fast
// as the water does, and falls; GemsWater.shader draws it as it draws the stream, and tears it to white on the way down. It also throws the spray where the water lands (GemsSplash).
public sealed class GemsFall : MonoBehaviour
{
    GemsWater _from; Mesh _mesh; float _time;
    const int kAcross = 28, kBefore = 6, kDown = 44, kRow = kAcross + 1, kAll = kRow * (kBefore + kDown + 1); const float kLead = 0.6f;   // m before the lip where it begins
    readonly Vector3[] _v = new Vector3[kAll]; readonly Vector2[] _uv = new Vector2[kAll], _uv3 = new Vector2[kAll]; readonly Vector4[] _uv1 = new Vector4[kAll], _uv2 = new Vector4[kAll];

    // How far out from the lip water at `speed` (m/s) lands, `drop` metres below.
    public static float Reach(float speed, float drop) => speed * Mathf.Sqrt(2f * drop / 9.81f);

    public void Build(GemsWater from, Material water, bool upper)
    {
        _from = from; var t = new int[kAcross * (kBefore + kDown) * 6];
        for (int j = 0, k = 0; j <= kBefore + kDown; j++)
            for (int i = 0; i <= kAcross; i++)
            {
                int q = j * kRow + i; _uv[q].y = upper ? 4f : 3f; if (j == kBefore + kDown || i == kAcross) continue;
                t[k++] = q; t[k++] = q + kRow; t[k++] = q + 1; t[k++] = q + 1; t[k++] = q + kRow; t[k++] = q + kRow + 1;
            }
        _mesh = new Mesh { name = "Gems fall", hideFlags = HideFlags.HideAndDontSave }; _mesh.MarkDynamic(); _mesh.vertices = _v; _mesh.triangles = t; Show("Water", _mesh, water);
    }
    void Form()
    {
        for (int i = 0; i <= kAcross; i++)
        {
            float k = i * (_row.Length - 1f) / kAcross; int a = Mathf.Min((int)k, _row.Length - 2); Vector4 r = Vector4.Lerp(_row[a], _row[a + 1], k - a);
            float side = (i / (float)kAcross - 0.5f) * _width, go = Mathf.Max(r.z, 0.3f), end = Mathf.Sqrt(2f * Mathf.Max(_drop + r.y + 1f, 0.5f) / 9.81f);   // on past where it lands: it may land lower at the sides
            for (int j = 0; j <= kBefore + kDown; j++)
            {
                int q = j * kRow + i; float share = Mathf.Max(j - kBefore, 0) / (float)kDown, tau = end * share, s = j < kBefore ? -kLead * (1f - j / (float)kBefore) : go * tau, x = side * (1f + 0.12f * share);
                _v[q] = _lip + _side * x + _out * (r.x + s) + Vector3.up * (r.y - 4.905f * tau * tau); _uv[q].x = s;
                _uv1[q] = new Vector4(x, tau, r.w, share); _uv2[q] = new Vector4(_out.x, _out.z, go, _strong); _uv3[q] = new Vector2(_lip.y + r.y, 0.5f * _width * (1f + 0.12f * share));
            }
        }
        _mesh.SetVertices(_v); _mesh.SetUVs(0, _uv); _mesh.SetUVs(1, _uv1); _mesh.SetUVs(2, _uv2); _mesh.SetUVs(3, _uv3);
        _mesh.bounds = new Bounds(0.5f * (_lip + _foot), new Vector3(1f, 0f, 1f) * (2f * _width + 2f * Reach(_speed * 1.3f, _drop) + 3f) + Vector3.up * (_drop + 3f));
    }

    [System.NonSerialized] public bool kept, over;   // over: of the upper of two waters over each other (GemsStorey)
    GemsFalls.Fall _is, _to; float _strong, _aim;
    public Vector3 Lip => _to.lip; public bool Gone => _strong < 0.02f && _aim <= 0f; public float Strength => _strong; public GemsFalls.Fall Shape => _is;
    readonly Vector4[] _row = new Vector4[GemsFalls.Columns];
    public void Set(GemsFalls.Fall f, float strong)
    {
        bool own = f.row == null; for (int i = 0; i < _row.Length; i++) { float x = 2f * i / (_row.Length - 1f) - 1f; _row[i] = own ? new Vector4(0f, 0f, f.speed * (1f - 0.35f * x * x), 1f) : f.row[i]; }   // the middle runs faster than the edges: the sheet bows out
        _is = _to = f; _strong = _aim = strong; Place();
    }
    public void Move(GemsFalls.Fall f) => _to = f;
    public void Aim(float strong) => _aim = strong;
    public void Stand(float height) => _to.lip.y = height;
    void Place()
    {
        _lip = _is.lip; _out = new Vector3(_is.outward.x, 0f, _is.outward.y).normalized; _side = Vector3.Cross(Vector3.up, _out); _width = _is.width; _drop = _is.drop; _speed = _is.speed;
        _foot = _lip + _out * Reach(_speed * 0.9f, _drop) + Vector3.down * _drop;
        Form();
    }

    // The spray: where the water lands it is thrown up all the time, in surges; now and then a gout shoots out; and shreds tear off on the way down.
    Vector3 _lip, _out, _side, _foot; float _width, _drop, _speed, _gout, _due; readonly float[] _owed = new float[6];
    void Spray(float dt)
    {
        var s = _from.Spray; var c = Camera.main; if (s == null || c == null || _from.splashes <= 0f) return;
        float far = (c.transform.position - _foot).magnitude, share = _from.splashes * Mathf.InverseLerp(90f, 25f, far) * dt * _strong * Mathf.Clamp(_width / 2.6f, 0.2f, 2f) * Mathf.Clamp(Mathf.Sqrt(_drop / 6.8f), 0.4f, 1.3f), now = _from.Seconds, level = _foot.y; if (share <= 0f) return;
        float surge = 0.55f + 0.9f * Mathf.PerlinNoise(_time * 1.9f, 3.7f);
        int Of(int k, float rate) { _owed[k] = Mathf.Min(_owed[k] + rate * share, 60f); int n = (int)_owed[k]; _owed[k] -= n; return n; }
        Vector3 Way(float up, float wide) { float a = s.R(-1f, 1f) * wide; return _side * Mathf.Sin(a) + _out * Mathf.Cos(a) + Vector3.up * up; }
        Vector3 At() => _foot + _side * (s.R(-0.55f, 0.55f) * _width) + _out * s.R(-0.35f, 0.45f);
        for (int n = Of(0, 230f * surge); n > 0; n--) s.Throw(GemsSplash.Kind.Drop, At(), Way(s.R(1.0f, 2.6f), 1.7f) * s.R(0.8f, 2.4f), s.R(0.006f, 0.018f), 1.6f, level, now);
        for (int n = Of(1, 170f * surge); n > 0; n--) s.Throw(GemsSplash.Kind.Clump, At(), Way(s.R(0.9f, 2.4f), 1.6f) * s.R(0.9f, 2.3f), s.R(0.09f, 0.24f), s.R(0.45f, 0.95f), level, now);
        for (int n = Of(2, 34f * surge); n > 0; n--) s.Throw(GemsSplash.Kind.Mist, At() + Vector3.up * 0.2f, Way(s.R(0.8f, 2.2f), 1.6f) * s.R(0.9f, 2.4f), s.R(0.5f, 1.2f), s.R(1.8f, 3.8f), level, now);
        if (_strong > 0.25f) for (int n = Of(3, 70f); n > 0; n--) Torn(GemsSplash.Kind.Drop, s.R(0.006f, 0.014f));
        if (_strong > 0.25f) for (int n = Of(4, 50f); n > 0; n--) Torn(GemsSplash.Kind.Clump, s.R(0.05f, 0.13f));
        void Torn(GemsSplash.Kind kind, float size)
        {
            float x = s.R(-0.5f, 0.5f), tau = s.R(0.15f, 0.8f) * Mathf.Sqrt(2f * _drop / 9.81f); Vector4 r = _row[Mathf.RoundToInt((x + 0.5f) * (_row.Length - 1))]; float go = r.z * s.R(0.8f, 1.3f); if (r.w < 0.1f) return;
            s.Throw(kind, _lip + _side * (x * _width) + _out * (r.x + go * tau + 0.05f) + Vector3.up * r.y + Vector3.down * (4.905f * tau * tau), _out * (go + s.R(0f, 0.7f)) + _side * (x * 1.2f + s.R(-0.4f, 0.4f)) + Vector3.down * (9.81f * tau * 0.9f), size, 1.3f, level, now);
        }
        if ((_gout -= dt) < 0f)
        {
            _gout = s.R(0.14f, 0.55f); Vector3 at = At(), way = Way(s.R(1.3f, 2.6f), 1.4f).normalized * s.R(3.8f, 7.6f); int most = (int)(44f * _from.splashes);
            for (int i = 0; i < most; i++)
            {
                float k = i / (float)most; Vector3 off = new Vector3(s.R(-0.5f, 0.5f), s.R(-0.4f, 0.6f), s.R(-0.5f, 0.5f)); bool drop = i % 2 == 0;
                s.Throw(drop ? GemsSplash.Kind.Drop : GemsSplash.Kind.Clump, at, way * s.R(0.55f, 1.05f) + off, drop ? s.R(0.008f, 0.02f) : s.R(0.07f, 0.20f), drop ? 1.8f : s.R(0.7f, 1.3f), level, now + 0.18f * k);
            }
        }
        if ((_due -= dt) < 0f) { _due = 0.07f; Vector3 at = At(); _from.Knock(new Vector4(at.x, at.z, s.R(0.25f, 0.5f), s.R(0.05f, 0.13f) * surge)); }   // and the pool never lies still
    }

    void Show(string what, Mesh mesh, Material mat)
    {
        var go = new GameObject(what) { layer = GemsWater.WaterLayer }; go.transform.SetParent(transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = mat; r.shadowCastingMode = ShadowCastingMode.Off; r.lightProbeUsage = LightProbeUsage.Off;
    }

    bool _shown;
    void Update() { if (_from != null && !_from.paused) Advance(Mathf.Min(Time.deltaTime, 0.1f)); }
    public void Advance(float dt)
    {
        if (_mesh == null) return;
        float go = 1f - Mathf.Exp(-2.5f * dt); _strong = Mathf.Lerp(_strong, _aim, go); if (_aim <= 0f && _strong < 0.02f) _strong = 0f;
        if (_to.row != null) for (int i = 0; i < _row.Length; i++) _row[i] = Vector4.Lerp(_row[i], _to.row[i], go);
        if (_is.lip != _to.lip || _is.width != _to.width || _is.drop != _to.drop || _is.speed != _to.speed)
        {
            _is.lip = Vector3.Lerp(_is.lip, _to.lip, go); _is.outward = Vector2.Lerp(_is.outward, _to.outward, go).normalized; _is.width = Mathf.Lerp(_is.width, _to.width, go); _is.drop = Mathf.Lerp(_is.drop, _to.drop, go); _is.speed = Mathf.Lerp(_is.speed, _to.speed, go);
        }
        _time += dt; if (_strong > 0f || _shown) Place(); _shown = _strong > 0f; Spray(dt);
    }

    void OnDestroy() { if (_mesh != null) Destroy(_mesh); }
}
