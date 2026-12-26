using System;
using UnityEngine;

// The plants of the hot lands. Those of few, large leaves are FrondRecipes (metres), the woody ones recipes like the others.
public static partial class PlantBook
{
    static PlantModel F(string plant, string name, string look, FrondRecipe f)
    {
        float h = Mathf.Max(0.2f, f.Height);
        return new PlantModel { plant = plant, name = name, fronds = f, recipe = new TreeRecipe { look = look, height = h, leafSize = 0.02f / h, trunk = f.stems > 1 ? TreeTrunk.ManyStems : default } };
    }
    // After Leaves. curl: radians from base to tip; cuts: Split how deep, Paddle how many tears, Fan how free the leaflets
    static PlantModel Big(this PlantModel m, ShrubLeafOutline outline, float curl, float cuts = 0f, float veins = 4f, float gloss = -1f)
    {
        float stalk = outline is ShrubLeafOutline.Heart or ShrubLeafOutline.Split ? 0.26f : 0.02f;
        m.wears += s => { s.leafOutline = outline; s.leafCurl = curl; s.leafCuts = cuts; s.leafVeins = veins; s.leafShape = ShrubLeafShape.Lobed; if (outline == ShrubLeafOutline.Fan) s.lobesPerSide = 9; s.yellowingFraction = 0.02f; s.damageFraction = 0.02f; };
        m.bears += b => b.placedStalk = stalk;
        return m;
    }
    static PlantModel Curl(this PlantModel m, float curl) { m.wears += s => { s.leafCurl = curl; s.yellowingFraction = 0.02f; s.damageFraction = 0.02f; }; return m; }
    // The stalks and soft stems: green, or whatever young wood is here. Of a plant without a stem the stalks are its oldest wood
    static PlantModel Stalks(this PlantModel m, Color c, bool stemToo = false) { m.wears += s => { s.youngBarkTint = c; if (stemToo || m.fronds is { height: <= 0f }) s.barkTint = c; }; return m; }

    static PlantModel[] Tropical()
    {
        Color deep = C(0.07f, 0.20f, 0.045f), deepUnder = C(0.20f, 0.33f, 0.12f), fresh = C(0.16f, 0.34f, 0.06f), freshUnder = C(0.32f, 0.46f, 0.15f), palm = C(0.13f, 0.27f, 0.06f), palmUnder = C(0.26f, 0.38f, 0.15f);
        Color stalk = C(0.20f, 0.34f, 0.09f), straw = C(0.52f, 0.46f, 0.18f), yellow = C(0.86f, 0.64f, 0.08f), white = C(0.93f, 0.92f, 0.88f), red = C(0.72f, 0.05f, 0.04f), nut = C(0.42f, 0.30f, 0.12f);
        const ShrubLeafOutline heart = ShrubLeafOutline.Heart, split = ShrubLeafOutline.Split, paddle = ShrubLeafOutline.Paddle, fan = ShrubLeafOutline.Fan;
        return new[]
        {
            // ---- palms and tree ferns
            F("CoconutPalm", "Coconut palm", "NewCoconut", new FrondRecipe { height = 9.5f, radius = 0.13f, foot = 1.9f, lean = 17f, rights = 0.6f, kink = 2.5f, joints = 14, leaves = 26, young = 6f, old = 118f, stalk = 0.9f, thick = 0.028f, rachis = 3.3f, ribs = 9, pairs = 5, leaflet = 0.78f, angle = 52f, lift = -0.3f, sag = 48f, blooms = 5, bloom = 0.55f, bloomAt = 80f, bloomSag = 30f })
                .Leaves(palm, palmUnder, 0.095f).Berries(C(0.30f, 0.42f, 0.10f), C(0.45f, 0.45f, 0.12f), nut, 0.11f, 5, 0.25f).Curl(0.7f).Stalks(straw),
            F("RoyalPalm", "Royal palm", "NewRoyalPalm", new FrondRecipe { height = 11f, radius = 0.21f, foot = 1.3f, lean = 1.5f, kink = 0.6f, joints = 12, shaft = 1.6f, leaves = 19, young = 5f, old = 108f, stalk = 0.5f, thick = 0.03f, rachis = 3.7f, ribs = 9, pairs = 6, leaflet = 0.7f, angle = 58f, lift = 0.1f, sag = 45f })
                .Leaves(palm, palmUnder, 0.09f).Curl(0.9f).Stalks(C(0.24f, 0.40f, 0.12f)),
            F("FanPalm", "Fan palm", "NewFanPalm", new FrondRecipe { height = 4.2f, radius = 0.12f, foot = 1.15f, lean = 4f, rights = 0.5f, joints = 8, leaves = 30, young = 6f, old = 128f, stalk = 0.75f, thick = 0.012f, blade = 1.05f, face = 30f, sag = 18f })
                .Leaves(palm, palmUnder, 1f, 9).Big(fan, 0.55f, 0.65f).Stalks(stalk),
            F("ArecaPalm", "Golden cane palm", "NewSoftStem", new FrondRecipe { stems = 9, clump = 0.45f, height = 1.9f, radius = 0.03f, foot = 1.2f, lean = 14f, rights = 0.7f, joints = 6, leaves = 7, young = 8f, old = 62f, stalk = 0.45f, thick = 0.011f, rachis = 1.25f, ribs = 8, pairs = 4, leaflet = 0.4f, angle = 55f, lift = 0.35f, sag = 55f })
                .Leaves(fresh, freshUnder, 0.085f).Curl(0.5f).Stalks(straw, true),
            F("TreeFern", "Tree fern", "NewTreeFern", new FrondRecipe { height = 3.4f, radius = 0.12f, foot = 1.5f, lean = 6f, rights = 0.6f, joints = 8, leaves = 19, young = 14f, old = 92f, stalk = 0.25f, thick = 0.016f, rachis = 2.1f, ribs = 11, pairs = 4, leaflet = 0.5f, angle = 74f, lift = -0.05f, sag = 50f, outline = new[] { 0.45f, 0.95f, 1f, 0.8f, 0.5f, 0.2f } })
                .Leaves(fresh, freshUnder, 0.27f, 12, 0.75f, 0.45f).Curl(0.45f).Stalks(C(0.24f, 0.20f, 0.09f)),
            F("Papaya", "Papaya", "NewSoftStem", new FrondRecipe { height = 3f, radius = 0.075f, foot = 1.4f, lean = 3f, joints = 8, leaves = 18, young = 8f, old = 100f, stalk = 0.8f, thick = 0.012f, blade = 0.62f, face = 38f, sag = 14f, blooms = 5, bloom = 0.16f, bloomAt = 100f, bloomSag = 20f })
                .Leaves(C(0.12f, 0.27f, 0.06f), freshUnder, 1f, 3).Berries(C(0.20f, 0.34f, 0.08f), C(0.50f, 0.42f, 0.08f), C(0.78f, 0.42f, 0.05f), 0.075f, 3, 0.12f).Big(fan, 0.35f, 0.75f).Stalks(stalk),

            // ---- the giants with paddles
            F("Banana", "Banana", "NewSoftStem", new FrondRecipe { stems = 3, clump = 0.5f, height = 2.3f, radius = 0.11f, foot = 1.25f, lean = 6f, rights = 0.4f, kink = 1f, joints = 5, leaves = 9, young = 4f, old = 66f, stalk = 0.45f, thick = 0.03f, blade = 2.1f, face = 14f, sag = 14f })
                .Leaves(C(0.17f, 0.36f, 0.06f), freshUnder, 0.29f, 1, 0f, 0.6f).Big(paddle, 1.35f, 0.4f, 2.5f).Stalks(C(0.30f, 0.42f, 0.14f), true),
            F("Banana", "Banana, red", "NewSoftStem", new FrondRecipe { stems = 1, height = 1.5f, radius = 0.12f, foot = 1.35f, lean = 2f, kink = 1f, joints = 4, leaves = 11, young = 5f, old = 62f, stalk = 0.3f, thick = 0.032f, blade = 2f, face = 12f, sag = 12f })
                .Leaves(C(0.17f, 0.085f, 0.04f), C(0.34f, 0.055f, 0.06f), 0.3f, 1, 0f, 0.6f).Big(paddle, 1.2f, 0.22f, 2.5f).Stalks(C(0.36f, 0.09f, 0.08f), true),
            F("TravellersTree", "Traveller's tree", "NewTraveller", new FrondRecipe { height = 2.8f, radius = 0.15f, foot = 1.2f, lean = 1.5f, joints = 7, leaves = 19, turn = 180f, young = 2f, old = 82f, stalk = 1.9f, thick = 0.035f, bends = 3, blade = 1.75f, face = 10f, sag = 8f, vary = 0.08f })
                .Leaves(C(0.13f, 0.30f, 0.06f), freshUnder, 0.32f, 1, 0f, 0.5f).Big(paddle, 0.75f, 0.45f, 2.5f).Stalks(C(0.36f, 0.46f, 0.18f)),
            F("BirdOfParadise", "Bird of paradise", "NewSoftStem", new FrondRecipe { stems = 4, clump = 0.3f, leaves = 7, turn = 180f, young = 5f, old = 42f, stalk = 0.85f, thick = 0.011f, blade = 0.52f, face = 10f, sag = 10f, blooms = 1, bloom = 1.1f, bloomAt = 12f, bloomSag = 8f })
                .Leaves(C(0.10f, 0.24f, 0.09f), C(0.24f, 0.36f, 0.20f), 0.42f, 1).Flowers(C(0.92f, 0.38f, 0.02f), C(0.95f, 0.55f, 0.05f), C(0.10f, 0.10f, 0.55f), 0.085f, 2, 0.06f).Big(paddle, 0.35f, 0.05f, 2f).Stalks(stalk),
            F("Heliconia", "Heliconia", "NewSoftStem", new FrondRecipe { stems = 9, clump = 0.45f, height = 1.2f, radius = 0.018f, lean = 9f, rights = 0.4f, joints = 7, along = 0.3f, turn = 180f, young = 14f, old = 48f, stalk = 0.22f, thick = 0.01f, blade = 0.82f, face = 22f, sag = 10f, blooms = 1, bloom = 0.5f, bloomAt = 8f, bloomSag = 14f })
                .Leaves(C(0.13f, 0.32f, 0.06f), freshUnder, 0.3f, 1, 0f, 0.5f).Flowers(red, C(0.90f, 0.30f, 0.03f), yellow, 0.055f, 9, 0.38f).Big(paddle, 0.8f, 0.12f, 2f).Stalks(stalk, true),

            // ---- gingers, canes, bamboo
            F("RedGinger", "Red ginger", "NewSoftStem", new FrondRecipe { stems = 13, clump = 0.45f, height = 1.5f, radius = 0.012f, lean = 13f, rights = 0.3f, joints = 13, along = 0.15f, turn = 180f, young = 28f, old = 66f, stalk = 0.03f, thick = 0.006f, bends = 1, blade = 0.42f, face = 12f, sag = 4f, blooms = 1, bloom = 0.14f, bloomAt = 4f, bloomSag = 4f })
                .Leaves(deep, deepUnder, 0.22f).Flowers(red, C(0.85f, 0.14f, 0.10f), C(0.9f, 0.7f, 0.6f), 0.038f, 12, 0.17f).Curl(0.7f).Stalks(stalk, true),
            F("Bamboo", "Bamboo", "NewSoftStem", new FrondRecipe { stems = 24, clump = 0.75f, height = 7f, radius = 0.032f, foot = 1.1f, lean = 9f, rights = 0f, kink = 2.2f, joints = 20, along = 0.28f, turn = 137.5f, young = 30f, old = 74f, stalk = 0.3f, thick = 0.005f, bends = 2, rachis = 0.75f, ribs = 4, pairs = 2, leaflet = 0.2f, angle = 42f, lift = -0.1f, sag = 45f })
                .Leaves(C(0.20f, 0.33f, 0.07f), C(0.32f, 0.43f, 0.17f), 0.15f).Curl(0.4f).Stalks(C(0.34f, 0.42f, 0.10f), true),
            F("TiPlant", "Ti plant, red", "NewSoftStem", new FrondRecipe { stems = 4, clump = 0.2f, height = 0.95f, radius = 0.014f, lean = 12f, rights = 0.7f, joints = 5, leaves = 22, young = 6f, old = 88f, stalk = 0.1f, thick = 0.006f, bends = 1, blade = 0.45f, face = 8f, sag = 6f })
                .Leaves(C(0.36f, 0.03f, 0.09f), C(0.46f, 0.06f, 0.16f), 0.24f, 0, 0f, 0.6f).Curl(0.9f).Stalks(C(0.38f, 0.12f, 0.12f)),

            // ---- monsteras and their kin
            F("Monstera", "Monstera", "NewSoftStem", new FrondRecipe { stems = 3, clump = 0.22f, height = 0.75f, radius = 0.022f, lean = 36f, rights = 0.5f, kink = 9f, joints = 9, along = 0.25f, young = 14f, old = 46f, stalk = 0.68f, thick = 0.01f, blade = 0.6f, face = 62f, sag = 14f, vary = 0.22f })
                .Leaves(deep, deepUnder, 0.98f, 1).Big(split, 0.4f, 0.62f, 3f).Stalks(stalk, true),
            F("Monstera", "Monstera, giant", "NewSoftStem", new FrondRecipe { stems = 4, clump = 0.35f, height = 1.6f, radius = 0.032f, lean = 24f, rights = 0.5f, kink = 9f, joints = 11, along = 0.25f, young = 12f, old = 52f, stalk = 0.95f, thick = 0.014f, blade = 0.86f, face = 58f, sag = 16f, vary = 0.2f, blooms = 1, bloom = 0.3f, bloomAt = 25f })
                .Leaves(C(0.08f, 0.23f, 0.045f), deepUnder, 0.95f, 1).Flowers(white, C(0.90f, 0.88f, 0.70f), yellow, 0.09f, 1, 0.02f).Big(split, 0.45f, 0.72f, 3f).Stalks(stalk, true),
            F("Philodendron", "Tree philodendron", "NewSoftStem", new FrondRecipe { height = 0.7f, radius = 0.05f, foot = 1.3f, lean = 16f, rights = 0.6f, kink = 6f, joints = 6, leaves = 19, young = 10f, old = 90f, stalk = 0.75f, thick = 0.012f, blade = 0.66f, face = 48f, sag = 18f })
                .Leaves(C(0.10f, 0.27f, 0.05f), freshUnder, 0.82f, 1).Big(split, 0.5f, 0.95f, 3f).Stalks(stalk),
            F("Philodendron", "Philodendron, heart-leaved", "NewSoftStem", new FrondRecipe { stems = 5, clump = 0.25f, height = 0.8f, radius = 0.012f, lean = 34f, rights = 0.4f, kink = 12f, joints = 10, along = 0.28f, young = 18f, old = 48f, stalk = 0.24f, thick = 0.005f, blade = 0.27f, face = 64f, sag = 12f, vary = 0.25f })
                .Leaves(fresh, freshUnder, 0.8f, 1).Big(heart, 0.45f, 0f, 2f).Stalks(stalk, true),
            F("ElephantEar", "Elephant ear", "NewSoftStem", new FrondRecipe { stems = 3, clump = 0.25f, leaves = 6, young = 5f, old = 32f, stalk = 1.35f, thick = 0.018f, bends = 4, blade = 0.86f, face = 96f, sag = 22f, vary = 0.25f })
                .Leaves(C(0.13f, 0.31f, 0.07f), freshUnder, 0.8f, 1, 0f, 0.5f).Big(heart, 0.45f, 0f, 5f).Stalks(C(0.26f, 0.40f, 0.12f)),
            F("ElephantEar", "Elephant ear, black", "NewSoftStem", new FrondRecipe { stems = 3, clump = 0.22f, leaves = 6, young = 5f, old = 34f, stalk = 0.95f, thick = 0.013f, bends = 4, blade = 0.6f, face = 98f, sag = 22f, vary = 0.25f })
                .Leaves(C(0.045f, 0.03f, 0.055f), C(0.14f, 0.05f, 0.09f), 0.78f, 1, 0f, 0.4f).Big(heart, 0.45f, 0f, 3f).Stalks(C(0.10f, 0.05f, 0.08f)),
            F("GiantTaro", "Giant taro", "NewSoftStem", new FrondRecipe { height = 0.7f, radius = 0.07f, foot = 1.2f, lean = 6f, joints = 5, leaves = 11, young = 6f, old = 62f, stalk = 1.05f, thick = 0.024f, blade = 1.15f, face = 16f, sag = 12f })
                .Leaves(C(0.12f, 0.30f, 0.05f), freshUnder, 0.72f, 1, 0f, 0.5f).Big(heart, 0.3f, 0f, 6f).Stalks(C(0.28f, 0.42f, 0.13f)),
            F("Caladium", "Caladium, pink", "NewSoftStem", new FrondRecipe { stems = 4, clump = 0.16f, leaves = 6, young = 8f, old = 42f, stalk = 0.36f, thick = 0.004f, blade = 0.27f, face = 62f, sag = 16f, vary = 0.25f })
                .Leaves(C(0.66f, 0.20f, 0.28f), C(0.62f, 0.32f, 0.36f), 0.76f, 1, 0f, 0.6f).Big(heart, 0.35f, 0f, 3f).Stalks(stalk),
            F("Caladium", "Caladium, white", "NewSoftStem", new FrondRecipe { stems = 4, clump = 0.16f, leaves = 6, young = 8f, old = 42f, stalk = 0.35f, thick = 0.004f, blade = 0.26f, face = 62f, sag = 16f, vary = 0.25f })
                .Leaves(C(0.66f, 0.70f, 0.56f), C(0.60f, 0.66f, 0.50f), 0.76f, 1, 0f, 0.6f).Big(heart, 0.35f, 0f, 1f).Stalks(stalk),

            // ---- the floor of the forest
            F("PeaceLily", "Peace lily", "NewSoftStem", new FrondRecipe { stems = 5, clump = 0.16f, leaves = 7, young = 10f, old = 55f, stalk = 0.3f, thick = 0.004f, blade = 0.32f, face = 28f, sag = 16f, blooms = 1, bloom = 0.72f, bloomAt = 10f, bloomSag = 8f })
                .Leaves(deep, deepUnder, 0.36f).Flowers(white, white, C(0.80f, 0.76f, 0.40f), 0.055f, 1, 0.02f).Curl(0.8f).Stalks(stalk),
            F("PrayerPlant", "Prayer plant", "NewSoftStem", new FrondRecipe { stems = 6, clump = 0.18f, leaves = 6, young = 12f, old = 60f, stalk = 0.24f, thick = 0.004f, blade = 0.26f, face = 38f, sag = 14f })
                .Leaves(C(0.15f, 0.31f, 0.10f), C(0.30f, 0.05f, 0.14f), 0.52f, 1, 0f, 0.25f).Big(paddle, 0.4f, 0f, 9f).Stalks(C(0.30f, 0.12f, 0.14f)),
            F("BirdsNestFern", "Bird's nest fern", "NewSoftStem", new FrondRecipe { leaves = 26, young = 10f, old = 66f, stalk = 0.03f, thick = 0.008f, bends = 1, blade = 0.82f, face = 3f, sag = 2f })
                .Leaves(C(0.22f, 0.42f, 0.07f), freshUnder, 0.17f, 0, 0f, 0.5f).Curl(0.8f).Stalks(C(0.12f, 0.10f, 0.05f)),
            F("SwordFern", "Sword fern", "NewSoftStem", new FrondRecipe { stems = 2, clump = 0.14f, leaves = 16, young = 8f, old = 72f, stalk = 0.12f, thick = 0.004f, bends = 2, rachis = 0.72f, ribs = 9, pairs = 3, leaflet = 0.095f, angle = 78f, lift = 0f, sag = 62f, outline = new[] { 0.6f, 1f, 1f, 0.8f, 0.45f } })
                .Leaves(fresh, freshUnder, 0.26f, 0, 0f, 0.5f).Curl(0.3f).Stalks(stalk),
            F("Bromeliad", "Bromeliad, red", "NewSoftStem", new FrondRecipe { stems = 3, clump = 0.24f, leaves = 24, young = 5f, old = 74f, stalk = 0.02f, thick = 0.006f, bends = 1, blade = 0.42f, face = 2f, sag = 2f, blooms = 1, bloom = 0.36f, bloomAt = 3f, bloomSag = 3f })
                .Leaves(C(0.16f, 0.32f, 0.08f), C(0.28f, 0.40f, 0.18f), 0.12f).Flowers(red, C(0.90f, 0.22f, 0.05f), yellow, 0.042f, 12, 0.14f).Curl(1.25f).Stalks(C(0.60f, 0.10f, 0.05f)),

            // ---- the trees
            P("Kapok", "Kapok", With(Tree("NewKapok", 25f, 0.17f, 0.42f, 0.34f, 0.034f, 20, 8, 0.95f, 0.2f, 0.42f), r => r.fan = 1f)).Leaves(C(0.13f, 0.28f, 0.06f), palmUnder, 0.32f).Blobs(0.055f, true, 1.4f, 0.4f),
            P("Fig", "Strangler fig", With(Tree("NewFig", 15f, 0.15f, 0.62f, 0.38f, 0.055f, 24, 8, 1.1f, 0.35f, 0.14f), r => { r.trunk = TreeTrunk.Forked; r.stems = 4; r.gnarl = 0.5f; })).Leaves(C(0.08f, 0.20f, 0.045f), C(0.24f, 0.24f, 0.10f), 0.48f).Blobs(0.055f, true, 1.3f, 0.5f),
            P("Mango", "Mango", Tree("NewMango", 11f, 0.22f, 0.46f, 0.55f, 0.03f, 26, 7, 1.1f, 0.2f, 0.16f)).Leaves(C(0.08f, 0.20f, 0.045f), palmUnder, 0.22f).Berries(C(0.25f, 0.38f, 0.10f), C(0.62f, 0.42f, 0.08f), C(0.72f, 0.24f, 0.05f), 0.05f, 2, 0.12f, 0.3f, 220).Blobs(0.055f, true, 1.3f, 0.5f),
            P("Breadfruit", "Breadfruit", Tree("NewMango", 10f, 0.5f, 0.4f, 0.55f, 0.026f, 20, 6, 0.6f, 0.2f, 0.2f)).Leaves(C(0.11f, 0.27f, 0.05f), freshUnder, 0.68f, 4, 0.55f).Berries(C(0.30f, 0.44f, 0.12f), C(0.38f, 0.46f, 0.12f), C(0.46f, 0.46f, 0.12f), 0.075f, 1, 0.1f, 0.3f, 80).Blobs(0.065f, true, 1.2f, 0.5f),
            P("RainbowGum", "Rainbow eucalyptus", Tree("NewRainbowGum", 21f, 0.15f, 0.27f, 0.62f, 0.022f, 22, 7, 0.9f, 0.2f, 0.42f)).Leaves(C(0.14f, 0.28f, 0.07f), palmUnder, 0.36f).Blobs(0.055f, true, 1.4f, 0.35f),
            P("Frangipani", "Frangipani", With(Tree("NewRubberTree", 4.6f, 0.30f, 0.55f, 0.55f, 0.03f, 12, 5, 0.75f, 0.3f, 0.2f), r => { r.trunk = TreeTrunk.Forked; r.stems = 3; })).Leaves(C(0.12f, 0.28f, 0.06f), freshUnder, 0.3f).Flowers(white, C(0.95f, 0.80f, 0.70f), yellow, 0.042f, 7, 0.1f, 0.85f, 900).Shade(1.2f, 0.065f),
            P("Cacao", "Cacao", Tree("NewMango", 5f, 0.27f, 0.44f, 0.45f, 0.022f, 16, 5, 0.8f, 0.3f, 0.2f)).Leaves(C(0.10f, 0.23f, 0.05f), palmUnder, 0.36f).Berries(C(0.40f, 0.42f, 0.08f), C(0.72f, 0.36f, 0.04f), C(0.60f, 0.12f, 0.04f), 0.06f, 2, 0.2f, 0.3f, 90).Shade(1.2f, 0.065f),
            P("RubberFig", "Rubber fig, dark", Tree("NewRubberTree", 5.5f, 0.27f, 0.36f, 0.62f, 0.022f, 18, 5, 0.85f, 0.2f, 0.06f)).Leaves(C(0.055f, 0.12f, 0.045f), C(0.26f, 0.16f, 0.09f), 0.48f, 0, 0f, 0.2f).Shade(1.3f, 0.065f),

            // ---- the bushes
            P("Croton", "Croton, gold", Bush("NewSoftStem", 1.5f, 0.21f, 0.42f, 0.65f, 24, 3, 1.1f, 0.2f, 4)).Leaves(C(0.55f, 0.42f, 0.03f), C(0.56f, 0.34f, 0.08f), 0.32f),
            P("Croton", "Croton, red", Bush("NewSoftStem", 1.4f, 0.21f, 0.42f, 0.65f, 24, 3, 1.1f, 0.2f, 4)).Leaves(C(0.40f, 0.055f, 0.03f), C(0.46f, 0.10f, 0.06f), 0.32f),
            P("Ixora", "Ixora, scarlet", Bush("NewCamellia", 1.3f, 0.10f, 0.5f, 0.62f, 34, 4, 1.1f, 0.15f, 5)).Leaves(deep, deepUnder, 0.45f).Flowers(C(0.85f, 0.10f, 0.03f), C(0.90f, 0.25f, 0.05f), yellow, 0.018f, 16, 0.05f, 0.75f, 2200),
            P("Allamanda", "Allamanda, yellow", Bush("NewSoftStem", 1.7f, 0.11f, 0.6f, 0.5f, 30, 4, 1f, 0.45f, 6)).Leaves(C(0.11f, 0.26f, 0.05f), freshUnder, 0.34f).Flowers(C(0.92f, 0.66f, 0.03f), C(0.92f, 0.74f, 0.12f), C(0.75f, 0.40f, 0.03f), 0.045f, 3, 0.15f, 0.7f, 420),
            P("CoffeeBush", "Coffee", Bush("NewCamellia", 2.2f, 0.14f, 0.45f, 0.5f, 32, 4, 1f, 0.2f, 3)).Leaves(deep, deepUnder, 0.4f).Berries(C(0.22f, 0.34f, 0.08f), C(0.75f, 0.40f, 0.05f), red, 0.011f, 14, 0.3f, 0.8f, 1600),
        };
    }
}
