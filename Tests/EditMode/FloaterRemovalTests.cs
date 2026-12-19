using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Floater removal (docs/terrain-research/2026-12-19-floater-diagnosis.md): the rule is 18-connected, as the
    // marching-cubes table joins rock, on the CPU (ChunkMesher.RemoveFloaters) and the GPU (TerrainMesh.compute
    // CSFloaters) alike, and rock clusters stand on the ground the mesher leaves (FindGround).
    public class FloaterRemovalTests
    {
        const int Cells = 32, H = Cells + 3;   // LOD0: 32 cells, the halo grid ChunkMesher and CSFloaters work on
        const string kMeshCompute = "Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute";

        readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        static int I(int x, int y, int z) => (z * H + y) * H + x;

        // A slab (y <= 4, in the bottom band: attached), a one-sample spike on it at (16, 5, 16), and a 2^3 chip
        // whose lowest corner sample sits one step off the spike along `touch` (+1/0 per axis, y always +1).
        static float[] ChipGrid(Vector3Int touch)
        {
            var g = new float[H * H * H];
            for (int z = 0; z < H; z++)
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < H; x++)
                        g[I(x, y, z)] = y <= 4 ? 1f : -1f;
            g[I(16, 5, 16)] = 1f;
            for (int dz = 0; dz < 2; dz++)
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                        g[I(16 + touch.x + dx, 5 + touch.y + dy, 16 + touch.z + dz)] = 1f;
            return g;
        }

        static bool ChipSolid(float[] g, Vector3Int touch)
        {
            bool all = true, any = false;
            for (int dz = 0; dz < 2; dz++)
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        bool s = g[I(16 + touch.x + dx, 5 + touch.y + dy, 16 + touch.z + dz)] > 0f;
                        all &= s; any |= s;
                    }
            Assert.AreEqual(all, any, "the chip was half removed");
            return all;
        }

        static readonly Vector3Int kCorner = new Vector3Int(1, 1, 1);   // body diagonal: the mesh draws two pieces
        static readonly Vector3Int kEdge = new Vector3Int(1, 1, 0);     // face diagonal: the mesh joins them

        [Test]
        public void Cpu_CornerChip_Removed_EdgeChip_Kept()
        {
            var corner = ChipGrid(kCorner);
            Assert.IsTrue(ChunkMesher.RemoveFloatersOnGrid(corner, H, H, H), "nothing removed");
            Assert.IsFalse(ChipSolid(corner, kCorner), "a chip touching rock only at a corner is kept");
            Assert.Greater(corner[I(16, 5, 16)], 0f, "the spike went with it");

            var edge = ChipGrid(kEdge);
            Assert.IsFalse(ChunkMesher.RemoveFloatersOnGrid(edge, H, H, H), "something removed");
            Assert.IsTrue(ChipSolid(edge, kEdge), "a chip joined across a face diagonal was removed");
        }

        // The probe replays the CPU rule: a point in the corner chip is a floater, one in the edge chip is not.
        [Test]
        public void Probe_FollowsTheRule()
        {
            var f = ScriptableObject.CreateInstance<GridField>();
            _made.Add(f);
            f.step = 0.5f;
            f.origin = -Vector3.one * 0.5f;   // chunk (0,0,0)'s halo grid origin
            f.grid = ChipGrid(kCorner);
            var probe = new ChunkFloaterProbe(f, Cells, 0.5f, 0f);
            Vector3 inChip = f.origin + new Vector3(17.5f, 6.5f, 17.5f) * 0.5f;   // the chip's cell centre
            Assert.IsTrue(probe.IsFloater(inChip), "the corner chip is not a floater to the probe");
            f.grid = ChipGrid(kEdge);
            probe = new ChunkFloaterProbe(f, Cells, 0.5f, 0f);
            Assert.IsFalse(probe.IsFloater(f.origin + new Vector3(17.5f, 6.5f, 16.5f) * 0.5f), "the edge chip is a floater to the probe");
        }

        // CSFloaters leaves exactly what RemoveFloatersOnGrid leaves: on the corner and edge chips, on a dense
        // random grid (thousands of pieces, corner and edge contacts everywhere), and on a sampled cave chunk.
        [Test, Category("GPU")]
        public void Gpu_MaskEqualsCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kMeshCompute);
            Assert.IsNotNull(cs, kMeshCompute);

            AssertSameMask(cs, ChipGrid(kCorner), "corner chip", out int removed);
            Assert.Greater(removed, 0, "corner chip: the GPU kept it");
            AssertSameMask(cs, ChipGrid(kEdge), "edge chip", out removed);
            Assert.AreEqual(0, removed, "edge chip: the GPU removed it");

            var rnd = new System.Random(7);
            var noise = new float[H * H * H];
            // 15 %, not 30 %: 18-way, the site-percolation threshold is ~0.137,
            // so at 30 % nearly everything joins the edge-attached rock (12 of
            // 16335 removed). At 15 % (seed 7) 873 of 10615 go, with corner
            // and edge contacts everywhere (offline replay of RemoveFloaters).
            for (int i = 0; i < noise.Length; i++) noise[i] = rnd.NextDouble() < 0.15 ? 1f : -1f;
            for (int z = 0; z < H; z++) for (int x = 0; x < H; x++) for (int y = 0; y <= 3; y++) noise[I(x, y, z)] = 1f;
            AssertSameMask(cs, noise, "random 15 % grid", out removed);
            Assert.Greater(removed, 100, "random grid: too few removals to compare");

            var cave = CaveChunk(out string where);
            AssertSameMask(cs, cave, where, out removed);
        }

        static void AssertSameMask(ComputeShader cs, float[] grid, string what, out int removed)
        {
            var cpu = (float[])grid.Clone();
            var gpu = (float[])grid.Clone();
            ChunkMesher.RemoveFloatersOnGrid(cpu, H, H, H);
            Assert.IsTrue(TerrainGpuMesher.RunFloatersForTest(cs, gpu, Cells, 0f), "CSFloaters did not run");
            removed = 0;
            int diff = 0, firstDiff = -1, solid = 0;
            for (int i = 0; i < grid.Length; i++)
            {
                if (grid[i] > 0f) solid++;
                bool c = cpu[i] > 0f, g = gpu[i] > 0f;
                if (grid[i] > 0f && !c) removed++;
                if (c != g) { diff++; if (firstDiff < 0) firstDiff = i; }
            }
            Debug.Log($"[FloaterRemovalTests] {what}: {solid} solid samples, {removed} removed (CPU), {diff} differ");
            Assert.AreEqual(0, diff, $"{what}: GPU and CPU masks differ at {diff} samples (first at index {firstDiff})");
        }

        // The LOD0 halo grid of a chunk in a Cavernic hall of the shipped world and cave settings (a fault rift's
        // hall: the generator the diagnosis found specks in), sampled on the CPU. The first of a few chunks round
        // the hall's water point that removes something, else the last one with rock and air.
        float[] CaveChunk(out string where)
        {
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>("Assets/TerrainGen/Config/BiomeWorld.asset");
            var caves = AssetDatabase.LoadAssetAtPath<CaveSettings>("Assets/TerrainGen/Config/CaveSettings.asset");
            Assert.IsNotNull(asset); Assert.IsNotNull(caves);
            var world = Object.Instantiate(asset);
            var s = Object.Instantiate(caves);
            _made.Add(world); _made.Add(s);
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 3000f, greats);
            Vector3 c;
            int gi = greats.FindIndex(x => x.style == 1);
            if (gi >= 0) { var g = greats[gi]; c = new Vector3(g.centre.x, g.floorAlt - 10f, g.centre.z); where = $"fault rift hall at {c}"; }
            else
            {
                Assert.IsTrue(net.TryGetNode(new Vector3Int(0, -1, 0), out var n) || net.TryGetNode(new Vector3Int(1, -1, 0), out n), "no cave node");
                c = n.pos; where = $"cave node at {c}";
            }
            const float step = 0.5f, size = Cells * step;
            var grid = new float[H * H * H];
            float[] last = null;
            for (int k = 0; k < 6; k++)
            {
                Vector3 p = c + new Vector3(k * 11f, (k % 3) * 9f, (k / 2) * 7f);
                var key = new Vector3Int(Mathf.FloorToInt(p.x / size), Mathf.FloorToInt(p.y / size), Mathf.FloorToInt(p.z / size));
                Vector3 origin = (Vector3)key * size - Vector3.one * step;
                world.SampleGrid(origin, H, H, H, step, grid);
                int solid = 0;
                for (int i = 0; i < grid.Length; i++) { grid[i] -= world.isoLevel; if (grid[i] > 0f) solid++; }
                if (solid == 0 || solid == grid.Length) continue;
                last = (float[])grid.Clone();
                if (ChunkMesher.RemoveFloatersOnGrid((float[])grid.Clone(), H, H, H)) { where += $", chunk {key} (removes)"; return last; }
            }
            Assert.IsNotNull(last, $"{where}: no chunk with rock and air");
            where += " (no chunk removed anything)";
            return last;
        }

        // A rock cluster anchor over a floating ball the mesher removes lands on the ground under it, not on the ball.
        [Test]
        public void RockGround_SkipsRemovedFloater()
        {
            var f = ScriptableObject.CreateInstance<BallOverGround>();
            _made.Add(f);
            var probe = new ChunkFloaterProbe(f, Cells, 0.5f, 0f);
            Vector3 anchor = new Vector3(8f, 0f, 8f);
            Assert.IsTrue(PlantScatter.FlatRockGroundForTest(f, null, anchor, 30f, -10f, 0.5f, out float hOff), "no ground without the probe");
            Assert.AreEqual(9.5f, hOff, 0.1f, "without the probe the search should stop on the ball's top");
            Assert.IsTrue(PlantScatter.FlatRockGroundForTest(f, probe, anchor, 30f, -10f, 0.5f, out float h), "no ground with the probe");
            Assert.AreEqual(2f, h, 0.1f, "the rock sits on the removed floater, not the ground");
        }

        // Rock below y = 2 and a 1.5 m ball at (8, 8, 8), inside chunk (0, 0, 0) of a 16 m LOD0 chunk.
        sealed class BallOverGround : DensityField
        {
            public override float Sample(Vector3 p, float fw)
                => Mathf.Max(2f - p.y, 1.5f - (p - new Vector3(8f, 8f, 8f)).magnitude);
        }

        // A fixed grid (nearest sample), for the probe.
        sealed class GridField : DensityField
        {
            public float[] grid;
            public Vector3 origin;
            public float step;
            public override float Sample(Vector3 p, float fw)
            {
                Vector3 l = (p - origin) / step;
                int x = Mathf.RoundToInt(l.x), y = Mathf.RoundToInt(l.y), z = Mathf.RoundToInt(l.z);
                if (x < 0 || y < 0 || z < 0 || x >= H || y >= H || z >= H) return y < 5 ? 1f : -1f;
                return grid[I(x, y, z)];
            }
        }
    }
}
