using System;
using System.Runtime.InteropServices;
using UnityEngine;

// The corner pass of the water field's surface (Shaders/Water/Field/WaterFieldCorners.compute): for every cell-layer of
// the drawn square (columns i0..i0+side-1, j0..j0+side-1, all layers) the heights of its quad's four corners, read
// straight from the sim's GPU buffers. A corner is the average surface of the wet cells around it that are linked in
// the same layer (and within FallDrop of the cell's own surface: a fall leaves a gap for the fall sheet, not a ramp),
// clamped to their ceilings; a corner with no wet linked cell sinks Sink under the lowest floor around it, so the
// terrain cuts the water at the contact line. Wet = drawn depth (clamped to the ceiling) > WetDepth, and not full (a
// layer filled to its ceiling is pressurised: no free surface, no quad).
// Corner k of cell-layer q (q = local column * Layers + layer, local column = (j - j0) * side + (i - i0)) is entry
// q * 4 + k, k = sx + 2 sz (sx, sz = 1 on the +x / +z side). Per corner: height, depth (the mean over its cells, dry
// ones 0, faded in with their summed weight; 0 when none is wet), velocity and surface gradient packed as two halves each.
// (2026-12-19 grid fix: cells weigh in over 0.5 .. 1.5 WetDepth instead of switching at WetDepth.)
// Wet corners of flowing thin water carry the thin lift (ThinLift etc. below, set by WaterFieldSurfaceRenderer; mirror
// WaterFieldSurfaceRenderer.ThinLift), added before the dry clamp. A second pass (CSShareDry) gives every dry grid vertex
// one height across the drawn quads that share it - the minimum of their clamped heights - so the shore has no steps.
// ListCells then lists the cell-layers whose quad is drawn (a corner over DepthFoot: the shader's own cull), in ascending
// order, for the indirect draw: DrawCells and DrawArgs.
public sealed class WaterFieldCorners : IDisposable
{
    public const float WetDepth = 0.01f, Sink = 0.05f;
    // WF_DEPTH_FOOT (Shaders/Water/Field/WaterFieldDraw.hlsl): a quad with every corner at or under it is not drawn, and
    // CSShareDry uses the same rule. Keep the two identical.
    public const float DepthFoot = 0.001f;
    // A cell-layer with water within FullTol of its ceiling is full (pressurised): no free surface, not drawn, not in its
    // neighbours' corners. A neighbour whose ceiling is RoofTol or more under a corner's reference surface is left out of it.
    public const float FullTol = 0.01f, RoofTol = 0.05f;

    [StructLayout(LayoutKind.Sequential)]
    public struct Corner
    {
        public float height, depth;
        public uint vel, grad;   // f16 x | f16 z << 16
        public Vector2 Velocity => Unpack(vel);
        public Vector2 Gradient => Unpack(grad);
        static Vector2 Unpack(uint u) => new Vector2(Mathf.HalfToFloat((ushort)(u & 0xffff)), Mathf.HalfToFloat((ushort)(u >> 16)));
    }

    public float FallDrop = 1.5f;
    // The thin-water lift (the surface renderer's tunables; these defaults are its defaults).
    public float ThinLift = 0.05f, ThinSpeedFull = 0.15f;
    public float ThinSlopeLo = WaterFieldSurfaceRenderer.ThinSlopeLo, ThinSlopeHi = WaterFieldSurfaceRenderer.ThinSlopeHi;

    readonly ComputeShader _cs;
    readonly int _k, _kShare, _kSum, _kTotal, _kWrite;
    ComputeBuffer _buf, _raw;
    ComputeBuffer _mask;                      // 64 bits per 64 cell-layers: whose quad is drawn (CSShareDry)
    ComputeBuffer _first, _sums, _sumFirst;   // the list's counts: per 64 cell-layers, and per 64 of those
    GraphicsBuffer _cells, _counts, _args;
    int _side;

    public ComputeBuffer Buffer => _buf;
    public int Side => _side;
    // The draw list (local cell-layers) and its IndirectDrawArgs, as of the last ListCells.
    public GraphicsBuffer DrawCells => _cells;
    public GraphicsBuffer DrawArgs => _args;

    public WaterFieldCorners(ComputeShader cs)
    {
        _cs = cs;
        _k = cs.FindKernel("CSCorners");
        _kShare = cs.FindKernel("CSShareDry");
        _kSum = cs.FindKernel("CSCellSum");
        _kTotal = cs.FindKernel("CSCellTotal");
        _kWrite = cs.FindKernel("CSCellWrite");
    }

    // Writes the corners of the square (immediate dispatch, before this frame's draws).
    public void Run(WaterFieldSim sim, WaterGrid g, int i0, int j0, int side)
    {
        int L = WaterColumns.Layers;
        int count = side * side * L * 4;
        if (_buf == null || _buf.count != count)
        {
            _buf?.Release(); _raw?.Release(); _mask?.Release();
            _buf = new ComputeBuffer(count, Marshal.SizeOf<Corner>());
            _raw = new ComputeBuffer(count, Marshal.SizeOf<Corner>());
            _mask = new ComputeBuffer((count / 4 + 63) / 64, 8);
        }
        _side = side;
        _cs.SetBuffer(_k, "_Floor", sim.FloorBuffer);
        _cs.SetBuffer(_k, "_Ceil", sim.CeilBuffer);
        _cs.SetBuffer(_k, "_Flags", sim.FlagsBuffer);
        _cs.SetBuffer(_k, "_Links", sim.LinksBuffer);
        _cs.SetBuffer(_k, "_Depth", sim.DepthBuffer);
        _cs.SetBuffer(_k, "_Vel", sim.VelocityBuffer);
        _cs.SetBuffer(_k, "_CornersRaw", _raw);
        _cs.SetBuffer(_kShare, "_Links", sim.LinksBuffer);
        _cs.SetBuffer(_kShare, "_CornersRaw", _raw);
        _cs.SetBuffer(_kShare, "_Corners", _buf);
        _cs.SetBuffer(_kShare, "_CellMask", _mask);
        _cs.SetInt("_N", g.N); _cs.SetInt("_L", L);
        _cs.SetInt("_I0", i0); _cs.SetInt("_J0", j0); _cs.SetInt("_W", side);
        _cs.SetFloat("_Cell", g.Cell);
        _cs.SetFloat("_WetDepth", WetDepth); _cs.SetFloat("_Sink", Sink); _cs.SetFloat("_FallDrop", FallDrop);
        _cs.SetFloat("_FullTol", FullTol); _cs.SetFloat("_RoofTol", RoofTol);
        _cs.SetFloat("_ThinLift", ThinLift); _cs.SetFloat("_ThinSpeedFull", ThinSpeedFull);
        _cs.SetFloat("_ThinSlopeLo", Mathf.Max(0f, ThinSlopeLo)); _cs.SetFloat("_ThinSlopeHi", Mathf.Max(ThinSlopeLo + 1e-4f, ThinSlopeHi));
        int cells = side * side * L;
        _cs.Dispatch(_k, (cells + 63) / 64, 1, 1);
        _cs.Dispatch(_kShare, (cells + 63) / 64, 1, 1);
    }

    // Lists the cell-layers of the last Run whose quad is drawn, and writes the draw's args (immediate dispatches).
    public void ListCells()
    {
        int cells = _side * _side * WaterColumns.Layers;
        int blocks = (cells + 63) / 64, sums = (blocks + 63) / 64;
        if (_cells == null || _cells.count != cells)
        {
            ReleaseList();
            _first = new ComputeBuffer(blocks, 4);
            _sums = new ComputeBuffer(sums, 4);
            _sumFirst = new ComputeBuffer(sums, 4);
            _cells = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cells, 4);
            // D3D11: an indirect-args buffer has no structured view, so the kernel writes a plain mirror that is copied over
            // (as GrassSystem's _counters / _args).
            _counts = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, 4, 4);
            _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, 4, 4);
            _args.SetData(new uint[] { 0, 1, 0, 0 });
        }
        _cs.SetInt("_W", _side); _cs.SetInt("_L", WaterColumns.Layers);
        _cs.SetInt("_Blocks", blocks); _cs.SetInt("_Sums", sums);
        _cs.SetBuffer(_kSum, "_CellMask", _mask);
        _cs.SetBuffer(_kSum, "_CellFirst", _first);
        _cs.SetBuffer(_kSum, "_CellSums", _sums);
        _cs.SetBuffer(_kTotal, "_CellSums", _sums);
        _cs.SetBuffer(_kTotal, "_CellSumFirst", _sumFirst);
        _cs.SetBuffer(_kTotal, "_DrawArgs", _counts);
        _cs.SetBuffer(_kWrite, "_CellMask", _mask);
        _cs.SetBuffer(_kWrite, "_CellFirst", _first);
        _cs.SetBuffer(_kWrite, "_CellSumFirst", _sumFirst);
        _cs.SetBuffer(_kWrite, "_DrawCells", _cells);
        _cs.Dispatch(_kSum, sums, 1, 1);
        _cs.Dispatch(_kTotal, (sums + 63) / 64, 1, 1);
        _cs.Dispatch(_kWrite, blocks, 1, 1);
        Graphics.CopyBuffer(_counts, _args);
    }

    void ReleaseList()
    {
        _first?.Release(); _sums?.Release(); _sumFirst?.Release();
        _cells?.Release(); _counts?.Release(); _args?.Release();
        _first = _sums = _sumFirst = null;
        _cells = _counts = _args = null;
    }

    // Tests: the drawn cell-layers, in list order.
    public uint[] ReadCellsNow()
    {
        var a = new uint[4];
        _counts.GetData(a);
        var list = new uint[a[0] / 6];
        if (list.Length > 0) _cells.GetData(list, 0, 0, list.Length);
        return list;
    }

    // Tests: the whole corner buffer.
    public Corner[] ReadNow()
    {
        var c = new Corner[_buf.count];
        _buf.GetData(c);
        return c;
    }

    public void Dispose()
    {
        _buf?.Release(); _raw?.Release(); _mask?.Release();
        _buf = _raw = _mask = null;
        ReleaseList();
    }
}
