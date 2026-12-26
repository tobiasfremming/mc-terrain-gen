using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// All smoke outside the fires' boxes, and all sparks. Every fire feeds the strongest column it stands close enough to (SmokeColumn.Pull); fires close together share one.
// Makes itself when first fed. FireRenderer draws it. See FIRE.md.
[DefaultExecutionOrder(60)]
public sealed class FireSmoke : MonoBehaviour
{
    public const int Columns = 16;
    static FireSmoke s_one;
    struct Fed { public bool cooled; public Vector3 at, wind, glow, lamp; public float kw, covers, size, gusts, ground; public Vector3 kind; public Col into; public FireSite site; public Vector3 heart; public float wide, burns; public FireBlast.Plume far, plume; }
    sealed class Col
    {
        public readonly SmokeColumn smoke = new SmokeColumn(); public Vector3 scene, own, went, lamp, glow; public float gusts, ground; public int fed; public Fed sum; public float left, hide; public FireBlast.Plume plume, far;       // plume: its fires are shown by that one, and it is hidden; far: it is what goes on beyond that one
       
        public readonly Func<Vector3, Vector3> wind; public Col() => wind = p => FireWind.At(scene, own, went, gusts, p, ground, Time.time) + FireWind.Blast(p);
    }
    readonly List<Fed> _fed = new List<Fed>(); readonly List<Col> _cols = new List<Col>(); readonly Stack<Col> _spare = new Stack<Col>();

    // One fire's smoke during dt. size: m, half the width of what burns. For fires that are no FireSite; a FireSite feeds its own unless its 'smokes' is off.
    // burns: kW of the flames, if more than what makes smoke here.
    public static void Feed(Vector3 at, float kilowatt, float size, SmokeKind kind, float dt, float burns = 0f)
    {
        if (!(dt > 0f) || Hushed) return; Vector3 k = default, heart = at; float wide = size; k[(int)kind] = 1f; at.y += Mathf.Max(0f, size - SmokeColumn.Widest(kilowatt)) + 0.05f * Mathf.Pow(Mathf.Max(0f, kilowatt), 0.4f);      /* from a whole crown: above it, not as wide as it */ Feed(at, kilowatt, size, k, CoversOf(kilowatt, k), FireWind.Lab, 0.5f, at.y - 3f, Vector3.zero, at, false, null, heart, wide, null, burns);
    }
    // m^2 of smoke a second from a fire. A good dry campfire: about what the fluid's box loses.
    public static float CoversOf(float kilowatt, Vector3 kind) => Mathf.Pow(Mathf.Max(0f, kilowatt), 0.7f) * (0.042f * kind.x + 0.28f * kind.y + 0.16f * kind.z);
    internal static void Feed(Vector3 at, float kilowatt, float size, Vector3 kind, float covers, Vector3 wind, float gusts, float ground, Vector3 glow, Vector3 lamp, bool cooled = false, FireSite site = null, Vector3? heart = null, float wide = 0f, FireBlast.Plume far = null, float burns = 0f)
    {
        if (FireRoot.Quits || !Application.isPlaying || site != null && !site.onGround && Hushed) return; if (!cooled) covers *= 1f - FireBlast.Taken(at); One._fed.Add(new Fed { at = at, kw = kilowatt, size = Mathf.Max(0.06f, size), kind = kind, covers = covers, wind = wind, gusts = gusts, ground = ground, glow = glow, lamp = lamp, cooled = cooled, site = site, heart = heart ?? at, wide = heart != null ? wide : 0f, far = far, burns = Mathf.Max(burns, kilowatt) });
    }
    internal static FireSmoke One
    {
        get { if (s_one == null) { s_one = FireRoot.New("Fire smoke").AddComponent<FireSmoke>(); } return s_one; }
    }
    public static bool Any => s_one != null && (s_one._cols.Count > 0 || FireSparks.Count > 0);
#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { FireWind.Lab = Vector3.zero; FireHeat.Others.Clear(); FireSparks.Clear(); s_one = null; s_hush = -9f; }
#endif
    static float s_hush = -9f;       // till when only camp fires and new blasts smoke: the trees and things that burnt are put back one after the other, and the last ones still burn
    static bool Hushed => Time.time < s_hush;
    internal static void Clear() { s_hush = Time.time + 3f; if (s_one == null) return; foreach (var c in s_one._cols) { c.smoke.puffs.Clear(); c.plume = null; s_one._spare.Push(c); } s_one._cols.Clear(); s_one._fed.Clear(); }
    void OnEnable() { s_one = this; FireRenderer.Attach(); }
    void OnDisable() { FireSmokeDraw.Release(); FireSparks.Clear(); if (FireSite.All.Count == 0 && !FireBlast.Any && !FireGround.Any) FireRenderer.Detach(); if (s_one == this) s_one = null; }

    void LateUpdate()
    {
        using var clocked = BlastClock.Of("FireSmoke.LateUpdate");
        float dt = Mathf.Min(Time.deltaTime, 0.1f); if (dt <= 0f) { _fed.Clear(); return; }
        FireRenderer.Attach(); var cam = Camera.main; Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
        Burn(eye, dt); foreach (var c in _cols) { c.fed = 0; c.sum = default; }
        for (int i = 0; i < _fed.Count; i++)
        {
            var f = _fed[i]; Col best = null, nearest = null; float most = -1f, near = float.MaxValue;
            foreach (var c in _cols) { if (c.far != f.far) continue; if (c.smoke.Pull(f.at, f.size, f.kw) >= 0f && c.smoke.Power > most) { most = c.smoke.Power; best = c; } float d = (c.smoke.from - f.at).sqrMagnitude; if (d < near) { near = d; nearest = c; } }
            // no column left for it: the nearest takes its smoke in, but stays where it is
            if (best == null && _cols.Count >= Columns) { if (nearest == null) continue; nearest.sum.covers += f.covers; continue; }
            if (best == null) { best = _spare.Count > 0 ? _spare.Pop() : new Col(); best.went = best.glow = Vector3.zero; best.sum = default; best.fed = 0; best.left = best.hide = 0f; best.plume = null; best.far = f.far; best.smoke.Begin(f.at, f.size); best.smoke.cooled = f.cooled; best.own = f.wind; _cols.Add(best); }
            f.into = best; _fed[i] = f;
            if (f.plume != null) { best.plume = f.plume; } float w = f.covers + 1e-3f * f.kw + 1e-5f; ref var s = ref best.sum; best.fed++;
            s.at += w * f.at; s.wind += w * f.wind; s.kind += w * f.kind; s.lamp += w * f.lamp; s.glow += f.glow; s.gusts += w * f.gusts; s.ground += w * f.ground; s.size += w * f.size; s.kw += f.kw; s.covers += f.covers; best.left += w;
        }
        for (int i = _cols.Count - 1; i >= 0; i--)
        {
            var c = _cols[i]; ref var s = ref c.sum; float w = c.left; c.left = 0f;
            if (c.fed > 0) { float k = 1f / w; c.own = s.wind * k; c.gusts = s.gusts * k; c.ground = s.ground * k; c.lamp = s.lamp * k; /* as wide as its fires stand */ Vector3 at = s.at * k; float size = s.size * k; if (c.fed > 1) foreach (var f in _fed) if (f.into == c) size = Mathf.Max(size, Mathf.Min(1.2f * (f.at - at).magnitude, 3f * f.size)); if (!c.smoke.cooled) { size = Mathf.Min(size, SmokeColumn.Widest(s.kw)); if (s.kw > 100f) at.y = Mathf.Max(at.y, c.ground + 1.3f * size); /* its rounded foot never stands on the ground */ } Vector3 of = s.kind * k; float soot = c.far != null ? 0f : SmokeColumn.Sooty(s.kw) * of.x; of.x -= soot; of.z += soot; c.smoke.Feed(at, size, s.covers, s.kw, of, dt); }
            else c.smoke.Feed(c.smoke.from, c.smoke.size, s.covers, 0f, Vector3.zero, dt);
            c.glow = Vector3.Lerp(c.glow, s.glow, 1f - Mathf.Exp(-dt / 0.1f)); c.scene = FireWind.Scene(c.smoke.from); c.went += c.own * dt;
            // a clear still night lays the air in layers: smoke stops and spreads
            float quiet = 1f - Mathf.Clamp01((c.scene + c.own).magnitude / 2.5f), dark = RenderSettings.sun != null ? Mathf.Clamp01(1f - RenderSettings.sun.intensity * Mathf.Max(0f, -RenderSettings.sun.transform.forward.y) * 2.5f) : 0f;
            c.smoke.stable = Mathf.Lerp(1.5e-4f, 1.2e-3f, quiet * dark); c.smoke.rain = SkyWeather.RainAt(c.smoke.from); c.smoke.Step(dt, c.wind);
            // hidden while its fires are shown as a plume. If the plume goes because an explosion needs the fluid, it is there again; if it goes because all is burnt, what is left of it is old and goes too
            if (c.plume != null) { bool burnt = c.plume.cold > 1f && !c.plume.boom.leaves; if (!burnt) c.hide = c.plume.Shown; if (c.plume.boom.fluid == null) { if (burnt) c.smoke.puffs.Clear(); c.plume = null; } } else c.hide = Mathf.Max(0f, c.hide - dt / 0.4f);
            if (c.smoke.Gone && c.fed == 0) { _cols.RemoveAt(i); _spare.Push(c); }
        }
        _fed.Clear(); FireSparks.Step(dt);
    }

    // Large fires near by get a fluid of their own (FirePlume): which of what was fed belongs to one, and the smoke that leaves its box.
    internal const float FarCovers = 0.05f, FarWide = 0.27f, FarPale = 0.2f; internal static readonly Vector3 FarKind = new Vector3(0.35f, 0.30f, 0.35f);       // thinned out it is grey
    static readonly List<FireBlast.Source> s_fires = new List<FireBlast.Source>(); static readonly List<int> s_of = new List<int>();
    void Burn(Vector3 eye, float dt)
    {
        s_fires.Clear(); s_of.Clear();
        for (int i = 0; i < _fed.Count; i++)
        {
            // a camp's fire feeds twice when it has a smoke fluid; a blast's hole and the far smoke of a plume are no fires
            var f = _fed[i]; if (!(f.wide > 0f) || f.kw < 1f) continue; if (f.site != null) { bool twice = false; for (int j = 0; j < s_fires.Count; j++) if (s_fires[j].site == f.site) { twice = true; s_of.Add(i); s_fires.Add(new FireBlast.Source { at = f.heart, wind = f.wind, kind = f.kind, size = f.wide, ground = f.ground, site = f.site }); break; } if (twice) continue; }
            s_of.Add(i); s_fires.Add(new FireBlast.Source { at = f.heart, wind = f.wind, kind = f.kind, kw = f.burns, size = f.wide, ground = f.ground, site = f.site });
        }
        FireBlast.Burn(s_fires, eye, dt);
        for (int i = 0; i < s_fires.Count; i++) if (s_fires[i].plume >= 0) { var f = _fed[s_of[i]]; f.plume = FireBlast.AllPlumes[s_fires[i].plume]; _fed[s_of[i]] = f; }
        // beyond the box: wide and thin, already cooled
        foreach (var q in FireBlast.AllPlumes) if (q.boom.t > 6f && q.cold < 4f)
        {
            float W = q.wide * q.boom.L; Vector3 at = q.mid + q.axis * (0.55f * 1.5f * W); Feed(at, q.kw, FarWide * W, Vector3.Lerp(q.kind, FarKind, FarPale), FarCovers * W * W, q.wind, 0.5f, q.ground, Vector3.zero, at, true, null, null, 0f, q);
        }
    }

    // Pieces of all columns for one camera; y: how far off. least: m between two puffs per m of distance.
    internal void Show(List<SmokeColumn.Seen> puffs, List<Vector2> pieces, Vector3 eye, float least)
    {
        puffs.Clear(); pieces.Clear();
        foreach (var c in _cols)
        {
            int first = puffs.Count, n = c.smoke.Show(puffs, least * (c.smoke.from - eye).magnitude, FireSmokeDraw.Tame(c.glow), c.lamp);
            if (FireBlast.All.Count > 0) for (int i = first; i < first + n; i++) { var p = puffs[i]; p.across.w *= 1f - FireBlast.Taken(p.at); puffs[i] = p; }
            if (c.hide > 0f || c.far != null) for (int i = first; i < first + n; i++) { var p = puffs[i]; p.across.w *= (1f - c.hide) * (c.far != null ? FireBlast.Beyond(c.far, p.at) : 1f); puffs[i] = p; }
            for (int i = first; i + 1 < first + n; i++) { Vector4 a = puffs[i].at, b = puffs[i + 1].at; if (puffs[i].across.w + puffs[i + 1].across.w < 1e-5f) continue; pieces.Add(new Vector2(i, Vector3.Distance(eye, 0.5f * ((Vector3)a + (Vector3)b)))); }
        }
        FireBlast.Streaks(puffs, pieces, eye);
    }
}

// Glowing sparks and flakes of ash, in the same wind. Few: they stand for the ones one notices.
public static class FireSparks
{
    public struct Spark { public Vector3 at; public float size; public Vector3 go; public float heat; }        // m; m/s; heat 1 white-yellow .. 0 dark. As FireSpark in FireSmoke.shader
    struct Life { public Vector3 own, scene, went; public float cools, lift, ground, turn; }
    public const int Most = 256, Stride = 32; static readonly Spark[] s_all = new Spark[Most]; static readonly Life[] s_life = new Life[Most]; static uint s_n = 1;
    public static int Count { get; private set; }
    internal static Spark[] All => s_all;
    static float Rnd() { s_n = s_n * 1664525u + 1013904223u; return (s_n >> 8) / 16777216f; }

    // A log falls into the fire, a branch breaks: a handful at once. size: m of the place they come from.
    public static void Burst(Vector3 at, float size, int count) { if (FireRoot.Quits || !Application.isPlaying) return; _ = FireSmoke.One; for (int i = 0; i < Mathf.Min(count, 60); i++) Add(at, size, FireWind.Lab, at.y - 1f, 1.5f); }
    internal static void Add(Vector3 at, float size, Vector3 own, float ground, float force)
    {
        if (Count >= Most || !Application.isPlaying) return; int i = Count++; bool flake = Rnd() < 0.22f; Vector3 off = new Vector3(Rnd() - 0.5f, Rnd() - 0.3f, Rnd() - 0.5f);
        s_all[i] = new Spark { at = at + off * size, go = new Vector3(off.x * 2.2f, 1.2f + 1.8f * Rnd(), off.z * 2.2f) * force + 0.3f * own, size = flake ? 0.004f + 0.004f * Rnd() : 0.0012f + 0.0014f * Rnd(), heat = flake ? 0.6f : 0.85f + 0.15f * Rnd() };
        float r = Rnd(); s_life[i] = new Life { own = own, scene = FireWind.Scene(at), went = Vector3.zero, cools = flake ? 0.20f + 0.25f * Rnd() : 0.25f + 1.1f * r * r, lift = flake ? 1.1f : 1.9f + Rnd(), ground = ground, turn = Rnd() * 100f };
    }
    internal static void Step(float dt)
    {
        for (int i = Count - 1; i >= 0; i--)
        {
            ref var s = ref s_all[i]; ref var l = ref s_life[i]; s.heat -= l.cools * dt; if (s.heat <= 0.02f || s.at.y < l.ground + 0.01f && s.go.y < 0f) { Count--; s_all[i] = s_all[Count]; s_life[i] = s_life[Count]; continue; }
            float t = Time.time * 1.7f + l.turn, high = s.at.y - l.ground; l.went += l.own * dt; Vector3 air = FireWind.At(l.scene, l.own, l.went, 0.6f, s.at, l.ground, Time.time) + FireWind.Blast(s.at);
            // hot air lifts it at first; then it sinks slowly. It wavers.
            air += new Vector3(FireNoise.At(t, l.turn, 0f), 0.5f * FireNoise.At(t, l.turn, 9f), FireNoise.At(t, l.turn, 17f)) * (0.9f + 0.15f * air.magnitude); air.y += l.lift * Mathf.Exp(-high / 2.5f) - 0.35f;
            s.go = Vector3.Lerp(s.go, air, 1f - Mathf.Exp(-dt * (s.size > 0.0035f ? 4f : 2.5f))); s.at += s.go * dt;
        }
    }
    internal static void Clear() => Count = 0;
}

// The objects that fire makes for itself while it plays. They have no DontSave: such an object outside every scene is still there after Play in the Editor,
// and the next Play begins with it. In the scene of DontDestroyOnLoad they go when Play ends, whatever happened before.
static class FireRoot
{
    // Play is ending: make nothing any more, it would stay.
    public static bool Quits { get; private set; }
    public static GameObject New(string name) { var go = new GameObject(name); if (Application.isPlaying) UnityEngine.Object.DontDestroyOnLoad(go); else go.hideFlags = HideFlags.HideAndDontSave; return go; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Fresh()
    {
        Quits = false; Application.quitting -= End; Application.quitting += End;
#if UNITY_EDITOR
        Sweep(); UnityEditor.EditorApplication.playModeStateChanged -= After; UnityEditor.EditorApplication.playModeStateChanged += After;
#endif
    }
    static void End() => Quits = true;
#if UNITY_EDITOR
    static void After(UnityEditor.PlayModeStateChange now) { if (now != UnityEditor.PlayModeStateChange.EnteredEditMode) return; UnityEditor.EditorApplication.playModeStateChanged -= After; FireSmokeDraw.Release(); FireRenderer.Detach(); Sweep(); }
    // What an earlier Play left lying about. These three are never part of a saved scene. What is only destroyed 'later' when Play ends stays if it has DontSave: so textures and lamps by their names as well.
    static readonly HashSet<string> s_ours = new HashSet<string> { "Blast", "Blast ground", "Smoke noise", "Fire colours", "Fire curl", "Fire detail places", "Fire divergence", "Fire gas", "Fire gas, carried", "Fire noise", "Fire pressure", "Fire solids", "Fire tiles kept", "Fire tiles seen", "Fire tiles with gas", "Fire velocity", "Smoke", "Smoke blocks", "Smoke curl", "Smoke detail places", "Smoke divergence", "Smoke light", "Smoke pressure", "Smoke velocity", "Smoke, carried", "Fire warming", "Blast light", "Blast light, warming", "Ground fire light", "Fire lamp", "Fire lamp, top", "Fuel fire", "Fire shaders" };
    static void Sweep()
    {
        Sweep<FireGround>(); Sweep<FireSmoke>(); Sweep<FireBlast>();
        foreach (var t in Resources.FindObjectsOfTypeAll<Texture>()) if (Ours(t)) { if (t is RenderTexture r) r.Release(); UnityEngine.Object.DestroyImmediate(t); }
        foreach (var l in Resources.FindObjectsOfTypeAll<Light>()) if (l != null && Ours(l.gameObject)) UnityEngine.Object.DestroyImmediate(l.gameObject);
    }
    static bool Ours(UnityEngine.Object o) => o != null && (o.hideFlags & HideFlags.DontSave) == HideFlags.DontSave && s_ours.Contains(o.name) && !UnityEditor.EditorUtility.IsPersistent(o);
    static void Sweep<T>() where T : MonoBehaviour { foreach (var o in Resources.FindObjectsOfTypeAll<T>()) if (o != null && !UnityEditor.EditorUtility.IsPersistent(o)) UnityEngine.Object.DestroyImmediate(o.gameObject); }
#endif
}
