using System;
using UnityEngine;

// The bed and the outline of one lake in a cave, read out of the rock. Plain maths, no Unity objects: it may run on any thread.
// Only the storey the lake lies on is read: each column from just over the water down to the first rock, or up out of it.
public sealed class GemsBasin
{
    public const float None = -1000f;   // m under the lake: no water here
    const float kOver = 0.4f, kStep = 0.5f, kUp = 6f;   // m: where the columns start over the water, how they are walked, how far up out of the rock

    public readonly int n; public readonly float step, level; public readonly Vector2 corner; public readonly float[] ground; public readonly bool[] wet;
    public bool Leaks { get; private set; }     // the water reaches the edge of the square: it is cut off there
    public int Wet { get; private set; }        // cells with water, 0 = there is no hollow here

    // density: above 0 in rock. seed: a place over the lake. deep: how far under the level the bed may lie. Rows: runs a function for 0..n-1, on any threads.
    public GemsBasin(Func<Vector3, float> density, Vector3 seed, float level, float deep, float size, Action<int, Action<int>> Rows)
    {
        this.level = level; step = Mathf.Max(0.5f, size / 320f); n = Mathf.CeilToInt(size / step) + 1; corner = new Vector2(seed.x, seed.z) - Vector2.one * (0.5f * (n - 1) * step); ground = new float[n * n]; wet = new bool[n * n];
        Rows(n, j => { for (int i = 0; i < n; i++) ground[j * n + i] = Bed(density, corner.x + i * step, corner.y + j * step, deep); });
        Fill();
    }

    float Bed(Func<Vector3, float> density, float x, float z, float deep)
    {
        float y = level + kOver; bool rock = density(new Vector3(x, y, z)) > 0f; float way = rock ? kStep : -kStep, end = rock ? level + kUp : level - deep;
        for (float at = y; rock ? at < end : at > end; at += way)
        {
            if (density(new Vector3(x, at + way, z)) > 0f == rock) continue;
            float inRock = rock ? at : at + way, inAir = rock ? at + way : at;
            for (int k = 0; k < 6; k++) { float mid = 0.5f * (inRock + inAir); if (density(new Vector3(x, mid, z)) > 0f) inRock = mid; else inAir = mid; }
            return 0.5f * (inRock + inAir);
        }
        return end;
    }

    // Water stands where it can get to from the middle; a hollow beside it stays dry.
    void Fill()
    {
        int from = -1; float near = 1e9f; for (int q = 0; q < ground.Length; q++) { if (ground[q] >= level) continue; float u = q % n - 0.5f * (n - 1), v = q / n - 0.5f * (n - 1), d = u * u + v * v; if (d < near) { near = d; from = q; } }
        if (from < 0) return; var open = new int[ground.Length]; int first = 0, last = 0; open[last++] = from; wet[from] = true;
        while (first < last)
        {
            int q = open[first++], x = q % n, z = q / n; Leaks |= x == 0 || z == 0 || x == n - 1 || z == n - 1;
            void Try(int o) { if (!wet[o] && ground[o] < level) { wet[o] = true; open[last++] = o; } }
            if (x > 0) Try(q - 1); if (x < n - 1) Try(q + 1); if (z > 0) Try(q - n); if (z < n - 1) Try(q + n);
        }
        Wet = last;
    }

    // The deepest place of the lake, away from its shore if it can be.
    public bool Middle(out Vector2 at) { int best = -1; for (int r = 4; r >= 0 && best < 0; r--) for (int z = r; z < n - r; z++) for (int x = r; x < n - r; x++) { int q = z * n + x; if (wet[q] && wet[q - r] && wet[q + r] && wet[q - r * n] && wet[q + r * n] && (best < 0 || ground[q] < ground[best])) best = q; } at = best < 0 ? default : corner + new Vector2(best % n, best / n) * step; return best >= 0; }

    public float Height(Vector2 p)
    {
        float x = Mathf.Clamp((p.x - corner.x) / step, 0f, n - 1.001f), z = Mathf.Clamp((p.y - corner.y) / step, 0f, n - 1.001f); int i = (int)x, j = (int)z, q = j * n + i; x -= i; z -= j;
        return Mathf.Lerp(Mathf.Lerp(ground[q], ground[q + 1], x), Mathf.Lerp(ground[q + n], ground[q + n + 1], x), z);
    }
    // The water reaches two cells into the rock round it, so that the shore is where the ground comes up through it.
    public GemsStill Still(Vector2 p)
    {
        int x = Mathf.RoundToInt((p.x - corner.x) / step), z = Mathf.RoundToInt((p.y - corner.y) / step); bool any = false;
        for (int v = -2; v <= 2 && !any; v++) for (int u = -2; u <= 2 && !any; u++) { int i = x + u, j = z + v; any = i >= 0 && j >= 0 && i < n && j < n && wet[j * n + i]; }
        return new GemsStill { level = any ? level : level + None, upper = level + None, pond = any };
    }
}
