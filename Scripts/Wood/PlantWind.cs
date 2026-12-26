using System;
using UnityEngine;

// How much wind a plant stands. The plant tells it: hand the block in with the tree (WoodWorld.Add); Of is the table until the plants have their own.
// Winds are mean m/s with gusts to 1.6 times on top. WoodWorld only computes with it: load, size, seed, how dead, wet ground, soil depth.
[Serializable]
public struct PlantWind
{
    [Tooltip("Turns half of the healthy ones of 10 m out of middling ground, roots and all.")] public float roots;
    [Tooltip("Breaks a sound, healthy trunk.")] public float trunk;
    [Tooltip("Breaks the weakest healthy limbs; the best stand half as much again.")] public float limbs;
    [Tooltip("Takes the dead limbs of a living tree.")] public float deadLimbs;
    [Tooltip("Thin twigs begin to fly. 0: never.")] public float twigs;
    [Tooltip("Share of the living that snap through the trunk and do not uproot.")] [Range(0f, 1f)] public float snaps;
    [Tooltip("A long dead one goes, as a whole: its limbs stay on until it lands.")] public float dead;
    [Tooltip("Share of the dead that snap.")] [Range(0f, 1f)] public float deadSnaps;
    [Tooltip("How far the crown folds in gusts: 0 the drag grows with the square of the wind, 1 only in step with it.")] [Range(0f, 1f)] public float folds;
    [Tooltip("Never falls and keeps its limbs: it bends and sheds twigs.")] public bool bends;

    // Guesses, to be looked at.
    public static PlantWind Oak => new PlantWind { roots = 60f, trunk = 80f, limbs = 46f, deadLimbs = 22f, twigs = 17f, snaps = 0.1f, dead = 32f, deadSnaps = 0.4f, folds = Folds };
    public static PlantWind Pine => new PlantWind { roots = 43f, trunk = 60f, limbs = 58f, deadLimbs = 22f, twigs = 17f, snaps = 0.55f, dead = 27f, deadSnaps = 0.4f, folds = Folds };
    public static PlantWind Olive => new PlantWind { roots = 150f, trunk = 150f, limbs = 55f, deadLimbs = 22f, twigs = 17f, snaps = 0f, dead = 60f, deadSnaps = 0.4f, folds = Folds };
    public static PlantWind Shrub => new PlantWind { roots = 150f, trunk = 150f, limbs = 150f, deadLimbs = 40f, twigs = 17f, dead = 150f, folds = 0.8f, bends = true };
    public const float Folds = 0.55f;

    public static PlantWind Of(string species)
    {
        bool Is(string s) => species != null && species.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
        return Is("pine") ? Pine : Is("olive") ? Olive : Is("hazel") || Is("bramble") || Is("shrub") ? Shrub : Oak;
    }

    // The mean wind in which this very tree goes, by its roots or its trunk. Tall ones go a little sooner.
    public float Goes(uint seed, float height, float gone)
    {
        float u = WoodMath.Hash01(seed * 0x51EDu + 11u, 401u), alive = roots * Mathf.Lerp(0.88f, 1.26f, u) * (float)Math.Pow(10f / Mathf.Max(height, 1f), 0.08f); return Mathf.Lerp(alive, dead * Mathf.Lerp(0.92f, 1.12f, u), gone);
    }
    // A wind it stood, now that this share of its strength is left.
    public float Burnt(float wind, float left) => wind * (float)Math.Pow(Mathf.Clamp01(left), 1f / (2f - folds));
    public bool Snaps(uint seed, float gone) => !bends && WoodMath.Hash01(seed * 0x2F3Bu + 5u, 402u) < Mathf.Lerp(snaps, deadSnaps, gone);

    // Load of a mean wind against that of WoodShape.StormAt with the usual folding, which the shape was measured in.
    public float Load(float wind) => (float)(Math.Pow(9f / WoodShape.StormAt, folds - Folds) * Math.Pow(wind / WoodShape.StormAt, 2f - folds));
}
