using System;
using UnityEngine;

// Every control of a generated tree, as plain data: what the tool's sliders and, in the game, the place set. No Unity
// objects, so a recipe can be copied, mixed and built on a worker thread. TreeGrammar turns it into an L-system.
// The numbers and formulas come from ProcThreeTree (MIT, THIRD_PARTY.md); lengths as shares of the height.
public enum TreeTrunk { Single, Forked, ManyStems, Spreading }   // append only: saved recipes keep the number
public enum TreeLayout { Spiral, Tiers, Opposite, TwoSided }
public enum TreeTwigs { Leafy, Weeping, Plates }

[Serializable]
public class TreeRecipe
{
    [Header("Parts")]
    public TreeTrunk trunk = TreeTrunk.Single;
    public TreeLayout layout = TreeLayout.Spiral;
    public TreeTwigs twigs = TreeTwigs.Leafy;
    [Tooltip("Bark, leaves and colours: the species asset with this name (Config/Shrub/NewOlive ...). Empty: the lab's template.")] public string look = "";

    [Header("Size and age")]
    [Tooltip("Full-grown height, metres.")] [Range(1f, 40f)] public float height = 10f;
    [Tooltip("Trunk radius at the ground, as a share of the height.")] [Range(0.005f, 0.15f)] public float radius = 0.036f;
    [Tooltip("0 a sapling, 1 full-grown, 2 very old.")] [Range(0f, 2f)] public float age = 1f;

    [Header("Trunk")]
    [Tooltip("Where the lowest branches leave, as a share of the height.")] [Range(0.02f, 0.75f)] public float start = 0.27f;
    [Tooltip("Where the trunk ends. Under 1 the crown closes over it.")] [Range(0.3f, 1f)] public float stem = 0.9f;
    [Range(0f, 1.5f)] public float bend = 0.45f;
    [Range(0f, 30f)] public float leanDegrees = 3f;
    [Tooltip("Trunks of a forked or many-stemmed tree; heavy limbs of a spreading one.")] [Range(2, 7)] public int stems = 3;
    [Tooltip("Trunk thickness from ground to top (1 = the radius above).")] public float[] trunkShape = { 1f, 0.84f, 0.68f, 0.5f, 0.3f, 0.06f };

    [Header("Crown")]
    [Range(3, 40)] public int branches = 17;
    [Tooltip("Branches in each ring of the Tiers layout.")] [Range(2, 7)] public int perTier = 4;
    [Tooltip("Reach of the longest branch, as a share of the height.")] [Range(0.05f, 1f)] public float spread = 0.51f;
    [Tooltip("Branch reach from the lowest branch to the top one: the outline of the crown.")] public float[] reach = { 0.84f, 0.93f, 0.8f, 0.56f, 0.12f };
    [Range(0f, 1f)] public float lift = 0.43f;
    [Tooltip("0 every branch climbs alike, 1 the low ones stay level and the high ones climb: a broad dome.")] [Range(0f, 1f)] public float fan = 0f;
    [Tooltip("On a leaning stem: 1 branches still aim by the sky, 0 they lean with the stem, as on a wind-thrown tree.")] [Range(0f, 1f)] public float aimForLight = 1f;
    [Tooltip("1: every branch climbs to the same height, a flat top.")] [Range(0f, 1f)] public float flatTop = 0f;
    [Tooltip("How far the lowest branches sink.")] [Range(0f, 1f)] public float lowerDrop = 0f;
    [Tooltip("Branches bow up (+) or sag (-) along their length.")] [Range(-0.3f, 0.4f)] public float arch = 0.06f;

    [Header("Branches")]
    [Range(2, 12)] public int forks = 7;
    [Tooltip("How far out on a branch the forks begin.")] [Range(0f, 0.8f)] public float forkStart = 0.17f;
    [Range(0f, 2f)] public float forkLift = 1f;
    [Range(0.3f, 2.5f)] public float forkLength = 1f;
    [Range(0f, 1.5f)] public float twist = 0.5f;
    [Range(0f, 1f)] public float droop = 0.12f;
    [Tooltip("Size of the leafy sprays at the forks.")] [Range(0f, 2f)] public float foliage = 1f;

    [Header("Leaves")]
    [Tooltip("Separate leaves on every shoot. Off: the older leaf-cluster pictures of the template tree.")] public bool leafyShoots = true;
    [Tooltip("Leaf length, as a share of the height.")] [Range(0.004f, 0.05f)] public float leafSize = 0.018f;
    [Tooltip("Leaves along each shoot.")] [Range(0.1f, 2f)] public float leafDensity = 1f;

    [Header("Branch curves (how often each is picked)")]
    [Range(0f, 1f)] public float straight = 1f;
    [Range(0f, 1f)] public float sBend = 0.4f;
    [Range(0f, 1f)] public float elbow = 0.2f;
    [Range(0f, 1f)] public float swoop = 0.2f;
    [Range(0f, 1f)] public float corkscrew = 0f;

    [Header("Character")]
    [Range(0f, 1f)] public float irregularity = 0.5f;
    [Tooltip("How twisted, ridged and knotted the trunk is.")] [Range(0f, 1f)] public float gnarl = 0.25f;
    [Tooltip("0 a calm tree, 1 a wild one: stronger curves, uneven lengths and angles.")] [Range(0f, 1f)] public float wildness = 0.25f;

    public TreeRecipe Copy()
    {
        var c = (TreeRecipe)MemberwiseClone();
        c.reach = (float[])reach?.Clone();
        c.trunkShape = (float[])trunkShape?.Clone();
        return c;
    }

    // The tree at its age: young trees are slim, narrow and steep with few branches; old ones thick, bent and sagging.
    // Formulas: ProcThreeTree growthParameters with mature = age up to 1 and old = age past 1.
    public TreeRecipe Grown()
    {
        if (Mathf.Approximately(age, 1f)) return this;
        float mature = Mathf.Clamp01(age), old = Mathf.Clamp01(age - 1f);
        TreeRecipe r = Copy();
        r.age = 1f;
        r.height = height * (0.08f + 0.92f * (1f - (1f - mature) * (1f - mature)));
        r.radius = radius * height / r.height * Mathf.Lerp(0.06f, 1f, Mathf.Pow(mature, 1.18f)) * (1f + 0.35f * old);
        r.branches = Mathf.Max(4, Mathf.RoundToInt(branches * Mathf.Lerp(0.35f, 1f, mature)));
        r.forks = Mathf.Max(2, Mathf.RoundToInt(forks * Mathf.Lerp(0.4f, 1f, mature)));
        r.start = Mathf.Clamp(start * (0.67f + 0.33f * mature) + 0.08f * old, 0.02f, 0.75f);
        r.spread = Mathf.Clamp01(spread * (0.62f + 0.38f * mature));
        r.lift = Mathf.Clamp01(lift + 0.19f * (1f - mature) - 0.12f * old);
        r.twist = twist * (0.63f + 0.37f * mature + 0.3f * old);
        r.bend = bend * (0.51f + 0.49f * mature + 0.21f * old);
        r.droop = Mathf.Clamp01(droop + 0.09f * old);
        r.leafSize = leafSize * height / r.height;   // a young tree has leaves as large as an old one's
        r.foliage = foliage * (0.8f + 0.2f * mature) * (1f - 0.3f * old);
        return r;
    }
}
