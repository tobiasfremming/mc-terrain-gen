using UnityEngine;

// GPU-driven flora, step 2: the cull/LOD/compaction pass over the GPU pool
// (FloraGpuCuller). GpuCullForDraw (PlantScatter.GpuDraw) calls RunGpuCull once
// per frame from LateUpdate on the game camera, after the uploads
// (EnsureGpuPool/DrainResults in Update) and before evictions, per the pool's
// slot-reuse precondition. Distances are measured from the viewer
// (ResolveViewer, the same eye as the CPU path and the rock fade); the frustum
// is the camera's. The water reflection has its own culler (PlantScatter.GpuDraw).
public partial class PlantScatter
{
    FloraGpuCuller _gpuCuller;
    Entry[] _gpuCullerTable;          // the _table the culler's species list was taken from
    PlantSpecies[] _gpuCullerSpecies = new PlantSpecies[0];

    internal FloraGpuCuller GpuCuller => _gpuCuller;

    // The viewer the last Update measured from.
    internal Vector3 ViewerPosition => _viewerPos;

    // False when there is no pool or no cull shader: the CPU path draws everything.
    internal bool RunGpuCull(Camera camera) => RunGpuCull(camera, null, 0);

    // planeCount > 0: cull against that convex volume (the camera frustum swept
    // toward the sun, FloraShadowVolume) instead of the camera frustum.
    internal bool RunGpuCull(Camera camera, Plane[] planes, int planeCount)
    {
        if (_gpuPool == null || camera == null) return false;
        if (_gpuCuller == null) _gpuCuller = new FloraGpuCuller();
        if (!_gpuCuller.IsSupported) return false;
        if (!ReferenceEquals(_gpuCullerTable, _table))
        {
            // Allocates only when the species table is rebuilt.
            _gpuCullerTable = _table;
            if (_gpuCullerSpecies.Length != _table.Length) _gpuCullerSpecies = new PlantSpecies[_table.Length];
            for (int i = 0; i < _table.Length; i++) _gpuCullerSpecies[i] = _table[i].sp;
            _gpuCuller.SetSpecies(_gpuCullerSpecies);
        }
        _gpuCuller.ReachMargin = gpuReachMargin;
        return planeCount > 0 ? _gpuCuller.Cull(_gpuPool, planes, planeCount, _viewerPos) : _gpuCuller.Cull(_gpuPool, camera, _viewerPos);
    }

    void DisposeGpuCuller()
    {
        _gpuCuller?.Dispose();
        _gpuCuller = null;
        _reflCuller?.Dispose();
        _reflCuller = null;
        _reflCullerTable = null;
        // A new culler restarts its serials: forget the upload marks made against the old one.
        System.Array.Clear(_gpuDirtySerial, 0, _gpuDirtySerial.Length);
        _gpuCullerTable = null;
    }
}
