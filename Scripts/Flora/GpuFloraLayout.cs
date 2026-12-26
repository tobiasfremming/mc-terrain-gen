using System.Collections.Generic;
using UnityEngine;

// The GPU flora garden's plan (GpuFloraLab, Assets/Scenes/GpuFloraLab.unity): one labelled bed per meadow kind, grouped like
// a botanical trial field along a gently meandering main path with three cross paths and a mixed-meadow plot: the middle
// strip. Next to it on both sides the bushes (hazel and bramble west, the new shrubs east), outside those the trees; south
// of the start view the beach and the sea. Pure and deterministic (a fixed integer hash, no UnityEngine.Random): the tests and the Python plan
// (GpuFloraLab.md, "Layout plan") read the same numbers. x east, z north, metres; the lab ground is centred on the origin.
public static partial class GpuFloraLayout   // the shore, the sea and the pond: GpuFloraLayout.Shore.cs
{
    // The GrassLab layer each bed's kind comes from (GrassSettings.strawLayer, strawHeadLayer, standLayer, standAwnLayer,
    // flowerLayer, weedLayer of the main GrassSettings).
    public enum Layer { Straw, StrawHead, Stand, StandAwn, Flower, Weed }
    public const int LayerCount = 6;

    // Kinds per layer as the assets ship them (Config/Grass*Settings.asset `types`); GpuFloraLayoutTests checks the assets.
    public static readonly int[] KindCounts = { 5, 3, 2, 3, 8, 5 };

    // Fallback labels (the lab prefers each asset's GrassType.name).
    public static readonly string[][] KindNames =
    {
        new[] { "wheat ear", "dry reed", "foxtail", "broken straw", "timothy" },
        new[] { "nodding oat", "reed plume", "foxtail barley" },
        new[] { "wheat", "rye" },
        new[] { "barley", "bearded wheat", "wild oat" },
        new[] { "daisy", "buttercup", "violet cluster", "clover", "dandelion", "poppy", "cornflower", "yarrow" },
        new[] { "plantain", "dandelion rosette", "fern", "sorrel", "white clover" },
    };

    // The tree grove (GPU trees plan 2026-12-23, Tasks 9-11 + look round 1): species i = Config/Shrub/OakTree.asset,
    // OakTreeCalm.asset (the first OakSpeciesCount: the oaks stand), then
    // Pine{FormalUpright,InformalUpright,Slanting,Windswept,Literati,Ancient,HighCrown}.asset (species OakSpeciesCount .. PineSpeciesEnd - 1:
    // the pines stand), then OliveTree.asset (Task 13: the olive stand, young to ancient); TreeCounts[i] trees of it, tree k using the
    // species' variantSeeds[k % n]. Windswept pines (windBias > 0) take instance yaw = world wind azimuth - windDirDeg (no
    // random yaw), so a stand faces one real wind; the others random yaw.
    public const int TreeSpeciesCount = 10;
    public const int OakSpeciesCount = 2;          // species 0 .. OakSpeciesCount - 1 stand with the oaks
    public const int PineSpeciesEnd = 9;           // species OakSpeciesCount .. PineSpeciesEnd - 1 with the pines, the rest (olive) with the olives
    public static readonly int[] TreeCounts = { 3, 2, 2, 2, 1, 1, 2, 2, 2, 4 };
    public static readonly string[] TreeNames =
        { "Oak", "Oak calm", "Pine formal upright", "Pine informal upright", "Pine slanting", "Pine windswept", "Pine literati", "Pine ancient", "Pine high crown", "Olive" };

    // Crown radius (half the built width W, metres, at instance scale 1) of each species' variantSeeds[k] as shipped, from
    // the offline harness (`run_shrub.py --species <asset> --only build`, column W, 2026-12-23 look round 1): oak 13/25/12/28,
    // calm oak 6/1, formal 9/14, informal 13/15, slanting 4/12, windswept 15/8, literati 13/7, ancient 2/4, high crown 7/8 (Task 7h). W is the largest horizontal extent, so a leaning
    // tree's crown reads a little wider than this on its lee side. A changed seed or grammar needs these refreshed.
    public static readonly float[][] TreeCrownRadii =
    {
        new[] { 9.5f, 9.0f, 10.5f, 15.6f },
        new[] { 10.8f, 7.3f },
        new[] { 6.7f, 7.0f },
        new[] { 5.0f, 5.7f },
        new[] { 8.0f, 7.0f },
        new[] { 5.0f, 5.9f },
        new[] { 6.0f, 4.4f },
        new[] { 6.0f, 6.3f },
        new[] { 6.5f, 6.0f },
        new[] { 1.8f, 2.5f, 3.2f, 4.0f },          // olive young .. ancient (Task 13 round 4: half the crown width W, seeds 1 6 8 4)
    };
    // The new plants (key C): PlantBook's models (Scripts/TreeGen) and the Tree Generator's presets, grown when the lab starts.
    // Species TreeSpeciesCount + i = NewPlants[i], one plant a spot (seeds 1, 2, ..), scale 1. They stand by the lands they come
    // from (NewStands): the cool woods in the north-west with the conifers behind them, blossom and autumn trees north-east,
    // north of those the dry lands (their olives next to the old ones), each area's shrubs along the path, and north of it all
    // the tropics on a floor of bare forest soil. Radius: half the width run_treegen.py prints. The spots were packed once by
    // a tool that asks InBed and OnPath, and written down: GpuFloraLayoutTests checks every one.
    public struct NewPlant { public string name, preset, book; public int stand, seed; public float age, radius; public Vector2[] spots; }
    static NewPlant P(int stand, string name, string preset, float radius, float age, int seed, params Vector2[] spots) =>
        new() { stand = stand, name = name, preset = preset, radius = radius, age = age, seed = seed, spots = spots };
    // One of PlantBook's models, by its name there; at: x, z, x, z, ..
    static NewPlant B(int stand, string book, float radius, string name, params float[] at)
    {
        var spots = new Vector2[at.Length / 2]; for (int i = 0; i < spots.Length; i++) spots[i] = new Vector2(at[2 * i], at[2 * i + 1]);
        return new() { stand = stand, name = name ?? book, book = book, radius = radius, age = 1f, seed = 1, spots = spots };
    }
    public static readonly NewPlant[] NewPlants =
    {
        // Cool woods
        P(0, "New oak", "Oak", 9.1f, 1f, 1, new Vector2(-50.4f, 33.6f)), P(0, "New heavy-limbed oak", "Heavy-limbed oak", 9.8f, 1f, 1, new Vector2(-17.6f, 95.1f)),
        P(0, "New willow", "Willow", 8.9f, 1f, 1, new Vector2(-48f, 59.4f)), P(0, "New birch", "Birch", 4.3f, 1f, 1, new Vector2(-41.9f, 77.7f)), B(0, "Beech", 10.25f, null, -29f, 66.1f),
        B(0, "Copper beech", 9.7f, null, -30.4f, 47.2f), B(0, "Alder", 4f, null, -58.2f, 82.9f), B(0, "Aspen", 4.1f, null, -45.3f, 96.2f), B(0, "Aspen, yellow", 3.9f, null, -52.1f, 86.7f),
        B(0, "Rowan", 2.85f, null, -51.6f, 74.2f), B(0, "Birch, golden", 3.3f, null, -34.7f, 35.9f), B(0, "Lime", 7.45f, null, -10f, 75.8f),
        B(0, "Horse chestnut", 6.9f, null, -34.5f, 99.4f), B(0, "Lombardy poplar", 3.3f, null, -59.3f, 71.6f),
        // Conifers
        B(1, "Larch", 5.05f, null, -57.5f, 110.9f), B(1, "Larch, golden", 4.55f, null, -55.1f, 96f), B(1, "Spruce", 5.6f, null, -26.5f, 84.9f), B(1, "Blue spruce", 3.4f, null, -27.4f, 110f),
        // Blossom and autumn
        B(2, "Cherry in blossom", 3.4f, null, 31.6f, 75.8f), B(2, "Cherry, white", 3.5f, null, 59.2f, 83.2f), B(2, "Maple, red", 3f, null, 57.3f, 57.6f),
        B(2, "Maple, orange", 2.95f, null, 25.5f, 61.8f), B(2, "Almond in blossom", 2.3f, null, 18.3f, 74.1f), B(2, "Ginkgo, golden", 5.05f, null, 45.8f, 63f),
        B(2, "Magnolia in blossom", 3.05f, null, 14.6f, 59.3f), B(2, "Redbud in blossom", 2.55f, null, 15.5f, 81f), B(2, "Apple tree", 2.35f, null, 38.1f, 76.5f),
        // Dry lands
        P(3, "New acacia", "Acacia", 6.5f, 1f, 1, new Vector2(21.7f, 119.2f)), P(3, "New willow-acacia", "Willow-acacia", 6f, 1f, 1, new Vector2(42.9f, 109.4f)),
        P(3, "New olive, young", "Olive", 2f, 0.4f, 1, new Vector2(44f, 36f)), P(3, "New olive, grown", "Olive", 3.2f, 1f, 1, new Vector2(50f, 41f)),
        P(3, "New olive, old", "Olive", 3.5f, 1.5f, 2, new Vector2(57f, 36f)), P(3, "New olive, ancient", "Olive", 3.9f, 2f, 3, new Vector2(53f, 50f)),
        B(3, "Strawberry tree", 2.45f, null, 29.6f, 117.8f), B(3, "Cypress", 3.6f, null, 35.3f, 116.3f), B(3, "Plane", 10.95f, null, 8.2f, 91.4f),
        B(3, "Eucalyptus", 10.15f, null, 28.9f, 106f), B(3, "Cedar of Lebanon", 9.1f, null, 54.4f, 94.9f), B(3, "Stone pine", 6.45f, null, 14.3f, 106.8f),
        B(3, "Silk tree", 4.6f, null, 51.3f, 113.6f), B(3, "Golden wattle", 2.3f, null, 56.9f, 116f), B(3, "Orange tree", 1.5f, null, 58.3f, 112.2f),
        B(3, "Lemon tree", 1.4f, null, 44.7f, 103.2f),
        // Cool shrubs
        P(4, "Box", "Box", 0.85f, 1f, 1, new Vector2(20.5f, -5.5f), new Vector2(23.5f, -4f)),
        P(4, "Grey willow", "Grey willow", 2.1f, 1f, 1, new Vector2(21.5f, 1.5f), new Vector2(26.5f, 4.5f)), B(4, "Hawthorn in blossom", 2.45f, null, -4.6f, 84.8f),
        B(4, "Gorse", 1f, null, -8.7f, 103f), B(4, "Heather, purple", 0.4f, null, -4.1f, 89.6f), B(4, "Blueberry", 0.3f, null, -2f, 79.9f),
        B(4, "Barberry, purple", 0.85f, null, -7f, 104.7f), B(4, "Heather, rose", 0.35f, null, -6.3f, 66.9f), B(4, "Dwarf birch, red", 0.6f, null, -3.5f, 99.4f),
        B(4, "Elder", 2f, null, -5f, 92.4f), B(4, "Hawthorn", 2.45f, null, -14.5f, 60.3f), B(4, "Dwarf birch, golden", 0.55f, null, -2.7f, 98.2f),
        B(4, "Blackthorn in blossom", 1.55f, null, -6.9f, 100.8f), B(4, "Gorse in full bloom", 0.9f, null, -9.7f, 110f), B(4, "Red dogwood", 1.3f, null, -4.2f, 67f),
        B(4, "Dog rose", 1.35f, null, -7.6f, 88.7f), B(4, "Sea buckthorn", 1.65f, null, -10.6f, 63.6f), B(4, "Juniper", 1f, null, -7.8f, 65.9f), B(4, "Holly", 2f, null, -11.9f, 106.8f),
        B(4, "Guelder rose", 1.9f, null, -13.7f, 66.6f), B(4, "Broom", 1f, null, -5.1f, 62f), B(4, "Cotoneaster", 0.75f, null, -5.4f, 97f),
        // Garden shrubs
        B(5, "Rhododendron, pink", 1.7f, null, 14.8f, 66.7f), B(5, "Rhododendron, violet", 1.85f, null, 7.7f, 68.4f), B(5, "Lilac, violet", 2.05f, null, 14.5f, 71.1f),
        B(5, "Lilac, white", 1.9f, null, 9.9f, 76.7f), B(5, "Butterfly bush", 1.7f, null, 10.8f, 64.9f), B(5, "Camellia, red", 1.6f, null, 4f, 62.8f),
        B(5, "Forsythia", 1.55f, null, 13.6f, 76.1f), B(5, "Camellia, white", 1.5f, null, 4.9f, 75.9f), B(5, "Hydrangea, blue", 0.9f, null, 8.2f, 62.5f),
        B(5, "Hydrangea, pink", 0.85f, null, 7.7f, 72.7f), B(5, "Azalea, orange", 0.85f, null, 11.6f, 70.4f), B(5, "Azalea, magenta", 0.7f, null, 9.3f, 70.8f),
        // Dry shrubs
        P(6, "Oleander", "Oleander", 1.6f, 1f, 1, new Vector2(21f, -31f), new Vector2(26f, -28f)),
        P(6, "Rockrose", "Rockrose", 0.7f, 1f, 1, new Vector2(20.5f, -26f), new Vector2(22.5f, -23.5f)),
        P(6, "Rosemary", "Rosemary", 0.75f, 1f, 1, new Vector2(26f, -22.5f), new Vector2(23.5f, -20f)), B(6, "Lavender", 0.55f, null, 8.1f, 110f),
        B(6, "Rockrose, pink", 0.65f, null, 8.4f, 102.9f), B(6, "Oleander, pink", 1.6f, null, 6.6f, 108.6f), B(6, "Sagebrush", 0.65f, null, 7.1f, 102.6f),
        B(6, "Rosemary", 0.7f, "Rosemary in flower", 2.9f, 104.4f), B(6, "Rockrose, white", 0.65f, null, 5.7f, 102.1f), B(6, "Oleander, white", 1.6f, null, 3.4f, 107.4f),
        B(6, "Tamarisk", 2.05f, null, 5.8f, 105f), B(6, "Myrtle", 1.1f, null, 3.7f, 102.6f),
        // Tropical trees
        B(7, "Jacaranda", 5.25f, null, -45.8f, 134f), B(7, "Flame tree", 5.6f, null, 17.5f, 161.8f),
        B(7, "Coconut palm", 4.2f, null, 28.3f, 169.8f, 36f, 183f, -35.1f, 177.3f, 57.2f, 174.9f, 49.9f, 187.8f),
        B(7, "Royal palm", 4f, null, -20.7f, 170.8f, 17.7f, 182.9f, -58.5f, 131.2f, -24.2f, 134.1f),
        B(7, "Fan palm", 1.75f, null, 28.2f, 144.5f, -59.2f, 158.8f, -27f, 179.4f, 26.5f, 132.5f),
        B(7, "Tree fern", 2.4f, null, -54.9f, 135.9f, 38f, 136.8f, -49.9f, 182.1f, 8.7f, 168.7f, -38.7f, 159.8f), B(7, "Papaya", 1.35f, null, -46.7f, 165.6f, -25.3f, 139.2f, -8.9f, 145.5f),
        B(7, "Traveller's tree", 3.6f, null, -32f, 150.2f, -17.6f, 185.5f), B(7, "Bamboo", 2.3f, null, 38.5f, 141.1f, 53.3f, 180.3f, 41.3f, 132.4f, 11.4f, 165.2f),
        B(7, "Kapok", 10.8f, null, 33.6f, 155.3f), B(7, "Strangler fig", 8.4f, null, 50.1f, 143.9f), B(7, "Mango", 4.4f, null, 32.7f, 131.5f), B(7, "Breadfruit", 4.2f, null, 15.1f, 131.3f),
        B(7, "Rainbow eucalyptus", 5.6f, null, -28.2f, 158f), B(7, "Frangipani", 2.5f, null, 48.5f, 169.1f, 39.6f, 178.4f), B(7, "Cacao", 2.25f, null, 53.7f, 170.4f, -27.5f, 144.7f),
        B(7, "Rubber fig, dark", 2.15f, null, 7.7f, 133.2f),
        // Tropical plants
        B(8, "Bougainvillea, magenta", 1.7f, null, -18f, 130.5f), B(8, "Hibiscus, red", 1.35f, null, 12.8f, 171.3f), B(8, "Hibiscus, yellow", 1.25f, null, -11.2f, 185f),
        B(8, "Bougainvillea, orange", 1.55f, null, 8.9f, 139.3f), B(8, "Banana", 3.05f, null, -11.9f, 157.6f, 16.4f, 145.6f, -14.7f, 164.3f),
        B(8, "Banana, red", 2.25f, null, -8.9f, 136.2f, 5.6f, 146.2f), B(8, "Golden cane palm", 2.3f, null, -17.2f, 147.1f, -7.4f, 130.5f, 22.3f, 138.6f),
        B(8, "Bird of paradise", 1.3f, null, 8.3f, 180.9f, -7f, 172f, -12.3f, 151.2f), B(8, "Heliconia", 1.4f, null, -5.3f, 166.1f, 6.6f, 151.5f, 11.3f, 152.6f, 8.3f, 160.8f),
        B(8, "Red ginger", 1f, null, 4.4f, 136.2f, -3.6f, 171.6f, -5.3f, 144.1f, 10.7f, 159f), B(8, "Ti plant, red", 0.75f, null, 8.6f, 153.1f, 5.5f, 173.4f, -10.8f, 138.6f, 12.9f, 149.3f),
        B(8, "Monstera", 1.4f, null, 6.2f, 176.2f, -12.5f, 182.4f, -3.8f, 156.3f, 11.7f, 155.5f, 9.1f, 174.1f, 4f, 179.9f),
        B(8, "Monstera, giant", 2.1f, null, -20f, 160.3f, 6.2f, 164.5f, -9f, 169.1f, 5.8f, 155.1f), B(8, "Tree philodendron", 1.4f, null, -4.7f, 135.5f, -4.9f, 177.6f, -5.5f, 162.8f),
        B(8, "Philodendron, heart-leaved", 0.85f, null, -9.1f, 141.6f, 8.2f, 148.5f, -7f, 155.2f, -6.1f, 184.9f),
        B(8, "Elephant ear", 1.75f, null, -13.7f, 140.4f, 4.7f, 184.6f, -12.2f, 133.3f), B(8, "Elephant ear, black", 1.2f, null, 12.2f, 184f, 10.7f, 149.9f, -6.3f, 159.2f),
        B(8, "Giant taro", 2.3f, null, -7.2f, 180.7f, 10.6f, 177.7f, -5.7f, 150.9f), B(8, "Caladium, pink", 0.65f, null, -11.6f, 146f, 4.3f, 160f, 9.4f, 182.6f, -8.6f, 149.6f),
        B(8, "Caladium, white", 0.65f, null, -9.5f, 165.2f, -3.2f, 161.4f, 2.5f, 186.6f),
        B(8, "Peace lily", 0.65f, null, -2.2f, 162.3f, -4.1f, 132.1f, 4f, 170.8f, -10f, 152.6f, 4.5f, 157.7f),
        B(8, "Prayer plant", 0.55f, null, -4f, 145.5f, 10.6f, 172.5f, -7.2f, 186.5f, -5f, 146.1f, 12.5f, 173.4f),
        B(8, "Bird's nest fern", 0.8f, null, -4.4f, 185.5f, -8.6f, 174.1f, 7.4f, 186.2f, -5.8f, 141.8f, -9.4f, 186.1f),
        B(8, "Sword fern", 0.95f, null, 3.6f, 129.6f, -10f, 150.6f, -11.8f, 172.2f, -11.5f, 148.7f, 4.1f, 132.8f, 11.6f, 145.2f, -11.1f, 128.7f, 11.4f, 135.8f, -3f, 146.8f),
        B(8, "Bromeliad, red", 0.57f, null, 3.6f, 141.4f, 10.1f, 142.9f, 10.6f, 147.9f, 4.2f, 169f, -3.6f, 174f, 10.4f, 181.4f), B(8, "Croton, gold", 0.9f, null, -7.5f, 143.5f, -2.7f, 149f),
        B(8, "Croton, red", 0.85f, null, 10.2f, 129.7f, 7.9f, 129.9f), B(8, "Ixora, scarlet", 0.92f, null, -2.8f, 167.9f, -8.5f, 163.4f),
        B(8, "Allamanda, yellow", 1.3f, null, 4.3f, 138.8f, 12.3f, 139.4f), B(8, "Coffee", 1.5f, null, -11.2f, 176.7f, -23.1f, 146.6f),
    };
    // One for each area; the groups 10.. of the plan
    public static readonly string[] NewStands = { "Cool woods", "Conifers", "Blossom and autumn", "Dry lands", "Cool shrubs", "Garden shrubs", "Dry shrubs", "Tropical trees", "Tropical plants", "Wild flowers" };
    public const int WildGroup = 19;     // Wild flowers' place among the groups
    public static readonly int NewPlantCount = NewPlants.Length, AllTreeSpecies = TreeSpeciesCount + NewPlantCount;
    public static bool IsBush(int species) => species >= TreeSpeciesCount && NewPlants[species - TreeSpeciesCount].stand is 4 or 5 or 6 or 8;
    public static string TreeName(int species) => species < TreeSpeciesCount ? TreeNames[species] : NewPlants[species - TreeSpeciesCount].name;
    public static float TreeCrownRadius(int species, int variant)
    {
        if (species >= TreeSpeciesCount) return NewPlants[species - TreeSpeciesCount].radius;
        var r = TreeCrownRadii[species]; return r[variant % r.Length];
    }

    // The ground the grove needs: GpuFloraLab.tilesPerSide 8 x 16 m tiles = +-64 m (the garden itself stays within +-48 m).
    public const float FieldHalf = 64f, FieldNorth = FieldHalf + 128f;    // north edge: GpuFloraLab.tilesNorth 8 more rows
    // The tropics: from here north no lawn, only bare soil under the plants (GpuFloraLab.BuildTiles). The edge stays inside
    // one row of tiles: the rows north of it need none of the grass's 96 places.
    public const float TropicsFrom = 124.5f;
    public static bool ForestFloor(float x, float z) => z > TropicsFrom + 1.6f * Mathf.Sin(0.11f * x + 0.8f) + 1.8f * (Noise(x * 0.5f, z * 0.5f, 7) - 0.5f);
    public const float TreeScaleMin = 0.75f, TreeScaleMax = 1.3f;
    public const float TreeSpacing = 0.6f;       // trunks >= TreeSpacing x (crown radius a + crown radius b) apart (x scale)
    public const float TreeClearance = 6f;       // metres from every bed, path and cross path
    public const float BushClearance = 1f;      // the new shrubs (IsBush): their radius + this from every bed and path

    // A windswept tree's yaw (Task 3d constraint): its downwind side is baked at windDirDeg (object space, degrees from +X
    // toward +Z); turning it by this puts that side on the world wind azimuth windAzDeg (same convention). Unity's +yaw
    // turns +X toward -Z, so the turn is windDirDeg - windAzDeg.
    public static Quaternion WindsweptRotation(float windAzDeg, float windDirDeg) => Quaternion.AngleAxis(windDirDeg - windAzDeg, Vector3.up);

    // Degrees from +X toward +Z of a world xz vector (the wind's "toward" direction).
    public static float Azimuth(Vector2 v) => Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;

    public struct Bed
    {
        public int index, group;
        public Layer layer;
        public int kind;
        public Vector2 centre;      // x, z
        public float angleDeg;      // rotation of the local frame (counter-clockwise seen from above, x toward z)
        public float halfX, halfZ;  // superellipse half extents in the local frame
        public float phase1, phase2;   // ragged outline phases
        public string name;
    }

    public struct Group
    {
        public string name;
        public Vector2 centre;      // label anchor (x, z)
        public Vector2 viewFrom;    // where the jump key puts the camera (x, z); it looks at centre
        public float viewHeight;    // metres above the ground there
    }

    public struct Shrub { public bool bramble; public int variant; public Vector2 pos; }

    // A grove tree: species index (TreeNames), variant k (the lab uses variantSeeds[k % n]), trunk position, instance
    // scale (TreeScaleMin..Max) and yaw (degrees, Unity +Y; random; the lab replaces it for windswept species).
    public struct Tree { public int species; public int variant; public Vector2 pos; public float scale, yawDeg; }

    public sealed class Plan
    {
        public readonly List<Bed> beds = new();
        public readonly List<Group> groups = new();   // 0..4 bed groups, 5 mixed meadow, 6 shrubs, 7 oaks, 8 pines, 9 olives, 10.. NewStands, then the shore's (FirstShoreGroup ..)
        public readonly List<Shrub> shrubs = new();
        public readonly List<Tree> trees = new();     // the oaks (group 7), the pines (group 8), the olives (group 9) in TreeNames order
        public Bed plot;                              // the mixed-meadow plot (layer / kind unused)
        public readonly List<WaterStand> water = new();     // the water plants' stands (sea and pond)
        public readonly List<SeaRock> rocks = new();        // the rocks some of them sit on
        public readonly List<ShorePlace> places = new();    // the waterline: reeds, and places kept for half-flooded trees
        public Vector2 overviewFrom;                  // the start view (key 0)
        public float overviewHeight;
    }

    public const uint Seed = 0x6A11E5u;
    public const float SuperN = 3f;                    // superellipse exponent: a rounded rectangle
    public const float Rag2 = 0.06f, Rag3 = 0.04f;     // ragged outline: 2- and 3-lobed waves

    // Paths (thatch only, no tall grass): the main path north-south, from the beach in the south to the tropics, then three east-west cross paths, through
    // the bushes to the trees.
    public const float MainZMin = -57f, MainZMax = 187.5f, MainHalf = 1.15f, CrossHalf = 0.85f;
    public static readonly Vector3[] Cross = { new(-11.5f, -29f, 29f), new(9.5f, -29f, 29f), new(25f, -28f, 28f) };   // z, xMin, xMax

    public static float PathX(float z) => 1.1f * Mathf.Sin(0.085f * z + 0.7f);
    public static float CrossZ(int c, float x) => Cross[c].x + 0.5f * Mathf.Sin(0.21f * x + Cross[c].x);

    public static bool OnPath(float x, float z, float grow = 0f)
    {
        if (z >= MainZMin - grow && z <= MainZMax + grow && Mathf.Abs(x - PathX(z)) < MainHalf + grow) return true;
        for (int c = 0; c < Cross.Length; c++)
            if (x >= Cross[c].y - grow && x <= Cross[c].z + grow && Mathf.Abs(z - CrossZ(c, x)) < CrossHalf + grow) return true;
        return false;
    }

    static uint Hash(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352du;
        x ^= x >> 15; x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }

    public static float H01(int i, int salt) => (Hash(unchecked((uint)i * 747796405u + (uint)salt * 2891336453u + Seed)) & 0xFFFFFFu) / 16777216f;

    // the west bushes (shrub k, before its small jitter): clear of the beds and of the cross paths
    static readonly Vector2[] Bushes =
    {
        new(-20.5f, -32f), new(-25f, -29.5f), new(-20.5f, -26f), new(-25f, -23f), new(-20.5f, -19.5f), new(-25f, -16.5f),
        new(-20.5f, -5.5f), new(-25f, -2f), new(-20.5f, 3f), new(-22f, 15.5f),
    };

    struct GroupSpec
    {
        public string name; public int side; public (Layer layer, int kind)[] kinds; public float half, off0, off1, z0, pitch; public int n0;
    }

    static (Layer, int)[] All(Layer l)
    {
        var a = new (Layer, int)[KindCounts[(int)l]];
        for (int k = 0; k < a.Length; k++) a[k] = (l, k);
        return a;
    }

    static GroupSpec[] Specs() => new[]
    {
        new GroupSpec { name = "Flowers", side = -1, kinds = All(Layer.Flower), half = 1.7f, off0 = 4.3f, off1 = 9.2f, z0 = -33.5f, pitch = 4.7f, n0 = 4 },
        new GroupSpec { name = "Weeds", side = 1, kinds = All(Layer.Weed), half = 1.6f, off0 = 4.2f, off1 = 8.8f, z0 = -31.5f, pitch = 5.2f, n0 = 3 },
        new GroupSpec { name = "Straws", side = -1, kinds = All(Layer.Straw), half = 1.7f, off0 = 4.3f, off1 = 9.2f, z0 = -6.5f, pitch = 4.8f, n0 = 3 },
        new GroupSpec { name = "Hanging-head straws", side = -1, kinds = All(Layer.StrawHead), half = 1.9f, off0 = 4.5f, off1 = 9.8f, z0 = 13.5f, pitch = 5f, n0 = 2 },
        new GroupSpec { name = "Cereal stands", side = 1, kinds = new[] { (Layer.Stand, 0), (Layer.Stand, 1), (Layer.StandAwn, 0), (Layer.StandAwn, 1), (Layer.StandAwn, 2) },
                        half = 2.3f, off0 = 5f, off1 = 11.2f, z0 = -7f, pitch = 5.8f, n0 = 3 },
    };

    public static Plan Build()
    {
        var p = new Plan();
        var specs = Specs();
        int i = 0;
        for (int g = 0; g < specs.Length; g++)
        {
            var s = specs[g];
            Vector2 sum = Vector2.zero;
            float zMin = float.MaxValue;
            for (int j = 0; j < s.kinds.Length; j++, i++)
            {
                int row = j < s.n0 ? 0 : 1;
                int col = row == 0 ? j : j - s.n0;
                float z = s.z0 + col * s.pitch + row * s.pitch * 0.5f;
                float x = PathX(z) + s.side * (row == 0 ? s.off0 : s.off1);
                x += (H01(i, 1) - 0.5f) * 0.9f;
                z += (H01(i, 2) - 0.5f) * 0.9f;
                var (layer, kind) = s.kinds[j];
                var b = new Bed
                {
                    index = i, group = g, layer = layer, kind = kind,
                    centre = new Vector2(x, z),
                    angleDeg = (H01(i, 3) - 0.5f) * 24f,
                    halfX = s.half * (0.92f + 0.16f * H01(i, 4)),
                    halfZ = s.half * (0.92f + 0.16f * H01(i, 5)),
                    phase1 = H01(i, 6) * 6.2831853f, phase2 = H01(i, 7) * 6.2831853f,
                    name = KindNames[(int)layer][kind],
                };
                p.beds.Add(b);
                sum += b.centre;
                zMin = Mathf.Min(zMin, z);
            }
            Vector2 c = sum / s.kinds.Length;
            // the view: on the main path south of the group, a little above head height, looking at its centre
            float vz = zMin - 5.5f;
            p.groups.Add(new Group { name = s.name, centre = c, viewFrom = new Vector2(PathX(vz) - s.side * 0.4f, vz), viewHeight = 4.5f });
        }

        // the wild flowers (WildFlowers.Names: other sizes and colours of the flower heads), north of the plot; kinds follow the layer's own
        for (int k = 0; k < WildFlowers.Names.Length; k++)
        {
            int side = k % 2 == 0 ? -1 : 1, row = (k < 22 ? k : k - 22) / 2 % 2, h = 500 + k;
            const int kSouth = 22;   // the first 22 between the old garden and the shrubs, the rest north of them
            float z = (k < kSouth ? 31.5f + (k / 4) * 5f : 111.5f + ((k - kSouth) / 4) * 5f) + ((k < kSouth ? k : k - kSouth) / 2 % 2) * 2.5f + (H01(h, 2) - 0.5f) * 0.6f, x = PathX(z) + side * (row == 0 ? 4.4f : 9.3f) + (H01(h, 1) - 0.5f) * 0.6f;
            p.beds.Add(new Bed { index = i++, group = WildGroup, layer = Layer.Flower, kind = KindCounts[(int)Layer.Flower] + k, centre = new Vector2(x, z), angleDeg = (H01(h, 3) - 0.5f) * 24f, halfX = 1.7f * (0.92f + 0.16f * H01(h, 4)), halfZ = 1.7f * (0.92f + 0.16f * H01(h, 5)), phase1 = H01(h, 6) * 6.2831853f, phase2 = H01(h, 7) * 6.2831853f, name = WildFlowers.Names[k] });
        }

        p.plot = new Bed
        {
            index = 99, group = specs.Length, centre = new Vector2(PathX(17f) + 9.8f, 17f), angleDeg = 8f, halfX = 4.8f, halfZ = 4.6f,
            phase1 = 1.3f, phase2 = 4.1f, name = "mixed meadow",
        };
        p.groups.Add(new Group { name = "Mixed meadow", centre = p.plot.centre, viewFrom = new Vector2(PathX(9.5f) + 1f, 9.5f), viewHeight = 4f });

        // the west bushes: six hazels (variantSeeds 0..5) then four brambles (0..3) in two loose rows beside the beds
        Vector2 ssum = Vector2.zero;
        for (int k = 0; k < 10; k++)
        {
            bool bramble = k >= 6;
            int v = bramble ? k - 6 : k;
            int hi = (bramble ? 210 : 200) + v;
            Vector2 at = Bushes[k];
            float x = at.x + (H01(hi, 1) - 0.5f) * 0.8f, z = at.y + (H01(hi, 2) - 0.5f);
            p.shrubs.Add(new Shrub { bramble = bramble, variant = v, pos = new Vector2(x, z) });
            ssum += new Vector2(x, z);
        }
        Vector2 sc = ssum / 10f;
        p.groups.Add(new Group { name = "Shrubs", centre = sc, viewFrom = new Vector2(-4f, sc.y - 14f), viewHeight = 6f });   // over the beds, looking west

        // the grove: oaks west, pines east of the garden (GPU trees plan, Task 11)
        var oaks = new List<(int, int)>();
        for (int sp = 0; sp < OakSpeciesCount; sp++)
            for (int k = 0; k < TreeCounts[sp]; k++) oaks.Add((sp, k));
        var pines = new List<(int, int)>();
        for (int sp = OakSpeciesCount; sp < PineSpeciesEnd; sp++)
            for (int k = 0; k < TreeCounts[sp]; k++) pines.Add((sp, k));
        var olives = new List<(int, int)>();
        for (int sp = PineSpeciesEnd; sp < TreeSpeciesCount; sp++)
            for (int k = 0; k < TreeCounts[sp]; k++) olives.Add((sp, k));
        AddStand(p, "Oaks", oaks, -1f, 300, -6f, 40f, 7f);
        AddStand(p, "Pines", pines, 1f, 320, -6f, 38f, 9f);
        AddStand(p, "Olives", olives, 1f, 340, 44f, 30f, 6f);   // Task 13: north-east, north of the pines, young to ancient
        for (int k = 0; k < NewPlantCount; k++)
            for (int v = 0; v < NewPlants[k].spots.Length; v++)
                p.trees.Add(new Tree { species = TreeSpeciesCount + k, variant = v, pos = NewPlants[k].spots[v], scale = 1f, yawDeg = H01(360 + 3 * k + v, 3) * 360f });
        p.groups.Add(new Group { name = NewStands[0], centre = new Vector2(-36f, 66f), viewFrom = new Vector2(-6f, 50f), viewHeight = 10f });
        p.groups.Add(new Group { name = NewStands[1], centre = new Vector2(-38f, 106f), viewFrom = new Vector2(-6f, 88f), viewHeight = 9f });
        p.groups.Add(new Group { name = NewStands[2], centre = new Vector2(32f, 70f), viewFrom = new Vector2(6f, 52f), viewHeight = 8f });
        p.groups.Add(new Group { name = NewStands[3], centre = new Vector2(34f, 102f), viewFrom = new Vector2(6f, 84f), viewHeight = 9f });
        p.groups.Add(new Group { name = NewStands[4], centre = new Vector2(-7f, 84f), viewFrom = new Vector2(PathX(56f), 56f), viewHeight = 5f });
        p.groups.Add(new Group { name = NewStands[5], centre = new Vector2(7f, 72f), viewFrom = new Vector2(PathX(54f), 54f), viewHeight = 5f });
        p.groups.Add(new Group { name = NewStands[6], centre = new Vector2(7f, 97f), viewFrom = new Vector2(PathX(80f), 80f), viewHeight = 5f });
        p.groups.Add(new Group { name = NewStands[7], centre = new Vector2(0f, 164f), viewFrom = new Vector2(PathX(108f), 108f), viewHeight = 13f });
        p.groups.Add(new Group { name = NewStands[8], centre = new Vector2(0f, 150f), viewFrom = new Vector2(PathX(130f), 130f), viewHeight = 3.5f });
        p.groups.Add(new Group { name = NewStands[9], centre = new Vector2(PathX(44f), 44f), viewFrom = new Vector2(PathX(27f), 27f), viewHeight = 4.5f });
        AddShore(p);

        p.overviewFrom = new Vector2(PathX(-47f), -47f);
        p.overviewHeight = 15f;
        return p;
    }

    // One stand, south to north, in a strip `xNear` .. `xNear + xStep` (+-1.5 m) m from the middle on `side`: scales spread
    // by the golden ratio over TreeScaleMin..Max (so every stand varies a lot), the crown kept on the ground (|x| <=
    // FieldHalf - 0.8 r), and each trunk pushed north until it is >= TreeSpacing x (ra + rb) x 1.08 from every earlier
    // one (alternate trees step out by xStep, so the stand is two loose rows, not an avenue). Then centred on zMid.
    static void AddStand(Plan p, string name, List<(int species, int variant)> list, float side, int salt, float zMid, float xNear, float xStep)
    {
        int first = p.trees.Count;
        float s0 = H01(salt, 9);
        for (int k = 0; k < list.Count; k++)
        {
            int hi = salt + k;
            var (sp, v) = list[k];
            float f = s0 + k * 0.618034f;
            float scale = TreeScaleMin + (TreeScaleMax - TreeScaleMin) * (f - Mathf.Floor(f));
            float r = TreeCrownRadius(sp, v) * scale;
            float ax = xNear + ((k & 1) == 1 ? xStep : 0f) + (H01(hi, 1) - 0.5f) * 3f;
            ax = Mathf.Min(ax, FieldHalf - 0.8f * r);
            float x = side * ax, z = 0f;
            for (int j = first; j < p.trees.Count; j++)
            {
                var t = p.trees[j];
                float need = TreeSpacing * (TreeCrownRadius(t.species, t.variant) * t.scale + r) * 1.08f;
                float dx = x - t.pos.x;
                if (need > Mathf.Abs(dx)) z = Mathf.Max(z, t.pos.y + Mathf.Sqrt(need * need - dx * dx));
            }
            if (p.trees.Count > first) z += H01(hi, 2) * 1.5f;
            p.trees.Add(new Tree { species = sp, variant = v, pos = new Vector2(x, z), scale = scale, yawDeg = H01(hi, 3) * 360f });
        }
        float zLo = float.MaxValue, zHi = float.MinValue;
        for (int j = first; j < p.trees.Count; j++) { zLo = Mathf.Min(zLo, p.trees[j].pos.y); zHi = Mathf.Max(zHi, p.trees[j].pos.y); }
        float shift = zMid - 0.5f * (zLo + zHi);
        Vector2 sum = Vector2.zero;
        for (int j = first; j < p.trees.Count; j++)
        {
            var t = p.trees[j];
            t.pos.y += shift;
            p.trees[j] = t;
            sum += t.pos;
        }
        Vector2 c = sum / (p.trees.Count - first);
        // the view: from inside the garden, ~37 m from the stand's middle, high enough to see the crowns
        p.groups.Add(new Group { name = name, centre = c, viewFrom = new Vector2(c.x - side * 30f, c.y - 22f), viewHeight = 7f });
    }

    // The bed's edge distance from its centre along local angle th (superellipse x ragged waves).
    public static float EdgeRadius(in Bed b, float th)
    {
        float c = Mathf.Abs(Mathf.Cos(th) / b.halfX), s = Mathf.Abs(Mathf.Sin(th) / b.halfZ);
        float r = 1f / Mathf.Pow(Mathf.Pow(c, SuperN) + Mathf.Pow(s, SuperN), 1f / SuperN);
        return r * (1f + Rag2 * Mathf.Sin(2f * th + b.phase1) + Rag3 * Mathf.Sin(3f * th + b.phase2));
    }

    public static Vector2 ToLocal(in Bed b, float x, float z)
    {
        float a = b.angleDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
        float dx = x - b.centre.x, dz = z - b.centre.y;
        return new Vector2(dx * ca + dz * sa, -dx * sa + dz * ca);
    }

    public static Vector2 ToWorld(in Bed b, Vector2 local)
    {
        float a = b.angleDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
        return new Vector2(b.centre.x + local.x * ca - local.y * sa, b.centre.y + local.x * sa + local.y * ca);
    }

    public static bool InBed(in Bed b, float x, float z, float grow = 0f)
    {
        Vector2 l = ToLocal(b, x, z);
        float d = l.magnitude;
        if (d < 1e-5f) return true;
        return d <= EdgeRadius(b, Mathf.Atan2(l.y, l.x)) + grow;
    }

    // Largest edge radius (for bounds and quick rejects).
    public static float BoundRadius(in Bed b) => Mathf.Max(b.halfX, b.halfZ) * 1.26f * (1f + Rag2 + Rag3);

    public static bool InAnyBed(Plan p, float x, float z, float grow = 0f)
    {
        foreach (var b in p.beds)
        {
            float r = BoundRadius(b) + grow;
            if ((new Vector2(x, z) - b.centre).sqrMagnitude > r * r) continue;
            if (InBed(b, x, z, grow)) return true;
        }
        return false;
    }
}
