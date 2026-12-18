using UnityEditor;
using UnityEngine;

// Debug view for "I can see the tiles" (2026-12-18 T4): overlays, on every
// layered terrain style, the grids a visible pattern could come from --
// red: the near texture tile, blue: the far tile, green: the LOD0 chunks.
// A grid that follows red/blue is texture repetition; one that follows green
// is a chunk seam (normals, LOD, meshing), not the textures. Toggle in Play or
// edit mode; it is a global keyword (SandTerrain's shader_feature, compiled on
// first use, stripped from builds), so nothing in the scene or assets changes.
public static class TerrainTileDebugMenu
{
    const string kMenu = "Marching Cubes/Debug/Terrain Tile Grid";
    const string kKeyword = "MC_TERRAIN_TILE_DEBUG", kChunk = "_MC_TerrainTileDebugChunk";

    [MenuItem(kMenu)]
    static void Toggle()
    {
        bool on = !Shader.IsKeywordEnabled(kKeyword);
        var manager = Object.FindFirstObjectByType<MCChunkManager>();
        float chunk = manager != null ? manager.ChunkWorldSize : 0f;
        Shader.SetGlobalFloat(kChunk, chunk);
        if (on) Shader.EnableKeyword(kKeyword); else Shader.DisableKeyword(kKeyword);
        Menu.SetChecked(kMenu, on);
        SceneView.RepaintAll();
        Debug.Log($"[TerrainTileDebug] {(on ? "on" : "off")}: red near tile, blue far tile, green LOD0 chunks ({(chunk > 0f ? chunk + " m" : "no chunk manager in the scene")})");
    }

    [MenuItem(kMenu, true)]
    static bool Validate()
    {
        Menu.SetChecked(kMenu, Shader.IsKeywordEnabled(kKeyword));
        return true;
    }
}
