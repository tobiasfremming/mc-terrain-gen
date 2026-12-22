using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The shrub wind through its CPU mirror (ShrubWindModel = ShrubCommon.hlsl + ShrubWind.compute CSStep): one seed per
    // test. The look of the motion is the user's call; these pin stability, the hierarchy and the leaf-on-twig contract.
    public class ShrubWindTests
    {
        const string SpeciesPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";

        static ShrubData Build(uint seed)
        {
            var s = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(SpeciesPath);
            Assert.That(s, Is.Not.Null, SpeciesPath);
            return ShrubBuild.Build(s, seed);
        }

        static void Release(ShrubData d)
        {
            if (d == null) return;
            if (d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        static bool Finite(Vector4 v) => !(float.IsNaN(v.x + v.y + v.z + v.w) || float.IsInfinity(v.x + v.y + v.z + v.w));

        // 30 m/s with full gusts, at a tiny, a normal and a hitching frame time, plus a tiny segment's spring on its own:
        // nothing goes NaN, every rotation stays within its clamp, every frame stays a unit quaternion.
        [Test]
        public void Wind_StableAtHighWind()
        {
            ShrubData d = Build(23u);
            try
            {
                foreach (float dt in new[] { 1f / 240f, 1f / 30f, 0.2f })
                {
                    var st = ShrubWindModel.CreateState(d);
                    ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                    for (int k = 0; k < 600; k++)
                    {
                        float t = k * dt;
                        ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(3f * t + p.x)), 0f, 9f * Mathf.Cos(2.3f * t), 1f),
                                            dt, t % ShrubWindModel.SwayPeriod, false);
                    }
                    for (int i = 0; i < d.Segments.Length; i++)
                    {
                        Assert.That(st.rot[i].magnitude, Is.LessThanOrEqualTo(ShrubWindModel.MaxLocal + 1e-4f), "segment " + i + " local angle, dt " + dt);
                        var f = st.frames[i];
                        Assert.That(Finite(f.q0) && Finite(f.q1) && Finite(f.pivot), "segment " + i + " frame NaN, dt " + dt);
                        Assert.That(f.q1.magnitude, Is.EqualTo(1f).Within(1e-3f), "segment " + i + " frame not unit");
                        Assert.That(ShrubWindModel.QAngle(f.q1), Is.LessThan(2.2f), "segment " + i + " composed angle, dt " + dt);
                    }
                    foreach (Vector3 v in st.volRot) Assert.That(v.magnitude, Is.LessThanOrEqualTo(ShrubWindModel.VolMax + 1e-4f), "volume angle");
                }

                // a 0.1 mm long, 10 micron thin volume twig, slammed by 30 m/s at a hitching frame time
                var tiny = new ShrubSegment
                {
                    pivotLength = new Vector4(0f, 1f, 0f, 1e-4f), axisRadius0 = new Vector4(0f, 1f, 0f, 1e-5f),
                    sideRadius1 = new Vector4(1f, 0f, 0f, 1e-5f), wind = new Vector4(0f, 1f, 0.5f, 1f), parent = -1, level = 4,
                };
                Vector3 rot = Vector3.zero, vel = Vector3.zero;
                for (int k = 0; k < 400; k++)
                {
                    Vector3 target = ShrubWindModel.SegmentTarget(tiny, new Vector3(30f, 0f, 0f), 1f, k * 0.2f, Vector3.zero);
                    ShrubWindModel.SpringStep(ref rot, ref vel, target, ShrubWindModel.SegmentHz(4, 0.5f), ShrubWindModel.Zeta[4], 0.2f, ShrubWindModel.MaxLocal);
                    Assert.That(float.IsNaN(rot.x + rot.y + rot.z + vel.x + vel.y + vel.z), Is.False, "tiny segment NaN");
                }
                Assert.That(rot.magnitude, Is.LessThan(0.01f), "a 0.1 mm segment barely bends");
            }
            finally { Release(d); }
        }

        // Gusty 4..9 m/s for 12 s: the RMS composed rotation of axis tips rises stem < branch < volume twig.
        [Test]
        public void Wind_HierarchyAmplitudeRises()
        {
            ShrubData d = Build(37u);
            try
            {
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                int n = d.Segments.Length;
                var tip = new bool[n];
                for (int i = 0; i < n; i++) tip[i] = true;
                foreach (var x in d.Segments)
                    if (x.parent >= 0 && x.wind.w >= 1f && d.Segments[x.parent].level == x.level) tip[x.parent] = false;
                var sum = new double[3];
                var cnt = new int[3];
                for (int k = 0; k < 720; k++)
                {
                    float t = k * dt, gust = 0.5f + 0.5f * Mathf.Sin(1.7f * t);
                    ShrubWindModel.Step(d, st, p => new Vector4(4f + 5f * gust, 0f, 1.5f * Mathf.Sin(0.9f * t), gust), dt, t, false);
                    if (k < 120) continue;
                    for (int i = 0; i < n; i++)
                    {
                        if (!tip[i]) continue;
                        int lv = d.Segments[i].level;
                        int c = lv == 0 ? 0 : lv == 1 ? 1 : lv >= 3 ? 2 : -1;
                        if (c < 0) continue;
                        float a = ShrubWindModel.QAngle(st.frames[i].q1);
                        sum[c] += a * a;
                        cnt[c]++;
                    }
                }
                Assert.That(cnt[0] > 0 && cnt[1] > 0 && cnt[2] > 0, "stems, branches and volume twigs present");
                double stem = System.Math.Sqrt(sum[0] / cnt[0]), branch = System.Math.Sqrt(sum[1] / cnt[1]), twig = System.Math.Sqrt(sum[2] / cnt[2]);
                Assert.That(branch, Is.GreaterThan(stem), $"branch tips ({branch:F3} rad) move more than stem tips ({stem:F3})");
                Assert.That(twig, Is.GreaterThan(branch * 1.3), $"twig tips ({twig:F3} rad) move more than branch tips ({branch:F3})");
                Assert.That(stem, Is.InRange(0.01, 0.35), "stems sway, but barely");
            }
            finally { Release(d); }
        }

        // 20 m/s gusts: every leaf's moved petiole base is where its twig's moved bark is (the bark transform of its rest
        // base, within the build's 2 mm placement) and on the twig's moved centre curve.
        [Test]
        public void Leaf_FollowsTwig()
        {
            ShrubData d = Build(11u);
            try
            {
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 50f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                for (int k = 0; k < 250; k++)
                {
                    float t = k * dt, gust = 0.5f + 0.5f * Mathf.Sin(2.1f * t);
                    ShrubWindModel.Step(d, st, p => new Vector4(12f + 8f * gust, 0f, 4f * Mathf.Sin(0.7f * t + p.x), gust), dt, t, false);
                }
                float worstBark = 0f, worstCurve = 0f;
                foreach (ShrubLeaf l in d.Leaves)
                {
                    int si = l.Segment;
                    ShrubSegment s = d.Segments[si];
                    Assert.That(s.level, Is.GreaterThanOrEqualTo(3), "leaf on a volume twig");
                    Vector3 b = ShrubWindModel.LeafBase(d, st, l);
                    Vector3 restBase = d.Volumes[l.Volume].AttachPoint + l.localPos;
                    Vector3 bark = ShrubWindModel.MovePoint(st.frames[si], s, l.T, restBase);
                    worstBark = Mathf.Max(worstBark, (b - bark).magnitude);
                    // distance to the moved centre curve, sampled in 32 chords
                    float best = float.MaxValue;
                    Vector3 prev = ShrubWindModel.LinePoint(d, st, si, 0f);
                    for (int q = 1; q <= 32; q++)
                    {
                        Vector3 cur = ShrubWindModel.LinePoint(d, st, si, q / 32f);
                        Vector3 ab = cur - prev;
                        float tt = Mathf.Clamp01(Vector3.Dot(b - prev, ab) / Mathf.Max(1e-12f, ab.sqrMagnitude));
                        best = Mathf.Min(best, (prev + ab * tt - b).magnitude);
                        prev = cur;
                    }
                    worstCurve = Mathf.Max(worstCurve, best);
                    // and the twig itself stays joined to its parent
                    if (s.parent >= 0)
                    {
                        Vector3 start = ShrubWindModel.LinePoint(d, st, si, 0f);
                        Vector3 onParent = ShrubWindModel.LinePoint(d, st, s.parent, s.wind.w);
                        Assert.That((start - onParent).magnitude, Is.LessThan(1e-4f), "twig " + si + " came off its parent");
                    }
                }
                Assert.That(worstBark, Is.LessThan(0.0025f), "leaf base off its twig's bark (m)");
                Assert.That(worstCurve, Is.LessThan(0.0005f), "leaf base off its twig's centre curve (m)");
            }
            finally { Release(d); }
        }

        // Ground-aware tips are off for the hazel (tipClearance 0): a step given a ground grid with lift 0 is the plain
        // step bit for bit (the computes skip the clamp on _ShrubGroundLift = 0 the same way). Harness WINDEQ.
        [Test]
        public void Wind_GroundLiftOffIsTheHazelUnchanged()
        {
            ShrubData d = Build(23u);
            try
            {
                var a = ShrubWindModel.CreateState(d);
                var b = ShrubWindModel.CreateState(d);
                ShrubGround.Grid g = ShrubGround.Grid.Build((x, z) => 0.3f * x + 5f, new Vector2(-2f, -2f), new Vector2(2f, 2f));
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, a, p => Vector4.zero, dt, 0f, true);
                ShrubWindModel.Step(d, b, p => Vector4.zero, dt, 0f, true, null, g, 0f);
                for (int k = 0; k < 120; k++)
                {
                    float t = k * dt;
                    System.Func<Vector3, Vector4> w = p => new Vector4(20f * (0.7f + 0.3f * Mathf.Sin(3f * t + p.x)), 0f, 6f * Mathf.Cos(2.3f * t), 1f);
                    ShrubWindModel.Step(d, a, w, dt, t, false);
                    ShrubWindModel.Step(d, b, w, dt, t, false, null, g, 0f);
                }
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    Assert.That(a.frames[i].q1.Equals(b.frames[i].q1) && a.frames[i].pivot.Equals(b.frames[i].pivot), "segment " + i + " frame");
                    Assert.That(a.rot[i].Equals(b.rot[i]), "segment " + i + " spring");
                }
            }
            finally { Release(d); }
        }
        // Per-species wind response (bramble wind pass 2026-12-22): the hazel's (no fields set) is the identity, so both
        // computes get all-zero uniforms (= the shared constants); the bramble's whippier response stays finite and inside
        // its clamps at 30 m/s gusting, and its tips stay above the ground under the clamp (flat ground grid).
        [Test]
        public void WindResponse_HazelIdentity_BrambleStable()
        {
            var hz = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(SpeciesPath);
            ShrubWindResponse.From(hz.build).Uniforms(out Vector4 b, out Vector4 f, out Vector4 t, out Vector4 r);
            Assert.That(b == Vector4.zero && f == Vector4.zero && t == Vector4.zero && r == Vector4.zero, Is.True, "hazel response = identity");
            const string BramblePath = "Assets/TerrainGen/Config/Shrub/BrambleShrub.asset";
            var br = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(BramblePath);
            Assert.That(br, Is.Not.Null, BramblePath);
            Assert.That(br.build.caneStiffness, Is.EqualTo(0f), "ground-aware canes end free: no stiffness floor");
            ShrubData d = ShrubBuild.Build(br, br.variantSeeds[0]);
            try
            {
                Assert.That(d.Wind.BendAt(1), Is.GreaterThan(1f), "the bramble's side shoots bend more than the shared constants");
                ShrubGround.Footprint(d, 0.5f, out Vector2 lo, out Vector2 hi);
                var g = ShrubGround.Grid.Build(null, lo, hi);
                float lift = 0.5f * br.build.tipClearance, dt = 1f / 60f, lowest = 1e9f;
                var st = ShrubWindModel.CreateState(d);
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true, null, g, lift);
                for (int k = 0; k < 180; k++)
                {
                    float tt = k * dt;
                    ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), -4.5f, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false, null, g, lift);
                }
                for (int i = 0; i < d.Segments.Length; i++)
                {
                    var fr = st.frames[i];
                    Assert.That(Finite(fr.q1) && Mathf.Abs(fr.q1.magnitude - 1f) < 1e-3f, Is.True, "segment " + i);
                    Assert.That(st.rot[i].magnitude, Is.LessThanOrEqualTo(ShrubWindModel.MaxLocal + 1e-4f));
                    if (d.Segments[i].End.y > 0.02f) lowest = Mathf.Min(lowest, ShrubWindModel.MovePoint(fr, d.Segments[i], 1f, d.Segments[i].End).y);
                }
                Assert.That(lowest, Is.GreaterThanOrEqualTo(0f), "segment ends above the flat ground under the clamp");
            }
            finally { Release(d); }
        }
    }
}
