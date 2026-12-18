using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// GPU buffers and dispatch of the unified water field's step (Shaders/Water/Field/WaterFieldSim.compute; spec
// docs/superpowers/specs/2026-12-18-unified-water-sim-design.md sections 2 and 2b). Not a MonoBehaviour: the host
// (WaterSystem, labs, tests) owns the grid, the awake-tile list and the timing.
//
// Per substep: CSFlux (local-inertial pipes, implicit Manning friction, ceiling-capped face area, fall lips),
// CSDepth (gathered inflow, rain on open-sky cells, thin-water loss and evaporation, drains), CSSources (springs).
// Kernels run over the awake tiles only; neighbours in sleeping tiles are walls for that Step call.
//
// Balance: Sourced (springs, counted exactly on the CPU, plus rain, summed from a per-cell GPU accumulator) equals
// volume + DrainedNow() + LostNow(), up to float rounding. The stored depth is not clamped to the ceiling (pressure
// head, see the compute header); SurfaceOf clamps for drawing and queries.
public sealed class WaterFieldSim : IDisposable
{
    public const int TileSize = 64;
    public const int MaxSources = 256;
    public const float Gravity = 9.81f;
    public const float ThinDepth = 0.05f;

    // ThinLoss: infiltration on water under 5 cm, m/s (2e-6 = 7 mm/h, below the lab rain so rain still runs off).
    public float Dt = 0.02f, Evaporation = 1e-5f, ThinLoss = 2e-6f;
    // Weight of a face's own previous flux against its up- and downstream neighbours' (de Almeida et al. 2012).
    // 1 = the plain local-inertial scheme, which keeps deep-water sloshing alive for many minutes.
    public float Theta = 0.9f;
    public Func<Vector3, float> RainAt;   // m/s; null = no rain

    public readonly WaterGrid Grid;
    public readonly int Count, Tiles, TileCount;
    public double SimTime { get; private set; }

    public ComputeBuffer DepthBuffer => _bDepth;
    public ComputeBuffer FluxBuffer => _bFlux;
    public ComputeBuffer VelocityBuffer => _bVel;
    public ComputeBuffer FallMaskBuffer => _bFall;
    public ComputeBuffer FloorBuffer => _bFloor;
    public ComputeBuffer CeilBuffer => _bCeil;
    public ComputeBuffer FlagsBuffer => _bFlags;
    public ComputeBuffer LinksBuffer => _bLinks;
    public ComputeBuffer TileActivityBuffer => _bActivity;

    readonly ComputeShader _cs;
    readonly int _kClear, _kMark, _kFlux, _kDepth, _kSources, _kActivity;
    readonly int _groupsPerTile;
    ComputeBuffer _bFloor, _bCeil, _bFlags, _bLinks, _bManning, _bRain, _bSources, _bAllTiles, _bTileAwake;
    ComputeBuffer _bDepth, _bFlux, _bFluxNew, _bVel, _bDrained, _bLost, _bRained, _bFall, _bPrev, _bActivity;
    CommandBuffer _cbNow;

    struct Source { public int cell; public float rate; public bool used; }
    readonly Source[] _sources = new Source[MaxSources];
    Vector2[] _sourceData = new Vector2[MaxSources];
    int _sourceCount;
    bool _sourcesDirty;
    double _springRate, _springSourced;

    readonly float[] _rain;
    bool _rainDirty = true, _rainEver, _rainOn;
    double _rainClock;

    uint[] _fallMask;

    public WaterFieldSim(ComputeShader cs, WaterGrid g)
    {
        if (cs == null) throw new ArgumentNullException(nameof(cs));
        if (g == null) throw new ArgumentNullException(nameof(g));
        _cs = cs; Grid = g;
        int L = WaterColumns.Layers;
        Count = g.N * g.N * L;
        Tiles = (g.N + TileSize - 1) / TileSize;
        TileCount = Tiles * Tiles;
        _groupsPerTile = TileSize * TileSize * L / 64;
        _kClear = cs.FindKernel("CSClearAwake"); _kMark = cs.FindKernel("CSMarkAwake");
        _kFlux = cs.FindKernel("CSFlux"); _kDepth = cs.FindKernel("CSDepth");
        _kSources = cs.FindKernel("CSSources"); _kActivity = cs.FindKernel("CSTileActivity");

        _bFloor = new ComputeBuffer(Count, 4); _bCeil = new ComputeBuffer(Count, 4);
        _bFlags = new ComputeBuffer(Count, 4); _bLinks = new ComputeBuffer(Count, 4);
        _bManning = new ComputeBuffer(g.N * g.N, 4);
        _bRain = new ComputeBuffer(g.N * g.N, 4);
        _rain = new float[g.N * g.N];
        _bRain.SetData(_rain);
        _bSources = new ComputeBuffer(MaxSources, 8);
        _bTileAwake = new ComputeBuffer(TileCount, 4);
        _bAllTiles = new ComputeBuffer(TileCount, 4);
        var all = new uint[TileCount];
        for (int t = 0; t < TileCount; t++) all[t] = (uint)t;
        _bAllTiles.SetData(all);
        _bDepth = Zeroed(Count, 4); _bFlux = Zeroed(Count, 16); _bFluxNew = Zeroed(Count, 16); _bVel = Zeroed(Count, 8);
        _bDrained = Zeroed(Count, 4); _bLost = Zeroed(Count, 4); _bRained = Zeroed(Count, 4);
        _bFall = Zeroed(Count, 4); _bPrev = Zeroed(Count, 4); _bActivity = Zeroed(TileCount, 4);
        Upload();
    }

    static ComputeBuffer Zeroed(int count, int stride)
    {
        var b = new ComputeBuffer(count, stride);
        b.SetData(new byte[count * stride]);
        return b;
    }

    // Grid arrays -> GPU for the column rectangle (inclusive, clamped); the whole grid if no args. Depth is kept.
    public void Upload(int i0 = 0, int j0 = 0, int i1 = int.MaxValue, int j1 = int.MaxValue)
    {
        var g = Grid; int n = g.N, L = WaterColumns.Layers;
        i0 = Mathf.Max(0, i0); j0 = Mathf.Max(0, j0); i1 = Mathf.Min(n - 1, i1); j1 = Mathf.Min(n - 1, j1);
        if (i1 < i0 || j1 < j0) return;
        int w = i1 - i0 + 1;
        if (i0 == 0 && w == n)
        {
            int s = j0 * n * L, c = (j1 - j0 + 1) * n * L;
            _bFloor.SetData(g.Floor, s, s, c); _bCeil.SetData(g.Ceil, s, s, c);
            _bFlags.SetData(g.Flags, s, s, c); _bLinks.SetData(g.Links, s, s, c);
            _bManning.SetData(g.Manning, j0 * n, j0 * n, (j1 - j0 + 1) * n);
        }
        else
            for (int j = j0; j <= j1; j++)
            {
                int s = (j * n + i0) * L, c = w * L;
                _bFloor.SetData(g.Floor, s, s, c); _bCeil.SetData(g.Ceil, s, s, c);
                _bFlags.SetData(g.Flags, s, s, c); _bLinks.SetData(g.Links, s, s, c);
                _bManning.SetData(g.Manning, j * n + i0, j * n + i0, w);
            }
        _rainDirty = true;
    }

    // ---------------------------------------------------------------- sources

    // A steady source of `rate` m^3/s at a valid cell-layer; returns its id, or -1 (invalid cell or no free slot).
    public int AddSource(int cellLayer, float rate)
    {
        if (cellLayer < 0 || cellLayer >= Count || (Grid.Flags[cellLayer] & WaterColumns.FlagValid) == 0) return -1;
        for (int s = 0; s < MaxSources; s++)
            if (!_sources[s].used)
            {
                _sources[s] = new Source { cell = cellLayer, rate = rate, used = true };
                _sourcesDirty = true;
                return s;
            }
        return -1;
    }

    public void RemoveSource(int id)
    {
        if (id < 0 || id >= MaxSources || !_sources[id].used) return;
        _sources[id] = default;
        _sourcesDirty = true;
    }

    // Sources sharing a cell are merged, so no two GPU threads write the same depth.
    void PackSources()
    {
        var byCell = new Dictionary<int, int>();
        _sourceCount = 0; _springRate = 0;
        for (int s = 0; s < MaxSources; s++)
        {
            if (!_sources[s].used) continue;
            int cell = _sources[s].cell; float r = _sources[s].rate;
            _springRate += r;
            if (byCell.TryGetValue(cell, out int k)) _sourceData[k].y += r;
            else { byCell[cell] = _sourceCount; _sourceData[_sourceCount++] = new Vector2(BitConverter.Int32BitsToSingle(cell), r); }
        }
        _sourcesDirty = false;
    }

    // ---------------------------------------------------------------- rain

    // Per-column rain rate from RainAt at the column's open-sky floor. Step calls this once per second of water time.
    public void RefreshRainNow()
    {
        var g = Grid; int n = g.N, L = WaterColumns.Layers;
        bool any = false;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float r = 0f;
                if (RainAt != null)
                    for (int l = L - 1; l >= 0; l--)
                    {
                        int idx = g.Index(i, j, l);
                        if ((g.Flags[idx] & WaterColumns.FlagSky) == 0) continue;
                        r = Mathf.Max(0f, RainAt(new Vector3(g.Origin.x + (i + 0.5f) * g.Cell, g.Floor[idx], g.Origin.z + (j + 0.5f) * g.Cell)));
                        break;
                    }
                _rain[j * n + i] = r;
                any |= r > 0f;
            }
        if (any || _rainOn) _bRain.SetData(_rain);
        _rainOn = any; _rainEver |= any;
        _rainDirty = false; _rainClock = 0;
    }

    // ---------------------------------------------------------------- step

    // Records `steps` substeps over the awake tiles into cb. Caller executes cb. Sourced counts the springs here.
    public void Step(CommandBuffer cb, int steps, ComputeBuffer awakeTiles, int awakeCount)
    {
        if (steps <= 0 || awakeTiles == null || awakeCount <= 0) return;
        if (_sourcesDirty) { PackSources(); cb.SetBufferData(_bSources, _sourceData, 0, 0, Mathf.Max(1, _sourceCount)); }
        if (_rainDirty || _rainClock >= 1.0) RefreshRainNow();

        var g = Grid;
        cb.SetComputeIntParam(_cs, "_N", g.N);
        cb.SetComputeIntParam(_cs, "_L", WaterColumns.Layers);
        cb.SetComputeIntParam(_cs, "_Tiles", Tiles);
        cb.SetComputeIntParam(_cs, "_TileCount", TileCount);
        cb.SetComputeIntParam(_cs, "_AwakeCount", awakeCount);
        cb.SetComputeIntParam(_cs, "_SourceCount", _sourceCount);
        cb.SetComputeIntParam(_cs, "_RainOn", _rainOn ? 1 : 0);
        cb.SetComputeFloatParam(_cs, "_Dt", Dt);
        cb.SetComputeFloatParam(_cs, "_Cell", g.Cell);
        cb.SetComputeFloatParam(_cs, "_G", Gravity);
        float hMax = 0.5f * g.Cell / Dt; hMax = hMax * hMax / Gravity;   // Courant 0.5 for gravity waves
        cb.SetComputeFloatParam(_cs, "_HMax", hMax);
        cb.SetComputeFloatParam(_cs, "_Theta", Theta);
        cb.SetComputeFloatParam(_cs, "_Evap", Evaporation);
        cb.SetComputeFloatParam(_cs, "_ThinLoss", ThinLoss);
        cb.SetComputeFloatParam(_cs, "_ThinDepth", ThinDepth);
        cb.SetComputeFloatParam(_cs, "_FallDrop", 1.5f * g.Cell);
        Bind(cb, _kClear); Bind(cb, _kMark); Bind(cb, _kFlux); Bind(cb, _kDepth); Bind(cb, _kSources);
        cb.SetComputeBufferParam(_cs, _kMark, "_AwakeTiles", awakeTiles);
        cb.SetComputeBufferParam(_cs, _kFlux, "_AwakeTiles", awakeTiles);
        cb.SetComputeBufferParam(_cs, _kDepth, "_AwakeTiles", awakeTiles);

        cb.DispatchCompute(_cs, _kClear, (TileCount + 63) / 64, 1, 1);
        cb.DispatchCompute(_cs, _kMark, (awakeCount + 63) / 64, 1, 1);
        for (int s = 0; s < steps; s++)
        {
            cb.DispatchCompute(_cs, _kFlux, _groupsPerTile, awakeCount, 1);
            cb.DispatchCompute(_cs, _kDepth, _groupsPerTile, awakeCount, 1);
            if (_sourceCount > 0) cb.DispatchCompute(_cs, _kSources, (_sourceCount + 63) / 64, 1, 1);
        }
        _springSourced += _springRate * Dt * steps;
        _rainClock += Dt * steps;
        SimTime += Dt * steps;
    }

    void Bind(CommandBuffer cb, int k)
    {
        cb.SetComputeBufferParam(_cs, k, "_Floor", _bFloor);
        cb.SetComputeBufferParam(_cs, k, "_Ceil", _bCeil);
        cb.SetComputeBufferParam(_cs, k, "_Flags", _bFlags);
        cb.SetComputeBufferParam(_cs, k, "_Links", _bLinks);
        cb.SetComputeBufferParam(_cs, k, "_Manning", _bManning);
        cb.SetComputeBufferParam(_cs, k, "_Rain", _bRain);
        cb.SetComputeBufferParam(_cs, k, "_Sources", _bSources);
        cb.SetComputeBufferParam(_cs, k, "_TileAwake", _bTileAwake);
        cb.SetComputeBufferParam(_cs, k, "_AwakeTiles", _bAllTiles);
        cb.SetComputeBufferParam(_cs, k, "_Depth", _bDepth);
        cb.SetComputeBufferParam(_cs, k, "_Flux", _bFlux);
        cb.SetComputeBufferParam(_cs, k, "_FluxNew", _bFluxNew);
        cb.SetComputeBufferParam(_cs, k, "_Vel", _bVel);
        cb.SetComputeBufferParam(_cs, k, "_Drained", _bDrained);
        cb.SetComputeBufferParam(_cs, k, "_Lost", _bLost);
        cb.SetComputeBufferParam(_cs, k, "_Rained", _bRained);
        cb.SetComputeBufferParam(_cs, k, "_FallMask", _bFall);
        cb.SetComputeBufferParam(_cs, k, "_DepthPrev", _bPrev);
        cb.SetComputeBufferParam(_cs, k, "_TileActivity", _bActivity);
    }

    // Blocking: wakes every tile and runs `steps` substeps in batches of up to one second of water time (so rain is
    // refreshed on schedule). For tests and fast-forward settling.
    public void StepAllNow(int steps)
    {
        if (_cbNow == null) _cbNow = new CommandBuffer { name = "WaterFieldSim.StepAllNow" };
        int batch = Mathf.Max(1, Mathf.RoundToInt(1f / Dt));
        while (steps > 0)
        {
            int s = Mathf.Min(batch, steps);
            _cbNow.Clear();
            Step(_cbNow, s, _bAllTiles, TileCount);
            Graphics.ExecuteCommandBuffer(_cbNow);
            steps -= s;
        }
    }

    // Per awake tile: max |delta depth| since the previous call into TileActivityBuffer, then snapshot the depth.
    public void MeasureActivity(CommandBuffer cb, ComputeBuffer awakeTiles, int awakeCount)
    {
        if (awakeTiles == null || awakeCount <= 0) return;
        cb.SetComputeIntParam(_cs, "_N", Grid.N);
        cb.SetComputeIntParam(_cs, "_L", WaterColumns.Layers);
        cb.SetComputeIntParam(_cs, "_Tiles", Tiles);
        Bind(cb, _kActivity);
        cb.SetComputeBufferParam(_cs, _kActivity, "_AwakeTiles", awakeTiles);
        cb.DispatchCompute(_cs, _kActivity, awakeCount, 1, 1);
    }

    public float[] ReadTileActivityNow()
    {
        if (_cbNow == null) _cbNow = new CommandBuffer { name = "WaterFieldSim.StepAllNow" };
        _cbNow.Clear();
        MeasureActivity(_cbNow, _bAllTiles, TileCount);
        Graphics.ExecuteCommandBuffer(_cbNow);
        var a = new float[TileCount];
        _bActivity.GetData(a);
        return a;
    }

    // ---------------------------------------------------------------- state and readback

    // Replaces the depth of every cell-layer (initial state, tests). Also resets the activity snapshot and flux.
    public void SetDepth(float[] depth)
    {
        if (depth == null || depth.Length != Count) throw new ArgumentException("depth must have Count entries");
        _bDepth.SetData(depth); _bPrev.SetData(depth);
        var zero = new Vector4[Count];
        _bFlux.SetData(zero); _bFluxNew.SetData(zero);
    }

    public float[] ReadDepthNow() { var d = new float[Count]; _bDepth.GetData(d); return d; }
    public Vector2[] ReadVelocityNow() { var v = new Vector2[Count]; _bVel.GetData(v); return v; }
    public Vector4[] ReadFluxNow() { var f = new Vector4[Count]; _bFlux.GetData(f); return f; }

    // Bit d (0 +x, 1 -x, 2 +z, 3 -z): that face is a fall lip. Read back on access.
    public uint[] FallMask
    {
        get
        {
            if (_fallMask == null) _fallMask = new uint[Count];
            _bFall.GetData(_fallMask);
            return _fallMask;
        }
    }

    // Water surface for drawing and queries: floor + depth, clamped to the ceiling.
    public float SurfaceOf(int cellLayer, float depth)
        => Grid.Floor[cellLayer] + Mathf.Min(Mathf.Max(depth, 0f), Grid.Ceil[cellLayer] - Grid.Floor[cellLayer]);

    // m^3 stored (stored depth x cell area, including pressure head above ceilings).
    public double VolumeNow() => Sum(ReadDepthNow()) * Grid.Cell * Grid.Cell;
    public double DrainedNow() => SumBuffer(_bDrained);
    public double LostNow() => SumBuffer(_bLost);
    public double Lost => LostNow();
    public double Sourced => _springSourced + (_rainEver ? SumBuffer(_bRained) : 0.0);

    double SumBuffer(ComputeBuffer b) { var a = new float[Count]; b.GetData(a); return Sum(a); }
    static double Sum(float[] a) { double s = 0; for (int i = 0; i < a.Length; i++) s += a[i]; return s; }

    public void Dispose()
    {
        foreach (var b in new[] { _bFloor, _bCeil, _bFlags, _bLinks, _bManning, _bRain, _bSources, _bAllTiles, _bTileAwake,
                                  _bDepth, _bFlux, _bFluxNew, _bVel, _bDrained, _bLost, _bRained, _bFall, _bPrev, _bActivity })
            b?.Release();
        _bFloor = _bCeil = _bFlags = _bLinks = _bManning = _bRain = _bSources = _bAllTiles = _bTileAwake = null;
        _bDepth = _bFlux = _bFluxNew = _bVel = _bDrained = _bLost = _bRained = _bFall = _bPrev = _bActivity = null;
        _cbNow?.Release(); _cbNow = null;
    }
}
