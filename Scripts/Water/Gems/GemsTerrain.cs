using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

// Keeps a GemsWater and the terrain it lies on (MCChunkManager) together. Whoever digs in the terrain: the water's bed is read again there, in three dimensions,
// on another thread. What the water washes away or lays down goes back into the terrain's voxels. Call Step every frame.
public sealed class GemsTerrain
{
    const float kWearEvery = 0.4f, kLeast = 0.015f, kPad = 0.5f; const int kWearAtOnce = 8;   // s; m: less is not worth new chunks; m round a hole; squares

    readonly GemsWater _water; readonly DensityField _rock; readonly TerrainModificationSystem _edits; readonly float _step, _low, _high; readonly Func<Vector2, float> _top;
    const float kTile = 16f; readonly Dictionary<Vector2Int, Vector2> _ever = new Dictionary<Vector2Int, Vector2>();   // m; squares that somebody or the water has ever changed, and between which heights: when the water's square comes back there it reads them again
    readonly List<Bounds> _dug = new List<Bounds>(); Task _reading; GemsRebed _bed; Bounds _at; float[] _buffer, _adds;
    readonly Queue<(Vector2 at, float half)> _worn = new Queue<(Vector2, float)>(); readonly Dictionary<Vector2Int, float> _given = new Dictionary<Vector2Int, float>(); float _wearDue;   // _given: how much of GemsWater.Dug the voxels have had
    public event Action<Vector2, float> Changed;   // the ground is another within so many metres of a place

    // rock: with all that is dug in it (MCChunkManager.PhysicsField). low, high: where the ground can be.
    public GemsTerrain(GemsWater water, DensityField rock, TerrainModificationSystem edits, float step, float low, float high, Func<Vector2, float> top = null)   // top: in a large world, how high the ground stood; then low and high are not used
    {
        _top = top; _water = water; _water.Moved += Elsewhere; _rock = rock; _edits = edits; _step = step; _low = low; _high = high; _edits.RegionModified += Edited;
    }
    public void Close() { _edits.RegionModified -= Edited; _water.Moved -= Elsewhere; try { _reading?.Wait(2000); } catch (AggregateException) { } _reading = null; }

    void Edited(Bounds b, bool solid)
    {
        if (solid && _water.moving) for (int z = Mathf.FloorToInt(b.min.z / kTile); z * kTile <= b.max.z; z++) for (int x = Mathf.FloorToInt(b.min.x / kTile); x * kTile <= b.max.x; x++) { var c = new Vector2Int(x, z); _ever[c] = _ever.TryGetValue(c, out var y) ? new Vector2(Mathf.Min(y.x, b.min.y), Mathf.Max(y.y, b.max.y)) : new Vector2(b.min.y, b.max.y); }
        if (_edits.EditedBy == this || !solid) return; b.Expand(2f * kPad);
        for (int k = _dug.Count - 1; k >= 0; k--) if (_dug[k].Intersects(b)) { b.Encapsulate(_dug[k]); _dug.RemoveAt(k); }
        _dug.Add(b);
    }

    // The water's square lies elsewhere. What it had to lay out anew it took from the ground as it was before anyone dug.
    void Elsewhere(Rect kept)
    {
        _dug.Clear(); _worn.Clear(); var gone = new List<Vector2Int>(); foreach (var c in _given.Keys) if (!kept.Contains((Vector2)c * _step)) gone.Add(c); foreach (var c in gone) _given.Remove(c);
        foreach (var e in _ever)
        {
            Vector2 a = (Vector2)e.Key * kTile, b = a + Vector2.one * kTile; if (kept.Contains(a) && kept.Contains(b)) continue;
            var box = new Bounds(); box.SetMinMax(new Vector3(a.x, e.Value.x, a.y), new Vector3(b.x, e.Value.y, b.y)); _dug.Add(box);
        }
    }

    public void Step(float dt)
    {
        _wearDue += dt;
        if (_reading != null)
        {
            if (!_reading.IsCompleted) return;
            if (_reading.Exception != null) Debug.LogException(_reading.Exception); else if (!_water.Lay(_bed)) _dug.Add(_at); else { Settled(_at); Changed?.Invoke(new Vector2(_at.center.x, _at.center.z), Mathf.Max(_at.extents.x, _at.extents.z)); }
            _reading = null;
        }
        if (_wearDue > kWearEvery) { _wearDue = 0f; Wear(); }
        if (_dug.Count == 0) return;
        _at = _dug[0]; _dug.RemoveAt(0); var bed = _bed = _water.Rebed(_at); if (bed == null) return;   // outside the water's maps
        Bounds b = _at; _reading = Task.Run(() =>
        {
            float low = b.min.y - 7f, high = b.max.y + 1f; if (_top == null) { low = Mathf.Min(low, _low); high = Mathf.Max(high, _high); } else for (float z = b.min.z; z <= b.max.z + 1.9f; z += 2f) for (float x = b.min.x; x <= b.max.x + 1.9f; x += 2f) high = Mathf.Max(high, _top(new Vector2(x, z)) + 2f);
            bed.Read(new GemsVoxels(_rock.SampleGrid, new Vector3(b.min.x, low, b.min.z), new Vector3(b.max.x, high, b.max.z), _step, ref _buffer).Sample);
        });
    }

    // Read again just now: the voxels hold all there is.
    void Settled(Bounds b)
    {
        for (int z = Mathf.CeilToInt(b.min.z / _step); z * _step <= b.max.z; z++) for (int x = Mathf.CeilToInt(b.min.x / _step); x * _step <= b.max.x; x++) { var c = new Vector2Int(x, z); float d = _water.Dug((Vector2)c * _step); if (d != 0f) _given[c] = d; else _given.Remove(c); }
    }

    void Wear()
    {
        while (_water.Reshaped(out Vector2 at, out float half)) _worn.Enqueue((at, half));
        for (int k = Mathf.Min(kWearAtOnce, _worn.Count); k > 0; k--) { var (at, half) = _worn.Dequeue(); Wear(at, half); }
    }
    void Wear(Vector2 at, float half)
    {
        int x0 = Mathf.CeilToInt((at.x - half) / _step), z0 = Mathf.CeilToInt((at.y - half) / _step), nx = Mathf.FloorToInt((at.x + half) / _step) - x0 + 1, nz = Mathf.FloorToInt((at.y + half) / _step) - z0 + 1; if (nx < 1 || nz < 1) return;
        var bed = new float[nx * nz]; var more = new float[nx * nz]; float lo = 1e9f, hi = -1e9f;
        for (int k = 0; k < more.Length; k++)
        {
            var c = new Vector2Int(x0 + k % nx, z0 + k / nx); var p = (Vector2)c * _step; float dug = _water.Dug(p); _given.TryGetValue(c, out float had); if (Mathf.Abs(dug - had) < kLeast) continue;
            more[k] = dug - had; _given[c] = dug; bed[k] = _water.GroundAt(p); lo = Mathf.Min(lo, bed[k]); hi = Mathf.Max(hi, bed[k]);
        }
        if (lo > hi) return;
        // the rock near the bed moves with it; the roof over it stays
        int y0 = Mathf.CeilToInt((lo - 2f) / _step), ny = Mathf.FloorToInt((hi + 2f) / _step) - y0 + 1, n = nx * ny * nz; if (_adds == null || _adds.Length < n) _adds = new float[n];
        for (int z = 0, q = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++, q++) { int k = z * nx + x; _adds[q] = more[k] == 0f ? 0f : -more[k] * Mathf.Clamp01(2f - Mathf.Abs((y0 + y) * _step - bed[k])); }
        _edits.AddVoxels(new Vector3Int(x0, y0, z0), nx, ny, nz, _adds, true, this);
        Changed?.Invoke(at, half);
    }
}
