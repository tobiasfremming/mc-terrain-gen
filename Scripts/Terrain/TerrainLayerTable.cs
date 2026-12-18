using System;
using UnityEngine;

// Terrain material stack (plan docs/superpowers/plans/2026-12-17-terrain-material-stack.md,
// Task 2): the surface layers the terrain shader samples, one row per layer,
// row i = slice i of the two texture arrays (albedo + height in alpha,
// tangent-space normal). Built and refreshed by Editor/TerrainLayerBuilder
// (menu Marching Cubes/Build/Terrain Layers) into
// Config/TerrainLayers/TerrainLayerTable.asset.
//
// Tuning fields belong to the user: the builder only ADDS missing rows and
// refreshes the source record (provider/assetId/url/license) and the arrays.
public enum TerrainLayerId { Granite = 0, Limestone = 1, Sandstone = 2, Scree = 3, Turf = 4, Snow = 5, Soil = 6 }

[CreateAssetMenu(fileName = "TerrainLayerTable", menuName = "Marching Cubes/Terrain Layer Table")]
public class TerrainLayerTable : ScriptableObject
{
    public const int MaxLayers = 16;

    [Serializable]
    public class Layer
    {
        public TerrainLayerId id;
        public string displayName;
        [Tooltip("Metres per tile of the near scale.")]
        [Min(0.1f)] public float tileMetres = 4f;
        [Range(0.05f, 1f)] public float roughness = 0.8f;
        [Tooltip("0 = no specular lobe.")]
        [Range(0f, 1f)] public float specular = 0.1f;
        [Tooltip("Multiplied by the material's _RockNormalStrength.")]
        [Range(0f, 3f)] public float normalStrength = 1f;
        [Tooltip("Height-blend band (Mishkinis): how far into the other layer's height range a transition reaches. 0.2 is the spec default.")]
        [Range(0.01f, 0.5f)] public float heightBlendDepth = 0.2f;
        [Tooltip("Share of the warm (sand-bounce) ambient this layer gets.")]
        [Range(0f, 1f)] public float warm = 0f;
        public Color tint = Color.white;

        [Header("Source (refreshed by the builder, not tuning)")]
        public string provider;
        public string assetId;
        public string url;
        public string license;
    }

    public Layer[] layers = new Layer[0];

    [Header("Scales")]
    [Tooltip("Far tile = near tile x this.")]
    [Min(1f)] public float farMultiplier = 6f;
    [Tooltip("Camera distance (m) over which the near scale fades into the far scale.")]
    public Vector2 farBlend = new Vector2(40f, 150f);
    [Tooltip("Metres of the two macro brightness/colour variation scales (procedural, no texture fetch).")]
    public Vector2 macroScales = new Vector2(80f, 400f);
    [Range(0f, 0.5f)] public float macroStrength = 0.25f;

    [Header("Arrays (built)")]
    public Texture2DArray albedoArray;
    public Texture2DArray normalArray;

    public Layer Get(TerrainLayerId id)
    {
        if (layers != null)
            foreach (var l in layers)
                if (l != null && l.id == id) return l;
        return null;
    }

    protected virtual void OnValidate() => TerrainTuning.NotifyChanged();
}
