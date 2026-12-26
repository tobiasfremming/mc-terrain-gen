using System;
using System.Collections.Generic;
using UnityEngine;

public enum SnowShape { Round, Boot, Drag, Paw }

// One mark in the snow, as it was made. 48 bytes; all there is to know to make it again.
public struct SnowPrint
{
    public Vector3 under;           // the middle of its underside, world
    public float radius;
    public Vector2 along;           // from there to its end, along the ground: half its length, and which way it points
    public float leave, rim;        // share of the snow it leaves lying; height of the rim, a share of its depth
    public sbyte shape, side;       // SnowShape; -1 left, 1 right
    public byte toes, own;          // own: a number that makes it unlike the others
    public float depth;             // m of snow there was
    public float fill;              // SnowPrints.Fill then: what has filled it since is the difference
    public float sand;              // m a storm's drifts could be deep then (SnowField), 0: none
    public float Reach => ReachIn(depth + sand);
    public float ReachIn(float now) => radius + along.magnitude + 0.2f + 0.9f * Mathf.Max(depth, now);     // m from its middle: beyond, SnPrint of SnowField.compute changes nothing
}

// Every mark in the snow, the newest hundred thousand, by tiles of the ground, so a trail is still there when one comes back (as TerrainModificationCache does
// it for the terrain). For this run only; to save it, write the prints from Oldest to Newest and Fill.
// SnowSystem keeps it, not SnowField: that goes when the viewer stands where no snow is, and the trail on the mountain stays.
public sealed class SnowPrints
{
    public const int Most = 100000;
    public const float Tile = 3f;       // m
    struct Slot { public SnowPrint print; public int number, next, before; }     // number: which print it holds, -1 none; the neighbours in its tile, by number
    struct List { public int first, last; }

    readonly Slot[] _slots;
    readonly Dictionary<long, List> _tiles = new Dictionary<long, List>(2048);
    int _next, _oldest, _look;
    float _reach;

    public int Count { get; private set; }
    public double Fill;                 // m that have filled prints since the start, by time, wind and snowfall
    public int Oldest => _oldest;
    public int Newest => _next - 1;
    public int Tiles => _tiles.Count;

    readonly bool _sand;
    // sand: every print counts, for they stand on each other (SandField); fewer than 24 on one spot. And they reach further.
    public SnowPrints(int most = Most, bool sand = false) { _sand = sand; _slots = new Slot[most]; for (int i = 0; i < most; i++) _slots[i].number = -1; }

    static int At(float x) => Mathf.FloorToInt(x / Tile);
    static long Key(int x, int z) => (long)x << 32 | (uint)z;
    static long Key(in SnowPrint p) => Key(At(p.under.x), At(p.under.z));

    public bool Get(int number, out SnowPrint p)
    {
        ref var s = ref _slots[number % _slots.Length]; p = s.print;
        return s.number == number;
    }

    // Its number. One that lies where a late one of the same kind does takes its place; and of many on one spot only the last few count, so a much trodden place
    // stays quick to make again.
    public int Add(in SnowPrint p)
    {
        long key = Key(p); int number = _next++;
        if (_tiles.TryGetValue(key, out var l))
            for (int k = l.last, i = 0, here = 0; k >= 0; i++)
            {
                ref var s = ref _slots[k % _slots.Length]; int before = s.before;
                if (!_sand && i < 24 && Same(s.print, p)) { Remove(k); break; }
                if (s.print.radius < 1.5f * p.radius && s.print.shape == p.shape && (s.print.under - p.under).sqrMagnitude < 0.12f * 0.12f && ++here > (_sand ? 24 : 1)) Remove(k);
                k = before;
            }
        int at = number % _slots.Length;
        if (_slots[at].number >= 0) Remove(_slots[at].number);      // full: the oldest goes
        _slots[at] = new Slot { print = p, number = number, next = -1, before = -1 };
        if (_tiles.TryGetValue(key, out l)) { _slots[l.last % _slots.Length].next = number; _slots[at].before = l.last; l.last = number; }
        else l = new List { first = number, last = number };
        _tiles[key] = l; Count++; _reach = Mathf.Max(_reach, ReachOf(p));
        if (_next - _oldest > _slots.Length) _oldest = _next - _slots.Length;
        return number;
    }
    float ReachOf(in SnowPrint p) => _sand ? SandReach(p) : p.Reach;
    public static float SandReach(in SnowPrint p) => p.along.magnitude + 1.8f * p.radius + 0.34f;     // SandPrint of SandField.hlsl changes nothing beyond
    static bool Same(in SnowPrint a, in SnowPrint b)
    {
        float near = 0.15f * b.radius;
        return a.shape == b.shape && a.side == b.side && Mathf.Abs(a.radius - b.radius) < near && (a.under - b.under).sqrMagnitude < near * near && (a.along - b.along).sqrMagnitude < near * near && Mathf.Abs(a.depth - b.depth) < 0.005f;
    }

    void Remove(int number)
    {
        ref var s = ref _slots[number % _slots.Length]; long key = Key(s.print); var l = _tiles[key];
        if (s.before >= 0) _slots[s.before % _slots.Length].next = s.next; else l.first = s.next;
        if (s.next >= 0) _slots[s.next % _slots.Length].before = s.before; else l.last = s.before;
        if (l.first < 0) _tiles.Remove(key); else _tiles[key] = l;
        s.number = -1; Count--;
    }

    public void Clear() { while (_oldest < _next) { if (Get(_oldest, out _)) Remove(_oldest); _oldest++; } }

    // Lets go of the oldest, as far as they have filled up, and of any that lie where no snow is now (cm at a place, may be null). A few a call.
    public void Forget(float fade, System.Func<Vector3, float> depthAt = null, float least = 0.003f)
    {
        for (int i = 0; i < 16 && depthAt != null && Count > 0; i++)
        {
            _look = (_look + 1) % Mathf.Min(_slots.Length, _next);
            if (_slots[_look].number >= 0 && depthAt(_slots[_look].print.under) < 0.2f) Remove(_slots[_look].number);
        }
        for (int i = 0; i < 64 && _oldest < _next; i++, _oldest++)
        {
            ref var s = ref _slots[_oldest % _slots.Length];
            if (s.number != _oldest) continue;
            if ((s.print.depth + s.print.sand) * Mathf.Exp((float)(s.print.fill - Fill) / fade) > least) return;      // in a drift it is deeper than the cover: forgotten too early, half of it is missing where a tile is made again
            Remove(_oldest);
        }
    }

    // The numbers of all prints that touch a rectangle of the ground (m), in the order they were made.
    public int Gather(Vector2 from, Vector2 to, int[] into)
    {
        int n = 0;
        if (Count == 0) return 0;
        int x0 = At(from.x - _reach), x1 = At(to.x + _reach), z0 = At(from.y - _reach), z1 = At(to.y + _reach);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                if (!_tiles.TryGetValue(Key(x, z), out var l)) continue;
                for (int k = l.first; k >= 0 && n < into.Length;)
                {
                    ref var s = ref _slots[k % _slots.Length]; float r = ReachOf(s.print); var p = s.print.under;
                    if (p.x + r > from.x && p.x - r < to.x && p.z + r > from.y && p.z - r < to.y) into[n++] = k;
                    k = s.next;
                }
            }
        Array.Sort(into, 0, n);
        return n;
    }
}
