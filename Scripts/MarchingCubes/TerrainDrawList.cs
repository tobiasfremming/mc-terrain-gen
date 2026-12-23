using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

// Vertex pulling, Task 4: what the terrain draws when its geometry lives in
// the shared TerrainArena (MCChunkManager.vertexPulling).
//
// One Record per drawn chunk: its index range in the arena, its origin (the
// arena holds chunk-local positions) and its world bounds. MarchingChunk keeps
// exactly one while it is visible and has a drawn range, and edits it in the
// same call that changes what it draws (ApplyBuild, CommitStaged, SetVisible),
// so a LOD-swap commit edits this list in one frame.
//
// Per camera (MCChunkManager hooks RenderPipelineManager.beginCameraRendering):
//   cull the records against the frustum, plus the frustum swept toward the
//   sun (FloraShadowVolume) so off-screen shadow casters still cast;
//   bucket the survivors by shippedMask (one material per bucket: the union,
//   or the chunk's own styles with per-chunk materials), with each bucket's
//   commands contiguous;
//   write one IndirectDrawIndexedArgs and one origin per command into that
//   camera's own buffers (SetData: an IndirectArguments buffer is never bound
//   as a UAV on D3D11);
//   one Graphics.RenderPrimitivesIndexedIndirect per bucket over the arena's
//   index buffer, baseVertexIndex 0 (the indices are absolute arena vertices).
//
// Shader inputs (SandTerrain's MC_TERRAIN_PULLED variant, Task 5), per draw in
// a pooled MaterialPropertyBlock:
//   _TerrainVerts        arena.Vertices (Raw, 40-byte vertices)
//   _TerrainChunkOrigin  StructuredBuffer<float4>, xyz origin and w level, indexed by ABSOLUTE command
//   _TerrainCommandBase  added to GetCommandID(0); see CommandIdMode
//
// Main thread only (shared scratch). Not used at all with pulling off.
public sealed class TerrainDrawList : IDisposable
{
    public struct Record
    {
        public uint firstIndex, indexCount;   // the drawn ArenaRange's index range
        public Vector3 origin;                // chunk origin (world); positions in the arena are chunk-local
        public int level;                     // clipmap level
        public Bounds worldBounds;
        public uint shippedMask;              // bucket key: the chunk's shipped style mask, 0 = the union material
    }

    public struct Bucket
    {
        public uint shippedMask;
        public int startCommand, commandCount;
        public Bounds worldBounds;            // union of its records
    }

    // What GetCommandID(0) returns inside a draw of commands
    // [startCommand, startCommand + commandCount): the command's absolute index
    // (Absolute), its index within the draw (Relative), or always 0 (PerDraw,
    // which then draws one command per call). The shader adds
    // _TerrainCommandBase = CommandBase(...) to it, so only this constant ever
    // changes. Set from TerrainDrawProbeTests.CommandId_StartCommand_Mode
    // (plan Task 7 step 3).
    public enum CommandIdMode { Absolute, Relative, PerDraw }
    public static CommandIdMode CommandIds = CommandIdMode.Absolute;

    // The material for a bucket (MCChunkManager.PulledMaterialFor). Null, or a null result: the bucket is skipped.
    public Func<uint, Material> MaterialFor;
    // Drawn once more over all of them, whatever their bucket: the snow (Scripts/Snow/SnowOver.cs). Null: nothing. It has to use TerrainVertexFetch.hlsl.
    public static Material Over;
    // And over that: the Ground Lab's map (Scripts/Ground/LandMap.cs). As Over.
    public static Material Map;
    // Drawn once more over those chunks that have any: prints in the sand (Scripts/Snow/SandSystem.cs). As Over.
    public static Material Prints; public static Func<Bounds, bool> HasPrints;

    public struct FrameStats { public int cameras, commands, buckets; public double cullMs; }
    // The current frame's totals over every camera drawn so far (reset on the
    // first Draw of a new frame).
    public FrameStats Stats;

    public const int InitialCommandCapacity = 256;
    public const int DropAfterFrames = 120;   // per-camera buffers unseen this long are freed

    // ------------------------------------------------------------ records --

    // Dense records (what Cull walks), with stable handles over them:
    // _handleToIndex[h] is the record's index (-1: free), _indexToHandle the
    // inverse. Remove swaps the last record into the hole.
    readonly List<Record> _recs = new();
    readonly List<int> _indexToHandle = new();
    readonly List<int> _handleToIndex = new();
    readonly Stack<int> _freeHandles = new();

    public int Count => _recs.Count;
    public IReadOnlyList<Record> Records => _recs;

    public int Add(in Record r)
    {
        int h;
        if (_freeHandles.Count > 0) h = _freeHandles.Pop();
        else { h = _handleToIndex.Count; _handleToIndex.Add(-1); }
        _handleToIndex[h] = _recs.Count;
        _recs.Add(r);
        _indexToHandle.Add(h);
        return h;
    }

    bool Valid(int handle) => handle >= 0 && handle < _handleToIndex.Count && _handleToIndex[handle] >= 0;

    public void Set(int handle, in Record r)
    {
        if (!Valid(handle)) { UnityEngine.Debug.LogError($"TerrainDrawList.Set: invalid handle {handle}"); return; }
        _recs[_handleToIndex[handle]] = r;
    }

    // An invalid (or already removed) handle is ignored.
    public void Remove(int handle)
    {
        if (!Valid(handle)) return;
        int i = _handleToIndex[handle], last = _recs.Count - 1;
        if (i != last)
        {
            _recs[i] = _recs[last];
            int moved = _indexToHandle[last];
            _indexToHandle[i] = moved;
            _handleToIndex[moved] = i;
        }
        _recs.RemoveAt(last);
        _indexToHandle.RemoveAt(last);
        _handleToIndex[handle] = -1;
        _freeHandles.Push(handle);
    }

    public void SetShippedMask(int handle, uint shippedMask)
    {
        if (!Valid(handle)) return;
        int i = _handleToIndex[handle];
        Record r = _recs[i];
        r.shippedMask = shippedMask;
        _recs[i] = r;
    }

    // Tests and diagnostics.
    public bool TryGet(int handle, out Record r)
    {
        if (!Valid(handle)) { r = default; return false; }
        r = _recs[_handleToIndex[handle]];
        return true;
    }

    // ----------------------------------------------------- pure functions --

    // visibleOut = the indices of the records inside the frustum, or inside the
    // shadow sweep when sweepCount > 0 (planes with inward normals, as
    // GeometryUtility.CalculateFrustumPlanes and FloraShadowVolume.Build give
    // them). Returns visibleOut.Count. Record order is kept.
    public static int Cull(IReadOnlyList<Record> recs, Plane[] frustum, Plane[] sweep, int sweepCount, List<int> visibleOut)
    {
        visibleOut.Clear();
        int fc = frustum != null ? frustum.Length : 0;
        int sc = sweep != null ? Math.Min(sweepCount, sweep.Length) : 0;
        for (int i = 0, n = recs.Count; i < n; i++)
        {
            Bounds b = recs[i].worldBounds;
            if (Inside(b, frustum, fc) || (sc > 0 && Inside(b, sweep, sc))) visibleOut.Add(i);
        }
        return visibleOut.Count;
    }

    // An AABB is outside a convex volume when it lies wholly behind one plane.
    // Conservative (a box near an edge may pass), never drops a box that intersects.
    static bool Inside(in Bounds b, Plane[] planes, int count)
    {
        Vector3 c = b.center, e = b.extents;
        for (int i = 0; i < count; i++)
        {
            Vector3 n = planes[i].normal;
            float d = n.x * c.x + n.y * c.y + n.z * c.z + planes[i].distance;
            float r = Math.Abs(n.x) * e.x + Math.Abs(n.y) * e.y + Math.Abs(n.z) * e.z;
            if (d + r < 0f) return false;
        }
        return true;
    }

    static readonly List<uint> s_masks = new();

    // Buckets ascending by shippedMask, commands bucket-contiguous, record
    // order kept inside a bucket. args[c] = (indexCount, 1, firstIndex, 0, 0);
    // origins[c] = (origin, level) of the record behind ABSOLUTE command c.
    // args and origins must hold visible.Count entries.
    public static void BuildCommands(IReadOnlyList<Record> recs, IReadOnlyList<int> visible, List<Bucket> bucketsOut,
                                     GraphicsBuffer.IndirectDrawIndexedArgs[] args, Vector4[] origins)
    {
        bucketsOut.Clear();
        int n = visible.Count;
        if (n == 0) return;

        // The distinct masks, ascending (few: one here, at most ~22 with per-chunk materials).
        s_masks.Clear();
        for (int i = 0; i < n; i++)
        {
            uint m = recs[visible[i]].shippedMask;
            int at = s_masks.BinarySearch(m);
            if (at < 0) s_masks.Insert(~at, m);
        }

        int c = 0;
        for (int k = 0; k < s_masks.Count; k++)
        {
            uint mask = s_masks[k];
            var bucket = new Bucket { shippedMask = mask, startCommand = c };
            bool first = true;
            for (int i = 0; i < n; i++)
            {
                Record r = recs[visible[i]];
                if (r.shippedMask != mask) continue;
                args[c] = new GraphicsBuffer.IndirectDrawIndexedArgs
                {
                    indexCountPerInstance = r.indexCount,
                    instanceCount = 1,
                    startIndex = r.firstIndex,
                    baseVertexIndex = 0,
                    startInstance = 0,
                };
                origins[c] = new Vector4(r.origin.x, r.origin.y, r.origin.z, r.level);
                if (first) { bucket.worldBounds = r.worldBounds; first = false; }
                else bucket.worldBounds.Encapsulate(r.worldBounds);
                c++;
            }
            bucket.commandCount = c - bucket.startCommand;
            bucketsOut.Add(bucket);
        }
    }

    // _TerrainCommandBase for command `commandInBucket` of bucket b (PerDraw:
    // the call that draws only that command; otherwise the bucket's one call).
    public static int CommandBase(in Bucket b, int commandInBucket, CommandIdMode mode) => mode switch
    {
        CommandIdMode.Absolute => 0,
        CommandIdMode.Relative => b.startCommand,
        _ => b.startCommand + commandInBucket,
    };

    // The cameras terrain draws for: Game, Scene view and reflection cameras
    // whose culling mask has the terrain layer (a camera without it draws no
    // terrain, as with the MeshRenderers). Not previews or VR.
    public static bool ShouldDraw(Camera cam, int terrainLayer)
    {
        if (cam == null || terrainLayer < 0 || terrainLayer > 31) return false;
        CameraType t = cam.cameraType;
        if (t != CameraType.Game && t != CameraType.SceneView && t != CameraType.Reflection) return false;
        return (cam.cullingMask & (1 << terrainLayer)) != 0;
    }

    // ---------------------------------------------------------- per camera --

    sealed class CameraBuffers
    {
        public GraphicsBuffer args, origins;
        public int capacity;
        public int lastFrame;
        public readonly List<MaterialPropertyBlock> props = new();   // one per draw call of a render

        public void Release()
        {
            args?.Dispose();
            origins?.Dispose();
            args = origins = null;
            capacity = 0;
        }
    }

    // Lazily initialised (native calls): the pure functions above never touch it.
    static class Ids
    {
        public static readonly int Verts = Shader.PropertyToID("_TerrainVerts");
        public static readonly int Origins = Shader.PropertyToID("_TerrainChunkOrigin");
        public static readonly int CommandBase = Shader.PropertyToID("_TerrainCommandBase");
        public static readonly ProfilerMarker Draw = new("TerrainDrawList.Draw");
    }

    readonly Dictionary<Camera, CameraBuffers> _cams = new();
    readonly List<Camera> _camScratch = new();
    readonly Plane[] _frustum = new Plane[6];
    readonly Plane[] _sweep = new Plane[FloraShadowVolume.MaxPlanes];
    readonly List<int> _visible = new();
    readonly List<Bucket> _buckets = new();
    GraphicsBuffer.IndirectDrawIndexedArgs[] _argData = new GraphicsBuffer.IndirectDrawIndexedArgs[InitialCommandCapacity];
    Vector4[] _originData = new Vector4[InitialCommandCapacity];
    int _frame = -1;

    // Culls and draws the records for `cam` (call it from beginCameraRendering
    // for that camera). `sun` / `shadowDistance`: the main light and URP's
    // shadow distance when the camera renders main-light shadows, else null / 0
    // (frustum only; an oblique reflection camera also gets 0 from the sweep).
    public void Draw(Camera cam, TerrainArena arena, int terrainLayer, Light sun, float shadowDistance)
    {
        if (cam == null || arena == null || !arena.IsValid || arena.Vertices == null || arena.Indices == null) return;
        using (Ids.Draw.Auto())
        {
            BeginFrame(Time.frameCount);
            long t0 = Stopwatch.GetTimestamp();
            GeometryUtility.CalculateFrustumPlanes(cam, _frustum);
            int sweepCount = sun != null && shadowDistance > 0f
                ? FloraShadowVolume.Build(cam, shadowDistance, -sun.transform.forward, _sweep) : 0;
            int n = Cull(_recs, _frustum, _sweep, sweepCount, _visible);
            EnsureScratch(n);
            BuildCommands(_recs, _visible, _buckets, _argData, _originData);
            Stats.cullMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            Stats.cameras++;
            Stats.commands += n;
            Stats.buckets += _buckets.Count;
            if (n == 0) return;

            CameraBuffers cb = BuffersFor(cam, n);
            if (cb == null) return;
            cb.args.SetData(_argData, 0, 0, n);
            cb.origins.SetData(_originData, 0, 0, n);

            CommandIdMode mode = CommandIds;
            int call = 0;
            for (int k = 0; k < _buckets.Count; k++)
            {
                Bucket b = _buckets[k];
                Material mat = MaterialFor?.Invoke(b.shippedMask);
                if (mat == null) continue;
                if (mode == CommandIdMode.PerDraw)
                {
                    for (int i = 0; i < b.commandCount; i++)
                        Issue(cam, cb, arena, terrainLayer, mat, b.worldBounds, call++, b.startCommand + i, 1, CommandBase(b, i, mode));
                }
                else Issue(cam, cb, arena, terrainLayer, mat, b.worldBounds, call++, b.startCommand, b.commandCount, CommandBase(b, 0, mode));
            }
            if (Prints != null && HasPrints != null)
                for (int k = 0, c = 0; k < _buckets.Count; k++)       // the commands stand as BuildCommands has laid them
                    for (int i = 0; i < _visible.Count; i++)
                    {
                        Record r = _recs[_visible[i]]; if (r.shippedMask != _buckets[k].shippedMask) continue;
                        if (HasPrints(r.worldBounds)) Issue(cam, cb, arena, terrainLayer, Prints, r.worldBounds, call++, c, 1, mode == CommandIdMode.Absolute ? 0 : c, false);
                        c++;
                    }
            if (Over != null) Again(Over); if (Map != null) Again(Map);

            void Again(Material over)
            {
                for (int k = 0; k < _buckets.Count; k++)
                {
                    Bucket b = _buckets[k]; bool one = mode == CommandIdMode.PerDraw;
                    for (int i = 0; i < (one ? b.commandCount : 1); i++)
                        Issue(cam, cb, arena, terrainLayer, over, b.worldBounds, call++, b.startCommand + i, one ? 1 : b.commandCount, CommandBase(b, i, mode), false);
                }
            }
        }
    }

    static void Issue(Camera cam, CameraBuffers cb, TerrainArena arena, int layer, Material mat, Bounds bounds,
                      int call, int startCommand, int commandCount, int commandBase, bool casts = true)
    {
        while (cb.props.Count <= call) cb.props.Add(new MaterialPropertyBlock());
        MaterialPropertyBlock mpb = cb.props[call];
        mpb.SetBuffer(Ids.Verts, arena.Vertices);
        mpb.SetBuffer(Ids.Origins, cb.origins);
        mpb.SetInteger(Ids.CommandBase, commandBase);
        // Global Constraints' RenderParams, exactly.
        var rp = new RenderParams(mat)
        {
            layer = layer,
            shadowCastingMode = casts ? ShadowCastingMode.On : ShadowCastingMode.Off,
            receiveShadows = true,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.BlendProbes,
            renderingLayerMask = 1u,
            motionVectorMode = MotionVectorGenerationMode.Camera,
            worldBounds = bounds,
            camera = cam,
            matProps = mpb,
        };
        Graphics.RenderPrimitivesIndexedIndirect(rp, MeshTopology.Triangles, arena.Indices, cb.args, commandCount, startCommand);
    }

    void BeginFrame(int frame)
    {
        if (frame == _frame) return;
        _frame = frame;
        Stats = default;
        // Cameras unseen for DropAfterFrames (closed Scene views, destroyed
        // reflection cameras) give their buffers back.
        _camScratch.Clear();
        foreach (var kv in _cams)
            if (kv.Key == null || frame - kv.Value.lastFrame > DropAfterFrames) _camScratch.Add(kv.Key);
        for (int i = 0; i < _camScratch.Count; i++)
        {
            Camera c = _camScratch[i];
            _cams[c].Release();
            _cams.Remove(c);
        }
        _camScratch.Clear();
    }

    void EnsureScratch(int n)
    {
        if (_argData.Length >= n) return;
        int cap = _argData.Length;
        while (cap < n) cap *= 2;
        _argData = new GraphicsBuffer.IndirectDrawIndexedArgs[cap];
        _originData = new Vector4[cap];
    }

    // The camera's own args/origins buffers, at least n commands: start at
    // InitialCommandCapacity, grow x2. A replaced buffer is disposed at once:
    // only draws of this camera's earlier renders referenced it, and those are
    // already recorded (Unity releases the GPU resource after them).
    CameraBuffers BuffersFor(Camera cam, int n)
    {
        if (!_cams.TryGetValue(cam, out CameraBuffers cb))
        {
            cb = new CameraBuffers();
            _cams.Add(cam, cb);
        }
        cb.lastFrame = _frame;
        if (cb.capacity >= n && cb.args != null && cb.origins != null) return cb;
        int cap = Math.Max(cb.capacity, InitialCommandCapacity);
        while (cap < n) cap *= 2;
        cb.Release();
        try
        {
            cb.args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, cap, GraphicsBuffer.IndirectDrawIndexedArgs.size);
            cb.origins = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, 16);
            cb.capacity = cap;
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogException(e);
            cb.Release();
            return null;
        }
        return cb;
    }

    // Frees every camera's GPU buffers. The records stay: a later Draw makes
    // new buffers (MCChunkManager calls this when its arena goes, on disable
    // and before a domain reload).
    public void ReleaseBuffers()
    {
        foreach (var kv in _cams) kv.Value.Release();
        _cams.Clear();
    }

    // Tests (TerrainDrawProbeTests): renders `cam` into `destination` through
    // RenderPipeline.SubmitRenderRequest with a URP SingleCameraRequest, as
    // the water's planar reflection does. Here because the test assembly does
    // not reference URP. Never from inside a camera render (it throws there).
    internal static bool RenderSingleCameraForTest(Camera cam, RenderTexture destination)
    {
        var req = new UnityEngine.Rendering.Universal.UniversalRenderPipeline.SingleCameraRequest { destination = destination };
        if (!RenderPipeline.SupportsRenderRequest(cam, req)) return false;
        RenderPipeline.SubmitRenderRequest(cam, req);
        return true;
    }

    // The GPU buffers are the only native resources. The records are left as
    // they are: chunks still hold handles into them, and clearing would let a
    // later Add hand one of those handles to another chunk.
    public void Dispose() => ReleaseBuffers();
}
