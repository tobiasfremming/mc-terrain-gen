using UnityEditor;
using UnityEngine;

// Creates the eight RockStyle assets from the design table and Rock.mat if they are missing. Never
// overwrites an existing one: the user tunes them.
public static class RockAssetBuilder
{
    const string kFolder = "Assets/TerrainGen/Config/Rocks/Styles";

    [MenuItem("Marching Cubes/Build/Rock Assets")]
    public static void Build()
    {
        EnsureFolder("Assets/TerrainGen/Config", "Rocks");
        EnsureFolder("Assets/TerrainGen/Config/Rocks", "Styles");
        int made = 0;
        foreach (string n in RockStylePresets.Names)
        {
            string path = kFolder + "/" + n + ".asset";
            if (AssetDatabase.LoadAssetAtPath<RockStyle>(path) != null) continue;
            var s = RockStylePresets.Create(n);
            AssetDatabase.CreateAsset(s, path);
            made++;
        }
        bool madeMat = BuildMaterial();
        AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
        int sets = BuildPrototypeSets();
        AssetDatabase.SaveAssets();
        Debug.Log("Rock assets: " + made + " style(s) created in " + kFolder + (madeMat ? ", Rock.mat created" : "") + ", " + sets + " prototype set(s) created" +
                  " (existing ones left alone).");
    }

    const string kSetFolder = "Assets/TerrainGen/Config/Rocks/Sets";

    // One RockPrototypeSet per style and size class (Styles/X.asset -> Sets/X_Pebble.asset ...). Meshes are built in
    // memory by the set, so these assets hold only settings. Existing ones are left alone.
    public static int BuildPrototypeSets()
    {
        EnsureFolder("Assets/TerrainGen/Config/Rocks", "Sets");
        var mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        int made = 0;
        foreach (string n in RockStylePresets.Names)
        {
            var style = AssetDatabase.LoadAssetAtPath<RockStyle>(kFolder + "/" + n + ".asset");
            if (style == null) continue;
            foreach (RockSizeClass c in System.Enum.GetValues(typeof(RockSizeClass)))
            {
                string path = kSetFolder + "/" + n + "_" + c + ".asset";
                if (AssetDatabase.LoadAssetAtPath<RockPrototypeSet>(path) != null) continue;
                var set = ScriptableObject.CreateInstance<RockPrototypeSet>();
                set.style = style; set.sizeClass = c; set.seed = StableHash(n) ^ (uint)((int)c * 7919 + 1);
                set.barkMaterial = mat;
                AssetDatabase.CreateAsset(set, path);
                made++;
            }
        }
        return made;
    }

    static uint StableHash(string s) { uint h = 2166136261u; foreach (char ch in s) h = (h ^ ch) * 16777619u; return h; }

    public const string MaterialPath = "Assets/TerrainGen/Config/Rocks/Rock.mat";
    const string kRockShader = "MarchingCubes/Rock";
    const string kTerrainShader = "MarchingCubes/Sand Terrain";
    const string kTerrainMaterial = "Assets/TerrainGen/Shaders/MarchingCubes_Sand Terrain.mat";

    // Rock.mat on MarchingCubes/Rock, GPU instancing on (RenderMeshInstanced needs it). The terrain-style
    // properties start as copies of the terrain material's values, so rocks match the ground's palette.
    // Returns true when it created the material; an existing one keeps every value except that GPU instancing is
    // switched on if it was off (a Rock.mat made before enableInstancing was set stayed off); nothing else is touched.
    public static bool BuildMaterial()
    {
        EnsureFolder("Assets/TerrainGen/Config", "Rocks");
        var existing = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (existing != null)
        {
            if (!existing.enableInstancing)
            {
                existing.enableInstancing = true;
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssets();
            }
            return false;
        }
        Shader sh = Shader.Find(kRockShader);
        if (sh == null) { Debug.LogError("Rock assets: shader " + kRockShader + " not found; Rock.mat not created."); return false; }
        var mat = new Material(sh) { name = "Rock", enableInstancing = true };
        Material terrain = AssetDatabase.LoadAssetAtPath<Material>(kTerrainMaterial);
        if (terrain == null || terrain.shader == null || terrain.shader.name != kTerrainShader) terrain = FindTerrainMaterial();
        if (terrain != null) mat.CopyMatchingPropertiesFromMaterial(terrain);
        AssetDatabase.CreateAsset(mat, MaterialPath);
        return true;
    }

    static Material FindTerrainMaterial()
    {
        foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets/TerrainGen" }))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            if (m != null && m.shader != null && m.shader.name == kTerrainShader) return m;
        }
        return null;
    }

    static void EnsureFolder(string parent, string child)
    {
        if (!AssetDatabase.IsValidFolder(parent + "/" + child)) AssetDatabase.CreateFolder(parent, child);
    }
}
