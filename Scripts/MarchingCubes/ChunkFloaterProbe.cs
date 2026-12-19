using System.Collections.Concurrent;
using UnityEngine;

// Answers "would the mesher have removed the rock at this point as a floater?"
// for code that finds the ground by sampling the density field itself (plant
// placement), so it does not stand things on rock the terrain no longer shows.
//
// Replays ChunkMesher.RemoveFloaters exactly on the LOD0 chunk containing the
// point: the same halo grid (origin key*S - step, cells+3 per axis, spacing
// cellSize, iso-adjusted) and the same border. A point on a cell whose solid
// corners were all removed is on a floater. Coarser rings judge floaters on
// their own grids; plants live near the player, where LOD0 is what is drawn.
//
// Thread-safe (the plant workers share one). A chunk is sampled at most once
// per probe, and only when a cheap column test fails: solid straight down to
// the chunk's bottom border is attached by construction.
public sealed class ChunkFloaterProbe
{
    readonly DensityField _field;
    readonly int _cells;
    readonly float _step, _iso, _chunk;
    // Per chunk: null = no floaters there, else 1 per removed sample.
    readonly ConcurrentDictionary<Vector3Int, byte[]> _masks = new ConcurrentDictionary<Vector3Int, byte[]>();
    const int kMaxChunks = 512;
    const int kBorder = 3;   // ChunkMesher's halo-grid border

    [System.ThreadStatic] static float[] t_grid;

    public ChunkFloaterProbe(DensityField field, int cellsPerChunk, float cellSize, float isoLevel)
    {
        _field = field;
        _cells = Mathf.Max(1, cellsPerChunk);
        _step = Mathf.Max(1e-4f, cellSize);
        _iso = isoLevel;
        _chunk = _cells * _step;
    }

    // Null when floater removal is off or the inputs are unusable.
    public static ChunkFloaterProbe Create(DensityField field, int cellsPerChunk, float cellSize, float isoLevel)
        => ChunkMesher.RemoveFloatersEnabled && field != null && cellsPerChunk > 0 && cellSize > 0f
           ? new ChunkFloaterProbe(field, cellsPerChunk, cellSize, isoLevel) : null;

    public bool IsFloater(Vector3 p)
    {
        var key = new Vector3Int(Mathf.FloorToInt(p.x / _chunk), Mathf.FloorToInt(p.y / _chunk), Mathf.FloorToInt(p.z / _chunk));
        Vector3 gridOrigin = (Vector3)key * _chunk - Vector3.one * _step;
        Vector3 l = (p - gridOrigin) / _step;
        int cx = Mathf.FloorToInt(l.x), cy = Mathf.FloorToInt(l.y), cz = Mathf.FloorToInt(l.z);
        int h = _cells + 3;
        // Inside the border: always attached (and never altered by the mesher).
        if (cx < kBorder || cy < kBorder || cz < kBorder || cx + 1 >= h - kBorder || cy + 1 >= h - kBorder || cz + 1 >= h - kBorder)
            return false;

        if (!_masks.TryGetValue(key, out byte[] mask))
        {
            if (ColumnAttached(p, gridOrigin)) return false;
            mask = BuildMask(gridOrigin, h);
            if (_masks.Count >= kMaxChunks) _masks.Clear();
            _masks[key] = mask;
        }
        if (mask == null) return false;

        // Solid corners of the cell holding p: a floater only if every one went.
        bool anySolidKept = false, anyRemoved = false;
        for (int dz = 0; dz <= 1; dz++)
            for (int dy = 0; dy <= 1; dy++)
                for (int dx = 0; dx <= 1; dx++)
                {
                    int i = ((cz + dz) * h + (cy + dy)) * h + (cx + dx);
                    if (mask[i] == 1) anyRemoved = true;
                    else if (mask[i] == 2) anySolidKept = true;
                }
        return anyRemoved && !anySolidKept;
    }

    // Solid at every lattice step from p straight down into the bottom border.
    bool ColumnAttached(Vector3 p, Vector3 gridOrigin)
    {
        float bottom = gridOrigin.y + (kBorder - 1) * _step;
        for (float y = p.y - 0.5f * _step; y >= bottom; y -= _step)
            if (_field.Sample(new Vector3(p.x, y, p.z), _step) - _iso <= 0f) return false;
        return true;
    }

    // 0 air, 1 solid removed, 2 solid kept; null when nothing was removed.
    byte[] BuildMask(Vector3 gridOrigin, int h)
    {
        int n = h * h * h;
        var g = t_grid;
        if (g == null || g.Length < n) t_grid = g = new float[n];
        _field.SampleGrid(gridOrigin, h, h, h, _step, g);
        var before = new byte[n];
        for (int i = 0; i < n; i++) { g[i] -= _iso; before[i] = g[i] > 0f ? (byte)2 : (byte)0; }
        if (!ChunkMesher.RemoveFloatersOnGrid(g, h, h, h)) return null;
        for (int i = 0; i < n; i++) if (before[i] == 2 && g[i] <= 0f) before[i] = 1;
        return before;
    }
}
