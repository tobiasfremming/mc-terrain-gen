using UnityEngine;

// Config/Site/Site.asset: the numbers of the site conditions, and which ground file stands for which ground
public class SiteSettings : ScriptableObject
{
    public SiteParams numbers = new SiteParams();
    [Tooltip("In the order of SiteGround: sand, sandstone, dolomite, granite, desert rock, scree, soil, turf, ice, sulfur.")]
    public GroundType[] grounds = new GroundType[GroundMix.Count];

    // Copies, so that a map can be worked out on other threads while you change them. A missing ground: the first guess
    public void Read(out SoilTraits[] soils, out float[] steepest, out SiteParams p)
    {
        soils = SoilTraits.FirstGuesses(); steepest = new float[GroundMix.Count];
        for (int i = 0; i < GroundMix.Count; i++) { var g = i < grounds.Length ? grounds[i] : null; steepest[i] = g != null ? g.steepest : 60f; if (g != null) soils[i] = g.soil; }
        p = numbers.Copy();
    }
}
