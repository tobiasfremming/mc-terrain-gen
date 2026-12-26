using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scenes/FlameLab.unity: a camera, a light and the FlameLab. Run again it opens the scene and only adds what is missing.
public static class FlameLabSceneBuilder
{
    const string kScene = "Assets/Scenes/FlameLab.unity", kShaders = "Assets/TerrainGen/Shaders/Fire/";

    [MenuItem("Marching Cubes/Labs/Build FlameLab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        bool made = AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null;
        var scene = made ? EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single) : EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        var lab = Object.FindFirstObjectByType<FlameLab>(); if (lab == null) lab = new GameObject("Flame Lab").AddComponent<FlameLab>();
        if (lab.fluid == null) lab.fluid = AssetDatabase.LoadAssetAtPath<ComputeShader>(kShaders + "FireFluid3D.compute");
        if (lab.march == null) lab.march = AssetDatabase.LoadAssetAtPath<ComputeShader>(kShaders + "FireMarch.compute");
        if (lab.composite == null) lab.composite = AssetDatabase.LoadAssetAtPath<Shader>(kShaders + "FireComposite.shader");
        EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene, kScene); Selection.activeGameObject = lab.gameObject;
        Debug.Log("FlameLab is ready: press Play.");
    }
}
