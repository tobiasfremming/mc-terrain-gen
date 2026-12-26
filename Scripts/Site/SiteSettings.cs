using UnityEngine;

// Config/Site/Site.asset: the numbers of the site conditions, and which ground file stands for which ground
public class SiteSettings : ScriptableObject
{
    public SiteParams numbers = new SiteParams();
    [Tooltip("In the order of SiteGround: sand, sandstone, dolomite, granite, desert rock, scree, soil, turf, ice, sulfur.")]
    public GroundType[] grounds = new GroundType[GroundMix.Count];

    [System.Serializable] public class RealIsland
    {
        public string name; [Tooltip("Config/Site/Islands: its measured heights.")] public TextAsset file; [Tooltip("0..1 of the world, east and north.")] public Vector2 at; [Range(0.1f, 1f), Tooltip("1: as large as it is.")] public float size = 1f / 3f;
        [Range(0.1f, 1.5f), Tooltip("1: as high as it is.")] public float tall = 0.5f; [Tooltip("The way the ice went over it, east and north.")] public Vector2 ice;
    }
    [Tooltip("Real islands set into the sea.")] public RealIsland[] islands = new RealIsland[0];

    // For Islands.Add; ask on the main thread
    public IslandStamp[] Stamps()
    {
        var l = new System.Collections.Generic.List<IslandStamp>(); foreach (var r in islands) { var s = r.file != null ? IslandStamp.Load(r.file.bytes) : null; if (s == null) { Debug.LogWarning("Site settings: the island \"" + r.name + "\" has no height file, or it is damaged"); continue; } s.name = r.name; s.at = r.at; s.size = r.size; s.tall = r.tall; s.ice = r.ice.normalized; l.Add(s); } return l.ToArray();
    }

    // Copies, so that a map can be worked out on other threads while you change them. A missing ground: the first guess
    public void Read(out SoilTraits[] soils, out float[] steepest, out SiteParams p)
    {
        soils = SoilTraits.FirstGuesses(); steepest = new float[GroundMix.Count];
        for (int i = 0; i < GroundMix.Count; i++) { var g = i < grounds.Length ? grounds[i] : null; steepest[i] = g != null ? g.steepest : 60f; if (g != null) soils[i] = g.soil; }
        p = numbers.Copy();
    }
}
