using UnityEngine;

public enum RockBreaks { Flakes, Crumbles }

// How a kind of stone breaks and what it looks like. GroundType says how hard a ground is; hardness does not say this: granite is the hardest and gives no flakes.
// The four are in Resources/Stone. STONE.md.
[CreateAssetMenu(menuName = "Marching Cubes/Rock Kind", fileName = "Rock")]
public sealed class RockKind : ScriptableObject
{
    public string displayName = "stone";
    [Tooltip("Flakes: a blow near an edge takes off a sharp flake. Crumbles: only grains and a small hollow.")] public RockBreaks breaks = RockBreaks.Crumbles;
    [Range(0f, 1f), Tooltip("How well it serves as the hammer: 1 granite, 0.4 sandstone.")] public float hammer = 1f;
    [Range(0f, 1f), Tooltip("How sharp its finest edge gets: 1 flint.")] public float sharp = 0f;
    [Range(0f, 1f), Tooltip("How long an edge of it lasts: 1 flint.")] public float lasts = 0.5f;
    [Min(0.1f), Tooltip("Times the force that flint needs.")] public float tough = 1f;
    [Tooltip("kg/m3")] public float density = 2600f;
    [Range(0f, 0.0004f), Tooltip("m: height of the rings on a broken face.")] public float rings = 0.00014f;
    [Tooltip("Shape of the loose stones, one of RockStylePresets; and how flat they are.")] public string style = "WindRounded"; [Range(0.2f, 1f)] public float flat = 0.6f, narrow = 0.8f;

    [Header("Look")]
    [Tooltip("The old outside.")] public Color skin = new Color(0.5f, 0.48f, 0.45f);
    public Color skinSpots = new Color(0.4f, 0.38f, 0.36f);
    [Tooltip("A broken face.")] public Color inside = new Color(0.5f, 0.5f, 0.5f);
    public Color insideSpots = new Color(0.3f, 0.3f, 0.3f);
    [Tooltip("m: how deep the old outside goes into the stone.")] public float skinDeep = 0.0008f;
    [Tooltip("m: size of its grains; 0: none to be seen.")] public float grain = 0.001f;
    [Range(0f, 1f)] public float grainShows = 0.5f;
    [Tooltip("m: thickness of its layers; 0: none.")] public float layers = 0f;
    [Range(0f, 1f)] public float skinSmooth = 0.15f, insideSmooth = 0.3f;

    public static readonly string[] Names = { "Flint", "Basalt", "Granite", "Sandstone" };
    static readonly System.Collections.Generic.Dictionary<string, RockKind> s_all = new System.Collections.Generic.Dictionary<string, RockKind>();
    public static RockKind Of(string name) { if (s_all.TryGetValue(name, out var k) && k != null) return k; k = Resources.Load<RockKind>("Stone/" + name); if (k == null) { Debug.LogWarning("RockKind: Resources/Stone/" + name + ".asset is missing."); k = CreateInstance<RockKind>(); } return s_all[name] = k; }

    Material _material;
    public Material Material
    {
        get
        {
            if (_material != null) return _material; var s = Shader.Find("MarchingCubes/Stone"); _material = new Material(s != null ? s : Shader.Find("Universal Render Pipeline/Lit")) { name = "Stone " + displayName, hideFlags = HideFlags.HideAndDontSave }; Paint(); return _material;
        }
    }
    void Paint()
    {
        _material.SetColor("_Skin", skin); _material.SetColor("_SkinSpots", skinSpots); _material.SetColor("_Inside", inside); _material.SetColor("_InsideSpots", insideSpots);
        _material.SetVector("_StoneGrain", new Vector4(grain > 0f ? 1f / grain : 0f, grainShows, layers > 0f ? 1f / layers : 0f, Mathf.Max(skinDeep, 1e-5f))); _material.SetVector("_StoneSmooth", new Vector4(skinSmooth, insideSmooth, 0f, 0f));
    }
    void OnValidate() { if (_material != null) Paint(); }      // tuned in the Inspector while playing
}
