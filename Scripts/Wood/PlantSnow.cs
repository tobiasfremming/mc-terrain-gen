using System;
using UnityEngine;

// What snow does to a plant. The plant tells it, like PlantWind; Of is the table until the plants have their own.
// Whole crowns were measured to hold some 5 kg per m2 of branch (Schmidt and Gluns 1991) and up to 25 and more per m2 of ground; stems of slim pines and spruces break from 20 to 60 (Peltola et al. 1997; Nykaenen et al. 1997).
[Serializable]
public struct PlantSnow
{
    [Tooltip("How far it droops: 0 stiff, 0.55 an oak, 0.95 a pine.")] [Range(0f, 1f)] public float bends;
    [Tooltip("kg per m2 of crown before it slides off, with all its leaves.")] public float holds;
    [Tooltip("kg per m2 of crown at which the weakest limbs break, in still air. Over what it holds by a sixth or more, or snow alone breaks a sound tree.")] public float breaks;

    // Guesses between those numbers, to be looked at.
    public static PlantSnow Pine => new PlantSnow { bends = 0.95f, holds = 25f, breaks = 40f };
    public static PlantSnow Oak => new PlantSnow { bends = 0.55f, holds = 24f, breaks = 30f };       // sound limbs stand what it holds, dead and burnt ones do not; in leaf it catches far more than bare. Its twigs hang, its limbs hardly: ShrubSnowDroop goes by the thickness
    public static PlantSnow Olive => new PlantSnow { bends = 0.3f, holds = 18f, breaks = 23f };
    public static PlantSnow Shrub => new PlantSnow { bends = 1f, holds = 14f, breaks = 1000f };
    public static PlantSnow Of(string species)
    {
        bool Is(string s) => species != null && species.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
        return Is("pine") ? Pine : Is("olive") ? Olive : Is("hazel") || Is("bramble") || Is("shrub") ? Shrub : Oak;
    }
    // What of the common load (TreeSnow.At) lies on it. bare: share of the leaves gone.
    public float Load(float common, float bare) => Mathf.Min(common * Mathf.Lerp(1f, 0.4f, bare), holds * Mathf.Lerp(1f, 0.25f, bare));
}

// Snow that slides off a limb, for whoever draws it: kg of it within spread (m) of point. wet 0..1: lumps rather than powder.
public struct WoodSnow { public int tree; public Vector3 point, speed; public float kg, spread, wet; }
