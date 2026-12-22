using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Scenes/SkyLab.unity: a copy of WindLab with the sky, SkyLab and the lab's own post volume added. Run again it only adds what is missing.
public static class SkyLabSceneBuilder
{
    const string kScene = "Assets/Scenes/SkyLab.unity", kSource = "Assets/Scenes/WindLab.unity",
        kFolder = "Assets/TerrainGen/Config/Sky/", kSky = kFolder + "Sky.asset", kPost = kFolder + "SkyLabPost.asset", kWind = kFolder + "SkyLabWind.asset";
    // Unity's ACES curve reaches the original's curve (Image.glsl) at 1 / 0.6 of its input; the sky is scaled by about 0.306 so that the noon sun is 1.4.
    const float kExposure = 2.45f;

    [MenuItem("Marching Cubes/Sky Lab")]
    public static void Build()
    {
        if (Application.isPlaying) { Debug.LogWarning("Leave Play mode first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(kScene) == null && !AssetDatabase.CopyAsset(kSource, kScene)) { Debug.LogError("SkyLab: could not copy " + kSource + " (Marching Cubes / Labs / Build WindLab makes it)."); return; }
        var scene = EditorSceneManager.OpenScene(kScene, OpenSceneMode.Single);
        bool changed = false;

        var lab = Object.FindFirstObjectByType<SkyLab>();
        if (lab == null)
        {
            lab = new GameObject("Sky").AddComponent<SkyLab>();
            var wind = Object.FindFirstObjectByType<WindSystem>();
            if (wind != null) wind.settings = Wind(wind.settings);
            var land = Object.FindFirstObjectByType<WindLab>();
            if (land != null) land.treeSpacing = 30f;   // room to see the sky between them
            changed = true;
        }
        var sky = lab.GetComponent<SkySystem>();
        if (sky.settings == null) { sky.settings = Settings(); changed = true; }
        if (Object.FindFirstObjectByType<Volume>() == null)
        {
            var v = new GameObject("Sky Post").AddComponent<Volume>();
            v.isGlobal = true; v.priority = 10f; v.sharedProfile = Post();
            changed = true;
        }
        var cam = Camera.main;
        var data = cam != null ? cam.GetUniversalAdditionalCameraData() : null;
        if (data != null && !(data.renderPostProcessing && data.dithering)) { data.renderPostProcessing = data.dithering = true; changed = true; }   // a dark sky shows 8 bit steps

        if (changed) { EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene); }
        Selection.activeGameObject = lab.gameObject;
        Debug.Log("SkyLab is ready: press Play.");
    }

    public static SkySettings Settings()
    {
        var s = AssetDatabase.LoadAssetAtPath<SkySettings>(kSky);
        if (s == null)
        {
            s = ScriptableObject.CreateInstance<SkySettings>();
            s.air.worldEnd = 2200f; s.air.hazeDistanceScale = 10f;   // WindLab's hills end there
            AssetDatabase.CreateAsset(s, kSky);
        }
        const string dir = SkySettings.ShaderFolder;
        if (s.atmosphere.compute == null) s.atmosphere.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(dir + "SkyAtmosphere.compute");
        if (s.atmosphere.background == null) s.atmosphere.background = AssetDatabase.LoadAssetAtPath<Shader>(dir + "SkyBackground.shader");
        s.FindShaders();
        EditorUtility.SetDirty(s); AssetDatabase.SaveAssetIfDirty(s);
        return s;
    }

    // WindLab's wind and map at a place with an open horizon: a low plain 4 km from the coast, the game's mountains on it as low hills.
    static WindSystemSettings Wind(WindSystemSettings like)
    {
        var w = AssetDatabase.LoadAssetAtPath<WindSystemSettings>(kWind);
        if (w != null || like == null) return w != null ? w : like;
        w = Object.Instantiate(like);
        w.position = new Vector2(0.671f, 0.6167f); w.detailScale = 0.1f;
        AssetDatabase.CreateAsset(w, kWind);
        return w;
    }

    static VolumeProfile Post()
    {
        var p = AssetDatabase.LoadAssetAtPath<VolumeProfile>(kPost);
        if (p != null) return p;
        p = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(p, kPost);
        var tone = p.Add<Tonemapping>(); tone.mode.Override(TonemappingMode.ACES);
        var grade = p.Add<ColorAdjustments>(); grade.postExposure.Override(kExposure);
        foreach (var c in p.components) { c.name = c.GetType().Name; AssetDatabase.AddObjectToAsset(c, p); }
        EditorUtility.SetDirty(p); AssetDatabase.SaveAssetIfDirty(p);
        return p;
    }
}
