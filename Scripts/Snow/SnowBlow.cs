using UnityEngine;
using UnityEngine.Rendering;

// Loose snow in a strong wind: streamers over the ground round the viewer, plumes off the crests SnowLand has found (Shaders/Snow/SnowStreams.shader, SnowPlumes.shader). Draws nothing else.
sealed class SnowBlow
{
    const float kSee = 160f;       // m, streamers
    static readonly int kWind = Shader.PropertyToID("_BlowWind"), kAt = Shader.PropertyToID("_BlowAt"), kShift = Shader.PropertyToID("_BlowShift"), kPlumes = Shader.PropertyToID("_Plumes"), kPlumeWinds = Shader.PropertyToID("_PlumeWinds");
    // of the layers of SnowStream: 1 / m along and across, and how fast each goes, a share of the wind
    static readonly Vector3[] kLayers = { new Vector3(1f / 190f, 1f / 120f, 0.8f), new Vector3(1f / 75f, 1f / 60f, 0.45f), new Vector3(1f / 64f, 1f / 6.5f, 0.6f), new Vector3(1f / 26f, 1f / 2.4f, 0.75f) };

    readonly Material _stream, _plume;
    readonly Vector2[] _shift = new Vector2[4]; readonly Vector4[] _shifts = new Vector4[2];
    readonly Vector4[] _plumes = new Vector4[SnowLand.MaxCrests], _winds = new Vector4[SnowLand.MaxCrests]; readonly float[] _now = new float[SnowLand.MaxCrests];
    Vector2 _dir = Vector2.right, _anchor; float _speed, _run, _runFine, _streams; bool _has; int _next, _count, _of = -1;

    public float Streams => _streams;      // 0..1
    public int Plumes { get; private set; }

    public SnowBlow(Shader streams, Shader plumes) { _stream = new Material(streams) { hideFlags = HideFlags.HideAndDontSave }; _plume = new Material(plumes) { hideFlags = HideFlags.HideAndDontSave }; }
    public void Dispose() { Object.Destroy(_stream); Object.Destroy(_plume); }

    // The wind one sees: in a storm stronger than the weather's own, which still lays the drifts
    public static Vector2 Seen(Vector3 at, Vector2 wind)
    {
        var seen = WindSystem.Active != null ? WindSystem.Active.StormWindAt(at) : wind; return seen.sqrMagnitude > wind.sqrMagnitude ? seen : wind;
    }
    // cm: at the viewer; loose: 0..1, fresh and cold; storm: 0..1 of a snowstorm there, whose own streamers (SkyDust) run instead of these; wind: at the viewer, m/s
    public void Tick(Vector3 viewer, SnowLandView land, float cm, float loose, float storm, Vector2 wind, float dt, float t, bool plumes)
    {
        float speed = wind.magnitude, ease = 1f - Mathf.Exp(-dt / 2f);
        _speed = Mathf.Lerp(_speed, speed, ease);
        float want = loose * SnowLand.Smooth(5.5f, 13f, _speed) * SnowLand.Smooth(0.5f, 2f, cm) * (1f - 0.9f * Mathf.Clamp01(storm));
        _streams = Mathf.Lerp(_streams, want, ease); if (_streams < 0.004f && want <= 0f) _streams = 0f;
        Crests(land, loose, dt, plumes);
        if (_streams < 0.01f && Plumes == 0) { _has = false; return; }

        // The pattern is turned about a point near the viewer, so that a turning wind does not sweep it over the ground; when that point moves the pattern stays.
        var at = new Vector2(viewer.x, viewer.z); if (!_has) { _has = true; _anchor = at; if (speed > 0.1f) _dir = wind / speed; }
        var go = at - _anchor; _anchor = at; var move = new Vector2(Vector2.Dot(go, _dir), Vector2.Dot(go, new Vector2(-_dir.y, _dir.x)));
        for (int i = 0; i < 4; i++) { var l = kLayers[i]; var s = _shift[i] + new Vector2((move.x - _speed * l.z * t) * l.x, move.y * l.y); _shift[i] = new Vector2(Mathf.Repeat(s.x, 1f), Mathf.Repeat(s.y, 1f)); }
        if (speed > 0.1f) { var d = Vector2.Lerp(_dir, wind / speed, 1f - Mathf.Exp(-dt / 8f)); if (d.sqrMagnitude > 1e-3f) _dir = d.normalized; }
        _run = Mathf.Repeat(_run + _speed * 0.8f * t, 150f); _runFine = Mathf.Repeat(_runFine + _speed * 1.0f * t, 52f);
        _shifts[0] = new Vector4(_shift[0].x, _shift[0].y, _shift[1].x, _shift[1].y); _shifts[1] = new Vector4(_shift[2].x, _shift[2].y, _shift[3].x, _shift[3].y);
        var turned = new Vector4(_anchor.x, _anchor.y, _run, _runFine);
        if (_streams >= 0.01f)
        {
            _stream.SetVector(kWind, new Vector4(_dir.x, _dir.y, _streams, kSee)); _stream.SetVector(kAt, turned); _stream.SetVectorArray(kShift, _shifts);
            Graphics.RenderPrimitives(new RenderParams(_stream) { receiveShadows = true, worldBounds = new Bounds(viewer, Vector3.one * 2f * kSee) }, MeshTopology.Triangles, 3);
        }
        if (Plumes == 0) return;
        _plume.SetVector(kAt, turned); _plume.SetVectorArray(kPlumes, _plumes); _plume.SetVectorArray(kPlumeWinds, _winds);
        Graphics.RenderPrimitives(new RenderParams(_plume) { worldBounds = new Bounds(viewer, Vector3.one * 5000f) }, MeshTopology.Triangles, 6, _count);
    }

    void Crests(SnowLandView land, float loose, float dt, bool on)
    {
        var s = land.State; var wind = WindSystem.Active;
        if (!on || s == null || wind == null || wind.Model == null) { Plumes = _count = 0; _of = -1; return; }
        if (_of != land.Version) { _of = land.Version; _count = s.crests.Length; _next = 0; for (int i = 0; i < _count; i++) { _plumes[i] = Vector4.zero; _now[i] = 0f; } }
        if (_count == 0) { Plumes = 0; return; }
        // one a frame: how it blows there now
        int k = _next; _next = (_next + 1) % _count; var c = s.crests[k];
        if (wind.Sample(new Vector3(c.x, 0f, c.y), 10f, out var w))
        {
            var v = Seen(new Vector3(c.x, 0f, c.y), new Vector2(w.velocity.x, w.velocity.z)); float speed = v.magnitude; if (speed > 0.1f) v /= speed;
            _now[k] = Mathf.Min(1f, 2.5f * s.crestBlow[k]) * SnowLand.Smooth(8f, 17f, speed) * Mathf.Min(1f, land.Share(c.x, c.y) * 5f);
            // the wind's ground has the map's under it, the scene has not
            float y = s.crestHeight[k] - Mathf.Max(0f, wind.Model.MapElevation(wind.OriginX + c.x, wind.OriginZ + c.y));
            _plumes[k] = new Vector4(c.x, y, c.y, _plumes[k].w); _winds[k] = new Vector4(v.x, v.y, speed, Mathf.Repeat(0.6180339f * k + 0.37f, 1f));
        }
        Plumes = 0; float ease = 1f - Mathf.Exp(-dt / 3f);
        for (int i = 0; i < _count; i++) { _plumes[i].w = Mathf.Lerp(_plumes[i].w, _now[i] * loose, ease); if (_plumes[i].w > 0.02f) Plumes++; }
    }
}
