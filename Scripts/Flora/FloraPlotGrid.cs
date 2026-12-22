using System;
using System.Collections.Generic;
using UnityEngine;

// A coarse grid over PlantScatter's built plots, for the box queries (GetObstacles, GetInstances, GetClimbables): a query
// looks at the plots near its box instead of the whole cache (up to 16k plots, every quarter to half second per caller).
//
// Same answers in the same order as a walk over the scatter's plot dictionary. Order matters to the callers (which bark
// collider is cooked first, ties between equally near trunks), so every plot has a slot numbered as Dictionary numbers its
// entries -- a new key takes the slot freed last, else the next one -- and Query returns its hits by slot.
//
// A plot is a sphere (centre, reach) filed under the cell of its centre. Query widens the box by kSmallReach, so plots
// with more reach than that (a plot over a cliff or a cave), or with a centre no cell can hold, sit in a list that is
// always tested. Main thread only; no garbage once its arrays have grown.
internal sealed class FloraPlotGrid<T> where T : class
{
    const float kCell = 64f, kSmallReach = 48f, kMaxCoord = 1e7f;

    struct Slot
    {
        public T item;             // null: free, or nothing to find here (an empty plot keeps its place in the order)
        public Vector3 centre;
        public float reach;
        public long cell;
        public int next, prev;     // the cell's list, -1 ends it
        public bool filed, large;
    }

    Slot[] _slots = new Slot[256];
    int _count;                                                       // slots ever used since Clear
    readonly Stack<int> _free = new Stack<int>();
    readonly Dictionary<long, int> _slotOf = new Dictionary<long, int>();
    readonly Dictionary<long, int> _heads = new Dictionary<long, int>();   // cell -> first slot
    readonly List<int> _large = new List<int>();
    int[] _found = new int[64];
    readonly List<T> _hits = new List<T>(64);

    public int Count => _slotOf.Count;

    // Adds the plot, or replaces the one that key held. findable = false: it only keeps its place in the order.
    public void Set(long key, T item, Vector3 centre, float reach, bool findable)
    {
        if (_slotOf.TryGetValue(key, out int s)) Unfile(s);
        else
        {
            s = _free.Count > 0 ? _free.Pop() : _count++;
            if (s >= _slots.Length) Array.Resize(ref _slots, _slots.Length * 2);
            _slotOf.Add(key, s);
        }
        _slots[s] = new Slot { next = -1, prev = -1 };
        if (!findable) return;
        ref Slot e = ref _slots[s];
        e.item = item; e.centre = centre; e.reach = reach; e.filed = true;
        // written so that a NaN counts as large
        e.large = !(reach <= kSmallReach && Mathf.Abs(centre.x) < kMaxCoord && Mathf.Abs(centre.y) < kMaxCoord && Mathf.Abs(centre.z) < kMaxCoord);
        if (e.large) { _large.Add(s); return; }
        e.cell = Pack(CellOf(centre.x), CellOf(centre.y), CellOf(centre.z));
        if (_heads.TryGetValue(e.cell, out int head)) { e.next = head; _slots[head].prev = s; }
        _heads[e.cell] = s;
    }

    public void Remove(long key)
    {
        if (!_slotOf.TryGetValue(key, out int s)) return;
        Unfile(s);
        _slots[s] = default;
        _slotOf.Remove(key);
        _free.Push(s);
    }

    public void Clear()
    {
        Array.Clear(_slots, 0, _count);
        _count = 0;
        _free.Clear(); _slotOf.Clear(); _heads.Clear(); _large.Clear();
        _hits.Clear();
    }

    // The plots whose sphere, grown by pad, meets the box [lo, hi]. The list is reused by the next Query.
    public List<T> Query(Vector3 lo, Vector3 hi, float pad)
    {
        _hits.Clear();
        double m = (double)pad + kSmallReach + 1.0;   // a metre over: float rounding of the sphere test far from the origin
        double x0 = Math.Floor((lo.x - m) / kCell), x1 = Math.Floor((hi.x + m) / kCell);
        double y0 = Math.Floor((lo.y - m) / kCell), y1 = Math.Floor((hi.y + m) / kCell);
        double z0 = Math.Floor((lo.z - m) / kCell), z1 = Math.Floor((hi.z + m) / kCell);
        double cells = (x1 - x0 + 1.0) * (y1 - y0 + 1.0) * (z1 - z0 + 1.0);
        const double kLimit = 2.0 * kMaxCoord / kCell;
        bool bounded = x1 >= x0 && y1 >= y0 && z1 >= z0 && Math.Abs(x0) < kLimit && Math.Abs(x1) < kLimit
                    && Math.Abs(y0) < kLimit && Math.Abs(y1) < kLimit && Math.Abs(z0) < kLimit && Math.Abs(z1) < kLimit;
        if (!bounded || cells > _heads.Count)
        {
            // More cells than there are (or no proper box): every plot, in order.
            for (int s = 0; s < _count; s++)
                if (_slots[s].filed && Meets(ref _slots[s], lo, hi, pad)) _hits.Add(_slots[s].item);
            return _hits;
        }

        int n = 0;
        for (int i = 0; i < _large.Count; i++) Test(_large[i], lo, hi, pad, ref n);
        for (int x = (int)x0; x <= (int)x1; x++)
            for (int y = (int)y0; y <= (int)y1; y++)
                for (int z = (int)z0; z <= (int)z1; z++)
                {
                    if (!_heads.TryGetValue(Pack(x, y, z), out int s)) continue;
                    for (; s >= 0; s = _slots[s].next) Test(s, lo, hi, pad, ref n);
                }
        Array.Sort(_found, 0, n);
        for (int i = 0; i < n; i++) _hits.Add(_slots[_found[i]].item);
        return _hits;
    }

    void Test(int s, Vector3 lo, Vector3 hi, float pad, ref int n)
    {
        if (!Meets(ref _slots[s], lo, hi, pad)) return;
        if (n == _found.Length) Array.Resize(ref _found, n * 2);
        _found[n++] = s;
    }

    static bool Meets(ref Slot e, Vector3 lo, Vector3 hi, float pad)
    {
        float pr = e.reach + pad;
        Vector3 c = e.centre;
        return !(c.x + pr < lo.x || c.x - pr > hi.x || c.y + pr < lo.y || c.y - pr > hi.y || c.z + pr < lo.z || c.z - pr > hi.z);
    }

    void Unfile(int s)
    {
        ref Slot e = ref _slots[s];
        if (!e.filed) return;
        e.filed = false;
        if (e.large) { _large.Remove(s); return; }
        if (e.next >= 0) _slots[e.next].prev = e.prev;
        if (e.prev >= 0) _slots[e.prev].next = e.next;
        else if (e.next >= 0) _heads[e.cell] = e.next;
        else _heads.Remove(e.cell);
    }

    static int CellOf(float v) => (int)Math.Floor(v / (double)kCell);
    static long Pack(int x, int y, int z) => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (uint)(z & 0x1FFFFF);
}
