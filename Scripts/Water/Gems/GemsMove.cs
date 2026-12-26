using System;
using UnityEngine;

// The square of GemsWater's maps moves on over the land: dx, dz cells, always whole blocks. What both squares have is carried over as it is, all the rest is laid out fresh.
// The outermost blocks of the old square are not carried over: at its edge the water was held at its level, as if the land ended there. Plain maths, no Unity objects.
public readonly struct GemsMove
{
    public const int Rim = GemsFlow.Block, Held = 4;   // cells: not carried over; at the very edge, where streams run in and out: there the water keeps its level
    public readonly int n, dx, dz, x0, z0, x1, z1;     // x0..x1, z0..z1: what is carried over, in cells of the new square
    public GemsMove(int n, int dx, int dz)
    {
        if (dx % GemsFlow.Block != 0 || dz % GemsFlow.Block != 0) throw new ArgumentException("GemsMove: not whole blocks");
        this.n = n; this.dx = dx; this.dz = dz; x0 = Mathf.Max(0, Rim - dx); z0 = Mathf.Max(0, Rim - dz); x1 = Mathf.Min(n, n - Rim - dx); z1 = Mathf.Min(n, n - Rim - dz); if (x1 <= x0 || z1 <= z0) x0 = z0 = x1 = z1 = 0;
    }
    public bool Any => x1 > x0;
    public bool Kept(int i, int j) => i >= x0 && i < x1 && j >= z0 && j < z1;
    public int Was(int q) => q + dz * n + dx;          // the cell of the old square; only for what is carried over
    int Blocks => (n + GemsFlow.Block - 1) / GemsFlow.Block;
    public bool KeptBlock(int k) => Kept(k % Blocks * GemsFlow.Block, k / Blocks * GemsFlow.Block);
    public int WasBlock(int k) => k + dz / GemsFlow.Block * Blocks + dx / GemsFlow.Block;
    public int NowBlock(int was) { int a = was % Blocks - dx / GemsFlow.Block, b = was / Blocks - dz / GemsFlow.Block; return a >= 0 && b >= 0 && a < Blocks && b < Blocks && Kept(a * GemsFlow.Block, b * GemsFlow.Block) ? b * Blocks + a : -1; }   // -1: left behind
    public void Take<T>(T[] was, T[] now, int per = 1) { for (int j = z0; j < z1; j++) Array.Copy(was, Was(j * n + x0) * per, now, (j * n + x0) * per, (x1 - x0) * per); }
}
