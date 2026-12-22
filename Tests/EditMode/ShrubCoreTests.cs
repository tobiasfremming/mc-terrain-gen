using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Leaf shell + volume core (shrub shell-core plan 2026-12-22): the build contracts the core draw relies on (one seed
    // per test). The look is the user's call (LOOK-CHECKLIST); these pin: the core inside the shell, the core riding the
    // same frames as its leaves in gusts, the leaf counts / budgets, the LOD bands monotone, key 7 off = the old build,
    // the core mesh's topology. UNRUN until the user runs the EditMode suite.
    public class ShrubCoreTests
    {
        const string HazelPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";
        const string BramblePath = "Assets/TerrainGen/Config/Shrub/BrambleShrub.asset";

        static ShrubSpecies Load(string path)
        {
            var s = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(path);
            Assert.That(s, Is.Not.Null, path);
            Assert.That(s.grammar != null && s.grammar.IsValid, Is.True, path + " grammar");
            Assert.That(s.build.shellInner, Is.GreaterThan(0f), path + " is built with a leaf shell");
            return s;
        }

        static ShrubData Build(ShrubSpecies sp, uint seed, bool shell = true)
        {
            bool was = ShrubBuild.ShellCoreEnabled;
            ShrubBuild.ShellCoreEnabled = shell;
            try { return ShrubBuild.Build(sp, seed); }
            finally { ShrubBuild.ShellCoreEnabled = was; }
        }

        static void Release(ShrubData d)
        {
            if (d != null && d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d != null && d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        static float Norm(in ShrubLeafVolume v, Vector3 p)
        {
            Quaternion q = v.Rotation;
            Vector3 l = new Quaternion(-q.x, -q.y, -q.z, q.w) * (p - v.Centre), r = v.Radii;
            return new Vector3(l.x / r.x, l.y / r.y, l.z / r.z).magnitude;
        }

        // At rest the core (coreScale, lumps only shrink it) sits inside the band the shell leaves' blade middles occupy,
        // and almost no core vertex lies farther out than the nearest blade middle of its volume.
        [Test]
        public void Core_StaysInsideTheShell()
        {
            ShrubSpecies sp = Load(HazelPath);
            ShrubData d = Build(sp, 11u);
            try
            {
                Assert.That(d.Cores.Length, Is.GreaterThan(0), "some volumes have a core");
                int inBand = 0, shellLeaves = 0, outV = 0, allV = 0;
                foreach (var c in d.Cores)
                {
                    var v = d.Volumes[c.Volume];
                    var mids = new List<Vector3>();
                    for (int li = v.firstLeaf; li < v.firstLeaf + v.leafCount; li++)
                    {
                        var L = d.Leaves[li];
                        Vector3 m = v.AttachPoint + L.localPos + L.Tip * (L.PetioleLength + 0.5f * L.BladeLength);
                        mids.Add(m);
                        shellLeaves++;
                        if (Norm(v, m) >= sp.build.shellInner) inBand++;
                    }
                    Vector3 cc = Vector3.zero;
                    var xs = new Vector3[ShrubCore.Vertices];
                    for (int vid = 0; vid < ShrubCore.Vertices; vid++) { xs[vid] = ShrubCore.RestVertex(v, vid, ShrubCore.Scale(c), ShrubCore.LumpAmount(c)); cc += xs[vid]; }
                    cc /= ShrubCore.Vertices;
                    foreach (var x in xs)
                    {
                        Assert.That(Norm(v, x), Is.LessThanOrEqualTo(sp.build.shellInner + 1e-4f), "core vertex past the shell's inside");
                        float bd = float.MaxValue; Vector3 nm = mids[0];
                        foreach (var m in mids) { float dd = (m - x).sqrMagnitude; if (dd < bd) { bd = dd; nm = m; } }
                        allV++;
                        if ((x - cc).magnitude > (nm - cc).magnitude) outV++;
                    }
                }
                Assert.That(inBand / (float)shellLeaves, Is.GreaterThan(0.9f), "shell leaves' blade middles in the band");
                Assert.That(outV / (float)allV, Is.LessThan(0.02f), "core vertices farther out than their nearest blade middle");
            }
            finally { Release(d); }
        }

        // 3 s of a gusting 30 m/s: every core vertex moves by its pinned leaf's frame (the same as Shrub.shader
        // _SHRUB_CORE), so relative to that leaf it only turns rigidly with it: core and leaves deform together.
        [Test]
        public void Core_SharesTheLeavesDeformationIn30msGusts()
        {
            ShrubSpecies sp = Load(BramblePath);
            ShrubData d = Build(sp, 5u);
            try
            {
                Assert.That(d.Cores.Length, Is.GreaterThan(0));
                var st = ShrubWindModel.CreateState(d);
                const float dt = 1f / 60f;
                ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
                float moved = 0f;
                for (int k = 0; k < 180; k++)
                {
                    float t = k * dt;
                    ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(3f * t + p.x)), 0f, 9f * Mathf.Cos(2.3f * t), 1f), dt, t, false);
                    if (k % 30 != 29) continue;
                    for (int c = 0; c < d.Cores.Length; c++)
                    {
                        var cr = d.Cores[c];
                        var v = d.Volumes[cr.Volume];
                        for (int vid = 0; vid < ShrubCore.Vertices; vid++)
                        {
                            uint w = d.CoreBind[c * ShrubCore.Vertices + vid];
                            int sg = ShrubCore.BindSegment(w);
                            float bt = ShrubCore.BindT(w);
                            Assert.That(d.Segments[sg].level, Is.GreaterThanOrEqualTo(3), "pinned on a volume twig");
                            Vector3 rest = ShrubCore.RestVertex(v, vid, ShrubCore.Scale(cr), ShrubCore.LumpAmount(cr));
                            Vector3 x = ShrubWindModel.MovePoint(st.frames[sg], d.Segments[sg], bt, rest);
                            // a leaf of this volume with the same pin moves its base exactly there
                            bool pinIsALeaf = false;
                            for (int li = v.firstLeaf; li < v.firstLeaf + v.leafCount && !pinIsALeaf; li++) pinIsALeaf = d.Leaves[li].segmentT == w;
                            Assert.That(pinIsALeaf, Is.True, $"core {c} vertex {vid}: pinned with one of its volume's leaves");
                            Vector3 b0 = d.Segments[sg].PointAt(bt), b1 = ShrubWindModel.MovePoint(st.frames[sg], d.Segments[sg], bt, b0);
                            Vector3 want = ShrubWindModel.QRotate(ShrubWindModel.QNlerp(st.frames[sg].q0, st.frames[sg].q1, bt), rest - b0);
                            Assert.That(((x - b1) - want).magnitude, Is.LessThan(1e-4f), $"core {c} vertex {vid} rides its leaf's frame");
                            moved = Mathf.Max(moved, (x - rest).magnitude);
                        }
                    }
                }
                Assert.That(moved, Is.GreaterThan(0.05f), "the gusts moved the cores");
            }
            finally { Release(d); }
        }

        // Fewer leaves than the plain build (shellLeafFraction), within maxLeaves; one core per shell volume, binding words
        // for every vertex, the cull reach holding the core at its far scale; key 7 off builds no cores.
        [Test]
        public void Core_LeafCountsAndBudgets()
        {
            ShrubSpecies sp = Load(BramblePath);
            ShrubData on = Build(sp, 17u), off = Build(sp, 17u, false);
            try
            {
                Assert.That(off.Cores.Length, Is.EqualTo(0), "key 7 off: no cores");
                Assert.That(on.Leaves.Length, Is.LessThanOrEqualTo(sp.build.maxLeaves));
                Assert.That(on.Leaves.Length, Is.LessThan(0.9f * off.Leaves.Length), "the shell needs fewer leaves");
                Assert.That(on.Leaves.Length, Is.GreaterThan(0.3f * off.Leaves.Length), "but not too few");
                // fix round 1: a core only where enough leaves stay around it; every other volume is flagged coreless
                // (attachPoint.w < 0: exempt from the takeover and the shadow thinning) and keeps its plain leaf count
                var cored = new HashSet<int>();
                foreach (var c in on.Cores) cored.Add(c.Volume);
                for (int v = 0; v < on.Volumes.Length; v++)
                {
                    if (cored.Contains(v)) Assert.That(on.Volumes[v].leafCount, Is.GreaterThanOrEqualTo(sp.build.coreShellMinLeaves - 2), "a core volume keeps enough leaves");
                    else Assert.That(on.Volumes[v].attachPoint.w, Is.LessThan(0f), "a volume without a core is flagged");
                    if (cored.Contains(v)) Assert.That(on.Volumes[v].attachPoint.w, Is.GreaterThan(0f), "a core volume is not flagged");
                }
                // no berry / flower body inside a core (the core shrinks away from it)
                foreach (var pt in on.Parts)
                {
                    Vector3 pc = pt.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(on, null, pt) : ShrubWindModel.PartCalyx(on, null, pt);
                    foreach (var c in on.Cores)
                        Assert.That(Norm(on.Volumes[c.Volume], pc), Is.GreaterThanOrEqualTo(ShrubCore.Scale(c) - 1e-4f), "a part inside a core");
                }
                Assert.That(on.Cores.Length, Is.LessThanOrEqualTo(on.Volumes.Length));
                Assert.That(on.CoreBind.Length, Is.EqualTo(on.Cores.Length * ShrubCore.Vertices));
                Assert.That(System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeaf>(), Is.EqualTo(ShrubLeaf.Stride), "a core is a leaf record");
                var seen = new HashSet<int>();
                foreach (var c in on.Cores)
                {
                    Assert.That(seen.Add(c.Volume), Is.True, "one core per volume");
                    var v = on.Volumes[c.Volume];
                    Assert.That(c.Rank, Is.EqualTo(0f), "a core is never thinned");
                    Assert.That(c.Segment, Is.EqualTo(v.attachSegment), "the cull sphere sits on the attach point");
                    Vector3 at = on.Segments[c.Segment].PointAt(c.T);
                    for (int vid = 0; vid < ShrubCore.Vertices; vid++)
                    {
                        Vector3 xf = ShrubCore.RestVertex(v, vid, Mathf.Max(ShrubCore.Scale(c), sp.build.coreFarScale), ShrubCore.LumpAmount(c));
                        Assert.That((xf - at).magnitude, Is.LessThanOrEqualTo(ShrubCore.Reach(c) + 1e-4f), "the reach holds the far core");
                    }
                }
            }
            finally { Release(on); Release(off); }
        }

        // The kept share of the leaves (the cull's thinning x the takeover, and the shadow casters') never rises with
        // distance, reaches 0 past the takeover, and the plain build's cull (zero _ShrubCoreCull) is unchanged.
        [Test]
        public void Core_LodBandsMonotone()
        {
            ShrubSpecies sp = Load(HazelPath);
            var b = sp.build;
            var thin = new Vector4(b.coreThinning.x, b.coreThinning.y, 14f, b.coreThinning.z);
            var cull = new Vector4(b.coreTakeover.x, b.coreTakeover.y, b.coreShadowThin, 0f);
            float last = 2f, lastSh = 2f;
            for (float dist = 0f; dist <= 150f; dist += 0.25f)
            {
                float k = ShrubCore.LeafKeep(dist, thin, cull), ks = ShrubCore.LeafKeep(dist, thin, cull, true);
                Assert.That(k, Is.LessThanOrEqualTo(last + 1e-6f), $"keep rises at {dist} m");
                Assert.That(ks, Is.LessThanOrEqualTo(lastSh + 1e-6f), $"shadow keep rises at {dist} m");
                Assert.That(ks, Is.LessThanOrEqualTo(k + 1e-6f), "casters are a subset of the drawn leaves");
                last = k; lastSh = ks;
            }
            Assert.That(ShrubCore.LeafKeep(b.coreTakeover.y + 1f, thin, cull), Is.EqualTo(0f).Within(1e-6f), "the core alone past the takeover");
            Assert.That(ShrubCore.LeafKeep(b.coreTakeover.y + 1f, thin, cull, true, true), Is.EqualTo(b.coreThinning.z).Within(1e-4f), "a coreless volume keeps its leaves and casters");
            Assert.That(b.coreTakeover.x, Is.GreaterThan(b.coreThinning.x), "the takeover starts after the thinning");
            var oldThin = new Vector4(12f, 45f, 14f, 0.35f);
            for (float dist = 0f; dist <= 100f; dist += 5f)
                Assert.That(ShrubCore.LeafKeep(dist, oldThin, Vector4.zero), Is.EqualTo(Mathf.Lerp(1f, 0.35f, ShrubCore.Smooth(12f, 45f, dist))).Within(1e-6f), "zero _ShrubCoreCull = the old cull");
        }

        // Key 7 off (ShrubBuild.ShellCoreEnabled false) builds exactly what a species without a shell builds: every record.
        [Test]
        public void Core_ToggleOffIsThePlainBuild()
        {
            ShrubSpecies sp = Load(HazelPath);
            ShrubSpecies plain = Object.Instantiate(sp);
            plain.build = JsonUtility.FromJson<ShrubBuildSettings>(JsonUtility.ToJson(sp.build));
            plain.build.shellInner = 0f;
            ShrubData a = Build(sp, 23u, false), b = Build(plain, 23u, true);
            try
            {
                Assert.That(a.Leaves, Is.EqualTo(b.Leaves), "leaves");
                Assert.That(a.Volumes, Is.EqualTo(b.Volumes), "volumes");
                Assert.That(a.Segments, Is.EqualTo(b.Segments), "segments");
                Assert.That(a.BarkGeometry.Positions, Is.EqualTo(b.BarkGeometry.Positions), "bark");
                Assert.That(a.Cores.Length + b.Cores.Length, Is.EqualTo(0));
            }
            finally { Release(a); Release(b); Object.DestroyImmediate(plain); }
        }

        // The core mesh: 240 + 144 indices over the 42 vertices, the far one only on the poles and rings 0, 2, 4 (a subset:
        // the LOD switch changes only the outline), every triangle wound outward (Unity front faces; the material culls Back).
        [Test]
        public void Core_MeshTopology()
        {
            ushort[] idx = ShrubCore.Indices();
            Assert.That(idx.Length, Is.EqualTo(ShrubCore.NearIndexCount + ShrubCore.FarIndexCount));
            for (int i = 0; i < idx.Length; i += 3)
            {
                Vector3 a = ShrubCore.Dir(idx[i]), b = ShrubCore.Dir(idx[i + 1]), c = ShrubCore.Dir(idx[i + 2]);
                Assert.That(idx[i], Is.LessThan(ShrubCore.Vertices));
                Assert.That(Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c), Is.GreaterThan(0f), "triangle " + i / 3 + " wound outward");
                if (i >= ShrubCore.NearIndexCount)
                    for (int k = 0; k < 3; k++)
                    {
                        int v = idx[i + k];
                        int ring = v < 2 ? -1 : (v - 2) / ShrubCore.Sides;
                        Assert.That(ring == -1 || ring % 2 == 0, Is.True, "far mesh on rings 0, 2, 4");
                    }
            }
        }
    }
}
