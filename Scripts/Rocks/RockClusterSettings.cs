using System;
using UnityEngine;

// How a biome's rocks gather (rocks Task 5b): a Neyman-Scott (Thomas) cluster process shared by all of the
// biome's rock species. Lives inline on Biome.rockClusters. Off by default: a biome with clusters off places its
// rocks exactly as before (uniform scatter per species, Task 5 satellites).
//
// With clusters on, the biome's rock species' perPlot / plotChance / satellites are ignored; the counts below
// decide everything, by size class (each species' RockPrototypeSet.sizeClass). Two species of one class (Stone
// and Scree) split the work by slope: each rock takes the species of its class whose upness window is the
// tightest one that contains the ground, so scree lands on the talus, stones on the flats.
//
//   1. Centres: one hashed candidate per clusterCell^2 of ground, accepted with the rock-source weight
//        p = clamp01(baseWeight + steepWeight * steep + cliffFootWeight * cliffFoot)
//            * lerp(1, outcrop, outcropWeight) * lerp(1, cover, coverInfluence)
//      steep = slope at the candidate; cliffFoot = ground rising steeply within cliffProbe metres of it;
//      outcrop = a world-anchored fbm at outcropScale (rocky and bare country); cover = the biome's thicket mask.
//   2. Composition: a core of 1..blocksMax Blocks (blockCoreChance) or coreBoulders Boulders, then
//      blockBoulders broken-off boulders round a block, stones and pebbles round the core. Counts scale with the
//      core's radius (x0.6 .. x2.5 against a 1 m core); stones and pebbles thin out with distance (a Gaussian
//      apron `spread` metres beyond the core's edge) and get smaller, pebbles farther out than stones; on slopes the
//      apron is pushed downhill into a talus fan.
//   3. Loners: lonerFraction of all rocks are singles placed anywhere in the cell, in proportion to its
//      rock-source weight.
[Serializable]
public class RockClusterSettings
{
    [Tooltip("Place this biome's rocks in clusters. Off: each rock species scatters on its own (perPlot, satellites) as before.")]
    public bool enabled = false;

    [Header("Where clusters start")]
    [Tooltip("Metres. One candidate cluster centre per clusterCell x clusterCell of ground; the rock-source weight decides which become clusters. Bigger = fewer clusters.")]
    [Min(4f)] public float clusterCell = 24f;
    [Tooltip("Chance a candidate on flat, open, ordinary ground becomes a cluster.")]
    [Range(0f, 1f)] public float baseWeight = 0.15f;
    [Tooltip("Added per unit of steepness at the candidate (0 flat .. 1 at about 53 degrees).")]
    [Min(0f)] public float steepWeight = 0.5f;
    [Tooltip("Added where the ground rises steeply (45 .. 65 degrees) within cliffProbe metres: rockfall collects at the foot of a face.")]
    [Min(0f)] public float cliffFootWeight = 0.8f;
    [Tooltip("Metres. How far from a candidate the ground is probed for a rising face (four directions).")]
    [Min(1f)] public float cliffProbe = 6f;
    [Tooltip("Metres. Size of the outcrop noise: rocky country and bare country, independent of slope.")]
    [Min(4f)] public float outcropScale = 90f;
    [Tooltip("0 = the outcrop noise does nothing, 1 = no clusters at all where it is low.")]
    [Range(0f, 1f)] public float outcropWeight = 0.6f;
    [Tooltip("Noise value at the middle of the outcrop edge. Raise it for less rocky country.")]
    [Range(-1f, 1f)] public float outcropThreshold = 0f;
    [Tooltip("How much the biome's thicket/glade cover mask gates cluster centres. 0 = rocks ignore it.")]
    [Range(0f, 1f)] public float coverInfluence = 0.3f;

    [Header("What a cluster holds")]
    [Tooltip("Chance a cluster's core is Blocks (1..blocksMax) instead of Boulders. Needs a Block species.")]
    [Range(0f, 1f)] public float blockCoreChance = 0.25f;
    [Min(1)] public int blocksMax = 2;
    [Tooltip("Boulders in a boulder core (min, max).")]
    public Vector2Int coreBoulders = new Vector2Int(1, 3);
    [Tooltip("Boulders broken off round a block core (min, max).")]
    public Vector2Int blockBoulders = new Vector2Int(0, 2);
    [Tooltip("Stones round a 1 m core (min, max); scaled by the core radius, x0.6 .. x2.5.")]
    public Vector2 stones = new Vector2(4f, 8f);
    [Tooltip("Pebbles round a 1 m core (min, max); scaled like stones.")]
    public Vector2 pebbles = new Vector2(8f, 16f);
    [Tooltip("Metres the stones and pebbles spread beyond the core's edge round a 1 m core; it grows with the square root of the core radius (a 4 m block: twice as far). Stones keep closer than pebbles.")]
    [Min(0.5f)] public float spread = 3f;
    [Tooltip("Metres: the smallest apron, whatever the core.")]
    [Min(0f)] public float spreadMin = 1.5f;
    [Tooltip("How much smaller rocks get toward the cluster's edge (0 = no falloff).")]
    [Range(0f, 1f)] public float sizeFalloff = 0.5f;
    [Tooltip("Talus fan: how far rocks are pushed downhill, per metre from the core, on steep ground. 0 = round clusters.")]
    [Min(0f)] public float downhillBias = 1.2f;

    [Header("Loners")]
    [Tooltip("Fraction of all rocks placed as isolated singles, so the clustering is not too regular.")]
    [Range(0f, 0.5f)] public float lonerFraction = 0.08f;
    [Tooltip("Size-class mix of the loners: pebble, stone, boulder, block weights.")]
    public Vector4 lonerMix = new Vector4(0.3f, 0.4f, 0.27f, 0.03f);

    public RockClusterSettings Clone() => (RockClusterSettings)MemberwiseClone();

    public void Validate()
    {
        clusterCell = Mathf.Max(4f, clusterCell);
        cliffProbe = Mathf.Max(1f, cliffProbe);
        outcropScale = Mathf.Max(4f, outcropScale);
        blocksMax = Mathf.Max(1, blocksMax);
        coreBoulders = new Vector2Int(Mathf.Max(0, coreBoulders.x), Mathf.Max(Mathf.Max(0, coreBoulders.x), coreBoulders.y));
        blockBoulders = new Vector2Int(Mathf.Max(0, blockBoulders.x), Mathf.Max(Mathf.Max(0, blockBoulders.x), blockBoulders.y));
        stones = new Vector2(Mathf.Max(0f, stones.x), Mathf.Max(Mathf.Max(0f, stones.x), stones.y));
        pebbles = new Vector2(Mathf.Max(0f, pebbles.x), Mathf.Max(Mathf.Max(0f, pebbles.x), pebbles.y));
        spread = Mathf.Max(0.5f, spread);
        spreadMin = Mathf.Max(0f, spreadMin);
        lonerMix = Vector4.Max(lonerMix, Vector4.zero);
    }

    // Placement hash; only meaningful when enabled (a disabled block leaves the plot cache key as it was).
    public int PlacementHash()
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + clusterCell.GetHashCode();
            h = h * 31 + baseWeight.GetHashCode();
            h = h * 31 + steepWeight.GetHashCode();
            h = h * 31 + cliffFootWeight.GetHashCode();
            h = h * 31 + cliffProbe.GetHashCode();
            h = h * 31 + outcropScale.GetHashCode();
            h = h * 31 + outcropWeight.GetHashCode();
            h = h * 31 + outcropThreshold.GetHashCode();
            h = h * 31 + coverInfluence.GetHashCode();
            h = h * 31 + blockCoreChance.GetHashCode();
            h = h * 31 + blocksMax;
            h = h * 31 + coreBoulders.GetHashCode();
            h = h * 31 + blockBoulders.GetHashCode();
            h = h * 31 + stones.GetHashCode();
            h = h * 31 + pebbles.GetHashCode();
            h = h * 31 + spread.GetHashCode();
            h = h * 31 + spreadMin.GetHashCode();
            h = h * 31 + sizeFalloff.GetHashCode();
            h = h * 31 + downhillBias.GetHashCode();
            h = h * 31 + lonerFraction.GetHashCode();
            h = h * 31 + lonerMix.GetHashCode();
            return h;
        }
    }
}
