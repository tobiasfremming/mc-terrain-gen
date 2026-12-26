using System;
using UnityEngine;
using UnityEngine.Rendering;

// A strike close to the camera (SkyLightning decides when): its place, a path in metres that gets finer towards the ground, and what is drawn of it: channel, light on
// the land, halo, sparks and a puff (Shaders/Sky/SkyStrike.shader). Draws nothing and works nothing out between strikes. The dice are the strike's id; only the place
// needs the camera, as it stood when the leader set out: the same id seen from the same place hits the same spot.
public sealed class SkyStrike
{
    public const int Main = 128, Branches = 14, Twigs = 16, Points = Main + 1 + Branches * (Twigs + 1);
    public const int Puffs = 14;
    const int Glows = Main / 4, Lines = Main + Branches * Twigs, Sparks = 56, All = Puffs + 1 + Glows + Lines + Sparks;      // as in SkyStrike.hlsl
    const float kPuff = 4.5f, kTall = 8f, kThin = 0.15f;     // s the puff lives, m round the place in which something tall draws it, so much dust in the air and there is none

    static readonly int kAt = Shader.PropertyToID("_StrikeAt"), kNow = Shader.PropertyToID("_StrikeNow"), kLook = Shader.PropertyToID("_StrikeLook"), kWind = Shader.PropertyToID("_StrikeWind"),
        kPath = Shader.PropertyToID("_StrikePath"), kFirst = Shader.PropertyToID("_StrikeFirst"), kSrc = Shader.PropertyToID("_Src"), kDst = Shader.PropertyToID("_Dst"), kPart = Shader.PropertyToID("_StrikePart"), kMore = Shader.PropertyToID("_StrikeMore");

    readonly Material _things, _light;
    readonly Vector4[] _path = new Vector4[Points];
    Vector3 _foot, _drift; float _seed, _seen; int _ground; bool _on, _hit;

    public SkyStrike(Shader shader)
    {
        if (shader == null) return;
        _things = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent + 20 };
        _light = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent - 10 };
        _things.SetFloat(kSrc, (float)BlendMode.One); _things.SetFloat(kDst, (float)BlendMode.OneMinusSrcAlpha); _things.SetFloat(kPart, 0f);
        _light.SetFloat(kSrc, (float)BlendMode.DstColor); _light.SetFloat(kDst, (float)BlendMode.One); _light.SetFloat(kPart, 1f);      // what is there already, times the light that comes to it over the light it has
    }
    public void Dispose() { CoreUtils.Destroy(_things); CoreUtils.Destroy(_light); }
    public bool Ready => _things != null;

    // ---- dice ----

    public static bool IsNear(float id, float share) => SkyLightning.Hash(id, 811f) < share;
    // East and north of the camera, m. yaw: where it looks, half: half of what it sees across (rad). Of ten, eight are in view; one in twelve is under 30 m.
    public static Vector2 Away(float id, int attempt, float yaw, float half)
    {
        float c = 821f + 17f * attempt, u = SkyLightning.Hash(id, c), v = SkyLightning.Hash(id, c + 3f), w = 2f * SkyLightning.Hash(id, c + 7f) - 1f;
        float m = u < 0.08f ? Mathf.Lerp(15f, 30f, u / 0.08f) : u < 0.7f ? Mathf.Lerp(30f, 80f, (u - 0.08f) / 0.62f) : Mathf.Lerp(80f, 150f, (u - 0.7f) / 0.3f);
        float a = yaw + (v < 0.8f ? 0.8f * half * w : Mathf.PI * w);
        return new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * m;
    }

    // Main channel from the cloud (0) to the foot (Main), then the branches: metres from the foot, w how far along. Pieces of 0.4 m at the ground, 30 m at the cloud.
    public static void Path(float id, float high, Vector4[] to)
    {
        var lean = new Vector2(SkyLightning.Hash(id, 901f) - 0.5f, SkyLightning.Hash(id, 903f) - 0.5f) * 0.5f;
        float all = Mathf.Pow(1.035f, Main) - 1f;
        for (int i = 0; i <= Main; i++)
        {
            float y = high * (Mathf.Pow(1.035f, Main - i) - 1f) / all; var p = lean * y + Wander(id, y, 0f) + Kink(id, i, 1200f) * (i == Main ? 0f : (0.15f + 2.2f * Mathf.Pow(SkyLightning.Hash(id + 0.713f * i, 1210f), 2.5f)) * (0.035f * y + 0.035f * high / all));      // and a kink at every point, most small, a few larger than their piece
            float w = i / (float)Main; to[i] = new Vector4(p.x, y, p.y, w * w);      // the leader takes its time over the last tens of metres, or nobody sees it come
        }
        for (int n = 0; n < Branches; n++)
        {
            int o = Main + 1 + n * (Twigs + 1), from = Mathf.Clamp(Mathf.RoundToInt(Main * (0.05f + 0.75f * (n + SkyLightning.Hash(id, 911f + n)) / Branches)), 1, Main - 1);
            Vector4 s = to[from]; float turn = 2f * Mathf.PI * SkyLightning.Hash(id, 931f + n), length = Mathf.Min(140f, s.y * Mathf.Lerp(0.3f, 0.75f, SkyLightning.Hash(id, 951f + n)));
            var side = new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)); float steep = Mathf.Lerp(0.35f, 0.9f, SkyLightning.Hash(id, 971f + n));
            for (int j = 0; j <= Twigs; j++)
            {
                float t = j / (float)Twigs; var p = new Vector2(s.x, s.z) + side * (0.7f * length * t) + Wander(id + 7f * (n + 1), length * t, 40f) * 0.8f;
                to[o + j] = new Vector4(p.x, s.y - steep * length * t, p.y, Mathf.Min(0.995f, s.w + 0.2f * t));
            }
        }
    }
    // Kinks of every size from half a metre up, none at 0
    static Vector2 Wander(float id, float y, float channel)
    {
        Vector2 p = Vector2.zero; float size = 0.9f;
        for (int k = 0; k < 7; k++, size *= 2.6f)
        {
            float x = y / size, i = Mathf.Floor(x), c = 1001f + channel + 11f * k;
            p += Vector2.Lerp(Kink(id, i, c), Kink(id, i + 1f, c), x - i) * ((k < 4 ? 0.62f : 0.42f) * size * Mathf.Min(1f, x));
        }
        return p;
    }
    static Vector2 Kink(float id, float i, float c) => new Vector2(SkyLightning.Hash(id + 0.713f * i, c) - 0.5f, SkyLightning.Hash(id + 0.713f * i, c + 5f) - 0.5f);

    // ---- its place ----

    // What may draw a strike to itself without having a collider (trees, Scripts/Wood/TreeStrikes.cs): the strike's id, where it would come down and the camera; gives where it ends instead, null: it does not. Asked as the leader starts; the first that answers has it.
    public static Func<float, Vector3, Vector3, Vector3?> Draws;
    public static bool Asked { get; private set; }      // while Draws is asked: somebody pressed for this strike, it is not the weather's

    // Where strike id comes down round the camera: false where there is no ground to be found, under a roof and in thick dust. Some dozen rays, in this one frame. drawn: something drew it to itself, off the ground.
    public static bool Find(float id, in SkyFrame f, LayerMask shelter, float yaw, float half, bool asked, out Vector3 foot, out bool drawn)
    {
        foot = default; drawn = false;
        if (!asked && Mathf.Max(SkyDust.Here, SkyDust.Blizzard) > kThin) return false;      // sand or driven snow
        var eye = f.camera;
        if (Top(eye.x, eye.z, eye.y, shelter, out float over, out _) && over > eye.y + 12f) return false;      // a cave, a hall
        bool found = false;
        for (int i = 0; i < 4; i++)
        {
            var away = Away(id, i, yaw, half); var p = new Vector3(eye.x + away.x, 0f, eye.z + away.y);
            if (!Ground(ref p, eye.y, shelter)) continue;
            bool seen = !Physics.Linecast(eye, p + Vector3.up * 2f, shelter, QueryTriggerInteraction.Ignore);
            if (!found || seen) foot = p;
            found = true;
            if (seen) break;
        }
        Asked = asked; if (found && Draws != null) foreach (Func<float, Vector3, Vector3, Vector3?> d in Draws.GetInvocationList()) if (d(id, foot, eye) is Vector3 to) { foot = to; drawn = true; break; }
        return found;
    }
    // The tallest thing within a few metres that has a collider; else the ground
    static bool Ground(ref Vector3 p, float eye, LayerMask shelter)
    {
        if (!Top(p.x, p.z, eye, shelter, out float y, out _)) return false;
        Vector3 best = new Vector3(p.x, y, p.z);
        for (int i = 0; i < 12; i++)
        {
            float a = i * 2.39996f, r = kTall * Mathf.Sqrt((i + 1f) / 12f), x = p.x + r * Mathf.Cos(a), z = p.z + r * Mathf.Sin(a);
            if (Top(x, z, eye, shelter, out float h, out bool hit) && hit && h > best.y + 0.6f * r) best = new Vector3(x, h, z);
        }
        p = best; return true;
    }
    static bool Top(float x, float z, float eye, LayerMask shelter, out float y, out bool hit)
    {
        hit = Physics.Raycast(new Vector3(x, eye + 300f, z), Vector3.down, out var at, 600f, shelter, QueryTriggerInteraction.Ignore) && !(at.collider is CharacterController) && at.rigidbody == null;
        y = hit ? at.point.y : SkyWeather.GroundHeight != null ? SkyWeather.GroundHeight(x, z) : float.NaN;
        return !float.IsNaN(y);
    }

    // ---- a strike ----

    // high: it ends in something above the ground, which it leaves alone.
    public void Begin(float id, Vector3 foot, float cloud, float eye, bool high = false)
    {
        _on = Ready; _hit = high; _foot = foot; _seed = id;
        if (!_on) return;
        float snow = high ? 0f : SnowSystem.DepthAt(foot);
        var land = MCChunkManager.Instance != null && MCChunkManager.Instance.worldConfig != null ? MCChunkManager.Instance.worldConfig.EffectiveDensity as BiomeDensityField : null;
        _ground = snow > 1f ? 2 : !high && SandSystem.Softness(land, foot) > 0.05f ? 1 : 0;
        if (snow > 0f) _foot.y += 0.01f * snow;
        _seen = Mathf.Exp(-SkyWeather.FogAt(foot).x * eye / 60f);
        _drift = WindSystem.Active != null && WindSystem.Active.Sample(foot + Vector3.up * 3f, 3f, out var w) ? Vector3.ClampMagnitude(w.velocity, 15f) : Vector3.right;
        Path(id, Mathf.Max(200f, cloud - foot.y), _path);
        _things.SetVectorArray(kPath, _path);
    }

    // soft: for reducedFlashes, only the puff.
    public void Tick(float age, in SkyLightning.Shape l, float gain, float rain, Vector3 camera, bool soft = false)
    {
        if (!_on) return;
        if (age > kPuff) { _on = false; return; }
        if (!_hit && age >= 0f)
        {
            _hit = true;      // a pit melted into the snow, a small crater in sand; each takes only what is its own
            SnowSystem.Press(_foot - Vector3.up * 0.4f, 0.45f, default, 0.1f, 0.05f);
            if (SandSystem.Active != null) SandSystem.Active.Press(_foot, 0.3f, default, 0f, 0.25f);
        }
        float dim = gain * _seen; var now = new Vector4(l.power * dim, l.bolt * dim, l.progress, l.warm); bool lit = l.bolt > 0.0015f;
        var at = new Vector4(_foot.x, _foot.y, _foot.z, age); var look = new Vector4(_seed, _ground, rain, _seen); var bounds = new Bounds(camera, Vector3.one * 6000f);
        int first = age < 0f ? Puffs : 0, count = lit ? age < 0f ? 1 + Glows + Lines : All : Puffs;       // the sparks are out before the channel is, or shortly after
        if (!lit && !soft && age < 1.2f) count = All;
        _things.SetVector(kAt, at); _things.SetVector(kNow, now); _things.SetVector(kLook, look); _things.SetVector(kWind, _drift); _things.SetVector(kMore, new Vector4(l.stroke, l.since, l.branch)); _things.SetFloat(kFirst, first);
        Graphics.RenderPrimitives(new RenderParams(_things) { worldBounds = bounds }, MeshTopology.Triangles, 6, count);
        // on the land each stroke's light dies away slowly enough to be seen (Shape.land); the halo and the channel stay as short as they are
        float land = l.land * Mathf.Min(1f, dim); if (land < 0.002f) return; now.x = land;
        _light.SetVector(kAt, at); _light.SetVector(kNow, now); _light.SetVector(kLook, look);
        Graphics.RenderPrimitives(new RenderParams(_light) { worldBounds = bounds }, MeshTopology.Triangles, 3);
    }
    public void Off() => _on = false;
}
