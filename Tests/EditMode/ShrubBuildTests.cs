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
    }
}
