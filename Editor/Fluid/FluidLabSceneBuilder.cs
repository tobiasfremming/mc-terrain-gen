using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scenes/FluidLab.unity: a camera and the FluidLab. Run again it opens the scene and only adds what is missing.
public static class FluidLabSceneBuilder
{
    const string kScene = "Assets/Scenes/FluidLab.unity";

    [MenuItem("Marching Cubes/Labs/Build FluidLab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        bool made = AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null;
        var scene = made ? EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single) : EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        var lab = Object.FindFirstObjectByType<FluidLab>();
        if (lab == null) lab = new GameObject("Fluid Lab").AddComponent<FluidLab>();
        if (lab.fluid == null) lab.fluid = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/Fluid2D.compute");
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, kScene);
        Selection.activeGameObject = lab.gameObject;
        Debug.Log("FluidLab is ready: press Play.");
    }
}
