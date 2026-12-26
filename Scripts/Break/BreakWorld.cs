using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

// A blow or a blast on a part that bends, world space, on the main thread in the frame it happens. at: the contact, for a blast the part's nearest place; way: unit, where it goes. push: N s, energy: J, both for this part. What is shown of it: thing.shown[part].
public struct BreakBend { public BreakThing thing; public BreakPart part; public Vector3 at, way; public float push, energy, sharp; public bool blast; }

// All breaking of a scene. Asleep until something is hit: the mark, dust and crumbs come in the same frame, a quick thread works out what breaks where it was struck, and a second one
// what the rest does without it, one step after the other. The main thread puts the pieces there in small slices.
// Listens to ItemHits.Happened (what the hand swings) and Explosion.Happened. Falling things tell it themselves (BreakThing.Touched).
public sealed class BreakWorld : MonoBehaviour
{
    public static BreakWorld Instance { get; private set; }
    public Shader shader, glassShader; public Texture2D stone, stoneNormal, wood, woodNormal;
    [Tooltip("ms a frame for putting new pieces into the scene.")] public float slice = 2f; [Tooltip("The same for what was just struck: it should be there at once.")] public float sliceAtOnce = 6f; [Tooltip("s between one part of a building coming down and the next.")] public float between = 0.12f; [Tooltip("Times the speed of every swung blow.")] public float force = 1f;
    [Tooltip("Most pieces from one event that become bodies; the smaller rest turns into crumbs.")] public int mostAtOnce = 28;
    [Tooltip("Most loose pieces in all; the oldest small ones go first.")] public int most = 120;
    public bool standInFlash = true;                        // off as soon as something better draws the blast
    public struct Told { public string what; public float ms, wait, slowest; public int rounds, broken, pieces, frames; public Vector3 at; } public Told last; public event Action<Told> Done;
    public static event Action<Vector3, float, BreakMaterial> Broke;      // place, kg that came loose, material: for sounds and dust
    public static event Action<Vector3, Vector3, float> Flew;            // place, m/s, m across: a piece that flies off fast, the biggest first: for smoke behind it
    public readonly List<BreakThing> things = new List<BreakThing>(); public bool showLoad;

    sealed class Bit { public BreakPart part; public Vector3 at; public Quaternion turn; public BreakLook look; public List<BreakHull> hulls; public Mesh mesh; public Mesh[] solid; public int[] ids; }
    sealed class Piece { public BreakChunk chunk; public List<Bit> bits = new List<Bit>(); public GameObject made; public Mesh hold; }
    sealed class Job
    {
        public BreakThing thing; public BreakGraph graph; public List<BreakLoad> loads; public List<BreakRest> rests; public BreakPart take; public bool paint, load, first, follow; public int keep; public Func<List<BreakPartDef>> make; public Func<float, float, float> ground;
        public BreakResult result; public List<Bit> own = new List<Bit>(); public List<BreakPart> gone = new List<BreakPart>(); public List<Piece> pieces = new List<Piece>(); public List<(Vector3 at, float size, BreakMaterial m)> crumbs = new List<(Vector3, float, BreakMaterial)>(); public Exception error; public bool now; public Flight flight; public Vector3 pull; public volatile bool solved, baked; public bool baking; public long asked; public int frame;
    }
    sealed class Hand { public readonly Queue<Action> work = new Queue<Action>(); public Thread thread; public bool quit; public void Post(Action a) { lock (work) { work.Enqueue(a); Monitor.Pulse(work); } } public void Loop() { while (true) { Action a; lock (work) { while (work.Count == 0 && !quit) Monitor.Wait(work); if (quit) return; a = work.Dequeue(); } try { a(); } catch (Exception e) { Listeners.Log(e); } } } public void Start(string name, System.Threading.ThreadPriority p) { quit = false; thread = new Thread(Loop) { IsBackground = true, Name = name, Priority = p }; thread.Start(); } public void Stop() { lock (work) { quit = true; work.Clear(); Monitor.Pulse(work); } thread.Join(); } } readonly Hand _quick = new Hand(), _slow = new Hand(), _idle = new Hand();      // _quick: what was struck; _slow: building, and what follows; _idle: what may be wanted later
    readonly List<BreakThing> _asked = new List<BreakThing>(); readonly List<(Job job, IEnumerator<bool> steps)> _jobs = new List<(Job, IEnumerator<bool>)>(); readonly Stopwatch _clock = new Stopwatch();
    readonly Dictionary<BreakMaterial, Material> _looks = new Dictionary<BreakMaterial, Material>(); static readonly int kShowLoad = Shader.PropertyToID("_BreakShowLoad"), kTint = Shader.PropertyToID("_Tint"), kKind = Shader.PropertyToID("_Kind");

    public static BreakWorld Ensure() { if (Instance == null) { Instance = FindFirstObjectByType<BreakWorld>(); if (Instance == null) Instance = new GameObject("Breaking").AddComponent<BreakWorld>(); } return Instance; }
    void OnEnable()
    { GroundMoved.Settled += Moved;
        Instance = this; if (shader == null) shader = Shader.Find("MarchingCubes/Break"); if (glassShader == null) glassShader = Shader.Find("MarchingCubes/BreakGlass"); ItemHits.Happened += Struck; Explosion.Happened += Blown; _quick.Start("Breaking", System.Threading.ThreadPriority.Normal); _slow.Start("Breaking, the rest", System.Threading.ThreadPriority.BelowNormal); _idle.Start("Breaking, beforehand", System.Threading.ThreadPriority.Lowest); _idle.Post(Warm);
    }
    void OnDisable()
    { GroundMoved.Settled -= Moved;
        ItemHits.Happened -= Struck; Explosion.Happened -= Blown; _quick.Stop(); _slow.Stop(); _idle.Stop(); _spare.Clear(); _waves.Clear(); _batch = null; _leaving.Clear(); foreach (var s in _shells) if (s != null) Destroy(s); _shells.Clear(); BreakCuts.Forget(); lock (_cut) _cut.Clear(); foreach (var m in Shared) if (m != null) Destroy(m); Shared.Clear(); foreach (var (j, s) in _jobs) { if (j.thing != null) j.thing.busy = false; Drop(j); } _jobs.Clear(); _coming = 0; foreach (var m in _looks.Values) Destroy(m); _looks.Clear(); foreach (var o in _own) if (o != null) Destroy(o); _own.Clear(); _chip = null; Shader.SetGlobalFloat(kShowLoad, 0f); if (Instance == this) Instance = null;
    }
    static void Drop(Job j) { foreach (var b in j.own) Drop(b); foreach (var p in j.pieces) { if (p.made != null) Destroy(p.made); foreach (var b in p.bits) Drop(b); } }
    static void Drop(Bit b) { if (b.mesh != null) Destroy(b.mesh); if (b.solid != null) foreach (var m in b.solid) if (m != null && !Shared.Contains(m)) Destroy(m); }

    // ---- making things -----------------------------------------------------------------------------------------------------------

    // parts: runs on the thread. ground: height at x, z in the parts' axes, null for a loose thing. It appears some frames later.
    public BreakThing Make(string name, Func<List<BreakPartDef>> parts, Vector3 at, Quaternion turn, Func<float, float, float> ground, GameObject disguise = null)
    {
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); go.transform.SetPositionAndRotation(at, turn); var t = go.AddComponent<BreakThing>(); t.loose = ground == null; t.disguise = disguise; t.born = Time.time; t.busy = true; things.Add(t); if (_batch != null) { go.SetActive(false); _batch.Add(t); }
        if (spares && disguise == null && _spare.TryGetValue(name, out var q) && q.Count > 0) { var j = q.Dequeue(); j.thing = t; j.asked = Stopwatch.GetTimestamp(); _jobs.Add((j, Steps(j))); } else Begin(new Job { thing = t, make = parts, ground = ground, first = true }); if (spares && disguise == null) Stock(name, parts, ground); return t;
    }
    // For a scene that is put back again and again: everything made is made once more beforehand, on a thread. Only where a name always means the same parts.
    [NonSerialized] public bool spares; readonly Dictionary<string, Queue<Job>> _spare = new Dictionary<string, Queue<Job>>();
    void Stock(string name, Func<List<BreakPartDef>> parts, Func<float, float, float> ground) { if (!_spare.TryGetValue(name, out var q)) _spare[name] = q = new Queue<Job>(); var j = new Job { make = parts, ground = ground, first = true }; q.Enqueue(j); _idle.Post(() => { try { Solve(j); } catch (Exception e) { j.error = e; } j.solved = true; }); }
    // Everything new: `build` calls Make. What was there stays to be seen, dead, until all of the new stands ready, then they change places in one frame.
    // In parts over some frames: first all of the old goes, then the new comes, never both in one place.
    List<BreakThing> _batch; readonly List<BreakThing> _leaving = new List<BreakThing>(); float _since; bool _changing; int _came; const int kParts = 40; const double kChange = 8.0;      // a frame: parts, ms
    public void Renew(Action build)
    {
        if (_batch != null) { foreach (var t in _batch) if (t != null && !t.gameObject.activeSelf) { t.dead = true; Destroy(t.gameObject); } } _changing = false; _came = 0; foreach (var t in things) if (t != null && !t.dead) { t.dead = true; _leaving.Add(t); } things.Clear(); _asked.Clear(); _waves.Clear(); _bits = 0; _batch = _leaving.Count > 0 ? new List<BreakThing>() : null; _since = Time.unscaledTime; build();
    }
    void Change()
    {
        if (_batch == null) return; if (!_changing) { if (Time.unscaledTime - _since < 6f) foreach (var t in _batch) if (t != null && t.busy) return; _changing = true; _came = 0; }
        int left = kParts; _clock.Restart(); bool May() => left > 0 && _clock.Elapsed.TotalMilliseconds < kChange;
        while (_leaving.Count > 0 && May()) { var t = _leaving[_leaving.Count - 1]; _leaving.RemoveAt(_leaving.Count - 1); if (t == null) continue; left -= 1 + t.transform.childCount; t.gameObject.SetActive(false); Destroy(t.gameObject); }
        while (_leaving.Count == 0 && _came < _batch.Count && May()) { var t = _batch[_came++]; if (t == null) continue; left -= 1 + t.transform.childCount; t.born = Time.time; t.gameObject.SetActive(true); }
        if (_leaving.Count == 0 && _came >= _batch.Count) { _batch = null; _changing = false; }
    }
    // All put back: what lies or hangs about goes too, crumbs, dust, broken glass and its wet marks, loose powder, the wind of blasts. Swept: whoever leaves smoke, flames or marks takes them away.
    public static event Action Swept;
    public void Sweep() { for (int i = 0; i < _grains.Length; i++) _grains[i].left = 0f; if (_dust != null) _dust.Clear(true); Powder.Clear(); BottleBreak.Clear(); BlastWind.Clear(); if (Swept != null) foreach (Action l in Swept.GetInvocationList()) try { l(); } catch (Exception x) { Listeners.Log(x); } }
    public Material LookOf(BreakMaterial m)
    {
        if (_looks.TryGetValue(m, out var o)) return o; bool glass = m.look == BreakLookKind.Glass; var s = glass ? glassShader : shader; o = new Material(s != null ? s : Shader.Find("Universal Render Pipeline/Lit")) { name = m.name, enableInstancing = true }; o.SetFloat(kKind, (float)m.look); o.SetColor(kTint, m.tint); if (s == null) o.color = m.tint; bool grain = m.look == BreakLookKind.Wood; if (grain ? wood != null : stone != null) { o.SetTexture("_Map", grain ? wood : stone); o.SetTexture("_MapNormal", grain ? woodNormal : stoneNormal); } return _looks[m] = o;
    }
    public void Clear() { foreach (var t in things) if (t != null) { t.dead = true; Destroy(t.gameObject); } things.Clear(); _asked.Clear(); _waves.Clear(); _bits = 0; }

    // ---- what happens ---------------------------------------------------------------------------------------------------------------

    public void Ask(BreakThing t) { if (!_asked.Contains(t)) _asked.Add(t); }
    // Many falling pieces touch down at once: only so many questions wait at a time, hard blows always.
    public bool Room(float joules) => _asked.Count + _jobs.Count < (joules > 400f ? 24 : 8);
    void Struck(ItemHit h) { var t = BreakThing.Of(h.collider); if (t != null) t.Hit(h.point, h.way, h.mass, h.speed * force, Sharp != null ? Sharp(h.item, t.PartOf(h.collider)?.material) : h.item != null && h.item.kind == ItemKind.Flint ? 2f : 1f); }
    public static Func<Item, BreakMaterial, float> Sharp;   // how sharp a swung thing is on this material (may be null): 1 blunt .. 4 an axe's edge
    // A blast asks many things, each with rays for what stands between. The first ones in the frame of the blast, the rest over the next few.
    sealed class Wave { public ExplosionHit e; public List<(float order, float d, BreakThing t)> near = new List<(float, float, BreakThing)>(); public List<ItemBody> items = new List<ItemBody>(); public int i, k; } readonly List<Wave> _waves = new List<Wave>(); readonly Stopwatch _waving = new Stopwatch();
    void Blown(ExplosionHit e)
    {
        var w = new Wave { e = e };
        // the nearest first: they are worked out and put there in this order
        foreach (var t in things)
        {
            if (t == null || t.dead || t.graph == null || !t.gameObject.activeSelf) continue; float d = float.MaxValue; foreach (var kv in t.shown) if (kv.Value != null && kv.Value.TryGetComponent(out Renderer r)) d = Mathf.Min(d, Mathf.Sqrt(r.bounds.SqrDistance(e.point))); if (t.disguise != null) d = Vector3.Distance(t.disguise.transform.position, e.point) - t.graph.parts[0].reach; if (d <= Far(t) * e.radius) w.near.Add((t.loose ? d + 0.5f : d, d, t));      // a building before the loose things beside it: it is what one looks at
        }
        w.near.Sort((a, b) => a.order.CompareTo(b.order)); if (ItemWorld.Instance != null) foreach (var b in ItemWorld.Instance.bodies) if (b != null && !b.item.Soft && (b.rb.worldCenterOfMass - e.point).sqrMagnitude < e.radius * e.radius) w.items.Add(b); _waves.Add(w); Spread(3f); if (standInFlash) Flash(e);
    }
    // Panes and pots go much farther off than anything else is hurt.
    static float Far(BreakPart p) => p is BreakPlate q && q.whole ? q.Potted ? 1.5f : 2f : 1f;
    static float Far(BreakThing t) { if (t.shown.Count == 0) return t.graph.parts.Count == 1 ? Far(t.graph.parts[0]) : 1f; float f = 1f; foreach (var kv in t.shown) f = Mathf.Max(f, Far(kv.Key)); return f; }
    void Spread(float ms) { if (_waves.Count == 0) return; _waving.Restart(); while (_waves.Count > 0 && _waving.Elapsed.TotalMilliseconds < ms) { var w = _waves[0]; if (w.i < w.near.Count) { var (_, d, t) = w.near[w.i++]; if (t != null && !t.dead && t.graph != null) Reach(w.e, d, t); } else if (w.k < w.items.Count) { var b = w.items[w.k++]; if (b != null) Reach(w.e, b); } else _waves.RemoveAt(0); } }
    void Reach(in ExplosionHit e, float d, BreakThing t)
    {
            float push = Explosion.Push(e.energy, Mathf.Max(d, 0.1f)) * (1f + 0.6f * e.heave), open = d < 0.3f ? 1f : t.Bounds(out var box) ? t.loose ? Blast.Open(e.point, box.center, push, t.Frame) : Blast.Open(e.point, box, push, t.Frame) : 1f; push *= open;       // what stands between takes some of it
            if (t.loose) { var b = t.disguise != null ? t.disguise.GetComponent<Rigidbody>() : t.body; if (b != null && !b.isKinematic) { var way = b.worldCenterOfMass - e.point; float size = Mathf.Pow(b.mass / 2200f, 2f / 3f); b.AddForceAtPosition(Vector3.ClampMagnitude(way.normalized * (push * size), 15f * b.mass) + Vector3.up * Mathf.Min(0.2f * push * size, 4f * b.mass), b.worldCenterOfMass + 0.2f * UnityEngine.Random.insideUnitSphere * Mathf.Pow(b.mass / 2200f, 1f / 3f), ForceMode.Impulse); } if (!t.graph.Breaks || t.graph.count < 2 && !t.graph.parts[0].whole) return; }
            if (t.Bent(e, open)) return; t.Load(new BreakLoad { kind = BreakLoadKind.Blast, at = e.point, way = Vector3.up, energy = e.energy * Mathf.Pow(open, 1.5f), reach = Mathf.Clamp01(e.heave) });
    }
    // stones, wood and tools that lie about (Scripts/Items)
    void Reach(in ExplosionHit e, ItemBody b)
    { Vector3 way = b.rb.worldCenterOfMass - e.point; float d = way.magnitude; if (d > e.radius) return; float push = Explosion.Push(e.energy, Mathf.Max(d, 0.1f)) * (1f + 0.6f * e.heave) * 2f * b.item.length * Mathf.Max(b.item.radius, 0.02f); if (push < 0.3f * b.rb.mass) return; push *= Blast.Open(e.point, b.rb.worldCenterOfMass, push / (2f * b.item.length * Mathf.Max(b.item.radius, 0.02f)), b.transform); if (b.stands) b.Stand(false); if (b.rb.isKinematic) return;      // a charge that this one sets off stays where it lies (Dynamite)
            b.rb.AddForceAtPosition(Vector3.ClampMagnitude(way / Mathf.Max(d, 0.05f) * push, 18f * b.rb.mass) + Vector3.up * Mathf.Min(0.25f * push, 4f * b.rb.mass), b.rb.worldCenterOfMass + 0.15f * b.item.length * UnityEngine.Random.insideUnitSphere, ForceMode.Impulse);
    }

    // How a thing was before the touch that breaks it: where, and how fast. set: false for what stands.
    public struct Flight { public bool set; public Vector3 at, speed, spin; public Quaternion turn; }
    Job Ready(BreakThing t) { var j = new Job { thing = t, graph = t.graph, loads = new List<BreakLoad>(t.loads), rests = new List<BreakRest>(), take = t.take, pull = t.pull, paint = t.repaint, load = showLoad, keep = Mathf.Clamp(most - _bits - _coming, 6, mostAtOnce), follow = t.loads.Count == 0 && t.take == null && t.graph.More }; _coming += j.keep; t.loads.Clear(); t.take = null; t.repaint = false; t.Rests(j.rests); t.busy = true; return j; }
    // Thin brittle things (panes, pots) go in the very step of the touch, before they or what struck them can bounce. made: the pieces. False: it held, or there was no time left and it goes the usual way, some frames later.
    public bool Now(BreakThing t, in Flight flight, List<BreakThing> made)
    {
        if (t == null || t.dead || t.busy || t.graph == null) return false; if (_nowIn != Time.frameCount) { _nowIn = Time.frameCount; _nowMs = 0f; } if (_nowMs > 8f) return false; long t0 = Stopwatch.GetTimestamp(); _asked.Remove(t); var j = Ready(t); j.now = true; j.flight = flight; j.asked = t0;
        try { Solve(j); j.solved = true; using (var s = Steps(j)) while (s.MoveNext()) { } } catch (Exception e) { Debug.LogException(e, this); t.busy = false; } _coming -= j.keep; _nowMs += (Stopwatch.GetTimestamp() - t0) * 1000f / Stopwatch.Frequency; if (made != null) foreach (var p in j.pieces) if (p.made != null && p.made.TryGetComponent(out BreakThing o)) made.Add(o); return j.pieces.Count > 0;
    }
    int _nowIn = -1; float _nowMs;
    // Two things that go through each other for a while: a stone and the shards of the pane it breaks, a post and the house it is pulled out of.
    readonly List<(Collider a, Collider b, float until)> _pass = new List<(Collider, Collider, float)>(); static readonly List<Collider> s_a = new List<Collider>(), s_b = new List<Collider>();
    public void Pass(GameObject a, GameObject b, float seconds) { if (a == null || b == null) return; a.GetComponentsInChildren(false, s_a); b.GetComponentsInChildren(false, s_b); foreach (var x in s_a) foreach (var y in s_b) { if (x == y) continue; Physics.IgnoreCollision(x, y, true); _pass.Add((x, y, Time.time + seconds)); } }
    readonly List<(Collider c, float until)> _slips = new List<(Collider, float)>(); PhysicsMaterial _slippery; PhysicsMaterial Slippery { get { if (_slippery == null) { _slippery = new PhysicsMaterial("Slides off") { dynamicFriction = 0.08f, staticFriction = 0.08f, frictionCombine = PhysicsMaterialCombine.Minimum, hideFlags = HideFlags.DontSave }; _own.Add(_slippery); } return _slippery; } }
    void Passed() { for (int i = _slips.Count - 1; i >= 0; i--) { var (c, t) = _slips[i]; if (c != null && Time.time < t) continue; if (c != null) c.sharedMaterial = null; _slips.RemoveAt(i); } for (int i = _pass.Count - 1; i >= 0; i--) { var (a, b, t) = _pass[i]; bool both = a != null && b != null; if (both && Time.time < t) continue; if (both) Physics.IgnoreCollision(a, b, false); _pass[i] = _pass[_pass.Count - 1]; _pass.RemoveAt(_pass.Count - 1); } }

    // ---- what bends instead of cracking (BreakStuff.bends > 0) ------------------------------------------------------------------------------

    // Whoever bends metal sets this. True: it has taken the blow, nothing cracks. Null or false: it cracks as everything else.
    public static Func<BreakBend, bool> Bend;

    // Patterns for panes and pots (BreakCuts): cut on _idle one after the other; their colliders become meshes here, one pattern a frame, and are cooked on _idle again.
    readonly Queue<(BreakCuts to, BreakCut cut)> _cut = new Queue<(BreakCuts, BreakCut)>(); public static readonly HashSet<Mesh> Shared = new HashSet<Mesh>(); public int Waiting { get; private set; }      // Waiting: patterns still to come
    void Beforehand()
    {
        while (true) { BreakCuts c; lock (BreakCuts.New) { if (BreakCuts.New.Count == 0) break; c = BreakCuts.New.Dequeue(); } foreach (var (at, many) in c.want) { Waiting++; _idle.Post(() => { try { var o = c.one.Pattern(at, many, Shrink); lock (_cut) _cut.Enqueue((c, o)); } catch (Exception e) { Debug.LogException(e); } }); } }
        (BreakCuts to, BreakCut cut) n; lock (_cut) { if (_cut.Count == 0) n = default; else n = _cut.Dequeue(); } if (n.cut != null)
        {
            Waiting--; if (!n.to.round) n.to.Add(n.cut); else { var ids = new List<int>(); foreach (var h in n.cut.hull) if (h != null) { h.made = Hull(h); Shared.Add(h.made); ids.Add(h.made.GetInstanceID()); } _idle.Post(() => { foreach (int id in ids) Physics.BakeMesh(id, true); n.to.Add(n.cut); }); } return;
        }
        if (_shells.Count < mostAtOnce && _anyThin) _shells.Push(Shell()); _anyThin |= Waiting > 0;
    }
    bool _anyThin; readonly Stack<GameObject> _shells = new Stack<GameObject>();
    // An empty piece, ready to be filled: making objects and their components is what costs most in the frame of the blow.
    GameObject Shell()
    {
        var go = new GameObject("shard") { hideFlags = HideFlags.DontSave }; go.SetActive(false); go.transform.SetParent(transform, false); var c = new GameObject("shard") { hideFlags = HideFlags.DontSave }; c.transform.SetParent(go.transform, false); c.AddComponent<MeshCollider>().convex = true; c.AddComponent<MeshFilter>(); c.AddComponent<MeshRenderer>(); go.AddComponent<BreakThing>(); go.AddComponent<Rigidbody>(); return go;
    }
    GameObject Filled(Bit b)
    {
        GameObject go = null; while (go == null && _shells.Count > 0) go = _shells.Pop(); if (go == null) go = Shell(); go.name = b.part.name; var c = go.transform.GetChild(0).gameObject; c.name = b.part.name; c.transform.localPosition = b.at; c.transform.localRotation = b.turn; c.GetComponent<MeshCollider>().sharedMesh = b.solid[0]; c.GetComponent<MeshFilter>().sharedMesh = b.mesh; c.GetComponent<MeshRenderer>().sharedMaterial = b.part.material is null ? null : LookOf(b.part.material); return go;
    }

    void Update()
    {
        using var clocked = BlastClock.Of("BreakWorld.Update");
        Beforehand(); Spread(2f); Change(); Passed(); for (int i = 0; i < _asked.Count && _jobs.Count < 8;) { var t = _asked[i]; if (t == null || t.dead) { _asked.RemoveAt(i); continue; } if (t.busy || t.graph == null || t.wait > Time.time && t.loads.Count == 0 && t.take == null) { i++; continue; } _asked.RemoveAt(i); Begin(Ready(t)); }
        if (_jobs.Count > 0) { float may = slice; foreach (var (j, _) in _jobs) if (!j.first && !j.follow) may = sliceAtOnce; if (_batch != null) may = Mathf.Max(may, 14f); _clock.Restart(); for (int i = 0; i < _jobs.Count;) { var (j, s) = _jobs[i]; j.frame++; bool on = true, wait = false; while (!wait && (on = Next(j, s))) { wait = s.Current; if (_clock.Elapsed.TotalMilliseconds > may) break; } float ms = (float)_clock.Elapsed.TotalMilliseconds; _slowest = Mathf.Max(_slowest, ms); if (!on) { _jobs.RemoveAt(i); _coming -= j.keep; } else i++; if (ms > may) break; } if (_jobs.Count == 0) { _slowest = 0f; _coming = 0; } }
        if (Time.frameCount % 30 == 0) Tidy(); Crumbs();
    }
    // A step that fails ends its job, not the breaking of this thing for good.
    bool Next(Job j, IEnumerator<bool> s) { if (Gone(j)) { Drop(j); return false; } try { return s.MoveNext(); } catch (Exception e) { Listeners.Log(e); if (j.thing != null) j.thing.busy = false; return false; } }
    // Taken away while its pieces were being put there (all put back): nothing of it is needed any more. Not while a thread still has its parts in hand.
    static bool Gone(Job j) => j.solved && (!j.baking || j.baked) && (j.thing == null || j.thing.dead);
    float _slowest; int _coming;
    void Begin(Job j) { j.asked = Stopwatch.GetTimestamp(); (j.first || j.follow ? _slow : _quick).Post(() => { try { Solve(j); } catch (Exception e) { j.error = e; } j.solved = true; }); _jobs.Add((j, Steps(j))); }

    // ---- on the thread -----------------------------------------------------------------------------------------------------------------

    const int kStanding = 20, kFlying = 8;       // most colliders of a part: as many as it takes to leave its openings free
    // The first pot of a session goes in the frame it is hit, like every other one: the code has run once before.
    static void Warm() { try { foreach (bool cut in new[] { false, true }) { var g = BreakSets.One(new BreakSets().Pot("bowl")); g.Prepare(); if (cut) { var p = (BreakPlate)g.parts[0]; p.cuts = BreakCuts.Own(p); p.cuts.Add(p.Pattern(Vector2.zero, 34, Shrink)); } var r = g.Quick(new[] { new BreakLoad { at = g.parts[0].at + new Vector3(0f, 0.02f, 0.13f), way = Vector3.back, mass = 2f, speed = 12f, sharp = 1f } }, null); var l = new List<Func<Bit>>(); foreach (var c in r.chunks) foreach (var (p, own) in c.bits) l.Add(() => Shape(p, own, null, null, c.centre, kFlying)); All(l); } } catch (Exception e) { Debug.LogException(e); } }
    static void Solve(Job j)
    {
        if (j.first) { var l = new List<BreakPart>(); foreach (var d in j.make()) l.Add(BreakPart.Make(d)); foreach (var p in l) if (p is BreakPlate q) q.Want(); j.graph = BreakGraph.Build(l, j.ground); j.graph.Prepare(); j.result = new BreakResult(); var first = new List<Func<Bit>>(); if (j.thing is null || j.thing.disguise is null) for (int p = 0; p < l.Count; p++) { int q = p; var own = j.graph.Own(p); first.Add(() => Shape(l[q], own, null, null, default, kStanding)); } j.own.AddRange(All(first)); return; }
        var shapes = new List<Func<Bit>>();
        var g = j.graph; var r = j.result = j.take != null && g.parts.Contains(j.take) ? g.Out(g.parts.IndexOf(j.take), j.rests) : j.follow ? g.Follow(j.rests) : g.Quick(j.loads, j.rests); if (!r.all && (r.changed.Count > 0 || j.paint || j.load)) for (int p = 0; p < g.parts.Count; p++) { if (!r.changed.Contains(p) && !j.paint && !j.load) continue; var own = g.Own(p); if (Array.IndexOf(own, true) < 0) { j.gone.Add(g.parts[p]); continue; } var part = g.parts[p]; var worn = g.Worn(p); var strain = j.load ? g.Loads(p) : null; shapes.Add(() => Shape(part, own, worn, strain, default, kStanding)); }
        int stand = shapes.Count;
        r.chunks.Sort((a, b) => b.mass.CompareTo(a.mass)); int k = 0; foreach (var c in r.chunks)
        {
            if (k >= j.keep || c.mass < 0.004f) { var (p, own) = c.bits[0]; j.crumbs.Add((c.centre, Mathf.Pow(c.mass / Mathf.Max(p.stuff.density, 1f), 1f / 3f), p.material)); continue; } k++; var o = new Piece { chunk = c }; foreach (var (p, own) in c.bits) shapes.Add(() => { var b = Shape(p, own, null, null, c.centre, kFlying); foreach (var h in b.hulls) Shrink(h); return b; }); j.pieces.Add(o);
        }
        var made = All(shapes); for (int i = 0; i < stand; i++) j.own.Add(made[i]); int next = stand; foreach (var o in j.pieces) for (int i = 0; i < o.chunk.bits.Count; i++) o.bits.Add(made[next++]);
        int n = Mathf.Min(r.grit.Count, 40); for (int i = 0; i < n; i++) { var q = r.grit[i * r.grit.Count / Mathf.Max(n, 1)]; j.crumbs.Add((q.at, Mathf.Min(0.12f * q.size, 0.05f), q.part.material)); }
    }
    // The shapes do not touch each other: several threads share them.
    static Bit[] All(List<Func<Bit>> l) { var o = new Bit[l.Count]; if (l.Count < 3) for (int i = 0; i < o.Length; i++) o[i] = l[i](); else Parallel.For(0, o.Length, s_share, i => o[i] = l[i]()); return o; } static readonly ParallelOptions s_share = new ParallelOptions { MaxDegreeOfParallelism = Mathf.Clamp(Environment.ProcessorCount - 2, 1, 6) };
    // A hair smaller than it looks: next to each other in the wall they must not start inside each other, or they would jump apart.
    static void Shrink(BreakHull h) { if (h.tight) return; Vector3 m = default; foreach (var p in h.at) m += p / h.at.Count; for (int i = 0; i < h.at.Count; i++) { Vector3 d = h.at[i] - m; float l = d.magnitude; h.at[i] -= d * Mathf.Min(0.1f, Mathf.Max(0.0025f / Mathf.Max(l, 1e-3f), 0.012f)); } }
    static Bit Shape(BreakPart p, bool[] own, float[] worn, float[] load, Vector3 origin, int most) { var b = new Bit { part = p, at = p.at - origin, turn = p.turn, look = new BreakLook(), hulls = new List<BreakHull>() }; p.Look(own, worn, load, false, b.look); p.Hulls(own, most, b.hulls); p.bent?.Invoke(b.look, b.hulls); return b; }

    // ---- on the main thread, bit by bit: true asks to wait for the next frame ---------------------------------------------------------------------

    IEnumerator<bool> Steps(Job j)
    {
        var t = j.thing; while (!j.solved) { if (!j.first && t != null && j.graph.soon != null) { t.Early(j.graph.soon); j.graph.soon = null; } yield return true; } if (j.error != null) { Debug.LogException(j.error, this); if (t != null) t.busy = false; yield break; } if (t == null || t.dead) yield break; bool swap = j.own.Count > 0 || j.pieces.Count > 0 || j.gone.Count > 0 || j.result.all; if (j.first) { t.graph = j.graph; t.origin = Vector3.zero; } var ids = new List<int>(); if (!j.first) t.Swap(j.result);
        foreach (var b in j.own) { Meshes(b, ids); yield return false; } foreach (var p in j.pieces) foreach (var b in p.bits) { Meshes(b, ids); yield return false; }
        if (ids.Count > 0 && j.now) Parallel.For(0, ids.Count, s_share, i => Physics.BakeMesh(ids[i], true)); else if (ids.Count > 0) { j.baking = true; _quick.Post(() => { try { foreach (int id in ids) Physics.BakeMesh(id, true); } finally { j.baked = true; } }); while (!j.baked) yield return true; } if (t == null || t.dead) { Drop(j); yield break; }
        var ready = new List<GameObject>(); foreach (var b in j.own) { ready.Add(Child(b, t.transform, t, true)); yield return false; }
        foreach (var p in j.pieces) if (j.now && p.bits.Count == 1 && p.bits[0].solid.Length == 1) p.made = Filled(p.bits[0]); else { var go = p.made = new GameObject(p.chunk.bits[0].part.name) { hideFlags = HideFlags.DontSave }; go.SetActive(false); go.transform.SetParent(transform, false); foreach (var b in p.bits) { Child(b, go.transform, null, false); yield return false; } go.AddComponent<BreakThing>(); go.AddComponent<Rigidbody>(); yield return false; }
        if (t == null || t.dead) { foreach (var g in ready) BreakThing.Free(g); foreach (var p in j.pieces) if (p.made != null) Destroy(p.made); yield break; }
        // everything is there: change over in one go
        t.Where(out Vector3 at, out Quaternion turn); if (j.flight.set) { at = j.flight.at; turn = j.flight.turn; } var old = t.disguise != null ? t.disguise.GetComponent<Rigidbody>() : t.body; Vector3 heavy = Vector3.zero;
        for (int i = 0; i < ready.Count; i++) { var p = j.own[i].part; if (t.shown.TryGetValue(p, out var was)) { if (was != null) was.SetActive(false); BreakThing.Free(was); } t.shown[p] = ready[i]; ready[i].SetActive(true); t.Paint(p); } foreach (var p in j.gone) if (t.shown.TryGetValue(p, out var was)) { if (was != null) was.SetActive(false); BreakThing.Free(was); t.shown.Remove(p); }
        if (j.first && t.loose && t.disguise == null) { t.body = Solid(t.gameObject, j.graph); t.weight = t.body.mass; }
        float loosened = 0f; foreach (var p in j.pieces)
        {
            var c = p.chunk; var go = p.made; go.transform.SetPositionAndRotation(at + turn * (c.centre - t.origin), turn); var n = go.GetComponent<BreakThing>(); n.loose = true; n.origin = c.centre; n.graph = BreakGraph.Of(c); n.born = Time.time; n.weight = c.mass; go.SetActive(true); foreach (var b in p.bits) { n.shown[b.part] = Find(go, b); n.Inherit(t, b.part); } var rb = n.body = go.GetComponent<Rigidbody>(); rb.mass = Mathf.Max(c.mass, 0.01f); rb.centerOfMass = Vector3.zero; rb.interpolation = RigidbodyInterpolation.Interpolate; rb.maxDepenetrationVelocity = 0.6f; rb.solverIterations = 10; rb.maxAngularVelocity = 15f; if (c.mass < 5f) rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rb.linearVelocity = turn * c.velocity + (j.flight.set ? j.flight.speed + Vector3.Cross(j.flight.spin, turn * (c.centre - j.graph.Centre())) : old != null ? old.GetPointVelocity(go.transform.position) : Vector3.zero); rb.angularVelocity = turn * c.spin + (j.flight.set ? j.flight.spin : old != null ? old.angularVelocity : Vector3.zero); things.Add(n);
            if (j.follow) foreach (var k in go.GetComponentsInChildren<Collider>()) { k.sharedMaterial = Slippery; _slips.Add((k, Time.time + 1.5f)); }      // it lost its support: it slides off the rest and does not hang there
            // pulled out by hand: away with it, foot first, or it would stand there and carry on
            if (j.take != null && !j.follow && c.bits.Exists(b => b.part == j.take)) { Vector3 w = j.pull; if (w.sqrMagnitude < 1e-4f) { w = go.transform.position - (t.Bounds(out var box) ? box.center : t.transform.position); w.y = 0f; } w = w.sqrMagnitude > 1e-4f ? w.normalized : Vector3.forward; Pass(go, t.gameObject, 1.5f); rb.linearVelocity = 3.2f * w + 0.6f * Vector3.up; rb.angularVelocity = Vector3.Cross(w, Vector3.up); }
            if (rb.linearVelocity.sqrMagnitude > 16f) Fly(go.transform.position, rb.linearVelocity, Mathf.Pow(c.mass / 2200f, 1f / 3f)); loosened += c.mass; heavy = go.transform.position;
        }
        foreach (var (p, size, m) in j.crumbs) Crumb(at + turn * (p - t.origin), size, m);
        _bits += j.pieces.Count; if (!j.first) t.Told(j.result);
        if (swap && t.disguise != null && !j.first) { var d = t.disguise; t.disguise = null; t.transform.SetPositionAndRotation(at, turn); d.SetActive(false); }
        if (j.result.all) { t.dead = true; things.Remove(t); t.gameObject.SetActive(false); Destroy(t.gameObject); } t.busy = false; if (!t.dead && !j.first && (t.loads.Count > 0 || t.take != null || t.graph.More)) { t.wait = Time.time + (j.follow && j.pieces.Count > 0 ? between : 0f); Ask(t); }
        if (!j.first && (!j.follow || j.pieces.Count > 0)) { last = new Told { what = t.name + (j.follow ? " (what followed)" : ""), ms = j.result.ms, wait = (Stopwatch.GetTimestamp() - j.asked) * 1000f / Stopwatch.Frequency, frames = j.frame, slowest = Mathf.Max(_slowest, (float)_clock.Elapsed.TotalMilliseconds), rounds = j.result.rounds, broken = j.result.broken, pieces = j.pieces.Count, at = heavy }; var told = last; if (Done != null) foreach (Action<Told> l in Done.GetInvocationList()) try { l(told); } catch (Exception x) { Listeners.Log(x); } if (loosened > 0f) { var m = j.pieces[0].chunk.bits[0].part.material; if (Broke != null) foreach (Action<Vector3, float, BreakMaterial> l in Broke.GetInvocationList()) try { l(heavy, loosened, m); } catch (Exception x) { Listeners.Log(x); } } }
    }
    static void Fly(Vector3 at, Vector3 v, float across) { if (Flew != null) foreach (Action<Vector3, Vector3, float> l in Flew.GetInvocationList()) try { l(at, v, across); } catch (Exception x) { Listeners.Log(x); } }
    static GameObject Find(GameObject go, Bit b) { for (int i = 0; i < go.transform.childCount; i++) { var c = go.transform.GetChild(i).gameObject; if (c.TryGetComponent(out MeshFilter f) && f.sharedMesh == b.mesh) return c; } return null; }
    static Mesh Hull(BreakHull h) { var m = new Mesh { name = "hull", hideFlags = HideFlags.DontSave }; m.SetVertices(h.at); m.SetTriangles(h.tri, 0); return m; }
    static void Meshes(Bit b, List<int> ids)
    {
        var l = b.look; var m = b.mesh = new Mesh { name = b.part.name, hideFlags = HideFlags.DontSave, indexFormat = l.at.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 }; m.SetVertices(l.at); m.SetNormals(l.dir); m.SetUVs(0, l.rest); m.SetColors(l.paint); m.SetTriangles(l.tri, 0);
        b.solid = new Mesh[b.hulls.Count]; for (int i = 0; i < b.solid.Length; i++) { if (b.hulls[i].made != null) { b.solid[i] = b.hulls[i].made; continue; } var h = b.solid[i] = Hull(b.hulls[i]); ids.Add(h.GetInstanceID()); } b.look = null; b.hulls = null;
    }
    GameObject Child(Bit b, Transform under, BreakThing t, bool hide)
    {
        var go = new GameObject(b.part.name) { hideFlags = HideFlags.DontSave }; if (hide) go.SetActive(false); go.transform.SetParent(under, false); go.transform.localPosition = b.at - (t != null ? t.origin : Vector3.zero); go.transform.localRotation = b.turn;
        // colliders before the MeshFilter: a new MeshCollider would take the visible mesh
        foreach (var h in b.solid) { var c = go.AddComponent<MeshCollider>(); c.convex = true; c.sharedMesh = h; } if (t != null && !t.loose) go.AddComponent<BreakTouch>().thing = t; go.AddComponent<MeshFilter>().sharedMesh = b.mesh; go.AddComponent<MeshRenderer>().sharedMaterial = b.part.material is null ? null : LookOf(b.part.material); return go;
    }
    static Rigidbody Solid(GameObject go, BreakGraph g) { float m = 0f; foreach (float x in g.mass) m += x; var rb = go.AddComponent<Rigidbody>(); rb.mass = Mathf.Max(m, 0.01f); rb.centerOfMass = g.Centre(); rb.interpolation = RigidbodyInterpolation.Interpolate; return rb; }

    // ---- keeping it small ------------------------------------------------------------------------------------------------------------------------

    int _bits; void Tidy()
    {
        _bits = 0; for (int i = things.Count - 1; i >= 0; i--) { var t = things[i]; if (t == null) { things.RemoveAt(i); continue; } if (t.loose && t.weight > 0f && t.body != null) { _bits++; if (t.transform.position.y < -50f) { t.dead = true; Destroy(t.gameObject); things.RemoveAt(i); } } }
        var cam = Camera.main; Vector3 eye = cam != null ? cam.transform.position : Vector3.zero; for (int n = _bits - most; n > 0; n--)
        {
            BreakThing worst = null; float w = 0f; foreach (var t in things) { if (!t.loose || t.busy || t.body == null || Time.time - t.born < 4f || t.disguise != null) continue; float s = (Time.time - t.born) * Vector3.Distance(t.transform.position, eye) / (0.2f + t.weight); if (s > w) { w = s; worst = t; } } if (worst == null) return; worst.dead = true; things.Remove(worst); Destroy(worst.gameObject);
        }
    }
    public int Pieces => _bits;

    // ---- crumbs: only drawn --------------------------------------------------------------------------------------------------------------------------

    struct Grain { public Vector3 at, v; public Quaternion q; public float size, floor, left; public BreakMaterial m; } readonly Grain[] _grains = new Grain[320]; int _next, _alive; Mesh _chip; readonly List<UnityEngine.Object> _own = new List<UnityEngine.Object>(); readonly Dictionary<BreakMaterial, List<Matrix4x4>> _draw = new Dictionary<BreakMaterial, List<Matrix4x4>>();
    // What one sees in the very frame of a blow: dust and grit from the place that was struck. back: out of the surface.
    public void Puff(Vector3 at, Vector3 back, float size, BreakMaterial m)
    {
        if (m is null) return; if (m.look != BreakLookKind.Glass && m.look != BreakLookKind.Metal) { if (_dust == null) Dust(); if (_dust != null) { var c = Color.Lerp(m.tint, new Color(0.7f, 0.67f, 0.62f), 0.55f); c.a = 0.4f; int n = Mathf.Clamp((int)(size * 60f), 2, 9); for (int i = 0; i < n; i++) _dust.Emit(new ParticleSystem.EmitParams { position = at + back * size, velocity = (back + 0.7f * UnityEngine.Random.insideUnitSphere) * UnityEngine.Random.Range(0.4f, 1.8f), startSize = UnityEngine.Random.Range(2f, 5f) * size + 0.04f, startLifetime = UnityEngine.Random.Range(0.5f, 1.4f), startColor = c, rotation = UnityEngine.Random.Range(0f, 360f) }, 1); } }
        Crumb(at + back * 0.02f, Mathf.Min(0.5f * size, 0.05f), m, 5, back * 1.6f);
    }
    void Crumb(Vector3 at, float size, BreakMaterial m, int many = 0, Vector3 push = default)
    {
        if (m is null) return; float floor = Physics.Raycast(at + Vector3.up * 0.02f, Vector3.down, out var h, 30f) ? h.point.y : at.y - 30f; int n = many > 0 ? many : size > 0.06f ? 6 : 2; for (int i = 0; i < n; i++) { _grains[_next] = new Grain { at = at + UnityEngine.Random.insideUnitSphere * size, v = UnityEngine.Random.insideUnitSphere * 1.6f + Vector3.up * 0.6f + push, q = UnityEngine.Random.rotation, size = Mathf.Clamp(size * UnityEngine.Random.Range(0.25f, 0.6f), 0.004f, 0.09f), floor = floor, left = UnityEngine.Random.Range(6f, 14f), m = m }; _next = (_next + 1) % _grains.Length; } _alive = 1;
    }
    void Moved(Bounds b) { b.Expand(0.2f); for (int i = 0; i < _grains.Length; i++) if (_grains[i].left > 0f && b.Contains(_grains[i].at) && Physics.Raycast(_grains[i].at + 0.5f * Vector3.up, Vector3.down, out var h, 30f)) _grains[i].floor = h.point.y; }
    void Crumbs()
    {
        if (_alive == 0) return; _alive = 0; float dt = Time.deltaTime; foreach (var l in _draw.Values) l.Clear(); for (int i = 0; i < _grains.Length; i++)
        {
            ref var g = ref _grains[i]; if (g.left <= 0f) continue; _alive++; g.left -= dt; float low = g.floor + 0.35f * g.size; if (g.at.y > low + 1e-3f || g.v.y > 0.05f) { g.v += Physics.gravity * dt; g.at += g.v * dt; if (g.at.y < low) { g.at.y = low; g.v = g.v.y < -1f ? new Vector3(0.5f * g.v.x, -0.25f * g.v.y, 0.5f * g.v.z) : Vector3.zero; } }
            if (!_draw.TryGetValue(g.m, out var to)) _draw[g.m] = to = new List<Matrix4x4>(); to.Add(Matrix4x4.TRS(g.at, g.q, Vector3.one * (g.size * Mathf.Clamp01(g.left))));
        }
        foreach (var kv in _draw) if (kv.Value.Count > 0) Graphics.RenderMeshInstanced(new RenderParams(LookOf(kv.Key)) { shadowCastingMode = ShadowCastingMode.On, receiveShadows = true, worldBounds = new Bounds(kv.Value[0].GetColumn(3), Vector3.one * 80f) }, Chip(), 0, kv.Value);
    }
    Mesh Chip() { if (_chip != null) return _chip; var l = new BreakLook(); Vector3[] v = { new Vector3(-.5f, -.3f, -.4f), new Vector3(.55f, -.25f, -.3f), new Vector3(.1f, -.3f, .55f), new Vector3(-.3f, .3f, .05f), new Vector3(.3f, .35f, .1f) }; int[] t = { 0, 1, 2, 0, 3, 4, 0, 4, 1, 1, 4, 2, 2, 4, 3, 2, 3, 0 }; for (int i = 0; i < t.Length; i += 3) l.Flat(v[t[i]], v[t[i + 1]], v[t[i + 2]], 1f); _chip = new Mesh { name = "Crumb", hideFlags = HideFlags.DontSave }; _chip.SetVertices(l.at); _chip.SetNormals(l.dir); _chip.SetUVs(0, l.rest); _chip.SetColors(l.paint); _chip.SetTriangles(l.tri, 0); _own.Add(_chip); return _chip; }

    // ---- stand-in for the look of a blast -------------------------------------------------------------------------------------------------------------------

    ParticleSystem _dust; void Flash(ExplosionHit e)
    {
        float s = Mathf.Pow(e.energy / Explosion.Stick, 1f / 3f); var go = new GameObject("Flash") { hideFlags = HideFlags.DontSave }; go.transform.position = e.point + Vector3.up * 0.3f; var l = go.AddComponent<Light>(); l.type = LightType.Point; l.range = 14f * s; l.intensity = 60f * s; l.color = new Color(1f, 0.75f, 0.4f); Destroy(go, 0.09f); if (_dust == null) Dust(); if (_dust == null) return;
        for (int i = 0; i < 26; i++) { var d = UnityEngine.Random.onUnitSphere; d.y = Mathf.Abs(d.y) * 0.7f; _dust.Emit(new ParticleSystem.EmitParams { position = e.point + d * 0.25f * s, velocity = d * (UnityEngine.Random.Range(1.5f, 5f) * s), startSize = UnityEngine.Random.Range(0.6f, 1.5f) * s, startLifetime = UnityEngine.Random.Range(1.2f, 3f), startColor = new Color(0.62f, 0.57f, 0.5f, 0.35f), rotation = UnityEngine.Random.Range(0f, 360f) }, 1); }
    }
    void Dust()
    {
        var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit"); if (sh == null) return; const int n = 32; var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave }; for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) { float d = new Vector2((x + 0.5f) / n - 0.5f, (y + 0.5f) / n - 0.5f).magnitude * 2f; tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Pow(Mathf.Clamp01(1f - d), 1.5f))); } tex.Apply(); _own.Add(tex);
        var m = new Material(sh) { mainTexture = tex, renderQueue = 3000 }; m.SetFloat("_Surface", 1f); m.SetFloat("_ZWrite", 0f); m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); _own.Add(m);
        var go = new GameObject("Dust") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); _dust = go.AddComponent<ParticleSystem>(); _dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); var main = _dust.main; main.simulationSpace = ParticleSystemSimulationSpace.World; main.maxParticles = 200; main.playOnAwake = false; main.gravityModifier = 0.03f; var em = _dust.emission; em.enabled = false; var lim = _dust.limitVelocityOverLifetime; lim.enabled = true; lim.limit = 0.3f; lim.dampen = 0.12f;
        var col = _dust.colorOverLifetime; col.enabled = true; var g = new Gradient(); g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) }, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) }); col.color = g; var size = _dust.sizeOverLifetime; size.enabled = true; size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.8f)); go.GetComponent<ParticleSystemRenderer>().sharedMaterial = m;
    }

    public void ShowLoad(bool on) { showLoad = on; Shader.SetGlobalFloat(kShowLoad, on ? 1f : 0f); foreach (var t in things) if (t != null && !t.loose && t.graph != null) { t.repaint = true; Ask(t); } }
    // After a slider moved a material: ask every building again whether it stands.
    public void Recheck() { foreach (var t in things) if (t != null && !t.loose && t.graph != null) Ask(t); }
}
