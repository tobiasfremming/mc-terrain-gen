using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

// Crystal cave Task 5 (docs/superpowers/specs/2026-12-19-crystal-cave-design.md): the quartz in the crystal chambers
// (CaveNetwork.Crystal.cs) near the viewer, on the CaveDripstones pattern.
//
//   - sites: the crystal nodes within `radius` (plan) of the viewer (CaveNetwork.CrystalCavernsNear, flat world
//     only), scanned twice a second; a site is dropped past 1.5 x radius + 40 m (plan), built or not;
//   - worker: one dedicated Thread ("CaveCrystals"). It places the crystals (CaveCrystalPlacer.Place on the BASE
//     field: placement is a function of the seed and the generated rock, never of the player's digs), drops the dug
//     ones (below), bakes the rest into one vertex list relative to the site's origin (CaveCrystalMesh.Append), and
//     takes the site's bounds and sky visibility. It reads only what the Site carries (captured at Want), writes
//     only that Site, and calls no Unity API (TerrainModificationCache is locked for worker reads);
//   - main thread: the Mesh (CaveCrystalMesh.ToMesh), the capsule colliders and the draw, one
//     Graphics.RenderMesh per site (one mesh, one draw per pass) with the crystal material;
//   - _CaveV (CaveCrystal.shader: sun, sky ambient and fog colour scale with it) per draw: the mean sky visibility
//     (CaveLight, from the field sample) at the crystals' mid points. Deep chambers get 0 and draw with the
//     material's own 0 and no property block (SRP batcher intact); one near the surface or a mouth gets its value;
//   - colliders: a capsule per crystal (Y axis, height embed + length, radius 0.9 x radius, centred on Base->Apex),
//     children of one "Crystal colliders <cell>" GameObject per site, on the terrain layer. Only for sites within
//     `physicsRadius` of the viewer (released past physicsRadius + physicsHysteresis), built at most
//     `maxCapsulesPerTick` a frame (as RockColliderStreamer's maxNewPerFrame), from a pool of capsule GameObjects;
//   - digging (fix round 1 ruling: a crystal goes only if the physical edit reached it): Init's field is the
//     physics field (MCChunkManager.PhysicsField = base + physical edit cache). Each crystal keeps the base density
//     at two probes, its Base and the middle of its buried part; it is dug out when a probe that was rock is no
//     longer rock with the edit cache's delta added. Checked on the worker after placing (so a rebuilt site comes
//     back without its dug crystals, identically: the same placement and the same test), again when the site
//     finishes on the main thread (a dig while it was on the worker), and on every physics edit
//     (TerrainModificationSystem.RegionModified) for the crystals whose probes lie in the edit's bounds - the
//     re-bake and the capsules on the main thread. No session list of edits: the cache is the record.
// No Light component: the crystals' faint glow is the shader's own.
//
// Keep this component's transform at unit scale: the colliders are its children and inherit its lossyScale.
public class CaveCrystals : MonoBehaviour
{
    [Tooltip("The crystal material (Config/CaveCrystal.mat). None: a runtime material on MarchingCubes/Cave Crystal.")]
    public Material material;
    public Transform viewer;
    [Tooltip("Crystal caves whose node is within this plan distance (m) of the viewer are built; dropped past 1.5 x radius + 40 m.")]
    public float radius = 240f;
    [Tooltip("A capsule collider per crystal (for the sites near the viewer).")]
    public bool colliders = true;
    [Tooltip("A site gets its capsules when the viewer is within this distance (m) of its bounds.")]
    public float physicsRadius = 48f;
    [Tooltip("... and keeps them until the viewer is physicsRadius + this away.")]
    public float physicsHysteresis = 16f;
    [Tooltip("New capsules per frame (each is a pooled GameObject and a PhysX static actor).")]
    public int maxCapsulesPerTick = 48;
    [Tooltip("Released capsules kept for reuse; past this they are destroyed.")]
    public int maxPooledCapsules = 512;

    const float kDropExtra = 40f;        // dropped past 1.5 x radius + 40 m
    const float kScanInterval = 0.5f;
    const float kCapsuleShrink = 0.9f;   // capsule radius / crystal radius (the faces sit inside the circumradius)
    const float kMinCaveV = 1f / 255f;   // below this the material's own _CaveV (0) draws it, without a property block

    DensityField _field;                 // as given (the physics field)
    DensityField _placeField;            // its base (placement)
    TerrainModificationCache[] _caches;  // its edit caches (the dig test); null: a field without edits
    CaveNetwork _net;
    readonly Dictionary<Vector3Int, Site> _sites = new Dictionary<Vector3Int, Site>();
    readonly ConcurrentQueue<Site> _done = new ConcurrentQueue<Site>();
    BlockingCollection<Site> _jobs;      // recreated on enable: a completed collection takes no more jobs
    Thread _worker;
    float _nextScan;
    Material _ownMat;
    bool _matTried;
    TerrainModificationSystem _mods;
    static int s_idCaveV = -1;           // Shader.PropertyToID, on first use (no native call in the type's initialiser)

    internal sealed class Site
    {
        public Vector3Int key;           // the node's cell
        public CaveNode node;
        public DensityField field;       // the base field (placement), captured at Want
        public TerrainModificationCache[] caches;   // the physical edits (the dig test)
        public CaveNetwork net;
        public Vector3 centre;           // the node (warped, as CrystalCavernsNear measures it)
        public volatile bool dropped;    // set on the main thread: the worker skips it
        // worker results (and the main thread's after a dig)
        public readonly List<CaveCrystal> crystals = new List<CaveCrystal>();
        public readonly List<Vector2> probes = new List<Vector2>();   // base density at (Base, buried mid), parallel
        public CaveCrystalMesh.Buffers buf;
        public Vector3 origin;
        public Bounds bounds;
        public float caveV;
        public int samples;
        public double buildMs;
        public volatile bool built, failed;
        // main thread
        public bool ready;
        public Mesh mesh;
        public int triangles;
        public bool wantColliders;
        public GameObject colliderRoot;
        public readonly List<GameObject> caps = new List<GameObject>();   // capsule of crystal i, for i < caps.Count
        public MaterialPropertyBlock mpb;
    }

    public int SiteCount => _sites.Count;
    public int CrystalCount { get { int n = 0; foreach (var s in _sites.Values) if (s.ready) n += s.crystals.Count; return n; } }
    // The crystal count of the site at node cell `cell`; false until that site has been built (still on the worker, or not wanted).
    public bool TryGetSiteCount(Vector3Int cell, out int count)
    {
        count = 0;
        if (!_sites.TryGetValue(cell, out var s) || !s.ready) return false;
        count = s.crystals.Count;
        return true;
    }
    // The crystals of the built site at node cell `cell` (dug ones removed), appended to `into`; false until it is built.
    internal bool TryGetSiteCrystals(Vector3Int cell, List<CaveCrystal> into)
    {
        if (!_sites.TryGetValue(cell, out var s) || !s.ready) return false;
        into.AddRange(s.crystals);
        return true;
    }
    public int ColliderCount { get { int n = 0; foreach (var s in _sites.Values) n += s.caps.Count; return n; } }
    public int TriangleCount { get { int n = 0; foreach (var s in _sites.Values) if (s.ready) n += s.triangles; return n; } }

    // field: the PHYSICS field (MCChunkManager.PhysicsField: base + physical edits). Every edit cache of a
    // ModifiedDensityField counts as digging, so the render field (with the visual layer) would let footprints
    // dig crystals out.
    public void Init(DensityField field, CaveNetwork net, Transform view)
    {
        _field = field;
        _placeField = PlacementField(field, out _caches);
        _net = net;
        viewer = view;
        DropAll();
        _nextScan = 0f;
    }

    // The base under an edited field (ModifiedDensityField), and its edit caches; a plain field is its own base.
    internal static DensityField PlacementField(DensityField f, out TerrainModificationCache[] caches)
    {
        caches = null;
        if (f is ModifiedDensityField m && !ReferenceEquals(m.source, null))
        {
            caches = m.caches;
            return m.source;
        }
        return f;
    }

    void OnEnable() => EnsureWorker();

    void OnDisable() => Shutdown();

    void Shutdown()
    {
        _jobs?.CompleteAdding();
        _worker = null;
        if (_mods != null) _mods.RegionModified -= OnTerrainEdited;
        _mods = null;
        // Teardown (OnDisable: the GameObject may be deactivating or the scene unloading): destroy, never pool. Unity
        // refuses to reparent there, and no pool root may be created during it.
        DropAll(pool: false);
        _pool.Clear();
        Kill(_poolRoot);   // (the pooled capsules with it)
        _poolRoot = null;
        Kill(_ownMat);
        _ownMat = null;
        _matTried = false;
    }

    // A worker for the current job queue; a new queue (and thread) when the last one was completed (OnDisable) or
    // never made (edit mode: OnEnable does not run for this component there).
    void EnsureWorker()
    {
        if (_jobs != null && !_jobs.IsAddingCompleted && _worker != null) return;
        var jobs = _jobs = new BlockingCollection<Site>();
        var done = _done;
        _worker = new Thread(() => Work(jobs, done)) { IsBackground = true, Name = "CaveCrystals" };
        _worker.Start();
    }

    static void Work(BlockingCollection<Site> jobs, ConcurrentQueue<Site> done)
    {
        try
        {
            foreach (var s in jobs.GetConsumingEnumerable())
            {
                if (s.dropped) continue;   // dropped while queued: not worth placing
                try { BuildSite(s); } catch (Exception e) { s.failed = true; Debug.LogException(e); }
                s.built = true;
                done.Enqueue(s);
            }
        }
        catch (InvalidOperationException) { }   // (and ObjectDisposedException, its subclass)
    }

    void Update() => Tick();

    // Update's body (the EditMode tests drive it): finish one built site, scan, colliders, draw.
    internal void Tick()
    {
        if (Application.isPlaying) BindEdits();
        while (_done.TryDequeue(out var s))
        {
            if (!_sites.TryGetValue(s.key, out var cur) || !ReferenceEquals(cur, s) || s.ready) continue;   // dropped meanwhile
            if (s.failed || s.buf == null) continue;   // the exception is logged; the site stays empty until dropped
            Finish(s);
            break;   // one site per frame
        }
        if (ReferenceEquals(_field, null) || _net == null) return;
        if (viewer != null)
        {
            Vector3 p = viewer.position;
            if (Time.unscaledTime >= _nextScan)
            {
                _nextScan = Time.unscaledTime + kScanInterval;
                Scan(p);
            }
            UpdateColliders(p);
        }
        Draw();
    }

    void BindEdits()
    {
        var m = MCChunkManager.Instance;
        var mods = m != null ? m.Modifications : null;
        if (ReferenceEquals(mods, _mods)) return;
        if (_mods != null) _mods.RegionModified -= OnTerrainEdited;
        _mods = mods;
        if (_mods != null) _mods.RegionModified += OnTerrainEdited;
    }

    void Draw()
    {
        var mat = Mat();
        if (mat == null) return;
        foreach (var s in _sites.Values)
        {
            if (!s.ready || s.mesh == null || s.crystals.Count == 0) continue;
            var rp = new RenderParams(mat)
            {
                worldBounds = s.bounds, matProps = s.mpb,
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true,
            };
            Graphics.RenderMesh(rp, s.mesh, 0, Matrix4x4.Translate(s.origin));
        }
    }

    Material Mat()
    {
        if (material != null) return material;
        if (_ownMat == null && !_matTried)
        {
            _matTried = true;
            var sh = Shader.Find(CaveCrystalMesh.ShaderName);
            if (sh == null) Debug.LogWarning($"[CaveCrystals] Shader '{CaveCrystalMesh.ShaderName}' not found (assign Config/CaveCrystal.mat): crystals not drawn.");
            else _ownMat = new Material(sh) { name = "Cave Crystal (runtime)", hideFlags = HideFlags.DontSave };
        }
        return _ownMat;
    }

    // ---- sites ----

    readonly List<CaveNode> _near = new List<CaveNode>();
    readonly List<Vector3Int> _drop = new List<Vector3Int>();

    void Scan(Vector3 p)
    {
        _near.Clear();
        _net.CrystalCavernsNear(new Vector2(p.x, p.z), radius, _near);
        foreach (var n in _near) Want(n);
        _drop.Clear();
        float far = DropDistance(radius);
        foreach (var kv in _sites) if (Plan(kv.Value.centre - p) > far) _drop.Add(kv.Key);
        foreach (var k in _drop) { DropSite(_sites[k]); _sites.Remove(k); }
    }

    internal static float DropDistance(float radius) => 1.5f * radius + kDropExtra;

    void Want(in CaveNode n)
    {
        if (_sites.ContainsKey(n.cell)) return;
        EnsureWorker();
        var s = NewSite(n);
        _sites[n.cell] = s;
        _jobs.Add(s);
    }

    Site NewSite(in CaveNode n) => new Site { key = n.cell, node = n, field = _placeField, caches = _caches, net = _net, centre = n.pos };

    // Worker (or the test hook on the calling thread): place, probe, drop the dug, bake, bounds, sky visibility.
    // No Unity API.
    internal static void BuildSite(Site s)
    {
        var sw = Stopwatch.StartNew();
        s.crystals.Clear();
        s.probes.Clear();
        s.samples = CaveCrystalPlacer.Place(s.field, s.net, s.node, s.crystals);
        foreach (var c in s.crystals) s.probes.Add(new Vector2(s.field.Sample(c.Base, 0.5f), s.field.Sample(BuriedMid(c), 0.5f)));
        s.samples += 2 * s.crystals.Count;
        if (AnyEdits(s.caches))
        {
            var kill = new List<bool>(s.crystals.Count);
            int dug = 0;
            for (int i = 0; i < s.crystals.Count; i++) { bool d = Dug(s.crystals[i], s.probes[i], s.caches); kill.Add(d); if (d) dug++; }
            if (dug > 0) Compact(s, kill, null);
        }
        Vector3 c0 = s.net.Unwarped(s.node.pos, 1f);   // flat world: altitude is y
        s.origin = new Vector3(Mathf.Round(c0.x), Mathf.Round(s.node.floorAlt), Mathf.Round(c0.z));
        s.caveV = SkyVisibility(s.field, s.crystals, new Vector3(c0.x, s.node.floorAlt + 4.5f, c0.z));
        var b = new CaveCrystalMesh.Buffers();
        foreach (var c in s.crystals) CaveCrystalMesh.Append(c, s.origin, b);
        s.buf = b;
        s.bounds = CrystalBounds(s.crystals, s.origin);
        s.buildMs = sw.Elapsed.TotalMilliseconds;
    }

    // The middle of a crystal's buried part (its second probe).
    internal static Vector3 BuriedMid(in CaveCrystal c) => c.surface - c.axis * (0.5f * c.embed);

    static bool AnyEdits(TerrainModificationCache[] caches)
    {
        if (caches == null) return false;
        foreach (var k in caches) if (k != null && !k.IsEmpty) return true;
        return false;
    }

    static float Delta(TerrainModificationCache[] caches, Vector3 p)
    {
        float d = 0f;
        foreach (var k in caches) if (k != null) d += k.SampleDelta(p);
        return d;
    }

    // Dug out: a probe that was rock in the base field (probe = its base density) is no longer rock with the edits.
    internal static bool Dug(in CaveCrystal c, Vector2 probe, TerrainModificationCache[] caches)
    {
        if (caches == null) return false;
        if (probe.x > 0f && probe.x + Delta(caches, c.Base) <= 0f) return true;
        return probe.y > 0f && probe.y + Delta(caches, BuriedMid(c)) <= 0f;
    }

    // Removes the crystals marked in `kill` (stable, in place), their probes, and their capsules (released to
    // owner's pool; none on the worker). Returns the count removed.
    static int Compact(Site s, List<bool> kill, CaveCrystals owner)
    {
        int n = s.crystals.Count, nc = s.caps.Count, w = 0, wc = 0;
        for (int i = 0; i < n; i++)
        {
            if (kill[i])
            {
                if (i < nc) owner?.Release(s.caps[i]);
                continue;
            }
            s.crystals[w] = s.crystals[i];
            s.probes[w] = s.probes[i];
            if (i < nc) s.caps[wc++] = s.caps[i];
            w++;
        }
        s.crystals.RemoveRange(w, n - w);
        s.probes.RemoveRange(w, n - w);
        s.caps.RemoveRange(wc, nc - wc);
        return n - w;
    }

    // The mean sky visibility V (CaveLight) at the crystals' exposed mid points; at `fallback` without crystals.
    static float SkyVisibility(DensityField f, List<CaveCrystal> list, Vector3 fallback)
    {
        if (list.Count == 0) { CaveLight.Begin(); f.Sample(fallback, 0.5f); return Mathf.Clamp01(CaveLight.Visibility()); }
        double sum = 0;
        foreach (var c in list)
        {
            CaveLight.Begin();
            f.Sample(c.surface + c.axis * (0.5f * c.length), 0.5f);
            sum += Mathf.Clamp01(CaveLight.Visibility());
        }
        return (float)(sum / list.Count);
    }

    // Every crystal's Base -> Apex, padded by its radius (an empty site: a 1 m box at `fallback`).
    internal static Bounds CrystalBounds(List<CaveCrystal> list, Vector3 fallback)
    {
        if (list.Count == 0) return new Bounds(fallback, Vector3.one);
        Vector3 lo = Vector3.one * float.MaxValue, hi = -lo;
        foreach (var c in list)
        {
            Vector3 r = Vector3.one * c.radius;
            lo = Vector3.Min(lo, Vector3.Min(c.Base, c.Apex) - r);
            hi = Vector3.Max(hi, Vector3.Max(c.Base, c.Apex) + r);
        }
        var b = new Bounds();
        b.SetMinMax(lo, hi);
        return b;
    }

    readonly List<bool> _kill = new List<bool>();
    readonly CaveCrystalMesh.Buffers _rebake = new CaveCrystalMesh.Buffers();   // main thread: a dig's re-bake

    // Main thread: digs since the worker probed, the Mesh, the property block. Capsules: UpdateColliders.
    void Finish(Site s)
    {
        if (CheckDigs(s, null) > 0) Rebake(s);   // (re-fills s.buf's replacement: the mesh is made from it below)
        Kill(s.mesh);
        s.mesh = CaveCrystalMesh.ToMesh(s.buf, "Cave crystals " + s.key);
        s.triangles = s.buf.t.Count / 3;
        s.buf = null;   // the mesh holds it now; a dig re-bakes from the crystal list
        if (s.caveV >= kMinCaveV)
        {
            if (s_idCaveV < 0) s_idCaveV = Shader.PropertyToID("_CaveV");
            s.mpb = new MaterialPropertyBlock();
            s.mpb.SetFloat(s_idCaveV, s.caveV);
        }
        s.ready = true;
    }

    // Main thread: removes the crystals of s dug out by now - all of them (edit null: when the cache has edits in
    // the site's bounds), or those with a probe inside `edit`. Returns the count.
    int CheckDigs(Site s, Bounds? edit)
    {
        if (!AnyEdits(s.caches)) return 0;
        if (edit == null)
        {
            Vector3 lo = s.bounds.min, hi = s.bounds.max;
            bool near = false;
            foreach (var k in s.caches) if (k != null && k.OverlapsBounds(lo, hi)) { near = true; break; }
            if (!near) return 0;
        }
        _kill.Clear();
        int dug = 0;
        for (int i = 0; i < s.crystals.Count; i++)
        {
            var c = s.crystals[i];
            bool d = (edit == null || Inside(edit.Value, c.Base) || Inside(edit.Value, BuriedMid(c))) && Dug(c, s.probes[i], s.caches);
            _kill.Add(d);
            if (d) dug++;
        }
        if (dug > 0) Compact(s, _kill, this);
        return dug;
    }

    // s.buf (before the first upload) or the reused main-thread buffers (after) from the crystal list; bounds.
    void Rebake(Site s)
    {
        var b = s.buf ?? _rebake;
        b.Clear();
        foreach (var c in s.crystals) CaveCrystalMesh.Append(c, s.origin, b);
        s.bounds = CrystalBounds(s.crystals, s.origin);
        if (s.buf != null || s.mesh == null) return;
        var m = s.mesh;   // refill the site's own Mesh (no new Mesh per dig)
        m.Clear();
        m.indexFormat = b.v.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        m.SetVertices(b.v);
        m.SetNormals(b.n);
        m.SetColors(b.c);
        m.SetUVs(0, b.uv);
        m.SetTriangles(b.t, 0);
        m.RecalculateBounds();
        s.triangles = b.t.Count / 3;
        b.Clear();
    }

    // ---- colliders (budgeted, pooled, near the viewer only) ----

    readonly Stack<GameObject> _pool = new Stack<GameObject>();
    GameObject _poolRoot;

    // 1: within physicsRadius (want), -1: past physicsRadius + hysteresis (release), 0: in between (keep as is).
    internal static int ColliderZone(float dist, float physicsRadius, float hysteresis)
        => dist <= physicsRadius ? 1 : dist > physicsRadius + hysteresis ? -1 : 0;

    internal static float DistToBounds(Vector3 p, Bounds b)
    {
        Vector3 lo = b.min, hi = b.max;
        var q = new Vector3(Mathf.Clamp(p.x, lo.x, hi.x), Mathf.Clamp(p.y, lo.y, hi.y), Mathf.Clamp(p.z, lo.z, hi.z));
        return (q - p).magnitude;
    }

    void UpdateColliders(Vector3 p)
    {
        int budget = Mathf.Max(0, maxCapsulesPerTick);
        foreach (var s in _sites.Values)
        {
            if (!s.ready) continue;
            int zone = ColliderZone(DistToBounds(p, s.bounds), physicsRadius, physicsHysteresis);
            if (zone > 0) s.wantColliders = true;
            else if (zone < 0) s.wantColliders = false;
            if (!colliders || !s.wantColliders) { if (!ReferenceEquals(s.colliderRoot, null)) ReleaseColliders(s); continue; }
            budget -= BuildCapsules(s, budget);
        }
    }

    // Up to `budget` more capsules for s, in crystal order; returns how many.
    int BuildCapsules(Site s, int budget)
    {
        if (budget <= 0 || s.caps.Count >= s.crystals.Count) return 0;
        int layer = TerrainLayer();
        if (ReferenceEquals(s.colliderRoot, null))
        {
            var root = new GameObject("Crystal colliders " + s.key) { hideFlags = HideFlags.DontSave, layer = layer };
            root.transform.SetParent(transform, false);
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            s.colliderRoot = root;
        }
        int made = 0;
        while (made < budget && s.caps.Count < s.crystals.Count)
        {
            s.caps.Add(Acquire(s.colliderRoot.transform, s.crystals[s.caps.Count], layer));
            made++;
        }
        return made;
    }

    GameObject Acquire(Transform parent, in CaveCrystal c, int layer)
    {
        GameObject go = null;
        while (_pool.Count > 0 && go == null) go = _pool.Pop();   // (skips one destroyed from outside)
        CapsuleCollider cap;
        if (go == null)
        {
            go = new GameObject("Crystal") { hideFlags = HideFlags.DontSave };
            cap = go.AddComponent<CapsuleCollider>();
            cap.direction = 1;   // Y
            cap.center = Vector3.zero;
        }
        else cap = go.GetComponent<CapsuleCollider>();
        go.layer = layer;
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(CapsuleCentre(c), Quaternion.FromToRotation(Vector3.up, c.axis));   // local up = axis
        cap.radius = CapsuleRadius(c);
        cap.height = CapsuleHeight(c);
        if (!go.activeSelf) go.SetActive(true);
        return go;
    }

    // A crystal's capsule: centred on Base -> Apex, along its axis (transform.up), height embed + length (at least
    // its diameter), radius 0.9 r. Its lower end along -up is the crystal's Base.
    internal static Vector3 CapsuleCentre(in CaveCrystal c) => 0.5f * (c.Base + c.Apex);
    internal static float CapsuleRadius(in CaveCrystal c) => kCapsuleShrink * c.radius;
    internal static float CapsuleHeight(in CaveCrystal c) => Mathf.Max(c.embed + c.length, 2f * CapsuleRadius(c));   // (never shorter than its diameter)

    // The capsule's lower end: centre - up * height / 2 (the crystal's Base, where its root is in the rock).
    internal static Vector3 CapsuleRoot(Vector3 centre, Vector3 up, float height) => centre - up * (0.5f * height);

    // Diggers (TerrainDigger, MeteorImpact): if `hit` is a crystal's capsule, where to dig to dig it out - its root in
    // the rock. The capsule's surface stands in air, so a carve at the hit point removes no rock and (correctly)
    // no crystal; a carve at the Base reaches its probes, and the RegionModified -> Dug path removes it.
    public static bool TryCrystalDigPoint(Collider hit, out Vector3 root)
    {
        root = default;
        if (!(hit is CapsuleCollider cap) || cap.GetComponentInParent<CaveCrystals>() == null) return false;
        var t = cap.transform;
        root = CapsuleRoot(t.TransformPoint(cap.center), t.up, cap.height);
        return true;
    }

    int _releases;   // Release calls (the teardown test: Shutdown must make none)

    void Release(GameObject go)
    {
        _releases++;
        if (go == null) return;
        if (_pool.Count >= maxPooledCapsules) { Kill(go); return; }
        go.SetActive(false);
        if (_poolRoot == null)
        {
            _poolRoot = new GameObject("Crystal capsule pool") { hideFlags = HideFlags.DontSave };
            _poolRoot.transform.SetParent(transform, false);
        }
        go.transform.SetParent(_poolRoot.transform, false);
        _pool.Push(go);
    }

    void ReleaseColliders(Site s)
    {
        foreach (var go in s.caps) Release(go);
        s.caps.Clear();
        Kill(s.colliderRoot);
        s.colliderRoot = null;
    }

    static int TerrainLayer()
    {
        var m = MCChunkManager.Instance;
        return m != null && m.worldConfig != null ? m.worldConfig.terrainLayer : 0;
    }

    // ---- digging ----

    // TerrainModificationSystem.RegionModified: physics edits only. `b` (the edit's padded AABB) is the broad
    // phase; Dug (the edited density at the crystal's probes) decides.
    internal void OnTerrainEdited(Bounds b, bool affectsPhysics)
    {
        if (!affectsPhysics) return;
        foreach (var s in _sites.Values)
        {
            if (!s.ready || !Overlaps(s.bounds, b)) continue;
            if (CheckDigs(s, b) > 0) Rebake(s);
        }
    }

    // The bounds-only rule (Task 5 brief; superseded by Dug for the component, fix round 1): drops the crystals
    // whose Base is in edit.Expand(1f) - 0.5 m added on each side; returns the count.
    internal static int RemoveDugOut(List<CaveCrystal> list, Bounds edit)
    {
        var e = edit;
        e.Expand(1f);
        int w = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (Inside(e, list[i].Base)) continue;
            list[w++] = list[i];
        }
        int n = list.Count - w;
        list.RemoveRange(w, n);
        return n;
    }

    // (min/max compares: Bounds.Contains is a native call)
    static bool Inside(Bounds b, Vector3 p)
    {
        Vector3 lo = b.min, hi = b.max;
        return p.x >= lo.x && p.x <= hi.x && p.y >= lo.y && p.y <= hi.y && p.z >= lo.z && p.z <= hi.z;
    }

    static bool Overlaps(Bounds a, Bounds b)
    {
        Vector3 alo = a.min, ahi = a.max, blo = b.min, bhi = b.max;
        return alo.x <= bhi.x && ahi.x >= blo.x && alo.y <= bhi.y && ahi.y >= blo.y && alo.z <= bhi.z && ahi.z >= blo.z;
    }

    static float Plan(Vector3 d) => Mathf.Sqrt(d.x * d.x + d.z * d.z);

    // ---- teardown ----

    // pool: the capsules go back to the pool (a distance drop, Init, a test); false: destroyed with the site's
    // root (Shutdown - no reparenting during OnDisable).
    void DropAll(bool pool = true)
    {
        foreach (var s in _sites.Values) DropSite(s, pool);
        _sites.Clear();
    }

    void DropSite(Site s, bool pool = true)
    {
        s.dropped = true;
        s.ready = false;
        Kill(s.mesh);
        s.mesh = null;
        if (pool && !ReferenceEquals(s.colliderRoot, null)) ReleaseColliders(s);
        else { Kill(s.colliderRoot); s.colliderRoot = null; }   // (its capsules with it)
        s.caps.Clear();
    }

    static void Kill(UnityEngine.Object o)
    {
        if (!ReferenceEquals(o, null)) DestroyNow(o);
    }

    // (separate, not inlined: a site that never made a mesh or colliders - the offline .NET runner's - reaches no
    // native call)
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void DestroyNow(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }

    // ---- test hooks ----

    // Place + bake + mesh + colliders on the calling thread (replaces a site of that node); every capsule at once.
    internal void BuildSiteNowForTest(in CaveNode n) => BuildSiteNowForTest(n, true);

    // ... allColliders false: no capsules yet (UpdateColliders / CollidersForTest builds them under the budget).
    internal void BuildSiteNowForTest(in CaveNode n, bool allColliders)
    {
        if (_sites.TryGetValue(n.cell, out var old)) DropSite(old);
        var s = NewSite(n);
        BuildSite(s);
        s.built = true;
        _sites[n.cell] = s;
        Finish(s);
        if (allColliders && colliders) { s.wantColliders = true; BuildCapsules(s, int.MaxValue); }
    }

    internal void DropAllForTest() => DropAll();

    internal void ScanForTest(Vector3 viewerPos) => Scan(viewerPos);

    // One frame's collider step with the viewer at viewerPos.
    internal void CollidersForTest(Vector3 viewerPos) => UpdateColliders(viewerPos);

    internal int PooledCapsulesForTest => _pool.Count;

    internal int ReleasesForTest => _releases;

    internal IReadOnlyList<CaveCrystal> SiteCrystalsForTest(in CaveNode n)
        => _sites.TryGetValue(n.cell, out var s) ? s.crystals : (IReadOnlyList<CaveCrystal>)Array.Empty<CaveCrystal>();

    internal IReadOnlyList<GameObject> SiteCapsulesForTest(in CaveNode n)
        => _sites.TryGetValue(n.cell, out var s) ? s.caps : (IReadOnlyList<GameObject>)Array.Empty<GameObject>();

    // OnDisable's body (edit mode does not call it): stops the worker, drops the sites.
    internal void ShutdownForTest() => Shutdown();

    // The site of node n (built or not), for the offline runner's lifecycle checks.
    internal bool TrySiteForTest(in CaveNode n, out Site s) => _sites.TryGetValue(n.cell, out s);
}
