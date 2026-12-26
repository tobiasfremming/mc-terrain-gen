using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// What an explosion looks like: flash, fireball, smoke, dust, the shock in the air and on the ground, smoke behind what flies off. FireBlast.At(...) once; everything else runs by itself.
//   The cloud is a small fluid (Resources/Fire/Blast.compute, BlastLook.hlsl) reckoned in the blast's own units: L, the fireball's radius, and T = sqrt(L / g). So the cost does not grow
//   with the charge: the same cells, only larger, and fewer steps a second. Blasts that follow close by, in time and place, go into the same fluid as another burst (Join). At most Most fluids at once;
//   any more, and those far off, get flash, shock, the dust over their hole and a puff of smoke only.
//   BlastLink joins it to Explosion, GroundBreak and BreakWorld.
[AddComponentMenu("")]
public sealed partial class FireBlast : MonoBehaviour
{
    public static int Most = 3;                 // fluids at once; a chain of blasts shares one
    public static float Far = 90f;              // no fluid beyond so many L
    public static bool lightShadows = true;     // of the nearest blast's light
    public static float brightness = 1f;
    public static bool warmUp = true;           // one hidden blast after the start, spread over some frames, so that the first real one does not stall
    // m under water, below 0 above it, negative infinity where there is none. Under water: only a glow. (GemsWater.DepthAt goes in here.)
    public static Func<Vector3, float> Depth;

    public static float Kilos(float energy) => Mathf.Max(energy, 1e3f) / 4.6e6f;
    public static float RadiusOf(float energy) => 2.6f * Mathf.Pow(Kilos(energy), 1f / 3f);

    // ---- one fluid -------------------------------------------------------------------------------------------------------------------

    static readonly Vector3Int kN = new Vector3Int(48, 72, 48); const int kFine = 2, kMap = 32; const float kLast = 24f, kFade = 13f, kHides = 9f, kStays = 26f;       // kLast, kFade: in the blast's own time; but no cloud is gone before kStays seconds
    static readonly string[] s_names = { "Start", "Advect", "Curl", "Forces", "Divergence", "Pressure", "Project", "Rest", "Predict", "Correct", "Seen", "Light", "Add", "Lamps", "Burn" }; const int kKernels = 15; static readonly int[] s_k = new int[kKernels]; static ComputeShader s_cs;
    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int k_n = Id("_BN"), k_fine = Id("_BFine"), k_fill = Id("_BFill"), k_colour = Id("_BColour"), k_dt = Id("_BDt"), k_time = Id("_BTime"), k_at = Id("_BAt"), k_was = Id("_BAtWas"), k_groundAt = Id("_BGroundAt"), k_wind = Id("_BWind"), k_how = Id("_BHow"), k_how2 = Id("_BHow2"), k_sun = Id("_BSun"),
        k_vel = Id("_BVel"), k_curl = Id("_BCurl"), k_rest = Id("_BRest"), k_gas = Id("_BGas"), k_new = Id("_BNew"), k_p = Id("_BP"), k_div = Id("_BDiv"), k_seen = Id("_BSeen"), k_litWas = Id("_BLitWas"), k_ground = Id("_BGround"), k_noise = Id("_SmokeNoise"), k_out4 = Id("_Out4"), k_out1 = Id("_Out1"),
        k_rest0 = Id("_BRest0"), k_rest1 = Id("_BRest1"), k_lit = Id("_BLit"), k_world = Id("_BWorld"), k_corner = Id("_BCorner"), k_size = Id("_BSize"), k_look = Id("_BLook"), k_soot = Id("_BSoot"), k_dust = Id("_BDust"), k_mores = Id("_BMores"), k_more = Id("_BMore"), k_moreHow = Id("_BMoreHow"), k_add = Id("_BAdd"), k_seedAdd = Id("_BSeed"), k_lamps = Id("_BLamps"), k_lampMost = Id("_BLampMost"), k_lampAt = Id("_BLampAt"), k_lampLight = Id("_BLampLight"), k_lampWay = Id("_BLampWay"), k_lamp = Id("_BLamp"), k_lampOn = Id("_BLampOn"), k_flash = Id("_BFlash"), k_flashLook = Id("_BlastFlash"), k_flashTo = Id("_BlastFlashTo");

    internal sealed class Fluid
    {
        public readonly RenderTexture[] vel = new RenderTexture[2], gas = new RenderTexture[2], lit = new RenderTexture[2], rest0 = new RenderTexture[2], rest1 = new RenderTexture[2]; public RenderTexture curl, next, p, div, seen, lamp; public readonly RenderTexture[] burn = new RenderTexture[2]; public Texture2D ground;
        public Vector2 phase; public float idle;
        int _made;
        public Fluid(bool all = true) { while (all && More()) { } }
        // One texture more. False: all are there. (The warming makes one a picture.)
        public bool More()
        {
            var g = kN * kFine; const GraphicsFormat four = GraphicsFormat.R16G16B16A16_SFloat, one = GraphicsFormat.R32_SFloat; int i = _made++;
            if (i < 10) { var pair = i < 2 ? gas : i < 4 ? vel : i < 6 ? lit : i < 8 ? rest0 : rest1; pair[i & 1] = Make(i < 2 ? g : kN, four); return true; }
            if (i == 10) { curl = Make(kN, four); return true; } if (i == 11) { next = Make(g, four); return true; } if (i == 12) { p = Make(kN, one); return true; } if (i == 13) { div = Make(kN, one); return true; } if (i == 14) { seen = Make(new Vector3Int(g.x / 4, g.y / 4, g.z / 4), one); return true; }
            if (i == 15) { lamp = Make(kN, four); return true; } if (i < 18) { burn[i - 16] = Make(kN, one); return true; } if (i > 18) return false; ground = new Texture2D(kMap, kMap, TextureFormat.RGFloat, false, true) { name = "Blast ground", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave }; return true;
        }
        static RenderTexture Make(Vector3Int n, GraphicsFormat format)
        {
            var t = new RenderTexture(new RenderTextureDescriptor(n.x, n.y, format, 0) { dimension = TextureDimension.Tex3D, volumeDepth = n.z, enableRandomWrite = true, useMipMap = false, msaaSamples = 1 }) { name = "Blast", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            t.Create(); return t;
        }
        public bool Lost => !vel[0].IsCreated() || !vel[1].IsCreated() || !gas[0].IsCreated() || !gas[1].IsCreated() || !p.IsCreated();
        public void Dispose()
        {
            foreach (var t in new[] { vel[0], vel[1], gas[0], gas[1], lit[0], lit[1], rest0[0], rest0[1], rest1[0], rest1[1], curl, next, p, div, seen, lamp, burn[0], burn[1] }) if (t != null) { t.Release(); CoreUtils.Destroy(t); }
            CoreUtils.Destroy(ground);
        }
    }

    // ---- one explosion ---------------------------------------------------------------------------------------------------------------

    internal sealed class Boom
    {
        public Vector3 at, dust, wind; public float L, T, heave, smoke, high, dusty, last, wet, ceiling, bury, seed;     // high: over the ground, in L
        public float age, t, owed, away; public bool drew, met; public Light lamp; public Fluid fluid; public Vector4 box, was; public int looked; public bool roofed; public float looks; public Plume plume;       // plume: no explosion but a steady fire (FirePlume.cs)
        // R: radius of the hole (m), 0 none; up: the ground's normal. fresh: t of the last burst in this fluid; more: how much wider the box is for those that joined; joined: its cloud is in another one's fluid
        // all: energy in this fluid against the first burst's; Room: so much wider a box for it, else the cloud ends at a straight wall
        public float all = 1f; public float Room => Mathf.Min(1.8f, 1f + 0.35f * heave + 0.6f * (Mathf.Pow(all, 1f / 3f) - 1f));
        public float R, fresh, more, relit, fires = 1f, burns; public Vector3 up = Vector3.up; public bool joined; public readonly List<Burst> bursts = new List<Burst>(); public int added;
        float Hold => 0.2f + 0.1f * R; float Gone => 0.5f + Hold;      // s that the dust over the hole is thick; s in which it then goes
        public bool Cover => R > 0.1f && !(wet > 0f) && age < Hold + Gone;
        public float CoverThick { get { float x = Mathf.Clamp01((age - Hold) / Gone); return 22f * (1f - x) * (1f - x) * (1f - x); } }
        public float CoverWide => 1.5f * R * (1.25f + 0.35f * Mathf.Sqrt(Mathf.Clamp01(age / (Hold + Gone)))); public float CoverHigh => R * (0.45f + 0.75f * Mathf.Sqrt(Mathf.Clamp01(age / (Hold + Gone))));
        public float Shock => 0.8f * L + 170f * age;      // m: slower than the real one, or nobody would see it
        public bool Ring => !(wet > 0f) && Shock < 9f * L + 25f;
        public bool Veil => !(wet > 0f) && dusty > 0f && high < 2f && age < 1.6f + 9f * L / 170f;
        public bool Cloud => fluid != null && drew;
        public float eaten;                         // 0..1: a much larger fireball has swallowed this one, or it makes room
        public bool leaves, waits, lampsOn, flashOn;         // its fluid is wanted: gone in kLeaves; it waits for such a fluid; lamps near by shine on it
        public float Lasts => Mathf.Max(kLast, kStays / T);
        // How much of its thickness is shown: it goes out softly at the end
        public float Shown => plume != null ? plume.share * (1f - eaten) : (leaves ? (1f - eaten) * (1f - eaten) * (1f - eaten) : 1f - eaten) * Mathf.SmoothStep(0f, 1f, (Lasts - t) * T / 5f);
        public float Stands => plume != null ? Shown : Shown * Mathf.Exp(-kThins * T * Mathf.Max(0f, t - kFade));
        public float Small => 1f - Mathf.Clamp01((L - 1.6f) / 2.4f);       // 1 a stick or two .. 0 fifteen
    }
    const float kThins = 0.10f;                     // 1/s: how fast an old cloud thins out
    // How much of the smoke at p is in the cloud of a blast already (SmokeColumn.Taken).
    internal static float Taken(Vector3 p) { float most = 0f; foreach (var b in s_all) if (b.Cloud) { float wide = Across(b); most = Mathf.Max(most, SmokeColumn.Taken(p, Middle(b), wide, wide * kN.y / kN.x, b.t, Mathf.Clamp01(1.4f * b.Stands))); } return most; }
    internal struct Burst { public Vector3 at; public float size, t0, tau, seed; }        // in the L and T of the fluid's first blast
    static readonly List<Boom> s_all = new List<Boom>(); static readonly List<Fluid> s_spare = new List<Fluid>(); static FireBlast s_one;
    internal static List<Boom> All => s_all;
    public static bool Any => s_all.Count > 0 || s_streaks.Count > 0;

    // energy: J. heave: 0 sudden .. 1 slow (black powder). smoke: 0 usual .. 1 much. dust: colour of the ground, linear; dusty: how much of it flies, 0 none .. 1 dry soil. hole: the crater's radius (m) for so many m of ground over the charge (below 0: under it); under: it is under water.
    public static void At(Vector3 point, float energy, float heave = 0f, float smoke = 0f, Vector3? dust = null, float dusty = 0.8f, Func<float, float> hole = null, bool under = false)
    {
        if (FireRoot.Quits || !Application.isPlaying || !(energy > 0f)) return; if (s_one == null) s_one = FireRoot.New("Fire blast").AddComponent<FireBlast>();
        float L = RadiusOf(energy); var b = new Boom { at = point, L = L, T = Mathf.Sqrt(L / 9.81f), heave = Mathf.Clamp01(heave), smoke = Mathf.Clamp01(smoke), dust = dust ?? new Vector3(0.17f, 0.12f, 0.075f), dusty = Mathf.Clamp(dusty, 0f, 1.5f), ceiling = 99f, seed = Mathf.Repeat(point.x * 0.13f + point.z * 0.29f + s_all.Count * 0.21f, 1f) };
        b.last = 0.66f * Mathf.Pow(Kilos(energy) / 0.2f, 1f / 6f) * (1f + 0.5f * b.heave); b.last = Mathf.Max(b.last, 1f); b.wet = Depth != null ? Depth(point) : under ? 0.5f * L : float.NegativeInfinity; b.burns = b.last; float over = float.NegativeInfinity; b.dusty *= 1f - 0.7f * SkyWeather.RainAt(point);
        // the ground below; a charge in the ground bursts out of it
        if (Physics.Raycast(point, Vector3.up, out var roof, 7f * L, ~0, QueryTriggerInteraction.Ignore) && !Moves(roof.collider)) b.ceiling = roof.distance / L;
        Vector3 from = point + Vector3.up * Mathf.Min(3f * L, 0.9f * b.ceiling * L); b.high = 9f;
        if (Physics.Raycast(from, Vector3.down, out var hit, from.y - point.y + 3f * L, ~0, QueryTriggerInteraction.Ignore)) { over = hit.point.y - point.y; if (!Moves(hit.collider)) b.up = hit.normal; if (over > 0f && !Moves(hit.collider)) { b.bury = Mathf.Clamp01(over / L); b.at.y = hit.point.y; b.high = 0f; } else b.high = Mathf.Max(0f, -over / L); }
        if (hole != null && over > -2f * L) b.R = Mathf.Max(0f, hole(over));
        // as if a little above the ground: the ball's lower half would vanish in it
        float hob = Mathf.Lerp(0.12f, 0.35f, b.Small * (b.R > 0f && b.bury > 0.3f ? 0.5f : 1f)); if (b.high < hob) { b.at.y += (hob - b.high) * L; b.high = hob; }
        s_all.Add(b); if (b.wet > 0f) return;
        // it blows fires out around the ball
        for (int i = 0; i < FireSite.All.Count; i++) { var s = FireSite.All[i]; float d = (s.Heart - b.at).magnitude; if (s.Burns && d > 1.1f * L && d < 3.5f * L) s.PutOut(); }
    }
    // Things that fly about are no walls, nor is whoever walks there.
    static bool Moves(Collider c) => c is CharacterController || c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic;

    // ---- smoke behind what flies off ---------------------------------------------------------------------------------------------------

    const int kPoints = 14, kStreaks = 24;
    sealed class Streak { public Vector3 at, go, colour; public float size, left, drag, next, gap, made; public int n; public readonly Vector4[] p = new Vector4[kPoints]; public readonly float[] age = new float[kPoints], along = new float[kPoints]; }
    static readonly List<Streak> s_streaks = new List<Streak>(); static readonly Stack<Streak> s_old = new Stack<Streak>();
    // A thing of so many m across that leaves 'at' with 'speed', and smokes for some seconds. drag: 1/s; colour: linear.
    public static void Trail(Vector3 at, Vector3 speed, float size, float seconds, float drag = 0.15f, Vector3? colour = null)
    {
        if (s_one == null || FireRoot.Quits || s_streaks.Count >= kStreaks) return; var s = s_old.Count > 0 ? s_old.Pop() : new Streak(); s.n = 0; s.made = s.next = 0f; s.at = at; s.go = speed; s.size = Mathf.Clamp(size, 0.05f, 2f); s.left = Mathf.Clamp(seconds, 0.2f, 5f); s.drag = drag;
        s.colour = colour ?? new Vector3(0.24f, 0.22f, 0.20f); s.gap = Mathf.Max(0.05f, s.left / (kPoints - 2)); s_streaks.Add(s);
    }
    static void Fly(float dt)
    {
        for (int i = s_streaks.Count - 1; i >= 0; i--)
        {
            var s = s_streaks[i]; s.left -= dt; for (int k = 0; k < s.n; k++) { s.age[k] += dt; s.p[k].w += dt * (0.6f * s.size + 0.40f) / (1f + s.age[k]); s.p[k].y += 0.15f * dt; }
            if (s.left > 0f)
            {
                s.go += (Physics.gravity - s.drag * s.go) * dt; Vector3 step = s.go * dt; s.made += step.magnitude; s.at += step; s.next -= dt;
                if (s.n == 0 || s.next <= 0f)
                {
                    if (s.n == kPoints) { Array.Copy(s.p, 1, s.p, 0, kPoints - 1); Array.Copy(s.age, 1, s.age, 0, kPoints - 1); Array.Copy(s.along, 1, s.along, 0, kPoints - 1); s.n--; }
                    s.n++; s.next = s.gap;
                }
                int h = s.n - 1; s.p[h] = new Vector4(s.at.x, s.at.y, s.at.z, 0.5f * s.size); s.age[h] = 0f; s.along[h] = s.made;      // the newest point sits at the thing
            }
            else if (s.left < -2.5f) { s_streaks.RemoveAt(i); s_old.Push(s); }
        }
    }
    // As pieces of a smoke column, for FireSmoke.Show.
    internal static void Streaks(List<SmokeColumn.Seen> puffs, List<Vector2> pieces, Vector3 eye)
    {
        foreach (var s in s_streaks)
        {
            if (s.n < 2) continue; int first = puffs.Count; float last = Mathf.Clamp01(1f + s.left / 2.5f); Vector3 side = Vector3.right;
            for (int k = s.n - 1; k >= 0; k--)
            {
                Vector3 a = s.p[Mathf.Min(s.n - 1, k + 1)], b = s.p[Mathf.Max(0, k - 1)], way = b - a; way = way.sqrMagnitude > 1e-8f ? way.normalized : Vector3.up;
                side -= way * Vector3.Dot(side, way); side = side.sqrMagnitude > 1e-4f ? side.normalized : Vector3.Cross(way, Mathf.Abs(way.x) < 0.7f ? Vector3.right : Vector3.forward).normalized;
                float r = s.p[k].w, gone = last, thin = 0.5f * s.size / r, young = Mathf.Clamp01(4f * s.age[k] / s.gap + 0.3f), end = k == 0 ? 0f : 1f;
                // thin, in clumps, soon gone, and nothing right before the eye: a dense even one looks like a furry pipe
                float clump = Mathf.Clamp01(0.45f + 1.5f * FireNoise.At(s.along[k] * 0.5f, 31f * s.size, 0.5f)), near = Mathf.Clamp01(((Vector3)s.p[k] - eye).magnitude * 0.25f - 0.5f); gone *= clump * near * Mathf.Exp(-0.8f * s.age[k]);
                puffs.Add(new SmokeColumn.Seen { at = s.p[k], across = new Vector4(way.x, way.y, way.z, 1.1f / r * thin * gone * young * end), side = new Vector4(side.x, side.y, side.z, s.along[k]), colour = new Vector4(s.colour.x, s.colour.y, s.colour.z, s.age[k]), lamp = new Vector4(0f, 0f, 0f, 9f) });
            }
            for (int i = first; i + 1 < puffs.Count; i++) pieces.Add(new Vector2(i, Vector3.Distance(eye, 0.5f * ((Vector3)puffs[i].at + (Vector3)puffs[i + 1].at))));
        }
    }

    // ---- running -------------------------------------------------------------------------------------------------------------------------

#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { Depth = null; Coming = null; s_one = null; s_all.Clear(); s_plumes.Clear(); s_stages.Clear(); s_clumps.Clear(); s_stagesAt = -9f; s_clumpsAt = -1; s_noPlume = 0f; s_streaks.Clear(); s_slow.Clear(); s_didAt = -9; }
#endif
    CommandBuffer _cmd; int _only = -1; NativeArray<RaycastCommand> _rays; NativeArray<RaycastHit> _hits; readonly float[] _map = new float[kMap * kMap];
    void OnEnable() { s_one = this; }
    void OnDisable()
    {
        // a coroutine that is cut off does not come to its end by itself: this gives back what the warming holds
        (_warmGround as IDisposable)?.Dispose(); (_warm as IDisposable)?.Dispose(); _warm = _warmGround = null;
        foreach (var b in s_all) { End(b); b.fluid?.Dispose(); b.fluid = null; } s_all.Clear(); foreach (var q in s_plumes) { q.boom.fluid?.Dispose(); q.boom.fluid = null; } s_plumes.Clear(); s_streaks.Clear(); foreach (var f in s_spare) f.Dispose(); s_spare.Clear(); s_feedBuffer?.Dispose(); s_feedBuffer = null;
        _cmd?.Release(); _cmd = null; if (_rays.IsCreated) _rays.Dispose(); if (_hits.IsCreated) _hits.Dispose(); if (s_one == this) s_one = null;
    }
    // All smoke, blasts, sparks and fires on the ground at once, when a scene is put back. Camp fires and burning trees are things of their own and burn on.
    public static void ClearAll()
    {
        foreach (var b in s_all) { End(b); Spare(b); } s_all.Clear(); foreach (var q in s_plumes) Spare(q.boom); s_plumes.Clear(); foreach (var k in s_streaks) s_old.Push(k); s_streaks.Clear(); FireGround.Clear(); FireSmoke.Clear(); FireSparks.Clear();
        static void Spare(Boom b) { if (b.fluid != null) { b.fluid.idle = 0f; s_spare.Add(b.fluid); } b.fluid = null; b.drew = false; }
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)] static void Join() { BreakWorld.Swept -= ClearAll; BreakWorld.Swept += ClearAll; }
    static void End(Boom b) { if (b.lamp != null) CoreUtils.Destroy(b.lamp.gameObject); b.lamp = null; }

    static bool Ready()
    {
        if (!SystemInfo.supportsComputeShaders || !FireSmokeDraw.Make()) return false;
        if (s_cs == null)
        {
            var cs = Resources.Load<ComputeShader>("Fire/Blast"); if (cs == null) return false;
            for (int i = 0; i < kKernels; i++) { if (!cs.HasKernel("CSBlast" + s_names[i])) return false; s_k[i] = cs.FindKernel("CSBlast" + s_names[i]); } s_cs = cs;
        }
        for (int i = 0; i < kKernels; i++) if (!s_cs.IsSupported(s_k[i])) return false; return true;
    }

    void LateUpdate() { Watch(); double was = Time.realtimeSinceStartupAsDouble; Go(); s_ownMs = 1000.0 * (Time.realtimeSinceStartupAsDouble - was); }
    void Go()
    {
        using var clocked = BlastClock.Of("FireBlast.Go");
        float dt = Mathf.Min(Time.deltaTime, 0.1f); if (!(dt > 0f)) return;
        for (int i = s_spare.Count - 1; i >= 0; i--) { s_spare[i].idle += dt; if (s_spare[i].idle > 20f && s_spare.Count > (warmUp ? 1 : 0))      /* one stays: making it anew costs a moment, just when it bangs */ { s_spare[i].Dispose(); s_spare.RemoveAt(i); } }
        if (!Any) return; FireRenderer.Attach(); _ = FireSmoke.One; FireEye.Look(); var cam = Camera.main; Vector3 eye = cam != null ? cam.transform.position : Vector3.zero; Fly(dt);
        Boom near = null; foreach (var b in s_all) { b.away = (b.at - eye).magnitude; if (near == null || b.away < near.away) near = b; }
        Foresee(eye);
        // what all the blasts together give at the eye; many at once do not blind
        float glare = 0f; foreach (var b in s_all) { float d = Mathf.Max(b.away, 1.5f * b.L); glare += Bright(b) / (d * d); } glare *= FireEye.Exposure; _soft = 1f / (1f + glare / 30f);
        for (int i = s_all.Count - 1; i >= 0; i--)
        {
            var b = s_all[i]; if (!b.met) { b.met = true; Vector3 up = b.at + Vector3.up * (2f * b.L); b.wind = FireWind.At(FireWind.Scene(up), FireWind.Lab, Vector3.zero, 0f, up, b.at.y - b.high * b.L, Time.time); b.wind.y = 0f; if (!Join(b)) Give(b); }
            else b.age += dt;
            if (b.waits) { b.waits = b.age < 1f; if (b.waits && (s_spare.Count > 0 || Used < Most)) { b.waits = false; Give(b); } }
            Swallow(b, dt); Leave(b, dt); Lamp(b, b == near, _soft); Run(b, dt); Smoulder(b);
            if (b.fluid == null ? b.age > 4f + 6f * b.T : b.t > b.Lasts) { End(b); if (b.fluid != null) { b.fluid.idle = 0f; s_spare.Add(b.fluid); b.fluid = null; } s_all.RemoveAt(i); }
        }
    }
    float _soft = 1f, _asks;
    static int Used { get { int n = 0; foreach (var o in s_all) if (o.fluid != null) n++; foreach (var q in s_plumes) if (q.boom.fluid != null) n++; return n; } }
    // The cloud that makes room for another: the oldest, or one much smaller to the eye. Null: all are young.
    static Boom Oldest(float L, float away) { Boom old = null; foreach (var q in s_plumes) if (q.boom.fluid != null && (old == null || q.boom.away > old.away)) old = q.boom; if (old != null) return old;     /* a fire has its columns to fall back on */ foreach (var o in s_all) if (o.fluid != null && (old == null || o.t > old.t)) old = o; return old != null && (old.t > 6f || old.t > 2f && old.L / Mathf.Max(1f, old.away) < 0.25f * L / Mathf.Max(1f, away)) ? old : null; }
    // Where a charge goes off within so many seconds, and its L (BlastLink): with all fluids in use the oldest cloud begins to go before the bang, and the new one has its fluid at once.
    internal static Func<float, (Vector3 at, float L)?> Coming;
    const float kLeaves = 0.5f, kHurries = 0.3f;        // s in which a cloud makes room: before the bang; when a new blast waits already
    void Foresee(Vector3 eye)
    {
        if (Coming == null || Time.time < _asks || s_spare.Count > 0 || Used < Most) return; _asks = Time.time + 0.15f; foreach (var o in s_all) if (o.leaves && o.fluid != null) return; foreach (var q in s_plumes) if (q.boom.leaves) return; if (!(Coming(kLeaves + 0.2f) is (Vector3 at, float L))) return;
        float away = (at - eye).magnitude; if (away > Far * L) return; foreach (var o in s_all) if (o.fluid != null && o.t + 0.7f / o.T < 4f && Joins(at - o.at - o.wind * (0.85f * o.t * o.T), o.L, L, out _)) return; var old = Oldest(L, away); if (old != null) old.leaves = true;
    }
    static void Leave(Boom b, float dt)
    {
        if (!b.leaves || b.fluid == null) return; bool wanted = false; foreach (var o in s_all) wanted |= o.waits; b.eaten += dt / (wanted ? kHurries : kLeaves); if (b.eaten < 1f && b.Stands > 0.02f) return; b.fluid.idle = 0f; s_spare.Add(b.fluid); b.fluid = null; b.drew = false;
    }
    // The stick that sets off a keg stands in the keg's fireball: too small to share its fluid, and drawn by itself a dark lump before the fire. It goes under in it.
    static void Swallow(Boom b, float dt)
    {
        if (b.fluid == null || b.joined || b.leaves) return;
        foreach (var o in s_all)
        {
            if (o == b || !o.Cloud || o.L < 1.6f * b.L || o.age > 3f * o.T && b.eaten <= 0f || o.age < 0.04f || b.t > 5f) continue; Vector3 d = b.at - o.at; if (new Vector2(d.x, d.z).magnitude > 2.3f * o.L * o.Room || Mathf.Abs(d.y) > 2f * o.L) continue;
            b.eaten += dt / 0.25f; if (b.eaten < 1f) return; End(b); b.fluid.idle = 0f; s_spare.Add(b.fluid); b.fluid = null; b.drew = false; b.joined = true; return;
        }
    }
    // Into the cloud of a blast just before it, if that is near and not much smaller or larger: another burst in the same fluid.
    static bool Join(Boom b)
    {
        if (b.wet > 0f) return false; Boom to = null; float best = 1f;
        foreach (var o in s_all)
        {
            if (o == b || o.fluid == null && !o.waits || o.leaves || o.t > 4f || !Joins(b.at - o.at - o.wind * (0.85f * o.t * o.T), o.L, b.L, out float d) || o.at.y - o.high * o.L > b.at.y + 0.5f * b.L) continue; if (d < best) { best = d; to = o; }
        }
        if (to == null) return false;
        Vector3 off = (b.at - to.at) / to.L; float size = b.L / to.L; if (to.bursts.Count == 4) { to.bursts.RemoveAt(0); if (to.added > 0) to.added--; }
        to.bursts.Add(new Burst { at = off, size = size, t0 = -1f, tau = 0.07f * (1f + 2f * b.heave) * Mathf.Sqrt(size), seed = b.seed }); to.fires = Mathf.Min(4f, to.fires * Mathf.Exp(-(to.age - to.relit) / (to.T * to.burns)) + size * size); to.relit = to.age; to.dusty = Mathf.Max(to.dusty, b.dusty);
        // together they burn as long as one charge of that weight
        to.last = Mathf.Min(1.5f * to.burns, Mathf.Pow(Mathf.Pow(to.last, 6f) + Mathf.Pow(b.last * b.T / to.T, 6f), 1f / 6f)); float across = 2f * (new Vector2(off.x, off.z).magnitude + 1.7f * size); to.all += size * size * size; to.more = Mathf.Clamp(Mathf.Max(to.more, across - Wide(to.t) * to.Room), 0f, 4.5f); b.joined = true; return true;
    }
    // off: from where the first one's cloud is now. d: 0 at the same place .. 1 too far
    public static bool Joins(Vector3 off, float L, float own, out float d) { d = Mathf.Max(new Vector2(off.x, off.z).magnitude / (2.4f * L), Mathf.Abs(off.y) / (1.5f * L)); float size = own / L; return d < 1f && size > 0.25f && size < 1.7f; }
    // A fluid for it, if one is free, or an old one's.
    static void Give(Boom b)
    {
        if (b.wet > 0f || b.away > Far * b.L || !Ready()) return; int used = Used;
        Fluid f = null; for (int i = s_spare.Count - 1; i >= 0 && f == null; i--) { f = s_spare[i]; s_spare.RemoveAt(i); if (f.Lost) { f.Dispose(); f = null; } }
        if (f == null && used < Most) f = new Fluid();
        // none: the oldest cloud goes, fast but not at once, and the flash and the dust stand alone for that long
        if (f == null) { bool on = false; foreach (var o in s_all) on |= o.leaves && o.fluid != null; foreach (var q in s_plumes) on |= q.boom.leaves && q.boom.fluid != null; if (!on) { var old = Oldest(b.L, b.away); if (old != null) on = old.leaves = true; } b.waits = on; }
        if (f != null) { f.phase = new Vector2(0f, 1f); b.fluid = f; }
    }
    // The flash, and the fire as long as it glows. A blast in another one's cloud has only the flash of its own.
    static float Shine(Boom b)
    {
        float flash = (1f - 0.7f * b.heave) * Mathf.Exp(-b.age / (0.03f + 0.05f * b.T)) * 1.6f, fire = b.joined ? 0f : b.fires * Mathf.Exp(-Mathf.Pow(1.3f * (b.age - b.relit) / (b.T * b.last), 2f)) * (1f - 0.8f * b.bury); return b.wet > 0f ? flash * Mathf.Exp(-1.2f * b.wet / b.L) : flash + fire;
    }
    static float Bright(Boom b) => 55f * b.L * b.L * Shine(b) * brightness * (0.5f + 0.5f * Mathf.Clamp01(FireEye.Scene)) / FireEye.Exposure;
    static void Lamp(Boom b, bool shadows, float soft)
    {
        float k = Shine(b);
        if (k < 0.004f) { End(b); return; }
        if (b.lamp == null) { b.lamp = FireRoot.New("Blast light").AddComponent<Light>(); b.lamp.type = LightType.Point; b.lamp.shadows = lightShadows && shadows ? LightShadows.Soft : LightShadows.None; b.lamp.shadowNearPlane = 0.2f; b.lamp.shadowStrength = 0.85f; }
        b.lamp.transform.position = b.at + Vector3.up * (0.7f * b.L); b.lamp.range = Mathf.Clamp(26f * b.L, 15f, 400f); b.lamp.color = new Color(1f, 0.55f, 0.22f).gamma; b.lamp.intensity = Bright(b) * soft;
    }
    // A little smoke out of the hole for a while (none while the cloud stands: FireSmoke.Feed). A blast without a fluid gets a column for its cloud.
    static void Smoulder(Boom b)
    {
        if (b.wet > 0f) return; float left = Mathf.Exp(-b.age / (4f + 5f * b.T)); // of the cloud's own colour: any paler, and it stands in the cloud as a white ball
        var kind = Vector3.Lerp(new Vector3(0.12f, 0.02f, 0.86f), new Vector3(0.55f, 0.10f, 0.35f), 0.8f * b.smoke); float ground = b.at.y - b.high * b.L;
        if (b.high < 1f && left > 0.06f && b.age > 1.5f * b.T) FireSmoke.Feed(new Vector3(b.at.x, ground + 0.2f, b.at.z), 25f * b.L * b.L * left, 0.35f * b.L, kind, 0.05f * b.L * b.L * left * (1f + b.smoke) * Mathf.SmoothStep(0f, 1f, (b.age / b.T - 1.5f) / 3f), FireWind.Lab, 0.5f, ground, Vector3.zero, b.at);
        if (b.joined || b.waits) return; bool fluid = b.fluid != null; float from = 0.4f * b.T, span = 1.2f * b.T; if (fluid || b.drew || b.age < from || b.age > from + span) return;      // a fluid keeps its smoke until it is thin
        Vector3 p = b.at + Vector3.up * (1.2f * b.L) + b.wind * (0.85f * b.age); FireSmoke.Feed(p, 30f * b.L * b.L, 0.9f * b.L, kind, 9f * b.L * b.L * (1f + b.smoke) / span, FireWind.Lab, 0.5f, ground, Vector3.zero, p, true);
    }

    // The box, in L: grows with the cloud and goes with the wind. w: a cell
    static float Wide(float t) => 4.4f + 6f * (1f - Mathf.Exp(-t / 7f)) + 0.12f * t;
    static Vector4 Box(Boom b, float t) { if (b.plume != null) return Box(b.plume); float w = Wide(t) * b.Room + b.more; Vector3 drift = b.wind * (0.85f * t * b.T / b.L); return new Vector4(drift.x - 0.5f * w, -Mathf.Min(b.high, 1.5f + 0.1f * w) - 0.02f * w, drift.z - 0.5f * w, w / kN.x); }

    void Run(Boom b, float dt)
    {
        var f = b.fluid; if (f == null) return; if (f.Lost) { f.Dispose(); b.fluid = null; b.drew = false; return; }
        bool start = b.looked == 0; if (start || b.looked == 1 && b.t > 0.6f || b.looked == 2 && b.t > 2.5f || b.roofed && b.age > b.looks) { Look(b, f); b.looked = Mathf.Min(b.looked + 1, 3); b.looks = b.age + 1.5f; }
        _cmd ??= new CommandBuffer { name = "Blast" }; _cmd.Clear(); _cmd.BeginSample("Blast"); bool any = start; if (start) { b.box = b.was = Box(b, 0f); Common(b, f, 0.02f, true); Begin(f); b.drew = true; }
        b.owed = Mathf.Min(b.owed + dt / b.T, 0.2f);        // in a slow picture the cloud goes slower, rather than the picture slower still
        for (int i = 0; i < 2; i++)
        {
            // small steps while something bursts; later one a picture is enough, and a small cloud far off does with fewer
            float young = b.t - b.fresh, step = young < 0.3f ? 0.02f : young < 1.2f ? 0.04f : b.t > kFade ? 0.13f : b.away > 35f * b.L ? 0.10f : 0.07f; if (b.owed < step || i == 1 && young >= 0.3f) break; if (i == 1 || young >= 0.3f) step = Mathf.Clamp(b.owed, step, young < 0.3f ? 0.05f : 0.14f); b.owed -= step; Step(b, f, step); any = true;
        }
        _cmd.EndSample("Blast"); if (any) Graphics.ExecuteCommandBuffer(_cmd);
    }

    // The ground and what stands on it as a map of heights, from rays; again when the hole is there and walls have fallen.
    void Look(Boom b, Fluid f)
    {
        if (!_rays.IsCreated) { _rays = new NativeArray<RaycastCommand>(kMap * kMap, Allocator.Persistent); _hits = new NativeArray<RaycastHit>(kMap * kMap, Allocator.Persistent); }
        // the roof, as long as there is one: the blast may have thrown it off
        b.ceiling = Physics.Raycast(b.at, Vector3.up, out var roof, 7f * b.L, ~0, QueryTriggerInteraction.Ignore) && !Moves(roof.collider) ? Mathf.Max(0.3f, roof.distance / b.L) : 99f; b.roofed = b.ceiling < 99f; for (int i = 0; i < 4 && !b.roofed; i++) b.roofed = Physics.Raycast(b.at + new Vector3((i & 1) * 3f - 1.5f, 0f, (i >> 1) * 3f - 1.5f) * b.L, Vector3.up, out roof, 7f * b.L, ~0, QueryTriggerInteraction.Ignore) && !Moves(roof.collider);
        float top = Mathf.Min(6f, 0.9f * b.ceiling), cell = 10f / kMap, floor = -b.high; var q = new QueryParameters(~0, false, QueryTriggerInteraction.Ignore);
        for (int z = 0, k = 0; z < kMap; z++) for (int x = 0; x < kMap; x++, k++) _rays[k] = new RaycastCommand(b.at + new Vector3((x + 0.5f) * cell - 5f, top, (z + 0.5f) * cell - 5f) * b.L, Vector3.down, q, (top + b.high + 4f) * b.L);
        RaycastCommand.ScheduleBatch(_rays, _hits, 64).Complete();
        for (int k = 0; k < _map.Length; k++) { var c = _hits[k].collider; _map[k] = c == null || Moves(c) ? floor : (_hits[k].point.y - b.at.y) / b.L; }
        var data = f.ground.GetRawTextureData<Vector2>();
        for (int z = 0, k = 0; z < kMap; z++) for (int x = 0; x < kMap; x++, k++)
        {
            // a lone post or trunk is thinner than a place of this map
            float h = _map[k], l = _map[z * kMap + Mathf.Max(0, x - 1)], r = _map[z * kMap + Mathf.Min(kMap - 1, x + 1)], d = _map[Mathf.Max(0, z - 1) * kMap + x], u = _map[Mathf.Min(kMap - 1, z + 1) * kMap + x], most = h - 0.4f;
            data[k] = new Vector2(l < most && r < most && d < most && u < most ? 0.25f * (l + r + d + u) : h, 0f);
        }
        // never within the ball's middle
        int m = kMap / 2; for (int z = m - 1; z <= m; z++) for (int x = m - 1; x <= m; x++) data[z * kMap + x] = new Vector2(Mathf.Min(data[z * kMap + x].x, floor), 0f);
        if (b.roofed)
        {
            for (int z = 0, k = 0; z < kMap; z++) for (int x = 0; x < kMap; x++, k++) _rays[k] = new RaycastCommand(b.at + new Vector3((x + 0.5f) * cell - 5f, 0.2f, (z + 0.5f) * cell - 5f) * b.L, Vector3.up, q, 7f * b.L);
            RaycastCommand.ScheduleBatch(_rays, _hits, 64).Complete(); for (int k = 0; k < _map.Length; k++) { var c = _hits[k].collider; if (c != null && !Moves(c)) data[k] = new Vector2(data[k].x, 1f / (0.2f + Mathf.Max(0.1f, _hits[k].distance / b.L))); }
        }
        f.ground.Apply(false, false);
    }

    void Common(Boom b, Fluid f, float dt, bool start)
    {
        float tau = 0.07f * (1f + 2f * b.heave), t = b.t, young = t - b.fresh, fade = t > kFade ? kThins * b.T : 0f; Vector3 wind = b.wind * (b.T / b.L), sun = FireSmokeDraw.ToSun; var cs = s_cs;
        FireFluid3D.Ints(_cmd, cs, k_n, kN); _cmd.SetComputeIntParam(cs, k_fine, kFine); _cmd.SetComputeFloatParam(cs, k_dt, dt); _cmd.SetComputeFloatParam(cs, k_time, t + 7f * b.seed); _cmd.SetComputeVectorParam(cs, k_at, b.box); _cmd.SetComputeVectorParam(cs, k_was, b.was);
        _cmd.SetComputeVectorParam(cs, k_groundAt, new Vector4(-5f, -5f, 0.1f, 99f)); _cmd.SetComputeVectorParam(cs, k_wind, new Vector4(wind.x, 0f, wind.z, start ? b.seed : Mathf.Lerp(9f, 1.5f, b.Small) * Mathf.Exp(-t / 0.25f)));
        _cmd.SetComputeVectorParam(cs, k_how, new Vector4((1.75f + 0.45f * b.heave) / tau * Mathf.Exp(-t / tau), Mathf.Lerp(3.2f, 6f, b.Small), 1.2f, (1f + 2f * b.bury) / b.last));
        _cmd.SetComputeVectorParam(cs, k_how2, new Vector4(b.dusty * Mathf.Clamp01(1f - b.high / 1.2f) * (1f + b.bury), 0.9f * (1f + 1.3f * b.heave + b.smoke), 0.035f + fade, 5.5f)); _cmd.SetComputeFloatParam(cs, k_young, Mathf.Exp(-0.35f * young)); _cmd.SetComputeVectorParam(cs, k_sun, new Vector4(sun.x, sun.y, sun.z, 0.9f * kHides));
        b.flashOn = SmokeLamps.FlashOn; Vector3 flash = SmokeLamps.ToFlash(b.at + Vector3.up * b.L); _cmd.SetComputeVectorParam(cs, k_flash, new Vector4(flash.x, flash.y, flash.z, b.flashOn ? 1f : 0f));
        // the others in this cloud: how much each swells in this step, on the mean
        int n = 0; foreach (var o in b.bursts) if (o.t0 >= 0f && n < 4 && t - o.t0 < 8f * o.tau) { float was = Mathf.Max(0f, t - dt - o.t0), now = t - o.t0; s_more[n] = new Vector4(o.at.x, o.at.y, o.at.z, o.size * (1f - 0.45f * Mathf.Exp(-now / o.tau))); s_moreHow[n++] = new Vector4(1.75f * (Mathf.Exp(-was / o.tau) - Mathf.Exp(-now / o.tau)) / Mathf.Max(dt, 1e-4f), 0f, 0f, 0f); }
        _cmd.SetComputeIntParam(cs, k_mores, n); _cmd.SetComputeVectorArrayParam(cs, k_more, s_more); _cmd.SetComputeVectorArrayParam(cs, k_moreHow, s_moreHow); Steady(b, dt);
        for (int i = 0; i < kKernels; i++) { _cmd.SetComputeTextureParam(cs, s_k[i], k_ground, f.ground); _cmd.SetComputeTextureParam(cs, s_k[i], k_noise, FireSmokeDraw.Noise); }
    }
    static readonly int k_young = Id("_BYoung"); static readonly Vector4[] s_more = new Vector4[4], s_moreHow = new Vector4[4];
    void Go(int which, Vector3Int n) { if (_only < 0 || _only == which) _cmd.DispatchCompute(s_cs, s_k[which], (n.x + 3) / 4, (n.y + 3) / 4, (n.z + 3) / 4); }
    void Tex(int which, int id, RenderTexture t) => _cmd.SetComputeTextureParam(s_cs, s_k[which], id, t);
    void Fill(RenderTexture to, int how, Vector3Int n) { _cmd.SetComputeIntParam(s_cs, k_fill, how); Tex(0, k_out4, to); Go(0, n); }
    void Empty(RenderTexture t) { _cmd.SetRenderTarget(t, 0, CubemapFace.Unknown, RenderTargetIdentifier.AllDepthSlices); _cmd.ClearRenderTarget(false, true, Color.clear); }
    void Blocks(Fluid f) { Tex(10, k_gas, f.gas[0]); Tex(10, k_out1, f.seen); Go(10, new Vector3Int(f.seen.width, f.seen.height, f.seen.volumeDepth)); }
    static void Swap(RenderTexture[] p) => (p[0], p[1]) = (p[1], p[0]);

    void Begin(Fluid f) { Fill(f.gas[0], 2, kN * kFine); Fill(f.vel[0], 1, kN); Fill(f.rest0[0], 0, kN); Fill(f.rest1[0], 0, kN); Empty(f.p); Empty(f.lit[0]); Blocks(f); }
    void Step(Boom b, Fluid f, float dt)
    {
        b.t += dt; b.was = b.box; b.box = Box(b, b.t); Common(b, f, dt, false); var g = kN * kFine;
        Tex(1, k_vel, f.vel[0]); Tex(1, k_out4, f.vel[1]); Go(1, kN); Swap(f.vel);
        Tex(2, k_vel, f.vel[0]); Tex(2, k_out4, f.curl); Go(2, kN);
        Tex(3, k_vel, f.vel[0]); Tex(3, k_curl, f.curl); Tex(3, k_gas, f.gas[0]); Tex(3, k_out4, f.vel[1]); Go(3, kN); Swap(f.vel);
        Tex(4, k_vel, f.vel[0]); Tex(4, k_gas, f.gas[0]); Tex(4, k_out1, f.div); Go(4, kN);
        Tex(5, k_div, f.div); Tex(5, k_out1, f.p); for (int i = 0, n = b.t < 0.5f ? 16 : 10; i < n; i++) { _cmd.SetComputeIntParam(s_cs, k_colour, i & 1); Go(5, new Vector3Int(kN.x / 2, kN.y, kN.z)); }
        Tex(6, k_vel, f.vel[0]); Tex(6, k_p, f.p); Tex(6, k_out4, f.vel[1]); Go(6, kN); Swap(f.vel);
        float goes = b.plume != null ? dt / b.plume.Slow : dt; Places(f, f.rest0, ref f.phase.x, dt, goes); Places(f, f.rest1, ref f.phase.y, dt, goes); if (b.plume != null || _only == 14) { Tex(14, k_burn, f.burn[0]); Tex(14, k_out1, f.burn[1]); Go(14, kN); Swap(f.burn); }
        Tex(8, k_vel, f.vel[0]); Tex(8, k_gas, f.gas[0]); Tex(8, k_seen, f.seen); Tex(8, k_out4, f.next); Go(8, g);
        Tex(9, k_vel, f.vel[0]); Tex(9, k_gas, f.gas[0]); Tex(9, k_new, f.next); Tex(9, k_seen, f.seen); Tex(9, k_burn, f.burn[0]); Tex(9, k_out4, f.gas[1]); Go(9, g); Swap(f.gas);
        for (; b.added < b.bursts.Count; b.added++)
        {
            var o = b.bursts[b.added]; o.t0 = b.t; b.bursts[b.added] = o; b.fresh = b.t; _cmd.SetComputeVectorParam(s_cs, k_add, new Vector4(o.at.x, o.at.y, o.at.z, o.size)); _cmd.SetComputeFloatParam(s_cs, k_seedAdd, o.seed); Tex(12, k_gas, f.gas[0]); Tex(12, k_out4, f.gas[1]); Go(12, g); Swap(f.gas);
        }
        Blocks(f); Tex(11, k_gas, f.gas[0]); Tex(11, k_litWas, f.lit[0]); Tex(11, k_out4, f.lit[1]); Go(11, kN); Swap(f.lit); Lamps(b, f);
    }
    // The light of lamps near by in the cloud. Without any it costs nothing.
    static readonly SmokeLamps.Lamp[] s_chosen = new SmokeLamps.Lamp[4]; static readonly Vector4[] s_lampAt = new Vector4[4], s_lampLight = new Vector4[4], s_lampWay = new Vector4[4]; static Boom s_for;
    static readonly Func<Light, bool> s_own = l => { if (s_for.plume != null && Own(s_for.plume, l)) return true; foreach (var o in s_all) if ((o == s_for || o.joined) && ReferenceEquals(o.lamp, l)) return true; return false; };      // the cloud's own fire lights it from inside already
    void Lamps(Boom b, Fluid f)
    {
        s_for = b; float most = FireSmokeDraw.LampMost; int n = SmokeLamps.Choose(FireSmokeDraw.Lamps, Middle(b), Across(b), 0.004f * most, s_own, s_chosen); b.lampsOn = n > 0; if (n == 0 && _only != 13) return;
        for (int i = 0; i < n; i++) { var l = s_chosen[i]; Vector3 at = (l.at - b.at) / b.L, c = l.light / (b.L * b.L); s_lampAt[i] = new Vector4(at.x, at.y, at.z, b.L * b.L / (l.reach * l.reach)); s_lampLight[i] = new Vector4(c.x, c.y, c.z, l.a); s_lampWay[i] = new Vector4(l.way.x, l.way.y, l.way.z, l.b); }
        _cmd.SetComputeIntParam(s_cs, k_lamps, n); _cmd.SetComputeFloatParam(s_cs, k_lampMost, most); _cmd.SetComputeVectorArrayParam(s_cs, k_lampAt, s_lampAt); _cmd.SetComputeVectorArrayParam(s_cs, k_lampLight, s_lampLight); _cmd.SetComputeVectorArrayParam(s_cs, k_lampWay, s_lampWay);
        Tex(13, k_gas, f.gas[0]); Tex(13, k_seen, f.seen); Tex(13, k_out4, f.lamp); Go(13, kN);
    }
    void Places(Fluid f, RenderTexture[] pair, ref float phase, float dt, float goes)
    {
        phase += goes / 0.8f; if (phase >= 2f) { phase -= 2f; Fill(pair[0], 0, kN); return; } Tex(7, k_vel, f.vel[0]); Tex(7, k_rest, pair[0]); Tex(7, k_out4, pair[1]); Go(7, kN); Swap(pair);
    }

    // ---- the hidden first one -------------------------------------------------------------------------------------------------------------

    // The graphics driver makes a shader ready when it is first used, and the lamp's shadow too: a kernel or a pass a frame, on a cloud nobody sees.
    public static void WarmUp()
    {
        if (!warmUp || FireRoot.Quits || !Application.isPlaying || !SystemInfo.supportsComputeShaders) return; if (s_one == null) s_one = FireRoot.New("Fire blast").AddComponent<FireBlast>(); if (s_one._warm == null) s_one.StartCoroutine(s_one._warm = s_one.Warm());
    }
    System.Collections.IEnumerator _warm, _warmGround;
    System.Collections.IEnumerator Warm()
    {
        for (int i = 0; i < 60; i++) yield return null; for (int i = 0; i < 1200 && !FireSmokeDraw.MakeSome(); i++) { Did("smoke shader"); yield return null; } if (s_cs == null) { var ask = Resources.LoadAsync<ComputeShader>("Fire/Blast"); while (!ask.isDone) yield return null; Did("blast shader"); yield return null; }
        // the scripts are compiled beforehand by FirstBlast (Scripts/Break)
        for (int i = 0; i < 60 && !Ready(); i++) yield return new WaitForSecondsRealtime(0.5f); if (!Ready()) yield break;
        while (s_all.Count > 0) yield return null; var f = new Fluid(false); while (f.More()) { Did("blast texture"); yield return null; } var b = new Boom { L = 1f, T = 0.32f, last = 0.66f, burns = 0.66f, high = 0.12f, ceiling = 99f, dusty = 1f, R = 1f, fluid = f, looked = 9 }; f.phase = new Vector2(0f, 1f); var to = new RenderTexture(8, 8, 0, RenderTextureFormat.ARGBHalf) { hideFlags = HideFlags.HideAndDontSave }; to.Create(); var block = new MaterialPropertyBlock(); _cmd ??= new CommandBuffer { name = "Blast" }; to.name = "Fire warming";
        Light lamp = null;
        try
        {
        // first what a blast needs, then the rest. 14: a steady fire's own kernel; 100 + n: pass n; 200: the rays, 201: all of a step at once
        foreach (int k in new[] { 0, 10, 1, 2, 3, 4, 5, 6, 7, 8, 9, 11, 105, 106, 107, 108, 109, 100, 200, 201, 12, 13, 14, 101, 102, 103 })
        {
            if (f.Lost) break;
            while (s_all.Count > 0) yield return null; _cmd.Clear();
            if (k == 200) Look(b, f); else if (k < kKernels || k == 201) { _only = k == 201 ? -1 : k; b.box = b.was = Box(b, 0f); b.bursts.Clear(); b.added = 0; if (k == 12) b.bursts.Add(new Burst { size = 0.5f, tau = 0.05f }); Common(b, f, 0.02f, true); Begin(f); Step(b, f, 0.02f); _only = -1; }
            else { _cmd.SetRenderTarget(to); if (!FireSmokeDraw.Make()) break; FireSmokeDraw.Warm(_cmd, b, k - 100, block); }
            Graphics.ExecuteCommandBuffer(_cmd); Did(k < kKernels ? s_names[k] : k == 200 ? "rays" : k == 201 ? "a whole step" : "pass " + (k - 100)); yield return null; yield return null;       // the card gets a picture between
        }
        f.idle = 0f; s_spare.Add(f); f = null; yield return _warmGround = FireGround.Warm(to, () => s_all.Count > 0); while (s_all.Count > 0) yield return null; var cam = Camera.main; if (cam == null) yield break; Did("blast light");
        lamp = FireRoot.New("Blast light, warming").AddComponent<Light>(); lamp.type = LightType.Point; lamp.range = 8f; lamp.intensity = 1e-4f; lamp.shadows = lightShadows ? LightShadows.Soft : LightShadows.None; lamp.transform.position = cam.transform.position + cam.transform.forward; for (int i = 0; i < 3; i++) yield return null;
        }
        finally { f?.Dispose(); to.Release(); CoreUtils.Destroy(to); if (lamp != null) CoreUtils.Destroy(lamp.gameObject); }
    }

    // Which step of the warming, or how long after which blast, a picture took long: for whoever looks for a hitch (FireBlast.Slow).
    public static string Slow => string.Join("\n", s_slow);
    static readonly List<string> s_slow = new List<string>(); static string s_did; static int s_didAt = -9; static double s_ownMs;
    internal static void Did(string what) { s_did = what; s_didAt = Time.frameCount; }
    static void Watch()
    {
        float ms = 1000f * Time.unscaledDeltaTime; if (ms > 60f && s_slow.Count < 60)
        {
            float age = float.MaxValue; foreach (var b in s_all) age = Mathf.Min(age, b.age); bool warm = Time.frameCount - s_didAt <= 2; if (warm || age < 3f) s_slow.Add($"{Time.time:0.00} s: {ms:0} ms, {(warm ? "after warming " + s_did : $"{age:0.00} s after a blast, of it FireBlast {s_ownMs:0}")}");
        }
        s_ownMs = 0.0;
    }

    // ---- for the picture (BlastLook.hlsl) -------------------------------------------------------------------------------------------------

    internal static Vector3 Middle(Boom b) => b.plume is Plume q ? b.at + (Vector3)b.box * b.L + (0.5f * b.box.w * b.L) * (kN.x * q.side + kN.y * q.axis + kN.z * q.Cross) : b.at + new Vector3(b.box.x + 0.5f * b.box.w * kN.x, b.box.y + 0.5f * b.box.w * kN.y, b.box.z + 0.5f * b.box.w * kN.z) * b.L;
    internal static float Across(Boom b) => b.box.w * kN.x * b.L;
    // The dust over the hole (pass 8 of FireSmoke.shader).
    internal static void BindCover(Boom b, MaterialPropertyBlock m)
    {
        float r = b.CoverWide; m.SetVector(k_veilAt, new Vector4(b.at.x, b.at.y - b.high * b.L, b.at.z, r)); m.SetVector(k_veilUp, new Vector4(b.up.x, b.up.y, b.up.z, Mathf.Min(r, b.CoverHigh)));
        m.SetVector(k_veilHow, new Vector4(b.CoverThick, 2.5f * Mathf.Min(1.6f, Shine(b)) * brightness / FireEye.Exposure, 0.35f / Mathf.Max(0.3f, b.R), b.age)); m.SetVector(k_veilDust, b.dust);
    }
    static readonly int k_veilAt = Id("_VeilAt"), k_veilUp = Id("_VeilUp"), k_veilHow = Id("_VeilHow"), k_veilDust = Id("_VeilDust");
    internal static void Bind(Boom b, MaterialPropertyBlock m, Vector3 eye)
    {
        var f = b.fluid; m.SetTexture(k_vel, f.vel[0]); m.SetTexture(k_gas, f.gas[0]); m.SetTexture(k_rest0, f.rest0[0]); m.SetTexture(k_rest1, f.rest1[0]); m.SetTexture(k_lit, f.lit[0]); m.SetTexture(k_seen, f.seen); m.SetTexture(k_lamp, f.lamp); m.SetFloat(k_lampOn, b.lampsOn ? 1f : 0f); float p = 1f - Mathf.Abs(f.phase.x - 1f), q = 1f - Mathf.Abs(f.phase.y - 1f), n = 1f / Mathf.Max(0.1f, Mathf.Sqrt(p * p + q * q)), c = b.box.w;
        Vector3 bolt = SmokeLamps.Flash, to = SmokeLamps.ToFlash(b.at + Vector3.up * b.L); m.SetVector(k_flashLook, new Vector4(bolt.x, bolt.y, bolt.z, b.flashOn ? 1f : 0f)); m.SetVector(k_flashTo, to);
        m.SetVector(k_world, new Vector4(b.at.x, b.at.y, b.at.z, b.L)); m.SetVector(k_corner, new Vector4(b.box.x, b.box.y, b.box.z, c / kFine)); m.SetVector(k_size, new Vector4(c * kN.x, c * kN.y, c * kN.z, Mathf.Min(b.owed, b.plume != null ? 0.14f * b.plume.Slow : 0.07f)));
        m.SetVector(k_look, new Vector4(kHides * b.Shown, 0.28f, p * n, q * n)); Vector3 soot = Vector3.Lerp(new Vector3(0.10f, 0.085f, 0.072f), new Vector3(0.15f, 0.137f, 0.125f), b.smoke); m.SetVector(k_soot, new Vector4(soot.x, soot.y, soot.z, 2.2f * brightness / FireEye.Exposure * (1f - 0.25f * b.heave) * (1f - b.eaten)));
        // from inside the fire all of it is as bright as can be: there the near gas shows less and the folds more (BlastLook.hlsl)
        float inside = 1f - Mathf.SmoothStep(0f, 1f, ((b.at + 0.6f * b.L * Vector3.up - eye).magnitude / (b.L * b.Room) - 1.0f) / 0.9f); m.SetVector(k_dust, new Vector4(b.dust.x, b.dust.y, b.dust.z, inside)); BindSteady(b, m);
    }
}
