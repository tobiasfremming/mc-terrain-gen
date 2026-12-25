// Starting points, from ProcThreeTree's species table (MIT, THIRD_PARTY.md). A recipe asset or a slider takes over from here.
public static class TreePresets
{
    public static readonly string[] Names = { "Oak", "Heavy-limbed oak", "Willow", "Acacia", "Birch", "Willow-acacia" };

    public static TreeRecipe Get(string name)
    {
        switch (name)
        {
            case "Heavy-limbed oak":
                return new TreeRecipe { trunk = TreeTrunk.Spreading, stems = 3, height = 15f, radius = 0.039f, spread = 0.62f, lift = 0.48f, start = 0.2f, bend = 0.35f, leanDegrees = 7f, forks = 8, twist = 0.77f, arch = 0.03f,
                    reach = new[] { 1f, 1f, 0.95f }, wildness = 0.35f, leafyShoots = false, gnarl = 1f };
            case "Willow":
                return new TreeRecipe { twigs = TreeTwigs.Weeping, trunk = TreeTrunk.Forked, stems = 3, height = 11f, radius = 0.04f, spread = 0.5f, lift = 0.62f, start = 0.21f, stem = 0.8f,
                    branches = 19, forks = 6, forkStart = 0.4f, droop = 0.92f, arch = 0.24f, reach = new[] { 1f, 0.86f, 0.71f, 0.57f, 0.42f } };
            case "Acacia":
                return new TreeRecipe { twigs = TreeTwigs.Plates, trunk = TreeTrunk.Forked, stems = 3, height = 9f, radius = 0.036f, bend = 0.65f, spread = 0.79f, lift = 0.54f, start = 0.37f, stem = 0.66f,
                    branches = 14, forks = 9, forkStart = 0.5f, flatTop = 1f, arch = 0.11f, reach = new[] { 1f, 0.88f, 0.77f, 0.65f, 0.53f } };
            case "Birch":
                return new TreeRecipe { height = 14f, radius = 0.021f, bend = 0.21f, spread = 0.28f, start = 0.21f, stem = 0.95f, droop = 0.72f, lift = 0.5f, forks = 7, arch = 0.2f,
                    reach = new[] { 0.68f, 0.87f, 0.82f, 0.52f, 0.1f } };
            case "Willow-acacia":
            {
                TreeRecipe r = Get("Acacia");
                r.twigs = TreeTwigs.Weeping;
                r.droop = 0.55f;
                return r;
            }
            default:
                return new TreeRecipe { height = 14f, radius = 0.033f, branches = 21, spread = 0.64f, lift = 0.56f, fan = 1f, start = 0.19f, stem = 0.82f, bend = 0.6f, forks = 8, forkStart = 0.35f, twist = 0.77f, arch = 0.04f,
                    reach = new[] { 0.99f, 1.0f, 0.88f, 0.62f, 0.2f }, wildness = 0.2f, leafSize = 0.0182f };
        }
    }
}
