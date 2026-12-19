using System.Collections.Generic;
using UnityEngine;

// The CPU side of the water field's batched point query (player-ripple-lookup, 2026-12-19): the cell-layers callers
// asked for, the batches in flight, and the answers that landed. No GPU here (WaterField records each batch with
// WaterFieldSim.GatherPoints into the slot's own buffers and reads it back asynchronously), so the bookkeeping is
// testable on its own.
//
// A caller asks a cell-layer (WaterGrid.Index); the next batch (at most MaxBatch) carries it; its float4 (depth, vel.x,
// vel.z, 0: CSGather's layout, one per point) lands 1-3 frames later and answers TryGet for KeepSeconds. Asks made
// every frame (the player's contact and its 3 x 3 prefetch) are served before one-off asks (wakes, drips, edit
// ripples), so a burst of those never delays them. Up to Slots batches fly at once, each in its own slot (its own
// GPU buffers, never refilled while its readback is pending). Asking a cell-layer already queued or in flight adds
// nothing, so a caller that asks every frame costs one point per round trip (16 B). No per-frame allocation once the
// collections have grown.
public sealed class WaterPointQueries
{
    public const int MaxBatch = 256;         // points per readback: 256 x 16 B = 4 KB
    public const int Slots = 2;              // batches in flight at once
    public const int MaxQueued = 1024;       // asks waiting for a batch; more are dropped (counted in Dropped)
    public const float KeepSeconds = 3f;     // an answer this old no longer answers (longer than the drips' 1 s rescan)
    const int PruneAbove = 4096;             // answers kept before the expired ones are pruned

    struct Answer { public Vector4 v; public float at; }

    readonly Dictionary<int, Answer> _answers = new Dictionary<int, Answer>();
    readonly List<int> _first = new List<int>(), _rest = new List<int>();   // every-frame asks, then one-off asks
    readonly HashSet<int> _queued = new HashSet<int>();
    readonly int[][] _flight = new int[Slots][];
    readonly int[] _flightCount = new int[Slots];
    readonly HashSet<int> _inFlight = new HashSet<int>();
    readonly List<int> _scratch = new List<int>();

    public WaterPointQueries() { for (int k = 0; k < Slots; k++) _flight[k] = new int[MaxBatch]; }

    public int Queued => _first.Count + _rest.Count;
    public int InFlight { get { int n = 0; for (int s = 0; s < Slots; s++) n += _flightCount[s]; return n; } }
    public int Answers => _answers.Count;
    // Asks dropped because the queue was full (a debug readout: should stay 0).
    public int Dropped { get; private set; }

    public bool SlotFree(int slot) => _flightCount[slot] == 0;

    // Adds cell-layer idx to a coming batch (nothing if it is queued or in flight already). everyFrame: served first;
    // a one-off ask already queued is moved up.
    public void Ask(int idx, bool everyFrame = false)
    {
        if (idx < 0 || _inFlight.Contains(idx)) return;
        if (_queued.Contains(idx))
        {
            if (everyFrame && _rest.Remove(idx)) _first.Add(idx);
            return;
        }
        if (Queued >= MaxQueued) { Dropped++; return; }
        (everyFrame ? _first : _rest).Add(idx); _queued.Add(idx);
    }

    // Moves up to MaxBatch asks (every-frame ones first, each list in asking order) into `slot` and writes their
    // cell-layers to dst; returns how many (0: nothing asked, or the slot is still in flight).
    public int TakeBatch(int slot, uint[] dst)
    {
        if (_flightCount[slot] > 0 || Queued == 0) return 0;
        int cap = Mathf.Min(MaxBatch, dst.Length), n = 0;
        n = Take(_first, slot, dst, n, cap);
        n = Take(_rest, slot, dst, n, cap);
        _flightCount[slot] = n;
        return n;
    }

    int Take(List<int> from, int slot, uint[] dst, int n, int cap)
    {
        int k = 0;
        for (; k < from.Count && n < cap; k++, n++)
        {
            int idx = from[k];
            _flight[slot][n] = idx; dst[n] = (uint)idx;
            _queued.Remove(idx); _inFlight.Add(idx);
        }
        from.RemoveRange(0, k);
        return n;
    }

    // Slot's batch landed: values[k] answers the k-th cell-layer TakeBatch wrote.
    public void Land(int slot, Vector4[] values, int count, float now)
    {
        int n = Mathf.Min(count, _flightCount[slot]);
        for (int k = 0; k < n; k++) _answers[_flight[slot][k]] = new Answer { v = values[k], at = now };
        DropFlight(slot);
        if (_answers.Count > PruneAbove) Prune(now);
    }

    // Slot's batch will not land (its readback failed or was abandoned): its cell-layers may be asked again.
    public void DropFlight(int slot)
    {
        for (int k = 0; k < _flightCount[slot]; k++) _inFlight.Remove(_flight[slot][k]);
        _flightCount[slot] = 0;
    }

    public void DropFlights() { for (int s = 0; s < Slots; s++) DropFlight(s); }

    // idx's last answer, if it landed within KeepSeconds before now.
    public bool TryGet(int idx, float now, out Vector4 v)
    {
        if (_answers.TryGetValue(idx, out Answer a) && now - a.at <= KeepSeconds) { v = a.v; return true; }
        v = default;
        return false;
    }

    public bool HasAnswer(int idx, float now) => TryGet(idx, now, out _);

    // The answers go (their water is out of date); asks and the batches in flight stay.
    public void ClearAnswers() => _answers.Clear();

    // Everything goes: answers, asks and the batches in flight (Begin, End, an applied edit, SettleNow).
    public void Clear()
    {
        _answers.Clear(); _first.Clear(); _rest.Clear(); _queued.Clear();
        DropFlights();
    }

    void Prune(float now)
    {
        _scratch.Clear();
        foreach (var kv in _answers) if (now - kv.Value.at > KeepSeconds) _scratch.Add(kv.Key);
        for (int k = 0; k < _scratch.Count; k++) _answers.Remove(_scratch[k]);
        _scratch.Clear();
    }
}
