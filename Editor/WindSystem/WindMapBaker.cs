using System.IO;
using UnityEditor;
using UnityEngine;

// Creates the wind's asset and saves the settled World Domain map beside it, so Play does not have to simulate it.
// The map file is derived (5 MB) and not in git.
public static class WindMapBaker
{
    public const string kFolder = "Assets/TerrainGen/Config/WindSystem";
    public const string kSettingsPath = kFolder + "/WindSystem.asset";
    public const string kMapPath = kFolder + "/WorldMap.bytes";
    const string kWorldDomainPath = "Assets/TerrainGen/Config/WorldDomain.asset";
    const string kDetailPath = "Assets/TerrainGen/Config/MountainField.asset";

    public static WindSystemSettings EnsureSettings()
    {
        var s = AssetDatabase.LoadAssetAtPath<WindSystemSettings>(kSettingsPath);
        if (s != null) return s;
        if (!AssetDatabase.IsValidFolder(kFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "WindSystem");
        s = ScriptableObject.CreateInstance<WindSystemSettings>();
        s.worldDomain = AssetDatabase.LoadAssetAtPath<WorldDomainSettings>(kWorldDomainPath);
        s.detailTerrain = AssetDatabase.LoadAssetAtPath<DensityField>(kDetailPath);
        AssetDatabase.CreateAsset(s, kSettingsPath);
        AssetDatabase.SaveAssets();
        return s;
    }

    // The map for these settings; simulated and saved first if the saved one is missing or was made with other World Domain settings.
    public static WindMapData EnsureFresh(WindSystemSettings s, out string problem)
    {
        problem = null;
        if (s == null || s.worldDomain == null) { problem = "No World Domain settings assigned."; return null; }
        int hash = WindMapData.HashOf(s.worldDomain);
        var saved = s.mapData != null ? WindMapData.FromBytes(s.mapData.bytes) : null;
        if (saved != null && saved.settingsHash == hash) return saved;
        try
        {
            EditorUtility.DisplayProgressBar("Wind", "Simulating World Domain once (saved afterwards)...", 0.5f);
            var maps = WorldDomainSimulator.Generate(s.worldDomain);
            if (maps == null) { problem = "World Domain could not be generated (is its compute shader assigned?)."; return null; }
            var data = WindMapData.FromMaps(maps, s.worldDomain);
            string path = s.mapData != null ? AssetDatabase.GetAssetPath(s.mapData) : kMapPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, data.ToBytes());
            AssetDatabase.ImportAsset(path);
            if (s.mapData == null)
            {
                s.mapData = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                EditorUtility.SetDirty(s);
                AssetDatabase.SaveAssetIfDirty(s);
            }
            return data;
        }
        finally { EditorUtility.ClearProgressBar(); }
    }
}
