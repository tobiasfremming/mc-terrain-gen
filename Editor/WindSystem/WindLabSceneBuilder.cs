using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scenes/WindLab.unity: a copy of GrassLab with the WindSystem and WindLab added. Run again it only adds what is missing.
public static class WindLabSceneBuilder
{
    const string kScene = "Assets/Scenes/WindLab.unity", kSource = "Assets/Scenes/GrassLab.unity";
    static readonly string[] kTrees = { "OakPlant", "TreePlant", "BanyanPlant" };

    [MenuItem("Marching Cubes/Labs/Build WindLab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        var settings = WindMapBaker.EnsureSettings();
        if (WindMapBaker.EnsureFresh(settings, out string problem) == null) { Debug.LogError("WindLab: " + problem); return; }
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) == null && !AssetDatabase.CopyAsset(kSource, kScene)) { Debug.LogError("WindLab: could not copy " + kSource); return; }
        var scene = EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single);
        settings = WindMapBaker.EnsureSettings();   // opening a scene unloads assets nothing in it uses, the one above included
        var lab = Object.FindFirstObjectByType<WindLab>();
        if (lab == null)
        {
            var go = new GameObject("Wind");
            go.AddComponent<WindSystem>();
            lab = go.AddComponent<WindLab>();
        }
        var wind = lab.GetComponent<WindSystem>();
        if (wind.settings == null) wind.settings = settings;
        if (lab.grassLab == null) lab.grassLab = Object.FindFirstObjectByType<GrassLab>();
        if (lab.trees == null)
            lab.trees = kTrees.Select(t => AssetDatabase.LoadAssetAtPath<PlantPrototypeSet>("Assets/TerrainGen/Config/Flora/Prototypes/" + t + "_Prototypes.asset")).FirstOrDefault(t => t != null);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Selection.activeGameObject = lab.gameObject;
        Debug.Log("WindLab is ready: press Play. Marching Cubes / Wind Maps shows the maps.");
    }
}
