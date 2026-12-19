using System;
using System.Collections.Generic;
using UnityEngine;
using ChunkKey = MCChunkManager.ChunkKey;

// Decides WHEN clipmap changes may appear on screen. Pure bookkeeping: no
// Unity objects, no meshes. MCChunkManager feeds it the change set after every
// box move and executes what Sweep returns.
//
// Why it exists (docs/perf-research/2026-12-19-vertex-pulling-lod-seams.md):
// a chunk's transition faces and secondary offset are built for the TARGET
// clipmap, but what is drawn around it follows the swap. Releasing retiring
// chunks one at a time drew mixes of old and new meshes whose transition
// faces did not agree -- the cracks seen only while the LOD level changes.
//
// The rule here: what is drawn only ever moves between CONSISTENT
// configurations.
//   change set = adds    (desired keys not drawn yet)
//              + removes (retiring chunks still drawn)
//              + remasks (drawn desired chunks whose mesh was built for a
//                         different transition mask than ComputeNeeds now)
//   components = the change set grouped by TOUCHING volumes -- faces, edges
//                and corners, because the 26-bit mask has edge and corner
//                bits (band-limit patch).
//   commit     = a component swaps in one frame once every add has a hidden
//                mesh built for the current mask and every remask has a
//                parked build for it. Removes are always ready. Strict: no
//                timeout, no partial commit. A late swap shows stale terrain,
//                never a hole or a crack.
// After a commit every drawn chunk's neighbours are either in its own
// component (now in target state) or untouched by the change (same state drawn
// and targeted), so every drawn mask matches what is drawn around it.
//
// A component with no removes and no remasks touches nothing that is drawn
// and changing (start-up, a teleport, new ground at the far edge): its members
// fill in one by one as they become ready, the way terrain always streamed in.
//
// Membership only changes when the manager rebuilds the change set (box
// moves) or a component commits, so Build runs per box move, not per frame.
internal sealed class LodSwapPlanner
{
    internal enum Kind : byte { Add, Remove, Remask }

    internal struct Member
    {
        public ChunkKey key;
        public Kind kind;
        public uint targetMask;  // ComputeNeeds when the change set was built; unused for Remove
        public int component;
        public bool done;        // output by Sweep (committed, or filled in)
        public float waited;     // seconds from entering the change set to the output
    }

    internal struct Stall
    {
        public int members, notReady;
        public float waited;
        public ChunkKey example; // one member that is not ready
    }

    internal delegate bool Readiness(ChunkKey key, Kind kind, uint targetMask);

    sealed class Component
    {
        public readonly List<int> members = new();
        public bool pureAdd, done, warned;
        public int remaining;    // pure-add: members not filled in yet
        public float minDistSq, since;
    }

    // Components within this many level-0 chunks of the viewer build first
    // (the old prioDist = 1.5 * ChunkWorldSize).
    internal const float PriorityDistance = 1.5f;

    readonly List<Member> _members = new();
    readonly List<Component> _components = new();
    readonly Stack<Component> _componentPool = new();
    readonly Dictionary<ChunkKey, int> _memberOf = new();
    readonly Dictionary<ChunkKey, float> _since = new(); // when each key entered the change set; survives rebuilds while it stays in
    readonly List<ChunkKey> _sinceScratch = new();
    int[] _parent = Array.Empty<int>();
    int[] _order = Array.Empty<int>();
    int[] _sortKey = Array.Empty<int>();
    Vector3Int[] _min = Array.Empty<Vector3Int>(), _max = Array.Empty<Vector3Int>();

    public int MemberCount => _members.Count;
    public int ComponentCount => _components.Count;
    public int PendingComponents { get; private set; }
    public IReadOnlyList<Member> Members => _members;

    public void Clear()
    {
        Begin();
        _since.Clear();
        PendingComponents = 0;
    }

    // Starts a new change set. Build must follow the Adds.
    public void Begin()
    {
        _members.Clear();
        _memberOf.Clear();
        foreach (var c in _components) _componentPool.Push(c);
        _components.Clear();
        PendingComponents = 0;
    }

    public void Add(ChunkKey key, Kind kind, uint targetMask)
    {
        if (_memberOf.ContainsKey(key)) return; // a key is in the change set at most once
        _memberOf[key] = _members.Count;
        _members.Add(new Member { key = key, kind = kind, targetMask = targetMask, component = -1 });
    }

    // Level-0 chunk units, closed box: [coord * 2^level, (coord + 1) * 2^level].
    internal static void Volume(ChunkKey key, out Vector3Int min, out Vector3Int max)
    {
        int s = 1 << key.level;
        min = key.coord * s;
        max = min + new Vector3Int(s, s, s);
    }

    // Closed boxes meet: overlap, or share a face, an edge or only a corner.
    internal static bool Touches(ChunkKey a, ChunkKey b)
    {
        Volume(a, out var amin, out var amax);
        Volume(b, out var bmin, out var bmax);
        return Touches(amin, amax, bmin, bmax);
    }

    static bool Touches(Vector3Int amin, Vector3Int amax, Vector3Int bmin, Vector3Int bmax) =>
        amin.x <= bmax.x && bmin.x <= amax.x &&
        amin.y <= bmax.y && bmin.y <= amax.y &&
        amin.z <= bmax.z && bmin.z <= amax.z;

    // Groups the change set and stamps each member's time of entry.
    // viewerL0 = viewer position / level-0 chunk size.
    public void Build(Vector3 viewerL0, float now)
    {
        int n = _members.Count;

        // Keys that left the change set uncommitted restart their clock.
        _sinceScratch.Clear();
        foreach (var kv in _since) if (!_memberOf.ContainsKey(kv.Key)) _sinceScratch.Add(kv.Key);
        foreach (var k in _sinceScratch) _since.Remove(k);
        for (int i = 0; i < n; i++)
            if (!_since.ContainsKey(_members[i].key)) _since[_members[i].key] = now;

        if (_parent.Length < n)
        {
            int cap = Math.Max(64, 2 * n); // managed only (no Mathf natives): the offline harness runs this
            _parent = new int[cap];
            _order = new int[cap];
            _sortKey = new int[cap];
            _min = new Vector3Int[cap];
            _max = new Vector3Int[cap];
        }
        for (int i = 0; i < n; i++)
        {
            _parent[i] = i;
            _order[i] = i;
            Volume(_members[i].key, out _min[i], out _max[i]);
            _sortKey[i] = _min[i].x;
        }

        // Sort and sweep on x: only boxes whose x ranges meet are tested.
        Array.Sort(_sortKey, _order, 0, n);
        for (int oi = 0; oi < n; oi++)
        {
            int i = _order[oi];
            for (int oj = oi + 1; oj < n; oj++)
            {
                int j = _order[oj];
                if (_min[j].x > _max[i].x) break;
                if (Touches(_min[i], _max[i], _min[j], _max[j])) Union(i, j);
            }
        }

        // One component per root, in first-member order.
        for (int i = 0; i < n; i++) _sortKey[i] = -1; // reused: root -> component index
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            int ci = _sortKey[r];
            Component c;
            if (ci < 0)
            {
                ci = _sortKey[r] = _components.Count;
                c = _componentPool.Count > 0 ? _componentPool.Pop() : new Component();
                c.members.Clear();
                c.pureAdd = true;
                c.done = c.warned = false;
                c.remaining = 0;
                c.minDistSq = float.MaxValue;
                c.since = float.MaxValue;
                _components.Add(c);
            }
            else c = _components[ci];

            var m = _members[i];
            m.component = ci;
            _members[i] = m;
            c.members.Add(i);
            c.remaining++;
            if (m.kind != Kind.Add) c.pureAdd = false;
            c.since = Mathf.Min(c.since, _since[m.key]);

            Vector3 lo = _min[i], hi = _max[i];
            Vector3 closest = Vector3.Max(lo, Vector3.Min(viewerL0, hi));
            c.minDistSq = Mathf.Min(c.minDistSq, (closest - viewerL0).sqrMagnitude);
        }
        PendingComponents = _components.Count;
    }

    int Find(int a)
    {
        while (_parent[a] != a)
        {
            _parent[a] = _parent[_parent[a]];
            a = _parent[a];
        }
        return a;
    }

    void Union(int a, int b)
    {
        int ra = Find(a), rb = Find(b);
        if (ra != rb) _parent[ra] = rb;
    }

    public bool IsMember(ChunkKey key) => _memberOf.ContainsKey(key);

    public bool TryGetMember(ChunkKey key, out Member m)
    {
        if (_memberOf.TryGetValue(key, out int i)) { m = _members[i]; return true; }
        m = default;
        return false;
    }

    // Distance (level-0 chunks, squared) from the viewer to the nearest member
    // of the key's component; +inf when the key is not in the change set.
    public float ComponentDistSq(ChunkKey key) =>
        _memberOf.TryGetValue(key, out int i) ? _components[_members[i].component].minDistSq : float.PositiveInfinity;

    // Adds and remasks of components near the viewer jump the job queue.
    public bool IsPriority(ChunkKey key)
    {
        if (!_memberOf.TryGetValue(key, out int i)) return false;
        var m = _members[i];
        if (m.kind == Kind.Remove || m.done) return false;
        return _components[m.component].minDistSq <= PriorityDistance * PriorityDistance;
    }

    // One pass per frame. Appends what to do, all in THIS frame:
    //   releases -- removes to release (drop the retiring chunk)
    //   reveals  -- adds to show (their hidden mesh is current)
    //   applies  -- remasks whose parked build to apply
    // stalled gets each component that has waited longer than stallSeconds,
    // once per Build.
    public void Sweep(Readiness ready, float now, float stallSeconds,
                      List<Member> releases, List<Member> reveals, List<Member> applies, List<Stall> stalled)
    {
        if (PendingComponents == 0) return;
        for (int ci = 0; ci < _components.Count; ci++)
        {
            var c = _components[ci];
            if (c.done) continue;

            if (c.pureAdd)
            {
                foreach (int i in c.members)
                {
                    var m = _members[i];
                    if (m.done || !ready(m.key, m.kind, m.targetMask)) continue;
                    Output(i, now, reveals);
                    c.remaining--;
                }
                if (c.remaining == 0) { c.done = true; PendingComponents--; }
                continue;
            }

            bool report = !c.warned && stalled != null && now - c.since > stallSeconds;
            int notReady = 0;
            ChunkKey example = default;
            foreach (int i in c.members)
            {
                var m = _members[i];
                if (m.kind == Kind.Remove || ready(m.key, m.kind, m.targetMask)) continue;
                if (notReady++ == 0) example = m.key;
                if (!report) break; // nothing to report: the first miss decides
            }
            if (notReady > 0)
            {
                if (report)
                {
                    c.warned = true;
                    stalled.Add(new Stall { members = c.members.Count, notReady = notReady, waited = now - c.since, example = example });
                }
                continue;
            }

            foreach (int i in c.members)
            {
                var kind = _members[i].kind;
                Output(i, now, kind == Kind.Remove ? releases : kind == Kind.Remask ? applies : reveals);
            }
            c.remaining = 0;
            c.done = true;
            PendingComponents--;
        }
    }

    void Output(int i, float now, List<Member> into)
    {
        var m = _members[i];
        m.done = true;
        m.waited = _since.TryGetValue(m.key, out float s) ? now - s : 0f;
        _since.Remove(m.key);
        _members[i] = m;
        into?.Add(m);
    }

    // ---- the per-key rules, shared by MCChunkManager and its tests ----------

    // Park a finished build instead of applying it? Exactly when its chunk is
    // drawn and the build changes the mask the drawn mesh was built for: the
    // new mesh is offset for a configuration that is not on screen yet. Every
    // remask is held this way, so every remask can be applied in its commit.
    // A build with an unchanged mask (terrain edit) applies at once.
    internal static bool MustHold(bool visible, bool hasMesh, uint meshMask, uint buildMask) =>
        visible && (!hasMesh || meshMask != buildMask);

    // An add is ready when its chunk exists, is hidden, and its mesh was built
    // for the current mask -- not merely built at some point.
    internal static bool AddReady(bool exists, bool visible, bool hasMesh, uint meshMask, uint targetMask) =>
        exists && !visible && hasMesh && meshMask == targetMask;

    // A remask is ready when a build for the current mask is parked (or, after
    // a give-up, the drawn mesh is recorded as current).
    internal static bool RemaskReady(bool parked, uint parkedMask, bool hasMesh, uint meshMask, uint targetMask) =>
        (parked && parkedMask == targetMask) || (hasMesh && meshMask == targetMask);
}
