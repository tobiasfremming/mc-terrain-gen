using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

// A piece of real ground for a lab: stripes of soil, clay, gravel, sand and rock (GroundStripes), made by the terrain's own mesher with the terrain's own edits, half a metre between
// voxels like the world. Its object's place is the middle of its top. It is not MCChunkManager: no rings of detail, no streaming. Can stand beside any lab's floor.
public sealed class GroundPatch : MonoBehaviour, IBreakGround
{
    public float stripe = 16f; public int chunksLong = 4; [Tooltip("Metres between voxels. The world has 0.5.")] public float cell = 0.5f;
    public Shader shader;

    const int kCells = 32; const int kDown = 1, kUpward = 1;
    sealed class Chunk { public Vector3 origin; public Mesh mesh, spare; public MeshFilter filter; public MeshCollider collider; public ChunkMeshJob job; public bool dirty = true, solid, touched; }      // touched: dug since it was level
    readonly List<Chunk> _chunks = new List<Chunk>(); readonly List<Chunk> _now = new List<Chunk>(); GroundStripes _stripes; ModifiedDensityField _field; Material _material; Task _task; int _done; enum Part { Idle, Meshing, Uploading, Baking, Binding } Part _part; const float kMainMs = 1f; Mesh _apron;
    static readonly VertexAttributeDescriptor[] kLayout = { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4) };

    public TerrainModificationSystem Edits { get; private set; }
    public DensityField Solid => _field;
    public GroundStripes Stripes => _stripes;
    public bool Ready { get; private set; }
    public float LastRemesh { get; private set; }       // ms from the dig until it is seen
    public bool Busy => _part != Part.Idle;
    public static float WorstUpload, WorstShow, WorstBind;       // ms on the main thread, the longest frame so far
    float _began;

    public bool Covers(Vector3 p) { if (_stripes == null) return false; Vector3 d = p - _stripes.origin; return Mathf.Abs(d.x) < 0.5f * _stripes.Wide && Mathf.Abs(d.z) < 0.5f * _stripes.length && Mathf.Abs(d.y) < 12f; }
    public GroundStuff StuffAt(Vector3 p) => _stripes.StuffAt(p);
    public Vector3 UpAt(Vector3 p) => Vector3.up;

    // From above down to the ground with its holes
    public float Height(float x, float z)
    {
        float y = _stripes.origin.y + 4f; if (!Covers(new Vector3(x, _stripes.origin.y, z))) return _stripes.origin.y; for (int i = 0; i < 120; i++) { float d = _field.Sample(new Vector3(x, y, z)); if (d > 0f) return y + 0.05f; y -= Mathf.Clamp(-d * 0.7f, 0.05f, 1f); } return y;
    }

    void OnEnable()
    {
        float chunk = kCells * cell; _stripes = ScriptableObject.CreateInstance<GroundStripes>(); _stripes.hideFlags = HideFlags.HideAndDontSave; _stripes.stripe = stripe; int nx = Mathf.CeilToInt(_stripes.Wide / chunk); _stripes.length = chunksLong * 16f; int nz = Mathf.CeilToInt(_stripes.length / chunk);
        _stripes.origin = (Vector3)Vector3Int.RoundToInt(transform.position / cell) * cell; (Edits, _field) = Level();
        var s = shader != null ? shader : Shader.Find("MarchingCubes/Ground Patch"); if (s == null) { Debug.LogError("[GroundPatch] No shader.", this); enabled = false; return; } _material = new Material(s) { hideFlags = HideFlags.HideAndDontSave }; _material.SetVector("_PatchAt", new Vector4(_stripes.origin.x, stripe, GroundStripes.Kinds.Length, 0f));
        Vector3 low = _stripes.origin - new Vector3(0.5f * _stripes.Wide, 0f, 0.5f * _stripes.length); int down = Mathf.CeilToInt(16f / chunk), up = Mathf.CeilToInt(8f / chunk);
        for (int z = 0; z < nz; z++) for (int y = -down; y < up; y++) for (int x = 0; x < nx; x++)
        {
            var o = new GameObject("Ground " + x + " " + y + " " + z); o.hideFlags = HideFlags.DontSave; o.layer = gameObject.layer; o.transform.SetParent(transform, false); var c = new Chunk { origin = low + new Vector3(x, y, z) * chunk, mesh = new Mesh { name = "Ground", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 } }; c.spare = new Mesh { name = "Ground", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 }; o.transform.position = c.origin;
            c.collider = o.AddComponent<MeshCollider>(); c.collider.enabled = false; c.filter = o.AddComponent<MeshFilter>(); c.filter.sharedMesh = c.mesh; o.AddComponent<MeshRenderer>().sharedMaterial = _material;       // the collider first: it would take the filter's mesh and cook it
            c.job = new ChunkMeshJob { origin = c.origin, cells = new Vector3Int(kCells, kCells, kCells), cellSize = cell, renderField = _field, physicsField = _field, modsOverlapChunk = true, buildCollider = true, refreshCollider = true }; _chunks.Add(c);
        }
        Apron(); Ready = false; GroundBreak.Patches.Add(this);
    }

    // Level ground all round, so that the patch does not end in the air
    void Apron()
    {
        float a = 0.5f * _stripes.Wide, b = 0.5f * _stripes.length, w = 120f; var p = new List<Vector3>(); var t = new List<int>(); void Q(float x0, float z0, float x1, float z1) { int k = p.Count; p.Add(new Vector3(x0, 0, z0)); p.Add(new Vector3(x0, 0, z1)); p.Add(new Vector3(x1, 0, z1)); p.Add(new Vector3(x1, 0, z0)); t.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 }); }
        Q(-a - w, b, a + w, b + w); Q(-a - w, -b - w, a + w, -b); Q(-a - w, -b, -a, b); Q(a, -b, a + w, b); _apron = new Mesh { name = "Ground round it", hideFlags = HideFlags.HideAndDontSave }; _apron.SetVertices(p); _apron.SetTriangles(t, 0); var n = new Vector3[p.Count]; var c = new Color[p.Count]; for (int i = 0; i < n.Length; i++) { n[i] = Vector3.up; c[i] = Color.white; } _apron.normals = n; _apron.colors = c;
        var o = new GameObject("Ground round it"); o.hideFlags = HideFlags.DontSave; o.transform.SetParent(transform, false); o.transform.position = _stripes.origin; o.AddComponent<MeshCollider>().sharedMesh = _apron; o.AddComponent<MeshFilter>().sharedMesh = _apron; o.AddComponent<MeshRenderer>().sharedMaterial = _material;
    }

    (TerrainModificationSystem, ModifiedDensityField) Level() { var e = new TerrainModificationSystem(cell, 20f) { baseField = _stripes, maxDepth = 1000f }; e.RegionModified += OnEdit; return (e, ModifiedDensityField.Create(_stripes, e.physical, e.visual)); }

    Bounds _dug, _binding; bool _any, _anyBinding;       // what has been dug since the last remesh, and what is on its way
    void OnEdit(Bounds b, bool physics) { if (physics) { if (_any) _dug.Encapsulate(b); else { _dug = b; _any = true; } GroundMoved.Tell(b); } b.Expand(4f * cell); foreach (var c in _chunks) { var k = new Bounds(c.origin + Vector3.one * (0.5f * kCells * cell), Vector3.one * (kCells * cell)); if (k.Intersects(b)) c.dirty = c.touched = true; } }

    // All chunks of a dig are built on workers, go to the GPU a few a frame as spare meshes, and are shown in the same frame, so there is never a crack between them. Colliders are cooked on
    // a worker after that and bound a few a frame
    void Update()
    {
        using var clocked = BlastClock.Of("GroundPatch.Update");
        if (_task != null) { if (!_task.IsCompleted) return; if (_task.IsFaulted) Debug.LogException(_task.Exception, this); _task = null; _done = 0; if (!_stale) _part = _part == Part.Meshing ? Part.Uploading : Part.Binding; }
        if (_stale) { _stale = false; foreach (var c in _now) c.dirty = true; _now.Clear(); _part = Part.Idle; _anyBinding = false; }
        double t0 = Time.realtimeSinceStartupAsDouble; float Ms() => (float)((Time.realtimeSinceStartupAsDouble - t0) * 1000.0);
        if (_part == Part.Uploading)
        {
            if (_done < _now.Count) { do Upload(_now[_done++]); while (_done < _now.Count && Ms() < kMainMs); WorstUpload = Mathf.Max(WorstUpload, Ms()); return; }
            foreach (var c in _now) { (c.mesh, c.spare) = (c.spare, c.mesh); c.filter.sharedMesh = c.mesh; } WorstShow = Mathf.Max(WorstShow, Ms()); LastRemesh = (Time.realtimeSinceStartup - _began) * 1000f; if (_next != null) Renewed();
            var ids = new List<int>(); foreach (var c in _now) if (c.solid) ids.Add(c.mesh.GetInstanceID()); _part = Part.Baking; _task = Task.Run(() => Parallel.ForEach(ids, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => Physics.BakeMesh(i, false))); return;
        }
        if (_part == Part.Binding)
        {
            if (_done < _now.Count) { do { var c = _now[_done++]; c.collider.sharedMesh = c.solid ? c.mesh : null; c.collider.enabled = c.solid; } while (_done < _now.Count && Ms() < kMainMs); WorstBind = Mathf.Max(WorstBind, Ms()); return; }
            _now.Clear(); _part = Part.Idle; Ready = true; if (_anyBinding) { _anyBinding = false; GroundMoved.Lies(_binding); }
        }
        _now.Clear(); foreach (var c in _chunks) if (c.dirty) { c.dirty = false; _now.Add(c); } if (_now.Count == 0) { if (_next != null) Renewed(); return; } _binding = _dug; _anyBinding = _any; _any = false;
        _began = Time.realtimeSinceStartup; _part = Part.Meshing; var jobs = _now.ToArray(); foreach (var c in jobs) c.job.renderField = c.job.physicsField = _next != null ? _next : _field; int run = _run; _task = Task.Run(() => Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, c => { if (run == _run) ChunkMesher.Build(c.job); }));
    }

    void Upload(Chunk c)
    {
        var j = c.job; if (j.error != null) { Debug.LogException(j.error, this); return; } c.solid = j.vertexCount > 0 && j.indexCount > 0; var to = c.spare; to.Clear(); if (!c.solid) return; const MeshUpdateFlags quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers;
        to.SetVertexBufferParams(j.vertexCount, kLayout); to.SetVertexBufferData(j.packedVerts, 0, 0, j.vertexCount, 0, quiet); to.SetIndexBufferParams(j.indexCount, IndexFormat.UInt32); to.SetIndexBufferData(j.packedIndices, 0, 0, j.indexCount, quiet);
        to.subMeshCount = 1; to.SetSubMesh(0, new SubMeshDescriptor(0, j.indexCount) { vertexCount = j.vertexCount, bounds = j.bounds }, quiet); to.bounds = j.bounds;
    }

    // Level again, without a stop: only the chunks that were dug are built anew. What is being built now is dropped, not waited for. Until the new ground is there the old one is seen, touched and
    // answers (Height, Solid, Edits); digging in it meanwhile is lost with the rest. shown: called in the frame in which one sees the new ground
    public void Whole(Action shown = null)
    {
        if (_stripes == null) { shown?.Invoke(); return; } _run++; _stale = _part != Part.Idle; _shown += shown; if (_next != null) Gone(_next); (_nextEdits, _next) = Level();
        foreach (var c in _chunks) if (c.touched) { c.touched = false; c.dirty = true; var k = new Bounds(c.origin + Vector3.one * (0.5f * kCells * cell), Vector3.one * (kCells * cell)); if (_any) _dug.Encapsulate(k); else { _dug = k; _any = true; } }
    }
    public bool Renewing => _next != null;
    ModifiedDensityField _next; TerrainModificationSystem _nextEdits; Action _shown; bool _stale; volatile int _run;
    void Renewed() { var was = _field; Edits.RegionModified -= OnEdit; (Edits, _field) = (_nextEdits, _next); _nextEdits = null; _next = null; var s = _shown; _shown = null; s?.Invoke(); GroundMoved.Tell(_binding); Gone(was); }

    void OnDisable()
    {
        GroundBreak.Patches.Remove(this); _run++; try { _task?.Wait(5000); } catch (AggregateException) { } _task = null; _part = Part.Idle; _now.Clear(); _any = _anyBinding = false;
        foreach (var c in _chunks) { if (c.collider != null) DestroyNow(c.collider.gameObject); Gone(c.mesh); Gone(c.spare); } _chunks.Clear(); var a = transform.Find("Ground round it"); if (a != null) DestroyNow(a.gameObject); Gone(_apron); Gone(_material); Gone(_field); Gone(_next); Gone(_stripes); _field = _next = null; _stripes = null; Edits = _nextEdits = null; _shown = null; _stale = false; Ready = false;
    }
    static void Gone(UnityEngine.Object o) => GroundMoved.Gone(o);
    static void DestroyNow(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
}
