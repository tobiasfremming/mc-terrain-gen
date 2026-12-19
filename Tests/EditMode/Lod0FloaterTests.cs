using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The generator floater checks at LOD0's sample spacing, 0.5 m with fw 0.5, where the 3D-noise generators
    // make 5 to 18 times more specks than at the 1-4 m their own tests sampled
    // (docs/terrain-research/2026-12-19-floater-diagnosis.md 2.4). "Attached" is 18-connected, as the mesh joins
    // rock, so a test counts what the mesh would show: every solid piece not reaching the box's boundary.
    // The boxes are the diagnosis model's (2026-12-19-floater-model/fwfloor.py), so counts compare with it.
    public class Lod0FloaterTests
    {
        const float Step = 0.5f;
        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // Pieces of rock (density > 0) in the box lo + (0..n-1) * step that do not reach its boundary, 18-connected;
        // each piece's largest bounding-box extent in metres.
        internal static List<float> Floaters(Func<Vector3, float> density, Vector3 lo, Vector3Int n, float step)
        {
            int nx = n.x, ny = n.y, nz = n.z, total = nx * ny * nz;
            var solid = new bool[total];
            for (int z = 0, i = 0; z < nz; z++)
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++, i++)
                        solid[i] = density(lo + new Vector3(x, y, z) * step) > 0f;
            var label = new int[total];   // 0 unseen, 1 attached, 2 floater (visited)
            var q = new Queue<int>();
            for (int z = 0, i = 0; z < nz; z++)
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++, i++)
                        if (solid[i] && (x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1)) { label[i] = 1; q.Enqueue(i); }
            Flood(solid, label, q, nx, ny, nz, 1, null);
            var sizes = new List<float>();
            var box = new int[6];
            for (int i = 0; i < total; i++)
            {
                if (!solid[i] || label[i] != 0) continue;
                label[i] = 2;
                q.Enqueue(i);
                box[0] = box[1] = box[2] = int.MaxValue; box[3] = box[4] = box[5] = int.MinValue;
                Flood(solid, label, q, nx, ny, nz, 2, box);
                sizes.Add(Mathf.Max(box[3] - box[0], Mathf.Max(box[4] - box[1], box[5] - box[2])) * step);
            }
            sizes.Sort();
            return sizes;
        }

        static void Flood(bool[] solid, int[] label, Queue<int> q, int nx, int ny, int nz, int mark, int[] box)
        {
            int sxy = nx * ny;
            while (q.Count > 0)
            {
                int i = q.Dequeue();
                int z = i / sxy, y = (i / nx) % ny, x = i % nx;
                if (box != null)
                {
                    box[0] = Math.Min(box[0], x); box[1] = Math.Min(box[1], y); box[2] = Math.Min(box[2], z);
                    box[3] = Math.Max(box[3], x); box[4] = Math.Max(box[4], y); box[5] = Math.Max(box[5], z);
                }
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx != 0 && dy != 0 && dz != 0) continue;   // 18-connected
                            int xx = x + dx, yy = y + dy, zz = z + dz;
                            if (xx < 0 || yy < 0 || zz < 0 || xx >= nx || yy >= ny || zz >= nz) continue;
                            int j = (zz * ny + yy) * nx + xx;
                            if (!solid[j] || label[j] != 0) continue;
                            label[j] = mark;
                            q.Enqueue(j);
                        }
            }
        }

        static Vector3Int Count(Vector3 size) => new Vector3Int(Mathf.RoundToInt(size.x / Step) + 1, Mathf.RoundToInt(size.y / Step) + 1, Mathf.RoundToInt(size.z / Step) + 1);

        static string List(List<float> s) => s.Count == 0 ? "none" : string.Join(", ", s.ConvertAll(v => v.ToString("0.0")));

        // Cavernic hall (CavernicMath.HallAir, the model's hall: S 30, inner box 200 x 90 x 200, edge 40), six
        // 64 x 40 x 64 m boxes. Unfloored (minFeature 0) the octaves between 0.5 and 2 m break off specks; with
        // the 1 m floor the mesh carries nothing finer than 1 m. Model: 18 floaters unfloored, 1 (6.4 m) floored.
        [Test]
        public void Cavernic_Lod0_FwFloorRemovesSpecks()
        {
            var boxes = new[] { (0.3f, -6.1f), (2.1f, 20f), (4.7f, 45f), (7.9f, 70f), (10.2f, -6.1f), (3.3f, 30f) };
            var before = new List<float>();
            var after = new List<float>();
            for (int i = 0; i < boxes.Length; i++)
            {
                float z0 = boxes[i].Item1;
                var lo = new Vector3(-37.3f + 11f * i, boxes[i].Item2, -29.7f + 7f * i);
                var n = Count(new Vector3(64f, 40f, 64f));
                before.AddRange(Floaters(p => CavernicMath.HallAir(p.x, p.y, p.z, Step, 30f, 200f, 90f, 200f, 40f, z0, 0f), lo, n, Step));
                after.AddRange(Floaters(p => CavernicMath.HallAir(p.x, p.y, p.z, Step, 30f, 200f, 90f, 200f, 40f, z0), lo, n, Step));
            }
            before.Sort(); after.Sort();
            Debug.Log($"[Lod0FloaterTests] Cavernic, 6 boxes at 0.5 m: unfloored {before.Count} floaters ({List(before)}); " +
                      $"fw floor {CavernicMath.MinFeature} m: {after.Count} ({List(after)})");
            Assert.Greater(before.Count, after.Count, "the floor removed nothing");
            Assert.LessOrEqual(after.Count, 2, $"floored: {List(after)}");
            foreach (float s in after) Assert.GreaterOrEqual(s, 1f, $"a speck under 1 m survives the floor: {List(after)}");
        }

        // Sulfur rock clusters on the plain (the committed SulfurField.asset values: clusters on, 45 m cells),
        // the model's 24 cluster sites, 32 x 16 x 32 m boxes. Model: 19 floaters at meshMinFeature 0, 1 (one sample)
        // at 1.5 m. The asset sets the value; 1.5 is the field's code default.
        [Test]
        public void SulfurClusters_Lod0_MeshMinFeature()
        {
            var f = ScriptableObject.CreateInstance<SulfurField>();
            _made.Add(f);
            f.seed = 3; f.baseHeight = 0f; f.hillAmp = 3f; f.hillScale = 90f; f.bumpAmp = 1.5f; f.bumpScale = 37f;
            f.plateauHeight = 0f; f.rockScale = 5f; f.regionScale = 600f; f.regionDetailScale = 220f;
            f.regionThreshold = 0.33f; f.regionBand = 0.12f; f.rockLift = 0f; f.clusterRockScale = 0.4f;
            f.clusterSpacing = 45f; f.clusterChance = 0.55f; f.clusterRadiusMin = 5f; f.clusterRadiusMax = 10f; f.clusterLift = 0f;
            f.meshMinFeature = 0f;
            var p0 = f.Params();
            var sites = new List<Vector2>();
            uint sd = p0.seed + 11u;
            float CH(int cx, int cz, int k) => SulfurMath.Hash(unchecked((uint)(cx * 7 + k)), unchecked((uint)cz), sd) * (1f / 4294967296f);
            for (int cx = -70; cx < 70 && sites.Count < 24; cx++)
                for (int cz = -70; cz < 70 && sites.Count < 24; cz++)
                {
                    if (CH(cx, cz, 4) >= p0.clusterChance) continue;
                    float R = p0.clusterRMin + (p0.clusterRMax - p0.clusterRMin) * CH(cx, cz, 2);
                    float J = Mathf.Max(0.5f * p0.clusterCell - 1.25f * R - 1f, 0f);
                    var c = new Vector2((cx + 0.5f) * p0.clusterCell + (CH(cx, cz, 0) * 2f - 1f) * J, (cz + 0.5f) * p0.clusterCell + (CH(cx, cz, 1) * 2f - 1f) * J);
                    if (SulfurMath.Region(ref p0, c.x, c.y) > 0f) continue;
                    sites.Add(c);
                }
            Assert.AreEqual(24, sites.Count, "cluster sites");
            var counts = new Dictionary<float, List<float>>();
            foreach (float mf in new[] { 0f, 1.5f })
            {
                f.meshMinFeature = mf;
                var p = f.Params();
                var all = new List<float>();
                foreach (var c in sites)
                    all.AddRange(Floaters(q => SulfurMath.Density(ref p, q.x, q.y, q.z, Step), new Vector3(c.x - 16.3f, -6f, c.y - 16.7f), Count(new Vector3(32f, 16f, 32f)), Step));
                all.Sort();
                counts[mf] = all;
                Debug.Log($"[Lod0FloaterTests] Sulfur clusters, 24 sites at 0.5 m, meshMinFeature {mf}: {all.Count} floaters ({List(all)})");
            }
            Assert.Greater(counts[0f].Count, counts[1.5f].Count, "meshMinFeature 1.5 removed nothing");
            Assert.LessOrEqual(counts[1.5f].Count, 3, $"meshMinFeature 1.5: {List(counts[1.5f])}");
        }

        // Caves (CaveNetwork: wall detail, rock blocks, speleothems) with the shipped Config/CaveSettings.asset
        // (wallDetailAmp 3, rockBlocks 1/3, rockBevel 3.5: the bevel rule met with no margin), round the first
        // three caverns and two tunnel junctions of the flat network, 35 x 25 x 35 m boxes in deep rock.
        [Test]
        public void Caves_Lod0_ShippedSettings()
        {
            var asset = AssetDatabase.LoadAssetAtPath<CaveSettings>("Assets/TerrainGen/Config/CaveSettings.asset");
            Assert.IsNotNull(asset);
            var s = UnityEngine.Object.Instantiate(asset);
            _made.Add(s);
            var net = new CaveNetwork(s, CaveFrame.Flat);
            Func<Vector3, float> rock = q => 200f - q.y;
            var sites = new List<(string, Vector3)>();
            var tmp = new List<CaveEdge>();
            int caverns = 0, junctions = 0;
            for (int x = -4; x <= 4; x++)
                for (int z = -4; z <= 4; z++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n)) continue;
                    if (n.cavern && caverns < 3) { caverns++; sites.Add(($"cavern {n.cell}", n.pos)); continue; }
                    tmp.Clear();
                    net.EdgesOf(n.cell, tmp);
                    if (!n.cavern && tmp.Count >= 3 && junctions < 2) { junctions++; sites.Add(($"junction {n.cell}", n.pos)); }
                }
            Assert.AreEqual(3, caverns, "caverns");
            Assert.Greater(junctions, 0, "junctions");
            var size = new Vector3(35f, 25f, 35f);
            int total = 0;
            var report = new List<string>();
            foreach (var (name, pos) in sites)
            {
                var fl = Floaters(q => net.Carve(q, rock(q), Step, rock, 1f), pos - 0.5f * size, Count(size), Step);
                total += fl.Count;
                report.Add($"{name}: {fl.Count} ({List(fl)})");
            }
            Debug.Log($"[Lod0FloaterTests] Caves at 0.5 m, shipped CaveSettings: {total} floaters; " + string.Join("; ", report));
            Assert.AreEqual(0, total, string.Join("; ", report));
        }

        // Crystal caves (CaveNetwork.Crystal.cs) with the shipped Config/CaveSettings.asset: every crystal chamber
        // within the lab's 1500 m, a 40 x 20 x 40 m box round each (the whole 30 x 15 x 9 m chamber, its walls'
        // detail and the passages' mouths) in deep rock. Offline model: 0 floaters in the 4 shipped chambers. (With
        // every cavern a crystal cave the model finds 3 one-voxel-to-1.5 m specks on the flat floor and slab ceiling
        // in 12 chambers, where ordinary caverns in the same boxes have 8 in 16: the wall detail's bedding, not the
        // chamber.)
        [Test]
        public void Caves_Lod0_CrystalChambers()
        {
            var asset = AssetDatabase.LoadAssetAtPath<CaveSettings>("Assets/TerrainGen/Config/CaveSettings.asset");
            Assert.IsNotNull(asset);
            var s = UnityEngine.Object.Instantiate(asset);
            _made.Add(s);
            var net = new CaveNetwork(s, CaveFrame.Flat);
            Func<Vector3, float> rock = q => 200f - q.y;
            var chambers = new List<CaveNode>();
            net.CrystalCavernsNear(Vector2.zero, 1500f, chambers);
            Assert.Greater(chambers.Count, 0, $"no crystal cave within 1500 m (pCrystal {s.pCrystal})");
            var size = new Vector3(40f, 20f, 40f);
            int total = 0;
            var report = new List<string>();
            foreach (var n in chambers)
            {
                Vector3 c = net.Unwarped(n.pos, 1f);
                c.y = n.floorAlt + 4.5f;
                var fl = Floaters(q => net.Carve(q, rock(q), Step, rock, 1f), c - 0.5f * size, Count(size), Step);
                total += fl.Count;
                report.Add($"crystal {n.cell}: {fl.Count} ({List(fl)})");
            }
            Debug.Log($"[Lod0FloaterTests] Crystal caves at 0.5 m, shipped CaveSettings: {total} floaters in {chambers.Count} chambers; " + string.Join("; ", report));
            Assert.AreEqual(0, total, string.Join("; ", report));
        }
    }
}
