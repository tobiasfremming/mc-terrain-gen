using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scenes/CampLab.unity: items, hands and the stand-in fire by themselves. The real place for them is FlameLab.
public static class CampLabBuilder
{
    const string kScene = "Assets/Scenes/CampLab.unity", kFolder = "Assets/TerrainGen/Config/Items", kMaterial = kFolder + "/Item.mat";

    public static Material ItemMaterial()
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(kMaterial); if (m != null) return m;
        if (!AssetDatabase.IsValidFolder(kFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "Items"); m = new Material(Shader.Find("MarchingCubes/Item")); AssetDatabase.CreateAsset(m, kMaterial); return m;
    }

    [MenuItem("Marching Cubes/Labs/Build CampLab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null) { EditorSceneManager.OpenScene(kScene); Debug.Log("CampLab is there already: press Play."); return; }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single); var cam = Camera.main; cam.nearClipPlane = 0.05f; cam.gameObject.AddComponent<GrassLabController>();
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional) { l.shadows = LightShadows.Soft; l.transform.rotation = Quaternion.Euler(38f, -35f, 0f); }
        var lab = new GameObject("Camp").AddComponent<CampLab>(); lab.ownLand = true; lab.material = ItemMaterial(); EditorSceneManager.SaveScene(scene, kScene); Debug.Log("CampLab is ready: press Play.");
    }
}
