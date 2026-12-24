using System;
using UnityEngine;

// Clump cards (GPU trees plan 2026-12-23 Task 7b; research docs/research/2026-12-23-foliage-clumps-research.md §4): the
// CPU mirror of a card as Shrub.shader ShrubClumpVertex draws it, and the checks TreeTests (Clump_*) and the offline
// harness (Tools~/PlantGates/shrub, "clumps:" row) share. Plain C#, no GPU.
//   CardCentre / CardPoint   a card's centre and a point of it (the shader's grid ids, x, y in [-0.5, 0.5]) at a wind
//                            state (null: rest), a grow and a turn toward an eye (0: the pad's tangent plane)
//   PadCoverage              per volume: (opaque card area + loose leaf area) / the volume's ellipsoid surface
//   Check                    coverage per pad, every card point inside its cull sphere (rest, a gusting 30 m/s, grow
//                            1 and the far grow, turned or not), the card on a twig of its own volume, the far cover held
// Task 7c: the same for frond cards (ShrubCardKind.Frond, the pines: FrondPoint = ShrubFrondVertex; cover per pad over its
// plane area pi rx rz) and the merged crown's cards (ShrubCardKind.Crown, the oak: the clump card's geometry; cover over the
// crown surface's area, ShrubData.CrownArea; no card farther than MaxCrownOffset from its twig point: no floaters).
public static class ShrubClumps
{
    // Task 7c: a frond pad must reach this share of the cover the build aimed at (ShrubData.CardCoverTarget)
    public const float MinFrondShare = 0.9f;
    // Task 7c: the merged crown's cards: this share of the aimed cover over the crown's area, and no card centre farther
    // than this from the twig point it rides (a floater: a lobe with no wood under it)
    public const float MinCrownShare = 0.9f, MaxCrownOffset = 1.6f;

    // Task 7c: a frond card's length (its width = FrondAspect x it), from the record
    public static float FrondLength(ShrubData d, in ShrubLeaf c)
    {
        Vector3 off = RestCentre(d, c) - d.Segments[c.Segment].PointAt(c.T);
        return ShrubLeafShapes.FrondLength(c.BladeLength, off.magnitude);
    }

    // a card's own (unthinned, ungrown) area, m^2, whatever its kind
    public static float CardArea(ShrubData d, in ShrubLeaf c)
    {
        if (ShrubCardKinds.FrondLike(d.CardKind)) { float L = FrondLength(d, c); return ShrubLeafShapes.FrondAspect * L * L; }
        float h = HalfSize(d, c);
        return 4f * h * h;
    }

    // A point of a frond card (= Shrub.shader ShrubFrondVertex): x in +-FrondAspect / 2, y in 0..1 (base .. tip), grown
    // about the base, turned toward eye by bb about its spine, folded by fold and sagging by the record's droop.
    public static Vector3 FrondPoint(ShrubData d, ShrubWindModel.State st, in ShrubLeaf c, float x, float y, float grow, Vector3 eye, float bb, float fold)
    {
        Vector3 b = CardCentre(d, st, c);
        Vector4 q = FrameAt(st, c.Segment, c.T);
        Vector3 A = ShrubWindModel.QRotate(q, c.Tip), N0 = ShrubWindModel.QRotate(q, c.Normal), N = N0;
        if (bb > 0f)
        {
            Vector3 V = (eye - b).normalized;
            float nv = Vector3.Dot(N, V);
            N += V * (2f * bb * Mathf.Clamp(nv * 4f, -1f, 1f));
        }
        N -= A * Vector3.Dot(N, A);
        N = N.sqrMagnitude > 1e-10f ? N.normalized : N0;
        Vector3 X = Vector3.Cross(N, A);
        float L = FrondLength(d, c) * grow, W = ShrubLeafShapes.FrondAspect * L;
        float droop = ShrubLeafShapes.FrondDroop(c.Hash16);
        return b + A * (y * L) + X * (x * L) - N * (fold * W * Mathf.Abs(x) * (2f / ShrubLeafShapes.FrondAspect)) - Vector3.up * (droop * L * y * y);
    }
    // a loose leaf's area in blade lengths squared (as ShrubBuild.BuildCores' shell cover)
    public const float LeafAreaPerL2 = 0.5f;
    // the per-pad cover the build must reach (research §4.1.6)
    public const float MinPadCoverage = 1.5f;

    public static float HalfSize(ShrubData d, in ShrubLeaf c)
    {
        Vector3 off = RestCentre(d, c) - d.Segments[c.Segment].PointAt(c.T);
        return ShrubLeafShapes.ClumpHalfSize(c.BladeLength, off.magnitude);
    }

    public static Vector3 RestCentre(ShrubData d, in ShrubLeaf c) => d.Volumes[c.Volume].AttachPoint + c.localPos;

    static Vector4 FrameAt(ShrubWindModel.State st, int seg, float t) =>
        st != null ? ShrubWindModel.QNlerp(st.frames[seg].q0, st.frames[seg].q1, t) : ShrubWindModel.QIdentity;

    // The moved twig point the card rides (the cull sphere's centre) and the card centre.
    public static Vector3 TwigPoint(ShrubData d, ShrubWindModel.State st, in ShrubLeaf c)
    {
        var sg = d.Segments[c.Segment];
        Vector3 rest = sg.PointAt(c.T);
        return st != null ? ShrubWindModel.MovePoint(st.frames[c.Segment], sg, c.T, rest) : rest;
    }

    public static Vector3 CardCentre(ShrubData d, ShrubWindModel.State st, in ShrubLeaf c)
    {
        Vector3 off = RestCentre(d, c) - d.Segments[c.Segment].PointAt(c.T);
        return TwigPoint(d, st, c) + ShrubWindModel.QRotate(FrameAt(st, c.Segment, c.T), off);
    }

    // A point of the card: x, y in [-0.5, 0.5] (ShrubCardVertexXY - (0, 0.5)), grow about the centre, turned toward eye
    // by bb (the shader's N + V 2 bb clamp(4 n.v)), bent back by bend x 2 (x^2 + y^2) x grow.
    public static Vector3 CardPoint(ShrubData d, ShrubWindModel.State st, in ShrubLeaf c, float x, float y, float grow, Vector3 eye, float bb)
    {
        Vector3 centre = CardCentre(d, st, c);
        Vector4 q = FrameAt(st, c.Segment, c.T);
        Vector3 Y = ShrubWindModel.QRotate(q, c.Tip), N = ShrubWindModel.QRotate(q, c.Normal);
        if (bb > 0f)
        {
            Vector3 V = (eye - centre).normalized;
            float nv = Vector3.Dot(N, V);
            N = (N + V * (2f * bb * Mathf.Clamp(nv * 4f, -1f, 1f))).normalized;
        }
        Y = (Y - N * Vector3.Dot(Y, N)).normalized;
        Vector3 X = Vector3.Cross(N, Y);
        float side = 2f * HalfSize(d, c) * grow;
        return centre + X * (x * side) + Y * (y * side) - N * (c.PetioleLength * grow * 2f * (x * x + y * y));
    }

    // (opaque card area + loose leaf area) / the card shell's surface (the pad ellipsoid x ShrubBuild.ClumpShellRadius), per volume
    public static float[] PadCoverage(ShrubData d, ShrubBuildSettings s)
    {
        int nv = d.Volumes.Length;
        var area = new float[nv];
        if (ShrubCardKinds.FrondLike(d.CardKind))
        {
            // Task 7c: opaque frond area per pad over its plane area (pi rx rz), cards only (the build's own measure)
            float ff = Mathf.Clamp(s.frondFill, 0.1f, 1f);
            foreach (var c in d.Cards) area[c.Volume] += CardArea(d, c) * ff;
            for (int v = 0; v < nv; v++) area[v] /= Math.Max(1e-6f, Mathf.PI * d.Volumes[v].radii.x * d.Volumes[v].radii.z);
            return area;
        }
        float fill = Mathf.Clamp(s.clumpCardFill, 0.1f, 1f);
        foreach (var c in d.Cards) { float h = HalfSize(d, c); area[c.Volume] += 4f * h * h * fill; }
        foreach (var l in d.Leaves) area[l.Volume] += LeafAreaPerL2 * l.BladeLength * l.BladeLength;
        for (int v = 0; v < nv; v++)
        {
            Vector3 r = d.Volumes[v].radii * ShrubBuild.ClumpShellRadius;
            const float p = 1.6075f;
            float ab = Mathf.Pow(r.x * r.y, p), ac = Mathf.Pow(r.x * r.z, p), bc = Mathf.Pow(r.y * r.z, p);
            area[v] /= Math.Max(1e-6f, 4f * Mathf.PI * Mathf.Pow((ab + ac + bc) / 3f, 1f / p));
        }
        return area;
    }

    // Cards-only cover of the whole crown after the card thinning at distance dist (kept = rank < keep, each grown by
    // grow^2), over the unthinned cards' cover: the far crown keeps its cover while this stays ~1.
    public static float ThinnedCover(ShrubData d, float keep)
    {
        float grow = ShrubTreeScale.Grow(keep), all = 0f, kept = 0f;
        foreach (var c in d.Cards)
        {
            float a = CardArea(d, c);
            all += a;
            if (c.Rank < keep) kept += a * grow * grow;
        }
        return all > 0f ? kept / all : 1f;
    }

    public struct Stats
    {
        public int cards, volumes, outside, offTwig, nan, floaters;
        public float minCover, meanCover, worstOut, farCover, minFarPad, need, maxOffset;
        public ShrubCardKind kind;
        public bool cloud;   // Task 7j: cloud clumps (the crown-style cover row)
        public override string ToString() =>
            $"{kind} cards {cards} on {volumes} volumes | " + (kind == ShrubCardKind.Crown || cloud
                ? $"crown cover {meanCover:F2} (>= {need:F2}) max offset {maxOffset:F2} m floaters {floaters}"
                : $"pad cover min {minCover:F2} mean {meanCover:F2} (>= {need:F2})")
            + $" | outside cull {outside} worst {worstOut * 1000f:F2} mm | off its twigs {offTwig} | NaN {nan} | far cover (keep {ShrubTreeScale.CardKeepFar}) x{farCover:F3}, worst pad x{minFarPad:F2}";
    }

    // null = pass. Wind: a gusting 30 m/s for 3 s (as the oak's InstanceBoundsHoldWindPose). Points: the near grid (5 x 3)
    // corners and edge middles, at grow 1 and the far grow, flat and turned fully toward an eye off the crown.
    public static string Check(ShrubData d, ShrubBuildSettings s, out Stats st)
    {
        st = new Stats { cards = d.Cards.Length, volumes = d.Volumes.Length, minCover = float.MaxValue, minFarPad = float.MaxValue, kind = d.CardKind, cloud = d.CloudClumps };
        if (d.Cards.Length == 0) return "no cards";
        string fail = null;
        if (d.CardKind == ShrubCardKind.Crown || d.CloudClumps)
        {
            // Task 7c merged crown: the cover over the whole crown surface; no floating card. Task 7j cloud clumps: the same
            // over the clump field's surface, with the frond fill, the skin's expected share (cloudShell) of the tufts
            float a = 0f, fill = Mathf.Clamp(d.CloudClumps ? s.frondFill : s.clumpCardFill, 0.1f, 1f);
            foreach (var c in d.Cards)
            {
                a += CardArea(d, c) * fill;
                float off = (RestCentre(d, c) - d.Segments[c.Segment].PointAt(c.T)).magnitude;
                st.maxOffset = Math.Max(st.maxOffset, off);
                if (off > MaxCrownOffset) st.floaters++;
            }
            if (d.CloudClumps) a *= Mathf.Clamp(s.cloudShell, 0.3f, 1f);
            st.meanCover = st.minCover = a / Math.Max(1e-6f, d.CrownArea);
            st.need = MinCrownShare * d.CardCoverTarget;
            if (st.meanCover < st.need) fail ??= $"the crown covered x{st.meanCover:F2} < {st.need:F2}";
            if (st.floaters > 0) fail ??= $"{st.floaters} cards over {MaxCrownOffset} m from their twig (floaters)";
        }
        else
        {
            float[] cov = PadCoverage(d, s);
            float sum = 0f;
            for (int v = 0; v < cov.Length; v++) { st.minCover = Math.Min(st.minCover, cov[v]); sum += cov[v]; }
            st.meanCover = sum / Math.Max(1, cov.Length);
            st.need = ShrubCardKinds.FrondLike(d.CardKind) ? MinFrondShare * d.CardCoverTarget : MinPadCoverage;
            if (st.minCover < st.need) fail ??= $"a pad covered x{st.minCover:F2} < {st.need:F2}";
        }

        ShrubWindModel.SegmentVolumes(d, out int[] segVol, out _);
        foreach (var c in d.Cards)
            if (c.Segment < 0 || c.Segment >= d.Segments.Length || segVol[c.Segment] != c.Volume) st.offTwig++;
        if (st.offTwig > 0) fail ??= $"{st.offTwig} cards not on a twig of their volume";

        var wind = ShrubWindModel.CreateState(d);
        const float dt = 1f / 60f;
        ShrubWindModel.Step(d, wind, x => Vector4.zero, dt, 0f, true);
        for (int k = 0; k < 180; k++) { float tt = k * dt; ShrubWindModel.Step(d, wind, x => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + x.x)), 0f, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false); }
        float farGrow = ShrubTreeScale.Grow(ShrubTreeScale.CardKeepFar);
        Vector3 eye = d.Crown.center + new Vector3(30f, 2f, 10f);
        bool frond = ShrubCardKinds.FrondLike(d.CardKind);
        float fold = Mathf.Clamp(s.frondFold, 0f, 0.5f), hw = 0.5f * ShrubLeafShapes.FrondAspect;
        float[] xs = frond ? new[] { -hw, 0f, hw } : new[] { -0.5f, 0f, 0.5f }, ys = frond ? new[] { 0f, 0.5f, 1f } : new[] { -0.5f, 0f, 0.5f };
        foreach (var state in new[] { null, wind })
            foreach (var c in d.Cards)
                foreach (float g in new[] { 1f, farGrow })
                    foreach (float bb in new[] { 0f, 1f })
                    {
                        Vector3 b = TwigPoint(d, state, c);
                        float r = (c.PetioleLength + c.BladeLength) * g + ShrubLeafShapes.CullPad;
                        foreach (float x in xs) foreach (float y in ys)
                        {
                            Vector3 p = frond ? FrondPoint(d, state, c, x, y, g, eye, bb, fold) : CardPoint(d, state, c, x, y, g, eye, bb);
                            if (float.IsNaN(p.x + p.y + p.z)) { st.nan++; continue; }
                            float o = (p - b).magnitude - r;
                            if (o > 0f) { st.outside++; st.worstOut = Math.Max(st.worstOut, o); }
                        }
                    }
        if (st.nan > 0) fail ??= st.nan + " NaN card points";
        if (st.outside > 0) fail ??= $"{st.outside} card points outside the cull sphere (worst {st.worstOut * 1000f:F2} mm)";

        // far cover: the whole crown and the worst pad (cards only) at the end of the card thinning
        float keep = ShrubTreeScale.CardKeepFar, grow = ShrubTreeScale.Grow(keep);
        st.farCover = ThinnedCover(d, keep);
        var all = new float[d.Volumes.Length]; var kept = new float[d.Volumes.Length];
        foreach (var c in d.Cards) { float a = CardArea(d, c); all[c.Volume] += a; if (c.Rank < keep) kept[c.Volume] += a * grow * grow; }
        for (int v = 0; v < all.Length; v++) if (all[v] > 0f) st.minFarPad = Math.Min(st.minFarPad, kept[v] / all[v]);
        if (st.farCover < 0.9f) fail ??= $"far crown keeps x{st.farCover:F2} of its card cover";
        return fail;
    }
}
