using System;
using UnityEngine;

// The bed under a square of water where the rock has been dug: what is known of it before (on the main thread), and Read, which looks at the rock again (on any thread).
// Each column is read at the storey of the water nearest to it, or where the digging was if there is none near.
public sealed class GemsRebed
{
    const float kOver = 0.4f, kStep = 0.2f, kBelow = 6f;   // m: from where over the water; how a column is walked; how far under the hole a floor is looked for
    public readonly int n, x0, z0, w, h; public readonly float[] floor; readonly float[] _water; readonly Vector2 _first; readonly float _cell, _low, _high, _middle;

    // more: cells round the square in which water counts as near. first: the middle of cell 0, 0.
    public GemsRebed(float[] ground, float[] depth, int n, int x0, int z0, int w, int h, int more, Vector2 first, float cell, Bounds dug)
    {
        this.n = n; this.x0 = x0; this.z0 = z0; this.w = w; this.h = h; _first = first; _cell = cell; _low = dug.min.y; _high = dug.max.y; _middle = dug.center.y; floor = new float[w * h]; _water = new float[w * h];
        int a = w + 2 * more, b = h + 2 * more, last = 0; var level = new float[a * b]; var way = new int[a * b]; var open = new int[a * b];
        for (int k = 0; k < level.Length; k++) { int q = (z0 - more + k / a) * n + x0 - more + k % a; level[k] = float.NaN; if (depth[q] > 0.03f) { level[k] = ground[q] + depth[q]; open[last++] = k; } }
        for (int at = 0; at < last; at++)   // outward from the water
        {
            int k = open[at], x = k % a, z = k / a; if (way[k] >= more) continue;
            void To(int o) { if (!float.IsNaN(level[o])) return; level[o] = level[k]; way[o] = way[k] + 1; open[last++] = o; }
            if (x > 0) To(k - 1); if (x < a - 1) To(k + 1); if (z > 0) To(k - a); if (z < b - 1) To(k + a);
        }
        for (int k = 0; k < floor.Length; k++) { floor[k] = ground[(z0 + k / w) * n + x0 + k % w]; _water[k] = level[(k / w + more) * a + k % w + more]; }
    }

    // density: above 0 in rock.
    public void Read(Func<Vector3, float> density)
    {
        for (int k = 0; k < floor.Length; k++) floor[k] = Floor(density, _first.x + (x0 + k % w) * _cell, _first.y + (z0 + k / w) * _cell, float.IsNaN(_water[k]) ? _middle : _water[k] + kOver, floor[k]);
    }
    float Floor(Func<Vector3, float> density, float x, float z, float from, float now)
    {
        bool Rock(float y) => density(new Vector3(x, y, z)) > 0f;
        float at = now < from && !Rock(now + 0.1f) ? now + 0.1f : from;   // (most of a deep bed is as it was)
        while (Rock(at))
        {
            at -= kStep; if (at >= _low - kStep) continue; if (now >= from) return now;   // a wall, as it was
            for (at = from + kStep; at < _high + 2f * kStep; at += kStep) if (!Rock(at)) return at - 0.5f * kStep; return _high;   // built up out of the water
        }
          // a hole that lies under the water's level has rock over it: the water in it stands inside the rock, unseen
        float end = Mathf.Min(_low, at) - kBelow; while (!Rock(at - kStep)) { at -= kStep; if (at < end) return at; }
        float inRock = at - kStep, inAir = at; for (int k = 0; k < 5; k++) { float mid = 0.5f * (inRock + inAir); if (Rock(mid)) inRock = mid; else inAir = mid; } return 0.5f * (inRock + inAir);
    }
}
