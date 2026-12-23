using UnityEngine;

// The thunder towers of the weather by place: where the storm map (SkyWeatherGrid.Cloud, z) has a middle there stands one. It keeps to its storm as that moves,
// grows out of nothing and sinks back into it, so none ever jumps, appears or goes in one frame. SkyClouds draws them, lightning comes out of them.
public sealed class SkyTowers
{
    public const int Most = 8;                              // CL_TOWERS of SkyCloudDensity.hlsl
    public const float Apart = 28f;                         // km between two of them
    const float kBorn = 0.25f, kDies = 0.12f, kReach = 12f; // thunder at which one begins and ends; km round it that it keeps to
    const float kUp = 75f, kDown = 100f, kFollow = 5f;      // s

    public struct Tower
    {
        public Vector2 at;          // world km
        public float grown;         // 0..1
        public float thunder;       // of the weather there, 0..1
        public float seed;          // 0..1, its own shape
        internal Vector2 shift;     // way still to go to its storm's middle
        internal bool ends;
    }

    readonly Tower[] _t = new Tower[Most];
    readonly float[] _soft = new float[SkyWeatherGrid.N * SkyWeatherGrid.N];
    public int Count { get; private set; }
    public Tower this[int i] => _t[i];
    public Vector2 Velocity { get; private set; }           // their mean, km a second of the world

    public void Clear() { Count = 0; Velocity = Vector2.zero; }

    // A new weather map. now: what it has stands there at once, grown.
    public void Read(Vector4[] cloud, Vector2 corner, float size, float stormiest, bool now)
    {
        const int N = SkyWeatherGrid.N;
        if (now) Clear();
        float cell = size / N;
        if (cell <= 0f) return;
        for (int i = 0; i < Count; i++)
        {
            ref Tower t = ref _t[i];
            t.thunder = Middle(cloud, corner, cell, t.at, out Vector2 to);
            t.shift = to - t.at;
            t.ends = t.thunder < kDies;
            // two that met: the smaller one ends
            for (int j = 0; j < Count && !t.ends; j++) if (j != i && !_t[j].ends && (_t[j].at - t.at).sqrMagnitude < 0.4f * Apart * Apart) t.ends = _t[j].grown > t.grown || _t[j].grown == t.grown && j < i;
        }
        if (stormiest < kBorn || Count >= Most) return;
        // the strongest places that have none yet, of the map a little blurred: its top is flat
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int c = y * N + x; float v = cloud[c].z;
                if (v >= kBorn)
                {
                    int a = x > 1 ? c - 2 : c, b = x < N - 2 ? c + 2 : c, d = y > 1 ? c - 2 * N : c, e = y < N - 2 ? c + 2 * N : c;
                    v = 0.4f * v + 0.15f * (cloud[a].z + cloud[b].z + cloud[d].z + cloud[e].z);
                }
                _soft[c] = v;
            }
        while (Count < Most)
        {
            int best = -1; float most = kBorn; Vector2 at = default;
            for (int c = 0; c < _soft.Length; c++)
            {
                if (_soft[c] <= most) continue;
                var p = corner + new Vector2(c % N + 0.5f, c / N + 0.5f) * cell; bool free = true;
                for (int i = 0; i < Count && free; i++) free = (_t[i].at - p).sqrMagnitude > Apart * Apart;
                if (!free) { _soft[c] = 0f; continue; }
                most = _soft[c]; best = c; at = p;
            }
            if (best < 0) return;
            float thunder = Middle(cloud, corner, cell, at, out Vector2 middle);
            _soft[best] = 0f;
            bool near = false;
            for (int i = 0; i < Count; i++) near |= (_t[i].at - middle).sqrMagnitude < 0.6f * Apart * Apart;
            if (!near) _t[Count++] = new Tower { at = middle, thunder = thunder, seed = Mathf.Repeat(middle.x * 0.3719f + middle.y * 0.6173f, 1f), grown = now ? Want(thunder) : 0f };
        }
    }
    static float Want(float thunder) => Mathf.Lerp(0.35f, 1f, SkyCelestial.Smooth(0.15f, 0.55f, thunder));

    // The strongest thunder within reach of a place, and the middle of what is there.
    static float Middle(Vector4[] cloud, Vector2 corner, float cell, Vector2 at, out Vector2 to)
    {
        const int N = SkyWeatherGrid.N;
        float x = (at.x - corner.x) / cell - 0.5f, y = (at.y - corner.y) / cell - 0.5f, r = kReach / cell, sum = 0f, most = 0f; Vector2 mean = default;
        to = at;
        if (x < 0f || y < 0f || x > N - 1f || y > N - 1f) return 0f;       // it left the map
        for (int j = Mathf.Max(0, Mathf.CeilToInt(y - r)); j <= Mathf.Min(N - 1, (int)(y + r)); j++)
            for (int i = Mathf.Max(0, Mathf.CeilToInt(x - r)); i <= Mathf.Min(N - 1, (int)(x + r)); i++)
            {
                float dx = i - x, dy = j - y, near = 1f - (dx * dx + dy * dy) / (r * r);
                if (near <= 0f) continue;
                float v = cloud[j * N + i].z; most = Mathf.Max(most, v * Mathf.Min(1f, 2f * near));
                float w = v * v * near; sum += w; mean += new Vector2(dx, dy) * w;
            }
        if (sum > 1e-5f) to = at + mean * (cell / sum);
        return most;
    }

    // drift: how the weather moves, km a second of the world.
    public void Tick(Vector2 drift, float dt, float worldDt)
    {
        float follow = 1f - Mathf.Exp(-dt / kFollow), clock = Mathf.Clamp(worldDt, dt, 8f * dt); Vector2 way = default;
        int n = 0;
        for (int i = 0; i < Count; i++)
        {
            Tower t = _t[i];
            Vector2 step = t.shift * follow; t.shift -= step; step += drift * worldDt;
            t.at += step; way += step;
            float want = t.ends ? 0f : Want(t.thunder);
            t.grown = Mathf.MoveTowards(t.grown, want, clock / (want > t.grown ? kUp : kDown));
            if (t.ends && t.grown <= 0f) continue;
            _t[n++] = t;
        }
        // the noise of their shape is carried by one drift for all
        if (Count > 0 && worldDt > 0f) Velocity = Vector2.Lerp(Velocity, Vector2.ClampMagnitude(way / (Count * worldDt), 0.08f), 1f - Mathf.Exp(-dt / 20f));
        Count = n;
    }
}
