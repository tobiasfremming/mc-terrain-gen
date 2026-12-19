using UnityEditor;
using UnityEngine;

// Look-pass compare knobs for the terrain's distance shading (2026-12-19 T6/T8,
// docs/perf-research/2026-12-19-terrain-shader-cost-lod-priming.md): each item switches one far fade on
// (checked, the default) or off (the old look) on every terrain material at once, in Play or edit mode.
// They are shader GLOBALS (_MC_DistShadeOff, _MC_DistShadeOffNoise in Shaders/Biomes/TerrainLayers.hlsl),
// not material properties and not keywords: nothing in the scene or the assets changes, nothing recompiles,
// and they read 0 (= on) again after an Editor restart. "All Off" is the pre-T6 look; T5 has no knob (it
// changes no pixel).
public static class TerrainDistanceShadingMenu
{
    const string kRoot = "Marching Cubes/Debug/Distance Shading/";
    const string kNoise = kRoot + "Noise Band Limit (T6)";
    const string kSandNormals = kRoot + "Sand Normal Fade (T8)";
    const string kCanyon = kRoot + "Canyon Striation Coverage (T8)";
    const string kFrost = kRoot + "Frost Dominant Projection (T8)";
    const string kSkip = kRoot + "Minor Projection Skip (T8)";
    const string kAllOn = kRoot + "All On (default)";
    const string kAllOff = kRoot + "All Off (old look)";

    public const string OffVector = "_MC_DistShadeOff";       // x sand normals, y canyon, z frost, w projection skip
    public const string OffNoise = "_MC_DistShadeOffNoise";

    // comp: the component of _MC_DistShadeOff, or -1 for _MC_DistShadeOffNoise
    public static bool IsOn(int comp) =>
        comp < 0 ? Shader.GetGlobalFloat(OffNoise) < 0.5f : Shader.GetGlobalVector(OffVector)[comp] < 0.5f;

    public static void SetOn(int comp, bool on)
    {
        if (comp < 0) Shader.SetGlobalFloat(OffNoise, on ? 0f : 1f);
        else
        {
            Vector4 v = Shader.GetGlobalVector(OffVector);
            v[comp] = on ? 0f : 1f;
            Shader.SetGlobalVector(OffVector, v);
        }
    }

    static void Toggle(string path, int comp, string what)
    {
        bool on = !IsOn(comp);
        SetOn(comp, on);
        Menu.SetChecked(path, on);
        SceneView.RepaintAll();
        Debug.Log($"[DistanceShading] {what}: {(on ? "on (new far look)" : "off (old look)")}");
    }

    static bool Check(string path, int comp)
    {
        Menu.SetChecked(path, IsOn(comp));
        return true;
    }

    static void SetAll(bool on)
    {
        for (int c = -1; c < 4; c++) SetOn(c, on);
        SceneView.RepaintAll();
        Debug.Log($"[DistanceShading] all far fades {(on ? "on (default)" : "off (old look)")}");
    }

    [MenuItem(kNoise, false, 0)] static void ToggleNoise() => Toggle(kNoise, -1, "noise band limit (FbmN octaves by footprint)");
    [MenuItem(kNoise, true)] static bool CheckNoise() => Check(kNoise, -1);
    [MenuItem(kSandNormals, false, 1)] static void ToggleSandNormals() => Toggle(kSandNormals, 0, "sand normal fade");
    [MenuItem(kSandNormals, true)] static bool CheckSandNormals() => Check(kSandNormals, 0);
    [MenuItem(kCanyon, false, 2)] static void ToggleCanyon() => Toggle(kCanyon, 1, "canyon striation coverage");
    [MenuItem(kCanyon, true)] static bool CheckCanyon() => Check(kCanyon, 1);
    [MenuItem(kFrost, false, 3)] static void ToggleFrost() => Toggle(kFrost, 2, "frost dominant projection");
    [MenuItem(kFrost, true)] static bool CheckFrost() => Check(kFrost, 2);
    [MenuItem(kSkip, false, 4)] static void ToggleSkip() => Toggle(kSkip, 3, "minor projection skip");
    [MenuItem(kSkip, true)] static bool CheckSkip() => Check(kSkip, 3);
    [MenuItem(kAllOn, false, 20)] static void AllOn() => SetAll(true);
    [MenuItem(kAllOff, false, 21)] static void AllOff() => SetAll(false);
}
