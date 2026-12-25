using System;
using System.Runtime.InteropServices;
using UnityEngine;

// Driven trees hook (GPU trees plan 2026-12-23, Task 7f; the fire / wood-breaking tool drives, cuts and breaks GPU trees
// through ShrubSystem.SetDriven / UploadPose / ReserveCut / SetSegRange / AddPiece). This file holds the parts that need
// no GPU, so the offline harness (Tools~/PlantGates/shrub, h.rsp) and the EditMode tests run them: the two pose records,
// the packed cut range, and the book of pinned slots, cut records and pieces.

// One segment's frames in a wind (or driven) slot. 96 bytes. = ShrubCommon.hlsl ShrubSegFrame.
//   q0, q1      the segment's rest -> now rotation at its start (t = 0) and end (t = 1), quaternions xyzw
//   pivot       xyz the moved pivot (object space of the instance), w unused (0)
//   *Prev       last frame's (motion vectors); a static pose: = now
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubSegFrame
{
    public Vector4 q0, q1, pivot;
    public Vector4 q0Prev, q1Prev, pivotPrev;

    public const int Stride = 96;

    // The rest pose of a segment whose rest pivot is p (identity frames: what an instance without a slot draws).
    public static ShrubSegFrame Rest(Vector3 p)
    {
        var id = new Vector4(0f, 0f, 0f, 1f);
        var pv = new Vector4(p.x, p.y, p.z, 0f);
        return new ShrubSegFrame { q0 = id, q1 = id, pivot = pv, q0Prev = id, q1Prev = id, pivotPrev = pv };
    }
}

// One leaf volume's state in a wind (or driven) slot. 96 bytes. = ShrubCommon.hlsl ShrubVolState.
//   rot, vel        xyz the volume's deformation rotation vector (rad) and its angular velocity
//   attach          xyz the attach point last step (object space), w 1 once initialised
//   attachVel       xyz its velocity (m/s)
//   wind, windPrev  xyz the wind at the volume (object space, m/s), w gust 0..1; last frame's (leaf flutter)
// A driven pose with no leaf motion: all zero (the rest pose's state).
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubVolState
{
    public Vector4 rot, vel, attach, attachVel, wind, windPrev;

    public const int Stride = 96;
}

// The cut range word of one segment (fix round 2, agreed with the consumer):
//   bits  0-11  from   q 0..4094 = q / 4096, 4095 = 1 (exact in float on the CPU and the GPU)
//   bits 12-23  to     the same
//   bits 24-31  run    0 at the axis start, +1 after every gap (the consumer fills it): bark triangles joining two runs
//                      of one axis are clipped (Shrub.shader ShrubCutClip, _SHRUB_CUT; BridgeClipped here)
// What is kept: t in [from, to) (to 1 keeps t = 1); hidden when from >= to. Default (0, 1, run 0) = the whole segment.
// Leaves, cards and fronds test their t in the cull (CSLeafCullTree; the run plays no part); bark vertices clamp their t
// into the range in the cut bark variant (Shrub.shader _SHRUB_CUT). = ShrubCommon.hlsl ShrubCutDecode / Keeps / Run.
public static class ShrubCut
{
    public const uint Whole = 0x00FFF000u;   // PackRange(0, 1)
    public const uint Hidden = 0u;           // PackRange(0, 0)
    public const int ToShift = 12, RunShift = 24, MaxRun = 255;
    public const uint QMask = 0xFFFu, QOne = 4095u;
    // ShrubInstance.flags bits 8-15: the instance's cut record + 1 (0 = none)
    public const int FlagShift = 8;
    public const uint FlagMask = 0xFFu << FlagShift;

    // run: clamped to 0..MaxRun. Floats go to the nearest 1/4096 (1 exactly: QOne; just below 1: 4094/4096).
    public static uint PackRange(float start, float end, int run = 0) =>
        Quantize(start) | Quantize(end) << ToShift | (uint)Math.Clamp(run, 0, MaxRun) << RunShift;

    public static uint Quantize(float f)
    {
        if (!(f > 0f)) return 0u;
        if (f >= 1f) return QOne;
        return Math.Min(QOne - 1u, (uint)Math.Round(f * 4096f, MidpointRounding.ToEven));
    }

    public static float Dequantize(uint q) => q >= QOne ? 1f : q * (1f / 4096f);

    public static void UnpackRange(uint packed, out float start, out float end)
    {
        start = Dequantize(packed & QMask);
        end = Dequantize((packed >> ToShift) & QMask);
    }

    public static int RunOf(uint packed) => (int)(packed >> RunShift);

    // = Shrub.shader ShrubCutClip at one point of a triangle: the run and axis interpolated there (bary b) vs the provoking
    // vertex's (0). True: the pixel is clipped (a bridge over a gap); a triangle joining two axes is kept.
    public static bool BridgeClipped(Vector3 runs, Vector3 axes, Vector3 b)
    {
        float r = runs.x * b.x + runs.y * b.y + runs.z * b.z, a = axes.x * b.x + axes.y * b.y + axes.z * b.z;
        return Math.Abs(r - runs.x) > 2.5e-4f && Math.Abs(a - axes.x) < 4e-3f;
    }

    // = ShrubCutKeeps (the cull's test)
    public static bool Keeps(uint packed, float t)
    {
        UnpackRange(packed, out float s, out float e);
        return s < e && t >= s && (t < e || e >= 1f);
    }

    // = Shrub.shader's bark clamp: the t a bark vertex is drawn at; false when the segment is hidden
    public static bool ClampT(uint packed, float t, out float tc)
    {
        UnpackRange(packed, out float s, out float e);
        tc = t < s ? s : t > e ? e : t;
        return s < e;
    }

    public const uint NoSegment = 0xFFFFFFFFu;
    public const int NeighbourSteps = 4;

    // Per local segment: the next segment on its axis (its continuation child), NoSegment at an axis end. ShrubSystem packs
    // it per variant as _ShrubSegNext (the bark vertex's neighbour walk).
    public static uint[] NextOnAxis(ShrubSegment[] segs)
    {
        var n = new uint[segs.Length];
        for (int j = 0; j < n.Length; j++) n[j] = NoSegment;
        for (int j = 0; j < segs.Length; j++)
        {
            int p = segs[j].parent;
            if (p >= 0 && segs[j].axisStart == segs[p].axisStart) n[p] = (uint)j;
        }
        return n;
    }

    // The cut bark point (fix round 1): a vertex of segment own at t, built on segment dst at tc, is laid on dst's cut
    // plane at tc (its offset along dst's axis dropped) with its radial offset capped at dst's ring radius there
    // (r0 + (r1 - r0) tc): folded rings (taper, collar, gnarl, fillet skirts) stay inside the limb's cross-section.
    public static Vector3 CutBarkPoint(in ShrubSegment own, in ShrubSegment dst, Vector3 rest, float t, float tc)
    {
        Vector3 ax = dst.Axis;
        Vector3 d = rest - own.PointAt(t);
        Vector3 radial = d - ax * Vector3.Dot(d, ax);
        float rr = radial.magnitude, ring = dst.axisRadius0.w + (dst.sideRadius1.w - dst.axisRadius0.w) * tc;
        float k = rr > ring ? ring / rr : 1f;
        return dst.PointAt(tc) + radial * k;
    }

    // = Shrub.shader's cut bark vertex (_SHRUB_DRYWOOD + _SHRUB_INSTANCED). ranges[rangeBase + local segment]. False:
    // hidden (NaN). Else the segment and t it is drawn at and its rest point. A hidden segment's vertex is rebuilt on the
    // nearest kept segment of its axis (NeighbourSteps forward, at its range start; else back, at its range end); a cap
    // (UV0.z 0 or UV0.w <= -1) is hidden on a stub (range end < 1).
    public static bool BarkVertex(ShrubSegment[] segs, uint[] next, uint[] ranges, int rangeBase, Vector3 rest, Vector4 uv0,
                                  int seg, float t, out int segOut, out float tOut, out Vector3 posOut) =>
        BarkVertex(segs, next, ranges, rangeBase, rest, uv0, seg, t, out segOut, out tOut, out posOut, out _);

    // + the run of the segment the vertex ends on (fix round 2: the bridge clip's per-vertex value, with that segment's
    // axisStart)
    public static bool BarkVertex(ShrubSegment[] segs, uint[] next, uint[] ranges, int rangeBase, Vector3 rest, Vector4 uv0,
                                  int seg, float t, out int segOut, out float tOut, out Vector3 posOut, out int runOut) =>
        BarkVertex(segs, next, ranges, rangeBase, null, rest, uv0, seg, t, out segOut, out tOut, out posOut, out runOut);

    // A ring the crack-joint rule (fix round 3) treats as the joint ring: the segment's t = 1 ring
    public const float JointT = 0.9999f;

    // Per local segment, for one bark LOD's geometry (fix round 3; ShrubSystem packs it as _ShrubSegRings, x 3 LODs):
    // x the smallest vertex t > 0 on the segment (1 when only its end ring), y the largest t < JointT (-1 none: its only
    // ring is t = 1, so the ring before its end ring is the previous segment's).
    public static Vector2[] RingSpans(ShrubBarkGeometry g, int segCount)
    {
        var r = new Vector2[segCount];
        for (int k = 0; k < segCount; k++) r[k] = new Vector2(1f, -1f);
        if (g == null || g.Uv1 == null) return r;
        for (int i = 0; i < g.Uv1.Length; i++)
        {
            int k = (int)(g.Uv1[i].x + 0.5f); float t = g.Uv1[i].y;
            if (k < 0 || k >= segCount) continue;
            if (t > 1e-4f && t < r[k].x) r[k].x = t;
            if (t < JointT && t > r[k].y) r[k].y = t;
        }
        return r;
    }

    // The crack joint between segment k and the next on its axis, j (fix round 3): both kept, different runs (both sides
    // of the gap in one instance). The joint ring (k's t = 1) can be on one side only; the ring next to it on the other
    // side slides to that side's cut instead, so neither side loses wood:
    //   1  the joint ring goes to j's range start; P (k's last ring before it: rings.y, or the previous segment's end
    //      ring when -1) slides to k's range end
    //   2  the joint ring stays on k (clamped to its end); N (j's first ring, rings.x) slides back to j's range start
    //   3, 4  neither slide is possible (k = an axis start with no ring between t 0 and 1, j with its end ring only):
    //      move (3) or keep (4) the joint ring, whichever side loses less
    // 0: not a crack joint. The smaller slide wins between 1 and 2. = Shrub.shader ShrubCrackJoint.
    public static int CrackJoint(ShrubSegment[] segs, uint[] next, uint[] ranges, int rangeBase, Vector2[] rings, int k)
    {
        if (k < 0 || rings == null) return 0;
        uint jn = next[k];
        if (jn == NoSegment) return 0;
        int j = (int)jn;
        uint wk = ranges[rangeBase + k], wj = ranges[rangeBase + j];
        UnpackRange(wk, out float sk, out float ek);
        UnpackRange(wj, out float sj, out float ej);
        if (!(sk < ek) || !(sj < ej) || RunOf(wk) == RunOf(wj)) return 0;
        float tp = rings[k].y, tf = rings[j].x;
        float lk = segs[k].pivotLength.w, lj = segs[j].pivotLength.w;
        bool mOk = MoveOk(segs, ranges, rangeBase, k, wk, tp);
        bool sOk = tf < JointT;
        float slideM = Math.Max(0f, ek - Math.Max(tp, 0f)) * lk;
        float slideS = Math.Max(0f, tf - sj) * lj;
        if (sOk && (!mOk || slideS < slideM)) return 2;
        if (mOk) return 1;
        float lossM = Math.Max(0f, ek - Math.Max(tp, sk)) * lk;
        float lossS = Math.Max(0f, Math.Min(tf, ej) - sj) * lj;
        return lossM < lossS ? 3 : 4;
    }

    // Can P slide to k's range end (fix round 4)? Not at an axis start without a ring between t 0 and 1 (its base joins
    // the parent's bark). When k has its end ring only (tp < 0), P is the previous segment's end ring, and that slides
    // only while the previous segment is kept whole to its end on k's run: hidden, its ring is rebuilt on k at k's range
    // start (moving the joint ring away would then drop all of k); cut on another run, that ring is the joint ring of the
    // crack before k (two cracks around a one-ring k), which must go onto k. Either way: keep the joint ring on k.
    static bool MoveOk(ShrubSegment[] segs, uint[] ranges, int rangeBase, int k, uint wk, float tp)
    {
        if (tp > 0f) return true;
        if (segs[k].axisStart == k) return false;
        if (tp == 0f) return true;
        int p = segs[k].parent;
        if (p < 0) return false;
        uint wp = ranges[rangeBase + p];
        UnpackRange(wp, out float sp, out float ep);
        return sp < ep && ep >= 1f && RunOf(wp) == RunOf(wk);
    }

    // The bark V shift (fix round 4) of a vertex moved from (seg, t) to (sn, tc) on its axis: its along-stem UV follows
    // the new t, so the bark texture keeps its scale beside a cut (UV0.y is metres along the stem; wind.y the arc from
    // the stool to a segment's pivot). = Shrub.shader cutDV.
    public static float BarkAlongShift(ShrubSegment[] segs, int seg, float t, int sn, float tc) =>
        (segs[sn].wind.y + tc * segs[sn].pivotLength.w) - (segs[seg].wind.y + t * segs[seg].pivotLength.w);

    // + the crack-joint rule (fix round 3) when rings (RingSpans of the LOD being drawn) is given; null = without it
    public static bool BarkVertex(ShrubSegment[] segs, uint[] next, uint[] ranges, int rangeBase, Vector2[] rings, Vector3 rest,
                                  Vector4 uv0, int seg, float t, out int segOut, out float tOut, out Vector3 posOut, out int runOut)
    {
        runOut = RunOf(ranges[rangeBase + seg]);
        segOut = seg; tOut = t; posOut = rest;
        UnpackRange(ranges[rangeBase + seg], out float rs, out float re);
        int sn = seg; float tn = t;
        if (!(rs < re))
        {
            bool found = false;
            int j = seg;
            for (int k = 0; k < NeighbourSteps && !found; k++)
            {
                uint nx = next[j];
                if (nx == NoSegment) break;
                j = (int)nx;
                UnpackRange(ranges[rangeBase + j], out float a, out float b);
                if (a < b) { found = true; sn = j; tn = 0f; rs = a; re = b; }
            }
            j = seg;
            for (int k = 0; k < NeighbourSteps && !found; k++)
            {
                int pj = segs[j].parent;
                if (pj < 0 || segs[pj].axisStart != segs[seg].axisStart) break;
                j = pj;
                UnpackRange(ranges[rangeBase + j], out float a, out float b);
                if (a < b) { found = true; sn = j; tn = 1f; rs = a; re = b; }
            }
            if (!found) return false;
        }
        else if (rings != null)
        {
            // the crack joint (fix round 3): the joint ring (V), the ring before it (P) or after it (N)
            bool done = false;
            if (t >= JointT)
            {
                int d = CrackJoint(segs, next, ranges, rangeBase, rings, seg);
                if (d == 1 || d == 3) { sn = (int)next[seg]; tn = 0f; UnpackRange(ranges[rangeBase + sn], out rs, out re); }
                if (d != 0) done = true;
                else if (re >= 1f && next[seg] != NoSegment && rings[(int)next[seg]].y < 0f
                         && CrackJoint(segs, next, ranges, rangeBase, rings, (int)next[seg]) == 1)
                {   // P = this end ring (the next segment has no ring before its own end ring): onto it, at its range end
                    sn = (int)next[seg]; UnpackRange(ranges[rangeBase + sn], out rs, out re); tn = re; done = true;
                }
            }
            if (!done && t == rings[seg].x && t < JointT)
            {
                int pk = segs[seg].parent;
                if (pk >= 0 && segs[pk].axisStart == segs[seg].axisStart && CrackJoint(segs, next, ranges, rangeBase, rings, pk) == 2)
                { tn = rs; done = true; }   // N: back to this segment's range start
            }
            if (!done && t == rings[seg].y && CrackJoint(segs, next, ranges, rangeBase, rings, seg) == 1) tn = re;   // P: to the range end
        }
        float tc = tn < rs ? rs : tn > re ? re : tn;
        if (sn != seg || tc != t) posOut = CutBarkPoint(segs[seg], segs[sn], rest, t, tc);
        segOut = sn; tOut = tc; runOut = RunOf(ranges[rangeBase + sn]);
        return !(re < 1f && (uv0.z == 0f || uv0.w < -0.5f));
    }

    public static uint FlagsWithCut(uint flags, int record) =>
        (flags & ~FlagMask) | (record >= 0 ? (uint)(record + 1) << FlagShift : 0u);

    public static int RecordOf(uint flags) => (int)((flags & FlagMask) >> FlagShift) - 1;
}

// The book of one ShrubSystem's driven slots, cut records and pieces (CPU only; ShrubSystem does the GPU side).
//   Pinned slots: a driven instance's wind slot. The allocator (ShrubSystemCpu.AssignWindSlots) keeps a pinned slot with
//                 its instance whatever the distance; Pin takes the instance's own slot, a free one, or the farthest
//                 unpinned instance's (fix round 1); never a pinned one.
//   Cut records:  CutPool records of segStride packed ranges each, per instance (not per slot): a cut stays through
//                 ReleaseDriven(keepCut) and the loss of a wind slot. Ranges is the CPU mirror of the GPU buffer.
//   Pieces:       an instance added for the fallen part of another (AddPiece): at most MaxPiecesPerSource each.
public sealed class ShrubDrivenBook
{
    public const int CutPool = 64, MaxPiecesPerSource = 2;
    // _WindSlots word 1 (CSStep): the slot's flags
    public const uint SlotReset = 1u, SlotDriven = 2u;

    readonly int[] _cutOf, _pieceSource, _pieceCount;
    readonly bool[] _isPiece;   // added by AddPiece, until removed (also once its source is gone: an orphan)
    readonly int[] _cutOwner = new int[CutPool];
    readonly bool[] _pinned;
    uint[] _ranges;
    int _segStride, _cutsUsed, _pinnedCount;

    public ShrubDrivenBook(int instanceCapacity, int pool, int segStride)
    {
        int cap = Math.Max(1, instanceCapacity);
        _cutOf = new int[cap]; _pieceSource = new int[cap]; _pieceCount = new int[cap]; _isPiece = new bool[cap];
        for (int i = 0; i < cap; i++) { _cutOf[i] = -1; _pieceSource[i] = -1; }
        for (int r = 0; r < CutPool; r++) _cutOwner[r] = -1;
        _pinned = new bool[Math.Max(1, pool)];
        _segStride = Math.Max(1, segStride);
        _ranges = new uint[CutPool * _segStride];
        for (int k = 0; k < _ranges.Length; k++) _ranges[k] = ShrubCut.Whole;
    }

    public int SegStride => _segStride;
    public uint[] Ranges => _ranges;
    public bool[] PinnedSlots => _pinned;
    public int PinnedCount => _pinnedCount;
    public int CutsUsed => _cutsUsed;
    bool Valid(int i) => i >= 0 && i < _cutOf.Length;

    // ---- pinned slots ----
    public bool Pinned(int slot) => slot >= 0 && slot < _pinned.Length && _pinned[slot];

    // The instance's slot, pinned: its own if it has one, else a free one, else (fix round 1, the consumer's review B:
    // a grove larger than the pool must still break) the slot of the unpinned instance farthest from eye, which goes to
    // the rest pose (evicted = that instance; its slotOf is set to -1 here). -1 only when every slot is pinned.
    public int Pin(int instance, int[] slotOf, int[] instanceOfSlot, System.Collections.Generic.IReadOnlyList<Vector3> positions,
                   Vector3 eye, out int evicted)
    {
        evicted = -1;
        if (!Valid(instance) || instance >= slotOf.Length) return -1;
        int s = slotOf[instance];
        if (s < 0 || s >= _pinned.Length || s >= instanceOfSlot.Length || instanceOfSlot[s] != instance)
        {
            s = -1;
            int n = Math.Min(_pinned.Length, instanceOfSlot.Length);
            for (int k = 0; k < n; k++)
                if (instanceOfSlot[k] < 0) { s = k; break; }
            if (s < 0)
            {
                float far = -1f;
                for (int k = 0; k < n; k++)
                {
                    if (_pinned[k]) continue;
                    int o = instanceOfSlot[k];
                    float d2 = positions != null && o >= 0 && o < positions.Count ? (positions[o] - eye).sqrMagnitude : float.MaxValue;
                    if (d2 > far) { far = d2; s = k; }
                }
                if (s < 0) return -1;
                evicted = instanceOfSlot[s];
                if (evicted >= 0 && evicted < slotOf.Length && slotOf[evicted] == s) slotOf[evicted] = -1;
            }
            instanceOfSlot[s] = instance;
            slotOf[instance] = s;
        }
        if (!_pinned[s]) { _pinned[s] = true; _pinnedCount++; }
        return s;
    }

    // Unpins the instance's slot (it stays the instance's; the allocator decides from here). The slot, or -1.
    public int Unpin(int instance, int[] slotOf)
    {
        if (!Valid(instance) || instance >= slotOf.Length) return -1;
        int s = slotOf[instance];
        if (s < 0 || s >= _pinned.Length || !_pinned[s]) return -1;
        _pinned[s] = false; _pinnedCount--;
        return s;
    }

    public bool IsDriven(int instance, int[] slotOf) =>
        Valid(instance) && instance < slotOf.Length && Pinned(slotOf[instance]);

    // ---- cut records ----
    public int CutOf(int instance) => Valid(instance) ? _cutOf[instance] : -1;

    // A record for the instance (its own if it has one), every range (0, 1). False when the pool is full.
    public bool ReserveCut(int instance, out int record)
    {
        record = -1;
        if (!Valid(instance)) return false;
        if (_cutOf[instance] >= 0) { record = _cutOf[instance]; return true; }
        for (int r = 0; r < CutPool; r++)
        {
            if (_cutOwner[r] >= 0) continue;
            _cutOwner[r] = instance; _cutOf[instance] = r; _cutsUsed++;
            Array.Fill(_ranges, ShrubCut.Whole, r * _segStride, _segStride);
            record = r;
            return true;
        }
        return false;
    }

    // Copies count packed ranges (local segment order) into the instance's record. False without a record or when count
    // is past the stride (nothing copied).
    public bool SetRanges(int instance, uint[] packed, int count, out int record)
    {
        record = CutOf(instance);
        if (record < 0 || packed == null || count < 0 || count > packed.Length || count > _segStride) return false;
        Array.Copy(packed, 0, _ranges, record * _segStride, count);
        return true;
    }

    // Frees the instance's record; the record it had, or -1.
    public int ClearCut(int instance)
    {
        int r = CutOf(instance);
        if (r < 0) return -1;
        _cutOwner[r] = -1; _cutOf[instance] = -1; _cutsUsed--;
        Array.Fill(_ranges, ShrubCut.Whole, r * _segStride, _segStride);
        return r;
    }

    // The variants were repacked: the same local ranges at the new stride (segments past the old stride: whole).
    public void Restride(int segStride)
    {
        segStride = Math.Max(1, segStride);
        if (segStride == _segStride) return;
        var n = new uint[CutPool * segStride];
        for (int k = 0; k < n.Length; k++) n[k] = ShrubCut.Whole;
        int c = Math.Min(segStride, _segStride);
        for (int r = 0; r < CutPool; r++) Array.Copy(_ranges, r * _segStride, n, r * segStride, c);
        _ranges = n;
        _segStride = segStride;
    }

    // ---- pieces ----
    public int SourceOf(int piece) => Valid(piece) ? _pieceSource[piece] : -1;   // -1 also for an orphan (source removed)
    public bool IsPiece(int instance) => Valid(instance) && _isPiece[instance];
    public int PieceCount(int source) => Valid(source) ? _pieceCount[source] : 0;
    public bool CanAddPiece(int source) => Valid(source) && _pieceCount[source] < MaxPiecesPerSource;

    public void AddPiece(int source, int piece)
    {
        if (!Valid(source) || !Valid(piece)) return;
        _pieceSource[piece] = source;
        _isPiece[piece] = true;
        _pieceCount[source]++;
    }

    // The instance is removed: its cut record is freed, its piece link dropped (its source may add another), its own
    // pieces orphaned (they stay pieces: RemovePiece still frees them). Unpinning is the caller's (it owns the slot arrays).
    public void Forget(int instance)
    {
        if (!Valid(instance)) return;
        ClearCut(instance);
        int src = _pieceSource[instance];
        if (src >= 0 && _pieceCount[src] > 0) _pieceCount[src]--;
        _pieceSource[instance] = -1;
        _isPiece[instance] = false;
        if (_pieceCount[instance] > 0)
            for (int i = 0; i < _pieceSource.Length; i++) if (_pieceSource[i] == instance) _pieceSource[i] = -1;
        _pieceCount[instance] = 0;
    }
}

// Snow per instance (GPU trees plan Task 7k part 1; agreed with the weather session, SNOW_RULES.md "What we give you"):
// the CPU half of ShrubSystem.SetSnow / SetSnowFromPose, harness-tested like ShrubDrivenBook. One GPU record per instance
// (_ShrubSnow, float4, 16 B since fix round 2; ShrubInstance is unchanged):
//   x  kg/m2 of crown from above; < 0 (Global, the default and every new or removed instance) = the global _TreeSnow
//   y  1 = the pose carries the load: the segment frame's pivotPrev.w is that segment's load (ShrubSnowDroop.LoadOf). Set
//      only while asked for (SetFromPose) AND the instance carries a pose (driven or a piece: the caller passes it to
//      Refresh), because CSStep writes pivotPrev.w = 0 for trees in the wind.
//   z  fix round 2: the load a tree WITHOUT a slot draws (its far pose), eased toward x (or the global) as the slots ease
//      theirs (ShrubWindModel.SnowEaseStep: 0.8 s rising, 1.0 s falling, critically damped), so a far tree does not snap
//      when SetSnow changes; < 0 = settled on the global (the far pose's level 4). A new instance takes its value at once.
//   w  z's rate (kg/m2/s): a slot taken while it eases starts from (z, w).
// Who reads it: CSStep (the undriven droop: x; a fresh slot's seed: z, w; a driven slot is not stepped), the far pose
// lookups and the cull pad (z), and, in part 2, the snow look (y).
public sealed class ShrubSnowBook
{
    public const float Global = -1f;
    readonly float[] _load;
    readonly bool[] _fromPose;
    readonly Vector4[] _records;
    readonly System.Collections.Generic.List<int> _dirty = new System.Collections.Generic.List<int>();
    readonly bool[] _isDirty;
    // fix round 2: the far loads still easing (z toward x or the global), the instances not drawn yet (their first value
    // is taken at once), and the global as of the last Ease (kg/m2, the species' capped GlobalSnowLoad)
    readonly System.Collections.Generic.List<int> _easing = new System.Collections.Generic.List<int>();
    readonly System.Collections.Generic.List<int> _freshList = new System.Collections.Generic.List<int>();
    readonly bool[] _isEasing, _fresh;
    bool _allFresh = true;   // until the first Ease (then only _freshList)
    float _global;

    public ShrubSnowBook(int instanceCapacity)
    {
        int n = Math.Max(1, instanceCapacity);
        _load = new float[n]; _fromPose = new bool[n]; _records = new Vector4[n]; _isDirty = new bool[n];
        _isEasing = new bool[n]; _fresh = new bool[n];
        for (int i = 0; i < n; i++) { _load[i] = Global; _records[i] = Default; _fresh[i] = true; }
    }

    public static readonly Vector4 Default = new Vector4(Global, 0f, Global, 0f);
    public int Capacity => _load.Length;
    public Vector4[] Records => _records;                       // the GPU buffer's contents (index = instance)
    public System.Collections.Generic.List<int> Dirty => _dirty;   // records changed since ClearDirty
    // fix round 1: how many records hold a load > 0 (x, or the eased far load z: the far poses' "any snow"), and the
    // largest load ever set (the cull boxes' droop pad; it only grows)
    public int Loaded { get; private set; }
    public float MaxLoadSet { get; private set; }
    public int Easing => _easing.Count;                         // fix round 2: far loads still easing (0 = no work)
    public bool Valid(int i) => i >= 0 && i < _load.Length;
    public float Load(int i) => Valid(i) ? _load[i] : Global;  // as set: kg/m2, or Global
    public bool FromPose(int i) => Valid(i) && _fromPose[i];   // as asked (the record's y also needs a pose)

    // kg/m2 (>= 0), or < 0 = the global. Not finite: ignored. False when nothing changed (or an unknown id).
    public bool Set(int i, float kgPerM2)
    {
        if (!Valid(i) || float.IsNaN(kgPerM2) || float.IsInfinity(kgPerM2)) return false;
        float v = kgPerM2 < 0f ? Global : kgPerM2;
        if (_load[i] == v) return false;
        _load[i] = v;
        Vector4 r = _records[i];
        if (_fresh[i]) { r.z = v; r.w = 0f; }                   // not drawn yet: no ease
        else
        {
            if (r.z < 0f) { r.z = _global; r.w = 0f; }          // was settled on the global: ease from where it drew
            if (!_isEasing[i]) { _isEasing[i] = true; _easing.Add(i); }
        }
        return Write(i, _fromPose[i] && _records[i].y > 0.5f, r.z, r.w);
    }

    // carriesPose: the instance is driven or a piece now.
    public bool SetFromPose(int i, bool on, bool carriesPose)
    {
        if (!Valid(i)) return false;
        _fromPose[i] = on;
        return Write(i, on && carriesPose, _records[i].z, _records[i].w);
    }

    // The instance's pose state changed (SetDriven, ReleaseDriven, AddPiece): the record's y follows.
    public bool Refresh(int i, bool carriesPose) => Valid(i) && Write(i, _fromPose[i] && carriesPose, _records[i].z, _records[i].w);

    // A new or removed instance: the global, no pose load, nothing easing; its next value is taken at once.
    public bool Reset(int i)
    {
        if (!Valid(i)) return false;
        _load[i] = Global; _fromPose[i] = false; MarkFresh(i, true);
        if (_isEasing[i]) { _isEasing[i] = false; _easing.Remove(i); }
        return Write(i, false, Global, 0f);
    }

    // A piece takes its source's snow (no jump when it is cut off), its eased far load included.
    public bool Copy(int from, int to, bool carriesPose)
    {
        if (!Valid(from) || !Valid(to)) return false;
        _load[to] = _load[from]; _fromPose[to] = _fromPose[from]; MarkFresh(to, _fresh[from]);
        bool easing = _isEasing[from];
        if (easing && !_isEasing[to]) { _isEasing[to] = true; _easing.Add(to); }
        if (!easing && _isEasing[to]) { _isEasing[to] = false; _easing.Remove(to); }
        return Write(to, _fromPose[to] && carriesPose, _records[from].z, _records[from].w);
    }

    // Fix round 2, once per ShrubSystem.Tick: the instances are drawn from now on (fresh off), the easing far loads step
    // toward their target (x, or the global when x < 0: landing on it, z goes back to < 0) by the slots' own ease; h <= 0
    // (no step this frame: wind frozen, Edit mode) lands them at once. Free when nothing eases.
    public void Ease(float h, float global)
    {
        _global = global > 0f && global < 1e6f ? global : 0f;
        if (_allFresh) { Array.Clear(_fresh, 0, _fresh.Length); _allFresh = false; }
        foreach (int i in _freshList) _fresh[i] = false;
        _freshList.Clear();
        for (int k = _easing.Count - 1; k >= 0; k--)
        {
            int i = _easing[k];
            Vector4 r = _records[i];
            bool onGlobal = _load[i] < 0f;
            float target = onGlobal ? _global : _load[i];
            float z = Math.Max(0f, r.z), w = r.w;
            if (h > 0f) ShrubWindModel.SnowEaseStep(ref z, ref w, target, h);
            else { z = target; w = 0f; }
            bool landed = z == target && w == 0f;
            if (landed && onGlobal) z = Global;
            if (landed) { _isEasing[i] = false; _easing[k] = _easing[_easing.Count - 1]; _easing.RemoveAt(_easing.Count - 1); }
            Write(i, r.y > 0.5f, z, w);
        }
    }

    // What CSStep reads for an undriven instance (kg/m2 >= 0).
    public float Effective(int i, float treeSnow) => Valid(i) ? ShrubSnowDroop.LoadOf(new Vector2(_records[i].x, 0f), treeSnow, 0f) : 0f;

    public void ClearDirty()
    {
        foreach (int i in _dirty) _isDirty[i] = false;
        _dirty.Clear();
    }

    void MarkFresh(int i, bool on)
    {
        if (on && !_fresh[i] && !_allFresh) _freshList.Add(i);
        if (on || !_allFresh) _fresh[i] = on;
    }

    static bool Holds(Vector4 r) => r.x > 0f || r.z > 0f;

    bool Write(int i, bool pose, float z, float w)
    {
        var r = new Vector4(_load[i], pose ? 1f : 0f, z, w);
        Vector4 o = _records[i];
        if (o.x == r.x && o.y == r.y && o.z == r.z && o.w == r.w) return false;   // exact (Vector4 == is approximate)
        Loaded += (Holds(r) ? 1 : 0) - (Holds(o) ? 1 : 0);
        if (r.x > MaxLoadSet) MaxLoadSet = r.x;
        _records[i] = r;
        if (!_isDirty[i]) { _isDirty[i] = true; _dirty.Add(i); }
        return true;
    }
}
