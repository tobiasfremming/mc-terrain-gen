using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class CaveNetworkTests
    {
        static CaveSettings MakeSettings()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>(); // field initialisers = Design defaults
            return s;
        }

        // The flat shell layer: find its y cell index.
        static int FlatShellY(CaveNetwork net)
        {
            for (int y = -5; y <= 5; y++)
                if (net.IsShellCell(new Vector3Int(0, y, 0))) return y;
            return int.MinValue;
        }

        [Test]
        public void ShellCells_FormOneRadialLayer_Flat()
        {
            var net = new CaveNetwork(MakeSettings(), CaveFrame.Flat);
            var rng = new System.Random(1);
            for (int i = 0; i < 200; i++)
            {
                int x = rng.Next(-500, 500), z = rng.Next(-500, 500), count = 0;
                for (int y = -8; y <= 8; y++)
                    if (net.IsShellCell(new Vector3Int(x, y, z))) count++;
                Assert.AreEqual(1, count, $"column ({x},{z})");
            }
        }

        [Test]
        public void Node_Deterministic()
        {
            var s = MakeSettings();
            var a = new CaveNetwork(s, CaveFrame.Flat);
            var b = new CaveNetwork(s, CaveFrame.Flat);
            int y = FlatShellY(a);
            for (int i = 0; i < 100; i++)
            {
                var c = new Vector3Int(i * 7 - 300, y, i * 13 - 600);
                // Task 5d: some cells have no node (nodeDropout); both networks agree
                bool ha = a.TryGetNode(c, out var na), hb = b.TryGetNode(c, out var nb);
                Assert.AreEqual(ha, hb);
                if (!ha) continue;
                Assert.AreEqual(na.hash, nb.hash);
                Assert.AreEqual(na.pos, nb.pos);
                Assert.AreEqual(na.level, nb.level);
                Assert.AreEqual(na.cavern, nb.cavern);
                Assert.AreEqual(na.radii, nb.radii);
            }
        }

        static bool Has(List<CaveEdge> edges, Vector3Int other)
        {
            foreach (var e in edges) if (e.b.cell == other) return true;
            return false;
        }

        [Test]
        public void Edges_Symmetric()
        {
            var net = new CaveNetwork(MakeSettings(), CaveFrame.Flat);
            int y = FlatShellY(net);
            var ea = new List<CaveEdge>();
            var eb = new List<CaveEdge>();
            for (int ax = 0; ax < 12; ax++)
                for (int az = 0; az < 12; az++)
                    for (int bx = 0; bx < 12; bx++)
                        for (int bz = 0; bz < 12; bz++)
                        {
                            var A = new Vector3Int(ax, y, az);
                            var B = new Vector3Int(bx, y, bz);
                            if (A == B) continue;
                            ea.Clear(); eb.Clear();
                            net.EdgesOf(A, ea); net.EdgesOf(B, eb);
                            Assert.AreEqual(Has(ea, B), Has(eb, A), $"{A} <-> {B}");
                        }
        }

        // Task 5d: a dendritic network (trunks and tributaries), not a
        // labyrinth. Over 20 x 20 cells: mean node degree 1.6-2.4, at most 35 %
        // of nodes are junctions (degree >= 3), and >= 85 % of the nodes sit in
        // systems of at least 4 nodes (no scatter of isolated pairs).
        [Test]
        public void Network_Dendritic()
        {
            var net = new CaveNetwork(MakeSettings(), CaveFrame.Flat);
            int y = FlatShellY(net);
            const int N = 20;
            var parent = new Dictionary<Vector3Int, Vector3Int>();
            Vector3Int Find(Vector3Int c) { while (parent[c] != c) { parent[c] = parent[parent[c]]; c = parent[c]; } return c; }
            var edges = new List<CaveEdge>();
            int nodes = 0, degSum = 0, junctions = 0;
            for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                    if (net.TryGetNode(new Vector3Int(x, y, z), out _)) parent[new Vector3Int(x, y, z)] = new Vector3Int(x, y, z);
            foreach (var c in new List<Vector3Int>(parent.Keys))
            {
                edges.Clear();
                net.EdgesOf(c, edges);
                nodes++;
                degSum += edges.Count;
                if (edges.Count >= 3) junctions++;
                foreach (var e in edges)
                    if (parent.ContainsKey(e.b.cell)) parent[Find(c)] = Find(e.b.cell);
            }
            var sizes = new Dictionary<Vector3Int, int>();
            // (Find compresses paths, writing the dictionary: iterate a copy of the keys)
            var cells = new List<Vector3Int>(parent.Keys);
            foreach (var c in cells) { var r = Find(c); sizes[r] = sizes.TryGetValue(r, out var v) ? v + 1 : 1; }
            int inSystems = 0;
            foreach (var c in cells) if (sizes[Find(c)] >= 4) inSystems++;
            float mean = degSum / (float)nodes;
            Debug.Log($"[CaveNetworkTests] {nodes} nodes: mean degree {mean:F2}, {junctions} junctions, {sizes.Count} systems, {inSystems} nodes in systems >= 4");
            Assert.That(mean, Is.InRange(1.6f, 2.4f));
            Assert.LessOrEqual(junctions, Mathf.CeilToInt(0.35f * nodes));
            Assert.GreaterOrEqual(inSystems, Mathf.CeilToInt(0.85f * nodes));
        }

        [Test]
        public void RiverEdges_OnlyBetweenLevels()
        {
            var s = MakeSettings();
            s.pRiver = 1f; // make rivers common so the check bites
            var net = new CaveNetwork(s, CaveFrame.Flat);
            int y = FlatShellY(net);
            var edges = new List<CaveEdge>();
            int rivers = 0;
            for (int x = 0; x < 20; x++)
                for (int z = 0; z < 20; z++)
                {
                    edges.Clear();
                    net.EdgesOf(new Vector3Int(x, y, z), edges);
                    foreach (var e in edges)
                        if (e.river) { rivers++; Assert.AreNotEqual(e.a.level, e.b.level); }
                }
            Assert.Greater(rivers, 0);
        }

        [Test]
        public void Planet_NodesAtLevelAltitude()
        {
            var s = MakeSettings();
            var frame = CaveFrame.Planet(Vector3.zero, 100000f);
            var net = new CaveNetwork(s, frame);
            // Cells near the +X axis: centre ~ (radius + shellAlt, 0, 0).
            int cx = Mathf.RoundToInt((100000f + s.shellAlt) / s.cellSize);
            int found = 0;
            for (int dx = -2; dx <= 2 && found < 20; dx++)
                for (int y = -6; y <= 6; y++)
                    for (int z = -6; z <= 6; z++)
                        if (net.TryGetNode(new Vector3Int(cx + dx, y, z), out var n))
                        {
                            found++;
                            Assert.AreEqual(s.levels[n.level], frame.Altitude(n.pos), 1e-2f);
                        }
            Assert.Greater(found, 0);
        }
    }
}
