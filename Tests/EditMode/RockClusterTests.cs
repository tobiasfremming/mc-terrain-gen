using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // Rock clusters (rocks Task 5b, Biome.rockClusters): rocks of all classes gather round boulder/block cores,
    // a cluster across a plot edge is whole from both sides, clusters fan downhill, a fixed share are loners,
    // nearRocks plants gather on a rock's shaded side, and non-rock placement is bit-identical to the
    // pre-cluster scatter (a golden). Plots are built through PlantScatter's worker code (BuildFlatPlotForTest)
    // and its plan seam (PlanFlatRocksForTest). One seed per test.
    public class RockClusterTests
    {
        const float kPlot = 24f;
        static readonly RockSizeClass[] kClasses = { RockSizeClass.Pebble, RockSizeClass.Stone, RockSizeClass.Boulder, RockSizeClass.Block };

        // Null in the Editor (CreateInstance). An offline harness that runs these tests without the engine sets
        // its own factory.
        internal static Func<Type, ScriptableObject> Factory;
        readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        ScriptableObject MakeOf(Type t)
        {
            if (Factory != null) return Factory(t);
            var o = ScriptableObject.CreateInstance(t);
            o.hideFlags = HideFlags.HideAndDontSave;
            _made.Add(o);
            return o;
        }

        T Make<T>() where T : ScriptableObject => (T)MakeOf(typeof(T));

        // A rock species of class c without meshes (two empty variants: placement only needs the count).
        PlantSpecies Rock(RockSizeClass c)
        {
            var set = Make<RockPrototypeSet>();
            set.sizeClass = c;
            set.variants = new[] { new PlantVariant { seed = 1 }, new PlantVariant { seed = 2 } };
            var sp = new PlantSpecies
            {
                label = c.ToString(), rarity = PlantRarity.Custom, perPlot = 3, plotChance = 1f, symbol = "",
                minUpness = 0.3f, leanDegrees = 5f,
                minSpacing = c == RockSizeClass.Pebble ? 0f : c == RockSizeClass.Stone ? 0.5f : c == RockSizeClass.Boulder ? 2f : 6f,
            };
            set.ConfigureSpecies(sp);
            return sp;
        }

        PlantSpecies Plant(string label, int perPlot)
        {
            var set = Make<PlantPrototypeSet>();
            set.variants = new[] { new PlantVariant { seed = 1 }, new PlantVariant { seed = 2 } };
            return new PlantSpecies
            {
                label = label, prototypes = set, rarity = PlantRarity.Custom, perPlot = perPlot, plotChance = 1f, symbol = "",
                minSpacing = 0.5f, minUpness = 0.3f, minHeight = -1000f, maxHeight = 1000f, scaleRange = new Vector2(0.8f, 1.2f),
                leanDegrees = 5f, sink = 0.05f, enabled = true, maxUpness = 1f,
            };
        }

        // A cluster setup with the terrain terms off: candidates accepted at baseWeight everywhere.
        static RockClusterSettings Clusters(float baseWeight) => new RockClusterSettings
        {
            enabled = true, clusterCell = 24f, baseWeight = baseWeight, steepWeight = 0f, cliffFootWeight = 0f,
            outcropScale = 90f, outcropWeight = 0f, outcropThreshold = 0f, coverInfluence = 0f,
            blockCoreChance = 0.25f, blocksMax = 2, coreBoulders = new Vector2Int(1, 3), blockBoulders = new Vector2Int(0, 2),
            stones = new Vector2(4f, 8f), pebbles = new Vector2(8f, 16f), spread = 3f, spreadMin = 1.5f, sizeFalloff = 0.5f,
            downhillBias = 1.2f, lonerFraction = 0.08f, lonerMix = new Vector4(0.3f, 0.4f, 0.27f, 0.03f),
        };

        (PlantWorld world, BiomeDensityField field) World(DensityField terrain, RockClusterSettings clusters, params PlantSpecies[] flora)
        {
            var biome = Make<Biome>();
            biome.displayName = "Rocky";
            biome.terrain = terrain;
            biome.bias = 0f;
            biome.colony = null;
            biome.colonyChance = 0.6f;
            biome.coverScale = 100f;
            biome.coverThreshold = 0f;
            biome.coverSoftness = 0.3f;
            biome.flora = flora;
            biome.rockClusters = clusters;

            var field = Make<BiomeDensityField>();
            field.isoLevel = 0f;
            field.biomes = new[] { biome };
            field.seed = 7;
            field.regionScale = 400f;
            field.sharpness = 12f;
            field.edgeHeight = 0f;
            field.edgeBand = 0.2f;
            field.labTiles = default;
            field.caves = null;

            var world = Make<PlantWorld>();
            world.seed = 4242;
            world.plotSize = kPlot;
            world.radius = 160f;
            world.species = new PlantSpecies[0];
            world.colony = null;
            world.colonyChance = 0.5f;
            return (world, field);
        }

        PlaneField Plane()
        {
            var f = Make<PlaneField>();
            f.isoLevel = 0f;
            f.height = 0f;
            return f;
        }

        PlantSpecies[] AllClasses() { var list = new PlantSpecies[4]; for (int c = 0; c < 4; c++) list[c] = Rock(kClasses[c]); return list; }

        static List<(Matrix4x4 trs, Vector3 pos, int variant, int species)> Build((PlantWorld w, BiomeDensityField f) s, int x, int z)
            => PlantScatter.BuildFlatPlotForTest(s.w, s.f, s.f, 0f, x, z);

        static List<PlantScatter.RockPlacement> Plan((PlantWorld w, BiomeDensityField f) s, int x, int z)
            => PlantScatter.PlanFlatRocksForTest(s.w, s.f, s.f, 0f, x, z);

        static bool InPlot(Vector3 p, int x, int z) => Mathf.FloorToInt(p.x / kPlot) == x && Mathf.FloorToInt(p.z / kPlot) == z;

        static float Dist2D(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        [Test]
        public void Clusters_GroupClasses()
        {
            // Placed rocks of 8 x 8 plots on flat ground, boulder cores only. Small rocks (pebbles and stones) of the
            // inner 6 x 6 plots are measured to the nearest boulder; scattered independently that distance would
            // have the median sqrt(ln 2 / (pi * density)) of a Poisson process.
            var settings = Clusters(0.35f);
            settings.blockCoreChance = 0f;
            settings.lonerMix = new Vector4(0.3f, 0.4f, 0.3f, 0f);
            var s = World(Plane(), settings, AllClasses());
            var big = new List<Vector3>();
            var small = new List<Vector3>();
            for (int x = -4; x < 4; x++)
                for (int z = -4; z < 4; z++)
                    foreach (var inst in Build(s, x, z))
                    {
                        if (inst.species == 2) big.Add(inst.pos);
                        else if (x > -4 && x < 3 && z > -4 && z < 3) small.Add(inst.pos);
                    }
            Assert.GreaterOrEqual(big.Count, 10, "boulders placed");
            Assert.GreaterOrEqual(small.Count, 50, "pebbles and stones placed");

            var d = new List<float>(small.Count);
            foreach (var p in small)
            {
                float best = float.MaxValue;
                foreach (var q in big) best = Mathf.Min(best, Dist2D(p, q));
                d.Add(best);
            }
            d.Sort();
            float median = d[d.Count / 2];
            float side = 8 * kPlot;
            float density = big.Count / (side * side);
            float uniform = Mathf.Sqrt(Mathf.Log(2f) / (Mathf.PI * density));
            Assert.Less(median, 0.4f * uniform, $"median small-to-big distance {median} m vs uniform {uniform} m ({big.Count} big, {small.Count} small)");
        }

        [Test]
        public void Clusters_SeamComplete()
        {
            // Find a cluster whose rocks land on both sides of the edge between plots (x, 0) and (x + 1, 0): both
            // plots must plan it identically, and each must place exactly its own side of it.
            var s = World(Plane(), Clusters(0.5f), AllClasses());
            for (int x = -4; x < 4; x++)
            {
                var a = Plan(s, x, 0);
                var b = Plan(s, x + 1, 0);
                for (int i = 0; i < a.Count; i++)
                {
                    if (a[i].loner || (i > 0 && a[i - 1].cluster == a[i].cluster)) continue;   // the core: first rock of a cluster
                    var mine = a.FindAll(r => r.cluster == a[i].cluster);
                    bool inA = mine.Exists(r => InPlot(r.anchor, x, 0)), inB = mine.Exists(r => InPlot(r.anchor, x + 1, 0));
                    if (!inA || !inB) continue;

                    int j = b.FindIndex(r => !r.loner && r.anchor == a[i].anchor);
                    Assert.GreaterOrEqual(j, 0, $"plot {x + 1}: plans the cluster at {a[i].anchor} too");
                    var theirs = b.FindAll(r => r.cluster == b[j].cluster);
                    Assert.AreEqual(mine.Count, theirs.Count, "same rocks from both sides");
                    for (int k = 0; k < mine.Count; k++)
                    {
                        Assert.AreEqual(mine[k].anchor, theirs[k].anchor, $"rock {k} anchor");
                        Assert.AreEqual(mine[k].scale, theirs[k].scale, $"rock {k} scale");
                        Assert.AreEqual(mine[k].sizeClass, theirs[k].sizeClass, $"rock {k} class");
                        Assert.AreEqual(mine[k].yaw, theirs[k].yaw, $"rock {k} yaw");
                    }

                    // Every rock lands in exactly one of the two plots' instances (flat ground: every rock places).
                    var builtA = Build(s, x, 0);
                    var builtB = Build(s, x + 1, 0);
                    foreach (var r in mine)
                    {
                        if (!InPlot(r.anchor, x, 0) && !InPlot(r.anchor, x + 1, 0)) continue;
                        bool foundA = builtA.Exists(t => Mathf.Abs(t.pos.x - r.anchor.x) < 1e-4f && Mathf.Abs(t.pos.z - r.anchor.z) < 1e-4f);
                        bool foundB = builtB.Exists(t => Mathf.Abs(t.pos.x - r.anchor.x) < 1e-4f && Mathf.Abs(t.pos.z - r.anchor.z) < 1e-4f);
                        Assert.AreEqual(InPlot(r.anchor, x, 0), foundA, $"rock at {r.anchor} in plot {x}");
                        Assert.AreEqual(InPlot(r.anchor, x + 1, 0), foundB, $"rock at {r.anchor} in plot {x + 1}");
                    }
                    return;
                }
            }
            Assert.IsTrue(false, "no cluster straddles a plot edge along z = 0..24");
        }

        [Test]
        public void Clusters_DownhillBias()
        {
            // A 35 degree plane falling toward +x. Over the clusters of 6 x 6 plots, the centroid of each cluster's
            // stones and pebbles relative to its core is downhill (+x), and the fan is along the slope, not across it.
            var tilted = Make<TiltedPlaneField>();
            tilted.isoLevel = 0f;
            float a = 35f * Mathf.Deg2Rad;
            tilted.normal = new Vector3(Mathf.Sin(a), Mathf.Cos(a), 0f);
            var s = World(tilted, Clusters(0.5f), AllClasses());

            var seen = new HashSet<Vector3>();
            float along = 0f, across = 0f;
            int clusters = 0, downhill = 0;
            for (int x = -3; x < 3; x++)
                for (int z = -3; z < 3; z++)
                {
                    var plan = Plan(s, x, z);
                    for (int i = 0; i < plan.Count; i++)
                    {
                        if (plan[i].loner || (i > 0 && plan[i - 1].cluster == plan[i].cluster)) continue;
                        if (!seen.Add(plan[i].anchor)) continue;
                        Vector3 core = plan[i].anchor, sum = Vector3.zero;
                        int n = 0;
                        for (int k = i; k < plan.Count && plan[k].cluster == plan[i].cluster; k++)
                            if (plan[k].sizeClass <= (int)RockSizeClass.Stone) { sum += plan[k].anchor - core; n++; }
                        if (n < 5) continue;
                        Vector3 c = sum / n;
                        along += c.x; across += c.z; clusters++;
                        if (c.x > 0f) downhill++;
                    }
                }
            Assert.GreaterOrEqual(clusters, 8, "clusters with five or more small rocks");
            along /= clusters; across /= clusters;
            Assert.Greater(along, 0.4f, $"mean downhill offset of the small rocks' centroid (m), {clusters} clusters");
            Assert.Greater(along, 2f * Mathf.Abs(across), $"fan along the slope ({along} m) rather than across it ({across} m)");
            Assert.GreaterOrEqual(downhill, Mathf.CeilToInt(0.75f * clusters), $"{downhill} of {clusters} clusters fan downhill");
        }

        [Test]
        public void Loners_Fraction()
        {
            // lonerFraction 0.2: of the rocks planned inside 8 x 8 plots of flat ground, about a fifth are loners.
            var settings = Clusters(0.35f);
            settings.lonerFraction = 0.2f;
            var s = World(Plane(), settings, AllClasses());
            int loners = 0, total = 0;
            for (int x = -4; x < 4; x++)
                for (int z = -4; z < 4; z++)
                    foreach (var r in Plan(s, x, z))
                    {
                        if (!InPlot(r.anchor, x, z)) continue;
                        total++;
                        if (r.loner) loners++;
                    }
            Assert.GreaterOrEqual(total, 200, "rocks planned");
            float f = loners / (float)total;
            Assert.GreaterOrEqual(f, 0.14f, $"{loners} loners of {total}");
            Assert.LessOrEqual(f, 0.26f, $"{loners} loners of {total}");
        }

        [Test]
        public void Loner_NeighbourCell_CrescentComplete()
        {
            // Loners are planned for all nine cells: a loner boulder standing in the NEXT plot, within 3 m of the
            // border, is in this plot's plan (so its moss crescent and footprint reach across the edge), and its
            // own plot's plan holds the very same rock, placed or rejected the same way.
            var settings = Clusters(0.5f);
            settings.blockCoreChance = 0f;
            settings.lonerFraction = 0.5f;
            settings.lonerMix = new Vector4(0f, 0f, 1f, 0f);
            var s = World(Plane(), settings, AllClasses());
            int checkedRocks = 0;
            for (int x = -4; x < 4; x++)
            {
                foreach (var r in Plan(s, x, 0))
                {
                    if (!r.loner || !r.Big || InPlot(r.anchor, x, 0)) continue;
                    float edge = r.anchor.x < x * kPlot ? x * kPlot - r.anchor.x : r.anchor.x - (x + 1) * kPlot;
                    if (r.anchor.x >= x * kPlot && r.anchor.x < (x + 1) * kPlot) continue;   // beside the plot, not across its x edge
                    if (edge > 3f) continue;
                    int ox = Mathf.FloorToInt(r.anchor.x / kPlot), oz = Mathf.FloorToInt(r.anchor.z / kPlot);
                    var theirs = Plan(s, ox, oz).Find(t => t.loner && t.anchor == r.anchor);
                    Assert.IsTrue(theirs.loner, $"plot ({ox}, {oz}) plans the loner at {r.anchor} too");
                    Assert.AreEqual(theirs.scale, r.scale, "same scale");
                    Assert.AreEqual(theirs.yaw, r.yaw, "same yaw");
                    Assert.IsTrue(r.resolved && theirs.resolved, "both resolve the boulder");
                    Assert.AreEqual(theirs.placed, r.placed, "both agree it is placed");
                    if (r.placed) Assert.AreEqual(theirs.placedPos, r.placedPos, "same place");
                    checkedRocks++;
                }
            }
            Assert.Greater(checkedRocks, 0, "a loner boulder within 3 m across a plot edge, over plots -4..3 along z 0..24");
        }

        [Test]
        public void NearRocks_OnShadedSide()
        {
            // A nearRocks plant with no scatter of its own (perPlot 0) grows only beside boulders and blocks: within
            // 1.5 radii of one, on its shaded side (+z on flat ground), and never inside one.
            PlantSpecies moss = Plant("moss", 0);
            moss.nearRocks = true;
            moss.nearRocksPerMetre = 3f;
            var flora = new List<PlantSpecies>(AllClasses()) { moss };
            var s = World(Plane(), Clusters(0.5f), flora.ToArray());

            int mosses = 0, shaded = 0;
            for (int x = -2; x < 2; x++)
                for (int z = -2; z < 2; z++)
                {
                    var built = Build(s, x, z);
                    var plan = new List<PlantScatter.RockPlacement>();
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++)
                            plan.AddRange(Plan(s, x + dx, z + dz).FindAll(r => r.Big && r.placed));
                    foreach (var inst in built)
                    {
                        if (inst.species != 4) continue;
                        mosses++;
                        float bestRatio = float.MaxValue;
                        PlantScatter.RockPlacement owner = default;
                        foreach (var r in plan)
                        {
                            float ratio = Dist2D(inst.pos, r.anchor) / r.scale;
                            Assert.GreaterOrEqual(ratio, 0.85f - 1e-3f, $"moss at {inst.pos} inside the rock at {r.anchor}");
                            if (ratio < bestRatio) { bestRatio = ratio; owner = r; }
                        }
                        Assert.LessOrEqual(bestRatio, 1.5f + 1e-3f, $"moss at {inst.pos}: nearest big rock {bestRatio} radii away");
                        if (inst.pos.z > owner.anchor.z) shaded++;
                    }
                }
            Assert.GreaterOrEqual(mosses, 20, "nearRocks plants placed");
            Assert.GreaterOrEqual(shaded, Mathf.CeilToInt(0.8f * mosses), $"{shaded} of {mosses} on the shaded (+z) side of their rock");
        }

        [Test]
        public void RejectedBoulder_NoMossNoFootprint()
        {
            // Boulders whose slope window rejects flat ground (maxUpness 0.9) are planned but never placed. A
            // nearRocks moss with a uniform scatter of its own must then grow exactly as where no boulder was
            // planned at all: no crescent round the missing rock, no footprint keeping it out. Where the boulders
            // are placed, the moss does gain its crescents (the check is not vacuous).
            (PlantWorld, BiomeDensityField) WorldWith(bool boulders, float boulderMaxUp)
            {
                var settings = Clusters(0.5f);
                settings.blockCoreChance = 0f;
                if (boulders) settings.lonerMix = new Vector4(0.3f, 0.4f, 0.3f, 0f);
                else { settings.coreBoulders = new Vector2Int(0, 0); settings.blockBoulders = new Vector2Int(0, 0); settings.lonerMix = new Vector4(0.4f, 0.6f, 0f, 0f); }
                PlantSpecies[] rocks = AllClasses();
                rocks[2].maxUpness = boulderMaxUp;
                PlantSpecies moss = Plant("moss", 6);
                moss.nearRocks = true;
                moss.nearRocksPerMetre = 3f;
                return World(Plane(), settings, rocks[0], rocks[1], rocks[2], rocks[3], moss);
            }
            var rejected = WorldWith(true, 0.9f);
            var none = WorldWith(false, 1f);
            var placed = WorldWith(true, 1f);

            int planned = 0;
            foreach (var r in Plan(rejected, 0, 0))
                if (r.Big) { planned++; Assert.IsTrue(r.resolved && !r.placed, $"boulder at {r.anchor} rejected by its slope window"); }
            Assert.GreaterOrEqual(planned, 1, "boulders planned round plot (0, 0)");

            int withRocks = 0, without = 0;
            for (int x = -2; x < 2; x++)
                for (int z = -2; z < 2; z++)
                {
                    var a = Build(rejected, x, z).FindAll(t => t.species == 4);
                    var b = Build(none, x, z).FindAll(t => t.species == 4);
                    Assert.AreEqual(b.Count, a.Count, $"plot {x},{z}: moss count");
                    for (int i = 0; i < a.Count; i++)
                    {
                        Assert.AreEqual(b[i].pos, a[i].pos, $"plot {x},{z} moss {i}");
                        Assert.AreEqual(b[i].variant, a[i].variant, $"plot {x},{z} moss {i} variant");
                    }
                    without += b.Count;
                    withRocks += Build(placed, x, z).FindAll(t => t.species == 4).Count;
                }
            Assert.Greater(without, 0, "the moss's own scatter placed plants");
            Assert.AreNotEqual(without, withRocks, "placed boulders change the moss (crescents, footprints)");
        }

        // Recorded from feat/rocks 3e7af7f (before rock clusters) by building PlacementGoldenScene offline (the base
        // commit's scripts, under Unity's Mono): plot x, z, species, variant, position, scale and yaw terms of every
        // instance of the five golden plots, the uniform stone and the boulder with its satellites included.
        static readonly string[] kGolden =
        {
            "0 0 0 0 8.8595 1.4271 8.2364 1.0846 -0.5406 0.9394",
            "0 0 0 1 12.8351 1.3797 10.7752 0.9020 -0.8630 -0.2540",
            "0 0 0 1 18.3160 -0.4151 22.4942 0.9856 -0.1138 0.9787",
            "0 0 0 0 22.1600 0.2735 9.1243 0.9828 0.6701 0.7155",
            "0 0 1 0 9.8334 1.9935 1.7651 0.8949 0.8816 0.1449",
            "0 0 1 0 16.9046 -0.6595 23.6970 0.8255 0.0596 0.8232",
            "0 0 1 2 14.6915 1.8984 8.0848 0.9041 -0.6076 0.6628",
            "0 0 2 0 2.8279 -0.1704 19.4418 0.7485 0.5622 -0.4773",
            "0 0 2 0 14.2579 -1.0992 23.0627 0.9023 0.0708 0.8934",
            "0 0 2 3 21.2688 -0.0536 17.5675 0.9627 -0.6173 0.7353",
            "0 0 3 0 3.2085 0.6677 6.9494 0.2130 0.1812 -0.1100",
            "0 0 3 0 2.1182 0.1244 14.7574 0.2161 -0.1605 0.1416",
            "0 0 3 1 10.5552 -0.6634 20.6403 0.1787 0.1658 0.0505",
            "0 0 4 1 8.9768 1.2531 10.0155 1.1031 -1.0789 0.1840",
            "0 0 4 1 7.0545 1.1073 9.6400 0.3748 -0.0625 -0.3691",
            "0 0 4 2 9.3780 1.0791 11.5626 0.4361 0.2678 0.3379",
            "0 0 4 0 10.3587 1.6528 8.5637 0.2229 0.1947 -0.1073",
            "0 0 4 2 8.2174 1.0081 11.4236 0.2252 0.1560 -0.1620",
            "0 0 4 2 20.6730 0.6038 11.0812 0.5453 0.5322 -0.0761",
            "0 0 4 1 19.6898 0.7863 11.5287 0.2420 -0.1398 0.1972",
            "3 -2 0 1 80.9923 0.8465 -26.7458 1.0735 0.7059 -0.8074",
            "3 -2 0 1 82.5646 0.8799 -45.2632 0.9616 -0.4289 -0.8606",
            "3 -2 0 0 92.6157 0.4141 -27.3520 0.9653 -0.2531 -0.9301",
            "3 -2 0 1 79.5387 0.8661 -27.1422 0.9074 -0.6701 -0.6100",
            "3 -2 6 1 89.4502 0.9573 -42.5911 0.7336 0.1691 -0.7135",
            "3 -2 6 0 72.5300 0.9065 -26.7894 0.7678 0.2235 -0.7239",
            "3 -2 6 1 89.6110 0.6695 -25.9135 0.9488 -0.8342 -0.4382",
            "3 -2 6 1 74.2726 0.2323 -46.6655 0.6528 0.0880 -0.6433",
            "3 -2 6 1 86.0799 0.9352 -33.5348 0.9783 -0.3441 0.9044",
            "3 -2 6 1 91.8042 0.3798 -26.1253 0.8026 -0.0923 0.7949",
            "3 -2 6 0 84.0502 0.8897 -24.9268 0.7140 -0.3395 0.6268",
            "3 -2 6 1 80.6689 0.9193 -45.4881 0.7756 0.3038 0.7135",
            "3 -2 6 1 94.6606 0.9565 -45.8096 0.7699 -0.3411 0.6898",
            "3 -2 6 1 78.1475 0.9398 -36.9487 0.6810 -0.0404 0.6734",
            "5 7 0 0 132.9879 0.8231 188.0277 0.9607 0.0641 -0.9585",
            "5 7 0 1 137.8378 -0.1056 174.9486 1.0631 0.9214 0.5298",
            "5 7 0 0 142.7565 -0.4467 171.9391 1.0378 0.8775 -0.5477",
            "5 7 0 0 129.1293 0.8502 183.7745 1.0579 -0.8849 -0.5781",
            "5 7 1 0 130.5257 0.2243 173.1212 0.8673 -0.0033 0.8670",
            "5 7 2 0 128.7964 0.8979 178.3265 0.7142 0.0698 0.6985",
            "5 7 5 0 128.6999 -0.1786 170.1664 1.1886 0.5540 1.0517",
            "5 7 5 2 131.2141 0.6883 180.9293 1.1751 0.8019 -0.8562",
            "5 7 5 2 123.5060 0.7571 178.1300 1.0906 -0.7979 0.7415",
            "5 7 6 1 126.6459 0.9311 179.8039 0.6618 0.5957 -0.2771",
            "5 7 6 0 123.5605 0.5817 170.9456 0.8106 -0.7088 0.3848",
            "5 7 6 0 141.2179 0.2208 182.5169 0.9299 -0.5100 -0.7620",
            "5 7 6 0 133.9903 0.8613 188.3316 0.8608 0.0548 -0.8487",
            "5 7 6 1 130.2463 0.3840 173.5703 0.6147 0.0850 0.6013",
            "5 7 6 0 141.9292 0.4865 185.7199 0.8823 0.3108 0.8201",
            "5 7 6 0 137.4290 0.7608 187.8897 0.7106 0.1131 -0.6997",
            "5 7 6 1 139.4465 0.5311 184.8193 0.7482 -0.1281 -0.7299",
            "-4 1 0 0 -95.1936 0.8989 44.6565 0.9401 0.6772 0.6471",
            "-4 1 0 1 -73.4221 0.9100 39.5641 0.9051 -0.0786 -0.9015",
            "-4 1 0 0 -83.2217 0.8800 28.8860 1.0671 -0.2792 -1.0268",
            "-4 1 0 1 -72.8729 0.9084 34.2874 0.9212 -0.4809 -0.7852",
            "-4 1 5 4 -85.5981 0.7546 39.9853 1.1956 -0.0371 -1.1931",
            "-4 1 6 0 -93.9062 0.9459 47.4940 0.8643 -0.8490 0.1249",
            "-4 1 6 0 -81.7759 0.9595 32.3228 0.6634 0.0729 -0.6541",
            "-2 -6 0 1 -27.1873 0.8904 -128.0488 0.9711 -0.6009 -0.7617",
            "-2 -6 0 1 -36.1342 0.8557 -137.4779 1.0476 -0.2118 1.0245",
            "-2 -6 0 0 -35.6442 0.8163 -131.5629 1.0111 -0.5332 0.8586",
            "-2 -6 0 0 -39.8678 -0.0490 -127.6891 0.9864 0.0923 0.9801",
            "-2 -6 2 2 -46.5427 1.1104 -127.5652 1.0449 -1.0286 -0.0215",
            "-2 -6 2 0 -44.5188 0.2877 -132.6972 0.9665 0.3157 0.9108",
            "-2 -6 2 2 -47.5753 0.7525 -125.4904 0.7533 -0.7444 -0.0735",
            "-2 -6 2 2 -44.2244 -0.0634 -122.1201 1.0493 -0.1886 -1.0103",
            "-2 -6 3 0 -45.3667 0.2098 -135.0794 0.1445 -0.0386 0.1390",
        };

        // ---- rock plan cache (perf quick wins, task 2) ----------------------------------------------------

        static void AssertSamePlans(List<List<PlantScatter.RockPlacement>> want, List<List<PlantScatter.RockPlacement>> got)
        {
            Assert.AreEqual(want.Count, got.Count, "plots");
            for (int p = 0; p < want.Count; p++)
            {
                Assert.AreEqual(want[p].Count, got[p].Count, $"plot {p} rocks");
                for (int i = 0; i < want[p].Count; i++)
                {
                    var a = want[p][i]; var b = got[p][i]; string at = $"plot {p} rock {i}";
                    Assert.AreEqual(a.biome, b.biome, at); Assert.AreEqual(a.sizeClass, b.sizeClass, at);
                    Assert.AreEqual(a.anchor, b.anchor, at); Assert.AreEqual(a.scale, b.scale, at); Assert.AreEqual(a.yaw, b.yaw, at);
                    Assert.AreEqual(a.leanA, b.leanA, at); Assert.AreEqual(a.leanB, b.leanB, at); Assert.AreEqual(a.accept, b.accept, at);
                    Assert.AreEqual(a.variantDraw, b.variantDraw, at); Assert.AreEqual(a.id, b.id, at); Assert.AreEqual(a.loner, b.loner, at);
                    Assert.AreEqual(a.cluster, b.cluster, at); Assert.AreEqual(a.shade, b.shade, at); Assert.AreEqual(a.resolved, b.resolved, at);
                    Assert.AreEqual(a.placed, b.placed, at); Assert.AreEqual(a.placedSpecies, b.placedSpecies, at);
                    Assert.AreEqual(a.placedVariant, b.placedVariant, at); Assert.AreEqual(a.placedTrs, b.placedTrs, at);
                    Assert.AreEqual(a.placedPos, b.placedPos, at);
                }
            }
        }

        [Test]
        public void RockPlanCache_PlanIdenticalToUncached()
        {
            var s = World(Plane(), Clusters(0.5f), AllClasses());
            bool was = PlantScatter.RockPlanCacheEnabled;
            try
            {
                PlantScatter.RockPlanCacheEnabled = false;
                var off = PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 3, 3);
                PlantScatter.RockPlanCacheEnabled = true;
                var on = PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 3, 3);
                AssertSamePlans(off, on);
            }
            finally { PlantScatter.RockPlanCacheEnabled = true; }
        }

        [Test]
        public void RockPlanCache_PlansEachCellOnce()
        {
            var s = World(Plane(), Clusters(0.5f), AllClasses());
            int groups = PlantScatter.RockGroupCountForTest(s.world, s.field, s.field, 0f);
            Assert.Greater(groups, 0);
            try
            {
                PlantScatter.RockPlanCacheEnabled = true;
                PlantScatter.RockCellPlansComputed = 0;
                PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 3, 3);
                Assert.AreEqual(25 * groups, PlantScatter.RockCellPlansComputed, "5 x 5 cells");
                PlantScatter.RockPlanCacheEnabled = false;
                PlantScatter.RockCellPlansComputed = 0;
                PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 3, 3);
                Assert.AreEqual(81 * groups, PlantScatter.RockCellPlansComputed, "9 x 9 without the cache");
            }
            finally { PlantScatter.RockPlanCacheEnabled = true; }
        }

        [Test]
        public void RockPlanCache_NewContext_Replans()
        {
            var s = World(Plane(), Clusters(0.5f), AllClasses());
            int groups = PlantScatter.RockGroupCountForTest(s.world, s.field, s.field, 0f);
            PlantScatter.RockPlanCacheEnabled = true;
            PlantScatter.RockCellPlansComputed = 0;
            var a = PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 1, 1);
            var b = PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 1, 1);
            Assert.AreEqual(2 * 9 * groups, PlantScatter.RockCellPlansComputed);
            AssertSamePlans(a, b);
        }

        [Test, Category("Perf"), Explicit("records timings only")]
        public void RockPlanCache_Timing()
        {
            var s = World(Plane(), Clusters(0.5f), AllClasses());
            try
            {
                foreach (bool on in new[] { false, true })
                {
                    PlantScatter.RockPlanCacheEnabled = on;
                    PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 5, 5);   // warm-up
                    double total = 0; int planned = 0;
                    for (int run = 0; run < 3; run++)
                    {
                        PlantScatter.RockCellPlansComputed = 0;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        PlantScatter.PlanFlatRockBlockForTest(s.world, s.field, s.field, 0f, 0, 0, 5, 5);
                        total += sw.Elapsed.TotalMilliseconds; planned = PlantScatter.RockCellPlansComputed;
                    }
                    Debug.Log($"RockPlanCache_Timing cache={(on ? "on" : "off")}: {total / 3:F2} ms per 25 plots, {planned} cell plans");
                }
            }
            finally { PlantScatter.RockPlanCacheEnabled = true; }
        }

        [Test]
        public void Defaults_NonRockPlacementBitIdentical()
        {
            var (world, field) = PlacementGoldenScene.Make(MakeOf);
            List<string> now = PlacementGoldenScene.Dump(world, field);
            Assert.AreEqual(kGolden.Length, now.Count, "instances in the golden plots");
            for (int i = 0; i < kGolden.Length; i++)
            {
                string[] want = kGolden[i].Split(' '), got = now[i].Split(' ');
                for (int k = 0; k < 4; k++) Assert.AreEqual(want[k], got[k], $"#{i} {kGolden[i]} vs {now[i]}: plot / species / variant");
                for (int k = 4; k < 10; k++)
                    Assert.AreEqual(float.Parse(want[k], System.Globalization.CultureInfo.InvariantCulture),
                                    float.Parse(got[k], System.Globalization.CultureInfo.InvariantCulture), 2e-4f, $"#{i} {kGolden[i]} vs {now[i]}");
            }
        }
    }
}
