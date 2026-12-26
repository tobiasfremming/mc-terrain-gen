using System;
using UnityEngine;

// What a tree's wood is like, green (alive and wet). How dry or dead it is changes that: WoodCondition.
[Serializable]
public struct WoodKind
{
    public float density;       // kg/m3, green
    public float stiffness;     // Pa, along the grain
    public float strength;      // Pa, the bending stress that breaks clear wood
    public float stretch;       // how far a green fibre stretches and slips before it tears (share of the torn length)
    public float splinter;      // length of the torn zone in radii
    public float leafWeight;    // kg per m2 of a leaf cluster's outline
    public PlantSnow snow;      // the same for snow
    public PlantWind plant;     // the wind it stands, for a tree that comes without a block of its own
    public Color bark, young, wood, heart;   // linear; bark: the mean of the project's own (Config/Shrub), young: of its thin branches

    // Green wood, Wood Handbook (FPL 2010) table 5-3: white oak 57 MPa, 8.6 GPa; Scots pine about 46 MPa, 7.3 GPa.
    public static WoodKind Oak => new WoodKind { density = 1000f, stiffness = 8.6e9f, strength = 57e6f, stretch = 0.055f, splinter = 2.4f, plant = PlantWind.Oak, snow = PlantSnow.Oak, leafWeight = 1.1f, bark = new Color(0.162f, 0.141f, 0.116f), young = new Color(0.078f, 0.061f, 0.036f), wood = new Color(0.80f, 0.66f, 0.45f), heart = new Color(0.62f, 0.45f, 0.28f) };
    public static WoodKind Pine => new WoodKind { density = 850f, stiffness = 7.3e9f, strength = 46e6f, stretch = 0.04f, splinter = 3.0f, plant = PlantWind.Pine, snow = PlantSnow.Pine, leafWeight = 1.3f, bark = new Color(0.102f, 0.048f, 0.022f), young = new Color(0.078f, 0.021f, 0.005f), wood = new Color(0.88f, 0.74f, 0.50f), heart = new Color(0.78f, 0.55f, 0.34f) };
}

[Serializable]
public struct WoodCondition
{
    [Range(0f, 1f)] public float dry;     // 0 green and wet, 1 seasoned: stiffer and stronger, but it snaps
    [Range(0f, 1f)] public float dead;    // 1: long dead and half rotten: light, weak, breaks short
    [Range(0f, 1f)] public float bare;    // share of the leaves gone
    public float Bare => Mathf.Max(bare, 0.7f * Mathf.Clamp01((dead - 0.3f) / 0.5f));   // a dead tree keeps some of its brown leaves for years
}

[Serializable]
public class WoodSettings
{
    [Tooltip("Clear, sound wood stands far more than any storm. Real branches break at old wounds, bad forks and rot: this is the share of the clear strength a sound limb of these trees has.")]
    [Range(0.02f, 1f)] public float soundness = 0.30f;
    [Tooltip("How well the limbs of a dead tree stand the blows of its own fall, against living ones; its twigs snap all the same.")]
    [Range(0.2f, 4f)] public float deadBlow = 0.85f;
    [Tooltip("How much weaker the worst joint is than the best.")]
    [Range(0f, 0.9f)] public float flaws = 0.55f;
    [Tooltip("Drag area of leaf clusters, share of their outline.")]
    [Range(0f, 1.5f)] public float leafDrag = 0.45f;
    [Tooltip("Stress / strength at which a standing tree is woken.")]
    [Range(0.2f, 1f)] public float wakeAt = 0.85f;
    [Tooltip("Trees moving at once; more only tip over.")]
    [Range(1, 16)] public int mostAwake = 12;
    [Tooltip("Farther than this from the viewer a tree only tips over, m.")]
    public float detailDistance = 90f;
    [Tooltip("Broken trees kept lying; the oldest goes first.")]
    public int mostKept = 16;
    [Tooltip("Longest step, s.")]
    public float step = 1f / 110f;
    public float groundPush = 6e5f, groundGrip = 0.7f;
    [Tooltip("Thinnest branch that is a rod of its own, m. Thinner ones ride along.")]
    public float thinnest = 0.012f;
}

public enum WoodEventKind { Crack, Break, Split, Strike, Uproot }   // Uproot: the root plate begins to lift; energy = what falling will free

// For sound, dust and birds. energy in joules, segment = the ShrubSegment above the break.
public struct WoodEvent { public WoodEventKind kind; public int tree, segment; public Vector3 point; public float energy, radius; public bool green; public Vector3 blast; }   // blast: away from the charge, zero without one

// A twig the wind has taken: nothing that moves in the simulation, only for whoever draws it falling. radius, length: m, at its thick end.
public struct WoodTwig { public int tree, segment; public Vector3 point; public float radius, length; public bool needles, bare; }

// Leaves shaken off, for whoever draws them falling: count of them within spread (m) of point, already moving with speed.
public struct WoodLeaves { public int tree, count; public Vector3 point, speed; public float spread; public bool needles, brown; }

// Unity's own quaternion functions are native and only run on the main thread; these run anywhere.
public static class WoodMath
{
    public static Quaternion Conj(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);
    public static Quaternion FromRotVec(Vector3 r)
    {
        float a = r.magnitude; if (a < 1e-7f) return Unit(new Quaternion(0.5f * r.x, 0.5f * r.y, 0.5f * r.z, 1f));
        float s = (float)Math.Sin(0.5f * a) / a; return new Quaternion(r.x * s, r.y * s, r.z * s, (float)Math.Cos(0.5f * a));
    }
    public static Vector3 RotVec(Quaternion q)
    {
        if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
        var v = new Vector3(q.x, q.y, q.z); float s = v.magnitude; return s < 1e-6f ? 2f * v : v * (2f * (float)Math.Atan2(s, q.w) / s);
    }
    public static Quaternion Unit(Quaternion q) { float l = 1f / Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w); return new Quaternion(q.x * l, q.y * l, q.z * l, q.w * l); }
    public static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
    {
        if (a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
        return Unit(new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t));
    }
    public static uint Hash(uint a, uint b) => ShrubCore.Hash(a, b);
    public static float Hash01(uint a, uint b) => (Hash(a, b) >> 8) * (1f / 16777216f);
    public static Vector3 Side(Vector3 axis) => Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
}
