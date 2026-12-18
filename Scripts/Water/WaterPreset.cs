using UnityEngine;

// Lives in its own file (not WaterBody.cs): Unity resolves a ScriptableObject asset's script by file name.
// The look of a water body. Absorption is per metre of water the view ray crosses (Beer-Lambert, per
// channel): high values give water that is clear at the shore and black in the middle.
[CreateAssetMenu(fileName = "WaterPreset", menuName = "Marching Cubes/Water Preset")]
public class WaterPreset : ScriptableObject
{
    [Tooltip("Beer-Lambert absorption per metre of water, per channel (RGB). Real water absorbs red most.")]
    public Vector3 absorption = new Vector3(0.35f, 0.08f, 0.05f);
    // LINEAR RGB (not sRGB): passed to the shaders as a raw vector. The colour of infinitely deep water is
    // deep colour = scatterColor x (ambient SH at up + sun colour x intensity x saturate(up . L)), per channel, both
    // from above and as the colour the underwater fog tends to (WaterLight.hlsl WaterDeepColor). Measured in WaterLab
    // (2026-12-15): ambient SH at up = (0.133, 0.201, 0.318), sun 1.0 at 13.6 deg elevation -> up term 0.234, so the
    // in-scatter light is about (0.367, 0.436, 0.552). A brighter sun in another scene brightens deep water in
    // proportion (physically right). The default is SurfaceLake's: deep colour ~ (0.025, 0.085, 0.07), a dark green-teal.
    [Tooltip("LINEAR RGB. Light scattered back out of deep water. Deep colour = scatterColor x (ambient SH + sun up-term), from above and as the far underwater fog. WaterLab's light is ~(0.37, 0.44, 0.55), so (0.068, 0.195, 0.127) gives a dark green-teal (0.025, 0.085, 0.07).")]
    [ColorUsage(false, true)]
    public Color scatterColor = new Color(0.068f, 0.195f, 0.127f, 1f);
    [Tooltip("Strength of the two scrolling detail normal maps (0 = mirror flat).")]
    [Range(0f, 2f)] public float normalStrength = 0.35f;
    [Tooltip("Scale on everything reflected: planar reflection, reflection probe or sky, and the sun glint.")]
    [Range(0f, 1.5f)] public float reflectionStrength = 1f;
    [Tooltip("Screen-space offset of the refracted image by the surface normal.")]
    [Range(0f, 0.1f)] public float refractionStrength = 0.025f;
    [Tooltip("Water thickness (m) over which the shoreline fades in.")]
    [Range(0.01f, 5f)] public float shoreFade = 0.6f;
    [Tooltip("World metres per repeat of the detail normal map.")]
    [Range(0.5f, 50f)] public float normalTiling = 6f;
    [Tooltip("Scroll speed of the detail normal maps (m/s).")]
    [Range(0f, 2f)] public float flowSpeed = 0.15f;
    [Tooltip("Brightness of the caustics this water casts on the terrain under it (0 = none).")]
    [Range(0f, 3f)] public float causticStrength = 1f;
    [Tooltip("Chromatic split of the caustics: red and blue sampled this fraction of a caustic tile apart (0 = off, one pattern evaluation instead of three).")]
    [Range(0f, 0.1f)] public float causticChroma = 0.012f;

    [Header("Shoreline")]
    [Tooltip("Brightness of the animated foam line where the water is under foamWidth deep (0 = none).")]
    [Range(0f, 1.5f)] public float foamStrength = 0.6f;
    [Tooltip("Water depth (m) the foam line reaches.")]
    [Range(0.02f, 0.6f)] public float foamWidth = 0.15f;
    [Tooltip("LINEAR multiplier on the water colour where it is shallow (fades out by ~1.2 m): makes the shallow edge read from a distance.")]
    [ColorUsage(false, true)]
    public Color shallowTint = new Color(1.06f, 1.10f, 1.0f, 1f);

    [Header("Turbidity (suspended particles)")]
    [Tooltip("Extinction (per metre) by suspended particles, on top of absorption. Visibility ~ 3 / (absorption + turbidity): 0.35 gives ~6 m. 0 = crystal clear.")]
    [Min(0f)] public float turbidity = 0f;
    [Tooltip("LINEAR RGB. The particles' in-scatter colour (x the in-scatter light, like scatterColor): what turbid water tends to instead of the clear deep colour.")]
    [ColorUsage(false, true)]
    public Color turbidityColor = new Color(0.10f, 0.20f, 0.14f, 1f);

    [Header("Ocean swell (large bodies; Task 12c, WaterOcean)")]
    [Tooltip("Swell height (m), crest above the flat level. 0 = off (the default: flat water, footprint mesh). Scaled down on bodies narrower than 200 m.")]
    [Min(0f)] public float swellHeight = 0f;
    [Tooltip("Wavelength (m) of the first (longest) swell wave.")]
    [Min(0.1f)] public float swellWavelength = 12f;
    [Tooltip("Domain drag: how much each wave pushes the later ones around (the original's DRAG).")]
    [Range(0f, 1f)] public float swellDrag = 0.36f;
    [Tooltip("Time speed of the first wave (each later wave is 1.07x faster).")]
    [Min(0f)] public float swellSpeed = 1.9f;
    [Tooltip("Wave iterations in the vertex stage (geometry; also the CPU SampleHeight).")]
    [Range(1, 32)] public int swellIterVertex = 12;
    [Tooltip("Wave iterations for the per-pixel normal (detail).")]
    [Range(1, 64)] public int swellIterNormal = 36;

    // Bumped on every inspector edit; WaterSystem rewrites a body's material block when it moves on, so preset
    // edits in Play mode show up live. Not serialized.
    public int Version { get; private set; }
    public void MarkChanged() => Version++;
    void OnValidate() => MarkChanged();
}
