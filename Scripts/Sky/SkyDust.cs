using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Where a dust storm stands and how thick it is, from the dust of the weather (WeatherMap.dust, gust). A thunderstorm's gust pushes a wall before it: its front is
// followed over the land and runs over the camera. Wind alone blows without a wall: the dust thickens where one stands. Then the front is kept far ahead, out of sight.
// A snowstorm is the same with snow in it (Snow): one at a time, never both. Plain numbers, no scene.
public sealed class DustStorm
{
    public const float Ahead = 12000f, Behind = 24000f, Step = 1500f;      // m the weather is looked at along the wind: past the camera, and where the storm comes from
    public const int Looks = (int)((Ahead + Behind) / Step) + 1;
    const float kEdge = 0.2f, kTall = 1500f, kLow = 900f, kFastest = 80f, kOver = 30f;      // kOver: m/s at which a front runs over the camera, however far behind the weather it is
    public const float kLeast = 4e-4f;      // 1 / m: thinner is no storm

    public Vector2 Along { get; private set; } = new Vector2(1f, 0f);      // the way it runs. It stays while there is dust: all its shapes hang on it
    public float Front { get; private set; }       // m along that, from the world's origin
    public float Strength { get; private set; }    // 0..1
    public float Haze { get; private set; }        // 0..1, what is left in the air after it
    public float Tall { get; private set; }        // m
    public float Clock { get; private set; }       // s since it began
    public bool Wall { get; private set; }         // its front is a place, not only far ahead
    public float Inside { get; private set; }      // 0 before the front .. 1 a kilometre behind it
    public bool Stands => Strength >= 0.01f;
    public bool Any => Strength > 0.01f || Haze > 0.01f;
    // Extinction at the ground, 1 / m: one sees some 20 m at strength 1, 75 at 0.57. A wall seen from before it is thick whatever it holds
    public float Sigma => Mathf.Max(Thin((Snow ? 0.27f : 0.42f) * Mathf.Pow(Strength, Snow ? 2.6f : 3.2f)), Wall ? (Snow ? 0.075f : 0.11f) * Mathf.Pow(Mathf.Clamp01(4f * Strength), 4f) * (1f - Mathf.Clamp01((Front - _at) / 600f)) : 0f);
    static float Thin(float s) => s * Smooth(kLeast, 0.002f, s);      // to nothing where the storm is switched off, or the sky would clear in one step
    public float Here => Inside * Strength;
    // What it is made of: sand or snow. It changes only while there is nothing in the air; by: how much of the old one goes now, 0..1. True: it is of that kind now.
    public bool Snow { get; private set; }
    public bool Become(bool snow, float by)
    {
        if (Snow == snow) return true;
        _want = _much = 0f; _wait = _rush = Called = false; Strength = Mathf.MoveTowards(Strength, 0f, by); Haze = Mathf.MoveTowards(Haze, 0f, by); if (Any) return false;
        Clear(); Snow = snow; return true;
    }
    // Dust so thick that no rain falls in it, 0..1, at a place that far along: from a little before the front on. Drops, wet ground and sand among the particles follow it.
    public float CoverAt(float along) => Smooth(-450f, -30f, Front - along) * Smooth(0.06f, 0.24f, Strength);
    public float Cover => CoverAt(_at);
    // The thin dust that runs ahead of a wall, from 4.5 km on, 0..1. Far behind the front the haze has taken its place.
    public float Veil { get { float gap = _at - Front, k = Smooth(4500f, 600f, gap); return Wall ? k * k * Mathf.Clamp01(4f * Strength) * (1f - Smooth(1000f, 8000f, -gap)) : 0f; } }
    static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    float _at, _want, _to; bool _byHand;      // where the camera is along the way, m; the strength it goes to, and the front

    public void Clear() { Strength = Haze = Inside = Clock = 0f; _risen = 1f; Wall = _byHand = Called = false; }

    // ---- called: a storm put here by a button or by the game. Then the weather's own dust and the 2.5 km of a storm by hand do not count.
    public bool Called { get; private set; }
    public const float Blend = 3f;      // s it takes to be there
    float _gap, _left, _place, _much; bool _wait, _rush;
    // A called wall that is still far off rises out of the ground at the horizon in 10 s and runs fast; nearer it slows to the 30 m/s of all storms. From 4.5 km it takes some 46 s.
    float _risen = 1f;
    public float Sink => 1.9f * kTall * (1f - _risen) * (1f - _risen);      // m it has still to rise; all of it is under the ground at first
    float Runs => Called ? Mathf.Lerp(30f, 220f, Smooth(150f, 3000f, _place - Front)) : 30f;

    // The front stands gap m before the place (m along the wind, from the world's origin) and runs on from there; gap <= 0: the storm is over the place at once. It never jumps: a storm that
    // stands already hurries there, and one that is past goes first. seconds: how long it stays, 0: until it is called off (amount 0).
    public void Call(float amount, float gap, Vector2 place, Vector2 camera, Vector2 wind, float seconds = 0f)
    {
        if (amount <= 0f) { if (Called) { _want = _much = 0f; _wait = false; } return; }
        if (!Stands && !Wall) Turn(wind, camera);
        _much = amount; _gap = gap; _left = seconds; Called = _byHand = true;
        _place = Vector2.Dot(place, Along); _at = Vector2.Dot(camera, Along); _rush = false;
        float to = Goal; _wait = Stands && gap > 0f && Front > to + 1f;       // it is past: it has to go before it can come
        if (_wait) { _want = 0f; return; }
        _want = amount;
        if (Stands) { _rush = Wall && Front < to; return; }
        Begin();
    }
    float Goal => _gap > 0f ? _place - _gap : _place + 1100f;
    void Begin()
    {
        _wait = false; _want = _much; Clock = 0f; Tall = kTall; Wall = _gap > 0f || Mathf.Abs(_place - _at) > 500f; _risen = _gap > 1000f ? 0f : 1f; Front = Wall ? Goal : _at + Ahead; if (!Wall) Tall = kLow;
    }
    void Go(float dt)
    {
        _risen = Mathf.MoveTowards(_risen, 1f, dt / 10f);
        if (_wait) { Strength = Mathf.MoveTowards(Strength, 0f, dt / 2f); if (Strength <= 0f) { Wall = false; Begin(); } return; }
        if (_left > 0f && (_left -= dt) <= 0f) { _left = 0f; _want = _much = 0f; }
        if (_want <= 0f) { Strength = Mathf.MoveTowards(Strength, 0f, dt / 15f * Mathf.Clamp(Strength / 0.4f, 0.25f, 1f)); if (Strength <= 0f) { Called = Wall = false; } }
        else Strength = Mathf.MoveTowards(Strength, _want, dt * Mathf.Max(0.05f, _want) / Blend);
        if (_rush) { Front = Mathf.MoveTowards(Front, Goal, dt * Mathf.Max(150f, 1.2f * (Goal - Front))); if (Front >= Goal - 1f) _rush = false; }
    }

    // In a hurry down to what is wanted (a lab's button for another weather)
    public void Fade(float by) { if (Strength > _want) Strength = Mathf.MoveTowards(Strength, _want, by); if (_want <= 0f) Haze = Mathf.MoveTowards(Haze, 0f, by); }

    // What the weather has: dust and gust at Looks places, the first Ahead before the camera, then Step by Step towards where the storm comes from.
    // camera: world x / z, m; wind: which way it blows. now: no easing.
    public void Read(float[] dust, float[] gust, Vector2 camera, Vector2 wind, bool now)
    {
        _byHand = false; if (now) Clear();
        if (!Stands && !Wall) { Turn(wind, camera); if (!Any) Clock = 0f; }
        _at = Vector2.Dot(camera, Along);
        int cam = Mathf.RoundToInt(Ahead / Step), edge = -1; float here = dust[cam];
        for (int i = 0; i < Looks && edge < 0; i++) if (dust[i] >= kEdge) edge = i;
        bool pushed = false; float behind = 0f;
        if (edge >= 0) for (int i = Math.Max(0, edge - 2); i < Math.Min(Looks, edge + 7); i++) { pushed |= gust[i] > 0.1f; if (i >= edge) behind = Mathf.Max(behind, dust[i]); }
        if (!Wall && pushed && edge > 0 && (Strength < 0.05f || edge > cam)) { Wall = true; Front = _at - Way(dust, edge); Tall = now ? kTall : 150f; }
        if (Wall)
        {
            if (edge < 0) { _want = 0f; _to = Front; }
            else { _to = _at - (edge == 0 ? -Ahead - Step : Way(dust, edge)); _want = Mathf.Lerp(behind, here, Mathf.Clamp01((Front - _at) / 4000f)); }
        }
        else _want = here;
        if (now) { Strength = _want; if (!Wall) { Front = _at + Ahead; Tall = kLow; } Place(); Haze = Mathf.Min(1f, here); }
    }
    // m from the camera to where the storm comes from, at which the dust rises through kEdge
    static float Way(float[] dust, int edge)
    {
        float part = edge == 0 ? 0f : Mathf.Clamp01((kEdge - dust[edge - 1]) / Mathf.Max(1e-4f, dust[edge] - dust[edge - 1]));
        return (edge - 1 + part) * Step - Ahead;
    }
    void Turn(Vector2 wind, Vector2 camera) { if (wind.sqrMagnitude > 0.01f) Along = wind.normalized; _at = Vector2.Dot(camera, Along); Front = _at + Ahead; Tall = kLow; Wall = false; }

    // By hand (labs): a wall from 2.5 km away, then the storm, until it is set to 0 or given back to the world.
    public void ByHand(float amount, Vector2 camera, Vector2 wind)
    {
        if (Called) { _much = Mathf.Max(0f, amount); if (!_wait) _want = _much; _at = Vector2.Dot(camera, Along); return; }
        if (amount > 0f && (!_byHand || Strength < 0.01f)) { Clear(); Turn(wind, camera); Clock = 0f; Wall = true; Front = _at - 2500f; Tall = kTall; Strength = amount; }
        _byHand = true; _at = Vector2.Dot(camera, Along); _want = Mathf.Max(0f, amount);
    }

    // dt: s of the world's clock. camera: world x / z, m
    public void Tick(float dt, Vector2 camera)
    {
        if (_want <= 0.01f && !Stands && !Called) Wall = false;
        if (_want <= 0.01f && !Any && !Called) { Strength = Haze = 0f; return; }
        _at = Vector2.Dot(camera, Along); Clock += dt;
        if (Called) Go(dt);
        else Strength = Mathf.MoveTowards(Strength, _want, dt / (_byHand ? 15f : 40f) * (_want < Strength ? Mathf.Clamp(Strength / 0.4f, 0.25f, 1f) : 1f));      // the last of it goes slowly: there the sky comes back
        if (Wall)
        {
            Front += _rush ? 0f : _byHand ? Runs * dt : Mathf.Clamp(0.12f * (_to - Front), 0f, Mathf.Lerp(kOver, kFastest, (Mathf.Abs(Front - _at) - 300f) / 1200f)) * dt;      // it never runs back
            Tall = Mathf.MoveTowards(Tall, kTall, 25f * dt);
            if (Front - _at > Ahead) Wall = false;
        }
        else { Front = _at + Ahead; Tall = Mathf.MoveTowards(Tall, kLow, 10f * dt); }
        Place();
        float left = Mathf.Clamp01(1.5f * Here); Haze = Mathf.MoveTowards(Haze, left, dt / (left > Haze ? 20f : 150f));
    }
    void Place() => Inside = Mathf.Clamp01((Front - _at) / 1000f);
}

// Dust storms (WEATHER.md says when, SKY.md how they are drawn), owned and ticked by SkyAir. The storm is baked in the frame of its front, a slab a frame, into a
// set that is shown when it is whole; each camera marches the far part at a quarter of its size and the first 300 m into a volume; the composite lays both on, with
// streamers over the ground and grains near the eye (SkyDust.hlsl). Without dust nothing is dispatched and the textures are freed.
public sealed class SkyDust : IDisposable
{
    const int kX = 384, kY = 64, kZ = 64, kSlabs = 8, kSlices = 48;
    const float kLong = 22000f, kHigh = 3200f, kDeep = 2700f, kWind = 20f;

    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int s_on = Id("_SkyDustOn"), s_front = Id("_DustFront"), s_look = Id("_DustLook"), s_haze = Id("_DustHaze"), s_box = Id("_DustBox"), s_boxInv = Id("_DustBoxInv"), s_wind = Id("_DustWind"), s_eye = Id("_DustEye"),
        s_toLight = Id("_DustToLight"), s_sun = Id("_DustSun"), s_sky = Id("_DustSky"), s_small = Id("_DustSmall"), s_line = Id("_DustLine"), s_vol = Id("_DustVol"), s_air = Id("_DustAir"), s_far = Id("_DustFar"), s_farKm = Id("_DustFarKm"),
        s_noise = Id("_DustNoise"), s_noiseOut = Id("_FogNoiseOut"), s_shape = Id("_DustShape"), s_slab = Id("_DustSlab"), s_steps = Id("_DustSteps"), s_lineOut = Id("_LineOut"), s_shapeOut = Id("_ShapeOut"), s_volOut = Id("_VolOut"),
        s_farOut = Id("_FarOut"), s_farKmOut = Id("_FarKmOut"), s_airOut = Id("_AirOut"), s_airDepth = Id("_AirDepth"), s_right = Id("_AirRight"), s_up = Id("_AirUp"), s_forward = Id("_AirForward"), s_size = Id("_AirSize"), s_depthParams = Id("_AirDepthParams"),
        s_airEye = Id("_AirEye"), s_lamps = Id("_DustLamps"), s_lampAt = Id("_DustLampAt"), s_lampLight = Id("_DustLampLight"), s_lampWay = Id("_DustLampWay"), s_land = Id("_DustGroundMap"), s_landAt = Id("_DustGroundAt"), s_snow = Id("_DustSnow");

    static SkyDust s_active;
    // The whirls of the wind (_WindStorm.x, _WindDevils), read by name: without a wind that makes them there are none. Returns how many, in x.
    static readonly int s_windStorm = Id("_WindStorm"), s_windDevils = Id("_WindDevils"), s_devilsOn = Id("_DustDevilsOn"), s_devils = Id("_DustDevils");
    static readonly System.Collections.Generic.List<Vector4> s_list = new System.Collections.Generic.List<Vector4>(24);
    public static Vector4 Devils(Vector4[] to)
    {
        var storm = Shader.GetGlobalVector(s_windStorm); int n = Mathf.Clamp((int)storm.x, 0, 8); if (n > 0) Shader.GetGlobalVectorArray(s_windDevils, s_list);
        if (n == 0 || s_list.Count < 3 * n) return Vector4.zero;
        for (int i = 0; i < to.Length; i++) to[i] = i < 3 * n ? s_list[i] : Vector4.zero;
        return new Vector4(n, 0f, 0f, 0f);
    }
    readonly Vector4[] _devils = new Vector4[24]; Vector4 _devilsOn;
    public static bool Streamers = true;       // the sand that runs along the ground (SkyDust.hlsl); off only to look at the rest, in SkyLab
    // One storm at a time, of sand or of snow. Here, Strength, Cover and RainLeft are of SAND only: in a snowstorm they are as without a storm, so nobody lays sand or stops the snow for it.
    // For wind and whatever else a storm drives: AnyStrength, AnyCover and BlowsAt. Snow alone: Blizzard.
    static bool Sandy => s_active != null && s_active.On && !s_active._storm.Snow;
    static bool Snowy => s_active != null && s_active.On && s_active._storm.Snow;
    public static float AnyStrength => s_active != null && s_active.On ? s_active._storm.Strength : 0f;       // 0..1, wherever its front is
    public static float AnyCover => s_active != null && s_active.On ? s_active._storm.Cover : 0f;              // thick at the camera, 0..1
    public static float BlowsAt(Vector3 world) => s_active != null && s_active.On ? s_active._storm.CoverAt(Vector2.Dot(new Vector2(world.x, world.z), s_active._storm.Along)) : 0f;      // is the storm over that place, 0..1: 1 - RainLeft for either kind
    public static float Blizzard => Snowy ? s_active._storm.Here : 0f;       // snowstorm at the camera, 0..1
    // The snow that falls at a place because of a snowstorm, 0..1, whatever the clouds bring
    public static float SnowAt(Vector3 world) => Snowy ? BlowsAt(world) * Mathf.Clamp01(0.35f + 0.9f * s_active._storm.Strength) : 0f;
    // Dust in the air where the camera is, 0..1.
    public static float Here => Sandy ? s_active._storm.Here : 0f;
    // How much of the sky overhead it hides, 0..1: SkyClouds then saves steps.
    public static float Hides { get; private set; }
    // Thick dust at the camera, 0..1; and what it leaves of the rain and snow at a place of the world.
    public static float Cover => Sandy ? s_active._storm.Cover : 0f;
    public static float RainLeft(Vector3 world) => Sandy ? 1f - BlowsAt(world) : 1f;
    // What a grain in the air sends to the eye, scene brightness; w what the dust takes of it, 1 / m.
    public static Vector4 GrainLight { get; private set; }
    public static float Strength => Sandy ? s_active._storm.Strength : 0f;

    // A sandstorm by order, for the game: its front stands distance m upwind of the place and comes on, fast while it is far, at 30 m/s in the end (4.5 km: some 46 s; 350 m: 12 s); 0: it is over the place in 3 s. It lasts the given seconds, then the weather has the
    // sky again; 0: until CallOff. False: there is no sky that could show it. The weather's own storms are as they were.
    public static bool Summon(Vector3 place, float strength, float distance = 0f, float seconds = 240f) => Order(place, strength, distance, seconds, false);
    // The same with snow: from afar a grey-white curtain. A storm of the other kind goes first, in 2 s. The clouds stay as they are: a clear sky wants cover from whoever calls it.
    public static bool SummonSnow(Vector3 place, float strength, float distance = 0f, float seconds = 240f) => Order(place, strength, distance, seconds, true);
    static bool Order(Vector3 place, float strength, float distance, float seconds, bool snow)
    {
        if (s_active == null || s_active._cs == null) return false;
        s_active._order = (new Vector2(place.x, place.z), Mathf.Clamp01(strength), distance, seconds, snow); s_active._ordered = true; return true;
    }
    public static void CallOff() => Summon(Vector3.zero, 0f);
    (Vector2 place, float strength, float distance, float seconds, bool snow) _order; bool _ordered;

    readonly ComputeShader _cs, _noiseCs;
    readonly int _kLine, _kShape, _kLight, _kMarch, _kAir, _kNoise;
    readonly DustStorm _storm = new DustStorm();
    readonly float[] _dust = new float[DustStorm.Looks], _gust = new float[DustStorm.Looks], _snows = new float[DustStorm.Looks], _snowGust = new float[DustStorm.Looks];
    sealed class Set { public RenderTexture line, vol; public Vector4 box; }
    readonly Set[] _sets = { new Set(), new Set() };
    RenderTexture _shape, _noise;
    int _shown, _slab; bool _baked; float _wait, _clear, _ground, _groundWait; bool _hasGround;
    Vector4 _bakeFront, _bakeLook, _front, _look, _haze, _wind, _toLight, _sun, _sky; float _snow;
    int _steps = 64;

    public bool On { get; private set; }
    public DustStorm Storm => _storm;

    public SkyDust(ComputeShader dust, ComputeShader fog)
    {
        Shader.SetGlobalVector(s_on, Vector4.zero);
        if (dust == null || fog == null) return;
        _cs = dust; _noiseCs = fog; _kNoise = fog.FindKernel("CSNoise");
        _kLine = dust.FindKernel("Line"); _kShape = dust.FindKernel("Shape"); _kLight = dust.FindKernel("Light"); _kMarch = dust.FindKernel("March"); _kAir = dust.FindKernel("Air");
        s_active = this;
    }

    // ---- once a frame -------------------------------------------------------------------------------------------------

    public void Tick(in SkyFrame f, CommandBuffer cmd, SkySystem sky, SkyAirSettings s, float night)
    {
        if (_cs == null || sky == null || s.dustAmount <= 0f) { Off(); return; }
        var weather = sky.Get<SkyWeather>(); var at = new Vector2(f.camera.x, f.camera.z); float clock = Mathf.Clamp(f.worldDt, f.dt, 8f * f.dt);
        var by = weather != null ? SkyHandWeather.Of(f.settings.weather) : new SkyHandWeather { dust = -1f, blizzard = -1f }; float hand = _storm.Snow ? by.blizzard : by.dust, other = _storm.Snow ? by.dust : by.blizzard;
        if (f.jumped && hand < 0f && _storm.Called && !_ordered) _storm.Clear();
        // sand or snow: as ordered, else as set by hand; the weather's own storms run out before the other kind comes (Look)
        bool snow = _ordered ? _order.strength > 0f ? _order.snow : _storm.Snow : hand <= 0f && other > 0f || hand == 0f && other < 0f && !_storm.Any ? !_storm.Snow : _storm.Snow, goes = !_storm.Become(snow, f.jumped ? 1f : f.dt / 2f);
        hand = _storm.Snow ? by.blizzard : by.dust;
        if (goes) _wait = 0f;
        else if (_ordered) { _ordered = false; _storm.Call(_order.strength, _order.distance, _order.place, at, WindAt(f, weather), _order.seconds); }
        if (goes) { }
        else if (hand >= 0f) _storm.ByHand(hand, at, WindAt(f, weather));
        else if (_storm.Called) _wait = 0f;
        else if ((_wait -= f.dt) <= 0f || f.jumped) { _wait = 0.25f; Look(f, weather, at, by); }
        if (weather != null && weather.Hurried && !goes) { if (hand < 0f && _storm.Called) _storm.Call(0f, 0f, at, at, Vector2.zero); _storm.Fade(f.dt / 1.5f); }
        _storm.Tick(_storm.Called ? Mathf.Min(f.dt, 0.1f) : clock, at);
        On = _storm.Any;
        if (!On) { Hides = 0f; _baked = false; _hasGround = false; _land?.Clear(); if ((_clear += f.dt) > 10f) Free(); return; }
        _clear = 0f; Ground(f); Land(f, at); _steps = s.dustSteps;

        float sigma = _storm.Sigma * s.dustAmount, inside = _storm.Inside, strength = _storm.Strength, haze = _storm.Haze;
        bool storm = sigma > 1e-6f;      // not kLeast: Sigma goes to nothing by itself, and one sees through kilometres of it
        _front = new Vector4(_storm.Along.x, _storm.Along.y, _storm.Front, _storm.Tall); _look = new Vector4(sigma, _storm.Clock, kWind, storm ? 1f : 0f);
        float left = 5e-4f * haze, veil = 6e-4f * _storm.Veil * (1f - haze);
        _haze = new Vector4((left + veil) * s.dustAmount, (left * Mathf.Lerp(600f, 300f, inside * Mathf.Clamp01(3f * strength)) + 150f * veil) / Mathf.Max(1e-9f, left + veil), 0.015f - 0.012f * Mathf.Min(sigma, 0.45f), storm ? inside : 0f);
        _wind = new Vector4(_front.x, _front.y, !Streamers ? 0f : Mathf.Clamp01(Mathf.Max(0.35f * haze, Mathf.Clamp01(3f * strength) * Mathf.Lerp(0.25f, 1f, 1f - Mathf.Clamp01((Vector2.Dot(at, _storm.Along) - _storm.Front) / 2000f)))), 0f);
        var field = WindField.Instance; Vector4 mean = field != null ? field.GlobalVector : Vector4.zero; _wind.w = Mathf.Max(3f, new Vector2(mean.x, mean.y).magnitude);      // the wind there is, m/s: streamers bend by what the air near the camera does beside it
        _devilsOn = storm ? Devils(_devils) : Vector4.zero;
        SkyFog.Sunlight(f, sky, night, out _sun, out _toLight); _sky = SkyFog.Skylight(f, night);
        _sun *= 1f - 0.75f * Mathf.Clamp01(sky.Overcast / 0.75f); _snow = _storm.Snow ? 1f : 0f;
        if (_storm.Snow)
        {
            // through so much snow and cloud the sun is a pale spot at most, and no evening red is left: white-grey by day, blue-grey at dusk
            float all = 0.2126f * _sun.x + 0.7152f * _sun.y + 0.0722f * _sun.z; _sun = Vector4.Lerp(_sun, new Vector4(0.96f * all, 1.0f * all, 1.07f * all, _sun.w), 0.95f * Mathf.Clamp01(4f * strength)) * (1f - 0.45f * Mathf.Clamp01(1.5f * strength));
        }
        Hides = 1f - Mathf.Exp(-sigma * inside * (34f + 0.3f * _storm.Tall));

        // as DustSource of SkyDust.hlsl at the camera, with the storm's usual way of the light: grains are hardly lighter or darker than the dust behind them. They have the sun's own light while it lasts, and in the thickest dust they stay as bright as in a weaker storm, or they are lost before the ground
        float deep = Mathf.Max(0f, _storm.Front - Vector2.Dot(at, _storm.Along)), tau = 10f * Mathf.Min(sigma / 0.11f, 1.5f) * Smooth01(Mathf.Clamp01(deep / 300f));
        // before the front the wall may stand between them and the sun: they are in its shade as the ground is, but not so deep that they are lost before it
        float gap = Mathf.Max(0f, Vector2.Dot(at, _storm.Along) - _storm.Front), towards = -(_toLight.x * _storm.Along.x + _toLight.z * _storm.Along.y), shade = 0f;
        if (storm && towards > 0.01f) { float far = gap / towards, up = Mathf.Max(_toLight.y, 0.03f); shade = Mathf.Min(3.5f, 0.02f * Mathf.Max(0f, Mathf.Min(2600f - far, _storm.Tall / up - far))) * Mathf.Min(sigma / 0.11f, 1.5f); tau = Mathf.Max(tau, shade); }
        float open = Mathf.Lerp(0.75f, 1f, Mathf.Exp(-0.3f * shade));
        float skin = Mathf.Exp(-deep / 90f), glow = _haze.z * Mathf.Lerp(0.35f, 1f, Smooth01(Mathf.Clamp01(_toLight.y / 0.4f))) * Mathf.Exp(-0.015f * tau) * Smooth01(Mathf.Clamp01((deep - 60f) / 640f)), foot = Mathf.Max(0.3f, inside);
        Vector3 body = _storm.Snow ? new Vector3(0.80f, 0.83f, 0.86f) : new Vector3(1f, 0.655f, 0.335f), takes = _storm.Snow ? new Vector3(1f, 1f, 1f) : new Vector3(0.62f, 1f, 1.75f), g = Vector3.zero; float grey = 0.2126f * _sky.x + 0.7152f * _sky.y + 0.0722f * _sky.z;
        for (int i = 0; i < 3; i++)
        {
            float b = body[i], inner = 0.27f * b * b * (i == 0 ? 1f : i == 1 ? 0.95f : _storm.Snow ? 1f : 0.7f) * (_storm.Snow ? 1.75f : 1f), outer = 0.52f * open * b * Mathf.Lerp(b, 1f, 0.5f);
            g[i] = _sun[i] * (0.05f * b * Mathf.Exp(-0.35f * takes[i] * tau) + 0.022f * b * foot * Mathf.Exp(-0.13f * takes[i] * tau) + glow * b * Mathf.Lerp(b, 1f, 0.1f)) + Mathf.Lerp(grey, _sky[i], _storm.Snow ? 0.42f : 0.25f) * Mathf.Lerp(inner, outer, skin) * Mathf.Max(0.65f, inside);
        }
        GrainLight = new Vector4(g.x, g.y, g.z, 0.15f * sigma);

        bool lost = Textures(cmd); if (lost) { _baked = false; Show(); }      // haze alone reads them too: a kernel wants all its textures
        if (storm) Bake(cmd, at); else _baked = false;
    }

    static float Smooth01(float x) => x * x * (3f - 2f * x);

    Vector2 WindAt(in SkyFrame f, SkyWeather weather)
    {
        var w = WindSystem.Active;
        if (w != null && w.Sample(f.camera, 800f, out var s) && s.Horizontal.sqrMagnitude > 0.25f) return s.Horizontal;
        Vector3 v = weather != null ? weather.Wind(0) : Vector3.right; return v.sqrMagnitude > 0.01f ? new Vector2(v.x, v.z) : Vector2.right;
    }

    // Dust and gust along the wind, from the weather map of the wind's last update; and snowstorms, which are worked out here (BlizzardWeather). A kind that is set by hand is not asked for.
    void Look(in SkyFrame f, SkyWeather weather, Vector2 at, in SkyHandWeather hand)
    {
        var w = WindSystem.Active; var r = w != null ? w.Latest : null; var map = r != null && r.state != null && w.Model != null ? r.state.weather : null; var wind = WindAt(f, weather);
        float mostSand = 0f, mostSnow = 0f; bool sand = hand.dust < 0f, snows = hand.blizzard < 0f;
        if (map == null) { Array.Clear(_dust, 0, _dust.Length); Array.Clear(_gust, 0, _gust.Length); Array.Clear(_snows, 0, _snows.Length); Array.Clear(_snowGust, 0, _snowGust.Length); }
        else
        {
            var way = _storm.Stands || _storm.Wall ? _storm.Along : wind.normalized;
            for (int i = 0; i < DustStorm.Looks; i++)
            {
                float d = DustStorm.Ahead - i * DustStorm.Step; double mx = w.OriginX + at.x + way.x * d, mz = w.OriginZ + at.y + way.y * d; var model = w.Model;      // not r.req: after a far jump that is still the old place, and its storm would stand here
                var uv = model.frame.UV(mx, mz); var spot = map.At(uv);
                _dust[i] = map.Read(map.dust, spot); _gust[i] = map.Read(map.gust, spot); if (sand) mostSand = Mathf.Max(mostSand, _dust[i]);
                _snows[i] = snows ? BlizzardWeather.Much(map.Read(map.rain, spot), map.Read(map.temperature, spot) - 0.001f * WeatherRules.Lapse * Mathf.Max(0f, model.MapElevation(mx, mz)), r.state.Wind(uv).magnitude, BlizzardWeather.Chance(map.time / model.p.DaySeconds, mx, mz)) : 0f;
                _snowGust[i] = _snows[i] > 0f ? WeatherRules.Smooth(0.25f, 0.6f, -map.Read(map.front, spot)) : 0f; mostSnow = Mathf.Max(mostSnow, _snows[i]);
            }
        }
        if (f.jumped || !_storm.Any) { if (mostSnow > 0.05f && mostSnow > mostSand) _storm.Become(true, 1f); else if (mostSand > 0.01f && mostSand >= mostSnow) _storm.Become(false, 1f); }
        if (_storm.Snow) _storm.Read(_snows, _snowGust, at, wind, f.jumped); else _storm.Read(_dust, _gust, at, wind, f.jumped);
    }

    // The land the storm stands on: under the camera, eased, so a dune does not lift it.
    void Ground(in SkyFrame f)
    {
        if ((_groundWait -= f.dt) > 0f && _hasGround) return;
        _groundWait = 0.5f; var w = WindSystem.Active; var own = WindField.Instance != null ? WindField.Instance.ground : null; float y;
        if (own != null) y = own(f.camera.x, f.camera.z);
        else if (w != null && w.Model != null) y = w.Ground(f.camera.x, f.camera.z) - w.Model.MapElevation(w.OriginX + f.camera.x, w.OriginZ + f.camera.z);
        else y = Physics.Raycast(f.camera + Vector3.up, Vector3.down, out RaycastHit hit, 1000f, ~0, QueryTriggerInteraction.Ignore) ? hit.point.y : f.seaLevel;
        y = Mathf.Min(y, f.camera.y); _ground = _hasGround ? Mathf.Lerp(_ground, y, 0.15f) : y; _hasGround = true;
    }

    // The same for every place near it, for the streamers
    DustGround _land;
    void Land(in SkyFrame f, Vector2 at)
    {
        if (_land == null) { _land = new DustGround(); _land.UseCard(); }
        var w = WindSystem.Active; bool world = w != null && w.Model != null; var own = WindField.Instance != null ? WindField.Instance.ground : null;
        _land.Tick(own ?? (world ? w.SceneGround : null), world ? w.Model : null, world ? w.OriginX : 0.0, world ? w.OriginZ : 0.0, world ? w.TerrainRevision : 0, at, f.dt);
    }

    // ---- the storm, baked ---------------------------------------------------------------------------------------------

    void Bake(CommandBuffer cmd, Vector2 camera)
    {
        if (!_baked) { Begin(camera); for (int i = 0; i < 2 * kSlabs; i++) Slab(cmd, i); _shown ^= 1; _slab = 0; _baked = true; Show(); return; }
        if (_slab == 0) Begin(camera);
        Slab(cmd, _slab);
        if (++_slab < 2 * kSlabs) return;
        _slab = 0; _shown ^= 1; Show();       // the cameras of this frame come after cmd
    }
    void Begin(Vector2 camera)
    {
        // in whole voxels, so nothing swims when the camera walks along the front
        const float cell = kLong / kX; var side = new Vector2(-_storm.Along.y, _storm.Along.x); 
        _bakeFront = _front; _bakeLook = _look; _sets[_shown ^ 1].box = new Vector4(Mathf.Round(Vector2.Dot(camera, side) / cell) * cell, kLong, kDeep, kHigh);
    }
    static Vector4 Inverse(Vector4 box, float sink = 0f) => new Vector4(1f / box.y, 1f / box.w, 1f / box.z, sink);

    void Slab(CommandBuffer cmd, int i)
    {
        var to = _sets[_shown ^ 1]; cmd.SetComputeFloatParam(_cs, s_snow, _snow);
        cmd.SetComputeVectorParam(_cs, s_front, _bakeFront); cmd.SetComputeVectorParam(_cs, s_look, _bakeLook); cmd.SetComputeVectorParam(_cs, s_box, to.box); cmd.SetComputeVectorParam(_cs, s_boxInv, Inverse(to.box));
        cmd.SetComputeVectorParam(_cs, s_toLight, _toLight); cmd.SetComputeFloatParam(_cs, s_slab, i % kSlabs * (kX / kSlabs));
        if (i == 0) { cmd.SetComputeTextureParam(_cs, _kLine, s_noise, _noise); cmd.SetComputeTextureParam(_cs, _kLine, s_lineOut, to.line); cmd.DispatchCompute(_cs, _kLine, 64, 1, 1); }
        if (i < kSlabs)
        {
            cmd.SetComputeTextureParam(_cs, _kShape, s_noise, _noise); cmd.SetComputeTextureParam(_cs, _kShape, s_line, to.line); cmd.SetComputeTextureParam(_cs, _kShape, s_shapeOut, _shape);
            cmd.DispatchCompute(_cs, _kShape, kX / kSlabs / 4, kY / 4, kZ / 4);
        }
        else
        {
            cmd.SetComputeTextureParam(_cs, _kLight, s_shape, _shape); cmd.SetComputeTextureParam(_cs, _kLight, s_volOut, to.vol);
            cmd.DispatchCompute(_cs, _kLight, kX / kSlabs / 4, kY / 4, kZ / 4);
        }
    }
    void Show()
    {
        var s = _sets[_shown]; Shader.SetGlobalTexture(s_line, s.line); Shader.SetGlobalTexture(s_vol, s.vol); Shader.SetGlobalTexture(s_noise, _noise);
    }

    // True: they are new and hold nothing.
    bool Textures(CommandBuffer cmd)
    {
        bool lost = Noise(cmd) | Make(ref _shape, "Sky dust, shape", GraphicsFormat.R16_SFloat, kX, kY, kZ);
        foreach (var s in _sets) lost |= Make(ref s.line, "Sky dust, line", GraphicsFormat.R32G32_SFloat, 512, 1, 0) | Make(ref s.vol, "Sky dust, storm", GraphicsFormat.R16G16_SFloat, kX, kY, kZ);
        return lost;
    }
    bool Noise(CommandBuffer cmd)
    {
        if (!Make(ref _noise, "Sky dust, noise", GraphicsFormat.R16_SFloat, 64, 64, 64)) return false;
        _noise.wrapMode = TextureWrapMode.Repeat; cmd.SetComputeTextureParam(_noiseCs, _kNoise, s_noiseOut, _noise); cmd.DispatchCompute(_noiseCs, _kNoise, 16, 16, 16); return true;
    }
    static bool Make(ref RenderTexture t, string name, GraphicsFormat format, int x, int y, int z)
    {
        if (t != null && t.IsCreated()) return false;
        if (t == null)
        {
            var d = new RenderTextureDescriptor(x, y, format, 0) { enableRandomWrite = true, msaaSamples = 1, useMipMap = false };
            if (z > 0) { d.dimension = TextureDimension.Tex3D; d.volumeDepth = z; }
            t = new RenderTexture(d) { name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        }
        t.Create(); return true;
    }

    // ---- a camera -----------------------------------------------------------------------------------------------------

    // What the composite gets. Default: no dust.
    public struct Result
    {
        public bool on; public TextureHandle far, farKm, air; public Vector4 small, eye; public SkyDust own;
        public void Use(IBaseRenderGraphBuilder b) { if (!on) return; b.UseTexture(far); b.UseTexture(farKm); b.UseTexture(air); }
        public void Set(MaterialPropertyBlock m)
        {
            m.SetVector(s_on, new Vector4(on ? 1f : 0f, 0f, 0f, 0f)); if (!on) return;
            var o = own; m.SetFloat(s_snow, o._snow); var box = o._sets[o._shown].box;
            m.SetVector(s_front, o._front); m.SetVector(s_look, o._look); m.SetVector(s_haze, o._haze); m.SetVector(s_box, box); m.SetVector(s_boxInv, box.y > 0f ? Inverse(box, o._storm.Sink) : Vector4.zero); m.SetVector(s_wind, o._wind);
            m.SetVector(s_devilsOn, o._devilsOn); m.SetVectorArray(s_devils, o._devils); m.SetVector(s_eye, eye); m.SetVector(s_toLight, o._toLight); m.SetVector(s_sun, o._sun); m.SetVector(s_sky, o._sky); m.SetVector(s_small, small);
            m.SetTexture(s_far, (RTHandle)far); m.SetTexture(s_farKm, (RTHandle)farKm); m.SetTexture(s_air, (RTHandle)air);
            m.SetTexture(s_land, o._land != null ? o._land.Texture : Texture2D.blackTexture); m.SetVector(s_landAt, o._land != null ? o._land.Now : Vector4.zero);
        }
    }
    // The point and spot lights that matter most to the dust round the camera, as the land has them
    const int kLamps = 8;
    static int Lamps(NativeArray<VisibleLight> all, Vector3 eye, Vector4[] at, Vector4[] light, Vector4[] way)
    {
        int n = 0; System.Span<float> much = stackalloc float[kLamps];
        for (int i = 0; i < all.Length; i++)
        {
            var l = all[i]; bool spot = l.lightType == LightType.Spot; if (!spot && l.lightType != LightType.Point || l.range < 0.1f) continue;
            Vector4 p = l.localToWorldMatrix.GetColumn(3), c = (Vector4)l.finalColor; float off = Mathf.Max(1f, Vector3.Distance(p, eye) - l.range), k = (c.x + c.y + c.z) * l.range / off; if (off > 250f || k <= 0f) continue;
            int j = n; if (n < kLamps) n++; else { j = 0; for (int q = 1; q < kLamps; q++) if (much[q] < much[j]) j = q; if (much[j] >= k) continue; }
            much[j] = k; float outer = Mathf.Cos(0.5f * Mathf.Deg2Rad * l.spotAngle), inner = Mathf.Cos(0.5f * Mathf.Deg2Rad * (l.light != null ? l.light.innerSpotAngle : 0.7f * l.spotAngle)), scale = 1f / Mathf.Max(0.001f, inner - outer); Vector3 z = l.localToWorldMatrix.GetColumn(2);
            at[j] = new Vector4(p.x, p.y, p.z, 1f / (l.range * l.range)); light[j] = new Vector4(c.x, c.y, c.z, spot ? -outer * scale : 1f); way[j] = new Vector4(z.x, z.y, z.z, spot ? scale : 0f);
        }
        return n;
    }
    sealed class Data { public readonly Vector4[] lampAt = new Vector4[kLamps], lampLight = new Vector4[kLamps], lampWay = new Vector4[kLamps]; public int lamps; public SkyDust own; public Vector4 right, up, forward, size, depthParams, airEye, eye, small; public TextureHandle depth, far, farKm, air; }

    // The view's rays, size and depth as SkyAir has them.
    public Result Record(RenderGraph graph, ContextContainer frameData, Vector4 right, Vector4 up, Vector4 forward, Vector4 size, Vector4 depthParams, Vector4 airEye)
    {
        if (!On || _look.w > 0.5f && !_baked) return default;
        var cd = frameData.Get<UniversalCameraData>(); var res = frameData.Get<UniversalResourceData>();
        int w = Mathf.Max(1, ((int)size.x + 3) / 4), h = Mathf.Max(1, ((int)size.y + 3) / 4), aw = ((int)size.x + 15) / 16, ah = ((int)size.y + 15) / 16; Vector3 at = cd.camera.transform.position;
        using var b = graph.AddComputePass<Data>("Sky dust", out var d);
        TextureDesc T(string name, int x, int y, GraphicsFormat format) => new TextureDesc(x, y) { name = name, format = format, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        var volume = T("Sky dust, air", aw, ah, GraphicsFormat.R16G16B16A16_SFloat); volume.dimension = TextureDimension.Tex3D; volume.slices = kSlices;
        d.own = this; d.right = right; d.up = up; d.forward = forward; d.size = size; d.depthParams = depthParams; d.airEye = airEye; d.eye = new Vector4(at.x, at.y, at.z, _ground); d.small = new Vector4(w, h, aw, ah);
        d.lamps = Lamps(frameData.Get<UniversalLightData>().visibleLights, at, d.lampAt, d.lampLight, d.lampWay);
        d.depth = res.cameraDepthTexture; d.far = graph.CreateTexture(T("Sky dust, far", w, h, GraphicsFormat.R16G16B16A16_SFloat)); d.farKm = graph.CreateTexture(T("Sky dust, far km", w, h, GraphicsFormat.R32_SFloat)); d.air = graph.CreateTexture(volume);
        b.UseTexture(d.depth); b.UseTexture(d.far, AccessFlags.WriteAll); b.UseTexture(d.farKm, AccessFlags.WriteAll); b.UseTexture(d.air, AccessFlags.WriteAll);
        b.UseAllGlobalTextures(true);     // the storm, the noise, the tables of the air
        b.SetRenderFunc(static (Data r, ComputeGraphContext ctx) =>
        {
            var cmd = ctx.cmd; var o = r.own; var cs = o._cs; var box = o._sets[o._shown].box; cmd.SetComputeFloatParam(cs, s_snow, o._snow);
            cmd.SetComputeVectorParam(cs, s_front, o._front); cmd.SetComputeVectorParam(cs, s_look, o._look); cmd.SetComputeVectorParam(cs, s_haze, o._haze); cmd.SetComputeVectorParam(cs, s_wind, o._wind);
            cmd.SetComputeVectorParam(cs, s_box, box); cmd.SetComputeVectorParam(cs, s_boxInv, box.y > 0f ? Inverse(box, o._storm.Sink) : Vector4.zero); cmd.SetComputeVectorParam(cs, s_eye, r.eye); cmd.SetComputeVectorParam(cs, s_small, r.small);
            cmd.SetComputeVectorParam(cs, s_toLight, o._toLight); cmd.SetComputeVectorParam(cs, s_sun, o._sun); cmd.SetComputeVectorParam(cs, s_sky, o._sky); cmd.SetComputeFloatParam(cs, s_steps, o._steps);
            cmd.SetComputeVectorParam(cs, s_right, r.right); cmd.SetComputeVectorParam(cs, s_up, r.up); cmd.SetComputeVectorParam(cs, s_forward, r.forward); cmd.SetComputeVectorParam(cs, s_size, r.size);
            cmd.SetComputeVectorParam(cs, s_depthParams, r.depthParams); cmd.SetComputeVectorParam(cs, s_airEye, r.airEye);
            cmd.SetComputeTextureParam(cs, o._kMarch, s_airDepth, r.depth); cmd.SetComputeTextureParam(cs, o._kMarch, s_farOut, r.far); cmd.SetComputeTextureParam(cs, o._kMarch, s_farKmOut, r.farKm);
            cmd.DispatchCompute(cs, o._kMarch, ((int)r.small.x + 7) / 8, ((int)r.small.y + 7) / 8, 1);
            cmd.SetComputeVectorParam(cs, s_devilsOn, o._devilsOn); cmd.SetComputeVectorArrayParam(cs, s_devils, o._devils);
            cmd.SetComputeFloatParam(cs, s_lamps, r.lamps); cmd.SetComputeVectorArrayParam(cs, s_lampAt, r.lampAt); cmd.SetComputeVectorArrayParam(cs, s_lampLight, r.lampLight); cmd.SetComputeVectorArrayParam(cs, s_lampWay, r.lampWay);
            cmd.SetComputeTextureParam(cs, o._kAir, s_airOut, r.air);
            cmd.DispatchCompute(cs, o._kAir, ((int)r.small.z + 7) / 8, ((int)r.small.w + 7) / 8, 1);
        });
        return new Result { on = true, far = d.far, farKm = d.farKm, air = d.air, small = d.small, eye = d.eye, own = this };
    }

    // ---- life ---------------------------------------------------------------------------------------------------------

    public void Off() { On = false; Hides = 0f; _storm.Clear(); _baked = _hasGround = _ordered = false; _land?.Dispose(); _land = null; Free(); }
    void Free()
    {
        _land?.Dispose(); _land = null; if (_noise == null) return;
        foreach (var t in new[] { _noise, _shape, _sets[0].line, _sets[0].vol, _sets[1].line, _sets[1].vol }) if (t != null) { t.Release(); CoreUtils.Destroy(t); }
        _noise = _shape = null; foreach (var s in _sets) s.line = s.vol = null;
    }
    public void Dispose() { Off(); if (s_active == this) s_active = null; }
}
