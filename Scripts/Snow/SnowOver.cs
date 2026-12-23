using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The snow on the generated terrain: its chunks drawn once more, right after themselves, with Shaders/Snow/SnowTerrain.shader. Only while snow lies.
sealed class SnowOver
{
    readonly Material _pulled, _meshed;
    readonly TerrainMeshes _meshes = new TerrainMeshes();

    public SnowOver(Shader shader)
    {
        if (shader == null) return;
        _pulled = new Material(shader) { name = "Snow on terrain, pulled", hideFlags = HideFlags.HideAndDontSave }; _pulled.EnableKeyword("MC_TERRAIN_PULLED");
        _meshed = new Material(shader) { name = "Snow on terrain", hideFlags = HideFlags.HideAndDontSave };
        TerrainDrawList.Over = _pulled;      // chunks from the shared arena: nothing else to do
    }

    public void Dispose()
    {
        if (_pulled == null) return;
        if (TerrainDrawList.Over == _pulled) TerrainDrawList.Over = null;
        Object.Destroy(_pulled); Object.Destroy(_meshed);
    }

    // Chunks with a mesh of their own (vertexPulling off, or a card that cannot)
    public void Tick()
    {
        var world = MCChunkManager.Instance;
        if (_meshed == null || world == null || world.UsePulling) { _meshes.Clear(); return; }
        _meshes.Draw(world, _meshed);
    }
}

// The terrain's chunks that have a mesh of their own, to be drawn once more. There are a thousand: which there are is looked up twice a second, not every frame.
sealed class TerrainMeshes
{
    struct One { public MeshRenderer r; public MeshFilter f; public Transform at; public int layer; }
    readonly List<MarchingChunk> _found = new List<MarchingChunk>();
    readonly List<One> _all = new List<One>();
    float _lookAt;

    public void Clear() { _all.Clear(); _lookAt = 0f; }

    // which: only these, and none further than reach from the viewer
    public void Draw(MCChunkManager world, Material with, System.Func<Bounds, bool> which = null, Vector3 viewer = default, float reach = 0f)
    {
        if (Time.unscaledTime >= _lookAt)
        {
            _lookAt = Time.unscaledTime + 0.5f; _all.Clear(); world.GetComponentsInChildren(_found);
            foreach (var c in _found)
            {
                if (!c.TryGetComponent(out MeshRenderer r) || !c.TryGetComponent(out MeshFilter f)) continue;
                if (which != null) { var at = r.bounds; float far = reach + 60f; if (Mathf.Abs(at.center.x - viewer.x) > at.extents.x + far || Mathf.Abs(at.center.z - viewer.z) > at.extents.z + far) continue; }     // 60 m: further than anybody gets until the next look
                _all.Add(new One { r = r, f = f, at = c.transform, layer = c.gameObject.layer });
            }
            _found.Clear();
        }
        foreach (var o in _all)
        {
            if (o.r == null || !o.r.enabled) continue;
            var b = o.r.bounds; if (which != null && !which(b)) continue;
            if (!o.r.gameObject.activeInHierarchy) continue;
            var mesh = o.f.sharedMesh; if (mesh == null) continue;
            var how = new RenderParams(with) { layer = o.layer, worldBounds = b, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }; var to = o.at.localToWorldMatrix;
            for (int k = 0; k < mesh.subMeshCount; k++) Graphics.RenderMesh(how, mesh, k, to);
        }
    }
}
