using System;
using UnityEngine;
using UnityEngine.Rendering;

// Lightning (prepareLightning, boltPath and lightningRay of ShadertoyV9_9/Image.glsl). When and what kind follows from the world's clock alone, so a clock
// that is set gives the same strikes as one that ran. The bolt's path is worked out once per strike here; SkyLightning.hlsl draws it.
public sealed class SkyLightning
{
    public struct Tower { public Vector2 at; public float baseKm, thickKm, scale, strength; }   // at: world km; strength 0..1

    public struct Strike
    {
        public float id, baseKm, coreKm, upperKm, radius, strength;
        public bool ground;                    // a bolt leaves the cloud
        public Vector2 at, source, upper;      // world km
        public bool near, high; public Vector3 foot; // close to the camera: SkyStrike draws the bolt. Where it hits, world m; high: in a tree, not on the ground
    }

    // The flash, that of the whole sky, the channel; how far the leader is, how far the channel has cooled, how much is left of the branches, which stroke it is
    // (0, 1, 2) and how many seconds ago that one began.
    // land: a strike close by, its light on the ground round it: up at once with every stroke, then dying away, so that it is seen for some 0.4 s.
    public struct Shape { public float power, wide, bolt, progress, warm, branch, since, land; public int stroke; }

    public const int Main = 32, Branches = 6, Twigs = 9, Points = Main + 1 + Branches * (Twigs + 1);
    const float kLeader = 0.14f;               // s the leader needs to come down
    const int kSteps = 11;                     // in so many uneven steps
    const float kGap = 1.5f, kSoftGap = 5f;    // least real seconds between two strikes. All flashes of one (three at most) come within 0.4 s: no second has more than three
    const float kNearFlash = 0.08f;            // no more light than this on the scene from a strike close by, as the scene has it: the bolt must stay the brightest thing

    static readonly int kNow = Shader.PropertyToID("_SkyFlash"), kA = Shader.PropertyToID("_SkyFlashA"), kB = Shader.PropertyToID("_SkyFlashB"), kC = Shader.PropertyToID("_SkyFlashC"),
        kD = Shader.PropertyToID("_SkyFlashD"), kE = Shader.PropertyToID("_SkyFlashE"), kBolt = Shader.PropertyToID("_SkyBolt"),
        kF = Shader.PropertyToID("_SkyFlashF"), kG = Shader.PropertyToID("_SkyFlashG"), kH = Shader.PropertyToID("_SkyFlashH");

    public Strike Now => _strike;
    public Shape Light { get; private set; }
    public bool Lit { get; private set; }
    public Vector3 Ground { get; private set; }        // light at the camera, radiance x albedo, before exposure
    public Vector3 ToFlash { get; private set; }
    // For smoke: the flash's light at the camera as Ground, but exposed and not held down when it strikes close by, and where it comes from (world m). 0 between strikes, with reducedFlashes and without lightScene.
    public static (Vector3 light, Vector3 at) Flash { get; private set; }

    Strike _strike;
    readonly Vector4[] _path = new Vector4[Points], _drawn = new Vector4[Points];
    float _age = float.PositiveInfinity, _since = 1e9f;
    double _clock = double.NaN;
    bool _struck, _asked, _askedNear, _clean;
    float _yaw, _half = 0.5f;
    int _askedId;

    // ---- the prototype's dice ----

    static float Frac(float x) => x - Mathf.Floor(x);
    public static float Hash21(float x, float y)
    {
        float a = Frac(x * 0.1031f), b = Frac(y * 0.1030f), c = Frac(x * 0.0973f);
        float d = a * (b + 33.33f) + b * (c + 33.33f) + c * (a + 33.33f);
        a += d; b += d; c += d;
        return Frac((a + b) * c);
    }
    public static float Hash(float id, float channel) => Hash21(id + 13.27f, channel + 91.39f);
    static Vector2 Dice(float id, float channel) => new Vector2(Hash(id, channel) - 0.5f, Hash(id, channel + 39.37f) - 0.5f);

    // ---- one strike ----

    // The number of the interval the clock is in, small enough for the dice.
    public static float Around(float km) => 1f - SkyCelestial.Smooth(20f, 45f, km);      // a storm far off lights its own clouds, not the whole sky
    public static float IdOf(long interval) => (float)(((interval % 4096) + 4096) % 4096) + 91f;    // LIGHTNING_SEED 7 x 13
    // Seconds into its interval at which strike id comes.
    public static float Onset(float id, float interval) => interval * (0.19f + 0.28f * Hash(id, 1f));

    public static Strike Make(float id, in Tower t)
    {
        var s = new Strike { id = id, baseKm = t.baseKm, coreKm = t.baseKm + t.thickKm * 0.34f, upperKm = t.baseKm + t.thickKm * 0.64f, strength = t.strength };
        s.radius = Mathf.Clamp(t.thickKm * 0.30f, 1.4f, 4.5f) * Mathf.Sqrt(t.scale);
        s.ground = Hash(id, 8f) >= 0.39f;
        s.at = t.at + new Vector2(Hash(id, 2f) - 0.5f, Hash(id, 3f) - 0.5f) * (2.8f * t.scale);
        s.source = s.at + Dice(id, 42f) * (s.radius * 0.75f);
        s.upper = s.at + Dice(id, 65f) * (s.radius * 1.6f);
        return s;
    }

    // How bright, age seconds after the return stroke began. dt widens the flash a little at low frame rates, so that none falls between two frames.
    // The bright stroke, one or two weaker ones after it, and the channel that glows on and cools until length (s). id: the dice of the steps and the later strokes. near: close by, it always has all three strokes.
    public static Shape At(float age, float dt, float duration, bool reduced, float length = 0.55f, float id = 0f, bool near = false)
    {
        var o = new Shape();
        if (reduced)
        {
            float u = age / 1.4f;
            if (u <= 0f || u >= 1f) return o;
            float swell = Mathf.Sin(Mathf.PI * u);
            o.power = 0.22f * swell * swell; o.wide = 0.05f * swell * swell;
            return o;
        }
        duration = Mathf.Clamp(duration, 0.018f, 0.1f);
        float width = Mathf.Max(duration, Mathf.Min(0.05f, Mathf.Max(0f, dt) * 1.1f));
        length = Mathf.Clamp(length, 0.2f, 1f);
        if (age < -kLeader || age >= length) return o;
        o.progress = Leader(id, age);
        float a = Step(0f, width * 0.16f, age) * (1f - Step(width * 0.32f, width, age)), second = 0.11f + 0.04f * Hash(id, 701f), third = second + 0.13f + 0.05f * Hash(id, 703f);
        bool two = length - second >= width, three = two && length - third >= width && (near || Hash(id, 707f) < 0.6f);
        float b = (two ? Mathf.Lerp(0.42f, 0.55f, Hash(id, 705f)) * Again(age - second, width) : 0f) + (three ? Mathf.Lerp(0.2f, 0.3f, Hash(id, 709f)) * Again(age - third, width) : 0f);
        o.stroke = three && age >= third ? 2 : two && age >= second ? 1 : 0; o.since = age - (o.stroke == 2 ? third : o.stroke == 1 ? second : 0f);
        float tail = (age - width * 0.75f) / Mathf.Max(0.010f, width * 0.38f);
        o.wide = a + b;
        o.power = a + b + 0.075f * Mathf.Exp(-tail * tail);
        float glows = age < 0f ? 0f : 0.42f * Mathf.Exp(-age / (0.5f * length)) * (1f - Step(0.6f * length, length, age));
        o.bolt = o.power + glows + 0.10f * Step(-kLeader, -0.8f * kLeader, age) * (1f - Step(-0.005f, 0.009f, age));
        o.warm = Step(0.02f, 0.6f * length, age) * glows / Mathf.Max(1e-5f, glows + o.power);
        o.land = Mathf.Max(Dies(age), Mathf.Max(two ? 0.62f * Dies(age - second) : 0f, three ? 0.36f * Dies(age - third) : 0f)) * (1f - Step(0.8f * length, length, age));
        o.branch = age <= 0f ? 1f : Mathf.Exp(-age / 0.05f);
        return o;
    }
    static float Dies(float t) => t < 0f ? 0f : Mathf.Exp(-t / 0.075f);
    // A later stroke, t seconds after it began
    static float Again(float t, float width) => Step(0f, width * 0.15f, t) * (1f - Step(width * 0.25f, width * 0.8f, t));
    // The leader comes down in steps, no two alike: how far it is, 0..1
    public static float Leader(float id, float age)
    {
        float x = Mathf.Clamp01(1f + age / kLeader) * kSteps; int i = Mathf.Min(kSteps - 1, (int)x);
        float At(int n) => n <= 0 ? 0f : n >= kSteps ? 1f : (n + 0.8f * (Hash(id, 721f + n) - 0.5f)) / kSteps;
        return Mathf.Lerp(At(i), At(i + 1), Step(0f, 0.45f, x - i));
    }
    static float Step(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    static Vector2 Noise(float id, float f, float freq, float seed)
    {
        float x = f * freq, i = Mathf.Floor(x), u = x - i;
        return Vector2.LerpUnclamped(Dice(id, seed + i * 2.73f), Dice(id, seed + (i + 1f) * 2.73f), u);
    }
    static Vector4 PathPoint(in Strike s, float f)
    {
        float reach = Mathf.Clamp(s.baseKm * 0.72f, 0.50f, 3f);
        Vector2 lean = Dice(s.id, 14f) * (reach * 0.90f * f);
        Vector2 wander = Noise(s.id, f, 4f, 100f) * (reach * 0.94f) + Noise(s.id, f, 11f, 190f) * (reach * 0.38f) + Noise(s.id, f, 29f, 290f) * (reach * 0.19f);
        Vector2 p = lean + wander * Step(0f, 0.16f, f);
        return new Vector4(p.x, Mathf.Lerp(Mathf.Max(0.03f, s.baseKm - 0.035f), 0.008f, f), p.y, f);
    }
    // Every point of the bolt: x, z km from the strike's place, y altitude, w how far along. The main channel, then the branches.
    public static void Path(in Strike s, Vector4[] to)
    {
        for (int i = 0; i <= Main; i++) to[i] = PathPoint(s, i / (float)Main);
        for (int n = 0; n < Branches; n++)
        {
            int o = Main + 1 + n * (Twigs + 1);
            float seed = 470f + n * 42f, f = 0.055f + n * 0.105f + Hash(s.id, seed) * 0.10f;
            Vector4 start = PathPoint(s, f);
            to[o] = start;
            Vector2 side = (Dice(s.id, seed + 5f) + new Vector2(0.001f, 0.001f)).normalized;
            float stretch = Mathf.Clamp(s.baseKm * 0.56f, 0.40f, 2.30f) * Mathf.Lerp(0.65f, 1.3f, Hash(s.id, seed + 9f));
            float span = Mathf.Min(0.96f - f, Mathf.Lerp(0.24f, 0.61f, Hash(s.id, seed + 12f)));
            for (int j = 0; j < Twigs; j++)
            {
                float t = (j + 1f) / Twigs, g = f + t * span;
                Vector2 bend = Noise(s.id, t, 5f, seed + 15f) * (stretch * 0.33f) + Noise(s.id, t, 11f, seed + 25f) * (stretch * 0.15f);
                Vector2 p = new Vector2(start.x, start.z) + side * (t * stretch) + bend * t;
                to[o + 1 + j] = new Vector4(p.x, Mathf.Max(0.025f, s.baseKm * (1f - g) - 0.035f * (1f - f)), p.y, g);
            }
        }
    }

    // ---- the clock ----

    // A strike whose leader starts in (from, to] on the world's clock: its id. The same whoever asks, however the clock got there.
    public static bool Due(double from, double to, float interval, out float id)
    {
        id = 0f;
        if (!(to > from)) return false;
        for (long k = (long)Math.Floor(to / interval); k >= (long)Math.Floor(from / interval); k--)
        {
            float i = IdOf(k);
            double at = k * (double)interval + Onset(i, interval) - kLeader;
            if (at > from && at <= to) { id = i; return true; }
        }
        return false;
    }
    // Which tower strike id comes from: -1 when the storm is too weak for it.
    public static int Pick(float id, Tower[] towers, int count)
    {
        if (count <= 0) return -1;
        int i = Math.Min(count - 1, (int)(Hash(id, 55f) * count));
        return Hash(id, 77f) < towers[i].strength ? i : -1;
    }

    // near: close to the camera, if there is ground to be found
    public void Trigger(bool near = false) { _asked = true; _askedNear = near; }
    // Where the camera looks, for strikes close to it
    public void Look(Camera cam)
    {
        if (cam == null) return;
        Vector3 a = cam.transform.forward; _yaw = Mathf.Atan2(a.x, a.z); _half = Mathf.Min(1.2f, Mathf.Atan(cam.aspect * Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad)));
    }
    // Where it hits, or where its light is in the cloud: world, m
    public Vector3 Where(float seaLevel) => _strike.near ? _strike.foot : new Vector3(_strike.at.x * 1000f, seaLevel + (_strike.ground ? 8f : _strike.coreKm * 1000f), _strike.at.y * 1000f);

    // True in the frame in which the light comes (for thunder).
    public bool Tick(in SkyFrame f, SkyWeatherSettings s, Tower[] towers, int count, float pixel, SkyStrike close = null, float rain = 0f)
    {
        double before = _clock;
        _clock = f.clock;
        _since += f.dt; _age += f.dt;
        bool soft = s.reducedFlashes, quiet = _since > (soft ? kSoftGap : kGap);
        if (_asked && _since > kGap)
        {
            _asked = false;
            var here = new Vector2(f.camera.x, f.camera.z) * 0.001f;
            int near = -1;
            for (int i = 0; i < count; i++) if (near < 0 || (towers[i].at - here).sqrMagnitude < (towers[near].at - here).sqrMagnitude) near = i;
            var t = near >= 0 ? towers[near] : new Tower { at = here + new Vector2(6f, 11f), baseKm = 1.2f, thickKm = 9f, scale = 1f };
            t.strength = 1f;
            var k = Make(IdOf(++_askedId), t);
            if (_askedNear) Near(ref k, f, s, close, true);
            Begin(k, -kLeader, f, close);
        }
        else if (s.lightning && s.lightningIntensity > 0f && !f.jumped && quiet && Due(before, _clock, Mathf.Max(1f, s.lightningInterval), out float id))
        {
            int i = Pick(id, towers, count);
            // a storm over the camera: now and then it is that one, and close by
            int over = -1;
            if (close != null && close.Ready && Hash(id, 8f) >= 0.39f && SkyStrike.IsNear(id, s.nearStrikes))
                for (int n = 0; n < count; n++) if (Over(towers[n], new Vector2(f.camera.x, f.camera.z) * 0.001f) && Hash(id, 77f) < towers[n].strength) over = n;
            Strike k = over >= 0 ? Make(id, towers[over]) : default;
            if (over >= 0 && Near(ref k, f, s, close, false)) Begin(k, -kLeader, f, close);
            else if (i >= 0) Begin(Make(id, towers[i]), -kLeader, f, close);
        }

        Shape l = At(_age, f.dt, s.flashDuration, soft, s.boltSeconds, _strike.id, _strike.near);
        if (_strike.near) close?.Tick(_age, soft ? default : l, s.boltBrightness * Mathf.Min(1.5f, s.lightningIntensity), rain, f.camera, soft);
        Light = l;
        Lit = Mathf.Max(l.power, l.bolt) >= 0.0015f;
        bool thunder = !_struck && _age >= 0f && _age < 1f;
        if (thunder) _struck = true;
        if (!Lit)
        {
            Ground = Vector3.zero; Flash = default;
            if (!_clean) { Clear(); _clean = true; }
            return thunder;
        }
        _clean = false;
        Publish(f, s, l, pixel);
        return thunder;
    }

    void Begin(in Strike s, float age, in SkyFrame f, SkyStrike close)
    {
        _strike = s; _age = age; _since = 0f; _struck = false;
        if (s.near) close.Begin(s.id, s.foot, f.seaLevel + 1000f * s.baseKm, (s.foot - f.camera).magnitude, s.high); else { close?.Off(); Path(s, _path); }
    }
    static bool Over(in Tower t, Vector2 here) => (t.at - here).magnitude < Mathf.Clamp(t.thickKm * 0.30f, 1.4f, 4.5f) * Mathf.Sqrt(t.scale);
    bool Near(ref Strike k, in SkyFrame f, SkyWeatherSettings s, SkyStrike close, bool asked)
    {
        if (close == null || !close.Ready || !SkyStrike.Find(k.id, f, s.shelter, _yaw, _half, asked, out Vector3 foot, out bool high)) return false;
        Vector2 at = new Vector2(foot.x, foot.z) * 0.001f, move = at - k.at;
        k.near = k.ground = true; k.high = high; k.foot = foot; k.at = at; k.source += move; k.upper += move;
        return true;
    }

    static float Kernel(Vector3 q, float radius)
    {
        float r2 = q.sqrMagnitude / Mathf.Max(0.04f, radius * radius);
        return 0.76f * Mathf.Exp(-r2 * 1.70f) + 0.24f * Mathf.Exp(-r2 * 0.40f) / (1f + r2 * 0.65f);
    }

    void Publish(in SkyFrame f, SkyWeatherSettings s, in Shape l, float pixel)
    {
        ref Strike k = ref _strike;
        float gain = s.lightningIntensity * Mathf.Lerp(0.35f, 1f, k.strength), power = l.power * gain, wide = l.wide * gain;
        double cx = f.camera.x * 0.001, cz = f.camera.z * 0.001;
        var off = new Vector2((float)(k.at.x - cx), (float)(k.at.y - cz));
        wide *= Around(off.magnitude);
        bool bolt = k.ground && !s.reducedFlashes, drawn = bolt && !k.near;
        float open = power, openWide = wide;
        if (k.near)
        {
            float most = (0.018f + 0.072f) * power * s.airGlow * f.exposure, cap = Mathf.Min(1f, kNearFlash / Mathf.Max(1e-6f, most));
            power *= cap; wide *= cap;
        }
        Vector4 box = Vector4.zero; Vector2 to = off.normalized; float front = float.MaxValue;
        if (drawn)
        {
            box = new Vector4(1e9f, -1e9f, 1e9f, -1e9f);
            for (int i = 0; i < Points; i++)
            {
                Vector4 p = _path[i];
                float x = off.x + p.x, z = off.y + p.z, r = 6371f + p.y, q = x * x + z * z;
                _drawn[i] = new Vector4(x, p.y - q / Mathf.Max(1f, r + Mathf.Sqrt(Mathf.Max(0f, r * r - q))), z, p.w);
                // the part of the view it is in, seen towards its foot: only there is it looked for
                float ahead = x * to.x + z * to.y, side = (x * to.y - z * to.x) / Mathf.Max(0.01f, ahead), up = (_drawn[i].y - f.cameraKm) / Mathf.Max(0.01f, ahead);
                front = Mathf.Min(front, ahead); box = new Vector4(Mathf.Min(box.x, side), Mathf.Max(box.y, side), Mathf.Min(box.z, up), Mathf.Max(box.w, up));
            }
            float edge = 0.14f / Mathf.Max(0.01f, front) + 4f * pixel; box += new Vector4(-edge, edge, -edge, edge);
        }
        // lightningGround at the camera
        float spread = 5f + k.baseKm, near = Kernel(new Vector3(off.x, Mathf.Max(0.02f, k.baseKm - 0.025f) - f.cameraKm, off.y), k.radius * 1.8f);
        Vector3 direct = new Vector3(0.66f, 0.78f, 1f) * (s.airGlow * (0.018f / (1f + off.sqrMagnitude / (spread * spread)) + (bolt ? 0.072f * near : 0f))), around = new Vector3(0.0024f, 0.0028f, 0.0035f) * s.wideFlash;
        Ground = direct * power + around * wide;
        Flash = s.lightScene && !s.reducedFlashes ? ((direct * open + around * openWide) * f.exposure, k.near ? k.foot + Vector3.up * 120f : Where(f.seaLevel) + (k.ground ? Vector3.up * (500f * k.baseKm) : Vector3.zero)) : default;
        ToFlash = new Vector3(off.x, k.coreKm - f.cameraKm, off.y).normalized;

        Shader.SetGlobalVector(kNow, new Vector4(Ground.x, Ground.y, Ground.z, power));
        Shader.SetGlobalVector(kA, new Vector4(k.at.x, k.at.y, k.baseKm, k.coreKm));
        Shader.SetGlobalVector(kB, new Vector4(power, wide, k.radius, bolt ? 1f : 0f));
        Shader.SetGlobalVector(kC, new Vector4(k.source.x, k.source.y, k.upper.x, k.upper.y));
        Shader.SetGlobalVector(kD, new Vector4(l.progress, k.near ? 0f : l.bolt * gain, k.upperKm, pixel));
        Shader.SetGlobalVector(kF, box); Shader.SetGlobalVector(kG, new Vector4(l.warm, front > 0.3f && drawn ? 1f : 0f, to.x, to.y));
        Shader.SetGlobalVector(kH, new Vector4(l.branch, l.since < 0f ? 1f : 0f, l.since, l.stroke));
        Shader.SetGlobalVector(kE, new Vector4(s.cloudGlow, s.airGlow, s.wideFlash, s.boltBrightness));
        if (drawn) Shader.SetGlobalVectorArray(kBolt, _drawn);
    }

    // Points where they are drawn, for the offline comparison.
    public Vector4[] Drawn => _drawn;

    public static void Clear()
    {
        Flash = default; foreach (int id in s_all) Shader.SetGlobalVector(id, Vector4.zero);
    }
    static readonly int[] s_all = { kNow, kA, kB, kC, kD, kE, kF, kG, kH };
}
