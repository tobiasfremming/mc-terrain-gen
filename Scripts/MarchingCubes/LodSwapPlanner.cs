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
//                staged (or parked) build for it. Removes are always ready.
//                Strict: no timeout, no partial commit. A late swap shows
//                stale terrain, never a hole or a crack.
// After a commit every drawn chunk's neighbours are either in its own
// component (now in target state) or untouched by the change (same state drawn
// and targeted), so every drawn mask matches what is drawn around it.
//
// A component with no removes and no remasks touches nothing that is drawn
// and changing (start-up, a teleport, new ground at the far edge): its members
// fill in one by one as they become ready, the way terrain always streamed in.
//
// Two adds never join each other directly (fix round 1): neither is drawn, so
// no seam between them is on screen before either appears. Adds join a group
// only through a remove or a remask they touch. Without this, the whole
// start-up world and every band of new ground at the far edge was one group.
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
        public int notReady;     // CountNotReady: members still to build (job order)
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
    int[] _commitOrder = Array.Empty<int>();   // component indices, nearest first
    float[] _commitDist = Array.Empty<float>();
    Vector3Int[] _min = Array.Empty<Vector3Int>(), _max = Array.Empty<Vector3Int>();

    // Round-0 behaviour (adds joined adds), kept only so the tests can measure
    // what fix round 1 changed. Never set in the game.
    internal bool joinAddsForComparison;

    public int MemberCount => _members.Count;
    public int ComponentCount => _components.Count;
    public int PendingComponents { get; private set; }
    // Groups that swap something drawn (have a remove or a remask) and have
    // not committed. The manager holds the clipmap still while there are any.
    public int PendingStrict { get; private set; }
    public IReadOnlyList<Member> Members => _members;

    public void Clear()
    {
        Begin();
        _since.Clear();
        PendingComponents = 0;
        PendingStrict = 0;
    }

    // Starts a new change set. Build must follow the Adds.
    public void Begin()
    {
        _members.Clear();
        _memberOf.Clear();
        foreach (var c in _components) _componentPool.Push(c);
        _components.Clear();
        PendingComponents = 0;
        PendingStrict = 0;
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
        // Two adds are never joined directly (see the header).
        Array.Sort(_sortKey, _order, 0, n);
        for (int oi = 0; oi < n; oi++)
        {
            int i = _order[oi];
            bool iAdd = _members[i].kind == Kind.Add && !joinAddsForComparison;
            for (int oj = oi + 1; oj < n; oj++)
            {
                int j = _order[oj];
                if (_min[j].x > _max[i].x) break;
                if (iAdd && _members[j].kind == Kind.Add) continue;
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
                c.remaining = c.notReady = 0;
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
        PendingStrict = 0;
        foreach (var c in _components) if (!c.pureAdd) PendingStrict++;

        // Commit order: nearest group first, so a frame's commit budget goes
        // to what the viewer is closest to.
        int nc = _components.Count;
        if (_commitOrder.Length < nc)
        {
            _commitOrder = new int[Math.Max(64, 2 * nc)];
            _commitDist = new float[_commitOrder.Length];
        }
        for (int ci = 0; ci < nc; ci++) { _commitOrder[ci] = ci; _commitDist[ci] = _components[ci].minDistSq; }
        Array.Sort(_commitDist, _commitOrder, 0, nc);
    }

    // Counts, per group, the members not built for their target yet. Job order
    // uses it: the group closest to complete builds first, so one group
    // finishes instead of every group being equally half-built while the
    // viewer moves. Run after Build, before sorting the jobs.
    public void CountNotReady(Readiness ready)
    {
        foreach (var c in _components) c.notReady = 0;
        for (int i = 0; i < _members.Count; i++)
        {
            var m = _members[i];
            if (m.done || m.kind == Kind.Remove || ready(m.key, m.kind, m.targetMask)) continue;
            _components[m.component].notReady++;
        }
    }

    // PendingStrict, not counting groups with a pending member `excluded`
    // picks (the manager: chunks that keep failing to build).
    public int PendingStrictWithout(Func<ChunkKey, bool> excluded)
    {
        int n = 0;
        foreach (var c in _components)
        {
            if (c.done || c.pureAdd) continue;
            bool skip = false;
            foreach (int i in c.members)
                if (!_members[i].done && excluded(_members[i].key)) { skip = true; break; }
            if (!skip) n++;
        }
        return n;
    }

    // Is the key in a group that swaps drawn terrain (has a remove or a
    // remask)? Such a group holds stale terrain on screen until it commits.
    public bool InStrictGroup(ChunkKey key) =>
        _memberOf.TryGetValue(key, out int i) && !_components[_members[i].component].pureAdd;

    // Members of the key's group still to build (CountNotReady); int.MaxValue
    // when the key is not in the change set.
    public int ComponentNotReady(ChunkKey key) =>
        _memberOf.TryGetValue(key, out int i) ? _components[_members[i].component].notReady : int.MaxValue;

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
    //   applies  -- remasks whose staged/parked build to swap in
    // stalled gets each component that has waited longer than stallSeconds,
    // once per Build.
    // commitBudget caps the members of strict groups output in one frame:
    // whole groups only, nearest first; the first ready group always commits
    // however large, and a group that does not fit waits for the next frame.
    public void Sweep(Readiness ready, float now, float stallSeconds,
                      List<Member> releases, List<Member> reveals, List<Member> applies, List<Stall> stalled,
                      int commitBudget = int.MaxValue)
    {
        if (PendingComponents == 0) return;
        int committed = 0, spent = 0;
        for (int oi = 0; oi < _components.Count; oi++)
        {
            var c = _components[_commitOrder[oi]];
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

            if (committed > 0 && spent + c.members.Count > commitBudget) continue; // next frame
            committed++;
            spent += c.members.Count;
            foreach (int i in c.members)
            {
                var kind = _members[i].kind;
                Output(i, now, kind == Kind.Remove ? releases : kind == Kind.Remask ? applies : reveals);
            }
            c.remaining = 0;
            c.done = true;
            PendingComponents--;
            PendingStrict--;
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

    // Keep the clipmap boxes where they are although the viewer crossed a
    // boundary? While a strict group is pending, its targets must not move
    // under it, or its hidden adds start over (no progress while moving). But
    // only for maxWait seconds, and only while the viewer (in level-0 chunks,
    // relative to the drawn level-0 box min) is still `margin` inside that
    // box: the ground the player stands on always follows.
    internal static bool HoldBoxes(int pendingStrict, float waited, float maxWait,
                                   Vector3 viewerInL0Box, float margin, int extent)
    {
        if (pendingStrict == 0 || waited >= maxWait) return false;
        float lo = margin, hi = extent - margin;
        var v = viewerInL0Box;
        return v.x >= lo && v.x <= hi && v.y >= lo && v.y <= hi && v.z >= lo && v.z <= hi;
    }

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

    // A remask is ready when a build for the current mask is staged or parked
    // (or, after a give-up, the drawn mesh is recorded as current).
    internal static bool RemaskReady(bool parked, uint parkedMask, bool hasMesh, uint meshMask, uint targetMask) =>
        (parked && parkedMask == targetMask) || (hasMesh && meshMask == targetMask);
}
