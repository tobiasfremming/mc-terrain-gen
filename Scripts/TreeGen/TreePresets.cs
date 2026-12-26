// Starting points, from ProcThreeTree's species table (MIT, THIRD_PARTY.md). A recipe asset or a slider takes over from here.
public static class TreePresets
{
    public static readonly string[] Names = { "Oak", "Heavy-limbed oak", "Willow", "Acacia", "Birch", "Willow-acacia", "Olive", "Oleander", "Rockrose", "Rosemary", "Box", "Grey willow" };

    public static TreeRecipe Get(string name)
    {
        switch (name)
        {
            case "Heavy-limbed oak":
                return new TreeRecipe { trunk = TreeTrunk.Spreading, stems = 3, height = 15f, radius = 0.039f, spread = 0.62f, lift = 0.48f, start = 0.2f, bend = 0.35f, leanDegrees = 7f, forks = 8, twist = 0.77f, arch = 0.03f,
                    reach = new[] { 1f, 1f, 0.95f }, wildness = 0.35f, leafyShoots = false, gnarl = 1f };
            case "Willow":
                return new TreeRecipe { look = "NewWillow", leafSize = 0.0085f, twigs = TreeTwigs.Weeping, trunk = TreeTrunk.Forked, stems = 3, height = 20f, radius = 0.032f, spread = 0.5f, lift = 0.62f, start = 0.21f, stem = 0.8f,
                    branches = 19, forks = 6, forkStart = 0.4f, droop = 0.92f, arch = 0.24f, reach = new[] { 1f, 0.86f, 0.71f, 0.57f, 0.42f } };
            case "Acacia":
                return new TreeRecipe { look = "NewAcacia", twigs = TreeTwigs.Plates, trunk = TreeTrunk.Forked, stems = 3, height = 9f, radius = 0.036f, bend = 0.65f, spread = 0.79f, lift = 0.54f, start = 0.37f, stem = 0.66f,
                    branches = 14, forks = 9, forkStart = 0.5f, flatTop = 1f, arch = 0.11f, reach = new[] { 1f, 0.88f, 0.77f, 0.65f, 0.53f } };
            case "Birch":
                return new TreeRecipe { look = "NewBirch", leafSize = 0.008f, height = 14f, radius = 0.021f, bend = 0.21f, spread = 0.28f, start = 0.21f, stem = 0.95f, droop = 0.72f, lift = 0.5f, forks = 7, arch = 0.2f,
                    reach = new[] { 0.68f, 0.87f, 0.82f, 0.52f, 0.1f } };
            case "Willow-acacia":
            {
                TreeRecipe r = Get("Acacia");
                r.twigs = TreeTwigs.Weeping;
                r.droop = 0.55f;
                return r;
            }
            case "Olive":   // short thick twisted trunk, a few heavy crooked limbs, a rounded open crown; set the age
                return new TreeRecipe { look = "NewOlive", trunk = TreeTrunk.Forked, stems = 3, height = 6.5f, radius = 0.05f, spread = 0.52f, lift = 0.5f, fan = 0.8f, start = 0.26f, stem = 0.8f, bend = 1.15f, leanDegrees = 12f,
                    trunkShape = new[] { 1f, 0.8f, 0.7f, 0.5f, 0.28f, 0.06f }, branches = 24, forks = 8, forkStart = 0.2f, twist = 1f, arch = 0.05f, droop = 0.2f, reach = new[] { 0.95f, 1f, 0.92f, 0.7f, 0.3f },
                    sBend = 0.7f, elbow = 0.6f, swoop = 0.4f, irregularity = 0.6f, gnarl = 1f, wildness = 0.35f, leafSize = 0.0145f, leafDensity = 1.6f, foliage = 1.15f };
            // Shrubs: many stems from the ground, leaves all the way down.
            case "Oleander":
                return new TreeRecipe { look = "NewOleander", trunk = TreeTrunk.ManyStems, stems = 6, height = 2.8f, radius = 0.024f, spread = 0.34f, lift = 0.7f, start = 0.03f, fan = 1f, lowerDrop = 0.25f, forkStart = 0f, stem = 0.92f, bend = 0.4f, leanDegrees = 12f, branches = 40, forks = 4,
                    reach = new[] { 0.8f, 0.95f, 1f, 0.8f, 0.4f }, leafSize = 0.05f, gnarl = 0f, wildness = 0.15f };
            case "Rockrose":
                return new TreeRecipe { look = "NewRockrose", trunk = TreeTrunk.ManyStems, stems = 5, height = 1f, radius = 0.02f, spread = 0.55f, lift = 0.45f, start = 0.03f, fan = 1f, lowerDrop = 0.25f, forkStart = 0f, stem = 0.85f, bend = 0.8f, leanDegrees = 22f, branches = 36, forks = 5,
                    reach = new[] { 1f, 1f, 0.9f, 0.7f, 0.4f }, leafSize = 0.036f, gnarl = 0f, wildness = 0.4f };
            case "Rosemary":
                return new TreeRecipe { look = "NewRosemary", trunk = TreeTrunk.ManyStems, stems = 6, height = 1.3f, radius = 0.018f, spread = 0.28f, lift = 0.95f, start = 0.03f, fan = 1f, lowerDrop = 0.25f, forkStart = 0f, stem = 0.95f, bend = 0.6f, leanDegrees = 14f, branches = 40, forks = 4,
                    forkLift = 1.6f, arch = 0.15f, reach = new[] { 1f, 1f, 0.95f, 0.8f, 0.5f }, leafSize = 0.022f, gnarl = 0f, wildness = 0.25f };
            case "Box":
                return new TreeRecipe { look = "NewBox", trunk = TreeTrunk.ManyStems, stems = 4, height = 1.5f, radius = 0.022f, spread = 0.42f, lift = 0.5f, start = 0.03f, fan = 1f, lowerDrop = 0.25f, forkStart = 0f, stem = 0.86f, bend = 0.4f, leanDegrees = 8f, branches = 40, forks = 6,
                    reach = new[] { 0.95f, 1f, 0.95f, 0.75f, 0.35f }, leafSize = 0.02f, foliage = 1.2f, irregularity = 0.25f, gnarl = 0f, wildness = 0.1f };
            case "Grey willow":
                return new TreeRecipe { look = "NewSallow", trunk = TreeTrunk.ManyStems, stems = 5, height = 4.2f, radius = 0.018f, spread = 0.38f, lift = 0.7f, start = 0.03f, fan = 1f, lowerDrop = 0.25f, forkStart = 0f, stem = 0.9f, bend = 0.6f, leanDegrees = 14f, branches = 40, forks = 6,
                    reach = new[] { 0.85f, 1f, 0.95f, 0.75f, 0.35f }, leafSize = 0.019f, gnarl = 0f, wildness = 0.25f };
            default:
                return new TreeRecipe { height = 14f, radius = 0.033f, branches = 21, spread = 0.64f, lift = 0.56f, fan = 1f, start = 0.19f, stem = 0.82f, bend = 0.6f, forks = 8, forkStart = 0.35f, twist = 0.77f, arch = 0.04f,
                    reach = new[] { 0.99f, 1.0f, 0.88f, 0.62f, 0.2f }, wildness = 0.2f, leafSize = 0.0182f };
        }
    }
}
