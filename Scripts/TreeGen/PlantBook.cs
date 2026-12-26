using System;
using UnityEngine;

// One look of a plant the generator grows: a recipe and what it wears. Several under one plant name are equal variants of it.
public sealed class PlantModel
{
    public string plant, name;
    public TreeRecipe recipe;
    public FrondRecipe fronds;   // a plant of few, large leaves: this in place of the recipe, which then only holds the look and the height
    public uint[] seeds = { 1, 2 };
    public Action<ShrubBuildSettings> bears;   // flowers and berries: build numbers, any thread
    public Action<ShrubSpecies> wears;         // colours, leaf shape, bark
    public Color leaf, flower, fruit;          // for the offline pictures
    public bool needles;   // leaves are sprays of needles: the build lays them along the twig instead of round it

    // Its own build numbers over TreeGenerator.Tune's. Any thread
    public void Tune(ShrubBuildSettings b) { if (fronds != null) { bears?.Invoke(b); FrondGrammar.Tune(b, fronds); return; } if (recipe.trunk == TreeTrunk.ManyStems) PlantBook.Slender(b); if (recipe.height < 0.9f) { b.maxRingsPerSegment = 1; b.twigsPerVolume = new Vector2Int(2, 3); } bears?.Invoke(b); }
    public static void Thin(ShrubBuildSettings b, float share)
    {
        if (share >= 1f || b.placedLeaves) return; float grow = Mathf.Min(1.7f, 1f / Mathf.Sqrt(share)), twigs = 0.5f * (b.twigsPerVolume.x + b.twigsPerVolume.y);
        b.leavesPerTwigMetre *= share; b.bladeLength *= grow; b.maxLeaves = Mathf.CeilToInt(b.maxLeaves * share); b.maxFlowers = Mathf.CeilToInt(b.maxFlowers * share); b.maxBerries = Mathf.CeilToInt(b.maxBerries * share); b.flowerRadius *= Mathf.Min(grow, 1.4f); b.berryRadius *= Mathf.Min(grow, 1.4f);
        if (share < 0.4f && twigs > 2.5f) { b.leavesPerTwigMetre *= twigs / 2.5f; b.twigsPerVolume = new Vector2Int(2, 3); }
    }
    public float Leaf => recipe.height * recipe.leafSize;   // metres
    // Metres, as grown at its age
    public float Height => recipe.Grown().height;

    public string Grammar => fronds != null ? FrondGrammar.Compose(fronds) : TreeGrammar.Compose(recipe);

    // Main thread; TreeGenerator.Release it. looks: Config/Shrub/New*.asset, the bark and leaves to start from
    // share: of the leaves, for places where very many stand together; the ones left are larger
    public ShrubSpecies Create(ShrubSpecies[] looks, ShrubSpecies otherwise, float share = 1f)
    {
        var look = TreeGenerator.Look(looks, recipe.look, otherwise);
        var s = TreeGenerator.CreateSpecies(look, Grammar, b => { if (fronds == null) TreeGenerator.Tune(b, recipe); }, name);
        s.variantSeeds = seeds; Tune(s.build); Thin(s.build, share); wears?.Invoke(s); return s;
    }
}

// Every generated plant by the name of its needs (Config/Site/Plants/<plant>.asset). To add one: a line here, and that file.
public static partial class PlantBook   // the hot lands: PlantBook.Tropical.cs
{
    public static readonly string[] Looks = { "NewOlive", "NewWillow", "NewBirch", "NewAcacia", "NewOleander", "NewRockrose", "NewRosemary", "NewBox", "NewSallow", "SummerOak",
        "NewBeech", "NewCherry", "NewMaple", "NewRowan", "NewAlmond", "NewAspen", "NewAlder", "NewLarch", "NewCypress", "NewStrawberryTree", "NewJacaranda", "NewFlameTree", "NewBlackthorn", "NewHawthorn", "NewElder", "NewDogwood", "NewDwarfBirch", "NewSeaBuckthorn", "NewSagebrush", "NewJuniper",
        "NewSpruce", "NewBlueSpruce", "NewStonePine", "NewCedar", "NewLime", "NewHorseChestnut", "NewPlane", "NewMagnolia", "NewGinkgo", "NewEucalyptus", "NewPoplar", "NewApple", "NewCitrus", "NewSilkTree", "NewWattle", "NewRedbud", "NewHydrangea", "NewLilac", "NewCamellia", "NewBroom", "NewHolly", "NewViburnum", "NewCotoneaster",
        "NewCoconut", "NewRoyalPalm", "NewFanPalm", "NewTreeFern", "NewKapok", "NewFig", "NewMango", "NewRainbowGum", "NewTraveller", "NewRubberTree", "NewSoftStem" };      // one look for each bark
    public static PlantModel[] Of(string plant) => Array.FindAll(All, m => m.plant == plant);
    public static PlantModel Find(string name) => Array.Find(All, m => m.name == name);

    static Color C(float r, float g, float b) => new Color(r, g, b, 1f);
    static PlantModel P(string plant, string name, TreeRecipe r) => new PlantModel { plant = plant, name = name, recipe = r };
    static PlantModel Aged(string name, string preset, float age, params uint[] seeds) { var r = TreePresets.Get(preset); r.age = age; return new PlantModel { plant = preset, name = name, recipe = r, seeds = seeds }; }

    // Leaves: width over length; lobes 0 is a smooth narrow blade
    static PlantModel Leaves(this PlantModel m, Color top, Color under, float width, int lobes = 0, float deep = 0f, float through = 0.35f)
    {
        m.leaf = top; m.wears += s =>
        {
            s.leafTop = top; s.leafUnder = under; s.leafAutumn = Color.Lerp(top, C(0.5f, 0.35f, 0.1f), 0.3f); s.yellowingFraction = 0.05f; s.bladeWidthRatio = width; s.translucency = through; s.teethPerSide = 0;
            s.leafShape = lobes > 0 ? ShrubLeafShape.Lobed : ShrubLeafShape.Lanceolate; if (lobes > 0) { s.lobesPerSide = lobes; s.lobeDepth = deep; }
        };
        return m;
    }
    // Sprays of needles (the look's needleCard) in place of leaves; leaf in the recipe is a spray's length
    static PlantModel Needles(this PlantModel m, Color top, Color under, float through = 0.15f)
    {
        m.leaf = top; m.needles = true; m.wears += s => { s.leafTop = top; s.leafUnder = under; s.leafAutumn = Color.Lerp(top, C(0.45f, 0.32f, 0.1f), 0.4f); s.yellowingFraction = 0.03f; s.translucency = through; s.leafShape = ShrubLeafShape.NeedleCard; };
        return m;
    }
    static PlantModel Bark(this PlantModel m, Color old, Color young) { m.wears += s => { s.barkTint = old; s.youngBarkTint = young; }; return m; }

    // Open five-petalled flowers at the ends of the shoots and a way back along them; metres
    static PlantModel Flowers(this PlantModel m, Color petal, Color blush, Color centre, float radius, int perShoot, float along, float often = 1f, int most = 900)
    {
        m.flower = petal; m.wears += s => { s.petalColour = petal; s.petalBlush = blush; s.flowerCentre = centre; };
        m.bears += b => { b.berryClusterChance = often; b.berriesOnTwigs = true; b.berriesPerCluster = new Vector2Int(Mathf.Max(1, perShoot / 2), perShoot); b.clusterLength = along; b.flowerClusterChance = 1f; b.flowerShare = 1f; b.flowerRadius = radius * new Vector2(0.8f, 1.15f); b.berryStalkLength = radius * new Vector2(0.5f, 1.4f) + m.Leaf * new Vector2(0.6f, 1.05f); b.maxFlowers = most; b.maxBerries = 0; };
        return m;
    }
    // Berries; with Flowers before it on the same plant, share of the shoots still in flower
    static PlantModel Berries(this PlantModel m, Color raw, Color half, Color ripe, float radius, int perShoot, float along, float often = 1f, int most = 900, float inFlower = 0f)
    {
        m.fruit = ripe; m.wears += s => { s.berryGreen = raw; s.berryRed = half; s.berryBlack = ripe; };
        m.bears += b => { b.berryClusterChance = often; b.berriesOnTwigs = true; b.berriesPerCluster = new Vector2Int(Mathf.Max(1, perShoot / 2), perShoot); b.clusterLength = along; b.flowerClusterChance = inFlower; b.berryRadius = radius * new Vector2(0.85f, 1.1f); b.berryStalkLength = radius * new Vector2(1f, 2f) + m.Leaf * new Vector2(0.2f, 0.6f); b.ripenessMix = new Vector3(0.08f, 0.25f, 0.67f); b.maxBerries = most; };
        return m;
    }

    // Stems a finger thick need few corners: hundreds of these stand together
    internal static void Slender(ShrubBuildSettings b)
    {
        b.ringSidesByLevel = new[] { 7, 5, 4, 3, 3 }; b.ringSidesLod1 = new[] { 5, 4, 3, 3, 3 }; b.ringSidesLod2 = new[] { 4, 3, 3, 3, 3 }; b.maxRingsPerSegment = 2; b.ringSpacingRadii = 3f; b.ridgeCount = Vector2Int.zero; b.knotScarsPerMetre = 0f; b.prunedKnotChance = 0f;
        b.buttressCount = Vector2Int.zero;
    }

    // Many stems from the ground, leaves all the way down. leaf: metres
    static TreeRecipe Bush(string look, float height, float leaf, float spread, float lift, int branches = 34, int forks = 4, float density = 1f, float wild = 0.25f, int stems = 5) => new TreeRecipe
    {
        look = look, trunk = TreeTrunk.ManyStems, stems = stems, height = height, radius = 0.02f, spread = spread, lift = lift, start = 0.03f, fan = 1f, lowerDrop = 0.25f, forkStart = 0f, stem = 0.88f, bend = 0.6f, leanDegrees = 18f, foliage = 1.3f,
        branches = branches, forks = forks, reach = new[] { 0.9f, 1f, 0.95f, 0.75f, 0.4f }, leafSize = leaf / height, leafDensity = density, gnarl = 0f, wildness = wild,
    };
    static TreeRecipe Tree(string look, float height, float leaf, float spread, float lift, float radius, int branches = 20, int forks = 7, float density = 1f, float wild = 0.2f, float start = 0.2f) => new TreeRecipe
    {
        look = look, height = height, radius = radius, spread = spread, lift = lift, fan = 0.8f, start = start, stem = 0.88f, bend = 0.45f, branches = branches, forks = forks, forkStart = 0.25f,
        reach = new[] { 0.9f, 1f, 0.9f, 0.65f, 0.22f }, leafSize = leaf / height, leafDensity = density, gnarl = 0.1f, wildness = wild,
    };
    // Lumpy balls in place of the leaves far away, and for their shadows (ShrubBlobs). For crowns one cannot see through
    static PlantModel Blobs(this PlantModel m, float size = 0.065f, bool seen = true, float dense = 1f, float open = 1f) { m.bears += b => { b.leafBlobs = true; b.blobSize = size; b.blobsSeen = seen; b.blobDensity = dense; b.blobOpen = open; }; return m; }
    // Only their shadows: small plants, or crowns whose far leaves cost no more than balls
    static PlantModel Shade(this PlantModel m, float dense = 1f, float size = 0.065f) => m.Blobs(size, false, dense);
    static TreeRecipe With(TreeRecipe r, Action<TreeRecipe> f) { f(r); return r; }
    static PlantModel Preset(string plant, string name, string preset, params uint[] seeds) => new PlantModel { plant = plant, name = name, recipe = TreePresets.Get(preset), seeds = seeds };

    static readonly Color kPale = C(0.30f, 0.38f, 0.22f), kYellow = C(0.85f, 0.68f, 0.18f), kGrey = C(0.62f, 0.60f, 0.57f), kBrown = C(0.50f, 0.40f, 0.32f);

    public static readonly PlantModel[] All = Join(Temperate(), Tropical());
    static PlantModel[] Join(PlantModel[] a, PlantModel[] b) { var o = new PlantModel[a.Length + b.Length]; a.CopyTo(o, 0); b.CopyTo(o, a.Length); return o; }

    static PlantModel[] Temperate() => new[]
    {
        // ---- trees that also have older models (PlantLab mixes them evenly)
        Preset("Oak", "New oak", "Oak", 1, 2).Blobs(0.05f, true, 1.5f, 0.35f), Preset("Oak", "Heavy-limbed oak", "Heavy-limbed oak", 1, 2),
        Aged("Olive, young", "Olive", 0.4f, 1, 2).Shade(1.5f, 0.055f), Aged("Olive, grown", "Olive", 1f, 1, 2).Blobs(0.065f, true, 1.2f, 0.4f), Aged("Olive, old", "Olive", 1.5f, 2, 3).Blobs(0.065f, true, 1.2f, 0.35f), Aged("Olive, ancient", "Olive", 2f, 3, 4).Blobs(0.065f, true, 1.2f, 0.35f),

        // ---- cool and mild woods
        Preset("Birch", "Birch", "Birch", 1, 2, 3).Shade(1f, 0.045f), P("Birch", "Birch, golden", With(TreePresets.Get("Birch"), r => r.height = 11f)).Leaves(C(0.60f, 0.42f, 0.05f), C(0.62f, 0.48f, 0.14f), 0.75f, 5, 0.15f).Shade(1.5f, 0.045f),
        P("Aspen", "Aspen", Tree("NewAspen", 14f, 0.10f, 0.24f, 0.62f, 0.016f, 22, 6, 0.9f, 0.15f, 0.28f)).Leaves(C(0.26f, 0.38f, 0.12f), C(0.46f, 0.52f, 0.34f), 0.95f, 6, 0.1f),
        P("Aspen", "Aspen, yellow", Tree("NewAspen", 13f, 0.10f, 0.25f, 0.62f, 0.016f, 22, 6, 0.9f, 0.15f, 0.28f)).Leaves(C(0.70f, 0.50f, 0.04f), C(0.72f, 0.58f, 0.18f), 0.95f, 6, 0.1f),
        P("Rowan", "Rowan", Tree("NewRowan", 7.5f, 0.085f, 0.36f, 0.62f, 0.02f, 20, 6)).Leaves(C(0.17f, 0.29f, 0.09f), kPale, 0.42f).Berries(C(0.6f, 0.55f, 0.15f), C(0.85f, 0.30f, 0.05f), C(0.80f, 0.09f, 0.03f), 0.018f, 14, 0.1f, 1f, 2000).Shade(1.5f, 0.055f),
        P("Beech", "Beech", Tree("NewBeech", 22f, 0.20f, 0.42f, 0.55f, 0.024f, 26, 8, 1.1f, 0.15f, 0.14f)).Leaves(C(0.18f, 0.33f, 0.07f), C(0.30f, 0.42f, 0.16f), 0.62f, 7, 0.08f).Blobs(0.055f),
        P("Beech", "Copper beech", Tree("NewBeech", 20f, 0.20f, 0.44f, 0.52f, 0.025f, 26, 8, 1.1f, 0.15f, 0.12f)).Leaves(C(0.20f, 0.055f, 0.065f), C(0.30f, 0.12f, 0.11f), 0.62f, 7, 0.08f).Blobs(0.055f, true, 1.2f, 0.6f),
        P("Maple", "Maple, red", With(Tree("NewMaple", 5.5f, 0.075f, 0.52f, 0.42f, 0.026f, 20, 7, 1f, 0.45f, 0.14f), r => { r.trunk = TreeTrunk.Forked; r.stems = 3; r.droop = 0.3f; })).Leaves(C(0.50f, 0.055f, 0.035f), C(0.58f, 0.14f, 0.08f), 0.95f, 3, 0.62f, 0.5f),
        P("Maple", "Maple, orange", With(Tree("NewMaple", 6.5f, 0.08f, 0.48f, 0.5f, 0.026f, 20, 7, 1f, 0.35f, 0.16f), r => { r.trunk = TreeTrunk.Forked; r.stems = 2; })).Leaves(C(0.72f, 0.25f, 0.03f), C(0.75f, 0.36f, 0.10f), 0.95f, 3, 0.62f, 0.5f),
        P("Cherry", "Cherry in blossom", Tree("NewCherry", 8f, 0.07f, 0.48f, 0.52f, 0.024f, 22, 7, 1f, 0.25f, 0.2f)).Leaves(C(0.88f, 0.62f, 0.70f), C(0.93f, 0.78f, 0.82f), 0.9f, 1, 0.1f, 0.5f).Flowers(C(0.95f, 0.80f, 0.86f), C(0.92f, 0.60f, 0.72f), C(0.75f, 0.35f, 0.40f), 0.022f, 10, 0.4f, 1f, 2200).Shade(2f, 0.055f),
        P("Cherry", "Cherry, white", Tree("NewCherry", 9f, 0.07f, 0.42f, 0.58f, 0.022f, 22, 7, 1f, 0.2f, 0.2f)).Leaves(C(0.90f, 0.88f, 0.84f), C(0.90f, 0.90f, 0.84f), 0.9f, 1, 0.1f, 0.5f).Flowers(C(0.96f, 0.95f, 0.92f), C(0.95f, 0.88f, 0.90f), kYellow, 0.02f, 10, 0.4f, 1f, 2200).Shade(1.5f, 0.055f),
        Preset("Willow", "Willow", "Willow", 1, 2, 3),
        P("Alder", "Alder", Tree("NewAlder", 13f, 0.11f, 0.27f, 0.42f, 0.02f, 24, 6, 1f, 0.2f, 0.16f)).Leaves(C(0.10f, 0.21f, 0.06f), C(0.24f, 0.34f, 0.15f), 0.85f, 6, 0.12f).Blobs(0.05f, true, 2f, 0.25f),
        P("Larch", "Larch", With(Tree("NewLarch", 19f, 0.23f, 0.24f, 0.05f, 0.014f, 45, 6, 1.9f, 0.12f, 0.05f), r => { r.layout = TreeLayout.Tiers; r.perTier = 5; r.stem = 1f; r.fan = 0f; r.bend = 0.12f; r.droop = 0.3f; r.reach = new[] { 1f, 0.8f, 0.56f, 0.32f, 0.06f }; })).Needles(C(0.36f, 0.42f, 0.10f), C(0.44f, 0.48f, 0.20f), 0.4f),
        P("Larch", "Larch, golden", With(Tree("NewLarch", 17f, 0.23f, 0.24f, 0.05f, 0.014f, 45, 6, 1.9f, 0.12f, 0.05f), r => { r.layout = TreeLayout.Tiers; r.perTier = 5; r.stem = 1f; r.fan = 0f; r.bend = 0.12f; r.droop = 0.3f; r.reach = new[] { 1f, 0.8f, 0.56f, 0.32f, 0.06f }; })).Needles(C(0.72f, 0.44f, 0.05f), C(0.74f, 0.52f, 0.16f), 0.4f),

        // ---- warm and dry
        Preset("Acacia", "Acacia", "Acacia", 1, 2, 3),
        P("Cypress", "Cypress", With(Tree("NewCypress", 14f, 0.13f, 0.05f, 0.06f, 0.013f, 56, 4, 1.6f, 0.03f, 0.08f), r => { r.stem = 1f; r.bend = 0.02f; r.leanDegrees = 1f; r.forkLift = 1.8f; r.arch = 0f; r.fan = 0f; r.forkLength = 0.5f; r.forkStart = 0f; r.irregularity = 0.1f; r.foliage = 1.3f; r.reach = new[] { 0.85f, 1f, 0.9f, 0.55f, 0.05f }; })).Leaves(C(0.08f, 0.15f, 0.07f), C(0.13f, 0.21f, 0.11f), 0.4f, 4, 0.5f, 0.1f).Blobs(0.045f, true, 2f, 0.25f),      // each leaf a flat spray of scales
        P("Almond", "Almond in blossom", Tree("NewAlmond", 5f, 0.055f, 0.46f, 0.55f, 0.03f, 20, 6, 0.8f, 0.4f, 0.2f)).Leaves(C(0.90f, 0.74f, 0.78f), C(0.94f, 0.84f, 0.86f), 0.85f, 1, 0.1f, 0.5f).Flowers(C(0.96f, 0.86f, 0.89f), C(0.90f, 0.55f, 0.68f), C(0.80f, 0.25f, 0.38f), 0.021f, 9, 0.35f, 1f, 1600).Shade(1.5f, 0.055f),
        P("StrawberryTree", "Strawberry tree", With(Tree("NewStrawberryTree", 4.5f, 0.085f, 0.46f, 0.5f, 0.03f, 24, 6, 1f, 0.4f, 0.1f), r => { r.trunk = TreeTrunk.ManyStems; r.stems = 3; })).Leaves(C(0.10f, 0.22f, 0.06f), C(0.26f, 0.36f, 0.16f), 0.38f).Flowers(C(0.94f, 0.92f, 0.82f), C(0.94f, 0.86f, 0.80f), C(0.7f, 0.7f, 0.4f), 0.022f, 8, 0.12f).Berries(C(0.75f, 0.62f, 0.12f), C(0.88f, 0.34f, 0.04f), C(0.76f, 0.05f, 0.03f), 0.024f, 5, 0.12f, 1f, 800, 0.3f).Shade(1f, 0.055f),

        // ---- hot
        P("Jacaranda", "Jacaranda", With(Tree("NewJacaranda", 10f, 0.075f, 0.52f, 0.52f, 0.026f, 20, 7, 1f, 0.3f, 0.28f), r => { r.trunk = TreeTrunk.Forked; r.stems = 3; })).Leaves(C(0.44f, 0.30f, 0.76f), C(0.58f, 0.46f, 0.84f), 0.7f, 1, 0.1f, 0.5f),
        P("FlameTree", "Flame tree", With(TreePresets.Get("Acacia"), r => { r.look = "NewFlameTree"; r.height = 8f; r.spread = 0.74f; r.flatTop = 0.8f; r.leafSize = 0.011f; })).Leaves(C(0.80f, 0.13f, 0.03f), C(0.84f, 0.26f, 0.07f), 0.75f, 1, 0.1f, 0.5f),

        // ---- shrubs with their first looks, some now in flower
        Preset("Oleander", "Oleander, pink", "Oleander", 1, 2).Flowers(C(0.92f, 0.38f, 0.58f), C(0.95f, 0.58f, 0.72f), C(0.92f, 0.66f, 0.55f), 0.038f, 7, 0.10f), Preset("Oleander", "Oleander, white", "Oleander", 3, 4).Flowers(C(0.95f, 0.95f, 0.91f), C(0.95f, 0.90f, 0.88f), kYellow, 0.038f, 7, 0.10f),
        Preset("Rockrose", "Rockrose, white", "Rockrose", 1, 2).Flowers(C(0.96f, 0.95f, 0.91f), C(0.97f, 0.92f, 0.90f), kYellow, 0.032f, 2, 0.05f, 0.8f, 300), Preset("Rockrose", "Rockrose, pink", "Rockrose", 3, 4).Flowers(C(0.86f, 0.38f, 0.62f), C(0.90f, 0.52f, 0.70f), kYellow, 0.032f, 2, 0.05f, 0.8f, 300),
        Preset("Rosemary", "Rosemary", "Rosemary", 1, 2, 3).Flowers(C(0.48f, 0.52f, 0.86f), C(0.62f, 0.62f, 0.90f), C(0.80f, 0.80f, 0.92f), 0.012f, 8, 0.10f, 1f, 1300), Preset("Box", "Box", "Box", 1, 2, 3).Blobs(0.1f, false), Preset("GreyWillow", "Grey willow", "Grey willow", 1, 2, 3).Shade(1f, 0.055f),

        // ---- dry, sunny ground
        P("Lavender", "Lavender", With(Bush("NewRosemary", 0.7f, 0.036f, 0.5f, 0.95f, 40, 4, 1.8f, 0.1f, 6), r => { r.arch = 0.15f; r.forkLift = 1.7f; r.leanDegrees = 26f; })).Leaves(C(0.33f, 0.39f, 0.29f), C(0.44f, 0.48f, 0.40f), 0.24f).Flowers(C(0.42f, 0.27f, 0.76f), C(0.54f, 0.40f, 0.84f), C(0.34f, 0.20f, 0.60f), 0.013f, 14, 0.10f, 1f, 1700),
        P("Sagebrush", "Sagebrush", Bush("NewSagebrush", 1f, 0.026f, 0.55f, 0.6f, 34, 5, 0.8f, 0.5f)).Leaves(C(0.43f, 0.47f, 0.40f), C(0.55f, 0.58f, 0.51f), 0.32f, 0, 0f, 0.15f),
        P("Bougainvillea", "Bougainvillea, magenta", With(Bush("NewOleander", 2.4f, 0.05f, 0.62f, 0.55f, 34, 5, 0.9f, 0.6f), r => r.arch = -0.12f)).Leaves(C(0.76f, 0.07f, 0.38f), C(0.82f, 0.20f, 0.50f), 0.8f, 1, 0.1f, 0.6f).Shade(1.5f), P("Bougainvillea", "Bougainvillea, orange", With(Bush("NewOleander", 2.2f, 0.05f, 0.62f, 0.55f, 34, 5, 0.9f, 0.6f), r => r.arch = -0.12f)).Leaves(C(0.86f, 0.33f, 0.10f), C(0.88f, 0.45f, 0.22f), 0.8f, 1, 0.1f, 0.6f).Shade(1.5f),
        P("Hibiscus", "Hibiscus, red", Bush("NewOleander", 2.2f, 0.09f, 0.42f, 0.62f, 32, 4)).Leaves(C(0.12f, 0.27f, 0.06f), C(0.26f, 0.38f, 0.16f), 0.65f, 5, 0.12f).Flowers(C(0.84f, 0.06f, 0.07f), C(0.88f, 0.16f, 0.16f), C(0.92f, 0.70f, 0.20f), 0.065f, 1, 0.1f, 1f, 170), P("Hibiscus", "Hibiscus, yellow", Bush("NewOleander", 2f, 0.09f, 0.42f, 0.62f, 32, 4)).Leaves(C(0.12f, 0.27f, 0.06f), C(0.26f, 0.38f, 0.16f), 0.65f, 5, 0.12f).Flowers(C(0.95f, 0.76f, 0.16f), C(0.95f, 0.62f, 0.20f), C(0.70f, 0.08f, 0.10f), 0.065f, 1, 0.1f, 1f, 170),

        // ---- hedges, wood edges, coasts
        P("Gorse", "Gorse", Bush("NewRosemary", 1.6f, 0.036f, 0.5f, 0.65f, 38, 5, 1.4f, 0.3f)).Leaves(C(0.12f, 0.22f, 0.07f), C(0.18f, 0.28f, 0.11f), 0.26f).Flowers(C(0.96f, 0.76f, 0.05f), C(0.97f, 0.82f, 0.15f), C(0.85f, 0.55f, 0.05f), 0.019f, 12, 0.14f, 1f, 1900).Shade(),
        P("Gorse", "Gorse in full bloom", Bush("NewRosemary", 1.5f, 0.026f, 0.5f, 0.6f, 38, 5, 0.6f, 0.3f)).Leaves(C(0.78f, 0.58f, 0.03f), C(0.55f, 0.48f, 0.08f), 0.5f).Flowers(C(0.96f, 0.76f, 0.05f), C(0.97f, 0.82f, 0.15f), C(0.85f, 0.55f, 0.05f), 0.019f, 12, 0.14f, 1f, 1900),
        P("Blackthorn", "Blackthorn in blossom", Bush("NewBlackthorn", 2.6f, 0.030f, 0.42f, 0.6f, 34, 5, 0.35f, 0.5f)).Leaves(C(0.88f, 0.88f, 0.83f), C(0.90f, 0.90f, 0.85f), 0.85f, 1, 0.1f, 0.5f).Flowers(C(0.96f, 0.96f, 0.93f), C(0.95f, 0.94f, 0.90f), C(0.82f, 0.76f, 0.40f), 0.014f, 14, 0.3f, 1f, 1900),
        P("Hawthorn", "Hawthorn", Bush("NewHawthorn", 3.6f, 0.045f, 0.4f, 0.6f, 34, 5, 0.7f, 0.45f, 3)).Leaves(C(0.14f, 0.27f, 0.07f), kPale, 0.8f, 3, 0.55f).Berries(C(0.45f, 0.50f, 0.15f), C(0.75f, 0.18f, 0.06f), C(0.60f, 0.03f, 0.04f), 0.013f, 9, 0.12f, 1f, 1500).Shade(),
        P("Hawthorn", "Hawthorn in blossom", Bush("NewHawthorn", 3.6f, 0.045f, 0.4f, 0.6f, 34, 5, 0.7f, 0.45f, 3)).Leaves(C(0.16f, 0.30f, 0.08f), kPale, 0.8f, 3, 0.55f).Flowers(C(0.96f, 0.94f, 0.92f), C(0.95f, 0.78f, 0.82f), C(0.80f, 0.50f, 0.50f), 0.036f, 12, 0.2f, 1f, 1900).Shade(),
        P("DogRose", "Dog rose", With(Bush("NewBox", 1.9f, 0.038f, 0.55f, 0.6f, 30, 4, 0.7f, 0.5f), r => r.arch = -0.1f)).Leaves(C(0.17f, 0.30f, 0.10f), kPale, 0.6f, 6, 0.08f).Flowers(C(0.94f, 0.66f, 0.76f), C(0.90f, 0.48f, 0.62f), C(0.92f, 0.76f, 0.25f), 0.036f, 3, 0.1f, 1f, 340).Berries(C(0.5f, 0.55f, 0.18f), C(0.85f, 0.32f, 0.05f), C(0.76f, 0.08f, 0.03f), 0.009f, 4, 0.2f, 0.8f, 260, 0.6f),
        P("Elder", "Elder", Bush("NewElder", 3.4f, 0.08f, 0.42f, 0.6f, 30, 4, 0.9f, 0.4f, 4)).Leaves(C(0.15f, 0.29f, 0.08f), kPale, 0.45f).Flowers(C(0.95f, 0.94f, 0.84f), C(0.94f, 0.92f, 0.78f), C(0.90f, 0.85f, 0.55f), 0.06f, 4, 0.12f, 1f, 1200).Shade(),
        P("Barberry", "Barberry, purple", Bush("NewBox", 1.4f, 0.026f, 0.45f, 0.62f, 34, 4, 0.8f, 0.35f)).Leaves(C(0.27f, 0.045f, 0.085f), C(0.36f, 0.11f, 0.13f), 0.55f, 1, 0.1f).Flowers(C(0.93f, 0.72f, 0.12f), C(0.92f, 0.50f, 0.15f), C(0.80f, 0.55f, 0.1f), 0.01f, 5, 0.08f, 0.8f, 600),
        P("RedDogwood", "Red dogwood", Bush("NewDogwood", 2.2f, 0.065f, 0.4f, 0.75f, 28, 4, 0.55f, 0.2f, 7)).Leaves(C(0.22f, 0.34f, 0.12f), kPale, 0.55f, 1, 0.05f).Berries(C(0.6f, 0.7f, 0.5f), C(0.85f, 0.88f, 0.86f), C(0.93f, 0.93f, 0.90f), 0.01f, 9, 0.04f, 0.8f, 700),
        P("SeaBuckthorn", "Sea buckthorn", Bush("NewSeaBuckthorn", 2.7f, 0.065f, 0.4f, 0.65f, 34, 5, 1.5f, 0.5f, 4)).Leaves(C(0.33f, 0.39f, 0.30f), C(0.55f, 0.58f, 0.50f), 0.22f).Berries(C(0.70f, 0.55f, 0.12f), C(0.92f, 0.52f, 0.05f), C(0.93f, 0.38f, 0.02f), 0.012f, 14, 0.2f, 1f, 1900).Shade(),
        P("Rhododendron", "Rhododendron, pink", Bush("NewOleander", 2.6f, 0.10f, 0.48f, 0.55f, 32, 4, 1f, 0.3f)).Leaves(C(0.09f, 0.20f, 0.06f), C(0.26f, 0.32f, 0.17f), 0.4f).Flowers(C(0.86f, 0.34f, 0.62f), C(0.92f, 0.56f, 0.76f), C(0.80f, 0.40f, 0.55f), 0.04f, 10, 0.04f, 1f, 1300), P("Rhododendron", "Rhododendron, violet", Bush("NewOleander", 2.8f, 0.10f, 0.48f, 0.55f, 32, 4, 1f, 0.3f)).Leaves(C(0.09f, 0.20f, 0.06f), C(0.26f, 0.32f, 0.17f), 0.4f).Flowers(C(0.56f, 0.30f, 0.76f), C(0.70f, 0.48f, 0.86f), C(0.65f, 0.45f, 0.60f), 0.04f, 10, 0.04f, 1f, 1300),

        // ---- heath, bog and mountain
        P("Heather", "Heather, purple", With(Bush("NewRosemary", 0.5f, 0.022f, 0.6f, 0.5f, 42, 3, 2.4f, 0.2f, 7), r => r.leanDegrees = 28f)).Leaves(C(0.56f, 0.25f, 0.50f), C(0.44f, 0.30f, 0.34f), 0.35f), P("Heather", "Heather, rose", With(Bush("NewRosemary", 0.45f, 0.022f, 0.65f, 0.45f, 42, 3, 2.4f, 0.2f, 7), r => r.leanDegrees = 30f)).Leaves(C(0.70f, 0.38f, 0.52f), C(0.42f, 0.36f, 0.28f), 0.35f),
        P("Juniper", "Juniper", With(Bush("NewJuniper", 2.3f, 0.09f, 0.2f, 0.98f, 40, 5, 1.8f, 0.2f, 4), r => { r.leanDegrees = 5f; r.forkLift = 1.6f; r.arch = 0.15f; })).Needles(C(0.17f, 0.27f, 0.21f), C(0.32f, 0.42f, 0.38f), 0.12f).Berries(C(0.35f, 0.45f, 0.35f), C(0.25f, 0.30f, 0.45f), C(0.11f, 0.13f, 0.27f), 0.008f, 5, 0.1f, 0.7f, 500),
        P("DwarfBirch", "Dwarf birch, red", Bush("NewDwarfBirch", 0.8f, 0.02f, 0.6f, 0.55f, 32, 4, 0.7f, 0.4f)).Leaves(C(0.62f, 0.15f, 0.04f), C(0.62f, 0.26f, 0.10f), 0.95f, 5, 0.15f, 0.5f), P("DwarfBirch", "Dwarf birch, golden", Bush("NewDwarfBirch", 0.75f, 0.02f, 0.6f, 0.55f, 32, 4, 0.7f, 0.4f)).Leaves(C(0.66f, 0.40f, 0.05f), C(0.62f, 0.45f, 0.15f), 0.95f, 5, 0.15f, 0.5f),
        P("Blueberry", "Blueberry", With(Bush("NewBox", 0.42f, 0.02f, 0.6f, 0.5f, 40, 3, 0.8f, 0.25f, 7), r => r.leanDegrees = 26f)).Leaves(C(0.22f, 0.33f, 0.09f), C(0.32f, 0.42f, 0.20f), 0.6f, 1, 0.05f).Bark(C(0.45f, 0.42f, 0.25f), C(0.35f, 0.42f, 0.14f)).Berries(C(0.45f, 0.55f, 0.25f), C(0.48f, 0.22f, 0.38f), C(0.13f, 0.16f, 0.36f), 0.007f, 2, 0.05f, 0.8f, 220),

        // ---- more trees: conifers
        P("Spruce", "Spruce", With(Tree("NewSpruce", 22f, 0.24f, 0.29f, 0.02f, 0.014f, 50, 6, 1.9f, 0.1f, 0.03f), r => { r.layout = TreeLayout.Tiers; r.perTier = 5; r.irregularity = 0.2f; r.stem = 1f; r.fan = 0f; r.bend = 0.08f; r.droop = 0.45f; r.foliage = 0.7f; r.reach = new[] { 0.8f, 0.8f, 0.54f, 0.27f, 0.02f }; })).Needles(C(0.07f, 0.16f, 0.07f), C(0.12f, 0.22f, 0.11f)),
        P("Spruce", "Blue spruce", With(Tree("NewBlueSpruce", 13f, 0.19f, 0.33f, 0.05f, 0.016f, 46, 6, 1.9f, 0.08f, 0.03f), r => { r.layout = TreeLayout.Tiers; r.perTier = 5; r.irregularity = 0.2f; r.stem = 1f; r.fan = 0f; r.bend = 0.06f; r.droop = 0.15f; r.foliage = 0.7f; r.reach = new[] { 0.8f, 0.8f, 0.54f, 0.27f, 0.02f }; })).Needles(C(0.24f, 0.36f, 0.40f), C(0.38f, 0.48f, 0.52f)),
        P("StonePine", "Stone pine", With(Tree("NewStonePine", 13f, 0.21f, 0.5f, 0.36f, 0.03f, 18, 8, 1.7f, 0.3f, 0.55f), r => { r.flatTop = 0.5f; r.stem = 1f; r.bend = 0.4f; r.foliage = 1.3f; r.reach = new[] { 1f, 1f, 0.9f, 0.7f, 0.4f }; })).Needles(C(0.13f, 0.25f, 0.09f), C(0.20f, 0.32f, 0.14f)),
        P("Cedar", "Cedar of Lebanon", With(Tree("NewCedar", 18f, 0.23f, 0.5f, 0.1f, 0.026f, 30, 8, 2.4f, 0.3f, 0.12f), r => { r.twigs = TreeTwigs.Plates; r.stem = 0.96f; r.reach = new[] { 1f, 0.97f, 0.84f, 0.6f, 0.3f }; })).Needles(C(0.14f, 0.25f, 0.17f), C(0.24f, 0.36f, 0.28f)),
        // broad-leaved
        P("Lime", "Lime", Tree("NewLime", 20f, 0.12f, 0.33f, 0.6f, 0.02f, 32, 8, 1f, 0.2f, 0.16f)).Leaves(C(0.23f, 0.38f, 0.08f), C(0.38f, 0.48f, 0.22f), 0.9f, 6, 0.07f, 0.45f).Blobs(0.055f, true, 1.5f, 0.5f),
        P("HorseChestnut", "Horse chestnut", Tree("NewHorseChestnut", 17f, 0.19f, 0.44f, 0.52f, 0.025f, 28, 7, 1f, 0.2f, 0.17f)).Leaves(C(0.14f, 0.28f, 0.06f), C(0.28f, 0.40f, 0.16f), 0.62f, 5, 0.1f).Flowers(C(0.96f, 0.92f, 0.86f), C(0.95f, 0.78f, 0.74f), C(0.92f, 0.62f, 0.30f), 0.05f, 16, 0.3f, 1f, 1900).Blobs(0.055f, true, 2f, 0.25f),
        P("Plane", "Plane", Tree("NewPlane", 21f, 0.18f, 0.48f, 0.56f, 0.027f, 26, 8, 1f, 0.3f, 0.22f)).Leaves(C(0.26f, 0.39f, 0.10f), C(0.42f, 0.50f, 0.25f), 0.95f, 2, 0.5f, 0.4f).Blobs(0.055f, true, 2.5f, 0.35f),
        P("Magnolia", "Magnolia in blossom", Tree("NewMagnolia", 6f, 0.11f, 0.5f, 0.55f, 0.03f, 22, 6, 0.6f, 0.4f, 0.14f)).Leaves(C(0.90f, 0.62f, 0.74f), C(0.96f, 0.86f, 0.90f), 0.52f, 0, 0f, 0.5f).Flowers(C(0.95f, 0.80f, 0.87f), C(0.84f, 0.40f, 0.62f), C(0.80f, 0.62f, 0.40f), 0.085f, 1, 0.1f, 1f, 420),
        P("Ginkgo", "Ginkgo, golden", Tree("NewGinkgo", 15f, 0.09f, 0.28f, 0.56f, 0.024f, 28, 6, 1.1f, 0.25f, 0.14f)).Leaves(C(0.80f, 0.60f, 0.05f), C(0.82f, 0.68f, 0.18f), 1.1f, 1, 0.35f, 0.5f),
        P("Eucalyptus", "Eucalyptus", With(Tree("NewEucalyptus", 22f, 0.19f, 0.4f, 0.72f, 0.026f, 20, 8, 2.2f, 0.4f, 0.36f), r => { r.droop = 0.4f; r.foliage = 0.9f; })).Leaves(C(0.27f, 0.36f, 0.25f), C(0.36f, 0.44f, 0.34f), 0.26f),
        P("Poplar", "Lombardy poplar", With(Tree("NewPoplar", 22f, 0.13f, 0.07f, 0.16f, 0.016f, 56, 5, 1.1f, 0.05f, 0.05f), r => { r.stem = 1f; r.bend = 0.05f; r.leanDegrees = 1f; r.forkLift = 1.8f; r.arch = 0f; r.fan = 0f; r.forkLength = 0.6f; r.forkStart = 0f; r.irregularity = 0.2f; r.reach = new[] { 0.7f, 1f, 1f, 0.75f, 0.15f }; })).Leaves(C(0.22f, 0.37f, 0.09f), C(0.38f, 0.48f, 0.24f), 0.95f, 5, 0.06f, 0.45f).Blobs(0.035f, true, 2.5f, 0.3f),
        // with fruit
        P("Apple", "Apple tree", Tree("NewApple", 5f, 0.075f, 0.52f, 0.45f, 0.026f, 26, 7, 1f, 0.45f, 0.24f)).Leaves(C(0.20f, 0.34f, 0.09f), C(0.38f, 0.46f, 0.26f), 0.6f, 6, 0.06f).Berries(C(0.52f, 0.62f, 0.14f), C(0.80f, 0.42f, 0.12f), C(0.70f, 0.05f, 0.04f), 0.04f, 1, 0.08f, 0.6f, 260).Shade(1.5f, 0.055f),
        P("Orange", "Orange tree", Tree("NewCitrus", 4f, 0.085f, 0.4f, 0.55f, 0.03f, 28, 7, 1.3f, 0.15f, 0.22f)).Leaves(C(0.08f, 0.22f, 0.05f), C(0.22f, 0.34f, 0.12f), 0.48f).Berries(C(0.35f, 0.48f, 0.08f), C(0.92f, 0.55f, 0.06f), C(0.95f, 0.36f, 0.02f), 0.042f, 1, 0.08f, 0.6f, 240),
        P("Lemon", "Lemon tree", Tree("NewCitrus", 3.5f, 0.09f, 0.44f, 0.58f, 0.028f, 26, 7, 1.1f, 0.3f, 0.2f)).Leaves(C(0.14f, 0.29f, 0.06f), C(0.28f, 0.40f, 0.15f), 0.5f).Berries(C(0.40f, 0.55f, 0.10f), C(0.88f, 0.80f, 0.12f), C(0.95f, 0.80f, 0.06f), 0.036f, 1, 0.08f, 0.6f, 240).Shade(1.5f),
        // warm lands in flower
        P("SilkTree", "Silk tree", With(TreePresets.Get("Acacia"), r => { r.look = "NewSilkTree"; r.height = 7f; r.spread = 0.7f; r.flatTop = 0.7f; r.leafSize = 0.013f; r.leafDensity = 1.3f; })).Leaves(C(0.18f, 0.34f, 0.08f), C(0.32f, 0.44f, 0.18f), 0.4f).Flowers(C(0.95f, 0.52f, 0.66f), C(0.96f, 0.76f, 0.82f), C(0.95f, 0.88f, 0.80f), 0.036f, 6, 0.1f, 1f, 1500),
        P("Wattle", "Golden wattle", Tree("NewWattle", 6f, 0.06f, 0.42f, 0.55f, 0.022f, 28, 7, 1.3f, 0.35f, 0.14f)).Leaves(C(0.30f, 0.40f, 0.26f), C(0.42f, 0.50f, 0.38f), 0.3f).Flowers(C(0.96f, 0.74f, 0.05f), C(0.97f, 0.82f, 0.14f), C(0.92f, 0.62f, 0.05f), 0.034f, 16, 0.2f, 1f, 1900),
        P("Redbud", "Redbud in blossom", Tree("NewRedbud", 6f, 0.055f, 0.48f, 0.6f, 0.026f, 26, 7, 0.8f, 0.4f, 0.15f)).Leaves(C(0.78f, 0.26f, 0.54f), C(0.86f, 0.46f, 0.68f), 0.9f, 1, 0.1f, 0.5f).Shade(1.5f, 0.055f),

        // ---- more shrubs: gardens and wood edges
        P("Hydrangea", "Hydrangea, blue", Bush("NewHydrangea", 1.4f, 0.12f, 0.45f, 0.62f, 30, 3, 1.1f, 0.2f)).Leaves(C(0.16f, 0.31f, 0.08f), C(0.32f, 0.42f, 0.18f), 0.66f, 7, 0.06f).Flowers(C(0.40f, 0.52f, 0.90f), C(0.58f, 0.58f, 0.92f), C(0.80f, 0.84f, 0.94f), 0.028f, 24, 0.03f, 0.8f, 1900), P("Hydrangea", "Hydrangea, pink", Bush("NewHydrangea", 1.3f, 0.12f, 0.45f, 0.62f, 30, 3, 1.1f, 0.2f)).Leaves(C(0.18f, 0.33f, 0.08f), C(0.32f, 0.42f, 0.18f), 0.66f, 7, 0.06f).Flowers(C(0.92f, 0.48f, 0.66f), C(0.94f, 0.68f, 0.78f), C(0.95f, 0.88f, 0.82f), 0.028f, 24, 0.03f, 0.8f, 1900),
        P("Lilac", "Lilac, violet", Bush("NewLilac", 3.4f, 0.085f, 0.36f, 0.7f, 30, 4, 0.9f, 0.3f, 5)).Leaves(C(0.18f, 0.33f, 0.09f), kPale, 0.75f, 1, 0.04f).Flowers(C(0.62f, 0.42f, 0.82f), C(0.76f, 0.60f, 0.90f), C(0.48f, 0.28f, 0.66f), 0.03f, 26, 0.14f, 1f, 2400).Shade(1.5f), P("Lilac", "Lilac, white", Bush("NewLilac", 3.1f, 0.085f, 0.36f, 0.7f, 30, 4, 0.9f, 0.3f, 5)).Leaves(C(0.20f, 0.35f, 0.10f), kPale, 0.75f, 1, 0.04f).Flowers(C(0.96f, 0.95f, 0.93f), C(0.95f, 0.94f, 0.86f), C(0.90f, 0.86f, 0.62f), 0.03f, 26, 0.14f, 1f, 2400).Shade(1.5f),
        P("Forsythia", "Forsythia", With(Bush("NewBlackthorn", 2.3f, 0.034f, 0.5f, 0.75f, 34, 4, 0.9f, 0.35f, 7), r => r.arch = -0.1f)).Leaves(C(0.95f, 0.74f, 0.05f), C(0.96f, 0.82f, 0.18f), 0.5f, 0, 0f, 0.5f).Shade(),
        P("Camellia", "Camellia, red", Bush("NewCamellia", 2.6f, 0.085f, 0.34f, 0.65f, 34, 4, 1.2f, 0.15f, 3)).Leaves(C(0.06f, 0.18f, 0.05f), C(0.22f, 0.33f, 0.12f), 0.52f, 7, 0.04f, 0.15f).Flowers(C(0.80f, 0.05f, 0.10f), C(0.88f, 0.16f, 0.20f), C(0.95f, 0.76f, 0.22f), 0.05f, 1, 0.08f, 1f, 260).Shade(1.5f), P("Camellia", "Camellia, white", Bush("NewCamellia", 2.4f, 0.085f, 0.34f, 0.65f, 34, 4, 1.2f, 0.15f, 3)).Leaves(C(0.07f, 0.19f, 0.05f), C(0.22f, 0.33f, 0.12f), 0.52f, 7, 0.04f, 0.15f).Flowers(C(0.96f, 0.94f, 0.91f), C(0.96f, 0.86f, 0.87f), C(0.95f, 0.78f, 0.25f), 0.05f, 1, 0.08f, 1f, 260).Shade(1.5f),
        P("Holly", "Holly", Bush("NewHolly", 3.6f, 0.075f, 0.27f, 0.45f, 40, 4, 1.3f, 0.2f, 2)).Leaves(C(0.05f, 0.16f, 0.05f), C(0.20f, 0.31f, 0.12f), 0.55f, 4, 0.35f, 0.1f).Berries(C(0.40f, 0.50f, 0.12f), C(0.85f, 0.25f, 0.05f), C(0.78f, 0.02f, 0.03f), 0.014f, 9, 0.05f, 0.9f, 1500).Shade(1.5f),
        P("GuelderRose", "Guelder rose", Bush("NewViburnum", 3f, 0.08f, 0.42f, 0.62f, 30, 4, 0.9f, 0.35f, 5)).Leaves(C(0.20f, 0.35f, 0.09f), kPale, 0.95f, 2, 0.45f).Flowers(C(0.95f, 0.96f, 0.92f), C(0.88f, 0.94f, 0.76f), C(0.86f, 0.90f, 0.68f), 0.032f, 22, 0.03f, 0.8f, 1900),
        P("Azalea", "Azalea, orange", Bush("NewHydrangea", 1.4f, 0.04f, 0.46f, 0.55f, 36, 4, 0.7f, 0.3f)).Leaves(C(0.24f, 0.38f, 0.10f), kPale, 0.45f).Flowers(C(0.95f, 0.44f, 0.10f), C(0.97f, 0.62f, 0.20f), C(0.90f, 0.34f, 0.12f), 0.034f, 9, 0.05f, 1f, 1500), P("Azalea", "Azalea, magenta", Bush("NewHydrangea", 1.1f, 0.036f, 0.52f, 0.5f, 38, 4, 0.9f, 0.2f)).Leaves(C(0.13f, 0.26f, 0.07f), kPale, 0.45f).Flowers(C(0.86f, 0.14f, 0.54f), C(0.92f, 0.34f, 0.66f), C(0.80f, 0.22f, 0.50f), 0.034f, 9, 0.05f, 1f, 1700),
        P("ButterflyBush", "Butterfly bush", With(Bush("NewRosemary", 2.7f, 0.13f, 0.45f, 0.78f, 30, 4, 1.2f, 0.35f, 6), r => r.arch = -0.12f)).Leaves(C(0.27f, 0.38f, 0.22f), C(0.50f, 0.56f, 0.46f), 0.3f).Flowers(C(0.50f, 0.24f, 0.74f), C(0.64f, 0.38f, 0.82f), C(0.92f, 0.52f, 0.14f), 0.022f, 30, 0.24f, 1f, 2400),
        // dry and open ground
        P("Broom", "Broom", Bush("NewBroom", 1.8f, 0.036f, 0.36f, 0.95f, 44, 5, 0.9f, 0.2f, 7)).Leaves(C(0.18f, 0.32f, 0.08f), C(0.28f, 0.40f, 0.14f), 0.24f).Flowers(C(0.96f, 0.78f, 0.06f), C(0.97f, 0.84f, 0.18f), C(0.90f, 0.60f, 0.05f), 0.02f, 12, 0.22f, 1f, 1900),
        P("Tamarisk", "Tamarisk", With(Bush("NewRockrose", 3.2f, 0.065f, 0.44f, 0.72f, 34, 5, 1.7f, 0.45f, 4), r => r.arch = -0.1f)).Leaves(C(0.84f, 0.50f, 0.62f), C(0.62f, 0.60f, 0.48f), 0.3f, 0, 0f, 0.45f).Shade(),
        P("Myrtle", "Myrtle", Bush("NewOleander", 1.9f, 0.036f, 0.36f, 0.6f, 38, 4, 1.4f, 0.15f)).Leaves(C(0.08f, 0.21f, 0.06f), C(0.24f, 0.34f, 0.14f), 0.48f, 0, 0f, 0.15f).Flowers(C(0.96f, 0.95f, 0.91f), C(0.95f, 0.92f, 0.88f), C(0.94f, 0.88f, 0.62f), 0.016f, 3, 0.1f, 0.9f, 900).Shade(),
        P("Cotoneaster", "Cotoneaster", With(Bush("NewCotoneaster", 0.7f, 0.022f, 0.75f, 0.55f, 40, 4, 2f, 0.25f, 6), r => r.leanDegrees = 27f)).Leaves(C(0.10f, 0.22f, 0.06f), kPale, 0.62f, 0, 0f, 0.15f).Berries(C(0.45f, 0.50f, 0.15f), C(0.85f, 0.25f, 0.06f), C(0.80f, 0.04f, 0.03f), 0.007f, 9, 0.12f, 1f, 1900),
    };
}
