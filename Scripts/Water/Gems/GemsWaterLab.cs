using System.Collections.Generic;
using UnityEngine;

// Scenes/GemsWaterLab.unity: the water of GPU Gems 1, chapters 1 and 2 (GemsWater) as one surface: a small bay, a pool on a cliff, a waterfall, and streams.
// Everything is made on Play from GemsLabGround. Not the generated terrain: this starts at once and compiles no terrain shader.
// You walk and fly as in GrassLab (GrassLabController). In deep water you float, and the waves carry you; Q takes you under. R digs, X builds up, a click throws a ball.
public sealed class GemsWaterLab : MonoBehaviour
{
    public Shader surface, normals, foamMaps, causticMap, ground, under, splash;
    public GemsWaveSettings waves = new GemsWaveSettings();

    const float kGroundSize = 320f, kFloat = 1.15f;   // floating: the water reaches this far above where your feet would stand

    GemsWater _water; Camera _cam; GrassLabController _walker; bool _help = true, _paused, _held; GemsWater.View _view; Rect _panel;
    readonly List<Object> _made = new List<Object>(); readonly List<Material> _grounds = new List<Material>();
    float[] _rocks; const int kRockCells = 1280; const float kRockSize = 320f;   // the rocks' tops, seen from above, for the foam

    public GemsWater Water => _water;
    public Vector2 Table { get; private set; }   // the flat stone over the shallows

    void OnEnable()
    {
        GrassLabController.PanelAt += OnPanel;
        if (_water != null) return;
        if (surface == null || normals == null || foamMaps == null || causticMap == null || ground == null || under == null || splash == null) { Debug.LogError("GemsWaterLab: its shaders are not set.", this); enabled = false; return; }
        _cam = Camera.main;
        if (_cam == null) { Debug.LogError("GemsWaterLab: the scene has no main camera.", this); enabled = false; return; }
        // After a script reload in Play mode the old water is still standing there, with nothing left to move it: start over.
        for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);
        _cam.farClipPlane = 12000f; _cam.nearClipPlane = 0.1f;
        BuildGround();

        Vector3 lip = GemsLabGround.Lip; Vector2 foot = GemsLabGround.Foot, pool = GemsLabGround.Pool, plunge = GemsLabGround.Plunge;
        var go = new GameObject("Water"); go.transform.SetParent(transform, false); _water = go.AddComponent<GemsWater>();
        _water.surface = surface; _water.normals = normals; _water.foamMaps = foamMaps; _water.causticMap = causticMap; _water.under = under; _water.splash = splash; _water.waves = waves;
        _water.lip = new Vector4(lip.x, lip.z, 0f, 1f); _water.falls = new Vector2(GemsLabGround.LipHalf + 0.2f, GemsLabGround.LipSpeed); _water.landing = new Vector3(foot.x, foot.y, 1.8f); _water.foamArea = new Vector3(0f, 30f, 200f);
        _water.pools = new[] { new Vector4(pool.x, GemsLabGround.PoolLevel + 1f, pool.y, 22f), new Vector4(plunge.x, GemsLabGround.PlungeLevel + 0.9f, plunge.y - 1f, 14f) };
        _water.soft = GemsLabGround.Soft; _water.rough = GemsLabGround.Rough;
        _water.springs = new[] { new GemsWater.Spring { at = pool, radius = 4f, gives = GemsLabGround.PoolGives }, new GemsWater.Spring { at = GemsLabGround.BrookHead, radius = 1f, gives = GemsLabGround.BrookGives } };
        _water.Build(GemsLabGround.Height, Solid, GemsLabGround.Water, kGroundSize, 0.4f, 16f, 20000f, new Vector3(4f, 1.5f, -14f));

        _water.First(lip, new Vector2(0f, -1f), 2f * GemsLabGround.LipHalf + 0.3f, lip.y - GemsLabGround.PlungeLevel, GemsLabGround.LipSpeed);

        // what is brighter than white glows: so the sun in the water blinds
        var glow = new GameObject("Glow") { hideFlags = HideFlags.DontSave }; glow.transform.SetParent(transform, false); var volume = glow.AddComponent<UnityEngine.Rendering.Volume>(); volume.isGlobal = true; volume.priority = 10f;
        var profile = ScriptableObject.CreateInstance<UnityEngine.Rendering.VolumeProfile>(); _made.Add(profile); volume.sharedProfile = profile; var bloom = profile.Add<UnityEngine.Rendering.Universal.Bloom>(true);
        bloom.threshold.value = 1.4f; bloom.intensity.value = 0.6f; bloom.scatter.value = 0.65f; bloom.clamp.value = 40f;
        // only the glow: the pipeline's own profile would dim and darken the whole picture
        profile.Add<UnityEngine.Rendering.Universal.Tonemapping>(true).mode.value = UnityEngine.Rendering.Universal.TonemappingMode.None; profile.Add<UnityEngine.Rendering.Universal.Vignette>(true).intensity.value = 0f; profile.Add<UnityEngine.Rendering.Universal.MotionBlur>(true).intensity.value = 0f;
        UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(_cam).renderPostProcessing = true;

        StartWind();
        _walker = _cam.GetComponent<GrassLabController>(); if (_walker == null) _walker = _cam.gameObject.AddComponent<GrassLabController>();
        ToFall();
    }

    // The wind that ruffles the water: the scene's own, or one made here from the project's settings (a copy: the sliders never reach the asset).
    WindSettings _air; float _blow = 4f;
    void StartWind()
    {
        var field = WindField.Instance != null ? WindField.Instance : FindFirstObjectByType<WindField>(); WindSettings from = field != null ? field.settings : null;
    #if UNITY_EDITOR
        if (from == null) from = UnityEditor.AssetDatabase.LoadAssetAtPath<WindSettings>("Assets/TerrainGen/Config/WindSettings.asset");
    #endif
        if (from == null) return;
        _air = Instantiate(from); _made.Add(_air); _blow = _air.globalSpeed; field = WindField.Ensure(); field.settings = _air; field.target = _cam.transform; field.mode = WindMode.Cheap;   // (the fluid needs a WindSystem for its ground)
    }
    void Blow()
    {
        if (_air == null) return;
        float a = _water.waves.windAngle * Mathf.Deg2Rad; _air.globalDirection = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)); _air.globalSpeed = _blow;
        if (!Input.GetKeyDown(KeyCode.U) || WindField.Instance == null) return;
        Vector3 at = _cam.transform.position, to = _cam.transform.forward; float far = to.y < -0.05f ? Mathf.Min((at.y - seaLevelHere(at)) / -to.y, 25f) : 12f; at += to * Mathf.Max(far, 3f);
        WindField.Instance.AddVorticle(new WindField.Vorticle { pos = at, radius = 9f, axisOrDir = Vector3.up, strength = 16f, life = 1.6f, kind = WindField.KindBlast });
        float seaLevelHere(Vector3 p) => _water.WaterAt(p, out float height, out _, out _) ? height : p.y - 1.7f;
    }

    public void ToBay() => Stand(new Vector2(-27f, 6f), 128f, 10f);
    public void ToPool() => Stand(GemsLabGround.Pool + new Vector2(10f, 5f), 242f, 19f);
    public void ToFall() => Stand(new Vector2(0.7f, 40f), 341f, -7f);
    public void ToBrook() => Stand(new Vector2(44f, 22f), 330f, 12f);
    int _kulp;
    public void ToKulp()   // the next rock pool, seen from beside the stream
    {
        var all = new List<GemsLabGround.Kulp>(); foreach (var c in GemsLabGround.Courses) all.AddRange(c.kulper); if (all.Count == 0) return;
        var k = all[_kulp++ % all.Count]; Vector2 off = new Vector2(-0.6f, -0.8f) * (k.r + 3f); Stand(k.at + off, Mathf.Atan2(-off.x, -off.y) * Mathf.Rad2Deg, 22f);
    }
    void Stand(Vector2 at, float yaw, float pitch)
    {
        _dive = 0f; _cam.transform.SetPositionAndRotation(new Vector3(at.x, Floor(at.x, at.y) + 1.6f, at.y), Quaternion.Euler(pitch, yaw, 0f));
        _walker.Init(Floor, 150f);
    }

    // What you stand on: the ground, or in deep water a floor that rises and falls with the waves, and sinks as you dive. In the air only the ground stops you.
    float Floor(float x, float z)
    {
        var p = new Vector2(x, z); float h = _water.GroundAt(p); if (_walker != null && _walker.Flying) return h;
        Vector3 at = _cam.transform.position; at.x = x; at.z = z;
        if (!_water.WaterAt(at, out float height, out float level, out _)) return h;
        return Mathf.Max(h, Mathf.Lerp(height, level, _dive * 0.4f) - kFloat - _dive);
    }

    // Swimming. Q goes down, E up; once under, forward goes where you look. Let go near the surface and you come up.
    float _dive, _sinking, _lastY, _falling; bool _bobbing;   // bobbing: went under by falling in, and comes up by itself
    void Swim(float dt)
    {
        Vector3 at = _cam.transform.position; var p = new Vector2(at.x, at.z); bool wet = _water.WaterAt(at, out float height, out float level, out _); float ground = _water.GroundAt(p), deep = wet ? level - ground : 0f;
        _water.Disturb(this, at + Vector3.down * 1.6f, 0.3f, 1.7f);
        // you fall in as deep as you were fast, and come up again
        float fell = (_lastY - at.y) / Mathf.Max(dt, 1e-3f); _lastY = at.y;
        if (!_walker.Flying && deep > 0.6f && _falling > 2.5f && fell < 0.5f * _falling && at.y - 1.6f < height) { _sinking = Mathf.Min(_falling * 0.75f, 9f); _bobbing = true; }
        _falling = fell > 0f && fell < 40f ? fell : 0f; _sinking *= Mathf.Exp(-2.6f * dt); if (_sinking < 0.35f) _sinking = 0f;
        var k = GrassLabController.Settings.Default;
        if (_walker.Flying || deep < 0.3f) { _dive = _sinking = 0f; _walker.settings = k; return; }
        float slow = Mathf.InverseLerp(0.3f, kFloat, deep); k.walkSpeed = Mathf.Lerp(k.walkSpeed, 2.6f, slow); k.runSpeed = Mathf.Lerp(k.runSpeed, 5f, slow); if (_dive > 0.3f) k.jumpHeight = 0.1f; _walker.settings = k;
        float pitch = _cam.transform.eulerAngles.x; if (pitch > 180f) pitch -= 360f; float ahead = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f), speed = Input.GetKey(KeyCode.LeftShift) ? k.runSpeed : k.walkSpeed;
        float sink = (Input.GetKey(KeyCode.Q) ? 2.2f : 0f) - (Input.GetKey(KeyCode.E) ? 2.2f : 0f);
        if (_dive > 0.6f) sink += ahead * speed * Mathf.Sin(pitch * Mathf.Deg2Rad); else if (sink == 0f) sink = -0.7f;
        if (_sinking > 0f) sink = _sinking; else if (sink != 0f && _dive > 0.6f || _dive <= 0.02f) _bobbing = false; else if (_bobbing) sink = -Mathf.Lerp(0.5f, 1.5f, Mathf.Clamp01(_dive));
        _dive = Mathf.Clamp(_dive + sink * dt, 0f, Mathf.Max(0f, deep - kFloat));
    }
    public void DiveTo(float metres) => _dive = metres;   // for pictures

    // Digging: where you look, within reach.
    float _digDue;
    void Dig(float metres)
    {
        Vector3 at = _cam.transform.position, go = _cam.transform.forward;
        for (float s = 0.5f; s < 9f; s += 0.1f)
        {
            Vector3 q = at + go * s; var p = new Vector2(q.x, q.z);
            if (q.y > _water.GroundAt(p)) continue;
            const float d = 0.3f; var n = new Vector3(_water.GroundAt(p - new Vector2(d, 0f)) - _water.GroundAt(p + new Vector2(d, 0f)), 2f * d, _water.GroundAt(p - new Vector2(0f, d)) - _water.GroundAt(p + new Vector2(0f, d))).normalized;
            if (metres > 0f && n.y < 0.72f) CutAt(q + go * 0.6f, 1.3f, _walker.Flying || go.y < -0.75f ? -100f : at.y - 1.65f, metres);   // a wall: on into it, level with your feet
            else DigAt(p, 1.3f, metres);
            return;
        }
    }
    public void DigAt(Vector2 p, float radius, float metres) { _water.Dig(p, radius, metres); Relay(p, radius + 1f); }

    public void CutAt(Vector3 at, float radius, float floor, float metres) { _water.Cut(at, radius, floor, metres); Relay(new Vector2(at.x, at.z), radius + 1f); }

    // Balls: they float, drift with the current and go over the fall.
    sealed class Ball_ { public Transform t; public Vector3 v; public float r; }
    readonly List<Ball_> _balls = new List<Ball_>(); int _thrown;
    public void Throw(Vector3 from, Vector3 v)
    {
        Ball_ b;
        if (_balls.Count < 12)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere); Destroy(go.GetComponent<Collider>()); go.name = "Ball"; go.transform.SetParent(transform, false); b = new Ball_ { t = go.transform };
            var m = new Material(ground); m.SetFloat("_Rock", 1f); m.SetColor("_Paint", Color.HSVToRGB(_thrown * 0.27f % 1f, 0.8f, 0.85f)); _made.Add(m); _grounds.Add(m); go.GetComponent<Renderer>().sharedMaterial = m;
        }
        else { b = _balls[0]; _balls.RemoveAt(0); }
        _thrown++; b.r = 0.16f + 0.05f * (_thrown % 3); b.t.localScale = Vector3.one * 2f * b.r; b.t.position = from; b.v = v; _balls.Add(b);
    }
    void Roll(float dt)
    {
        foreach (var b in _balls)
        {
            Vector3 p = b.t.position;
            for (float left = dt; left > 0f; left -= 0.01f)
            {
                float s = Mathf.Min(left, 0.01f), under = 0f; Vector2 flow = Vector2.zero;
                if (_water.WaterAt(p, out float h, out _, out flow)) under = Mathf.Clamp01((h - p.y + b.r) / (2f * b.r));
                Vector3 current = new Vector3(flow.x, 0f, flow.y); b.v += (Vector3.down * 9.81f * (1f - 2.6f * under) - (b.v - current) * (under * 3.2f)) * s;
                p += b.v * s; float g = _water.GroundAt(new Vector2(p.x, p.z)); if (p.y > g + b.r) continue;
                const float d = 0.15f; var n = new Vector3(_water.GroundAt(new Vector2(p.x - d, p.z)) - _water.GroundAt(new Vector2(p.x + d, p.z)), 2f * d, _water.GroundAt(new Vector2(p.x, p.z - d)) - _water.GroundAt(new Vector2(p.x, p.z + d))).normalized;
                p.y = g + b.r; float into = Vector3.Dot(b.v, n); if (into < 0f) b.v -= n * (into * 1.35f); b.v *= 1f - 0.8f * s;
            }
            Vector3 gone = p - b.t.position; b.t.position = p; b.t.Rotate(Vector3.Cross(Vector3.up, gone), gone.magnitude / b.r * Mathf.Rad2Deg, Space.World);
            _water.Disturb(b, p + Vector3.down * b.r, b.r, 2f * b.r);
        }
    }

    float Solid(Vector2 p)
    {
        int i = Mathf.FloorToInt((p.x / kRockSize + 0.5f) * kRockCells), j = Mathf.FloorToInt((p.y / kRockSize + 0.5f) * kRockCells);
        return i < 0 || j < 0 || i >= kRockCells || j >= kRockCells ? -100f : _rocks[j * kRockCells + i];
    }

    void BuildGround()
    {
        _grounds.Clear();
        const int n = 800, tile = 80; const float size = 300f;
        var v = _landAt = new Vector3[(n + 1) * (n + 1)]; var wet = _landWet = new Vector2[v.Length]; _landDug = new Vector2[v.Length]; _landRow = n + 1; _landTiles.Clear(); _stones.Clear();
        GemsLabGround.Height(Vector2.zero);   // works out the streams once, before the threads ask
        GemsWater.Rows(n + 1, j =>
        {
            for (int i = 0, q = j * (n + 1); i <= n; i++, q++)
            {
                // lines closer together in the middle, where the cliff and the streams are
                var p = new Vector2(Spread(i / (float)n) * size - 3f, Spread(j / (float)n) * size + 40f);
                v[q] = new Vector3(p.x, GemsLabGround.Height(p), p.y); wet[q] = new Vector2(GemsLabGround.Stone(p, out float level), level);
            }
        });
        var land = new Material(ground); _made.Add(land); _grounds.Add(land);
        for (int b = 0; b < n; b += tile) for (int a = 0; a < n; a += tile) Land(v, wet, n + 1, a, b, tile, land);

        _rocks = new float[kRockCells * kRockCells]; System.Array.Fill(_rocks, -100f);
        var stone = new Material(ground); stone.SetFloat("_Rock", 1f); _made.Add(stone); _grounds.Add(stone);
        var r = new System.Random(11);
        float R(float a, float b) => a + (b - a) * (float)r.NextDouble();
        Vector3[] ball = Ball(24, out var tris), rough = Ball(8, out var few); int made = 0;
        void Rock(Vector2 p, float s, float tall, float sunk, float hung = float.NaN)   // hung: a height to hang it at, clear of the water
        {
            float lie = GemsLabGround.Height(p), steep = Mathf.Abs(GemsLabGround.Height(p + new Vector2(0.4f, 0f)) - lie) + Mathf.Abs(GemsLabGround.Height(p + new Vector2(0f, 0.4f)) - lie);
            if (steep > 0.55f && float.IsNaN(hung)) return;   // it would hang on the cliff
            int id = made++ * 17;
            Vector3[] Shape(Vector3[] from)
            {
                var to = new Vector3[from.Length];
                for (int i = 0; i < from.Length; i++)
                {
                    Vector3 b = from[i];
                    float bump = 0.75f + 0.5f * GemsLabGround.Noise(new Vector2(b.x + b.y * 0.7f, b.z - b.y * 0.6f) * 1.7f + new Vector2(id, id)) + 0.16f * GemsLabGround.Noise(new Vector2(b.x - b.y, b.z + b.y) * 5f + new Vector2(id, 3f));
                    to[i] = b * bump;
                }
                return to;
            }
            var rock = Shape(ball); GemsLabGround.Stone(p, out float level);
            var at = new Vector3(p.x, float.IsNaN(hung) ? lie + s * sunk : hung, p.y); var turn = Quaternion.Euler(R(-15f, 15f), R(0f, 360f), R(-15f, 15f)); if (!float.IsNaN(hung)) turn = Quaternion.Euler(3f, 20f, -2f); var scale = new Vector3(s, s * tall, s * R(0.8f, 1.2f));
            Vector2[] Dry(int count) { var d = new Vector2[count]; System.Array.Fill(d, new Vector2(1f, level)); return d; }
            var whole = new GameObject("Rock"); whole.transform.SetParent(transform, false); whole.transform.SetPositionAndRotation(at, turn); whole.transform.localScale = scale;
            var near = Place("Near", whole.transform, rock, Dry(rock.Length), tris, null, stone); var far = Place("Far", whole.transform, Shape(rough), Dry(rough.Length), few, null, stone);
            Levels(whole, 0.004f, (0.14f, near), (0f, far));
            if (float.IsNaN(hung)) _stones.Add((whole.transform, at.y));
            if (float.IsNaN(hung)) foreach (var b in rock)
            {
                Vector3 w = at + turn * Vector3.Scale(b, scale);
                int i = Mathf.FloorToInt((w.x / kRockSize + 0.5f) * kRockCells), j = Mathf.FloorToInt((w.z / kRockSize + 0.5f) * kRockCells);
                if (i >= 0 && j >= 0 && i < kRockCells && j < kRockCells) _rocks[j * kRockCells + i] = Mathf.Max(_rocks[j * kRockCells + i], w.y);
            }
        }
        for (int k = 0, tries = 0; k < 34 && tries < 4000; tries++)
        {
            // along the waterline, a few well out in the bay
            var p = new Vector2(R(-95f, 95f), R(-60f, 60f)); float h = GemsLabGround.Height(p); bool stack = k < 4;
            if (stack ? h > -2.5f || h < -5f : h < -0.9f || h > 0.7f) continue;
            if (stack) Rock(p, R(3.4f, 5f), R(1f, 1.5f), 0.35f); else Rock(p, R(0.4f, 1.9f), R(0.6f, 0.9f), 0.1f);
            k++;
        }
        foreach (var c in GemsLabGround.Courses)   // in and beside the streams
            for (int i = c.endsAtLip ? 6 : 14; i < c.at.Length - 8; i += c.endsAtLip ? 9 : 5)
            {
                Vector2 d = (c.at[i + 1] - c.at[i]).normalized, side = new Vector2(d.y, -d.x) * (r.Next(2) * 2 - 1); bool within = r.Next(3) == 0;
                Rock(c.at[i] + side * c.half[i] * (within ? R(0f, 0.6f) : R(0.95f, 1.5f)), within ? R(0.14f, 0.3f) : R(0.2f, 0.6f), R(0.6f, 0.9f), 0.15f);
            }
        for (int i = 0; i < 13; i++)   // round the plunge pool, not in front of the fall or where the stream leaves
        {
            float a = R(-0.35f, Mathf.PI + 0.35f); if (Mathf.Abs(a - Mathf.PI * 0.5f) < 0.62f) continue;
            Rock(GemsLabGround.Plunge + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (GemsLabGround.PlungeRadius + R(-0.7f, 0.5f)), R(0.25f, 0.75f), R(0.7f, 1f), 0.15f);
        }
        // a flat stone on two others, over the shallows: the water lights it from below
        Vector2 table = new Vector2(-15f, 24f), seaward = new Vector2(0.42f, -0.91f), wide = new Vector2(-seaward.y, seaward.x);
        while (GemsLabGround.Height(table) > -0.45f && table.y > -30f) table += seaward * 0.3f;
        Rock(table + wide * 2.5f, 1.15f, 1.75f, 0.5f); Rock(table - wide * 2.5f, 1.15f, 1.75f, 0.5f); Rock(table, 3.4f, 0.17f, 0f, 2.15f); Table = table;
    }

    // 0..1 to -0.5..0.5, about four times as dense in the middle as at the ends.
    static float Spread(float t) { float x = 2f * t - 1f; return 0.5f * x * (0.5f + 0.5f * x * x); }

    static Vector3[] Ball(int n, out int[] tris)
    {
        var v = new List<Vector3>(); var t = new List<int>(); var at = new Dictionary<Vector3Int, int>();
        int At(Vector3 c)
        {
            var key = Vector3Int.RoundToInt(c * n);
            if (!at.TryGetValue(key, out int i)) { i = v.Count; at.Add(key, i); v.Add(c.normalized); }
            return i;
        }
        for (int f = 0; f < 6; f++)
        {
            Vector3 up = Vector3.zero; up[f / 2] = f % 2 == 0 ? 1f : -1f;
            Vector3 a = new Vector3(up.y, up.z, up.x), b = Vector3.Cross(up, a);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    Vector3 C(int x, int y) => up + a * (2f * x / n - 1f) + b * (2f * y / n - 1f);
                    int p = At(C(i, j)), q = At(C(i + 1, j)), r = At(C(i, j + 1)), s = At(C(i + 1, j + 1));
                    t.Add(p); t.Add(q); t.Add(s); t.Add(p); t.Add(s); t.Add(r);
                }
        }
        tris = t.ToArray(); return v.ToArray();
    }

    // One tile of the land in three grades of detail, each with a skirt round it that hides the cracks between grades.
    sealed class LandTile { public int a, b, tile; public Mesh[] mesh = new Mesh[3]; public Vector3[][] at = new Vector3[3][], nrm = new Vector3[3][]; public Vector2[][] dug = new Vector2[3][]; public bool behind, fresh; }
    float[] _landBare; float _still, _waited; bool _behind;
    Vector3[] _landAt; Vector2[] _landWet, _landDug; int _landRow; readonly List<LandTile> _landTiles = new List<LandTile>(); readonly List<(Transform t, float y)> _stones = new List<(Transform, float)>();
    void Land(Vector3[] v, Vector2[] wet, int row, int a, int b, int tile, Material mat)
    {
        var go = new GameObject("Land"); go.transform.SetParent(transform, false); var r = new Renderer[3]; var of = new LandTile { a = a, b = b, tile = tile }; _landTiles.Add(of);
        for (int grade = 0; grade < 3; grade++)
        {
            var uv = Shape(of, grade, out var p, out var nrm); int w = tile / (1 << grade) + 3; var t = new int[(w - 1) * (w - 1) * 6];
            for (int j = 0, k = 0; j < w - 1; j++) for (int i = 0; i < w - 1; i++) { int o = j * w + i; t[k++] = o; t[k++] = o + w; t[k++] = o + 1; t[k++] = o + 1; t[k++] = o + w; t[k++] = o + w + 1; }
            of.at[grade] = p; of.nrm[grade] = nrm; of.dug[grade] = new Vector2[p.Length]; r[grade] = Place("Grade " + grade, go.transform, p, uv, t, nrm, mat, false); of.mesh[grade] = r[grade].GetComponent<MeshFilter>().sharedMesh;
        }
        Levels(go, 0f, (0.45f, r[0]), (0.18f, r[1]), (0f, r[2]));
    }
    Vector2[] Shape(LandTile of, int grade, out Vector3[] p, out Vector3[] nrm)
    {
        int w = of.tile / (1 << grade) + 3; p = new Vector3[w * w]; nrm = new Vector3[w * w]; var uv = new Vector2[w * w]; Shape(of, grade, p, nrm, null, uv, 0, w - 1, 0, w - 1); return uv;
    }
    // Vertices i0..i1, j0..j1 of a tile.
    void Shape(LandTile of, int grade, Vector3[] p, Vector3[] nrm, Vector2[] dug, Vector2[] uv, int i0, int i1, int j0, int j1)
    {
        int step = 1 << grade, m = of.tile / step + 1, w = m + 2, row = _landRow; var v = _landAt;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int x = of.a + Mathf.Clamp(i - 1, 0, m - 1) * step, y = of.b + Mathf.Clamp(j - 1, 0, m - 1) * step, q = y * row + x, o = j * w + i;
                int x0 = Mathf.Max(x - 1, 0), x1 = Mathf.Min(x + 1, row - 1), y0 = Mathf.Max(y - 1, 0), y1 = Mathf.Min(y + 1, row - 1);
                p[o] = v[q]; if (uv != null) uv[o] = _landWet[q]; if (dug != null) dug[o] = _landDug[q]; nrm[o] = Vector3.Cross(v[y1 * row + x] - v[y0 * row + x], v[y * row + x1] - v[y * row + x0]).normalized;
                if (i == 0 || j == 0 || i == w - 1 || j == w - 1) p[o].y -= 0.25f * step;
            }
    }
    // The ground round p has been dug: bring the land and the stones on it up to date. Only the finest grade at once; the others when the digging stops (Settle).
    // gently: the water did it, a little everywhere: the meshes follow one tile a frame (Freshen).
    void Relay(Vector2 p, float radius, bool gently = false)
    {
        int i0 = _landRow, i1 = -1, j0 = _landRow, j1 = -1;
        for (int i = 0; i < _landRow; i++) { if (Mathf.Abs(_landAt[i].x - p.x) < radius) { i0 = Mathf.Min(i0, i); i1 = i; } if (Mathf.Abs(_landAt[i * _landRow].z - p.y) < radius) { j0 = Mathf.Min(j0, i); j1 = i; } }
        if (i1 < 0 || j1 < 0) return;
        if (_landBare == null || _landBare.Length != _landAt.Length) { _landBare = new float[_landAt.Length]; for (int q = 0; q < _landBare.Length; q++) _landBare[q] = _landAt[q].y; }
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int q = j * _landRow + i; float dug = _water.Dug(new Vector2(_landAt[q].x, _landAt[q].z)); _landAt[q].y = _landBare[q] - dug; _landDug[q].x = Mathf.Clamp01(dug * 4f);
            }
        foreach (var l in _landTiles)
        {
            if (l.a > i1 + 1 || l.a + l.tile < i0 - 1 || l.b > j1 + 1 || l.b + l.tile < j0 - 1) continue;
            if (gently) { l.fresh = true; continue; }
            int w = l.tile + 3; Shape(l, 0, l.at[0], l.nrm[0], l.dug[0], null, Mathf.Clamp(i0 - l.a - 1, 0, w - 1), Mathf.Clamp(i1 - l.a + 3, 0, w - 1), Mathf.Clamp(j0 - l.b - 1, 0, w - 1), Mathf.Clamp(j1 - l.b + 3, 0, w - 1));
            Give(l, 0); l.behind = _behind = true; _still = 0f;
        }
        foreach (var (s, y) in _stones)
        {
            Vector3 at = s.position; var q = new Vector2(at.x, at.z); if (Mathf.Abs(q.x - p.x) > radius || Mathf.Abs(q.y - p.y) > radius) continue;
            at.y = y - _water.Dug(q); s.position = at;   // a stone sinks with the ground under it
        }
    }
    static void Give(LandTile l, int g)
    {
        const UnityEngine.Rendering.MeshUpdateFlags quick = UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds | UnityEngine.Rendering.MeshUpdateFlags.DontValidateIndices; var m = l.mesh[g];
        if (l.behind == false && g == 0) { m.MarkDynamic(); var b = m.bounds; b.Expand(new Vector3(0f, 19f, 0f)); m.bounds = b; }   // no digging goes deeper than 9 m
        m.SetVertices(l.at[g], 0, l.at[g].Length, quick); m.SetNormals(l.nrm[g], 0, l.nrm[g].Length, quick); m.SetUVs(1, l.dug[g], 0, l.dug[g].Length, quick);
    }
    int _next;
    void Freshen()
    {
        for (int k = 0; k < 3 && _water.Reshaped(out Vector2 at, out float half); k++) Relay(at, half, true);
        for (int k = 0; k < _landTiles.Count; k++)
        {
            var l = _landTiles[_next = (_next + 1) % _landTiles.Count]; if (!l.fresh) continue;
            int w = l.tile + 3; Shape(l, 0, l.at[0], l.nrm[0], l.dug[0], null, 0, w - 1, 0, w - 1); Give(l, 0); l.fresh = false; l.behind = _behind = true; return;
        }
    }
    void Settle(float dt)
    {
        if (!_behind) return;
        _still += dt; _waited += dt; if (_still < 0.4f || _waited < 0.25f) return;   // a running stream goes on for minutes: a tile now and then
        _waited = 0f;
        foreach (var l in _landTiles) if (l.behind) { for (int g = 1; g < 3; g++) { int w = l.tile / (1 << g) + 3; Shape(l, g, l.at[g], l.nrm[g], l.dug[g], null, 0, w - 1, 0, w - 1); Give(l, g); l.mesh[g].RecalculateBounds(); } l.behind = false; return; }   // one tile a frame
        _behind = false;
    }

    // Shows each renderer while the thing takes up at least that share of the screen's height; below `gone`, nothing.
    static void Levels(GameObject go, float gone, params (float share, Renderer r)[] of)
    {
        var l = new LOD[of.Length]; for (int i = 0; i < l.Length; i++) l[i] = new LOD(i == l.Length - 1 ? gone : of[i].share, new[] { of[i].r });
        var g = go.AddComponent<LODGroup>(); g.SetLODs(l); g.RecalculateBounds();
    }

    Renderer Place(string name, Transform under, Vector3[] v, Vector2[] uv, int[] t, Vector3[] nrm, Material mat, bool forGood = true)
    {
        var mesh = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, vertices = v, uv = uv, triangles = t };
        if (nrm != null) mesh.normals = nrm; else mesh.RecalculateNormals();
        mesh.uv2 = new Vector2[v.Length];   // not dug; left out, Unity hands the shader the first uv instead
        mesh.RecalculateBounds(); if (forGood) mesh.UploadMeshData(true); _made.Add(mesh);
        var go = new GameObject(name); go.transform.SetParent(under, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = mat; return r;
    }

    void OnDisable() => GrassLabController.PanelAt -= OnPanel;
    void OnDestroy() { foreach (var o in _made) if (o != null) Destroy(o); }

    void Update()
    {
        if (_water == null) return;
        for (int i = 0; i < 7; i++) if (Input.GetKeyDown(KeyCode.Alpha1 + i)) _view = (GemsWater.View)i;
        if (Input.GetKeyDown(KeyCode.P)) _paused = !_paused;
        if (Input.GetKeyDown(KeyCode.H)) _help = !_help;
        if (Input.GetKeyDown(KeyCode.B)) ToBay();
        if (Input.GetKeyDown(KeyCode.G)) ToPool();
        if (Input.GetKeyDown(KeyCode.V)) ToFall();
        if (Input.GetKeyDown(KeyCode.T)) ToBrook();
        if (Input.GetKeyDown(KeyCode.K)) ToKulp();
        if (Input.GetKeyDown(KeyCode.N)) _water.Restart();
        if (Input.GetKeyDown(KeyCode.C)) _water.Capture();
        if (Input.GetKeyDown(KeyCode.M)) _water.correctMirror = !_water.correctMirror;
        if (Input.GetKeyDown(KeyCode.L)) _water.lens = !_water.lens;
        float dt = Mathf.Min(Time.deltaTime, 0.1f); _digDue += dt;
        if ((Input.GetKey(KeyCode.R) || Input.GetKey(KeyCode.X)) && _digDue > 0.015f) { Dig((Input.GetKey(KeyCode.R) ? 1.8f : -1.8f) * Mathf.Min(_digDue, 0.1f)); _digDue = 0f; }
        Blow(); Freshen(); Settle(dt);
        if (Input.GetMouseButtonDown(0) && _held) Throw(_cam.transform.position + _cam.transform.forward * 0.6f, _cam.transform.forward * 9f + Vector3.up * 1.5f);
        _held = Cursor.lockState == CursorLockMode.Locked;   // the click that takes the mouse throws nothing
        if (!_paused) { Swim(dt); Roll(dt); }
        Share();
    }

    // The light the water sends to the ground.
    public void Share()
    {
        _water.view = _view; _water.paused = _paused;
        foreach (var m in _grounds) _water.FillGround(m);
    }

    bool OnPanel(Vector2 at) => _help && _panel.Contains(at);

    void OnGUI()
    {
        if (_water == null) return;
        if (_paused)
        {
            var big = new GUIStyle(GUI.skin.box) { fontSize = 22, alignment = TextAnchor.MiddleCenter };
            GUI.Box(new Rect(Screen.width * 0.5f - 170f, 20f, 340f, 44f), "Water paused - P starts it again", big);
        }
        if (!_help) return;
        _panel = new Rect(10, 10, 450, 874);
        GUI.Box(_panel, GUIContent.none);
        GUI.Label(new Rect(18, 14, 434, 152), $"{_view}   {1f / Mathf.Max(1e-4f, Time.smoothDeltaTime):F0} fps   mirror correction {(_water.correctMirror ? "on" : "off")}   water {(_water.InSight ? "in sight" : _water.LightInSight ? "out of sight, its light is not" : "out of sight")}\n" +
            "Click to look around, Esc frees the mouse. WASD walk, Shift run, Space jump\nF fly (E up, Q down)     Go to: V waterfall  G pool  T brook  K rock pools  B bay\n" +
            "R dig (into a wall too), X build up: water runs in and cuts a bed     Click again: throw a ball\nIn deep water Q dives, E rises, W swims where you look     L lens effects     U a blast of wind\n" +
            "1 water  2 big waves  3 small waves  4 normals  5 depth  6 reflection  7 foam\nP pause   N new waves now   M mirror correction   C recapture   H hide this\nThe sliders change all the water; waves and wind only the sea.");
        int k = 0; var w = _water.waves;
        Row(ref k, "wind (deg)", ref w.windAngle, -180f, 180f); Row(ref k, "wavelength (m)", ref w.medianLength, 2f, 60f);
        Row(ref k, "wave height", ref w.ampOverLen, 0f, 0.05f); Row(ref k, "steepness", ref w.steepness, 0f, 1f);
        Row(ref k, "small waves", ref w.rippleAmpOverLen, 0f, 0.03f); Row(ref k, "small sharpness", ref w.rippleSharpness, 1f, 6f);
        Row(ref k, "wind (m/s)", ref _blow, 0f, 16f); Row(ref k, "wind on water", ref _water.wind, 0f, 2f); Row(ref k, "waves on lakes", ref _water.lakeWaves, 0f, 8f);
        Row(ref k, "wind patches", ref _water.windPatches, 0f, 1f); Row(ref k, "foam", ref _water.foam, 0f, 1.5f);
        Row(ref k, "whitecaps", ref _water.whitecaps, 0f, 1f); Row(ref k, "foam life (s)", ref _water.foamLife, 0.2f, 15f);
        Row(ref k, "splashes", ref _water.splashes, 0f, 2f); Row(ref k, "wake", ref _water.wake, 0f, 2f); Row(ref k, "slop on rocks", ref _water.slop, 0f, 2f); Row(ref k, "sun shafts", ref _water.shafts, 0f, 3f); Row(ref k, "sun glare", ref _water.glare, 0f, 3f); Row(ref k, "water carves", ref _water.erosion, 0f, 3f);
        Row(ref k, "caustics", ref _water.caustics, 0f, 1.5f); Row(ref k, "caustic focus", ref _water.causticFocus, 0.2f, 3f);
        Row(ref k, "caustic colour", ref _water.causticColour, 0f, 1f); Row(ref k, "light off the water", ref _water.bounce, 0f, 2f); Row(ref k, "foam drift (m/s)", ref _water.foamDrift, 0f, 2f);
        Row(ref k, "calm to depth (m)", ref _water.fullWaveDepth, 0.1f, 20f); Row(ref k, "covers at (m)", ref _water.opaqueDepth, 0.05f, 20f);
        GUI.Label(new Rect(18, 172 + k * 26, 434, 22), "Wind and wavelength arrive with each new wave; N applies them at once.");
    }

    static void Row(ref int k, string name, ref float v, float lo, float hi)
    {
        float y = 168 + k++ * 26;
        GUI.Label(new Rect(18, y, 120, 22), name); v = GUI.HorizontalSlider(new Rect(142, y + 6, 220, 18), v, lo, hi); GUI.Label(new Rect(374, y, 70, 22), v.ToString("0.###"));
    }
}
