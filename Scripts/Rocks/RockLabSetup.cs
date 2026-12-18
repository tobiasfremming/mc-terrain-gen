using System;
using System.Collections.Generic;
using UnityEngine;

// What RockLab is made of, as pure code so the editor builder, the tests and the later rollout (Task 8)
// share one definition:
//   - the per-biome rock table of the rocks design (style, counts per size class, scree), and the
//     PlantSpecies it turns into (RockPrototypeSet.ConfigureSpecies sets scale and draw distances);
//   - each biome's rock clusters (RockClusterSettings, rocks Task 5b): where rocks gather and what a cluster
//     holds; Frost gets few, small clusters;
//   - the lab world's layout: seven biome tiles plus a second Desert tile for the gallery, 4 x 2 tiles of
//     400 m on BiomeDensityField.labTiles.
// Nothing here touches the AssetDatabase; the builder (Editor/RockLabSceneBuilder.cs) saves the results.
public static class RockLabSetup
{
    // One row of the design's per-biome counts table. perPlot is before rarity; Block is one rock with
    // blockChance per plot. Scree is an extra Stone species on talus slopes (mountainous biomes only).
    public struct BiomeRocks
    {
        public string biome;       // asset name stem: Config/<biome>Biome.asset
        public string label;       // on-screen tile name
        public string style;       // Config/Rocks/Styles/<style>.asset
        public int pebble, stone, boulder;
        public float blockChance;
        public bool scree;
    }

    // Tile order of the lab (F1..F7). Slot i of the lab world is Table[i]'s biome.
    public static readonly BiomeRocks[] Table =
    {
        new BiomeRocks { biome = "Desert",         label = "Desert",          style = "WindRounded", pebble = 24, stone = 8,  boulder = 2, blockChance = 0.2f },
        new BiomeRocks { biome = "DesertMountain", label = "Desert Mountain", style = "Varnished",   pebble = 20, stone = 10, boulder = 4, blockChance = 0.5f, scree = true },
        new BiomeRocks { biome = "Canyon",         label = "Canyon",          style = "Slab",        pebble = 16, stone = 10, boulder = 4, blockChance = 0.6f, scree = true },
        new BiomeRocks { biome = "Mountain",       label = "Mountain",        style = "Granite",     pebble = 20, stone = 12, boulder = 5, blockChance = 0.6f, scree = true },
        new BiomeRocks { biome = "Dolomite",       label = "Dolomite",        style = "Blocky",      pebble = 16, stone = 12, boulder = 5, blockChance = 0.5f, scree = true },
        new BiomeRocks { biome = "Grove",          label = "Grove",           style = "Mossy",       pebble = 12, stone = 6,  boulder = 3, blockChance = 0.3f },
        new BiomeRocks { biome = "Frost",          label = "Frost",           style = "Frost",       pebble = 6,  stone = 3,  boulder = 1, blockChance = 0.1f },
    };

    // ---- clusters (rocks Task 5b) -----------------------------------------------------------------------

    // The rock clusters of a Table row's biome. The rows' perPlot counts are not used once clusters are on;
    // these numbers decide how many rocks there are. Mountainous biomes start clusters mostly at cliff feet and
    // on steep ground and fan them downhill; Desert and Grove mostly on outcrops; Frost has few, small ones (and
    // a fair share of lone erratic blocks).
    public static RockClusterSettings ClustersFor(BiomeRocks row)
    {
        var s = new RockClusterSettings { enabled = true };
        switch (row.biome)
        {
            case "Desert":
                s.clusterCell = 26f; s.baseWeight = 0.35f; s.steepWeight = 0.6f; s.cliffFootWeight = 0.6f;
                s.outcropScale = 120f; s.outcropWeight = 0.7f; s.blockCoreChance = 0.2f; s.coreBoulders = new Vector2Int(1, 2);
                s.stones = new Vector2(3f, 6f); s.pebbles = new Vector2(10f, 18f); s.spread = 3.5f; s.downhillBias = 0.8f; s.lonerFraction = 0.1f;
                break;
            case "DesertMountain":
                s.clusterCell = 22f; s.baseWeight = 0.3f; s.steepWeight = 0.6f; s.cliffFootWeight = 1f;
                s.blockCoreChance = 0.35f; s.stones = new Vector2(5f, 9f); s.pebbles = new Vector2(8f, 14f); s.downhillBias = 1.4f;
                break;
            case "Canyon":
                s.clusterCell = 22f; s.baseWeight = 0.3f; s.steepWeight = 0.5f; s.cliffFootWeight = 1.2f; s.outcropWeight = 0.4f;
                s.blockCoreChance = 0.4f; s.stones = new Vector2(5f, 9f); s.pebbles = new Vector2(6f, 12f); s.spread = 2.5f; s.downhillBias = 1.5f;
                break;
            case "Mountain":
                s.clusterCell = 20f; s.baseWeight = 0.3f; s.steepWeight = 0.6f; s.cliffFootWeight = 1f;
                s.blockCoreChance = 0.35f; s.coreBoulders = new Vector2Int(2, 3); s.stones = new Vector2(6f, 10f); s.pebbles = new Vector2(8f, 14f);
                s.downhillBias = 1.5f;
                break;
            case "Dolomite":
                s.clusterCell = 22f; s.baseWeight = 0.3f; s.steepWeight = 0.5f; s.cliffFootWeight = 1.2f;
                s.blockCoreChance = 0.35f; s.stones = new Vector2(5f, 9f); s.pebbles = new Vector2(6f, 12f); s.downhillBias = 1.3f;
                break;
            case "Grove":
                s.clusterCell = 28f; s.baseWeight = 0.3f; s.steepWeight = 0.4f; s.cliffFootWeight = 0.6f;
                s.blockCoreChance = 0.15f; s.stones = new Vector2(3f, 6f); s.pebbles = new Vector2(5f, 10f); s.spread = 2.5f; s.downhillBias = 1f;
                break;
            case "Frost":
                s.clusterCell = 40f; s.baseWeight = 0.25f; s.steepWeight = 0.4f; s.cliffFootWeight = 0.6f; s.outcropWeight = 0.7f;
                s.blockCoreChance = 0.4f; s.blocksMax = 1; s.coreBoulders = new Vector2Int(1, 2); s.blockBoulders = new Vector2Int(0, 1);
                s.stones = new Vector2(2f, 4f); s.pebbles = new Vector2(3f, 6f); s.spread = 2.2f; s.downhillBias = 1f; s.lonerFraction = 0.12f;
                s.lonerMix = new Vector4(0.25f, 0.35f, 0.3f, 0.1f);
                break;
        }
        s.Validate();
        return s;
    }

    // ---- layout ----------------------------------------------------------------------------------------

    public const float TileSize = 400f;
    public const float TileBorder = 40f;
    public const int TileColumns = 4;
    public const int GalleryTile = 7;
    // Tile k shows slot TileSlots[k]; tile 7 (the gallery) is a second Desert.
    public static readonly int[] TileSlots = { 0, 1, 2, 3, 4, 5, 6, 0 };

    public static Vector2 TileCentre(int k) =>
        new Vector2((k % TileColumns + 0.5f) * TileSize, (k / TileColumns + 0.5f) * TileSize);

    // The tile under world (x, z), or -1 outside the 4 x 2 grid.
    public static int TileAt(float x, float z)
    {
        int c = Mathf.FloorToInt(x / TileSize), r = Mathf.FloorToInt(z / TileSize);
        if (c < 0 || c >= TileColumns || r < 0) return -1;
        int k = r * TileColumns + c;
        return k < TileSlots.Length ? k : -1;
    }

    public static string TileName(int k)
    {
        if (k < 0 || k >= TileSlots.Length) return "outside the lab tiles";
        return k == GalleryTile ? "Gallery (Desert)" : Table[TileSlots[k]].label;
    }

    // Points `world` at the lab layout: slots = the seven biomes in Table order, labTiles on. The selection
    // settings are copied from `like` (the main BiomeWorld) when given, so the borders blend like the real world.
    public static void ConfigureWorld(BiomeDensityField world, Biome[] slots, BiomeDensityField like = null)
    {
        if (like != null)
        {
            world.isoLevel = like.isoLevel;
            world.seed = like.seed;
            world.regionScale = like.regionScale;
            world.sharpness = like.sharpness;
            world.edgeHeight = like.edgeHeight;
            world.edgeBand = like.edgeBand;
            world.terrainMaterial = like.terrainMaterial;
        }
        world.biomes = (Biome[])slots.Clone();
        world.caves = null;
        world.labTiles = new BiomeDensityField.LabTiles
        {
            enabled = true,
            tileSize = TileSize,
            border = TileBorder,
            columns = TileColumns,
            tileBiome = (int[])TileSlots.Clone(),
        };
    }

    // ---- species ---------------------------------------------------------------------------------------

    // Supplies the prototype set of a style at a size class (Config/Rocks/Sets/<style>_<class>.asset in the
    // Editor; in-memory sets in the tests).
    public delegate RockPrototypeSet SetFor(string style, RockSizeClass sizeClass);

    public static bool IsRock(PlantSpecies sp) => sp != null && sp.prototypes is RockPrototypeSet;

    // Appends the row's rock species to the biome's flora, after its plants, and turns the biome's rock clusters
    // on (ClustersFor). Idempotent: a biome that already lists any rock species is left alone (the user tunes
    // them in place). Returns the number added.
    public static int AddRocks(Biome biome, BiomeRocks row, SetFor setFor)
    {
        if (biome == null || setFor == null) return 0;
        var flora = new List<PlantSpecies>(biome.flora ?? new PlantSpecies[0]);
        foreach (var sp in flora) if (IsRock(sp)) return 0;
        var made = CreateSpecies(row, setFor);
        flora.AddRange(made);
        biome.flora = flora.ToArray();
        biome.rockClusters = ClustersFor(row);
        return made.Count;
    }

    // The row's species: Pebble, Stone, Boulder, Block, then Scree (mountainous biomes). Missing sets are
    // skipped.
    public static List<PlantSpecies> CreateSpecies(BiomeRocks row, SetFor setFor)
    {
        var list = new List<PlantSpecies>(5);
        void Add(RockSizeClass c, string suffix, int perPlot, float plotChance, Action<PlantSpecies> tweak = null)
        {
            RockPrototypeSet set = setFor(row.style, c);
            if (set == null) return;
            var sp = new PlantSpecies
            {
                label = row.biome + suffix,
                rarity = PlantRarity.Custom,
                symbol = "",
                perPlot = perPlot,
                plotChance = plotChance,
                // Boulders and blocks may rest on steeper ground (up to ~72 degrees) than the small rocks: on
                // Mountain/Canyon few spots of a 24 m plot are gentler than 60 degrees, and only five Boulder
                // candidates are drawn per plot, so a 0.5 floor left some plots with none.
                minUpness = c >= RockSizeClass.Boulder ? 0.3f : 0.55f,
                leanDegrees = LeanFor(c),
                minSpacing = SpacingFor(c),
            };
            set.ConfigureSpecies(sp);   // prototypes, scaleRange, sink, LOD and draw distances from the class
            if (c >= RockSizeClass.Boulder)
            {
                // A boulder with its chips; creatures and the NavMesh step round the big ones (unit rock, radius 1).
                sp.satellitesMin = 2; sp.satellitesMax = 6;
                sp.satelliteScale = new Vector2(0.2f, 0.5f);
                sp.satelliteRing = new Vector2(1f, 2.5f);
                sp.obstacleRadius = 0.8f;
                sp.obstacleHeight = 1f;
            }
            tweak?.Invoke(sp);
            sp.Validate();
            list.Add(sp);
        }

        Add(RockSizeClass.Pebble, "Pebble", row.pebble, 1f);
        Add(RockSizeClass.Stone, "Stone", row.stone, 1f);
        Add(RockSizeClass.Boulder, "Boulder", row.boulder, 1f);
        Add(RockSizeClass.Block, "Block", 1, row.blockChance);
        if (row.scree)
            Add(RockSizeClass.Stone, "Scree", 24, 1f, sp => { sp.minUpness = 0.55f; sp.maxUpness = 0.9f; });
        return list;
    }

    static float LeanFor(RockSizeClass c)
    {
        switch (c)
        {
            case RockSizeClass.Pebble: return 25f;
            case RockSizeClass.Stone: return 18f;
            case RockSizeClass.Boulder: return 10f;
            default: return 6f;
        }
    }

    // Uniform scatter ignores spacing; it keeps satellites minSpacing * 0.3 apart. Clusters keep rocks of one cluster
    // max(0.3 * the smaller spacing, 0.75 * (r1 + r2)) apart.
    static float SpacingFor(RockSizeClass c)
    {
        switch (c)
        {
            case RockSizeClass.Pebble: return 0f;
            case RockSizeClass.Stone: return 0.5f;
            case RockSizeClass.Boulder: return 2f;
            default: return 6f;
        }
    }
}
