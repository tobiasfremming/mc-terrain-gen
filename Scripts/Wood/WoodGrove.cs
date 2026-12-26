using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The real trees (ShrubSystem, as GpuFloraLab draws them) on a WoodStage: hit, cut, burnt, blown up and laden like the stage's own. For BreakLab. Plant several with Soon, then Go; Clear before the next.
// Each frame: WoodStage.Update (steps, uploads), LateUpdate here (ShrubSystem.Tick), WoodStage.LateUpdate (order 50, torn ends).
[RequireComponent(typeof(WoodStage))]
public sealed class WoodGrove : MonoBehaviour
{
    [Tooltip("Empty in the Editor: found by name. A build needs them set.")] public ComputeShader compute; public Material bark, leaves, tube, cutBark; public WindSettings wind;
    public ShrubSystemSettings system = ShrubSystemSettings.TreeScale();
    public string Fault { get; private set; } = "";      // the first thing that went wrong; it is in the console too
    public bool Busy => _soon.Count > 0;

    sealed class Kin { public ShrubSpecies species; public ShrubSystem system; public ShrubDrivenTrees trees; public int place; }
    sealed class Build { public ShrubSpecies species; public uint seed; public WoodKind kind; public ShrubBuild.BuildJob job; public ShrubData data; public WoodShape shape; public Kin kin; public int variant = -1; public volatile bool grown; public Exception wrong; }
    sealed class Soon { public Build build; public Vector3 foot; public float yaw; public WoodCondition condition; public Action<int> then; }
    struct Tree { public int id, instance; }
    readonly List<Kin> _kin = new List<Kin>(); readonly List<Build> _builds = new List<Build>(); readonly List<Soon> _soon = new List<Soon>(); readonly List<Tree> _trees = new List<Tree>(); readonly Dictionary<int, int> _late = new Dictionary<int, int>();
    WoodStage _stage; DrivenMany _many; Thread _grower; volatile bool _stop; bool _go; WindSettings _blows; WindField _field;

    // Is everything there that the ShrubSystem needs? If not, says what.
    public bool Ready()
    {
        Fault = "";
#if UNITY_EDITOR
        T Load<T>(T now, string path) where T : UnityEngine.Object => now != null ? now : UnityEditor.AssetDatabase.LoadAssetAtPath<T>("Assets/TerrainGen/" + path);
        compute = Load(compute, "Shaders/Compute/ShrubSystem.compute"); bark = Load(bark, "Materials/TreeBarkInstanced.mat"); leaves = Load(leaves, "Materials/TreeLeafInstanced.mat"); tube = Load(tube, "Materials/ShrubTube.mat"); cutBark = Load(cutBark, "Materials/TreeBarkInstancedCut.mat"); wind = Load(wind, "Config/WindSettings.asset");
#endif
        string none = (compute == null ? " ShrubSystem.compute" : "") + (bark == null ? " TreeBarkInstanced.mat" : "") + (leaves == null ? " TreeLeafInstanced.mat" : "") + (cutBark == null ? " TreeBarkInstancedCut.mat" : "");
        if (none != "") { Wrong("missing" + none); return false; } if (!SystemInfo.supportsComputeShaders) { Wrong("this graphics card has no compute shaders"); return false; }
        if (_stage != null) return true; _stage = GetComponent<WoodStage>(); _many = new DrivenMany(); var s = _stage.Use(_many); s.Fell += (instance, tree) => { Take(instance); _trees.RemoveAll(t => t.id == tree); }; HookSnow(); return true;
    }

    // SNOW ON THE REAL TREES IS NOT CONNECTED: ShrubSystem.SetSnow does not exist yet (trees session, Task 7k). Once it does, here:
    //   _stage.shrubs.setSnow = (i, kg) => _kin[DrivenMany.Place(i)].system.SetSnow(DrivenMany.Own(i), kg);
    // then _snowHooked = true. For the load of each limb (agreed): ShrubSystem.SetSnowFromPose(instance, true) while a tree or piece is driven, false when it goes back to the wind, and its kg/m2 in pivotPrev.w of the uploaded pose (WoodTree.Whiten).
    // Whiten must come after everything that writes pivotPrev, which wipes w: WoodTree.FillPose, WoodShrubs.Tip, and WoodParts.Stubs, which runs last, in WoodShrubs.Upload.
    const bool _snowHooked = false;
    void HookSnow() { Debug.Log("WoodGrove: the real trees carry snow (weight, droop, falling lumps) but do not turn white: ShrubSystem.SetSnow is not there yet.", this); }

    void Wrong(string what, Exception e = null) { if (Fault == "") Fault = what; Debug.LogError("WoodGrove: " + what, this); if (e != null) Debug.LogException(e, this); }

    // A tree to be planted at the next Go. then: gets its number for the stage's world.
    public void Plant(ShrubSpecies species, uint seed, Vector3 foot, WoodKind kind, WoodCondition condition = default, float yaw = 0f, Action<int> then = null)
    {
        var b = _builds.Find(x => x.species == species && x.seed == seed && x.kind.Equals(kind));
        if (b == null) { try { b = new Build { species = species, seed = seed, kind = kind, job = ShrubBuild.Job(species, seed) }; } catch (Exception e) { Wrong("cannot grow " + (species != null ? species.name : "a missing species"), e); return; } _builds.Add(b); }
        _soon.Add(new Soon { build = b, foot = foot, yaw = yaw, condition = condition, then = then });
    }
    // Grows what is not known yet on a thread of its own (a second or two), then plants all in one frame: a variant that comes after the first tree would put them all back to rest.
    public void Go() { _go = true; Grow(); }
    void Grow()
    {
        if (_grower != null) return; var todo = _builds.FindAll(b => !b.grown); if (todo.Count == 0) return; var settings = _stage.settings; _stop = false;
        _grower = new Thread(() => { foreach (var b in todo) { if (_stop) return; try { b.data = ShrubBuild.BuildMaths(b.job); b.shape = new WoodShape(b.data, b.kind, settings); _ = b.shape.Limbs; _ = b.shape.Limber; } catch (Exception e) { b.wrong = e; } b.grown = true; } }, 16 * 1024 * 1024) { IsBackground = true, Name = "WoodGrove grows" }; _grower.Start();
    }

    void Update()
    {
        if (_grower != null && !_grower.IsAlive) _grower = null; if (!_go) return; if (_grower == null) Grow(); foreach (var s in _soon) if (!s.build.grown) return;
        _go = false; var all = _soon.ToArray(); _soon.Clear(); foreach (var s in all) Variant(s.build); foreach (var s in all) if (s.build.variant >= 0) Put(s);
    }

    void Variant(Build b)
    {
        if (b.variant >= 0) return; if (b.wrong != null) { Wrong(b.species.name + " " + b.seed + " did not grow", b.wrong); _builds.Remove(b); return; }
        var k = _kin.Find(x => x.species == b.species);
        if (k == null)
        {
            var s = new ShrubSystem(b.species, compute, bark, leaves, tube, system) { CutBarkTemplate = cutBark, occlusionCulling = false, collectStats = false }; k = new Kin { species = b.species, system = s, trees = new ShrubDrivenTrees(s) }; k.place = _many.Add(k.trees);
            if (k.place < 0) { s.Dispose(); Wrong("more than " + DrivenMany.kMost + " species"); return; } _kin.Add(k);
        }
        ShrubBuild.CreateMeshes(b.data, b.species.name); b.variant = k.system.AddVariant(b.data); b.kin = k; if (b.variant < 0) { Wrong("the ShrubSystem did not take " + b.species.name + " " + b.seed); Drop(b.data); _builds.Remove(b); }
    }
    static void Drop(ShrubData d) { if (d.Bark != null) Destroy(d.Bark); if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Destroy(m); }

    void Put(Soon s)
    {
        var b = s.build; var turn = WoodMath.FromRotVec(Vector3.up * s.yaw); int own = b.kin.system.AddInstance(b.variant, s.foot, turn, 1f); if (own < 0) { Wrong("the ShrubSystem has no room for " + b.species.name); return; }
        int number = DrivenMany.Number(b.kin.place, own), id = _stage.Follow(number, b.shape, s.foot, turn, 1f, b.seed, s.condition, b.species); _trees.Add(new Tree { id = id, instance = number }); s.then?.Invoke(id);
        Debug.Log($"WoodGrove: {b.species.name} {b.seed} stands, tree {id}, instance {own}, {b.shape.segments.Length} segments, {b.data.Leaves?.Length ?? 0} leaves", this);
    }

    void Take(int number) => _kin[DrivenMany.Place(number)].trees.RemoveInstance(DrivenMany.Own(number));

    // All of them away; what is grown is kept. After WoodStage.Clear.
    public void Clear() { _soon.Clear(); _go = false; _late.Clear(); foreach (var t in _trees) Take(t.instance); _trees.Clear(); }

    // The wind texture that the trees sway in while nobody moves them. The rods have the stage's own wind.
    public void Blow(Vector3 way, float speed, Func<float, float, float> ground)
    {
        if (wind == null) return;
        if (_blows == null)
        {
            if (WindField.Instance != null) { if (_field == null) return; } _blows = Instantiate(wind); _blows.hideFlags = HideFlags.DontSave; _field = WindField.Ensure(_blows); _field.settings = _blows; _field.mode = WindMode.Cheap; _field.ground = ground; var cam = Camera.main; if (cam != null) _field.target = cam.transform;
        }
        _blows.globalDirection = way; _blows.globalSpeed = speed; if (_field != null) _field.spawnGusts = speed > 0.5f;
    }
    public void Calm() { if (_field != null) Destroy(_field.gameObject); if (_blows != null) Destroy(_blows); _field = null; _blows = null; }

    void LateUpdate()
    {
        if (_many == null) return;
        // Until their shader hangs a sleeping tree by its load, a laden one stays ours: else its limbs would jump up when it goes to rest, and down when it wakes.
        if (!_snowHooked) foreach (var t in _trees) if (_stage.world.Exists(t.id) && _stage.world.SnowOn(t.id) > 0.5f) { var w = _stage.world.Wake(t.id); if (w != null && !w.harmed) w.calm = 0f; }
        foreach (var k in _kin) k.system.Tick(Time.deltaTime);
        foreach (var t in _trees)
        {   // a pose that does not arrive must not pass unseen: the tree would stand at rest while the rods fall
            if (!_many.Waits(t.instance)) { _late.Remove(t.instance); continue; } _late.TryGetValue(t.instance, out int n); _late[t.instance] = ++n; if (n == 30) Wrong("the ShrubSystem has not taken the pose of tree " + t.id + " for 30 frames");
        }
    }

    public string Told() { int driven = 0, cuts = 0; foreach (var k in _kin) { driven += k.trees.driven; cuts += k.trees.cuts; } return Busy ? "real trees are growing ..." : $"real trees {_trees.Count}, moved by us {driven}, cut {cuts}"; }

    void OnDestroy()
    {
        // the meshes of a build that became a variant are the ShrubSystem's: its Dispose destroys them
        _stop = true; _grower?.Join(5000); Calm(); foreach (var b in _builds) if (b.variant < 0 && b.data != null) Drop(b.data); foreach (var k in _kin) k.system.Dispose(); _kin.Clear(); _many = null;
    }
}
