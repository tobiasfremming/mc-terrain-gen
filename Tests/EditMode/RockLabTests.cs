using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // RockLab: the lab world (RockLabSetup) has rocks of every size class on every biome tile (in clusters), few
    // on Frost, and the gallery's rows sit on the ground. The world is built in memory exactly as the builder
    // does it - copies of the seven shared biome assets with their plants and colony grammars, plus the rock
    // species and the biome's rock clusters - with
    // in-memory prototype sets (2 variants) so nothing is saved. Plots are built through
    // PlantScatter.BuildFlatPlotForTest, the code the scatter workers run. One seed (the PlantWorld's 5150).
    public class RockLabTests
    {
        const float kPlot = 24f;
        readonly List<Object> _made = new List<Object>();
        BiomeDensityField _world;
        PlantWorld _plants;
        // Per species index (as BuildFlatPlotForTest reports it): biome slot and size class, or slot -1 if not a rock.
        readonly List<(int slot, RockSizeClass c)> _species = new List<(int, RockSizeClass)>();
        readonly List<PlantSpecies> _speciesRef = new List<PlantSpecies>();

        T Keep<T>(T o) where T : Object
        {
            o.hideFlags = HideFlags.HideAndDontSave;
            _made.Add(o);
            return o;
        }

        [OneTimeSetUp]
        public void SetUp()
        {
            var sets = new Dictionary<(string, RockSizeClass), RockPrototypeSet>();
            RockPrototypeSet SetFor(string style, RockSizeClass c)
            {
                if (sets.TryGetValue((style, c), out var have)) return have;
                var st = AssetDatabase.LoadAssetAtPath<RockStyle>("Assets/TerrainGen/Config/Rocks/Styles/" + style + ".asset");
                if (st == null) st = Keep(RockStylePresets.Create(style));
                var set = Keep(ScriptableObject.CreateInstance<RockPrototypeSet>());
                set.style = st;
                set.sizeClass = c;
                set.variantCount = 2;
                set.seed = StableHash(style) ^ (uint)((int)c * 7919 + 1);
                set.Ensure(true);
                sets[(style, c)] = set;
                return set;
            }

            var slots = new Biome[RockLabSetup.Table.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                var row = RockLabSetup.Table[i];
                string path = "Assets/TerrainGen/Config/" + row.biome + "Biome.asset";
                var src = AssetDatabase.LoadAssetAtPath<Biome>(path);
                Assert.IsNotNull(src, path);
                var copy = Keep(Object.Instantiate(src));
                Assert.Greater(RockLabSetup.AddRocks(copy, row, SetFor), 0, row.biome + ": rock species added");
                slots[i] = copy;
            }
            _world = Keep(ScriptableObject.CreateInstance<BiomeDensityField>());
            RockLabSetup.ConfigureWorld(_world, slots, AssetDatabase.LoadAssetAtPath<BiomeDensityField>("Assets/TerrainGen/Config/BiomeWorld.asset"));

            _plants = Keep(ScriptableObject.CreateInstance<PlantWorld>());
            _plants.seed = 5150;
            _plants.plotSize = kPlot;
            _plants.species = new PlantSpecies[0];

            _species.Clear();
            _speciesRef.Clear();
            for (int b = 0; b < _world.BiomeCount; b++)
                foreach (var sp in _world.biomes[b].flora)
                {
                    _speciesRef.Add(sp);
                    _species.Add(sp != null && sp.prototypes is RockPrototypeSet rs ? (b, rs.sizeClass) : (-1, RockSizeClass.Pebble));
                }
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            for (int i = _made.Count - 1; i >= 0; i--) if (_made[i] != null) Object.DestroyImmediate(_made[i]);
            _made.Clear();
        }

        static uint StableHash(string s) { uint h = 2166136261u; foreach (char ch in s) h = (h ^ ch) * 16777619u; return h; }

        static Vector2Int PlotOf(Vector2 xz) => new Vector2Int(Mathf.FloorToInt(xz.x / kPlot), Mathf.FloorToInt(xz.y / kPlot));

        // Rocks of biome `slot` in one plot, counted per size class.
        int[] CountRocks(Vector2Int plot, int slot)
        {
            var counts = new int[4];
            foreach (var inst in PlantScatter.BuildFlatPlotForTest(_plants, _world, _world, 0f, plot.x, plot.y))
            {
                var (s, c) = _species[inst.species];
                if (s == slot) counts[(int)c]++;
            }
            return counts;
        }

        [Test]
        public void EveryTile_HasRocksOfEveryClass()
        {
            // Rocks cluster (RockLabSetup.ClustersFor), so a given plot may be bare: look outward from the tile's
            // centre plot, ring by ring, up to 13 x 13 plots (312 m, inside the tile's 320 m interior), until every
            // class has been seen. Frost's few clusters make it the slowest; Block is the rarest class.
            for (int k = 0; k < RockLabSetup.GalleryTile; k++)
            {
                int slot = RockLabSetup.TileSlots[k];
                string name = RockLabSetup.TileName(k);
                Vector2Int centre = PlotOf(RockLabSetup.TileCentre(k));
                var seen = new bool[4];
                int plots = 0;
                for (int ring = 0; ring <= 6 && !(seen[0] && seen[1] && seen[2] && seen[3]); ring++)
                    for (int dz = -ring; dz <= ring; dz++)
                        for (int dx = -ring; dx <= ring; dx++)
                        {
                            if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != ring) continue;
                            int[] n = CountRocks(centre + new Vector2Int(dx, dz), slot);
                            for (int c = 0; c < 4; c++) seen[c] |= n[c] > 0;
                            plots++;
                        }
                for (int c = 0; c < 4; c++)
                    Assert.IsTrue(seen[c], $"{name}: no {(RockSizeClass)c} within 13 x 13 plots of {centre} ({plots} plots)");
            }
        }

        [Test]
        public void Frost_HasFewerRocks()
        {
            const int frostTile = 6;
            Assert.AreEqual("Frost", RockLabSetup.Table[RockLabSetup.TileSlots[frostTile]].biome);
            var totals = new float[RockLabSetup.GalleryTile];
            for (int k = 0; k < RockLabSetup.GalleryTile; k++)
            {
                int slot = RockLabSetup.TileSlots[k];
                Vector2Int centre = PlotOf(RockLabSetup.TileCentre(k));
                for (int dz = -2; dz <= 2; dz++)
                    for (int dx = -2; dx <= 2; dx++)
                        foreach (int c in CountRocks(centre + new Vector2Int(dx, dz), slot)) totals[k] += c;
            }
            float others = 0f;
            for (int k = 0; k < totals.Length; k++) if (k != frostTile) others += totals[k];
            float mean = others / (totals.Length - 1);
            Assert.Greater(mean, 0f, "the other tiles have rocks");
            Assert.LessOrEqual(totals[frostTile], 0.4f * mean,
                $"Frost {totals[frostTile]} rocks over 5 x 5 plots vs the others' mean {mean} ({string.Join(", ", totals)})");
        }

        // Rocks drawn from a fixed camera at eye height near the pebble nearest the Mountain tile's centre, pitched 15 degrees down, 60
        // degrees vertical, 16:9: instance counts per class and the triangles of the LOD each would draw, with the 5b
        // settings (draw distances 35 / 80 / 250 / 600 m, LODs for boulders and blocks only at 25 % / 55 % of the draw
        // distance, 2048 / 512 / 128-triangle meshes) and with 5c's. The 13 x 13 plots round the tile's centre are
        // built, so rocks beyond about 300 m are counted by neither.
        [Test]
        public void RockCounts_Report()
        {
            int tile = -1;
            for (int k = 0; k < RockLabSetup.GalleryTile; k++) if (RockLabSetup.Table[RockLabSetup.TileSlots[k]].biome == "Mountain") tile = k;
            Assert.GreaterOrEqual(tile, 0, "a Mountain tile");
            Vector2 centre = RockLabSetup.TileCentre(tile);
            Vector2Int cp = PlotOf(centre);
            // Gather the 13 x 13 plots' instances, then stand 1.8 m above the ground 6 m south of the pebble nearest the
            // tile centre (so pebbles at 2-22 m are in view), looking north and 15 degrees down.
            var all = new List<(Vector3 pos, int variant, int species)>();
            for (int dz = -6; dz <= 6; dz++)
                for (int dx = -6; dx <= 6; dx++)
                    foreach (var inst in PlantScatter.BuildFlatPlotForTest(_plants, _world, _world, 0f, cp.x + dx, cp.y + dz))
                        all.Add((inst.pos, inst.variant, inst.species));
            Vector3 anchor = default; float best = float.MaxValue;
            foreach (var it in all)
            {
                if (_species[it.species].slot < 0 || _species[it.species].c != RockSizeClass.Pebble) continue;
                float dc = new Vector2(it.pos.x - centre.x, it.pos.z - centre.y).sqrMagnitude;
                if (dc < best) { best = dc; anchor = it.pos; }
            }
            Assert.Less(best, float.MaxValue, "a pebble in the 13 x 13 plots");
            Vector3 from = new Vector3(anchor.x, anchor.y + 30f, anchor.z - 6f);
            Assert.IsTrue(TerrainQuery.TryFindGround(_world, from, Vector3.up, 0f, 80f, out Vector3 g, out _), "ground under the camera");
            Assert.AreEqual(anchor.y, g.y, 15f, "the camera's ground is the pebble's ground, not another surface");
            Vector3 eye = g + Vector3.up * 1.8f;
            Assert.Greater(eye.y, g.y, "the eye is above the ground");
            // Aim AT the anchor pebble: on the Mountain tile the slope rises ~7 m over the 6 m to it, so a fixed
            // downward pitch looked below it and the frustum held no pebbles at all.
            Vector3 aim = anchor;
            // The frustum is a real (hidden, never rendering) Camera's planes: the same camera the table logs.
            var camGo = new GameObject("RockCounts camera") { hideFlags = HideFlags.HideAndDontSave };
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.fieldOfView = 60f; cam.aspect = 16f / 9f; cam.nearClipPlane = 0.1f; cam.farClipPlane = 700f;
            camGo.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(aim - eye, Vector3.up));
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
            Object.DestroyImmediate(camGo);
            bool anchorSeen = false;

            float[] oldDraw = { 35f, 80f, 250f, 600f };
            var built = new int[4];                            // every rock of the 13 x 13 plots, in view or not
            var instOld = new int[4]; var instNew = new int[4];
            var triOld = new long[4]; var triNew = new long[4];
            var lodNew = new int[4, 3];
            foreach (var inst in all)
            {
                        var (slot, c) = _species[inst.species];
                        if (slot < 0) continue;
                        int ci = (int)c;
                        built[ci]++;
                        PlantSpecies sp = _speciesRef[inst.species];
                        // a box round the rock (the scale is its radius; 2 x the class's largest is generous)
                        if (!GeometryUtility.TestPlanesAABB(planes, new Bounds(inst.pos, Vector3.one * (2f * sp.scaleRange.y)))) continue;
                        float d = (inst.pos - eye).magnitude;
                        if (inst.pos == anchor) anchorSeen = true;
                        var set = (RockPrototypeSet)sp.prototypes;

                        if (d <= oldDraw[ci])
                        {
                            instOld[ci]++;
                            int lod = ci < 2 ? 0 : d > 0.55f * oldDraw[ci] ? 2 : d > 0.25f * oldDraw[ci] ? 1 : 0;
                            triOld[ci] += 8 << (2 * (4 - lod));   // 8 * 4^(4 - lod)
                        }
                        if (d <= sp.cullDistance)
                        {
                            instNew[ci]++;
                            int lod = !sp.useLod ? 0 : d > sp.lod2Distance ? 2 : d > sp.lod1Distance ? 1 : 0;
                            lodNew[ci, lod]++;
                            triNew[ci] += set.variants[inst.variant % set.variants.Length].lods[lod].triangles.Length / 3;
                        }
                    }

            long totalOld = 0, totalNew = 0;
            var sb = new System.Text.StringBuilder("RockCounts_Report (Mountain tile, camera ")
                .Append(eye).Append(" aimed at ").Append(aim).Append(", 60 deg, 16:9)\nclass: built | in view before -> after | triangles before -> after | after LOD0/1/2\n");
            for (int ci = 0; ci < 4; ci++)
            {
                totalOld += triOld[ci]; totalNew += triNew[ci];
                sb.Append((RockSizeClass)ci).Append(": ").Append(built[ci]).Append(" | ").Append(instOld[ci]).Append(" -> ").Append(instNew[ci])
                  .Append(" | ").Append(triOld[ci]).Append(" -> ").Append(triNew[ci])
                  .Append(" | ").Append(lodNew[ci, 0]).Append('/').Append(lodNew[ci, 1]).Append('/').Append(lodNew[ci, 2]).Append('\n');
            }
            sb.Append("total triangles ").Append(totalOld).Append(" -> ").Append(totalNew);
            Debug.Log(sb.ToString());

            Assert.IsTrue(anchorSeen, $"the pebble the camera looks at ({anchor}, eye {eye}, aim {aim}) is counted in view\n{sb}");
            for (int ci = 0; ci < 4; ci++) Assert.Greater(built[ci], 0, $"{(RockSizeClass)ci}: rocks in the 13 x 13 plots\n{sb}");
            for (int ci = 0; ci < 3; ci++)   // blocks are too rare to demand one inside the frustum
            {
                Assert.Greater(instOld[ci], 0, $"{(RockSizeClass)ci}: in view before\n{sb}");
                Assert.Greater(instNew[ci], 0, $"{(RockSizeClass)ci}: in view after\n{sb}");
            }
            // Pebbles and stones: a quarter or less of the triangles (shorter draw distance + cheaper LODs).
            for (int ci = 0; ci < 2; ci++)
                Assert.LessOrEqual(triNew[ci] * 4, triOld[ci], $"{(RockSizeClass)ci}: triangles {triOld[ci]} -> {triNew[ci]} (at least 4x fewer)\n{sb}");
            Assert.Less(totalNew, totalOld, "the LODs and shorter draw distances cut the triangles drawn");
        }

        [Test]
        public void Gallery_RowsGrounded()
        {
            Vector2 centre = RockLabSetup.TileCentre(RockLabSetup.GalleryTile);
            int styles = RockStylePresets.Names.Length;
            Assert.AreEqual(3f, RockLab.RowSpacing(RockSizeClass.Pebble), 1e-6f, "pebble rows 3 m apart");
            Assert.AreEqual(3f, RockLab.RowSpacing(RockSizeClass.Stone), 1e-6f, "stone rows 3 m apart");
            foreach (RockSizeClass c in System.Enum.GetValues(typeof(RockSizeClass)))
            {
                var items = RockLab.GalleryLayout(_world, centre, c, styles);
                Assert.AreEqual(styles * RockLab.GalleryVariants, items.Count, $"{c}: every style x 3 variants");
                float spacing = RockLab.RowSpacing(c);
                Assert.GreaterOrEqual(spacing, 2f * RockSizeClassInfo.ScaleRange(c).y, $"{c}: rows wider than the biggest rock");
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    Assert.AreEqual(i / RockLab.GalleryVariants, it.style, $"{c} #{i}: row = style");
                    Assert.IsTrue(it.grounded, $"{c} {RockStylePresets.Names[it.style]} v{it.variant}: no ground");
                    // An independent ground search from just above the rock.
                    Assert.IsTrue(TerrainQuery.TryFindGround(_world, it.ground + Vector3.up * 5f, Vector3.up, 0f, 20f, out Vector3 g, out _),
                        $"{c} #{i}: ground under {it.ground}");
                    Assert.AreEqual(g.y, it.ground.y, 0.05f, $"{c} #{i}: rock base vs ground");
                    Assert.AreEqual(it.ground.y - RockLab.GallerySink * it.scale, it.position.y, 1e-4f, $"{c} #{i}: sunk by 5 % of its size");
                    Vector2 range = RockSizeClassInfo.ScaleRange(c);
                    Assert.That(it.scale, Is.InRange(range.x, range.y), $"{c} #{i}: scale inside the class");
                    if (i >= RockLab.GalleryVariants)
                        Assert.AreEqual(spacing * (it.style - items[i - RockLab.GalleryVariants].style),
                                        it.ground.z - items[i - RockLab.GalleryVariants].ground.z, 1e-3f, $"{c} #{i}: row spacing");
                }
            }
        }
    }
}
