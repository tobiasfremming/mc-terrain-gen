using UnityEngine;

// A rock style at one size class, as a plant prototype set: variantCount meshes at three LODs, built
// from RockMeshBuilder (so no baking step and nothing serialised but the settings). Plugs into the
// plant scatter like any species; it has no impostor, so the scatter draws the farthest mesh LOD out
// to the species' cullDistance (PlantScatter already treats a missing impostor that way). Call
// ConfigureSpecies on the PlantSpecies that uses this set to take the class's scale and draw distances.
[CreateAssetMenu(fileName = "RockPrototypes", menuName = "Marching Cubes/Rock Prototype Set")]
public class RockPrototypeSet : PlantPrototypeSet
{
    public RockStyle style;
    public RockSizeClass sizeClass = RockSizeClass.Stone;
    [Min(1)] public int variantCount = 6;
    public uint seed = 1;

    public const int LodLevels = 3;
    public const string RockMaterialPath = "Assets/TerrainGen/Config/Rocks/Rock.mat";

    public static uint VariantSeed(uint seed, int i)
    {
        uint h = seed * 0x9E3779B1u + (uint)(i + 1) * 0x85EBCA6Bu;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
        return h;
    }

    void OnEnable() { Ensure(); }

    void OnValidate()
    {
        variantCount = Mathf.Max(1, variantCount);
        Ensure(true);
        TerrainTuning.NotifyChanged();
    }

    // Builds variants[i].lods when missing or stale. Meshes live only in memory (never saved).
    public void Ensure(bool force = false)
    {
        if ((object)style == null) return;
#if UNITY_EDITOR
        if (barkMaterial == null) barkMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(RockMaterialPath);
#endif
        leafMaterial = null;
        impostorAtlas = null; impostorMaterial = null; impostorFrames = 0;
        if (!force && !NeedsBuild()) return;

        variants = new PlantVariant[variantCount];
        float tallest = 0f;
        for (int i = 0; i < variantCount; i++)
        {
            uint s = VariantSeed(seed, i);
            var v = new PlantVariant { seed = s, lods = new Mesh[LodLevels], impostor = null };
            for (int lod = 0; lod < LodLevels; lod++)
            {
                Mesh m = RockMeshBuilder.BuildMesh(style, s, lod, sizeClass);
                m.hideFlags = HideFlags.DontSave;
                v.lods[lod] = m;
            }
            v.bounds = v.lods[0].bounds;
            tallest = Mathf.Max(tallest, v.bounds.max.y);
            variants[i] = v;
        }
        maxHeight = tallest;
        lodTriangles = new int[LodLevels];
        for (int lod = 0; lod < LodLevels; lod++)
            for (int i = 0; i < variantCount; i++) lodTriangles[lod] += variants[i].lods[lod].triangles.Length / 3;
        lod0TrianglesPerVariant = lodTriangles[0] / variantCount;
    }

    // Where Rock.shader's dither fade ends (the draw distance), or 0 for no fade (boulders and blocks).
    public override float FadeEnd => RockSizeClassInfo.HasFade(sizeClass) ? RockSizeClassInfo.DrawDistance(sizeClass) : 0f;

    bool NeedsBuild()
    {
        if (variants == null || variants.Length != variantCount) return true;
        for (int i = 0; i < variants.Length; i++)
        {
            var v = variants[i];
            if (v == null || v.lods == null || v.lods.Length != LodLevels) return true;
            for (int l = 0; l < LodLevels; l++) if (v.lods[l] == null) return true;
        }
        return false;
    }

    // Sets the species' scale range and draw distances from the size class. Everything else (perPlot,
    // upness, biome) stays the caller's. cullDistance is the class draw distance; with no impostor the
    // scatter draws mesh LODs out to it. Every class uses LOD 0/1/2, switching at the distances where the
    // class's mean rock drops below 6 % / 2 % of the screen height (RockSizeClassInfo.LodDistances).
    public void ConfigureSpecies(PlantSpecies sp)
    {
        sp.prototypes = this;
        float draw = RockSizeClassInfo.DrawDistance(sizeClass);
        sp.scaleRange = RockSizeClassInfo.ScaleRange(sizeClass);   // SizeRange is a diameter; the mesh radius is 1
        sp.cullDistance = draw;
        sp.impostorDistance = draw;
        sp.sink = 0.05f;
        sp.useLod = true;
        RockSizeClassInfo.LodDistances(sizeClass, out sp.lod1Distance, out sp.lod2Distance);
        sp.Validate();
    }
}
