using System;
using System.Collections.Generic;
using UnityEngine;

namespace TerrainGen.Tests
{
    // A fixed plant world for the bit-identical golden of non-rock placement (RockClusterTests
    // .Defaults_NonRockPlacementBitIdentical): two biome slots on a BiomeDensityField, each scattered uniformly
    // under its cover mask and weighed by biome weight, plus an everywhere species, plus a stone and a boulder
    // with satellites scattered uniformly (rock clusters off). No colony grammar
    // (the turtle calls an engine extern, so the offline harness cannot walk one; the colony path is not touched
    // by the cluster change). Every field the
    // scatter reads is assigned here, so the scene does not depend on field initialisers: the golden values were
    // recorded from the pre-cluster PlantScatter (feat/rocks 3e7af7f) by an offline harness that builds this same
    // scene without the engine. `make` creates a ScriptableObject of the given type (CreateInstance in the tests).
    public static class PlacementGoldenScene
    {
        public static readonly Vector2Int[] Plots = { new Vector2Int(0, 0), new Vector2Int(3, -2), new Vector2Int(5, 7), new Vector2Int(-4, 1), new Vector2Int(-2, -6) };
        public const float FilterWidth = 0.5f;

        public static (PlantWorld world, BiomeDensityField field) Make(Func<Type, ScriptableObject> make)
        {
            T Make<T>() where T : ScriptableObject => (T)make(typeof(T));

            PlantPrototypeSet Set(int variants)
            {
                var s = Make<PlantPrototypeSet>();
                s.variants = new PlantVariant[variants];
                for (int i = 0; i < variants; i++) s.variants[i] = new PlantVariant { seed = (uint)i };
                return s;
            }

            PlantSpecies Species(string label, PlantPrototypeSet set, int perPlot, float chance, string symbol, float spacing,
                                 float minUp, Vector2 scale, float lean, float sink) => new PlantSpecies
            {
                label = label, prototypes = set, rarity = PlantRarity.Custom, perPlot = perPlot, plotChance = chance,
                symbol = symbol, minSpacing = spacing, minUpness = minUp, minHeight = -1000f, maxHeight = 1000f,
                scaleRange = scale, leanDegrees = lean, sink = sink, enabled = true,
                maxUpness = 1f, satellitesMin = 0, satellitesMax = 0,
            };

            var rolling = Make<RollingField>();
            rolling.isoLevel = 0f;
            rolling.amplitude = 3f;
            rolling.k = 0.09f;
            var plane = Make<PlaneField>();
            plane.isoLevel = 0f;
            plane.height = 1f;

            var meadow = Make<Biome>();
            meadow.displayName = "Meadow";
            meadow.terrain = rolling;
            meadow.bias = 0f;
            meadow.colony = null;
            meadow.colonyChance = 0.6f;
            meadow.coverScale = 60f;
            meadow.coverThreshold = 0f;
            meadow.coverSoftness = 0.3f;
            // Rocks with clusters off (the meadow's rockClusters is never turned on): the uniform rock scatter and
            // the Task 5 satellites, which must also stay as they were.
            RockPrototypeSet RockSet(RockSizeClass c)
            {
                var r = Make<RockPrototypeSet>();
                r.style = null;
                r.sizeClass = c;
                r.variants = new[] { new PlantVariant { seed = 1 }, new PlantVariant { seed = 2 }, new PlantVariant { seed = 3 } };
                return r;
            }
            PlantSpecies stone = Species("stone", RockSet(RockSizeClass.Stone), 5, 1f, "", 0.5f, 0.55f, new Vector2(0.125f, 0.3f), 18f, 0.05f);
            PlantSpecies boulder = Species("boulder", RockSet(RockSizeClass.Boulder), 2, 1f, "", 2f, 0.3f, new Vector2(0.3f, 2f), 10f, 0.05f);
            boulder.satellitesMin = 2; boulder.satellitesMax = 4;
            boulder.satelliteScale = new Vector2(0.2f, 0.5f);
            boulder.satelliteRing = new Vector2(1f, 2.5f);
            meadow.flora = new[]
            {
                Species("shrub", Set(3), 6, 0.8f, "", 1.5f, 0.5f, new Vector2(0.8f, 1.2f), 6f, 0.1f),
                Species("herb", Set(4), 10, 1f, "", 0.8f, 0.3f, new Vector2(0.7f, 1.1f), 12f, 0.05f),
                stone,
                boulder,
            };

            var grove = Make<Biome>();
            grove.displayName = "Grove";
            grove.terrain = plane;
            grove.bias = 0f;
            grove.colony = null;
            grove.colonyChance = 0.7f;
            grove.coverScale = 80f;
            grove.coverThreshold = 0f;
            grove.coverSoftness = 0.3f;
            grove.flora = new[]
            {
                Species("tree", Set(5), 3, 0.6f, "", 4f, 0.6f, new Vector2(0.9f, 1.3f), 4f, 0.2f),
                Species("moss", Set(2), 12, 1f, "", 0.8f, 0.2f, new Vector2(0.6f, 1f), 10f, 0.05f),
            };

            var field = Make<BiomeDensityField>();
            field.isoLevel = 0f;
            field.biomes = new[] { meadow, grove };
            field.seed = 7;
            field.regionScale = 90f;
            field.sharpness = 12f;
            field.edgeHeight = 0f;
            field.edgeBand = 0.2f;
            field.labTiles = default;
            field.caves = null;

            var world = Make<PlantWorld>();
            world.seed = 4242;
            world.plotSize = 24f;
            world.radius = 160f;
            world.colony = null;
            world.colonyChance = 0.5f;
            world.species = new[] { Species("everywhere", Set(2), 4, 1f, "", 1f, 0.4f, new Vector2(0.9f, 1.1f), 5f, 0.1f) };
            return (world, field);
        }

        // One line per instance of the golden plots: plot, species, variant, position, scale, and the rotation's
        // yaw terms (trs m00, m02).
        public static List<string> Dump(PlantWorld world, BiomeDensityField field)
        {
            var lines = new List<string>();
            foreach (var p in Plots)
                foreach (var inst in PlantScatter.BuildFlatPlotForTest(world, field, field, FilterWidth, p.x, p.y))
                    lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1} {2} {3} {4:F4} {5:F4} {6:F4} {7:F4} {8:F4} {9:F4}",
                        p.x, p.y, inst.species, inst.variant, inst.pos.x, inst.pos.y, inst.pos.z, inst.trs.GetColumn(1).magnitude,
                        inst.trs.m00, inst.trs.m02));
            return lines;
        }
    }
}
