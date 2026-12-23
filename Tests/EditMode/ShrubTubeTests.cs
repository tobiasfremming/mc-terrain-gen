using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Bark tubes (shrub GPU system plan, Task 6): ShrubTubeCpu, the CPU mirror of Shrub.shader _SHRUB_TUBE, against the
    // swept LOD0 bark mesh (ShrubBuild.SweepBark). Seed 11, the hazel species asset's build settings. The look (collars,
    // seam, ovality, normals) is the user's F3 A/B pass.
    public class ShrubTubeTests
    {
        const string SpeciesPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";
        const uint Seed = 11u;

        static ShrubSpecies Species()
        {
            var s = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(SpeciesPath);
            Assert.That(s, Is.Not.Null, SpeciesPath);
            return s;
        }

        static ShrubBuildSettings Settings(ShrubSpecies sp) => sp.build ?? new ShrubBuildSettings();

        static void Release(ShrubData d)
        {
            if (d == null) return;
            if (d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        // Every ring of the LOD0 mesh (a run of sides + 1 vertices with one UV1 (segment, t) and one UV0.y; the seam
        // duplicate dropped, tip caps (girth 0) skipped): its vertex mean against RingAt's centre, its mean vertex distance
        // against RingAt's radius (ovality averages out for >= 3 sides). The sunk start ring of an axis (UV0.y below the
        // segment's arc) against StartRingAt. The seam angle is not compared (SweepAxis transports it ring to ring, the tube
        // projects the recorded side per ring).
        [Test]
        public void Tube_RingsMatchSweepBark()
        {
            ShrubSpecies sp = Species();
            ShrubBuildSettings s = Settings(sp);
            ShrubData d = ShrubBuild.Build(sp, Seed);
            try
            {
                Assert.That(d.Tubes, Is.Not.Null.And.Not.Empty, "tubes built");
                ShrubBarkGeometry g = d.BarkGeometry;
                int n = g.Positions.Length, rings = 0, sunkRings = 0;
                float worstC = 0f, worstR = 0f;
                string worstAt = "";
                int i = 0;
                while (i < n)
                {
                    if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }   // tip cap
                    int j = i + 1;
                    // xyz only: UV1.w (bark damage, Task 4) varies round a ring
                    while (j < n && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y && g.Uv1[j].z == g.Uv1[i].z && g.Uv0[j].y == g.Uv0[i].y && ShrubBarkGeometry.IsRingVertex(g.Uv0[j])) j++;
                    int run = j - i, sides = run - 1;
                    Assert.That(sides, Is.GreaterThanOrEqualTo(3), "ring run at vertex " + i);
                    Vector3 mean = Vector3.zero;
                    for (int k = 0; k < sides; k++) mean += g.Positions[i + k];
                    mean /= sides;
                    float rMean = 0f;
                    for (int k = 0; k < sides; k++) rMean += (g.Positions[i + k] - mean).magnitude;
                    rMean /= sides;

                    int seg = (int)(g.Uv1[i].x + 0.5f);
                    float t = g.Uv1[i].y;
                    ShrubSegment sg = d.Segments[seg];
                    bool sunk = g.Uv0[i].y < sg.wind.y + t * sg.Length - 1e-5f;
                    Vector3 c; float r;
                    if (sunk) { ShrubTubeCpu.StartRingAt(d, s, seg, null, out c, out _, out r); sunkRings++; }
                    else ShrubTubeCpu.RingAt(d, s, seg, t, null, out c, out _, out r);
                    float ec = (c - mean).magnitude, er = Mathf.Abs(r - rMean);
                    if (ec > worstC || er > worstR) worstAt = $"segment {seg} t {t} sunk {sunk}";
                    worstC = Mathf.Max(worstC, ec);
                    worstR = Mathf.Max(worstR, er);
                    rings++;
                    i = j;
                }
                Assert.That(rings, Is.GreaterThan(100), "rings compared");
                Assert.That(sunkRings, Is.GreaterThan(10), "sunk start rings compared");
                Assert.That(worstC, Is.LessThan(1e-4f), "ring centre vs the mesh ring's vertex mean (m), worst at " + worstAt);
                Assert.That(worstR, Is.LessThan(1e-4f), "ring radius vs the mesh ring's mean vertex distance (m), worst at " + worstAt);
            }
            finally { Release(d); }
        }

        // A strand that does not start its axis begins with the previous strand's last ring: the same points, bit for
        // bit (==), at rest and after 1 s of 20 m/s wind through ShrubWindModel, in every bin.
        [Test]
        public void Tube_JointsBitEqual()
        {
            ShrubSpecies sp = Species();
            ShrubBuildSettings s = Settings(sp);
            ShrubData d = ShrubBuild.Build(sp, Seed);
            try
            {
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                for (int k = 0; k < 60; k++) ShrubWindModel.Step(d, st, p => new Vector4(20f, 0f, 0f, 0.5f), dt, k * dt, false);
                Assert.That(st.frames[d.Segments.Length - 1].q1, Is.Not.EqualTo(ShrubWindModel.QIdentity), "the wind moved the twigs");

                int joints = 0;
                for (int ti = 1; ti < d.Tubes.Length; ti++)
                {
                    ShrubTube tb = d.Tubes[ti];
                    if (tb.FirstOfAxis) continue;
                    ShrubTube before = d.Tubes[ti - 1];
                    Assert.That(before.axisStart, Is.EqualTo(tb.axisStart), "strands of one axis are consecutive (" + ti + ")");
                    Assert.That(before.Segment(before.Count - 1), Is.EqualTo(tb.Prev), "prev = the previous strand's last segment");
                    for (int bin = 0; bin < ShrubTubeCpu.Bins; bin++)
                    {
                        int R = ShrubTubeCpu.BinRingsPerSegment[bin], S = ShrubTubeCpu.BinSides[bin];
                        for (int side = 0; side <= S; side++)
                            foreach (var state in new[] { null, st })
                            {
                                Vector3 a = ShrubTubeCpu.RingPoint(d, s, ti, 0, side, bin, state);
                                Vector3 b = ShrubTubeCpu.RingPoint(d, s, ti - 1, before.Count * R, side, bin, state);
                                Assert.That(a.x == b.x && a.y == b.y && a.z == b.z, Is.True,
                                    $"joint of strand {ti} bin {bin} side {side} {(state == null ? "rest" : "wind")}: {a:F7} vs {b:F7}");
                            }
                    }
                    joints++;
                }
                Assert.That(joints, Is.GreaterThan(5), "joints tested");
            }
            finally { Release(d); }
        }

        // CSTubeCull's strand box (the moved centreline end points grown by maxRadius) holds every ring point at rest and
        // after 3 s of a gusting 30 m/s, so a strand is never culled while a part of it is on screen.
        [Test]
        public void Tube_BoxHoldsWindPose()
        {
            ShrubSpecies sp = Species();
            ShrubBuildSettings s = Settings(sp);
            ShrubData d = ShrubBuild.Build(sp, Seed);
            try
            {
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                for (int k = 0; k < 180; k++)
                {
                    float tt = k * dt;
                    ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), 0f, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false);
                }
                foreach (var state in new[] { null, st })
                    for (int ti = 0; ti < d.Tubes.Length; ti++)
                    {
                        ShrubTube tb = d.Tubes[ti];
                        var lo = new Vector3(1e9f, 1e9f, 1e9f);
                        Vector3 hi = -lo;
                        for (int k = 0; k < tb.Count; k++)
                        {
                            int sg = tb.Segment(k);
                            ShrubSegment g = d.Segments[sg];
                            Vector3 pv = state == null ? g.Pivot : state.frames[sg].pivot;
                            lo = Vector3.Min(lo, pv); hi = Vector3.Max(hi, pv);
                            if (k + 1 < tb.Count) continue;
                            Vector3 e = state == null ? g.End : ShrubWindModel.MovePoint(state.frames[sg], g, 1f, g.End);
                            lo = Vector3.Min(lo, e); hi = Vector3.Max(hi, e);
                        }
                        var pad = new Vector3(tb.maxRadius, tb.maxRadius, tb.maxRadius);
                        lo -= pad; hi += pad;
                        for (int bin = 0; bin < 2; bin++)
                        {
                            int R = ShrubTubeCpu.BinRingsPerSegment[bin], S = ShrubTubeCpu.BinSides[bin];
                            for (int ring = 0; ring <= tb.Count * R; ring++)
                                for (int side = 0; side < S; side++)
                                {
                                    Vector3 p = ShrubTubeCpu.RingPoint(d, s, ti, ring, side, bin, state);
                                    bool inside = p.x >= lo.x && p.y >= lo.y && p.z >= lo.z && p.x <= hi.x && p.y <= hi.y && p.z <= hi.z;
                                    Assert.That(inside, Is.True, $"strand {ti} bin {bin} ring {ring} side {side} {(state == null ? "rest" : "wind")}: {p:F4} outside {lo:F4}..{hi:F4}");
                                }
                        }
                    }
            }
            finally { Release(d); }
        }

        // Leaves sit on the tube centreline: every leaf's petiole base (ShrubWindModel.LeafBase, rest) within 2 mm of
        // RingAt(leaf segment, leaf t).centre (leaves ride volume twigs, which are straight).
        [Test]
        public void Tube_LeafBasesOnCentreline()
        {
            ShrubSpecies sp = Species();
            ShrubBuildSettings s = Settings(sp);
            ShrubData d = ShrubBuild.Build(sp, Seed);
            try
            {
                var st = ShrubWindModel.CreateState(d);   // rest frames
                float worst = 0f;
                foreach (ShrubLeaf l in d.Leaves)
                {
                    Vector3 b = ShrubWindModel.LeafBase(d, st, l);
                    ShrubTubeCpu.RingAt(d, s, l.Segment, l.T, null, out Vector3 c, out _, out _);
                    worst = Mathf.Max(worst, (b - c).magnitude);
                }
                Assert.That(d.Leaves.Length, Is.GreaterThan(100));
                Assert.That(worst, Is.LessThan(0.002f), "leaf base vs tube centreline (m)");
            }
            finally { Release(d); }
        }
    }
}
