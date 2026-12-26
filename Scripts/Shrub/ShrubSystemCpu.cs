using System;
using System.Collections.Generic;
using UnityEngine;

// The CPU half of ShrubSystem (shrub GPU system plan, Task 5): pure, no GPU and no Unity natives, so EditMode tests and
// the offline harness can run it.
//   Pack             concatenates every variant's build (segments, depth ranges, volumes, leaves, tubes) into the shared
//                    buffers' layout; ids inside each variant stay local (the shaders add the variant's first*)
//   InstanceBounds   the box an instance's every wind pose stays inside: the rest AABB (bark, volumes, each leaf's reach
//                    grown x 1.7 as the thinned far leaves are) transformed, grown by WindReach(top x scale) on every side
//                    (ShrubRenderer's assumption: composed bends carry a tip at most 0.35 H + 0.5 m)
//   AssignWindSlots  which instances get one of the pool's wind states: keep while in range, ramp out past range and free
//                    ReleaseSeconds later, free slots go to the nearest unslotted instances, a new slot's age starts at 0
//                    (WindRamp fades the wind in; SlotRamp also fades it out)
public static class ShrubSystemCpu
{
    // Budgets of the packed ids (ShrubLeaf.volumeRank: 16-bit volume; ShrubTube: 16-bit segment ids; ShrubLeaf.segmentT
    // 20-bit segment): a variant over them would silently alias ids.
    public const int MaxSegmentsPerVariant = 65535, MaxVolumesPerVariant = 65535;
    // Thinned far leaves grow up to this (CSLeafCull's min(rsqrt(keep), 1.7)); the rest AABB holds them grown.
    public const float LeafGrowMax = 1.7f, LeafPad = 0.02f;
    public const int StrideAlign = 64;

    public struct Packed
    {
        public ShrubVariant[] variants;
        public ShrubSegment[] segments;
        public int[] depthStart;
        public ShrubLeafVolume[] volumes;
        public ShrubLeaf[] leaves;
        public ShrubTube[] tubes;
        // Berries and flowers (bramble plan 2026-12-22 Task 3): the parts concatenated per variant, and a copy of the
        // variant table whose firstLeaf / leafCount are each variant's firstPart / partCount (everything else equal), so
        // ShrubSystem.compute's CSLeafCull culls parts unchanged with these bound as its _Variants / _Leaves (and the
        // part shader reads the same). Empty / unused when no variant has parts (the hazel).
        public ShrubPart[] parts;
        public ShrubVariant[] partVariants;
        // Volume cores (shrub shell-core plan 2026-12-22): the core records concatenated per variant, a variant table whose
        // firstLeaf / leafCount are the cores' (bound as _Variants for the core cull and draw, as the parts'), and the
        // binding words in the same order (core c of the packed array: coreBind[c x ShrubCore.Vertices ..]). Empty when no
        // variant was built with a shell.
        public ShrubLeaf[] cores;
        public ShrubVariant[] coreVariants;
        public uint[] coreBind;
        public uint[] coreShape; public bool blobs;   // leaf blobs (ShrubBlobs)
        public int maxCores;
        // Clump cards (GPU trees plan Task 7b): the card records concatenated per variant and a variant table whose
        // firstLeaf / leafCount are the cards' and whose rest box is the variant's crown (ShrubData.Crown: the card
        // shader's crown normal; the card cull's shadow sweep reads its top, the crown's). Empty when no variant has cards.
        public ShrubLeaf[] cards;
        public ShrubVariant[] cardVariants;
        public int maxCards;
        // per wind slot: segment / volume state entries (>= every variant's count, multiples of 64)
        public int segStride, volStride;
        public int maxLeaves, maxTubes, maxParts;
    }

    static int Len<T>(T[] a) => a != null ? a.Length : 0;
    static int AlignUp(int n, int a) => Math.Max(a, (n + a - 1) / a * a);

    public static Packed Pack(IReadOnlyList<ShrubData> variants)
    {
        if (variants == null) throw new ArgumentNullException(nameof(variants));
        int ns = 0, nd = 0, nv = 0, nl = 0, nt = 0, np = 0, maxSeg = 0, maxVol = 0, maxLeaf = 0, maxTube = 0, maxPart = 0;
        int nc = 0, maxCore = 0, nk = 0, maxCard = 0;
        for (int k = 0; k < variants.Count; k++)
        {
            var d = variants[k] ?? throw new ArgumentException("variant " + k + " is null");
            int s = Len(d.Segments), v = Len(d.Volumes);
            if (s > MaxSegmentsPerVariant) throw new ArgumentException($"variant {k}: {s} segments > {MaxSegmentsPerVariant} (16-bit tube / leaf segment ids)");
            if (v > MaxVolumesPerVariant) throw new ArgumentException($"variant {k}: {v} volumes > {MaxVolumesPerVariant} (16-bit leaf volume ids)");
            ns += s; nd += d.DepthStart != null ? d.DepthStart.Length : 2; nv += v; nl += Len(d.Leaves); nt += Len(d.Tubes);
            maxSeg = Math.Max(maxSeg, s); maxVol = Math.Max(maxVol, v); maxLeaf = Math.Max(maxLeaf, Len(d.Leaves));
            maxTube = Math.Max(maxTube, Len(d.Tubes));
            np += Len(d.Parts); maxPart = Math.Max(maxPart, Len(d.Parts));
            nc += Len(d.Cores); maxCore = Math.Max(maxCore, Len(d.Cores));
            nk += Len(d.Cards); maxCard = Math.Max(maxCard, Len(d.Cards));
            if (Len(d.CoreBind) != Len(d.Cores) * ShrubCore.Vertices) throw new ArgumentException($"variant {k}: {Len(d.CoreBind)} core binding words for {Len(d.Cores)} cores");
        }
        var p = new Packed
        {
            variants = new ShrubVariant[variants.Count],
            segments = new ShrubSegment[ns],
            depthStart = new int[nd],
            volumes = new ShrubLeafVolume[nv],
            leaves = new ShrubLeaf[nl],
            tubes = new ShrubTube[nt],
            segStride = AlignUp(maxSeg, StrideAlign),
            volStride = AlignUp(maxVol, StrideAlign),
            maxLeaves = maxLeaf,
            maxTubes = maxTube,
            parts = new ShrubPart[np],
            partVariants = new ShrubVariant[variants.Count],
            maxParts = maxPart,
            cores = new ShrubLeaf[nc],
            coreVariants = new ShrubVariant[variants.Count],
            coreBind = new uint[nc * ShrubCore.Vertices],
            coreShape = new uint[2 * nc * ShrubCore.Vertices],
            maxCores = maxCore,
            cards = new ShrubLeaf[nk],
            cardVariants = new ShrubVariant[variants.Count],
            maxCards = maxCard,
        };
        int os = 0, od = 0, ov = 0, ol = 0, ot = 0, op = 0, oc = 0, ok = 0;
        for (int k = 0; k < variants.Count; k++)
        {
            var d = variants[k];
            int s = Len(d.Segments), v = Len(d.Volumes), l = Len(d.Leaves), t = Len(d.Tubes);
            int[] ds = d.DepthStart ?? new[] { 0, s };
            if (s > 0) Array.Copy(d.Segments, 0, p.segments, os, s);
            Array.Copy(ds, 0, p.depthStart, od, ds.Length);
            if (v > 0) Array.Copy(d.Volumes, 0, p.volumes, ov, v);
            if (l > 0) Array.Copy(d.Leaves, 0, p.leaves, ol, l);
            if (t > 0) Array.Copy(d.Tubes, 0, p.tubes, ot, t);   // segment ids stay variant-local
            int pc = Len(d.Parts);
            if (pc > 0) Array.Copy(d.Parts, 0, p.parts, op, pc);
            RestBounds(d, out Vector3 c, out Vector3 e);
            p.variants[k] = new ShrubVariant
            {
                firstSegment = os, segmentCount = s,
                firstDepth = od, depthCount = ds.Length,
                firstVolume = ov, volumeCount = v,
                firstLeaf = ol, leafCount = l,
                firstTube = ot, tubeCount = t,
                restCentre = c, restExtents = e,
            };
            var pv = p.variants[k];
            pv.firstLeaf = op; pv.leafCount = pc;
            p.partVariants[k] = pv;
            int cc = Len(d.Cores);
            if (cc > 0)
            {
                Array.Copy(d.Cores, 0, p.cores, oc, cc);
                Array.Copy(d.CoreBind, 0, p.coreBind, oc * ShrubCore.Vertices, cc * ShrubCore.Vertices);   // segment ids stay variant-local
                if (d.Blobs) { p.blobs = true; Array.Copy(d.CoreShape, 0, p.coreShape, 2 * oc * ShrubCore.Vertices, d.CoreShape.Length); }
            }
            var cv = p.variants[k];
            cv.firstLeaf = oc; cv.leafCount = cc;
            p.coreVariants[k] = cv;
            int kc = Len(d.Cards);
            if (kc > 0) Array.Copy(d.Cards, 0, p.cards, ok, kc);
            var kv = p.variants[k];
            kv.firstLeaf = ok; kv.leafCount = kc;
            if (kc > 0) { kv.restCentre = d.Crown.center; kv.restExtents = d.Crown.extents; }
            p.cardVariants[k] = kv;
            os += s; od += ds.Length; ov += v; ol += l; ot += t; op += pc; oc += cc; ok += kc;
        }
        return p;
    }

    // The rest AABB of everything a variant draws (object space): ShrubData.Bounds (bark + volumes), every segment's line
    // with its radius, every leaf's sphere (petiole + blade) x the far-leaf grow + pad around its petiole base, every
    // berry / flower's (stalk + reach) likewise around its stalk base.
    public static void RestBounds(ShrubData d, out Vector3 centre, out Vector3 extents)
    {
        bool any = false;
        Vector3 mn = Vector3.zero, mx = Vector3.zero;
        void Add(Vector3 c, float r)
        {
            var lo = c - new Vector3(r, r, r);
            var hi = c + new Vector3(r, r, r);
            if (!any) { mn = lo; mx = hi; any = true; return; }
            mn = Vector3.Min(mn, lo); mx = Vector3.Max(mx, hi);
        }
        float pad = Math.Max(0f, d.BarkPad);   // Task 7i: the shader's bark displacement pushes bark out by up to this
        if (d.Bounds.size != Vector3.zero) { Add(d.Bounds.min, pad); Add(d.Bounds.max, pad); }
        if (d.Segments != null)
            foreach (var s in d.Segments)
            {
                float r = Math.Max(s.axisRadius0.w, s.sideRadius1.w) + pad;
                Add(s.Pivot, r);
                Add(s.End, r);
            }
        if (d.Volumes != null)
            foreach (var v in d.Volumes) Add(v.Centre, v.centreRadius.w);
        if (d.Leaves != null && d.Segments != null)
            foreach (var l in d.Leaves)
            {
                int si = l.Segment;
                if (si < 0 || si >= d.Segments.Length) continue;
                Add(d.Segments[si].PointAt(l.T), (l.PetioleLength + l.BladeLength) * LeafGrowMax + LeafPad);
            }
        // berries and flowers: the same sphere as the leaves' (CSLeafCull reads a part as a leaf: stalk + reach)
        if (d.Parts != null && d.Segments != null)
            foreach (var pt in d.Parts)
            {
                int si = pt.Segment;
                if (si < 0 || si >= d.Segments.Length) continue;
                Add(d.Segments[si].PointAt(pt.T), (pt.StalkLength + pt.Reach) * LeafGrowMax + LeafPad);
            }
        // volume cores: CSLeafCull's sphere around the attach point (reach, x the far-leaf grow like a leaf's)
        if (d.Cores != null && d.Segments != null && !d.Blobs)      // (a blob is no wider than its leaves)
            foreach (var c in d.Cores)
            {
                int si = c.Segment;
                if (si < 0 || si >= d.Segments.Length) continue;
                Add(d.Segments[si].PointAt(c.T), (c.PetioleLength + c.BladeLength) * LeafGrowMax + LeafPad);
            }
        // clump cards (Task 7b): the card itself (half-diagonal + bend, x the grow about its centre) around its rest centre
        if (d.Cards != null && d.Segments != null && d.Volumes != null)
            foreach (var c in d.Cards)
            {
                int si = c.Segment, vi = c.Volume;
                if (si < 0 || si >= d.Segments.Length || vi < 0 || vi >= d.Volumes.Length) continue;
                Vector3 ctr = d.Volumes[vi].AttachPoint + c.localPos;
                float half = Math.Max(0f, c.BladeLength - (ctr - d.Segments[si].PointAt(c.T)).magnitude);
                Add(ctr, (half + c.PetioleLength) * LeafGrowMax + LeafPad);
            }
        centre = 0.5f * (mn + mx);
        extents = 0.5f * (mx - mn);
    }

    // ---- occlusion cells: the plant as up to Cells boxes round what is really there (trunk, limbs, leaves), each riding on one
    // of its segments. CSInstanceCull tests them one by one: the one box of the whole plant, padded for the hardest wind, always
    // reaches past its neighbours into the open sky. Two float4 a cell: centre, segment (-1: no more); half extents, 0
    public const int Cells = 32;
    public static void PackCells(ShrubData d, Vector4[] to, int at)
    {
        for (int i = 0; i < Cells; i++) { to[at + 2 * i] = new Vector4(0f, 0f, 0f, -1f); to[at + 2 * i + 1] = Vector4.zero; }
        if (d == null || d.Segments == null || d.Segments.Length == 0) return;
        var S = d.Segments; float pad = Math.Max(0f, d.BarkPad), step = Math.Max(0.1f, d.Height / 12f); var it = new List<(Vector3 c, float r, int s)>();
        bool Ok(int si) => si >= 0 && si < S.Length;
        for (int i = 0; i < S.Length; i++)
        {
            float r = Math.Max(S[i].axisRadius0.w, S[i].sideRadius1.w) + pad; Vector3 a = S[i].Pivot, b = S[i].End; int n = Math.Max(1, (int)Math.Ceiling((b - a).magnitude / step));
            for (int k = 0; k <= n; k++) it.Add((Vector3.Lerp(a, b, k / (float)n), r, i));
        }
        if (d.Leaves != null) foreach (var l in d.Leaves) if (Ok(l.Segment)) it.Add((S[l.Segment].PointAt(l.T), (l.PetioleLength + l.BladeLength) * LeafGrowMax + LeafPad, l.Segment));
        if (d.LeafOffsets && d.Leaves != null && d.Volumes != null) foreach (var l in d.Leaves) if (Ok(l.Segment) && Ok2(l.Volume)) it.Add((d.Volumes[l.Volume].AttachPoint + l.localPos, l.BladeLength * LeafGrowMax + LeafPad, l.Segment));
        bool Ok2(int vi) => vi >= 0 && vi < d.Volumes.Length;
        if (d.Parts != null) foreach (var p in d.Parts) if (Ok(p.Segment)) it.Add((S[p.Segment].PointAt(p.T), (p.StalkLength + p.Reach) * LeafGrowMax + LeafPad, p.Segment));
        if (d.Cores != null && !d.Blobs) foreach (var c in d.Cores) if (Ok(c.Segment)) it.Add((S[c.Segment].PointAt(c.T), (c.PetioleLength + c.BladeLength) * LeafGrowMax + LeafPad, c.Segment));
        if (d.Cards != null && d.Volumes != null) foreach (var c in d.Cards) if (Ok(c.Segment) && Ok2(c.Volume))
        {
            Vector3 q = d.Volumes[c.Volume].AttachPoint + c.localPos; it.Add((q, (Math.Max(0f, c.BladeLength - (q - S[c.Segment].PointAt(c.T)).magnitude) + c.PetioleLength) * LeafGrowMax + LeafPad, c.Segment));
        }
        Vector3 lo = it[0].c, hi = lo; foreach (var q in it) { lo = Vector3.Min(lo, q.c); hi = Vector3.Max(hi, q.c); }
        Vector3 size = hi - lo + 0.01f * Vector3.one; float edge = (float)Math.Pow(size.x * size.y * size.z / Cells, 1.0 / 3.0); var of = new Dictionary<int, int>(); int K(float v, float o) => Math.Min(999, (int)((v - o) / edge));
        for (; ; edge *= 1.08f)      // as fine as fits
        {
            of.Clear(); foreach (var q in it) { int key = K(q.c.x, lo.x) + 1000 * (K(q.c.y, lo.y) + 1000 * K(q.c.z, lo.z)); if (!of.ContainsKey(key)) { of[key] = of.Count; if (of.Count > Cells) break; } }
            if (of.Count <= Cells) break;
        }
        var mn = new Vector3[of.Count]; var mx = new Vector3[of.Count]; var on = new int[of.Count]; for (int i = 0; i < on.Length; i++) { mn[i] = 1e9f * Vector3.one; mx[i] = -1e9f * Vector3.one; on[i] = -1; }
        foreach (var q in it)
        {
            int c = of[K(q.c.x, lo.x) + 1000 * (K(q.c.y, lo.y) + 1000 * K(q.c.z, lo.z))]; mn[c] = Vector3.Min(mn[c], q.c - q.r * Vector3.one); mx[c] = Vector3.Max(mx[c], q.c + q.r * Vector3.one);
            if (on[c] < 0 || S[q.s].axisRadius0.w > S[on[c]].axisRadius0.w) on[c] = q.s;      // rides on the thickest wood in it
        }
        for (int i = 0; i < on.Length; i++) { Vector3 c = 0.5f * (mn[i] + mx[i]), e = 0.5f * (mx[i] - mn[i]); to[at + 2 * i] = new Vector4(c.x, c.y, c.z, on[i]); to[at + 2 * i + 1] = new Vector4(e.x, e.y, e.z, 0f); }
    }

    public static float WindReach(float height) => 0.35f * height + 0.5f;

    // The rest AABB x (pos, rot, scale), grown by the wind reach of the scaled top on every side.
    public static Bounds InstanceBounds(in ShrubVariant v, Vector3 pos, Quaternion rot, float scale)
    {
        Vector3 c = pos + rot * (v.restCentre * scale);
        Vector3 e = v.restExtents * scale;
        Vector3 ax = rot * new Vector3(e.x, 0f, 0f), ay = rot * new Vector3(0f, e.y, 0f), az = rot * new Vector3(0f, 0f, e.z);
        var ext = new Vector3(Math.Abs(ax.x) + Math.Abs(ay.x) + Math.Abs(az.x),
                              Math.Abs(ax.y) + Math.Abs(ay.y) + Math.Abs(az.y),
                              Math.Abs(ax.z) + Math.Abs(ay.z) + Math.Abs(az.z));
        float reach = WindReach(Math.Max(0f, v.Top) * scale);
        ext += new Vector3(reach, reach, reach);
        return new Bounds(c, 2f * ext);
    }

    // Ramp-out (review fix 1): a slot whose instance left the range is not freed at once (the shrub would snap from its
    // wind pose to rest). It ramps its wind 1 -> 0 over RampOutSeconds, then lets the springs settle (0.9 Hz stems, zeta
    // 0.2: ~1.5 s to a few percent) until ReleaseSeconds after it left; only then is it freed. A leaving instance that
    // comes back within windDistance - ReentryHysteresis keeps its slot and ramps back in from the level it had.
    public const float RampOutSeconds = 1f, ReleaseSeconds = 2.5f, ReentryHysteresis = 2f;

    // main thread only (ShrubSystem.Tick): no per-frame allocation
    static readonly List<KeyValuePair<float, int>> s_cand = new List<KeyValuePair<float, int>>();

    // Wind slot assignment, once per frame. slotOf[i] = instance i's slot (-1: none, rest pose); instanceOfSlot[s] = the
    // instance in slot s (-1: free); slotAge[s] = seconds of ramp-in since slot s was assigned; slotLeave[s] = seconds since
    // its instance left the range (-1: in range). Rules: an instance keeps its slot while alive and within windDistance
    // of the eye (no stealing by nearer ones: no pops while walking); past the range it ramps out and is freed
    // ReleaseSeconds later (dead: at once); then the free slots go to the nearest unslotted in-range instances, in slot
    // order, with age 0.
    public static void AssignWindSlots(Vector3 eye, IReadOnlyList<Vector3> positions, IReadOnlyList<bool> alive, float windDistance,
                                       int pool, int[] slotOf, int[] instanceOfSlot, float[] slotAge, float[] slotLeave, float dt,
                                       bool[] pinned = null)
    {
        int n = positions.Count;
        float r2 = windDistance * windDistance;
        float back = Math.Max(0f, windDistance - ReentryHysteresis);
        float back2 = back * back;
        pool = Math.Min(pool, Math.Min(instanceOfSlot.Length, Math.Min(slotAge.Length, slotLeave.Length)));
        for (int i = 0; i < n; i++)
            if (slotOf[i] >= pool) slotOf[i] = -1;   // the pool shrank
        // 1: keep, ramp out or free
        for (int s = 0; s < instanceOfSlot.Length; s++)
        {
            int i = instanceOfSlot[s];
            if (i < 0) continue;
            bool owned = s < pool && i < n && alive[i] && slotOf[i] == s;
            // pinned (a driven instance, GPU trees Task 7f; ShrubDrivenBook): kept whatever the distance, never ramped out
            if (owned && pinned != null && s < pinned.Length && pinned[s]) { slotAge[s] += dt; slotLeave[s] = -1f; continue; }
            if (owned)
            {
                float d2 = (positions[i] - eye).sqrMagnitude;
                if (slotLeave[s] < 0f)
                {
                    if (d2 <= r2) { slotAge[s] += dt; continue; }
                    slotLeave[s] = 0f;   // just left: start ramping out (held)
                    continue;
                }
                if (d2 <= back2)
                {
                    // back in range: ramp in again from the level it is at. That level is WindRamp(age) x (1 - WindRamp(x))
                    // (also while the ramp-in was not finished, age < 1); smoothstep is not multiplicative, so the new
                    // age is the smoothstep's inverse of that level (review fix: continuous at any age).
                    slotAge[s] = WindRampInverse(SlotRamp(slotAge[s], slotLeave[s]));
                    slotLeave[s] = -1f;
                    continue;
                }
                slotLeave[s] += dt;
                if (slotLeave[s] < ReleaseSeconds) continue;
            }
            instanceOfSlot[s] = -1;
            slotLeave[s] = -1f;
            if (i < n && slotOf[i] == s) slotOf[i] = -1;
        }
        // 2: free slots, nearest first
        int free = 0;
        for (int s = 0; s < pool; s++) if (instanceOfSlot[s] < 0) free++;
        if (free == 0) return;
        var cand = s_cand;
        cand.Clear();
        for (int i = 0; i < n; i++)
        {
            if (slotOf[i] >= 0 || !alive[i]) continue;
            float d2 = (positions[i] - eye).sqrMagnitude;
            if (d2 <= r2) cand.Add(new KeyValuePair<float, int>(d2, i));
        }
        cand.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Value.CompareTo(b.Value));
        int c = 0;
        for (int s = 0; s < pool && c < cand.Count; s++)
        {
            if (instanceOfSlot[s] >= 0) continue;
            int i = cand[c++].Value;
            instanceOfSlot[s] = i;
            slotOf[i] = s;
            slotAge[s] = 0f;
            slotLeave[s] = -1f;
        }
        cand.Clear();
    }

    // Snow fix round 2: a slot's frames' weight against the far pose its tree drew (CSStep's drawW; only read while the
    // tree has a far pose). The far pose blends two stored levels by chord and the slot composes turns, so a slot taken
    // between two levels starts up to ~0.3 m (a big pine) off its far pose: it eases from the far pose to its own over
    // SlotDrawSeconds, and back over the same time before it is freed (SlotDrawOutAt after its instance left; the wind is
    // ramped out by then). draw = the linear state (0..1), stepped once per Step; the weight is its smoothstep. CSStep
    // applies it only while the tree has a far pose (s_farOn) and the slot is not a hand-back.
    public const float SlotDrawSeconds = 0.5f, SlotDrawOutAt = ReleaseSeconds - SlotDrawSeconds - 0.1f;

    public static float SlotDrawStep(float draw, float leave, float dt)
    {
        float target = leave >= SlotDrawOutAt ? 0f : 1f;
        float step = Math.Max(0f, dt) / SlotDrawSeconds;
        return target > draw ? Math.Min(target, draw + step) : Math.Max(target, draw - step);
    }

    public static float SlotDrawWeight(float draw)
    {
        float t = Math.Min(1f, Math.Max(0f, draw));
        return t * t * (3f - 2f * t);
    }

    // While its frames ease in from the far pose, a slot's wind ramp (which also moves its droop target from the far
    // pose's turns to the exact droop) waits: a slot taken by a tree with a far pose starts at age -SlotDrawSeconds
    // (WindRamp is 0 below 0), so the frames first ease the chord difference alone, then the ramp runs as for any slot.
    // Ramping both at once reveals the slot's motion faster than the ramp moves it (the harness's FAREDGE rows: twice the
    // per-frame move at scale 1.3). Every other slot starts at age 0, as before.
    public static float SlotStartAge(bool farOn) => farOn ? -SlotDrawSeconds : 0f;

    // The wind scale of a slot: ramped in by its age, ramped out once its instance left (0 after RampOutSeconds).
    public static float SlotRamp(float age, float leave) =>
        WindRamp(age) * (leave < 0f ? 1f : 1f - WindRamp(leave / RampOutSeconds));

    // The age whose WindRamp is `level` (0..1): the inverse of smoothstep, t = 1/2 - sin(asin(1 - 2 level) / 3).
    public static float WindRampInverse(float level)
    {
        if (!(level > 0f)) return 0f;
        if (level >= 1f) return 1f;
        return 0.5f - (float)Math.Sin(Math.Asin(1.0 - 2.0 * level) / 3.0);
    }

    // The wind a newly slotted instance feels: 0 at assignment (it starts from rest), full after 1 s, smooth.
    public static float WindRamp(float age)
    {
        float t = age <= 0f ? 0f : age >= 1f ? 1f : age;
        return t * t * (3f - 2f * t);
    }
}
