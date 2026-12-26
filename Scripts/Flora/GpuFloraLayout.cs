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
    // The new plants (key C): grown from the Tree Generator's presets when the lab starts, in the bark and leaves the preset
    // names (TreeRecipe.look). Species TreeSpeciesCount + i = NewPlants[i], one plant a spot (seeds 1, 2, ..), scale 1.
    // Stands: 0 the trees on the west side north of the oaks, 1 the olives of four ages east of the old olives, 2 the shrubs
    // in the east bush strip. Radius: half the width run_treegen.py prints.
    public struct NewPlant { public string name, preset, book; public int stand, seed; public float age, radius; public Vector2[] spots; }
    static NewPlant P(int stand, string name, string preset, float radius, float age, int seed, params Vector2[] spots) =>
        new() { stand = stand, name = name, preset = preset, radius = radius, age = age, seed = seed, spots = spots };
    // One of PlantBook's models (Scripts/TreeGen), by its name there
    static NewPlant B(int stand, string book, float radius, float x, float z, string name = null) =>
        new() { stand = stand, name = name ?? book, book = book, radius = radius, age = 1f, seed = 1, spots = new[] { new Vector2(x, z) } };
    public static readonly NewPlant[] NewPlants =
    {
        P(0, "New oak", "Oak", 9.1f, 1f, 1, new Vector2(-36f, 57f)), P(0, "New heavy-limbed oak", "Heavy-limbed oak", 9.8f, 1f, 1, new Vector2(-50f, 55f)),
        P(0, "New willow", "Willow", 8.9f, 1f, 1, new Vector2(-29f, 45f)), P(0, "New acacia", "Acacia", 6.5f, 1f, 1, new Vector2(-41f, 40f)),
        P(0, "New birch", "Birch", 4.3f, 1f, 1, new Vector2(-29f, 33.5f)), P(0, "New willow-acacia", "Willow-acacia", 6f, 1f, 1, new Vector2(-57f, 39f)),
        P(1, "New olive, young", "Olive", 2f, 0.4f, 1, new Vector2(44f, 36f)), P(1, "New olive, grown", "Olive", 3.2f, 1f, 1, new Vector2(50f, 41f)),
        P(1, "New olive, old", "Olive", 3.5f, 1.5f, 2, new Vector2(57f, 36f)), P(1, "New olive, ancient", "Olive", 3.9f, 2f, 3, new Vector2(53f, 50f)),
        P(2, "Oleander", "Oleander", 1.6f, 1f, 1, new Vector2(21f, -31f), new Vector2(26f, -28f)), P(2, "Rockrose", "Rockrose", 0.7f, 1f, 1, new Vector2(20.5f, -26f), new Vector2(22.5f, -23.5f)),
        P(2, "Rosemary", "Rosemary", 0.75f, 1f, 1, new Vector2(26f, -22.5f), new Vector2(23.5f, -20f)), P(2, "Box", "Box", 0.85f, 1f, 1, new Vector2(20.5f, -5.5f), new Vector2(23.5f, -4f)),
        P(2, "Grey willow", "Grey willow", 2.1f, 1f, 1, new Vector2(21.5f, 1.5f), new Vector2(26.5f, 4.5f)),
        // north of the old garden: 3 more trees on both sides, 4 more shrubs along the path between them
        B(3, "Beech", 10.25f, -48f, 99f), B(3, "Copper beech", 9.7f, -37f, 80f), B(3, "Larch", 5.05f, -57f, 82f),
        B(3, "Larch, golden", 4.55f, -56f, 71f), B(3, "Alder", 4f, -31f, 97f), B(3, "Aspen", 4.1f, -25f, 106f),
        B(3, "Aspen, yellow", 3.9f, -34f, 107f), B(3, "Rowan", 2.85f, -23f, 88f), B(3, "Birch, golden", 3.3f, -22f, 71f),
        B(3, "Cherry in blossom", 3.4f, 24f, 68f), B(3, "Cherry, white", 3.5f, 33f, 74f), B(3, "Maple, red", 3f, 23f, 79f),
        B(3, "Maple, orange", 2.95f, 31f, 85f), B(3, "Almond in blossom", 2.3f, 23f, 90f), B(3, "Strawberry tree", 2.45f, 24f, 100f),
        B(3, "Jacaranda", 5.25f, 43f, 92f), B(3, "Flame tree", 5.6f, 55f, 102f), B(3, "Cypress", 3.6f, 46f, 72f),
        B(4, "Hawthorn in blossom", 2.45f, -5.2f, 63.5f), B(4, "Lavender", 0.55f, 4.8f, 63.5f), B(4, "Rockrose, pink", 0.65f, -10.9f, 66.5f),
        B(4, "Oleander, pink", 1.6f, 11.1f, 66.5f), B(4, "Gorse", 1f, -4.6f, 69.7f), B(4, "Heather, purple", 0.4f, 5.4f, 69.7f),
        B(4, "Blueberry", 0.3f, -10.4f, 72.7f), B(4, "Rhododendron, pink", 1.7f, 11.6f, 72.7f), B(4, "Barberry, purple", 0.85f, -4.2f, 75.9f),
        B(4, "Heather, rose", 0.35f, 5.8f, 75.9f), B(4, "Dwarf birch, red", 0.6f, -10f, 78.9f), B(4, "Elder", 2f, 12f, 78.9f),
        B(4, "Hawthorn", 2.45f, -3.9f, 82.1f), B(4, "Sagebrush", 0.65f, 6.1f, 82.1f), B(4, "Rosemary", 0.7f, -9.9f, 85.1f, "Rosemary in flower"),
        B(4, "Bougainvillea, magenta", 1.7f, 12.1f, 85.1f), B(4, "Hibiscus, red", 1.35f, -4f, 88.3f), B(4, "Rockrose, white", 0.65f, 6f, 88.3f),
        B(4, "Dwarf birch, golden", 0.55f, -10.1f, 91.3f), B(4, "Blackthorn in blossom", 1.55f, 11.9f, 91.3f), B(4, "Rhododendron, violet", 1.85f, -4.3f, 94.5f),
        B(4, "Gorse in full bloom", 0.9f, 5.7f, 94.5f), B(4, "Hibiscus, yellow", 1.25f, -10.5f, 97.5f), B(4, "Oleander, white", 1.6f, 11.5f, 97.5f),
        B(4, "Bougainvillea, orange", 1.55f, -4.8f, 100.7f), B(4, "Red dogwood", 1.3f, 5.2f, 100.7f), B(4, "Dog rose", 1.35f, -11.1f, 103.7f),
        B(4, "Sea buckthorn", 1.65f, 10.9f, 103.7f), B(4, "Juniper", 1f, -5.4f, 106.9f),
        // the second batch, in the places between them: every spot checked against beds, paths and neighbours
        B(3, "Plane", 10.95f, 18.5f, 107f), B(3, "Eucalyptus", 10.15f, -18.5f, 38f), B(3, "Cedar of Lebanon", 9.1f, -18.5f, 81.5f),
        B(3, "Lime", 7.45f, -17.5f, 65.5f), B(3, "Horse chestnut", 6.9f, 17.5f, 66f), B(3, "Stone pine", 6.45f, 17f, 76.5f),
        B(3, "Spruce", 5.6f, -16.5f, 91f), B(3, "Ginkgo, golden", 5.05f, 16.5f, 86.5f), B(3, "Silk tree", 4.6f, 16f, 97f),
        B(3, "Blue spruce", 3.4f, 15.5f, 59.5f), B(3, "Lombardy poplar", 3.3f, -15f, 74f), B(3, "Magnolia in blossom", 3.05f, 16f, 116f),
        B(3, "Redbud in blossom", 2.55f, 15.5f, 91.5f), B(3, "Apple tree", 2.35f, 14.5f, 82f), B(3, "Golden wattle", 2.3f, -14.5f, 96f),
        B(3, "Orange tree", 1.5f, -14f, 87f), B(3, "Lemon tree", 1.4f, 14f, 71f), B(4, "Lilac, violet", 2.05f, 4.5f, 67f),
        B(4, "Tamarisk", 2.05f, 4.5f, 104.5f), B(4, "Holly", 2f, 5f, 72.5f), B(4, "Lilac, white", 1.9f, -5f, 73f),
        B(4, "Guelder rose", 1.9f, 5.5f, 85.5f), B(4, "Butterfly bush", 1.7f, 4.5f, 97.5f), B(4, "Camellia, red", 1.6f, 4.5f, 61f),
        B(4, "Forsythia", 1.55f, -4f, 104f), B(4, "Camellia, white", 1.5f, 5f, 90.5f), B(4, "Myrtle", 1.1f, -2.5f, 86f),
        B(4, "Broom", 1f, -2.5f, 90.5f), B(4, "Hydrangea, blue", 0.9f, -2.5f, 77f), B(4, "Hydrangea, pink", 0.85f, 3f, 63.5f),
        B(4, "Azalea, orange", 0.85f, -3f, 98.5f), B(4, "Cotoneaster", 0.75f, -2.5f, 74.5f), B(4, "Azalea, magenta", 0.7f, -2.5f, 79f),
    };
    public static readonly string[] NewStands = { "New trees", "New olives", "New shrubs", "More trees", "More shrubs", "Wild flowers" };
    public const int WildGroup = 15;     // Wild flowers' place among the groups
    public static readonly int NewPlantCount = NewPlants.Length, AllTreeSpecies = TreeSpeciesCount + NewPlantCount;
    public static bool IsBush(int species) => species >= TreeSpeciesCount && NewPlants[species - TreeSpeciesCount].stand is 2 or 4;
    public static string TreeName(int species) => species < TreeSpeciesCount ? TreeNames[species] : NewPlants[species - TreeSpeciesCount].name;
    public static float TreeCrownRadius(int species, int variant)
    {
        if (species >= TreeSpeciesCount) return NewPlants[species - TreeSpeciesCount].radius;
        var r = TreeCrownRadii[species]; return r[variant % r.Length];
    }

    // The ground the grove needs: GpuFloraLab.tilesPerSide 8 x 16 m tiles = +-64 m (the garden itself stays within +-48 m).
    public const float FieldHalf = 64f, FieldNorth = FieldHalf + 64f;    // north edge: GpuFloraLab.tilesNorth 4 more rows
    public const float TreeScaleMin = 0.75f, TreeScaleMax = 1.3f;
    public const float TreeSpacing = 0.6f;       // trunks >= TreeSpacing x (crown radius a + crown radius b) apart (x scale)
    public const float TreeClearance = 6f;       // metres from every bed, path and cross path
    public const float BushClearance = 1f;      // the new shrubs (stand 2): their radius + this from every bed and path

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

    // Paths (thatch only, no tall grass): the main path north-south, on to the beach, then three east-west cross paths, through
    // the bushes to the trees.
    public const float MainZMin = -57f, MainZMax = 123.5f, MainHalf = 1.15f, CrossHalf = 0.85f;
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
        p.groups.Add(new Group { name = NewStands[0], centre = new Vector2(-40f, 47f), viewFrom = new Vector2(-14f, 24f), viewHeight = 9f });
        p.groups.Add(new Group { name = NewStands[1], centre = new Vector2(51f, 41f), viewFrom = new Vector2(39f, 24f), viewHeight = 4f });
        p.groups.Add(new Group { name = NewStands[2], centre = new Vector2(23.5f, -14f), viewFrom = new Vector2(6f, -26f), viewHeight = 5f });
        p.groups.Add(new Group { name = NewStands[3], centre = new Vector2(-38f, 86f), viewFrom = new Vector2(-4f, 78f), viewHeight = 9f });
        p.groups.Add(new Group { name = NewStands[4], centre = new Vector2(0f, 82f), viewFrom = new Vector2(PathX(60f), 60f), viewHeight = 5f });
        p.groups.Add(new Group { name = NewStands[5], centre = new Vector2(PathX(44f), 44f), viewFrom = new Vector2(PathX(27f), 27f), viewHeight = 4.5f });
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
