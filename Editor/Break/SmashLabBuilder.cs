using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Marching Cubes / Labs / Build SmashLab: makes the material assets that are not there yet (Config/Break) and the scene.
public static class SmashLabBuilder
{
    const string kScene = "Assets/Scenes/SmashLab.unity", kRoot = "Assets/TerrainGen", kFolder = kRoot + "/Config/Break";

    // Existing assets are never touched: they hold your values. Only an Iron from before metal could bend gets what makes it bend.
    public static BreakMaterial[] Materials()
    {
        if (!AssetDatabase.IsValidFolder(kFolder)) AssetDatabase.CreateFolder(kRoot + "/Config", "Break"); var l = new List<BreakMaterial>(); foreach (var n in BreakMaterial.Names) { string p = kFolder + "/" + n + ".asset"; var m = AssetDatabase.LoadAssetAtPath<BreakMaterial>(p); if (m == null) { m = BreakMaterial.Make(n); AssetDatabase.CreateAsset(m, p); } else if (n == "Iron" && m.stuff.bends == 0f) { Undo.RecordObject(m, "Iron bends"); m.stuff.bends = 0.3f; m.version++; EditorUtility.SetDirty(m); } l.Add(m); } AssetDatabase.SaveAssets(); return l.ToArray();
    }
    public static Explosive[] Explosives()
    {
        Materials(); if (!AssetDatabase.IsValidFolder(kFolder + "/Explosives")) AssetDatabase.CreateFolder(kFolder, "Explosives"); var l = new List<Explosive>(); foreach (var n in Explosive.Names) { string p = kFolder + "/Explosives/" + n + ".asset"; var m = AssetDatabase.LoadAssetAtPath<Explosive>(p); if (m == null) { m = Explosive.Make(n); AssetDatabase.CreateAsset(m, p); } l.Add(m); } AssetDatabase.SaveAssets(); return l.ToArray();
    }
    [MenuItem("Marching Cubes/Labs/Build SmashLab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; } if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return; if (AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null) { Materials(); EditorSceneManager.OpenScene(kScene); Debug.Log("SmashLab is there already: press Play."); return; }
        var materials = Materials(); var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single); Camera.main.nearClipPlane = 0.05f; Camera.main.gameObject.AddComponent<GrassLabController>(); var lab = new GameObject("Smash").AddComponent<SmashLab>(); lab.materials = materials; lab.itemMaterial = CampLabBuilder.ItemMaterial();
        lab.explosives = Explosives(); lab.treeShader = AssetDatabase.LoadAssetAtPath<Shader>(kRoot + "/Shaders/Wood/Wood.shader"); lab.oak = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(kRoot + "/Config/Shrub/OakTree.asset"); lab.pine = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(kRoot + "/Config/Shrub/PineFormalUpright.asset"); lab.shader = AssetDatabase.LoadAssetAtPath<Shader>(kRoot + "/Shaders/Break/Break.shader"); lab.glassShader = AssetDatabase.LoadAssetAtPath<Shader>(kRoot + "/Shaders/Break/BreakGlass.shader"); Texture2D T(string p) => AssetDatabase.LoadAssetAtPath<Texture2D>(kRoot + "/Textures/" + p); lab.stone = T("TerrainLayers/Sources/Granite/albedo.png"); lab.stoneNormal = T("TerrainLayers/Sources/Granite/normal.png"); lab.wood = T("Shrub/Wood_Dry_Albedo.jpg"); lab.woodNormal = T("Shrub/Wood_Dry_Normal.jpg"); EditorSceneManager.SaveScene(scene, kScene); Debug.Log("SmashLab is ready: press Play.");
    }
}
