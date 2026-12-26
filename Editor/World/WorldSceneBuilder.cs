using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Scenes/World.unity: the generated world, to walk in, under World Lab's sky and wind. Run again it only adds what is missing.
public static class WorldSceneBuilder
{
    const string kScene = "Assets/Scenes/World.unity", kPost = "Assets/TerrainGen/Config/Sky/SkyLabPost.asset";
    [MenuItem("Marching Cubes/World")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; } if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        bool made = AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null, changed = !made; var scene = made ? EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single) : EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        var wind = WorldLabSceneBuilder.Wind(); var sky = WorldLabSceneBuilder.Sky(); if (wind == null || sky == null) return;
        var cam = Camera.main; if (cam == null) { Debug.LogError("World: the scene has no main camera."); return; } if (!made) { cam.nearClipPlane = 0.1f; cam.fieldOfView = 65f; } var data = cam.GetUniversalAdditionalCameraData(); if (!(data.renderPostProcessing && data.dithering)) { data.renderPostProcessing = data.dithering = true; changed = true; }
        if (Object.FindFirstObjectByType<WorldScene>() == null) { new GameObject("World").AddComponent<WorldScene>(); changed = true; }
        if (Object.FindFirstObjectByType<WindSystem>() == null) { new GameObject("Wind").AddComponent<WindSystem>().settings = wind; changed = true; }
        if (Object.FindFirstObjectByType<SkyLab>() == null)
        {
            var above = new GameObject("Sky").AddComponent<SkyLab>(); above.startPreset = above.presets.Length - 1; above.showPanel = false; var system = above.GetComponent<SkySystem>(); system.settings = sky; system.sunLight = Object.FindFirstObjectByType<Light>(); changed = true;      // the last preset: the world's own weather
        }
        if (Object.FindFirstObjectByType<Volume>() == null)
        {
            var post = AssetDatabase.LoadAssetAtPath<VolumeProfile>(kPost); if (post != null) { var v = new GameObject("Sky Post").AddComponent<Volume>(); v.isGlobal = true; v.priority = 10f; v.sharedProfile = post; changed = true; } else Debug.LogWarning("World: " + kPost + " is missing (Marching Cubes / Sky Lab makes it), so the picture is not graded as in SkyLab.");
        }
        if (changed) { EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene, kScene); } Debug.Log("World is ready: press Play.");
    }
}
