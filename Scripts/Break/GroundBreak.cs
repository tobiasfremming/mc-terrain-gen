using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Rendering;

// Ground that can be dug by a blast: the world (MCChunkManager) or a lab's patch (GroundPatch).
public interface IBreakGround
{
    bool Covers(Vector3 p);
    DensityField Solid { get; }                     // with everything dug so far, as colliders see it
    TerrainModificationSystem Edits { get; }
    GroundStuff StuffAt(Vector3 p);
    Vector3 UpAt(Vector3 p);
}

// What a blast does to the ground. It listens to Explosion.Happened by itself; nothing has to be put in a scene, and until the first blast it is not there. The hole is worked out and
// written into the terrain's edits on a worker (GroundCrater), the terrain remeshes as after any dig, and the dirt is drawn from what was worked out once: no work at rest but the draws.
public sealed class GroundBreak : MonoBehaviour
{
    // Real craters are small: a stick on soil opens half a metre, and the terrain's voxels are half a metre too. 1 is life size
    public static float Bigger = 3f;
    public static int MostHoles = 24;               // how many keep their dirt; the oldest go first (the holes themselves stay)
    public static readonly List<IBreakGround> Patches = new List<IBreakGround>();
    public static event Action<GroundCrater> Cratered;      // once the hole is known: foot, n, radius, depth, stuff (colours). For the dust in the air
    public static event Action<GroundCrater> Flung;         // its clods leave the ground now: clods, staying (biggest first)
    public static float MainMs = 0.5f;              // ms a frame for new holes on the main thread; one step is always done, however long it takes
    public static GroundBreak Instance { get; private set; }

    const int kBodies = 6, kNear = 80, kShapes = 3; const float kBodiesWithin = 60f;

    sealed class Hole
    {
        public GroundCrater c; public IBreakGround ground; public Task task; public volatile int stage; public ushort[] pixels;     // stage: 0 working, 1 written, 2 thrown, -1 nothing
        public bool shown, thrown, landed; public float asked; public int step, body; public Texture2D cracked; public MaterialPropertyBlock slab; public float age0; public Texture2D map; public GraphicsBuffer clods; public MaterialPropertyBlock cover, far; public Bounds bounds, wide; public Matrix4x4 at; public Rigidbody[] bodies; public float bodiesUntil; public GrassBender bender;
        public MaterialPropertyBlock tuft, sprayBig, spraySmall; public MaterialPropertyBlock[] lumps; public Bounds sprayIn; public float blast, sprayUntil; public int off; public Texture2D fresh; public int repaint; public bool quiet; public float quietFrom; public int quietFrame;       // fresh, repaint: its map made anew, step by step; off: bodies let go so far; quiet: only to warm up, nobody sees or hears of it
    }
    readonly List<Hole> _holes = new List<Hole>(); readonly Stack<Rigidbody> _pool = new Stack<Rigidbody>(); Material _cover, _clods; Mesh _box, _small, _sharpSmall, _plate, _block, _tuft; readonly Mesh[] _round = new Mesh[kShapes], _sharp = new Mesh[kShapes]; GraphicsBuffer _spray; int _seed = 1; bool _broken;
    readonly Vector4[] _bare = new Vector4[32];
    public int Working { get { int n = 0; foreach (var h in _holes) if (!h.thrown && !h.quiet) n++; return n; } }
    public int Holes { get { int n = 0; foreach (var h in _holes) if (!h.quiet) n++; return n; } }
    public GroundCrater Last { get; private set; }

    // ---- being called ------------------------------------------------------------------------------------

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Listen() { Explosion.Happened -= OnBlast; Explosion.Happened += OnBlast; Shader.SetGlobalInt("_GroundBareCount", 0); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Fresh() { Instance = null; Patches.Clear(); Cratered = null; Flung = null; Heave = 0f; MainMs = 0.5f; Warms = true; Warm = false; s_asked = false; Array.Clear(Took, 0, Took.Length); Array.Clear(Worst, 0, Worst.Length); Bigger = 3f; MostHoles = 24; Shader.SetGlobalFloat("_GroundWashed", 0f); }

    static void OnBlast(ExplosionHit hit) => Do(hit.point, hit.energy, false, 0f, s_heave != null ? (float)s_heave.GetValue(hit) : Heave);
    // How slow a charge is: 0 dynamite, 1 black powder. From ExplosionHit.heave where BREAK has it, else this
    public static float Heave; static readonly System.Reflection.FieldInfo s_heave = Of(typeof(ExplosionHit).GetField("heave")); static System.Reflection.FieldInfo Of(System.Reflection.FieldInfo f) => f != null && f.FieldType == typeof(float) ? f : null;

    // A heavy thing falls on the ground: a boulder, a trunk. energy: J (mass x 9.81 x height); width: m, of what touches. Soft ground gets a dent; rock does not mind
    public static void Hit(Vector3 point, float energy, float width) => Do(point, energy, true, width);

    // Rain washes the lying dirt paler, 0..1. Nobody calls it yet
    public static void Wash(float amount) => Shader.SetGlobalFloat("_GroundWashed", Mathf.Clamp01(amount));

    static IBreakGround GroundAt(Vector3 p) { foreach (var g in Patches) if (g.Covers(p)) return g; return WorldGround.Here; }

    // The ground at a place, its colours too (dry: its dust). At once, on the main thread. False: no ground of ours here
    public static bool StuffAt(Vector3 p, out GroundStuff stuff) { var g = GroundAt(p); if (g == null || g.Edits == null) { stuff = default; return false; } stuff = g.StuffAt(p); return true; }

    static void Do(Vector3 p, float energy, bool dent, float width, float heave = 0f)
    {
        if (!Application.isPlaying) return; var ground = GroundAt(p); if (ground == null || ground.Edits == null || ground.Solid == null) return;
        if (Instance == null) { Instance = new GameObject("Ground Break").AddComponent<GroundBreak>(); } if (Instance._broken) return; Instance.Begin(ground, p, energy, dent, width, heave);
    }

    Hole Begin(IBreakGround ground, Vector3 p, float energy, bool dent, float width, float heave, bool quiet = false)
    {
        var stuff = ground.StuffAt(p); if (dent && energy / stuff.strength < 0.0008f) return null; var edits = ground.Edits.physical;
        var h = new Hole { ground = ground, quiet = quiet, blast = Time.timeSinceLevelLoad, c = new GroundCrater { at = p, up = ground.UpAt(p), energy = energy, size = Bigger, now = Time.time, gravity = Physics.gravity.magnitude, seed = _seed++ * 7 + 3, stuff = stuff, field = ground.Solid, edits = edits, cell = edits.voxelSize, dent = dent, width = width, heave = Mathf.Clamp01(heave), waits = GroundTell.Waits(ground.Edits) } };
        _holes.Add(h); if (!dent) { _watch.Restart(); using (s_marks[kFirst].Auto()) Spray(h); if (!quiet) { float ms = (float)_watch.Elapsed.TotalMilliseconds; Took[kFirst] = ms; Worst[kFirst] = Mathf.Max(Worst[kFirst], ms); } } Next(); return h;
    }

    // The first dirt, at once: where the ground is and how big the hole will be are only guessed here
    void Spray(Hole h)
    {
        var c = h.c; float e = c.energy * c.size * c.size * c.size, w = GroundSize.CubeRoot(e), step = Mathf.Max(0.14f * w, 0.1f); Vector3 foot = c.at; bool In(Vector3 q) => c.field.Sample(q, c.cell) > c.field.isoLevel; bool solid = In(foot), found = false;
        for (int i = 0; i < 9 && !found; i++) { var q = foot + c.up * (solid ? step : -step); if (In(q) != solid) { found = true; Vector3 a = foot, b = q; for (int k = 0; k < 3; k++) { var m = 0.5f * (a + b); if (In(m) == solid) a = m; else b = m; } foot = b; } else foot = q; }
        if (!found) return; GroundSize.Hole(e, Vector3.Dot(foot - c.at, c.up), c.stuff, out float r, out _); if (r < 0.12f) return; float slow = GroundSpray.Slow(r, c.gravity);
        Vector3 u = Vector3.Cross(c.up, Mathf.Abs(c.up.y) < 0.9f ? Vector3.up : Vector3.right).normalized, v = Vector3.Cross(u, c.up); Vector4 V(Vector3 q, float a) => new Vector4(q.x, q.y, q.z, a); Vector3 damp = GroundCrater.Linear(c.stuff.damp), dry = GroundCrater.Linear(c.stuff.dry);
        MaterialPropertyBlock Block(int from) { var m = Lumps(_spray, from, 1, h.blast, c); m.SetVector("_SprayFoot", V(foot, r)); m.SetVector("_SprayU", V(u, slow)); m.SetVector("_SprayV", V(v, 0f)); m.SetVector("_SprayN", V(c.up, 0f)); m.SetVector("_SprayDamp", V(damp, 0f)); m.SetVector("_SprayDry", V(Vector3.Lerp(damp, dry, 0.8f), 0f)); return m; }
        h.sprayBig = Block(0); h.spraySmall = Block(GroundSpray.Big); h.sprayUntil = h.blast + GroundSpray.Lasts * slow; h.sprayIn = h.quiet ? Everywhere() : new Bounds(foot + c.up * (2.4f * r), Vector3.one * (13f * r));
    }
    static MaterialPropertyBlock Lumps(GraphicsBuffer all, int from, int step, float born, GroundCrater c) { var m = new MaterialPropertyBlock(); m.SetBuffer("_Clods", all); m.SetInt("_ClodsFrom", from); m.SetInt("_ClodsStep", step); m.SetVector("_ClodsWhen", new Vector4(born, 0f, 0f, 0f)); m.SetVector("_ClodsDown", -c.up * c.gravity); return m; }

    // ---- the first blast must not stall: one hidden hole in soil and one in rock after the start, far below, through the very same steps and draws ------------------

    public static bool Warms = true; public static bool Warm { get; private set; }     // Warm: done
    static bool s_asked;
    // Asked now and then (GroundMoved) until there is ground
    internal static void WarmLater() { if (s_asked || !Warms || Instance != null || Patches.Count == 0 && WorldGround.Here == null) return; s_asked = true; Instance = new GameObject("Ground Break").AddComponent<GroundBreak>(); if (!Instance._broken) Instance.StartCoroutine(Instance.WarmUp()); }

    System.Collections.IEnumerator WarmUp()
    {
        float until = Time.unscaledTime + 5f; while (Time.unscaledTime < until && (Camera.main == null || Time.timeSinceLevelLoad < 0.6f)) yield return null; if (Camera.main == null) yield break; Transform eye = Camera.main.transform;
        var hidden = new Hidden(eye.position + Vector3.down * 2000f); yield return null; Rehearse(eye.position); yield return null; GroundMoved.Rehearse(eye.position + Vector3.down * 3000f); yield return null;
        foreach (int kind in new[] { (int)GroundKind.Soil, (int)GroundKind.Rock }) { var h = Begin(hidden, hidden.On(kind), 100f * Explosion.Stick, false, 0f, 0f, true); while (h != null && _holes.Contains(h)) yield return null; }
        hidden.Done(); Warm = true;
    }
    // What a blast asks of the real ground in its first frame: the hidden holes do not go that way
    static void Rehearse(Vector3 p)
    {
        var g = GroundAt(p); if (g == null || g.Edits == null || g.Solid == null) return; if (s_heave != null) _ = (float)s_heave.GetValue(new ExplosionHit()); StuffAt(p, out var stuff); _ = g.UpAt(p); _ = g.Solid.Sample(p, 0.5f); _ = GroundTell.Waits(g.Edits); GroundSize.Hole(Explosion.Stick, 0f, stuff, out _, out _);
    }
    static Bounds Everywhere() { var cam = Camera.main; return new Bounds(cam != null ? cam.transform.position : Vector3.zero, Vector3.one * 60f); }      // in sight wherever one looks, so that it really is drawn
    static bool Compiling() {
#if UNITY_EDITOR
        return UnityEditor.ShaderUtil.anythingCompiling;
#else
        return false;
#endif
    }

    // Ground nobody ever sees, with edits of its own
    sealed class Hidden : IBreakGround
    {
        readonly GroundStripes _g; readonly ModifiedDensityField _f; public TerrainModificationSystem Edits { get; } public DensityField Solid => _f;
        public Hidden(Vector3 at) { _g = ScriptableObject.CreateInstance<GroundStripes>(); _g.hideFlags = HideFlags.HideAndDontSave; _g.origin = at; _g.stripe = 100f; _g.length = 200f; Edits = new TerrainModificationSystem(0.5f, 20f) { baseField = _g, maxDepth = 1000f }; Edits.RegionModified += (b, p) => { }; _f = ModifiedDensityField.Create(_g, Edits.physical, Edits.visual); }
        public Vector3 On(int kind) { float x = _g.Middle(Array.IndexOf(GroundStripes.Kinds, (GroundKind)kind)); return new Vector3(x, _g.Height(x, _g.origin.z) + 0.05f, _g.origin.z); }
        public bool Covers(Vector3 p) => false; public GroundStuff StuffAt(Vector3 p) => _g.StuffAt(p); public Vector3 UpAt(Vector3 p) => Vector3.up; public void Done() { GroundMoved.Gone(_f); GroundMoved.Gone(_g); }
    }

    // Blasts that touch each other wait for one another, for each digs in what the one before has left
    void Next()
    {
        int busy = 0; foreach (var h in _holes) if (h.task != null && h.stage >= 0 && h.stage < 2) busy++;
        for (int i = 0; i < _holes.Count && busy < 3; i++)
        {
            var h = _holes[i]; if (h.task != null) continue; bool wait = false; float reach = 4f * GroundSize.CubeRoot(h.c.energy) * h.c.size + 4f;
            for (int k = 0; k < i && !wait; k++) { var o = _holes[k]; if (o.landed || o.stage < 0) continue; wait = (o.c.at - h.c.at).magnitude < reach + 4f * GroundSize.CubeRoot(o.c.energy) * o.c.size; } if (wait) continue;
            busy++; h.c.now = Time.time;
            h.task = Task.Run(() => { try { if (!h.c.Plan()) { h.stage = -1; return; } h.c.Write(); h.pixels = h.c.Pixels(); h.stage = 1; h.c.Throw(h.c.dent ? 40 : h.c.Lumps, h.c.dent ? 30 : h.c.Grains, h.c.dent ? 0 : kBodies); h.stage = 2; } catch (Exception e) { h.c.error = e; h.stage = -1; } });
        }
    }

    // ---- from frame to frame -----------------------------------------------------------------------------

    void Awake()
    {
        _cover = Resources.Load<Material>("Break/GroundCover"); _clods = Resources.Load<Material>("Break/GroundClods"); if (_cover == null || _clods == null) { Debug.LogError("[GroundBreak] Resources/Break/GroundCover and GroundClods are missing.", this); _broken = true; return; }
        GroundMoved.Dug += Dug; _box = GroundMeshes.Box(); for (int i = 0; i < kShapes; i++) { _round[i] = GroundMeshes.Clod(i, true, false); _sharp[i] = GroundMeshes.Clod(i + 5, true, true); } _small = GroundMeshes.Clod(3, false, false); _sharpSmall = GroundMeshes.Clod(4, false, true); _tuft = GroundMeshes.Tuft();
        _spray = new GraphicsBuffer(GraphicsBuffer.Target.Structured, GroundSpray.Count, GroundClod.Stride); _spray.SetData(GroundSpray.Make()); _plate = GroundMeshes.Slab(0.16f); _block = GroundMeshes.Slab(0.5f);
    }

    void Update()
    {
        using var clocked = BlastClock.Of("GroundBreak.Update");
        bool freed = false; _bareNow = false;
        for (int i = 0; i < _holes.Count; i++)
        {
            var h = _holes[i]; if (h.stage < 0) { if (h.c.error != null) Debug.LogException(h.c.error, this); Drop(h); _holes.RemoveAt(i--); freed = true; continue; }
            if (h.stage == 2 && !h.landed && (!h.c.waits || h.step > 0 && (h.c.Landed || Time.unscaledTime - h.asked > 3f))) { h.landed = true; freed = true; }
            if (h.quiet && h.thrown) { float t = Time.unscaledTime - h.quietFrom; if (t > 1.5f && Time.frameCount - h.quietFrame > 40 && !Compiling() || t > 10f) { Drop(h); _holes.RemoveAt(i--); freed = true; continue; } } if (h.thrown && h.bodies != null) Follow(h);
        }
        if (freed || Waiting()) Next(); Steps(); Stirs(); int done = 0; foreach (var h in _holes) if (h.thrown && !h.quiet) done++;
        for (int i = 0; i < _holes.Count && done > MostHoles; i++) if (_holes[i].thrown && _holes[i].landed) { Drop(_holes[i]); _holes.RemoveAt(i--); done--; _bareNow = true; }
        if (_bareNow) Bare(); Show();
    }
    bool Waiting() { foreach (var h in _holes) if (h.task == null) return true; return false; }

    // ---- what a new hole needs of the main thread, in steps, as many a frame as fit in MainMs ------------

    public static readonly string[] StepNames = { "tell the terrain", "dirt: a map", "dirt: fill it", "dirt: to the GPU", "cracks: a map", "cracks: fill it", "cracks: to the GPU", "paint", "press the grass", "clods: a buffer", "clods: to the GPU", "one body", "clods: launch", "let one body go", "tell the others", "first dirt", "what lay there" };
    public static readonly float[] Took = new float[17], Worst = new float[17]; const int kFirst = 15, kNeedsClods = 9;       // ms, the last time and the longest so far. In the Profiler: "GroundBreak: " and the name
    static readonly ProfilerMarker[] s_marks = Array.ConvertAll(StepNames, s => new ProfilerMarker("GroundBreak: " + s)); readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch(); bool _bareNow;

    void Steps()
    {
        double spent = 0.0; for (int i = 0; i < _holes.Count; i++)
        {
            var h = _holes[i]; while (!h.thrown && h.stage >= (h.step < kNeedsClods ? 1 : 2))
            {
                if (spent >= MainMs) return; int s = h.step; _watch.Restart(); bool did; using (s_marks[s].Auto()) did = Step(h, s); if (!did) continue;
                float ms = (float)_watch.Elapsed.TotalMilliseconds; spent += ms; if (h.quiet) continue; Took[s] = ms; Worst[s] = Mathf.Max(Worst[s], ms);
            }
        }
    }

    // One step; false when there was nothing to do
    bool Step(Hole h, int s)
    {
        var c = h.c; if (s != 11 && s != 13) h.step++;
        switch (s)
        {
            case 0: if (!h.quiet) Last = c; h.asked = Time.unscaledTime; if (c.voxels == 0) return false; if (!h.quiet) Stir(h); _telling = true; try { if (c.totals != null) { GroundTell.Set(h.ground.Edits, c.from, c.count, c.totals); c.totals = null; } else { if (c.radius > 2.5f) GroundTell.Changed(h.ground.Edits, new Bounds(c.foot, Vector3.one * (1.2f * c.radius))); GroundTell.Changed(h.ground.Edits, c.changed); } } finally { _telling = false; } return true;       // a big one: its middle is remeshed first
            case 1: h.map = Map(GroundCrater.N, TextureFormat.RGBAHalf); return true;
            case 2: h.map.SetPixelData(h.pixels, 0); h.pixels = null; return true;
            case 3: h.map.Apply(false, true); return true;
            case 4: if (c.cracks == null) return false; h.cracked = Map(GroundCracks.N, TextureFormat.RG16); return true;
            case 5: if (c.cracks == null) return false; h.cracked.SetPixelData(c.cracks, 0); c.cracks = null; return true;
            case 6: if (h.cracked == null) return false; h.cracked.Apply(false, true); return true;
            case 7: Paint(h); return true;
            case 8: if (c.dent || c.stuff.kind == GroundKind.Rock) return false; Flatten(h); return true;
            case 9: if (c.clods.Length == 0) return false; h.clods = new GraphicsBuffer(GraphicsBuffer.Target.Structured, c.clods.Length, GroundClod.Stride); return true;
            case 10: if (h.clods == null) return false; h.clods.SetData(c.clods); return true;
            case 11:
                if (h.body == 0) { var cam = Camera.main; if (c.big > 0 && cam != null && (h.quiet || (cam.transform.position - c.foot).sqrMagnitude < kBodiesWithin * kBodiesWithin)) h.bodies = new Rigidbody[c.big]; }
                if (h.bodies == null || h.body >= h.bodies.Length) { h.step++; return false; } h.bodies[h.body] = Body(c, h.body); h.body++; return true;
            case 12: Launch(h); return h.clods != null;
            case 13: if (h.bodies == null || h.off >= h.bodies.Length) { h.step++; return false; } Let(h, h.off); h.off++; return true;
            default: h.thrown = true; h.quietFrom = Time.unscaledTime; h.quietFrame = Time.frameCount; if (h.quiet || c.dent || h.clods == null) return false; Flung?.Invoke(c); return true;
        }
    }
    static Texture2D Map(int n, TextureFormat f) => new Texture2D(n, n, f, false, true, true) { name = "Ground hole", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };

    void Paint(Hole h)
    {
        var c = h.c; h.shown = true; _bareNow = true;
        float slack = 0.1f + 0.7f * c.cell + 0.1f * c.radius, lo = c.low - slack, hi = c.high + slack; var m = h.cover = new MaterialPropertyBlock(); bool rock = h.cracked != null; Vector4 V(Vector3 v, float w) => new Vector4(v.x, v.y, v.z, w);
        h.age0 = Time.timeSinceLevelLoad; m.SetTexture("_GroundMap", h.map); m.SetTexture("_GroundCracks", rock ? h.cracked : Texture2D.blackTexture); m.SetVector("_GroundFoot", V(c.foot, c.half)); m.SetVector("_GroundU", V(c.u, c.radius)); m.SetVector("_GroundV", V(c.v, slack)); m.SetVector("_GroundN", V(c.n, h.age0));
        m.SetVector("_GroundDry", V(GroundCrater.Linear(c.stuff.dry), rock ? 1f : 0f)); m.SetVector("_GroundDamp", V(GroundCrater.Linear(c.stuff.damp), c.stuff.rough)); m.SetVector("_GroundBurnt", V(GroundCrater.Linear(c.stuff.scorched), c.seed % 97)); m.SetVector("_GroundBox", new Vector4(lo, hi, c.gravity, c.used)); m.SetFloat("_GroundLayers", c.dent ? 0f : c.Layers);
        h.bounds = Box(c, c.used, lo, hi); h.wide = h.bounds; h.at = Matrix4x4.identity; if (h.quiet) h.bounds = h.wide = Everywhere(); else if (!c.dent) Cratered?.Invoke(c);
    }
    static Bounds Box(GroundCrater c, float half, float lo, float hi) { var b = new Bounds(c.World(-half, -half, lo), Vector3.zero); for (int i = 1; i < 8; i++) b.Encapsulate(c.World((i & 1) != 0 ? half : -half, (i & 2) != 0 ? half : -half, (i & 4) != 0 ? hi : lo)); return b; }

    // The lumps leave. They began a little before this: the blast was some frames ago
    void Launch(Hole h)
    {
        var c = h.c; if (h.clods == null) return; float born = Mathf.Max(h.blast, Time.timeSinceLevelLoad - 0.12f); if (!h.quiet) h.wide.Encapsulate(c.seen); h.age0 = born; h.bodiesUntil = Time.time + 10f;
        h.lumps = new MaterialPropertyBlock[kShapes]; for (int i = 0; i < kShapes; i++) h.lumps[i] = Lumps(h.clods, i, kShapes, born, c); h.far = Lumps(h.clods, Mathf.Min(kNear, c.staying), 1, born, c); if (c.slabs > 0) h.slab = Lumps(h.clods, c.clods.Length - c.slabs, 1, born, c);
        if (c.stuff.kind == GroundKind.Soil && !c.dent) { h.tuft = Lumps(h.clods, 1, kShapes, born, c); h.tuft.SetVector("_ClodsGreen", new Vector4(0.115f, 0.135f, 0.040f, 1f)); }
    }
    void Let(Hole h, int i)
    {
        var r = h.bodies[i]; ref var k = ref h.c.clods[i]; Vector3 g = -h.c.up * h.c.gravity; float t = Mathf.Max(0f, Time.timeSinceLevelLoad - h.age0 - k.start);
        r.transform.SetPositionAndRotation(k.from + k.speed * t + g * (0.5f * t * t), k.turn); r.gameObject.SetActive(true); r.linearVelocity = k.speed + g * t; r.angularVelocity = new Vector3(k.turn.x, k.turn.y, k.turn.z) * 9f;
    }

    // The biggest lumps are bodies until they lie still; then they are drawn like the rest and nothing is left of the body
    Rigidbody Body(GroundCrater c, int i)       // asleep until the launch
    {
        Rigidbody r; if (_pool.Count > 0) r = _pool.Pop(); else { var o = new GameObject("Clod"); o.SetActive(false); o.transform.SetParent(transform, false); o.AddComponent<BoxCollider>(); r = o.AddComponent<Rigidbody>(); r.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; r.interpolation = RigidbodyInterpolation.Interpolate; }
        ref var k = ref c.clods[i]; r.GetComponent<BoxCollider>().size = Vector3.one * (0.62f * k.size); r.mass = 0.4f * k.size * k.size * k.size * (c.stuff.kind == GroundKind.Rock ? 2600f : 1700f); r.linearDamping = 0.02f; r.angularDamping = 0.6f; r.transform.SetPositionAndRotation(k.from, k.turn); return r;
    }
    void Follow(Hole h)
    {
        var c = h.c; bool moving = false; for (int i = 0; i < h.bodies.Length; i++)
        {
            var r = h.bodies[i]; if (r == null) continue; ref var k = ref c.clods[i]; Vector3 p = r.transform.position; bool lost = Vector3.Dot(p - k.rest, c.up) < -6f, end = lost || r.IsSleeping() || Time.time > h.bodiesUntil;     // lost: there was no collider under it
            if (end && !lost && !r.IsSleeping() && r.linearVelocity.sqrMagnitude > 0.25f) Ask(new Request { where = new Bounds(p, Vector3.one * (2f * k.size + 0.2f)), ground = h.ground });      // its time is up in the air
            if (!lost) { k.rest = p; k.turn = r.transform.rotation; } k.land = -1f; if (end) { Back(r); h.bodies[i] = null; } else moving = true;
        }
        h.clods.SetData(c.clods, 0, 0, h.bodies.Length); if (!moving) h.bodies = null;
    }
    void Back(Rigidbody r) { if (r == null) return; r.gameObject.SetActive(false); _pool.Push(r); }

    // Grass: it is pressed down round the newest holes. That none grows in them needs a line in the grass itself: _GroundBare, _GroundBareCount (GROUND_BREAK.md)
    void Flatten(Hole h)
    {
        int n = 0; for (int i = _holes.Count - 1; i >= 0; i--) if (_holes[i].bender != null && ++n >= 6) { Destroy(_holes[i].bender.gameObject); _holes[i].bender = null; }
        var o = new GameObject("Pressed grass"); o.transform.SetParent(transform, false); o.transform.position = h.c.foot; float y = h.c.foot.y; h.bender = o.AddComponent<GrassBender>(); h.bender.radius = Mathf.Min(2f * h.c.radius, 6f); h.bender.strength = 1.5f; h.bender.heightAboveGroundFade = 0f; h.bender.groundHeight = (x, z) => y;
    }
    void Bare()
    {
        int n = 0; for (int i = _holes.Count - 1; i >= 0 && n < _bare.Length; i--) { var c = _holes[i].c; if (_holes[i].shown && !c.dent && !_holes[i].quiet) _bare[n++] = new Vector4(c.foot.x, c.foot.y, c.foot.z, 1.25f * c.radius); }
        for (int i = n; i < _bare.Length; i++) _bare[i] = Vector4.zero; Shader.SetGlobalVectorArray("_GroundBare", _bare); Shader.SetGlobalInt("_GroundBareCount", n);
    }

    void Show()
    {
        var cam = Camera.main; if (cam == null) return; Vector3 eye = cam.transform.position;
        foreach (var h in _holes)
        {
            int k = 0, only = Time.frameCount % 9; bool shades = Time.frameCount % 18 > 8; bool Mine() => !h.quiet || k++ == only;       // warming up: one draw a frame, first without its shadow
            void Draw(MaterialPropertyBlock m, Bounds b, Mesh mesh, int n, bool shadow) { if (n > 0 && Mine()) Graphics.RenderMeshPrimitives(new RenderParams(_clods) { matProps = m, worldBounds = b, shadowCastingMode = shadow && (!h.quiet || shades) ? ShadowCastingMode.On : ShadowCastingMode.Off, receiveShadows = true }, mesh, 0, n); }
            bool rock = h.c.stuff.kind == GroundKind.Rock || h.c.stuff.kind == GroundKind.Gravel;
            if (h.sprayBig != null) { if (Time.timeSinceLevelLoad > h.sprayUntil && !h.quiet) h.sprayBig = h.spraySmall = null; else { float d = Mathf.Sqrt(h.sprayIn.SqrDistance(eye)); if (d < 200f) { Draw(h.sprayBig, h.sprayIn, rock ? _sharp[0] : _round[0], GroundSpray.Big, d < 50f); Draw(h.spraySmall, h.sprayIn, rock ? _sharpSmall : _small, GroundSpray.Count - GroundSpray.Big, false); } } }
            if (!h.shown) continue; float far = Mathf.Sqrt(h.bounds.SqrDistance(eye)), R = h.c.radius; if (far < 60f + 60f * R && Mine()) { GroundLayer.Show(); Graphics.RenderMesh(new RenderParams(_cover) { matProps = h.cover, worldBounds = h.bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, _box, 0, h.at); }
            if (h.lumps == null || far > 140f) continue; bool flying = Time.timeSinceLevelLoad - h.age0 < h.c.lastLands; int near = Mathf.Min(kNear, h.c.staying), rest = (flying ? h.c.clods.Length - h.c.slabs : h.c.staying) - near;
            if (!flying) rest = Mathf.FloorToInt(rest * Mathf.Clamp01(1.25f - far / (35f + 25f * R)));       // the smallest go first, they are the last in the list
            for (int i = 0; i < kShapes; i++) Draw(h.lumps[i], h.wide, (rock ? _sharp : _round)[i], (near - i + kShapes - 1) / kShapes, far < 50f); if (h.slab != null) Draw(h.slab, h.wide, rock ? _plate : _block, h.c.slabs, far < 50f);
            if (h.tuft != null && far < 45f) Draw(h.tuft, h.wide, _tuft, (near + kShapes - 2) / kShapes, false); Draw(h.far, h.wide, rock ? _sharpSmall : _small, rest, false);
        }
    }

    // ---- what lies there when the ground changes: GroundStir on a worker, one change at a time; what comes of it one hole a frame -----------------------------------

    sealed class Request { public Bounds where; public IBreakGround ground; public Hole from; public float asked; public Task task; public readonly List<(Hole h, List<GroundStir.Moved> to, ushort[] map)> found = new List<(Hole, List<GroundStir.Moved>, ushort[])>(); public Exception error; }
    readonly List<Request> _asked = new List<Request>(); bool _telling;

    // Somebody has dug or filled
    void Dug(Bounds b)
    {
        if (_telling) return; b.Expand(1f); bool near = false; foreach (var h in _holes) near |= Lies(h) && h.wide.Intersects(b); if (!near) return; foreach (var h in _holes) if (h.bodies != null) foreach (var r in h.bodies) if (r != null && b.Contains(r.transform.position)) { r.WakeUp(); h.bodiesUntil = Mathf.Max(h.bodiesUntil, Time.time + 5f); }
        Ask(new Request { where = b, ground = GroundAt(b.center) });
    }
    void Ask(Request q)
    {
        q.asked = Time.unscaledTime; if (q.ground == null || q.ground.Solid == null) return; if (q.from == null) foreach (var o in _asked) if (o.task == null && o.from == null && o.ground == q.ground && o.where.Intersects(q.where)) { o.where.Encapsulate(q.where); return; } _asked.Add(q);
    }
    // A new hole
    void Stir(Hole n)
    {
        var c = n.c; var b = c.changed; b.Expand(1f); if (!c.dent) b.Encapsulate(new Bounds(c.foot, Vector3.one * (2f * GroundStir.Reach * c.radius))); Ask(new Request { where = b, ground = n.ground, from = n });
        foreach (var h in _holes) if (h != n && h.bodies != null) for (int i = 0; i < h.bodies.Length; i++)
        {
            var r = h.bodies[i]; if (r == null || !b.Contains(r.transform.position)) continue; r.WakeUp(); h.bodiesUntil = Mathf.Max(h.bodiesUntil, Time.time + 6f); float v = GroundStir.Push(c, r.transform.position, h.c.clods[i].size, h.c.stuff.kind == GroundKind.Rock ? 2600f : 1700f); if (v > 0.8f) r.AddForce(((r.transform.position - c.at).normalized + 0.8f * c.up).normalized * v, ForceMode.VelocityChange);
        }
    }
    static bool Lies(Hole h) => h.thrown && !h.quiet && h.clods != null;

    void Stirs()
    {
        foreach (var h in _holes) if (h.repaint > 0) { Repaint(h); break; } if (_asked.Count == 0) return; var q = _asked[0];
        if (q.task == null)
        {
            if (q.from != null && !q.from.landed && _holes.Contains(q.from)) return;       // its digging still waits its turn: the ground is the old one
            if (Time.unscaledTime - q.asked < 2f) foreach (var h in _holes) if (h != q.from && !h.quiet && h.stage >= 0 && !h.thrown && h.task != null && (h.c.at - q.where.center).magnitude < q.where.extents.magnitude + 8f * GroundSize.CubeRoot(h.c.energy) * h.c.size) return;      // its lumps are being worked out: they come first
            var s = new GroundStir { where = q.where, field = q.ground.Solid, cell = q.ground.Edits.physical.voxelSize, gravity = Physics.gravity.magnitude, up = q.ground.UpAt(q.where.center), seed = _seed++ * 13 + 5, hole = q.from?.c }; var on = new List<(Hole h, GroundClod[] clods, float age, bool[] held)>();
            foreach (var h in _holes) if (h != q.from && Lies(h) && (h.wide.Intersects(q.where) || h.bounds.Intersects(q.where))) on.Add((h, h.c.clods, Time.timeSinceLevelLoad - h.age0, h.c.big > 0 ? Array.ConvertAll(h.bodies ?? new Rigidbody[h.c.big], r => r != null) : null)); if (on.Count == 0) { _asked.RemoveAt(0); return; }
            q.task = Task.Run(() => { try { foreach (var o in on) { var to = s.Of(o.clods, o.h.c.staying, o.h.c.slabs, o.age, o.h.c.stuff, o.held); var map = s.Wipe(o.h.c) ? o.h.c.Pixels() : null; if (to.Count > 0 || map != null) q.found.Add((o.h, to, map)); } } catch (Exception e) { q.error = e; } }); return;
        }
        if (!q.task.IsCompleted) return; if (q.error != null) { Debug.LogException(q.error, this); _asked.RemoveAt(0); return; } if (q.found.Count == 0) { _asked.RemoveAt(0); return; }
        var f = q.found[q.found.Count - 1]; q.found.RemoveAt(q.found.Count - 1); if (f.h.clods == null) return; if (f.map != null) { f.h.pixels = f.map; if (f.h.repaint > 0) { Destroy(f.h.fresh); f.h.fresh = null; } f.h.repaint = 1; } _watch.Restart(); using (s_marks[16].Auto()) Take(f.h, f.to); Took[16] = (float)_watch.Elapsed.TotalMilliseconds; Worst[16] = Mathf.Max(Worst[16], Took[16]);
    }
    void Take(Hole h, List<GroundStir.Moved> to)
    {
        if (to.Count == 0) return; float age = Time.timeSinceLevelLoad - h.age0; int a = int.MaxValue, b = -1; var all = h.c.clods; foreach (var m in to)
        {
            if (h.bodies != null && m.i < h.bodies.Length && h.bodies[m.i] != null) continue; var c = m.c; if (m.flies) { c.start += age; c.land += age; float rise = Mathf.Max(Vector3.Dot(c.speed, h.c.up), 0f); h.wide.Encapsulate(c.from + h.c.up * (rise * rise / (2f * h.c.gravity) + c.size)); } h.wide.Encapsulate(new Bounds(c.rest, Vector3.one * c.size)); all[m.i] = c; a = Mathf.Min(a, m.i); b = Mathf.Max(b, m.i);
        }
        if (b >= a) h.clods.SetData(all, a, a, b - a + 1);
    }
    // As the steps of a new hole: a map, fill it, to the GPU; the old one is seen until then
    void Repaint(Hole h)
    {
        if (h.cover == null) { h.repaint = 0; return; } if (h.repaint == 1) h.fresh = Map(GroundCrater.N, TextureFormat.RGBAHalf); else if (h.repaint == 2) { h.fresh.SetPixelData(h.pixels, 0); h.pixels = null; } else { h.fresh.Apply(false, true); h.cover.SetTexture("_GroundMap", h.fresh); Destroy(h.map); h.map = h.fresh; h.fresh = null; h.repaint = -1; } h.repaint++;
    }

    // What is still being worked out or waits for its turn on this ground is dropped at once: its workers end by themselves, and nothing of it is written or seen any more
    public void Abandon(IBreakGround ground)
    {
        for (int i = _holes.Count - 1; i >= 0; i--) { var h = _holes[i]; if (h.ground == ground && !h.quiet && !(h.thrown && h.landed)) { Drop(h); _holes.RemoveAt(i); } }
        _asked.RemoveAll(q => q.ground == ground); Bare();
    }
    // The dirt of every hole goes; the holes in the terrain stay
    public void Clear() { for (int i = _holes.Count - 1; i >= 0; i--) if (_holes[i].thrown) { Drop(_holes[i]); _holes.RemoveAt(i); } Bare(); }
    void Drop(Hole h) { if (h.bodies != null) foreach (var r in h.bodies) Back(r); h.bodies = null; if (h.bender != null) Destroy(h.bender.gameObject); if (h.map != null) GroundMoved.Gone(h.map); if (h.fresh != null) GroundMoved.Gone(h.fresh); h.fresh = null; h.repaint = 0; if (h.cracked != null) GroundMoved.Gone(h.cracked); h.clods?.Dispose(); h.clods = null; h.lumps = null; h.far = h.slab = h.tuft = h.sprayBig = h.spraySmall = null; }
    void OnDestroy()
    {
        GroundMoved.Dug -= Dug; foreach (var q in _asked) { try { q.task?.Wait(2000); } catch (AggregateException) { } } _asked.Clear();
        foreach (var h in _holes) { try { h.task?.Wait(2000); } catch (AggregateException) { } Drop(h); } _holes.Clear(); _spray?.Dispose(); foreach (var m in new[] { _box, _small, _sharpSmall, _plate, _block, _tuft }) if (m != null) GroundMoved.Gone(m); for (int i = 0; i < kShapes; i++) { if (_round[i] != null) GroundMoved.Gone(_round[i]); if (_sharp[i] != null) GroundMoved.Gone(_sharp[i]); } if (Instance == this) Instance = null; Shader.SetGlobalInt("_GroundBareCount", 0);
    }

    // The generated world
    sealed class WorldGround : IBreakGround
    {
        MCChunkManager _m; static readonly WorldGround s_one = new WorldGround();
        public static IBreakGround Here { get { var m = MCChunkManager.Instance; if (m == null || !m.isActiveAndEnabled) return null; s_one._m = m; return s_one; } }
        public bool Covers(Vector3 p) => true;
        public DensityField Solid => _m.PhysicsField;
        public TerrainModificationSystem Edits => _m.Modifications;
        public GroundStuff StuffAt(Vector3 p) => GroundStuff.Of(_m.GroundAt(p), _m.HardnessAt(p));
        public Vector3 UpAt(Vector3 p) => _m.TryGetPlanetCenter(out var c, out _) ? (p - c).normalized : Vector3.up;
    }
}

// Lumps about 1 m across, and the box the cover is painted in
public static class GroundMeshes
{
    public static Mesh Box()
    {
        var p = new Vector3[8]; for (int i = 0; i < 8; i++) p[i] = new Vector3((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, ((i >> 2) & 1) - 0.5f);
        return new Mesh { name = "Ground box", hideFlags = HideFlags.HideAndDontSave, vertices = p, triangles = new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 } };
    }

    static float H(int i, int j) { float x = Mathf.Sin(i * 12.9898f + j * 78.233f) * 43758.55f; return x - Mathf.Floor(x); }

    // A clod or stone as it breaks: a block of flat faces, no two alike; fine: every face a little hollow or full. Earth is rounded off at the edges, a stone is not
    public static void Shape(int kind, bool fine, bool stone, List<Vector3> p, List<Vector3> n, List<int> t)
    {
        p.Clear(); n.Clear(); t.Clear(); int faces = fine ? 13 : 8, s = kind * 31 + 7; var way = new Vector3[faces]; var far = new float[faces]; var poly = new List<Vector3>(); var cut = new List<Vector3>();
        for (int i = 0; i < faces; i++) { float y = 1f - 2f * (i + 0.5f) / faces, r = Mathf.Sqrt(1f - y * y), w = 2.399963f * i + kind; way[i] = (new Vector3(r * Mathf.Cos(w), y, r * Mathf.Sin(w)) + 0.55f * new Vector3(H(i, s) - 0.5f, H(i, s + 1) - 0.5f, H(i, s + 2) - 0.5f)).normalized; far[i] = Mathf.Lerp(fine ? 0.29f : 0.27f, fine ? 0.47f : 0.38f, H(i, s + 3)); }
        void Face(Vector3 a, Vector3 b, Vector3 c, float soft) { var f = Vector3.Cross(b - a, c - a).normalized; if (Vector3.Dot(f, a + b + c) < 0f) { (b, c) = (c, b); f = -f; } foreach (var q in new[] { a, b, c }) { t.Add(p.Count); p.Add(q); n.Add(Vector3.Lerp(f, q.normalized, soft).normalized); } }
        for (int i = 0; i < faces; i++)
        {
            Vector3 u = Vector3.Cross(way[i], Mathf.Abs(way[i].y) < 0.9f ? Vector3.up : Vector3.right).normalized, v = Vector3.Cross(way[i], u); poly.Clear(); for (int k = 0; k < 4; k++) poly.Add(way[i] * far[i] + u * (k == 0 || k == 3 ? -2f : 2f) + v * (k < 2 ? -2f : 2f));
            for (int j = 0; j < faces && poly.Count > 2; j++) { if (j == i) continue; cut.Clear(); for (int k = 0; k < poly.Count; k++) { Vector3 a = poly[k], b = poly[(k + 1) % poly.Count]; float da = Vector3.Dot(a, way[j]) - far[j], db = Vector3.Dot(b, way[j]) - far[j]; if (da <= 0f) cut.Add(a); if (da <= 0f != db <= 0f) cut.Add(a + (b - a) * (da / (da - db))); } (poly, cut) = (cut, poly); }
            if (poly.Count < 3) continue; float soft = stone ? 0.08f : 0.34f; if (!fine) { for (int k = 2; k < poly.Count; k++) Face(poly[0], poly[k - 1], poly[k], soft); continue; }
            var mid = Vector3.zero; foreach (var q in poly) mid += q; mid = mid / poly.Count + way[i] * Mathf.Lerp(-0.055f, 0.03f, H(i, s + 4)); for (int k = 0; k < poly.Count; k++) Face(mid, poly[k], poly[(k + 1) % poly.Count], soft);
        }
    }
    // What grows on a clod from the top of the ground: some grass above, torn roots below. In the measure of the clod; to be seen from both sides
    public static void Grass(List<Vector3> p, List<Vector3> n, List<int> t)
    {
        p.Clear(); n.Clear(); t.Clear(); for (int i = 0; i < 30; i++)
        {
            bool root = i >= 20; float w = 2.399963f * i, r = root ? 0.20f + 0.12f * H(i, 1) : 0.30f * Mathf.Sqrt((i + 0.5f) / 20f), c = Mathf.Cos(w), s = Mathf.Sin(w), wide = root ? 0.012f : 0.030f, long_ = root ? Mathf.Lerp(0.25f, 0.50f, H(i, 2)) : Mathf.Lerp(0.34f, 0.62f, H(i, 2)); Vector3 side = new Vector3(-s, 0f, c) * wide, out_ = new Vector3(c, 0f, s);
            Vector3 a = out_ * r + Vector3.up * (root ? -0.16f : 0.22f), b = a + (root ? out_ * (0.6f * long_) - Vector3.up * (0.4f * long_) : Vector3.up * long_ * 0.65f + out_ * (0.18f * long_)), e = b + (root ? out_ * (0.15f * long_) - Vector3.up * (0.5f * long_) : Vector3.up * (0.25f * long_) + out_ * (0.45f * long_)) + side * (6f * (H(i, 3) - 0.5f));
            var f = (root ? out_ : Vector3.up + 0.5f * out_).normalized; int k = p.Count; p.Add(a - side); p.Add(a + side); p.Add(b - side * 0.7f); p.Add(b + side * 0.7f); p.Add(e); for (int q = 0; q < 5; q++) n.Add(f); t.AddRange(new[] { k, k + 1, k + 2, k + 1, k + 3, k + 2, k + 2, k + 3, k + 4, k, k + 2, k + 1, k + 1, k + 2, k + 3, k + 2, k + 4, k + 3 });
        }
    }
    public static Mesh Tuft() { var p = new List<Vector3>(); var n = new List<Vector3>(); var t = new List<int>(); Grass(p, n, t); return Done(p, n, t); }
    // A plate or block about 1 m across and `thick`: nine uneven corners, the upper edge chipped off, a rough break all round, every face by itself
    public static void Plate(List<Vector3> p, List<Vector3> n, List<int> t, float thick)
    {
        p.Clear(); n.Clear(); t.Clear(); const int k = 9; float H(int i, int j) => GroundMeshes.H(i % k, j);
        Vector3 At(int i, float far, float y, int j) { float w = (i % k + 0.75f * H(i, 1)) / k * 6.2831853f + 0.12f * (H(i, j) - 0.5f), r = 0.5f * (0.72f + 0.42f * H(i, 2)) * far * (0.93f + 0.14f * H(i, j + 9)); return new Vector3(Mathf.Cos(w) * r, y * thick, Mathf.Sin(w) * r); }
        void Face(Vector3 a, Vector3 b, Vector3 c) { var f = Vector3.Cross(b - a, c - a).normalized; foreach (var q in new[] { a, b, c }) { t.Add(p.Count); p.Add(q); n.Add(f); } }
        Vector3 In(int i) => At(i, 0.70f, 0.44f + 0.14f * H(i, 3), 3); Vector3 Rim(int i) => At(i, 0.95f, 0.18f + 0.30f * H(i, 4), 4); Vector3 Mid(int i) => At(i, 1.08f, -0.18f + 0.2f * H(i, 5), 5); Vector3 Low(int i) => At(i, 0.98f, -0.55f, 6);
        void Band(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { Face(a, b, d); Face(a, d, c); }      // a, b above; c, d under them
        var top = new Vector3(0.05f, 0.5f * thick, -0.04f); for (int i = 0; i < k; i++) { Face(top, In(i + 1), In(i)); Band(In(i), In(i + 1), Rim(i), Rim(i + 1)); Band(Rim(i), Rim(i + 1), Mid(i), Mid(i + 1)); Band(Mid(i), Mid(i + 1), Low(i), Low(i + 1)); }
    }
    public static Mesh Slab(float thick) { var p = new List<Vector3>(); var n = new List<Vector3>(); var t = new List<int>(); Plate(p, n, t, thick); return Done(p, n, t); }
    public static Mesh Clod(int kind, bool fine, bool stone) { var p = new List<Vector3>(); var n = new List<Vector3>(); var t = new List<int>(); Shape(kind, fine, stone, p, n, t); return Done(p, n, t); }
    static Mesh Done(List<Vector3> p, List<Vector3> n, List<int> t) { var m = new Mesh { name = "Clod", hideFlags = HideFlags.HideAndDontSave }; m.SetVertices(p); m.SetNormals(n); m.SetTriangles(t, 0); m.UploadMeshData(true); return m; }
}
