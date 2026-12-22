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
                    if (g.Uv0[i0].z == 0f || g.Uv0[i1].z == 0f || g.Uv0[i2].z == 0f) continue; // tip caps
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
            return s;
        }

        static ShrubData BuildBramble(uint seed)
        {
            ShrubData d = ShrubBuild.Build(Bramble(), seed);
            Assert.That(d.Truncated, Is.False, "rewriter truncated");
            Assert.That(d.CaneCount, Is.GreaterThanOrEqualTo(4), "canes");
            return d;
        }

        // Every cane comes back down and ends tipBuryDepth under the ground (offline harness: 64 / 64 canes over 11 seeds).
        [Test]
        public void Bramble_EveryCaneRootsBelowGround()
        {
            ShrubSpecies sp = Bramble();
            ShrubData d = BuildBramble(5u);
            try
            {
                Assert.That(d.GroundedTips.Length, Is.EqualTo(d.CaneCount), "rooted tips / canes");
                foreach (int gi in d.GroundedTips)
                {
                    ShrubSegment sg = d.Segments[gi];
                    Assert.That(sg.level, Is.EqualTo(0), "a rooted tip is on a cane");
                    Assert.That(sg.End.y, Is.EqualTo(-sp.build.tipBuryDepth).Within(1e-3f), "tip depth, segment " + gi);
                    Assert.That(sg.Pivot.y, Is.GreaterThan(sg.End.y), "the tip goes down into the ground");
                    for (int c = 0; c < d.Segments.Length; c++)
                        Assert.That(d.Segments[c].parent, Is.Not.EqualTo(gi), "nothing grows on past a buried tip");
                }
            }
            finally { Release(d); }
        }

        // Only the canes go into the soil: side shoots, petiole twigs, leaves and volumes stay above it.
        [Test]
        public void Bramble_OnlyCanesEnterTheGround()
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
                    if (g.Uv0[i].z != 0f) continue;                   // ring vertex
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
                        Assert.That(!(lod.Uv0[i].z == 0f && lod.Uv1[i].z == 3f && d.Segments[Mathf.RoundToInt(lod.Uv1[i].x)].level <= 1), "prickle in a distance LOD");
            }
            finally { Release(d); }
        }

        // Compound leaves: the leaflets of one leaf share their petiole base (segment, t, position) and thinning rank;
        // 1..leafletsPerLeaf.y per base and mostly 3 or 5; all on volume twigs; the budget holds.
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
                Assert.That(odd, Is.GreaterThan(groups.Count * 2 / 3), "palmate 3 / 5 (the last leaf of a volume takes the remainder)");
            }
            finally { Release(d); }
        }

        // Wind: the canes may sway but a rooted tip never comes out of the soil (30 m/s gusting, 3 s; harness TIPLIFT:
        // the tip end rises at most ~16 cm of its 22 cm).
        [Test]
        public void Bramble_TipsStayBuriedIn30msGusts()
        {
            ShrubData d = BuildBramble(5u);
            try
            {
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                for (int k = 0; k < 180; k++)
                {
                    float t = k * dt;
                    ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(t * 3f + p.x)), 0f, 9f * Mathf.Cos(t * 2.3f), 1f), dt, t, false);
                    foreach (int gi in d.GroundedTips)
                    {
                        Vector3 end = ShrubWindModel.MovePoint(st.frames[gi], d.Segments[gi], 1f, d.Segments[gi].End);
                        Assert.That(end.y, Is.LessThan(0f), "tip of segment " + gi + " out of the soil at " + t + " s");
                    }
                }
            }
            finally { Release(d); }
        }

        // The ShrubSystem instance box holds a seated (tilted) bramble in a 30 m/s pose (rule: every bound holds every
        // wind pose); the lab tilts brambles onto the ground plane.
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
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, x => Vector4.zero, dt, 0f, true);
                for (int k = 0; k < 180; k++) ShrubWindModel.Step(d, st, x => new Vector4(30f, 0f, 0f, 1f), dt, k * dt, false);
                for (int i = 0; i < d.Segments.Length; i++)
                    foreach (float t in new[] { 0f, 1f })
                    {
                        Vector3 w = pos + ShrubGround.Rotate(rot, ShrubWindModel.LinePoint(d, st, i, t));
                        Assert.That(b.Contains(w) || (b.ClosestPoint(w) - w).magnitude < 1e-4f, "segment " + i + " t " + t + " at " + w + " outside " + b);
                    }
            }
            finally { Release(d); }
        }

        // ShrubGround: on a planar slope the fit is the plane, and a seated bramble's cane entries meet the ground.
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
            ShrubData d = BuildBramble(29u);
            try
            {
                float err = ShrubGround.WorstEntryError(d, ground, new Vector3(4f, y0, -2f), q, 1f);
                Assert.That(Mathf.Abs(err), Is.LessThan(0.005f), "cane entry off the sloping ground");
            }
            finally { Release(d); }
        }
    }
}
