using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // The rock additions to the plant scatter: clusters (satellites), the slope
    // ceiling (maxUpness), and that a rock sits on the ground. Plots are built
    // through PlantScatter.BuildFlatPlotForTest, the same code the workers run.
    public class RockScatterTests
    {
        const float kPlot = 24f;
        readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            o.hideFlags = HideFlags.HideAndDontSave;
            _made.Add(o);
            return o;
        }

        PlantSpecies RockSpecies(RockSizeClass c)
        {
            var set = Make<RockPrototypeSet>();
            set.style = RockStylePresets.Create("Granite");
            _made.Add(set.style);
            set.sizeClass = c;
            set.variantCount = 2;
            set.seed = 3;
            set.Ensure(true);
            var sp = new PlantSpecies { perPlot = 3, plotChance = 1f, minSpacing = 0f, leanDegrees = 0f, minUpness = 0f };
            set.ConfigureSpecies(sp);
            return sp;
        }

        PlantWorld WorldOf(params PlantSpecies[] species)
        {
            var w = Make<PlantWorld>();
            w.seed = 4242;
            w.plotSize = kPlot;
            w.species = species;
            return w;
        }

        PlaneField Plane()
        {
            var f = Make<PlaneField>();
            f.height = 0f;
            return f;
        }

        static readonly Vector2Int[] kPlots = { new Vector2Int(3, -2), new Vector2Int(0, 0), new Vector2Int(5, 7), new Vector2Int(-4, 1) };

        static List<(Matrix4x4 trs, Vector3 pos, int variant, int species)> Build(PlantWorld w, DensityField f, BiomeDensityField b, float fw, Vector2Int p)
            => PlantScatter.BuildFlatPlotForTest(w, f, b, fw, p.x, p.y);

        [Test]
        public void Defaults_PlacementBitIdentical()
        {
            // The new fields at their defaults, and set to odd values behind satellitesMax = 0, must
            // place exactly the same plants: same candidates, same draws, same order.
            PlantSpecies plain = RockSpecies(RockSizeClass.Stone);
            plain.perPlot = 3;
            PlantSpecies inert = RockSpecies(RockSizeClass.Stone);
            inert.perPlot = 3;
            inert.satellitesMin = 0; inert.satellitesMax = 0;
            inert.satelliteScale = new Vector2(0.9f, 0.95f);
            inert.satelliteRing = new Vector2(7f, 9f);
            inert.maxUpness = 1f;
            Assert.AreEqual(1f, plain.maxUpness);
            Assert.AreEqual(0, plain.satellitesMax);

            var field = Plane();
            PlantWorld w1 = WorldOf(plain), w2 = WorldOf(inert);
            foreach (var p in kPlots)
            {
                var a = Build(w1, field, null, 0f, p);
                var b = Build(w2, field, null, 0f, p);
                Assert.AreEqual(3, a.Count, $"plot {p}: perPlot instances");
                Assert.AreEqual(a.Count, b.Count, $"plot {p}");
                for (int i = 0; i < a.Count; i++)
                {
                    Assert.AreEqual(a[i].trs, b[i].trs, $"plot {p} #{i}");
                    Assert.AreEqual(a[i].variant, b[i].variant);
                    Assert.GreaterOrEqual(a[i].pos.x, p.x * kPlot); Assert.Less(a[i].pos.x, (p.x + 1) * kPlot);
                    Assert.GreaterOrEqual(a[i].pos.z, p.y * kPlot); Assert.Less(a[i].pos.z, (p.y + 1) * kPlot);
                }
            }
        }

        [Test]
        public void Satellites_WithinRing_SmallerThanParent()
        {
            PlantSpecies sp = RockSpecies(RockSizeClass.Boulder);
            sp.perPlot = 1; sp.plotChance = 1f;
            sp.scaleRange = new Vector2(2f, 2f);
            sp.satellitesMin = 3; sp.satellitesMax = 5;
            sp.satelliteScale = new Vector2(0.2f, 0.5f);
            sp.satelliteRing = new Vector2(1f, 2.5f);
            PlantWorld w = WorldOf(sp);
            var field = Plane();

            foreach (var p in kPlots)
            {
                var inst = Build(w, field, null, 0f, p);
                Assert.GreaterOrEqual(inst.Count, 1 + 3, $"plot {p}: parent plus at least satMin satellites");
                Assert.LessOrEqual(inst.Count, 1 + 5, $"plot {p}");
                var parent = inst[0];
                float parentScale = parent.trs.lossyScale.x;
                Assert.AreEqual(2f, parentScale, 1e-3f);
                for (int i = 1; i < inst.Count; i++)
                {
                    float d = new Vector2(inst[i].pos.x - parent.pos.x, inst[i].pos.z - parent.pos.z).magnitude;
                    Assert.GreaterOrEqual(d, 1f * parentScale - 0.01f, $"plot {p} satellite {i} ring min");
                    Assert.LessOrEqual(d, 2.5f * parentScale + 0.01f, $"plot {p} satellite {i} ring max");
                    float s = inst[i].trs.lossyScale.x;
                    Assert.Less(s, parentScale, $"plot {p} satellite {i} smaller than parent");
                    Assert.GreaterOrEqual(s, 0.2f * parentScale - 1e-3f);
                    Assert.LessOrEqual(s, 0.5f * parentScale + 1e-3f);
                }
            }
        }

        [Test]
        public void MaxUpness_RejectsFlatGround()
        {
            var plane = Plane();
            PlantSpecies open = RockSpecies(RockSizeClass.Stone);
            PlantSpecies ceiling = RockSpecies(RockSizeClass.Stone);
            ceiling.maxUpness = 0.9f;
            var p = new Vector2Int(0, 0);

            Assert.AreEqual(3, Build(WorldOf(open), plane, null, 0f, p).Count, "no ceiling: flat ground accepted");
            Assert.AreEqual(0, Build(WorldOf(ceiling), plane, null, 0f, p).Count, "ceiling 0.9: flat ground (upness 1) rejected");

            // A 45 degree slope has upness 0.707: inside a 0.9 ceiling, outside a 0.6 one.
            var slope = Make<TiltedPlaneField>();
            slope.normal = new Vector3(1f, 1f, 0f).normalized;
            Assert.AreEqual(3, Build(WorldOf(ceiling), slope, null, 0f, p).Count, "ceiling 0.9: 45 degree slope accepted");
            ceiling.maxUpness = 0.6f;
            Assert.AreEqual(0, Build(WorldOf(ceiling), slope, null, 0f, p).Count, "ceiling 0.6: 45 degree slope rejected");
        }

        [Test]
        public void Rocks_SitOnGround()
        {
            // The real Dolomite field, as the only biome of a world (so every plot is Dolomite).
            var dolomite = AssetDatabase.LoadAssetAtPath<Biome>("Assets/TerrainGen/Config/DolomiteBiome.asset");
            Assert.IsNotNull(dolomite, "DolomiteBiome.asset");
            Biome biome = Object.Instantiate(dolomite);
            biome.hideFlags = HideFlags.HideAndDontSave;
            _made.Add(biome);

            PlantSpecies sp = RockSpecies(RockSizeClass.Boulder);
            sp.perPlot = 64; sp.plotChance = 1f;
            biome.flora = new[] { sp };

            var world = Make<BiomeDensityField>();
            world.seed = 99;
            world.biomes = new[] { biome };
            PlantWorld w = WorldOf();

            // Every instance of eight plots is checked (no cap, so no count to hit exactly). Rocks are scattered
            // uniformly even in a colony biome (PlantScatter: `source.grammar != null && !sp.rock`), and only
            // the biome weight and the height/upness limits can reject one, so a lone Dolomite world yields many.
            int checkedCount = 0;
            for (int z = 0; z < 8; z++)
            {
                foreach (var inst in Build(w, world, world, 0f, new Vector2Int(0, z)))
                {
                    float size = inst.trs.lossyScale.x;
                    var from = new Vector3(inst.pos.x, inst.pos.y + 50f, inst.pos.z);
                    Assert.IsTrue(TerrainQuery.TryFindGround(world, from, Vector3.up, 0f, 200f, out Vector3 ground, out _),
                        $"no ground under rock at {inst.pos}");
                    float dist = Mathf.Abs(ground.y - inst.pos.y);
                    Assert.LessOrEqual(dist, sp.sink * size + 0.05f * size + 1e-3f, $"rock at {inst.pos} size {size}: base {dist} m from the ground");
                    checkedCount++;
                }
            }
            Assert.GreaterOrEqual(checkedCount, 50, "rock instances checked");
        }
    }
}
