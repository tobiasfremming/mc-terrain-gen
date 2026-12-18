using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class RockMeshTests
    {
        static void Build(RockStyle s, uint seed, int sub, out List<Vector3> v, out List<Vector3> n, out List<int> t)
        {
            v = new List<Vector3>(); n = new List<Vector3>(); t = new List<int>();
            RockMeshBuilder.Build(s, seed, sub, v, n, new List<Color>(), t);
        }

        [Test]
        public void Closed_Outward_NoDegenerates_AllStyles()
        {
            foreach (string name in RockStylePresets.Names)
            {
                var style = RockStylePresets.Create(name);
                for (uint seed = 1; seed <= 3; seed++)
                {
                    Build(style, seed, 4, out var v, out var n, out var t);
                    string tag = name + " seed " + seed;
                    var edges = new Dictionary<long, int>();
                    float vol = 0f;
                    for (int i = 0; i < t.Count; i += 3)
                    {
                        int a = t[i], b = t[i + 1], c = t[i + 2];
                        foreach (var (x, y) in new[] { (a, b), (b, c), (c, a) })
                        {
                            long key = x < y ? ((long)x << 32) | (uint)y : ((long)y << 32) | (uint)x;
                            edges[key] = edges.TryGetValue(key, out int k) ? k + 1 : 1;
                        }
                        Vector3 cr = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                        Assert.Greater(cr.magnitude * 0.5f, 1e-9f, tag + ": zero-area triangle " + i / 3);
                        vol += Vector3.Dot(v[a], cr) / 6f;
                    }
                    foreach (var kv in edges) Assert.AreEqual(2, kv.Value, tag + ": edge shared by " + kv.Value);
                    Assert.Greater(vol, 0f, tag + ": signed volume");
                    for (int i = 0; i < v.Count; i++)
                    {
                        Assert.IsFalse(float.IsNaN(v[i].x + v[i].y + v[i].z), tag + ": NaN vertex");
                        Assert.IsFalse(float.IsNaN(n[i].x + n[i].y + n[i].z), tag + ": NaN normal");
                    }
                }
                Object.DestroyImmediate(style);
            }
        }

        [Test]
        public void Deterministic()
        {
            var style = RockStylePresets.Create("Granite");
            Build(style, 7, 3, out var a, out _, out _);
            Build(style, 7, 3, out var b, out _, out _);
            Assert.AreEqual(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++)
                Assert.IsTrue(a[i].x == b[i].x && a[i].y == b[i].y && a[i].z == b[i].z, "vertex " + i);
            Object.DestroyImmediate(style);
        }

        [Test]
        public void FitsUnitBounds_PivotAtBase()
        {
            var style = RockStylePresets.Create("Breakdown");
            Build(style, 2, 4, out var v, out _, out _);
            Vector3 lo = v[0], hi = v[0];
            foreach (var p in v) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            Assert.GreaterOrEqual(lo.y, -0.001f);
            Vector3 e = hi - lo;
            Assert.LessOrEqual(Mathf.Max(e.x, Mathf.Max(e.y, e.z)), 2f);
            Object.DestroyImmediate(style);
        }

        [Test]
        public void VertexAlpha_IsNormalisedHeight()
        {
            var style = RockStylePresets.Create("Slab");
            var v = new List<Vector3>(); var c = new List<Color>(); var t = new List<int>();
            RockMeshBuilder.Build(style, 3, 3, v, new List<Vector3>(), c, t);
            Assert.AreEqual(v.Count, c.Count);
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in v) { lo = Mathf.Min(lo, p.y); hi = Mathf.Max(hi, p.y); }
            float aLo = float.MaxValue, aHi = float.MinValue;
            for (int i = 0; i < v.Count; i++)
            {
                Assert.That(c[i].a, Is.EqualTo((v[i].y - lo) / (hi - lo)).Within(1e-4f), "vertex " + i);
                aLo = Mathf.Min(aLo, c[i].a); aHi = Mathf.Max(aHi, c[i].a);
            }
            Assert.That(aLo, Is.EqualTo(0f).Within(1e-4f), "A at min y");
            Assert.That(aHi, Is.EqualTo(1f).Within(1e-4f), "A at max y");
            Object.DestroyImmediate(style);
        }

        [Test]
        public void LodTriangleCounts_Decrease()
        {
            var style = RockStylePresets.Create("Mossy");
            int c0 = Count(style, 0), c1 = Count(style, 1), c2 = Count(style, 2);
            Assert.Greater(c0, c1);
            Assert.Greater(c1, c2);
            Object.DestroyImmediate(style);
        }

        static int Count(RockStyle s, int lod)
        {
            var m = RockMeshBuilder.BuildMesh(s, 5, lod);
            int n = m.triangles.Length / 3;
            Object.DestroyImmediate(m);
            return n;
        }

        [Test]
        public void Slab_HasStrataSteps()
        {
            var style = RockStylePresets.Create("Slab");
            float[] insets = RockMeshBuilder.StrataInsets(style, 4);
            Assert.GreaterOrEqual(insets.Length, 3);
            var distinct = new List<float>();
            foreach (float f in insets) if (!distinct.Exists(d => Mathf.Abs(d - f) < 1e-4f)) distinct.Add(f);
            Assert.GreaterOrEqual(distinct.Count, 3, "distinct inset bands");
            Object.DestroyImmediate(style);
        }

        [Test]
        public void CutsChipsStrata_SameAtEveryLod()
        {
            // The softening steps move the faces, so test the raw cut geometry.
            var style = RockStylePresets.Create("Blocky");
            style.roundingPasses = 0; style.noiseAmp = 0f; style.baseFlatten = 0f;
            foreach (RockSizeClass c in System.Enum.GetValues(typeof(RockSizeClass))) CheckLodStable(style, 3, c);
            Object.DestroyImmediate(style);

            var slab = RockStylePresets.Create("Slab");
            slab.roundingPasses = 0; slab.noiseAmp = 0f; slab.baseFlatten = 0f;
            var a = RockMeshBuilder.PlanFeatures(slab, 3);
            Assert.GreaterOrEqual(a.strataInsets.Length, 3);
            Assert.AreEqual(RockMeshBuilder.StrataInsets(slab, 3).Length, a.strataInsets.Length);
            Object.DestroyImmediate(slab);
        }

        // Planes come from PlanFeatures (no vertex set involved). Where a plane still shows in the finest LOD, the
        // coarser LODs' vertices on that plane must lie on the finest LOD's surface (same plane, same cap place).
        public static void CheckLodStable(RockStyle style, uint seed, RockSizeClass sizeClass = RockSizeClass.Boulder)
        {
            var f = RockMeshBuilder.PlanFeatures(style, seed);
            var planesN = new List<Vector3>(f.cutN); planesN.AddRange(f.chipN);
            var planesD = new List<float>(f.cutD); planesD.AddRange(f.chipD);
            var lod = new List<Vector3>[3]; var tri = new List<int>[3];
            for (int k = 0; k < 3; k++)
            {
                int sub = RockMeshBuilder.LodSubdivisions(sizeClass, k);
                lod[k] = new List<Vector3>(); tri[k] = new List<int>();
                RockMeshBuilder.BuildUnfitted(style, seed, sub, lod[k], new List<Vector3>(), new List<Color>(), tri[k]);
            }
            const float eps = 1e-4f;
            for (int pl = 0; pl < planesN.Count; pl++)
            {
                var onPlane = new List<int>[3];
                for (int k = 0; k < 3; k++)
                {
                    onPlane[k] = new List<int>();
                    for (int i = 0; i < lod[k].Count; i++)
                    {
                        float dist = Vector3.Dot(planesN[pl], lod[k][i]) - planesD[pl];
                        if (dist > -eps) onPlane[k].Add(i);
                    }
                }
                if (onPlane[0].Count < 3) continue; // finest LOD does not reach this plane's cap (its cap may be tiny or covered by later cuts)
                for (int k = 1; k < 3; k++)
                {
                    if (onPlane[k].Count < 3) continue;
                    // The cap of a LOD ends at its own rim triangles, so only its location is comparable: the centroid
                    // of the on-plane vertices agrees with the finest LOD's to within a few coarse triangle edges.
                    Vector3 cf = Vector3.zero, cc = Vector3.zero;
                    foreach (int i in onPlane[0]) cf += lod[0][i];
                    foreach (int i in onPlane[k]) cc += lod[k][i];
                    cf /= onPlane[0].Count; cc /= onPlane[k].Count;
                    Assert.Less((cf - cc).magnitude, 3f * 1.6f / Mathf.Pow(2f, RockMeshBuilder.LodSubdivisions(sizeClass, k)), "plane " + pl + " LOD " + k + " " + sizeClass + " cap position");
                }
            }
        }

        [Test]
        public void Build_Under5msLod0()
        {
            var style = RockStylePresets.Create("Varnished");
            Build(style, 1, 4, out _, out _, out _); // warm-up (JIT)
            var times = new double[5];
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                Build(style, (uint)(10 + i), 4, out _, out _, out _);
                sw.Stop();
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            System.Array.Sort(times);
            double median = times[2];   // robust to a busy machine
            UnityEngine.Debug.Log("RockMeshBuilder LOD0 median of 5: " + median.ToString("F2") + " ms (best " + times[0].ToString("F2") + ")");
            Assert.Less(median, 5.0);
            Object.DestroyImmediate(style);
        }
    }
}
