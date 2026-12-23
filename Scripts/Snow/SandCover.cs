using UnityEngine;

// The sand sandstorms have brought: how much is about, how much of the top is sand, and its colour. Open ground has only a film of it, the rest lies where the wind drops it (SandDrift.hlsl).
// It stays where it fell: the world's weather keeps it for the whole map (WeatherSim), and here a grid of 16 km round the viewer keeps what the storm on the screen has brought, for storms
// by hand or by order are none of the weather's. A place has the more of the two. The rules: WeatherSand. SNOW.md.
public sealed class SandCover
{
    const int N = 64, Rows = 8; const float Cell = 250f;
    readonly Vector2[] _lies = new Vector2[N * N]; readonly Vector2Int[] _of = new Vector2Int[N * N];       // x cm, y how much of its top is sand; which cell of the world
    readonly float[] _rowAt = new float[N], _fellAt = new float[N];     // when a row was done, and how much snow had fallen by then
    int _row; float _clock, _fell, _snow, _asked, _own, _to; bool _some, _more, _known; Vector4 _ground;

    public float Cm { get; private set; }       // about, at the viewer
    public float Top { get; private set; }      // 0..1: what came last lies on top
    // cm that lie on open, windy ground of so much about
    public static float Film(float cm) => cm <= 0f ? 0f : 0.6f * (1f - Mathf.Exp(-cm / 1.5f));

    // storm: SkyDust.Strength; wind m/s, rain 0..1, snow cm at the viewer; hand: cm about everywhere, -1: none; t: seconds of the world's clock at its usual pace; leapt: hours it has been set forward
    public void Tick(SnowSettings s, Vector3 viewer, float storm, float wind, float rain, float snow, float hand, float dt, float t, float leapt, bool jumped)
    {
        WeatherSand.Falls = s.sandFalls; WeatherSand.Most = s.sandMost; WeatherSand.Blown = s.sandBlown; WeatherSand.Washed = s.sandWashed; WeatherSand.Fades = s.sandFades;
        _clock += t + 60f * leapt; _fell += Mathf.Max(0f, snow - _snow); _snow = snow;
        Lay(viewer, storm, wind, rain, snow);
        Vector2 at = hand >= 0f ? new Vector2(hand, 1f) : At(viewer); if (hand < 0f && snow <= 0f && at.x > 0f) at.y = 1f;
        Cm = jumped ? at.x : Mathf.Lerp(Cm, at.x, 1f - Mathf.Exp(-dt / (hand >= 0f ? 0.15f : 1.5f))); if (at.x <= 0f && Cm < 0.01f) Cm = 0f;
        // the colour goes over in seconds, also where one comes from one kind of ground to another
        Top = Cm <= 0f ? 0f : jumped || Cm + snow < 0.05f ? at.y : Mathf.MoveTowards(Top, at.y, 0.25f * dt);
    }

    // What is about at a place: cm, and how much of its top is sand
    public Vector2 At(Vector3 world)
    {
        Vector2 far = SkyWeather.SandAt(world); if (!_some) return far;
        float x = world.x / Cell - 0.5f, z = world.z / Cell - 0.5f; int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(z); x -= i; z -= j;
        Vector2 a = One(i, j), b = One(i + 1, j), c = One(i, j + 1), d = One(i + 1, j + 1); float wa = (1f - x) * (1f - z), wb = x * (1f - z), wc = (1f - x) * z, wd = x * z;
        float cm = a.x * wa + b.x * wb + c.x * wc + d.x * wd; if (cm <= far.x) return far;
        return new Vector2(cm, (a.x * a.y * wa + b.x * b.y * wb + c.x * c.y * wc + d.x * d.y * wd) / cm);
    }
    Vector2 One(int i, int j) { int k = (j & N - 1) * N + (i & N - 1); return _of[k].x == i && _of[k].y == j ? _lies[k] : Vector2.zero; }

    // Some rows a frame, each for the time since its last turn
    void Lay(Vector3 viewer, float storm, float wind, float rain, float snow)
    {
        if (storm <= 0.01f && !_some) { for (int r = 0; r < N; r++) { _rowAt[r] = _clock; _fellAt[r] = _fell; } return; }
        int x0 = Mathf.FloorToInt(viewer.x / Cell) - N / 2, z0 = Mathf.FloorToInt(viewer.z / Cell) - N / 2;
        for (int r = 0; r < Rows; r++)
        {
            int j = _row, z = z0 + (j - z0 & N - 1); float hours = (_clock - _rowAt[j]) / 60f, fell = _fell - _fellAt[j]; _rowAt[j] = _clock; _fellAt[j] = _fell;
            for (int i = 0; i < N; i++)
            {
                int x = x0 + (i - x0 & N - 1), k = j * N + i; ref var v = ref _lies[k]; if (_of[k].x != x || _of[k].y != z) { _of[k] = new Vector2Int(x, z); v = Vector2.zero; }
                float dust = storm > 0.01f ? storm * (1f - SkyDust.RainLeft(new Vector3((x + 0.5f) * Cell, 0f, (z + 0.5f) * Cell))) : 0f;
                if (dust <= 0f && v.x <= 0f) continue;
                WeatherSand.Step(ref v.x, ref v.y, dust, wind, rain, snow, fell, hours); _more |= v.x > 0f;
            }
            if (++_row == N) { _row = 0; _some = _more; _more = false; }
        }
        _some |= _more;
    }

    // Linear albedo: the storm's own, or that of the sand it lies on
    public Vector4 Tint(SnowSettings s, Vector3 viewer, float dt)
    {
        _asked -= dt;
        if (_asked <= 0f || !_known)
        {
            _asked = 0.5f; var w = MCChunkManager.Instance; var f = w != null && w.worldConfig != null ? w.worldConfig.EffectiveDensity as BiomeDensityField : null; float own = Ground(f, viewer, out var c);
            if (own > 0f) _ground = c; _to = own; if (!_known) { _own = own; _known = true; }
        }
        _own = Mathf.MoveTowards(_own, _to, 0.2f * dt); return Vector4.Lerp(s.sandColour.linear, _ground, _own);
    }

    // How much of the ground there is sand by its biomes, and the colour of that sand as SandTerrain has it on the flat: the biome's times the mean of the sand texture
    static float Ground(BiomeDensityField f, Vector3 p, out Vector4 colour)
    {
        colour = Vector4.zero; int n = f != null && f.biomes != null ? Mathf.Min(f.biomes.Length, BiomeDensityField.MaxBiomes) : 0; if (n == 0) return 0f;
        System.Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes]; f.ComputeWeights(p.x, p.z, w, n); float all = 0f, sand = 0f;
        for (int i = 0; i < n; i++)
        {
            var b = f.biomes[i]; if (b == null) continue; all += w[i];
            if (b.surfaceStyle == Biome.SurfaceStyle.Sand || b.surfaceStyle == Biome.SurfaceStyle.DesertMountain) { sand += w[i]; colour += w[i] * (Vector4)b.colorFlat.linear; }
        }
        if (sand <= 1e-4f) return 0f;
        colour = Vector4.Scale(colour / sand, new Vector4(0.89f, 0.76f, 0.58f, 1f)); return sand / Mathf.Max(all, 1e-4f);
    }
}
