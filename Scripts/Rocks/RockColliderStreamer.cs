using System;
using System.Collections.Generic;
using UnityEngine;

// One placed plant-scatter instance as PlantScatter.GetInstances reports it: the species index of the
// scatter's table, the variant, and the full transform (scale included).
public struct PlantInstanceRef
{
    public int species;
    public int variant;
    public Matrix4x4 matrix;
}

// Colliders for the big rocks. PlantScatter draws rocks as instance matrices and nothing else, so a player
// walks through them. This polls a box around the player, and every Boulder within boulderRange and Block
// within blockRange (measured to the rock's surface, centre distance minus its scale) gets a pooled convex
// MeshCollider on its LOD 2 mesh. Pebbles and Stones are never given one.
//
// Cost control:
//   * the poll runs every pollInterval (unscaled), and colliders are created at most maxNewPerFrame per
//     frame from the pending list the poll leaves behind (nearest first);
//   * the cook is paid once per (species, variant): the first time a variant is needed its mesh is baked
//     with Physics.BakeMesh (convex, default cooking options -- the same defaults TerrainCollisionStreamer's
//     chunks use, which never set cookingOptions), and every later collider on that variant finds PhysX's
//     cache warm;
//   * colliders are pooled GameObjects: leaving range deactivates one, entering range reuses one. After
//     warm-up the poll allocates nothing.
//
// Species are told apart by their prototype set: a species is a Boulder/Block when its PlantSpecies.prototypes
// is a RockPrototypeSet with that sizeClass. Nothing was added to PlantSpecies.
//
// Keep this component's transform at unit scale: the colliders are its children.
public class RockColliderStreamer : MonoBehaviour
{
    public PlantScatter scatter;
    [Tooltip("Whose surroundings get colliders. Null: the main camera, else this transform.")]
    public Transform target;

    [Tooltip("Seconds (unscaled) between polls of the rocks around the target.")]
    public float pollInterval = 0.25f;
    [Tooltip("Half-extent of the query box around the target, metres. Kept above blockRange plus a typical block radius so a block whose centre is out of range but whose flank is not is still found.")]
    public float queryHalfExtent = 70f;
    [Tooltip("Boulders get a collider within this distance of their surface.")]
    public float boulderRange = 40f;
    [Tooltip("Blocks get a collider within this distance of their surface.")]
    public float blockRange = 60f;
    [Tooltip("New colliders per frame. Each costs a PhysX hull cook the first time its (species, variant) is seen.")]
    public int maxNewPerFrame = 8;

    // How a species is identified and meshed. Defaults come from the scatter; tests replace them.
    public Action<Bounds, List<PlantInstanceRef>> instanceSource;
    public Func<int, PlantPrototypeSet> prototypeLookup;

    struct Key : IEquatable<Key>
    {
        public int species, variant;
        public Vector3 pos;
        public bool Equals(Key o) => species == o.species && variant == o.variant && pos == o.pos;
        public override bool Equals(object obj) => obj is Key k && Equals(k);
        public override int GetHashCode()
        {
            unchecked
            {
                int h = species * 73856093 ^ variant * 19349663;
                h ^= pos.x.GetHashCode() * 83492791;
                h ^= pos.y.GetHashCode() * 2654435;
                h ^= pos.z.GetHashCode() * 40503;
                return h;
            }
        }
    }

    struct Pending { public Key key; public Matrix4x4 matrix; public float dist; }

    sealed class Slot
    {
        public GameObject go;
        public MeshCollider collider;
        public Key key;
    }

    readonly List<PlantInstanceRef> _found = new List<PlantInstanceRef>(256);
    readonly List<Pending> _pending = new List<Pending>(64);
    readonly HashSet<Key> _wanted = new HashSet<Key>();
    readonly Dictionary<Key, Slot> _active = new Dictionary<Key, Slot>();
    readonly List<Key> _release = new List<Key>(32);
    readonly Stack<Slot> _free = new Stack<Slot>();
    readonly HashSet<long> _baked = new HashSet<long>();
    int _created;
    float _nextPoll;
    Camera _cam;
    int _layer;

    // Colliders in use now / ever created / variants cooked so far (test and debug read-outs).
    public int ActiveCount => _active.Count;
    public int CreatedCount => _created;
    public int PendingCount => _pending.Count;
    public int BakedVariants => _baked.Count;

    void OnDisable()
    {
        foreach (var kv in _active) Release(kv.Value);
        _active.Clear();
        _pending.Clear();
    }

    void Update()
    {
        float now = Time.unscaledTime;
        if (now >= _nextPoll)
        {
            _nextPoll = now + Mathf.Max(0.02f, pollInterval);
            Transform t = ResolveTarget();
            if (t != null) Poll(t.position);
        }
        ProcessPending();
    }

    Transform ResolveTarget()
    {
        if (target != null) return target;
        if (_cam == null) _cam = Camera.main;
        return _cam != null ? _cam.transform : transform;
    }

    PlantScatter ResolveScatter()
    {
        if (scatter == null) scatter = FindFirstObjectByType<PlantScatter>();
        return scatter;
    }

    // Refreshes which rocks want a collider around `centre`: releases the ones that left range back to the
    // pool and leaves the ones that entered in the pending list, nearest first. Creates nothing.
    public void Poll(Vector3 centre)
    {
        _found.Clear();
        _pending.Clear();
        _wanted.Clear();

        var box = new Bounds(centre, Vector3.one * (queryHalfExtent * 2f));
        if (instanceSource != null) instanceSource(box, _found);
        else
        {
            PlantScatter s = ResolveScatter();
            if (s != null) s.GetInstances(box, _found, true);
        }

        for (int i = 0; i < _found.Count; i++)
        {
            PlantInstanceRef r = _found[i];
            RockPrototypeSet set = LookupSet(r.species);
            if (set == null) continue;
            float range = set.sizeClass == RockSizeClass.Block ? blockRange
                        : set.sizeClass == RockSizeClass.Boulder ? boulderRange : 0f;
            if (range <= 0f) continue;

            Vector3 p = r.matrix.GetColumn(3);
            float radius = r.matrix.GetColumn(1).magnitude; // unit-radius rock: its scale is its radius
            float d = Vector3.Distance(p, centre) - radius;
            if (d > range) continue;

            var key = new Key { species = r.species, variant = r.variant, pos = p };
            _wanted.Add(key);
            if (!_active.ContainsKey(key)) _pending.Add(new Pending { key = key, matrix = r.matrix, dist = d });
        }

        _release.Clear();
        foreach (var kv in _active)
            if (!_wanted.Contains(kv.Key)) _release.Add(kv.Key);
        for (int i = 0; i < _release.Count; i++)
        {
            Release(_active[_release[i]]);
            _active.Remove(_release[i]);
        }

        // Nearest first, so a burst of arrivals protects the player before the horizon.
        _pending.Sort((a, b) => a.dist.CompareTo(b.dist));
    }

    // Creates colliders for pending rocks, at most maxNewPerFrame. Returns how many were created.
    public int ProcessPending()
    {
        int made = 0, budget = Mathf.Max(1, maxNewPerFrame);
        int i = 0;
        for (; i < _pending.Count && made < budget; i++)
        {
            Pending p = _pending[i];
            if (_active.ContainsKey(p.key)) continue;
            if (Place(p)) made++;
        }
        if (i > 0) _pending.RemoveRange(0, i);
        return made;
    }

    bool Place(Pending p)
    {
        RockPrototypeSet set = LookupSet(p.key.species);
        if (set == null) return false;
        PlantVariant pv = set.Variant(p.key.variant);
        Mesh mesh = pv != null ? pv.Lod(2) : null;
        if (mesh == null) return false;

        // The cook, once per variant: later colliders on this mesh hit PhysX's cache.
        long bakeKey = ((long)p.key.species << 32) | (uint)p.key.variant;
        if (_baked.Add(bakeKey)) Physics.BakeMesh(mesh.GetInstanceID(), true);

        Slot slot = _free.Count > 0 ? _free.Pop() : NewSlot();
        slot.key = p.key;
        Transform t = slot.go.transform;
        Matrix4x4 m = p.matrix;
        t.SetPositionAndRotation(m.GetColumn(3), m.rotation);
        t.localScale = m.lossyScale;
        if (slot.collider.sharedMesh != mesh) slot.collider.sharedMesh = mesh;
        slot.go.layer = _layer;
        slot.go.SetActive(true);
        _active[p.key] = slot;
        return true;
    }

    Slot NewSlot()
    {
        var go = new GameObject("RockCollider") { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        var col = go.AddComponent<MeshCollider>();
        col.convex = true;
        _created++;
        return new Slot { go = go, collider = col };
    }

    void Release(Slot s)
    {
        s.go.SetActive(false);
        _free.Push(s);
    }

    RockPrototypeSet LookupSet(int species)
    {
        PlantPrototypeSet set = prototypeLookup != null ? prototypeLookup(species)
            : (scatter != null ? scatter.PrototypesOf(species) : null);
        return set as RockPrototypeSet;
    }

    void Start()
    {
        var m = FindFirstObjectByType<MCChunkManager>();
        if (m != null && m.worldConfig != null) _layer = m.worldConfig.terrainLayer;
    }
}
