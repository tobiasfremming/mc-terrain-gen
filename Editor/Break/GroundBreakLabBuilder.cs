using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scenes/GroundBreakLab.unity: a camera, a light and the patch of ground. Is it there already, it is only opened.
public static class GroundBreakLabBuilder
{
    const string kScene = "Assets/Scenes/GroundBreakLab.unity";

    [MenuItem("Marching Cubes/Labs/Build GroundBreakLab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null) { EditorSceneManager.OpenScene(kScene); Debug.Log("GroundBreakLab is there already: press Play."); return; }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single); var cam = Camera.main; cam.nearClipPlane = 0.05f; cam.gameObject.AddComponent<GrassLabController>();
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional) { l.shadows = LightShadows.Soft; l.transform.rotation = Quaternion.Euler(38f, -35f, 0f); }
        var o = new GameObject("Ground Break Lab"); var p = o.AddComponent<GroundPatch>(); p.shader = Shader.Find("MarchingCubes/Ground Patch"); o.AddComponent<GroundBreakLab>(); EditorSceneManager.SaveScene(scene, kScene); Debug.Log("GroundBreakLab is ready: press Play.");
    }

    // For another lab: the patch by itself, 60 m to the side of the scene's middle
    [MenuItem("Marching Cubes/Labs/Add Ground Patch To Scene")]
    public static void Add() { var o = new GameObject("Ground Patch"); o.transform.position = new Vector3(0f, 0f, 60f); o.AddComponent<GroundPatch>().shader = Shader.Find("MarchingCubes/Ground Patch"); Undo.RegisterCreatedObjectUndo(o, "Ground patch"); Selection.activeGameObject = o; }
}
