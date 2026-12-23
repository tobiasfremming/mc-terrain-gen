using UnityEngine;
using UnityEngine.Rendering;

// Everything tunable about the sky (Config/Sky/Sky.asset). One block per part, each in its own file; defaults are the prototype's constants.
[CreateAssetMenu(menuName = "Marching Cubes/Sky Settings")]
public class SkySettings : ScriptableObject
{
    public SkyAtmosphereSettings atmosphere = new SkyAtmosphereSettings();
    public SkyCloudSettings clouds = new SkyCloudSettings();
    public SkyAuroraSettings aurora = new SkyAuroraSettings();
    public SkyWeatherSettings weather = new SkyWeatherSettings();
    public SkyAirSettings air = new SkyAirSettings();

    [Tooltip("Tone curve and post exposure the sky is made for. SkySystem lays it over the scene's own while there is a sky, unless the scene has it already.")]
    public VolumeProfile post;

    [Tooltip("Every shader of Shaders/Sky, for the parts SkySystem makes by name. Filled by itself in the Editor.")]
    public Object[] shaders;

#if UNITY_EDITOR
    public const string ShaderFolder = "Assets/TerrainGen/Shaders/Sky/", PostProfile = "Assets/TerrainGen/Config/Sky/SkyLabPost.asset";

    public void FindShaders()
    {
        var found = new System.Collections.Generic.List<Object>();
        foreach (string file in System.IO.Directory.GetFiles(ShaderFolder))
        {
            if (!file.EndsWith(".compute") && !file.EndsWith(".shader")) continue;
            var o = UnityEditor.AssetDatabase.LoadMainAssetAtPath(file.Replace('\\', '/'));
            if (o != null) found.Add(o);
        }
        bool same = shaders != null && shaders.Length == found.Count;
        for (int i = 0; same && i < found.Count; i++) same = shaders[i] == found[i];
        if (same) return;
        shaders = found.ToArray();
        UnityEditor.EditorUtility.SetDirty(this);
    }
#endif
}
