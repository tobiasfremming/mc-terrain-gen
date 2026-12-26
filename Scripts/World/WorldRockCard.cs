using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The rock of the mountains and the Mediterranean shores on the graphics card, for the threads that build the land (RockCard). Step on the main thread, a few times a frame: it hands the card what was asked for since, and gives the answers out when they are back.
public sealed class WorldRockCard : RockCard, IDisposable
{
    const int kSquares = 48, kGrids = 8, kTops = 16384, kMap = DolomiteMountains.Square.CardSide * DolomiteMountains.Square.CardSide * DolomiteMountains.Square.CardMaps, kColumns = 65 * 65, kPoints = 40 * 40 * 40;
    static readonly int kSh = Shader.PropertyToID("_Shores"); readonly int _shore; readonly ComputeBuffer _shores; readonly Shore[] _places = new Shore[kGrids * kColumns];
    static readonly int kSq = Shader.PropertyToID("_Squares"), kSp = Shader.PropertyToID("_Spots"), kRo = Shader.PropertyToID("_Rock"), kTo = Shader.PropertyToID("_Tops"), kMany = Shader.PropertyToID("_Many"), kStep = Shader.PropertyToID("_Step"), kSpacing = Shader.PropertyToID("_Spacing");
    readonly ComputeShader _c; readonly int _grid, _top, _main; readonly ComputeBuffer _squares, _gridSpots, _topSpots, _rock, _tops; readonly Vector4[] _at = new Vector4[32]; readonly Spot[] _spots = new Spot[Mathf.Max(kTops, kGrids * kColumns)]; readonly float[] _maps = new float[kMap];
    sealed class Slot { public DolomiteMountains.Square of; public int used; } readonly Slot[] _slots = new Slot[kSquares]; readonly Dictionary<DolomiteMountains.Square, int> _where = new Dictionary<DolomiteMountains.Square, int>(); int _batch;
    readonly ConcurrentQueue<Request> _asked = new ConcurrentQueue<Request>(); readonly LinkedList<Request> _waiting = new LinkedList<Request>(); readonly List<Batch> _flying = new List<Batch>(); sealed class Batch { public List<Request> of; public AsyncGPUReadbackRequest back; public bool grid; }
    volatile bool _over; volatile int _seen; public int Grids, Tops, Shores;      // answered so far

    public WorldRockCard(ComputeShader c)
    {
        _c = c; _main = Thread.CurrentThread.ManagedThreadId; _grid = c.FindKernel("Grid"); _top = c.FindKernel("Tops"); _shore = c.FindKernel("Shores"); _shores = new ComputeBuffer(kGrids * kColumns, Shore.Bytes); _seen = Environment.TickCount; for (int i = 0; i < kSquares; i++) _slots[i] = new Slot(); _squares = new ComputeBuffer(kSquares * kMap, 4); _gridSpots = new ComputeBuffer(kGrids * kColumns, Spot.Bytes); _topSpots = new ComputeBuffer(kTops, Spot.Bytes); _rock = new ComputeBuffer(kGrids * kPoints, 4); _tops = new ComputeBuffer(kTops, 8);
    }
    public override bool Ask(Request r)
    {
        if (_over || Thread.CurrentThread.ManagedThreadId == _main || Environment.TickCount - _seen > 1500 || r.squares.Count > kSquares || (r.grid ? r.count > kColumns || r.count * r.ny > kPoints : r.count > kTops)) return false; _asked.Enqueue(r); if (_over) r.Answer(false); return true;
    }

    public void Step()
    {
        _seen = Environment.TickCount; for (int i = 0; i < _flying.Count;) { var b = _flying[i]; if (!b.back.done) { i++; continue; } _flying.RemoveAt(i); Give(b); } while (_asked.TryDequeue(out var r)) _waiting.AddLast(r);
        // chunks before the land far off: they are where you stand
        for (int n = 0; n < 3 && Send(true); n++) { } for (int n = 0; n < 2 && Send(true, true); n++) { } for (int n = 0; n < 2 && Send(false); n++) { }
    }
    void Give(Batch b)
    {
        bool good = !b.back.hasError; if (b.grid) { var d = good ? b.back.GetData<uint>() : default; int at = 0; foreach (var r in b.of) { int n = r.nx * r.ny * r.nz; if (good) { r.rock = Lent<uint>.Take(n); Unity.Collections.NativeArray<uint>.Copy(d, at, r.rock, 0, n); if (r.shores != null) Shores++; else Grids++; } at += n; r.Answer(good); } }
        else { var d = good ? b.back.GetData<Vector2>() : default; int at = 0; foreach (var r in b.of) { if (good) { r.tops = new Vector2[r.count]; Unity.Collections.NativeArray<Vector2>.Copy(d, at, r.tops, 0, r.count); Tops++; } at += r.count; r.Answer(good); } }
    }
    // As many as fit together of one kind; false: there is none
    bool Send(bool grid, bool shore = false)
    {
        Batch b = null; int n = 0; Request first = null; _batch++;
        for (var k = _waiting.First; k != null;)
        {
            var next = k.Next; var r = k.Value; k = next; if (r.grid != grid || r.shores != null != shore) continue; if (first != null && (grid ? r.nx != first.nx || r.ny != first.ny || r.nz != first.nz || b.of.Count >= kGrids : r.spacing != first.spacing || n + r.count > kTops)) continue; if (!Room(r)) continue;
            if (first == null) { first = r; b = new Batch { grid = grid, of = new List<Request>() }; } if (grid) _at[b.of.Count] = new Vector4(r.origin.x, r.origin.y, r.origin.z, r.spacing); b.of.Add(r); if (shore) { Array.Copy(r.shores, 0, _places, n, r.count); n += r.count; } else for (int i = 0; i < r.count; i++) { var s = r.spots[i]; if (s.slot >= 0) s.slot = _where[r.squares[s.slot]]; _spots[n++] = s; } _waiting.Remove(r);
        }
        if (b == null) return false; int kernel = shore ? _shore : grid ? _grid : _top; if (shore) { _shores.SetData(_places, 0, 0, n); _c.SetBuffer(kernel, kSh, _shores); } else { var spots = grid ? _gridSpots : _topSpots; spots.SetData(_spots, 0, 0, n); _c.SetBuffer(kernel, kSq, _squares); _c.SetBuffer(kernel, kSp, spots); }
        if (grid) { int all = first.nx * first.ny * first.nz * b.of.Count, g = (all + 63) / 64; _c.SetInts(kMany, first.nx, first.ny, first.nz, b.of.Count); _c.SetVectorArray(kStep, _at); _c.SetBuffer(kernel, kRo, _rock); _c.Dispatch(kernel, Mathf.Min(g, 1024), (g + 1023) / 1024, 1); b.back = AsyncGPUReadback.Request(_rock, all * 4, 0); }
        else { _c.SetInts(kMany, n, 0, 0, 0); _c.SetFloat(kSpacing, first.spacing); _c.SetBuffer(kernel, kTo, _tops); _c.Dispatch(kernel, (n + 63) / 64, 1, 1); b.back = AsyncGPUReadback.Request(_tops, n * 8, 0); }
        _flying.Add(b); return true;
    }
    // Its squares on the card; false: not in this batch any more
    bool Room(Request r)
    {
        int need = 0, free = 0; foreach (var q in r.squares) if (_where.TryGetValue(q, out int k)) _slots[k].used = _batch; else need++; if (need == 0) return true; foreach (var s in _slots) if (s.used != _batch) free++; if (free < need) return false;
        foreach (var q in r.squares)
        {
            if (_where.ContainsKey(q)) continue; int old = -1; for (int i = 0; i < kSquares; i++) if (_slots[i].used != _batch && (old < 0 || _slots[i].used < _slots[old].used)) old = i; var s = _slots[old]; if (s.of != null) _where.Remove(s.of); s.of = q; s.used = _batch; _where[q] = old; q.Card(_maps, 0); _squares.SetData(_maps, 0, old * kMap, kMap);
        }
        return true;
    }
    // Nobody needs what was asked for so far
    public void Drop() { while (_asked.TryDequeue(out var r)) _waiting.AddLast(r); foreach (var r in _waiting) r.Answer(false); _waiting.Clear(); foreach (var b in _flying) foreach (var r in b.of) r.Answer(false); }
    public void Dispose()
    {
        _over = true; AsyncGPUReadback.WaitAllRequests(); foreach (var b in _flying) foreach (var r in b.of) r.Answer(false); _flying.Clear(); foreach (var r in _waiting) r.Answer(false); _waiting.Clear(); while (_asked.TryDequeue(out var q)) q.Answer(false); foreach (var b in new[] { _shores, _squares, _gridSpots, _topSpots, _rock, _tops }) b.Release();
    }
}
