using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Asks the graphics card for the rock of the mountains (WorldRock.compute). A thread asks and waits; whoever has the card answers from the main thread (WorldRockCard). No answer: the thread works it out itself, with the same result to a few centimetres.
public abstract class RockCard
{
    // As in WorldRock.compute. x, z: from the middle of its square; slot: which of the request's squares, below 0: no rock there
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct Spot { public float x, z, ground, pond; public int slot; public float X0, Z0, at; public const int Bytes = 32; }

    public sealed class Request
    {
        public readonly List<DolomiteMountains.Square> squares = new List<DolomiteMountains.Square>(4); public Spot[] spots; public int count; public float spacing;       // the land far off: how high you stand at each spot
        public bool grid; public Vector3 origin; public int nx, ny, nz;       // a chunk: x and z of the spots, ny points over each other from origin.y on
        public uint[] rock; public Vector2[] tops; public volatile bool good; readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);
        public Request(int spots) { this.spots = Lent<Spot>.Take(spots); }
        // Its arrays may serve the next one: only after a good answer, when whoever has the card is through with it, and when nobody reads them any more
        public void Done(bool rockToo) { if (!good) return; Lent<Spot>.Give(spots); spots = null; if (rockToo) { Lent<uint>.Give(rock); rock = null; } }
        // false: its landform is another than the mountains
        public bool Put(WorldGround g, float px, float pz, float step)
        {
            var f = g.FormAt(px, pz, step, out float x, out float z, out _, out _); float under = g.Under(px, pz, step); if (f == null) { spots[count++] = new Spot { slot = -1, ground = under }; return true; } if (!(f is DolomiteMountains.Square q)) return false;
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
