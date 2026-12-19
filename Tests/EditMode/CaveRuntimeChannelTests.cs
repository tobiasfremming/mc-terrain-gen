using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace TerrainGen.Tests
{
    // Carve at generation, Task 4: hydrology regions merged into the cave network at runtime (CaveNetwork.Hydrology.cs).
    // The CPU tests use analytic grounds with height bounds (Runtime mode needs them). One seed each.
    public class CaveRuntimeChannelTests
    {
        const string kWaterLabWorld = "Assets/TerrainGen/Config/WaterLab/WaterLabWorld.asset";
        const string kWaterLabHydrology = "Assets/TerrainGen/Config/WaterLab/WaterLabHydrology.asset";
        const string kGolden = "Assets/TerrainGen/Tests/EditMode/Data/channel_golden.txt";

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // y = h(x, z), solid below, with known height bounds.
        sealed class Ground : ICaveGround
        {
            readonly Func<float, float, float> h;
            readonly float lo, hi;
            public Ground(Func<float, float, float> h, float lo, float hi) { this.h = h; this.lo = lo; this.hi = hi; }
            public float H(float x, float z) => h(x, z);
            public float SampleUncarved(Vector3 p, float fw) => h(p.x, p.z) - p.y;
            public bool TryGetSurfaceAltitudes(out float l, out float u) { l = lo; u = hi; return true; }
        }

        // CaveRiverTests' slope: y = 10 - 0.01 x.
        static Ground Slope() => new Ground((x, z) => 10f - 0.01f * x, -20f, 30f);

        CaveSettings Settings(CaveSettings.HydrologyMode mode, bool tunnels = false)
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.tunnels = tunnels; s.pEntrance = 0f; s.pSkylight = 0f; s.pLakeBasin = 0f;
            if (!tunnels) s.pCavern = 0f;
            s.lakeBasins = new List<LakeBasinDesc>();
            s.hydrology = null;
            s.hydrologyMode = mode;
            return s;
        }

        // A straight river from `from` along xz direction `dir` (unit), `n` points 5 m apart, its bed `depth` under the
        // ground, width 2 hw.
        static HydrologyAsset.RiverData River(Ground g, Vector2 from, Vector2 dir, int n, float hw, float depth)
        {
            var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n], discharge = new float[n] };
            for (int i = 0; i < n; i++)
            {
                Vector2 xz = from + dir * (5f * i);
                r.points[i] = new Vector3(xz.x, g.H(xz.x, xz.y) - depth - 0.001f * i, xz.y);
                r.width[i] = 2f * hw;
                r.depth[i] = depth;
                r.surface[i] = r.points[i].y + 0.85f * depth;
                r.discharge[i] = 3f + 0.01f * i;
            }
            return r;
        }

        static RegionHydrology Region(Rect core, params HydrologyAsset.RiverData[] rivers)
        {
            var reg = new RegionHydrology { coreMin = core.min, coreSize = Mathf.Max(core.width, core.height), coreRect = core, version = 1 };
            reg.rivers.AddRange(rivers);
            return reg;
        }

        // The river cut at the core's border as RegionHydrology.FromResult cuts it: in-core points plus one past.
        static HydrologyAsset.RiverData Piece(HydrologyAsset.RiverData r, Rect core)
        {
            int a = -1, b = -1;
            for (int i = 0; i < r.points.Length; i++)
                if (core.Contains(new Vector2(r.points[i].x, r.points[i].z))) { if (a < 0) a = i; b = i; }
            int e = Mathf.Min(b + 1, r.points.Length - 1);
            T[] S<T>(T[] s) { var o = new T[e - a + 1]; Array.Copy(s, a, o, 0, o.Length); return o; }
            return new HydrologyAsset.RiverData { points = S(r.points), width = S(r.width), depth = S(r.depth), surface = S(r.surface), discharge = S(r.discharge) };
        }

        static float Carved(CaveNetwork net, ICaveGround g, Vector3 p)
        {
            Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
            return net.Carve(p, b(p), 0f, b, 1f);
        }

        static float CarvedExcl(CaveNetwork net, ICaveGround g, Vector3 p)
        {
            using (CaveNetwork.ExcludeHydrology()) return Carved(net, g, p);
        }

        static Vector3Int KeyOf(CaveNetwork net, Vector3 p)
        {
            float c = net.CellSize;
            return new Vector3Int(Mathf.FloorToInt(p.x / c), Mathf.FloorToInt(net.ShellAltitude / c), Mathf.FloorToInt(p.z / c));
        }

        // ---- Step 1: the baked path is unchanged from the code before Task 4 ----
        //
        // Two tests. Baked_MatchesPreTask4Emission is the exact one: a frozen copy of the pre-Task-4 emission
        // (CaveChannelsPreTask4) against the Baked path, bit for bit in the same runtime: every primitive of every
        // column key's GPU list (rivers and pools), and the band values. Baked_MatchesGolden checks the carve itself at
        // 64 points against a stored golden, to a tolerance: Unity's Mono and .NET round float expressions differently
        // (the golden was taken on .NET 8 and Mono's last bits differ), so a stored golden cannot be bit-exact.
        //
        // Deviation from the plan (controller ruling): the golden is taken offline on the pre-Task-4 code, so it cannot
        // use the WaterLab world's field. It uses the WaterLab's baked HydrologyAsset with rivers-only settings and an
        // analytic ground (a flat bank-top plane at each sample's river point). If the file is missing the test writes
        // it (from the code under test) and fails, so it never passes against itself.
        static List<Vector4> GoldenPoints(HydrologyAsset h)
        {
            var rivers = new List<HydrologyAsset.RiverData>();
            foreach (var r in h.rivers) if (r.points != null && r.points.Length >= 2) rivers.Add(r);
            var pts = new List<Vector4>();   // xyz, w = the bank-top plane's height
            uint s = 0x9E3779B9u;
            float U() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return (s >> 8) * (1f / 16777216f); }
            for (int i = 0; i < 64; i++)
            {
                var r = rivers[(i * 7) % rivers.Count];
                int j = (int)((uint)(i * 131 + 17) % (uint)r.points.Length);
                Vector3 c = r.points[j];
                float top = c.y + r.depth[j];
                float ang = U() * 6.2831853f, rad = 14f * U();
                float dy = -2f + 4.5f * U();
                pts.Add(new Vector4(c.x + rad * Mathf.Cos(ang), top + dy, c.z + rad * Mathf.Sin(ang), top));
            }
            return pts;
        }

        internal static string GoldenText(HydrologyAsset h, CaveSettings s, out int carved)
        {
            var net = s.Network(CaveFrame.Flat);
            var sb = new StringBuilder();
            sb.Append("# CaveRuntimeChannelTests.Baked_BitIdenticalToGolden: x y z ground carve(bits)\n");
            carved = 0;
            foreach (var q in GoldenPoints(h))
            {
                var p = new Vector3(q.x, q.y, q.z);
                float top = q.w;
                Func<Vector3, float> b = x => top - x.y;
                float d = net.Carve(p, b(p), 0f, b, 1f);
                if (d != b(p)) carved++;
                sb.Append(q.x.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(q.y.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(q.z.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(top.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(BitConverter.ToInt32(BitConverter.GetBytes(d), 0).ToString("X8")).Append('\n');
            }
            return sb.ToString();
        }

        internal static CaveSettings GoldenSettings(HydrologyAsset h)
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            s.tunnels = false; s.pCavern = 0f; s.pEntrance = 0f; s.pSkylight = 0f; s.pLakeBasin = 0f;
            s.lakeBasins = new List<LakeBasinDesc>();
            s.hydrology = h;
            return s;
        }

        static float[] GoldenRow(string line)
        {
            var t = line.Split(' ');
            var v = new float[5];
            for (int k = 0; k < 4; k++) v[k] = float.Parse(t[k], NumberStyles.Float, CultureInfo.InvariantCulture);
            v[4] = BitConverter.ToSingle(BitConverter.GetBytes(int.Parse(t[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture)), 0);
            return v;
        }

        [Test]
        public void Baked_MatchesGolden()
        {
            var h = AssetDatabase.LoadAssetAtPath<HydrologyAsset>(kWaterLabHydrology);
            Assert.IsNotNull(h, kWaterLabHydrology);
            var s = GoldenSettings(h);
            _made.Add(s);
            Assert.That(s.hydrologyMode, Is.EqualTo(CaveSettings.HydrologyMode.Baked), "the default must stay Baked");
            string text = GoldenText(h, s, out int carved);
            Assert.Greater(carved, 16, "too few golden points are carved: the golden proves little");
            if (!File.Exists(kGolden))
            {
                File.WriteAllText(kGolden, text);
                Assert.Fail("no golden: written from the code under test; regenerate it on the pre-Task-4 code");
            }
            string[] want = File.ReadAllText(kGolden).Replace("\r", "").TrimEnd('\n').Split('\n'), got = text.TrimEnd('\n').Split('\n');
            Assert.That(got.Length, Is.EqualTo(want.Length), "golden length");
            string[] what = { "x", "y", "z", "ground", "carve" };
            for (int i = 1; i < got.Length; i++)
            {
                float[] w = GoldenRow(want[i]), g = GoldenRow(got[i]);
                for (int k = 0; k < 5; k++)
                    Assert.AreEqual(w[k], g[k], 1e-4f + 1e-6f * Mathf.Abs(w[k]), $"golden line {i} {what[k]}: {got[i]} against {want[i]}");
            }
        }

        [Test]
        public void Baked_MatchesPreTask4Emission()
        {
            var h = AssetDatabase.LoadAssetAtPath<HydrologyAsset>(kWaterLabHydrology);
            Assert.IsNotNull(h, kWaterLabHydrology);
            var s = GoldenSettings(h);
            _made.Add(s);
            var off = GoldenSettings(h);
            _made.Add(off);
            off.carveRivers = false;
            var net = s.Network(CaveFrame.Flat);
            var bare = off.Network(CaveFrame.Flat);
            Assert.AreNotSame(net, bare);
            CaveGpuParams pn = default, pb = default;
            net.FillGpuParams(ref pn);
            bare.FillGpuParams(ref pb);
            var old = CaveChannelsPreTask4.Emit(h, pn.airCap, net.CellSize);
            Assert.Greater(old.prims.Count, 0, "the asset gives no channel");
            Assert.Greater(h.pools != null ? h.pools.Count : 0, 0, "the asset has no pools: the pools are not compared");
            Assert.That(net.ChannelCount, Is.EqualTo(old.prims.Count), "primitive count");

            // the band: the network without rivers, widened as the old code widened it
            CaveGpuParams want = pb;
            want.bandLo = Mathf.Min(pb.bandLo, old.lo);
            want.skyHi = Mathf.Max(pb.skyHi, old.hi);
            want.lbAll = Mathf.Min(pb.lbAll, old.lb);
            want.hasSky = 1;
            int Bits(float f) => BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
            Assert.That(Bits(pn.bandLo), Is.EqualTo(Bits(want.bandLo)), "bandLo");
            Assert.That(Bits(pn.skyHi), Is.EqualTo(Bits(want.skyHi)), "skyHi");
            Assert.That(Bits(pn.lbAll), Is.EqualTo(Bits(want.lbAll)), "lbAll");
            Assert.That(pn.hasSky, Is.EqualTo(1), "hasSky");
            Assert.That(pn.basinNoise, Is.EqualTo(pb.basinNoise), "basinNoise");
            Assert.That(Bits(pn.bandHi), Is.EqualTo(Bits(pb.bandHi)), "bandHi");
            Assert.That(Bits(pn.airCap), Is.EqualTo(Bits(pb.airCap)), "airCap");

            // every column key's GPU list: the bare network's primitives, plus the old channels in the old order
            float c = net.CellSize;
            int ky = Mathf.FloorToInt(net.ShellAltitude / c), keys = 0, compared = 0;
            var f1 = new CaveNoiseGpu[64]; var f2 = new CaveNoiseGpu[64];
            foreach (var kv in old.cells)
            {
                int kx = (int)(kv.Key >> 32), kz = unchecked((int)(uint)(kv.Key & 0xFFFFFFFFL));
                var key = new Vector3Int(kx, ky, kz);
                Vector3 o = new Vector3((key.x + 0.5f) * c, (key.y + 0.5f) * c, (key.z + 0.5f) * c);
                var got = net.GpuPrimsForKey(key, f1);
                var bareList = bare.GpuPrimsForKey(key, f2);
                var gotCh = new List<CavePrimGpu>(); var gotRest = new List<CavePrimGpu>(); var bareRest = new List<CavePrimGpu>();
                foreach (var P in got) (P.kind == 7 ? gotCh : gotRest).Add(P);
                foreach (var P in bareList) { Assert.That(P.kind, Is.Not.EqualTo(7), $"key {key}: a channel without rivers"); bareRest.Add(P); }
                Assert.That(gotRest.Count, Is.EqualTo(bareRest.Count), $"key {key}: other primitives");
                for (int i = 0; i < gotRest.Count; i++) Assert.IsTrue(gotRest[i].Equals(bareRest[i]), $"key {key}: other primitive {i}");
                Assert.That(gotCh.Count, Is.EqualTo(kv.Value.Count), $"key {key}: channel count");
                for (int i = 0; i < gotCh.Count; i++)
                {
                    var P = old.prims[kv.Value[i]];
                    P.a -= o; P.b -= o;
                    Assert.IsTrue(gotCh[i].Equals(P), $"key {key}: channel {i} (old primitive {kv.Value[i]}) differs");
                    compared++;
                }
                keys++;
            }
            Assert.Greater(keys, 4);
            Assert.GreaterOrEqual(compared, old.prims.Count, "some old primitive is in no key");
        }

        // ---- merge ----

        [Test]
        public void Merge_OrderIndependent()
        {
            var g = Slope();
            Rect coreA = new Rect(0f, -150f, 300f, 300f), coreB = new Rect(300f, -150f, 300f, 300f);
            var river = River(g, new Vector2(20f, 3f), new Vector2(0.995f, 0.0998f).normalized, 110, 4f, 1.5f);
            RegionHydrology A() => Region(coreA, Piece(river, coreA));
            RegionHydrology B() => Region(coreB, Piece(river, coreB));
            var n1 = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            var n2 = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            Assert.AreNotSame(n1, n2);
            Assert.IsTrue(n1.RuntimeHydrology);
            n1.MergeRegion(new Vector2Int(0, 0), A()); n1.MergeRegion(new Vector2Int(1, 0), B());
            n2.MergeRegion(new Vector2Int(1, 0), B()); n2.MergeRegion(new Vector2Int(0, 0), A());
            Assert.IsTrue(n1.HasRegion(new Vector2Int(0, 0)) && n1.HasRegion(new Vector2Int(1, 0)));
            int carved = 0;
            for (int i = 0; i < 400; i++)
            {
                float x = 250f + 100f * ((i * 37) % 400) / 400f;
                float z = 3f + (x - 20f) * (0.0998f / 0.995f) - 12f + 24f * ((i * 91) % 400) / 400f;   // across the river
                float y = g.H(x, z) - 3f + 4f * ((i * 53) % 400) / 400f;
                var p = new Vector3(x, y, z);
                float a = Carved(n1, g, p), b = Carved(n2, g, p);
                Assert.That(BitConverter.ToInt32(BitConverter.GetBytes(a), 0), Is.EqualTo(BitConverter.ToInt32(BitConverter.GetBytes(b), 0)), $"carve at {p}");
                if (a != g.SampleUncarved(p, 0f)) carved++;
            }
            Assert.Greater(carved, 0, "nothing carved near the border");
            int withPrims = 0;
            foreach (float x in new[] { 150f, 290f, 310f, 470f })
            {
                var key = KeyOf(n1, new Vector3(x, 0f, 0f));
                var f1 = new CaveNoiseGpu[64]; var f2 = new CaveNoiseGpu[64];
                var p1 = n1.GpuPrimsForKey(key, f1); var p2 = n2.GpuPrimsForKey(key, f2);
                Assert.That(p1.Length, Is.EqualTo(p2.Length), $"key {key}");
                for (int i = 0; i < p1.Length; i++) Assert.IsTrue(p1[i].Equals(p2[i]), $"key {key} prim {i}");
                if (p1.Length > 0) withPrims++;
            }
            Assert.Greater(withPrims, 0, "no key holds a channel");
        }

        [Test]
        public void Merge_ReplacesRegion()
        {
            var g = Slope();
            Rect core = new Rect(0f, -150f, 300f, 300f);
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            var p = new Vector3(100f, g.H(100f, 0f) - 1.5f + 0.15f, 0f);
            float before = Carved(net, g, p);
            var rect = net.MergeRegion(new Vector2Int(0, 0), Region(core, River(g, new Vector2(0f, 0f), Vector2.right, 60, 4f, 1.5f)));
            Assert.That(Carved(net, g, p), Is.LessThan(0f), "merged: air just above the bed");
            Assert.IsTrue(rect.Contains(new Vector2(p.x, p.z)), "the returned rect holds the changed keys");
            Assert.That(net.ChannelEpoch, Is.EqualTo(1));
            net.MergeRegion(new Vector2Int(0, 0), Region(core));
            Assert.That(Carved(net, g, p), Is.EqualTo(before), "re-merged empty: back to uncarved");
            Assert.That(net.ChannelCount, Is.EqualTo(0));
            Assert.IsTrue(net.HasRegion(new Vector2Int(0, 0)));
            Assert.IsFalse(net.HasRegion(new Vector2Int(1, 0)));
        }

        [Test]
        public void Merge_InvalidatesThreadCaches()
        {
            var g = Slope();
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            var p = new Vector3(100f, g.H(100f, 0f) - 1.5f + 0.15f, 0f);
            float before = Carved(net, g, p);
            Assert.That(before, Is.EqualTo(g.SampleUncarved(p, 0f)), "uncarved before the merge");
            Assert.That(before, Is.GreaterThan(0f));
            // merged on another thread (as the hydrology worker does): this thread's caches still hold the key
            var data = Region(new Rect(0f, -150f, 300f, 300f), River(g, new Vector2(0f, 0f), Vector2.right, 60, 4f, 1.5f));
            var worker = new System.Threading.Thread(() => net.MergeRegion(new Vector2Int(0, 0), data)) { Name = "test merge" };
            worker.Start();
            Assert.IsTrue(worker.Join(10000), "the merge did not finish");
            Assert.That(Carved(net, g, p), Is.LessThan(0f), "this thread's caches still hold the pre-merge key");
            using (CaveNetwork.ExcludeHydrology())
                Assert.That(Carved(net, g, p), Is.EqualTo(before), "excluded: uncarved");
            Assert.That(Carved(net, g, p), Is.LessThan(0f), "scope closed: carved again");
        }

        [Test]
        public void ExcludeHydrology_SeesUncarved()
        {
            var g = Slope();
            var s = Settings(CaveSettings.HydrologyMode.Runtime, tunnels: true);
            s.levels = new[] { -5f };   // tunnels just under the river, so the network carves something besides channels
            s.shellAlt = -5f;
            s.gateLift = 0f;
            var net = s.Network(CaveFrame.Flat, g);
            var pts = new List<Vector3>();
            for (int i = 0; i < 300; i++)
            {
                float x = 300f * ((i * 37) % 300) / 300f, z = -40f + 80f * ((i * 91) % 300) / 300f;
                pts.Add(new Vector3(x, g.H(x, z) - 20f + 22f * ((i * 53) % 300) / 300f, z));
            }
            var before = new float[pts.Count];
            for (int i = 0; i < pts.Count; i++) before[i] = Carved(net, g, pts[i]);
            net.MergeRegion(new Vector2Int(0, 0), Region(new Rect(0f, -150f, 300f, 300f), River(g, new Vector2(0f, 0f), Vector2.right, 60, 4f, 1.5f)));
            int differ = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                float a;
                using (CaveNetwork.ExcludeHydrology()) a = Carved(net, g, pts[i]);
                Assert.That(BitConverter.ToInt32(BitConverter.GetBytes(a), 0), Is.EqualTo(BitConverter.ToInt32(BitConverter.GetBytes(before[i]), 0)), $"at {pts[i]}");
                if (Carved(net, g, pts[i]) != a) differ++;
            }
            Assert.Greater(differ, 0, "the merge changed nothing: the scope proves nothing");
        }

        // ---- the guard ----

        // A tunnel of the lattice and a plane 2 m over its top at a crossing; the river runs across it on the slope.
        static bool FindTunnel(CaveNetwork net, out Vector3 at, out Vector2 dir, out float top)
        {
            at = default; dir = default; top = 0f;
            var edges = new List<CaveEdge>();
            for (int cz = -3; cz <= 3; cz++)
                for (int cx = -3; cx <= 3; cx++)
                {
                    edges.Clear();
                    net.EdgesOf(new Vector3Int(cx, -1, cz), edges);
                    foreach (var e in edges)
                    {
                        Vector3 m = 0.5f * (e.a.pos + e.b.pos);
                        Vector2 d = new Vector2(e.b.pos.x - e.a.pos.x, e.b.pos.z - e.a.pos.z);
                        if (d.magnitude < 60f || Mathf.Abs(e.a.pos.y - e.b.pos.y) > 2f) continue;
                        for (float r = 0f; r <= 30f; r += 2f)
                            for (float y = m.y - 6f; y <= m.y + 6f; y += 0.5f)
                            {
                                var p = new Vector3(m.x + r * -d.normalized.y, y, m.z + r * d.normalized.x);
                                if (net.AirSdf(p, 0f) > -1.5f) continue;
                                float t = y;
                                while (net.AirSdf(new Vector3(p.x, t, p.z), 0f) < 0f) t += 0.05f;
                                at = new Vector3(p.x, t, p.z); dir = d.normalized; top = t;
                                return true;
                            }
                    }
                }
            return false;
        }

        [Test]
        public void Guard_KeepsRockOverCaveAir()
        {
            var probe = Settings(CaveSettings.HydrologyMode.Runtime, tunnels: true);
            probe.levels = new[] { -50f }; probe.pRiver = 0f; probe.pCavern = 0f; probe.gateLift = 0f;
            var tmp = probe.Network(CaveFrame.Flat, Slope());
            Assert.IsTrue(FindTunnel(tmp, out Vector3 c, out Vector2 tdir, out float top), "no tunnel near the origin");
            Vector2 d = new Vector2(-tdir.y, tdir.x);   // the river crosses the tunnel
            Vector2 c2 = new Vector2(c.x, c.z);
            var g = new Ground((x, z) => top + 2f - 0.01f * Vector2.Dot(new Vector2(x, z) - c2, d), top - 10f, top + 12f);
            var s = Settings(CaveSettings.HydrologyMode.Runtime, tunnels: true);
            s.levels = probe.levels; s.pRiver = 0f; s.pCavern = 0f; s.gateLift = 0f;
            var net = s.Network(CaveFrame.Flat, g);
            var river = River(g, c2 - d * 100f, d, 41, 4f, 1.5f);
            net.MergeRegion(new Vector2Int(0, 0), Region(new Rect(c2 - new Vector2(200f, 200f), new Vector2(400f, 400f)), river));
            int tunnelAir = 0, channelAir = 0;
            for (float a = -15f; a <= 15f; a += 0.5f)
                for (float l = -7f; l <= 7f; l += 0.5f)
                {
                    Vector2 xz = c2 + d * a + new Vector2(-d.y, d.x) * l;
                    float h = g.H(xz.x, xz.y);
                    int n = 33;
                    var tun = new bool[n]; var chan = new bool[n];
                    for (int k = 0; k < n; k++)
                    {
                        var p = new Vector3(xz.x, h - 8f + 0.25f * k, xz.y);
                        bool solid = g.SampleUncarved(p, 0f) > 0f;
                        tun[k] = solid && CarvedExcl(net, g, p) < 0f;
                        chan[k] = solid && !tun[k] && Carved(net, g, p) < 0f;
                        if (tun[k]) tunnelAir++;
                        if (chan[k]) channelAir++;
                    }
                    for (int k = 0; k < n; k++)
                        if (chan[k])
                            for (int j = 1; j <= 6 && k - j >= 0; j++)
                                Assert.IsFalse(tun[k - j], $"channel air at {xz} y {h - 8f + 0.25f * k} is {0.25f * j} m over tunnel air");
                }
            Assert.Greater(tunnelAir, 0, "the grid misses the tunnel");
            // away from the crossing the channel is carved as usual
            Vector2 far = c2 + d * 70f;
            Assert.That(Carved(net, g, new Vector3(far.x, g.H(far.x, far.y) - 1.5f + 0.2f, far.y)), Is.LessThan(0f), "no channel away from the tunnel");
        }

        [Test]
        public void Guard_DepthCapped()
        {
            var g = Slope();
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            net.MergeRegion(new Vector2Int(0, 0), Region(new Rect(0f, -150f, 300f, 300f), River(g, new Vector2(0f, 0f), Vector2.right, 60, 4f, 6f)));
            float deepest = 0f;
            for (float x = 20f; x <= 280f; x += 6.1f)
                for (float z = -12f; z <= 12f; z += 0.5f)
                    for (float dy = -7f; dy <= 0f; dy += 0.1f)
                    {
                        var p = new Vector3(x, g.H(x, z) + dy, z);
                        if (g.SampleUncarved(p, 0f) <= 0f || Carved(net, g, p) >= 0f) continue;
                        Assert.That(-dy, Is.LessThanOrEqualTo(4f + 0.01f), $"cut deeper than 4 m at {p}");
                        deepest = Mathf.Max(deepest, -dy);
                    }
            Assert.Greater(deepest, 3.5f, "the cap was not reached: the test proves nothing");
        }

        [Test]
        public void GuardBed_RaisesAndRefuses()
        {
            var g = Slope();
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            Assert.That(net.GuardBed(new Vector3(10f, 0f, 0f), 9.9f), Is.EqualTo(9.9f - 4f), "the depth cap");
            Assert.That(net.GuardBed(new Vector3(10f, 8f, 0f), 9.9f), Is.EqualTo(8f), "no cave: unchanged");
            Assert.IsTrue(float.IsNaN(net.GuardBed(new Vector3(10f, 9.8f, 0f), 9.9f)), "under 0.2 m of cut");
            Assert.IsTrue(float.IsNaN(net.GuardBed(new Vector3(10f, 8f, 0f), float.NaN)), "no ground");
        }

        // ---- solver lakes ----

        // A shallow flat-bottomed elliptic bowl, 80 x 40 m, its major axis 30 degrees from +x: the lake cells (ground
        // under the spill at 0) are the ellipse.
        static Ground Bowl(out Vector2 axis)
        {
            float c = Mathf.Cos(30f * Mathf.Deg2Rad), sn = Mathf.Sin(30f * Mathf.Deg2Rad);
            axis = new Vector2(c, sn);
            return new Ground((x, z) =>
            {
                float u = (x * c + z * sn) / 80f, v = (-x * sn + z * c) / 40f;
                float q = u * u + v * v;
                return -0.6f + 0.6f * q * q;
            }, -1f, 20f);
        }

        static RegionHydrology LakeRegion(Rect core, Vector2 centre, Vector2 axis, Vector2 radii, float spill, float maxDepth)
        {
            var reg = Region(core);
            reg.lakes.Add(new HydrologyAsset.LakeData { centre = centre, axis = axis, radii = radii, spill = spill, maxDepth = maxDepth, area = Mathf.PI * radii.x * radii.y, full = true });
            return reg;
        }

        [Test]
        public void SolverLake_InscribedBasin()
        {
            var g = Bowl(out Vector2 axis);
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            net.MergeRegion(new Vector2Int(0, 0), LakeRegion(new Rect(-300f, -300f, 600f, 600f), Vector2.zero, axis, new Vector2(88f, 46f), 0f, 2f));
            Assert.That(net.ChannelCount, Is.EqualTo(1), "the lake's basin");
            int changed = 0, above = 0;
            for (float x = -100f; x <= 100f; x += 2f)
                for (float z = -100f; z <= 100f; z += 2f)
                    for (float y = -2.5f; y <= 1.5f; y += 0.1f)
                    {
                        var p = new Vector3(x, y, z);
                        if (g.SampleUncarved(p, 0f) <= 0f || Carved(net, g, p) >= 0f) continue;
                        changed++;
                        if (y > 0.1f) above++;
                    }
            Assert.Greater(changed, 0, "the basin carved nothing");
            Assert.That(above, Is.LessThanOrEqualTo(0.02f * changed), $"{above} of {changed} changed points over the spill + 0.1");
            // not mirrored: the bowl (cuts under the spill) reaches much further along the lake's major axis than across
            float Far(float deg)
            {
                float far = 0f;
                for (float dd = -15f; dd <= 15f; dd += 5f)
                {
                    float a = (deg + dd) * Mathf.Deg2Rad;
                    for (float r = 0f; r < 100f; r += 1f)
                        for (float y = -1.5f; y <= -0.05f; y += 0.1f)
                        {
                            var p = new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a));
                            if (g.SampleUncarved(p, 0f) > 0f && Carved(net, g, p) < 0f) far = Mathf.Max(far, r);
                        }
                }
                return far;
            }
            float major = Mathf.Max(Far(30f), Far(210f)), minor = Mathf.Max(Far(120f), Far(300f));
            Assert.That(major, Is.GreaterThan(1.4f * minor), $"the basin is not along the lake's major axis (along {major} m, across {minor} m): mirrored or turned");
            // the centre: lowered by at most kSolverLakeDeepen
            float g0 = g.H(0f, 0f);
            for (float y = g0 - 3f; y < g0; y += 0.05f)
                if (Carved(net, g, new Vector3(0f, y, 0f)) < 0f) { Assert.That(g0 - y, Is.LessThanOrEqualTo(CaveNetwork.kSolverLakeDeepen + 0.06f), "centre lowered too far"); break; }
            Assert.That(Carved(net, g, new Vector3(0f, g0 - 0.5f, 0f)), Is.LessThan(0f), "the centre is not deepened");
        }

        [Test]
        public void SolverLake_IslandDropped()
        {
            var bowl = Bowl(out Vector2 axis);
            var g = new Ground((x, z) => bowl.H(x, z) + Mathf.Max(0f, 3f - 0.2f * Mathf.Sqrt((x - 20f) * (x - 20f) + z * z)), -1f, 20f);
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            LogAssert.Expect(LogType.Warning, new Regex("island"));
            net.MergeRegion(new Vector2Int(0, 0), LakeRegion(new Rect(-300f, -300f, 600f, 600f), Vector2.zero, axis, new Vector2(88f, 46f), 0f, 2f));
            Assert.That(net.ChannelCount, Is.EqualTo(0), "a basin round an island would leave it floating");
        }

        [Test]
        public void Merge_DropsPrimBeyondGatePad()
        {
            var g = new Ground((x, z) => 0f, -1f, 1f);
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            LogAssert.Expect(LogType.Warning, new Regex("dropped 1 "));
            net.MergeRegion(new Vector2Int(0, 0), LakeRegion(new Rect(0f, 0f, 100f, 100f), new Vector2(50f, 50f), Vector2.right, new Vector2(600f, 600f), 1f, 1f));
            Assert.IsTrue(net.HasRegion(new Vector2Int(0, 0)));
            Assert.That(net.ChannelCount, Is.EqualTo(0));
            var p = new Vector3(50f, -0.3f, 50f);
            Assert.That(Carved(net, g, p), Is.EqualTo(g.SampleUncarved(p, 0f)));
        }

        // ---- the bed query ----

        [Test]
        public void TryGetBed_FindsTheChannel()
        {
            var g = Slope();
            var net = Settings(CaveSettings.HydrologyMode.Runtime).Network(CaveFrame.Flat, g);
            Assert.IsFalse(net.TryGetBed(new Vector2(100f, 0f), out _, out _, out _), "nothing merged");
            net.MergeRegion(new Vector2Int(0, 0), Region(new Rect(0f, -150f, 300f, 300f), River(g, new Vector2(0f, 0f), Vector2.right, 60, 4f, 1.5f)));
            Assert.IsTrue(net.TryGetBed(new Vector2(100f, 1f), out float bed, out float hw, out float q));
            Assert.AreEqual(g.H(100f, 0f) - 1.5f, bed, 0.05);
            Assert.AreEqual(4f, hw, 1e-3);
            Assert.AreEqual(3.2f, q, 0.05);
            Assert.IsFalse(net.TryGetBed(new Vector2(100f, 80f), out _, out _, out _), "outside the corridor");
        }

        // ---- Runtime with nothing merged ----

        [Test]
        public void NoHydrology_BitIdentical()
        {
            var g = Slope();
            var off = Settings(CaveSettings.HydrologyMode.Off, tunnels: true);
            off.levels = new[] { -5f, -20f }; off.shellAlt = -10f; off.pCavern = 0.35f;
            var run = Settings(CaveSettings.HydrologyMode.Runtime, tunnels: true);
            run.levels = off.levels; run.shellAlt = off.shellAlt; run.pCavern = off.pCavern;
            var a = off.Network(CaveFrame.Flat, g);
            var b = run.Network(CaveFrame.Flat, g);
            Assert.IsFalse(a.RuntimeHydrology);
            Assert.IsTrue(b.RuntimeHydrology);
            Assert.Greater(b.SkyTop, a.SkyTop, "Runtime widens the band");
            int carved = 0;
            for (int i = 0; i < 200; i++)
            {
                float x = -300f + 600f * ((i * 37) % 200) / 200f, z = -300f + 600f * ((i * 91) % 200) / 200f;
                float y = -60f + 90f * ((i * 53) % 200) / 200f;
                var p = new Vector3(x, y, z);
                float va = Carved(a, g, p), vb = Carved(b, g, p);
                Assert.That(BitConverter.ToInt32(BitConverter.GetBytes(vb), 0), Is.EqualTo(BitConverter.ToInt32(BitConverter.GetBytes(va), 0)), $"at {p}");
                if (va != g.SampleUncarved(p, 0f)) carved++;
            }
            Assert.Greater(carved, 0, "no point is carved by the caves: the comparison proves little");
        }

        [Test]
        public void NotRuntime_MergeIgnored()
        {
            var g = Slope();
            var net = Settings(CaveSettings.HydrologyMode.Baked).Network(CaveFrame.Flat, g);
            Assert.IsFalse(net.RuntimeHydrology);
            LogAssert.Expect(LogType.Warning, new Regex("not in Runtime"));
            var r = net.MergeRegion(new Vector2Int(0, 0), Region(new Rect(0f, -150f, 300f, 300f), River(g, new Vector2(0f, 0f), Vector2.right, 60, 4f, 1.5f)));
            Assert.That(r.width, Is.EqualTo(0f));
            Assert.IsFalse(net.HasRegion(new Vector2Int(0, 0)));
            Assert.That(net.ChannelCount, Is.EqualTo(0));
        }

        // ---- GPU ----

        [Test]
        public void Runtime_GpuMatchesCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWaterLabWorld);
            Assert.IsNotNull(asset, kWaterLabWorld);
            var h = AssetDatabase.LoadAssetAtPath<HydrologyAsset>(kWaterLabHydrology);
            Assert.IsNotNull(h, kWaterLabHydrology);
            var world = UnityEngine.Object.Instantiate(asset);
            _made.Add(world);
            var caves = UnityEngine.Object.Instantiate(world.caves);
            _made.Add(caves);
            caves.hydrologyMode = CaveSettings.HydrologyMode.Runtime;
            world.caves = caves;
            var net = caves.Network(CaveFrame.Flat, world);
            Assert.IsTrue(net.RuntimeHydrology, "the WaterLab world has no height bounds");
            net.MergeRegion(new Vector2Int(0, 0), RegionHydrology.FromAsset(h));
            Assert.That(net.ChannelCount, Is.GreaterThan(0));
            // a river point the merged network carves just above its (guarded) bed, longest rivers first, so parity is
            // exercised wherever the guard leaves the rivers
            var rivers = new List<HydrologyAsset.RiverData>();
            foreach (var r in h.rivers) if (r.points != null && r.points.Length >= 2) rivers.Add(r);
            rivers.Sort((p, q) => q.points.Length.CompareTo(p.points.Length));
            Vector3 c = default;
            bool found = false;
            foreach (var r in rivers)
            {
                for (int k = 1; k < 16 && !found; k++)
                {
                    Vector3 pt = r.points[k * (r.points.Length - 1) / 16];
                    if (!net.TryGetBed(new Vector2(pt.x, pt.z), out float bed, out _, out _)) continue;
                    var p = new Vector3(pt.x, bed + 0.3f, pt.z);
                    if (world.SampleUncarved(p, 1f) > 0f && world.Sample(p, 1f) < 0f) { c = new Vector3(pt.x, bed + 1f, pt.z); found = true; }
                }
                if (found) break;
            }
            Assert.IsTrue(found, "no river of the WaterLab asset is carved over its bed in Runtime mode");
            var st = CaveGpuParityTests.Compare(world, net, c, 1f, "runtime river channel");
            Assert.Greater(st.carved, 0, "the grid around the channel is not carved, so parity proves nothing");
        }
    }
}
