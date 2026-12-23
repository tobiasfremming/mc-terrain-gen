using System.Collections.Generic;
using LSystems;
using UnityEngine;

// Bark damage (GPU trees plan 2026-12-23, Task 4): shari - strips of bare, dry wood in the bark mesh, the look of old
// pines and junipers (the user's references: deadwood can dominate an old trunk, the living bark surviving only as
// narrow lifelines that spiral up with the twist to the living pads). Mesh data only; the dry-wood look is Shrub.shader's
// _SHRUB_DRYWOOD (Task 6).
//
// Contract (the shader's): UV1.w = damage d in [0, 1] per bark ring vertex; d >= 0.5 is dry wood, 0.15 <= d < 0.5 the
// callus lip (the living bark's rolled edge), below 0.15 bark. Tip caps and prickles keep 0.
//
// A strip lives on one axis (its start segment, the sorted index) in PRE-TWIST angle space: the angle of the ring slot's
// direction in its segment's frame (seam side vector sideRadius1 made perpendicular to the ring's T, e2 = T x e1, the
// frame ShrubGnarl uses), and the along coordinate (UV0.y, metres from the stool). The sweep writes d and the radius per
// slot; ShrubGnarl's twist then resamples both with the wood (radius trigonometrically, UV1.w linearly), so the strips
// spiral with the grain, and its push (noise, knots, cords, ridges) acts on bare wood like on bark: deadwood keeps the
// fibrous shape. Every LOD evaluates the same (angle, along) function: they agree wherever they have a vertex.
//
// Profile across a strip edge, x = metres-free distance from the (ragged) edge into the bark / the band width:
//   x <= -0.5      d = 1, radius x (1 - depth)          dry core, sunk
//   -0.5 .. 0      d 1 -> 0.5 (smoothstep)              the core's rim rising to the edge
//   0 .. 1         d 0.5 -> 0 (smoothstep), radius x (1 + lift x bump), bump 16 u^2 (1-u)^2 of u = d / 0.5: the callus
//                  roll on the bark side, highest at d 0.25
// The edges are ragged (2-octave value noise along, its own stream per edge), the half-width tapers to a point at both
// strip ends (smoothstep over taper metres). Several strips combine by the max of d; the radius follows the combined d.
//
// Lifeline mode (shariLifelines > 0): the trunk keeps bark only on k strips (lifelines); the dry strips are the gaps
// between them (so the same edge profile, callus on the lifeline side). Each lifeline aims at one of the thickest living
// limbs on the trunk inside the span: its pre-twist angle = the limb's angle at its attach minus the twist there
// (ShrubGnarl.TwistAt), so after the twist the lifeline arrives under the limb it feeds.
internal static class ShrubDamage
{
    internal struct Strip
    {
        public int axis;            // the axis' start segment (sorted index; segs[i].axisStart)
        public float angle0;        // pre-twist centre angle (radians, segment frame)
        public float halfWidth;     // radians
        public float along0, along1;// metres along (UV0.y); the half-width tapers to 0 at both
        // beyond the brief's five fields (declared in the report): the edge profile, carried so Amount needs no settings
        public float band;          // callus band width (radians): max(callusWidth x half-width, sampling floor)
        public float ragged;        // edge noise amplitude (radians)
        public float raggedLength;  // edge noise wavelength (metres along)
        public float taper;         // metres over which the half-width grows from 0 at each end
        public float depth, lift;   // the core's sink / the lip's lift, fractions of the radius
        public uint hash;           // edge noise streams
        public bool lifeline;       // a gap between lifelines (lifeline mode)
    }

    internal const float DryAt = 0.5f, CallusAt = 0.15f;
    const float SamplingSlots = 1.2f;   // the callus band spans at least this many LOD0 ring steps

    internal static bool Active(ShrubBuildSettings s) => s != null && s.shariChance > 0f;

    // The tree's strips, or null when it is undamaged (per tree: Hash01(Hash(seed, 0x5A41)) < shariChance). segs: the
    // sorted segment table with the LOD0 side vectors written (ShrubBuild runs a side pre-pass on damaged trees);
    // cont[i] = i's continuation (-1 none). Strip k draws from its own stream Hash(seed, 0x5A42 + k).
    // deadAxis (Task 5; null = none): dead wood (jins, dead stubs, the dead apex' branches) - never a strip axis, and
    // never a lifeline's target (a living band must not spiral up into a dry limb while a living one goes unfed).
    internal static Strip[] ChooseStrips(ShrubSegment[] segs, int[] cont, ShrubBuildSettings s, uint seed, bool[] deadAxis = null)
    {
        if (!Active(s) || segs == null || segs.Length == 0) return null;
        if (!(Hash01(Hash(seed, 0x5A41u)) < s.shariChance)) return null;
        int n = segs.Length;
        // eligible axes: levels <= shariMaxLevel, base radius >= shariMinRadius
        var axes = new List<int>(); var axLen = new List<float>();
        for (int i = 0; i < n; i++)
        {
            if (segs[i].axisStart != i) continue;
            if (segs[i].level > s.shariMaxLevel || segs[i].axisRadius0.w < s.shariMinRadius) continue;
            if (deadAxis != null && deadAxis[i]) continue;
            float L = 0f;
            for (int c = i; c >= 0; c = cont[c]) L += segs[c].pivotLength.w;
            if (L < 1e-3f) continue;
            axes.Add(i); axLen.Add(L);
        }
        var strips = new List<Strip>();
        if (axes.Count == 0) return strips.ToArray();
        // the trunk: the thickest eligible axis (a root first)
        int trunk = 0;
        for (int k = 1; k < axes.Count; k++)
        {
            ShrubSegment a = segs[axes[k]], b = segs[axes[trunk]];
            bool ar = a.parent < 0, br = b.parent < 0;
            if ((ar && !br) || (ar == br && a.axisRadius0.w > b.axisRadius0.w)) trunk = k;
        }
        int count = Pick(s.shariStrips, Hash(seed, 0x5A43u));
        ShrubGnarl.Field gf = default;
        bool twist = ShrubBuild.GnarlEnabled && ShrubGnarl.Active(s) && ShrubGnarl.MaxRate(s) != 0f;
        if (twist && s.shariLifelines > 0) gf = ShrubGnarl.Prepare(segs, cont, s, seed);

        int next = 0;   // strip stream index
        if (s.shariLifelines > 0)
        {
            AddLifelineGaps(strips, segs, cont, s, seed, axes[trunk], axLen[trunk], in gf, twist, ref next, deadAxis);
            // the strip count goes to the other eligible axes (limbs), if any
            for (int k = 0; k < count && axes.Count > 1; k++)
            {
                var rng = new LRandom(Hash(seed, 0x5A42u + (uint)next), 0x5A42u + (uint)next); next++;
                int ai = PickAxis(axes, axLen, segs, ref rng, trunk);
                strips.Add(PlainStrip(segs, s, axes[ai], axLen[ai], ref rng, false));
            }
            return strips.ToArray();
        }
        for (int k = 0; k < count; k++)
        {
            var rng = new LRandom(Hash(seed, 0x5A42u + (uint)next), 0x5A42u + (uint)next); next++;
            int ai = k == 0 ? trunk : PickAxis(axes, axLen, segs, ref rng, -1);
            strips.Add(PlainStrip(segs, s, axes[ai], axLen[ai], ref rng, k == 0));
        }
        return strips.ToArray();
    }

    // an eligible axis weighted by r0 x length (skip: an index never picked, -1 none)
    static int PickAxis(List<int> axes, List<float> axLen, ShrubSegment[] segs, ref LRandom rng, int skip)
    {
        float total = 0f;
        for (int k = 0; k < axes.Count; k++) if (k != skip) total += segs[axes[k]].axisRadius0.w * axLen[k];
        float x = rng.NextFloat() * total;
        int last = -1;
        for (int k = 0; k < axes.Count; k++)
        {
            if (k == skip) continue;
            last = k;
            x -= segs[axes[k]].axisRadius0.w * axLen[k];
            if (x <= 0f) return k;
        }
        return last < 0 ? 0 : last;
    }

    static Strip PlainStrip(ShrubSegment[] segs, ShrubBuildSettings s, int axis, float axisLen, ref LRandom rng, bool fromBase)
    {
        ShrubSegment g = segs[axis];
        float start = g.wind.y, r0 = g.axisRadius0.w;
        float w = Mathf.Clamp(RangeOf(s.shariWidth, ref rng), 0.02f, 0.9f);
        float hw = Mathf.PI * w;
        float L = Mathf.Max(0.05f, RangeOf(s.shariLength, ref rng));
        bool atBase = fromBase || rng.NextFloat() < 0.5f;
        float taper = 0.25f * Mathf.Min(L, axisLen);
        float a0, a1;
        if (atBase && g.parent < 0)
        {
            // from under the ground (a stem: the dry wood reaches the root flare, the taper buried)
            a0 = start - taper - 10f * r0;
            a1 = Mathf.Min(start + L, start + axisLen);
        }
        else
        {
            float room = Mathf.Max(0f, axisLen - L);
            a0 = start + (atBase ? 0f : rng.NextFloat() * room);
            a1 = Mathf.Min(a0 + L, start + axisLen);
        }
        float ang = rng.Range(0f, 2f * Mathf.PI);
        var st = new Strip
        {
            axis = axis, angle0 = ang, halfWidth = hw, along0 = a0, along1 = Mathf.Max(a0 + 1e-3f, a1),
            taper = Mathf.Max(1e-3f, taper),
            band = Mathf.Max(Mathf.Max(0f, s.callusWidth) * hw, MinBand(s, g.level)),
            ragged = Mathf.Clamp01(s.shariRagged) * 0.5f * hw,
            raggedLength = Mathf.Max(0.02f, s.shariRaggedLength),
            depth = Mathf.Clamp(s.shariDepth, 0f, 0.5f), lift = Mathf.Clamp(s.callusLift, 0f, 0.5f),
            hash = rng.NextUInt(),
        };
        return st;
    }

    // Lifeline mode on the trunk: k lifelines (each aimed at one of the thickest living limbs inside the span, the rest
    // filling the widest gaps), the dry strips = the gaps between them, from under the ground up to shariLength.
    static void AddLifelineGaps(List<Strip> strips, ShrubSegment[] segs, int[] cont, ShrubBuildSettings s, uint seed,
                                int axis, float axisLen, in ShrubGnarl.Field gf, bool twist, ref int next, bool[] deadAxis = null)
    {
        ShrubSegment g = segs[axis];
        float start = g.wind.y, r0 = g.axisRadius0.w;
        var rng = new LRandom(Hash(seed, 0x5A42u + (uint)next), 0x5A42u + (uint)next); next++;
        int k = Mathf.Clamp(s.shariLifelines, 1, 8);
        float L = Mathf.Max(0.05f, RangeOf(s.shariLength, ref rng));
        float top = Mathf.Min(start + L, start + axisLen);
        float taper = 0.2f * Mathf.Min(L, axisLen);
        float a0 = start - taper - 10f * r0;

        // living limbs on the trunk chain inside the span (+ one taper above it): (angle the lifeline must arrive at in
        // pre-twist space, thickness)
        var inChain = new HashSet<int>();
        for (int c = axis; c >= 0; c = cont[c]) inChain.Add(c);
        var limbs = new List<(float ang, float r)>();
        for (int j = 0; j < segs.Length; j++)
        {
            ShrubSegment c = segs[j];
            if (c.axisStart != j || c.parent < 0 || !inChain.Contains(c.parent) || c.level > g.level + 2) continue;
            if (deadAxis != null && deadAxis[j]) continue;   // a jin / dead stub feeds nothing
            float at = c.wind.y;
            if (at < start || at > top + taper) continue;
            ShrubSegment p = segs[c.parent];
            Vector3 T = p.Axis;
            Frame(p.sideRadius1, T, out Vector3 e1, out Vector3 e2);
            Vector3 dir = (Vector3)c.axisRadius0;
            float phi = Mathf.Atan2(Vector3.Dot(dir, e2), Vector3.Dot(dir, e1));
            float theta = twist ? ShrubGnarl.TwistAt(in gf, segs, c.parent, Mathf.Clamp01(c.wind.w), 0f) : 0f;
            limbs.Add((Wrap(phi - theta), c.axisRadius0.w));
        }
        limbs.Sort((x, y) => y.r.CompareTo(x.r));

        var hwL = new float[k];
        for (int i = 0; i < k; i++) hwL[i] = Mathf.PI * Mathf.Clamp(RangeOf(s.lifelineWidth, ref rng), 0.02f, 0.45f);
        var centres = new List<float>();
        foreach (var lb in limbs)
        {
            if (centres.Count >= k) break;
            bool clear = true;
            foreach (float c in centres) if (Mathf.Abs(Wrap(c - lb.ang)) < 2.5f * hwL[centres.Count] + 0.2f) { clear = false; break; }
            if (clear) centres.Add(lb.ang);
        }
        if (centres.Count == 0) centres.Add(rng.Range(0f, 2f * Mathf.PI));
        while (centres.Count < k)
        {
            // the middle of the widest gap, jittered by a quarter of it
            centres.Sort();
            int bi = 0; float best = -1f;
            for (int i = 0; i < centres.Count; i++)
            {
                float gap = i + 1 < centres.Count ? centres[i + 1] - centres[i] : centres[0] + 2f * Mathf.PI - centres[i];
                if (gap > best) { best = gap; bi = i; }
            }
            centres.Add(Wrap(centres[bi] + best * (0.5f + 0.25f * (rng.NextFloat() - 0.5f))));
        }
        // sort with their widths
        var order = new List<(float c, float hw)>();
        for (int i = 0; i < k; i++) order.Add((Wrap2Pi(centres[i]), hwL[i]));
        order.Sort((x, y) => x.c.CompareTo(y.c));
        float minBand = MinBand(s, g.level);
        for (int i = 0; i < k; i++)
        {
            var A = order[i]; var B = order[(i + 1) % k];
            float lo = A.c + A.hw, hi = (i + 1 < k ? B.c : B.c + 2f * Mathf.PI) - B.hw;
            if (k == 1) hi = A.c + 2f * Mathf.PI - A.hw;
            float span = hi - lo;
            if (span <= 1e-3f) continue;
            float narrow = Mathf.Min(A.hw, B.hw);
            // the lip lies on the lifeline: the ragged edge reaches up to `rag` into it, the lip a band beyond that, so
            // band <= 0.9 x narrow - rag keeps its middle bark (d 0) at any shariRagged (Task 5: the ragged term)
            float rag = Mathf.Clamp01(s.shariRagged) * 0.5f * narrow;
            float band = Mathf.Min(Mathf.Max(Mathf.Max(0f, s.callusWidth) * 2f * narrow, minBand), 0.9f * narrow - rag);
            strips.Add(new Strip
            {
                axis = axis, angle0 = Wrap(0.5f * (lo + hi)), halfWidth = 0.5f * span, along0 = a0, along1 = Mathf.Max(a0 + 1e-3f, top),
                taper = Mathf.Max(1e-3f, taper), band = Mathf.Max(1e-3f, band),
                ragged = rag,
                raggedLength = Mathf.Max(0.02f, s.shariRaggedLength),
                depth = Mathf.Clamp(s.shariDepth, 0f, 0.5f), lift = Mathf.Clamp(s.callusLift, 0f, 0.5f),
                hash = rng.NextUInt(), lifeline = true,
            });
        }
    }

    // ---- Task 5: broken branches and jin ----------------------------------------------------------------------------
    // Skeleton-level picks (before the build's grammar-segment loop, so the cut and the dead flags shape everything built
    // from the skeleton: segments, volumes, leaves, parts). Axes are found by BuildFromSkeleton's continuation rule (a
    // segment continues the one ending at its From node when it has the same Depth and is that one's first such child).
    internal struct Breaks
    {
        public int[] cutSeg;        // skeleton segment where an axis now ends
        public float[] cutFrac;     // the share of that segment kept, (0, 1]
        public bool[] cutBroken;    // true: a broken limb (jagged end); false: a jin shortened by jinKeep (pointed end)
        public int[] brokenAxes;    // skeleton start segments of the broken axes
        public int[] jinAxes;       // skeleton start segments of the jins (their subtrees are dead)
        public int[] snagAxes;      // skeleton start segments of the dead fork snags (Task 7c; broken, dead by the stub rule)
        public int apex;            // skeleton segment where the dead apex starts on the leader; -1 none
        public bool Any => (cutSeg != null && cutSeg.Length > 0) || (jinAxes != null && jinAxes.Length > 0) || apex >= 0;
    }

    internal static bool BreaksActive(ShrubBuildSettings s) =>
        s != null && (s.brokenChance > 0f || s.jinChance > 0f || s.deadApexChance > 0f);

    // Task 7c (ancient pine): the grammar marks a dead fork with a SnagSymbol marker at the end of its first segment
    // (pine.lsys FRK). No marker (every other grammar) = nothing changes.
    public const char SnagSymbol = 'J';
    internal static bool HasSnag(LSkeleton skel)
    {
        if (skel == null) return false;
        foreach (LSkeletonMarker m in skel.Markers) if (m.Symbol == SnagSymbol) return true;
        return false;
    }

    // Per tree: broken limbs (gate Hash(seed, 0xB4E1) < brokenChance, count Hash(seed, 0xB4E2), picks from stream 0xB4E3),
    // jins (0x7141 / 0x7142 / 0x7143), the dead apex (0xDEA1 / stream 0xDEA3); each jin / apex-subtree axis' own keep share
    // from Hash(seed ^ 0x71EE7u, axis start). Picks are weighted by base radius x length, never level 0, never inside or
    // around another pick (a broken limb holds no jin past its cut, a jin no broken limb). fit: the build's FitScale (the
    // radii and lengths are the built ones).
    internal static Breaks ChooseBreaks(LSkeleton skel, float fit, ShrubBuildSettings s, uint seed)
    {
        var none = new Breaks { apex = -1 };
        if ((!BreaksActive(s) && !HasSnag(skel)) || skel == null || skel.Segments.Count == 0) return none;
        int n = skel.Segments.Count;
        var endingAt = new int[skel.Nodes.Count];
        for (int i = 0; i < endingAt.Length; i++) endingAt[i] = -1;
        var parent = new int[n]; var level = new int[n]; var axisOf = new int[n]; var contChild = new int[n];
        var axisR0 = new float[n]; var axisLen = new float[n];
        float rs = 0.5f * s.radiusScale * fit;
        for (int i = 0; i < n; i++)
        {
            LSkeletonSegment g = skel.Segments[i];
            int p = g.From >= 0 && g.From < endingAt.Length ? endingAt[g.From] : -1;
            parent[i] = p; contChild[i] = -1;
            if (p >= 0 && skel.Segments[p].Depth == g.Depth && contChild[p] < 0)
            {
                contChild[p] = i; level[i] = level[p]; axisOf[i] = axisOf[p];
            }
            else
            {
                level[i] = p >= 0 ? level[p] + 1 : 0; axisOf[i] = i;
                axisR0[i] = p >= 0 ? Mathf.Max(s.minRadius, g.WidthTo * rs) * 1.06f : Mathf.Max(s.minRadius, g.WidthFrom * rs);
            }
            axisLen[axisOf[i]] += g.Length * fit;
            if (g.To >= 0 && g.To < endingAt.Length) endingAt[g.To] = i;
        }
        // the axis' parent axis (-1 root)
        int ParentAxis(int ax) => parent[ax] >= 0 ? axisOf[parent[ax]] : -1;
        bool Above(int ax, int anc) { for (int a = ax; a >= 0; a = ParentAxis(a)) if (a == anc) return true; return false; }
        var picked = new List<int>();
        bool Related(int ax) { foreach (int q in picked) if (Above(ax, q) || Above(q, ax)) return true; return false; }

        var cuts = new List<(int seg, float frac, bool broken)>();
        var dead = new bool[n];   // inside a dead subtree (the apex or a jin)
        int apex = -1;

        // the dead apex: the leader = the thickest root axis; dead from the first node at or above keep x its length
        if (s.deadApexChance > 0f && Hash01(Hash(seed, 0xDEA1u)) < s.deadApexChance)
        {
            int lead = -1;
            for (int i = 0; i < n; i++) if (axisOf[i] == i && parent[i] < 0 && (lead < 0 || axisR0[i] > axisR0[lead])) lead = i;
            if (lead >= 0)
            {
                var rng = new LRandom(Hash(seed, 0xDEA3u), 0xDEA3u);
                float keep = Mathf.Clamp(RangeOf(s.deadApexKeep, ref rng), 0.05f, 0.98f) * axisLen[lead];
                float acc = 0f;
                for (int c = lead; c >= 0; c = contChild[c])
                {
                    if (c != lead && acc >= keep) { apex = c; break; }
                    acc += skel.Segments[c].Length * fit;
                }
            }
        }
        // the dead fork snag (Task 7c): each J-marked lateral breaks at snagKeep of its length (jagged, own stream
        // 0x5AA6 + axis); it carries no foliage, so ShrubBuild's dead-stub rule turns it to dry wood from its base. Picked
        // first: no jin or broken limb is chosen inside or around it.
        var snags = new List<int>();
        foreach (LSkeletonMarker mk in skel.Markers)
        {
            if (mk.Symbol != SnagSymbol || mk.Node < 0 || mk.Node >= endingAt.Length) continue;
            int sg = endingAt[mk.Node];
            if (sg < 0) continue;
            int ax = axisOf[sg];
            if (parent[ax] < 0 || snags.Contains(ax)) continue;   // never the trunk itself
            var rs2 = new LRandom(Hash(seed, 0x5AA6u + (uint)ax), 0x5AA6u);
            float share = Mathf.Clamp(RangeOf(s.snagKeep, ref rs2), 0.05f, 0.98f);
            if (!CutAt(skel, fit, contChild, ax, share * axisLen[ax], axisR0[ax], out int cs, out float cf)) continue;
            snags.Add(ax); picked.Add(ax); cuts.Add((cs, cf, true));
        }
        // jins
        var jins = new List<int>();
        if (s.jinChance > 0f && Hash01(Hash(seed, 0x7141u)) < s.jinChance)
        {
            int count = Pick(s.jinPerTree, Hash(seed, 0x7142u));
            var rng = new LRandom(Hash(seed, 0x7143u), 0x7143u);
            for (int k = 0; k < count; k++)
            {
                int ax = PickBreakAxis(n, axisOf, level, axisR0, axisLen, Mathf.Clamp(s.jinMaxLevel, 1, 2), s.jinMinRadius,
                                       a => !Related(a) && !InApex(a), ref rng);
                if (ax < 0) break;
                picked.Add(ax); jins.Add(ax);
            }
        }
        // the apex's subtree and the jins' are dead
        bool InApex(int ax)
        {
            if (apex < 0) return false;
            // a lateral off the leader at or above the apex (or anything off one)
            for (int a = ax; a >= 0; a = ParentAxis(a))
            {
                int p = parent[a];
                if (p < 0) return false;
                if (axisOf[p] == axisOf[apex] && OnOrAbove(p, apex)) return true;
            }
            return false;
        }
        bool OnOrAbove(int seg, int from) { for (int c = from; c >= 0; c = contChild[c]) if (c == seg) return true; return false; }
        var jinSet = new HashSet<int>(jins);
        for (int i = 0; i < n; i++)
            dead[i] = (apex >= 0 && i == apex) || (axisOf[i] == i && jinSet.Contains(i)) || (parent[i] >= 0 && dead[parent[i]]);
        // every dead lateral axis (the jins, their sub-branches, the apex's branches) keeps its own jinKeep share
        float kLo = Mathf.Min(s.jinKeep.x, s.jinKeep.y), kHi = Mathf.Max(s.jinKeep.x, s.jinKeep.y);
        if (kLo < 0.999f)
            for (int i = 0; i < n; i++)
            {
                if (axisOf[i] != i || !dead[i] || parent[i] < 0) continue;   // the leader's apex keeps its length
                float share = Mathf.Clamp(Mathf.Lerp(kLo, kHi, Hash01(Hash(seed ^ 0x71EE7u, (uint)i))), 0.05f, 1f);
                if (share >= 0.999f) continue;
                if (CutAt(skel, fit, contChild, i, share * axisLen[i], axisR0[i], out int cs, out float cf)) cuts.Add((cs, cf, false));
            }
        // broken limbs: living axes only
        var broken = new List<int>();
        if (s.brokenChance > 0f && Hash01(Hash(seed, 0xB4E1u)) < s.brokenChance)
        {
            int count = Pick(s.brokenPerTree, Hash(seed, 0xB4E2u));
            var rng = new LRandom(Hash(seed, 0xB4E3u), 0xB4E3u);
            for (int k = 0; k < count; k++)
            {
                int ax = PickBreakAxis(n, axisOf, level, axisR0, axisLen, Mathf.Clamp(s.brokenMaxLevel, 1, 2), s.brokenMinRadius,
                                       a => !Related(a) && !dead[a], ref rng);
                if (ax < 0) break;
                float share = Mathf.Clamp(RangeOf(s.brokenKeep, ref rng), 0.02f, 0.98f);
                if (!CutAt(skel, fit, contChild, ax, share * axisLen[ax], axisR0[ax], out int cs, out float cf)) continue;
                picked.Add(ax); broken.Add(ax); cuts.Add((cs, cf, true));
            }
        }
        if (cuts.Count == 0 && jins.Count == 0 && apex < 0) return none;
        cuts.Sort((x, y) => x.seg.CompareTo(y.seg));
        var r = new Breaks
        {
            cutSeg = new int[cuts.Count], cutFrac = new float[cuts.Count], cutBroken = new bool[cuts.Count],
            brokenAxes = broken.ToArray(), jinAxes = jins.ToArray(), apex = apex, snagAxes = snags.ToArray(),
        };
        for (int k = 0; k < cuts.Count; k++) { r.cutSeg[k] = cuts[k].seg; r.cutFrac[k] = cuts[k].frac; r.cutBroken[k] = cuts[k].broken; }
        System.Array.Sort(r.brokenAxes); System.Array.Sort(r.jinAxes);
        return r;
    }

    // an axis start of level 1..maxLevel, base radius >= minR, weighted by r0 x length among those ok accepts; -1 none
    static int PickBreakAxis(int n, int[] axisOf, int[] level, float[] r0, float[] len, int maxLevel, float minR,
                             System.Func<int, bool> ok, ref LRandom rng)
    {
        float total = 0f;
        for (int i = 0; i < n; i++)
            if (axisOf[i] == i && level[i] >= 1 && level[i] <= maxLevel && r0[i] >= minR && len[i] > 1e-3f && ok(i)) total += r0[i] * len[i];
        float x = rng.NextFloat() * total;
        if (!(total > 0f)) return -1;
        int last = -1;
        for (int i = 0; i < n; i++)
        {
            if (!(axisOf[i] == i && level[i] >= 1 && level[i] <= maxLevel && r0[i] >= minR && len[i] > 1e-3f && ok(i))) continue;
            last = i;
            x -= r0[i] * len[i];
            if (x <= 0f) return i;
        }
        return last;
    }

    // Where `keep` metres along the axis from `start` ends: the segment and the share of it kept. A cut that would leave
    // a sliver (< half a radius) of its segment moves back to the previous node; the first segment keeps at least that.
    static bool CutAt(LSkeleton skel, float fit, int[] contChild, int start, float keep, float r, out int seg, out float frac)
    {
        seg = -1; frac = 1f;
        float acc = 0f; int prev = -1;
        for (int c = start; c >= 0; c = contChild[c])
        {
            float L = skel.Segments[c].Length * fit;
            if (acc + L >= keep)
            {
                float f = L > 1e-6f ? (keep - acc) / L : 1f;
                if (f * L < 0.5f * r)
                {
                    if (prev >= 0) { seg = prev; frac = 1f; }
                    else { seg = c; frac = Mathf.Clamp(L > 1e-6f ? 0.5f * r / L : 1f, 0.05f, 1f); }
                }
                else { seg = c; frac = Mathf.Clamp(f, 0.05f, 1f); }
                return !(frac >= 1f && contChild[seg] < 0);   // the axis' own end: nothing to cut
            }
            acc += L; prev = c;
        }
        return false;
    }

    // The dry wood an axis carries beyond its strips (Task 5): all of it (a jin, a dead stub, the dead apex's branches), or
    // from `from` metres along on toward the tip (the dead apex on the leader, the splintered end of a broken limb), the
    // boundary ragged round the axis (3 cosine harmonics of hashed phase: periodic, the same function on every LOD) with a
    // callus lip on the living side. Pre-twist angle space, like the strips.
    internal struct DeadZone
    {
        public bool on, all;
        public float from, band, ragged, lift;
        public float p1, p2, p3;   // harmonic phases
    }

    internal static DeadZone AllDead() => new DeadZone { on = true, all = true, band = 1f };

    internal static DeadZone DryFrom(float from, float band, float ragged, float lift, uint h) => new DeadZone
    {
        on = true, from = from, band = Mathf.Max(1e-4f, band), ragged = ragged, lift = Mathf.Clamp(lift, 0f, 0.5f),
        p1 = 6.2831853f * Hash01(Hash(h, 1u)), p2 = 6.2831853f * Hash01(Hash(h, 2u)), p3 = 6.2831853f * Hash01(Hash(h, 3u)),
    };

    // d of the dead zone at pre-twist angle ang and alongM (0 when off)
    internal static float DeadAmount(in DeadZone z, float ang, float alongM)
    {
        if (!z.on) return 0f;
        if (z.all) return 1f;
        float edge = z.from + z.ragged * (0.55f * Mathf.Cos(ang + z.p1) + 0.3f * Mathf.Cos(2f * ang + z.p2) + 0.15f * Mathf.Cos(3f * ang + z.p3));
        return Profile((edge - alongM) / z.band);
    }

    // radius multiplier of the dead zone: the callus lip on the living side only (the dry wood is not sunk: a jin is
    // thinned by jinThin instead); no lip where the strips already put dry wood or a lip
    internal static float DeadRadius(in DeadZone z, float dDead, float dStrips)
    {
        if (!z.on || z.all || dStrips >= CallusAt || dDead >= DryAt) return 1f;
        return RadiusFromAmount(dDead, 0f, z.lift);
    }

    // Wounds (Task 5): one strip on the parent per dead lateral (a jin, a dead stub) - a dry patch round its base under it,
    // pointed above it, running jinVein parent radii down the parent as a shari vein (the references' deadwood continuity:
    // a jin sits on a shari strip), its callus lip on the living bark round it. roots: sorted segment ids of the dead axis
    // starts (segs with the LOD0 side vectors written). Appended to the tree's strips (null + none = null).
    internal static Strip[] AddWounds(Strip[] strips, ShrubSegment[] segs, int[] cont, List<int> roots, ShrubBuildSettings s, uint seed)
    {
        if (roots == null || roots.Count == 0) return strips;
        var all = new List<Strip>();
        if (strips != null) all.AddRange(strips);
        ShrubGnarl.Field gf = default;
        bool twist = ShrubBuild.GnarlEnabled && ShrubGnarl.Active(s) && ShrubGnarl.MaxRate(s) != 0f;
        if (twist) gf = ShrubGnarl.Prepare(segs, cont, s, seed);
        foreach (int j in roots)
        {
            ShrubSegment c = segs[j];
            if (c.parent < 0) continue;
            ShrubSegment p = segs[c.parent];
            float at = c.wind.y, tA = Mathf.Clamp01(c.wind.w);
            float rP = Mathf.Max(1e-4f, Mathf.Lerp(p.axisRadius0.w, p.sideRadius1.w, tA)), rj = c.axisRadius0.w;
            Frame(p.sideRadius1, p.Axis, out Vector3 e1, out Vector3 e2);
            Vector3 dir = c.Axis;
            float phi = Mathf.Atan2(Vector3.Dot(dir, e2), Vector3.Dot(dir, e1));
            float theta = twist ? ShrubGnarl.TwistAt(in gf, segs, c.parent, tA, 0f) : 0f;
            float hw = Mathf.Clamp(1.25f * Mathf.Asin(Mathf.Clamp(rj / rP, 0f, 0.95f)), 0.12f, 2.2f);
            float cap = 1.6f * rj;
            float a1 = at + cap, a0 = at - cap - Mathf.Max(0f, s.jinVein) * rP;
            uint h = Hash(seed, 0x71A0u + (uint)j);
            all.Add(new Strip
            {
                axis = p.axisStart, angle0 = Wrap(phi - theta), halfWidth = hw, along0 = a0, along1 = a1,
                taper = Mathf.Max(1e-3f, cap),
                band = Mathf.Max(0.6f * hw, MinBand(s, p.level)),
                ragged = Mathf.Clamp01(s.shariRagged) * 0.35f * hw,
                raggedLength = Mathf.Max(0.02f, s.shariRaggedLength),
                depth = Mathf.Clamp(s.shariDepth, 0f, 0.5f), lift = Mathf.Clamp(s.callusLift, 0f, 0.5f),
                hash = h,
            });
        }
        return all.ToArray();
    }

    // the callus band's floor: SamplingSlots LOD0 ring steps of the axis level (a narrower lip falls between slots)
    static float MinBand(ShrubBuildSettings s, int level)
    {
        int[] t = s.ringSidesByLevel != null && s.ringSidesByLevel.Length > 0 ? s.ringSidesByLevel : new[] { 6 };
        int sides = Mathf.Clamp(t[Mathf.Min(level, t.Length - 1)], 3, 32);
        return SamplingSlots * 2f * Mathf.PI / sides;
    }

    // The strips on one axis (null: none).
    internal static Strip[] ForAxis(Strip[] all, int axis)
    {
        if (all == null) return null;
        int c = 0;
        foreach (Strip st in all) if (st.axis == axis) c++;
        if (c == 0) return null;
        var r = new Strip[c];
        c = 0;
        foreach (Strip st in all) if (st.axis == axis) r[c++] = st;
        return r;
    }

    // Damage 0 (bark) .. 1 (dry) of one strip at pre-twist angle ang (radians, segment frame) and alongM metres.
    internal static float Amount(in Strip st, float ang, float alongM)
    {
        if (!(alongM > st.along0 && alongM < st.along1)) return 0f;
        float env = Smooth01((alongM - st.along0) / st.taper) * Smooth01((st.along1 - alongM) / st.taper);
        if (env <= 0f) return 0f;
        // the two edges (left = +angle side, right = -angle side), each ragged by its own noise
        float rag = st.ragged * env;
        float eL = Mathf.Max(0f, st.halfWidth * env + rag * EdgeNoise(st.hash, alongM / st.raggedLength));
        float eR = Mathf.Max(0f, st.halfWidth * env + rag * EdgeNoise(st.hash ^ 0x9E3779B9u, alongM / st.raggedLength));
        float x;
        const float TwoPi = 2f * Mathf.PI;
        if (eL + eR >= TwoPi) x = -1f;
        else
        {
            float dl = Wrap(ang - st.angle0);               // (-pi, pi]
            if (dl <= eL && dl >= -eR) x = -Mathf.Min(eL - dl, dl + eR) / st.band;      // inside the dry arc
            else
            {
                float p = dl < 0f ? dl + TwoPi : dl;          // [0, 2 pi): the bark arc is (eL, 2 pi - eR)
                x = Mathf.Min(p - eL, TwoPi - eR - p) / st.band;
            }
        }
        return Profile(x);
    }

    // d of the edge distance x (in bands; < 0 inside the dry wood)
    static float Profile(float x)
    {
        if (x >= 1f) return 0f;
        if (x < 0f) return 0.5f + 0.5f * Smooth01(-x / 0.5f);
        return 0.5f * (1f - Smooth01(x));
    }

    // The radius multiplier of one strip at (ang, alongM): the sunk core, the rolled lip.
    internal static float RadiusScale(in Strip st, float ang, float alongM) => RadiusFromAmount(Amount(in st, ang, alongM), st.depth, st.lift);

    // The radius multiplier of a combined damage d.
    internal static float RadiusFromAmount(float d, float depth, float lift)
    {
        if (d <= 0f) return 1f;
        if (d >= DryAt) return 1f - depth * Smooth01((d - DryAt) / (1f - DryAt));
        float u = d / DryAt;
        float b = 4f * u * (1f - u);
        return 1f + lift * b * b;
    }

    // max over the strips (sts non-null)
    internal static float AmountMax(Strip[] sts, float ang, float alongM)
    {
        float d = 0f;
        for (int i = 0; i < sts.Length; i++) d = Mathf.Max(d, Amount(in sts[i], ang, alongM));
        return d;
    }

    internal static float RadiusAt(Strip[] sts, float ang, float alongM) =>
        RadiusFromAmount(AmountMax(sts, ang, alongM), sts[0].depth, sts[0].lift);

    // the pre-twist frame of a ring: the segment's side vector made perpendicular to T, e2 = T x e1 (ShrubGnarl.Frame)
    internal static void Frame(Vector3 side, Vector3 T, out Vector3 e1, out Vector3 e2)
    {
        e1 = side - T * Vector3.Dot(side, T);
        if (e1.sqrMagnitude < 1e-8f) e1 = Vector3.Cross(T, Mathf.Abs(T.x) < 0.9f ? Vector3.right : Vector3.up);
        e1.Normalize();
        e2 = Vector3.Cross(T, e1);
    }

    // the pre-twist angle of direction dir (perpendicular to T) in that frame
    internal static float AngleOf(Vector3 side, Vector3 T, Vector3 dir)
    {
        Frame(side, T, out Vector3 e1, out Vector3 e2);
        return Mathf.Atan2(Vector3.Dot(dir, e2), Vector3.Dot(dir, e1));
    }

    // 2-octave smooth value noise in -1..1
    static float EdgeNoise(uint h, float x)
    {
        float o = 37f * Hash01(Hash(h, 0x5A44u));
        return (2f * Value(h, x + o) - 1f) * 0.67f + (2f * Value(h ^ 0x51ED27u, 2.13f * x + o) - 1f) * 0.33f;
    }

    static float Value(uint h, float x)
    {
        float fl = Mathf.Floor(x), f = x - fl;
        int i = (int)fl;
        float a = Hash01(Hash(h, (uint)i)), b = Hash01(Hash(h, (uint)(i + 1)));
        return a + (b - a) * (f * f * (3f - 2f * f));
    }

    static float Smooth01(float x)
    {
        if (x <= 0f) return 0f;
        if (x >= 1f) return 1f;
        return x * x * (3f - 2f * x);
    }

    static float Wrap(float a)
    {
        const float TwoPi = 2f * Mathf.PI;
        a -= TwoPi * Mathf.Floor((a + Mathf.PI) / TwoPi);
        return a;   // [-pi, pi)
    }

    static float Wrap2Pi(float a) => a - 2f * Mathf.PI * Mathf.Floor(a / (2f * Mathf.PI));

    static float RangeOf(Vector2 r, ref LRandom rng) => rng.Range(Mathf.Min(r.x, r.y), Mathf.Max(r.x, r.y));

    static int Pick(Vector2Int range, uint h)
    {
        int lo = Mathf.Max(0, Mathf.Min(range.x, range.y)), hi = Mathf.Max(lo, Mathf.Max(range.x, range.y));
        return lo + Mathf.Min(hi - lo, (int)(Hash01(h) * (hi - lo + 1)));
    }

    static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }

    static float Hash01(uint h) => (h >> 8) * (1f / 16777216f);
}
