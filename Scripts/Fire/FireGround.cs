using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Fire on the ground: spilt fuel (Spill, joined to Bottles.Spill), and what a blast sets alight (Blast, called by BlastLink). The rules are in FuelFilm; here it meets the scene: rays, water, rain, wind, the marks it
// leaves (Resources/Fire/FuelMark.shader through GroundLayer), flames, light, smoke, and the heat it gives to everything else (FireHeat.Others). Makes itself when first needed.
//   Flames: the nearest Boxes pools get a small fluid each (a FireSite with flames, no wood); all others the cheap flames of FireSmokeDraw, and one lamp for the nearest of them.
[DefaultExecutionOrder(52)]
public sealed class FireGround : MonoBehaviour
{
    public static int Boxes = 2, MostPools = 14, MostSmall = 32;        // pools with a fluid; pools and marks in all, the oldest burnt-out one goes first; cheap flames
    public static float Within = 24f;                                   // m: no fluid further off
    public static Action<FireSite> made;                                // a build without the Editor's shaders gives them here; else taken from another fire
    const float kWidest = 3.2f;                                         // m: patches further apart are pools of their own

    internal sealed class Pool
    {
        public readonly FuelFilm film = new FuelFilm(); public FireSite site; public float born, away; public Vector3 wind, push; public Bounds box; public bool shown;
        public readonly MaterialPropertyBlock block = new MaterialPropertyBlock(); public readonly Vector4[] at = new Vector4[FuelFilm.Most], up = new Vector4[FuelFilm.Most], how = new Vector4[FuelFilm.Most];
        public void Size() { bool any = false; foreach (var s in film.spots) { var b = new Bounds(s.at, Vector3.one * (3.4f * s.r + 0.1f)); if (any) box.Encapsulate(b); else { box = b; any = true; } } }
    }
    struct Pulse { public Vector3 at; public float L, until, lasts; }      // the short heat of a blast
    struct Due { public Vector3 at; public float when, L, hole, dry; public int seed; }
    static FireGround s_one; static readonly List<Pool> s_pools = new List<Pool>(); static readonly List<Pulse> s_pulses = new List<Pulse>(); static readonly List<Due> s_due = new List<Due>(); static float s_salt;
    static readonly Func<Vector3, float> s_heat = HeatAt; static readonly FuelRay s_ray = Ray; static readonly RaycastHit[] s_hits = new RaycastHit[12];
    static FireGround One { get { if (s_one == null) s_one = FireRoot.New("Fire on the ground").AddComponent<FireGround>(); return s_one; } }
    internal static bool Any { get { foreach (var p in s_pools) if (p.film.Burns) return true; return false; } }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { made = null; s_pools.Clear(); s_pulses.Clear(); s_due.Clear(); FireHeat.Others.Remove(s_heat); s_one = null; }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)] static void Join() { if (Resources.Load<Shader>("Fire/FuelMark") == null) return; Bottles.Spill = Spill; BottleBreak.Marks = false; }
    void OnEnable() { GroundMoved.Settled += Moved; s_one = this; if (!FireHeat.Others.Contains(s_heat)) FireHeat.Others.Add(s_heat); Bottles.Flame += Touched; }
    void OnDisable() { GroundMoved.Settled -= Moved; FireHeat.Others.Remove(s_heat); Bottles.Flame -= Touched; foreach (var p in s_pools) Free(p); s_pools.Clear(); s_pulses.Clear(); s_due.Clear(); if (_lamp != null) CoreUtils.Destroy(_lamp.gameObject); _lamp = null; if (_look != null) CoreUtils.Destroy(_look); _look = null; if (_box != null) CoreUtils.Destroy(_box); _box = null; if (s_one == this) s_one = null; }
    internal static void Clear() { foreach (var p in s_pools) Free(p); s_pools.Clear(); s_pulses.Clear(); s_due.Clear(); if (s_one != null && s_one._lamp != null) s_one._lamp.enabled = false; }
    static void Free(Pool p) { if (p.site != null) CoreUtils.Destroy(p.site.gameObject); p.site = null; }

    // ---- what happens --------------------------------------------------------------------------------------------------------

    // point: on what was hit; normal away from it; way: m/s with which the fuel goes on. Unlit it stays wet for some minutes, until something lights it.
    public static void Spill(Vector3 point, Vector3 normal, Vector3 way, float litres, bool lit)
    {
        if (FireRoot.Quits || !Application.isPlaying || !(litres > 0f) || !Blast.Dry(point)) return; _ = One; Pool p = Near(point, 0.6f) ?? Room(); if (!p.film.Spill(s_ray, point, normal, way, litres, lit, s_salt += 17.7f) && p.film.spots.Count == 0) { s_pools.Remove(p); return; } p.born = Time.time; p.Size();
    }
    // A blast: L the fireball's radius, lasts: s it glows, hole: the crater's radius (m). Called by BlastLink.
    internal static void Heat(Vector3 at, float L, float lasts, float hole, float heave)
    {
        if (FireRoot.Quits || !Application.isPlaying) return; _ = One; lasts = Mathf.Clamp(lasts, 0.6f, 4f); if (s_pulses.Count >= 6) s_pulses.RemoveAt(0); s_pulses.Add(new Pulse { at = at, L = L, until = Time.time + lasts, lasts = lasts }); foreach (var p in s_pools) p.film.Light(at, 1.2f * L);
        // the patches: once the hole is there
        float wet = Mathf.Max(SkyWeather.Wetness, SkyWeather.RainAt(at)); if (wet > 0.45f) return; if (s_due.Count >= 6) s_due.RemoveAt(0); s_due.Add(new Due { at = at, when = Time.time + 0.5f + 0.1f * hole, L = L * (1f + 0.25f * heave), hole = hole, dry = 1f - wet / 0.45f, seed = (int)(s_salt += 17.7f) });
    }
    static void Patches(in Due d)
    {
        int many = Mathf.RoundToInt(Mathf.Clamp(3f + 1.4f * d.L, 3f, 14f) * Mathf.Sqrt(d.dry)); var was = UnityEngine.Random.state; UnityEngine.Random.InitState(d.seed);
        for (int i = 0; i < many; i++)
        {
            float a = 6.2832f * (i + 0.8f * UnityEngine.Random.value) / many, u = UnityEngine.Random.value, r = Mathf.Lerp(Mathf.Max(1.25f * d.hole, 0.35f * d.L), Mathf.Max(1.7f * d.hole, 1.5f * d.L), u * u), size = Mathf.Lerp(0.09f, 0.20f, UnityEngine.Random.value), much = Mathf.Lerp(0.3f, 0.85f, UnityEngine.Random.value); Vector3 from = d.at + new Vector3(Mathf.Cos(a) * r, 1.5f + 0.7f * d.L, Mathf.Sin(a) * r);
            // only where something grows or lies: soil, no snow, not under water
            if (!Ray(from, Vector3.down, 3f + 2f * d.L, out var at, out var n, out var on) || on != FuelOn.Soil || n.y < 0.5f || SnowSystem.DepthAt(at) > 0.02f || !Blast.Dry(at)) continue;
            var p = Near(at, 0.5f) ?? Room(); int more = UnityEngine.Random.Range(1, 4); p.film.Litter(at, n, size, much); for (int k = 1; k < more; k++) { Vector2 o = UnityEngine.Random.insideUnitCircle.normalized * (1.5f * size); if (Ray(at + new Vector3(o.x, 0.4f, o.y), Vector3.down, 0.8f, out var b, out var m, out var bon) && bon == FuelOn.Soil) p.film.Litter(b, m, size * UnityEngine.Random.Range(0.6f, 0.9f), much * UnityEngine.Random.Range(0.4f, 0.9f)); } p.born = Time.time; p.Size();
        }
        UnityEngine.Random.state = was;
    }
    // Water poured or thrown on it.
    public static void Douse(Vector3 point, float reach) { foreach (var p in s_pools) p.film.PutOut(point, reach); }
    void Touched(Vector3 p, float joules, float reach) { if (joules > 50f) foreach (var o in s_pools) o.film.Light(p, reach + 0.05f); }

    // The ground has been dug away or thrown up: what burns there goes with it.
    void Moved(Bounds b) { b.Expand(0.2f); foreach (var p in s_pools) { bool any = false; for (int i = p.film.spots.Count - 1; i >= 0; i--) { var s = p.film.spots[i]; if (!b.Contains(s.at)) continue; if (!Ray(s.at + 0.5f * Vector3.up, Vector3.down, 12f, out var at, out var n, out var on)) { p.film.spots.RemoveAt(i); any = true; continue; } if (Mathf.Abs(at.y - s.at.y) < 0.02f) continue; s.at = at; s.n = n; s.on = on; s.scorch = 0f; any = true; } if (any) p.Size(); } }
    static Pool Near(Vector3 at, float within)
    {
        Pool best = null; float near = within * within; foreach (var p in s_pools) { if (p.film.spots.Count == 0 || p.film.spots.Count >= FuelFilm.Most - 4) continue; float d = p.box.SqrDistance(at); if (d >= near) continue; var b = p.box; b.Encapsulate(at); if (Mathf.Max(b.size.x, b.size.z) > kWidest) continue; near = d; best = p; } return best;
    }
    static Pool Room()
    {
        if (s_pools.Count >= MostPools) { Pool old = null; foreach (var p in s_pools) if (old == null || (p.film.Alive ? 1 : 0) < (old.film.Alive ? 1 : 0) || p.film.Alive == old.film.Alive && p.born < old.born) old = p; Free(old); s_pools.Remove(old); }
        var n = new Pool { born = Time.time, away = 1e3f }; s_pools.Add(n); return n;
    }
    // Whatever stands still: things that fly or lie about loose are no ground, nor is whoever walks there.
    static bool Ray(Vector3 from, Vector3 way, float far, out Vector3 at, out Vector3 n, out FuelOn on)
    {
        int c = Physics.RaycastNonAlloc(from, way, s_hits, far, ~0, QueryTriggerInteraction.Ignore), g = -1; for (int i = 0; i < c; i++) { var h = s_hits[i]; if (h.distance <= 0f || h.collider is CharacterController || h.collider.attachedRigidbody != null) continue; if (g < 0 || h.distance < s_hits[g].distance) g = i; }
        at = n = default; on = default; if (g < 0) return false; at = s_hits[g].point; n = s_hits[g].normal; on = On(at, n, s_hits[g].collider); return true;
    }
    static FuelOn On(Vector3 at, Vector3 n, Collider c)
    {
        if (n.y < 0.35f || c.GetComponentInParent<BreakThing>() != null) return FuelOn.Stone; if (!GroundBreak.StuffAt(at, out var s)) return FuelOn.Soil; return s.kind == GroundKind.Rock ? FuelOn.Stone : s.kind == GroundKind.Sand || s.kind == GroundKind.Gravel ? FuelOn.Sand : FuelOn.Soil;
    }

    // ---- its heat, for everybody (FireHeat.Others) ------------------------------------------------------------------------------

    public static float HeatAt(Vector3 p)
    {
        float sum = 0f; for (int i = 0; i < s_pools.Count; i++) { var o = s_pools[i]; if (o.film.Burns && (o.film.Heart - p).sqrMagnitude < 400f) sum += o.film.HeatAt(p, o.wind); }
        for (int i = 0; i < s_pulses.Count; i++)
        {
            var b = s_pulses[i]; Vector3 to = p - b.at; float d = to.magnitude; if (d > 2f * b.L || Time.time >= b.until) continue; float k = d < b.L ? 1f : Mathf.Pow(b.L / d, 3f); k *= Mathf.Clamp01(2f * (b.until - Time.time) / b.lasts);
            // not through a wall; what stands close before the thing is the thing
            Vector3 from = b.at + Vector3.up * (0.2f * b.L), way = p - from; float far = way.magnitude; if (k < 0.02f || far > 0.6f && Physics.Raycast(from, way / far, far - 0.4f, ~0, QueryTriggerInteraction.Ignore)) continue; sum += 60e3f * k;
        }
        return Mathf.Min(sum, 60e3f);
    }
    static readonly Func<Vector3, bool> s_under = p => !Blast.Dry(p);

    // ---- every frame --------------------------------------------------------------------------------------------------------------

    float _tick; int _round; Light _lamp; static readonly Comparison<Pool> s_near = (a, b) => a.away.CompareTo(b.away); readonly List<Pool> _order = new List<Pool>();
    void Update()
    {
        using var clocked = BlastClock.Of("FireGround.Update");
        float dt = Mathf.Min(Time.deltaTime, 0.1f); if (!(dt > 0f)) return; for (int i = s_due.Count - 1; i >= 0; i--) if (Time.time >= s_due[i].when) { var d = s_due[i]; s_due.RemoveAt(i); Patches(d); }
        for (int i = s_pulses.Count - 1; i >= 0; i--) if (Time.time >= s_pulses[i].until) s_pulses.RemoveAt(i); if (s_pools.Count == 0) return;
        var cam = Camera.main; Vector3 eye = cam != null ? cam.transform.position : Vector3.zero; _tick += dt; bool step = _tick >= 0.1f; float by = Mathf.Min(_tick, 0.2f); if (step) { _tick = 0f; _round++; }
        for (int i = s_pools.Count - 1; i >= 0; i--)
        {
            var p = s_pools[i]; var f = p.film; p.push = Vector3.Lerp(p.push, FireWind.Blast(f.Heart), 1f - Mathf.Exp(-dt / 0.05f)); p.away = (f.Heart - eye).magnitude; if (!step) { if (f.Burns) Smoke(p, dt); continue; }
            if ((_round + i) % 5 == 0) { f.Feel(s_ray); if (f.spots.Count == 0) { Free(p); s_pools.RemoveAt(i); continue; } p.Size(); } if (!f.Alive) continue;
            Vector3 w = FireWind.At(FireWind.Scene(f.Heart), FireWind.Lab, Vector3.zero, 0.5f, f.Heart + Vector3.up * 0.4f, f.Heart.y, Time.time); w.y = 0f; p.wind = w; int many = f.spots.Count;
            // what others give it is asked twice a second: they are few, and not in a hurry
            f.Step(by, s_ray, !f.Burns && (_round + i) % 5 == 0 ? s_warm : null, s_under, Mathf.Max(SkyWeather.RainAt(f.Heart), LabRain()), w.magnitude); if (f.spots.Count != many) p.Size(); if (f.Burns) Smoke(p, dt);
        }
        if (Any) FireRenderer.Attach(); Flames(step); Marks();
    }
    static readonly Func<Vector3, float> s_warm = p => 5f * Mathf.Max(0f, FireHeat.At(p, true) - 6e3f) + 6e3f;       // for the five steps between two questions
    static FlameLab s_lab; static float s_labAt; static float LabRain() { if (s_lab == null && Time.unscaledTime > s_labAt) { s_labAt = Time.unscaledTime + 3f; s_lab = FindFirstObjectByType<FlameLab>(); } return s_lab != null ? s_lab.rain : 0f; }

    static void Smoke(Pool p, float dt)
    {
        var f = p.film; if (f.Kilowatt < 3f || p.away > 400f) return; bool litter = f.spots[0].litter; float kw = litter ? f.Kilowatt : 0.35f * f.Kilowatt, size = 0.3f * Mathf.Max(p.box.size.x, p.box.size.z); Vector3 at = f.Heart + Vector3.up * (0.35f + 0.5f * Mathf.Clamp01(f.Kilowatt / 200f)); if (!litter) { FireSmoke.Feed(at, kw, size, SmokeKind.Dark, dt, f.Kilowatt); return; }
        // dry litter: hardly any smoke, a wisp that comes up slowly
        var kind = new Vector3(0.70f, 0f, 0.30f); FireSmoke.Feed(at, kw, size, kind, FireSmoke.CoversOf(kw, kind) * 0.12f * Mathf.Clamp01((Time.time - p.born) / 2f), FireWind.Lab, 0.5f, at.y - 3f, Vector3.zero, at);
    }

    void Flames(bool step)
    {
        _order.Clear(); foreach (var p in s_pools) if (p.film.Burns) _order.Add(p); else if (p.site != null) { p.site.flames.Clear(); if (!p.site.enabled || p.site.Fluid == null) Free(p); }
        // one that has its fluid is a little nearer than it is: two do not take it from each other
        foreach (var p in _order) p.away -= p.site != null ? 3f : 0f; _order.Sort(s_near); int given = 0; Pool small = null;
        foreach (var p in _order)
        {
            bool box = given < Boxes && p.away < Within && FireFluid3D.Ready(Fluid()); if (box) given++; else { if (p.site != null) Free(p); small ??= p; continue; }
            if (p.site == null) p.site = Site(p); else if (!step) continue; var s = p.site; s.wind = FireWind.Lab; s.rain = LabRain(); s.flames.Clear(); s.walls.Clear(); s.lampOff = 0.6f * new Vector3(p.film.Off.x, 0f, p.film.Off.z);
            foreach (var o in p.film.spots) { if (o.flame < 0.02f) continue; Vector3 a = Vector3.Cross(o.n, Mathf.Abs(o.n.x) < 0.7f ? Vector3.right : Vector3.forward).normalized * (0.55f * o.r), at = o.at + o.n * (o.n.y < 0.5f ? 0.07f : 0.02f); if (o.n.y < 0.5f) { Vector3 b = o.at - 0.3f * o.n; s.walls.Add(FireFluid3D.Shape.Solid(b, b + Vector3.ProjectOnPlane(Vector3.up, o.n) * 0.6f, 0.3f)); } s.flames.Add(new FireFlame { a = at - a, b = at + a, radius = (o.litter ? 0.28f : 0.42f) * o.r, flame = o.flame }); } s.Changed();
        }
        Lamp(small);
    }
    static ComputeShader Fluid() { foreach (var s in FireSite.All) if (s.fluidShader != null) return s.fluidShader; if (s_one._shader == null) { s_one._shader = s_one.Probe(); } return s_one._shader; }
    ComputeShader _shader; bool _probed;
    ComputeShader Probe()
    {
        if (_probed) return null; _probed = true; var go = FireRoot.New("Fire shaders"); go.SetActive(false); var s = go.AddComponent<FireSite>(); s.lit = false; s.lamp = s.smokes = false; made?.Invoke(s); go.SetActive(true); var cs = s.fluidShader; _march = s.marchShader; _over = s.compositeShader; CoreUtils.Destroy(go); return cs;
    }
    const float kFlare = 0.8f;      // s in which the fluid of a pool takes over from the cheap flames
    ComputeShader _march; Shader _over;

    // ---- made ready at the start of a scene (FireBlast.Warm), a little in each picture ------------------------------------------------------

    // The driver makes a shader ready when it first runs. All that a fire on the ground needs comes together a second after the first blast, which then stood still for two.
    internal static System.Collections.IEnumerator Warm(RenderTexture to, Func<bool> busy)
    {
        if (FireRoot.Quits) yield break; var one = One; ComputeShader cs = null, march = null; Shader over = null;
        for (int i = 0; i < 60; i++)
        {
            cs = Fluid(); march = one._march; over = one._over; foreach (var s in FireSite.All) { if (march == null) march = s.marchShader; if (over == null) over = s.compositeShader; }
            if (cs == null) yield break; if (FireFluid3D.Ready(cs)) break; yield return new WaitForSecondsRealtime(0.5f); if (one == null) yield break;
        }
        if (!FireFluid3D.Ready(cs)) yield break; var cmd = new CommandBuffer { name = "Fire, made ready" }; RenderTexture New(int w, int h, RenderTextureFormat f) { var t = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear) { enableRandomWrite = true, hideFlags = HideFlags.HideAndDontSave }; t.Create(); return t; }
        var fluid = new FireFluid3D(cs, Vector3.zero, new Vector3Int(8, 8, 8), Vector3.one * 0.05f, 2, null); RenderTexture table = New(256, 16, RenderTextureFormat.ARGBFloat), fire = New(8, 8, RenderTextureFormat.ARGBHalf), far = New(8, 8, RenderTextureFormat.RFloat);
        try
        {
            for (int k = 0; k < FireFluid3D.Kernels; k++) { while (busy()) yield return null; if (fluid.Lost) yield break; cmd.Clear(); fluid.Warm(cmd, k); Graphics.ExecuteCommandBuffer(cmd); FireBlast.Did("fire kernel " + k); yield return null; yield return null; }
            if (march != null && over != null) for (int k = 0, tries = 0; k < 3 && tries < 60; tries++) { while (busy()) yield return null; if (fluid.Lost) yield break; cmd.Clear(); if (FireRenderer.Warm(cmd, march, over, fluid, to, table, fire, far, k)) { Graphics.ExecuteCommandBuffer(cmd); FireBlast.Did("fire picture " + k); k++; yield return null; yield return null; } else yield return new WaitForSecondsRealtime(0.5f); }
        }
        finally { fluid.Dispose(); cmd.Release(); foreach (var t in new[] { table, fire, far }) { t.Release(); CoreUtils.Destroy(t); } }
        // then the whole of it as it really runs, before the eye but with nothing to see: a mark, and a fire without light
        var cam = Camera.main; if (cam == null || one == null) yield break; Vector3 at = cam.transform.position + 3f * cam.transform.forward; if (one.Look()) for (int i = 0; i < 6; i++) { FireBlast.Did("fuel mark"); GroundLayer.Show(); var m = new MaterialPropertyBlock(); m.SetFloat(k_n, 0f); Graphics.RenderMesh(new RenderParams(one._look) { matProps = m, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, one._box, 0, Matrix4x4.TRS(at, Quaternion.identity, Vector3.one * 0.1f)); yield return null; }
        if (one == null) yield break; var film = new Pool(); film.film.Litter(at, Vector3.up, 0.1f, 0.5f); film.film.Step(0.1f, null, null, null, 0f, 0f); film.Size(); one._shader = one._shader != null ? one._shader : cs; one._march = one._march != null ? one._march : march; one._over = one._over != null ? one._over : over;
        var fake = one.Site(film); fake.lamp = false; fake.look = new FireLook { brightness = 0f, hides = 0f, smoke = 0f }; fake.flames.Add(new FireFlame { a = at, b = at + 0.1f * Vector3.right, radius = 0.05f, flame = 0.5f }); fake.Changed(); FireBlast.Did("a whole fire"); for (int i = 0; i < 60 && fake != null && (fake.Fluid == null || i < 12); i++) yield return null; if (fake != null) CoreUtils.Destroy(fake.gameObject);
    }
    // As the fires on trees: in the open air, so that nobody takes it for a fireplace and lays wood on it.
    FireSite Site(Pool p)
    {
        var go = new GameObject("Fuel fire"); go.SetActive(false); go.transform.SetParent(transform, false); go.transform.position = new Vector3(p.film.Heart.x, p.box.min.y + 0.1f, p.film.Heart.z); var s = go.AddComponent<FireSite>(); s.fluidShader = _shader; s.marchShader = _march; s.compositeShader = _over; made?.Invoke(s);
        s.quality = FireQuality.Low; s.onGround = false; s.above = 0.1f; s.lit = false; s.smokes = false; s.box = new Vector3(Mathf.Max(1.5f, p.box.size.x + 0.5f), 1.9f, Mathf.Max(1.5f, p.box.size.z + 0.5f)); s.cover = 0.75f; s.rate = 30; s.lampShadows = false; s.lampRange = 18f; s.lampStrength = 0.45f; s.tooFar = Within + 8f; s.flare = kFlare; go.SetActive(true); return s;
    }
    // One lamp for the nearest pool that has no fluid to measure its light.
    void Lamp(Pool p)
    {
        float light = p != null && p.away < 120f ? 0.35f * Mathf.Min(3f, p.film.Kilowatt / 60f) : 0f; if (light < 2e-3f) { if (_lamp != null) _lamp.enabled = false; return; }
        if (_lamp == null) { _lamp = FireRoot.New("Ground fire light").AddComponent<Light>(); _lamp.type = LightType.Point; _lamp.shadows = LightShadows.None; _lamp.color = new Color(1f, 0.45f, 0.15f).gamma; _lamp.range = 14f; }
        FireEye.Look(); _lamp.enabled = true; _lamp.transform.position = p.film.Heart + Vector3.up * 0.4f + p.film.Off * 0.4f; _lamp.intensity = light / Mathf.PI * FireEye.Opens(FireEye.Scene, light) / FireEye.Exposure * (0.85f + 0.3f * FireNoise.At(Time.time * 6f, 4.2f, 0f));
    }
    // The cheap flames, for FireSmokeDraw: into 'to' from 'from' on; back: how many.
    internal static int Small(FireSparks.Spark[] to, int from)
    {
        int n = 0, most = Mathf.Min(MostSmall, to.Length - from); foreach (var p in s_pools)
        {
            if (!p.film.Burns) continue; float left = p.site != null && p.site.Fluid != null ? 1f - Mathf.SmoothStep(0f, 1f, p.site.Age / kFlare) : 1f; if (left < 0.02f) continue; for (int i = 0; i < p.film.spots.Count; i++) { var s = p.film.spots[i]; if (s.flame < 0.03f) continue; if (n >= most) return n; float half = 0.5f * p.film.High(i) * Mathf.Sqrt(left); to[from + n++] = new FireSparks.Spark { at = s.at + (s.n.y < 0.5f ? 0.08f : 0f) * s.n + Vector3.up * (0.85f * half), size = half, go = p.wind + p.push, heat = 2f + Mathf.Repeat(0.137f * i + p.born, 1f) }; }
        }
        return n;
    }

    // ---- the marks: wet fuel, scorched ground -------------------------------------------------------------------------------------------

    Material _look; Mesh _box; static readonly int k_n = Shader.PropertyToID("_SpotCount"), k_at = Shader.PropertyToID("_SpotAt"), k_up = Shader.PropertyToID("_SpotUp"), k_how = Shader.PropertyToID("_SpotHow");
    bool Look()
    {
        if (_look == null) { var sh = Resources.Load<Shader>("Fire/FuelMark"); if (sh == null || !sh.isSupported) return false; _look = CoreUtils.CreateEngineMaterial(sh); }
        if (_box == null)
        {
            _box = new Mesh { name = "Box", hideFlags = HideFlags.HideAndDontSave }; var v = new Vector3[8]; for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, (i >> 2) - 0.5f); _box.vertices = v;
            _box.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 }; _box.RecalculateBounds();
        }
        return true;
    }
    void Marks()
    {
        if (!Look()) return; GroundLayer.Show(); foreach (var p in s_pools)
        {
            int n = 0; foreach (var s in p.film.spots) { float wet = s.litter ? 0f : Mathf.Clamp01(s.fuel / 0.3f), stain = Mathf.Max(s.scorch, 0.25f * s.spilt * Mathf.Clamp01(s.fuel / 0.1f)); if (wet < 0.01f && stain < 0.01f) continue; p.at[n] = new Vector4(s.at.x, s.at.y, s.at.z, s.r); p.up[n] = new Vector4(s.n.x, s.n.y, s.n.z, s.flame); p.how[n++] = new Vector4(wet, s.scorch, s.on == FuelOn.Stone ? 0f : 1f, 0f); }
            if (n == 0) continue; p.block.SetFloat(k_n, n); p.block.SetVectorArray(k_at, p.at); p.block.SetVectorArray(k_up, p.up); p.block.SetVectorArray(k_how, p.how);
            Graphics.RenderMesh(new RenderParams(_look) { matProps = p.block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, _box, 0, Matrix4x4.TRS(p.box.center, Quaternion.identity, p.box.size));
        }
    }
}
