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
// An optional per-tile dt scale (Step's tileScale) lets a host step far tiles at 2*dt on every second frame; the face
// exchange stays exact (see the compute header). Without it every tile steps at dt and sources inject everywhere.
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
    public float Dt = 0.02f, Evaporation = 1e-5f, Seepage = 2e-6f, ThinLoss = 2e-6f;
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
    public ComputeBuffer TileGainBuffer => _bGain;       // per tile, summed depth change since the last pass * area (m^3)
    public ComputeBuffer TileBorderBuffer => _bBorder;   // per tile, bit d: wet edge cell linked across edge d
    public ComputeBuffer TileSumsBuffer => _bSums;       // per tile float4: depth sum, drained, lost, rained (MeasureSums)

    readonly ComputeShader _cs;
    readonly int _kClear, _kMark, _kFlux, _kDepth, _kSources, _kActivity, _kReset, _kSums, _kGather;
    readonly int _groupsPerTile;
    ComputeBuffer _bFloor, _bCeil, _bFlags, _bLinks, _bManning, _bRain, _bSources, _bAllTiles, _bTileAwake;
    ComputeBuffer _bDepth, _bFlux, _bFluxNew, _bVel, _bDrained, _bLost, _bRained, _bFall, _bPrev, _bActivity;
    ComputeBuffer _bGain, _bBorder, _bScale, _bSums;
    readonly float[] _ones;
    bool _scaleIsOnes = true;
    CommandBuffer _cbNow;

    struct Source { public int cell, tile; public float rate; public bool used; }
    readonly Source[] _sources = new Source[MaxSources];
    Vector2[] _sourceData = new Vector2[MaxSources];
    int _sourceCount;
    bool _sourcesDirty;
    double _springRate, _springSourced;

    readonly float[] _rain;
    bool[] _tileRain;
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
        _kReset = cs.FindKernel("CSResetFlux"); _kSums = cs.FindKernel("CSTileSums"); _kGather = cs.FindKernel("CSGather");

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
        _bGain = Zeroed(TileCount, 4); _bBorder = Zeroed(TileCount, 4); _bSums = Zeroed(TileCount, 16);
        _ones = new float[TileCount];
        for (int t = 0; t < TileCount; t++) _ones[t] = 1f;
        _bScale = new ComputeBuffer(TileCount, 4);
        _bScale.SetData(_ones);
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
                _sources[s] = new Source { cell = cellLayer, tile = TileOfCell(cellLayer), rate = rate, used = true };
                _sourcesDirty = true;
                return s;
            }
        return -1;
    }

    public int TileOfCell(int cellLayer)
    {
        int col = cellLayer / WaterColumns.Layers, n = Grid.N;
        return (col / n / TileSize) * Tiles + (col % n) / TileSize;
    }

    // m^3 the springs have added so far (CPU count, exact with the float dt the GPU uses).
    public double SpringSourced => _springSourced;

    // Books water that was put into the depth buffer by hand (WaterField.FillBasin) as sourced, so the mass balance holds.
    public void BookSourced(double m3) { _springSourced += m3; }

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
        if (_tileRain == null) _tileRain = new bool[TileCount]; else Array.Clear(_tileRain, 0, TileCount);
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
                if (r > 0f) _tileRain[(j / TileSize) * Tiles + i / TileSize] = true;
            }
        if (any || _rainOn) _bRain.SetData(_rain);
        _rainOn = any; _rainEver |= any;
        _rainDirty = false; _rainClock = 0;
    }

    // True if any column of the tile had rain at the last RefreshRainNow.
    public bool TileRaining(int tile) => _tileRain != null && _rainOn && _tileRain[tile];

    // ---------------------------------------------------------------- step

    // Records `steps` substeps over the awake tiles into cb. Caller executes cb. Sourced counts the springs here.
    // tileScale (TileCount entries, copied at record time): per-tile dt multiplier for this call, 0 for tiles that do
    // not step (their sources are skipped). null = 1 everywhere (sources inject even into tiles not in the list).
    public void Step(CommandBuffer cb, int steps, ComputeBuffer awakeTiles, int awakeCount, float[] tileScale = null)
    {
        if (steps <= 0 || awakeTiles == null || awakeCount <= 0) return;
        if (_sourcesDirty) { PackSources(); cb.SetBufferData(_bSources, _sourceData, 0, 0, Mathf.Max(1, _sourceCount)); }
        if (tileScale != null) { cb.SetBufferData(_bScale, tileScale); _scaleIsOnes = false; }
        else if (!_scaleIsOnes) { cb.SetBufferData(_bScale, _ones); _scaleIsOnes = true; }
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
        cb.SetComputeFloatParam(_cs, "_Seep", Seepage);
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
        if (tileScale == null) _springSourced += _springRate * Dt * steps;
        else
            for (int k = 0; k < MaxSources; k++)
                if (_sources[k].used) _springSourced += _sources[k].rate * Dt * tileScale[_sources[k].tile] * steps;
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
        cb.SetComputeBufferParam(_cs, k, "_TileGain", _bGain);
        cb.SetComputeBufferParam(_cs, k, "_TileBorder", _bBorder);
        cb.SetComputeBufferParam(_cs, k, "_TileScale", _bScale);
        cb.SetComputeBufferParam(_cs, k, "_TileSums", _bSums);
    }

    void SetGridParams(CommandBuffer cb)
    {
        cb.SetComputeIntParam(_cs, "_N", Grid.N);
        cb.SetComputeIntParam(_cs, "_L", WaterColumns.Layers);
        cb.SetComputeIntParam(_cs, "_Tiles", Tiles);
        cb.SetComputeIntParam(_cs, "_TileCount", TileCount);
    }

    // Zeroes _Flux/_FluxNew of the listed tiles (tiles just woken). Record before the next Step.
    public void ResetFlux(CommandBuffer cb, ComputeBuffer tiles, int count)
    {
        if (tiles == null || count <= 0) return;
        SetGridParams(cb);
        Bind(cb, _kReset);
        cb.SetComputeBufferParam(_cs, _kReset, "_AwakeTiles", tiles);
        cb.DispatchCompute(_cs, _kReset, _groupsPerTile, count, 1);
    }

    // Per-tile sums of depth, drained, lost and rained into TileSumsBuffer (all tiles).
    public void MeasureSums(CommandBuffer cb)
    {
        SetGridParams(cb);
        Bind(cb, _kSums);
        cb.DispatchCompute(_cs, _kSums, TileCount, 1, 1);
    }

    // Copies depth and velocity of the column rect (i0, j0, w, h) into `dst` (float4 per cell-layer:
    // depth, vel.x, vel.z, 0; index ((j - j0) * w + (i - i0)) * Layers + l). dst must hold w*h*Layers.
    public void Gather(CommandBuffer cb, int i0, int j0, int w, int h, ComputeBuffer dst)
    {
        if (dst == null || w <= 0 || h <= 0) return;
        SetGridParams(cb);
        cb.SetComputeIntParam(_cs, "_GI0", i0); cb.SetComputeIntParam(_cs, "_GJ0", j0);
        cb.SetComputeIntParam(_cs, "_GW", w); cb.SetComputeIntParam(_cs, "_GH", h);
        cb.SetComputeBufferParam(_cs, _kGather, "_Depth", _bDepth);
        cb.SetComputeBufferParam(_cs, _kGather, "_Vel", _bVel);
        cb.SetComputeBufferParam(_cs, _kGather, "_Gather", dst);
        cb.DispatchCompute(_cs, _kGather, (w * h * WaterColumns.Layers + 63) / 64, 1, 1);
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

    // Replaces the depth of the column rectangle (inclusive, clamped) from a full-size array; flux and velocity of the
    // rectangle are zeroed (its geometry changed), everything else is untouched. Terrain edits use this.
    public void UploadDepth(float[] depth, int i0, int j0, int i1, int j1)
    {
        if (depth == null || depth.Length != Count) throw new ArgumentException("depth must have Count entries");
        int n = Grid.N, L = WaterColumns.Layers;
        i0 = Mathf.Max(0, i0); j0 = Mathf.Max(0, j0); i1 = Mathf.Min(n - 1, i1); j1 = Mathf.Min(n - 1, j1);
        if (i1 < i0 || j1 < j0) return;
        int c = (i1 - i0 + 1) * L;
        var z4 = new Vector4[c]; var z2 = new Vector2[c];
        for (int j = j0; j <= j1; j++)
        {
            int s = (j * n + i0) * L;
            _bDepth.SetData(depth, s, s, c); _bPrev.SetData(depth, s, s, c);
            _bFlux.SetData(z4, 0, s, c); _bFluxNew.SetData(z4, 0, s, c); _bVel.SetData(z2, 0, s, c);
        }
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
                                  _bDepth, _bFlux, _bFluxNew, _bVel, _bDrained, _bLost, _bRained, _bFall, _bPrev, _bActivity,
                                  _bGain, _bBorder, _bScale, _bSums })
            b?.Release();
        _bGain = _bBorder = _bScale = _bSums = null;
        _bFloor = _bCeil = _bFlags = _bLinks = _bManning = _bRain = _bSources = _bAllTiles = _bTileAwake = null;
        _bDepth = _bFlux = _bFluxNew = _bVel = _bDrained = _bLost = _bRained = _bFall = _bPrev = _bActivity = null;
        _cbNow?.Release(); _cbNow = null;
    }
}
