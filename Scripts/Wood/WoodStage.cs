using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Breakable trees in a scene: steps a WoodWorld and draws its trees with plain meshes (Shaders/Wood/Wood.shader). For labs; the real trees are ShrubSystem's, see "Hook" in WOOD.md.
// Set ground and wind, then Plant. Everything else through world.
[DefaultExecutionOrder(50)]
public sealed partial class WoodStage : MonoBehaviour
{
    public WoodSettings settings = new WoodSettings();
    public Shader shader;
    [Tooltip("Thinnest branch that is drawn, m.")] public float thinnestDrawn = 0.003f;
    [Tooltip("Leaves drawn per tree at most.")] public int mostLeaves = 9000;
    [Range(0f, 1f)] public float bare;
    [Tooltip("The trees can burn (TreeFireStage).")] public bool burns = true;
    [Tooltip("Torn ends shaped per frame. Until its turn a break shows the whole branch.")] [Range(1, 8)] public int shapesPerFrame = 1;

    public WoodWorld world { get; private set; }
    public WoodChips chips { get; private set; }
    public TreeFireStage fire { get; private set; }
    public Func<float, float, float> ground = (x, z) => 0f;
    public Func<Vector3, Vector3> wind = p => Vector3.zero;
    public Func<Vector3, float> wetness = p => 0.35f;   // of the soil, 0 .. 1
    public Material Material => _material;
    public float StepMs { get; private set; }

    sealed class Build { public ShrubSpecies species; public uint seed; public WoodKind kind; public WoodShape shape; public Mesh mesh; public int users, used; public WoodSkin skin; public ShrubBuild.BuildJob job; public volatile bool grown; public Exception wrong; }
    sealed class Torn { public Mesh mesh; public WoodBreak of; public int version = -1, serial = -1, since; public MaterialPropertyBlock block = new MaterialPropertyBlock(); }
    sealed class View
    {
        public int id; public bool shrub; public float[] gone; public Build build; public Matrix4x4 place; public ShrubSegFrame[] poses; public ShrubVolState[] clusters; public Vector4[] segs; public GraphicsBuffer poseBuffer, segBuffer, burnBuffer; public Vector4[] burn; public int burnOf = -1; public float snow; public Quaternion[] hang; public float[] load; public MaterialPropertyBlock block = new MaterialPropertyBlock();
        public bool rested; public int version = -1, leafy; public bool dirty; public Quaternion turn; public readonly List<Torn> torn = new List<Torn>(); public Mesh[] halves; public int halfOf, endsOf, up; public WoodMeshes.Halves halving; public Thread thread; public Mesh plate, patch; public MaterialPropertyBlock plateBlock;
    }
    readonly List<View> _views = new List<View>(); readonly List<Build> _builds = new List<Build>(); Material _material; readonly WoodSkin _skin = new WoodSkin();
    Mesh _chipMesh; GraphicsBuffer _chipPose, _chipSegs, _nonePose, _noneSegs, _noneBurn; MaterialPropertyBlock _chipBlock; readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();

    void Awake() { Begin(); WoodWarm.Run(settings, typeof(WoodStage), typeof(TreeFireStage)); _halfSkins = new[] { WoodSkin.Of(14000, 80000), WoodSkin.Of(14000, 80000) }; }     // room for the halves: megabytes that no stroke has to ask for
    void Begin()
    {
        if (world != null) return; if (shader == null) shader = Shader.Find("Wood/Wood"); if (shader == null) { Debug.LogError("WoodStage: no shader (Shaders/Wood/Wood.shader).", this); enabled = false; }
        else _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        // ordinary meshes (mode 0) share the shader: the buffers it names must exist for them too
        _nonePose = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 96); _noneSegs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16); _nonePose.SetData(new ShrubSegFrame[1]); Shader.SetGlobalBuffer("_WoodPose", _nonePose); Shader.SetGlobalBuffer("_WoodSegs", _noneSegs); _noneBurn = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16); _noneBurn.SetData(new Vector4[1]); Shader.SetGlobalBuffer("_WoodBurn", _noneBurn);
        GroundMoved.Settled -= Moved; GroundMoved.Settled += Moved; world = new WoodWorld(settings) { ground = (x, z) => ground(x, z), wind = p => wind(p), wetness = p => wetness(p), snow = TreeSnow.At, snowGrip = () => TreeSnow.Grip, thaw = () => TreeSnow.Thaw }; world.blow = (p, dt) => BlastWind.At(p, Time.time - dt, Time.time); Explosion.Happened += Boom; chips = new WoodChips(); world.OnBreak += Broke; world.OnTwig += t => { chips.Twig(t, Air(t.point)); var v = _views.Find(x => x.id == t.tree); if (v != null && world.Tree(t.tree) == null) v.rested = false; }; world.OnLeaves += chips.Leaves; world.OnSnow += chips.Snow; world.OnCleared += tree => { var v = _views.Find(x => x.id == tree); if (v != null && !v.shrub) Remove(tree); }; if (burns && _material != null) { fire = gameObject.AddComponent<TreeFireStage>(); fire.Begin(this); }
    }

    // Trees that a ShrubSystem draws sway in the wind texture by themselves: only those that may come to harm get rods.
    void Boom(ExplosionHit e) => world.Boom(e.point, e.energy, e.heave, shrubs != null && world.evens ? 20f : 4f, at => Blast.Open(e.point, at, Explosion.Push(e.energy, Mathf.Max(0.1f, Vector3.Distance(at, e.point))), null));
    Vector3 Air(Vector3 p) => wind(p) + BlastWind.At(p, Time.time);

    void Moved(Bounds b) { world?.Moved(b); chips?.Moved(b); }     // dug, blown out or filled, and its colliders are in
    void Broke(WoodEvent e) { if (e.kind == WoodEventKind.Strike || e.kind == WoodEventKind.Uproot) return; if (e.kind == WoodEventKind.Split) { var t = world.Tree(e.tree); if (t != null) chips.Lightning(t); } else chips.Burst(e); }

    // A tree of a species, standing at foot. Its number is for world's calls. Growing one takes up to a second the first time: ask Grown first, or use PlantSoon (WoodGrow.cs).
    public int Plant(ShrubSpecies species, uint seed, Vector3 foot, WoodKind kind, WoodCondition condition = default, float yaw = 0f)
    {
        using var clocked = BlastClock.Of("WoodStage.Plant");
        Begin(); Build b = Have(species, seed, kind); Finish(b);
        b.users++; var turn = WoodMath.FromRotVec(Vector3.up * yaw); int n = WoodTree.Rows(b.shape);
        var v = new View { build = b, place = Matrix4x4.TRS(foot, turn, Vector3.one), turn = turn, poses = new ShrubSegFrame[n], clusters = new ShrubVolState[b.shape.volumes.Length], segs = new Vector4[n], poseBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 96), segBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 16) };
        v.block.SetInt("_WoodMode", 1); v.block.SetBuffer("_WoodPose", v.poseBuffer); v.block.SetBuffer("_WoodSegs", v.segBuffer);
        WoodMeshes.Dress(v.block, species); v.id = world.Add(b.shape, foot, turn, 1f, seed, condition, PlantWind.Of(species.name), PlantSnow.Of(species.name)); _views.Add(v); return v.id;
    }

    // Trees that a ShrubSystem draws: the stage only adds what it cannot, torn ends, split halves and chips. Set once, before Follow.
    public WoodShrubs shrubs { get; private set; }
    public WoodShrubs Use(IDrivenShrubs system) { Begin(); shrubs = new WoodShrubs(world, system) { tornEnds = true, inSight = InSight }; shrubs.Fell += (_, tree) => { int i = _views.FindIndex(x => x.id == tree); if (i >= 0) { Free(_views[i]); _views.RemoveAt(i); } }; return shrubs; }
    readonly Plane[] _sight = new Plane[6]; bool InSight(Bounds b) { var cam = Camera.main; if (cam == null) return true; GeometryUtility.CalculateFrustumPlanes(cam, _sight); return GeometryUtility.TestPlanesAABB(_sight, b); }

    public int Follow(int instance, WoodShape shape, Vector3 foot, Quaternion turn, float scale, uint seed, WoodCondition condition = default, ShrubSpecies species = null, PlantWind? plant = null, PlantSnow? snow = null)
    {
        int id = shrubs.Add(instance, shape, foot, turn, scale, seed, condition, plant ?? (species != null ? PlantWind.Of(species.name) : (PlantWind?)null), snow ?? (species != null ? PlantSnow.Of(species.name) : (PlantSnow?)null)), n = WoodTree.Rows(shape);
        var v = new View { id = id, shrub = true, build = new Build { species = species, shape = shape, users = 1 }, place = Matrix4x4.TRS(foot, turn, Vector3.one * scale), turn = turn, poses = shrubs.Poses(id), segs = new Vector4[n], poseBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 96), segBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 16) };
        v.block.SetInt("_WoodMode", 1); v.block.SetBuffer("_WoodPose", v.poseBuffer); v.block.SetBuffer("_WoodSegs", v.segBuffer); WoodMeshes.Dress(v.block, species); _views.Add(v); return id;
    }

    public ShrubSpecies Species(int tree) => _views.Find(x => x.id == tree)?.build.species;   // whose bark a piece of it has: WoodMeshes.Dress
    public int Segments(int tree) { var v = _views.Find(x => x.id == tree); return v == null ? 0 : v.build.shape.segments.Length; }

#if UNITY_EDITOR
    // For scenes made by hand: "OakTree", "OakTreeCalm", "PineFormalUpright" ... from Config/Shrub. Editor only; a build needs the asset in a field.
    public static ShrubSpecies Find(string name) => UnityEditor.AssetDatabase.LoadAssetAtPath<ShrubSpecies>("Assets/TerrainGen/Config/Shrub/" + name + ".asset");
#endif

    public void Remove(int tree) { int i = _views.FindIndex(x => x.id == tree); if (i < 0) return; if (_views[i].shrub) shrubs.Remove(tree); else world.Remove(tree); Free(_views[i]); _views.RemoveAt(i); }
    public void Clear() { _soon.Clear(); while (_views.Count > 0) Remove(_views[_views.Count - 1].id); }

    void Free(View v)
    {
        v.thread?.Join(500);         v.poseBuffer.Release(); v.segBuffer.Release(); v.burnBuffer?.Release(); foreach (var t in v.torn) Destroy(t.mesh); if (v.halves != null) foreach (var m in v.halves) Destroy(m); Destroy(v.plate); Destroy(v.patch); v.build.users--; v.build.used = Time.frameCount; if (v.build.users == 0 && !_builds.Contains(v.build)) { if (v.build.mesh != null) Destroy(v.build.mesh); } else Forget(kKept);
    }
    void OnDestroy() { Explosion.Happened -= Boom; GroundMoved.Settled -= Moved; if (world == null) return; Clear(); StopGrowing(); WoodWarm.Stop(); Forget(0); Destroy(_material); Destroy(_chipMesh); _chipPose?.Release(); _chipSegs?.Release(); _nonePose?.Release(); _noneSegs?.Release(); _noneBurn?.Release(); }

    static Mesh Riding(WoodSkin s, Mesh into = null)
    {
        var m = into != null ? into : new Mesh { name = "Wood", hideFlags = HideFlags.HideAndDontSave }; m.Clear(); m.indexFormat = s.points > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        m.SetVertices(s.arm, 0, s.points); m.SetNormals(s.normal, 0, s.points); m.SetColors(s.color, 0, s.points); m.SetUVs(0, s.Rides(), 0, s.points); m.SetUVs(1, s.skin, 0, s.points); m.SetTriangles(s.tri, 0, s.corners, 0, false); m.bounds = new Bounds(Vector3.zero, Vector3.one * 400f); return m;
    }

    void Update()
    {
        using var clocked = BlastClock.Of("WoodStage.Update");
        if (world == null || _material == null) return; var cam = Camera.main; if (cam != null) world.viewer = cam.transform.position;
        Growing(); _watch.Restart(); world.Step(Time.deltaTime); _watch.Stop(); StepMs = Mathf.Lerp(StepMs, (float)_watch.Elapsed.TotalMilliseconds, 0.1f); if (Time.deltaTime > 0f) chips.Step(Mathf.Min(Time.deltaTime, 0.05f), ground, Air);
        Shapes(); shrubs?.Step(Time.deltaTime); for (int i = 0; i < _views.Count; i++) if (!_views[i].shrub) Draw(_views[i]);
        if (_chipMesh == null) { WoodChips.Build(_skin, WoodKind.Oak); _chipMesh = Riding(_skin); _chipPose = new GraphicsBuffer(GraphicsBuffer.Target.Structured, WoodChips.Count, 96); _chipSegs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, WoodChips.Count, 16); _chipBlock = new MaterialPropertyBlock(); _chipBlock.SetInt("_WoodMode", 1); _chipBlock.SetBuffer("_WoodPose", _chipPose); _chipBlock.SetBuffer("_WoodSegs", _chipSegs); }
        if (chips.moving > 0 || chips.changed) { _chipPose.SetData(chips.poses); _chipSegs.SetData(chips.shown); chips.changed = false; }
        Render(_chipMesh, _chipBlock, Matrix4x4.identity, world.viewer);
    }

    // The torn ends of a ShrubSystem's trees use its frame buffer, and those are only right after its Tick, in its owner's LateUpdate: this one comes later (order 50).
    void LateUpdate() { if (world == null || _material == null || shrubs == null) return; for (int i = 0; i < _views.Count; i++) if (_views[i].shrub) Draw(_views[i]); }

    // Shaping a torn end takes a few tenths of a millisecond, and a crown that lands cracks in many places at once: a few per frame, new breaks first, then whichever has waited longest.
    void Shapes()
    {
        for (int left = shapesPerFrame; left > 0; left--)
        {
            View v = null; int at = -1, most = 0;
            foreach (var w in _views)
            {
                var t = world.Tree(w.id); if (t == null) continue; int n = t.shape.count;
                for (int k = 0; k < t.breaks.Count; k++)
                {
                    var b = t.breaks[k]; if (t.Bare(b)) { b.pending = false; continue; } while (w.torn.Count <= k) w.torn.Add(new Torn()); var r = w.torn[k];
                    bool made = r.of == b && r.serial == b.serial; if (made && r.version == b.version) continue; int wait = made ? 1 + Time.frameCount - r.since : 1000000 - k; if (wait > most) { most = wait; v = w; at = k; }
                }
            }
            if (v == null) return; Shape(v, world.Tree(v.id), at);
        }
    }

    void Shape(View v, WoodTree t, int k)
    {
        var sh = t.shape; var b = t.breaks[k]; var r = v.torn[k];
        _skin.Clear(); WoodMeshes.Open(_skin, t, b); r.mesh = Riding(_skin, r.mesh); r.of = b; r.serial = b.serial; r.version = b.version; int seg = t.SegOf(b.rod), low = sh.segments[seg].parent, on = t.StubRow(b);
        r.block.SetInt("_WoodMode", 2); r.block.SetInt("_WoodUpper", t.OverRow(b)); r.block.SetInt("_WoodLower", on >= 0 ? on : sh.segments.Length + WoodTree.Spare - 1); r.block.SetVector("_WoodUpperRest", sh.segments[seg].Pivot); r.block.SetVector("_WoodLowerRest", low >= 0 ? sh.segments[low].Pivot : Vector3.zero); r.block.SetBuffer("_WoodPose", v.poseBuffer); r.block.SetBuffer("_WoodSegs", v.segBuffer);
        WoodMeshes.Dress(r.block, v.build.species); r.since = Time.frameCount; b.pending = false; v.dirty = true;
    }

    // The same whether it moves or not: a dead tree has lost most of its leaves long ago, and the rest are brown.
    void Clothe(View v, WoodCondition c) { v.block.SetFloat("_WoodBare", Mathf.Max(bare, c.Bare)); v.block.SetFloat("_WoodBroad", v.build.shape.kind.density > 900f ? 1f : 0f); v.block.SetFloat("_WoodBrown", Mathf.Clamp01(c.dead * 1.5f)); }

    // What fire has done to it, by segment; a torn end shows the piece above it. True: changed.
    bool Burnt(View v, WoodTree t)
    {
        var b = fire != null && fire.fire != null ? fire.fire.Of(v.id) : null; if (b == null || b.version == v.burnOf) return false; int n = v.build.shape.segments.Length; v.burnOf = b.version;
        if (v.burnBuffer == null) { v.burnBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2 * v.segs.Length, 16); v.burn = new Vector4[2 * v.segs.Length]; v.block.SetBuffer("_WoodBurn", v.burnBuffer); }
        // two rows a segment, its beginning and its end, so that nothing jumps where one segment follows the other
        var g = v.build.shape.segments; for (int i = 0; i < n; i++) v.burn[2 * i] = v.burn[2 * i + 1] = b.segments[i];
        for (int i = 0; i < n; i++) { int up = g[i].parent; if (up < 0) continue; Vector4 own = b.segments[i], low = b.segments[up]; if (own.y > 0.97f || low.y > 0.97f) continue; Vector4 mid = 0.5f * (own + low); mid.w = own.w; v.burn[2 * i] = mid; if (g[i].axisStart != i) { mid.w = low.w; v.burn[2 * up + 1] = mid; } }
        if (t != null) for (int i = t.shape.count; i < t.count && i - t.shape.count < WoodTree.Spare; i++) { int to = 2 * (n + i - t.shape.count), from = 2 * t.shape.segmentOf[t.twin[i]]; for (int h = 0; h <= 2 * WoodTree.Spare; h += 2 * WoodTree.Spare) { v.burn[to + h] = v.burn[from]; v.burn[to + h + 1] = v.burn[from + 1]; } }
        v.burnBuffer.SetData(v.burn); return true;
    }

    int _hung;
    void Draw(View v)
    {
        var sh = v.build.shape; int n = sh.segments.Length; WoodTree t = world.Tree(v.id); Matrix4x4 place = v.place; Vector3 foot = place.GetColumn(3); bool burnt = Burnt(v, t);
        if (world.Uprooted(v.id)) Plate(v, t);
        if (t == null)
        {
            if (v.shrub) return; float lies = world.SnowOn(v.id); if (v.rested && _hung != Time.frameCount && (Mathf.Abs(lies - v.snow) > 0.3f || lies <= 0f && v.snow > 0f)) { v.rested = false; _hung = Time.frameCount; }     // one tree a frame hangs lower
            if (!v.rested)
            {
                for (int i = 0; i < n; i++) { Vector3 p = sh.segments[i].Pivot; Vector4 one = new Vector4(0f, 0f, 0f, 1f); v.poses[i] = new ShrubSegFrame { q0 = one, q1 = one, pivot = p, q0Prev = one, q1Prev = one, pivotPrev = p }; Vector3 a = sh.segments[i].Axis * sh.segments[i].Length; v.segs[i] = a; }
                v.hang ??= new Quaternion[n]; v.snow = lies; if (world.Hangs(v.id, v.hang, ref v.load)) WoodLimbs.Pose(sh, v.hang, v.load, v.poses);
                foreach (int j in world.Lost(v.id)) { v.gone ??= new float[n]; sh.Drop(j, v.gone); } if (v.gone != null) for (int i = 0; i < n; i++) v.segs[i].w = v.gone[i]; for (int i = 0; i < n; i++) v.segs[i].w += 4f * Mathf.Round(100f * world.Shaken(v.id, sh.rodOf[i]));
                v.poseBuffer.SetData(v.poses); v.segBuffer.SetData(v.segs); v.rested = true; v.version = -1; Clothe(v, world.Condition(v.id));
            }
            if (world.Tipped(v.id, out var tip)) place = Matrix4x4.TRS(foot - Vector3.up * world.Sunk(v.id), tip * v.turn, Vector3.one);
        }
        else
        {
            bool fresh = v.rested || v.version < 0; v.rested = false; if (t.Awake || t.sags || fresh || burnt || v.version != t.version) { if (!v.shrub) { t.FillPose(v.poses, v.clusters, Time.deltaTime, fresh); if (t.breaks.Count > 0) t.Taper(v.poses); t.Whiten(v.poses); } v.poseBuffer.SetData(v.poses); }
            if (v.version != t.version || v.dirty || v.leafy != t.leafy && (Time.frameCount + v.id) % 5 == 0)
            {
                v.dirty = false;
                for (int i = 0; i < v.segs.Length; i++) { int half = i < n ? -1 : t.HalfOf(i), s = i < n ? i : half >= 0 ? sh.segmentOf[half < sh.count ? half : t.twin[half]] : -1; if (s < 0) { v.segs[i] = new Vector4(0f, 0f, 0f, 2f); continue; } Vector3 a = sh.segments[s].Axis * sh.segments[s].Length; v.segs[i] = new Vector4(a.x, a.y, a.z, i < n ? t.Drawn(i) + 4f * Mathf.Round(100f * t.shaken[sh.rodOf[i]]) : 0f); /* 1: the torn zone's own mesh stands there, so no rings of it at all; and the share of its leaves that were shaken off */ }
                v.segBuffer.SetData(v.segs); v.version = t.version; v.leafy = t.leafy; Clothe(v, t.condition);
            }
            for (int k = 0; k < t.breaks.Count; k++)
            {
                var b = t.breaks[k]; if (t.Bare(b) || t.whole && b.side != Vector2.zero) continue; if (k >= v.torn.Count) break; var r = v.torn[k]; if (r.of != b || r.serial != b.serial) continue;   // its turn has not come
                if (v.shrub)
                {   // a tree back in the wind sways, and the torn ends on it with it
                    if (b.Hole && b.rim == null) continue;     // WoodParts leaves the trunk whole there
                    var f = shrubs.Frames(v.id, b, out int over, out int under); int up = t.OverRow(b), low = t.StubRow(b); if (low >= n || up >= n) f = null;     // a half of a split trunk is only in our own pose
                    r.block.SetBuffer("_WoodPose", f ?? v.poseBuffer); r.block.SetInt("_WoodUpper", f != null ? over + up : up); r.block.SetInt("_WoodLower", low < 0 ? f != null ? -1 : sh.segments.Length + WoodTree.Spare - 1 : f != null ? under + low : low);
                }
                if (v.burnBuffer != null) r.block.SetBuffer("_WoodBurn", v.burnBuffer); if (r.mesh.vertexCount > 0) Render(r.mesh, r.block, place, foot);
            }
            if (t.count > sh.count)
            {
                if (v.halves == null || v.halfOf != t.count || v.halving != null) Halve(v, t);
                else if ((v.endsOf < 0 || (Time.frameCount + v.id) % 8 == 0) && WoodMeshes.HalfBreaks(t) is var ends && ends != v.endsOf) { v.endsOf = ends; _skin.Clear(); WoodMeshes.HalfEnds(_skin, t, t.twin[sh.count], WoodMeshes.Across(t), t.seed); v.halves[2] = Riding(_skin, v.halves[2]); }
                if (!t.whole) foreach (var m in v.halves) if (m != null && m.vertexCount > 0) Render(m, v.block, place, foot);
            }
        }
        if (!v.shrub) Render(v.build.mesh, v.block, place, foot);
    }

    // The halves of a split trunk: some ten thousand points, made on a thread of their own and handed over one a frame. The trunk stays whole until both are there, a handful of frames.
    WoodSkin[] _halfSkins;
    void Halve(View v, WoodTree t)
    {
        if (v.halving == null)
        {
            if (!t.whole) { t.whole = true; t.version++; } var made = v.halving = new WoodMeshes.Halves(t, _halfSkins); _halfSkins = null; v.up = 0; v.halfOf = t.count; v.halves ??= new Mesh[3];
            v.thread = new Thread(made.Make, 1024 * 1024) { IsBackground = true, Name = "WoodStage splits" }; v.thread.Start(); return;
        }
        var h = v.halving; if (!h.done) return; if (h.wrong != null) { Debug.LogException(h.wrong, this); h.wrong = null; h.skins[0].Clear(); h.skins[1].Clear(); }
        v.halves[v.up] = Riding(h.skins[v.up], v.halves[v.up]); if (++v.up < 2) return;
        _halfSkins = h.skins; v.halving = null; v.thread = null; v.endsOf = -1; t.whole = false; t.version++;
    }

    // The earth and roots that came up with the tree, and the bare patch below. Made when the plate begins to lift.
    void Plate(View v, WoodTree t)
    {
        var sh = v.build.shape; world.Place(v.id, out var foot, out var turn, out float scale);
        if (v.plate == null)
        {
            var bed = new WoodSkin(); WoodMeshes.Plate(_skin, bed, (uint)v.id * 71u + 9u, WoodRoots.PlateRadius(sh, scale) / scale, sh.rods[0].radius, sh.kind, (x, z) => { Vector3 p = foot + turn * new Vector3(x, 0f, z) * scale; return (ground(p.x, p.z) - foot.y) / scale; });
            v.plate = Riding(_skin); v.patch = Riding(bed); v.plateBlock = new MaterialPropertyBlock(); v.plateBlock.SetInt("_WoodMode", 2); v.plateBlock.SetInt("_WoodUpper", 0); v.plateBlock.SetInt("_WoodLower", -1); v.plateBlock.SetBuffer("_WoodSegs", v.segBuffer);
        }
        v.plateBlock.SetBuffer("_WoodPose", t != null ? v.poseBuffer : _nonePose); v.plateBlock.SetVector("_WoodUpperRest", t != null ? sh.segments[0].Pivot : Vector3.zero);   // far away the whole tree turns as one: the empty frame moves nothing
        Matrix4x4 bedAt = Matrix4x4.TRS(foot, turn, Vector3.one * scale), at = t == null && world.Tipped(v.id, out var tip) ? Matrix4x4.TRS(foot - Vector3.up * world.Sunk(v.id), tip * turn, Vector3.one * scale) : bedAt; Render(v.plate, v.plateBlock, at, foot); if (world.Undercut(v.id) < 0.3f && (t == null || t.roots.angle > 0.07f)) Render(v.patch, v.plateBlock, bedAt, foot);
    }

    void Render(Mesh m, MaterialPropertyBlock block, Matrix4x4 place, Vector3 at)
    {
        Graphics.RenderMesh(new RenderParams(_material) { matProps = block, worldBounds = new Bounds(at, Vector3.one * 120f), shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true, layer = gameObject.layer }, m, 0, place);
    }
}
