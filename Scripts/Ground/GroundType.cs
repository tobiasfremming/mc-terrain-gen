using UnityEngine;

// A kind of ground: sand, granite, clay. What it is like lives here and nowhere else (Scripts/Ground/GROUND.md). Which land it is found in: LandType.
[CreateAssetMenu(menuName = "Marching Cubes/Ground Type", fileName = "Ground")]
public class GroundType : ScriptableObject
{
    public string displayName;
    [Range(0f, 1f), Tooltip("0 loose sand .. 1 hard rock. Footprints, running water and erosion follow it, unless they have a number of their own below.")]
    public float hardness = 0.5f;

    [Header("Numbers of its own (below 0: from the hardness)")]
    [Range(-1f, 1f), Tooltip("How deep a foot sinks: 0 leaves no print, 1 the deepest.")]
    public float footprint = -1f;
    [Range(-1f, 1.7f), Tooltip("How easily running water digs it: 0 rock, 1.7 loose sand.")]
    public float liveWater = -1f;
    [Range(-1f, 1f), Tooltip("How well it stands up to a million years of rain, in World Build: 0 not at all, 1 like the hardest rock.")]
    public float slowErosion = -1f;

    [Range(5f, 90f), Tooltip("Degrees. The steepest slope it can lie at.")]
    public float steepest = 34f;

    [Header("For plants")]
    [Tooltip("What roots find in it. The place changes it further: Scripts/Site/SITE.md")]
    public SoilTraits soil = new SoilTraits(0.5f, 1.5f, 0.5f, 0.4f);

    [Header("Look")]
    [Tooltip("The family of loose rocks that belongs to it.")]
    public RockStyle rocks;
    [Tooltip("Its colour on the lab's map of grounds.")]
    public Color mapColour = Color.grey;

    public const float kLoosest = 1.7f;     // what GemsErosion calls the loosest sand
    public float Print => footprint >= 0f ? footprint : 1f - hardness;
    public float Wash => liveWater >= 0f ? liveWater : kLoosest * (1f - hardness);
    public float Resist => slowErosion >= 0f ? slowErosion : hardness;
}
