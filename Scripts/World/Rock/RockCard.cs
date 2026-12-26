using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Asks the graphics card for the rock of the mountains and of the Mediterranean shores (WorldRock.compute). A thread asks and waits; whoever has the card answers from the main thread (WorldRockCard). No answer: the thread works it out itself, with the same result to a few centimetres.
public abstract class RockCard
{
    // As in WorldRock.compute. x, z: from the middle of its square; slot: which of the request's squares, below 0: no rock there
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct Spot { public float x, z, ground, pond; public int slot; public float X0, Z0, at; public const int Bytes = 32; }

    // As in WorldShore.hlsl: a place on a Mediterranean shore, all that is the same from top to bottom there (MediShores.Square.Column)
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct Shore { public float X, Z, ground, top, wall, edge, great, many, roof; public const int Bytes = 36; public static Shore None => new Shore { edge = -1000f, roof = -1e6f }; }

    public sealed class Request
    {
        public readonly List<DolomiteMountains.Square> squares = new List<DolomiteMountains.Square>(4); public Spot[] spots; public Shore[] shores; public int count; public float spacing;       // the land far off: how high you stand at each spot
        // shores: null, or this is a chunk of a Mediterranean shore and they go instead of the spots
        public bool grid; public Vector3 origin; public int nx, ny, nz;       // a chunk: x and z of the spots, ny points over each other from origin.y on
        public uint[] rock; public Vector2[] tops; public volatile bool good; readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);
        public Request(int spots) { this.spots = Lent<Spot>.Take(spots); }
        // Its arrays may serve the next one: only after a good answer, when whoever has the card is through with it, and when nobody reads them any more
        public void Done(bool rockToo) { if (!good) return; Back(); if (rockToo) { Lent<uint>.Give(rock); rock = null; } }
        public void Back() { Lent<Spot>.Give(spots); Lent<Shore>.Give(shores); spots = null; shores = null; }
        // Whether the place put last may have rock between two heights that shows
        public bool Meets(float low, float high, float safe) { if (shores != null) { ref var h = ref shores[count - 1]; return high - h.ground > -safe && low <= h.roof + 2f; } ref var s = ref spots[count - 1]; return s.slot >= 0 && high - s.ground > -safe && low <= squares[s.slot].Roof(s.x, s.z) + 2f; }
        // false: its landform is another than the mountains and the shores, or there are both in it
        public bool Put(WorldGround g, float px, float pz, float step)
        {
            var f = g.FormAt(px, pz, step, out float x, out float z, out float level, out float land); float under = g.Under(px, pz, step); if (f == null) { spots[count++] = new Spot { slot = -1, ground = under }; if (shores != null) shores[count - 1] = Shore.None; return true; }
            if (f is MediShores.Square m) { if (!grid || level != 0f || squares.Count > 0) return false; if (shores == null) { shores = Lent<Shore>.Take(spots.Length); for (int i = 0; i < count; i++) shores[i] = Shore.None; } shores[count++] = m.Column(x, z, land); return true; } if (shores != null || !(f is DolomiteMountains.Square q)) return false;
            int k = squares.IndexOf(q); if (k < 0) { k = squares.Count; squares.Add(q); } spots[count++] = new Spot { x = x, z = z, ground = under, pond = q.PondOut(x, z), slot = k, X0 = (float)q.x, Z0 = (float)q.z, at = q.Step }; return true;
        }
        public void Answer(bool good) { this.good = good; _done.Set(); }
        public bool Wait(int ms) => _done.Wait(ms) && good;
    }
    // Arrays used again and again: hundreds of these a second, of up to 170 KB, made the heap grow and everything stand still meanwhile. As long as asked for, with old numbers in them
    public static class Lent<T>
    {
        const int kMost = 64; static readonly System.Collections.Concurrent.ConcurrentDictionary<int, System.Collections.Concurrent.ConcurrentBag<T[]>> _free = new System.Collections.Concurrent.ConcurrentDictionary<int, System.Collections.Concurrent.ConcurrentBag<T[]>>();
        public static T[] Take(int n) => _free.TryGetValue(n, out var b) && b.TryTake(out var a) ? a : new T[n];
        public static void Give(T[] a) { if (a == null) return; var b = _free.GetOrAdd(a.Length, _ => new System.Collections.Concurrent.ConcurrentBag<T[]>()); if (b.Count < kMost) b.Add(a); }
    }
    // false: nobody will answer (also on the main thread, which would wait for itself)
    public abstract bool Ask(Request r);

    // Half floats as the card packs them: m outside the rock, what grows on it
    public static float Near(uint v) => Half(v & 65535u); public static float Leaf(uint v) => Half(v >> 16);
    static float Half(uint h) { uint e = h >> 10 & 31u, m = h & 1023u; if (e == 0) return ((h & 32768u) != 0 ? -1f : 1f) * m * 5.9604645e-8f; return System.BitConverter.Int32BitsToSingle((int)((h & 32768u) << 16 | (e + 112u) << 23 | m << 13)); }
}
