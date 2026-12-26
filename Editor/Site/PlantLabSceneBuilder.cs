using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scenes/PlantLab.unity: a piece of the generated world with its plants. Run again it only opens the scene.
public static class PlantLabSceneBuilder
{
    const string kScene = "Assets/Scenes/PlantLab.unity";
    [MenuItem("Marching Cubes/Plant Lab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; } if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return; PlantNeedsBuilder.Ensure(); if (AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null) { EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single); return; }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single); var cam = Camera.main; cam.nearClipPlane = 0.1f; cam.farClipPlane = 4000f; cam.fieldOfView = 65f; var sun = Object.FindFirstObjectByType<Light>(); if (sun != null) { sun.transform.rotation = Quaternion.Euler(42f, -35f, 0f); sun.shadows = LightShadows.Soft; }
        new GameObject("Plant Lab").AddComponent<PlantLab>(); EditorSceneManager.SaveScene(scene, kScene); Debug.Log("PlantLab is ready: press Play.");
    }
}
