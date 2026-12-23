using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // ShrubBuild: the hazel species asset, one seed per test. Shape is the
    // user's call (look checklist in the task report); these pin the contracts
    // the renderer relies on.
    public class ShrubBuildTests
    {
        const string SpeciesPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";

        static ShrubSpecies Species()
        {
            var s = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(SpeciesPath);
            Assert.That(s, Is.Not.Null, SpeciesPath);
            Assert.That(s.grammar, Is.Not.Null, "species grammar");
            Assert.That(s.grammar.IsValid, Is.True, "grammar parses");
            return s;
        }

        static ShrubData BuildOnce(uint seed)
        {
            ShrubData d = ShrubBuild.Build(Species(), seed);
            Assert.That(d.Truncated, Is.False, "rewriter truncated");
            Assert.That(d.Segments.Length, Is.GreaterThan(50));
            Assert.That(d.Volumes.Length, Is.GreaterThan(10));
            return d;
        }

        static void Release(ShrubData d)
        {
            if (d != null && d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d != null && d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        [Test]
        public void Build_Deterministic()
        {
            ShrubData a = BuildOnce(23u), b = BuildOnce(23u);
            try
            {
                CollectionAssert.AreEqual(a.Segments, b.Segments, "segments");
                CollectionAssert.AreEqual(a.DepthStart, b.DepthStart, "depth ranges");
                CollectionAssert.AreEqual(a.Volumes, b.Volumes, "volumes");
                CollectionAssert.AreEqual(a.Leaves, b.Leaves, "leaves");
                CollectionAssert.AreEqual(a.BarkGeometry.Positions, b.BarkGeometry.Positions, "bark positions");
                CollectionAssert.AreEqual(a.BarkGeometry.Uv1, b.BarkGeometry.Uv1, "bark segment ids");
                CollectionAssert.AreEqual(a.BarkGeometry.Indices, b.BarkGeometry.Indices, "bark indices");
            }
            finally { Release(a); Release(b); }
        }

        [Test]
        public void Build_VolumesAttachToSegments()
        {
            ShrubData d = BuildOnce(37u);
            try
            {
                for (int v = 0; v < d.Volumes.Length; v++)
                {
                    ShrubLeafVolume vol = d.Volumes[v];
                    Assert.That(vol.attachSegment, Is.InRange(0, d.Segments.Length - 1));
                    ShrubSegment s = d.Segments[vol.attachSegment];
                    // The attach point is on the segment's line, between its ends.
                    Vector3 a = s.Pivot, ab = s.End - a, p = vol.AttachPoint;
                    float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-12f, ab.sqrMagnitude));
                    Assert.That((a + ab * t - p).magnitude, Is.LessThan(1e-4f), "volume " + v + " attach point off its segment");
                    Assert.That((vol.Centre - p).magnitude, Is.LessThanOrEqualTo(vol.centreRadius.w * 1.001f), "volume " + v + " centre out of reach");
                    Assert.That(vol.Radii.x > 0f && vol.Radii.y > 0f && vol.Radii.z > 0f, "volume " + v + " radii");
                    Quaternion q = vol.Rotation;
                    Assert.That(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w, Is.EqualTo(1f).Within(1e-3f), "volume " + v + " rotation unit");
                }
            }
            finally { Release(d); }
        }

        [Test]
        public void Build_ParentsBeforeChildren()
        {
            ShrubData d = BuildOnce(41u);
            try
            {
                int stems = 0;
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    ShrubSegment s = d.Segments[i];
                    Assert.That(s.parent, Is.LessThan(i), "segment " + i);
                    if (s.parent < 0) { stems++; Assert.That(s.chainDepth, Is.EqualTo(0)); continue; }
                    ShrubSegment p = d.Segments[s.parent];
                    Assert.That(s.chainDepth, Is.EqualTo(p.chainDepth + 1), "chain depth " + i);
                    Assert.That(s.level, Is.GreaterThanOrEqualTo(p.level), "level " + i);
                    Assert.That(s.axisStart, Is.LessThanOrEqualTo(i));
                    // A child starts on its parent: at wind.w along it.
                    Assert.That((p.PointAt(s.wind.w) - s.Pivot).magnitude, Is.LessThan(1e-3f), "segment " + i + " detached from its parent");
                    Assert.That(i, Is.InRange(d.DepthStart[s.chainDepth], d.DepthStart[s.chainDepth + 1] - 1), "depth range " + i);
                }
                Assert.That(stems, Is.InRange(4, 9), "stems from the stool");
            }
            finally { Release(d); }
        }

        [Test]
        public void Build_BarkNoNaNAndUvsScaled()
        {
            ShrubData d = BuildOnce(11u);
            try
            {
                ShrubBarkGeometry g = d.BarkGeometry;
                Assert.That(d.Bark, Is.Not.Null);
                Assert.That(d.Bark.vertexCount, Is.EqualTo(g.Positions.Length));
                for (int i = 0; i < g.Positions.Length; i++)
                {
                    Assert.That(Finite(g.Positions[i]) && Finite(g.Normals[i]) && Finite(g.Uv0[i]) && Finite(g.Uv1[i]) && Finite(g.Tangents[i]), "vertex " + i);
                    Assert.That((int)g.Uv1[i].x, Is.InRange(0, d.Segments.Length - 1), "segment id " + i);
                }

                // Texel density per triangle: sqrt(uv area / world area) is 1
                // for metre UVs. Thin and thick bark must agree (no stretching
                // on twigs) and stay near 1.
                var thin = new List<float>();
                var thick = new List<float>();
                for (int t = 0; t < g.Indices.Length; t += 3)
                {
                    int i0 = g.Indices[t], i1 = g.Indices[t + 1], i2 = g.Indices[t + 2];
                    if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i0]) || !ShrubBarkGeometry.IsRingVertex(g.Uv0[i1]) || !ShrubBarkGeometry.IsRingVertex(g.Uv0[i2])) continue; // tip caps
                    float a3 = Vector3.Cross(g.Positions[i1] - g.Positions[i0], g.Positions[i2] - g.Positions[i0]).magnitude;
                    Vector2 u1 = (Vector2)(g.Uv0[i1] - g.Uv0[i0]), u2 = (Vector2)(g.Uv0[i2] - g.Uv0[i0]);
                    float a2 = Mathf.Abs(u1.x * u2.y - u1.y * u2.x);
                    if (a3 < 1e-10f) continue;
                    float k = Mathf.Sqrt(a2 / a3);
                    float r = g.Uv0[i0].z / (2f * Mathf.PI);
                    if (r > 0.008f) thick.Add(k); else if (r < 0.003f) thin.Add(k);
                }
                Assert.That(thin.Count, Is.GreaterThan(100));
                Assert.That(thick.Count, Is.GreaterThan(100));
                float mThin = Median(thin), mThick = Median(thick);
                Assert.That(mThin, Is.InRange(0.85f, 1.2f), "thin bark texel density");
                Assert.That(mThick, Is.InRange(0.85f, 1.2f), "thick bark texel density");
                Assert.That(Mathf.Abs(mThin - mThick), Is.LessThan(0.15f), "density independent of radius");
            }
            finally { Release(d); }
        }

        [Test]
        public void Build_LeafBudget()
        {
            ShrubSpecies sp = Species();
            ShrubData d = BuildOnce(59u);
            try
            {
                Assert.That(System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeaf>(), Is.LessThanOrEqualTo(32));
                Assert.That(d.Leaves.Length, Is.LessThanOrEqualTo(sp.build.maxLeaves));
                Assert.That(d.Leaves.Length, Is.GreaterThan(sp.build.maxLeaves / 2), "the budget should be mostly used");
                int next = 0;
                for (int v = 0; v < d.Volumes.Length; v++)
                {
                    ShrubLeafVolume vol = d.Volumes[v];
                    Assert.That(vol.firstLeaf, Is.EqualTo(next), "leaves grouped by volume");
                    Assert.That(vol.leafCount, Is.GreaterThan(0), "volume " + v + " has leaves");
                    next += vol.leafCount;
                    for (int i = vol.firstLeaf; i < vol.firstLeaf + vol.leafCount; i++)
                    {
                        ShrubLeaf l = d.Leaves[i];
                        Assert.That(l.Volume, Is.EqualTo(v));
                        // The petiole base sits on its twig, which is a volume twig.
                        ShrubSegment s = d.Segments[l.Segment];
                        Assert.That(s.level, Is.GreaterThanOrEqualTo(3), "leaf " + i + " not on a volume twig");
                        Assert.That((vol.AttachPoint + l.localPos - s.PointAt(l.T)).magnitude, Is.LessThan(0.002f), "leaf " + i + " off its twig");
                        Assert.That(l.BladeLength, Is.InRange(sp.build.bladeLength.x * 0.45f, sp.build.bladeLength.y * 1.01f));
                        Assert.That(Mathf.Abs(Vector3.Dot(l.Normal, l.Tip)), Is.LessThan(0.02f), "leaf " + i + " normal not across the tip");
                    }
                }
                Assert.That(next, Is.EqualTo(d.Leaves.Length));
            }
            finally { Release(d); }
        }

        static bool Finite(Vector3 v) => !float.IsNaN(v.x + v.y + v.z) && !float.IsInfinity(v.x + v.y + v.z);
        static bool Finite(Vector4 v) => !float.IsNaN(v.x + v.y + v.z + v.w) && !float.IsInfinity(v.x + v.y + v.z + v.w);

        static float Median(List<float> xs)
        {
            xs.Sort();
            return xs[xs.Count / 2];
        }

        // The renderer's distance LODs: much lighter, and still the same wind streams (segment ids of LOD0's).
        [Test]
        public void Build_BarkLodsShrink()
        {
            ShrubData d = BuildOnce(41u);
            try
            {
                Assert.That(d.BarkLodGeometry, Is.Not.Null.And.Length.EqualTo(2));
                int t0 = d.BarkGeometry.Indices.Length / 3;
                int t1 = d.BarkLodGeometry[0].Indices.Length / 3, t2 = d.BarkLodGeometry[1].Indices.Length / 3;
                Assert.That(t1, Is.LessThan(t0 / 2), "LOD1 triangles");
                Assert.That(t2, Is.LessThan(t0 / 6), "LOD2 triangles");
                var ids0 = new HashSet<int>();
                foreach (Vector4 u in d.BarkGeometry.Uv1) ids0.Add(Mathf.RoundToInt(u.x));
                for (int l = 0; l < 2; l++)
                {
                    var ids = new HashSet<int>();
                    foreach (Vector4 u in d.BarkLodGeometry[l].Uv1)
                    {
                        int id = Mathf.RoundToInt(u.x);
                        Assert.That(Mathf.Abs(u.x - id), Is.LessThan(1e-4f), "LOD" + (l + 1) + " segment id not exact");
                        Assert.That(ids0.Contains(id), "LOD" + (l + 1) + " uses segment " + id + " that LOD0 does not");
                        Assert.That(u.y, Is.InRange(0f, 1f), "LOD" + (l + 1) + " t");
                        ids.Add(id);
                    }
                    for (int i = 0; i < d.Segments.Length; i++)
                        if (d.Segments[i].level == 0) Assert.That(ids.Contains(i), "LOD" + (l + 1) + " lost stem segment " + i);
                }
                Assert.That(d.BarkLods, Is.Not.Null.And.Length.EqualTo(2));
            }
            finally { Release(d); }
        }

        // ---- bramble (2026-12-22): rooting canes, prickles, compound leaves; one seed per test --------------------------
        const string BramblePath = "Assets/TerrainGen/Config/Shrub/BrambleShrub.asset";

        static ShrubSpecies Bramble()
        {
            var s = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(BramblePath);
            Assert.That(s, Is.Not.Null, BramblePath);
            Assert.That(s.grammar, Is.Not.Null, "bramble grammar");
            Assert.That(s.grammar.IsValid, Is.True, "bramble grammar parses");
            Assert.That(s.build.rootCaneTips, Is.True, "bramble roots its cane tips");
            Assert.That(s.build.tipClearance, Is.GreaterThan(0f), "bramble tips are ground-aware (end above the ground)");
            return s;
        }

        static ShrubData BuildBramble(uint seed, System.Func<float, float, float> groundObj = null)
        {
            ShrubData d = ShrubBuild.Build(Bramble(), seed, groundObj);
            Assert.That(d.Truncated, Is.False, "rewriter truncated");
            Assert.That(d.CaneCount, Is.GreaterThanOrEqualTo(4), "canes");
            return d;
        }

        // Every arching cane (primocane) comes back down and ends tipClearance above the (flat, no lookup) ground, cut on
        // its own path: the tip segment still descends, nothing grows on past it (ground-aware tips, bramble plan
        // 2026-12-22 Task 2). The upright floricanes (dense-thicket pass 2026-12-22) end in the air, well above it
        // (harness seeds 1-8, 17, 29, 44: 2-5 a bush, lowest tip 0.31 m).
        [Test]
        public void Bramble_EveryCaneEndsJustAboveTheGround()
        {
            ShrubSpecies sp = Bramble();
            ShrubData d = BuildBramble(5u);
            try
            {
                Assert.That(d.GroundedTips.Length, Is.InRange(1, d.CaneCount), "tips at the ground / canes");
                var grounded = new HashSet<int>(d.GroundedTips);
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    ShrubSegment x = d.Segments[i];
                    if (x.level != 0 || grounded.Contains(i)) continue;
                    bool tip = true;
                    for (int c = 0; c < d.Segments.Length && tip; c++)
                        if (d.Segments[c].parent == i && d.Segments[c].level == 0) tip = false;
                    if (tip) Assert.That(x.End.y, Is.GreaterThan(0.25f), "a cane that does not reach the ground ends in the air, segment " + i);
                }
                foreach (int gi in d.GroundedTips)
                {
                    ShrubSegment sg = d.Segments[gi];
                    Assert.That(sg.level, Is.EqualTo(0), "a ground tip is on a cane");
                    Assert.That(sg.End.y, Is.EqualTo(sp.build.tipClearance).Within(1e-4f), "tip height, segment " + gi);
                    Assert.That(sg.Pivot.y, Is.GreaterThan(sg.End.y), "the tip comes down to the ground");
                    for (int c = 0; c < d.Segments.Length; c++)
                        Assert.That(d.Segments[c].parent, Is.Not.EqualTo(gi), "nothing grows on past a tip");
                }
            }
            finally { Release(d); }
        }

        // A curved, sloping test ground (slope 0.18, 10 cm bumps: ~3x the lab's curvature), the bramble seated as GrassLab
        // seats it and built for that ground (ShrubGround.ObjectGround): every tip ends within [0, 2 tipClearance] above
        // the TRUE ground (harness TIPREST seed 5: 3.01..3.11 cm), and its rest pose sets off no clamp.
        static float CurvedGround(float x, float z) => 0.35f + 0.18f * x - 0.07f * z + 0.10f * Mathf.Sin(1.1f * x + 0.3f) * Mathf.Cos(0.8f * z - 0.5f);

        static void SeatOnCurvedGround(out Vector3 pos, out Quaternion rot)
        {
            ShrubGround.FitPlane(CurvedGround, 0.4f, -0.3f, 1.3f, 8, out float y0, out Vector3 n);
            pos = new Vector3(0.4f, y0, -0.3f);
            rot = ShrubGround.TiltTo(n);
        }

        [Test]
        public void Bramble_TipsEndAboveCurvedGroundAtRest()
        {
            ShrubSpecies sp = Bramble();
            SeatOnCurvedGround(out Vector3 pos, out Quaternion rot);
            ShrubData d = BuildBramble(5u, ShrubGround.ObjectGround(CurvedGround, pos, rot, 1f));
            try
            {
                Assert.That(d.GroundedTips.Length, Is.GreaterThan(0), "the arching canes reach the ground");
                float c = sp.build.tipClearance;
                foreach (int gi in d.GroundedTips)
                {
                    Vector3 w = pos + ShrubGround.Rotate(rot, d.Segments[gi].End);
                    Assert.That(w.y - CurvedGround(w.x, w.z), Is.InRange(0f, 2f * c), "tip gap, segment " + gi);
                }
                ShrubGround.Grid g = ShrubGround.InstanceGrid(d, CurvedGround, pos, rot, 1f);
                var st = ShrubWindModel.CreateState(d);
                ShrubWindModel.Step(d, st, p => Vector4.zero, 1f / 60f, 0f, true, null, g, 0.5f * c);
                ShrubWindModel.Step(d, st, p => Vector4.zero, 1f / 60f, 0f, false, null, g, 0.5f * c);
                for (int i = 0; i < d.Segments.Length; i++)
                    Assert.That(ShrubWindModel.QAngle(st.frames[i].q1), Is.LessThan(1e-5f), "rest pose clamped segment " + i);
            }
            finally { Release(d); }
        }

        // Only the canes come down to the ground: side shoots, petiole twigs, leaves and volumes stay well above it.
        [Test]
        public void Bramble_OnlyCanesComeDownToTheGround()
        {
            ShrubData d = BuildBramble(17u);
            try
            {
                var rooted = new HashSet<int>();
                foreach (int gi in d.GroundedTips) rooted.Add(d.Segments[gi].axisStart);
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    ShrubSegment x = d.Segments[i];
                    if (x.parent < 0 || (x.level == 0 && rooted.Contains(x.axisStart))) continue;
                    Assert.That(Mathf.Min(x.Pivot.y, x.End.y), Is.GreaterThan(0.05f), "segment " + i + " (level " + x.level + ") under the ground");
                }
                foreach (ShrubLeaf l in d.Leaves)
                    Assert.That((d.Volumes[l.Volume].AttachPoint + l.localPos).y, Is.GreaterThan(0.05f), "leaf base under the ground");
            }
            finally { Release(d); }
        }

        // Prickles: in the LOD0 bark only, each vertex tagged with a real segment of level <= thornMaxLevel and its t, and
        // within (radius + prickle length) of that segment's line, so the wind carries them with the bark.
        [Test]
        public void Bramble_ThornsSitOnTheirSegment()
        {
            ShrubSpecies sp = Bramble();
            ShrubData d = BuildBramble(29u);
            try
            {
                ShrubBarkGeometry g = d.BarkGeometry;
                int tips = 0;
                float reach = Mathf.Max(sp.build.thornLength.x, sp.build.thornLength.y) * 1.05f + 0.002f;
                for (int i = 0; i < g.Positions.Length; i++)
                {
                    if (ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) continue;                   // ring vertex
                    int id = Mathf.RoundToInt(g.Uv1[i].x);
                    ShrubSegment sg = d.Segments[id];
                    if (!(g.Uv1[i].z == 3f && sg.level <= 1)) continue;   // a tip cap, not a prickle tip
                    tips++;
                    Assert.That(sg.level, Is.LessThanOrEqualTo(sp.build.thornMaxLevel), "prickle on level " + sg.level);
                    Assert.That(g.Uv1[i].y, Is.InRange(0f, 1f), "prickle t");
                    Vector3 a = sg.Pivot, b = sg.End, p = g.Positions[i];
                    float t = Mathf.Clamp01(Vector3.Dot(p - a, b - a) / Mathf.Max(1e-12f, (b - a).sqrMagnitude));
                    float dist = (a + (b - a) * t - p).magnitude;
                    float r = Mathf.Max(sg.axisRadius0.w, sg.sideRadius1.w) * 1.8f;   // lumps, collar
                    Assert.That(dist, Is.LessThan(r + reach + 0.08f * sg.Length), "prickle tip " + i + " far from segment " + id);
                }
                Assert.That(tips, Is.GreaterThan(100), "prickles in LOD0");
                foreach (ShrubBarkGeometry lod in d.BarkLodGeometry)
                    for (int i = 0; i < lod.Positions.Length; i++)
                        Assert.That(!(!ShrubBarkGeometry.IsRingVertex(lod.Uv0[i]) && lod.Uv1[i].z == 3f && d.Segments[Mathf.RoundToInt(lod.Uv1[i].x)].level <= 1), "prickle in a distance LOD");
            }
            finally { Release(d); }
        }

        // Compound leaves: the leaflets of one leaf share their petiole base (segment, t, position) and thinning rank;
        // 3 or 5 per base (whole leaves); all on volume twigs; the budget holds.
        [Test]
        public void Bramble_LeafletsShareOnePetioleBase()
        {
            ShrubSpecies sp = Bramble();
            ShrubData d = BuildBramble(44u);
            try
            {
                Assert.That(d.Leaves.Length, Is.LessThanOrEqualTo(sp.build.maxLeaves));
                var groups = new Dictionary<(uint, Vector3), List<ShrubLeaf>>();
                foreach (ShrubLeaf l in d.Leaves)
                {
                    Assert.That(d.Segments[l.Segment].level, Is.GreaterThanOrEqualTo(3), "leaflet off a volume twig");
                    var key = (l.segmentT, l.localPos);
                    if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<ShrubLeaf>();
                    list.Add(l);
                }
                int odd = 0;
                foreach (var kv in groups)
                {
                    Assert.That(kv.Value.Count, Is.InRange(1, sp.build.leafletsPerLeaf.y), "leaflets per leaf");
                    if (kv.Value.Count == 3 || kv.Value.Count == 5) odd++;
                    uint rank = kv.Value[0].volumeRank >> 16;
                    foreach (ShrubLeaf l in kv.Value) Assert.That(l.volumeRank >> 16, Is.EqualTo(rank), "leaflets thin together");
                }
                Assert.That(odd, Is.EqualTo(groups.Count), "every leaf palmate 3 or 5 (volume counts are trimmed to whole leaves)");
            }
            finally { Release(d); }
        }

        // Wind on the curved ground at 9 / 20 / 30 m/s (gusting, with a downdraft): with the clamp (lift 0.5 x
        // tipClearance over the instance's 4 x 4 ground grid) no point of the drawn centreline (t = 0.25, 0.5, 0.75, 1 of
        // every segment, nlerp(q0, q1, t)) whose rest position is above the TRUE ground goes below it; the same run without
        // the clamp does (so the test can fail). Harness TIPGROUND seed 5: lowest 0.34 cm, without -15 cm.
        [Test]
        public void Bramble_GroundClampKeepsCanesAboveGround()
        {
            ShrubSpecies sp = Bramble();
            SeatOnCurvedGround(out Vector3 pos, out Quaternion rot);
            ShrubData d = BuildBramble(5u, ShrubGround.ObjectGround(CurvedGround, pos, rot, 1f));
            try
            {
                float lift = 0.5f * sp.build.tipClearance;
                ShrubGround.Grid g = ShrubGround.InstanceGrid(d, CurvedGround, pos, rot, 1f);
                var inv = new Quaternion(-rot.x, -rot.y, -rot.z, rot.w);
                float[] ts = { 0.25f, 0.5f, 0.75f, 1f };
                var above = new bool[d.Segments.Length * 4];
                for (int i = 0; i < d.Segments.Length; i++)
                    for (int q = 0; q < 4; q++)
                    {
                        Vector3 r = pos + ShrubGround.Rotate(rot, d.Segments[i].PointAt(ts[q]));
                        above[4 * i + q] = r.y >= CurvedGround(r.x, r.z);
                    }
                foreach (float U in new[] { 9f, 20f, 30f })
                    foreach (bool on in new[] { true, false })
                    {
                        var st = ShrubWindModel.CreateState(d);
                        const float dt = 1f / 60f;
                        ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                        float lowest = float.MaxValue;
                        for (int k = 0; k < 240; k++)
                        {
                            float t = k * dt;
                            ShrubWindModel.Step(d, st, p =>
                            {
                                Vector3 w = U < 10f ? new Vector3(U, 0f, 0f) : new Vector3(U * (0.7f + 0.3f * Mathf.Sin(3f * t + p.x)), -0.15f * U, 0.3f * U * Mathf.Cos(2.3f * t));
                                Vector3 o = ShrubGround.Rotate(inv, w);
                                return new Vector4(o.x, o.y, o.z, U < 10f ? 0.3f : 1f);
                            }, dt, t, false, null, on ? g : null, on ? lift : 0f);
                            for (int i = 0; i < d.Segments.Length; i++)
                                for (int q = 0; q < 4; q++)
                                {
                                    if (!above[4 * i + q]) continue;
                                    Vector3 e = pos + ShrubGround.Rotate(rot, ShrubWindModel.LinePoint(d, st, i, ts[q]));
                                    float gap = e.y - CurvedGround(e.x, e.z);
                                    lowest = Mathf.Min(lowest, gap);
                                    if (on) Assert.That(gap, Is.GreaterThanOrEqualTo(0f), $"segment {i} t {ts[q]} below the ground at {U} m/s, {t:F2} s");
                                }
                        }
                        if (!on && U >= 20f) Assert.That(lowest, Is.LessThan(0f), $"without the clamp the canes should dip at {U} m/s (else this test proves nothing)");
                    }
            }
            finally { Release(d); }
        }

        // The ShrubSystem instance box holds a seated (tilted) bramble in a 30 m/s pose, with and without the ground clamp
        // (rule: every bound holds every wind pose; the clamp turns segments further than the springs); the lab tilts
        // brambles onto the ground plane.
        [Test]
        public void Bramble_InstanceBoundsHoldWindPose()
        {
            ShrubData d = BuildBramble(17u);
            try
            {
                var p = ShrubSystemCpu.Pack(new[] { d });
                var pos = new Vector3(2f, 0.5f, 1f);
                Quaternion rot = ShrubGround.TiltTo(new Vector3(-0.2f, 1f, 0.1f).normalized);
                Bounds b = ShrubSystemCpu.InstanceBounds(p.variants[0], pos, rot, 1f);
                ShrubGround.Footprint(d, 0.5f, out Vector2 fmin, out Vector2 fmax);
                ShrubGround.Grid flat = ShrubGround.Grid.Build(null, fmin, fmax);
                float lift = 0.5f * Bramble().build.tipClearance;
                foreach (bool clamp in new[] { false, true })
                {
                    var st = ShrubWindModel.CreateState(d);
                    const float dt = 1f / 60f;
                    ShrubWindModel.Step(d, st, x => Vector4.zero, dt, 0f, true);
                    for (int k = 0; k < 180; k++)
                        ShrubWindModel.Step(d, st, x => new Vector4(30f, clamp ? -4.5f : 0f, 0f, 1f), dt, k * dt, false, null, clamp ? flat : null, clamp ? lift : 0f);
                    for (int i = 0; i < d.Segments.Length; i++)
                        foreach (float t in new[] { 0f, 0.5f, 1f })
                        {
                            Vector3 w = pos + ShrubGround.Rotate(rot, ShrubWindModel.LinePoint(d, st, i, t));
                            Assert.That(b.Contains(w) || (b.ClosestPoint(w) - w).magnitude < 1e-4f, (clamp ? "clamped " : "") + "segment " + i + " t " + t + " at " + w + " outside " + b);
                        }
                }
            }
            finally { Release(d); }
        }

        // ShrubGround: on a planar slope the fit is the plane; a seated bramble built for that ground ends its tips
        // tipClearance above it (world vertical: c / cos(tilt) for a tip cut along the object's up, within a millimetre).
        [Test]
        public void ShrubGround_SeatsBrambleOnASlope()
        {
            System.Func<float, float, float> ground = (x, z) => 3f + 0.2f * x - 0.1f * z;
            ShrubGround.FitPlane(ground, 4f, -2f, 1.3f, 8, out float y0, out Vector3 n);
            Assert.That(y0, Is.EqualTo(ground(4f, -2f)).Within(1e-4f), "height over the crown");
            Vector3 want = new Vector3(-0.2f, 1f, 0.1f).normalized;
            Assert.That(Vector3.Angle(n, want), Is.LessThan(0.05f), "plane normal");
            Quaternion q = ShrubGround.TiltTo(n);
            Assert.That(Vector3.Angle(ShrubGround.Rotate(q, Vector3.up), n), Is.LessThan(0.05f), "tilt takes up to the normal");
            var pos = new Vector3(4f, y0, -2f);
            var gObj = ShrubGround.ObjectGround(ground, pos, q, 1f);
            Assert.That(gObj(0.7f, -0.4f), Is.EqualTo(0f).Within(1e-4f), "a seated plane is the object's y = 0");
            float c = Bramble().build.tipClearance;
            ShrubData d = BuildBramble(29u, gObj);
            try
            {
                ShrubGround.TipGaps(d, ground, pos, q, 1f, out float lo, out float hi);
                Assert.That(lo, Is.GreaterThan(c - 1e-3f), "lowest tip gap");
                Assert.That(hi, Is.LessThan(c / n.y + 1e-3f), "highest tip gap");
            }
            finally { Release(d); }
        }

        // The wind clamp's ground: the 4 x 4 cubic grid reproduces any cubic ground exactly, and its edge holds outside.
        [Test]
        public void ShrubGround_GridIsExactForCubics()
        {
            System.Func<float, float, float> f = (x, z) => 0.3f + 0.2f * x - 0.05f * z + 0.04f * x * x * z - 0.01f * z * z * z;
            ShrubGround.Grid g = ShrubGround.Grid.Build(f, new Vector2(-1.5f, -1.2f), new Vector2(1.8f, 1.4f));
            for (int j = 0; j <= 10; j++)
                for (int i = 0; i <= 10; i++)
                {
                    float x = Mathf.Lerp(-1.5f, 1.8f, i / 10f), z = Mathf.Lerp(-1.2f, 1.4f, j / 10f);
                    Assert.That(g.At(x, z), Is.EqualTo(f(x, z)).Within(1e-4f), $"grid at {x}, {z}");
                }
            Assert.That(g.At(5f, 0.3f), Is.EqualTo(g.At(1.8f, 0.3f)).Within(1e-6f), "clamped to the edge outside");
        }

        // ---- berries and flowers (bramble plan 2026-12-22 Task 3); one seed per test ---------------------------------
        // In 30 m/s gusts every berry / flower stays on its stalk and its stalk on its shoot: the moved stalk base inside
        // the shoot's drawn bark (the tube ring at its t), the calyx a stalk length away, a berry's centre 1.2 r beyond.
        [Test]
        public void Bramble_BerriesStayOnTheirStalksIn30msGusts()
        {
            ShrubSpecies sp = Bramble();
            ShrubData d = BuildBramble(5u);
            try
            {
                Assert.That(d.Parts.Length, Is.GreaterThan(0), "the bramble has berries / flowers");
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                for (int k = 0; k < 180; k++)
                {
                    float t = k * dt;
                    ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(3f * t + p.x)), 0f, 9f * Mathf.Cos(2.3f * t), 1f), dt, t, false);
                    if (k % 30 != 29) continue;
                    for (int i = 0; i < d.Parts.Length; i++)
                    {
                        ShrubPart pt = d.Parts[i];
                        Vector3 b = ShrubWindModel.PartBase(d, st, pt), c = ShrubWindModel.PartCalyx(d, st, pt);
                        ShrubTubeCpu.RingAt(d, sp.build, pt.Segment, pt.T, st, out Vector3 rc, out _, out float rr);
                        Assert.That((b - rc).magnitude, Is.LessThanOrEqualTo(rr + 1e-5f), $"part {i}: stalk base outside its shoot's bark at {t:F2} s");
                        Assert.That((c - b).magnitude, Is.EqualTo(pt.StalkLength).Within(1e-5f), $"part {i}: stalk length");
                        if (pt.Kind == ShrubPart.KindBerry)
                            Assert.That((ShrubWindModel.BerryCentre(d, st, pt) - c).magnitude, Is.EqualTo(ShrubPart.BerryElongation * pt.Radius).Within(1e-5f), $"berry {i} centre");
                    }
                }
            }
            finally { Release(d); }
        }

        // Ripeness comes from a per-berry hash: two builds agree record for record; a fruiting bramble is mostly red and
        // black; every part sits on a side shoot (level 1) or a fruiting spur off one (level 2, berryMaxLevel 2).
        [Test]
        public void Bramble_RipenessMixIsDeterministic()
        {
            ShrubData a = BuildBramble(17u), b = BuildBramble(17u);
            try
            {
                Assert.That(a.Parts.Length, Is.EqualTo(b.Parts.Length));
                for (int i = 0; i < a.Parts.Length; i++) Assert.That(a.Parts[i], Is.EqualTo(b.Parts[i]), $"part {i}");
                int green = 0, ripeish = 0;
                foreach (var p in a.Parts)
                {
                    Assert.That(a.Segments[p.Segment].level, Is.InRange(1, 2), "parts sit on side shoots or their spurs");
                    if (p.Kind != ShrubPart.KindBerry) continue;
                    if (p.Ripeness < 0.3f) green++; else ripeish++;
                }
                Assert.That(ripeish, Is.GreaterThan(green), "mostly red and black berries");
            }
            finally { Release(a); Release(b); }
        }

        // The hazel has none: no records, nothing drawn, no buffers.
        [Test]
        public void Hazel_HasNoBerriesOrFlowers()
        {
            ShrubData d = BuildOnce(11u);
            try
            {
                Assert.That(d.Parts.Length, Is.EqualTo(0));
                Assert.That(d.BerryCount + d.FlowerCount, Is.EqualTo(0));
            }
            finally { Release(d); }
        }

        // Budgets and the record: counts within the species caps, the 32-byte stride, nothing near the ground, and the
        // cull sphere (stalk + reach around the segment line point) holds the drawn body.
        [Test]
        public void Bramble_BerryAndFlowerBudgets()
        {
            ShrubSpecies sp = Bramble();
            ShrubData d = BuildBramble(44u);
            try
            {
                Assert.That(System.Runtime.InteropServices.Marshal.SizeOf<ShrubPart>(), Is.EqualTo(ShrubPart.Stride).And.EqualTo(32));
                Assert.That(d.BerryCount, Is.GreaterThan(0).And.LessThanOrEqualTo(sp.build.maxBerries));
                Assert.That(d.FlowerCount, Is.LessThanOrEqualTo(sp.build.maxFlowers));
                Assert.That(d.Parts.Length, Is.EqualTo(d.BerryCount + d.FlowerCount));
                foreach (var p in d.Parts)
                {
                    Vector3 line = d.Segments[p.Segment].PointAt(p.T);
                    Vector3 c = p.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(d, null, p) : ShrubWindModel.PartCalyx(d, null, p);
                    float body = (p.Kind == ShrubPart.KindBerry ? 1.34f : 1.09f) * p.Radius;
                    Assert.That((c - line).magnitude + body, Is.LessThanOrEqualTo(p.StalkLength + p.Reach + 1e-4f), "cull sphere holds the part");
                    Assert.That(c.y - (p.Kind == ShrubPart.KindBerry ? 1.2f : 1f) * p.Radius, Is.GreaterThan(sp.build.partGroundClearance - 1e-3f), "clear of the ground");
                }
            }
            finally { Release(d); }
        }
    }
}
