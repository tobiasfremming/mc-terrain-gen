using System.Collections.Generic;
using UnityEngine;

// Water follows digging (water: feedback 2026-12-18, W1). When the physics terrain is edited (TerrainModificationSystem.
// RegionModified), every water body whose shape is near the edit and whose surface is above the edit's bottom is
// flooded again at its level with the 3D flood on the edited density (WaterCaveLakes - the same flood the cave lakes
// use; it works on the surface too): new space below the level dug next to it fills, and a channel dug out of it
// below the level lowers it to the new spill. Debounced (0.4 s after the last edit), on the worker pool, results
// applied under the frame budget (WaterCaveLakeQueue). Rivers near the edit are conformed again.
// Not volume-conserving: a body keeps its level unless it now spills (a small dig barely changes a lake's volume).
[DisallowMultipleComponent]
public class WaterRepour : MonoBehaviour
{
    public float debounceSeconds = 0.4f;
    public float margin = 4f;

    TerrainModificationSystem _mods;
    bool _dirty;
    Bounds _dirtyBounds;
    float _lastEdit;
    WaterCaveLakeQueue _queue;
    readonly List<int> _ids = new List<int>();
    readonly Dictionary<WaterCaveLakeQueue.Job, int> _jobBody = new Dictionary<WaterCaveLakeQueue.Job, int>();

    public int Repours { get; private set; }

    // The queue is made at the first edit, in a gameplay frame: the footprint upload's one-time first-use cost
    // (WaterSystem.WarmFootprintUpload; the queue would pay it) is paid here, at startup, instead.
    void Start() => WaterSystem.WarmFootprintUpload();

    void OnDisable()
    {
        if (_mods != null) _mods.RegionModified -= OnEdit;
        _mods = null;
        _queue?.Cancel();
    }

    void OnEdit(Bounds b, bool affectsPhysics)
    {
        if (!affectsPhysics) return;
        if (_dirty) _dirtyBounds.Encapsulate(b); else _dirtyBounds = b;
        _dirty = true;
        _lastEdit = Time.time;
    }

    void Update()
    {
        var m = MCChunkManager.Instance;
        var mods = m != null ? m.Modifications : null;
        if (mods != _mods)
        {
            if (_mods != null) _mods.RegionModified -= OnEdit;
            _mods = mods;
            if (_mods != null) _mods.RegionModified += OnEdit;
        }
        var cam = Camera.main;
        Vector3 viewer = cam != null ? cam.transform.position : transform.position;
        _queue?.Tick(viewer, Apply);
        if (!_dirty || Time.time - _lastEdit < debounceSeconds || m == null || m.PhysicsField == null) return;
        _dirty = false;
        Schedule(m.PhysicsField, _dirtyBounds);
    }

    void Schedule(DensityField field, Bounds edit)
    {
        var ws = WaterSystem.Instance;
        if (ws == null) return;
        if (_queue == null) _queue = new WaterCaveLakeQueue(field) { startRange = float.MaxValue };
        _ids.Clear();
        ws.CopyBodyIds(_ids);
        edit.Expand(2f * margin);
        foreach (int id in _ids)
        {
            if (!ws.TryGet(id, out var d) || d.footprint == null || d.footprint.wetCount == 0) continue;
            if (edit.min.y > d.level + 0.5f) continue;                              // dug above the water: nothing to fill
            if (!WaterSystem.BodyBounds(d, 30f).Intersects(edit)) continue;
            if (!RepourRequest(d, edit, out var q)) continue;
            _jobBody[_queue.Add(q, d)] = id;
        }
        // rivers through the edit lie on the new ground (surface rivers: conformed again from their bake)
        foreach (var rv in FindObjectsByType<WaterRivers>(FindObjectsSortMode.None))
            if (rv.PassesThrough(edit)) rv.Reconform();
    }

    // A re-flood of body d at its level, its box covering its water and the edit.
    public static bool RepourRequest(in WaterBodyDesc d, Bounds edit, out WaterCaveLakes.Request q)
    {
        q = default;
        var f = d.footprint;
        if (f == null || f.wetCount == 0) return false;
        Vector2 mid = 0.5f * (f.boundsMin + f.boundsMax);
        Vector3 seed = f.PlaneToWorld(mid.x, mid.y);
        Vector3 lo = f.PlaneToWorld(f.boundsMin.x, f.boundsMin.y), hi = f.PlaneToWorld(f.boundsMax.x, f.boundsMax.y);
        float half = Mathf.Max(Mathf.Abs(hi.x - seed.x), Mathf.Abs(hi.z - seed.z), Mathf.Abs(lo.x - seed.x), Mathf.Abs(lo.z - seed.z));
        half = Mathf.Max(half, Mathf.Abs(edit.max.x - seed.x), Mathf.Abs(edit.min.x - seed.x), Mathf.Abs(edit.max.z - seed.z), Mathf.Abs(edit.min.z - seed.z));
        float cell = Mathf.Max(0.5f, f.cellSize);
        q = new WaterCaveLakes.Request
        {
            seed = seed, targetLevel = d.level, depthBelow = 12f, boxSize = 2f * (half + 6f), cell = cell, layer = Mathf.Min(0.5f, cell),
            preset = d.preset, darkness = d.darkness,
        };
        return true;
    }

    void Apply(WaterCaveLakeQueue.Job job)
    {
        if (!_jobBody.TryGetValue(job, out int id)) return;
        _jobBody.Remove(job);
        var ws = WaterSystem.Instance;
        var r = job.result;
        if (ws == null || r == null || !r.ok) { if (r != null && !r.ok) Debug.Log($"[WaterRepour] Body {id}: {r.why}; left as it was."); return; }
        if (!ws.TryGet(id, out var old)) return;
        var d = r.desc;
        d.preset = old.preset; d.darkness = old.darkness;
        ws.UpdateBody(id, d);
        Repours++;
    }
}
