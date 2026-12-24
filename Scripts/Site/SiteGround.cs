using System;
using UnityEngine;

// The grounds the world map can have, by the names of their files in Config/Ground. Pebble rock is not among them: the map has no layer for it yet.
public enum SiteGround { Sand, Sandstone, Dolomite, Granite, DesertRock, Scree, Soil, Turf, Ice, Sulfur }

// What a ground is like for roots. In the Inspector it is part of GroundType.
[Serializable]
public struct SoilTraits
{
    [Tooltip("Metres of loose ground on an ordinary spot, and the most in hollows and valley floors. Ridges and steep slopes have less.")] public Vector2 depth;
    [Range(0f, 1f), Tooltip("How much of the rain stays for roots: 0 it runs straight through (sand), 1 it all stays.")] public float holds;
    [Range(0f, 1f), Tooltip("How much food for plants is in it: 0 bare rock and sand, 1 black earth. Dry, cold and boggy places have less than this; river silt and old ash add to it.")] public float rich;
    public SoilTraits(float usual, float most, float holds, float rich) { depth = new Vector2(usual, most); this.holds = holds; this.rich = rich; }

    // First guesses; the numbers in use are in Config/Ground. In the order of SiteGround
    public static SoilTraits[] FirstGuesses() => new[]
    {
        new SoilTraits(2f, 6f, 0.15f, 0.08f), new SoilTraits(0.05f, 0.4f, 0.3f, 0.12f), new SoilTraits(0.05f, 0.4f, 0.25f, 0.2f), new SoilTraits(0.04f, 0.35f, 0.3f, 0.12f), new SoilTraits(0.08f, 0.5f, 0.2f, 0.1f),
        new SoilTraits(0.2f, 0.8f, 0.2f, 0.2f), new SoilTraits(0.8f, 2.5f, 0.75f, 0.65f), new SoilTraits(0.5f, 2f, 0.85f, 0.8f), new SoilTraits(0f, 0f, 0f, 0f), new SoilTraits(0.3f, 1f, 0.4f, 0.03f),
    };
}

// The shares of the grounds at a place, together 1
public struct GroundMix
{
    float s0, s1, s2, s3, s4, s5, s6, s7, s8, s9; public const int Count = 10;
    public float this[int i]
    {
        get => i switch { 0 => s0, 1 => s1, 2 => s2, 3 => s3, 4 => s4, 5 => s5, 6 => s6, 7 => s7, 8 => s8, _ => s9 };
        set { switch (i) { case 0: s0 = value; break; case 1: s1 = value; break; case 2: s2 = value; break; case 3: s3 = value; break; case 4: s4 = value; break; case 5: s5 = value; break; case 6: s6 = value; break; case 7: s7 = value; break; case 8: s8 = value; break; default: s9 = value; break; } }
    }
    public float this[SiteGround g] { get => this[(int)g]; set => this[(int)g] = value; }
    public SiteGround Main { get { int b = 0; for (int i = 1; i < Count; i++) if (this[i] > this[b]) b = i; return (SiteGround)b; } }
}
