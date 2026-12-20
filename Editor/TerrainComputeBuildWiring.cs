using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

// The Editor loads MCChunkManager's optional compute shaders from their default
// paths when a scene leaves them unset; a player cannot. Without
// styleMaskCompute every GPU-meshed chunk gets mask 0 there and draws with the
// world's union material, so per-chunk materials would be lost in builds only.
// This fills the references in the built copy of each scene; the scene asset is
// not touched.
public class TerrainComputeBuildWiring : IProcessSceneWithReport
{
    public int callbackOrder => 0;

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null) return; // entering Play: the Editor's own fallback applies
        foreach (var root in scene.GetRootGameObjects())
            foreach (var mgr in root.GetComponentsInChildren<MCChunkManager>(true))
                if (Assign(mgr)) Debug.Log($"[TerrainComputeBuildWiring] {scene.name}/{mgr.name}: default compute shaders assigned for the build");
    }

    // True when a reference was filled. A manager that does not mesh on the GPU needs none.
    public static bool Assign(MCChunkManager mgr)
    {
        if (mgr.meshCompute == null) return false;
        bool changed = false;
        if (mgr.styleMaskCompute == null && mgr.styleMaterials == MCChunkManager.StyleMaterialMode.PerChunk)
            changed |= Load(ref mgr.styleMaskCompute, MCChunkManager.StyleMaskComputePath);
        if (mgr.arenaCompute == null && mgr.vertexPulling)
            changed |= Load(ref mgr.arenaCompute, MCChunkManager.ArenaComputePath);
        return changed;
    }

    static bool Load(ref ComputeShader cs, string path)
    {
        cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
        if (cs == null) throw new BuildFailedException($"Terrain compute shader missing: {path}");
        return true;
    }
}
