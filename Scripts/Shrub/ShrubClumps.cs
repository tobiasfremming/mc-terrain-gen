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
public static class ShrubClumps
{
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
            float h = HalfSize(d, c), a = 4f * h * h;
            all += a;
            if (c.Rank < keep) kept += a * grow * grow;
        }
        return all > 0f ? kept / all : 1f;
    }

    public struct Stats
    {
        public int cards, volumes, outside, offTwig, nan;
        public float minCover, meanCover, worstOut, farCover, minFarPad;
        public override string ToString() =>
            $"cards {cards} on {volumes} volumes | pad cover min {minCover:F2} mean {meanCover:F2} (>= {MinPadCoverage}) | outside cull {outside} worst {worstOut * 1000f:F2} mm | off its twigs {offTwig} | NaN {nan} | far cover (keep {ShrubTreeScale.CardKeepFar}) x{farCover:F3}, worst pad x{minFarPad:F2}";
    }

    // null = pass. Wind: a gusting 30 m/s for 3 s (as the oak's InstanceBoundsHoldWindPose). Points: the near grid (5 x 3)
    // corners and edge middles, at grow 1 and the far grow, flat and turned fully toward an eye off the crown.
    public static string Check(ShrubData d, ShrubBuildSettings s, out Stats st)
    {
        st = new Stats { cards = d.Cards.Length, volumes = d.Volumes.Length, minCover = float.MaxValue, minFarPad = float.MaxValue };
        if (d.Cards.Length == 0) return "no cards";
        string fail = null;
        float[] cov = PadCoverage(d, s);
        float sum = 0f;
        for (int v = 0; v < cov.Length; v++) { st.minCover = Math.Min(st.minCover, cov[v]); sum += cov[v]; }
        st.meanCover = sum / Math.Max(1, cov.Length);
        if (st.minCover < MinPadCoverage) fail ??= $"a pad covered x{st.minCover:F2} < {MinPadCoverage}";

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
        float[] xs = { -0.5f, 0f, 0.5f }, ys = { -0.5f, 0f, 0.5f };
        foreach (var state in new[] { null, wind })
            foreach (var c in d.Cards)
                foreach (float g in new[] { 1f, farGrow })
                    foreach (float bb in new[] { 0f, 1f })
                    {
                        Vector3 b = TwigPoint(d, state, c);
                        float r = (c.PetioleLength + c.BladeLength) * g + ShrubLeafShapes.CullPad;
                        foreach (float x in xs) foreach (float y in ys)
                        {
                            Vector3 p = CardPoint(d, state, c, x, y, g, eye, bb);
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
        foreach (var c in d.Cards) { float h = HalfSize(d, c), a = 4f * h * h; all[c.Volume] += a; if (c.Rank < keep) kept[c.Volume] += a * grow * grow; }
        for (int v = 0; v < all.Length; v++) if (all[v] > 0f) st.minFarPad = Math.Min(st.minFarPad, kept[v] / all[v]);
        if (st.farCover < 0.9f) fail ??= $"far crown keeps x{st.farCover:F2} of its card cover";
        return fail;
    }
}
