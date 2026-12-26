using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Scenes/WorldLab.unity: the generated world with SkyLab's sky, weather and snow. Run again it only adds what is missing.
public static class WorldLabSceneBuilder
{
    const string kScene = "Assets/Scenes/WorldLab.unity", kFolder = "Assets/TerrainGen/Config/WorldLab/", kWorld = kFolder + "World.bytes", kWeather = kFolder + "Weather.bytes", kSights = kFolder + "Places.txt",
        kWind = kFolder + "WorldLabWind.asset", kSky = kFolder + "WorldLabSky.asset", kPost = "Assets/TerrainGen/Config/Sky/SkyLabPost.asset", kShaders = "Assets/TerrainGen/Shaders/WorldLab/";

    [MenuItem("Marching Cubes/World Lab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!File.Exists(kWorld) || !File.Exists(kWeather)) { Debug.LogError("WorldLab: " + kWorld + " or " + kWeather + " is missing. Marching Cubes / World Build makes them."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        var wind = Wind(); var sky = SkyLabSceneBuilder.Settings(); if (wind == null || sky == null) return;
        bool made = AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) != null;
        var scene = made ? EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single) : EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        wind = Wind(); sky = Sky();     // opening a scene unloads assets nothing in it uses

        var cam = Camera.main; if (cam == null) { cam = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>(); cam.gameObject.AddComponent<AudioListener>(); }
        if (!made) { cam.nearClipPlane = 0.3f; cam.farClipPlane = 130000f; cam.fieldOfView = 60f; }
        var data = cam.GetUniversalAdditionalCameraData(); data.renderPostProcessing = data.dithering = true;
        if (cam.GetComponent<WorldLabCamera>() == null) cam.gameObject.AddComponent<WorldLabCamera>();

        var lab = Object.FindFirstObjectByType<WorldLab>();
        if (lab == null)
        {
            lab = new GameObject("World").AddComponent<WorldLab>();
            lab.places = Places();
        }
        if (lab.world == null) lab.world = AssetDatabase.LoadAssetAtPath<TextAsset>(kWorld);
        if (lab.sights == null) lab.sights = AssetDatabase.LoadAssetAtPath<TextAsset>(kSights);
        if (lab.tiles == null) lab.tiles = AssetDatabase.LoadAssetAtPath<ComputeShader>(kShaders + "WorldTiles.compute");
        if (lab.landShader == null) lab.landShader = AssetDatabase.LoadAssetAtPath<Shader>(kShaders + "WorldLand.shader");
        if (lab.seaShader == null) lab.seaShader = AssetDatabase.LoadAssetAtPath<Shader>(kShaders + "WorldSea.shader");

        var blows = Object.FindFirstObjectByType<WindSystem>(); if (blows == null) blows = new GameObject("Wind").AddComponent<WindSystem>();
        if (blows.settings == null) blows.settings = wind;
        var above = Object.FindFirstObjectByType<SkyLab>();
        if (above == null) { above = new GameObject("Sky").AddComponent<SkyLab>(); above.startPreset = above.presets.Length - 1; }      // the last: the world's own weather
        var system = above.GetComponent<SkySystem>(); if (system.settings == null) system.settings = sky;
        if (system.sunLight == null) system.sunLight = Object.FindFirstObjectByType<Light>();
        if (Object.FindFirstObjectByType<Volume>() == null)
        {
            var post = AssetDatabase.LoadAssetAtPath<VolumeProfile>(kPost);
            if (post != null) { var v = new GameObject("Sky Post").AddComponent<Volume>(); v.isGlobal = true; v.priority = 10f; v.sharedProfile = post; }
            else Debug.LogWarning("WorldLab: " + kPost + " is missing (Marching Cubes / Sky Lab makes it), so the picture is not graded as in SkyLab.");
        }
        EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene, kScene);
        Selection.activeGameObject = lab.gameObject;
        Debug.Log("WorldLab is ready: press Play.");
    }

    static WorldLab.Place[] Places() => new[]
    {
        new WorldLab.Place { name = "Red canyon", at = new Vector2(0.6412f, 0.7727f), up = 350f },
        new WorldLab.Place { name = "Mountain lake", at = new Vector2(0.652f, 0.779f), up = 900f },
        new WorldLab.Place { name = "Highest peak", at = new Vector2(0.8904f, 0.6924f), up = 700f },
        new WorldLab.Place { name = "Volcano", at = new Vector2(0.9014f, 0.3609f), up = 700f },
        new WorldLab.Place { name = "Great river", at = new Vector2(0.133f, 0.548f), up = 500f },
        new WorldLab.Place { name = "River delta", at = new Vector2(0.185f, 0.573f), up = 600f },
        new WorldLab.Place { name = "South coast", at = new Vector2(0.411f, 0.115f), up = 500f },
        new WorldLab.Place { name = "Polar ice", at = new Vector2(0.6207f, 0.9847f), up = 500f },
    };

    // SkyLab's sky with a far horizon: an asset of its own, so "save as default" here leaves SkyLab alone
    internal static SkySettings Sky()
    {
        var s = AssetDatabase.LoadAssetAtPath<SkySettings>(kSky); if (s != null) return s;
        s = Object.Instantiate(SkyLabSceneBuilder.Settings()); s.air.worldEnd = 62000f; s.air.hazeDistanceScale = 1f; AssetDatabase.CreateAsset(s, kSky); return s;
    }

    // SkyLab's weather over this world's climate. The saved map carries the hash of the World Domain settings, or WindSystem would simulate the old world instead.
    internal static WindSystemSettings Wind()
    {
        var like = WindMapBaker.EnsureSettings(); if (like == null || like.worldDomain == null) { Debug.LogError("WorldLab: Config/WindSystem/WindSystem.asset has no World Domain settings."); return null; }
        var map = WindMapData.FromBytes(File.ReadAllBytes(kWeather)); if (map == null) { Debug.LogError("WorldLab: " + kWeather + " cannot be read."); return null; }
        int hash = WindMapData.HashOf(like.worldDomain);
        if (map.settingsHash != hash) { map.settingsHash = hash; File.WriteAllBytes(kWeather, map.ToBytes()); AssetDatabase.ImportAsset(kWeather); }
        var w = AssetDatabase.LoadAssetAtPath<WindSystemSettings>(kWind);
        if (w == null)
        {
            w = Object.Instantiate(like); w.detailTerrain = null; w.position = new Vector2(0.6f, 0.7f); w.wind.elevationMetresPerUnit = 10000f; w.wind.scaleElevationWithMap = false;
            AssetDatabase.CreateAsset(w, kWind);
        }
        var head = File.ReadAllBytes(kWorld); float high = System.BitConverter.ToInt32(head, 8) * System.BitConverter.ToSingle(head, 12) / 1000f; if (w.wind.mapHeightKm != high) { w.wind.mapHeightKm = high; EditorUtility.SetDirty(w); AssetDatabase.SaveAssetIfDirty(w); }      // the world may have got another size
        if (w.mapData == null || AssetDatabase.GetAssetPath(w.mapData) != kWeather) { w.mapData = AssetDatabase.LoadAssetAtPath<TextAsset>(kWeather); EditorUtility.SetDirty(w); AssetDatabase.SaveAssetIfDirty(w); }
        return w;
    }
}
