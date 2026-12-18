using UnityEngine;

// The eight styles of the rock design table, as unsaved instances. The editor builder saves them as
// assets (Marching Cubes/Build/Rock Assets); tests use them directly.
public static class RockStylePresets
{
    public static readonly string[] Names =
        { "WindRounded", "Varnished", "Slab", "Blocky", "Granite", "Mossy", "Frost", "Breakdown" };

    public static RockStyle Create(string name)
    {
        var s = ScriptableObject.CreateInstance<RockStyle>();
        s.name = name;
        switch (name)
        {
            case "WindRounded": Set(s, 3, 5, 0, 0, 6); s.elongation = 1.6f; s.elongationAxisHashed = true; break;
            case "Varnished": Set(s, 7, 10, 4, 4, 1); break;
            case "Slab": Set(s, 4, 6, 2, 2, 1); s.strataSteps = 3; s.strataStepsMax = 6; s.strataInset = 0.06f; break;
            case "Blocky": Set(s, 8, 12, 6, 6, 0); s.orthogonalCuts = true; s.orthoJitterDeg = 20f; break;
            case "Granite": Set(s, 6, 9, 3, 3, 2); break;
            case "Mossy": Set(s, 5, 7, 2, 2, 3); break;
            case "Frost": Set(s, 6, 9, 3, 3, 1); break;
            case "Breakdown": Set(s, 6, 9, 5, 5, 0); s.upFlatten = 0.5f; break;
            default: Object.DestroyImmediate(s); return null;
        }
        return s;
    }

    static void Set(RockStyle s, int cutsMin, int cutsMax, int chipsMin, int chipsMax, int rounding)
    {
        s.cutsMin = cutsMin; s.cutsMax = cutsMax; s.chipsMin = chipsMin; s.chipsMax = chipsMax; s.roundingPasses = rounding;
    }
}
