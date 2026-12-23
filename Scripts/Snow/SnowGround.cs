using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// What the snow round the viewer lies on: the height of whatever has a collider there (terrain chunks, rocks, slabs), drawn straight from above into a texture.
// Not bodies that move, not trunks. In a lab whose ground has no collider: the ground's own mesh.
sealed class SnowGround
{
    struct Thing { public Mesh mesh; public Matrix4x4 at; }

    static readonly int kRect = Shader.PropertyToID("_SnowGroundRect"), kAt = Shader.PropertyToID("_SnowGroundToWorld");
    readonly Collider[] _hits = new Collider[1024];
    readonly List<Thing> _things = new List<Thing>(256);
    readonly List<MeshFilter> _lab = new List<MeshFilter>();
    readonly Material _material;
    Mesh _cube;
    int _hash, _tries;

    public RenderTexture Texture { get; private set; }
    public int Count => _things.Count;

    public SnowGround(Shader shader, int size)
    {
        _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        Texture = new RenderTexture(size, size, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { name = "Snow, ground", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        Texture.Create();
        SceneManager.sceneLoaded += Loaded;
    }

    public void Dispose()
    {
        SceneManager.sceneLoaded -= Loaded;
        if (Texture != null) { Texture.Release(); Object.Destroy(Texture); Texture = null; }
        Object.Destroy(_material); if (_cube != null) Object.Destroy(_cube);
    }
    void Loaded(Scene s, LoadSceneMode m) { _lab.Clear(); _tries = 0; }

    // Looks round; true when something else is there than the last time.
    public bool Scan(Vector3 middle, float half)
    {
        _things.Clear();
        int n = Physics.OverlapBoxNonAlloc(middle, new Vector3(half, 300f, half), _hits, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore), hash = 17;
        for (int i = 0; i < n; i++)
        {
            var c = _hits[i]; _hits[i] = null;
            if (c.attachedRigidbody != null) continue;
            var size = c.bounds.size;
            if (size.y > 1f && Mathf.Max(size.x, size.z) < 1.2f) continue;     // a post, a trunk
            Thing t;
            if (c is MeshCollider mc)
            {
                if (mc.sharedMesh == null || !c.TryGetComponent<MarchingChunk>(out _) && !c.TryGetComponent<MeshRenderer>(out _)) continue;   // a creature's climbing proxy of a tree
                t = new Thing { mesh = mc.sharedMesh, at = c.transform.localToWorldMatrix };
            }
            else if (c is BoxCollider b) t = new Thing { mesh = Cube(), at = c.transform.localToWorldMatrix * Matrix4x4.TRS(b.center, Quaternion.identity, b.size) };
            else continue;
            _things.Add(t);
            hash += t.mesh.GetInstanceID() * 31 ^ t.at.GetHashCode();      // a sum: the order of the hits does not matter
        }
        if (MCChunkManager.Instance == null) Lab(ref hash);
        bool other = hash != _hash; _hash = hash;
        return other;
    }

    void Lab(ref int hash)
    {
        for (int i = _lab.Count - 1; i >= 0; i--) if (_lab[i] == null) { _lab.Clear(); _tries = 0; break; }
        if (_lab.Count == 0 && _tries < 5)
        {
            _tries++;
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                if (r.sharedMaterial != null && r.sharedMaterial.shader.name.Contains("GrassLabGround") && r.TryGetComponent(out MeshFilter f) && !r.TryGetComponent<Collider>(out _)) _lab.Add(f);
        }
        foreach (var f in _lab)
            if (f.sharedMesh != null && f.gameObject.activeInHierarchy) { _things.Add(new Thing { mesh = f.sharedMesh, at = f.transform.localToWorldMatrix }); hash += f.sharedMesh.GetInstanceID() * 31; }
    }

    public void Draw(CommandBuffer cmd, Vector2 corner, float side)
    {
        cmd.SetRenderTarget(Texture);
        cmd.ClearRenderTarget(false, true, new Color(-1e6f, 0f, 0f, 0f));
        cmd.SetGlobalVector(kRect, new Vector4(corner.x, corner.y, 1f / side, 0f));
        foreach (var t in _things)
        {
            if (t.mesh == null) continue;
            cmd.SetGlobalMatrix(kAt, t.at);
            for (int k = 0; k < t.mesh.subMeshCount; k++) cmd.DrawMesh(t.mesh, Matrix4x4.identity, _material, k, 0);
        }
    }

    Mesh Cube()
    {
        if (_cube != null) return _cube;
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, (i >> 2 & 1) - 0.5f);
        _cube = new Mesh { name = "Snow, box", hideFlags = HideFlags.HideAndDontSave, vertices = v };
        _cube.triangles = new[] { 0, 1, 2, 1, 3, 2, 4, 6, 5, 5, 6, 7, 0, 4, 1, 1, 4, 5, 2, 3, 6, 3, 7, 6, 0, 2, 4, 2, 6, 4, 1, 5, 3, 3, 5, 7 };
        return _cube;
    }
}
